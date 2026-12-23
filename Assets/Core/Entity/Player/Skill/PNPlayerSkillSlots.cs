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
        var changed = Slots.Where(x => closedSlots.Contains(x) != wanted.Contains(x)).ToArray();
        closedSlots.Clear(); closedSlots.UnionWith(wanted);
        foreach (var slot in changed)
        {
            var action = ActionOf(slot);
            // Disabling ends the interaction in progress (its release passes); enabling again does not fire for a key that stays down.
            if (action != null) { action.Disable(); Apply(action, BindingInput(slot, InputConfigOf(slot))); }
            if (closedSlots.Contains(slot)) ReleaseSlot(slot);
        }
    }

    // Where this machine's own player points (a mouse on the ground), set every frame by the screen and null when nothing points. Only the owner's machine has one: a skill reads it inside a decision
    // (`Choose`), so the host takes the owner's choice. Never sent by itself.
    public UnityEngine.Vector3? AimPoint { get; set; }
    // How far the pointer's ray moves over the ground (x, z) per metre of height above AimPoint: where a tall thing's picture is drawn (TW2). Zero with no pointer.
    public UnityEngine.Vector2 AimRise { get; set; }
    // Set by the screen while the mouse belongs to it (the bag is open, the pointer is over a button): a press of a mouse button then starts no slot. Releases always go through.
    public bool PointerTaken { get; set; }
    // What this body's player has set for the thing in the hand (its turn, its picture, the shape ring).
    public PNHandChoice Choice { get; } = new PNHandChoice();
}
