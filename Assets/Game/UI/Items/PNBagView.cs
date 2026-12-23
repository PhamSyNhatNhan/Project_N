#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

// EN: The quick bar and the bag screen (Docs/ItemFoundationPlan.md 5 and 5.1, IT5). Shown only where the local player has a sandbox bag (worlds with item use). No backdrop: slots and words sit on the scene.
//     PC: B opens and closes (Esc closes), 1-9/0 and the wheel pick a quick slot; what is in it is in the hand, and the hand buttons use it. In the bag: left click takes / puts / swaps, right click on a slot takes half, Shift + left
//     moves across, R sorts, right click outside drops what is held, Shift + right on a slot drops the stack, Ctrl + Shift + right drops one.
//     Pad: Select the bag, LB/RB the slot, West drops one, the right stick points (PNHandPointer); the hand buttons (RT, LT, East, North) do what the held item says; in the bag the D-pad walks the slots, South takes / puts, West takes half, LT drops one, North uses, East closes.
//     Phone: five quick slots and a button for the other five; the bag button opens; tap takes / puts, the buttons under the details use, split and drop.
//     Placing (Docs/PlaceablePlan.md 3.5, Docs/SandboxControlsPlan.md 6) is the hand buttons' work (PNHandItemBehaviors); this screen gives them the point (PNPlayerSkill.AimPoint), Shift (no snap), R and T (turn,
//     next picture) and shows the preview. Why it cannot go there (the preview's reason) and why the host refused (the player's `project_n:refusals`, PNRefusalView) are short words near the pointer, no
//     backdrop; the host's answer stays 2 s.
//     The details of an item stand to the right with a use button (the box a roguelite bag will reuse, plan decision 0.18). What is "held" exists only on this screen: nothing moves until it is put
//     down, and every move is a command the host checks.
// VI: Thanh ô nhanh và màn hình túi. Chỉ hiện nơi người chơi có túi. Không nền bọc. Món "đang cầm" chỉ có trên màn hình; mọi chuyển là lệnh để máy chủ kiểm.
internal sealed class PNBagView : IDisposable
{
    private const int Columns = 10, Quick = 10, Page = 5;
    // Socket: the gem sockets of the item lying in an open socket station (IT8).
    private enum Where { Bag, Worn, Chest, Socket }
    private sealed class Slot
    {
        public VisualElement Root; public PNItemIcon Icon; public Label Count, Number, Mark, Wait; public Where Where; public int Index, Seconds;
    }
    // A review often runs without window focus.
    internal static bool IgnoreFocus;

    private readonly PNUiRuntime owner;
    private readonly VisualElement root, catcher, screen, bagGrid, wornColumn, chestGrid, socketGrid, details, bar;
    private readonly PNItemIcon detailIcon, cursor;
    private readonly Label detailName, detailText, cursorCount;
    private readonly Button useButton, upgradeButton, splitButton, dropButton, bagButton, pageButton, closeButton;
    private readonly List<Slot> bagSlots = new List<Slot>(), wornSlots = new List<Slot>(), chestSlots = new List<Slot>(), socketSlots = new List<Slot>(), barSlots = new List<Slot>();
    // Upgrading and socketing (IT8): the instant stations near (an anvil lets the bag upgrade), and the socket type of the item in an open socket station.
    private HashSet<EveId> stationsNear = new HashSet<EveId>();
    private PNContainerTypeDefinition socketType;
    // Crafting (IT7): the recipes this player can see here (by hand, and of the instant stations near), how many each can be made, the bar of an open process station.
    private sealed class RecipeSlot { public VisualElement Root; public PNItemIcon Icon; public Label Count; public PNRecipeDefinition Recipe; public int Possible; }
    private readonly VisualElement craftColumn, progress, progressFill;
    private readonly List<RecipeSlot> recipeSlots = new List<RecipeSlot>();
    private readonly List<PNContainer> craftSources = new List<PNContainer>();
    private readonly Dictionary<EveId, int> reserved = new Dictionary<EveId, int>();
    private PNRecipeDefinition lookedRecipe, holding;
    private int holdStep;
    private float holdNext, reservedAt;
    private ulong reservedBag;
    private string craftSignature = "";
    private readonly PNItemInput input = new PNItemInput();
    private readonly PNItemHand hand = new PNItemHand();
    // TW3: what the held tool points at, outlined.
    internal readonly PNToolAim ToolAim = new PNToolAim();
    private readonly PNMenuLock padLock;
    private bool disposed, phone, pad;
    private PNGameSession game;
    private EveEntityLoader actor;
    private PNContainerKey bagKey, wornKey, chestKey;
    private PNContainer bag, worn, chest;
    private (Where Where, int Index, int Count)? held;
    private (Where Where, int Index)? looked;
    private (Where Where, int Index) focus = (Where.Bag, 0);
    private string signature = "";
    private float refused = -1f;
    public bool IsOpen { get; private set; }
    public int Selected { get; private set; }
    public int PageIndex { get; private set; }
    internal bool Available => bag != null && root.style.display.value == DisplayStyle.Flex;
    internal bool HasChest => chest != null;
    internal (int X, int Z)? Aimed => hand.Aimed.HasValue && hand.Aimed.Value.HasCell ? (hand.Aimed.Value.X.Value, hand.Aimed.Value.Z.Value) : ((int, int)?)null;
    internal PNItemHand Hand => hand;
    // PL5: the reason words near the pointer, the host's last refusal shown; and the last press this machine itself found nothing for (PNHandChoice.Refusals).
    private readonly Label reason;
    private PNPlayerSkill choosing; private int seenChoice;
    private long seenRefusal = -1; private EveEntityLoader refusalActor; private string hostReason, hostSource; private IReadOnlyList<string> hostArgs; private float hostReasonUntil;
    // A craft or forge refusal while the bag is open stands in the panel, under the details' buttons (plan 3.13), not beside the pointer.
    private readonly Label panelReason;
    internal string PanelReasonShown { get; private set; }
    public const float HostReasonSeconds = 2f;
    internal string ReasonShown { get; private set; }
    // PL6: the shape hammer's ring. Its button opens and closes it (PNHandShapeBehavior); this draws it and says which shape is pointed at.
    private readonly PNShapeRing ring;
    internal PNShapeRing Ring => ring;

