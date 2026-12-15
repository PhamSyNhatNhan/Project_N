#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The ground side of the map tool's window (Docs/GroundSurfacePlan.md section 8, GS7): the edit layer, the hammer, shapes, auto-shaping, the layer stack of a cell with its pins, hidden layers,
//     per-map surface weights and the real baked preview. Every change goes through PNGridMapDoc (PNGridMapGround.cs).
// VI: Phần nền của cửa sổ công cụ map (GS7): lớp đang sửa, búa hình, hình, tự bo, chồng lớp của ô và ghim, ẩn lớp, trọng số bề mặt theo map, preview bake thật.
public sealed partial class PNGridMapEditorWindow
{
    // -1 = the paint mode decides (PaintMode: on top, replace top, whole cell); 0..7 = only that layer.
    public int EditLayer = -1;
    public string ShapeId = PNGroundShape.SquareId;
    public int ShapeVariant = -1;               // -1 = from the world seed
    public bool AutoOnlyMaterial;               // auto shape only the chosen ground
    public bool AutoFill = true;                // auto shape also rounds the inner corners
    public string NewGround = "project_n:grass";  // laid over the bedrock of a new map; empty = bedrock only
    public bool BakedGround, BakedInk = true;
    public readonly bool[] ShownLayers = { true, true, true, true, true, true, true, true };

    private PNGridMapContent groundContent;
    private PNGridMapGroundPreview groundPreview;
    private Texture2D overlay;
    private bool hammerBack;

    private static string BaseContentFolder() => Path.Combine(Application.streamingAssetsPath, "BaseContent");
    private static bool IsRectTool(Tool t) => t == Tool.Inspect || t == Tool.Gate || t == Tool.Zone || t == Tool.AutoShape || t == Tool.Ambience;

    private PNGridRegion GroundRect(int x, int z)
    {
        int f = Doc.Data.GroundFactor;
        return new PNGridRegion(x / f * f, z / f * f, x / f * f + f - 1, z / f * f + f - 1).Clip(Doc.Data.Width, Doc.Data.Depth);
    }

    private List<(int gx, int gz)> GroundCellsOf(List<(int x, int z)> cells)
    {
        int f = Doc.Data.GroundFactor;
        return cells.Select(c => (c.x / f, c.z / f)).Distinct().ToList();
    }

    private void Report(PNMapGroundResult result)
    {
        Status = "Ground: " + result + (result.Skipped > 0 ? " (no layer below, or the materials do not allow it)" : "") + ".";
    }

    // The layer the hammer and the shape tool work on: the edit layer, or the top layer of the cell when the whole cell is chosen.
    private int TargetLayer(int gx, int gz) => EditLayer >= 0 ? EditLayer : Doc.Data.LayerCount(gx, gz) - 1;

    private void Hammer(int x, int z)
    {
        int f = Doc.Data.GroundFactor, gx = x / f, gz = z / f, layer = TargetLayer(gx, gz);
        string shape = Doc.CycleShape(gx, gz, layer, hammerBack ? -1 : 1);
        Status = "Layer " + layer + ": " + shape + " " + Doc.Data.EffectiveVariant(gx, gz, layer) + ".";
    }

    private void PlaceShape(int x, int z)
    {
        int f = Doc.Data.GroundFactor, gx = x / f, gz = z / f, layer = TargetLayer(gx, gz);
        var shape = groundContent.Shape(ShapeId);
        Doc.SetShape(gx, gz, layer, ShapeId, shape != null && ShapeVariant >= shape.Variants ? -1 : ShapeVariant);
        Status = "Layer " + layer + ": " + ShapeId + ".";
    }

    private void AutoShapeRegion(PNGridRegion region)
    {
        var result = Doc.AutoShape(region, EditLayer <= 0 ? -1 : EditLayer, AutoOnlyMaterial && groundNames.Length > 0 ? groundNames[GroundIndex] : null, AutoFill);
        Status = "Auto shape: " + result + ".";
    }

    // ---- what a cell holds ----
    private static string ShortName(string id) { int at = id.IndexOf(':'); return at < 0 ? id : id.Substring(at + 1); }
    private static string ShapeName(string id) { var name = ShortName(id); return name.StartsWith("shape.", StringComparison.Ordinal) ? name.Substring(6) : name; }
    private static string ShortShape(string id) => id == PNGroundShape.SquareId ? "" : " " + ShapeName(id);

    private string StackSummary(int gx, int gz)
    {
        var d = Doc.Data; int count = d.LayerCount(gx, gz);
        if (count == 0) return "(none)";
        return string.Join(" / ", Enumerable.Range(0, count).Select(i => ShortName(d.Palette[d.Layer(gx, gz, i).Material]) + ShortShape(Doc.ShapeAt(gx, gz, i))));
    }

    private string LayerText(int gx, int gz, int i)
    {
        var d = Doc.Data; var layer = d.Layer(gx, gz, i); var (ax, az) = Doc.AnchorOf(gx, gz, i); var anchor = d.Layer(ax, az, i); var shape = d.Shapes[anchor.Shape];
        var text = i + ": " + ShortName(d.Palette[layer.Material]) + ", " + ShapeName(shape.Id);
        if (shape.Variants > 1) text += " v" + d.EffectiveVariant(ax, az, i) + (anchor.Pinned ? " (pinned)" : "");
        if (layer.InCluster) text += " (part of the shape at " + ax + "," + az + ")";
        if (layer.Surface != 0) text += ", surface " + layer.Surface;
        return text;
    }

