using System;
using System.Collections.Generic;
using System.Linq;

// EN: The map tool's ground brush (Docs/GroundSurfacePlan.md 10.8): what one stroke puts down (material, shape, variant, surface) and on which layer of each ground cell (on top of the stack, in
//     place of its top layer, on one numbered layer, or the whole cell as before GS7), with locked layers left alone; the cells of a stroke (square or round tip, lines, rectangles); the eyedropper;
//     and what each layer index of the map holds. Pure: no Unity, checked by the smoke suite (PNGroundMapToolTests). Every change is one undo step through PNGridMapDoc.
// VI: Bút nền của công cụ map: một nét đặt gì (vật liệu, hình, biến thể, bề mặt) và lên lớp nào của mỗi ô nền (trên cùng, thay lớp trên cùng, một lớp số, hoặc cả ô như trước GS7), bỏ qua lớp khoá;
//     ô của nét (đầu vuông/tròn, đường, hình chữ nhật); ống hút; thống kê vật liệu của từng lớp. Thuần, kiểm bằng smoke; mỗi thay đổi là một bước hoàn tác.
public enum PNGroundPaintMode { Top, ReplaceTop, Layer, Cell }

public sealed class PNGroundBrush
{
    public PNGroundPaintMode Mode = PNGroundPaintMode.Top;
    public int Layer = 1;                       // the layer of Mode.Layer
    public int Material;                        // palette index
    public string Shape;                        // null = a full square (the shaping rules may round it later)
    public int Variant = -1;                    // -1 = from the world seed
    public int Surface;                         // 0 = automatic, 1.. = the material's n-th surface picture
    public readonly bool[] Locked = new bool[PNGroundLimits.MaxLayers];

    public PNGroundBrush Clone()
    {
        var copy = new PNGroundBrush { Mode = Mode, Layer = Layer, Material = Material, Shape = Shape, Variant = Variant, Surface = Surface };
        Array.Copy(Locked, copy.Locked, Locked.Length);
        return copy;
    }
}

// Why a brush leaves a ground cell alone (shown under the cursor before the click).
public enum PNGroundPaintSkip { None, Full, Gap, Locked, Bottom, Refused, Frame }

public static class PNGroundStroke
{
    // The ground cells of a brush tip of `size` cells centred on (gx, gz) (an even size leans to the lower left, like the map brush); round keeps the cells whose centre is inside the circle.
    public static IEnumerable<(int gx, int gz)> Tip(int gx, int gz, int size, bool round)
    {
        size = Math.Max(1, size); int half = size / 2; double r = size / 2.0, cx = gx - half + r, cz = gz - half + r;
        for (int z = gz - half; z < gz - half + size; z++) for (int x = gx - half; x < gx - half + size; x++)
        {
            if (round && size > 2) { double dx = x + .5 - cx, dz = z + .5 - cz; if (dx * dx + dz * dz > r * r) continue; }
            yield return (x, z);
        }
    }

    // A straight stroke from a to b: the tip at every step of the line (each cell once).
    public static IEnumerable<(int gx, int gz)> Line(int ax, int az, int bx, int bz, int size, bool round)
    {
        var seen = new HashSet<(int, int)>();
        int steps = Math.Max(Math.Abs(bx - ax), Math.Abs(bz - az));
        for (int i = 0; i <= steps; i++)
        {
            int x = steps == 0 ? ax : ax + (int)Math.Round((bx - ax) * (double)i / steps, MidpointRounding.AwayFromZero);
            int z = steps == 0 ? az : az + (int)Math.Round((bz - az) * (double)i / steps, MidpointRounding.AwayFromZero);
            foreach (var c in Tip(x, z, size, round)) if (seen.Add(c)) yield return c;
        }
    }

