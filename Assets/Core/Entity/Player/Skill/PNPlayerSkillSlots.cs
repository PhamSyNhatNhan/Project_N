using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine.InputSystem;

// EN: Skill slots closed from outside (a control layout, Docs/ItemFoundationPlan.md IT6). The layout service says which are closed, on every machine that runs input for this entity; it may say the same
//     thing every frame. Closing a slot lets go of what it was doing (the held gesture and its cast). A key that is down while a slot closes or opens does nothing until it is pressed again.
//     Skill authors write nothing for this.
// VI: Ô kỹ năng bị đóng từ bên ngoài (bộ điều khiển theo trạng thái). Đóng thì nhả cử chỉ đang giữ và cast của ô đó; phím đang đè lúc đổi không có tác dụng cho tới khi nhấn lại.
public partial class PNPlayerSkill
{
    private readonly HashSet<EveId> closedSlots = new HashSet<EveId>();
    public bool IsSlotOpen(EveId slot) => !closedSlots.Contains(slot);
    protected override bool AllowsSlot(EveId slot) => IsSlotOpen(slot);

    public void SetClosedSlots(IEnumerable<EveId> slots)
    {
        var wanted = new HashSet<EveId>(slots ?? Enumerable.Empty<EveId>());
        if (closedSlots.SetEquals(wanted)) return;
        var changed = PNSkillSlots.Player.Where(x => closedSlots.Contains(x) != wanted.Contains(x)).ToArray();
        closedSlots.Clear(); closedSlots.UnionWith(wanted);
        foreach (var slot in changed)
        {
            var action = pc == null ? null : SlotAction(slot);
            // Disabling ends the interaction in progress (its release passes); enabling again does not fire for a key that stays down.
            if (action != null) { action.Disable(); Apply(action, BindingInput(slot, SlotConfig(slot))); }
            if (closedSlots.Contains(slot)) ReleaseSlot(slot);
        }
    }

    // A kept slot's keyboard and mouse bindings replaced by one key (a layout's `keys`, plan 0.21: the sandbox attacks with the left mouse button); its pad bindings stay. Null or empty puts the
    // project's own keys back. Same rule as closing: a key down across the change does nothing until pressed again.
    private readonly Dictionary<EveId, string> slotKeys = new Dictionary<EveId, string>();
    public string SlotKey(EveId slot) => slotKeys.TryGetValue(slot, out var key) ? key : null;
    public void SetSlotKeys(IReadOnlyDictionary<EveId, string> keys)
    {
        var wanted = keys == null ? new Dictionary<EveId, string>() : keys.Where(x => PNSkillSlots.Player.Contains(x.Key) && !string.IsNullOrEmpty(x.Value)).ToDictionary(x => x.Key, x => x.Value);
        if (wanted.Count == slotKeys.Count && wanted.All(x => slotKeys.TryGetValue(x.Key, out var have) && have == x.Value)) return;
        var changed = PNSkillSlots.Player.Where(x => SlotKey(x) != (wanted.TryGetValue(x, out var k) ? k : null)).ToArray();
        slotKeys.Clear(); foreach (var pair in wanted) slotKeys.Add(pair.Key, pair.Value);
        foreach (var slot in changed)
        {
            var action = pc == null ? null : SlotAction(slot);
            if (action != null) { action.Disable(); Apply(action, BindingInput(slot, SlotConfig(slot))); }
            ReleaseSlot(slot);
        }
    }
#if UNITY_5_3_OR_NEWER
    // The binding path a slot's binding takes now: the layout's key for its first keyboard or mouse binding, nothing for its other keyboard or mouse bindings, else its own.
    private string KeyOverride(InputAction action, int index)
    {
        var slot = SlotOf(action); if (!slot.IsValid || !slotKeys.TryGetValue(slot, out var key)) return null;
        var path = action.bindings[index].path ?? "";
        if (!path.StartsWith("<Keyboard>", System.StringComparison.Ordinal) && !path.StartsWith("<Mouse>", System.StringComparison.Ordinal)) return null;
        for (int i = 0; i < index; i++)
        {
            var before = action.bindings[i].path ?? "";
            if (!action.bindings[i].isPartOfComposite && (before.StartsWith("<Keyboard>", System.StringComparison.Ordinal) || before.StartsWith("<Mouse>", System.StringComparison.Ordinal))) return "";
        }
        return key;
    }
#endif
    private EveId SlotOf(InputAction action)
    {
        if (pc == null || action == null) return default;
        foreach (var slot in PNSkillSlots.Player) if (ReferenceEquals(SlotAction(slot), action)) return slot;
        return default;
    }

    // Where this machine's own player points (a mouse on the ground), set every frame by the screen and null when nothing points. Only the owner's machine has one: a skill reads it inside a decision
    // (`Choose`), so the host takes the owner's choice. Never sent by itself.
    public UnityEngine.Vector3? AimPoint { get; set; }
    // How far the pointer's ray moves over the ground (x, z) per metre of height above AimPoint: where a tall thing's picture is drawn (TW2). Zero with no pointer.
    public UnityEngine.Vector2 AimRise { get; set; }
    // Set by the screen while the mouse belongs to it (the bag is open, the pointer is over a button): a press of a mouse button then starts no slot. Releases always go through.
    public bool PointerTaken { get; set; }
}
