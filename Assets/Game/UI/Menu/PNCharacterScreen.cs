#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Text;
using EveEngine;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.UIElements.Experimental;

// EN: A dial layer of the character screen's background: feathered arcs (each arc is a run of 4-5 degree segments whose alpha fades in and out over
//     six segments at both ends, like the pause menu's dial). Drawn once per size, turned by style.rotate.
// VI: Một lớp cung chia độ ở nền màn nhân vật: các cung mờ dần hai đầu như dial của pause; vẽ một lần, xoay bằng style.
internal sealed class PNArcLayer : VisualElement
{
    private readonly float[][] arcs; // radius (in a 600 box), from degrees, segments, step degrees, alpha
    public PNArcLayer(float[][] arcs)
    { this.arcs = arcs; pickingMode = PickingMode.Ignore; generateVisualContent += Draw; style.position = Position.Absolute; }
    private void Draw(MeshGenerationContext context)
    {
        var p = context.painter2D; var c = contentRect.center; float f = contentRect.width / 600f;
        p.lineWidth = 1.2f; p.lineCap = LineCap.Round;
        foreach (var a in arcs)
        {
            int segments = (int)a[2];
            for (int k = 0; k < segments; k++)
            {
                float fade = Mathf.Min(1f, Mathf.Min(k + 1, segments - k) / 6f);
                p.strokeColor = new Color(1, 1, 1, a[4] * fade);
                p.BeginPath(); p.Arc(c, a[0] * f, Angle.Degrees(a[1] + k * a[3]), Angle.Degrees(a[1] + (k + 1) * a[3])); p.Stroke();
            }
        }
    }
}

// EN: The playstyle slot's icon (P): the plump hollow pause star in white over a pastel glow, drawn like the mobile button icons.
// VI: Icon ô Lối chơi (P): ngôi sao rỗng của pause, viền trắng trên glow pastel, vẽ như icon nút điện thoại.
internal sealed class PNPlaystyleIcon : VisualElement
{
    private static readonly Color Glow = new Color(.953f, .851f, .643f);
    public PNPlaystyleIcon() { pickingMode = PickingMode.Ignore; generateVisualContent += Draw; }
    private void Draw(MeshGenerationContext context)
    {
        var p = context.painter2D; p.lineJoin = LineJoin.Round; p.lineCap = LineCap.Round;
        float size = Mathf.Min(contentRect.width, contentRect.height) * .95f, line = size * .05f;
        // .46 (was .36, user 2026-12-06): a four-point star needs a wider span than the circle/square to look as big.
        var half = Vector2.one * (size * .46f);
        for (int layer = 3; layer >= 0; layer--)
        {
            PNSparklePath.Draw(p, contentRect.center, half, true);
            if (layer > 0) { p.strokeColor = new Color(Glow.r, Glow.g, Glow.b, .15f); p.lineWidth = line + layer * 4; }
            else { p.strokeColor = Color.white; p.lineWidth = line; }
            p.Stroke();
        }
    }
}

// EN: Screen 3 of the flow (Docs/ModeMenuPlan.md M7, Docs/CharacterScreenPlan.md C3-C6): a scrollable row of round character buttons on top (only
//     characters the player can use), the character picture in the middle, the tabs (Stats / Skills) on the left, the tab's content on the right,
//     "Tiếp tục" at the bottom right. It draws its own background (dial arcs in two counter-rotating layers, rising motes tinted by the character);
//     the shared decoration fades away. The Skills tab puts the six fixed slot icons on the dial around the picture and shows the chosen slot's
//     blocks from the character's skill page (PNSkillPageText); a tapped keyword opens a tip left of the panel. Used from the Hall flow and, alone,
//     from the lobby to change the character.
// VI: Màn 3: hàng tròn nhân vật, ảnh ở giữa, tab Chỉ số / Kỹ năng bên trái, nội dung tab bên phải, nút Tiếp tục; tự dựng nền.
//     Tab Kỹ năng: sáu icon ô trên vòng quanh ảnh, khối mô tả của ô đang chọn, chạm từ khóa thì hiện ô giải thích.
internal sealed class PNCharacterScreen : IPNMenuScreen
{
    private sealed class Mote { internal VisualElement Element; internal float X, Y, Speed, Size, Phase; }
    private sealed class SlotView { internal Button Button; internal VisualElement Halo, Icon; internal string Slot; internal float Angle, Alpha = .72f, Scale = 1f, HaloAlpha; internal int Order; internal bool Hover; }

    public const int StatsTab = 0, SkillsTab = 1;
    // Clockwise from the top: P above the head, then A B C D E (Docs/CharacterScreenPlan.md C4).
    private static readonly string[] SlotOrder = { "project_n:slot_attack", "project_n:slot_skill", "project_n:slot_ultimate", "project_n:slot_dash", "project_n:slot_burst", PNSkillPageSlot.Playstyle };
    private static readonly float[] SlotAngles = { 330, 30, 90, 150, 210, 270 };
    private static readonly Color Ink = new Color(.169f, .227f, .255f), Ink2 = new Color(.357f, .416f, .447f), Body = new Color(.239f, .306f, .341f);
    // LinkHex: every link (keyword, Buff, area, trait) in dark blue-grey ink with a thin underline (Docs/SkillGlossaryPlan.md 4.6).
    private const string InkHex = "#2b3a41", NumberHex = "#b4612b", LinkHex = "#2d5163";

    private readonly IReadOnlyList<PNPlayableEntry> entries;
    private readonly Action<PNPlayableEntry> onContinue;
    private readonly EveRegistryHub hub;
    private readonly VisualElement root, aura, dial, motes, strip, track, portrait, portraitInner, tabsBox, tabFlash, ring, info, body, statsBox, divider, tipWrap, tipBox, tipNotch;
    private readonly PNSparkleGlyph tabStar;
    private PNSparkleGlyph switchStar;
    private readonly ScrollView scroll;
    private readonly PNArcLayer layerA, layerB;
    private readonly Button continueButton;
    private readonly Label nameLabel, descriptionLabel, emptyLabel;
    private readonly Texture2D light;
    private Texture2D feather;
    private readonly Font regular, bold;
    private readonly List<VisualElement> items = new List<VisualElement>();
    private readonly List<Button> circles = new List<Button>(), tabButtons = new List<Button>();
    private readonly List<Label> circleNames = new List<Label>();
    private readonly List<float> tabWeight = new List<float>();
    private readonly List<Mote> moteList = new List<Mote>();
    private readonly List<SlotView> slots = new List<SlotView>();
    private readonly List<VisualElement> staggerItems = new List<VisualElement>();
    // Link ID in the rich text -> the run it stands for (what it opens: its kind and ID).
    private readonly Dictionary<string, PNSkillPageRun> linkKeywords = new Dictionary<string, PNSkillPageRun>();
    private readonly Dictionary<Label, Func<string, string>> lineText = new Dictionary<Label, Func<string, string>>();
    private readonly Dictionary<Label, Dictionary<string, Rect>> linkRects = new Dictionary<Label, Dictionary<string, Rect>>();
    // Every visual line of every keyword (id, bounds in the label's space): what a press is tested against.
    private readonly Dictionary<Label, List<KeyValuePair<string, Rect>>> linkAreas = new Dictionary<Label, List<KeyValuePair<string, Rect>>>();
    private readonly System.Random random = new System.Random();
    private int index = -1, tab = StatsTab, slotIndex = -1, linkCounter, barCheck, downFrame = -1;
    private Color tint = new Color(.8f, .8f, .8f, 1f);
    private float time, stripX, stripFrom, stripMoved, stripAnchor, starFrom, starTo = float.NaN, starStart = -10f, staggerStart = -1f, ringStart = -10f, ringLeaveStart, barUntil = -10f, tipStart, screenAlpha = 1f;
    private bool stripDown, disposed, ringLeaving, rendering;
    private IVisualElementScheduledItem fade;
    private PNSkillPage page;
    private PNSkillPageText skillText;
    private string tipLink, pendingLink;
    private Label tipOwner, pendingLabel;
    private Vector2 downPosition;
    private ScrollView tipScroll;
    // The open tip stack (Docs/SkillGlossaryPlan.md 4.5): the first section opens from a word of the panel, each next one from a link of the one above.
    private sealed class TipSection { public string Link, Title; public Label Owner, Name; public PNDisplayKind Kind; public EveId Id; public VisualElement Element; public readonly List<Label> Lines = new List<Label>(); public float Start, Flash = -10f; public bool Folded;
        // The body (everything under the title) folds and unfolds by height: Body clips, Inner keeps the natural height that is measured.
        public VisualElement Body, Inner; public float FoldStart = -10f, FoldFrom, Press = -10f; public bool Animating;
        // A section added under others opens by height (Element clips, Content keeps the natural height) so the box grows instead of jumping.
        public VisualElement Content; public bool Opening; }
    // Sections leaving the stack collapse (height and alpha to 0) before they are removed; their links are already gone.
    private sealed class ClosingSection { public VisualElement Element; public float Start, From; }
    private readonly List<ClosingSection> closing = new List<ClosingSection>();
    // User 2026-12-04: 30% slower than the first 0.22 s.
    private const float FoldSeconds = .29f;
    private float scrollFrom, scrollTo, scrollStart = -1f, scrollSet;
    private float tipY = float.NaN, scrollAt = -1f; private VisualElement scrollTarget;
    private readonly List<TipSection> sections = new List<TipSection>();
    // No depth limit for players (user 2026-12-04: a term in the third section must still open); a full stack of this many replaces the last,
    // only as a guard against content that links in long chains. Sections above the last OpenTipSections fold to their title.
    public const int MaxTipSections = 12, OpenTipSections = 2;
    // Underlines drawn by the screen (thin, lighter than the word; rich-text <u> takes the text colour and weight): per line, link id, x from-to, y.
    private readonly Dictionary<Label, List<(string id, float x0, float x1, float y)>> underlines = new Dictionary<Label, List<(string, float, float, float)>>();
    private readonly Dictionary<Label, string> lineActive = new Dictionary<Label, string>();
    private float tipBarUntil = -10f;
    // Reviews only: a lower height limit for the tip box (0 = the stage), so a short stack can be made to scroll.
    public float TipLimit { get; set; }
    private int tipBarCheck;
    // The tip scroll for reviews: offset, content height, view height.
    public Vector3 TipScroll => tipScroll == null ? default : new Vector3(tipScroll.scrollOffset.y, tipScroll.contentContainer.layout.height, tipScroll.contentViewport.layout.height);
    // How many times a link already in the chain flashed its section (for reviews).
    public int Flashes { get; private set; }
    private IPanel watchedPanel;