    internal PNBagView(PNUiRuntime owner, VisualElement host)
    {
        this.owner = owner; padLock = new PNMenuLock(owner, false);
        root = Box("bag-root", "pn-bag-root", false); host.Add(root);
        var font = Resources.Load<Font>("PNFont/Philosopher-Regular"); if (font != null) root.style.unityFontDefinition = FontDefinition.FromFont(font);
        catcher = Box("bag-catcher", "pn-bag-fill", true); root.Add(catcher);
        catcher.RegisterCallback<PointerDownEvent>(e => { if (e.button == 1) DropHeld(); e.StopPropagation(); });
        screen = Box("bag-screen", "pn-bag-fill", false); root.Add(screen);
        var column = Box("bag-column", "pn-bag-column", false); screen.Add(column);
        chestGrid = Box("bag-chest", "pn-bag-grid", false); column.Add(chestGrid);
        socketGrid = Box("bag-sockets", "pn-bag-grid", false); column.Add(socketGrid);
        progress = Box("bag-progress", "pn-bag-progress", false); column.Add(progress);
        progressFill = Box("bag-progress-fill", "pn-bag-progress-fill", false); progress.Add(progressFill);
        craftColumn = Box("bag-craft", "pn-bag-craft", false); screen.Add(craftColumn);
        var middle = Box("bag-middle", "pn-bag-middle", false); column.Add(middle);
        var main = Box("bag-main", "pn-bag-main", false); middle.Add(main);
        wornColumn = Box("bag-worn", "pn-bag-worn", false); main.Add(wornColumn);
        bagGrid = Box("bag-grid", "pn-bag-grid", false); main.Add(bagGrid);
        details = Box("bag-details", "pn-bag-details", false); main.Add(details);
        detailIcon = new PNItemIcon(); detailIcon.AddToClassList("pn-bag-detail-icon"); details.Add(detailIcon);
        detailName = Text("pn-bag-detail-name"); details.Add(detailName);
        detailText = Text("pn-bag-detail-text"); details.Add(detailText);
        var buttons = Box("bag-detail-buttons", "pn-bag-buttons", false); details.Add(buttons);
        panelReason = Text("pn-bag-reason"); panelReason.name = "bag-reason"; panelReason.style.display = DisplayStyle.None;
        useButton = Choice("bag-use", "pn-bag-choice", UseLooked); buttons.Add(useButton);
        upgradeButton = Choice("bag-upgrade", "pn-bag-choice", UpgradeLooked); buttons.Add(upgradeButton);
        splitButton = Choice("bag-split", "pn-bag-choice", SplitLooked); buttons.Add(splitButton);
        dropButton = Choice("bag-drop", "pn-bag-choice", DropLooked); buttons.Add(dropButton);
        bar = Box("quick-bar", "pn-quick-bar", false); root.Add(bar);
        pageButton = Choice("quick-page", "pn-quick-round", () => PageIndex = 1 - PageIndex);
        pageButton.Add(new PNGlyphMark(PNGlyphMark.Mark.Page)); bar.Add(pageButton);
        for (int i = 0; i < Quick; i++) { var slot = Make(Where.Bag, i, true); barSlots.Add(slot); bar.Add(slot.Root); }
        bagButton = Choice("quick-bag", "pn-quick-round", Toggle);
        var glyph = new PNItemIcon(); glyph.AddToClassList("pn-quick-bag-icon"); glyph.Show(EveId.Parse("project_n:ui_bag"), null); bagButton.Add(glyph);
        bar.Add(bagButton);
        closeButton = Choice("bag-close", "pn-quick-round", Close); closeButton.AddToClassList("pn-bag-close"); closeButton.Add(new PNGlyphMark(PNGlyphMark.Mark.Close)); screen.Add(closeButton);
        details.Add(panelReason);
        reason = Text("pn-place-reason"); reason.name = "place-reason"; root.Add(reason);
        ring = new PNShapeRing(); root.Add(ring);
        cursor = new PNItemIcon(); cursor.AddToClassList("pn-bag-cursor"); root.Add(cursor);
        cursorCount = Text("pn-slot-count"); cursor.Add(cursorCount);
        root.style.display = DisplayStyle.None;
    }

    private static VisualElement Box(string name, string css, bool picks)
    {
        var e = new VisualElement { name = name, pickingMode = picks ? PickingMode.Position : PickingMode.Ignore }; e.AddToClassList(css); return e;
    }
    private static Label Text(string css) { var l = new Label { pickingMode = PickingMode.Ignore }; l.AddToClassList(css); return l; }
    // Never focusable: a pad's South is also the UI's Submit.
    private static Button Choice(string name, string css, Action clicked)
    {
        var b = new Button(clicked) { name = name, focusable = false }; b.AddToClassList(css); return b;
    }

    private Slot Make(Where where, int index, bool onBar)
    {
        var slot = new Slot { Where = where, Index = index, Root = Box((onBar ? "quick-" : where.ToString().ToLowerInvariant() + "-") + index, "pn-slot", true) };
        slot.Icon = new PNItemIcon(); slot.Icon.AddToClassList("pn-slot-icon"); slot.Root.Add(slot.Icon);
        slot.Count = Text("pn-slot-count"); slot.Root.Add(slot.Count);
        slot.Number = Text("pn-slot-number"); slot.Root.Add(slot.Number);
        slot.Mark = Text("pn-slot-mark"); slot.Root.Add(slot.Mark);
        if (onBar) { slot.Wait = Text("pn-slot-wait"); slot.Root.Add(slot.Wait); }
        if (onBar) slot.Number.text = ((index + 1) % 10).ToString();
        slot.Root.RegisterCallback<PointerDownEvent>(e =>
        {
            // The keyboard itself is asked too: a pointer event does not always carry the held keys.
            var keyboard = Keyboard.current;
            Press(slot.Where, slot.Index, onBar, e.button, e.shiftKey || keyboard != null && keyboard.shiftKey.isPressed, e.ctrlKey || keyboard != null && keyboard.ctrlKey.isPressed); e.StopPropagation(); });
        slot.Root.RegisterCallback<PointerEnterEvent>(e => { if (!phone && IsOpen) looked = (slot.Where, slot.Index); });
        return slot;
    }

    // ---- the frame ----
    internal void Refresh(PNStat player)
    {
        if (disposed) return;
        game = PNGameBootstrap.Runtime != null ? PNGameBootstrap.Runtime.GetComponent<PNGameSession>() : null;
        actor = EveRegistrySession.IsReady ? PNLocalWorldContext.Current?.Actor : null;
        var world = actor != null && actor.IsReady ? actor.LoadContext.Identity.World : null;
        bag = worn = chest = null;
        if (game != null && game.Containers != null && game.Sync != null && world != null && player != null)
        {
            string me = PNPlayerProfileService.PlayerId;
            bagKey = PNContainerService.BagOf(me, world); wornKey = PNItemUseService.EquipmentOf(me, world);
            bag = game.Containers.Find(bagKey); worn = game.Containers.Find(wornKey);
        }
        bool dead = player != null && PNVitals.TryRead(player, PNContentIds.Health, out _, out _, out var isDead) && isDead;
        // A control layout may take the bag away (carrying something, IT6).
        bool taken = owner.Controls != null && owner.Controls.Layout != null && !owner.Controls.Layout.Items;
        bool usable = bag != null && worn != null && !dead && !taken && !owner.MenuOpen && !owner.TestExpanded;
        phone = PNMobilePlatform.IsMobile(PNMobilePlatform.UsesSimulatedScreen) || owner.ShowMobileControls;
        var skill = actor != null ? actor.GetComponent<PNPlayerSkill>() : null;
        if (!usable)
        {
            if (IsOpen) Close();
            if (skill != null) { skill.AimPoint = null; skill.PointerTaken = false; }
            root.style.display = DisplayStyle.None; hand.Hide(); ToolAim.Hide(); ring.Close(); padLock.Tick(); return;
        }
        root.style.display = DisplayStyle.Flex;
        chest = game.Containers.Opened(owner.LocalOwnerId).FirstOrDefault();
        if (chest == null) chestKey = default;
        else if (!chestKey.Equals(chest.Key)) { chestKey = chest.Key; if (!IsOpen) Open(); signature = ""; }
        socketType = SocketsOf(chest);
        if (!ReferenceEquals(skill, choosing)) { choosing = skill; seenChoice = skill?.Choice.Refusals ?? 0; }
        ReadInput(world, skill);
        Crafting(world);
        if (skill != null)
        {
            // A click on the bag or on a button is not a swing of what is held.
            skill.PointerTaken = IsOpen || !phone && !pad && Mouse.current != null && OverUi(Mouse.current.position.ReadValue());
        }
        ToolAim.Update(actor, skill != null && !skill.PointerTaken && InputAllowed && (Application.isFocused || IgnoreFocus), Swinging(skill));
        Prompts();
        Redraw();
        Recovery();
        padLock.Tick();
    }

    // A hand button that has something to do is down, whatever device it is on (TW6): what the press began on counts for as long as it is held.
    private static bool Swinging(PNPlayerSkill skill)
    {
        if (skill is PNSandboxSkill hand) foreach (var slot in hand.Slots) if (hand.HasWork(slot) && hand.ActionOf(slot) is InputAction action && action.IsPressed()) return true;
        return false;
    }

