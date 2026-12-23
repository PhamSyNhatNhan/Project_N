using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The code half of held items (Docs/SandboxControlsPlan.md 5): the behaviors shared by many of them and what stands on a hand button that has nothing to do. The movesets, their skills and profiles are JSON
//     (BaseContent/movesets), the items too (BaseContent/items). A weapon with something of its own registers its behaviors, and a PNHeldMoveset subclass if it needs one, in its own content class.
// VI: Phần mã của món cầm tay: các hành vi dùng chung và bộ trống của nút không có việc. Bộ chiêu, số liệu và hồ sơ là JSON.
public static class PNHeldItemContent
{
    public static readonly EveId PracticeSlash = EveId.Parse("project_n:practice_slash");
    public static readonly EveId PracticeSlashProfile = EveId.Parse("project_n:binding_practice_slash");
    // One melee strike as data (PNComboStrikeAction): Gura's combo and every held blade use it. How a blade's strike looks is the look its data names (`perform.look`), at the size of its hit.
    public static readonly EveId ComboStrikeAction = EveId.Parse("project_n:combo_strike_action");
    // The slash of held weapons; every build knows its ID, only Unity draws it.
    public static readonly EveId SlashLook = EveId.Parse("project_n:held_slash");
    internal static PNLook CreateSlash(PNLookBuild build)
    {
#if UNITY_5_3_OR_NEWER
        return new PNHeldSlashLook(build);
#else
        return null;
#endif
    }

    public static void Register(EveRegistryHub hub)
    {
        hub.Actions().Register(new PNSkillActionDefinition(ComboStrikeAction, typeof(PNComboStrikeAction), (a, h) => PNComboStrikeAction.Validate(a, h), PNSkillContextRequirements.Direction).NoView(PNContentIds.MeleeScale));
#if UNITY_5_3_OR_NEWER
        hub.GetOrCreate<PNPrewarmDefinition>().Register(new PNPrewarmDefinition(PNHeldSlashLook.Prewarm, PNHeldSlashLook.Warm));
#endif
        var behaviors = hub.Get<PNSkillBehaviorDefinition>();
        behaviors.Register(new PNSkillBehaviorDefinition(PNHeldStrikeBehavior.Id, PNHeldStrikeBehavior.Id, c => new PNHeldStrikeBehavior(c), PNHeldStrikeBehavior.Validate, PNHeldStrikeBehavior.ValidateReferences));
        // Tools (Docs/ToolWorkPlan.md 3.3, TW2): one behavior, skill and profile for every item with the part `project_n:tool`; a tool is an item in JSON and nothing else.
        behaviors.Register(new PNSkillBehaviorDefinition(PNHeldToolBehavior.Id, PNHeldToolBehavior.Id, c => new PNHeldToolBehavior(c), PNHeldStrikeBehavior.Validate, PNHeldStrikeBehavior.ValidateReferences));
        // Things that are placed, laid, shaped, drunk or put on (PNHandItemBehaviors): the item's own part says what happens; the movesets are BaseContent/movesets/hand_items.json.
        hub.Actions().Register(new PNSkillActionDefinition(PNHandItemAction.Id, typeof(PNHandItemAction), (a, h) => PNHandItemAction.Validate(a, h)).NoView());
        behaviors.Register(new PNSkillBehaviorDefinition(PNHandPlaceBehavior.Id, PNHandPlaceBehavior.Id, c => new PNHandPlaceBehavior(c), PNHandUseBase.Validate, PNHeldStrikeBehavior.ValidateReferences));
        behaviors.Register(new PNSkillBehaviorDefinition(PNHandShapeBehavior.Id, PNHandShapeBehavior.Id, c => new PNHandShapeBehavior(c), PNHandUseBase.Validate, PNHeldStrikeBehavior.ValidateReferences));
        behaviors.Register(new PNSkillBehaviorDefinition(PNHandUseBehavior.Id, PNHandUseBehavior.Id, c => new PNHandUseBehavior(c), PNHandUseBase.Validate, PNHeldStrikeBehavior.ValidateReferences));
        behaviors.Register(new PNSkillBehaviorDefinition(PNHandChoiceBehavior.Id, PNHandChoiceBehavior.Id, c => new PNHandChoiceBehavior(c), PNHandChoiceBehavior.Validate));
        // Checks only; its content is stage `test`.
        PNTestThrowTorchBehavior.Register(hub);
        PNTestOneShotBehavior.Register(hub);
        PNTestCrowStaff.Register(hub);
        // A button with nothing to do: its action never listens (no tap, no hold), so nothing is sent for it either.
        behaviors.Register(new PNSkillBehaviorDefinition(PNHandButtonIds.EmptyBehavior, PNHandButtonIds.EmptyBehavior, c => new PNHandEmptyBehavior()));
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(PNHandButtonIds.EmptySkill, JObject.Parse("{'categoryIds':[],'affectedByAttackSpeed':false,'skill':{}}")));
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(PNHandButtonIds.EmptyProfile, PNHandButtonIds.EmptySkill, PNHandButtonIds.EmptyBehavior, input: new PlayerSkillInputConfig { CanTap = false }));
    }

    // After sealing: a moveset that counts something per copy needs items that lie one to a slot, or a stack would share one count.
    public static void Validate(EveRegistryHub hub)
    {
        foreach (var item in PNItemCatalog.Of(hub).All)
            foreach (var part in item.PartsOf<PNHeldItemPart>())
                if (item.MaxStack > 1 && PNItemCopies.Needed(hub, hub.HeldMovesets().GetEffective(part.Moveset)))
                    throw new FormatException("Item " + item.Identity + " stacks to " + item.MaxStack + ", but its held moveset " + part.Moveset + " counts an Ability per item copy (scope Source): maxStack has to be 1.");
    }

    // Items that are meant to be used from the hand but name no moveset: they load, and do nothing when held. The writer is told once, when the content is loaded.
    public static IEnumerable<string> Warnings(EveRegistryHub hub)
    {
        foreach (var item in PNItemCatalog.Of(hub).All)
        {
            if (item.PartsOf<PNHeldItemPart>().Any()) continue;
            var (part, moveset) = item.PartsOf<PNToolItemPart>().Any() ? (PNToolIds.Part, "tool_moveset") : item.PartsOf<PNPlaceObjectItemPart>().Any() ? (PNItemPartIds.PlaceObject, "place_moveset")
                : item.PartsOf<PNPlaceGroundItemPart>().Any() ? (PNItemPartIds.PlaceGround, "ground_moveset") : item.PartsOf<PNShapeHammerItemPart>().Any() ? (PNItemPartIds.ShapeHammer, "hammer_moveset")
                : item.PartsOf<PNUsableItemPart>().Any() ? (PNItemPartIds.Usable, "use_moveset") : item.PartsOf<PNEquipItemPart>().Any() ? (PNItemPartIds.Equip, "use_moveset") : (default(EveId), null);
            if (moveset != null) yield return "Item " + item.Identity + " has the part " + part + " but no part " + PNHeldItemIds.Part + ": nothing happens when it is held. Name a moveset (project_n:" + moveset + ").";
        }
    }
}

public sealed class PNHandEmptyBehavior : PNSkillBehavior { public override void Input(PNSkillInputEvent input) { } }
