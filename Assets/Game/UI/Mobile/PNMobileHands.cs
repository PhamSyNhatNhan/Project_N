#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.UIElements;

// Every number of the phone's interface that only a hand and an eye can judge (Docs/SandboxControlsPlan.md 7 and 8), in one place: units of the 1280 wide interface, seconds, cells walked per second in metres.
internal static class PNTouchTuning
{
    // A finger that went less far than this only tapped; a pull as long as FullPull counts as full.
    public const float TapTravel = 14f, FullPull = 80f;
    // How long a still finger rests on a button that aims before it counts as held: long enough for a pull to show its direction first.
    public const float AimWait = .1f;
    // The move zone while what is held can be used by touching the scene: its share of the safe area, from the bottom left corner. A tap in it shorter than ZoneTap only chooses the place.
    public const float ZoneWidth = .4f, ZoneHeight = .6f, ZoneTap = .2f;
    // How fast a pulled button moves the chosen place, with a slight pull and with a full one.
    public const float SlowSpeed = 2.5f, FastSpeed = 11f;
    // How much bigger than on a desktop everything along the top edge is drawn, in both modes (PNUiRuntime.TopScale).
    public const float TopScale = 1.4f;
}

// EN: What fingers do with the thing in the hand of a sandbox body (Docs/SandboxControlsPlan.md 7 and 8). Two ways to the same work, both ending as a press of the button's own gamepad control, so skills, prediction
//     and the network know nothing of a phone:
//     - a BUTTON, one per hand button that has a place (`touch`) and something to do. With `aim` None it is down as long as the finger; with Cell a pull only moves the chosen place and a tap uses it; with
//       Direction a pull aims while the button is held, and a skill that knows no holding goes off when the finger lifts (a finger pulled back to where it began takes it back).
//     - the SCENE itself, for the one button of the held item that says how (`touch`: Release, Paint, Hold). One finger only; the others walk and press buttons.
//     This decides what is pressed; WHERE is PNBagView's work, which asks `ScenePoint`, `Picked` and `Pulled` in the same frame, before the press reaches the input. A gesture is given up without acting when
//     the item, the layout or the screen changes under it.
// VI: Ngón tay làm gì với món đang cầm trên điện thoại: qua nút (chạm, kéo) hoặc chạm thẳng vào cảnh. Cả hai đều thành một cú bấm của nút tay cầm ảo, nên chiêu và mạng không biết gì về điện thoại. Lớp này
//     quyết định bấm gì; ngắm vào đâu là việc của PNBagView. Đổi món, đổi bộ điều khiển hay mở menu giữa chừng thì coi như chưa bấm.
internal sealed partial class PNMobileControls
{
    // One finger's press of a hand button's control. What the finger wants is written by the events; the control itself changes once per frame (Pump), so every press lives at least one frame.
    private sealed class HandControl
    {
        public EveId Slot;
        public VisualElement Element;
        public PNMobileVirtualControl Input;
        public PNHudSparkles Sparkles;
        public PNMobileIconView Icon;
        public PNMobileKnob Knob;
        public float NextShimmer, Since;
        public int Pointer = -1, DownFrame, LetGo = -9;
        public Vector2 Start, At;
        public PNHandAim Aim;
        public PNHandTouchMode Touch;
        // `Held`: the button's skill does something with being held down. `Acts`: false for a finger on the scene that only chooses a place.
        public bool Pulling, Held, Acts, Want, Tap, Down;
        public PNHeldGrip Grip;
        public bool Busy => Pointer != -1 || Want || Tap || Down;
        // The input hears of the letting go one frame later, and reads what was pulled then (the ring of shapes takes its pick on release).
        public bool Aims => Busy || Time.frameCount <= LetGo + 1;
        public float Travel => (At - Start).magnitude;
    }

    private readonly List<HandControl> hands = new List<HandControl>();
    private readonly HandControl scene = new HandControl();
    private VisualElement handButtons;
    private IReadOnlyList<PNHandButtonDefinition> builtHands = Array.Empty<PNHandButtonDefinition>();
    private PNSandboxSkill hand;
    private Vector2 zoneStart, zoneAt; private float zoneSince; private bool zoneSmall, sceneUsable;
    private Vector2? picked;