    private bool InputAllowed => Time.timeScale > 0f && actor != null && PNLocalPlayerInput.Allows(actor);

    private void ReadInput(EveWorldContext world, PNPlayerSkill skill)
    {
        var gamepad = Gamepad.current;
        if (gamepad != null && (gamepad.leftStick.ReadValue().sqrMagnitude > .09f || gamepad.buttonSouth.isPressed || gamepad.buttonEast.isPressed || gamepad.selectButton.isPressed || gamepad.leftShoulder.isPressed || gamepad.rightShoulder.isPressed
            || gamepad.rightStick.ReadValue().sqrMagnitude > .09f || gamepad.leftTrigger.isPressed || gamepad.buttonWest.isPressed || gamepad.buttonNorth.isPressed || gamepad.rightTrigger.isPressed || gamepad.dpad.ReadValue().sqrMagnitude > 0f)) pad = true;
        else if (Keyboard.current != null && Keyboard.current.anyKey.isPressed || Mouse.current != null && Mouse.current.leftButton.isPressed) pad = false;
        if (phone) pad = false;
        if (skill != null) { skill.AimPoint = null; skill.Choice.Free = PNItemInput.Shift; }
        if (!(Application.isFocused || IgnoreFocus)) { Hold(world); hand.Hide(); return; }
        if (input.Bag.WasPressedThisFrame()) Toggle();
        else if (IsOpen && input.Close.WasPressedThisFrame()) Close();
        int digit = input.Digit(); if (digit >= 0) Pick(digit);
        int wheel = IsOpen ? 0 : input.Wheel();
        if (wheel != 0) Pick((Selected + wheel + Quick) % Quick);
        if (input.PadPrevious.WasPressedThisFrame()) Pick((Selected + Quick - 1) % Quick);
        if (input.PadNext.WasPressedThisFrame()) Pick((Selected + 1) % Quick);
        Hold(world);
        if (IsOpen)
        {
            if (input.Sort.WasPressedThisFrame()) Sort();
            if (pad && gamepad != null) Walk(gamepad);
            // A pad's sticks and buttons belong to the screen while it is open; a mouse and keyboard keep walking.
            if (pad) padLock.Acquire(); else padLock.Release();
            hand.Hide(); ring.Close();
            return;
        }
        padLock.Release();
        var entry = EntryAt(Where.Bag, Selected);
        Vector2? mouse = !phone && !pad && Mouse.current != null ? Mouse.current.position.ReadValue() : (Vector2?)null;
        var touch = phone && InputAllowed ? owner.Touch : null;
        var stick = touch != null ? touch.Pull : pad && gamepad != null && InputAllowed ? gamepad.rightStick.ReadValue() : Vector2.zero; bool ringing = skill != null && skill.Choice.Ring != null;
        aimPoint = mouse.HasValue ? GroundPoint(mouse.Value) : ringing ? aimPoint : Pulled(entry, skill, stick, touch);
        if (skill == null) { hand.Hide(); return; }
        // Where the hand's buttons act, from now to the next frame: the preview shows that very spot.
        skill.AimPoint = aimPoint; skill.AimRise = aimRise;
        // R and T beside the hand buttons that turn and restyle (E and Q): the same choices.
        if (InputAllowed && !phone)
        {
            if (input.Turn.WasPressedThisFrame()) PNHandPlacing.Turn(skill);
            if (input.Style.WasPressedThisFrame()) PNHandPlacing.NextStyle(skill);
        }
        if (Ringing(skill, mouse, stick)) return;
        hand.Update(skill);
        if (InputAllowed && input.PadDrop.WasPressedThisFrame()) Throw(Selected, 1);
    }
    // What is held follows the selected quick slot (plan 0.21): the host is told once per change or world.
    private void Hold(EveWorldContext world) => game.HeldItems?.SelectLocal(Selected, world, game.Sync);

