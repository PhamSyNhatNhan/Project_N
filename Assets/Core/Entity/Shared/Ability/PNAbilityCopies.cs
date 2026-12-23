using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: `scope: Source` (Docs/AbilitySourcePlan.md 2.3): a Cooldown that is counted once per item copy. A copy is named by a short text, its source. The binding layer says which copy is in use (UseCopy) when
//     a profile is attached with a source; that one instance is what `GetCooldown(id)`, the display and the owner's image see, so a behavior is written exactly like one that knows a single cooldown.
//     Putting a copy away forgets it when it is full; while it still misses a charge it is kept here and recovers with the same clocks and holds. There is no limit on how many recover at once.
//     The authority owns this. The owner's machine follows the image (which names the copy in use), keeps its own objects per copy, so a guess made with one copy never lands on another, and goes on counting
//     a copy it saw put away. That count is for display only: taking the copy in hand again brings the authority's numbers.
// VI: Cooldown đếm riêng cho từng món đồ. Lớp gắn nút báo món nào đang dùng; chỉ bản đó được xem là Ability này. Cất đi: đã đầy thì bỏ, đang hồi thì giữ và hồi tiếp, không giới hạn số bản.
//     Máy chủ giữ thật; máy của người chơi theo ảnh gửi về và tự đếm tiếp bản vừa cất, chỉ để hiển thị.
public sealed partial class PNAbilityCollection
{
    public const int MaxSourceLength = 64;
    private readonly Dictionary<PNAbilityHandle, PNAbility> putAway = new Dictionary<PNAbilityHandle, PNAbility>();
    // The copies that are not in use and still recover.
    public IReadOnlyList<PNAbility> PutAwayCopies => putAway.Values.OrderBy(a => a.Handle.Instance).ToList().AsReadOnly();
    internal bool MayMutate => !disposed && (canMutate == null || canMutate());
    internal bool IsPutAway(PNAbility ability) => putAway.Count != 0 && putAway.ContainsKey(ability.Handle);
    private static bool IsFull(PNAbility ability) => ability.Amount == ability.Maximum;
    private IReadOnlyList<PNAbility> Everything() => putAway.Count == 0 ? Instances : Instances.Concat(PutAwayCopies).ToList();

