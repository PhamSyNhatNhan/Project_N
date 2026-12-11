using System;
using System.Collections.Generic;
using System.Linq;

// EN: Copy and paste of an area of ground (Docs/GroundSurfacePlan.md 10.8), pure. A clip holds only the ground: the layer stacks of a rectangle of ground cells (materials and shapes by id, so
//     a clip can go to another map), never heights, walls or placed things (user decision). Turning and mirroring a clip finds, for every shaped layer, the registered one-cell shape and
//     variant whose outline is the turned one (sampled geometry over the whole frame, not ids, so a mod's shapes turn too; multi-cell shapes included); a layer whose turned shape has
//     no match, and a multi-cell frame cut by the copied area, become a full square of the same ground. Pasting is ONE undo step: `replace` (default) puts the clip's stack in place of the
//     cell's, `on top` adds only the top layer of each clip cell (what shows) over the cell's; an empty clip cell leaves the map cell alone. Cells left alone come back with a reason as for a brush.
// VI: Sao chép/dán một vùng nền: clip chỉ chứa nền (chồng lớp, vật liệu và hình theo id), không độ cao/tường/vật đặt (quyết định người dùng). Xoay/lật tìm hình một ô đã đăng ký có viền
//     trùng (lấy mẫu hình học, không dựa vào tên); không có thì thành ô vuông đầy. Dán là MỘT bước hoàn tác: thay chồng lớp, hoặc chồng lên trên; ô trống trong clip giữ nguyên ô bản đồ.
public struct PNGroundClipLayer
{
    public string Material, Shape;   // Shape null = full square
    public byte Variant, Surface, Cluster;
    public bool Pinned;
    // PL6: the hammer chose the shape (auto-shaping leaves it); kept through copy, turn and paste.
    public bool Held;
}

public sealed class PNGroundClip
{
    public int Width { get; }
    public int Depth { get; }
    // By ground cell, row by row ([z * Width + x]); an empty array = nothing there.
    public PNGroundClipLayer[][] Cells { get; }
    public PNGroundClip(int width, int depth, PNGroundClipLayer[][] cells)
    {
        if (width < 1 || depth < 1 || cells == null || cells.Length != width * depth) throw new ArgumentException("A clip of " + width + " x " + depth + " cells needs that many stacks.");
        Width = width; Depth = depth; Cells = cells;
    }
    public PNGroundClipLayer[] At(int x, int z) => Cells[z * Width + x];
    public int LayerCount => Cells.Sum(c => c.Length);
}

public sealed partial class PNGridMapDoc
{
    private const int ClipSamples = 16;   // samples at (2i + 1) * Lattice / 32: the same points after a turn or a mirror
    private List<(string size, string bits, string shape, int variant)> turnIndex;

    // The ground of the ground cells `region` (navigation cells) touches.
    public PNGroundClip CopyGround(PNGridRegion region)
    {
        var area = GroundCells(region);
        int w = area.X1 - area.X0 + 1, d = area.Z1 - area.Z0 + 1;
        var cells = new PNGroundClipLayer[w * d][];
        for (int z = 0; z < d; z++) for (int x = 0; x < w; x++)
        {
            int gx = area.X0 + x, gz = area.Z0 + z; var stack = Data.Stack(gx, gz);
            var layers = new PNGroundClipLayer[stack.Length];
            for (int i = 0; i < stack.Length; i++)
            {
                var l = stack[i]; var shape = Data.Shapes[l.Shape];
                bool keep = true;
                // A multi-cell frame is kept only when the whole frame is inside the area.
                if (l.InCluster) { int ax = gx - l.ClusterDx, az = gz - l.ClusterDz; keep = ax >= area.X0 && az >= area.Z0 && ax + Data.Shapes[Data.Layer(ax, az, i).Shape].SizeX - 1 <= area.X1 && az + Data.Shapes[Data.Layer(ax, az, i).Shape].SizeZ - 1 <= area.Z1; }
                else if (shape.IsMultiCell) keep = gx + shape.SizeX - 1 <= area.X1 && gz + shape.SizeZ - 1 <= area.Z1;
                layers[i] = keep
                    ? new PNGroundClipLayer { Material = Data.Palette[l.Material], Shape = l.Shape == 0 ? null : shape.Id, Variant = l.Variant, Pinned = l.Pinned, Surface = l.Surface, Cluster = l.Cluster, Held = l.Held }
                    : new PNGroundClipLayer { Material = Data.Palette[l.Material], Surface = l.Surface, Held = l.Held };
            }
            cells[z * w + x] = layers;
        }
        return new PNGroundClip(w, d, cells);
    }