    // The shape ring while its button is held: around the pointer (a pad: around the cell, the stick points). True while it is open.
    private bool Ringing(PNPlayerSkill skill, Vector2? mouse, Vector2 stick)
    {
        var shapes = skill.Choice.Ring;
        if (shapes == null) { if (ring.Shown) ring.Close(); return false; }
        if (!ring.Shown)
        {
            var content = PNGridMapContent.Of(skill.GetComponent<EveEntityLoader>().LoadContext.Registry); var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
            var beside = camera == null ? Vector3.zero : camera.WorldToScreenPoint(hand.PreviewPoint ?? skill.transform.position);
            ring.Open(shapes.Select(c => (c.Shape == PNItemPlacing.AutomaticShape ? null : content.Shape(c.Shape), c.Variant)), skill.Choice.RingCurrent, ToPanel(mouse ?? new Vector2(beside.x, beside.y)));
        }
        if (mouse.HasValue) ring.Point(ToPanel(mouse.Value)); else ring.Point(ring.Centre + new Vector2(stick.x, -stick.y) * ring.Radius);
        skill.Choice.Picked = ring.Lit;
        return true;
    }
    private Vector2 ToPanel(Vector2 screen)
        => root.panel == null ? screen : RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));

    // Where a pull (a pad's stick, a phone's button) or a finger on the scene points, by the aim the held item's button declares; what is placed is chosen cell by cell.
    private readonly PNHandPointer pointer = new PNHandPointer();
    private EveId pointedItem;
    // A finger pointed in the last frame: once it lifts, the spot it left stands still while its press is on the way.
    private bool fingered;
    private Vector3? Pulled(PNItemEntry entry, PNPlayerSkill skill, Vector2 pull, PNMobileControls touch)
    {
        var rise = aimRise; aimRise = Vector2.zero;
        var item = entry?.Identity ?? default; if (item != pointedItem) { pointedItem = item; pointer.Forget(); }
        if (actor == null || skill == null) { pointer.Forget(); fingered = false; return null; }
        var aim = PNHandAim.None; float reach = 0f; bool cells = false; var placing = PNHandPlacing.PlacePart(entry);
        if (skill is PNSandboxSkill body && body.Hold != null)
        {
            var buttons = body.Hold.Moveset.Buttons;
            // On a phone the finger says which button aims; elsewhere the one that is pressed does.
            var pulled = touch != null && touch.PulledSlot.IsValid ? body.Hold.Moveset.ButtonFor(touch.PulledSlot) : null; if (pulled != null && pulled.Aim == PNHandAim.None) pulled = null;
            foreach (var button in buttons)
            {
                cells |= button.Aim == PNHandAim.Cell;
                if (pulled != null ? !ReferenceEquals(button, pulled) : button.Aim == PNHandAim.None || aim != PNHandAim.None && body.ActionOf(button.Slot)?.IsPressed() != true) continue;
                aim = button.Aim; reach = placing != null ? PNHandPlacing.ReachOf(placing) : body.BindingProfile(button.Profile).Data?["reach"]?.Value<float>() ?? 3f;
            }
            if (pulled == null) pull = touch != null ? Vector2.zero : pull;
        }
        // What works on places keeps the one a finger chose; a sword only strikes where the finger is.
        bool works = entry != null && entry.PartsOf<PNToolItemPart>().Any();
        if (touch != null)
        {
            var finger = touch.ScenePoint; bool still = finger.HasValue && touch.SceneLifted && fingered; fingered = finger.HasValue;
            if (still) { aimRise = rise; return aimPoint; }
            if (finger.HasValue || touch.Picked.HasValue)
            {
                var at = GroundPoint(ToScreen(finger ?? touch.Picked.Value));
                if (at.HasValue && (cells || works)) pointer.Choose(at.Value, aimRise);
                if (finger.HasValue) return at;
            }
        }
        var speeds = touch != null ? (PNTouchTuning.SlowSpeed, PNTouchTuning.FastSpeed) : (PNHandPointer.SlowSpeed, PNHandPointer.FastSpeed);
        var point = pointer.Point(actor.transform.position, PNHandPlacing.Front(skill), aim, pull, reach, Time.unscaledDeltaTime, works, cells, speeds.Item1, speeds.Item2);
        aimRise = point.HasValue && point == pointer.Chosen ? pointer.Rise : Vector2.zero;
        return point;
    }
    private Vector2 ToScreen(Vector2 onPanel)
    {
        if (root.panel == null) return onPanel;
        Vector2 zero = RuntimePanelUtils.ScreenToPanel(root.panel, Vector2.zero), far = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(Screen.width, Screen.height)), span = far - zero;
        return new Vector2((onPanel.x - zero.x) / span.x * Screen.width, Screen.height - (onPanel.y - zero.y) / span.y * Screen.height);
    }
    // Where the player points on the ground plane through the player's feet (the aim of what is held), or null.
    private Vector3? aimPoint;
    private Vector2 aimRise;
    private Vector3? GroundPoint(Vector2 screen)
    {
        var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main; if (camera == null || actor == null) return null;
        var ray = camera.ScreenPointToRay(screen);
        aimRise = Mathf.Abs(ray.direction.y) < .01f ? Vector2.zero : new Vector2(ray.direction.x, ray.direction.z) / ray.direction.y;
        return new Plane(Vector3.up, actor.transform.position).Raycast(ray, out float distance) ? ray.GetPoint(distance) : (Vector3?)null;
    }

    private bool OverUi(Vector2 screenPosition) => owner.OverUi(screenPosition);

    private void Walk(Gamepad gamepad)
    {
        int dx = gamepad.dpad.right.wasPressedThisFrame ? 1 : gamepad.dpad.left.wasPressedThisFrame ? -1 : 0;
        int dy = gamepad.dpad.down.wasPressedThisFrame ? 1 : gamepad.dpad.up.wasPressedThisFrame ? -1 : 0;
        if (dx != 0 || dy != 0) Step(dx, dy);
        looked = focus;
        if (gamepad.buttonSouth.wasPressedThisFrame) TakeOrPut(focus.Where, focus.Index);
        if (gamepad.buttonWest.wasPressedThisFrame) Split(focus.Where, focus.Index);
        if (gamepad.buttonNorth.wasPressedThisFrame) UseLooked();
        if (input.PadThrow.WasPressedThisFrame() && focus.Where == Where.Bag) Throw(focus.Index, 1);
    }
    // The screen as rows: the chest rows, then the bag rows with the quick bar last; the worn column stands at the left.
    private void Step(int dx, int dy)
    {
        var rows = new List<(Where Where, int First, int Count)>();
        if (chest != null) for (int i = 0; i < chest.Count; i += Columns) rows.Add((Where.Chest, i, Math.Min(Columns, chest.Count - i)));
        if (socketType != null) rows.Add((Where.Socket, 0, socketType.Slots));
        int chestRows = rows.Count;
        for (int i = Quick; i < bag.Count; i += Columns) rows.Add((Where.Bag, i, Math.Min(Columns, bag.Count - i)));
        rows.Add((Where.Bag, 0, Quick));
        if (focus.Where == Where.Worn)
        {
            if (dx > 0) focus = (Where.Bag, Math.Min(bag.Count - 1, Quick + focus.Index * Columns));
            else focus = (Where.Worn, Mathf.Clamp(focus.Index + dy, 0, worn.Count - 1));
            return;
        }
        int row = rows.FindIndex(r => r.Where == focus.Where && focus.Index >= r.First && focus.Index < r.First + r.Count);
        if (row < 0) { focus = (Where.Bag, 0); return; }
        int column = focus.Index - rows[row].First;
        if (dx < 0 && column == 0) { focus = (Where.Worn, Mathf.Clamp(row - chestRows, 0, worn.Count - 1)); return; }
        row = Mathf.Clamp(row + dy, 0, rows.Count - 1);
        column = Mathf.Clamp(column + dx, 0, rows[row].Count - 1);
        focus = (rows[row].Where, rows[row].First + column);
    }

    // ---- actions ----
    internal void Toggle() { if (IsOpen) Close(); else Open(); }
    internal void Open()
    {
        if (IsOpen || bag == null) return;
        IsOpen = true; held = null; looked = (Where.Bag, Selected); focus = (Where.Bag, Selected);
        owner.ResetMobileInput(); signature = "";
    }
    internal void Close()
    {
        if (!IsOpen) return;
        IsOpen = false; held = null; looked = null; lookedRecipe = null; holding = null; padLock.Release();
        if (chestKey.IsValid && game != null && game.Sync != null)
            game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.CloseCommand, new JObject { ["type"] = chestKey.Type.ToString(), ["owner"] = chestKey.Owner });
        signature = "";
    }
    internal void Pick(int slot) { if (slot >= 0 && slot < Quick) { Selected = slot; PageIndex = slot / Page; } }

    // The words near the pointer (PL5): the last refusal, the host's or this machine's own, for 2 s; else the preview's reason while placing.
    private void Prompts()
    {
        var log = PNRefusals.Of(actor);
        if (!ReferenceEquals(actor, refusalActor)) { refusalActor = actor; seenRefusal = log?.Sequence ?? 0; hostReason = hostSource = null; }
        if (log != null && log.Sequence > seenRefusal)
        {
            seenRefusal = log.Sequence;
            var latest = log.Latest; if (latest.HasValue) { hostReason = latest.Value.Code; hostArgs = latest.Value.Args; hostSource = latest.Value.Source; hostReasonUntil = Time.unscaledTime + HostReasonSeconds; }
        }
        if (choosing != null && choosing.Choice.Refusals != seenChoice)
        {
            // A press that found nothing to do: a short blink of the bar, and its words when it has some.
            seenChoice = choosing.Choice.Refusals; refused = Time.unscaledTime;
            if (choosing.Choice.Refused != null) { hostReason = choosing.Choice.Refused; hostArgs = null; hostSource = PNRefusals.ItemUseSource.ToString(); hostReasonUntil = Time.unscaledTime + HostReasonSeconds; }
        }
        bool hostFresh = hostReason != null && Time.unscaledTime < hostReasonUntil;
        bool inPanel = hostFresh && IsOpen && hostSource != PNRefusals.ItemUseSource.ToString();
        PanelReasonShown = inPanel ? hostReason : null;
        if (inPanel) { panelReason.text = ReasonText(hostReason, hostArgs); panelReason.style.display = DisplayStyle.Flex; panelReason.style.visibility = Visibility.Visible; }
        else panelReason.style.display = DisplayStyle.None;
        string code = hostFresh && !inPanel ? hostReason : !IsOpen ? hand.Reason : null;
        ReasonShown = code;
        Vector2? screen = null;
        var mouse = Mouse.current;
        if (!phone && !pad && mouse != null) screen = mouse.position.ReadValue();
        else if ((hand.PreviewPoint ?? ToolAim.Point ?? (code != null && actor != null ? actor.transform.position : (Vector3?)null)) is Vector3 beside)
        {
            var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
            if (camera != null) { var p = camera.WorldToScreenPoint(beside); if (p.z > 0) screen = new Vector2(p.x, p.y); }
        }
        var panel = root.panel;
        Vector2? at = screen.HasValue && panel != null ? root.WorldToLocal(RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screen.Value.x, Screen.height - screen.Value.y))) : (Vector2?)null;
        if (code != null && at.HasValue)
        {
            reason.text = ReasonText(code, hostFresh && !inPanel ? hostArgs : null); reason.style.display = DisplayStyle.Flex;
            reason.style.left = at.Value.x + 18; reason.style.top = at.Value.y + 14;
        }
        else reason.style.display = DisplayStyle.None;
    }
    // A reason code's words; a code without words shows the general one and is reported once.
    private static readonly HashSet<string> wordless = new HashSet<string>();
    internal static string ReasonText(string code, IReadOnlyList<string> args = null)
    {
        const string none = "\u0001";
        // The tool a thing wants, by its name (TW3); a work type without a name keeps the general words.
        if (code == PNRefusalCodes.NeedsTool && args != null && args.Count > 0 && EveId.TryParse(args[0], out var type))
        {
            var tool = PNLocalization.ContentText(type.ToString(), "work_type", "name", none);
            if (tool != none) return PNLocalization.Text(code + "_named", new Dictionary<string, object> { ["tool"] = tool }, PNLocalization.Text(code, null, "×"));
        }
        var text = PNLocalization.Text(code, null, none);
        if (text != none) return text;
        if (wordless.Add(code)) Debug.LogWarning("Refusal " + code + " has no text; the general one is shown.");
        return PNLocalization.Text(PNRefusalCodes.Refused, null, "×");
    }

    private void Press(Where where, int index, bool onBar, int button, bool shift, bool ctrl)
    {
        if (!IsOpen)
        {
            if (!onBar || button != 0) return;
            Pick(index); return;
        }
        looked = (where, index); focus = (where, index);
        if (button == 1)
        {
            if (shift && where == Where.Bag) { var s = StackAt(where, index); if (s != null) Throw(index, ctrl ? 1 : s.Count); held = null; }
            else if (held == null) Split(where, index);
            return;
        }
        if (button != 0) return;
        if (shift) { Across(where, index); return; }
        TakeOrPut(where, index);
    }

    private PNContainer Container(Where where) => where == Where.Bag ? bag : where == Where.Worn ? worn : where == Where.Chest ? chest : null;
    private PNContainerKey KeyOf(Where where) => where == Where.Bag ? bagKey : where == Where.Worn ? wornKey : chestKey;
    private PNItemStack StackAt(Where where, int index)
    {
        if (where == Where.Socket) return socketType != null && chest != null && chest.Count > 0 && index >= 0 && index < socketType.Slots ? PNSockets.At(chest[0], socketType.Id, index) : null;
        var c = Container(where); return c != null && index >= 0 && index < c.Count ? c[index] : null;
    }
    // The socket type of the item lying in an open hold station (IT8), when that item's sockets are filled there.
    private PNContainerTypeDefinition SocketsOf(PNContainer open)
    {
        if (open == null || open.Count < 1 || open[0] == null || game == null) return null;
        var hub = game.Session.Registry;
        var station = hub.Stations().Snapshot().Values.FirstOrDefault(s => s.Mode == PNStationMode.Hold && s.Container.HasValue && hub.ContainerTypes().ResolveIdentity(s.Container.Value) == open.Type.Id);
        if (station == null || !PNItemCatalog.Of(hub).TryGet(open[0].Item, out var entry)) return null;
        var part = entry.PartsOf<PNSocketsItemPart>().FirstOrDefault(p => hub.Stations().ResolveIdentity(p.Station) == station.Id);
        return part == null ? null : hub.ContainerTypes().GetEffective(hub.ContainerTypes().ResolveIdentity(part.Container));
    }
    private void SendSocket(int socket, int? gem)
    {
        var payload = new JObject { ["socket"] = socket }; if (gem.HasValue) payload["gem"] = gem.Value;
        game.Sync.Send(PNSyncTarget.Session, PNForgeIds.SocketCommand, payload);
    }
    private PNItemEntry EntryAt(Where where, int index)
    {
        var stack = StackAt(where, index);
        return stack != null && PNItemCatalog.Of(game.Session.Registry).TryGet(stack.Item, out var entry) ? entry : null;
    }

    private void Send(params PNItemOp[] ops)
    {
        try { game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand, PNContainerCommand.Payload(ops, k => game.Containers.Find(k)?.Version ?? 0)); }
        catch (ArgumentException error) { Debug.LogWarning(error.Message); }
    }
    private void TakeOrPut(Where where, int index)
    {
        // A socket is never held: pressing it takes its gem out, putting a gem from the bag on it sockets that gem.
        if (where == Where.Socket)
        {
            var carried = held; held = null;
            if (carried == null) { if (StackAt(where, index) != null) SendSocket(index, null); }
            else if (carried.Value.Where == Where.Bag && StackAt(Where.Bag, carried.Value.Index) != null && StackAt(where, index) == null) SendSocket(index, carried.Value.Index);
            return;
        }
        if (held.HasValue && held.Value.Where == Where.Socket) held = null;
        if (held == null)
        {
            var stack = StackAt(where, index); if (stack != null) held = (where, index, stack.Count);
            return;
        }
        var from = held.Value; held = null;
        if (from.Where == where && from.Index == index) return;
        var source = StackAt(from.Where, from.Index); if (source == null) return;
        Send(new PNItemMove(KeyOf(from.Where), from.Index, KeyOf(where), index, Math.Min(from.Count, source.Count)));
    }
    private void Split(Where where, int index)
    {
        var stack = StackAt(where, index); if (stack != null) held = (where, index, (stack.Count + 1) / 2);
    }
    // Shift + click: between the bag and the chest; without a chest, equipment on and off, or between the quick bar and the rest.
    private void Across(Where where, int index)
    {
        var stack = StackAt(where, index); if (stack == null) return;
        held = null;
        if (where == Where.Socket) { SendSocket(index, null); return; }
        // A gem goes into the first empty socket of the item in an open socket station.
        if (where == Where.Bag && socketType != null && EntryAt(where, index)?.HasTag(PNForgeIds.GemTag) == true)
        {
            for (int i = 0; i < socketType.Slots; i++) if (StackAt(Where.Socket, i) == null) { SendSocket(i, index); return; }
            return;
        }
        if (where == Where.Chest) { Send(new PNItemQuickMove(chestKey, index, bagKey)); return; }
        if (where == Where.Worn) { Send(new PNItemQuickMove(wornKey, index, bagKey)); return; }
        if (chest != null) { Send(new PNItemQuickMove(bagKey, index, chestKey)); return; }
        var entry = EntryAt(where, index); if (entry == null) return;
        if (entry.PartsOf<PNEquipItemPart>().Any()) { PNItemHand.Use(game, index); return; }
        int first = index < Quick ? Quick : 0, last = index < Quick ? bag.Count : Quick, target = -1;
        for (int i = first; i < last && target < 0; i++) if (bag[i] != null && bag[i].CanStackWith(stack) && bag[i].Count < entry.MaxStack) target = i;
        for (int i = first; i < last && target < 0; i++) if (bag[i] == null) target = i;
        if (target >= 0) Send(new PNItemMove(bagKey, index, bagKey, target, stack.Count));
    }
    private void Throw(int slot, int count)
    {
        if (StackAt(Where.Bag, slot) == null) return;
        game.Sync.Send(PNSyncTarget.Session, PNDropIds.ThrowCommand, new JObject { ["slot"] = slot, ["count"] = count });
    }
    private void DropHeld()
    {
        if (held == null) return;
        var from = held.Value; held = null;
        var stack = StackAt(from.Where, from.Index);
        // Only the bag throws; what is held from a chest or from what is worn stays where it is.
        if (from.Where == Where.Bag && stack != null) Throw(from.Index, Math.Min(from.Count, stack.Count));
    }
    private void Sort()
    {
        held = null;
        game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.SortCommand, new JObject { ["type"] = bagKey.Type.ToString(), ["owner"] = bagKey.Owner, ["from"] = Quick });
    }
    private void UseLooked()
    {
        if (!looked.HasValue) return;
        var (where, index) = looked.Value; held = null;
        var entry = EntryAt(where, index); if (entry == null) return;
        if (where == Where.Worn) Send(new PNItemQuickMove(wornKey, index, bagKey));
        else if (where == Where.Chest) Send(new PNItemQuickMove(chestKey, index, bagKey));
        else if (entry.PartsOf<PNUsableItemPart>().Any() || entry.PartsOf<PNEquipItemPart>().Any()) PNItemHand.Use(game, index);
    }
    private void UpgradeLooked()
    {
        if (!looked.HasValue || looked.Value.Where != Where.Bag || StackAt(Where.Bag, looked.Value.Index) == null) return;
        held = null;
        game.Sync.Send(PNSyncTarget.Session, PNForgeIds.UpgradeCommand, new JObject { ["slot"] = looked.Value.Index });
    }
    private void SplitLooked() { if (looked.HasValue) Split(looked.Value.Where, looked.Value.Index); }
    private void DropLooked()
    {
        if (held != null) { DropHeld(); return; }
        if (!looked.HasValue || looked.Value.Where != Where.Bag) return;
        var stack = StackAt(Where.Bag, looked.Value.Index); if (stack != null) Throw(looked.Value.Index, stack.Count);
    }

    // ---- drawing ----
    private void Redraw()
    {
        Grow(bagSlots, bagGrid, Where.Bag, Quick, bag.Count);
        Grow(wornSlots, wornColumn, Where.Worn, 0, worn.Count);
        Grow(chestSlots, chestGrid, Where.Chest, 0, chest?.Count ?? 0);
        Grow(socketSlots, socketGrid, Where.Socket, 0, socketType?.Slots ?? 0);
        socketGrid.style.display = socketType != null ? DisplayStyle.Flex : DisplayStyle.None;
        screen.style.display = catcher.style.display = IsOpen ? DisplayStyle.Flex : DisplayStyle.None;
        chestGrid.style.display = chest != null ? DisplayStyle.Flex : DisplayStyle.None;
        root.EnableInClassList("pn-bag-phone", phone);
        pageButton.style.display = phone && !IsOpen ? DisplayStyle.Flex : DisplayStyle.None;
        bagButton.style.display = phone ? DisplayStyle.Flex : DisplayStyle.None;
        closeButton.style.display = phone ? DisplayStyle.Flex : DisplayStyle.None;
        // A held stack that changed under the hand is let go.
        if (held.HasValue && (StackAt(held.Value.Where, held.Value.Index) == null)) held = null;
        bool carrying = IsOpen && held.HasValue && !phone && !pad && Mouse.current != null && root.panel != null;
        cursor.style.visibility = carrying ? Visibility.Visible : Visibility.Hidden;
        if (carrying)
        {
            var p = Mouse.current.position.ReadValue();
            var at = root.WorldToLocal(RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(p.x, Screen.height - p.y)));
            cursor.style.left = at.x - 8; cursor.style.top = at.y - 8;
        }
        // A press that could do nothing answers with a short blink of the bar.
        bar.style.opacity = Time.unscaledTime - refused < .12f ? .4f : 1f;
        string key = new StringBuilder().Append(PNLocalization.Revision).Append('|').Append(bag.Version).Append('|').Append(worn.Version).Append('|').Append(chest?.Version ?? 0).Append(chest?.Key.ToString()).Append(socketType?.Id.ToString()).Append(string.Join(",", stationsNear))
            .Append('|').Append(IsOpen).Append(Selected).Append(PageIndex).Append(phone).Append(pad).Append(held).Append(looked).Append(pad ? focus.ToString() : "").ToString();
        if (key == signature) return;
        signature = key;
        foreach (var slot in bagSlots.Concat(wornSlots).Concat(chestSlots).Concat(socketSlots)) Fill(slot, false);
        foreach (var slot in barSlots)
        {
            slot.Root.style.display = !phone || IsOpen || slot.Index / Page == PageIndex ? DisplayStyle.Flex : DisplayStyle.None;
            Fill(slot, true);
        }
        if (carrying)
        {
            var entry = EntryAt(held.Value.Where, held.Value.Index);
            cursor.Show(entry?.Identity ?? StackAt(held.Value.Where, held.Value.Index)?.Item, entry?.Definition, entry == null); cursor.style.visibility = Visibility.Visible;
            cursorCount.text = held.Value.Count > 1 ? held.Value.Count.ToString() : "";
        }
        Details();
    }
    private const float FadedIcon = .35f;
    // The quick bar tells which of several like weapons is ready: one that still recovers is faded and counts its seconds, also while another is in the hand (Docs/SandboxControlsPlan.md 5.6).
    private void Recovery()
    {
        foreach (var slot in barSlots)
        {
            double left = game?.HeldItems == null || held.HasValue && held.Value.Where == slot.Where && held.Value.Index == slot.Index ? 0d : game.HeldItems.RecoversIn(StackAt(slot.Where, slot.Index));
            int seconds = left > 0d ? (int)Math.Ceiling(left) : 0;
            if (seconds == slot.Seconds) continue;
            slot.Seconds = seconds; slot.Wait.text = seconds > 0 ? seconds.ToString() : ""; slot.Icon.style.opacity = seconds > 0 ? FadedIcon : 1f;
        }
    }
    // What the quick bar shows for a slot, in seconds (checks).
    internal int WaitOf(int index) => barSlots[index].Seconds;
    private void Grow(List<Slot> list, VisualElement parent, Where where, int first, int end)
    {
        int want = Math.Max(0, end - first);
        if (list.Count == want) return;
        parent.Clear(); list.Clear(); signature = "";
        for (int i = first; i < end; i++) { var slot = Make(where, i, false); list.Add(slot); parent.Add(slot.Root); }
    }
    private void Fill(Slot slot, bool onBar)
    {
        var entry = EntryAt(slot.Where, slot.Index); var stack = StackAt(slot.Where, slot.Index);
        int count = stack?.Count ?? 0;
        bool taken = held.HasValue && held.Value.Where == slot.Where && held.Value.Index == slot.Index;
        if (taken) count -= held.Value.Count;
        slot.Icon.Show(entry?.Identity ?? stack?.Item, entry?.Definition, entry == null && stack != null);
        slot.Count.text = count > 1 ? count.ToString() : "";
        slot.Icon.style.opacity = taken && count <= 0 || slot.Seconds > 0 ? FadedIcon : 1f;
        slot.Number.style.display = onBar && !phone ? DisplayStyle.Flex : DisplayStyle.None;
        slot.Root.EnableInClassList("pn-slot-selected", onBar && slot.Index == Selected);
        slot.Root.EnableInClassList("pn-slot-held", taken);
        slot.Root.EnableInClassList("pn-slot-focus", IsOpen && pad && focus.Where == slot.Where && focus.Index == slot.Index);
        slot.Root.EnableInClassList("pn-slot-worn", slot.Where == Where.Worn);
        slot.Root.EnableInClassList("pn-slot-socket", slot.Where == Where.Socket);
        // An upgraded item shows its level in the corner (IT8).
        int level = PNUpgrades.Level(stack);
        slot.Mark.text = level > 0 ? "+" + level : "";
    }
    private void Details()
    {
        if (IsOpen && lookedRecipe != null && RecipeDetails(lookedRecipe)) return;
        var at = looked ?? (Where.Bag, Selected);
        var entry = IsOpen ? EntryAt(at.Where, at.Index) : null;
        var strange = IsOpen && entry == null ? StackAt(at.Where, at.Index) : null;
        details.style.visibility = entry == null && strange == null ? Visibility.Hidden : Visibility.Visible;
        if (strange != null)
        {
            // Kept as it is until content that knows it is loaded again; nothing can be done with it here.
            detailIcon.Show(strange.Item, null, true);
            detailName.text = PNLocalization.Text("project_n:refusal.unknown_item"); detailText.text = strange.Item.ToString();
            upgradeButton.style.display = useButton.style.display = splitButton.style.display = dropButton.style.display = DisplayStyle.None;
            return;
        }
        if (entry == null) return;
        detailIcon.Show(entry.Identity, entry.Definition);
        var stack = StackAt(at.Where, at.Index);
        int level = PNUpgrades.Level(stack);
        detailName.text = PNLocalization.Text(entry.Definition.NameKey) + (level > 0 ? " +" + level : "");
        var text = new StringBuilder(PNLocalization.Text(entry.Definition.TextKey));
        ForgeDetails(entry, stack, at, text, out bool canUpgrade, out bool affordable);
        detailText.text = text.ToString();
        upgradeButton.style.display = canUpgrade ? DisplayStyle.Flex : DisplayStyle.None;
        upgradeButton.text = PNLocalization.Text("project_n:ui.bag.upgrade");
        upgradeButton.style.opacity = affordable ? 1f : .45f;
        string use = at.Where == Where.Worn ? "project_n:ui.bag.take_off" : at.Where == Where.Chest ? "project_n:ui.bag.take"
            : entry.PartsOf<PNEquipItemPart>().Any() ? "project_n:ui.bag.wear" : entry.PartsOf<PNUsableItemPart>().Any() ? "project_n:ui.bag.use" : null;
        useButton.style.display = use == null ? DisplayStyle.None : DisplayStyle.Flex;
        if (use != null) useButton.text = PNLocalization.Text(use);
        // A mouse has its own buttons for splitting and dropping; a finger needs them here.
        splitButton.style.display = phone && StackAt(at.Where, at.Index)?.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
        dropButton.style.display = phone && at.Where == Where.Bag ? DisplayStyle.Flex : DisplayStyle.None;
        splitButton.text = PNLocalization.Text("project_n:ui.bag.split");
        dropButton.text = PNLocalization.Text("project_n:ui.bag.drop");
    }

    // ---- upgrading and sockets (IT8) ----
    // The sockets of the item, and the price of its next level when an anvil is near and it lies in the bag.
    private void ForgeDetails(PNItemEntry entry, PNItemStack stack, (Where Where, int Index) at, StringBuilder text, out bool canUpgrade, out bool affordable)
    {
        canUpgrade = affordable = false;
        var hub = game.Session.Registry; var catalog = PNItemCatalog.Of(hub);
        foreach (var sockets in entry.PartsOf<PNSocketsItemPart>())
        {
            if (!hub.ContainerTypes().TryGet(sockets.Container, out _)) continue;
            var type = hub.ContainerTypes().GetEffective(hub.ContainerTypes().ResolveIdentity(sockets.Container));
            var names = new List<string>();
            for (int i = 0; i < type.Slots; i++)
            {
                var gem = PNSockets.At(stack, type.Id, i);
                names.Add(gem != null && catalog.TryGet(gem.Item, out var g) ? PNLocalization.Text(g.Definition.NameKey) : PNLocalization.Text("project_n:ui.bag.socket_empty"));
            }
            text.Append('\n').Append(PNLocalization.Text("project_n:ui.bag.sockets")).Append(' ').Append(string.Join(", ", names));
        }
        var rule = PNUpgrades.RuleFor(hub, entry);
        if (rule == null || at.Where != Where.Bag || !stationsNear.Contains(hub.Stations().ResolveIdentity(rule.Station))) return;
        int next = PNUpgrades.Level(stack) + 1;
        if (next > rule.MaxLevel) { text.Append('\n').Append(PNLocalization.Text("project_n:ui.bag.max_level")); return; }
        canUpgrade = stack != null && stack.Count == 1;
        var price = PNUpgrades.Price(rule, next);
        text.Append('\n').Append(PNLocalization.Text("project_n:ui.bag.upgrade_to").Replace("{0}", next.ToString()));
        foreach (var input in price)
        {
            string name = input.Item.HasValue && catalog.TryGet(input.Item.Value, out var e) ? PNLocalization.Text(e.Definition.NameKey) : PNLocalization.Text(input.Tag.Value.Namespace + ":item_tag." + input.Tag.Value.Path + ".name");
            text.Append("  ").Append(name).Append(' ').Append(PNCraft.Have(hub, input, craftSources)).Append('/').Append(input.Count);
        }
        affordable = canUpgrade && PNCraft.Enough(hub, price, 1, craftSources);
    }

    // ---- crafting (IT7) ----
    // The recipes stand under the character HUD of the same corner: it begins at 24, portrait and bar end 59 below that, the Buff rows start 24 below it (.player-hud, .hud-buffs); a phone draws it bigger.
    internal static float CraftTop(float buffsHeight, float scale = 1f) => Math.Max(24f + 76f * scale, 24f + (24f + buffsHeight) * scale + 14f);
    private float craftTopShown = -1;
    private void Crafting(EveWorldContext world)
    {
        var craft = game.Crafting; var hub = game.Session.Registry;
        // An answer came (the bag changed) or it is taking too long: what was promised is counted from the bag again.
        DropAnswered();
        craftSources.Clear(); craftSources.Add(bag);
        var stations = new HashSet<EveId>();
        if (craft != null && actor != null && world != null)
        {
            foreach (var key in craft.ChestsNear(world, actor.transform.position)) { var c = game.Containers.Find(key); if (c != null) craftSources.Add(c); }
            stations = craft.StationsNear(world, actor.transform.position);
        }
        stationsNear = stations;
        var sb = new StringBuilder().Append(IsOpen).Append(phone).Append(PNLocalization.Revision).Append('|');
        foreach (var c in craftSources) sb.Append(c.Key.ToString()).Append(':').Append(c.Version).Append(',');
        foreach (var s in stations.OrderBy(x => x.ToString(), StringComparer.Ordinal)) sb.Append(s.ToString()).Append(',');
        foreach (var r in reserved) sb.Append(r.Key.ToString()).Append('=').Append(r.Value).Append(',');
        string key2 = sb.ToString();
        if (key2 != craftSignature)
        {
            craftSignature = key2;
            var book = PNRecipeBook.Of(hub);
            var shown = book.Offered.Where(r =>
            {
                if (!r.Station.HasValue) return true;
                var station = book.StationOf(r);
                return station != null && station.Mode == PNStationMode.Instant && stations.Contains(station.Id);
            }).ToList();
            if (shown.Count != recipeSlots.Count || shown.Where((r, i) => !ReferenceEquals(recipeSlots[i].Recipe, r)).Any())
            {
                craftColumn.Clear(); recipeSlots.Clear();
                foreach (var r in shown) { var slot = MakeRecipe(r); recipeSlots.Add(slot); craftColumn.Add(slot.Root); }
                if (lookedRecipe != null && !shown.Contains(lookedRecipe)) lookedRecipe = null;
            }
            foreach (var slot in recipeSlots)
            {
                slot.Possible = PNCraft.Possible(hub, slot.Recipe, craftSources, PNRecipeLimits.MaxBatch, Reserved);
                var output = slot.Recipe.Outputs[0];
                var entry = PNItemCatalog.Of(hub).TryGet(output.Item, out var found) ? found : null;
                slot.Icon.Show(entry?.Identity, entry?.Definition);
                slot.Count.text = output.Count > 1 ? output.Count.ToString() : "";
                // Missing ingredients dim the recipe; it stays in the list (plan 0.22).
                slot.Root.style.opacity = slot.Possible > 0 ? 1f : .38f;
            }
            signature = "";
        }
        craftColumn.style.display = IsOpen && recipeSlots.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        float craftTop = CraftTop(owner.HudBuffsHeight, owner.TopScale); if (craftTop != craftTopShown) craftColumn.style.top = craftTopShown = craftTop;
        // Holding the button repeats, faster the longer it is held (Terraria's rhythm).
        if (holding != null)
        {
            var pointer = UnityEngine.InputSystem.Pointer.current;
            if (!IsOpen || pointer == null || !pointer.press.isPressed || !recipeSlots.Any(x => ReferenceEquals(x.Recipe, holding))) holding = null;
            else if (Time.unscaledTime >= holdNext)
            {
                holdStep++;
                if (!CraftNow(holding, PNCraft.HoldBatch(holdStep))) holding = null;
                holdNext += (float)PNCraft.HoldWait(holdStep);
                if (holdNext < Time.unscaledTime) holdNext = Time.unscaledTime + (float)PNCraft.FastStep;
            }
        }
        // The bar of an open process station (the furnace).
        float? done = null;
        if (IsOpen && chest != null && craft != null && world != null && PNRecipeBook.Of(hub) != null && hub.Stations().Snapshot().Values.Any(s => s.Mode == PNStationMode.Process && s.Container.HasValue && hub.ContainerTypes().ResolveIdentity(s.Container.Value) == chest.Type.Id))
        {
            int at = chest.Key.Owner.LastIndexOf('@');
            done = craft.Progress(world, at > 0 ? chest.Key.Owner.Substring(0, at) : chest.Key.Owner) ?? 0f;
        }
        progress.style.display = done.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
        if (done.HasValue) progressFill.style.width = Length.Percent(done.Value * 100f);
    }
    private int Reserved(EveId item) => reserved.TryGetValue(item, out var n) ? n : 0;
    // A craft asked in the same frame the answer arrived must not count the answered ingredients twice.
    private void DropAnswered() { if (reserved.Count > 0 && bag != null && (bag.Version != reservedBag || Time.unscaledTime - reservedAt > 1.5f)) reserved.Clear(); }

    private RecipeSlot MakeRecipe(PNRecipeDefinition recipe)
    {
        var slot = new RecipeSlot { Recipe = recipe, Root = Box("recipe-" + recipe.Id.Path, "pn-slot", true) };
        slot.Root.AddToClassList("pn-slot-recipe");
        slot.Icon = new PNItemIcon(); slot.Icon.AddToClassList("pn-slot-icon"); slot.Root.Add(slot.Icon);
        slot.Count = Text("pn-slot-count"); slot.Root.Add(slot.Count);
        slot.Root.RegisterCallback<PointerDownEvent>(e => { if (e.button == 0) PressRecipe(recipe); e.StopPropagation(); });
        slot.Root.RegisterCallback<PointerEnterEvent>(e => { if (!phone && IsOpen) { lookedRecipe = recipe; signature = ""; } });
        slot.Root.RegisterCallback<PointerLeaveEvent>(e => { if (!phone && ReferenceEquals(lookedRecipe, recipe)) { lookedRecipe = null; signature = ""; } });
        return slot;
    }
    // One press makes one; holding goes on (Refresh).
    private void PressRecipe(PNRecipeDefinition recipe)
    {
        if (!IsOpen) return;
        held = null; lookedRecipe = recipe; signature = "";
        if (!CraftNow(recipe, 1)) return;
        holding = recipe; holdStep = 0; holdNext = Time.unscaledTime + (float)PNCraft.HoldWait(0);
    }
    // Asks the host for up to `times` crafts; the ingredients asked for are counted as gone until the bag answers. False when nothing can be made now.
    private bool CraftNow(PNRecipeDefinition recipe, int times)
    {
        var hub = game.Session.Registry;
        DropAnswered();
        int possible = PNCraft.Possible(hub, recipe, craftSources, PNRecipeLimits.MaxBatch, Reserved);
        times = Math.Min(times, possible);
        if (times < 1) { refused = Time.unscaledTime; return false; }
        game.Sync.Send(PNSyncTarget.Session, PNCraftIds.CraftCommand, new JObject { ["recipe"] = recipe.Id.ToString(), ["count"] = times });
        var catalog = PNItemCatalog.Of(hub);
        foreach (var input in recipe.Inputs)
            if (input.Item.HasValue && catalog.TryGet(input.Item.Value, out var entry)) reserved[entry.Identity] = Reserved(entry.Identity) + input.Count * times;
        reservedAt = Time.unscaledTime; reservedBag = bag.Version;
        return true;
    }
    private bool RecipeDetails(PNRecipeDefinition recipe)
    {
        var hub = game.Session.Registry; var catalog = PNItemCatalog.Of(hub);
        if (!catalog.TryGet(recipe.Outputs[0].Item, out var output)) return false;
        details.style.visibility = Visibility.Visible;
        detailIcon.Show(output.Identity, output.Definition);
        detailName.text = PNLocalization.Text(output.Definition.NameKey) + (recipe.Outputs[0].Count > 1 ? " ×" + recipe.Outputs[0].Count : "");
        var text = new StringBuilder();
        foreach (var input in recipe.Inputs)
        {
            string name = input.Item.HasValue && catalog.TryGet(input.Item.Value, out var e) ? PNLocalization.Text(e.Definition.NameKey) : PNLocalization.Text(input.Tag.Value.Namespace + ":item_tag." + input.Tag.Value.Path + ".name");
            text.Append(name).Append("  ").Append(PNCraft.Have(hub, input, craftSources, Reserved)).Append('/').Append(input.Count).Append('\n');
        }
        detailText.text = text.ToString().TrimEnd('\n');
        useButton.style.display = upgradeButton.style.display = splitButton.style.display = dropButton.style.display = DisplayStyle.None;
        return true;
    }

    // For reviews: craft without a pointer; how many of a recipe this screen thinks can be made.
    internal bool CraftRecipe(string recipe, int times = 1) { var r = recipeSlots.FirstOrDefault(x => x.Recipe.Id.ToString() == recipe); return r != null && CraftNow(r.Recipe, times); }
    internal int RecipePossible(string recipe) => recipeSlots.FirstOrDefault(x => x.Recipe.Id.ToString() == recipe)?.Possible ?? -1;
    internal IEnumerable<string> RecipesShown => recipeSlots.Select(x => x.Recipe.Id.ToString());
    internal float ProgressShown => progress.style.display.value == DisplayStyle.Flex ? progressFill.style.width.value.value / 100f : -1f;
    internal bool ReservedAny => reserved.Count > 0;
    // IT8: the sockets shown (-1 when none), whether the upgrade button is shown for the looked slot, and pressing it.
    internal int SocketsShown => socketType != null && socketGrid.style.display.value == DisplayStyle.Flex ? socketSlots.Count : -1;
    internal string SocketGem(int socket) => StackAt(Where.Socket, socket)?.Item.ToString();
    internal bool UpgradeShown => upgradeButton.style.display.value == DisplayStyle.Flex && details.style.visibility.value == Visibility.Visible;
    internal string DetailName => detailName.text;
    internal string DetailText => detailText.text;
    internal void Upgrade(int bagSlot) { looked = (Where.Bag, bagSlot); UpgradeLooked(); }
    internal string MarkOf(int bagSlot) => bagSlots.Concat(barSlots).FirstOrDefault(x => x.Index == bagSlot)?.Mark.text;

    // For reviews: act on a slot without a pointer ("bag", "worn" or "chest").
    private static Where Parse(string where) => (Where)Enum.Parse(typeof(Where), where, true);
    internal void Look(string where, int index) { looked = (Parse(where), index); }
    internal void Click(string where, int index, int button = 0, bool shift = false, bool ctrl = false) => Press(Parse(where), index, false, button, shift, ctrl);
    internal void ClickQuick(int index) => Press(Where.Bag, index, true, 0, false, false);
    internal void ClickOutside() => DropHeld();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; padLock.Abort(); input.Dispose(); hand.Dispose(); ToolAim.Dispose(); root.RemoveFromHierarchy();
    }
}
#endif
