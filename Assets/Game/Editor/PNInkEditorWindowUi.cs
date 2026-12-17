#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using UI = PNEditorStyle;

// The controls of the ink editor, laid out as the map editor: a bar on top, the list of inks on the left, the picture in the middle with its own bar below, the numbers on the right.
public sealed partial class PNInkEditorWindow
{
    // The slider of each number; the field beside it takes the whole range the content allows.
    private static readonly Dictionary<string, (float Min, float Max, string Label, string Tip)> Sliders = new Dictionary<string, (float, float, string, string)>
    {
        { "outline", (0, 1.5f, "Width", "Width of the contour.") }, { "pressure", (0, 1, "Pressure", "The hand presses harder and lighter along the contour. 0 = an even line; the contour of a 3D model is uneven at 0 too, a small number evens it.") }, { "wobble", (0, 2, "Wobble", "How much the contour wanders.") }, { "loose", (0, 1, "Loose", "How far the contour leaves the silhouette and breaks.") },
        { "sketch", (0, 1, "Second trace", "Strength of the faint second trace beside the contour.") }, { "drawn", (0, 1, "Drawn", "How much the contour follows the drawn marks instead of a plain edge.") }, { "scale", (.25f, 4, "Stroke scale", "Multiplies the widths of all strokes.") },
        { "hatch", (0, 1.5f, "Strength", "Strength of the pattern. 0 = none, as on the grounds; a placed thing shows it only when its look has hatch.") }, { "hatchCoverage", (0, 2, "Coverage", "How much of the picture is hatched.") },
        { "dryInk", (0, 1.5f, "Missing ink", "Ink missing inside dark strokes, as from a dry pen.") }, { "dryFiber", (0, 1, "Fibres", "Fine fibres in the dry ink.") },
        { "paper", (0, .2f, "Grain", "Strength of the paper grain.") }, { "paperScale", (.5f, 10, "Grain size", "Size of the paper grain.") }, { "pigment", (0, 1, "Uneven paint", "Uneven paint inside a colour.") },
    };
    private static readonly Dictionary<string, (float Min, float Max, string Label, string Tip)> PatternSliders = new Dictionary<string, (float, float, string, string)>
    {
        { "spacing", (8, 120, "Spacing", "From one line to the next: 1630 are a metre on a puppet.") }, { "angle", (-180, 180, "Angle", "Degrees, counterclockwise.") }, { "width", (.005f, .25f, "Line width", "Half a line, as a share of the spacing.") },
        { "waver", (0, 1, "Waver", "How far a line wanders, in spacings.") }, { "light", (1, 8, "Thinned", "On bright paint one line in this many is kept.") }, { "size", (.02f, .6f, "Size", "Metres one picture covers on a puppet.") },
        { "wear", (0, 1, "Wear", "0 = whole marks, 1 = broken at random as a pen does.") },
        { "cross", (0, 1, "Cross below", "Paint darker than this gets a second layer of lines across the first. 0 = none.") }, { "crossAngle", (-180, 180, "Cross angle", "Degrees from the first lines to the second.") },
    };
    private static readonly (string Title, string[] Numbers)[] Groups =
    {
        ("Outline", new[] { "outline", "pressure", "wobble", "loose", "sketch", "drawn", "scale" }), ("Pattern", new[] { "hatch", "hatchCoverage" }), ("Dry ink", new[] { "dryInk", "dryFiber" }), ("Paper and paint", new[] { "paper", "paperScale", "pigment" }),
    };
    private static readonly (PNInkTile Tile, string Label)[] Kinds = { (PNInkTile.Puppet, "Puppets"), (PNInkTile.Ground, "Grounds"), (PNInkTile.Picture, "Pictures"), (PNInkTile.Model, "3D models") };
    private static readonly string[] ScreenNames = { "1080p", "4K", "Phone" };
    private static readonly Color ChangedColor = new Color(1f, .72f, .3f);