    // The clip turned `turns` quarter turns counter-clockwise (seen from above, x right, z up), mirrored left-right first when `mirror`. A multi-cell shape moves its anchor to the lower-left
    // cell of its turned frame.
    public PNGroundClip TurnClip(PNGroundClip clip, int turns, bool mirror)
    {
        turns = ((turns % 4) + 4) % 4;
        if (turns == 0 && !mirror) return clip;
        int w = clip.Width, d = clip.Depth, nw = turns % 2 == 0 ? w : d, nd = turns % 2 == 0 ? d : w;
        (int x, int z) Map(int x, int z)
        {
            int cx = mirror ? w - 1 - x : x, cz = z, cd = d, cw = w;
            for (int t = 0; t < turns; t++) { int nx = cd - 1 - cz, nz = cx; cx = nx; cz = nz; (cw, cd) = (cd, cw); }
            return (cx, cz);
        }
        var cells = new PNGroundClipLayer[nw * nd][];
        var anchors = new List<(int x, int z, int layer, PNGroundClipLayer put)>();
        for (int z = 0; z < d; z++) for (int x = 0; x < w; x++)
        {
            var (cx, cz) = Map(x, z); var stack = clip.At(x, z);
            cells[cz * nw + cx] = stack.Select(l => TurnLayer(l, turns, mirror)).ToArray();
            for (int i = 0; i < stack.Length; i++)
            {
                var l = stack[i]; if (l.Cluster != 0 || l.Shape == null) continue;
                var shape = Required.Shape(l.Shape); if (shape == null || !shape.IsMultiCell) continue;
                if (x + shape.SizeX > w || z + shape.SizeZ > d) continue;
                if (!FindTurned(ShapeKey(shape, Math.Min(l.Variant, shape.Variants - 1), turns, mirror), out var found)) continue;
                var (ax, az) = Map(x, z); var (bx, bz) = Map(x + shape.SizeX - 1, z + shape.SizeZ - 1);
                anchors.Add((Math.Min(ax, bx), Math.Min(az, bz), i, new PNGroundClipLayer { Material = l.Material, Shape = found.shape, Variant = (byte)found.variant, Pinned = l.Pinned, Surface = l.Surface, Held = l.Held }));
            }
        }
        foreach (var a in anchors) { var stack = cells[a.z * nw + a.x]; if (a.layer < stack.Length && stack[a.layer].Material == a.put.Material) stack[a.layer] = a.put; }
        return new PNGroundClip(nw, nd, cells);
    }

    // A one-cell layer turned (a multi-cell shape is turned by TurnClip on its anchor; its frame cells are plain squares in the clip).
    private PNGroundClipLayer TurnLayer(PNGroundClipLayer layer, int turns, bool mirror)
    {
        var square = new PNGroundClipLayer { Material = layer.Material, Surface = layer.Surface, Held = layer.Held };
        if (layer.Cluster != 0) return square;
        if (layer.Shape == null) return layer;
        var shape = Required.Shape(layer.Shape);
        if (shape == null || shape.IsMultiCell) return square;
        if (!FindTurned(ShapeKey(shape, Math.Min(layer.Variant, shape.Variants - 1), turns, mirror), out var found)) return square;
        return new PNGroundClipLayer { Material = layer.Material, Shape = found.shape, Variant = (byte)found.variant, Pinned = layer.Pinned, Surface = layer.Surface, Held = layer.Held };
    }

