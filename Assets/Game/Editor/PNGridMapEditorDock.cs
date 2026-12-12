#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The map tool's frame (Docs/GroundSurfacePlan.md 10.8): everything is docked around the canvas and nothing floats over the map. Menu bar and options bar on top, the tool column on the
//     left, the status bar at the bottom, and on the right one dock in three parts: the card of what is in hand (the brush, the thing, or the selection), the palette (Ground / Things tabs,
//     one scroll) and the Layers section (a splitter sets its height, it folds with L). The map block, generator, stamps, check and new map open in the Map dialog; the canvas toggles are in View.
// VI: Khung công cụ map: mọi thứ gắn quanh bản đồ, không có gì nổi đè lên. Trên: menu và thanh tuỳ chọn; trái: cột tool; dưới: thanh trạng thái; phải: một dock ba phần (thẻ thứ đang cầm,
//     palette có tab Ground/Things, phần Layers kéo cao thấp và gập bằng L). Map/generator/stamp/kiểm/map mới mở trong hộp thoại Map; công tắc hiển thị nằm ở menu View.
public sealed partial class PNGridMapEditorWindow
{
    public float DockWidth = 300f, LayersHeight = 250f;
    public int PaletteTab;   // 0 = grounds, 1 = things

    private VisualElement dock, cardHost, paletteHead, layersHead, dialog, dialogBody;
    private ScrollView cardScroll, paletteScroll, layersScroll, dialogScroll;
    private Label layersTitle; private Button layersFold; private TextField searchField;
    private readonly Button[] paletteTabs = new Button[3];
    private string cardKey = "", paletteKey = "", layersKey = "", dialogKey = "";
    private Tool lastTool = (Tool)(-1);
    private bool dialogOpen, dialogToNew;

    private const string WalkLegend = "What the game sees: green walkable, orange blocks (rock terrain, water too), black nothing, red solid; yellow lines are the borders the barriers are built from.";

    private void BuildUi()
    {
        var root = rootVisualElement; root.Clear(); root.style.backgroundColor = new Color(.1f, .11f, .13f); root.style.flexDirection = FlexDirection.Column;
        root.focusable = true;
        root.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
        // A card that is rebuilt after a click takes the clicked button with it and nothing holds the keyboard any more: no key reaches the window. Give it back to the window.
        root.schedule.Execute(() => { if (root.panel != null && root.panel.focusController.focusedElement == null) root.Focus(); }).Every(100);
        root.RegisterCallback<KeyUpEvent>(e => { if (e.keyCode == KeyCode.Space) spaceHeld = false; }, TrickleDown.TrickleDown);

        BuildMenuBar(root);
        BuildOptionsBar(root);
        var middle = new VisualElement(); middle.style.flexGrow = 1; middle.style.flexShrink = 1; middle.style.minHeight = 0; middle.style.flexDirection = FlexDirection.Row; root.Add(middle);
        BuildToolStrip(middle);

        // the canvases (IMGUI) in the middle
        canvasHost = new VisualElement(); var ch = canvasHost.style; ch.flexGrow = 1; ch.flexShrink = 1; ch.minWidth = 0; ch.flexDirection = FlexDirection.Row; ch.backgroundColor = new Color(.13f, .14f, .16f);
        flatBox = new IMGUIContainer(DrawFlat) { focusable = true };
        solidBox = new IMGUIContainer(DrawSolid) { focusable = true };
        foreach (var box in new[] { flatBox, solidBox }) { box.style.flexGrow = 1; box.style.flexBasis = 0; box.style.height = Length.Percent(100); }
        flatBox.RegisterCallback<PointerMoveEvent>(OnPointerMoved);
        flatBox.RegisterCallback<PointerDownEvent>(e => rootVisualElement.Focus());
        canvasHost.Add(flatBox); canvasHost.Add(solidBox);
        hint = new Label("File > New map to start, or File > Open"); var hs = hint.style; hs.position = Position.Absolute; hs.left = 0; hs.right = 0; hs.top = Length.Percent(45); hs.unityTextAlign = TextAnchor.MiddleCenter; hs.color = DimColor; hs.fontSize = 14; hint.pickingMode = PickingMode.Ignore;
        canvasHost.Add(hint);
        middle.Add(canvasHost);

        BuildDock(middle);
        BuildStatus(root);
        BuildDialog(root);
        ApplyView(); root.schedule.Execute(RefreshUi).Every(120);
        RefreshUi();
    }