    private sealed class Row { public Func<Draft> Of; public int Index; public Label Label; public Slider Slider; public DoubleField Field; public Button Back; }
    private readonly List<Row> rows = new List<Row>(); private readonly List<(string Id, VisualElement Dot)> dots = new List<(string, VisualElement)>(); private readonly List<(Button Button, Func<bool> On)> toggles = new List<(Button, Func<bool>)>();
    private IMGUIContainer canvas; private ColorField colourField; private ColorField patternColour; private Button patternButton, patternBack, patternColourBack, colourBack, saveButton, revertButton, zoomButton; private Label noteLabel; private int drag; private Vector2 dragFrom, panFrom;

    private void CreateGUI() { RebuildUi(); }
    private void RepaintCanvas() { canvas?.MarkDirtyRepaint(); }
    // Built again when what is shown changes; never from inside the event of a control it throws away.
    private void RebuildUi() { rootVisualElement?.schedule.Execute(Build); }

    private static VisualElement Bar(float height)
    {
        var bar = new VisualElement(); var s = bar.style; s.height = height; s.flexShrink = 0; s.flexDirection = FlexDirection.Row; s.alignItems = Align.Center; s.paddingLeft = 8; s.paddingRight = 8; s.backgroundColor = UI.Bar; s.overflow = Overflow.Hidden; return bar;
    }
    private static VisualElement Gap(float width) { var gap = new VisualElement(); gap.style.width = width; gap.style.flexShrink = 0; return gap; }
    private static VisualElement Spacer() { var space = new VisualElement(); space.style.flexGrow = 1; return space; }
    private static Button Tip(Button button, string tip) { button.tooltip = tip; button.style.flexShrink = 0; return button; }
    private Button Toggle(string text, string tip, Func<bool> on, Action click) { var b = Tip(UI.Chip(text, click, on()), tip); toggles.Add((b, on)); return b; }
    private static string Short(string id) => id.StartsWith("project_n:", StringComparison.Ordinal) ? id.Substring(10) : id;
    private static string InkName(string id) { var name = Short(id); foreach (var kind in new[] { "ink.", "pattern." }) { int at = name.IndexOf(kind, StringComparison.Ordinal); if (at >= 0) name = name.Remove(at, kind.Length); } name = name.Replace('_', ' '); return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name.Substring(1) : id; }
    // A menu under a chip.
    private static Button Pick(string text, string tip, Action<GenericMenu> fill)
    {
        var b = Tip(UI.Chip(text + "  ▾", null), tip); b.clicked += () => { var menu = new GenericMenu(); fill(menu); menu.DropDown(b.worldBound); }; return b;
    }

    private void Build()
    {
        var root = rootVisualElement; root.Clear(); rows.Clear(); dots.Clear(); toggles.Clear(); canvas = null; colourField = null; colourBack = patternButton = patternBack = patternColourBack = saveButton = revertButton = zoomButton = null; patternColour = null; noteLabel = null; root.style.backgroundColor = UI.Back; root.style.flexDirection = FlexDirection.Column;
        if (EditorApplication.isPlayingOrWillChangePlaymode) { root.Add(Message("The ink editor works in Edit Mode. It comes back when Play Mode stops.")); return; }
        root.Add(TopBar());
        if (content == null || stage == null || draft == null)
        {
            root.Add(Message(error.Length > 0 ? error : "Loading...")); if (failed) { var again = UI.Chip("Load again", () => LoadContent(mod)); again.style.alignSelf = Align.Center; root.Add(again); } return;
        }
        var middle = new VisualElement(); middle.style.flexDirection = FlexDirection.Row; middle.style.flexGrow = 1; middle.style.flexBasis = 0; root.Add(middle); middle.Add(InkList());
        var centre = new VisualElement(); centre.style.flexGrow = 1; centre.style.flexBasis = 0; canvas = new IMGUIContainer(Canvas); canvas.style.flexGrow = 1; centre.Add(canvas); centre.Add(PictureBar()); middle.Add(centre); middle.Add(Numbers()); SyncUi();
    }
    private static VisualElement Message(string text) { var l = UI.Label(text, true); l.style.marginTop = 40; l.style.marginLeft = 40; l.style.marginRight = 40; l.style.marginBottom = 12; l.style.unityTextAlign = TextAnchor.MiddleCenter; return l; }