    // The outline of a shape over its whole frame as a grid of samples, turned and mirrored like the clip; the key starts with the turned frame size.
    private static (string size, string bits) ShapeKey(PNGroundShape shape, int variant, int turns, bool mirror)
    {
        int n = ClipSamples, gw = n * shape.SizeX, gd = n * shape.SizeZ, ow = turns % 2 == 0 ? gw : gd, od = turns % 2 == 0 ? gd : gw;
        var bits = new char[gw * gd];
        for (int j = 0; j < gd; j++) for (int i = 0; i < gw; i++)
        {
            int px = (2 * i + 1) * PNGroundLimits.Lattice / (2 * n), pz = (2 * j + 1) * PNGroundLimits.Lattice / (2 * n);
            int x = mirror ? gw - 1 - i : i, z = j, cw = gw, cd = gd;
            for (int t = 0; t < turns; t++) { int nx = cd - 1 - z, nz = x; x = nx; z = nz; (cw, cd) = (cd, cw); }
            bits[z * ow + x] = shape.Contains(variant, px, pz) ? '1' : '0';
        }
        return ((ow / n) + "x" + (od / n), new string(bits));
    }

    private List<(string size, string bits, string shape, int variant)> TurnIndex()
    {
        if (turnIndex != null) return turnIndex;
        turnIndex = new List<(string, string, string, int)>();
        foreach (var (id, shape) in Required.Shapes)
        {
            if (shape == null || id == PNGroundShape.SquareId) continue;
            for (int v = 0; v < shape.Variants; v++) { var key = ShapeKey(shape, v, 0, false); turnIndex.Add((key.size, key.bits, id, v)); }
        }
        return turnIndex;
    }

    // The registered shape whose outline is closest to the turned one (a sample lying exactly on an edge may differ), if it is close enough: at most 3% of the samples.
    private bool FindTurned((string size, string bits) key, out (string shape, int variant) found)
    {
        found = default; int best = int.MaxValue, limit = Math.Max(2, key.bits.Length * 3 / 100);
        foreach (var e in TurnIndex())
        {
            if (e.size != key.size) continue;
            int diff = 0; for (int i = 0; i < key.bits.Length && diff < best; i++) if (e.bits[i] != key.bits[i]) diff++;
            if (diff < best) { best = diff; found = (e.shape, e.variant); }
        }
        return best <= limit;
    }

