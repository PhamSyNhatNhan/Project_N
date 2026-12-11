#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: What this machine's player does with the selected item (Docs/ItemFoundationPlan.md 5.1, IT4b; Docs/PlaceablePlan.md 3.5, PL5): the input of the bag (its own actions, the shared PlayerControls
//     asset is not touched), where a placement goes, its preview, and the use command. It only asks; the host decides with the same rules.
//     Where: the pointer (or, for a pad or a finger, a point in front of the character) through PNPlaceAim: a thing on cells is centred on it (PNPlacementOrigin), a small thing snaps to 12.5 cm
//     (Shift: free), a hanging thing goes on the nearest wall face, a ground fills its 2 m ground cell. The direction (R, PNPlaceTurns) and the picture style (random, T for the next) are this
//     machine's choice and travel in the command; the style is drawn again after each placement and when another item is picked (plan decisions 12, 16).
//     Preview: the footprint outline, the thing's own picture see-through at that spot (PNPlaceableLookView.ShowGhost; a 3D model shows only the outline), white when the rules allow it and red
//     with the reason code (`Reason`) when not; reach is measured to the turned footprint.
// VI: Người chơi máy này làm gì với món đang chọn: phím, chỗ đặt (dưới chuột hoặc trước mặt), hình xem trước kèm lý do, và lệnh dùng mang hướng, kiểu, vị trí mịn. Chỉ xin; máy chủ quyết.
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
    // PL5: R turns (or flips) what is being placed while the bag is closed (R sorts while it is open), T picks another picture style.
    public readonly InputAction Turn = new InputAction("PlaceTurn", InputActionType.Button);
    public readonly InputAction Style = new InputAction("PlaceStyle", InputActionType.Button);
    private readonly InputAction[] all;
    public PNItemInput()
    {
        Bag.AddBinding("<Keyboard>/b"); Bag.AddBinding("<Gamepad>/select");
        Close.AddBinding("<Keyboard>/escape"); Close.AddBinding("<Gamepad>/buttonEast");
        Click.AddBinding("<Mouse>/leftButton");
        PadUse.AddBinding("<Gamepad>/rightTrigger"); PadDrop.AddBinding("<Gamepad>/leftTrigger");
        PadPrevious.AddBinding("<Gamepad>/leftShoulder"); PadNext.AddBinding("<Gamepad>/rightShoulder");
        Sort.AddBinding("<Keyboard>/r");
        Turn.AddBinding("<Keyboard>/r"); Style.AddBinding("<Keyboard>/t");
        all = new[] { Bag, Close, Click, PadUse, PadDrop, PadPrevious, PadNext, Sort, Turn, Style };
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
    public enum Kind { None, Thing, Small, Hang, Ground, Hammer }
    private LineRenderer outline;
    private Material material;
    private Vector3 lastPosition;
    private Vector3 facing = Vector3.back;
    private EveEntityLoader lastActor;
    private PNPlaceableLookView ghostView;
    private EveId lastItem;
    public Kind Aiming { get; private set; }
    // The aimed spot as a request without its slot (the bag fills it in), its cells, whether the rules allow it, and the reason code when they do not.
    public PNPlaceRequest? Aimed { get; private set; }
    public PNGridRegion AimedRegion { get; private set; }
    public bool AimedAllowed { get; private set; }
    public string Reason { get; private set; }
    // Where the preview stands (world position), for the phone's buttons and the reason text.
    public Vector3? PreviewPoint { get; private set; }
    public int Direction { get; private set; }
    public int Style { get; private set; }
    // Evidence for checks: whether a see-through picture is shown.
    public bool GhostShown { get; private set; }
    // Whether R / T change anything for the aimed thing (the phone shows only the buttons that do).
    public bool CanTurn { get; private set; }
    public bool CanRestyle { get; private set; }
    // PL6, the shape hammer: the choices for the aimed layer (PNItemPlacing.HammerChoices, "automatic" last) and the one it has now; a click gives the next one (Shift: the previous).
    public IReadOnlyList<(string Shape, int Variant)> HammerChoices => hammerChoices;
    private readonly List<(string Shape, int Variant)> hammerChoices = new List<(string, int)>();
    public int HammerCurrent { get; private set; } = -1;

    // Remembers which way the character last went, for "the spot in front".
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
        foreach (var part in entry.Parts) if (part.Value is PNPlaceObjectItemPart || part.Value is PNPlaceGroundItemPart || part.Value is PNShapeHammerItemPart) return (PNTimedItemPart)part.Value;
        return null;
    }
    private static PNPlaceableDefinition DefinitionOf(EveRegistryHub hub, PNTimedItemPart part)
        => part is PNPlaceObjectItemPart thing ? hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable) : null;

    // A new item in the hand: direction 0 (the first one its look allows) and a random style.
    private void Picked(EveRegistryHub hub, PNItemEntry entry)
    {
        var id = entry?.Identity ?? default;
        if (id.Equals(lastItem)) return;
        lastItem = id; Direction = 0;
        var definition = entry == null ? null : DefinitionOf(hub, PlacePart(entry));
        Style = definition == null ? 0 : UnityEngine.Random.Range(0, PNPlaceTurns.Styles(definition.Settings));
    }
    // R: the next direction the thing's look allows.
    public void Turn(EveEntityLoader actor, PNItemEntry entry)
    {
        var definition = actor == null ? null : DefinitionOf(actor.LoadContext.Identity.World.Session.Registry, PlacePart(entry));
        if (definition != null) Direction = PNPlaceTurns.Next(definition.Settings, Direction);
    }
    // T: the next picture style.
    public void NextStyle(EveEntityLoader actor, PNItemEntry entry)
    {
        var definition = actor == null ? null : DefinitionOf(actor.LoadContext.Identity.World.Session.Registry, PlacePart(entry));
        if (definition != null) Style = (Style + 1) % PNPlaceTurns.Styles(definition.Settings);
    }
    // After a placement was asked for: another random style (plan decision 12).
    public void Placed(EveEntityLoader actor, PNItemEntry entry)
    {
        var definition = actor == null ? null : DefinitionOf(actor.LoadContext.Identity.World.Session.Registry, PlacePart(entry));
        if (definition != null) Style = UnityEngine.Random.Range(0, PNPlaceTurns.Styles(definition.Settings));
    }

    // Aims and shows the preview. `mouse`: the pointer's screen position, or null for the spot in front of the character. `free`: Shift (no snap). Hides everything when nothing is placed.
    public void Update(EveEntityLoader actor, PNItemEntry entry, Vector2? mouse, bool free)
    {
        Aiming = Kind.None; Aimed = null; AimedAllowed = false; Reason = null; PreviewPoint = null; CanTurn = CanRestyle = false; hammerChoices.Clear(); HammerCurrent = -1;
        var part = PlacePart(entry);
        var controller = part == null || actor == null ? null : PNGridWorldController.Find(actor.LoadContext.Identity.World);
        if (controller == null) { Hide(); return; }
        var hub = actor.LoadContext.Identity.World.Session.Registry;
        Picked(hub, entry);
        var data = controller.Data; var origin = controller.Host.transform.position;
        Vector3 point;
        if (mouse.HasValue)
        {
            var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
            if (camera == null) { Hide(); return; }
            var ray = camera.ScreenPointToRay(mouse.Value);
            if (!new Plane(Vector3.up, origin).Raycast(ray, out float distance)) { Hide(); return; }
            point = ray.GetPoint(distance);
        }
        else point = actor.transform.position + facing * Mathf.Max(1.2f, data.CellSize * 2.5f);
        var local = point - origin; var body = actor.transform.position - origin;
        PNPlacedObject ghost = null; PNGridRegion region; string code;
        if (part is PNPlaceGroundItemPart ground)
        {
            int x = Mathf.FloorToInt(local.x / data.CellSize), z = Mathf.FloorToInt(local.z / data.CellSize);
            if (!data.InBounds(x, z)) { Hide(); return; }
            Aiming = Kind.Ground; region = PNItemPlacing.GroundCell(data, x, z); Aimed = new PNPlaceRequest(0, x, z, plain: free);   // PL6: Shift puts the ground down without rounding it
            code = !PNItemPlacing.InReach(data.CellSize, body.x, body.z, region, ground.Reach) ? PNRefusalCodes.TooFar
                : PNItemPlacing.CanPlaceGround(hub, data, ground.Ground, x, z, out _, out var why) ? null : why;
        }
        else if (part is PNShapeHammerItemPart hammer)
        {
            int x = Mathf.FloorToInt(local.x / data.CellSize), z = Mathf.FloorToInt(local.z / data.CellSize);
            if (!data.InBounds(x, z)) { Hide(); return; }
            Aiming = Kind.Hammer; region = PNItemPlacing.GroundCell(data, x, z);
            int gx = x / data.GroundFactor, gz = z / data.GroundFactor, top = data.LayerCount(gx, gz) - 1;
            if (top >= 1)
            {
                var now = data.Layer(gx, gz, top);
                hammerChoices.AddRange(PNItemPlacing.HammerChoices(hub, hub.Grounds().TryGet(EveId.Parse(data.Palette[now.Material]), out var material) ? material : null));
                HammerCurrent = now.Held && !now.InCluster ? hammerChoices.IndexOf((data.Shapes[now.Shape].Id, data.EffectiveVariant(gx, gz, top))) : -1;
                if (HammerCurrent < 0) HammerCurrent = hammerChoices.Count - 1;
            }
            var next = hammerChoices.Count > 1 ? hammerChoices[((HammerCurrent + (free ? -1 : 1)) % hammerChoices.Count + hammerChoices.Count) % hammerChoices.Count] : (PNItemPlacing.AutomaticShape, 0);
            Aimed = new PNPlaceRequest(0, x, z, shape: next.Item1, variant: next.Item2);
            code = !PNItemPlacing.InReach(data.CellSize, body.x, body.z, region, hammer.Reach) ? PNRefusalCodes.TooFar
                : PNItemPlacing.CanHammer(hub, data, x, z, next.Item1, next.Item2, out _, out var why) ? null : why;
        }
        else
        {
            var thing = (PNPlaceObjectItemPart)part; var definition = DefinitionOf(hub, part);
            if (definition == null) { Hide(); return; }
            var settings = definition.Settings;
            if (!PNPlaceTurns.Allows(settings, Direction)) Direction = 0;
            if (Style >= PNPlaceTurns.Styles(settings)) Style = 0;
            CanTurn = settings.Tier != PNPlaceTier.Hang && PNPlaceTurns.Next(settings, Direction) != Direction; CanRestyle = PNPlaceTurns.Styles(settings) > 1;
            PNPlacementCheck check;
            if (settings.Tier == PNPlaceTier.Hang)
            {
                if (!PNPlaceAim.Hang(data, controller.Placements, settings, local.x, local.z, out int hx, out int hz, out int face)) { Hide(); return; }
                Direction = face; Aiming = Kind.Hang;
                Aimed = new PNPlaceRequest(0, hx, hz, face, Style); region = PNItemPlacing.Region(data, settings, hx, hz, face);
                check = controller.Placements.Check(definition, hx, hz, face);
                ghost = PNPlacedObject.Preview(definition, hx, hz, face, Style);
            }
            else if (settings.Small != null)
            {
                var fine = PNPlaceAim.Fine(local.x, local.z, !free);
                int x = Mathf.Clamp(Mathf.FloorToInt(local.x / data.CellSize), 0, data.Width - 1), z = Mathf.Clamp(Mathf.FloorToInt(local.z / data.CellSize), 0, data.Depth - 1);
                Aiming = Kind.Small; Aimed = new PNPlaceRequest(0, x, z, Direction, Style, fine.X, fine.Z);
                region = PNItemPlacing.Region(data, settings, x, z, Direction, fine);
                check = controller.Placements.CheckSmall(definition, fine.X, fine.Z, Direction);
                ghost = PNPlacedObject.PreviewSmall(definition, fine.X, fine.Z, Direction, data.GroundFactor, Style);
            }
            else
            {
                var corner = PNPlacementOrigin.Corner(settings, Direction, data.CellSize, local.x, local.z);
                Aiming = Kind.Thing; Aimed = new PNPlaceRequest(0, corner.X, corner.Z, Direction, Style);
                region = PNItemPlacing.Region(data, settings, corner.X, corner.Z, Direction);
                check = controller.Placements.Check(definition, corner.X, corner.Z, Direction);
                ghost = PNPlacedObject.Preview(definition, corner.X, corner.Z, Direction, Style);
            }
            code = !PNItemPlacing.InReach(data.CellSize, body.x, body.z, region, thing.Reach) ? PNRefusalCodes.TooFar : check.Ok ? null : check.Code;
        }
        AimedRegion = region; AimedAllowed = code == null; Reason = code;
        DrawOutline(controller, data, region, ghost);
        var looks = controller.Looks;
        if (!ReferenceEquals(looks, ghostView) && ghostView != null) ghostView.ShowGhost(null, default);
        ghostView = looks;
        GhostShown = looks != null && looks.ShowGhost(ghost, AimedAllowed ? new Color(1f, 1f, 1f, .62f) : new Color(1f, .42f, .38f, .62f));
        PreviewPoint = origin + new Vector3((region.X0 + region.X1 + 1) * .5f * data.CellSize, 0, (region.Z0 + region.Z1 + 1) * .5f * data.CellSize);
    }

    public void Hide()
    {
        Aiming = Kind.None; Aimed = null; AimedAllowed = false; Reason = null; PreviewPoint = null; GhostShown = false;
        if (outline != null) outline.enabled = false;
        if (ghostView != null) ghostView.ShowGhost(null, default);
    }

    // The outline of what the placement covers: the cells, or a small thing's own shape bounds. White when it would go there, red when not (the host decides in the end).
    private void DrawOutline(PNGridWorldController controller, PNGridWorldData data, PNGridRegion region, PNPlacedObject ghost)
    {
        if (outline == null) Make();
        outline.enabled = true;
        var o = controller.Host.transform.position + Vector3.up * .06f; float s = data.CellSize;
        float x0 = region.X0 * s, z0 = region.Z0 * s, x1 = (region.X1 + 1) * s, z1 = (region.Z1 + 1) * s;
        if (ghost != null && ghost.IsSmall)
        {
            float unit = s / PNPlacementFine.CellUnits; var shape = ghost.Shape;
            x0 = shape.X0 * unit; z0 = shape.Z0 * unit; x1 = shape.X1 * unit; z1 = shape.Z1 * unit;
        }
        outline.SetPosition(0, o + new Vector3(x0, 0, z0)); outline.SetPosition(1, o + new Vector3(x1, 0, z0));
        outline.SetPosition(2, o + new Vector3(x1, 0, z1)); outline.SetPosition(3, o + new Vector3(x0, 0, z1));
        outline.startColor = outline.endColor = AimedAllowed ? new Color(1f, 1f, 1f, .95f) : new Color(1f, .38f, .34f, .95f);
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

    // The use command; `request` carries the aimed spot of a placement (null for a use that aims at nothing).
    public static void Use(PNGameSession game, int slot, PNPlaceRequest? request)
    {
        var r = request ?? new PNPlaceRequest(slot);
        var payload = new PNPlaceRequest(slot, r.X, r.Z, r.Direction, r.Style, r.Px, r.Pz, r.Plain, r.Shape, r.Variant).ToJson();
        game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.UseCommand, payload);
    }

    public void Dispose()
    {
        if (ghostView != null) { ghostView.ShowGhost(null, default); ghostView = null; }
        if (outline != null) { UnityEngine.Object.Destroy(outline.gameObject); outline = null; }
        if (material != null) { UnityEngine.Object.Destroy(material); material = null; }
    }
}
#endif