    // ---- what the aim asks (panel positions), this frame ----
    // The finger on the scene; it stays for the frames its press needs after it lifted (`SceneLifted`).
    internal Vector2? ScenePoint => scene.Busy ? scene.At : (Vector2?)null;
    internal bool SceneLifted => scene.Pointer == -1;
    // A quick tap in the move zone, or the end of a finger that only chooses: this place is chosen, for one frame.
    internal Vector2? Picked { get; private set; }
    // The hand button a finger is on and how it is pulled (up is +y; 0 to 1 long, nothing below a tap's travel): invalid while no finger is on one.
    internal EveId PulledSlot { get; private set; }
    internal Vector2 Pull { get; private set; }

    private void CreateHands()
    {
        scene.Element = new VisualElement { name = "mobile-scene" }; scene.Element.style.position = Position.Absolute;
        scene.Element.style.left = 0; scene.Element.style.right = 0; scene.Element.style.top = 0; scene.Element.style.bottom = 0; scene.Element.style.display = DisplayStyle.None;
        // Under everything else of the HUD, not only under the buttons: the interaction list and the other panels take their taps first.
        root.parent.Insert(0, scene.Element);
        scene.Input = transport.AddComponent<PNMobileVirtualControl>(); Listen(scene, BeginScene, EndScene);
        handButtons = new VisualElement { name = "mobile-hand-buttons", pickingMode = PickingMode.Ignore }; handButtons.AddToClassList("mobile-buttons"); safe.Add(handButtons);
        zone.RegisterCallback<PointerDownEvent>(e => { if (movement.Pointer == e.pointerId) { zoneStart = zoneAt = e.position; zoneSince = Time.unscaledTime; } });
        zone.RegisterCallback<PointerMoveEvent>(e => { if (movement.Pointer == e.pointerId) zoneAt = e.position; });
        // Before the stick's own handler forgets the finger.
        zone.RegisterCallback<PointerUpEvent>(e =>
        {
            if (movement.Pointer != e.pointerId || Time.unscaledTime - zoneSince >= PNTouchTuning.ZoneTap || (zoneAt - zoneStart).magnitude > PNTouchTuning.TapTravel) return;
            if (SceneButton() != null && !TakenAway(e.position)) picked = e.position;
        }, TrickleDown.TrickleDown);
    }

    // The row of a session's hand buttons (content: known when the first sandbox body comes).
    private void BuildHands(IReadOnlyList<PNHandButtonDefinition> buttons)
    {
        if (ReferenceEquals(builtHands, buttons) || builtHands.SequenceEqual(buttons)) { builtHands = buttons; return; }
        DropHands(); builtHands = buttons;
        foreach (var button in buttons)
        {
            if (!button.Touch.HasValue) continue;
            var place = button.Touch.Value; var name = "mobile-" + button.Id.Path.Replace('_', '-');
            var element = new VisualElement { name = name }; element.AddToClassList("mobile-button");
            element.style.width = place.Size; element.style.height = place.Size; element.style.left = place.X - place.Size / 2; element.style.top = place.Y - place.Size / 2;
            AddGlow(element); AddOuterRing(element);
            var icon = new PNMobileIconView(); icon.AddToClassList("mobile-button-icon"); element.Add(icon);
            var knob = new PNMobileKnob(element, icon, place.Size);
            handButtons.Add(element);
            var control = new HandControl { Slot = button.Id, Element = element, Icon = icon, Knob = knob, Input = transport.AddComponent<PNMobileVirtualControl>(), Sparkles = new PNHudSparkles(element, name + "-sparkles", 16) };
            Listen(control, BeginButton, EndButton); hands.Add(control);
        }
        ApplyStyle();
    }
    private void DropHands()
    {
        foreach (var control in hands) { GiveUp(control); control.Sparkles.Clear(); control.Element.RemoveFromHierarchy(); PNUiRuntime.Retire(control.Input); }
        hands.Clear(); builtHands = Array.Empty<PNHandButtonDefinition>();
    }
    // The buttons look like those of a roguelite body (user decision 2026-12-23: a dot in a ring read as a second move stick): the pictures and colours the player chose in Settings, and the button that stands
    // where a roguelite button stands wears that one's. A button at a place of its own takes the next picture nobody wears; past the set it keeps the one it declares.
    private void StyleHands(PNMobileIconSetDefinition icons, PNMobilePaletteDefinition palette)
    {
        var worn = hands.Select(x => Array.FindIndex(Places, p => { var at = PlaceOf(x); return p.x == at.X && p.y == at.Y; })).ToArray();
        for (int i = 0; i < hands.Count; i++)
        {
            if (worn[i] < 0) worn[i] = Enumerable.Range(0, icons.Icons.Count).Where(n => !worn.Contains(n)).DefaultIfEmpty(-1).First();
            hands[i].Icon.Set(worn[i] >= 0 ? icons.Icons[worn[i]] : PNHandButtonIcons.Of(Declared(hands[i]).Icon), palette.Colors[(worn[i] >= 0 ? worn[i] : i) % palette.Colors.Count]);
        }
    }
    private PNHandButtonDefinition Declared(HandControl control) => builtHands.First(x => x.Id == control.Slot);
    private PNHandTouch PlaceOf(HandControl control) => Declared(control).Touch.Value;

