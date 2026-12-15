#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The map tool's ground brush and what helps it (Docs/GroundSurfacePlan.md 10.8): the material list with real pictures, the surface and shape rows of the chosen material, the paint mode
//     (on top, replace top, whole cell, a numbered layer), brush size / round tip / line / rectangle, the eyedropper (Alt + click), the Photoshop-like Layers panel (eye, lock, picture, materials
//     per layer index, plus hiding by material, for the flat and the baked view), the ghost under the cursor (cells it changes, cells it leaves alone, the shape), shape outlines and the
//     "what the game sees" overlay (terrain per navigation cell, solid cells, the borders the barriers are built from). The brush itself is pure: PNGridMapBrush.cs.
// VI: Bút nền của công cụ map và phần hỗ trợ: danh sách vật liệu có ảnh thật, hàng bề mặt và hàng hình, chế độ đặt (trên cùng, thay lớp trên, cả ô, lớp số), cỡ/đầu tròn/đường/chữ nhật, ống hút
//     (Alt + bấm), bảng Layers kiểu Photoshop (mắt, khoá, ảnh nhỏ, vật liệu theo lớp, ẩn theo vật liệu, áp cho cả màu phẳng và ảnh nướng), bóng mờ dưới con trỏ, viền hình, lớp phủ "game thấy gì".
public sealed partial class PNGridMapEditorWindow
{
    public enum StrokeForm { Free, Line, Rect }

    public PNGroundPaintMode PaintMode = PNGroundPaintMode.Top;   // with EditLayer -1; EditLayer 0..7 means one numbered layer
    public string BrushShape;                                       // null = a full square
    public int BrushVariant = -1, BrushSurface;
    public int GroundSize = 1;                                      // ground cells
    public bool BrushRound;
    public StrokeForm Form = StrokeForm.Free;
    public string MaterialFilter = "";
    public readonly bool[] LockedLayers = new bool[PNGroundLimits.MaxLayers];
    public readonly HashSet<string> HiddenMaterials = new HashSet<string>(StringComparer.Ordinal);
    public float DimAmount = .6f;                                   // how dark the other layers get while one is chosen (0 = not at all)
    public bool ShowOutlines, ShowWalk, LayersCollapsed;
    public List<string> RecentGrounds = new List<string>();
    private string toast = ""; private double toastUntil; private (int x, int z) toastCell;

    private readonly HashSet<(int, int)> groundStroke = new HashSet<(int, int)>();
    private readonly Dictionary<string, Texture2D> thumbs = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
    private readonly List<Texture2D> layerPictures = new List<Texture2D>();
    private Texture2D tint;
    private bool altClick; private Vector2 altAt;
    private (int cx, int cz) lastEdited = (-1, -1);
    private Dictionary<int, (long signature, List<PNGroundBorder> borders)> borderCache = new Dictionary<int, (long, List<PNGroundBorder>)>();
    private PNGridWorldData borderData;

    private static readonly Color Ghost = new Color(1, 1, 1, .28f), GhostSkip = new Color(1f, .3f, .3f, .45f), GhostShape = new Color(1, 1, 1, .9f);

    // The brush the ground tools use now.
    public PNGroundBrush CurrentBrush()
    {
        var brush = new PNGroundBrush
        {
            Mode = EditLayer >= 0 ? PNGroundPaintMode.Layer : PaintMode, Layer = Math.Max(0, EditLayer), Material = Mathf.Clamp(GroundIndex, 0, Math.Max(0, groundNames.Length - 1)),
            Shape = BrushShape, Variant = BrushVariant, Surface = BrushSurface,
        };
        Array.Copy(LockedLayers, brush.Locked, LockedLayers.Length);
        return brush;
    }

    private static string ModeName(PNGroundPaintMode mode, int layer) => mode == PNGroundPaintMode.Top ? "On top" : mode == PNGroundPaintMode.ReplaceTop ? "Replace top" : mode == PNGroundPaintMode.Cell ? "Whole cell" : "Layer " + layer;

    private string SkipText(List<(int gx, int gz, PNGroundPaintSkip why)> skipped)
    {
        if (skipped.Count == 0) return "";
        string Why(PNGroundPaintSkip w) => w == PNGroundPaintSkip.Gap ? "no layer under it" : w == PNGroundPaintSkip.Locked ? "locked layer" : w == PNGroundPaintSkip.Full ? "stack full" : w == PNGroundPaintSkip.Bottom ? "a shape cannot be the bottom layer" : w == PNGroundPaintSkip.Frame ? "the shape's frame does not fit" : "the material rules refuse it";
        return "; left alone: " + string.Join(", ", skipped.GroupBy(s => s.why).Select(g => g.Count() + " (" + Why(g.Key) + ")"));
    }

    // A short note beside the cursor (cells a stroke left alone), gone after a few seconds.
    private void Toast(List<(int gx, int gz, PNGroundPaintSkip why)> skipped)
    {
        if (skipped.Count == 0) { toast = ""; return; }
        toast = "Left alone: " + SkipText(skipped).Substring("; left alone: ".Length); toastUntil = EditorApplication.timeSinceStartup + 3.0;
        int f = Doc.Data.GroundFactor; var last = skipped[skipped.Count - 1]; toastCell = (last.gx * f + f, last.gz * f);
    }

    private void DrawToast()
    {
        if (string.IsNullOrEmpty(toast) || EditorApplication.timeSinceStartup > toastUntil || Doc == null) return;
        var p = ToScreen(toastCell.x, toastCell.z); var content = new GUIContent(toast); var style = EditorStyles.whiteMiniLabel; var size = style.CalcSize(content);
        var box = new Rect(p.x + 8, p.y + 6, size.x + 12, size.y + 6);
        EditorGUI.DrawRect(box, new Color(.55f, .12f, .12f, .9f)); GUI.Label(new Rect(box.x + 6, box.y + 3, size.x, size.y), content, style);
    }
    private bool ToastShowing => !string.IsNullOrEmpty(toast) && EditorApplication.timeSinceStartup <= toastUntil + .2;

    // ---- painting ----
    private IEnumerable<(int gx, int gz)> TipAt(int x, int z)
    {
        int f = Doc.Data.GroundFactor;
        bool multi = !string.IsNullOrEmpty(BrushShape) && (groundContent?.Shape(BrushShape)?.IsMultiCell ?? false);
        return multi ? new[] { (x / f, z / f) } : PNGroundStroke.Tip(x / f, z / f, GroundSize, BrushRound);
    }

    // The ground cells of a line or rectangle stroke between two map cells.
    private IEnumerable<(int gx, int gz)> FormCells(int x0, int z0, int x1, int z1)
    {
        int f = Doc.Data.GroundFactor;
        return Form == StrokeForm.Line ? PNGroundStroke.Line(x0 / f, z0 / f, x1 / f, z1 / f, GroundSize, BrushRound) : PNGroundStroke.Rect(x0 / f, z0 / f, x1 / f, z1 / f);
    }

    // A drag gives the cursor's cells far apart when the mouse moves fast: the stroke joins them with a line of tips, so it never breaks up.
    private (int x, int z)? strokeLast;
    private void AddGroundStroke(int x, int z)
    {
        int f = Doc.Data.GroundFactor;
        bool multi = !string.IsNullOrEmpty(BrushShape) && (groundContent?.Shape(BrushShape)?.IsMultiCell ?? false);
        var cells = strokeLast.HasValue && !multi ? PNGroundStroke.Line(strokeLast.Value.x / f, strokeLast.Value.z / f, x / f, z / f, GroundSize, BrushRound) : TipAt(x, z);
        foreach (var c in cells) groundStroke.Add(c);
        strokeLast = (x, z);
    }