    public static string RequireSource(string source)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (source.Length > MaxSourceLength || source.Any(char.IsControl)) throw new ArgumentException("An Ability source is a short plain text (at most " + MaxSourceLength + " characters).", nameof(source));
        return source;
    }
    // EN: The copy named `source` is the one in use from now on ("" is the body's own): the one that was in use is put away, this one comes back as it was left, or starts full.
    // VI: Từ giờ bản của `source` là bản đang dùng: bản cũ cất đi, bản này trở lại đúng lúc nó được cất, hoặc bắt đầu đầy lượt.
    public void UseCopy(EveId id, string source)
    { RequireMutable(); SwitchCopy(PerCopy(id), RequireSource(source)); }
    // No copy of this Ability is in use.
    public void PutAwayCopy(EveId id)
    { RequireMutable(); SwitchCopy(PerCopy(id), null); }
    // Back to the start: every copy, in use or put away.
    public void Reset(EveId id)
    {
        RequireMutable();
        Batch(() => { DropPutAway(a => a.Id == id); foreach (var ability in Find(id)) ability.Reset(); });
    }
    private PNAbilityDefinition PerCopy(EveId id)
    {
        if (!definitions.TryGetValue(id, out var definition)) throw new KeyNotFoundException("Unknown ability: " + id);
        if (definition.Scope != PNBuffInstanceScope.Source) throw new InvalidOperationException("Ability " + id + " is not counted per item copy (scope Source).");
        return definition;
    }
    // What a binding profile needs (PNSkill): the Ability is there. For one counted per copy the authority only declares it, the binding layer then says which copy is in use; a replica holds a full
    // stand-in until the authority's image names the copy.
    internal void EnsureBindingAbility(PNAbilityDefinition definition)
    {
        if (definition.Scope == PNBuffInstanceScope.Source)
        {
            if (definitions.ContainsKey(definition.Id)) return;
            if (!IsReplica) { Declare(definition); return; }
        }
        if (!instances.Values.Any(a => a.Id == definition.Id)) DefineBindingAbility(definition);
    }
    private void Declare(PNAbilityDefinition definition)
    { RequireMutable(); definitions.Add(definition.Id, definition); FollowsCooldownReduction |= definition.ApplyCooldownReduction; }
    // To an observer the Ability in use changed: one instance left (Removed) and another came (Created), though the one put away lives on.
    private void SwitchCopy(PNAbilityDefinition definition, string source)
    {
        var now = instances.Values.FirstOrDefault(a => a.Id == definition.Id);
        if (now == null ? source == null : now.Source == source) return;
        Batch(() =>
        {
            if (now != null)
            {
                var before = now.Snapshot(); instances.Remove(now.Handle);
                if (IsFull(now)) now.Detach(); else putAway.Add(now.Handle, now);
                Notify(new PNAbilityChange(PNAbilityChangeReason.Removed, before, null));
            }
            if (source == null) return;
            var back = putAway.Values.FirstOrDefault(a => a.Id == definition.Id && a.Source == source);
            if (back == null) { Create(definition, false, source); return; }
            putAway.Remove(back.Handle); instances.Add(back.Handle, back);
            Notify(new PNAbilityChange(PNAbilityChangeReason.Created, null, back.Snapshot()));
        });
    }
    private void DropPutAway(Func<PNAbility, bool> which)
    { foreach (var ability in putAway.Values.Where(which).ToArray()) { putAway.Remove(ability.Handle); ability.Detach(); } }

    // The owner's machine changed hands ahead of the authority (PNSkillOwnerView.ExpectHold): these are the copies in use here, by Ability, until an image answers the swap. An image written before it still names
    // the old copy: its numbers go to that one, which lies put away here. Null: the image says again which copy is in use.
    private IReadOnlyDictionary<EveId, string> expectedCopies;
    public void ExpectCopies(IReadOnlyDictionary<EveId, string> copies)
    {
        if (copies == null || disposed) { expectedCopies = null; return; }
        if (!IsReplica) throw new InvalidOperationException("Only a replica goes ahead of the authority's image.");
        expectedCopies = copies;
        Batch(() => { foreach (var definition in definitions.Values.Where(d => d.Scope == PNBuffInstanceScope.Source).ToArray()) SwitchCopy(definition, ExpectedCopy(definition)); });
        // A copy this machine never saw starts full; the guesses under way know nothing of it yet.
        if (predictionTruth != null) foreach (var ability in instances.Values) if (!predictionTruth.ContainsKey(ability)) predictionTruth.Add(ability, ability.CaptureReplica(0));
    }
    private string ExpectedCopy(PNAbilityDefinition definition) => expectedCopies.TryGetValue(definition.Id, out var source) ? RequireSource(source) : null;
    // The authority has just marked the item this machine already holds: the stand-in becomes that copy, with what was spent of it.
    public void NameCopies(string source)
    {
        if (disposed || !IsReplica) return; RequireSource(source);
        foreach (var ability in instances.Values)
            if (ability.Definition.Scope == PNBuffInstanceScope.Source && ability.Source.Length == 0 && !putAway.Values.Any(a => a.Id == ability.Id && a.Source == source)) ability.Source = source;
    }
    // What the image being applied has given numbers for.
    private readonly HashSet<PNAbility> answered = new HashSet<PNAbility>();
    // The image still names the copy that was in use before: its numbers belong to that one.
    private PNAbility CopyAhead(PNAbilityReplicaItem item)
    {
        if (expectedCopies == null || item.Source.Length == 0 || !definitions.TryGetValue(item.Id, out var definition) || definition.Scope != PNBuffInstanceScope.Source) return null;
        var there = putAway.Values.FirstOrDefault(a => a.Id == item.Id && a.Source == item.Source);
        if (there != null || item.Amount >= item.Maximum) return there;
        // Spent on the authority without a guess here, so it was full and forgotten when it was put away.
        there = Create(definition, false, item.Source); var seen = there.Snapshot(); instances.Remove(there.Handle); putAway.Add(there.Handle, there);
        Notify(new PNAbilityChange(PNAbilityChangeReason.Removed, seen, null)); return there;
    }

    // A replica composing guesses: what it knows of the copies its new image does not hold. A guess the authority accepted (its cast is in the image) becomes part of it, one still under way does not.
    private readonly List<PNAbilityPredictionScope.Write> accepted = new List<PNAbilityPredictionScope.Write>();
    private Dictionary<PNAbility, PNAbilityReplicaItem> PutAwayTruth()
    {
        var result = new Dictionary<PNAbility, PNAbilityReplicaItem>(); if (putAway.Count == 0 && expectedCopies == null) return result;
        foreach (var ability in answered) if (IsPutAway(ability)) result[ability] = ability.CaptureReplica(0);
        // Also what is in use here, when this machine is ahead and the image does not know it yet.
        foreach (var ability in putAway.Values.Concat(expectedCopies == null ? Enumerable.Empty<PNAbility>() : instances.Values).Where(a => !answered.Contains(a)))
            result[ability] = predictionTruth != null && predictionTruth.TryGetValue(ability, out var was) ? AgedTruth(ability, was) : ability.CaptureReplica(0);
        var written = new HashSet<PNAbility>();
        foreach (var write in accepted.OrderBy(w => w.Order))
            if (!answered.Contains(write.Ability) && result.TryGetValue(write.Ability, out var at))
                result[write.Ability] = PNAbilityReplicaProjection.Overlay(at, write.Before, write.After, write.Ability.Definition,
                    ClockValues.Since(write.At, write.Ability.Definition.Clock), written.Add(write.Ability));
        return result;
    }
}