    private void Listen(HandControl control, Func<HandControl, Vector2, bool> begin, Action<HandControl> end)
    {
        var element = control.Element;
        element.RegisterCallback<PointerDownEvent>(e =>
        {
            if (!accepting || control.Busy || e.button != 0 || hand == null || !begin(control, e.position)) return;
            control.Pointer = e.pointerId; control.Start = control.At = e.position; control.Since = Time.unscaledTime; control.Pulling = false; control.Grip = hand.Hold;
            element.CapturePointer(e.pointerId); e.StopPropagation();
        });
        element.RegisterCallback<PointerMoveEvent>(e =>
        {
            if (control.Pointer != e.pointerId) return;
            control.At = e.position; if (control.Travel > PNTouchTuning.TapTravel) control.Pulling = true; e.StopPropagation();
        });
        element.RegisterCallback<PointerUpEvent>(e =>
        {
            if (control.Pointer != e.pointerId) return;
            control.At = e.position; if (control.Travel > PNTouchTuning.TapTravel) control.Pulling = true;
            control.Pointer = -1; if (TakenAway(e.position)) GiveUp(control); else end(control); control.Want = false;
            if (element.HasPointerCapture(e.pointerId)) element.ReleasePointer(e.pointerId);
            e.StopPropagation();
        });
        element.RegisterCallback<PointerCancelEvent>(e => { if (control.Pointer == e.pointerId) GiveUp(control); });
        element.RegisterCallback<PointerCaptureOutEvent>(e => { if (control.Pointer == e.pointerId) GiveUp(control); });
    }

