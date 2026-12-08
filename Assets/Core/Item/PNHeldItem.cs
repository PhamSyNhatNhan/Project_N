using EveEngine;

// EN: Holding an item (Docs/ItemFoundationPlan.md 0.19-0.21): the item in a player's selected quick slot is "held". An item with the part `project_n:held` then binds a skill profile to one player slot
//     (a sword brings a slash on the attack slot) and adds its stat modifiers, only while it is held; nothing is worn. The host decides (it knows each player's selection from `project_n:item_select`);
//     the owner's client sees the binding through the skill's owner image. A world with `project_n:sandbox_controls` takes the character's own five skills away (control layout, JSON), so only what is
//     held gives an attack. The part itself is `PNHeldItemPart` (Game, beside the other parts).
// VI: Cầm vật phẩm: món ở ô nhanh đang chọn là món đang cầm. Món có bộ phận `held` gắn một bộ kỹ năng vào một ô (kiếm cho đòn chém) và cộng chỉ số, chỉ khi đang cầm. Máy chủ quyết.
public static class PNHeldItemIds
{
    public static readonly EveId Part = EveId.Parse("project_n:held");
    public static readonly EveId SandboxControls = EveId.Parse("project_n:sandbox_controls");
    public static readonly EveId SelectCommand = EveId.Parse("project_n:item_select");
    // The stat source of what is held, and the owner of its binding lease.
    public static readonly EveId Source = EveId.Parse("project_n:held_item");
    public const string LeaseOwner = "project_n:held_item";
}