    private static VisualElement Bar(float height)
    {
        var e = new VisualElement(); var s = e.style; s.height = height; s.flexShrink = 0; s.flexDirection = FlexDirection.Row; s.alignItems = Align.Center; s.paddingLeft = 8; s.paddingRight = 8; s.backgroundColor = new Color(.12f, .13f, .15f); return e;
    }

    private void BuildOptionsBar(VisualElement root)
    {
        optionsBar = Bar(34); optionsBar.style.borderBottomWidth = 1; optionsBar.style.borderBottomColor = EdgeColor; optionsBar.style.overflow = Overflow.Hidden;
        root.Add(optionsBar);
    }

    private void BuildToolStrip(VisualElement parent)
    {
        toolStrip = new VisualElement(); var ts = toolStrip.style; ts.width = 44; ts.flexShrink = 0; ts.alignItems = Align.Center; ts.paddingTop = 6; ts.backgroundColor = new Color(.12f, .13f, .15f); ts.borderRightWidth = 1; ts.borderRightColor = EdgeColor;
        foreach (var (tool, label, glyph, key, tip) in Tools)
        {
            var captured = tool; var b = new Button(() => SetTool(captured)) { tooltip = label + (key == KeyCode.None ? "" : " (" + key + ")") + "\n" + tip };
            b.Add(new Glyph(glyph, 20)); var bs = b.style; bs.width = 32; bs.height = 30; bs.marginLeft = 0; bs.marginRight = 0; bs.marginTop = 1; bs.marginBottom = 1; Pad(bs, 0); Radius(bs, 6); Border(bs, 0, Color.clear); bs.alignItems = Align.Center; bs.justifyContent = Justify.Center; bs.backgroundColor = Color.clear;
            toolButtons[tool] = b; toolStrip.Add(b);
            if (tool == Tool.Picker || tool == Tool.AutoShape || tool == Tool.Place || tool == Tool.Group) { var line = new VisualElement(); line.style.height = 1; line.style.width = 24; line.style.backgroundColor = EdgeColor; line.style.marginTop = 4; line.style.marginBottom = 4; toolStrip.Add(line); }
        }
        parent.Add(toolStrip);
    }

    private void SetTool(Tool tool) { if (tool != Tool.Inspect) StopPaste(); Current = tool; RefreshUi(); Redraw(); }

    private void BuildStatus(VisualElement root)
    {
        statusBar = Bar(24); statusBar.style.borderTopWidth = 1; statusBar.style.borderTopColor = EdgeColor;
        statusLabel = Text(""); statusLabel.style.whiteSpace = WhiteSpace.NoWrap; statusLabel.style.overflow = Overflow.Hidden; statusLabel.style.textOverflow = TextOverflow.Ellipsis; statusLabel.style.flexShrink = 1; statusLabel.style.flexGrow = 1;
        cellLabel = Text("", true); cellLabel.style.whiteSpace = WhiteSpace.NoWrap; cellLabel.style.flexShrink = 0; cellLabel.style.marginLeft = 12;
        statusBar.Add(statusLabel); statusBar.Add(cellLabel); root.Add(statusBar);
    }

