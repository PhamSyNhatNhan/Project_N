using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

public readonly struct PNAbilityCost
{
    public PNAbilityHandle Handle { get; }
    public int Amount { get; }
    public PNAbilityCost(PNAbilityHandle handle, int amount = 1)
    { if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount)); Handle = handle; Amount = amount; }
}

// EN: Entity-local passive state. Never discovers actions, HP, input, objects or effects.
// VI: Trạng thái thụ động riêng entity; không tìm action, HP, input, object hay hiệu ứng.
public sealed partial class PNAbilityCollection : IDisposable
{
    private readonly Guid ownerId = Guid.NewGuid();
    private readonly Dictionary<EveId, PNAbilityDefinition> definitions = new Dictionary<EveId, PNAbilityDefinition>();
    private readonly Dictionary<PNAbilityHandle, PNAbility> instances = new Dictionary<PNAbilityHandle, PNAbility>();
    private readonly Queue<PNAbilityChange> notices = new Queue<PNAbilityChange>();
    private long nextInstance;
    private bool disposed, dispatching, advancing;
    private int batching;
    private readonly Func<bool> canMutate;
    private readonly Func<bool> replicaRole;
    public event Action<PNAbilityChange> Changed;
    public event Action<Exception> ObserverFailed;
    public bool IsDisposed => disposed;
    // Every Ability of the entity as it is now; for a `scope: Source` Cooldown the copy in use, if one is (the others are in PutAwayCopies).
    public IReadOnlyList<PNAbility> Instances => instances.Values.OrderBy(a => a.Handle.Instance).ToList().AsReadOnly();
    public IReadOnlyList<PNAbilityDefinition> Definitions => definitions.Values.OrderBy(d => d.Id).ToList().AsReadOnly();