    // The system took the touch away (a call, a gesture of its own): the input module reports that as an ordinary lift.
    private bool TakenAway(Vector2 at)
    {
        var screen = UnityEngine.InputSystem.Touchscreen.current; if (screen == null || root.panel == null) return false;
        foreach (var touch in screen.touches)
        {
            if (touch.phase.ReadValue() != UnityEngine.InputSystem.TouchPhase.Canceled || touch.phase.ReadValueFromPreviousFrame() == UnityEngine.InputSystem.TouchPhase.Canceled) continue;
            var where = touch.position.ReadValue(); if ((RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(where.x, Screen.height - where.y)) - at).sqrMagnitude < 4f) return true;
        }
        return false;
    }

    // ---- a finger on a button ----
    private bool BeginButton(HandControl control, Vector2 at)
    {
        // The scene's finger already works this button.
        if (scene.Busy && scene.Acts && scene.Slot == control.Slot) return false;
        control.Aim = AimOf(control.Slot); control.Held = HoldsOn(control.Slot); control.Acts = true; control.Want = control.Aim == PNHandAim.None; control.NextShimmer = Time.unscaledTime;
        return true;
    }
    private static void EndButton(HandControl control)
    {
        if (control.Down) return;
        bool pulled = control.Travel > PNTouchTuning.TapTravel;
        // Moving the chosen place uses nothing; an aimed skill goes off unless the finger came back to where it began.
        control.Tap = control.Aim == PNHandAim.None || (control.Aim == PNHandAim.Cell ? !control.Pulling : pulled || !control.Pulling);
    }

    // ---- a finger on the scene ----
    private bool BeginScene(HandControl control, Vector2 at)
    {
        var button = SceneButton(); if (button == null || owner.HudRoot.Q("player-hud").worldBound.Contains(at)) return false;
        if (hands.Any(x => x.Slot == button.Slot && x.Busy)) return false;
        control.Slot = button.Slot; control.Touch = button.Touch; control.Aim = PNHandAim.None; control.Acts = PNSettingsService.Current.TouchScene;
        control.Input.Configure(PathOf(button.Slot)); control.Want = control.Acts && button.Touch != PNHandTouchMode.Release;
        return true;
    }
    private void EndScene(HandControl control)
    {
        if (!control.Acts) picked = control.At;
        else control.Tap = !control.Down;
    }
    // The button of the held item that touching the scene works, or null (nothing held, a potion, carrying something).
    private PNHeldButton SceneButton()
    {
        if (hand == null || hand.Hold == null) return null;
        var layout = owner.Controls?.Layout;
        foreach (var button in hand.Hold.Moveset.Buttons)
            if (button.Touch != PNHandTouchMode.None) return PathOf(button.Slot).Length > 0 && (layout == null || layout.Keeps(button.Slot) && layout.ButtonFor(button.Slot) == null) ? button : null;
        return null;
    }

    private PNHandAim AimOf(EveId slot)
        => owner.Controls?.Layout?.ButtonFor(slot) != null ? PNHandAim.None : hand?.Hold?.Moveset.ButtonFor(slot)?.Aim ?? PNHandAim.None;
    private bool HoldsOn(EveId slot)
        => hand.Bindings != null && hand.Bindings.TryGet(slot, out var profile) && (hand.BindingProfile(profile).Input?.HoldMode ?? PlayerSkillHoldMode.None) != PlayerSkillHoldMode.None;
    private string PathOf(EveId slot)
    {
        var action = hand?.ActionOf(slot); if (action == null) return "";
        foreach (var binding in action.bindings)
            if (!binding.isComposite && !binding.isPartOfComposite && !string.IsNullOrEmpty(binding.effectivePath) && binding.effectivePath.StartsWith("<Gamepad>/", StringComparison.Ordinal)) return binding.effectivePath;
        return "";
    }

    // Lets go without acting.
    private static void GiveUp(HandControl control)
    {
        int pointer = control.Pointer; control.Pointer = -1; control.LetGo = -9; control.Want = control.Tap = control.Pulling = false;
        if (control.Down) { control.Down = false; control.Input.PushButton(false); }
        if (pointer != -1 && control.Element.HasPointerCapture(pointer)) control.Element.ReleasePointer(pointer);
    }
    private void ResetHands()
    {
        GiveUp(scene); picked = null;
        foreach (var control in hands) { GiveUp(control); control.Sparkles.Clear(); }
    }

    // Before `accepting` is known for this frame: which buttons stand there.
    private void PlaceHands(PNPlayerSkill skill)
    {
        var now = skill != null ? skill as PNSandboxSkill : null;
        if (!ReferenceEquals(now, hand)) { ResetHands(); hand = now; }
        if (hand != null) BuildHands(hand.Buttons);
        foreach (var control in hands)
        {
            bool shown = hand != null && hand.Slots.Contains(control.Slot) && (owner.Controls == null || owner.Controls.Shows(control.Slot)); var display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (control.Element.style.display != display) { GiveUp(control); control.Sparkles.Clear(); control.Element.style.display = display; }
            var path = shown ? PathOf(control.Slot) : ""; if (path.Length > 0 && control.Input.controlPath != path) { GiveUp(control); control.Input.Configure(path); }
        }
        if (scene.Busy && SceneButton()?.Slot != scene.Slot) GiveUp(scene);
        sceneUsable = hand != null && SceneButton() != null;
        // The zone keeps its size under a finger that walks.
        bool small = sceneUsable && PNSettingsService.Current.TouchScene;
        if (movement.Pointer != -1 || small == zoneSmall) return;
        zoneSmall = small;
        zone.style.width = small ? new StyleLength(Length.Percent(PNTouchTuning.ZoneWidth * 100)) : new StyleLength(StyleKeyword.Null);
        zone.style.top = small ? new StyleLength(Length.Percent((1 - PNTouchTuning.ZoneHeight) * 100)) : new StyleLength(StyleKeyword.Null);
    }

    // `drawn`: the phone's controls stand on the screen now. Panels of the HUD made later than this one went under it: it goes back to the bottom while no finger is on it.
    private void ShowScene(bool drawn)
    {
        var display = drawn && sceneUsable ? DisplayStyle.Flex : DisplayStyle.None; if (scene.Element.style.display != display) scene.Element.style.display = display;
        if (display == DisplayStyle.Flex && !scene.Busy && scene.Element.parent.IndexOf(scene.Element) != 0) scene.Element.SendToBack();
    }

    // The fingers' work of this frame, once the screen is known to take it.
    private void WorkHands()
    {
        Picked = picked; picked = null; PulledSlot = default; Pull = Vector2.zero; float now = Time.unscaledTime;
        foreach (var control in hands)
        {
            // What the finger went down on is no longer in the hand: this press is over, the next one counts.
            if (control.Busy && !ReferenceEquals(control.Grip, hand?.Hold)) GiveUp(control);
            // An aimed skill that does something with being held: once the direction shows, or when the finger clearly rests.
            if (control.Pointer != -1 && control.Aim == PNHandAim.Direction && control.Held && (control.Pulling || now - control.Since >= PNTouchTuning.AimWait)) control.Want = true;
            Pump(control);
            bool touched = control.Pointer != -1; control.Element.EnableInClassList("mobile-pressed", touched);
            if (control.Aims && !PulledSlot.IsValid) { PulledSlot = control.Slot; Pull = PullOf(control); }
            // Only where a pull means something: aiming, moving the place, or choosing in the ring of shapes.
            control.Knob.Show(touched && control.Pulling && (control.Aim != PNHandAim.None || hand?.Choice.Ring != null), control.At - control.Start);
            if (touched && now >= control.NextShimmer) { control.Sparkles.Ring(3, new Color(1, 1, 1, .67f), now, true); control.NextShimmer = now + .43f; }
            else if (!touched) control.Sparkles.CancelPending(now);
            control.Sparkles.Tick(now);
        }
        if (scene.Busy && !ReferenceEquals(scene.Grip, hand?.Hold)) GiveUp(scene);
        Pump(scene);
    }
    private static Vector2 PullOf(HandControl control)
    {
        var way = control.At - control.Start; float travel = way.magnitude; if (!control.Pulling || travel <= PNTouchTuning.TapTravel) return Vector2.zero;
        // Toolkit Y grows downward; a pull is read like a stick. It begins at the stick's dead zone, so the slightest pull already counts.
        float amount = Mathf.Lerp(PNHandPointer.DeadZone, 1f, (travel - PNTouchTuning.TapTravel) / (PNTouchTuning.FullPull - PNTouchTuning.TapTravel));
        return new Vector2(way.x, -way.y) / travel * amount;
    }
    // A press is sent in one frame and let go in a later one, so the input always sees it.
    private static void Pump(HandControl control)
    {
        if (!control.Down)
        {
            if (!control.Want && !control.Tap) return;
            control.Down = true; control.Tap = false; control.DownFrame = Time.frameCount; control.Input.PushButton(true);
        }
        else if (!control.Want && Time.frameCount > control.DownFrame) { control.Down = false; control.LetGo = Time.frameCount; control.Input.PushButton(false); }
    }
}