    // ---- the right dock ----
    private void BuildDock(VisualElement parent)
    {
        dock = new VisualElement(); var ds = dock.style; ds.width = DockWidth; ds.flexShrink = 0; ds.flexDirection = FlexDirection.Row; ds.backgroundColor = PanelColor; ds.borderLeftWidth = 1; ds.borderLeftColor = EdgeColor;
        var edge = DragStrip(true, delta => { DockWidth = Mathf.Clamp(DockWidth - delta, 250, Mathf.Max(250, Mathf.Min(640, rootVisualElement.layout.width - 360))); dock.style.width = DockWidth; });
        dock.Add(edge);
        var inner = new VisualElement(); inner.style.flexGrow = 1; inner.style.flexShrink = 1; inner.style.minWidth = 0; inner.style.flexDirection = FlexDirection.Column; dock.Add(inner);

        cardScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; var cs = cardScroll.style; cs.flexShrink = 0; cs.maxHeight = Length.Percent(45); cs.borderBottomWidth = 1; cs.borderBottomColor = EdgeColor;
        cardHost = cardScroll.contentContainer; Pad(cardHost.style, 10); inner.Add(cardScroll);

        paletteHead = Row(); var ph = paletteHead.style; ph.flexShrink = 0; ph.paddingLeft = 10; ph.paddingRight = 10; ph.paddingTop = 6; ph.paddingBottom = 4;
        for (int i = 0; i < 3; i++)
        {
            int at = i; var b = new Button(() => { PaletteTab = at; paletteKey = ""; issuesKey = ""; RefreshUi(); }) { text = i == 0 ? "Ground" : i == 1 ? "Things" : "Issues" }; var bs = b.style;
            bs.marginLeft = 0; bs.marginRight = 2; bs.paddingLeft = 10; bs.paddingRight = 10; bs.height = 24; Radius(bs, 5); Border(bs, 0, Color.clear); bs.color = TextColor; bs.fontSize = 12;
            paletteTabs[i] = b; paletteHead.Add(b);
        }
        searchField = new TextField { value = MaterialFilter, tooltip = "Search grounds by id or description" }; Skin(searchField); searchField.style.flexGrow = 1; searchField.style.marginLeft = 8;
        searchField.RegisterValueChangedCallback(e => { if (PaletteTab == 1) ThingFilter.Text = e.newValue; else MaterialFilter = e.newValue; paletteKey = ""; RefreshUi(); });
        paletteHead.Add(searchField); inner.Add(paletteHead);

        paletteScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; var ps = paletteScroll.style; ps.flexGrow = 1; ps.flexShrink = 1; ps.minHeight = 70;
        Pad(paletteScroll.contentContainer.style, 10); paletteScroll.contentContainer.style.paddingTop = 2; inner.Add(paletteScroll);
        // Built before the dock had its size, the list can stay empty on screen: build it again once the dock is laid out.
        paletteScroll.RegisterCallback<GeometryChangedEvent>(e => { if (e.oldRect.height < 1 && e.newRect.height >= 1) { paletteKey = ""; layersKey = ""; } });

        inner.Add(DragStrip(false, delta => { LayersHeight = Mathf.Clamp(LayersHeight - delta, 60, Mathf.Max(60, inner.layout.height - 220)); layersScroll.style.height = LayersHeight; }));

        layersHead = Row(); var lh = layersHead.style; lh.flexShrink = 0; lh.height = 26; lh.paddingLeft = 10; lh.paddingRight = 6; lh.borderTopWidth = 1; lh.borderTopColor = EdgeColor;
        layersTitle = Text("Layers", bold: true); layersTitle.style.flexGrow = 1; layersTitle.pickingMode = PickingMode.Ignore; layersHead.Add(layersTitle);
        layersFold = new Button(() => { LayersCollapsed = !LayersCollapsed; RefreshUi(); }) { tooltip = "Fold or open the layers (L)" }; var fs = layersFold.style; fs.width = 24; fs.height = 20; Pad(fs, 0); Radius(fs, 4); Border(fs, 0, Color.clear); fs.backgroundColor = Color.clear; fs.color = TextColor;
        layersHead.Add(layersFold); inner.Add(layersHead);
        layersScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; var ls = layersScroll.style; ls.flexShrink = 0; ls.height = LayersHeight;
        Pad(layersScroll.contentContainer.style, 8); layersScroll.contentContainer.style.paddingTop = 2; inner.Add(layersScroll);

        parent.Add(dock);
    }

