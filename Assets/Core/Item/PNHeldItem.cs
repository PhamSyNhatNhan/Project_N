using EveEngine;

// EN: Holding an item (Docs/SandboxControlsPlan.md 5): the item in a player's selected quick slot is "held". Its part `project_n:held` names the moveset (PNHeldMovesetDefinition) that gives the hand buttons
//     their work and the stat modifiers that count, only while it is held; nothing is worn. The host decides (it knows each player's selection from `project_n:item_select`); the owner's client is told by
//     the skill's owner image. A world with the feature `project_n:sandbox_controls` gives its players the role `project_n:sandbox_player`, whose body carries `PNSandboxSkill` (hand buttons, none of the
//     character's skills); a roguelite body holds nothing. The part itself is `PNHeldItemPart` (Game, beside the other parts).
// VI: Cầm vật phẩm: món ở ô nhanh đang chọn là món đang cầm. Bộ phận `held` nói món dùng bộ chiêu nào và cộng chỉ số gì, chỉ khi đang cầm. Máy chủ quyết. Chỉ thân `sandbox_player` mới cầm được.
// An item part whose use leaves a State Ability on the body for a while (Docs/SandboxControlsPlan.md 6): as long as it is there nothing that names it can be used again, so two kinds of potion with one Ability wait
// for each other. The Ability is declared by a skill of a held moveset (`skill.abilities`); the seconds are the item's.
public interface IPNAbilityItemPart : IPNItemPart { EveId Ability { get; } }

public static class PNHeldItemIds
{
    public static readonly EveId Part = EveId.Parse("project_n:held");
    public static readonly EveId SandboxControls = EveId.Parse("project_n:sandbox_controls");
    // The entity role of a player in a world with that feature.
    public static readonly EveId PlayerRole = EveId.Parse("project_n:sandbox_player");
    public static readonly EveId SelectCommand = EveId.Parse("project_n:item_select");
    // The stat source of what is held, and the owner of its binding lease.
    public static readonly EveId Source = EveId.Parse("project_n:held_item");
    public const string LeaseOwner = "project_n:held_item";
}