    private IEnumerable<string> StackLines(int gx, int gz)
    {
        int count = Doc.Data.LayerCount(gx, gz);
        yield return "Ground cell (" + gx + ", " + gz + "): " + (count == 0 ? "no layers" : count + " layers, bottom first");
    }

    // The stack of the selected cell: per layer what it is, and its surface pin.
    private void StackEditor(VisualElement c, Action<string> H, int gx, int gz)
    {
        var d = Doc.Data;
        for (int i = d.LayerCount(gx, gz) - 1; i >= 0; i--)
        {
            int layer = i;
            var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; row.style.flexWrap = Wrap.Wrap; row.style.alignItems = Align.Center; row.style.marginTop = 4; c.Add(row);
            row.Add(Chip("Edit " + layer, () => SetPaintMode(3 + layer), EditLayer == layer));
            var text = Text(LayerText(gx, gz, layer)); text.style.flexShrink = 1; row.Add(text);
            var look = groundContent?.Ground(d.Palette[d.Layer(gx, gz, layer).Material])?.Look;
            if (look == null || look.Surfaces.Count < 2) continue;
            var pins = new VisualElement(); pins.style.flexDirection = FlexDirection.Row; pins.style.flexWrap = Wrap.Wrap; pins.style.marginLeft = 8; c.Add(pins);
            pins.Add(Text("Surface", true));
            for (int s = 0; s <= look.Surfaces.Count; s++)
            {
                int surface = s;
                var chip = Chip(s == 0 ? "auto" : s.ToString(), () => Try(() => Doc.PinSurface(gx, gz, layer, surface)), d.Layer(gx, gz, layer).Surface == s);
                chip.style.marginLeft = 4; if (s > 0) chip.tooltip = look.Surfaces[s - 1].Image; pins.Add(chip);
            }
        }
    }

    // The material the flat view shows at a navigation cell: the highest SHOWN layer of a shown material covering its centre.
    private int VisibleGroundAt(int x, int z)
    {
        var d = Doc.Data;
        if (!AnythingHidden) return d.GroundAt(x, z);
        int i = VisibleLayerAt(x, z);
        return i < 0 ? VoidIndex : d.Layer(x / d.GroundFactor, z / d.GroundFactor, i).Material;
    }

    // ---- options bar ----
    private void GroundOptions(Action gap)
    {
        PaintModeChoice(); gap();
        if (Current == Tool.Hammer) optionsBar.Add(Text("Click: next shape (held)   Shift: previous   after the last: automatic" + (EditLayer < 0 ? "   (top layer)" : ""), true));
        else if (Current == Tool.Shape && groundContent != null)
        {
            var ids = groundContent.Shapes.Select(x => x.id).ToList();
            var field = new DropdownField(ids, Mathf.Max(0, ids.IndexOf(ShapeId))); field.style.width = 190; Skin(field);
            field.RegisterValueChangedCallback(e => { ShapeId = e.newValue; ShapeVariant = -1; RefreshUi(); });
            optionsBar.Add(field);
            var shape = groundContent.Shape(ShapeId);
            if (shape != null && shape.Variants > 1)
            {
                gap(); optionsBar.Add(Text("Variant", true));
                for (int v = -1; v < shape.Variants && v < 12; v++) { int variant = v; var chip = Chip(v < 0 ? "auto" : v.ToString(), () => { ShapeVariant = variant; RefreshUi(); }, ShapeVariant == v); chip.style.marginLeft = 4; optionsBar.Add(chip); }
            }
        }
        else if (Current == Tool.AutoShape)
        {
            Chip2("Inner corners", () => AutoFill, v => AutoFill = v);
            Chip2("Only the chosen ground", () => AutoOnlyMaterial, v => AutoOnlyMaterial = v);
            if (groundNames.Length > 0) optionsBar.Add(Text(ShortName(groundNames[Mathf.Clamp(GroundIndex, 0, groundNames.Length - 1)]), true));
        }
    }

    // The ground a new map starts with on top of its bedrock.
    private void StartingGroundField(VisualElement c)
    {
        var choices = new List<string> { "(bedrock only)" };
        choices.AddRange(grounds.Where(g => g.Visible && g.Walkable && offered.Contains(g.Id.ToString())).Select(g => g.Id.ToString()));
        int at = Mathf.Max(0, choices.IndexOf(NewGround));
        var field = new DropdownField("Starting ground", choices, at) { tooltip = "Laid as a full layer over the bedrock of a new map (the bedrock cannot be walked on)." };
        Skin(field); field.RegisterValueChangedCallback(e => NewGround = choices.IndexOf(e.newValue) == 0 ? "" : e.newValue); c.Add(field);
    }