    private VisualElement TopBar()
    {
        var bar = Bar(34);
        bar.Add(Pick(mod.Length == 0 ? "Base content" : mod, "The pack whose inks are edited", menu =>
        {
            foreach (var name in new[] { "" }.Concat(PNInkEditorContent.Mods())) { var to = name; menu.AddItem(new GUIContent(to.Length == 0 ? "Base content" : to), to == mod, () => { if (to != mod && MayLeave()) LoadContent(to); }); }
        }));
        bar.Add(Gap(10)); for (int i = 0; i < ScreenNames.Length; i++) { var to = (PNInkScreen)i; bar.Add(Toggle(ScreenNames[i], "What the game draws on this screen", () => screen == to, () => Look(to, live))); }
        bar.Add(Gap(10)); bar.Add(Toggle("Baked ink", "The puppet's ink is baked once into its page (the default setting of the game)", () => !live, () => Look(screen, false))); bar.Add(Toggle("Live ink", "The puppet's ink is drawn every frame", () => live, () => Look(screen, true)));
        bar.Add(Spacer()); revertButton = Tip(UI.Chip("Revert", Revert), "Every number of this ink back to what is saved (Ctrl+Z undoes it)"); bar.Add(revertButton); saveButton = Tip(UI.Chip("Save", () => Save(), true), "Writes the changed values into the pack"); saveButton.style.marginRight = 0; bar.Add(saveButton); return bar;
    }
    private bool MayLeave()
    {
        if (!hasUnsavedChanges) return true;
        int answer = EditorUtility.DisplayDialogComplex("Ink Editor", "Changed and not saved: " + string.Join(", ", drafts.Concat(patterns).Where(x => x.Changed).Select(x => InkName(x.id))) + ".", "Save", "Cancel", "Discard"); return answer == 2 || answer == 0 && Save();
    }

    private VisualElement InkList()
    {
        var list = new ScrollView(); var ls = list.style; ls.width = 156; ls.flexShrink = 0; ls.backgroundColor = UI.Bar; ls.borderRightWidth = 1; ls.borderRightColor = UI.Edge; ls.paddingTop = 8; ls.paddingLeft = 8; ls.paddingRight = 8;
        var title = UI.Label("Inks", true, true); title.style.marginBottom = 4; list.Add(title);
        foreach (var d in drafts)
        {
            string id = d.id; bool open = id == inkId; var b = Tip(UI.Chip("", () => SelectInk(id)), id); var s = b.style; s.backgroundColor = open ? UI.Accent : Color.clear; s.marginRight = 0; s.flexDirection = FlexDirection.Row; s.alignItems = Align.Center; s.paddingTop = 5; s.paddingBottom = 5;
            var name = UI.Label(InkName(id), false, open); name.style.flexGrow = 1; name.style.flexShrink = 1; name.style.unityTextAlign = TextAnchor.MiddleLeft; b.Add(name);
            var dot = new VisualElement(); dot.style.width = 7; dot.style.height = 7; UI.Radius(dot.style, 4); dot.style.backgroundColor = ChangedColor; b.Add(dot); dots.Add((id, dot)); list.Add(b);
        }
        return list;
    }