    // A drag handle: a thin strip (vertical = it resizes the width, else the height) that shows the accent colour under the pointer.
    private VisualElement DragStrip(bool vertical, Action<float> moved)
    {
        var h = new VisualElement(); var s = h.style; s.flexShrink = 0; s.backgroundColor = Color.clear;
        if (vertical) s.width = 5; else { s.height = 6; s.borderTopWidth = 1; s.borderTopColor = EdgeColor; }
        h.RegisterCallback<PointerEnterEvent>(e => h.style.backgroundColor = new Color(Accent.r, Accent.g, Accent.b, .6f));
        h.RegisterCallback<PointerLeaveEvent>(e => { if (!h.HasPointerCapture(e.pointerId)) h.style.backgroundColor = Color.clear; });
        h.RegisterCallback<PointerDownEvent>(e => { h.CapturePointer(e.pointerId); e.StopPropagation(); });
        h.RegisterCallback<PointerMoveEvent>(e => { if (!h.HasPointerCapture(e.pointerId)) return; moved(vertical ? e.deltaPosition.x : e.deltaPosition.y); e.StopPropagation(); });
        h.RegisterCallback<PointerUpEvent>(e => { if (h.HasPointerCapture(e.pointerId)) h.ReleasePointer(e.pointerId); h.style.backgroundColor = Color.clear; });
        return h;
    }

    // Brings the widgets in line with the state; every 120 ms and after an action.
    private void RefreshUi()
    {
        if (rootVisualElement == null || toolStrip == null || dock == null) return;
        foreach (var pair in toolButtons) pair.Value.style.backgroundColor = pair.Key == Current ? Accent : Color.clear;
        foreach (var pair in viewButtons) pair.Value.style.backgroundColor = pair.Key == view ? Accent : FieldColor;
        gameButton.style.backgroundColor = GameLook ? Accent : FieldColor;
        undoGlyph.Tint = Doc != null && Doc.UndoCount > 0 ? TextColor : new Color(.4f, .41f, .45f); undoGlyph.MarkDirtyRepaint();
        redoGlyph.Tint = Doc != null && Doc.RedoCount > 0 ? TextColor : new Color(.4f, .41f, .45f); redoGlyph.MarkDirtyRepaint();
        hint.style.display = Doc == null ? DisplayStyle.Flex : DisplayStyle.None;
        fileLabel.text = Doc == null ? "No map" : (FilePath == null ? "(unsaved)" : System.IO.Path.GetFileName(FilePath)) + (Doc.Dirty ? " *" : "") + "   " + Doc.Data.Width + " x " + Doc.Data.Depth + " cells of " + Doc.Data.CellSize + " m";
        statusLabel.text = Status; cellLabel.text = inspect + (Doc != null ? "   zoom " + zoom.ToString("0.##") + "x" : "");

        if (Current != lastTool) { lastTool = Current; if (Current == Tool.Place) PaletteTab = 1; else if (IsGroundTool(Current) || Current == Tool.Picker) PaletteTab = 0; }
        if (bodyKey == "") { cardKey = ""; paletteKey = ""; layersKey = ""; dialogKey = ""; bodyKey = "fresh"; }

        string okey = Current + "|" + (Current == Tool.AutoShape ? GroundIndex : 0) + "," + EditLayer + "," + PaintMode + "," + Form + "," + ShapeId + "," + ShapeVariant + "," + AutoOnlyMaterial + "|" + (Current == Tool.Place ? ThingIndex + "," + ThingDirection : "") + "|" + (hub == null ? 0 : grounds.Length);
        if (okey != optionsKey) { optionsKey = okey; RebuildOptions(); }
        RefreshSummary(); RefreshCard(); RefreshPalette(); RefreshLayers(); RefreshDialog();
        if (ToastShowing) Redraw();
    }