    private void PaintStroke(IEnumerable<(int gx, int gz)> cells)
    {
        var list = cells.ToList(); if (list.Count == 0) return;
        var skipped = new List<(int gx, int gz, PNGroundPaintSkip why)>();
        var brush = CurrentBrush();
        var result = Doc.PaintGround(list, brush, skipped);
        int chunk = PNGridWorldLimits.ChunkCells / Doc.Data.GroundFactor; var last = list[list.Count - 1]; lastEdited = (last.gx / chunk, last.gz / chunk);
        Status = "Paint " + ShortName(groundNames[brush.Material]) + (brush.Shape == null ? "" : " " + ShapeName(brush.Shape)) + " (" + ModeName(brush.Mode, brush.Layer) + "): " + result.Changed + " changed" + SkipText(skipped) + ".";
        Toast(skipped);
    }

    private void CommitGround()
    {
        var cells = groundStroke.ToList(); groundStroke.Clear(); strokeLast = null;
        if (Doc == null || cells.Count == 0) return;
        Try(() => PaintStroke(cells));
    }

    // The eraser on ground: the top layer (or the numbered one) of each cell, locked layers kept; the whole cell (void) in the cell mode.
    private void EraseGroundLayers(List<(int x, int z)> cells)
    {
        var ground = GroundCellsOf(cells);
        if (EditLayer >= 0) { if (!LockedLayers[EditLayer]) Report(Doc.RemoveLayers(ground, EditLayer)); return; }
        if (PaintMode == PNGroundPaintMode.Cell) { Report(Doc.PaintGround(ground, new PNGroundBrush { Mode = PNGroundPaintMode.Cell, Material = VoidIndex })); return; }
        var changed = new PNMapGroundResult();
        foreach (var group in ground.GroupBy(c => Doc.Data.LayerCount(c.gx, c.gz) - 1).Where(g => g.Key >= 0 && !LockedLayers[g.Key]))
        {
            var r = Doc.RemoveLayers(group, group.Key); changed.Changed += r.Changed; changed.Skipped += r.Skipped;
        }
        Report(changed);
    }

    // The fill: the connected ground cells under the click that show the same thing (the top material; the numbered layer's material in that mode), painted with the brush.
    private void FloodFillBrush(int x, int z)
    {
        var d = Doc.Data; int f = d.GroundFactor, layer = EditLayer;
        int At(int gx, int gz) => layer >= 0 ? (d.LayerCount(gx, gz) > layer ? d.Layer(gx, gz, layer).Material : -1) : d.TopGround(gx, gz);
        var start = (x / f, z / f); int from = At(start.Item1, start.Item2);
        var seen = new HashSet<(int, int)> { start }; var queue = new Queue<(int, int)>(); queue.Enqueue(start); var cells = new List<(int gx, int gz)>();
        while (queue.Count > 0 && cells.Count < 1000000)
        {
            var (gx, gz) = queue.Dequeue(); cells.Add((gx, gz));
            foreach (var (nx, nz) in new[] { (gx + 1, gz), (gx - 1, gz), (gx, gz + 1), (gx, gz - 1) })
                if (nx >= 0 && nz >= 0 && nx < d.GroundColumns && nz < d.GroundRows && !seen.Contains((nx, nz)) && At(nx, nz) == from) { seen.Add((nx, nz)); queue.Enqueue((nx, nz)); }
        }
        var brush = CurrentBrush(); brush.Shape = null;   // a fill puts squares; auto shape rounds them
        var skipped = new List<(int gx, int gz, PNGroundPaintSkip why)>();
        var result = Doc.PaintGround(cells, brush, skipped);
        Status = "Fill " + cells.Count + " ground cells: " + result.Changed + " changed" + SkipText(skipped) + ".";
        Toast(skipped);
    }

    // The eyedropper (the Picker tool, or Alt + click with any ground tool): material, shape, variant and surface of the layer under the cursor (the numbered layer in that mode).
    private void PickGround(int x, int z)
    {
        var d = Doc.Data; int f = d.GroundFactor;
        var pick = Doc.PickBrush(x / f, z / f, EditLayer >= 0 ? EditLayer : -1);
        if (pick == null) { Status = "Nothing to pick there."; return; }
        GroundIndex = pick.Material; Remember(groundNames[pick.Material]); BrushShape = pick.Shape; BrushVariant = pick.Variant; BrushSurface = pick.Surface;
        if (Current == Tool.Picker || !IsGroundTool(Current)) Current = Tool.Ground;
        Status = "Picked " + ShortName(groundNames[GroundIndex]) + (pick.Shape == null ? "" : ", " + ShapeName(pick.Shape) + (pick.Variant >= 0 ? " v" + pick.Variant : "")) + (pick.Surface > 0 ? ", surface " + pick.Surface : "") + " (layer " + pick.Layer + ").";
        optionsKey = ""; bodyKey = "";
    }

    private static bool IsGroundTool(Tool t) => t == Tool.Ground || t == Tool.Fill || t == Tool.Eraser || t == Tool.Hammer || t == Tool.Shape || t == Tool.AutoShape;

    // ---- options bar: mode, size, tip, form ----
    private void PaintModeChoice()
    {
        optionsBar.Add(Text("Put", true));
        var choices = new List<string> { "On top", "Replace top", "Whole cell" }; for (int i = 0; i < PNGroundLimits.MaxLayers; i++) choices.Add("Layer " + i);
        int at = EditLayer >= 0 ? 3 + EditLayer : PaintMode == PNGroundPaintMode.ReplaceTop ? 1 : PaintMode == PNGroundPaintMode.Cell ? 2 : 0;
        var field = new DropdownField(choices, at) { tooltip = "On top: a new layer over the stack (the same ground on top is changed, not piled up).\nReplace top: the top layer in place.\nWhole cell: the stack becomes this one layer (as before).\nLayer n: only that layer; a cell with fewer layers is left alone (shown red under the cursor)." };
        field.style.width = 104; field.style.marginLeft = 6; Skin(field);
        field.RegisterValueChangedCallback(e => SetPaintMode(choices.IndexOf(e.newValue)));
        optionsBar.Add(field);
    }

    private void SetPaintMode(int choice)
    {
        if (choice >= 3) EditLayer = choice - 3;
        else { EditLayer = -1; PaintMode = choice == 1 ? PNGroundPaintMode.ReplaceTop : choice == 2 ? PNGroundPaintMode.Cell : PNGroundPaintMode.Top; }
        optionsKey = ""; bodyKey = ""; viewDirty = true; RefreshUi(); Redraw();
    }

    private void GroundBrushOptions(Action gap)
    {
        optionsBar.Add(Text("Size", true)); var sl = new SliderInt(1, 8) { value = GroundSize }; sl.style.width = 80; sl.style.marginLeft = 6; sl.style.marginRight = 4; optionsBar.Add(sl);
        var n = Text(GroundSize.ToString()); n.style.width = 14; optionsBar.Add(n); sl.RegisterValueChangedCallback(e => { GroundSize = e.newValue; n.text = e.newValue.ToString(); Redraw(); });
        var round = Chip(BrushRound ? "Round" : "Square", null); round.clicked += () => { BrushRound = !BrushRound; round.text = BrushRound ? "Round" : "Square"; Redraw(); }; round.tooltip = "The tip of the brush"; optionsBar.Add(round);
        gap();
        foreach (var form in new[] { StrokeForm.Free, StrokeForm.Line, StrokeForm.Rect })
        {
            var captured = form; var b = Chip(form == StrokeForm.Free ? "Free" : form == StrokeForm.Line ? "Line" : "Rect", () => { Form = captured; optionsKey = ""; RefreshUi(); }, Form == form);
            b.tooltip = form == StrokeForm.Free ? "Paint where you drag" : form == StrokeForm.Line ? "Drag a straight line (45 degrees makes stairs the auto shape turns into diagonals)" : "Drag a filled rectangle"; optionsBar.Add(b);
        }
        gap(); PaintModeChoice(); gap(); BrushSummary();
    }

