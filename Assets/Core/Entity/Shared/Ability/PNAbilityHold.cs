using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: Holding Ability clocks (Docs/AbilityHoldPlan.md). A hold stops chosen parts of the clocks of some instances until its handle is released; several holds on the same part add up (it runs again when the last
//     one lets go). A hold never blocks an explicit change (End, consume, refresh, reduce, reset) and never keeps an instance alive. Passive state only: no Action, stat or time scale is touched.
// VI: Giu dong ho Ability: dung cac phan dong ho da chon cua mot so instance cho toi khi nha tay cam. Nhieu lenh giu cung mot phan thi phan do chi chay lai khi lenh cuoi nha.
[Flags]
public enum PNAbilityHoldParts
{
    None = 0,
    Duration = 1,    // State: the remaining time while it is on
    Cooldown = 2,    // State: its cooldown
    Recovery = 4,    // Cooldown: the charge recovery
    Expiry = 8,      // Counter: the lifetime of every grant
}

public enum PNAbilityHoldTarget { Instance, Ids, Clocks, All }

public sealed class PNAbilityHold : IDisposable
{
    public const int MaxIds = 32;
    private readonly PNAbilityCollection owner;
    private readonly PNAbilityHandle instance;
    private readonly HashSet<EveId> ids;
    private readonly HashSet<PNAbilityClock> clocks;
    public PNAbilityHoldTarget Target { get; }
    public EveId Source { get; }
    public PNAbilityHoldParts Parts { get; }
    // A hold made on a replica (the owner's guess): it lives on this machine only and adds to what the authority's image says is held, and only until the authority answers its cast:
    // an image that includes the cast settles it (the image decides from then on), a refusal discards it. Its holder still disposes it; that is harmless afterwards.
    public bool IsGuess { get; }
    internal PNAbilityPredictionScope Layer;
    internal bool Live;
    // Local clock values when the hold began and, for a guess, when it ended (a replica composes guessed holds over the authority's image by their spans).
    internal PNAbilityClockValues Began;
    internal PNAbilityClockValues? Ended;
    public bool IsActive => Live && !owner.IsDisposed;
    internal PNAbilityHold(PNAbilityCollection owner, PNAbilityHoldTarget target, PNAbilityHandle instance, IEnumerable<EveId> ids, IEnumerable<PNAbilityClock> clocks,
        PNAbilityHoldParts parts, EveId source, bool guess)
    {
        this.owner = owner; Target = target; this.instance = instance; Parts = parts; Source = source; IsGuess = guess;
        this.ids = ids != null ? new HashSet<EveId>(ids) : null; this.clocks = clocks != null ? new HashSet<PNAbilityClock>(clocks) : null;
    }
    public IReadOnlyCollection<EveId> Ids => (IReadOnlyCollection<EveId>)ids ?? Array.Empty<EveId>();
    public IReadOnlyCollection<PNAbilityClock> Clocks => (IReadOnlyCollection<PNAbilityClock>)clocks ?? Array.Empty<PNAbilityClock>();
    // Releasing never throws: it runs on cleanup paths (an Action cancelled, an entity unloading), also while the authority may not mutate for a moment.
    public void Dispose() => owner.Release(this);
    internal bool Covers(PNAbility ability)
    {
        switch (Target)
        {
            case PNAbilityHoldTarget.Instance: return ability.Handle == instance;
            case PNAbilityHoldTarget.Ids: return ids.Contains(ability.Id);
            case PNAbilityHoldTarget.Clocks: return clocks.Contains(ability.Definition.Clock);
            default: return true;
        }
    }
    // The parts that make sense for this instance's kind.
    internal PNAbilityHoldParts For(PNAbility ability) => Covers(ability) ? Parts & PNAbilityHolds.PartsOf(ability.Definition.Kind) : PNAbilityHoldParts.None;
}

public static class PNAbilityHolds
{
    public const PNAbilityHoldParts Every = PNAbilityHoldParts.Duration | PNAbilityHoldParts.Cooldown | PNAbilityHoldParts.Recovery | PNAbilityHoldParts.Expiry;
    public static PNAbilityHoldParts PartsOf(PNAbilityKind kind)
        => kind == PNAbilityKind.State ? PNAbilityHoldParts.Duration | PNAbilityHoldParts.Cooldown : kind == PNAbilityKind.Cooldown ? PNAbilityHoldParts.Recovery : PNAbilityHoldParts.Expiry;
    public static void RequireParts(PNAbilityHoldParts parts)
    { if (parts == PNAbilityHoldParts.None || (parts & ~Every) != 0) throw new ArgumentException("Hold parts must name at least one known part.", nameof(parts)); }
    // The data names: Duration, Cooldown, Recovery, Expiry (case-sensitive, like the other Ability enums).
    public static PNAbilityHoldParts Parse(IEnumerable<string> names)
    {
        var parts = PNAbilityHoldParts.None;
        foreach (var name in names ?? throw new ArgumentNullException(nameof(names)))
        {
            if (!Enum.TryParse(name, false, out PNAbilityHoldParts one) || one == PNAbilityHoldParts.None || (one & ~Every) != 0 || !Enum.IsDefined(typeof(PNAbilityHoldParts), one))
                throw new FormatException("Unknown Ability hold part: " + name);
            if ((parts & one) != 0) throw new FormatException("Duplicate Ability hold part: " + name);
            parts |= one;
        }
        RequireParts(parts); return parts;
    }
    // A part's elapsed for one instance: the time split by part (`primary` is a State's duration or a Counter's expiry; `secondary` is a State's cooldown or a Cooldown's recovery).
    internal static double Primary(PNAbilityKind kind, PNAbilityHoldParts held, double delta)
        => kind == PNAbilityKind.State ? ((held & PNAbilityHoldParts.Duration) != 0 ? 0 : delta) : kind == PNAbilityKind.Counter ? ((held & PNAbilityHoldParts.Expiry) != 0 ? 0 : delta) : 0;
    internal static double Secondary(PNAbilityKind kind, PNAbilityHoldParts held, double delta)
        => kind == PNAbilityKind.State ? ((held & PNAbilityHoldParts.Cooldown) != 0 ? 0 : delta) : kind == PNAbilityKind.Cooldown ? ((held & PNAbilityHoldParts.Recovery) != 0 ? 0 : delta) : 0;
}

public sealed partial class PNAbilityCollection
{
    public const int MaxHolds = 64;
    private readonly List<PNAbilityHold> holds = new List<PNAbilityHold>();
    // Ended guesses still matter to a replica composing its prediction: their spans are kept until the authority's image is newer than their end.
    private readonly List<PNAbilityHold> endedGuesses = new List<PNAbilityHold>();
    public IReadOnlyList<PNAbilityHold> Holds => holds.Where(h => h.Live).ToList().AsReadOnly();

    public PNAbilityHold Hold(PNAbilityHandle instance, PNAbilityHoldParts parts, EveId source)
    {
        if (!TryGet(instance, out _)) throw new KeyNotFoundException("Stale or foreign ability handle.");
        return Begin(PNAbilityHoldTarget.Instance, instance, null, null, parts, source);
    }
    public PNAbilityHold Hold(IEnumerable<EveId> ids, PNAbilityHoldParts parts, EveId source)
    {
        var list = (ids ?? throw new ArgumentNullException(nameof(ids))).ToArray();
        if (list.Length == 0 || list.Length > PNAbilityHold.MaxIds || list.Distinct().Count() != list.Length) throw new ArgumentException("A hold names 1 to " + PNAbilityHold.MaxIds + " distinct Ability ids.", nameof(ids));
        foreach (var id in list) if (!definitions.ContainsKey(id)) throw new KeyNotFoundException("Unknown ability: " + id);
        return Begin(PNAbilityHoldTarget.Ids, default, list, null, parts, source);
    }
    public PNAbilityHold Hold(IEnumerable<PNAbilityClock> clocks, PNAbilityHoldParts parts, EveId source)
    {
        var list = (clocks ?? throw new ArgumentNullException(nameof(clocks))).ToArray();
        if (list.Length == 0 || list.Distinct().Count() != list.Length || list.Any(c => !Enum.IsDefined(typeof(PNAbilityClock), c))) throw new ArgumentException("A hold names distinct known clocks.", nameof(clocks));
        return Begin(PNAbilityHoldTarget.Clocks, default, null, list, parts, source);
    }
    public PNAbilityHold HoldAll(PNAbilityHoldParts parts, EveId source) => Begin(PNAbilityHoldTarget.All, default, null, null, parts, source);

    private PNAbilityHold Begin(PNAbilityHoldTarget target, PNAbilityHandle instance, IEnumerable<EveId> ids, IEnumerable<PNAbilityClock> clocks, PNAbilityHoldParts parts, EveId source)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNAbilityCollection));
        PNAbilityHolds.RequireParts(parts);
        if (!source.IsValid) throw new ArgumentException("A hold names its source.", nameof(source));
        // The authority holds for real; the owner's replica holds only as a guess of the cast it is predicting (no other machine, and no replica outside a guessed cast, may hold).
        bool guess = IsReplica;
        if (!guess) RequireMutable();
        else if (prediction == null) throw new InvalidOperationException("A replica holds Ability clocks only inside a guessed cast.");
        if (holds.Count(h => h.Live) >= MaxHolds) throw new InvalidOperationException("Ability hold limit exceeded.");
        var hold = new PNAbilityHold(this, target, instance, ids, clocks, parts, source, guess) { Live = true, Began = ClockValues, Layer = guess ? prediction : null };
        ChangeHolds(() => holds.Add(hold));
        return hold;
    }

    internal void Release(PNAbilityHold hold)
    {
        if (hold == null || !hold.Live || disposed) { if (hold != null) hold.Live = false; return; }
        // A release from inside a notification takes effect now; its own notification follows the current one.
        ChangeHolds(() =>
        {
            hold.Live = false; holds.Remove(hold);
            if (hold.IsGuess && predictionLayers.Count > 0) { hold.Ended = ClockValues; endedGuesses.Add(hold); }
        });
    }

    // The authority included this cast in an image: its guessed holds stop acting (released as of now; the image says what is held).
    internal void SettleGuesses(PNAbilityPredictionScope layer)
    {
        if (!holds.Any(h => h.Live && ReferenceEquals(h.Layer, layer))) return;
        ChangeHolds(() =>
        {
            foreach (var hold in holds.Where(h => h.Live && ReferenceEquals(h.Layer, layer)).ToArray())
            { hold.Live = false; holds.Remove(hold); if (predictionLayers.Count > 0) { hold.Ended = ClockValues; endedGuesses.Add(hold); } }
        });
    }
    // A refused cast never held anything: its guesses go, and so do the spans they covered.
    internal void DiscardGuesses(PNAbilityPredictionScope layer)
    {
        foreach (var hold in holds.Concat(endedGuesses).Where(h => ReferenceEquals(h.Layer, layer)).ToArray()) { hold.Live = false; holds.Remove(hold); endedGuesses.Remove(hold); }
    }
    internal bool HasLiveGuesses(PNAbilityPredictionScope layer) => holds.Any(h => h.Live && ReferenceEquals(h.Layer, layer));

    // The parts of this instance's clocks that do not run now: the live holds, and on a replica what the authority's image says it holds.
    public PNAbilityHoldParts HeldParts(PNAbility ability)
    {
        if (ability == null || disposed) return PNAbilityHoldParts.None;
        var parts = ability.ImageHeld;
        foreach (var hold in holds) if (hold.Live) parts |= hold.For(ability);
        return parts & PNAbilityHolds.PartsOf(ability.Definition.Kind);
    }

    // Applies a change to the hold list and tells each instance whose held parts changed (Held when it gained a part, else Released). A replica with guesses in flight recomposes first.
    private void ChangeHolds(Action change)
    {
        var work = Instances; var before = work.Select(a => a.Snapshot()).ToArray();
        change();
        if (IsReplica && predictionLayers.Count > 0) RecomposePrediction();
        for (int i = 0; i < work.Count; i++)
        {
            var was = before[i].HeldParts; var now = HeldParts(work[i]);
            if (was == now) continue;
            Notify(new PNAbilityChange((now & ~was) != 0 ? PNAbilityChangeReason.Held : PNAbilityChangeReason.Released, before[i], work[i].Snapshot()));
        }
    }

    // How much of [from, to] on one clock a guessed hold covered a part of this instance (spans of several guesses are joined, never counted twice).
    private double GuessedCover(PNAbility ability, PNAbilityHoldParts part, PNAbilityClockValues from, PNAbilityClockValues to)
    {
        var clock = ability.Definition.Clock; double start = from.Read(clock), end = to.Read(clock);
        if (end <= start) return 0;
        var spans = new List<(double, double)>();
        foreach (var hold in holds.Concat(endedGuesses))
        {
            if (!hold.IsGuess || (hold.For(ability) & part) == 0) continue;
            double a = Math.Max(start, hold.Began.Read(clock)), b = Math.Min(end, hold.Ended.HasValue ? hold.Ended.Value.Read(clock) : end);
            if (b > a) spans.Add((a, b));
        }
        if (spans.Count == 0) return 0;
        double covered = 0, reach = double.NegativeInfinity;
        foreach (var (a, b) in spans.OrderBy(s => s.Item1))
        {
            double lo = Math.Max(a, reach); if (b > lo) covered += b - lo;
            reach = Math.Max(reach, b);
        }
        return covered;
    }
    // A newer authority image covers everything before it: ended guesses older than it are forgotten.
    private void ForgetEndedGuesses()
    {
        if (predictionLayers.Count == 0) { endedGuesses.Clear(); return; }
        endedGuesses.RemoveAll(h => h.Ended.HasValue && h.Ended.Value.Game <= truthAtLocal.Game && h.Ended.Value.Entity <= truthAtLocal.Entity && h.Ended.Value.Raw <= truthAtLocal.Raw);
    }
    private void ClearHolds() { foreach (var hold in holds) hold.Live = false; holds.Clear(); endedGuesses.Clear(); }
}
