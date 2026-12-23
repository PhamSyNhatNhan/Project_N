using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Movesets of held items (Docs/SandboxControlsPlan.md 5). What an item gives while it is held, written exactly like a character's: its skills, its binding profiles, and which profile stands on which hand
//     button. A moveset says HOW one fights; how strong it is comes from the item (its `project_n:held` modifiers, its level and gems), so several grades of a weapon share one moveset.
//     The running object is a `PNHeldMoveset`: one per player, made by the moveset's registered implementation when the item comes into the hand and disposed when it leaves it. It plays the part an enemy's
//     behavior plays (chosen, then left with a reason) and holds what is common to all the buttons of a weapon; a button's own work is its `PNSkillBehavior`. A weapon with something of its own registers a
//     subclass; tools, things to place and potions use the plain class.
//     Networking: only the machine with authority creates, enters and leaves a moveset. The owner's machine learns which one it holds from its skill image; nobody else needs to know.
// VI: Bộ chiêu của món cầm, khai y như của nhân vật. Bộ chiêu nói cách đánh, vật phẩm nói độ mạnh. Đối tượng đang chạy là `PNHeldMoveset`, mỗi người chơi một bộ, chỉ máy chủ tạo và gọi.
public static class PNHeldMovesetIds
{
    // The implementation of a moveset that names none.
    public static readonly EveId Plain = EveId.Parse("project_n:held_moveset");
}

// Why the hand let go.
public enum PNHeldExit { Switched, Gone, Died, LeftWorld }
// What pulling the button (or the right stick) does while this is held: nothing, moves the chosen place cell by cell, or points.
public enum PNHandAim { None, Cell, Direction }
// What touching the scene does: nothing, acts when the finger lifts, acts wherever the finger goes, acts while it stays down.
public enum PNHandTouchMode { None, Release, Paint, Hold }

public sealed class PNHeldButton
{
    public EveId Slot { get; }
    public EveId Profile { get; }
    public PNHandAim Aim { get; }
    public PNHandTouchMode Touch { get; }
    public PNHeldButton(EveId slot, EveId profile, PNHandAim aim = PNHandAim.None, PNHandTouchMode touch = PNHandTouchMode.None)
    {
        if (!slot.IsValid || !profile.IsValid) throw new ArgumentException("A held button names its hand button and its binding profile.");
        if (profile == PNHandButtonIds.EmptyProfile) throw new ArgumentException("A button with nothing to do is left out, not bound to the empty profile.");
        if (!Enum.IsDefined(typeof(PNHandAim), aim) || !Enum.IsDefined(typeof(PNHandTouchMode), touch)) throw new ArgumentException("Unknown aim or touch.");
        Slot = slot; Profile = profile; Aim = aim; Touch = touch;
    }
}

public sealed class PNHeldMovesetDefinition : EveIIdentified
{
    public EveId Id { get; }
    // The skills declared with the moveset (their numbers live in the skill registry, like a character's).
    public IReadOnlyList<EveId> SkillIds { get; }
    public IReadOnlyList<PNHeldButton> Buttons { get; }
    // What a running strike does when the item comes and when it goes: it is finished first, or cut.
    public PNSkillTransition Apply { get; }
    public PNSkillTransition Release { get; }
    public EveId Implementation { get; }
    public string Description { get; }