    // The chosen material, shape and surface in one line (the palette changes them).
    private VisualElement summaryHost; private string summaryKey = "";
    private void BrushSummary() { summaryHost = Row(); optionsBar.Add(summaryHost); summaryKey = ""; RefreshSummary(); }

    // Only the summary changes when the palette changes the brush: rebuilding the whole bar then could eat a click on it.
    private void RefreshSummary()
    {
        if (summaryHost == null || summaryHost.panel == null) return;
        string key = GroundIndex + "," + BrushShape + "," + BrushSurface + "," + grounds.Length;
        if (key == summaryKey) return;
        summaryKey = key; summaryHost.Clear();
        if (grounds.Length == 0) return;
        var bar = summaryHost;
        var id = groundNames[Mathf.Clamp(GroundIndex, 0, groundNames.Length - 1)];
        var pic = MaterialThumb(Mathf.Clamp(GroundIndex, 0, grounds.Length - 1));
        var sw = new Image { image = pic, scaleMode = ScaleMode.ScaleAndCrop }; sw.style.width = 20; sw.style.height = 20; Radius(sw.style, 4); sw.style.marginRight = 6;
        if (pic == null) { var g = grounds[Mathf.Clamp(GroundIndex, 0, grounds.Length - 1)]; sw.style.backgroundColor = (Color)new Color32(g.Red, g.Green, g.Blue, 255); }
        bar.Add(sw);
        bar.Add(Text(Pretty(id) + (BrushShape == null ? "" : ", " + ShapeName(BrushShape)) + (BrushSurface > 0 ? ", surface " + BrushSurface : ""), true));
    }

    // ---- material list ----
    private static string Pretty(string id) { var s = ShortName(id).Replace('_', ' '); return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

    private Texture2D MaterialThumb(int index)
    {
        if (index < 0 || index >= grounds.Length) return null;
        var g = grounds[index]; var look = g.Look;
        if (look == null || !g.Visible) return null;
        var drawn = look.Drawn;
        if (drawn != null && drawn.Kind == PNGroundDrawn.Frames && !string.IsNullOrEmpty(drawn.Atlas))
        {
            var frame = drawn.FrameList.Where(f => f.Shape == PNGroundShape.SquareId && f.Surface == 0).OrderBy(f => f.Exposed == 0 ? 0 : 1).FirstOrDefault();
            if (frame != null) return Thumb(drawn.Atlas + "#" + frame.X + "," + frame.Y, () => Shrunk(drawn.Atlas, new RectInt(frame.X, frame.Y, frame.Width, frame.Height)));
        }
        return look.Surfaces.Count > 0 ? SurfaceThumb(look.Surfaces[0].Image) : null;
    }

    private Texture2D SurfaceThumb(string image) => Thumb(image, () => Shrunk(image, null));

    private Texture2D Thumb(string key, Func<Texture2D> make)
    {
        if (thumbs.TryGetValue(key, out var t)) return t;
        try { t = make(); } catch (Exception error) { Debug.LogWarning("Map tool picture " + key + ": " + error.Message); t = null; }
        thumbs[key] = t; return t;
    }

    // A small copy of a base content picture (or a part of it, origin top-left as image editors show it).
    private static Texture2D Shrunk(string relative, RectInt? part, int size = 64)
    {
        var folder = Path.GetFullPath(BaseContentFolder()); var path = Path.GetFullPath(Path.Combine(folder, relative));
        if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("picture outside the base content");
        var source = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
        var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); var previous = RenderTexture.active;
        try
        {
            if (!source.LoadImage(File.ReadAllBytes(path), false)) throw new InvalidDataException("not a readable PNG");
            var scale = Vector2.one; var offset = Vector2.zero;
            if (part.HasValue) { var p = part.Value; scale = new Vector2((float)p.width / source.width, (float)p.height / source.height); offset = new Vector2((float)p.x / source.width, 1f - (float)(p.y + p.height) / source.height); }
            Graphics.Blit(source, rt, scale, offset);
            var small = new Texture2D(size, size, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            RenderTexture.active = rt; small.ReadPixels(new Rect(0, 0, size, size), 0, 0, false); small.Apply(false);
            return small;
        }
        finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(rt); UnityEngine.Object.DestroyImmediate(source); }
    }

    private void FreeThumbs()
    {
        foreach (var t in thumbs.Values) if (t != null) UnityEngine.Object.DestroyImmediate(t);
        thumbs.Clear(); FreeLayerPictures();
        if (tint != null) { UnityEngine.Object.DestroyImmediate(tint); tint = null; }
    }

    private void FreeLayerPictures() { foreach (var t in layerPictures) if (t != null) UnityEngine.Object.DestroyImmediate(t); layerPictures.Clear(); }

    // ---- choosing a ground ----
    private void ChooseMaterial(int index)
    {
        if (index < 0 || index >= grounds.Length) return;
        if (index != GroundIndex) { BrushShape = null; BrushVariant = -1; BrushSurface = 0; }
        GroundIndex = index; Remember(groundNames[index]);
        if (!IsGroundTool(Current) || Current == Tool.Eraser) Current = Tool.Ground;
        optionsKey = ""; bodyKey = ""; RefreshUi(); Redraw();
    }

    private void Remember(string id)
    {
        RecentGrounds.Remove(id); RecentGrounds.Insert(0, id);
        while (RecentGrounds.Count > 6) RecentGrounds.RemoveAt(RecentGrounds.Count - 1);
    }

    // X: back to the ground used before this one (and again to come back).
    private void SwapRecent()
    {
        var previous = RecentGrounds.Skip(1).Select(id => Array.IndexOf(groundNames, id)).FirstOrDefault(i => i >= 0 && i != GroundIndex);
        if (RecentGrounds.Count < 2 || previous < 0 || previous == GroundIndex) { Status = "No earlier ground to go back to."; return; }
        ChooseMaterial(previous); Status = "Ground: " + Pretty(groundNames[previous]) + " (X swaps back).";
    }

    private VisualElement Row() { var r = new VisualElement(); r.style.flexDirection = FlexDirection.Row; r.style.alignItems = Align.Center; return r; }

    private static ScrollView LimitedScroll(float maxHeight)
    {
        var s = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; s.style.maxHeight = maxHeight; s.style.flexShrink = 0; return s;
    }

    private string GroundTags(PNGroundDefinition g)
    {
        var tags = new List<string> { !g.Visible ? "nothing" : g.Walkable ? "walkable" : ShortName(g.Terrain.ToString()) == "water" ? "water" : "blocks" };
        if (g.Look?.Drawn != null) tags.Add("drawn"); else if (g.Look != null) tags.Add("baked");
        if (g.Look != null && g.Look.Surfaces.Count > 1) tags.Add(g.Look.Surfaces.Count + " surfaces");
        return string.Join(" · ", tags);
    }

    private const float TileWidth = 56, TileStep = 60;

