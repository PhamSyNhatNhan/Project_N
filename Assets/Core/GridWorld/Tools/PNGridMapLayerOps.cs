using System;
using System.Collections.Generic;
using System.Linq;

// EN: Whole-map layer operations of the map tool (Docs/GroundSurfacePlan.md 10.8), pure: move a layer index up or down (swap it with the one above/below in every cell that has both) and
//     replace a ground by another (whole map, one layer, or a region). Each is ONE undo step and goes through the same gateway as painting; a cell that cannot change is left alone with a
//     reason, like a brush (`PNGroundPaintSkip`): `Bottom` (a shaped layer would become layer 0), `Locked`, `Refused` (stack or shape rules), `Frame`
//     (a multi-cell shape is involved: moving a layer of one would split its frame).
// VI: Thao tác lớp trên toàn bản đồ: dời một lớp lên/xuống (đổi chỗ với lớp kề ở mọi ô có cả hai) và thay một vật liệu bằng vật liệu khác (cả bản đồ, một lớp, hoặc một vùng). Mỗi việc là MỘT
//     bước hoàn tác; ô không đổi được thì bỏ qua kèm lý do như bút vẽ.
public sealed partial class PNGridMapDoc
{
    private bool MultiCell(PNGroundLayer layer) => layer.InCluster || Data.Shapes[layer.Shape].IsMultiCell;

    // Swaps layer `layer` with layer `layer + 1` (up = true) or `layer - 1` (up = false) in every ground cell that has both (a cell where it is already the top or lacks it is not touched). `locked` (by layer index) leaves cells alone.
    public PNMapGroundResult MoveLayer(int layer, bool up, bool[] locked = null, List<(int gx, int gz, PNGroundPaintSkip why)> skipped = null)
    {
        int other = up ? layer + 1 : layer - 1;
        if (layer < 0 || layer >= PNGroundLimits.MaxLayers || other < 0 || other >= PNGroundLimits.MaxLayers) throw new ArgumentOutOfRangeException(nameof(layer), "No layer " + other + " to swap with.");
        int low = Math.Min(layer, other), high = Math.Max(layer, other);
        var result = new PNMapGroundResult(); var stacks = new List<(int gx, int gz, List<PNGroundLayer> stack)>();
        void Skip(int gx, int gz, PNGroundPaintSkip why) { result.Skipped++; skipped?.Add((gx, gz, why)); }
        for (int gz = 0; gz < Data.GroundRows; gz++) for (int gx = 0; gx < Data.GroundColumns; gx++)
        {
            int count = Data.LayerCount(gx, gz);
            if (count <= layer) continue;                                 // the cell does not have the layer that moves: nothing to do
            if (count <= high) continue;                                  // moving up where nothing is above: it already is the top
            if (locked != null && (locked[low] || locked[high])) { Skip(gx, gz, PNGroundPaintSkip.Locked); continue; }
            var stack = Data.Stack(gx, gz).ToList();
            if (MultiCell(stack[low]) || MultiCell(stack[high])) { Skip(gx, gz, PNGroundPaintSkip.Frame); continue; }
            if (stack[low] == stack[high]) continue;
            (stack[low], stack[high]) = (stack[high], stack[low]);
            if (low == 0 && stack[0].Shape != 0) { Skip(gx, gz, PNGroundPaintSkip.Bottom); continue; }
            if (!StackAllowed(stack)) { Skip(gx, gz, PNGroundPaintSkip.Refused); continue; }
            stacks.Add((gx, gz, stack)); result.Changed++;
        }
        SubmitStacks("move layer " + layer + (up ? " up" : " down"), stacks);
        return result;
    }