    // Pastes the clip with its lower-left cell on ground cell (gx, gz); the part outside the map is dropped.
    public PNMapGroundResult PasteGround(PNGroundClip clip, int gx, int gz, bool onTop, bool[] locked = null, List<(int gx, int gz, PNGroundPaintSkip why)> skipped = null)
    {
        if (clip == null) throw new ArgumentNullException(nameof(clip));
        var result = new PNMapGroundResult(); var edits = new List<PNGridEdit>();
        void Skip(int x, int z, PNGroundPaintSkip why) { result.Skipped++; skipped?.Add((x, z, why)); }
        var palette = Data.Palette.ToList();
        // A multi-cell shape is not written in a stack: its frame cells get a square of the ground and the anchor gets the shape afterwards (as the brush does), when its whole frame was written.
        var anchors = new List<(int gx, int gz, int layer, int shape, int variant, bool pinned, bool held)>(); var written = new Dictionary<(int, int), List<PNGroundLayer>>();
        for (int z = 0; z < clip.Depth; z++) for (int x = 0; x < clip.Width; x++)
        {
            int tx = gx + x, tz = gz + z;
            if (tx < 0 || tz < 0 || tx >= Data.GroundColumns || tz >= Data.GroundRows) continue;
            var put = clip.At(x, z); if (put.Length == 0) continue;
            if (onTop) put = new[] { put[put.Length - 1] };   // on top: only what shows (the top layer of the clip cell)
            var stack = onTop ? Data.Stack(tx, tz).ToList() : new List<PNGroundLayer>();
            int start = stack.Count; bool ok = true; var why = PNGroundPaintSkip.None;
            if (start + put.Length > PNGroundLimits.MaxLayers) { Skip(tx, tz, PNGroundPaintSkip.Full); continue; }
            foreach (var l in put)
            {
                int material = palette.IndexOf(l.Material); int shape = l.Shape == null ? 0 : Data.ShapeIndexOf(l.Shape);
                if (material < 0 || material == Data.VoidIndex || shape < 0) { ok = false; why = PNGroundPaintSkip.Refused; break; }
                if (shape != 0 && !(Required.Ground(l.Material)?.AllowsShape(l.Shape) ?? false)) { ok = false; why = PNGroundPaintSkip.Refused; break; }
                if (l.Cluster != 0) { stack.Add(new PNGroundLayer((ushort)material, 0, 0, false, l.Surface)); continue; }
                if (shape != 0 && Data.Shapes[shape].IsMultiCell) { anchors.Add((tx, tz, stack.Count, shape, l.Variant, l.Pinned, l.Held)); stack.Add(new PNGroundLayer((ushort)material, 0, 0, false, l.Surface)); continue; }
                stack.Add(new PNGroundLayer((ushort)material, (byte)shape, l.Variant, l.Pinned, l.Surface, 0, l.Held));
            }
            if (!ok) { Skip(tx, tz, why); continue; }
            int first = onTop ? start : 0, last = Math.Max(stack.Count, onTop ? 0 : Data.LayerCount(tx, tz)) - 1;   // replace touches every old layer too
            if (locked != null && Enumerable.Range(first, Math.Max(0, last - first + 1)).Any(i => i < locked.Length && locked[i])) { Skip(tx, tz, PNGroundPaintSkip.Locked); continue; }
            if (stack[0].Shape != 0) { Skip(tx, tz, PNGroundPaintSkip.Bottom); continue; }
            if (!StackAllowed(stack)) { Skip(tx, tz, PNGroundPaintSkip.Refused); continue; }
            written[(tx, tz)] = stack;
            if (Data.Stack(tx, tz).SequenceEqual(stack)) continue;
            edits.Add(PNGridEdit.GroundStack(tx * Factor, tz * Factor, stack)); result.Changed++;
        }
        // An anchor keeps its shape only when every cell of its frame was written with the same ground at that layer.
        var shapes = new List<PNGridEdit>();
        foreach (var a in anchors)
        {
            var frame = Data.Shapes[a.shape]; bool whole = written.ContainsKey((a.gx, a.gz));
            for (int dz = 0; whole && dz < frame.SizeZ; dz++) for (int dx = 0; whole && dx < frame.SizeX; dx++)
                whole = written.TryGetValue((a.gx + dx, a.gz + dz), out var st) && st.Count > a.layer && st[a.layer].Material == written[(a.gx, a.gz)][a.layer].Material;
            if (!whole) { skipped?.Add((a.gx, a.gz, PNGroundPaintSkip.Frame)); continue; }
            shapes.Add(PNGridEdit.Shape(a.gx * Factor, a.gz * Factor, a.layer, a.shape, Math.Min(a.variant, frame.Variants - 1), a.pinned, -1, a.held ? 1 : 0));
        }
        if (edits.Count > 0 || shapes.Count > 0)
            Compound(onTop ? "paste ground on top" : "paste ground", () => { GroundEdits("paste ground", edits); GroundEdits("paste shapes", shapes); });
        return result;
    }

