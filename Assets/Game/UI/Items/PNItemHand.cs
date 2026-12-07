#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: What this machine's player does with the selected item (Docs/ItemFoundationPlan.md 5.1, IT4b): the input of the bag (its own actions, the shared PlayerControls asset is not touched), where a
//     placement goes (the grid cell under the mouse, or the cell in front of the character for a pad or a finger), the outline of that cell, and the use command. It only asks; the host decides.
// VI: Người chơi máy này làm gì với món đang chọn: phím, ô sẽ đặt (dưới chuột, hoặc ngay trước mặt), khung ô đó, và lệnh dùng. Chỉ xin; máy chủ quyết.
internal sealed class PNItemInput : IDisposable
{
    public readonly InputAction Bag = new InputAction("Bag", InputActionType.Button);
    public readonly InputAction Close = new InputAction("BagClose", InputActionType.Button);
    public readonly InputAction Click = new InputAction("ItemClick", InputActionType.Button);
    public readonly InputAction PadUse = new InputAction("ItemUse", InputActionType.Button);
    public readonly InputAction PadDrop = new InputAction("ItemDrop", InputActionType.Button);
    public readonly InputAction PadPrevious = new InputAction("ItemPrevious", InputActionType.Button);
    public readonly InputAction PadNext = new InputAction("ItemNext", InputActionType.Button);
    public readonly InputAction Sort = new InputAction("BagSort", InputActionType.Button);
    private readonly InputAction[] all;
    public PNItemInput()
    {
        Bag.AddBinding("<Keyboard>/b"); Bag.AddBinding("<Gamepad>/select");
        Close.AddBinding("<Keyboard>/escape"); Close.AddBinding("<Gamepad>/buttonEast");
        Click.AddBinding("<Mouse>/leftButton");
        PadUse.AddBinding("<Gamepad>/rightTrigger"); PadDrop.AddBinding("<Gamepad>/leftTrigger");
        PadPrevious.AddBinding("<Gamepad>/leftShoulder"); PadNext.AddBinding("<Gamepad>/rightShoulder");
        Sort.AddBinding("<Keyboard>/r");
        all = new[] { Bag, Close, Click, PadUse, PadDrop, PadPrevious, PadNext, Sort };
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
    private LineRenderer outline;
    private Material material;
    private Vector3 lastPosition;
    private Vector3 facing = Vector3.back;
    private EveEntityLoader lastActor;
    public (int X, int Z)? Aimed { get; private set; }
    public bool AimedAllowed { get; private set; }

    // Remembers which way the character last went, for "the cell in front".
    public void Track(EveEntityLoader actor)
    {
        if (actor == null) { lastActor = null; return; }
        var at = actor.transform.position;
        if (!ReferenceEquals(actor, lastActor)) { lastActor = actor; lastPosition = at; return; }
        var moved = at - lastPosition; moved.y = 0;
        if (moved.sqrMagnitude > .0004f) { facing = moved.normalized; lastPosition = at; }
    }

    public static PNTimedItemPart PlacePart(PNItemEntry entry)
    {
        if (entry == null) return null;
        foreach (var part in entry.Parts) if (part.Value is PNPlaceObjectItemPart || part.Value is PNPlaceGroundItemPart) return (PNTimedItemPart)part.Value;
        return null;
    }

    // `mouse`: the pointer's screen position, or null for the cell in front of the character.
    public bool Aim(EveEntityLoader actor, PNItemEntry entry, Vector2? mouse, out int x, out int z)
    {
        x = z = 0;
        var controller = actor == null ? null : PNGridWorldController.Find(actor.LoadContext.Identity.World);
        if (PlacePart(entry) == null || controller == null) return false;
        var data = controller.Data; var origin = controller.Host.transform.position;
        Vector3 point;
        if (mouse.HasValue)
        {
            var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main; if (camera == null) return false;
            var ray = camera.ScreenPointToRay(mouse.Value);
            if (!new Plane(Vector3.up, origin).Raycast(ray, out float distance)) return false;
            point = ray.GetPoint(distance);
        }
        else point = actor.transform.position + facing * Mathf.Max(1.2f, data.CellSize * 2.5f);
        var local = point - origin;
        x = Mathf.FloorToInt(local.x / data.CellSize); z = Mathf.FloorToInt(local.z / data.CellSize);
        return data.InBounds(x, z);
    }

    // Draws the outline of what a placement at the cell would cover; null hides it. White when it would go there, red when not (the host decides in the end).
    public void Show(EveEntityLoader actor, PNItemEntry entry, (int X, int Z)? cell)
    {
        Aimed = cell; AimedAllowed = false;
        var part = PlacePart(entry);
        var controller = part == null || actor == null || !cell.HasValue ? null : PNGridWorldController.Find(actor.LoadContext.Identity.World);
        if (controller == null) { if (outline != null) outline.enabled = false; return; }
        var data = controller.Data; var registry = actor.LoadContext.Identity.World.Session.Registry;
        var position = actor.transform.position - controller.Host.transform.position;
        PNGridRegion region; bool ok;
        if (part is PNPlaceGroundItemPart ground)
        {
            region = PNItemPlacing.GroundCell(data, cell.Value.X, cell.Value.Z);
            ok = PNItemPlacing.InReach(data.CellSize, position.x, position.z, region, ground.Reach) && PNItemPlacing.CanPlaceGround(registry, data, ground.Ground, cell.Value.X, cell.Value.Z, out _, out _);
        }
        else
        {
            var thing = (PNPlaceObjectItemPart)part;
            var definition = registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable);
            region = new PNGridRegion(cell.Value.X, cell.Value.Z, cell.Value.X + definition.Settings.Width - 1, cell.Value.Z + definition.Settings.Depth - 1);
            ok = PNItemPlacing.InReach(data.CellSize, position.x, position.z, region, thing.Reach) && controller.Placements.CanPlace(definition, cell.Value.X, cell.Value.Z, 0, out _);
        }
        AimedAllowed = ok;
        if (outline == null) Make();
        outline.enabled = true;
        var o = controller.Host.transform.position + Vector3.up * .06f; float s = data.CellSize;
        outline.SetPosition(0, o + new Vector3(region.X0 * s, 0, region.Z0 * s)); outline.SetPosition(1, o + new Vector3((region.X1 + 1) * s, 0, region.Z0 * s));
        outline.SetPosition(2, o + new Vector3((region.X1 + 1) * s, 0, (region.Z1 + 1) * s)); outline.SetPosition(3, o + new Vector3(region.X0 * s, 0, (region.Z1 + 1) * s));
        outline.startColor = outline.endColor = ok ? new Color(1f, 1f, 1f, .95f) : new Color(1f, .38f, .34f, .95f);
    }

    private void Make()
    {
        var go = new GameObject("PN placement outline") { hideFlags = HideFlags.DontSave };
        UnityEngine.Object.DontDestroyOnLoad(go);
        outline = go.AddComponent<LineRenderer>(); outline.positionCount = 4; outline.loop = true; outline.useWorldSpace = true; outline.widthMultiplier = .06f;
        var shader = Shader.Find("Sprites/Default");
        if (shader != null) { material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave }; outline.sharedMaterial = material; }
        outline.sortingOrder = 20; outline.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; outline.receiveShadows = false;
    }

    public static void Use(PNGameSession game, int slot, (int X, int Z)? cell)
    {
        var payload = new JObject { ["slot"] = slot };
        if (cell.HasValue) { payload["x"] = cell.Value.X; payload["z"] = cell.Value.Z; }
        game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.UseCommand, payload);
    }

    public void Dispose()
    {
        if (outline != null) { UnityEngine.Object.Destroy(outline.gameObject); outline = null; }
        if (material != null) { UnityEngine.Object.Destroy(material); material = null; }
    }
}
#endif