    // Every layer of ground `from` becomes ground `to` (palette indexes; `layer` -1 = any layer; `region` null = the whole map, else the ground cells it touches). The shape stays when `to`
    // allows it (else the cell is left alone, Refused); a surface `to` does not have becomes automatic. A multi-cell shape changes with its whole frame or not at all.
    public PNMapGroundResult ReplaceGround(int from, int to, int layer = -1, PNGridRegion? region = null, bool[] locked = null, List<(int gx, int gz, PNGroundPaintSkip why)> skipped = null)
    {
        if (from < 0 || from >= Data.Palette.Count || to < 0 || to >= Data.Palette.Count) throw new ArgumentOutOfRangeException(nameof(to), "No such ground in the palette.");
        if (from == Data.VoidIndex || to == Data.VoidIndex) throw new ArgumentException("The void is no layer: erase the layers instead.");
        var result = new PNMapGroundResult(); if (from == to) return result;
        var target = Required.Ground(Data.Palette[to]) ?? throw new ArgumentException(Data.Palette[to] + " is not a registered ground.");
        int surfaces = target.Look?.Surfaces.Count ?? 0;
        var area = region.HasValue ? GroundCells(region.Value) : new PNGridRegion(0, 0, Data.GroundColumns - 1, Data.GroundRows - 1);
        // A layer of a multi-cell frame follows its anchor (the cell that holds the shape): allowed there, every frame cell changes, and only when the whole frame is in the area.
        PNGroundPaintSkip ShapeRefused(int gx, int gz, int i)
        {
            var l = Data.Layer(gx, gz, i); int ax = gx, az = gz;
            if (l.InCluster) { ax = gx - l.ClusterDx; az = gz - l.ClusterDz; if (ax < 0 || az < 0 || Data.LayerCount(ax, az) <= i) return PNGroundPaintSkip.Refused; l = Data.Layer(ax, az, i); }
            var shape = Data.Shapes[l.Shape];
            if (shape.IsMultiCell && (ax < area.X0 || az < area.Z0 || ax + shape.SizeX - 1 > area.X1 || az + shape.SizeZ - 1 > area.Z1)) return PNGroundPaintSkip.Frame;
            return l.Shape == 0 || shape.Id == PNGroundShape.SquareId || target.AllowsShape(shape.Id) ? PNGroundPaintSkip.None : PNGroundPaintSkip.Refused;
        }
        var stacks = new List<(int gx, int gz, List<PNGroundLayer> stack)>();
        void Skip(int gx, int gz, PNGroundPaintSkip why) { result.Skipped++; skipped?.Add((gx, gz, why)); }
        for (int gz = area.Z0; gz <= area.Z1; gz++) for (int gx = area.X0; gx <= area.X1; gx++)
        {
            int count = Data.LayerCount(gx, gz); var stack = Data.Stack(gx, gz).ToList(); bool any = false; var why = PNGroundPaintSkip.None;
            for (int i = 0; i < count; i++)
            {
                if (stack[i].Material != from || (layer >= 0 && i != layer)) continue;
                if (locked != null && locked[i]) { why = PNGroundPaintSkip.Locked; continue; }
                var refused = ShapeRefused(gx, gz, i); if (refused != PNGroundPaintSkip.None) { why = refused; continue; }
                var l = stack[i];
                stack[i] = new PNGroundLayer((ushort)to, l.Shape, l.Variant, l.Pinned, l.Surface <= surfaces ? l.Surface : (byte)0, l.Cluster, l.Held);
                any = true;
            }
            if (any && !StackAllowed(stack)) { Skip(gx, gz, PNGroundPaintSkip.Refused); continue; }
            if (!any) { if (why != PNGroundPaintSkip.None) Skip(gx, gz, why); continue; }
            if (why != PNGroundPaintSkip.None) skipped?.Add((gx, gz, why));
            stacks.Add((gx, gz, stack)); result.Changed++;
        }
        SubmitStacks("replace " + Data.Palette[from] + " with " + Data.Palette[to], stacks);
        return result;
    }

    // Writes whole stacks as ONE undo step. A stack edit cannot hold a multi-cell shape (the gateway places those with a GroundShape edit on the anchor), so every layer of a multi-cell
    // frame in these cells is written as a square of its ground and its anchor gets the shape back afterwards, as the paste does. The caller keeps a frame's layer index and ground the same
    // over the whole frame (MoveLayer never moves a frame layer; ReplaceGround changes a frame whole or not at all).
    private void SubmitStacks(string name, List<(int gx, int gz, List<PNGroundLayer> stack)> stacks)
    {
        if (stacks.Count == 0) return;
        var edits = new List<PNGridEdit>(); var anchors = new HashSet<(int gx, int gz, int layer)>();
        foreach (var (gx, gz, stack) in stacks)
        {
            var flat = stack.ToList();
            for (int i = 0; i < flat.Count; i++)
            {
                var l = flat[i];
                if (l.InCluster) anchors.Add((gx - l.ClusterDx, gz - l.ClusterDz, i));
                else if (Data.Shapes[l.Shape].IsMultiCell) anchors.Add((gx, gz, i));
                else continue;
                flat[i] = new PNGroundLayer(l.Material, 0, 0, false, l.Surface);
            }
            edits.Add(PNGridEdit.GroundStack(gx * Factor, gz * Factor, flat));
        }
        var shapes = new List<PNGridEdit>();
        foreach (var (ax, az, i) in anchors.OrderBy(a => a.gz).ThenBy(a => a.gx).ThenBy(a => a.layer))
        {
            var a = Data.Layer(ax, az, i);   // read before the edits: the anchor's own shape, variant and pin
            shapes.Add(PNGridEdit.Shape(ax * Factor, az * Factor, i, a.Shape, a.Variant, a.Pinned));
        }
        Compound(name, () => { GroundEdits(name, edits); GroundEdits(name + " (shapes)", shapes); });
    }
}