    private void RefreshCard()
    {
        bool selection = Current == Tool.Inspect;
        string key = Current + "|" + (hub == null ? 0 : grounds.Length) + "|" + GroundIndex + "," + BrushShape + "," + BrushVariant + "," + BrushSurface + "|" + ThingIndex + "," + ThingDirection + "," + ThingStyle + "|" + (Doc == null ? 0 : Doc.Meta.Ambience.Count) + "," + AmbiencePlaying
            + (selection ? "|" + selKind + selName + selA + selB + selC + selD + "," + selCellX + "," + selCellZ + "|" + (Doc == null ? "" : Doc.GetHashCode() + "," + Doc.UndoCount + "," + Doc.RedoCount) : "");
        if (key == cardKey) return;
        cardKey = key; cardHost.Clear();
        if (hub == null) LoadContent();
        void H(string t) { var l = Text(t, bold: true); l.style.marginTop = 6; l.style.marginBottom = 4; cardHost.Add(l); }
        var info = Tools.FirstOrDefault(t => t.tool == Current);
        if (selection && selKind == "decor" && Doc != null) DecorCard(cardHost);
        else if (Current == Tool.DecorBrush) DecorBrushCard(cardHost);
        else if (Current == Tool.Ambience) AmbienceCard(cardHost);
        else if (selection) { if (Doc != null && (selArea.HasValue || groundClip != null || Stamps.ContainsKey("clip"))) AreaCard(cardHost); SelectionBody(cardHost, H); }
        else if (Current == Tool.Place) ThingCard(cardHost);
        else if (IsGroundTool(Current) && Current != Tool.Eraser || Current == Tool.Picker) BrushCard(cardHost);
        else { cardHost.Add(Text(info.label ?? Current.ToString(), bold: true)); var tip = Text(info.tip ?? "", true); tip.style.marginTop = 2; cardHost.Add(tip); }
    }

    private void RefreshPalette()
    {
        for (int i = 0; i < 3; i++) paletteTabs[i].style.backgroundColor = PaletteTab == i ? Accent : FieldColor;
        paletteTabs[2].text = Issues.Count == 0 ? "Issues" : "Issues " + Issues.Count;
        searchField.style.display = PaletteTab < 2 ? DisplayStyle.Flex : DisplayStyle.None;
        if (searchField.value != (PaletteTab == 1 ? ThingFilter.Text : MaterialFilter)) searchField.SetValueWithoutNotify(PaletteTab == 1 ? ThingFilter.Text : MaterialFilter);
        KeepIssuesFresh();
        string key = PaletteTab + "|" + ThingFilter.Kind + ThingFilter.Tier + ThingFilter.Tag + ThingFilter.Text + "|" + (PaletteTab == 2 ? string.Join("/", Issues.Select(i => i.Message)) : "") + "|" + (hub == null ? 0 : grounds.Length) + "|" + GroundIndex + "|" + ThingIndex + "|" + MaterialFilter + "|" + string.Join(",", RecentGrounds);
        if (key == paletteKey) return;
        paletteKey = key; var c = paletteScroll.contentContainer; c.Clear();
        if (hub == null) LoadContent();
        if (PaletteTab == 0) GroundPalette(c); else if (PaletteTab == 1) ThingList(c); else IssuesList(c);
    }