    private VisualElement PictureBar()
    {
        var bar = Bar(34); bar.style.height = StyleKeyword.Auto; bar.style.flexWrap = Wrap.Wrap; bar.style.paddingTop = 3; bar.style.paddingBottom = 3; bar.style.borderTopWidth = 1; bar.style.borderTopColor = UI.Edge; var shown = List(kind);
        foreach (var (tile, label) in Kinds)
        {
            var to = tile; bool wears = Choices(tile).Any(x => x.Wears); var b = Toggle(label, wears ? "What wears this ink in the game" : "Nothing here wears this ink in the game: it is only tried on, on the edited side", () => kind == to, () => ShowKind(to)); b.userData = !wears; bar.Add(b);
        }
        bar.Add(Gap(8));
        bar.Add(Pick(Short(shown[0]).Replace("placeable_", "").Replace('_', ' ') + (shown.Count > 1 ? " +" + (shown.Count - 1) : ""), "What stands in the picture, at most " + PNInkStage.MostShown(kind) + " at once", menu =>
        {
            var all = Choices(kind).ToList(); bool mixed = all.Any(x => x.Wears) && all.Any(x => !x.Wears);
            foreach (var choice in all.OrderByDescending(x => x.Wears))
            {
                string id = choice.Id; bool on = shown.Contains(id);
                menu.AddItem(new GUIContent((mixed && !choice.Wears ? "Wears another ink/" : "") + Short(id)), on, () => { var next = shown.ToList(); if (on) next.Remove(id); else { next.Add(id); if (next.Count > PNInkStage.MostShown(kind)) next.RemoveAt(0); } Show(next); });
            }
        }));
        if (kind == PNInkTile.Puppet)
        {
            var states = PNInkStage.Puppets(content.Hub).Where(x => shown.Contains(x.Id.ToString())).SelectMany(x => PNInkStage.States(content.Hub, x)).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            bar.Add(Pick(state, "The motion; a puppet without it stands idle", menu => { foreach (var name in states) { var to = name; menu.AddItem(new GUIContent(to), to == state, () => { Pose(to, time); RebuildUi(); }); } }));
            var at = new Slider(0, 2) { value = time, tooltip = "Seconds into the motion" }; at.style.width = 90; at.style.flexShrink = 0; at.style.marginRight = 8; at.RegisterValueChangedCallback(e => Pose(state, e.newValue)); bar.Add(at);
            bar.Add(Toggle("Part shadow", "The shadow between the parts of a puppet", () => partShadow, () => PartShadow(!partShadow)));
        }
        bar.Add(Spacer()); bar.Add(Toggle("Compare line", "One picture: saved left of the line, edited right of it. Drag the line.", () => !sideBySide, () => SideBySide(false))); bar.Add(Toggle("Side by side", "Two pictures", () => sideBySide, () => SideBySide(true))); bar.Add(Gap(8));
        zoomButton = Pick("1x", "1x = the size it has in the game. Mouse wheel; drag the picture to move it.", menu => { foreach (int z in Zooms) { int to = z; menu.AddItem(new GUIContent(z + "x" + (z == 1 ? "  (game size)" : "")), z == zoom, () => ZoomTo(to)); } }); bar.Add(zoomButton);
        bar.Add(Toggle("Pixels", "Enlarge the game's own pixels instead of drawing again from closer", () => gamePixels, () => GamePixels(!gamePixels))); bar.Add(Tip(UI.Chip("Centre", () => { split = .5f; PanTo(Vector2.zero); }), "Back to the middle")); return bar;
    }