    // A filled rectangle between two corners, or only its outline (`size` cells thick).
    public static IEnumerable<(int gx, int gz)> Rect(int ax, int az, int bx, int bz, bool outline = false, int size = 1)
    {
        int x0 = Math.Min(ax, bx), x1 = Math.Max(ax, bx), z0 = Math.Min(az, bz), z1 = Math.Max(az, bz), t = Math.Max(1, size);
        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
            if (!outline || x < x0 + t || x > x1 - t || z < z0 + t || z > z1 - t) yield return (x, z);
    }
}

public sealed partial class PNGridMapDoc
{
    // The layer a brush puts its material on in ground cell (gx, gz), or -1 with the reason. Mode.Cell answers 0 (the stack becomes that one layer).
    public int BrushLayer(int gx, int gz, PNGroundBrush brush, out PNGroundPaintSkip why)
    {
        why = PNGroundPaintSkip.None; int count = Data.LayerCount(gx, gz), layer;
        switch (brush.Mode)
        {
            case PNGroundPaintMode.Cell: layer = 0; if (Enumerable.Range(0, count).Any(i => brush.Locked[i])) { why = PNGroundPaintSkip.Locked; return -1; } return 0;
            case PNGroundPaintMode.ReplaceTop: layer = Math.Max(0, count - 1); break;
            case PNGroundPaintMode.Layer: layer = brush.Layer; break;
            default: layer = count > 0 && Data.Layer(gx, gz, count - 1).Material == brush.Material ? count - 1 : count; break;   // the same material on top is changed, not piled up
        }
        if (layer < 0 || layer >= PNGroundLimits.MaxLayers) { why = PNGroundPaintSkip.Full; return -1; }
        if (layer > count) { why = PNGroundPaintSkip.Gap; return -1; }
        if (brush.Locked[layer]) { why = PNGroundPaintSkip.Locked; return -1; }
        return layer;
    }

    // What the brush would leave alone among `cells` (for the ghost under the cursor); the cells outside the world are dropped.
    public List<(int gx, int gz, PNGroundPaintSkip why)> BrushSkips(IEnumerable<(int gx, int gz)> cells, PNGroundBrush brush)
    {
        var list = new List<(int, int, PNGroundPaintSkip)>();
        var shape = ShapeOf(brush);
        foreach (var (gx, gz) in Inside(cells))
        {
            var why = Plan(gx, gz, brush, shape, out _, out _);
            if (why != PNGroundPaintSkip.None) list.Add((gx, gz, why));
        }
        return list;
    }

    private IEnumerable<(int gx, int gz)> Inside(IEnumerable<(int gx, int gz)> cells)
    {
        var seen = new HashSet<(int, int)>();
        foreach (var c in cells) if (c.gx >= 0 && c.gz >= 0 && c.gx < Data.GroundColumns && c.gz < Data.GroundRows && seen.Add(c)) yield return c;
    }

    private PNGroundShape ShapeOf(PNGroundBrush brush)
    {
        if (string.IsNullOrEmpty(brush.Shape) || brush.Shape == PNGroundShape.SquareId) return null;
        return Required.Shape(brush.Shape) ?? throw new ArgumentException("No such ground shape: " + brush.Shape);
    }

    // The new stack of one cell for a one-cell brush (a multi-cell shape is planned per frame in PaintGround), or the reason it stays.
    private PNGroundPaintSkip Plan(int gx, int gz, PNGroundBrush brush, PNGroundShape shape, out int layer, out List<PNGroundLayer> stack)
    {
        stack = null;
        layer = BrushLayer(gx, gz, brush, out var why);
        if (layer < 0) return why;
        if (brush.Mode == PNGroundPaintMode.Cell && brush.Material == Data.VoidIndex) { stack = new List<PNGroundLayer>(); return PNGroundPaintSkip.None; }   // nothing: an empty cell
        if (shape != null && layer == 0) return PNGroundPaintSkip.Bottom;
        var put = PNGroundLayer.Square((ushort)brush.Material).WithSurface((byte)brush.Surface);
        if (shape != null && !shape.IsMultiCell)
        {
            int variant = brush.Variant < 0 || brush.Variant >= shape.Variants ? 0 : brush.Variant;
            put = put.WithShape((byte)Data.ShapeIndexOf(brush.Shape), (byte)variant, brush.Variant >= 0 && brush.Variant < shape.Variants);
        }
        stack = brush.Mode == PNGroundPaintMode.Cell ? new List<PNGroundLayer>() : Data.Stack(gx, gz).ToList();
        if (layer == stack.Count) stack.Add(put); else stack[layer] = put;
        if (!StackAllowed(stack)) return PNGroundPaintSkip.Refused;
        if (shape != null && !(content.Ground(Data.Palette[brush.Material])?.AllowsShape(brush.Shape) ?? false)) return PNGroundPaintSkip.Refused;
        return PNGroundPaintSkip.None;
    }