    public PNAbilityCollection(IEnumerable<PNAbilityDefinition> definitions = null, Func<bool> canMutate = null)
        : this(definitions, canMutate, null) { }
    public PNAbilityCollection(IEnumerable<PNAbilityDefinition> definitions, Func<bool> canMutate, Func<bool> replicaRole)
    {
        var inputs = (definitions ?? Array.Empty<PNAbilityDefinition>()).ToArray();
        if (inputs.Any(d => d == null) || inputs.Select(d => d.Id).Distinct().Count() != inputs.Length)
            throw new ArgumentException("Ability definitions must be non-null with unique IDs.", nameof(definitions));
        foreach (var definition in inputs) Define(definition);
        this.canMutate = canMutate;
        this.replicaRole = replicaRole;
    }
    // True on a machine whose Abilities are a replica of the authority's (it can never mutate them the normal way).
    internal bool IsReplica => replicaRole != null ? replicaRole() : canMutate != null && !canMutate();
    internal void RequireMutable()
    { if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection)); if (canMutate != null && !canMutate()) throw new InvalidOperationException("Ability mutation requires published authority."); }
    // EN: The entity's cooldown reduction (percent) for the Abilities that declare `applyCooldownReduction`. Authority only: the other machines get each instance's number with its image. A running period
    // keeps its time; a new or reset instance starts with the number already here. Cheap to call every frame: nothing is written while every instance has the number.
    // VI: Phần trăm giảm hồi chiêu của thân cho các Ability có khai `applyCooldownReduction`. Chỉ máy chủ; lượt đang hồi giữ nguyên, bản mới tạo hay vừa đặt lại dùng ngay con số này.
    public double CooldownReduction { get; private set; }
    // Whether any definition declares it: without one the stat need not be read at all.
    public bool FollowsCooldownReduction { get; private set; }
    public void SetCooldownReduction(double percent)
    {
        RequireMutable(); PNAbilityDefinition.CalculateCooldown(0, 0, percent);
        CooldownReduction = percent;
        bool stale = false;
        foreach (var pair in instances) if (pair.Value.Definition.ApplyCooldownReduction && pair.Value.ReductionPercent != percent) { stale = true; break; }
        if (!stale) foreach (var pair in putAway) if (pair.Value.Definition.ApplyCooldownReduction && pair.Value.ReductionPercent != percent) { stale = true; break; }
        if (stale) Batch(() => { foreach (var ability in Everything()) if (ability.Definition.ApplyCooldownReduction && ability.ReductionPercent != percent) ability.FollowReduction(percent); });
    }
    internal double ReductionFor(PNAbilityDefinition definition) => definition.ApplyCooldownReduction ? CooldownReduction : 0;
    public PNAbility Define(PNAbilityDefinition definition)
    {
        RequireMutable(); if (definition == null) throw new ArgumentNullException(nameof(definition));
        if (definitions.ContainsKey(definition.Id)) throw new ArgumentException("Duplicate ability definition: " + definition.Id);
        PNAbility created = null;
        Batch(() => { definitions.Add(definition.Id, definition); FollowsCooldownReduction |= definition.ApplyCooldownReduction; created = CreateInstance(definition.Id); });
        return created;
    }
    // G7: a skill binding profile declares Abilities (the pet's cooldown, ...). The authority defines them (`Define`); the owner's client defines the same ones locally so the authority's image has an instance
    // to land on and a guess can write it. Only creates the missing instance of a replica; the values are the authority's (ApplyReplica) or the guess's (inside its scope).
    internal PNAbility DefineBindingAbility(PNAbilityDefinition definition)
    {
        if (!IsReplica) return Define(definition);
        if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection)); if (definition == null) throw new ArgumentNullException(nameof(definition));
        if (definitions.ContainsKey(definition.Id)) throw new ArgumentException("Duplicate ability definition: " + definition.Id);
        PNAbility created = null;
        Batch(() => { definitions.Add(definition.Id, definition); FollowsCooldownReduction |= definition.ApplyCooldownReduction; created = Create(definition, false); });
        return created;
    }
    public PNAbility CreateInstance(EveId id)
    {
        RequireMutable();
        if (!definitions.TryGetValue(id, out var definition)) throw new KeyNotFoundException("Unknown ability: " + id);
        if (definition.Scope == PNBuffInstanceScope.Source && Find(id).Count == 0) { UseCopy(id, ""); return Find(id)[0]; }
        if (definition.Kind != PNAbilityKind.State && Find(id).Count != 0)
            throw new InvalidOperationException("Counter/cooldown IDs have exactly one runtime instance per entity.");
        PNAbility created = null; Batch(() => created = Create(definition, false)); return created;
    }
    private PNAbility Create(PNAbilityDefinition definition, bool transient, string source = "")
    {
        var handle = new PNAbilityHandle(ownerId, checked(++nextInstance));
        PNAbility ability;
        switch (definition.Kind)
        {
            case PNAbilityKind.Cooldown: ability = new PNAbilityCooldown(this, definition, handle); break;
            case PNAbilityKind.Counter: ability = new PNAbilityCounter(this, definition, handle); break;
            default: ability = new PNAbilityState(this, definition, handle, transient); break;
        }
        ability.Source = source; instances.Add(handle, ability);
        Notify(new PNAbilityChange(PNAbilityChangeReason.Created, null, ability.Snapshot()));
        return ability;
    }
    // G7: a read. A replica may look an instance up (a skill reads its cooldown before it begins a guess); every change an instance takes is checked on the instance (PNAbility.RequireMutable), so a replica still
    // cannot be changed outside a guess's scope.
    public IReadOnlyList<PNAbility> Find(EveId id)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection));
        if (!definitions.ContainsKey(id)) throw new KeyNotFoundException("Unknown ability: " + id);
        return instances.Values.Where(a => a.Id == id).OrderBy(a => a.Handle.Instance).ToList().AsReadOnly();
    }
    // Whether this entity has the state now; false too when it does not know the Ability at all.
    public bool IsActive(EveId state) => definitions.ContainsKey(state) && Active(state);
    private bool Active(EveId state) { foreach (var pair in instances) if (pair.Value.Id == state && pair.Value.IsActive) return true; return false; }
    public bool Defines(EveId id) => definitions.ContainsKey(id);
    public bool TryGet(PNAbilityHandle handle, out PNAbility ability)
    { ability = null; return !disposed && (instances.TryGetValue(handle, out ability) || putAway.TryGetValue(handle, out ability)); }
    public PNAbility Get(PNAbilityHandle handle)
    {
        RequireMutable(); if (!TryGet(handle, out var ability)) throw new KeyNotFoundException("Stale or foreign ability handle.");
        return ability;
    }
    public PNAbilityCooldown GetCooldown(EveId id) => GetUnique<PNAbilityCooldown>(id);
    public PNAbilityCounter GetCounter(EveId id) => GetUnique<PNAbilityCounter>(id);
    private T GetUnique<T>(EveId id) where T : PNAbility
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection));
        if (!definitions.ContainsKey(id)) throw new KeyNotFoundException("Unknown ability: " + id);
        PNAbility only = null; int count = 0;
        foreach (var pair in instances) if (pair.Value.Id == id) { only = pair.Value; count++; }
        if (count != 1 || !(only is T typed)) throw new InvalidOperationException("Ability ID does not identify exactly one " + typeof(T).Name);
        return typed;
    }
    public IReadOnlyList<PNAbilityState> GetStates(EveId id)
    {
        RequireMutable();
        if (!definitions.TryGetValue(id, out var definition) || definition.Kind != PNAbilityKind.State)
            throw new KeyNotFoundException("Unknown state ability: " + id);
        return Find(id).Cast<PNAbilityState>().ToList().AsReadOnly();
    }
    // A guess on a replica (an open prediction scope) grants a state the way the authority would, but only through an instance the replica already holds: it never creates one (structural changes stay refused).
    // Returns null when that would need a new instance (an Independent state, or no instance ready).
    private PNAbilityState GrantStatePredicted(EveId id, double? duration)
    {
        if (duration.HasValue) PNAbilityDefinition.RequireSeconds(duration.Value, false);
        if (!definitions.TryGetValue(id, out var definition) || definition.Kind != PNAbilityKind.State) throw new KeyNotFoundException("Unknown state ability: " + id);
        var states = instances.Values.Where(a => a.Id == id).OrderBy(a => a.Handle.Instance).Cast<PNAbilityState>().ToList(); var active = states.Where(s => s.IsActive).ToArray(); double? seconds = duration ?? definition.Duration;
        if (active.Length != 0)
        {
            if (definition.Reapply == PNAbilityReapply.Independent || active.Length != 1) return null;
            var existing = active[0];
            if (definition.Reapply == PNAbilityReapply.Refresh) { if (!seconds.HasValue) throw new InvalidOperationException("A refresh requires a timed duration."); existing.RefreshDuration(seconds.Value); }
            else if (definition.Reapply == PNAbilityReapply.Extend) { if (!seconds.HasValue) throw new InvalidOperationException("An extension requires a timed duration."); existing.ExtendDuration(seconds.Value); }
            return existing;
        }
        var ready = states.FirstOrDefault(s => s.CanActivate);
        if (ready == null) return null;
        ready.TryActivate(seconds); return ready;
    }
    public PNAbilityState GrantState(EveId id, double? duration = null)
    {
        if (IsReplica && prediction != null) return GrantStatePredicted(id, duration);
        RequireMutable(); PNAbilityState result = null;
        Batch(() => result = GrantStateInternal(id, duration)); return result;
    }
    private PNAbilityState GrantStateInternal(EveId id, double? duration)
    {
        RequireMutable(); if (duration.HasValue) PNAbilityDefinition.RequireSeconds(duration.Value, false);
        if (!definitions.TryGetValue(id, out var definition) || definition.Kind != PNAbilityKind.State)
            throw new KeyNotFoundException("Unknown state ability: " + id);
        var states = GetStates(id);
        var active = states.Where(s => s.IsActive).ToArray();
        double? seconds = duration ?? definition.Duration;
        if (active.Length != 0)
        {
            if (definition.Reapply != PNAbilityReapply.Independent)
            {
                if (active.Length != 1) throw new InvalidOperationException("Multiple states require an explicit instance handle.");
                var existing = active[0];
                if (definition.Reapply == PNAbilityReapply.Refresh)
                {
                    if (!seconds.HasValue) throw new InvalidOperationException("A refresh requires a timed duration.");
                    existing.RefreshDuration(seconds.Value);
                }
                else if (definition.Reapply == PNAbilityReapply.Extend)
                {
                    if (!seconds.HasValue) throw new InvalidOperationException("An extension requires a timed duration.");
                    existing.ExtendDuration(seconds.Value);
                }
                return existing;
            }
            var additional = (PNAbilityState)Create(definition, true);
            additional.TryActivate(seconds); return additional;
        }
        var ready = states.FirstOrDefault(s => s.CanActivate);
        if (ready == null && states.Count != 0) throw new InvalidOperationException("State is still on cooldown.");
        if (ready == null) ready = (PNAbilityState)Create(definition, false);
        ready.TryActivate(seconds); return ready;
    }
    public bool Remove(PNAbilityHandle handle)
    {
        RequireMutable(); if (putAway.TryGetValue(handle, out var stored)) { putAway.Remove(handle); stored.Detach(); return true; }
        if (!instances.TryGetValue(handle, out var ability)) return false;
        var before = ability.Snapshot(); instances.Remove(handle); ability.Detach();
        Notify(new PNAbilityChange(PNAbilityChangeReason.Removed, before, null)); return true;
    }
    public void ResetAll()
    {
        RequireMutable(); Batch(() =>
        {
            DropPutAway(_ => true);
            foreach (var ability in Instances)
                if (ability is PNAbilityState state && state.Transient) Remove(ability.Handle); else ability.Reset();
        });
    }
    public void ClearInstances()
    { RequireMutable(); Batch(() => { DropPutAway(_ => true); foreach (var ability in Instances) Remove(ability.Handle); }); }

    // EN: Precheck all costs, commit all changes, then notify. No action or cancellation policy implied.
    // VI: Kiểm tra mọi chi phí, ghi toàn bộ rồi thông báo; không quyết định action hay chính sách hủy.
    public bool TryConsume(IEnumerable<PNAbilityCost> costs)
    {
        RequireMutable(); if (costs == null) throw new ArgumentNullException(nameof(costs));
        var inputs = costs.ToArray();
        if (inputs.Any(c => c.Amount <= 0) || inputs.Select(c => c.Handle).Distinct().Count() != inputs.Length)
            throw new ArgumentException("Costs must be positive and use distinct handles.", nameof(costs));
        var targets = new List<PNAbility>();
        foreach (var cost in inputs)
        {
            if (!TryGet(cost.Handle, out var ability) || !ability.CanConsume(cost.Amount)) return false;
            targets.Add(ability);
        }
        Batch(() => { for (int i = 0; i < inputs.Length; i++) targets[i].TryConsume(inputs[i].Amount); });
        return true;
    }
    public void Advance(double gameDeltaTime, double entityScale = 1, double rawScale = 1)
    {
        RequireMutable(); AdvanceCore(gameDeltaTime, entityScale, rawScale);
    }
    // EN: A machine without authority keeps its replicated Abilities ticking between updates (Docs/SkillNetworkingAPlan.md S1); refused on a machine that may mutate.
    public void AdvanceReplica(double gameDeltaTime, double entityScale = 1, double rawScale = 1)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection));
        if (!IsReplica) throw new InvalidOperationException("A replica ticks only on a machine without gameplay authority.");
        AdvanceCore(gameDeltaTime, entityScale, rawScale);
    }
    // The authority image has its own rates; prediction still uses the local gameplay clocks.
    public void AdvanceReplica(double gameDeltaTime, double entityScale, double rawScale, PNAbilityClockValues authorityDelta)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection));
        if (!IsReplica) throw new InvalidOperationException("Replica advancement requires no gameplay authority.");
        AdvanceCore(gameDeltaTime, entityScale, rawScale, authorityDelta);
    }
    // One step's instances (in the order of Everything()), their share of time and what is held of them: every body asks for this in every frame, so the lists are kept.
    private readonly List<PNAbility> steps = new List<PNAbility>();
    private readonly List<double> stepDeltas = new List<double>();
    private readonly List<PNAbilityHoldParts> stepHeld = new List<PNAbilityHoldParts>();
    private static readonly Comparer<PNAbility> ByInstance = Comparer<PNAbility>.Create((a, b) => a.Handle.Instance.CompareTo(b.Handle.Instance));
    private void ReadSteps(in PNAbilityClockValues delta)
    {
        steps.Clear(); stepDeltas.Clear(); stepHeld.Clear();
        foreach (var pair in instances) steps.Add(pair.Value); steps.Sort(ByInstance); int inUse = steps.Count;
        if (putAway.Count != 0) { foreach (var pair in putAway) steps.Add(pair.Value); steps.Sort(inUse, steps.Count - inUse, ByInstance); }
        foreach (var ability in steps) { stepDeltas.Add(delta.Read(ability.Definition.Clock)); stepHeld.Add(HeldParts(ability)); }
        foreach (double seconds in stepDeltas) PNAbilityDefinition.RequireSeconds(seconds, true);
    }
    private void AdvanceCore(double gameDeltaTime, double entityScale, double rawScale, PNAbilityClockValues? authorityDelta = null)
    {
        PNAbilityDefinition.RequireSeconds(gameDeltaTime, true);
        PNAbilityDefinition.RequireSeconds(entityScale, true);
        if (double.IsNaN(rawScale) || double.IsInfinity(rawScale)) throw new ArgumentOutOfRangeException(nameof(rawScale));
        if (advancing || dispatching) throw new InvalidOperationException("Ability clock cannot advance recursively or inside a change notification.");
        var localDelta = new PNAbilityClockValues(gameDeltaTime, gameDeltaTime * entityScale, gameDeltaTime * Math.Max(0, rawScale));
        var truthDelta = authorityDelta ?? localDelta;
        ReadSteps(truthDelta);
        prediction?.ClearPending();
        ClockValues = new PNAbilityClockValues(ClockValues.Game + gameDeltaTime, ClockValues.Entity + gameDeltaTime * entityScale,
            ClockValues.Raw + gameDeltaTime * Math.Max(0, rawScale));
        ReplicaTruthClocks = new PNAbilityClockValues(ReplicaTruthClocks.Game + truthDelta.Game, ReplicaTruthClocks.Entity + truthDelta.Entity, ReplicaTruthClocks.Raw + truthDelta.Raw);
        if (IsReplica && predictionLayers.Count > 0) { RecomposePrediction(); return; }
        batching++; advancing = true;
        try
        {
            for (int i = 0; i < steps.Count; i++) steps[i].Advance(stepDeltas[i], stepHeld[i]);
            for (int i = 0; i < steps.Count; i++)
                if (steps[i] is PNAbilityState state && state.Transient && !state.IsActive && state.CooldownRemaining == 0 && !IsReplica) Remove(state.Handle);
            if (putAway.Count != 0) DropPutAway(IsFull);
        }
        finally { advancing = false; steps.Clear(); batching--; Flush(); }
    }
    private void Batch(Action action)
    {
        batching++;
        try { action(); }
        finally { batching--; Flush(); }
    }
    internal void Notify(PNAbilityChange change) { notices.Enqueue(change); Flush(); }
    private void Flush()
    {
        if (batching != 0 || dispatching) return;
        dispatching = true;
        try
        {
            while (notices.Count != 0)
            {
                var notice = notices.Dequeue(); var listeners = Changed;
                if (listeners == null) continue;
                foreach (Action<PNAbilityChange> listener in listeners.GetInvocationList())
                    try { listener(notice); }
                    catch (Exception error)
                    {
                        if (ObserverFailed == null) continue;
                        foreach (Action<Exception> diagnostic in ObserverFailed.GetInvocationList())
                            try { diagnostic(error); } catch { }
                    }
            }
        }
        finally { dispatching = false; }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        predictionLayers.Clear(); predictionTruth = null; prediction = null; ClearHolds();
        foreach (var ability in instances.Values.Concat(putAway.Values)) ability.Detach();
        instances.Clear(); putAway.Clear(); definitions.Clear(); notices.Clear(); Changed = null; ObserverFailed = null;
    }
}