    // A palette tile: a picture (or a drawn mark) with a short name under it.
    private Button PaletteTile(Action click, bool chosen, string tip, VisualElement picture, string name, bool test = false)
    {
        var b = new Button(click) { tooltip = tip }; var s = b.style;
        s.width = TileWidth; s.height = 72; s.marginLeft = 0; s.marginRight = TileStep - TileWidth; s.marginTop = 0; s.marginBottom = 4; Pad(s, 3); Radius(s, 6);
        s.flexDirection = FlexDirection.Column; s.alignItems = Align.Center; s.justifyContent = Justify.FlexStart;
        s.backgroundColor = chosen ? new Color(Accent.r, Accent.g, Accent.b, .35f) : new Color(1, 1, 1, .03f); Border(s, 1, chosen ? Accent : Color.clear);
        b.Add(picture);
        var label = Text(name, true); var ls = label.style; ls.fontSize = 11; ls.whiteSpace = WhiteSpace.NoWrap; ls.overflow = Overflow.Hidden; ls.textOverflow = TextOverflow.Ellipsis; ls.width = TileWidth - 4; ls.unityTextAlign = TextAnchor.MiddleCenter; ls.marginTop = 3; label.pickingMode = PickingMode.Ignore;
        if (chosen) label.style.color = TextColor;
        b.Add(label);
        if (test)
        {
            var mark = Text("test"); var ms = mark.style; ms.position = Position.Absolute; ms.right = 2; ms.top = 2; ms.fontSize = 9; ms.paddingLeft = 3; ms.paddingRight = 3; Radius(ms, 3);
            ms.backgroundColor = new Color(.85f, .55f, .15f, .95f); ms.color = Color.white; mark.pickingMode = PickingMode.Ignore; b.Add(mark);
        }
        return b;
    }

    private Image GroundPicture(int i, float size)
    {
        var g = grounds[i];
        var img = new Image { image = MaterialThumb(i), scaleMode = ScaleMode.ScaleAndCrop, pickingMode = PickingMode.Ignore }; img.style.width = size; img.style.height = size; Radius(img.style, 5);
        img.style.backgroundColor = g.Visible ? (Color)new Color32(g.Red, g.Green, g.Blue, 255) : new Color(.08f, .08f, .1f); return img;
    }