    // One brush stroke over ground cells as ONE undo step. A one-cell shape (or none) goes on every cell the brush may change; a multi-cell shape is put with each listed cell as its lower-left
    // anchor (normally one click): its whole frame takes the layer the anchor gets and must allow it. `skipped` receives the cells left alone.
    public PNMapGroundResult PaintGround(IEnumerable<(int gx, int gz)> cells, PNGroundBrush brush, List<(int gx, int gz, PNGroundPaintSkip why)> skipped = null)
    {
        if (brush == null) throw new ArgumentNullException(nameof(brush));
        if (brush.Material < 0 || brush.Material >= Data.Palette.Count) throw new ArgumentOutOfRangeException(nameof(brush), "No material " + brush.Material + ".");
        if (brush.Material == Data.VoidIndex && brush.Mode != PNGroundPaintMode.Cell) throw new ArgumentException("The void is no layer: erase the layer instead.");
        var look = content?.Ground(Data.Palette[brush.Material])?.Look;
        if (brush.Surface < 0 || brush.Surface > PNGroundLimits.MaxSurfaces || brush.Surface > (look?.Surfaces.Count ?? 0)) throw new ArgumentOutOfRangeException(nameof(brush), Data.Palette[brush.Material] + " has " + (look?.Surfaces.Count ?? 0) + " surfaces.");
        var shape = ShapeOf(brush);
        var result = new PNMapGroundResult(); var edits = new List<PNGridEdit>(); var anchors = new List<(int gx, int gz, int layer)>();
        void Skip(int gx, int gz, PNGroundPaintSkip why) { result.Skipped++; skipped?.Add((gx, gz, why)); }
        var claimed = new HashSet<(int, int)>();
        foreach (var (gx, gz) in Inside(cells))
        {
            if (shape == null || !shape.IsMultiCell)
            {
                var why = Plan(gx, gz, brush, shape, out int layer, out var stack);
                if (why != PNGroundPaintSkip.None) { Skip(gx, gz, why); continue; }
                if (brush.Mode == PNGroundPaintMode.Cell)
                {
                    if (Data.Stack(gx, gz).SequenceEqual(stack)) continue;
                    edits.Add(PNGridEdit.GroundStack(gx * Factor, gz * Factor, stack)); result.Changed++; continue;
                }
                if (layer < Data.LayerCount(gx, gz) && Data.Layer(gx, gz, layer) == stack[layer]) continue;
                edits.Add(PNGridEdit.SetLayer(gx * Factor, gz * Factor, layer, stack[layer])); result.Changed++;
                continue;
            }
            // A multi-cell shape: every frame cell gets a square of the material at the anchor's layer, then the anchor takes the shape.
            int at = BrushLayer(gx, gz, brush, out var whyAnchor);
            if (at < 0) { Skip(gx, gz, whyAnchor); continue; }
            if (at == 0) { Skip(gx, gz, PNGroundPaintSkip.Bottom); continue; }
            if (!(content.Ground(Data.Palette[brush.Material])?.AllowsShape(brush.Shape) ?? false)) { Skip(gx, gz, PNGroundPaintSkip.Refused); continue; }
            bool fits = gx + shape.SizeX <= Data.GroundColumns && gz + shape.SizeZ <= Data.GroundRows;
            var frame = new List<PNGridEdit>();
            for (int dz = 0; fits && dz < shape.SizeZ; dz++) for (int dx = 0; fits && dx < shape.SizeX; dx++)
            {
                int fx = gx + dx, fz = gz + dz, count = Data.LayerCount(fx, fz);
                if (claimed.Contains((fx, fz)) || brush.Locked[at] || at > count || (brush.Mode == PNGroundPaintMode.Top && at != count)) { fits = false; break; }
                var stack = Data.Stack(fx, fz).ToList(); var put = PNGroundLayer.Square((ushort)brush.Material).WithSurface((byte)brush.Surface);
                if (at == stack.Count) stack.Add(put); else stack[at] = put;
                if (!StackAllowed(stack)) { fits = false; break; }
                frame.Add(PNGridEdit.SetLayer(fx * Factor, fz * Factor, at, put));
            }
            if (!fits) { Skip(gx, gz, PNGroundPaintSkip.Frame); continue; }
            for (int dz = 0; dz < shape.SizeZ; dz++) for (int dx = 0; dx < shape.SizeX; dx++) claimed.Add((gx + dx, gz + dz));
            edits.AddRange(frame); anchors.Add((gx, gz, at)); result.Changed++;
        }
        if (edits.Count == 0) return result;
        Compound("paint ground", () =>
        {
            GroundEdits("paint ground", edits);
            if (anchors.Count > 0)
            {
                int index = Data.ShapeIndexOf(brush.Shape), variant = brush.Variant < 0 || brush.Variant >= shape.Variants ? 0 : brush.Variant;
                GroundEdits("paint shape", anchors.Select(a => PNGridEdit.Shape(a.gx * Factor, a.gz * Factor, a.layer, index, variant, brush.Variant >= 0 && brush.Variant < shape.Variants)).ToList());
            }
        });
        return result;
    }