// EN: What a pulled hand button looks like (user decision 2026-12-23): at rest a button of the roguelite; pulled, the move stick. Its picture, at its usual size, sits on a round light grey disc (never a colour) and
//     goes with the finger as far as the rim, and the rim gives way around it. It is there to show the direction first. Let go, it is the plain button again. Look only: the press and the aim never read it.
// VI: Nút tay cầm lúc bị kéo: hình bên trong giữ nguyên cỡ, nằm trên một nền tròn xám nhạt và chạy theo ngón tay như núm của cần di chuyển, viền phồng ôm theo núm. Thả ra thì về nút thường. Chỉ là hình.
internal sealed class PNMobileKnob
{
    // Shares of the button's size: the disc, wide enough for the picture, and how far its middle goes.
    private const float Disc = .72f, Reach = .2f;
    private readonly float reach;
    private readonly VisualElement disc, icon, outer;
    private readonly PNMobileKnobRim rim;
    private bool shown;
    public PNMobileKnob(VisualElement button, VisualElement icon, float size)
    {
        this.icon = icon; reach = Reach * size; outer = button.Q(className: "mobile-outer-ring");
        // One pixel of the button's own border lies outside the box its children are placed in.
        float across = Disc * size, corner = (size - across) / 2 - 1;
        disc = new VisualElement { name = "mobile-knob", pickingMode = PickingMode.Ignore }; disc.AddToClassList("mobile-knob");
        disc.style.left = disc.style.top = corner; disc.style.width = disc.style.height = across; button.Insert(button.IndexOf(icon), disc);
        rim = new PNMobileKnobRim(size, across); button.Add(rim);
        disc.style.display = rim.style.display = DisplayStyle.None;
    }
    // `way`: from where the finger went down to where it is, +y down.
    public void Show(bool pulled, Vector2 way)
    {
        if (pulled != shown)
        {
            shown = pulled; disc.style.display = rim.style.display = pulled ? DisplayStyle.Flex : DisplayStyle.None; outer.style.display = pulled ? DisplayStyle.None : DisplayStyle.Flex;
            if (!pulled) disc.style.translate = icon.style.translate = new Translate(0, 0);
        }
        if (!pulled) return;
        var at = Vector2.ClampMagnitude(way, reach);
        disc.style.translate = icon.style.translate = new Translate(at.x, at.y);
        rim.Push(at.magnitude, Mathf.Min(1f, way.magnitude / PNTouchTuning.FullPull)); rim.style.rotate = new Rotate(Mathf.Atan2(way.y, way.x) * Mathf.Rad2Deg);
    }
}