    private void RefreshLayers()
    {
        layersFold.text = LayersCollapsed ? "+" : "–";
        layersScroll.style.display = LayersCollapsed ? DisplayStyle.None : DisplayStyle.Flex;
        layersTitle.text = "Layers" + (Doc == null ? "" : EditLayer >= 0 ? "  ·  painting on layer " + EditLayer : "  ·  " + ModeName(PaintMode, 0).ToLowerInvariant());
        if (LayersCollapsed) return;
        string key = (Doc == null ? "none" : Doc.GetHashCode() + "|" + Doc.UndoCount + "," + Doc.RedoCount) + "|" + EditLayer + "," + PaintMode + "|" + string.Join("", LockedLayers.Select(v => v ? 1 : 0)) + string.Join("", ShownLayers.Select(v => v ? 1 : 0)) + "|" + string.Join(",", HiddenMaterials.OrderBy(x => x, StringComparer.Ordinal));
        if (key == layersKey) return;
        layersKey = key; var c = layersScroll.contentContainer; c.Clear();
        LayersBody(c);
    }

    // ---- the Map dialog (map block, surface weights, generator, stamps, check, new map) ----
    private void BuildDialog(VisualElement root)
    {
        dialog = new VisualElement(); var s = dialog.style; s.position = Position.Absolute; s.left = 0; s.right = 0; s.top = 0; s.bottom = 0; s.backgroundColor = new Color(0, 0, 0, .45f); s.alignItems = Align.Center; s.justifyContent = Justify.Center; s.display = DisplayStyle.None;
        dialog.RegisterCallback<PointerDownEvent>(e => { if (e.target == dialog) CloseMapDialog(); });
        var panel = new VisualElement(); var p = panel.style; p.width = 480; p.maxHeight = Length.Percent(86); p.backgroundColor = PanelColor; Radius(p, 8); Border(p, 1, EdgeColor);
        var head = Bar(30); head.style.backgroundColor = Color.clear; head.style.borderBottomWidth = 1; head.style.borderBottomColor = EdgeColor;
        var title = Text("Map", bold: true); title.style.flexGrow = 1; head.Add(title);
        var close = new Button(CloseMapDialog) { text = "×", tooltip = "Close (Esc)" }; var x = close.style; x.width = 24; x.height = 22; Pad(x, 0); Radius(x, 4); Border(x, 0, Color.clear); x.backgroundColor = Color.clear; x.color = TextColor; x.fontSize = 14; head.Add(close);
        panel.Add(head);
        dialogScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; dialogScroll.style.flexShrink = 1; dialogBody = dialogScroll.contentContainer; Pad(dialogBody.style, 12); panel.Add(dialogScroll);
        dialog.Add(panel); root.Add(dialog);
    }

    private void OpenMapDialog(bool toNew) { dialogOpen = true; dialogToNew = toNew; dialogKey = ""; RefreshUi(); }
    private void CloseMapDialog() { dialogOpen = false; RefreshUi(); }

    private void RefreshDialog()
    {
        dialog.style.display = dialogOpen ? DisplayStyle.Flex : DisplayStyle.None;
        if (!dialogOpen) return;
        string key = (Doc == null ? "none" : Doc.GetHashCode() + "|" + Doc.UndoCount + "," + Doc.RedoCount + "|" + Doc.Meta.Spawns.Count + "," + Doc.Meta.Gates.Count + "," + Doc.Meta.Zones.Count + "," + Doc.Meta.Groups.Count) + "|" + Issues.Count + "|" + Stamps.ContainsKey("clip");
        if (key == dialogKey) return;
        dialogKey = key; dialogBody.Clear();
        if (hub == null) LoadContent();
        VisualElement last = null;
        void H(string t) { var l = Text(t, bold: true); l.style.marginTop = 8; l.style.marginBottom = 4; l.style.fontSize = 13; dialogBody.Add(l); last = l; }
        MapBody(dialogBody, H);
        if (dialogToNew && last != null) { var target = last; dialogScroll.schedule.Execute(() => dialogScroll.ScrollTo(target)); dialogToNew = false; }
    }
}
#endif