    // The eyedropper: the brush that puts back what layer `layer` (-1 = the top one) of ground cell (gx, gz) holds (material, shape of its anchor, pinned variant, surface), on that layer.
    // Null for an empty cell or a missing layer.
    public PNGroundBrush PickBrush(int gx, int gz, int layer = -1)
    {
        int count = Data.LayerCount(gx, gz);
        if (layer < 0) layer = count - 1;
        if (layer < 0 || layer >= count) return null;
        var own = Data.Layer(gx, gz, layer); var (ax, az) = AnchorOf(gx, gz, layer); var anchor = Data.Layer(ax, az, layer);
        string shape = Data.Shapes[anchor.Shape].Id;
        return new PNGroundBrush
        {
            Mode = PNGroundPaintMode.Layer, Layer = layer, Material = own.Material,
            Shape = shape == PNGroundShape.SquareId ? null : shape, Variant = anchor.Pinned ? anchor.Variant : -1, Surface = own.Surface,
        };
    }

    // What every layer index of the map holds: per index, the materials (by id) and how many ground cells have each. Indices nothing reaches are left out at the end.
    public List<SortedDictionary<string, int>> LayerUse()
    {
        var list = new List<SortedDictionary<string, int>>();
        for (int i = 0; i < PNGroundLimits.MaxLayers; i++) list.Add(new SortedDictionary<string, int>(StringComparer.Ordinal));
        for (int gz = 0; gz < Data.GroundRows; gz++) for (int gx = 0; gx < Data.GroundColumns; gx++)
        {
            int count = Data.LayerCount(gx, gz);
            for (int i = 0; i < count; i++) { string id = Data.Palette[Data.Layer(gx, gz, i).Material]; list[i][id] = list[i].TryGetValue(id, out int n) ? n + 1 : 1; }
        }
        while (list.Count > 0 && list[list.Count - 1].Count == 0) list.RemoveAt(list.Count - 1);
        return list;
    }
}