    public PNHeldMovesetDefinition(EveId id, IEnumerable<EveId> skillIds, IEnumerable<PNHeldButton> buttons, PNSkillTransition apply = PNSkillTransition.FinishCurrent,
        PNSkillTransition release = PNSkillTransition.FinishCurrent, EveId implementation = default, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original held moveset ID required.");
        var own = (buttons ?? Enumerable.Empty<PNHeldButton>()).ToArray(); var skills = (skillIds ?? Enumerable.Empty<EveId>()).ToArray();
        if (own.Length == 0 || own.Length > PNHandButtonLimits.MaxButtons || own.Any(x => x == null) || own.Select(x => x.Slot).Distinct().Count() != own.Length)
            throw new ArgumentException("Held moveset " + id + " gives 1 to " + PNHandButtonLimits.MaxButtons + " different buttons something to do.");
        if (own.Count(x => x.Touch != PNHandTouchMode.None) > 1) throw new ArgumentException("Held moveset " + id + ": touching the scene is one button's, not several.");
        if (skills.Any(x => !x.IsValid) || skills.Distinct().Count() != skills.Length) throw new ArgumentException("Held moveset " + id + ": distinct skills required.");
        if (!Enum.IsDefined(typeof(PNSkillTransition), apply) || !Enum.IsDefined(typeof(PNSkillTransition), release)) throw new ArgumentException("Held moveset " + id + ": unknown transition.");
        Id = id; SkillIds = Array.AsReadOnly(skills); Buttons = Array.AsReadOnly(own); Apply = apply; Release = release;
        Implementation = implementation.IsValid ? implementation : PNHeldMovesetIds.Plain; Description = description ?? "";
    }
    public PNHeldButton ButtonFor(EveId slot) => Buttons.FirstOrDefault(x => x.Slot == slot);
    public IEnumerable<KeyValuePair<EveId, EveId>> Slots => Buttons.Select(x => new KeyValuePair<EveId, EveId>(x.Slot, x.Profile));
    // Whether a cast of this skill is this moveset's: one it declares, or one a profile on its buttons uses.
    public bool Uses(EveId skill, EveRegistryHub hub)
    {
        var id = hub.Skills.ResolveIdentity(skill);
        if (SkillIds.Any(x => hub.Skills.ResolveIdentity(x) == id)) return true;
        foreach (var button in Buttons)
        {
            var profile = hub.Get<PNSkillBindingProfile>().GetEffective(button.Profile);
            if (hub.Skills.ResolveIdentity(profile.EntrySkillId) == id || profile.ActionDataIds.Any(x => hub.Skills.ResolveIdentity(x) == id)) return true;
        }
        return false;
    }
}

// What a running moveset may use. The item and its copy stay the same for as long as the moveset lives.
public sealed class PNHeldMovesetContext
{
    public PNPlayerSkill Skill { get; }
    public PNHeldMovesetDefinition Definition { get; }
    public EveRegistryHub Registry { get; }
    public EveId Item { get; }
    // The name of the one copy in the hand (Docs/AbilitySourcePlan.md 2.3), or null when its item does not tell its copies apart.
    public string Copy { get; }
    public PNAbilityCollection Abilities => Skill.Abilities;
    public PNHeldMovesetContext(PNPlayerSkill skill, PNHeldMovesetDefinition definition, EveRegistryHub registry, EveId item, string copy)
    {
        Skill = skill != null ? skill : throw new ArgumentNullException(nameof(skill)); Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry)); Item = item; Copy = copy;
    }
    // Ends the effects of a State that `KeepsStateEffects` held on to.
    public void ReleaseStateEffects(EveId state, PNAbilityChangeReason reason = PNAbilityChangeReason.Ended) => (Skill as PNSandboxSkill)?.ReleaseHeldEffects(state, reason);
}

// The plain moveset does nothing of its own; a weapon's class derives from it. Every call comes on the machine with authority only.
public class PNHeldMoveset : IDisposable
{
    public PNHeldMovesetContext Context { get; }
    public PNHeldMoveset(PNHeldMovesetContext context) => Context = context ?? throw new ArgumentNullException(nameof(context));
    // The item is in the hand: its buttons and its stats already count.
    public virtual void Enter() { }
    // It leaves the hand; its buttons and stats still count. Changing a button for a while (a form, carrying something) is not leaving.
    public virtual void Exit(PNHeldExit reason) { }
    // A hit of one of this moveset's skills landed (also of what it threw, as long as the item is still held).
    public virtual void OnHitConfirmed(PNSkillActionContext context, PNStat target, PNDamageResult result) { }
    // A State of the moveset's own entry ended; its stat source, Buffs and looks are already gone. Putting the item away ends every one that is on (after `Exit`).
    public virtual void OnAbilityEnded(EveId state, PNAbilityChangeReason reason) { }
    // Whether the effects of a State that ended stay until `Context.ReleaseStateEffects` (a finishing move that still needs them), as a character's skill may decide.
    public virtual bool KeepsStateEffects(EveId state) => false;
    public virtual void Dispose() { }
}