    // A whole-area stamp (ground, heights, walls, things) turned like a clip: `turns` quarter turns counter-clockwise, mirrored left-right first. A thing's footprint moves with the cells; its
    // direction is a Unity yaw (clockwise seen from above), so a counter-clockwise turn takes one away and a mirror negates it. Things have no turned picture yet: only the footprint shows it.
    public PNGridStamp TurnStamp(PNGridStamp stamp, int turns, bool mirror)
    {
        if (stamp == null) throw new ArgumentNullException(nameof(stamp));
        turns = ((turns % 4) + 4) % 4;
        if (turns == 0 && !mirror) return stamp;
        int w = stamp.Width, d = stamp.Depth, f = stamp.GroundFactor, nw = turns % 2 == 0 ? w : d, nd = turns % 2 == 0 ? d : w;
        (int x, int z) Map(int x, int z)
        {
            int cx = mirror ? w - 1 - x : x, cz = z, cd = d, cw = w;
            for (int t = 0; t < turns; t++) { int nx = cd - 1 - cz, nz = cx; cx = nx; cz = nz; (cw, cd) = (cd, cw); }
            return (cx, cz);
        }
        int gw = w / f, gd = d / f;
        var ground = new PNGroundClipLayer[gw * gd][];
        for (int gz = 0; gz < gd; gz++) for (int gx = 0; gx < gw; gx++)
            ground[gz * gw + gx] = stamp.StackAt(gx, gz).Select(l => new PNGroundClipLayer { Material = stamp.Palette[l.Material], Shape = l.Shape == 0 ? null : stamp.Shapes[l.Shape], Variant = l.Variant, Pinned = l.Pinned, Surface = l.Surface, Cluster = l.Cluster, Held = l.Held }).ToArray();
        var turned = TurnClip(new PNGroundClip(gw, gd, ground), turns, mirror);
        var palette = stamp.Palette.ToList(); var shapes = new List<string> { PNGroundShape.SquareId };
        int ShapeIndex(string id) { if (id == null) return 0; int i = shapes.IndexOf(id); if (i < 0) { i = shapes.Count; shapes.Add(id); } return i; }
        var stacks = turned.Cells.Select(cell => cell.Select(l => new PNGroundLayer((ushort)palette.IndexOf(l.Material), (byte)ShapeIndex(l.Shape), l.Variant, l.Pinned, l.Surface, 0, l.Held)).ToArray()).ToArray();
        var height = new short[nw * nd]; var solid = new byte[nw * nd];
        for (int z = 0; z < d; z++) for (int x = 0; x < w; x++)
        {
            var (cx, cz) = Map(x, z);
            height[cz * nw + cx] = stamp.HeightAt(x, z); solid[cz * nw + cx] = stamp.SolidAt(x, z) ? (byte)1 : (byte)0;
        }
        var things = new List<PNStampThing>();
        foreach (var t in stamp.Things)
        {
            var definition = resolve(t.Definition) ?? throw new InvalidOperationException("The stamp places " + t.Definition + ", which this game does not register.");
            int turnedDirection = ((mirror ? 4 - t.Direction : t.Direction) - turns + 8) % 4;
            if (t.Fine != null)
            {
                // PL2: a small thing's centre turns as a point over the stamp's area in ticks (whole ground cells, so exact).
                long sw = (long)w * PNPlacementFine.Lattice / f, sd = (long)d * PNPlacementFine.Lattice / f, fx = mirror ? sw - t.Fine.Value.X : t.Fine.Value.X, fz = t.Fine.Value.Z;
                for (int k = 0; k < turns; k++) { long nx = sd - fz, nz = fx; fx = nx; fz = nz; (sw, sd) = (sd, sw); }
                things.Add(new PNStampThing { Definition = t.Definition, X = (int)(fx * f / PNPlacementFine.Lattice), Z = (int)(fz * f / PNPlacementFine.Lattice), Direction = turnedDirection, Fine = ((int)fx, (int)fz), Style = t.Style, Lift = t.Lift });
                continue;
            }
            bool side = (t.Direction & 1) == 1;
            int tw = side ? definition.Settings.Depth : definition.Settings.Width, td = side ? definition.Settings.Width : definition.Settings.Depth;
            var (ax, az) = Map(t.X, t.Z); var (bx, bz) = Map(t.X + tw - 1, t.Z + td - 1);
            int direction = ((mirror ? 4 - t.Direction : t.Direction) - turns + 8) % 4;
            things.Add(new PNStampThing { Definition = t.Definition, X = Math.Min(ax, bx), Z = Math.Min(az, bz), Direction = direction, Style = t.Style });
        }
        return new PNGridStamp(nw, nd, f, palette, shapes, stacks, height, solid, things);
    }
}