    public PNCharacterScreen(IReadOnlyList<PNPlayableEntry> entries, string lastCharacter, EveRegistryHub hub, Action<PNPlayableEntry> onContinue)
    {
        this.entries = entries ?? throw new ArgumentNullException(nameof(entries)); this.hub = hub; this.onContinue = onContinue;
        regular = Resources.Load<Font>("PNFont/Philosopher-Regular"); bold = Resources.Load<Font>("PNFont/Philosopher-Bold");
        root = new VisualElement { name = "pn-character-screen", pickingMode = PickingMode.Ignore }; Stretch(root);
        light = PNPauseArtwork.Gradient(false);
        aura = Absolute("pn-char-aura"); aura.style.left = Length.Percent(50); aura.style.top = Length.Percent(54); aura.style.width = 1000; aura.style.height = 1000; aura.style.marginLeft = -500; aura.style.marginTop = -500;
        aura.style.backgroundImage = light; root.Add(aura);
        dial = Absolute("pn-char-dial"); dial.style.left = Length.Percent(50); dial.style.top = Length.Percent(52); root.Add(dial);
        layerA = new PNArcLayer(new[] { new float[] { 248, -110, 48, 5, .42f }, new float[] { 205, 40, 36, 5, .28f }, new float[] { 168, -30, 28, 5, .24f } });
        layerB = new PNArcLayer(new[] { new float[] { 228, 60, 40, 5, .3f }, new float[] { 266, -150, 34, 5, .22f }, new float[] { 312, 20, 26, 4, .16f } });
        foreach (var layer in new[] { layerA, layerB }) { layer.style.left = 0; layer.style.top = 0; layer.style.right = 0; layer.style.bottom = 0; dial.Add(layer); }
        motes = Absolute("pn-char-motes"); Stretch(motes); motes.pickingMode = PickingMode.Ignore; root.Add(motes);
        for (int i = 0; i < 18; i++)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore }; e.style.position = Position.Absolute; Round(e, 8);
            motes.Add(e);
            moteList.Add(new Mote { Element = e, X = (float)random.NextDouble(), Y = (float)random.NextDouble(), Speed = .012f + (float)random.NextDouble() * .022f, Size = 1.6f + (float)random.NextDouble() * 2.4f, Phase = (float)random.NextDouble() * 6f });
        }

        // top row
        // Each character is its round head icon (portraitPath) on its accent disc (PNAvatarArt), the white star when it has none, its name underneath
        // (user 2026-12-06; the row sits a little higher than the old 5%).
        strip = Absolute("pn-char-strip"); strip.style.top = Length.Percent(2); strip.style.left = Length.Percent(50); strip.style.height = 112; strip.style.overflow = Overflow.Hidden; strip.pickingMode = PickingMode.Position;
        track = new VisualElement { name = "pn-char-track", pickingMode = PickingMode.Ignore }; track.style.flexDirection = FlexDirection.Row; track.style.position = Position.Absolute; track.style.top = 10; track.style.left = StripPad; strip.Add(track);
        for (int i = 0; i < entries.Count; i++)
        {
            int captured = i; var entry = entries[i];
            var item = new VisualElement { pickingMode = PickingMode.Ignore }; item.style.width = 64; item.style.marginRight = 18; item.style.alignItems = Align.Center; item.style.overflow = Overflow.Visible;
            var button = new Button(() => { if (stripMoved <= 6f) Select(captured, true); }) { name = "pn-char-" + entry.Settings.Name, text = "", focusable = false };
            button.style.width = 64; button.style.height = 64; button.style.marginLeft = button.style.marginRight = button.style.marginTop = button.style.marginBottom = 0;
            button.style.paddingLeft = button.style.paddingRight = button.style.paddingTop = button.style.paddingBottom = 0;
            Round(button, 32); Border(button, 1.5f); button.style.overflow = Overflow.Hidden; button.style.alignItems = Align.Center; button.style.justifyContent = Justify.Center;
            button.style.backgroundColor = PNAvatarArt.Background(entry.Settings);
            var icon = string.IsNullOrEmpty(entry.Definition.PortraitPath) ? null : Resources.Load<Sprite>(entry.Definition.PortraitPath);
            if (icon != null)
            {
                var image = new VisualElement { name = "pn-char-icon", pickingMode = PickingMode.Ignore }; Stretch(image);
                image.style.backgroundImage = new StyleBackground(icon); image.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Cover);
                button.Add(image);
            }
            else
            {
                var star = new PNPauseDrawing(PNPauseDrawing.Shape.Star) { name = "pn-char-icon", pickingMode = PickingMode.Ignore }; star.style.width = 34; star.style.height = 36;
                button.Add(star);
            }
            var label = new Label(entry.Settings.Name) { name = "pn-char-strip-name", pickingMode = PickingMode.Ignore };
            PNLocalizationUI.Content(label, entry.Id, "character", "name", entry.Settings.Name);
            label.style.marginTop = 6; label.style.width = 82; label.style.fontSize = 13; label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.whiteSpace = WhiteSpace.NoWrap; label.style.overflow = Overflow.Hidden; label.style.textOverflow = TextOverflow.Ellipsis; label.style.paddingLeft = label.style.paddingRight = 0;
            item.Add(button); item.Add(label); track.Add(item); circles.Add(button); circleNames.Add(label);
        }
        strip.RegisterCallback<PointerDownEvent>(e => { stripDown = true; stripMoved = 0; stripFrom = e.localPosition.x; strip.CapturePointer(e.pointerId); stripAnchor = stripX; });
        strip.RegisterCallback<PointerMoveEvent>(e => { if (!stripDown) return; float dx = e.localPosition.x - stripFrom; stripMoved = Mathf.Max(stripMoved, Mathf.Abs(dx)); if (stripMoved > 6f) { stripX = ClampStrip(stripAnchor + dx); ApplyStrip(); } });
        strip.RegisterCallback<PointerUpEvent>(e => { stripDown = false; if (strip.HasPointerCapture(e.pointerId)) strip.ReleasePointer(e.pointerId); });
        strip.RegisterCallback<WheelEvent>(e => { stripX = ClampStrip(stripX - (Mathf.Abs(e.delta.x) > Mathf.Abs(e.delta.y) ? e.delta.x : e.delta.y) * 20f); ApplyStrip(); e.StopPropagation(); });
        root.Add(strip); items.Add(strip);

        // picture
        portrait = Absolute("pn-char-portrait"); portrait.style.left = Length.Percent(50); portrait.style.top = Length.Percent(53);
        // A soft blue-grey ground shadow under the picture's feet (user 2026-12-06), behind the picture so it never covers it.
        groundShadowTexture = GroundShadowTexture();
        groundShadow = new VisualElement { name = "pn-char-ground-shadow", pickingMode = PickingMode.Ignore }; groundShadow.style.position = Position.Absolute;
        groundShadow.style.backgroundImage = groundShadowTexture; groundShadow.style.unityBackgroundImageTintColor = GroundShadowColor; portrait.Add(groundShadow);
        portraitInner = new VisualElement { pickingMode = PickingMode.Ignore }; Stretch(portraitInner); portrait.Add(portraitInner);
        switchStar = new PNSparkleGlyph(true, true, Color.white) { name = "pn-char-switch-star" }; switchStar.style.position = Position.Absolute; switchStar.style.left = Length.Percent(50); switchStar.style.top = Length.Percent(12); switchStar.style.width = 34; switchStar.style.height = 34; switchStar.style.marginLeft = -17; switchStar.style.marginTop = -17; switchStar.style.opacity = 0; portrait.Add(switchStar); root.Add(portrait); items.Add(portrait);

        // slot icons on the dial (Skills tab)
        ring = Absolute("pn-char-ring"); Stretch(ring); ring.style.display = DisplayStyle.None; root.Add(ring);

        // tabs (left): one star (22 px, user 2026-12-06) slides to the chosen tab
        tabsBox = Absolute("pn-char-tabs"); tabsBox.style.left = Length.Percent(5); tabsBox.style.top = Length.Percent(24); tabsBox.style.width = 190;
        tabFlash = new VisualElement { name = "pn-char-tab-flash", pickingMode = PickingMode.Ignore }; tabFlash.style.position = Position.Absolute; tabFlash.style.left = -6; tabFlash.style.top = -18; tabFlash.style.width = 36; tabFlash.style.height = 36;
        tabFlash.style.backgroundImage = light; tabFlash.style.unityBackgroundImageTintColor = Color.white; tabFlash.style.opacity = 0; tabsBox.Add(tabFlash);
        tabStar = new PNSparkleGlyph(true) { name = "pn-char-tab-star" }; tabStar.style.position = Position.Absolute; tabStar.style.left = 1; tabStar.style.top = -11; tabStar.style.width = 22; tabStar.style.height = 22; tabsBox.Add(tabStar);
        AddTab("stats", "project_n:ui.character_tab_stats", "Chỉ số"); AddTab("skills", "project_n:ui.character_tab_skills", "Kỹ năng");
        root.Add(tabsBox); items.Add(tabsBox);

        // content (right): the name stays above the list; the list scrolls with a slim thumb that shows only while it moves
        info = Absolute("pn-char-info"); info.style.right = Length.Percent(5); info.style.top = Length.Percent(16); info.style.bottom = Length.Percent(22); info.style.width = 300;
        nameLabel = new Label { name = "pn-char-name" }; nameLabel.style.fontSize = 34; nameLabel.style.color = Ink; nameLabel.style.marginBottom = 8; nameLabel.style.letterSpacing = 1f;
        if (bold != null) nameLabel.style.unityFontDefinition = FontDefinition.FromFont(bold);
        info.Add(nameLabel);
        scroll = new ScrollView(ScrollViewMode.Vertical) { name = "pn-char-scroll" };
        scroll.style.flexGrow = 1; scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden; scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
        var scroller = scroll.verticalScroller; scroller.style.width = 5; scroller.style.marginLeft = 4; scroller.style.opacity = 0;
        scroller.lowButton.style.display = DisplayStyle.None; scroller.highButton.style.display = DisplayStyle.None;
        var tracker = scroller.Q(className: "unity-base-slider__tracker"); if (tracker != null) { tracker.style.backgroundColor = Color.clear; Border(tracker, 0); }
        var dragger = scroller.Q(className: "unity-base-slider__dragger"); if (dragger != null) { dragger.style.backgroundColor = new Color(1, 1, 1, .85f); dragger.style.width = 5; Border(dragger, 0); Round(dragger, 3); }
        scroller.valueChanged += _ => { if (rendering) return; barUntil = time + 1.2f; if (tipLink != null) CloseTip(); };
        body = scroll.contentContainer; body.style.paddingRight = 10;
        descriptionLabel = new Label { name = "pn-char-description" }; descriptionLabel.style.fontSize = 13; descriptionLabel.style.whiteSpace = WhiteSpace.Normal; descriptionLabel.style.color = new Color(.26f, .33f, .37f);
        // The divider is a one pixel white line that fades out at both ends (the demo's feathered line), not a solid bar.
        feather = FeatherTexture();
        divider = Divider("pn-char-divider", 14, 8);
        statsBox = new VisualElement { name = "pn-char-stats", pickingMode = PickingMode.Ignore };
        emptyLabel = new Label("Chưa có nhân vật nào dùng được.") { name = "pn-char-empty" }; emptyLabel.style.color = new Color(.26f, .33f, .37f);
        PNLocalizationUI.Bind(emptyLabel, "project_n:ui.empty_characters");
        info.Add(scroll); root.Add(info); items.Add(info);

        // keyword tip (left of the panel, level with the word): light grey-blue panel, soft white rim, a glow that follows the rounded box, a notch towards the word
        // (user 2026-12-04: the old panel grey was too dark on this screen and the stretched round glow with a flat halo band looked rough).
        tipWrap = Absolute("pn-char-tip"); tipWrap.style.width = 220; tipWrap.style.display = DisplayStyle.None; tipWrap.style.overflow = Overflow.Visible;
        tipGlow = TipGlowTexture();
        var glow = new VisualElement { pickingMode = PickingMode.Ignore }; glow.style.position = Position.Absolute; glow.style.left = glow.style.right = glow.style.top = glow.style.bottom = -TipGlowReach;
        glow.style.backgroundImage = tipGlow; glow.style.unitySliceLeft = glow.style.unitySliceRight = glow.style.unitySliceTop = glow.style.unitySliceBottom = TipGlowSize / 2; tipWrap.Add(glow);
        tipBox = new VisualElement { name = "pn-char-tip-box", pickingMode = PickingMode.Position };
        tipBox.style.paddingTop = tipBox.style.paddingBottom = 11; tipBox.style.paddingLeft = tipBox.style.paddingRight = 14; Round(tipBox, 14);
        tipBox.style.backgroundColor = TipSurface; Border(tipBox, 1.5f); BorderColor(tipBox, TipRim);
        // The sections scroll inside the box when the stack is taller than the stage (slim thumb, no track).
        tipScroll = new ScrollView(ScrollViewMode.Vertical) { name = "pn-char-tip-scroll" };
        tipScroll.style.flexGrow = 0; tipScroll.style.flexShrink = 1; tipScroll.contentContainer.style.flexShrink = 0; // the sections keep their height and scroll, never squeeze
        tipScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden; tipScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
        var tipScroller = tipScroll.verticalScroller; tipScroller.style.width = 4; tipScroller.style.marginLeft = 3; tipScroller.style.opacity = 0;
        // Like the panel list: the thumb shows while the stack moves and for 1.2 s when it grows taller than the box.
        tipScroller.valueChanged += _ => tipBarUntil = time + 1.2f;
        tipScroller.lowButton.style.display = DisplayStyle.None; tipScroller.highButton.style.display = DisplayStyle.None;
        var tipTracker = tipScroller.Q(className: "unity-base-slider__tracker"); if (tipTracker != null) { tipTracker.style.backgroundColor = Color.clear; Border(tipTracker, 0); }
        var tipDragger = tipScroller.Q(className: "unity-base-slider__dragger"); if (tipDragger != null) { tipDragger.style.backgroundColor = new Color(45 / 255f, 81 / 255f, 99 / 255f, .35f); tipDragger.style.width = 4; Border(tipDragger, 0); Round(tipDragger, 2); }
        tipBox.Add(tipScroll); tipWrap.Add(tipBox);
        tipNotch = new VisualElement { pickingMode = PickingMode.Ignore }; tipNotch.style.position = Position.Absolute; tipNotch.style.right = -5; tipNotch.style.width = 10; tipNotch.style.height = 10;
        tipNotch.style.backgroundColor = TipSurface; tipNotch.style.borderTopWidth = tipNotch.style.borderRightWidth = 1.5f; BorderColor(tipNotch, TipRim);
        tipNotch.style.borderTopRightRadius = 3; tipNotch.style.rotate = new Rotate(45); tipWrap.Add(tipNotch);
        root.Add(tipWrap);

        continueButton = PNMenuButtons.Choice("pn-char-continue", "Tiếp tục", Continue, true);
        PNLocalizationUI.Bind(continueButton, "project_n:ui.continue");
        continueButton.style.position = Position.Absolute; continueButton.style.right = Length.Percent(5); continueButton.style.bottom = Length.Percent(7); continueButton.style.width = 220;
        continueButton.SetEnabled(entries.Count > 0); root.Add(continueButton); items.Add(continueButton);

        // Any press closes an open tip unless it lands on a keyword (decided a frame later, once the link event had its turn).
        root.RegisterCallback<AttachToPanelEvent>(e => Watch(e.destinationPanel));
        root.RegisterCallback<DetachFromPanelEvent>(_ => Watch(null));

        if (entries.Count > 0) Select(PNPlayableCatalog.StartIndex(entries, lastCharacter), false);
        PNLocalizationUI.Watch(info, () => RenderPanel(false));
    }

    private const float StripPad = 14f;
    private static void Stretch(VisualElement e) { e.style.position = Position.Absolute; e.style.left = 0; e.style.right = 0; e.style.top = 0; e.style.bottom = 0; }
    private static VisualElement Absolute(string name) { var e = new VisualElement { name = name, pickingMode = PickingMode.Ignore }; e.style.position = Position.Absolute; return e; }
    private static void Round(VisualElement e, float r) { e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = r; }
    private static void Border(VisualElement e, float w) { e.style.borderTopWidth = e.style.borderBottomWidth = e.style.borderLeftWidth = e.style.borderRightWidth = w; }
    private static void BorderColor(VisualElement e, Color c) { e.style.borderTopColor = e.style.borderBottomColor = e.style.borderLeftColor = e.style.borderRightColor = c; }
    private VisualElement Divider(string name, float top, float bottom)
    {
        var d = new VisualElement { name = name, pickingMode = PickingMode.Ignore }; d.style.height = 1; d.style.marginTop = top; d.style.marginBottom = bottom; d.style.flexShrink = 0;
        d.style.backgroundImage = feather; d.style.backgroundSize = new BackgroundSize(Length.Percent(100), Length.Percent(100)); return d;
    }

    private void AddTab(string key, string textKey, string fallback)
    {
        int captured = tabButtons.Count;
        var b = new Button(() => SelectTab(captured)) { name = "pn-char-tab-" + key, text = fallback, focusable = true };
        PNLocalizationUI.Bind(b, textKey, fallback);
        b.style.height = 46; b.style.width = 190; b.style.marginLeft = b.style.marginRight = 0; b.style.marginTop = b.style.marginBottom = 2; b.style.paddingLeft = 32; b.style.paddingRight = 14;
        b.style.backgroundColor = Color.clear; Border(b, 0); b.style.unityTextAlign = TextAnchor.MiddleLeft; b.style.fontSize = 15.5f; b.style.letterSpacing = .5f;
        if (regular != null) b.style.unityFontDefinition = FontDefinition.FromFont(regular);
        b.RegisterCallback<FocusInEvent>(_ => SelectTab(captured));
        tabsBox.Add(b); tabButtons.Add(b); tabWeight.Add(captured == tab ? 1f : 0f);
    }

    public VisualElement Root => root;
    public IReadOnlyList<VisualElement> Items => items;
    public bool UsesBackdrop => false;
    public Color Tint => tint;
    public bool HandleBack() => false;
    public PNPlayableEntry Selected => index >= 0 ? entries[index] : null;
    public int SelectedIndex => index;
    public int Tab => tab;
    public string SelectedSlot => slotIndex >= 0 && slotIndex < slots.Count ? slots[slotIndex].Slot : null;
    public IReadOnlyList<string> Slots { get { var list = new List<string>(); foreach (var s in slots) list.Add(s.Slot); return list; } }
    // The keyword whose tip is open (null = closed) and its display name; for checks and reviews.
    public string OpenKeyword => sections.Count > 0 ? sections[0].Id.ToString() : null;
    // The open sections, top first, as "kind id" (for checks and reviews).
    public IReadOnlyList<string> OpenTips { get { var list = new List<string>(); foreach (var t in sections) list.Add(t.Kind + " " + t.Id); return list; } }
    // The centre of a panel link whose target ID is `id`, in panel coordinates (reviews tap it). A link outside the visible list is scrolled to
    // first and reported missing; ask again after a few frames.
    public bool PanelLink(string id, out Vector2 point)
    {
        point = default;
        var view = scroll.contentViewport.worldBound;
        foreach (var pair in linkRects)
        {
            if (sections.Exists(t => t.Lines.Contains(pair.Key))) continue;
            foreach (var r in pair.Value)
                if (linkKeywords.TryGetValue(r.Key, out var run) && run.Keyword.ToString() == id)
                {
                    var p = pair.Key.LocalToWorld(r.Value.center);
                    if (view.Contains(p)) { point = p; return true; }
                    scroll.ScrollTo(pair.Key); return false;
                }
        }
        return false;
    }
    // The centre of a link inside the open tip section `section` whose target ID is `id`, in panel coordinates (reviews tap it).
    public bool TipLink(int section, string id, out Vector2 point)
    {
        point = default;
        if (section < 0 || section >= sections.Count) return false;
        foreach (var line in sections[section].Lines)
            if (linkRects.TryGetValue(line, out var rects))
                foreach (var pair in rects)
                    if (linkKeywords.TryGetValue(pair.Key, out var run) && run.Keyword.ToString() == id)
                    { point = line.LocalToWorld(pair.Value.center); return true; }
        return false;
    }

    // The centre of the first tappable keyword inside the visible part of the list, in panel coordinates (reviews tap it).
    public bool FirstKeyword(out Vector2 point)
    {
        var view = scroll.contentViewport.worldBound;
        foreach (var pair in linkRects)
            foreach (var r in pair.Value.Values)
            {
                point = pair.Key.LocalToWorld(r.center);
                if (view.Contains(point)) return true;
            }
        point = default; return false;
    }
    // Panel-space bounds of the slot icons and of the text panel, so a review can measure the gap between them.
    public IReadOnlyList<Rect> SlotBounds { get { var list = new List<Rect>(); foreach (var s in slots) list.Add(s.Button.worldBound); return list; } }
    public Rect PanelBounds => info.worldBound;
    public Rect ContinueBounds => continueButton.worldBound;

    public void Entered() { }

    public void Continue() { if (!disposed && index >= 0) onContinue?.Invoke(entries[index]); }

    public void Select(int i, bool animate)
    {
        if (i < 0 || i >= entries.Count || i == index && animate) return;
        int previous = index, direction = previous < 0 ? 0 : Math.Sign(i - previous);
        index = i; var entry = entries[i]; var a = entry.Settings.AccentRgb;
        tint = new Color(a[0] / 255f, a[1] / 255f, a[2] / 255f, 1f);
        FadeTint(tint, animate);
        PNLocalizationUI.Content(nameLabel, entry.Id, "character", "name", entry.Settings.Name);
        PNLocalizationUI.Content(descriptionLabel, entry.Id, "character", "description", entry.Settings.Description);
        statsBox.Clear();
        foreach (var row in PNPlayableCatalog.StatRows(entry.Definition))
        {
            var line = new VisualElement { pickingMode = PickingMode.Ignore }; line.style.flexDirection = FlexDirection.Row; line.style.justifyContent = Justify.SpaceBetween; line.style.paddingTop = 3; line.style.paddingBottom = 3;
            var k = new Label(row.Label); k.style.fontSize = 13; k.style.color = new Color(.26f, .33f, .37f);
            PNLocalizationUI.Bind(k, row.LocalizationKey, row.Label);
            var v = new Label(row.Value); v.style.fontSize = 13; v.style.color = new Color(.16f, .22f, .26f);
            line.Add(k); line.Add(v); statsBox.Add(line);
        }
        for (int c = 0; c < circles.Count; c++)
        {
            bool on = c == i;
            // The chosen one: full opacity, a thicker bright rim, a touch larger; the others step back.
            Border(circles[c], on ? 2.5f : 1.5f); BorderColor(circles[c], new Color(1, 1, 1, on ? .95f : .6f));
            circles[c].style.opacity = on ? 1f : .72f; circles[c].style.scale = new Scale(Vector2.one * (on ? 1.06f : 1f));
            circleNames[c].style.color = on ? new Color(.16f, .22f, .26f) : new Color(.26f, .33f, .37f, .8f);
            circleNames[c].style.unityFontStyleAndWeight = on ? FontStyle.Bold : FontStyle.Normal;
        }
        LoadPage(entry);
        ShowPortrait(entry, animate, direction);
        CenterStrip(i);
        RenderPanel(animate);
    }

    public void SelectTab(int value)
    {
        if (value < 0 || value >= tabButtons.Count || value == tab) return;
        tab = value; starStart = time; starFrom = starY;
        if (tab == SkillsTab) ShowRing(true); else HideRing(true);
        RenderPanel(true);
    }

    public void SelectSlot(string slot)
    {
        int i = slots.FindIndex(s => s.Slot == slot);
        if (i < 0 || i == slotIndex) return;
        slotIndex = i; if (tab == SkillsTab) RenderPanel(true);
    }

    // The character's skill page and its text resolver; a character without one (or with a page this session cannot resolve) shows the empty line.
    private void LoadPage(PNPlayableEntry entry)
    {
        page = null; skillText = null;
        try
        {
            page = PNSkillPage.Parse(entry.Definition.Data);
            if (page != null && hub != null) skillText = new PNSkillPageText(page, hub, entry.Definition, key => PNLocalization.Text(key));
        }
        catch (Exception e) { Debug.LogException(e); page = null; skillText = null; }
        string previous = SelectedSlot;
        ring.Clear(); slots.Clear(); slotIndex = -1;
        // All six icons always show (they are fixed per slot); a slot the page does not describe leaves the panel empty.
            for (int k = 0; k < SlotOrder.Length; k++)
            {
                var view = new SlotView { Slot = SlotOrder[k], Angle = SlotAngles[k], Order = slots.Count };
                string captured = view.Slot;
                view.Button = new Button(() => SelectSlot(captured)) { name = "pn-char-slot-" + (k < 5 ? SlotOrder[k].Substring(SlotOrder[k].IndexOf(':') + 1) : "playstyle"), focusable = true };
                view.Button.style.position = Position.Absolute; view.Button.style.backgroundColor = Color.clear; Border(view.Button, 0);
                view.Button.style.paddingLeft = view.Button.style.paddingRight = view.Button.style.paddingTop = view.Button.style.paddingBottom = 0; view.Button.style.marginLeft = view.Button.style.marginTop = 0;
                view.Button.style.overflow = Overflow.Visible;
                view.Halo = new VisualElement { pickingMode = PickingMode.Ignore }; view.Halo.style.position = Position.Absolute;
                view.Halo.style.left = view.Halo.style.top = Length.Percent(-25); view.Halo.style.width = view.Halo.style.height = Length.Percent(150);
                view.Halo.style.backgroundImage = light; view.Halo.style.unityBackgroundImageTintColor = new Color(1, 1, 1, .7f); view.Halo.style.opacity = 0;
                view.Button.Add(view.Halo);
                if (k < 5)
                {
                    var icon = new PNMobileIconView(); var prefs = PNSettingsService.Current;
                    var set = PNMobileStyleCatalog.ResolveIconSet(prefs?.MobileIconSet); var palette = PNMobileStyleCatalog.ResolvePalette(prefs?.MobilePalette);
                    icon.Set(set.Icons[k], palette.Colors[k]); view.Icon = icon;
                }
                else view.Icon = new PNPlaystyleIcon();
                Stretch(view.Icon); view.Button.Add(view.Icon);
                view.Button.RegisterCallback<PointerEnterEvent>(_ => view.Hover = true); view.Button.RegisterCallback<PointerLeaveEvent>(_ => view.Hover = false);
                view.Button.RegisterCallback<FocusInEvent>(_ => SelectSlot(captured));
                ring.Add(view.Button); slots.Add(view);
            }
        if (slots.Count > 0) { slotIndex = Math.Max(0, slots.FindIndex(s => s.Slot == previous)); }
        if (tab == SkillsTab) ShowRing(true); else { ring.style.display = DisplayStyle.None; ringLeaving = false; }
    }

    private void ShowRing(bool animate)
    {
        ringLeaving = false; ring.style.display = slots.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None; ringStart = animate ? time : -10f;
    }
    private void HideRing(bool animate)
    {
        if (!animate || ring.style.display == DisplayStyle.None) { ring.style.display = DisplayStyle.None; ringLeaving = false; return; }
        ringLeaving = true; ringLeaveStart = time;
    }

    // ---- right panel ----

    private void RenderPanel(bool animate)
    {
        if (disposed) return;
        rendering = true;
        CloseTip(); ResetStagger(); body.Clear(); lineText.Clear(); linkRects.Clear(); linkAreas.Clear(); linkKeywords.Clear(); underlines.Clear(); lineActive.Clear();
        nameLabel.style.display = tab == StatsTab ? DisplayStyle.Flex : DisplayStyle.None;
        if (tab == StatsTab)
        {
            if (entries.Count == 0) body.Add(emptyLabel);
            else { body.Add(descriptionLabel); body.Add(divider); body.Add(statsBox); }
        }
        else BuildSkills();
        scroll.scrollOffset = Vector2.zero;
        rendering = false;
        barCheck = 3;
        if (animate) StartStagger();
    }

    private void BuildSkills()
    {
        IReadOnlyList<PNSkillPageBlock> blocks = null;
        if (skillText != null && slotIndex >= 0)
            try { blocks = skillText.Blocks(slots[slotIndex].Slot); } catch (Exception e) { Debug.LogException(e); blocks = null; }
        if (blocks == null || blocks.Count == 0) return;
        for (int k = 0; k < blocks.Count; k++)
        {
            var b = blocks[k];
            var block = new VisualElement { name = "pn-char-block", pickingMode = PickingMode.Ignore }; block.AddToClassList("pn-char-block");
            if (k > 0) block.Add(Divider("pn-char-block-divider", 6, 10));
            var head = new VisualElement { pickingMode = PickingMode.Ignore }; head.style.flexDirection = FlexDirection.Row; head.style.alignItems = Align.Center; head.style.marginBottom = 2;
            if (b.StateForm)
            {
                var star = new PNSparkleGlyph(true, true, Color.white) { name = "pn-char-block-star" }; star.style.width = 13; star.style.height = 13; star.style.marginRight = 6; star.style.flexShrink = 0;
                star.SetGlow(new Color(.725f, .635f, .878f)); head.Add(star);
            }
            var title = new Label(b.Title) { name = "pn-char-block-title", pickingMode = PickingMode.Ignore }; title.style.fontSize = 20; title.style.color = Ink; title.style.whiteSpace = WhiteSpace.Normal; title.style.flexShrink = 1;
            // The tabs' font (Philosopher Regular) in dark ink.
            if (regular != null) title.style.unityFontDefinition = FontDefinition.FromFont(regular);
            head.Add(title); block.Add(head);
            if (b.Condition.Count > 0)
            {
                // The condition line names the state and kinds without links (user, 2026-12-04: tapping them there added nothing).
                var condition = Line("pn-char-block-condition", "", b.Condition, false); condition.style.fontSize = 12; condition.style.color = Ink2; condition.style.marginBottom = 8; block.Add(condition);
            }
            foreach (var part in b.Parts)
            {
                var line = Line("pn-char-block-part", part.Label, part.Runs, true); line.style.fontSize = 13; line.style.color = Body; line.style.marginBottom = 7; block.Add(line);
            }
            body.Add(block);
        }
    }

    // A rich-text line of runs: numbers orange, damage and elements in their registered panel colour, links bold blue-grey ink, underlined and tappable (<link>).
    private Label Line(string name, string label, IReadOnlyList<PNSkillPageRun> runs, bool links)
    {
        var line = new Label { name = name, enableRichText = true, pickingMode = PickingMode.Position }; line.style.whiteSpace = WhiteSpace.Normal;
        var ids = new string[runs.Count];
        if (links)
            for (int i = 0; i < runs.Count; i++)
                if (runs[i].Kind == PNSkillPageRunKind.Keyword) { ids[i] = "k" + (linkCounter++); linkKeywords[ids[i]] = runs[i]; }
        VisualElement under = null;
        if (links)
        {
            // One thin line under each link, the link's ink at .4 (the open word's orange at .55), drawn by the label itself: a child element
            // would make the label a layout parent and stop it measuring its text.
            under = line;
            line.generateVisualContent += ctx =>
            {
                if (!underlines.TryGetValue(line, out var segments) || segments.Count == 0) return;
                lineActive.TryGetValue(line, out var active);
                var p = ctx.painter2D; p.lineWidth = 1f; p.lineCap = LineCap.Butt;
                foreach (var s in segments)
                {
                    p.strokeColor = s.id == active ? new Color(.706f, .38f, .169f, .55f) : new Color(45 / 255f, 81 / 255f, 99 / 255f, .4f);
                    p.BeginPath(); p.MoveTo(new Vector2(s.x0, s.y)); p.LineTo(new Vector2(s.x1, s.y)); p.Stroke();
                }
            };
        }
        Func<string, string> text = active => { if (under != null) { lineActive[line] = active; under.MarkDirtyRepaint(); } return Rich(label, runs, ids, active); };
        line.text = text(null);
        if (links)
        {
            lineText[line] = text;
            line.RegisterCallback<PointerDownLinkTagEvent>(e => { pendingLink = e.linkID; pendingLabel = line; linkDowns++; });
            // UI Toolkit did not send the link events in the checked Player (mouse and touch, 6000.6.3), so a press is also tested against the
            // keyword glyph bounds recorded below; whichever reports first wins, both give the same link.
            line.RegisterCallback<PointerDownEvent>(e =>
            {
                lineDowns++;
                if (!linkAreas.TryGetValue(line, out var areas)) return;
                foreach (var area in areas)
                {
                    var r = area.Value; r.xMin -= 2; r.xMax += 2; r.yMin -= 3; r.yMax += 3;
                    if (r.Contains(e.localPosition)) { pendingLink = area.Key; pendingLabel = line; return; }
                }
            });
            line.PostProcessTextVertices = glyphs =>
            {
                if (!linkRects.TryGetValue(line, out var rects)) linkRects[line] = rects = new Dictionary<string, Rect>(); else rects.Clear();
                if (!linkAreas.TryGetValue(line, out var areas)) linkAreas[line] = areas = new List<KeyValuePair<string, Rect>>(); else areas.Clear();
                var perLine = new Dictionary<string, Rect>(); var baseline = new Dictionary<string, float>();
                foreach (var g in glyphs)
                {
                    if (string.IsNullOrEmpty(g.linkID)) continue;
                    float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                    for (int v = 0; v < g.vertices.Length; v++) { var p = g.vertices[v].position; x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y); x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y); }
                    var r = Rect.MinMaxRect(x0, y0, x1, y1);
                    string key = g.linkID + "/" + g.line;
                    // The baseline of a link on a text line: the highest glyph bottom (letters without descenders end on it, padding included).
                    if (x1 > x0 + .5f) baseline[key] = baseline.TryGetValue(key, out var b) ? Mathf.Min(b, y1) : y1;
                    perLine[key] = perLine.TryGetValue(key, out var lineRect) ? Rect.MinMaxRect(Mathf.Min(lineRect.xMin, r.xMin), Mathf.Min(lineRect.yMin, r.yMin), Mathf.Max(lineRect.xMax, r.xMax), Mathf.Max(lineRect.yMax, r.yMax)) : r;
                    // The first line the word sits on is where the tip points (a wrapped keyword keeps its first part).
                    if (!rects.TryGetValue(g.linkID, out var have)) rects[g.linkID] = r;
                    else if (Mathf.Abs(r.center.y - have.center.y) < have.height * .5f) rects[g.linkID] = Rect.MinMaxRect(Mathf.Min(have.xMin, r.xMin), Mathf.Min(have.yMin, r.yMin), Mathf.Max(have.xMax, r.xMax), Mathf.Max(have.yMax, r.yMax));
                }
                foreach (var pair in perLine) areas.Add(new KeyValuePair<string, Rect>(pair.Key.Substring(0, pair.Key.IndexOf('/')), pair.Value));
                var fresh = new List<(string id, float x0, float x1, float y)>();
                foreach (var pair in perLine)
                {
                    float y = (baseline.TryGetValue(pair.Key, out var b) ? b : pair.Value.yMax) + UnderlineDrop;
                    fresh.Add((pair.Key.Substring(0, pair.Key.IndexOf('/')), pair.Value.xMin + 1f, pair.Value.xMax - 1f, Mathf.Round(y) + .5f));
                }
                // Text vertices are made while the panel renders, when a repaint may not be requested: when the lines moved, ask on the next
                // scheduler tick (the repaint makes the same vertices again, so it asks once).
                bool moved = !underlines.TryGetValue(line, out var old) || old.Count != fresh.Count;
                for (int i = 0; !moved && i < fresh.Count; i++) moved = old[i] != fresh[i];
                underlines[line] = fresh;
                if (moved) line.schedule.Execute(line.MarkDirtyRepaint);
            };
        }
        return line;
    }

    private static string Rich(string label, IReadOnlyList<PNSkillPageRun> runs, string[] ids, string active)
    {
        var s = new StringBuilder();
        if (!string.IsNullOrEmpty(label)) s.Append("<b><color=").Append(InkHex).Append('>').Append(Escape(label)).Append("</color></b> ");
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i]; string text = Escape(run.Text);
            switch (run.Kind)
            {
                case PNSkillPageRunKind.Number: s.Append("<nobr><b><color=").Append(NumberHex).Append('>').Append(text).Append("</color></b></nobr>"); break;
                case PNSkillPageRunKind.Damage:
                case PNSkillPageRunKind.Element: s.Append("<b><color=").Append(run.Color.HasValue ? run.Color.Value.ToHex() : InkHex).Append('>').Append(text).Append("</color></b>"); break;
                // A fixed term without a tip (skill kinds): bold ink, never a link.
                case PNSkillPageRunKind.Term: s.Append("<b><color=").Append(InkHex).Append('>').Append(text).Append("</color></b>"); break;
                case PNSkillPageRunKind.Keyword:
                    // A keyword on a line without links is plain bold ink: only what can be tapped looks like a link.
                    if (ids[i] == null) { s.Append("<b><color=").Append(InkHex).Append('>').Append(text).Append("</color></b>"); break; }
                    string colour = ids[i] == active ? NumberHex : LinkHex;
                    s.Append("<link=\"").Append(ids[i]).Append("\"><b><color=").Append(colour).Append('>').Append(text).Append("</color></b></link>");
                    break;
                default: s.Append(text); break;
            }
        }
        return s.ToString();
    }
    private static string Escape(string text) => text.IndexOf('<') < 0 ? text : text.Replace("<", "<noparse><</noparse>");

    // ---- line-by-line entry of the panel content (PNMenuMotion.Enter per row) ----

    private void StartStagger()
    {
        staggerItems.Clear();
        foreach (var child in body.Children())
        {
            if (child == statsBox) foreach (var row in statsBox.Children()) staggerItems.Add(row);
            else if (child.ClassListContains("pn-char-block")) foreach (var row in child.Children()) staggerItems.Add(row);
            else staggerItems.Add(child);
        }
        if (tab == StatsTab && nameLabel.style.display != DisplayStyle.None) staggerItems.Insert(0, nameLabel);
        staggerStart = time; ApplyStagger();
    }
    private void ApplyStagger()
    {
        if (staggerStart < 0) return;
        float elapsed = time - staggerStart; bool done = true;
        for (int i = 0; i < staggerItems.Count; i++)
        {
            float delay = .06f + Mathf.Min(i, 14) * .05f;
            PNMenuMotion.Enter(elapsed, delay, out float alpha, out float y);
            staggerItems[i].style.opacity = alpha; staggerItems[i].style.translate = new Translate(0, y);
            if (elapsed < delay + PNMenuMotion.EnterDuration) done = false;
        }
        if (done) ResetStagger();
    }
    private void ResetStagger()
    {
        foreach (var e in staggerItems) { e.style.opacity = StyleKeyword.Null; e.style.translate = StyleKeyword.Null; }
        staggerItems.Clear(); staggerStart = -1f;
    }

    // ---- keyword tip ----

    private void Watch(IPanel panel)
    {
        if (watchedPanel != null) watchedPanel.visualTree.UnregisterCallback<PointerDownEvent>(AnyDown, TrickleDown.TrickleDown);
        watchedPanel = panel;
        if (watchedPanel != null) watchedPanel.visualTree.RegisterCallback<PointerDownEvent>(AnyDown, TrickleDown.TrickleDown);
    }
    private int downs, linkDowns, lineDowns;
    // Press counters for reviews: presses seen by the panel, presses on a keyword line, link events.
    public string PressDebug => "downs=" + downs + " lineDowns=" + lineDowns + " links=" + linkDowns;
    private void AnyDown(PointerDownEvent e) { downFrame = Time.frameCount; downs++; downPosition = e.position; }

    // A press resolves a frame later: on a link it opens (or flashes) a section, inside the tip elsewhere it does nothing (the stack may scroll),
    // anywhere else it closes the whole stack.
    private void ResolvePress()
    {
        if (pendingLink == null && (downFrame < 0 || Time.frameCount <= downFrame)) return;
        string link = pendingLink; var label = pendingLabel;
        bool inTip = sections.Count > 0 && tipBox.worldBound.Contains(downPosition);
        pendingLink = null; pendingLabel = null; downFrame = -1;
        if (link == null || !linkKeywords.TryGetValue(link, out var run) || label == null || !lineText.ContainsKey(label))
        {
            // A folded title inside the tip goes back to that section: the ones below it close and it opens again.
            int folded = inTip ? sections.FindIndex(t => t.Folded && t.Name.worldBound.Contains(downPosition)) : -1;
            if (folded >= 0) { sections[folded].Press = time; Truncate(folded + 1, true); ScrollLater(sections[folded].Element); return; }
            if (!inTip) CloseTip(); return;
        }
        int from = sections.FindIndex(t => t.Lines.Contains(label));
        if (from < 0)
        {
            // A word of the panel: the same word again closes, another one starts a new stack.
            bool same = sections.Count > 0 && sections[0].Link == link;
            CloseTip(); if (!same) AddSection(label, link, run);
            return;
        }
        int have = sections.FindIndex(t => t.Kind == run.Link && t.Id == run.Keyword);
        if (have >= 0) { sections[have].Flash = time; Flashes++; GlideTo(sections[have].Element); return; }
        Truncate(from + 1, true);
        // A full stack: the new section takes the last one's place.
        if (sections.Count >= MaxTipSections) Truncate(MaxTipSections - 1, true);
        AddSection(label, link, run);
    }

    private void AddSection(Label owner, string link, PNSkillPageRun run)
    {
        PNSkillPageTipView view;
        try { view = skillText.Tip(run.Link, run.Keyword); } catch (Exception e) { Debug.LogException(e); return; }
        var t = new TipSection { Link = link, Owner = owner, Kind = run.Link, Id = run.Keyword, Start = time };
        var element = new VisualElement { name = "pn-char-tip-section", pickingMode = PickingMode.Ignore }; Round(element, 8); element.style.flexShrink = 0;
        var content = new VisualElement { name = "pn-char-tip-content", pickingMode = PickingMode.Ignore }; content.style.flexShrink = 0; t.Content = content;
        if (sections.Count > 0) { var line = Divider("pn-char-tip-divider", 8, 8); line.style.unityBackgroundImageTintColor = TipLine; content.Add(line); }
        t.Title = Capital(view.Name);
        var name = new Label(t.Title) { name = "pn-char-tip-name", pickingMode = PickingMode.Ignore, enableRichText = true }; t.Name = name;
        name.style.fontSize = 13; name.style.color = Ink; name.style.unityFontStyleAndWeight = FontStyle.Bold; name.style.whiteSpace = WhiteSpace.Normal; Round(name, 6);
        content.Add(name);
        t.Body = new VisualElement { name = "pn-char-tip-body", pickingMode = PickingMode.Ignore }; t.Body.style.overflow = Overflow.Hidden; t.Body.style.flexShrink = 0;
        t.Inner = new VisualElement { name = "pn-char-tip-inner", pickingMode = PickingMode.Ignore }; t.Inner.style.flexShrink = 0; t.Inner.style.paddingTop = 3;
        t.Body.Add(t.Inner); content.Add(t.Body); element.Add(content);
        void Add(string lineName, IReadOnlyList<PNSkillPageRun> runs, float size, Color color, float top)
        {
            if (runs.Count == 0) return;
            var line = Line(lineName, "", runs, true); line.style.fontSize = size; line.style.color = color; line.style.marginTop = top;
            t.Inner.Add(line); t.Lines.Add(line);
        }
        Add("pn-char-tip-meta", view.Meta, 11.5f, Ink2, 0f);
        Add("pn-char-tip-text", view.Runs, 12.5f, Body, view.Meta.Count > 0 ? 3f : 0f);
        Add("pn-char-tip-traits", view.Traits, 12f, Body, 5f);
        t.Element = element; tipScroll.contentContainer.Add(element); sections.Add(t); tipBarCheck = 3;
        if (sections.Count == 1)
        {
            tipLink = link; tipOwner = owner;
            tipWrap.style.display = DisplayStyle.Flex; tipWrap.style.opacity = 0; tipStart = time;
        }
        else
        {
            element.style.opacity = 0; element.style.height = 0; element.style.overflow = Overflow.Hidden; t.Opening = true;
            // Inside a 0-high parent the content is laid out at 0 too; absolute (full width) keeps its natural height to grow towards.
            content.style.position = Position.Absolute; content.style.left = 0; content.style.right = 0; content.style.top = 0;
            // Brought into view once the folds and closings around it have settled.
            ScrollLater(element);
        }
        Highlight();
    }

    // Removes the sections from `keep` on (their lines leave the link maps).
    // `animate`: inside an open stack the removed sections collapse first (the whole stack closing removes them at once).
    private void Truncate(int keep, bool animate = false)
    {
        for (int i = sections.Count - 1; i >= keep; i--)
        {
            var t = sections[i];
            foreach (var line in t.Lines) { lineText.Remove(line); linkRects.Remove(line); linkAreas.Remove(line); underlines.Remove(line); lineActive.Remove(line); }
            sections.RemoveAt(i);
            float from = t.Element.layout.height;
            if (animate && float.IsFinite(from) && from > 1f)
            {
                t.Element.style.overflow = Overflow.Hidden; t.Element.style.height = from;
                closing.Add(new ClosingSection { Element = t.Element, Start = time, From = from });
            }
            else t.Element.RemoveFromHierarchy();
        }
        if (!animate) { foreach (var c in closing) c.Element.RemoveFromHierarchy(); closing.Clear(); }
        Highlight();
    }
    private void ScrollLater(VisualElement target) { scrollTarget = target; scrollAt = time + FoldSeconds + .02f; }
    // ScrollTo finds the offset that shows the target; the stack glides there instead of jumping.
    private void GlideTo(VisualElement target)
    {
        float from = tipScroll.scrollOffset.y; tipScroll.ScrollTo(target); float to = tipScroll.scrollOffset.y;
        if (Mathf.Abs(to - from) < .5f) return;
        tipScroll.scrollOffset = new Vector2(0f, from); scrollFrom = from; scrollTo = to; scrollSet = from; scrollStart = time;
    }

    // The word that opened each section shows in the active colour; the others go back to link ink.
    private void Highlight()
    {
        Fold();
        if (tipOwner != null && lineText.TryGetValue(tipOwner, out var rootText)) tipOwner.text = rootText(sections.Count > 0 ? sections[0].Link : null);
        foreach (var t in sections) foreach (var line in t.Lines) if (lineText.TryGetValue(line, out var text)) line.text = text(null);
        for (int i = 1; i < sections.Count; i++) if (sections[i].Owner != null && lineText.TryGetValue(sections[i].Owner, out var text)) sections[i].Owner.text = text(sections[i].Link);
    }

    // Sections above the last OpenTipSections show only their title (with a small mark that they open again when tapped).
    private void Fold()
    {
        for (int i = 0; i < sections.Count; i++)
        {
            var t = sections[i]; bool folded = i < sections.Count - OpenTipSections;
            if (t.Folded == folded) continue;
            t.Folded = folded;
            // From the height shown now to 0 (fold) or to the measured body (unfold), on the pause menu's curve.
            float now = t.Body.layout.height; t.FoldFrom = float.IsFinite(now) ? now : 0f;
            t.Body.style.height = t.FoldFrom; t.FoldStart = time; t.Animating = true;
            t.Name.text = folded ? t.Title + " <color=#2d516399>›</color>" : t.Title; t.Name.style.color = folded ? Ink2 : Ink;
        }
    }
    // Reviews: how many sections are folded, and where a section's title is on screen.
    public int FoldedTips { get { int n = 0; foreach (var t in sections) if (t.Folded) n++; return n; } }
    public bool TipTitle(int section, out Vector2 point)
    {
        point = default;
        if (section < 0 || section >= sections.Count || sections[section].Name == null) return false;
        point = sections[section].Name.worldBound.center; return true;
    }

    private void CloseTip()
    {
        Truncate(0); tipY = float.NaN; scrollTarget = null; scrollAt = -1f; scrollStart = -1f;
        if (tipOwner != null && lineText.TryGetValue(tipOwner, out var text)) tipOwner.text = text(null);
        tipLink = null; tipOwner = null; tipWrap.style.display = DisplayStyle.None;
    }

    // Vietnamese names are lowercase (they sit inside sentences); a tip title starts with a capital.
    private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

    private void PlaceTip(float h)
    {
        if (tipLink == null || tipOwner == null) return;
        tipWrap.style.width = Phone ? 250f : 270f;
        tipBox.style.maxHeight = Mathf.Max(60f, TipLimit > 0f ? Mathf.Min(TipLimit, h - 16f) : h - 16f);
        float tw = tipBox.layout.width, th = tipBox.layout.height;
        if (!float.IsFinite(tw) || !float.IsFinite(th) || th < 2) { tipWrap.style.opacity = 0; return; }
        Rect word = linkRects.TryGetValue(tipOwner, out var rects) && rects.TryGetValue(tipLink, out var r) ? r : tipOwner.contentRect;
        float mid = root.WorldToLocal(tipOwner.LocalToWorld(word.center)).y;
        // The first section sits level with the word; the stack grows downward and moves up only when it reaches the bottom.
        float first = sections.Count > 0 && float.IsFinite(sections[0].Element.layout.height) ? sections[0].Element.layout.height + 22f : th;
        float y = Mathf.Clamp(mid - Mathf.Min(first, th) * .5f, 8f, Mathf.Max(8f, h - th - 8f));
        // The box glides to a new place when its height changes (folds, closings) instead of jumping; the first frame places it directly.
        tipY = float.IsNaN(tipY) || time - tipStart < .05f ? y : Mathf.Lerp(tipY, y, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 16f)); y = tipY;
        float u = PNMenuMotion.Curve(Mathf.Clamp01((time - tipStart) / .2f), .22f, .72f, .18f, 1f);
        tipWrap.style.left = info.layout.xMin - 16f - tw + 8f * (1f - u); tipWrap.style.top = y;
        tipNotch.style.top = Mathf.Clamp(mid - y, 14f, th - 14f) - 5f;
        tipWrap.style.opacity = u * screenAlpha;
        // A ScrollTo made before the layout settled can leave an offset past the real range (the top section cut, nothing to scroll): clamp it.
        float range = Mathf.Max(0f, tipScroll.contentContainer.layout.height - tipScroll.contentViewport.layout.height);
        if (float.IsFinite(range) && tipScroll.scrollOffset.y > range + .5f) tipScroll.scrollOffset = new Vector2(0f, range);
        if (tipBarCheck > 0 && --tipBarCheck == 0 && tipScroll.contentContainer.layout.height > tipScroll.contentViewport.layout.height + 2f) tipBarUntil = time + 1.2f;
        var tipBar = tipScroll.verticalScroller;
        // Never shown when the stack fits (the clamp above also moves the scroller).
        tipBar.style.opacity = Mathf.MoveTowards(tipBar.resolvedStyle.opacity, time < tipBarUntil && range > 2f ? 1f : 0f, Time.unscaledDeltaTime / .25f);
        // Folds and unfolds: body height and alpha on the pause menu's curve; an open body goes back to its natural height when done.
        foreach (var t in sections)
        {
            if (t.Animating)
            {
                float k = PNMenuMotion.Curve(Mathf.Clamp01((time - t.FoldStart) / FoldSeconds), .22f, .72f, .18f, 1f);
                float target = t.Folded ? 0f : t.Inner.layout.height;
                if (!float.IsFinite(target)) target = 0f;
                t.Body.style.height = Mathf.Lerp(t.FoldFrom, target, k); t.Body.style.opacity = t.Folded ? 1f - k : k;
                if (k >= 1f) { t.Animating = false; t.Body.style.height = t.Folded ? new StyleLength(0f) : new StyleLength(StyleKeyword.Auto); }
            }
            // A pressed folded title lights up briefly (like the pause buttons' press).
            float glow = 1f - Mathf.Clamp01((time - t.Press) / .35f);
            t.Name.style.backgroundColor = glow > 0f ? new Color(1, 1, 1, .45f * glow) : Color.clear;
        }
        for (int i = closing.Count - 1; i >= 0; i--)
        {
            var c = closing[i]; float k = PNMenuMotion.Curve(Mathf.Clamp01((time - c.Start) / FoldSeconds), .22f, .72f, .18f, 1f);
            c.Element.style.height = c.From * (1f - k); c.Element.style.opacity = 1f - k;
            if (k >= 1f) { c.Element.RemoveFromHierarchy(); closing.RemoveAt(i); }
        }
        if (scrollTarget != null && time >= scrollAt) { if (scrollTarget.parent != null) GlideTo(scrollTarget); scrollTarget = null; }
        if (scrollStart >= 0f)
        {
            // The wheel or a finger takes over: the glide stops.
            if (Mathf.Abs(tipScroll.scrollOffset.y - scrollSet) > .5f) scrollStart = -1f;
            else
            {
                float k = PNMenuMotion.Curve(Mathf.Clamp01((time - scrollStart) / .25f), .22f, .72f, .18f, 1f);
                scrollSet = Mathf.Lerp(scrollFrom, scrollTo, k); tipScroll.scrollOffset = new Vector2(0f, scrollSet);
                if (k >= 1f) scrollStart = -1f;
            }
        }
        for (int i = 0; i < sections.Count; i++)
        {
            var t = sections[i];
            if (t.Opening)
            {
                // Height from 0 to the natural content, alpha with it; then back to auto height.
                float k = PNMenuMotion.Curve(Mathf.Clamp01((time - t.Start) / FoldSeconds), .22f, .72f, .18f, 1f);
                float full = t.Content.layout.height; if (!float.IsFinite(full)) full = 0f;
                t.Element.style.height = full * k; t.Element.style.opacity = k;
                if (k >= 1f) { t.Opening = false; t.Element.style.height = StyleKeyword.Auto; t.Element.style.overflow = Overflow.Visible; t.Content.style.position = Position.Relative; }
            }
            // A link already in the chain flashes its section instead of adding it again.
            float f = 1f - Mathf.Clamp01((time - t.Flash) / .6f);
            t.Element.style.backgroundColor = f > 0f ? new Color(1, 1, 1, .55f * f) : Color.clear;
        }
    }

    // ---- portrait ----

    // The aura and the motes glide to the new character's colour (0.35 s) instead of jumping.
    private Color shownTint; private bool tintShown; private IVisualElementScheduledItem tintFade;
    private void ShowTint(Color c)
    {
        shownTint = c; tintShown = true;
        aura.style.unityBackgroundImageTintColor = new Color(c.r, c.g, c.b, .5f);
        var moteColor = Color.Lerp(c, Color.white, .45f);
        foreach (var m in moteList) m.Element.style.backgroundColor = moteColor;
    }
    private void FadeTint(Color target, bool animate)
    {
        tintFade?.Pause();
        if (!animate || !tintShown) { ShowTint(target); return; }
        var from = shownTint; float start = time;
        tintFade = aura.schedule.Execute(() => { float k = Mathf.Clamp01((time - start) / .35f); k = k * k * (3 - 2 * k); ShowTint(Color.Lerp(from, target, k)); }).Every(16).Until(() => time - start >= .36f);
    }

    private void ShowPortrait(PNPlayableEntry entry, bool animate, int direction = 0)
    {
        fade?.Pause();
        void Apply()
        {
            portraitInner.Clear(); portraitInner.style.backgroundImage = StyleKeyword.None;
            Texture2D texture = string.IsNullOrEmpty(entry.Settings.Art) ? null : Resources.Load<Texture2D>(entry.Settings.Art);
            Sprite sprite = texture == null && !string.IsNullOrEmpty(entry.Definition.PortraitPath) ? Resources.Load<Sprite>(entry.Definition.PortraitPath) : null;
            // The frame takes the picture's own proportions (layout below), so a wide drawing is not shrunk into the old 0.55 slot.
            portraitAspect = DefaultPortraitAspect; groundShadowShown = true;
            if (texture != null) { portraitInner.style.backgroundImage = texture; portraitInner.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain); portraitAspect = texture.width / (float)texture.height; }
            else if (sprite != null) { portraitInner.style.backgroundImage = new StyleBackground(sprite); portraitInner.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain); portraitAspect = sprite.rect.width / sprite.rect.height; groundShadowShown = false; }   // a head icon has no feet
            else portraitInner.Add(new Silhouette(new Color(1f, 1f, 1f, .85f)));   // white default like the HUD's (user 2026-12-06), never a dark figure
        }
        switchStar.style.opacity = 0; portraitInner.style.translate = new Translate(0, 0);
        if (!animate) { Apply(); portraitInner.style.opacity = 1; return; }
        // Slide and fade (user 2026-12-06): the old picture slides 24 px away from the side the new character stands on while it fades (0.14 s), the new one slides in from that side (0.26 s);
        // a plump star flashes over its head (turning 90 degrees) as it arrives.
        float start = time; bool swapped = false; const float Slide = 24f;
        fade = portrait.schedule.Execute(() =>
        {
            float t = time - start;
            if (t < .14f)
            {
                float k = t / .14f; k = k * k * (3 - 2 * k);
                portraitInner.style.opacity = 1f - k; portraitInner.style.translate = new Translate(-direction * Slide * k, 0);
            }
            else
            {
                if (!swapped) { swapped = true; Apply(); }
                float k = Mathf.Clamp01((t - .14f) / .26f), e = k * k * (3 - 2 * k);
                portraitInner.style.opacity = k; portraitInner.style.translate = new Translate(direction * Slide * (1f - e), 0);
                float u = Mathf.Clamp01((t - .14f) / .42f), pulse = Mathf.Sin(u * Mathf.PI);
                switchStar.style.opacity = pulse; switchStar.style.scale = new Scale(Vector2.one * (.3f + .9f * pulse)); switchStar.style.rotate = new Rotate(Angle.Degrees(90f * u));
            }
        }).Every(16).Until(() => time - start >= .58f);
    }

    private sealed class Silhouette : VisualElement
    {
        private readonly Color color;
        public Silhouette(Color color) { this.color = color; pickingMode = PickingMode.Ignore; style.position = Position.Absolute; style.left = 0; style.right = 0; style.top = 0; style.bottom = 0; generateVisualContent += Draw; }
        private void Draw(MeshGenerationContext context)
        {
            var p = context.painter2D; var r = contentRect; float w = r.width, h = r.height;
            p.fillColor = color;
            p.BeginPath(); p.Arc(new Vector2(r.x + w * .5f, r.y + h * .22f), w * .19f, Angle.Degrees(0), Angle.Degrees(360)); p.ClosePath(); p.Fill();
            p.BeginPath(); p.MoveTo(new Vector2(r.x + w * .12f, r.yMax)); p.BezierCurveTo(new Vector2(r.x + w * .12f, r.y + h * .45f), new Vector2(r.x + w * .3f, r.y + h * .42f), new Vector2(r.x + w * .5f, r.y + h * .42f));
            p.BezierCurveTo(new Vector2(r.x + w * .7f, r.y + h * .42f), new Vector2(r.x + w * .88f, r.y + h * .45f), new Vector2(r.x + w * .88f, r.yMax)); p.ClosePath(); p.Fill();
        }
    }

    private float stripLayoutWidth;
    private const float DefaultPortraitAspect = .55f;   // the silhouette's frame, and the old frame for every picture
    private float portraitAspect = DefaultPortraitAspect;
    private VisualElement groundShadow; private Texture2D groundShadowTexture; private bool groundShadowShown;
    // Link blue-grey, not black, so it reads as a soft shade on the light screen.
    private static readonly Color GroundShadowColor = new Color(45 / 255f, 81 / 255f, 99 / 255f, .30f);
    private static Texture2D GroundShadowTexture()
    {
        const int w = 128, h = 32;
        var texture = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "Character ground shadow", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + .5f) / w * 2f - 1f, v = (y + .5f) / h * 2f - 1f, d = Mathf.Clamp01(Mathf.Sqrt(u * u + v * v));
                float a = 1f - d * d; pixels[y * w + x] = new Color(1, 1, 1, a * a);   // soft ellipse, densest in the middle
            }
        texture.SetPixels(pixels); texture.Apply(false, true); return texture;
    }
    // Tip colours: lighter than the shared panel grey (never white), a softer rim, dividers and thumb in the link's blue-grey.
    private static readonly Color TipSurface = new Color(224 / 255f, 230 / 255f, 233 / 255f, .90f), TipRim = new Color(1, 1, 1, .8f),
        TipLine = new Color(45 / 255f, 81 / 255f, 99 / 255f, .2f);
    private Texture2D tipGlow;
    // The tip glow: a white rounded rectangle (the box's 14 px corners) that fades out over TipGlowReach px, drawn nine-sliced so it follows the box at any height.
    private const int TipGlowSize = 64, TipGlowReach = 18;
    // How far under the glyph bottoms the underline sits (the glyph quads carry their own padding).
    private const float UnderlineDrop = 1f;
    private static Texture2D TipGlowTexture()
    {
        const int n = TipGlowSize; const float inner = TipGlowReach, radius = 14f, peak = .42f, sigma = 7f;
        var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "Character tip glow", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                // Distance outside the rounded box whose edges sit `inner` px in and whose corner centres sit at the slice line (n / 2).
                float px = x + .5f, py = y + .5f;
                float dx = Mathf.Max(0f, Mathf.Max(inner + radius - px, px - (n - inner - radius))), dy = Mathf.Max(0f, Mathf.Max(inner + radius - py, py - (n - inner - radius)));
                float d = Mathf.Max(0f, Mathf.Sqrt(dx * dx + dy * dy) - radius);
                pixels[y * n + x] = new Color(1, 1, 1, peak * Mathf.Exp(-(d * d) / (2f * sigma * sigma)));
            }
        texture.SetPixels(pixels); texture.Apply(false, true); return texture;
    }
    // 128 x 1 white texture whose alpha rises from 0 at the ends to .9 in the middle.
    private static Texture2D FeatherTexture()
    {
        const int n = 128; var texture = new Texture2D(n, 1, TextureFormat.RGBA32, false) { name = "Character divider", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color[n]; for (int i = 0; i < n; i++) { float x = (i + .5f) / n, edge = Mathf.Min(x, 1f - x) * 2f; pixels[i] = new Color(1, 1, 1, .9f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(edge * 2.2f))); }
        texture.SetPixels(pixels); texture.Apply(false, true); return texture;
    }

    private float StripWidth => stripLayoutWidth;
    private float TrackWidth => circles.Count * (64f + 18f) - 18f;
    private float ClampStrip(float x) { float w = StripWidth, t = TrackWidth; return t + 2 * StripPad <= w ? (w - t) * .5f - StripPad : Mathf.Clamp(x, w - t - 2 * StripPad, 0f); }
    private void ApplyStrip() { track.style.translate = new Translate(stripX, 0); }
    private void CenterStrip(int i)
    {
        if (circles.Count == 0) return;
        float center = i * (64f + 18f) + 32f; stripX = ClampStrip(StripWidth * .5f - center - StripPad); ApplyStrip();
    }

    // A landscape phone: the stage is much wider than 16:9 (2400 x 1080 gives about 1430 x 645 panel units at the 1280 x 720 reference).
    public bool Phone { get; private set; }
    private float starY = float.NaN;

    public void Tick(float dt)
    {
        if (disposed) return;
        time += dt;
        // Clock-only parts first: they must finish even before (or without) a layout.
        if (ringLeaving && time - ringLeaveStart >= .2f) { ringLeaving = false; ring.style.display = DisplayStyle.None; }
        ApplyStagger();
        ResolvePress();
        float w = root.resolvedStyle.width, h = root.resolvedStyle.height;
        if (!float.IsFinite(w) || !float.IsFinite(h) || w < 2 || h < 2) return;
        Phone = w / h >= 1.95f;
        // Layout that depends on the stage size.
        float stripWidth = Mathf.Min(w * .64f, 540f);
        if (Mathf.Abs(strip.resolvedStyle.width - stripWidth) > .5f || strip.style.width.value.value != stripWidth)
        { stripLayoutWidth = stripWidth; strip.style.width = stripWidth; strip.style.marginLeft = -stripWidth * .5f; if (index >= 0) CenterStrip(index); }
        // Height .52 (phone .40) keeps the picture inside the skill ring's icons (ring radius .316h, phone .267h); the width follows the picture,
        // capped so a wide drawing stays clear of the side icons.
        float centerY = Phone ? .51f : .53f, ph = h * (Phone ? .40f : .52f), pw = Mathf.Min(ph * portraitAspect, h * (Phone ? .34f : .46f));
        portrait.style.top = Length.Percent(centerY * 100f);
        portrait.style.width = pw; portrait.style.height = ph; portrait.style.marginLeft = -pw * .5f; portrait.style.marginTop = -ph * .5f;
        // The shadow sits under the drawn picture (Contain: a capped wide picture is shorter than its frame), a little above its lowest edge, and fades with it.
        float drawnH = Mathf.Min(ph, pw / Mathf.Max(.01f, portraitAspect)), drawnW = drawnH * portraitAspect, sw = drawnW * .62f, sh = Mathf.Max(10f, drawnH * .07f);
        float feet = ph - (ph - drawnH) * .5f - drawnH * .012f;
        groundShadow.style.width = sw; groundShadow.style.height = sh; groundShadow.style.left = (pw - sw) * .5f; groundShadow.style.top = feet - sh * .5f;
        groundShadow.style.opacity = groundShadowShown ? portraitInner.resolvedStyle.opacity : 0f;
        float D = Mathf.Max(700f, h * 1.9f); dial.style.width = D; dial.style.height = D; dial.style.marginLeft = -D * .5f; dial.style.marginTop = -D * .5f;
        layerA.style.rotate = new Rotate(time / 220f * 360f); layerB.style.rotate = new Rotate(-time / 340f * 360f);
        info.style.width = Mathf.Max(250f, Mathf.Min(320f, w * .3f));
        // On a phone the text reaches down to 10 px above Continue.
        float buttonTop = continueButton.layout.yMin;
        if (Phone && float.IsFinite(buttonTop) && buttonTop > h * .5f) info.style.bottom = h - buttonTop + 10f; else info.style.bottom = Length.Percent(22);
        // Rising motes in the character's lightened accent.
        foreach (var m in moteList)
        {
            m.Y -= m.Speed * dt; m.Phase += dt; if (m.Y < -.05f) { m.Y = 1.05f; m.X = (float)random.NextDouble(); }
            float alpha = Mathf.Clamp01(Mathf.Min(m.Y, 1f - m.Y) * 6f) * .85f * motesAlpha;
            m.Element.style.left = (m.X + Mathf.Sin(m.Phase) * .012f) * w; m.Element.style.top = m.Y * h;
            m.Element.style.width = m.Size; m.Element.style.height = m.Size; m.Element.style.opacity = alpha;
        }
        TickTabs(dt);
        TickRing(dt, w, h, centerY);
        // The thumb shows while the list moves, and for 1.2 s when a longer-than-view panel opens.
        if (barCheck > 0 && --barCheck == 0 && body.layout.height > scroll.contentViewport.layout.height + 2f) barUntil = time + 1.2f;
        float bar = scroll.verticalScroller.resolvedStyle.opacity, barTarget = time < barUntil ? 1f : 0f;
        scroll.verticalScroller.style.opacity = Mathf.MoveTowards(bar, barTarget, dt / .25f);
        PlaceTip(h);
    }

    private void TickTabs(float dt)
    {
        for (int k = 0; k < tabButtons.Count; k++)
        {
            float target = k == tab ? 1f : 0f; tabWeight[k] = Mathf.MoveTowards(tabWeight[k], target, dt / .28f);
            float on = PNMenuMotion.Curve(tabWeight[k], .22f, .72f, .18f, 1f);
            var b = tabButtons[k];
            b.style.fontSize = Mathf.Lerp(15.5f, 20f, on); b.style.letterSpacing = Mathf.Lerp(.5f, 1f, on);
            b.style.color = Color.Lerp(new Color(.243f, .306f, .337f, .74f), Ink, on);
        }
        var chosen = tabButtons[tab]; float y = chosen.layout.center.y;
        if (!float.IsFinite(y)) return;
        if (float.IsNaN(starTo) || float.IsNaN(starY)) { starY = starTo = starFrom = y; tabStar.style.translate = new Translate(0, y); return; }
        starTo = y;
        // Slides to the chosen tab, turning half a turn on the way, and flashes when it lands.
        float t = Mathf.Clamp01((time - starStart) / .46f), e = PNMenuMotion.Curve(t, .22f, .72f, .18f, 1f);
        float pos, rot, scale;
        if (e < .45f) { float k = e / .45f; pos = Mathf.Lerp(starFrom, (starFrom + starTo) * .5f, k); rot = 100f * k; scale = Mathf.Lerp(.85f, .7f, k); }
        else if (e < .82f) { float k = (e - .45f) / .37f; pos = Mathf.Lerp((starFrom + starTo) * .5f, starTo, k); rot = Mathf.Lerp(100f, 180f, k); scale = Mathf.Lerp(.7f, 1.15f, k); }
        else { float k = (e - .82f) / .18f; pos = starTo; rot = 180f; scale = Mathf.Lerp(1.15f, 1f, k); }
        if (t >= 1f) { pos = starTo; rot = 180f; scale = 1f; }
        starY = pos; tabStar.style.translate = new Translate(0, pos); tabStar.style.rotate = new Rotate(rot); tabStar.style.scale = new Scale(Vector2.one * scale);
        float f = Mathf.Clamp01((time - starStart) / .62f), flash, fs;
        if (f < .7f) { flash = 0; fs = .3f; } else if (f < .82f) { float k = (f - .7f) / .12f; flash = .45f * k; fs = Mathf.Lerp(.3f, 1f, k); } else { float k = (f - .82f) / .18f; flash = .45f * (1f - k); fs = Mathf.Lerp(1f, 1.3f, k); }
        tabFlash.style.opacity = flash; tabFlash.style.translate = new Translate(0, pos); tabFlash.style.scale = new Scale(Vector2.one * fs);
    }

    private void TickRing(float dt, float w, float h, float centerY)
    {
        if (ring.style.display == DisplayStyle.None) return;
        float size = Phone ? 46f : 56f, cx = w * .5f, cy = h * centerY, R = (Phone ? .342f : .405f) * h * .78f;
        float leave = ringLeaving ? Mathf.Clamp01((time - ringLeaveStart) / .2f) : 0f;
        float ease = 1f - Mathf.Exp(-dt / .08f), haloEase = 1f - Mathf.Exp(-dt / .1f);
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i]; float a = s.Angle * Mathf.Deg2Rad, x = cx + Mathf.Cos(a) * R, y = cy + Mathf.Sin(a) * R;
            s.Button.style.left = x - size * .5f; s.Button.style.top = y - size * .5f; s.Button.style.width = size; s.Button.style.height = size;
            bool selected = i == slotIndex;
            s.Alpha = Mathf.Lerp(s.Alpha, selected || s.Hover ? 1f : .72f, ease); s.Scale = Mathf.Lerp(s.Scale, selected ? 1.18f : s.Hover ? 1.06f : 1f, ease);
            s.HaloAlpha = Mathf.Lerp(s.HaloAlpha, selected ? 1f : 0f, haloEase);
            // Entry: each icon flies out from the picture's centre, one after another.
            float u = Mathf.Clamp01((time - ringStart - (.04f + s.Order * .055f)) / .62f), e = PNMenuMotion.Curve(u, .22f, .72f, .18f, 1f);
            float scale = (.3f + .7f * e) * (1f - .4f * leave);
            s.Button.style.translate = new Translate((cx - x) * (1f - e), (cy - y) * (1f - e));
            s.Button.style.scale = new Scale(Vector2.one * scale * s.Scale);
            s.Button.style.opacity = e * (1f - leave);
            s.Icon.style.opacity = s.Alpha; s.Halo.style.opacity = s.HaloAlpha;
        }
        ring.style.opacity = screenAlpha;
        if (ringLeaving && leave >= 1f) { ringLeaving = false; ring.style.display = DisplayStyle.None; }
    }

    private float motesAlpha = 1f;
    public void Animate(bool entering, float elapsed)
    {
        PNMenuMotion.Dial(entering, elapsed, out var sx, out var sy, out var a);
        dial.style.scale = new Scale(new Vector2(sx, sy)); dial.style.opacity = a;
        motesAlpha = entering ? Mathf.Clamp01((elapsed - .3f) / .6f) : 1f - Mathf.Clamp01(elapsed / .3f);
        screenAlpha = entering ? Mathf.Clamp01(elapsed / .4f) : 1f - Mathf.Clamp01(elapsed / .3f);
        aura.style.opacity = screenAlpha;
        if (!entering && tipLink != null) CloseTip();
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        fade?.Pause(); Watch(null); CloseTip(); ResetStagger();
        root.RemoveFromHierarchy(); PNUiRuntime.Retire(light); if (feather != null) PNUiRuntime.Retire(feather); if (tipGlow != null) PNUiRuntime.Retire(tipGlow); if (groundShadowTexture != null) PNUiRuntime.Retire(groundShadowTexture);
    }
}
#endif