    private VisualElement Numbers()
    {
        var panel = new ScrollView(); var ps = panel.style; ps.width = 310; ps.flexShrink = 0; ps.backgroundColor = UI.Panel; ps.borderLeftWidth = 1; ps.borderLeftColor = UI.Edge; ps.paddingLeft = 12; ps.paddingRight = 12; ps.paddingTop = 10;
        panel.Add(UI.Label(InkName(inkId), false, true)); var worn = UI.Label(WornText(), true); worn.style.fontSize = 11; panel.Add(worn);
        void Title(string text) { var t = UI.Label(text, true, true); t.style.marginTop = 12; t.style.marginBottom = 2; panel.Add(t); }
        VisualElement Line(string label, string tip, out Label name)
        {
            var line = new VisualElement { tooltip = tip }; line.style.flexDirection = FlexDirection.Row; line.style.alignItems = Align.Center; line.style.height = 22; name = UI.Label(label); name.style.width = 88; name.style.flexShrink = 0; line.Add(name); panel.Add(line); return line;
        }
        Button Back(VisualElement line, Action click) { var b = Tip(UI.Chip("↺", click), "Back to the saved value"); var s = b.style; s.marginRight = 0; s.marginLeft = 4; s.paddingLeft = 5; s.paddingRight = 5; s.paddingTop = 1; s.paddingBottom = 1; line.Add(b); return b; }
        void Number(Func<Draft> of, int i, string number, (float Min, float Max, string Label, string Tip) s, Action<string, double> set)
        {
            double saved = of().was[i]; float was = (float)saved; var line = Line(s.Label, s.Tip + "\nSaved: " + saved + "   (" + number + ")", out var name); var row = new Row { Of = of, Index = i, Label = name };
            row.Slider = new Slider(Mathf.Min(s.Min, was), Mathf.Max(s.Max, was)); row.Slider.style.flexGrow = 1; row.Slider.style.marginLeft = 0; row.Slider.style.marginRight = 6; row.Slider.RegisterValueChangedCallback(e => set(number, Math.Round(e.newValue, s.Max <= .6f ? 3 : s.Max > 4 ? 0 : 2))); line.Add(row.Slider);
            row.Field = new DoubleField { isDelayed = true }; UI.Skin(row.Field); row.Field.style.width = 46; row.Field.style.flexShrink = 0; row.Field.RegisterValueChangedCallback(e => { set(number, e.newValue); SyncUi(); }); line.Add(row.Field);
            row.Back = Back(line, () => set(number, of().was[i])); rows.Add(row);
        }
        foreach (var (title, numbers) in Groups)
        {
            Title(title); foreach (var number in numbers) Number(() => draft, Array.IndexOf(PNInkDefinition.Numbers, number), number, Sliders[number], Set); if (title != "Pattern") continue;
            var line = Line("Marks", "The shape of the marks (registry inkPatterns)\nSaved: " + draft.wasPattern, out _); patternButton = Pick(InkName(draft.pattern), draft.pattern, PatternMenu); patternButton.style.flexGrow = 1; line.Add(patternButton); patternBack = Back(line, () => SetPattern(draft.wasPattern));
            var own = PatternDraft; if (own == null) continue; var names = Registered(own.id).Numbers; for (int i = 0; i < names.Count; i++) Number(() => PatternDraft ?? own, i, names[i], PatternSliders[names[i]], SetOfPattern);
            var tint = Line("Mark colour", "What the marks turn the paint towards; they never make it lighter\nSaved: " + PNInkFile.Colour(Registered(own.id)), out _); patternColour = new ColorField { showAlpha = false }; patternColour.style.flexGrow = 1; patternColour.style.marginLeft = 0; patternColour.RegisterValueChangedCallback(e => SetPatternColour(e.newValue)); tint.Add(patternColour); patternColourBack = Back(tint, () => SetPatternColour(own.wasColour));
            int users = content.Hub.Inks().Snapshot().Values.Count(x => x.Pattern.ToString() == own.id && x.Id.ToString() != inkId); if (users > 0) { var shared = UI.Label("These marks are shared with " + users + (users == 1 ? " other ink." : " other inks."), true); shared.style.fontSize = 11; panel.Add(shared); }
        }
        Title("Colour"); var colourLine = Line("Ink", "The colour of every stroke\nSaved: " + PNInkFile.Colour(saved), out _); colourField = new ColorField(); colourField.style.flexGrow = 1; colourField.style.marginLeft = 0; colourField.RegisterValueChangedCallback(e => SetColour(e.newValue)); colourLine.Add(colourField); colourBack = Back(colourLine, () => SetColour(draft.wasColour));
        noteLabel = UI.Label("", true); noteLabel.style.marginTop = 14; noteLabel.style.marginBottom = 12; panel.Add(noteLabel); return panel;
    }
    private void PatternMenu(GenericMenu menu)
    {
        string pack = EveId.Parse(draft.id).Namespace;     // of the pack itself or of the game: another mod's would need a dependency
        foreach (var p in content.Hub.InkPatterns().Snapshot().Values.Where(x => x.Id.Namespace == pack || x.Id.Namespace == "project_n").OrderBy(x => x.Id != PNInkPatternIds.Hatch).ThenBy(x => x.Id.ToString(), StringComparer.Ordinal)) { string to = p.Id.ToString(); menu.AddItem(new GUIContent(InkName(to)), to == draft.pattern, () => SetPattern(to)); }
        menu.AddSeparator(""); menu.AddItem(new GUIContent("Import a picture..."), false, AskPattern); menu.AddItem(new GUIContent("Read the pictures again"), false, () => LoadContent(mod));
    }
    private void AskPattern()
    {
        var path = EditorUtility.OpenFilePanel("A square PNG that repeats, " + PNInkPatternDefinition.MinPicture + " to " + PNInkPatternDefinition.MaxPicture + " pixels: black is ink", "", "png"); if (string.IsNullOrEmpty(path)) return;
        var wrong = Judge(System.IO.File.ReadAllBytes(path), out bool refused); if (refused) { EditorUtility.DisplayDialog("Ink Editor", wrong, "OK"); return; }
        if (wrong.Length == 0 || EditorUtility.DisplayDialog("Ink Editor", wrong, "Import anyway", "Cancel")) ImportPattern(path, true);
    }
    private string WornText()
    {
        var by = new List<string>(); foreach (var (tile, label) in Kinds) { int n = Choices(tile).Count(x => x.Wears && !x.Id.StartsWith(PNInkEditorContent.SamplePack + ":", StringComparison.Ordinal)); if (n > 0) by.Add(n + " " + (tile == PNInkTile.Model ? label : label.ToLowerInvariant())); }
        if (Temporary.Any()) by.Add("a puppet for a while (" + string.Join(", ", Temporary.Select(Short)) + ")");
        return by.Count > 0 ? "Worn by " + string.Join(", ", by) : "Nothing in the loaded content wears it";
    }