// What a moveset declares for itself and not for one button (its entry in `skill` that carries the moveset's own ID, written like `gura_moveset` of a character): Abilities of any kind that stand on the body
// from the first time it is held, and the effects of its States. `scope: Source` has no place here: which copy is in the hand is known per button, so such an Ability is declared by the button's profile.
public sealed class PNHeldOwnData
{
    public static readonly PNHeldOwnData Empty = new PNHeldOwnData(Array.Empty<PNAbilityDefinition>(), Array.Empty<PNStateEffectData>());
    public IReadOnlyList<PNAbilityDefinition> Abilities { get; }
    public IReadOnlyList<PNStateEffectData> Effects { get; }
    public PNHeldOwnData(IReadOnlyList<PNAbilityDefinition> abilities, IReadOnlyList<PNStateEffectData> effects) { Abilities = abilities; Effects = effects; }
}

// How a moveset's object is made. A mod registers its own and names it in `implementation`.
public sealed class PNHeldMovesetTypeDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Description { get; }
    private readonly Func<PNHeldMovesetContext, PNHeldMoveset> create;
    public PNHeldMovesetTypeDefinition(EveId id, Func<PNHeldMovesetContext, PNHeldMoveset> create, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original held moveset implementation ID required.");
        Id = id; this.create = create ?? throw new ArgumentNullException(nameof(create)); Description = description ?? "";
    }
    public PNHeldMoveset Create(PNHeldMovesetContext context) => create(context) ?? throw new InvalidOperationException("Held moveset implementation " + Id + " returned nothing.");
}