    // ---- surface weights of this map ----
    private void SurfaceWeightBody(VisualElement c, Action<string> H)
    {
        if (groundContent == null || groundNames.Length == 0) return;
        string id = groundNames[Mathf.Clamp(GroundIndex, 0, groundNames.Length - 1)];
        var look = groundContent.Ground(id)?.Look;
        H("Surface weights: " + ShortName(id));
        if (look == null || look.Surfaces.Count == 0) { c.Add(Text("This ground has no surface pictures. Choose another ground in the palette.", true)); return; }
        Doc.Meta.SurfaceWeights.TryGetValue(id, out var own);
        foreach (var surface in look.Surfaces)
        {
            string image = surface.Image; double value = 0; bool changed = own != null && own.TryGetValue(image, out value);
            var field = new DoubleField(Path.GetFileNameWithoutExtension(image)) { value = changed ? value : surface.Weight, isDelayed = true, tooltip = image + "\nThe material's weight: " + surface.Weight };
            Skin(field); field.RegisterValueChangedCallback(e => Try(() => Doc.SetSurfaceWeight(id, image, e.newValue))); c.Add(field);
        }
        if (own != null) c.Add(Chip("Back to the material's weights", () => Try(() => Doc.Compound("surface weights", () => { foreach (var s in look.Surfaces) Doc.SetSurfaceWeight(id, s.Image, null); }))));
    }

    // ---- baked preview ----
    private void ToggleBaked()
    {
        BakedGround = !BakedGround;
        if (!BakedGround) FreeGroundPreview();
        else if (!PNGroundView.CanBake) { BakedGround = false; Status = "This graphics device cannot bake the ground."; }
        viewDirty = true; Redraw();
    }

    private void UpdateOverlay(Color32[] pixels, int width, int depth)
    {
        if (!BakedGround) return;
        if (overlay == null || overlay.width != width || overlay.height != depth)
        {
            if (overlay != null) DestroyImmediate(overlay);
            overlay = new Texture2D(width, depth, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        }
        overlay.SetPixels32(pixels); overlay.Apply(false);
    }

    private void DrawBakedGround(Vector2 size)
    {
        if (!BakedGround || Doc == null || Event.current.type != EventType.Repaint) return;
        if (groundPreview == null) groundPreview = new PNGridMapGroundPreview(hub, BaseContentFolder());
        var d = Doc.Data; int chunk = PNGridWorldLimits.ChunkCells;
        // The chunks the canvas shows, nearest the centre first.
        int x0 = Mathf.Max(0, Mathf.FloorToInt(-pan.x / zoom / chunk)), x1 = Mathf.Min(d.ChunksX - 1, Mathf.FloorToInt((size.x - pan.x) / zoom / chunk));
        int z0 = Mathf.Max(0, Mathf.FloorToInt((d.Depth - (size.y - pan.y) / zoom) / chunk)), z1 = Mathf.Min(d.ChunksZ - 1, Mathf.FloorToInt((d.Depth + pan.y / zoom) / chunk));
        var visible = new List<(int cx, int cz)>();
        for (int cz = z0; cz <= z1; cz++) for (int cx = x0; cx <= x1; cx++) visible.Add((cx, cz));
        var centre = new Vector2((size.x * .5f - pan.x) / zoom / chunk - .5f, (d.Depth - (size.y * .5f - pan.y) / zoom) / chunk - .5f);
        // The chunk just painted first, so the picture keeps up with the brush; then nearest the centre.
        var first = lastEdited;
        visible.Sort((a, b) => a == first ? (b == first ? 0 : -1) : b == first ? 1 : (new Vector2(a.cx, a.cz) - centre).sqrMagnitude.CompareTo((new Vector2(b.cx, b.cz) - centre).sqrMagnitude));
        bool more = false;
        try { more = groundPreview.Update(d, Doc.Meta.SurfaceWeights, BakedInk, visible, BakeFilter(), BakeFilterKey()); }
        catch (Exception error) { BakedGround = false; Status = "Baked ground: " + error.Message; Debug.LogException(error); return; }
        foreach (var (cx, cz) in visible)
        {
            var picture = groundPreview.Picture(cx, cz);
            if (picture != null) GUI.DrawTexture(RegionRect(new PNGridRegion(cx * chunk, cz * chunk, cx * chunk + chunk - 1, cz * chunk + chunk - 1)), picture, ScaleMode.StretchToFill, true);
        }
        if (overlay != null) GUI.DrawTexture(new Rect(pan.x, pan.y, d.Width * zoom, d.Depth * zoom), overlay, ScaleMode.StretchToFill, true);
        if (visible.Count > PNGridMapGroundPreview.MaxPictures) GUI.Label(new Rect(60, 44, 500, 18), "Zoom in: only " + PNGridMapGroundPreview.MaxPictures + " chunks are baked at once.", EditorStyles.whiteMiniLabel);
        if (more) rootVisualElement.schedule.Execute(Redraw);   // the rest on the next frames (a repaint asked for from inside its own repaint is dropped)
    }

    private void FreeGroundPreview()
    {
        groundPreview?.Dispose(); groundPreview = null;
        if (overlay != null) { DestroyImmediate(overlay); overlay = null; }
        viewDirty = true;
    }
}
#endif