    // The Ground tab of the palette: recent grounds, then the grounds as tiles grouped by terrain (one scroll; a click chooses, the Brush card above shows its options).
    private void GroundPalette(VisualElement c)
    {
        var recent = RecentGrounds.Select(id => Array.IndexOf(groundNames, id)).Where(i => i >= 0).ToList();
        if (recent.Count > 1)
        {
            var strip = Row(); strip.style.marginBottom = 4; var label = Text("Recent", true); label.style.width = 48; strip.Add(label); c.Add(strip);
            foreach (int i in recent)
            {
                int at = i; var b = new Button(() => ChooseMaterial(at)) { tooltip = Pretty(groundNames[i]) + (i == GroundIndex ? " (now)" : "") + "\nX swaps to the ground used before" };
                var s = b.style; s.width = 28; s.height = 28; Pad(s, 1); s.marginLeft = 0; s.marginRight = 4; Radius(s, 5); s.backgroundColor = Color.clear; Border(s, 1, i == GroundIndex ? Accent : Color.clear);
                b.Add(GroundPicture(i, 24)); strip.Add(b);
            }
        }
        var shown = Enumerable.Range(0, grounds.Length).Where(i => offered.Contains(groundNames[i]) && (MaterialFilter.Length == 0 || groundNames[i].IndexOf(MaterialFilter, StringComparison.OrdinalIgnoreCase) >= 0 || (grounds[i].Description ?? "").IndexOf(MaterialFilter, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        if (shown.Count == 0) { c.Add(Text("No ground matches \"" + MaterialFilter + "\".", true)); return; }
        foreach (var group in shown.GroupBy(i => ShortName(grounds[i].Terrain.ToString())).OrderBy(g => g.Key == "land" ? 0 : g.Key == "water" ? 1 : g.Key == "rock" ? 2 : 3).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var head = Text(Pretty(group.Key), true); head.style.marginTop = 4; head.style.marginBottom = 3; c.Add(head);
            var grid = Row(); grid.style.flexWrap = Wrap.Wrap; grid.style.alignItems = Align.FlexStart; c.Add(grid);
            foreach (int i in group)
            {
                int at = i; var g = grounds[i];
                grid.Add(PaletteTile(() => ChooseMaterial(at), i == GroundIndex, Pretty(groundNames[i]) + "  (" + groundNames[i] + ")\n" + GroundTags(g) + (string.IsNullOrEmpty(g.Description) ? "" : "\n" + g.Description) + TestNote(groundNames[i]), GroundPicture(i, 48), Pretty(groundNames[i]), testIds.Contains(groundNames[i])));
            }
        }
    }

    // The Brush card at the top of the dock: the ground in hand (picture, name, kind), its surfaces (auto or one picture), its shapes (square, or one shape; 3 rows that scroll) and variants.
    private void BrushCard(VisualElement c)
    {
        if (grounds.Length == 0) { c.Add(Text("No grounds are registered.", true)); return; }
        int index = Mathf.Clamp(GroundIndex, 0, grounds.Length - 1); var g = grounds[index]; var look = g.Look;
        var head = Row(); head.style.marginBottom = 4; c.Add(head);
        var big = GroundPicture(index, 44); big.style.marginRight = 8; head.Add(big);
        var col = new VisualElement(); col.style.flexGrow = 1; col.style.flexShrink = 1; head.Add(col);
        col.Add(Text(Pretty(groundNames[index]), bold: true)); var tags = Text(GroundTags(g), true); tags.style.fontSize = 11; col.Add(tags);
        Button Tile(Action click, bool on, string tip)
        {
            var b = new Button(click) { tooltip = tip }; var s = b.style; s.width = 36; s.height = 36; Pad(s, 2); s.marginLeft = 0; s.marginRight = 4; s.marginTop = 0; s.marginBottom = 4; Radius(s, 6);
            s.backgroundColor = FieldColor; Border(s, on ? 2 : 1, on ? Color.white : EdgeColor); s.alignItems = Align.Center; s.justifyContent = Justify.Center; return b;
        }
        Label Word(string t) { var l = Text(t, true); l.style.fontSize = 11; l.pickingMode = PickingMode.Ignore; l.style.unityTextAlign = TextAnchor.MiddleCenter; return l; }
        Label Caption(string t) { var l = Text(t, true); l.style.marginTop = 2; l.style.marginBottom = 3; return l; }
        if (look != null && look.Surfaces.Count > 1)
        {
            c.Add(Caption("Surface: " + (BrushSurface == 0 ? "auto" : Path.GetFileNameWithoutExtension(look.Surfaces[Math.Min(BrushSurface, look.Surfaces.Count) - 1].Image))));
            var row = Row(); row.style.flexWrap = Wrap.Wrap; c.Add(row);
            var auto = Tile(() => { BrushSurface = 0; bodyKey = ""; RefreshUi(); }, BrushSurface == 0, "Automatic: picked by the weights and the seed"); auto.Add(Word("auto")); row.Add(auto);
            for (int s = 0; s < look.Surfaces.Count; s++)
            {
                int surface = s + 1; var sf = look.Surfaces[s];
                var t = Tile(() => { BrushSurface = surface; bodyKey = ""; RefreshUi(); }, BrushSurface == surface, Path.GetFileNameWithoutExtension(sf.Image) + "  (weight " + sf.Weight + ")\nThe brush pins this surface.");
                var img = new Image { image = SurfaceThumb(sf.Image), scaleMode = ScaleMode.ScaleAndCrop, pickingMode = PickingMode.Ignore }; img.style.width = 30; img.style.height = 30; Radius(img.style, 4); t.Add(img); row.Add(t);
            }
        }
        if (groundContent == null || !g.Visible) return;
        var shapes = groundContent.Shapes.Where(s => s.id != PNGroundShape.SquareId && g.AllowsShape(s.id)).ToList();
        if (shapes.Count == 0) return;
        var chosen = BrushShape == null ? null : groundContent.Shape(BrushShape);
        c.Add(Caption("Shape: " + (BrushShape == null ? "square" : ShapeName(BrushShape) + (chosen != null && chosen.IsMultiCell ? " (" + chosen.SizeX + " x " + chosen.SizeZ + ", from the lower left)" : ""))));
        var area = LimitedScroll(3 * 40 + 2); c.Add(area);
        var srow = Row(); srow.style.flexWrap = Wrap.Wrap; area.Add(srow);
        var square = Tile(() => { BrushShape = null; BrushVariant = -1; bodyKey = ""; RefreshUi(); }, BrushShape == null, "square: full squares (Auto shape rounds them later)"); square.Add(new ShapeGlyph(PNGroundShape.Square, 0, 28, ShapeTint(g))); srow.Add(square);
        VisualElement chosenTile = null;
        foreach (var (id, shape) in shapes)
        {
            string sid = id;
            var t = Tile(() => { BrushShape = sid; BrushVariant = -1; bodyKey = ""; RefreshUi(); }, BrushShape == id, ShapeName(id) + (shape.IsMultiCell ? "  (" + shape.SizeX + " x " + shape.SizeZ + ": click puts it with the cell as its lower left)" : ""));
            t.Add(new ShapeGlyph(shape, 0, 28, ShapeTint(g))); srow.Add(t); if (BrushShape == id) chosenTile = t;
        }
        if (chosenTile != null) area.schedule.Execute(() => area.ScrollTo(chosenTile));
        if (chosen != null && chosen.Variants > 1)
        {
            var vrow = Row(); vrow.style.flexWrap = Wrap.Wrap; c.Add(vrow); vrow.Add(Text("Variant", true));
            for (int v = -1; v < chosen.Variants && v < 12; v++) { int variant = v; var chip = Chip(v < 0 ? "auto" : v.ToString(), () => { BrushVariant = variant; bodyKey = ""; RefreshUi(); }, BrushVariant == v); chip.style.marginLeft = 4; vrow.Add(chip); }
        }
    }

    private static Color ShapeTint(PNGroundDefinition g) => Color.Lerp((Color)new Color32(g.Red, g.Green, g.Blue, 255), Color.white, .25f);

    // A ground shape drawn from its own polygons (lattice units, z up).
    private sealed class ShapeGlyph : VisualElement
    {
        private readonly PNGroundShape shape; private readonly int variant; private readonly Color tint;
        public ShapeGlyph(PNGroundShape shape, int variant, float size, Color tint)
        {
            this.shape = shape; this.variant = variant; this.tint = tint; style.width = size; style.height = size; pickingMode = PickingMode.Ignore; generateVisualContent += Draw;
        }
        private void Draw(MeshGenerationContext mgc)
        {
            var p = mgc.painter2D; float w = contentRect.width, h = contentRect.height; int lattice = PNGroundLimits.Lattice;
            float span = Mathf.Max(shape.SizeX, shape.SizeZ) * lattice, k = Mathf.Min(w, h) / span, ox = (w - shape.SizeX * lattice * k) * .5f, oy = (h - shape.SizeZ * lattice * k) * .5f;
            Vector2 P(int x, int z) => new Vector2(ox + x * k, h - oy - z * k);
            p.strokeColor = new Color(1, 1, 1, .25f); p.lineWidth = 1;
            p.BeginPath(); p.MoveTo(P(0, 0)); p.LineTo(P(shape.SizeX * lattice, 0)); p.LineTo(P(shape.SizeX * lattice, shape.SizeZ * lattice)); p.LineTo(P(0, shape.SizeZ * lattice)); p.ClosePath(); p.Stroke();
            p.fillColor = tint;
            foreach (var poly in shape.Polygons(variant))
            {
                p.BeginPath(); p.MoveTo(P(poly.X(0), poly.Z(0))); for (int i = 1; i < poly.Count; i++) p.LineTo(P(poly.X(i), poly.Z(i))); p.ClosePath(); p.Fill();
            }
        }
    }

    // A thing's name on its tile, without the "placeable_" every id starts with.
    private static string ThingShort(string id) { var s = ShortName(id); return Pretty(s.StartsWith("placeable_", StringComparison.Ordinal) ? s.Substring("placeable_".Length) : s); }

    private VisualElement ThingPicture(PNPlaceableDefinition def, float size)
    {
        int side = Mathf.Max(1, things.Max(x => Mathf.Max(x.Settings.Width, x.Settings.Depth)));
        var tile = new VisualElement { pickingMode = PickingMode.Ignore }; tile.style.width = size; tile.style.height = size; tile.style.backgroundColor = FieldColor; Radius(tile.style, 5); tile.style.alignItems = Align.Center; tile.style.justifyContent = Justify.Center;
        var shape = new VisualElement { pickingMode = PickingMode.Ignore }; shape.style.width = (size - 10) * def.Settings.Width / side; shape.style.height = (size - 10) * def.Settings.Depth / side; Radius(shape.style, 3); shape.style.backgroundColor = ThingColor(def);
        if (!def.Settings.BlocksPath) Border(shape.style, 2, new Color(1f, 1f, 1f, .7f));
        tile.Add(shape); return tile;
    }

    // The Things tab of the palette: the things as tiles (their footprint drawn to scale, outlined when they do not block the way).
    private void ThingList(VisualElement c)
    {
        if (things.Length == 0) { c.Add(Text("No placeable things are registered.", true)); return; }
        ThingFilterBar(c);   // PL10: kind, tier, tag (the search box above filters by name)
        var grid = Row(); grid.style.flexWrap = Wrap.Wrap; grid.style.alignItems = Align.FlexStart; grid.style.marginTop = 4; c.Add(grid);
        int shown = 0;
        for (int i = 0; i < things.Length; i++)
        {
            int at = i; var def = things[i]; bool chosen = i == ThingIndex;
            if (!offered.Contains(thingNames[i]) || !ThingFilter.Matches(def)) continue; shown++;
            grid.Add(PaletteTile(() => { ThingIndex = at; ThingStyle = 0; Current = Tool.Place; optionsKey = ""; bodyKey = ""; RefreshUi(); }, chosen, Pretty(thingNames[i]) + "  (" + thingNames[i] + ")\n" + ThingTip(def) + TestNote(thingNames[i]), ThingTile(def, 48), ThingShort(thingNames[i]), testIds.Contains(thingNames[i])));
        }
        if (shown == 0) c.Add(Text("Nothing matches the filter.", true));
    }

    // The card for the Thing tool: the chosen thing, its footprint and what it does.
    private void ThingCard(VisualElement c)
    {
        if (things.Length == 0) { c.Add(Text("No placeable things are registered.", true)); return; }
        int i = Mathf.Clamp(ThingIndex, 0, things.Length - 1); var def = things[i];
        var head = Row(); c.Add(head); var pic = ThingTile(def, 44); pic.style.marginRight = 8; head.Add(pic);
        var col = new VisualElement(); col.style.flexGrow = 1; col.style.flexShrink = 1; head.Add(col);
        col.Add(Text(ThingShort(thingNames[i]), bold: true)); var tip = Text(ThingTip(def), true); tip.style.fontSize = 11; col.Add(tip);
        int styles = PNPlaceTurns.Styles(def.Settings);
        var hint2 = Text("R turns it (direction " + ThingDirection + ")" + (styles > 1 ? ", T the next style (" + (ThingStyle + 1) + " of " + styles + ")" : "") + (def.Settings.Small != null || def.Settings.Decor ? ", Shift places it freely (no 12.5 cm snap)" : "") + ".", true); hint2.style.marginTop = 4; c.Add(hint2);
        if (def.Settings.Decor) { var lift = new SliderInt("Lift (cm)", -200, 400) { value = DecorLift, showInputField = true }; Skin(lift); lift.RegisterValueChangedCallback(e => DecorLift = e.newValue); c.Add(lift); }
    }

    // The Layers section of the dock: the paint mode, one row per layer index (eye, lock, picture, main ground; click = paint only on it), the dim slider, hiding by ground.
    private void LayersBody(VisualElement c)
    {
        var modes = Row(); modes.style.flexWrap = Wrap.Wrap; c.Add(modes);
        foreach (var (label, choice, tip) in new[] { ("On top", 0, "A new layer over the stack (the same ground on top is changed, not piled up)"), ("Replace top", 1, "The top layer in place"), ("Whole cell", 2, "The stack becomes this one layer") })
        {
            bool on = EditLayer < 0 && (choice == 0 ? PaintMode == PNGroundPaintMode.Top : choice == 1 ? PaintMode == PNGroundPaintMode.ReplaceTop : PaintMode == PNGroundPaintMode.Cell);
            int captured = choice; var chip = Chip(label, () => SetPaintMode(captured), on); chip.tooltip = tip; chip.style.fontSize = 11; chip.style.paddingLeft = 6; chip.style.paddingRight = 6; modes.Add(chip);
        }
        if (Doc == null) { c.Add(Text("No map.", true)); return; }
        var use = Doc.LayerUse();
        // "+ New layer": choose the first layer index no cell has yet; it takes shape only where you paint (cells without the layer under it are left alone, Gap).
        int next = use.Count; bool full = next >= PNGroundLimits.MaxLayers;
        var spacer = new VisualElement(); spacer.style.flexGrow = 1; modes.Add(spacer);
        var add = Chip("+ New layer", () =>
        {
            Status = "New layer " + next + ": it appears on the cells you paint" + (next > 0 ? " that already have layer " + (next - 1) + " (others are left alone)" : "") + ". Click the row again for On top.";
            SetPaintMode(3 + next);
        }, EditLayer == next && !full);
        add.tooltip = full ? "Every cell already can hold at most " + PNGroundLimits.MaxLayers + " layers; all are in use" : "Paint on a new empty layer (Layer " + next + "). A layer only exists on the cells you paint.";
        add.SetEnabled(!full); add.style.fontSize = 11; add.style.paddingLeft = 6; add.style.paddingRight = 6; modes.Add(add);
        int rows = Math.Min(PNGroundLimits.MaxLayers, Math.Max(use.Count + 1, 2));
        FreeLayerPictures();
        for (int i = rows - 1; i >= 0; i--)
        {
            int layer = i; bool current = EditLayer == i;
            string what = i < use.Count && use[i].Count > 0 ? string.Join(" · ", use[i].OrderByDescending(x => x.Value).Select(x => Pretty(x.Key) + " " + x.Value)) : "empty";
            var row = Row(); var rs = row.style; rs.height = 30; rs.marginTop = 1; rs.marginBottom = 1; rs.paddingLeft = 2; rs.paddingRight = 4; Radius(rs, 5); rs.flexShrink = 0;
            rs.backgroundColor = current ? new Color(Accent.r, Accent.g, Accent.b, .35f) : new Color(1, 1, 1, .04f); Border(rs, 1, current ? Accent : Color.clear);
            row.tooltip = "Layer " + i + (i == 0 ? " (bottom)" : "") + ": " + what + "\nClick to paint only on this layer; click again for On top.";
            row.RegisterCallback<ClickEvent>(e => { if (!(e.target is Button)) SetPaintMode(EditLayer == layer ? 0 : 3 + layer); });
            Button Icon(string glyph, bool on, string tip, Action click)
            {
                var b = new Button(click) { tooltip = tip }; var s = b.style; s.width = 22; s.height = 22; Pad(s, 0); s.marginLeft = 0; s.marginRight = 1; Radius(s, 4); Border(s, 0, Color.clear);
                s.backgroundColor = Color.clear; s.alignItems = Align.Center; s.justifyContent = Justify.Center;
                b.Add(new Glyph(glyph, 15) { Tint = on ? TextColor : new Color(.42f, .43f, .47f) }); return b;
            }
            row.Add(Icon(ShownLayers[i] ? "eye" : "eyeoff", ShownLayers[i], "Show or hide this layer (flat and baked view)", () => { ShownLayers[layer] = !ShownLayers[layer]; viewDirty = true; bodyKey = ""; RefreshUi(); Redraw(); }));
            row.Add(Icon(LockedLayers[i] ? "lock" : "unlock", LockedLayers[i], "Lock: brushes, fill and eraser leave this layer alone", () => { LockedLayers[layer] = !LockedLayers[layer]; bodyKey = ""; RefreshUi(); }));
            var picture = LayerPicture(i); layerPictures.Add(picture);
            var img = new Image { image = picture, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore }; img.style.width = 24; img.style.height = 24; img.style.marginLeft = 2; img.style.marginRight = 6; img.style.backgroundColor = new Color(0, 0, 0, .35f); Radius(img.style, 3);
            row.Add(img);
            var title = Text("Layer " + i, bold: current); title.pickingMode = PickingMode.Ignore; title.style.width = 52; title.style.whiteSpace = WhiteSpace.NoWrap; row.Add(title);
            var main = i < use.Count && use[i].Count > 0 ? Pretty(use[i].OrderByDescending(x => x.Value).First().Key) + (use[i].Count > 1 ? " +" + (use[i].Count - 1) : "") : "empty";
            var info = Text(main, true); info.style.flexGrow = 1; info.style.flexShrink = 1; info.style.whiteSpace = WhiteSpace.NoWrap; info.style.overflow = Overflow.Hidden; info.style.textOverflow = TextOverflow.Ellipsis; info.pickingMode = PickingMode.Ignore; row.Add(info);
            Button Arrow(string text, bool enabled, string tip, Action click)
            {
                var b = new Button(click) { text = text, tooltip = tip }; var s = b.style; s.width = 18; s.height = 20; Pad(s, 0); s.marginLeft = 0; s.marginRight = 0; s.fontSize = 9; Radius(s, 3); Border(s, 0, Color.clear);
                s.backgroundColor = Color.clear; s.color = enabled ? TextColor : new Color(.35f, .36f, .4f); b.SetEnabled(enabled); return b;
            }
            bool hasThis = i < use.Count && use[i].Count > 0;
            row.Add(Arrow("▲", hasThis && i + 1 < PNGroundLimits.MaxLayers && i + 1 < use.Count, "Move this layer up: swap it with layer " + (i + 1) + " in every cell that has both (one undo step)", () => MoveLayerClick(layer, true)));
            row.Add(Arrow("▼", hasThis && i > 0, "Move this layer down: swap it with layer " + (i - 1) + " in every cell that has both (one undo step)", () => MoveLayerClick(layer, false)));
            c.Add(row);
        }

        var dimRow = Row(); dimRow.style.marginTop = 4; dimRow.tooltip = "How much the other layers darken while one layer is chosen (0 = not at all)"; c.Add(dimRow);
        dimRow.Add(Text("Dim others", true)); var dim = new Slider(0, 1) { value = DimAmount }; dim.style.flexGrow = 1; dim.style.marginLeft = 6; dimRow.Add(dim);
        dim.RegisterValueChangedCallback(e => { DimAmount = e.newValue; viewDirty = true; Redraw(); });

        var materials = use.SelectMany(x => x.Keys).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (materials.Count == 0) return;
        var head = Text("Hide by ground", true); head.style.marginTop = 4; c.Add(head);
        var wrap = Row(); wrap.style.flexWrap = Wrap.Wrap; c.Add(wrap);
        foreach (var id in materials)
        {
            string m = id; bool shown = !HiddenMaterials.Contains(id);
            var chip = Chip(Pretty(id), () => { if (!HiddenMaterials.Remove(m)) HiddenMaterials.Add(m); viewDirty = true; bodyKey = ""; RefreshUi(); Redraw(); }, shown);
            chip.tooltip = shown ? "Shown; click to hide this ground in both views" : "Hidden; click to show it"; chip.style.fontSize = 11; chip.style.paddingLeft = 6; chip.style.paddingRight = 6;
            if (!shown) chip.style.color = DimColor;
            chip.AddManipulator(new ContextualMenuManipulator(e => GroundChipMenu(e, m)));
            chip.tooltip += "\nRight click: replace this ground with the one chosen in the palette.";
            wrap.Add(chip);
        }
    }

    // A picture of one layer index over the whole map (the material colour where a cell has that layer).
    private Texture2D LayerPicture(int layer)
    {
        var d = Doc.Data; var t = new Texture2D(d.GroundColumns, d.GroundRows, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        var px = new Color32[d.GroundColumns * d.GroundRows];
        for (int gz = 0; gz < d.GroundRows; gz++) for (int gx = 0; gx < d.GroundColumns; gx++)
        {
            if (d.LayerCount(gx, gz) <= layer) continue;
            int m = d.Layer(gx, gz, layer).Material; if (m >= grounds.Length) continue;
            var g = grounds[m]; px[gz * d.GroundColumns + gx] = g.Visible ? new Color32(g.Red, g.Green, g.Blue, 255) : new Color32(20, 20, 26, 255);
        }
        t.SetPixels32(px); t.Apply(false); return t;
    }

    // ---- what is shown ----
    private bool MaterialShown(int material) => HiddenMaterials.Count == 0 || material >= groundNames.Length || !HiddenMaterials.Contains(groundNames[material]);
    private bool AnythingHidden => HiddenMaterials.Count > 0 || ShownLayers.Any(v => !v);
    private Func<int, ushort, bool> BakeFilter() => AnythingHidden ? (layer, m) => ShownLayers[layer] && MaterialShown(m) : (Func<int, ushort, bool>)null;
    private string BakeFilterKey() => string.Join("", ShownLayers.Select(v => v ? '1' : '0')) + "|" + string.Join(",", HiddenMaterials.OrderBy(x => x, StringComparer.Ordinal));

    // The layer index the flat view shows at a navigation cell (the highest shown layer covering its centre), -1 for none.
    private int VisibleLayerAt(int x, int z)
    {
        var d = Doc.Data; int f = d.GroundFactor, gx = x / f, gz = z / f, lattice = PNGroundLimits.Lattice;
        int px = (2 * (x % f) + 1) * lattice / (2 * f), pz = (2 * (z % f) + 1) * lattice / (2 * f);
        for (int i = d.LayerCount(gx, gz) - 1; i >= 0; i--) if (ShownLayers[i] && MaterialShown(d.Layer(gx, gz, i).Material) && d.Covers(gx, gz, i, px, pz)) return i;
        return -1;
    }

    // The tint over both views (navigation cells): the other layers dimmed while one is chosen, and the "what the game sees" colours.
    private void UpdateTint()
    {
        var d = Doc.Data; bool dim = DimAmount > .01f && EditLayer >= 0; byte dark = (byte)Mathf.Clamp(DimAmount * 235, 0, 255);
        if (!dim && !ShowWalk) return;
        if (tint == null || tint.width != d.Width || tint.height != d.Depth)
        {
            if (tint != null) UnityEngine.Object.DestroyImmediate(tint);
            tint = new Texture2D(d.Width, d.Depth, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        }
        var px = new Color32[d.Width * d.Depth];
        for (int z = 0; z < d.Depth; z++) for (int x = 0; x < d.Width; x++)
        {
            Color32 c = default;
            if (ShowWalk)
            {
                int g = d.GroundAt(x, z);
                var def = g < grounds.Length ? grounds[g] : null;
                if (d.IsSolid(x, z)) c = new Color32(230, 60, 60, 150);
                else if (def == null || !def.Visible) c = new Color32(0, 0, 0, 170);
                else if (def.Walkable) c = new Color32(80, 230, 120, 40);
                else if (ShortName(def.Terrain.ToString()) == "water") c = new Color32(40, 120, 255, 120);
                else c = new Color32(240, 110, 40, 130);
            }
            if (dim && VisibleLayerAt(x, z) != EditLayer) c = c.a == 0 ? new Color32(10, 10, 14, dark) : new Color32((byte)(c.r / 3), (byte)(c.g / 3), (byte)(c.b / 3), (byte)Math.Max((int)c.a, (int)dark));
            px[z * d.Width + x] = c;
        }
        tint.SetPixels32(px); tint.Apply(false);
    }

    private void DrawTint()
    {
        if (tint == null || Doc == null || !(ShowWalk || (DimAmount > .01f && EditLayer >= 0))) return;
        GUI.DrawTexture(new Rect(pan.x, pan.y, Doc.Data.Width * zoom, Doc.Data.Depth * zoom), tint, ScaleMode.StretchToFill, true);
    }

    private (int x0, int z0, int x1, int z1) VisibleGround(Vector2 size)
    {
        var d = Doc.Data; int f = d.GroundFactor;
        int x0 = Mathf.Max(0, Mathf.FloorToInt(-pan.x / zoom) / f), x1 = Mathf.Min(d.GroundColumns - 1, Mathf.CeilToInt((size.x - pan.x) / zoom) / f);
        int z0 = Mathf.Max(0, (d.Depth - Mathf.CeilToInt((size.y - pan.y) / zoom)) / f), z1 = Mathf.Min(d.GroundRows - 1, (d.Depth - Mathf.FloorToInt(-pan.y / zoom)) / f);
        return (x0, z0, x1, z1);
    }

    private Vector2 LatticeToScreen(long lx, long lz)
    {
        float f = Doc.Data.GroundFactor / (float)PNGroundLimits.Lattice;
        return ToScreen(lx * f, lz * f);
    }

    private void DrawShapeAt(PNGroundShape shape, int variant, int ax, int az, Color color, float width = 2f)
    {
        long ox = (long)ax * PNGroundLimits.Lattice, oz = (long)az * PNGroundLimits.Lattice;
        Handles.color = color;
        foreach (var poly in shape.Polygons(variant))
        {
            var points = new Vector3[poly.Count + 1];
            for (int i = 0; i <= poly.Count; i++) points[i] = LatticeToScreen(ox + poly.X(i % poly.Count), oz + poly.Z(i % poly.Count));
            Handles.DrawAAPolyLine(width, points);
        }
    }

    // Outlines of every shaped layer on screen (shown layers; the chosen layer brighter).
    private void DrawOutlines(Vector2 size)
    {
        if (!ShowOutlines || zoom * Doc.Data.GroundFactor < 6) return;
        var d = Doc.Data; var (x0, z0, x1, z1) = VisibleGround(size);
        for (int gz = Math.Max(0, z0 - 3); gz <= z1; gz++) for (int gx = Math.Max(0, x0 - 3); gx <= x1; gx++)
        {
            int count = d.LayerCount(gx, gz);
            for (int i = 1; i < count; i++)
            {
                var l = d.Layer(gx, gz, i); if (l.InCluster || !ShownLayers[i] || !MaterialShown(l.Material)) continue;
                var shape = d.Shapes[l.Shape]; if (shape.Id == PNGroundShape.SquareId) continue;
                DrawShapeAt(shape, d.EffectiveVariant(gx, gz, i), gx, gz, EditLayer < 0 || EditLayer == i ? new Color(1, 1, 1, .85f) : new Color(1, 1, 1, .3f), 1.6f);
            }
        }
        Handles.color = Color.white;
    }

    // The borders the game builds its barriers from (between terrains), for the chunks on screen; kept per chunk until its 3 x 3 neighbourhood changes.
    private void DrawBorders(Vector2 size)
    {
        if (!ShowWalk) return;
        var d = Doc.Data; if (!ReferenceEquals(borderData, d)) { borderCache.Clear(); borderData = d; }
        var classes = new Dictionary<string, int>(StringComparer.Ordinal);
        int ClassOf(ushort m)
        {
            string terrain = m < grounds.Length ? (grounds[m].Visible ? grounds[m].Terrain.ToString() : "void") : "void";
            if (!classes.TryGetValue(terrain, out int c)) classes[terrain] = c = classes.Count;
            return c;
        }
        int chunk = PNGridWorldLimits.ChunkCells;
        int cx0 = Mathf.Max(0, Mathf.FloorToInt(-pan.x / zoom / chunk)), cx1 = Mathf.Min(d.ChunksX - 1, Mathf.FloorToInt((size.x - pan.x) / zoom / chunk));
        int cz0 = Mathf.Max(0, Mathf.FloorToInt((d.Depth - (size.y - pan.y) / zoom) / chunk)), cz1 = Mathf.Min(d.ChunksZ - 1, Mathf.FloorToInt((d.Depth + pan.y / zoom) / chunk));
        if ((cx1 - cx0 + 1) * (cz1 - cz0 + 1) > 64) return;
        Handles.color = new Color(1f, .9f, .2f, .95f);
        float metres = 1f / d.CellSize;
        for (int cz = cz0; cz <= cz1; cz++) for (int cx = cx0; cx <= cx1; cx++)
        {
            int index = d.ChunkIndex(cx, cz); long signature = 0;
            for (int z = Math.Max(0, cz - 1); z <= Math.Min(d.ChunksZ - 1, cz + 1); z++) for (int x = Math.Max(0, cx - 1); x <= Math.Min(d.ChunksX - 1, cx + 1); x++) signature = signature * 31 + d.ChunkVersionAt(d.ChunkIndex(x, z)) + 1;
            if (!borderCache.TryGetValue(index, out var entry) || entry.signature != signature) borderCache[index] = entry = (signature, PNGroundBorders.ForChunk(d, cx, cz, ClassOf));
            foreach (var b in entry.borders) Handles.DrawAAPolyLine(2.5f, ToScreen((float)(b.X0 * metres), (float)(b.Z0 * metres)), ToScreen((float)(b.X1 * metres), (float)(b.Z1 * metres)));
        }
        Handles.color = Color.white;
    }

    // The ghost of a ground brush under the cursor (or of the line / rectangle being dragged): cells it changes, cells it leaves alone (red), and its shape.
    private void DrawGroundGhost()
    {
        if (Doc == null || hoverX < 0 || groundNames.Length == 0) return;
        bool paint = Current == Tool.Ground, fill = Current == Tool.Fill;
        if (!paint && !fill) return;
        var d = Doc.Data; int f = d.GroundFactor;
        IEnumerable<(int gx, int gz)> cells = fill ? new[] { (hoverX / f, hoverZ / f) } : dragging && Form != StrokeForm.Free ? FormCells(dragX, dragZ, hoverX, hoverZ) : dragging ? groundStroke.Concat(TipAt(hoverX, hoverZ)) : TipAt(hoverX, hoverZ);
        var list = cells.Where(c => c.gx >= 0 && c.gz >= 0 && c.gx < d.GroundColumns && c.gz < d.GroundRows).Distinct().Take(4096).ToList();
        var brush = CurrentBrush(); if (fill) brush.Shape = null;
        HashSet<(int, int)> skips;
        try { skips = new HashSet<(int, int)>(Doc.BrushSkips(list, brush).Select(s => (s.gx, s.gz))); } catch { skips = new HashSet<(int, int)>(); }
        var shape = brush.Shape == null ? null : groundContent?.Shape(brush.Shape);
        var picture = MaterialThumb(brush.Material); bool edges = list.Count <= 256 && zoom * f >= 6;
        foreach (var (gx, gz) in list)
        {
            bool skip = skips.Contains((gx, gz));
            int w = shape != null && shape.IsMultiCell ? shape.SizeX : 1, h = shape != null && shape.IsMultiCell ? shape.SizeZ : 1;
            var r = RegionRect(new PNGridRegion(gx * f, gz * f, (gx + w) * f - 1, (gz + h) * f - 1));
            // The brush shows the ground it puts (its picture; fainter under a shape, whose outline is drawn on top); a cell it leaves alone is red.
            if (skip || picture == null) EditorGUI.DrawRect(r, skip ? GhostSkip : Ghost);
            else { var keep = GUI.color; GUI.color = new Color(1, 1, 1, shape == null ? .75f : .35f); GUI.DrawTexture(r, picture, ScaleMode.StretchToFill, true); GUI.color = keep; }
            if (edges) Handles.DrawSolidRectangleWithOutline(r, Color.clear, skip ? new Color(1f, .4f, .4f, .8f) : new Color(1, 1, 1, .55f));
            if (shape != null && !skip && zoom * f >= 6) DrawShapeAt(shape, Math.Max(0, brush.Variant), gx, gz, GhostShape, 2f);
        }
        Handles.color = Color.white;
        if (!fill && list.Count > 0 && skips.Count > 0 && zoom * f >= 4)
        {
            var (lx, lz) = list[list.Count - 1]; var p = ToScreen(lx * f + f, lz * f);
            GUI.Label(new Rect(p.x + 4, p.y + 2, 260, 18), skips.Count + " left alone (" + ModeName(brush.Mode, brush.Layer) + ")", EditorStyles.whiteMiniLabel);
        }
    }

    // Jumps to the cell of a check issue: selects it, zooms in if needed and centres it.
    private void JumpTo(int x, int z)
    {
        if (Doc == null || x < 0 || !Doc.Data.InBounds(x, z)) { Status = "That issue has no cell."; return; }
        if (zoom < 12) zoom = 12;
        Current = Tool.Inspect; ClearSelection(); selCellX = x; selCellZ = z; Focus(x, z); CloseMapDialog(); DescribeCell(x, z);
        Status = "Cell (" + x + ", " + z + ").";
    }
}
#endif
