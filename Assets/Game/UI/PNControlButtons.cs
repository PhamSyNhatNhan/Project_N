#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

// EN: The input of a control layout's command buttons for this machine's player (Docs/ItemFoundationPlan.md 3.9, IT6). A button listens on the bindings of the slot it stands on (so the keyboard, a pad and
//     the touch button all work), or on its declared key instead of the slot's keyboard and mouse; a press sends the layout's command to the session. It draws nothing: PNPcControls and PNMobileControls
//     show the slot with its fixed icon. A key that is already down when the buttons appear does nothing until it is pressed again,
//     and a click on the interface is not a press.
// VI: Input cho nút gửi lệnh của bộ điều khiển đang dùng: nghe đúng phím của ô (bàn phím, tay cầm, nút chạm), nhấn thì gửi lệnh. Không vẽ gì.
internal sealed class PNControlButtons : IDisposable
{
    private readonly PNUiRuntime owner;
    private readonly List<(PNControlButton Button, InputAction Action)> actions = new List<(PNControlButton, InputAction)>();
    private PNControlLayoutDefinition built;
    private PNPlayerSkillControls builtFor;
    private bool listening;
    // The layout the screen shows now (null: the player's own controls).
    public PNControlLayoutDefinition Layout { get; private set; }
    public PNControlButtons(PNUiRuntime owner) => this.owner = owner;

    // Whether the slot has a button or its own skill under the layout.
    public bool Shows(EveId slot) => Layout == null || Layout.Keeps(slot) || Layout.ButtonFor(slot) != null;
    // The action that stands in the slot's place, or null when the slot is the player's own.
    public InputAction ActionFor(EveId slot)
    {
        foreach (var entry in actions) if (entry.Button.Slot == slot) return entry.Action;
        return null;
    }

    public void Refresh(PNStat player)
    {
        var game = PNGameBootstrap.Runtime != null ? PNGameBootstrap.Runtime.GetComponent<PNGameSession>() : null;
        var body = player != null ? player.GetComponent<EveEntityLoader>() : null;
        var skill = player != null ? player.GetComponent<PNPlayerSkill>() : null;
        Layout = game != null && game.ControlLayouts != null && body != null ? game.ControlLayouts.Applied(body) : null;
        if (!ReferenceEquals(built, Layout) || !ReferenceEquals(builtFor, skill?.PC)) Build(Layout, skill?.PC);
        bool allowed = actions.Count > 0 && game != null && game.Sync != null && skill != null && skill.CanInput && !player.IsDead && !owner.MenuOpen && !owner.RogueModalOpen && !owner.BagOpen
            && !owner.TestExpanded && Time.timeScale > 0f && (Application.isFocused || PNBagView.IgnoreFocus);
        if (allowed != listening)
        {
            listening = allowed;
            foreach (var entry in actions) if (allowed) entry.Action.Enable(); else entry.Action.Disable();
            return;
        }
        if (!listening) return;
        foreach (var entry in actions)
            if (Pressed(entry.Action))
            {
                try { game.Sync.Send(PNSyncTarget.Session, entry.Button.Command, entry.Button.Payload); }
                catch (Exception error) { Debug.LogException(error); }
                return;
            }
    }

    // A mouse button pressed over the interface belongs to the interface (a skill slot asks the same: PNPlayerSkill.PointerTaken). The controls are asked one by one: the same click may also press a touch button.
    private bool Pressed(InputAction action)
    {
        foreach (var control in action.controls)
            if (control is ButtonControl button && button.wasPressedThisFrame && !(button.device is Mouse mouse && owner.OverUi(mouse.position.ReadValue()))) return true;
        return false;
    }

    private void Build(PNControlLayoutDefinition layout, PNPlayerSkillControls controls)
    {
        Clear();
        built = layout; builtFor = controls;
        if (layout == null || controls == null) return;
        foreach (var button in layout.Buttons)
        {
            var slot = SlotAction(controls, button.Slot); if (slot == null) continue;
            var action = new InputAction("Layout " + button.Command, InputActionType.Button);
            if (button.Key != null) action.AddBinding(button.Key);
            foreach (var binding in slot.bindings)
            {
                if (binding.isComposite || binding.isPartOfComposite || string.IsNullOrEmpty(binding.effectivePath)) continue;
                if (button.Key != null && !binding.effectivePath.StartsWith("<Gamepad>", StringComparison.Ordinal)) continue;
                action.AddBinding(binding.effectivePath);
            }
            actions.Add((button, action));
        }
    }
    private static InputAction SlotAction(PNPlayerSkillControls controls, EveId slot)
    {
        var c = controls.Controller;
        return slot == PNSkillSlots.Attack ? c.Attack : slot == PNSkillSlots.Skill ? c.Skill : slot == PNSkillSlots.Ultimate ? c.Ulti : slot == PNSkillSlots.Dash ? c.Dash : slot == PNSkillSlots.Burst ? c.Burst : null;
    }
    private void Clear()
    {
        foreach (var entry in actions) entry.Action.Dispose();
        actions.Clear(); listening = false;
    }
    public void Dispose() { Clear(); built = null; builtFor = null; Layout = null; }
}
#endif