// The rim of a pulled hand button, pointing right before it is rotated: the button's outer ring, pushed out by the knob. Its outline is a band laid around two circles, the ring and one a little wider than the knob,
// so it is smooth at any pull and as wide as what pushes it; a stronger pull pushes a little further.
internal sealed class PNMobileKnobRim : VisualElement
{
    // The gap between the button and its ring, kept around the knob too; what a full pull adds; and the room the halo needs.
    private const float Gap = 5.5f, Stronger = 5f, Room = 28f;
    private readonly float ring, around;
    private float pushed;
    // How far the outline stands out over the plain ring.
    public float Bulge => Mathf.Max(0f, pushed + around - ring);
    public PNMobileKnobRim(float button, float knob)
    {
        name = "mobile-knob-rim"; pickingMode = PickingMode.Ignore; ring = button / 2 + Gap; around = knob / 2 + Gap;
        style.position = Position.Absolute; style.left = style.top = -Gap - Room - 1; style.width = style.height = button + 2 * (Gap + Room);
        generateVisualContent += Draw;
    }
    public void Push(float distance, float strength)
    { float next = distance + Stronger * strength; if (Mathf.Abs(next - pushed) < .05f) return; pushed = next; MarkDirtyRepaint(); }
    private void Draw(MeshGenerationContext context)
    {
        var p = context.painter2D; p.lineJoin = LineJoin.Round;
        for (int layer = 0; layer < 3; layer++) { p.lineWidth = 12 - 4 * layer; p.strokeColor = new Color(1, 1, 1, .012f + .008f * layer); Outline(p); p.Stroke(); }
        p.lineWidth = 1.5f; p.strokeColor = Color.white; Outline(p); p.Stroke();
    }
    private void Outline(Painter2D p)
    {
        var center = contentRect.center; p.BeginPath();
        if (Bulge <= 0f) p.Arc(center, ring, 0, 360);
        else
        {
            // Where the band leaves the ring for the circle around the knob, on both sides.
            float turn = Mathf.Acos(Mathf.Clamp((ring - around) / pushed, -1f, 1f)) * Mathf.Rad2Deg;
            p.Arc(center, ring, turn, 360 - turn); p.Arc(center + new Vector2(pushed, 0), around, -turn, turn);
        }
        p.ClosePath();
    }
}
#endif