    // The values into the controls that are there.
    private void SyncUi()
    {
        if (draft == null || saveButton == null) return;
        foreach (var r in rows)
        {
            var d = r.Of(); int i = r.Index; if (d == null || i >= d.numbers.Length) continue; bool changed = d.numbers[i] != d.was[i]; r.Slider.SetValueWithoutNotify((float)d.numbers[i]); r.Field.SetValueWithoutNotify(d.numbers[i]);
            r.Label.style.color = changed ? ChangedColor : UI.Text; r.Back.style.visibility = changed ? Visibility.Visible : Visibility.Hidden;
        }
        colourField?.SetValueWithoutNotify(draft.colour); if (colourBack != null) colourBack.style.visibility = draft.colour.Equals(draft.wasColour) ? Visibility.Hidden : Visibility.Visible;
        if (patternButton != null) { patternButton.style.color = draft.pattern == draft.wasPattern ? UI.Text : ChangedColor; patternBack.style.visibility = draft.pattern == draft.wasPattern ? Visibility.Hidden : Visibility.Visible; }
        if (patternColour != null && PatternDraft != null) { patternColour.SetValueWithoutNotify(PatternDraft.colour); patternColourBack.style.visibility = PatternDraft.colour.Equals(PatternDraft.wasColour) ? Visibility.Hidden : Visibility.Visible; }
        foreach (var (id, dot) in dots) dot.style.visibility = drafts.Any(x => x.id == id && x.Changed) ? Visibility.Visible : Visibility.Hidden;
        foreach (var (button, on) in toggles) { bool now = on(); button.style.backgroundColor = now ? UI.Accent : UI.Field; button.style.color = now || !(button.userData is bool dim && dim) ? UI.Text : UI.Dim; }
        int count = drafts.Concat(patterns).Count(x => x.Changed); saveButton.text = count > 1 ? "Save " + count + " changes" : "Save"; saveButton.SetEnabled(count > 0); revertButton.SetEnabled(draft.Changed || PatternDraft?.Changed == true); if (zoomButton != null) zoomButton.text = zoom + "x  ▾";
        if (noteLabel != null) { noteLabel.text = error.Length > 0 ? error : note; noteLabel.style.color = error.Length > 0 ? new Color(1f, .5f, .45f) : UI.Dim; }
        RepaintCanvas();
    }

