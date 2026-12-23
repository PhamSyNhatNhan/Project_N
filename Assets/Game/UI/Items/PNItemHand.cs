#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: The bag's own input (its own actions; the hand buttons are the skill's, PNSandboxSkill), and the preview of what the item in the hand would do (Docs/ItemFoundationPlan.md 5.1, Docs/PlaceablePlan.md 3.5):
//     the footprint outline and the thing's own picture see-through at that spot or its 3D model (PNPlaceableLookView.ShowGhost), white when the rules allow it and red with the reason code (`Reason`) when
//     not. Where that is, and what the button will do, is one calculation (PNHandPlacing.Aim); this only draws it.
// VI: Phím riêng của túi và hình xem trước của món trên tay: khung dấu chân, hình mờ, lý do khi không đặt được. Đặt ở đâu do PNHandPlacing tính; ở đây chỉ vẽ.
internal sealed class PNItemInput : IDisposable
{
    public readonly InputAction Bag = new InputAction("Bag", InputActionType.Button);
    public readonly InputAction Close = new InputAction("BagClose", InputActionType.Button);
    // In the world the west button drops one (the triggers belong to the hand buttons); on the open bag, where west splits, the left trigger throws.
    public readonly InputAction PadDrop = new InputAction("ItemDrop", InputActionType.Button);
    public readonly InputAction PadThrow = new InputAction("BagThrow", InputActionType.Button);
    public readonly InputAction PadPrevious = new InputAction("ItemPrevious", InputActionType.Button);
    public readonly InputAction PadNext = new InputAction("ItemNext", InputActionType.Button);
    public readonly InputAction Sort = new InputAction("BagSort", InputActionType.Button);
    // PL5: R turns (or flips) what is being placed while the bag is closed (R sorts while it is open), T picks another picture style.
    public readonly InputAction Turn = new InputAction("PlaceTurn", InputActionType.Button);
    public readonly InputAction Style = new InputAction("PlaceStyle", InputActionType.Button);
    private readonly InputAction[] all;
    public PNItemInput()
    {
        Bag.AddBinding("<Keyboard>/b"); Bag.AddBinding("<Gamepad>/select");
        Close.AddBinding("<Keyboard>/escape"); Close.AddBinding("<Gamepad>/buttonEast");
        PadDrop.AddBinding("<Gamepad>/buttonWest"); PadThrow.AddBinding("<Gamepad>/leftTrigger");
        PadPrevious.AddBinding("<Gamepad>/leftShoulder"); PadNext.AddBinding("<Gamepad>/rightShoulder");
        Sort.AddBinding("<Keyboard>/r");
        Turn.AddBinding("<Keyboard>/r"); Style.AddBinding("<Keyboard>/t");
        all = new[] { Bag, Close, PadDrop, PadThrow, PadPrevious, PadNext, Sort, Turn, Style };
        foreach (var action in all) action.Enable();
    }
    // The quick slot whose number key (1..9, 0) went down this frame, or -1.
    public int Digit()
    {
        var keyboard = Keyboard.current; if (keyboard == null) return -1;
        for (int i = 0; i < 10; i++)
            if (keyboard[i == 9 ? Key.Digit0 : Key.Digit1 + i].wasPressedThisFrame) return i;
        return -1;
    }
    // The wheel without Ctrl (Ctrl + wheel belongs to the interaction list): -1, 0 or 1.
    // Shift held: no snap for a small thing, no rounding for a ground (plan decision 37).
    public static bool Shift => Keyboard.current != null && Keyboard.current.shiftKey.isPressed;
    public int Wheel()
    {
        var mouse = Mouse.current; if (mouse == null || Keyboard.current != null && Keyboard.current.ctrlKey.isPressed) return 0;
        float y = mouse.scroll.ReadValue().y;
        return y > 0.01f ? -1 : y < -0.01f ? 1 : 0;
    }
    public void Dispose() { foreach (var action in all) action.Dispose(); }
}

internal sealed class PNItemHand : IDisposable
{
    private readonly PNCellFrame outline = new PNCellFrame("PN placement outline");
    private PNPlaceableLookView ghostView;
    // What the hand would do now, or null when it places nothing (or nothing is there to aim at).
    public PNHandSpot Spot { get; private set; }
    public PNPlaceRequest? Aimed => Spot?.Request;
    public bool AimedAllowed => Spot != null && Spot.Allowed;
    public string Reason => Spot?.Reason;
    // Where the preview stands (world position), for the reason text.
    public Vector3? PreviewPoint { get; private set; }
    // Evidence for checks: whether a see-through picture is shown.
    public bool GhostShown { get; private set; }

    public void Update(PNPlayerSkill skill)
    {
        Spot = skill == null || !skill.IsReady ? null : PNHandPlacing.Aim(skill);
        if (Spot == null) { Hide(); return; }
        var data = Spot.World.Data; var region = Spot.Region;
        DrawOutline(Spot.World, data, region, Spot.Ghost);
        var looks = Spot.World.Looks;
        if (!ReferenceEquals(looks, ghostView) && ghostView != null) ghostView.ShowGhost(null, default);
        ghostView = looks;
        GhostShown = looks != null && looks.ShowGhost(Spot.Ghost, AimedAllowed ? new Color(1f, 1f, 1f, .62f) : new Color(1f, .42f, .38f, .62f));
        PreviewPoint = Spot.World.Host.transform.position + new Vector3((region.X0 + region.X1 + 1) * .5f * data.CellSize, 0, (region.Z0 + region.Z1 + 1) * .5f * data.CellSize);
    }

    public void Hide()
    {
        Spot = null; PreviewPoint = null; GhostShown = false;
        outline.Hide();
        if (ghostView != null) ghostView.ShowGhost(null, default);
    }

    // The outline of what the placement covers: the cells, or a small thing's own shape bounds. White when it would go there, red when not (the host decides in the end).
    private void DrawOutline(PNGridWorldController controller, PNGridWorldData data, PNGridRegion region, PNPlacedObject ghost)
    {
        float s = data.CellSize;
        float x0 = region.X0 * s, z0 = region.Z0 * s, x1 = (region.X1 + 1) * s, z1 = (region.Z1 + 1) * s;
        if (ghost != null && ghost.IsSmall)
        {
            float unit = s / PNPlacementFine.CellUnits; var shape = ghost.Shape;
            x0 = shape.X0 * unit; z0 = shape.Z0 * unit; x1 = shape.X1 * unit; z1 = shape.Z1 * unit;
        }
        outline.Show(controller.Host.transform.position, x0, z0, x1, z1, AimedAllowed);
    }

    // Drinks or puts on what stands in a slot of the bag, whatever is held (PNItemUseService.Use).
    public static void Use(PNGameSession game, int slot) => game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.UseCommand, new JObject { ["slot"] = slot });

    public void Dispose()
    {
        if (ghostView != null) { ghostView.ShowGhost(null, default); ghostView = null; }
        outline.Dispose();
    }
}
#endif