public static class PNHeldMovesets
{
    public static EveRegistry<PNHeldMovesetDefinition> HeldMovesets(this EveRegistryHub hub) => hub.Get<PNHeldMovesetDefinition>();
    public static EveRegistry<PNHeldMovesetTypeDefinition> HeldMovesetTypes(this EveRegistryHub hub) => hub.Get<PNHeldMovesetTypeDefinition>();
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNHeldMovesetDefinition>(); hub.NameRegistry<PNHeldMovesetDefinition>("heldMovesets");
        hub.GetOrCreate<PNHeldMovesetTypeDefinition>(); hub.NameRegistry<PNHeldMovesetTypeDefinition>("heldMovesetTypes");
        hub.HeldMovesetTypes().Register(new PNHeldMovesetTypeDefinition(PNHeldMovesetIds.Plain, context => new PNHeldMoveset(context), "Nothing of its own: the buttons' behaviors do everything."));
    }
    // After sealing: every moveset stands on registered buttons and names profiles, skills and an implementation that exist. The profiles themselves are checked with all the others.
    public static void Validate(EveRegistryHub hub)
    {
        // The Abilities items name, and the item; emptied as their declaration is met.
        var named = new Dictionary<EveId, string>();
        foreach (var item in PNItemCatalog.Of(hub).All) foreach (var part in item.PartsOf<IPNAbilityItemPart>()) if (part.Ability.IsValid) named[part.Ability] = item.Identity.ToString();
        foreach (var moveset in hub.HeldMovesets().Snapshot().Values)
        {
            foreach (var button in moveset.Buttons)
            {
                if (!hub.HandButtons().TryGet(button.Slot, out _)) throw new FormatException("Held moveset " + moveset.Id + " names unknown hand button " + button.Slot + ".");
                if (!hub.Get<PNSkillBindingProfile>().TryGet(button.Profile, out _)) throw new FormatException("Held moveset " + moveset.Id + " names unknown binding profile " + button.Profile + ".");
            }
            foreach (var skill in moveset.SkillIds)
            {
                if (!hub.Skills.TryGet(skill, out _)) throw new FormatException("Held moveset " + moveset.Id + " names unknown skill " + skill + ".");
                if (skill == moveset.Id) { ValidateOwn(hub, moveset); continue; }
                foreach (var ability in AbilitiesOf(hub, skill))
                    if (!named.ContainsKey(ability.Id)) throw new FormatException("Skill " + skill + " of held moveset " + moveset.Id + " declares Ability " + ability.Id + ", but only an Ability an item names stands on the body: declare it in `abilities` of the binding profile that uses it.");
                    else if (ability.Kind != PNAbilityKind.State) throw new FormatException("Ability " + ability.Id + " is named by item " + named[ability.Id] + ": it has to be a State.");
                    else named[ability.Id] = null;
            }
            if (!hub.HeldMovesetTypes().TryGet(moveset.Implementation, out _)) throw new FormatException("Held moveset " + moveset.Id + " names unknown implementation " + moveset.Implementation + ".");
        }
        foreach (var missing in named) if (missing.Value != null) throw new FormatException("Item " + missing.Value + " names Ability " + missing.Key + ", which no skill of a held moveset declares (`skill.abilities`).");
    }

    // The moveset's own entry, or nothing.
    public static PNHeldOwnData OwnOf(EveRegistryHub hub, PNHeldMovesetDefinition moveset)
    {
        if (!moveset.SkillIds.Contains(moveset.Id)) return PNHeldOwnData.Empty;
        return new PNHeldOwnData(AbilitiesOf(hub, moveset.Id), PNStateEffectData.ParseAll(((hub.Skills.GetEffective(moveset.Id).Data as JObject)?["skill"] as JObject)?["stateEffects"]));
    }
    private static void ValidateOwn(EveRegistryHub hub, PNHeldMovesetDefinition moveset)
    {
        PNHeldOwnData own;
        try { own = OwnOf(hub, moveset); foreach (var effect in own.Effects) effect.Validate(hub); }
        catch (Exception error) when (error is FormatException || error is ArgumentException || error is KeyNotFoundException) { throw new FormatException("Held moveset " + moveset.Id + ": " + error.Message, error); }
        foreach (var ability in own.Abilities)
        {
            if (ability.Scope == PNBuffInstanceScope.Source) throw new FormatException("Held moveset " + moveset.Id + ": Ability " + ability.Id + " counts per item copy (scope Source): declare it in the binding profile of the button that uses it.");
            if (ability.InitiallyActive) throw new FormatException("Held moveset " + moveset.Id + ": State " + ability.Id + " cannot be initiallyActive: putting the item away ends it, so its class turns it on in Enter.");
        }
        foreach (var effect in own.Effects)
        {
            if (!own.Abilities.Any(x => x.Id == effect.State && x.Kind == PNAbilityKind.State)) throw new FormatException("Held moveset " + moveset.Id + ": stateEffects names " + effect.State + ", which is not a State among its own abilities.");
            if (effect.HasBinding && !hub.HandButtons().TryGet(effect.BindingSlot, out _)) throw new FormatException("Held moveset " + moveset.Id + ": the binding of " + effect.State + " names unknown hand button " + effect.BindingSlot + ".");
        }
    }

    internal static IReadOnlyList<PNAbilityDefinition> AbilitiesOf(EveRegistryHub hub, EveId skill)
        => ((hub.Skills.GetEffective(skill).Data as JObject)?["skill"] as JObject)?["abilities"] is JArray list ? PNAbilityDefinition.Parse(list.ToString()) : Array.Empty<PNAbilityDefinition>();
    // The skills whose Abilities every sandbox body has all the time (see Validate: only those that items name). A moveset's own entry is not among them: it comes with the item.
    public static IEnumerable<EveId> StandingSkills(EveRegistryHub hub)
        => hub.HeldMovesets().Snapshot().Values.SelectMany(x => x.SkillIds.Where(id => id != x.Id)).Select(hub.Skills.ResolveIdentity).Distinct().Where(x => AbilitiesOf(hub, x).Count != 0).OrderBy(x => x);
}