    // ---- the picture ----
    private void Canvas()
    {
        if (canvas == null || stage == null) return; var e = Event.current; var area = new Rect(0, 0, canvas.contentRect.width, canvas.contentRect.height); if (float.IsNaN(area.width) || area.width < 20) return;
        float points = EditorGUIUtility.pixelsPerPoint, wide = sideBySide ? Mathf.Floor((area.width - 4) * .5f) : area.width, line = Mathf.Round(area.width * split);
        if (e.type == EventType.Repaint) Resize(Mathf.FloorToInt(wide * points), Mathf.FloorToInt(area.height * points));
        var grip = new Rect(line - 8, 0, 16, area.height); if (!sideBySide) EditorGUIUtility.AddCursorRect(grip, MouseCursor.ResizeHorizontal); EditorGUIUtility.AddCursorRect(area, MouseCursor.Pan);
        int control = GUIUtility.GetControlID(FocusType.Passive);
        switch (e.GetTypeForControl(control))
        {
            case EventType.ScrollWheel: int at = Math.Max(0, Array.IndexOf(Zooms, zoom)); ZoomTo(Zooms[Mathf.Clamp(at + (e.delta.y < 0 ? 1 : -1), 0, Zooms.Length - 1)]); e.Use(); break;
            case EventType.MouseDown:
                if (e.button != 0 && e.button != 2) break;
                drag = !sideBySide && e.button == 0 && grip.Contains(e.mousePosition) ? 1 : 2; dragFrom = e.mousePosition; panFrom = pan; GUIUtility.hotControl = control; e.Use(); break;
            case EventType.MouseDrag:
                if (GUIUtility.hotControl != control) break;
                if (drag == 1) { split = Mathf.Clamp(e.mousePosition.x / area.width, .02f, .98f); RepaintCanvas(); }
                else { float metre = PNInkStage.PixelsPerMetre(screen) * zoom / points; var by = e.mousePosition - dragFrom; PanTo(panFrom + new Vector2(-by.x / metre, by.y / metre / Mathf.Sin(PNInkStage.Pitch * Mathf.Deg2Rad))); }
                e.Use(); break;
            case EventType.MouseUp: if (GUIUtility.hotControl == control) { GUIUtility.hotControl = 0; drag = 0; e.Use(); } break;
            case EventType.Repaint: Paint(area, wide, line, points); break;
        }
    }
    private void Paint(Rect area, float wide, float line, float points)
    {
        EditorGUI.DrawRect(area, new Color(.1f, .11f, .14f)); if (problem.Length > 0) { GUI.Label(area, problem, EditorStyles.centeredGreyMiniLabel); return; }
        int by = Enlarge ? zoom : 1;
        void Picture(int side, Rect window, float x)
        {
            var p = pictures[side]; if (p == null) return; GUI.BeginClip(window); EditorGUI.DrawPreviewTexture(new Rect(x - window.x, 0, p.width * by / points, p.height * by / points), p); GUI.EndClip();
        }
        if (sideBySide) { Picture(0, new Rect(0, 0, wide, area.height), 0); Picture(1, new Rect(area.width - wide, 0, wide, area.height), area.width - wide); }
        else { Picture(0, new Rect(0, 0, line, area.height), 0); Picture(1, new Rect(line, 0, area.width - line, area.height), 0); EditorGUI.DrawRect(new Rect(line - 1, 0, 2, area.height), Color.white); EditorGUI.DrawRect(new Rect(line - 3, area.height * .5f - 16, 6, 32), Color.white); }
        void Tag(string text, float x, bool right)
        {
            var style = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 11 }; style.normal.textColor = UI.Text; var room = style.CalcSize(new GUIContent(text)); var box = new Rect(right ? x - room.x - 14 : x, 10, room.x + 14, 20);
            GUI.DrawTexture(box, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, new Color(.08f, .09f, .11f, .8f), 0, 5); GUI.Label(box, text, style);
        }
        string edited = (TryingOn ? "Edited, only tried on here" : "Edited") + (draft != null && !draft.Changed && PatternDraft?.Changed != true ? " (no change yet)" : ""); Tag("Saved", 10, false); if (sideBySide) Tag(edited, area.width - wide + 10, false); else Tag(edited, area.width - 10, true);
    }
}
#endif
