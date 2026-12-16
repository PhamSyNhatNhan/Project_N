using System;
using System.Collections.Generic;
using System.Linq;

// EN: The gateway for changing the cells of a grid world (Docs/SandboxPlan.md, step G3). Every change after the world was built goes through here: a batch of cell edits is validated (inside the world, a known ground
//     type, a bounded size and extent), queued, and applied on the authority a limited number of cells per tick. The cells that changed are grouped into SMALL regions (clusters of nearby cells, never one bounding box
//     around everything: a box around two far edits measured 411 ms against 15 ms for the clusters) so the clearance field, the graph and the meshes only look at what changed. Pure C#, no Unity: the smoke suite checks it.
//     Only the authority applies edits; a client sends a command (project_n:grid_place / grid_break) and later receives the result as cells or chunks (step G8).
// VI: Cổng thay đổi ô của world lưới (G3). Mọi thay đổi sau khi world dựng đều qua đây: lô sửa ô được kiểm, xếp hàng, áp ở authority với ngân sách ô mỗi tick; ô đổi được gom thành các vùng NHỎ (cụm ô gần nhau,
//     không một hộp bao chung) để trường khoảng thoáng, đồ thị và mesh chỉ nhìn phần đổi.
public static class PNGridEditLimits
{
    // Cells in one batch, extent of one batch (cells along either side), cells applied per tick, cells waiting in the queue, the side of a clustering tile, and the largest raw height.
    public const int MaxBatchCells = 4096, MaxBatchExtent = 129, MaxCellsPerTick = 1024, MaxCellsPerTickTimed = 4096, MaxQueuedCells = 65536, ClusterTile = 8, MaxHeightRaw = 4000;
}

public enum PNGridEditKind : byte { Solid = 0, Ground = 1, Height = 2, GroundStack = 3, GroundLayer = 4, GroundShape = 5, GroundDig = 6 }

// One change of one cell. Solid: Value 0 or 1. Height: Value is the raw height (steps of 0.25 m). The ground kinds change the whole 2 m ground cell the navigation cell lies in (Docs/GroundSurfacePlan.md 7):
//   Ground       Value is a palette index: the stack becomes one full square of it (empty for the void). The old single-material edit.
//   GroundStack  Layers is the new stack (0..8 layers, bottom first; single-cell shapes only).
//   GroundLayer  Index is the layer; Layers is { the layer } to put there (replace, or add on top at Index = count) or null to remove it.
//   GroundShape  Index is the layer; Value is the shape (index into the world's shape palette), Variant/Pinned pick the variant, Surface pins a surface (-1 keeps it), Hold sets (1) or clears (0) the layer's held bit (-1 keeps it; PL6). A multi-cell shape makes the cell its anchor.
//   GroundDig    (TW4) Index is the top layer and Layers is { that layer }: it is taken away only while it is still the top one and of the same material; PNGridEditor.Dug says whether it was.
public readonly struct PNGridEdit
{
    public readonly PNGridEditKind Kind;
    public readonly int X, Z, Value;
    public readonly int Index, Variant, Surface;
    public readonly bool Pinned;
    public readonly int Hold;
    private readonly PNGroundLayer[] layers;
    public IReadOnlyList<PNGroundLayer> Layers => layers;
    public PNGridEdit(PNGridEditKind kind, int x, int z, int value) { Kind = kind; X = x; Z = z; Value = value; Index = 0; Variant = 0; Surface = -1; Pinned = false; layers = null; Hold = -1; }
    private PNGridEdit(PNGridEditKind kind, int x, int z, int value, int index, PNGroundLayer[] layers, int variant, bool pinned, int surface, int hold = -1)
    { Kind = kind; X = x; Z = z; Value = value; Index = index; this.layers = layers; Variant = variant; Pinned = pinned; Surface = surface; Hold = hold; }
    public static PNGridEdit GroundStack(int x, int z, IEnumerable<PNGroundLayer> stack) => new PNGridEdit(PNGridEditKind.GroundStack, x, z, 0, 0, (stack ?? throw new ArgumentNullException(nameof(stack))).ToArray(), 0, false, -1);
    public static PNGridEdit SetLayer(int x, int z, int index, PNGroundLayer layer) => new PNGridEdit(PNGridEditKind.GroundLayer, x, z, 0, index, new[] { layer }, 0, false, -1);
    public static PNGridEdit RemoveLayer(int x, int z, int index) => new PNGridEdit(PNGridEditKind.GroundLayer, x, z, 0, index, null, 0, false, -1);
    public static PNGridEdit Shape(int x, int z, int index, int shape, int variant = 0, bool pinned = false, int surface = -1, int hold = -1) => new PNGridEdit(PNGridEditKind.GroundShape, x, z, shape, index, null, variant, pinned, surface, hold);
    public static PNGridEdit Dig(int x, int z, int index, PNGroundLayer layer) => new PNGridEdit(PNGridEditKind.GroundDig, x, z, 0, index, new[] { layer }, 0, false, -1);
    public bool IsGround => Kind == PNGridEditKind.Ground || Kind == PNGridEditKind.GroundStack || Kind == PNGridEditKind.GroundLayer || Kind == PNGridEditKind.GroundShape || Kind == PNGridEditKind.GroundDig;
}

public sealed class PNGridEditBatch
{
    private readonly List<PNGridEdit> edits = new List<PNGridEdit>();
    public int Count => edits.Count;
    public IReadOnlyList<PNGridEdit> Edits => edits;
    public PNGridEditBatch AddSolid(int x, int z, bool value) { edits.Add(new PNGridEdit(PNGridEditKind.Solid, x, z, value ? 1 : 0)); return this; }
    public PNGridEditBatch AddGround(int x, int z, int paletteIndex) { edits.Add(new PNGridEdit(PNGridEditKind.Ground, x, z, paletteIndex)); return this; }
    public PNGridEditBatch AddHeight(int x, int z, int raw) { edits.Add(new PNGridEdit(PNGridEditKind.Height, x, z, raw)); return this; }
    public PNGridEditBatch Add(PNGridEdit edit) { edits.Add(edit); return this; }
    public PNGridEditBatch AddSolidRegion(PNGridRegion region, bool value)
    { for (int z = region.Z0; z <= region.Z1; z++) for (int x = region.X0; x <= region.X1; x++) AddSolid(x, z, value); return this; }

    // A large region as the batches the gateway accepts (tiles of at most 64 x 64 cells, in row-major tile order); a region that does not fit the queue (65 536 cells) is for the caller to cut further.
    public static List<PNGridEditBatch> SolidRegionBatches(PNGridRegion region, bool value)
    {
        var batches = new List<PNGridEditBatch>();
        if (!region.IsValid) return batches;
        const int Tile = 64;
        for (int z = region.Z0; z <= region.Z1; z += Tile) for (int x = region.X0; x <= region.X1; x += Tile)
            batches.Add(new PNGridEditBatch().AddSolidRegion(new PNGridRegion(x, z, Math.Min(x + Tile - 1, region.X1), Math.Min(z + Tile - 1, region.Z1)), value));
        return batches;
    }
}

public readonly struct PNGridEditSubmit
{
    public readonly bool Accepted;
    public readonly int Queued;
    public readonly string Reason;
    public PNGridEditSubmit(bool accepted, int queued, string reason) { Accepted = accepted; Queued = queued; Reason = reason; }
}

// Groups cells into clusters: cells whose 8x8 tiles touch (also diagonally) belong to the same cluster; each cluster gets the bounding box of its OWN cells.
public static class PNGridClusters
{
    public static List<PNGridRegion> Group(IReadOnlyList<(int x, int z)> cells, int tile = PNGridEditLimits.ClusterTile)
    {
        var result = new List<PNGridRegion>();
        if (cells == null || cells.Count == 0) return result;
        var tileIndex = new Dictionary<long, int>(); var parent = new List<int>();
        var tileOf = new int[cells.Count];
        for (int i = 0; i < cells.Count; i++)
        {
            long key = Key(Div(cells[i].x, tile), Div(cells[i].z, tile));
            if (!tileIndex.TryGetValue(key, out int t)) { t = parent.Count; parent.Add(t); tileIndex[key] = t; }
            tileOf[i] = t;
        }
        foreach (var pair in tileIndex)
        {
            int tx = (int)(pair.Key >> 32), tz = (int)(pair.Key & 0xffffffffL);
            for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
            {
                if ((dx | dz) == 0) continue;
                if (tileIndex.TryGetValue(Key(tx + dx, tz + dz), out int other)) Union(parent, pair.Value, other);
            }
        }
        var boxes = new Dictionary<int, int[]>();
        for (int i = 0; i < cells.Count; i++)
        {
            int root = Find(parent, tileOf[i]); var c = cells[i];
            if (!boxes.TryGetValue(root, out var box)) boxes[root] = new[] { c.x, c.z, c.x, c.z };
            else { if (c.x < box[0]) box[0] = c.x; if (c.z < box[1]) box[1] = c.z; if (c.x > box[2]) box[2] = c.x; if (c.z > box[3]) box[3] = c.z; }
        }
        foreach (var box in boxes.Values) result.Add(new PNGridRegion(box[0], box[1], box[2], box[3]));
        return result;
    }
    private static int Div(int value, int by) => value >= 0 ? value / by : -((-value + by - 1) / by);
    private static long Key(int x, int z) => ((long)x << 32) | (uint)z;
    private static int Find(List<int> parent, int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
    private static void Union(List<int> parent, int a, int b) { a = Find(parent, a); b = Find(parent, b); if (a != b) parent[b] = a; }
}

public sealed class PNGridEditor
{
    private readonly PNGridWorldData data;
    private readonly Queue<PNGridEdit> queue = new Queue<PNGridEdit>();
    private readonly List<(int x, int z)> applied = new List<(int, int)>();
    public PNGridWorldData Data => data;
    public int QueuedCells => queue.Count;
    public long AppliedCells { get; private set; }
    // The first release of the grid navigation supports a flat floor only, so height edits are refused until it does.
    public bool AllowHeight { get; set; }
    // The material rules (allowed shapes, allowedBelow, indestructible) checked when a ground edit is applied; null checks only the structure (Docs/GroundSurfacePlan.md 3.1).
    public PNGroundRules GroundRules { get; set; }
    // Ground edits that were valid when submitted but not when their turn came (the cell had changed, a material rule refused it); they change nothing.
    public long RejectedEdits { get; private set; }
    public string LastRejection { get; private set; }

    public PNGridEditor(PNGridWorldData data) { this.data = data ?? throw new ArgumentNullException(nameof(data)); }

    // Validates the whole batch first; a batch with any bad edit is refused as a whole (nothing is queued). Cells that the world edge or a value limit rule out are bad.
    public PNGridEditSubmit Submit(PNGridEditBatch batch)
    {
        var check = Validate(batch, 0);
        if (!check.Accepted || batch.Count == 0) return check;
        foreach (var e in batch.Edits) queue.Enqueue(e);
        WantSettle();
        return check;
    }

    // Several batches as ONE group (G8b): every batch is checked first and none is queued unless all are accepted. Clients are sent the result when the whole group has been applied (or after
    // PNGridChunkLimits.SettleSeconds, whichever comes first), so a structure built from many batches appears as one piece.
    public PNGridEditSubmit SubmitGroup(IReadOnlyList<PNGridEditBatch> batches)
    {
        if (batches == null) throw new ArgumentNullException(nameof(batches));
        int total = 0;
        foreach (var batch in batches)
        {
            var check = Validate(batch, total);
            if (!check.Accepted) return check;
            total += batch.Count;
        }
        foreach (var batch in batches) foreach (var e in batch.Edits) queue.Enqueue(e);
        if (total > 0) WantSettle();
        return new PNGridEditSubmit(true, total, null);
    }

    // Groups held open by a caller that submits its batches over several frames (a mod building a large structure): updates to clients wait until EndGroup (or the settle bound).
    private int groups;
    private bool settling;
    public bool Settling => settling;
    public void BeginGroup() { groups++; WantSettle(); }
    public void EndGroup() { if (groups > 0) groups--; ReleaseSettle(); }
    private void WantSettle() { if (!settling && (queue.Count > 0 || groups > 0)) { settling = true; data.BeginSettle(); } }
    private void ReleaseSettle() { if (settling && queue.Count == 0 && groups == 0) { settling = false; data.EndSettle(); } }

    // `pending` counts cells of earlier batches of the same group that are checked but not queued yet.
    private PNGridEditSubmit Validate(PNGridEditBatch batch, int pending)
    {
        if (batch == null) throw new ArgumentNullException(nameof(batch));
        if (batch.Count == 0) return new PNGridEditSubmit(true, 0, null);
        if (batch.Count > PNGridEditLimits.MaxBatchCells) return Refuse("A batch holds at most " + PNGridEditLimits.MaxBatchCells + " cells.");
        if (queue.Count + pending + batch.Count > PNGridEditLimits.MaxQueuedCells) return Refuse("The edit queue is full.");
        int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
        foreach (var e in batch.Edits)
        {
            if (!data.InBounds(e.X, e.Z)) return Refuse("Cell (" + e.X + "," + e.Z + ") is outside the world.");
            switch (e.Kind)
            {
                case PNGridEditKind.Solid: if (e.Value != 0 && e.Value != 1) return Refuse("A solid edit is 0 or 1."); break;
                case PNGridEditKind.Ground: if (e.Value < 0 || e.Value >= data.Palette.Count) return Refuse("Ground type " + e.Value + " is not in the palette."); break;
                case PNGridEditKind.GroundStack:
                    if (e.Layers == null || e.Layers.Count > PNGroundLimits.MaxLayers) return Refuse("A ground stack holds 0 to " + PNGroundLimits.MaxLayers + " layers.");
                    foreach (var layer in e.Layers) { var why = CheckLayer(layer); if (why != null) return Refuse(why); }
                    break;
                case PNGridEditKind.GroundLayer:
                    if (e.Index < 0 || e.Index >= PNGroundLimits.MaxLayers) return Refuse("A layer index is 0 to " + (PNGroundLimits.MaxLayers - 1) + ".");
                    if (e.Layers != null) { var why = e.Layers.Count != 1 ? "A layer edit puts one layer." : CheckLayer(e.Layers[0]); if (why != null) return Refuse(why); }
                    break;
                case PNGridEditKind.GroundShape:
                    if (e.Index < 0 || e.Index >= PNGroundLimits.MaxLayers) return Refuse("A layer index is 0 to " + (PNGroundLimits.MaxLayers - 1) + ".");
                    if (e.Value < 0 || e.Value >= data.Shapes.Count) return Refuse("Shape " + e.Value + " is not in the world's shape palette.");
                    if (e.Variant < 0 || e.Variant >= data.Shapes[e.Value].Variants) return Refuse("Shape " + data.Shapes[e.Value].Id + " has " + data.Shapes[e.Value].Variants + " variants.");
                    if (e.Surface < -1 || e.Surface > PNGroundLimits.MaxSurfaces) return Refuse("A pinned surface is -1 (keep), 0 (automatic) or 1 to " + PNGroundLimits.MaxSurfaces + ".");
                    if (e.Hold < -1 || e.Hold > 1) return Refuse("A hold is -1 (keep), 0 (clear) or 1 (set).");
                    break;
                case PNGridEditKind.GroundDig:
                    if (e.Index < 1 || e.Index >= PNGroundLimits.MaxLayers || e.Layers == null || e.Layers.Count != 1) return Refuse("A dig takes one layer above the bottom one.");
                    break;
                case PNGridEditKind.Height:
                    if (!AllowHeight) return Refuse("Height edits are not supported yet (grid navigation is flat only).");
                    if (Math.Abs(e.Value) > PNGridEditLimits.MaxHeightRaw) return Refuse("Height " + e.Value + " is out of range."); break;
                default: return Refuse("Unknown edit kind.");
            }
            if (e.X < x0) x0 = e.X; if (e.X > x1) x1 = e.X; if (e.Z < z0) z0 = e.Z; if (e.Z > z1) z1 = e.Z;
        }
        if (x1 - x0 + 1 > PNGridEditLimits.MaxBatchExtent || z1 - z0 + 1 > PNGridEditLimits.MaxBatchExtent) return Refuse("A batch spans at most " + PNGridEditLimits.MaxBatchExtent + " cells on a side.");
        return new PNGridEditSubmit(true, batch.Count, null);
    }
    private static PNGridEditSubmit Refuse(string reason) => new PNGridEditSubmit(false, 0, reason);
    private string CheckLayer(PNGroundLayer layer)
    {
        if (layer.Material >= data.Palette.Count) return "Ground type " + layer.Material + " is not in the palette.";
        if (layer.Material == data.VoidIndex) return PNGridIds.Void + " is no layer (an empty cell is nothing).";
        if (layer.Shape >= data.Shapes.Count) return "Shape " + layer.Shape + " is not in the world's shape palette.";
        if (layer.InCluster || data.Shapes[layer.Shape].IsMultiCell) return "A multi-cell shape is placed with a GroundShape edit on its anchor.";
        return null;
    }

    // Applies one ground edit; the cells it changed (every ground cell of a split or placed cluster) are added to `applied`. False when the edit no longer fits the cell or a material rule refuses it.
    private bool ApplyGround(PNGridEdit e)
    {
        int gx = e.X / data.GroundFactor, gz = e.Z / data.GroundFactor;
        var before = data.Stack(gx, gz);
        PNGroundLayer[] after;
        switch (e.Kind)
        {
            case PNGridEditKind.Ground: after = e.Value == data.VoidIndex ? new PNGroundLayer[0] : new[] { PNGroundLayer.Square((ushort)e.Value) }; break;
            case PNGridEditKind.GroundStack: after = e.Layers.ToArray(); break;
            case PNGridEditKind.GroundLayer:
                var list = before.ToList();
                if (e.Layers == null) { if (e.Index >= list.Count) return Reject("Ground cell (" + gx + "," + gz + ") has no layer " + e.Index + "."); list.RemoveAt(e.Index); }
                else if (e.Index == list.Count) list.Add(e.Layers[0]);
                else if (e.Index < list.Count) list[e.Index] = e.Layers[0];
                else return Reject("Ground cell (" + gx + "," + gz + ") has " + list.Count + " layers; a layer goes at 0.." + list.Count + ".");
                after = list.ToArray(); break;
            case PNGridEditKind.GroundDig:
                if (e.Index != before.Length - 1 || before[e.Index].Material != e.Layers[0].Material) return Reject("Ground cell (" + gx + "," + gz + ") changed before it was dug.");
                after = before.Take(e.Index).ToArray(); break;
            default:
                if (e.Index >= before.Length) return Reject("Ground cell (" + gx + "," + gz + ") has no layer " + e.Index + ".");
                after = before.ToArray();
                after[e.Index] = before[e.Index].WithShape((byte)e.Value, (byte)(e.Pinned ? e.Variant : 0), e.Pinned);
                if (e.Surface >= 0) after[e.Index] = after[e.Index].WithSurface((byte)e.Surface);
                if (e.Hold >= 0) after[e.Index] = after[e.Index].WithHeld(e.Hold > 0);   // PL6: holding (or freeing) alone is a change too
                break;
        }
        bool multi = e.Kind == PNGridEditKind.GroundShape && data.Shapes[e.Value].IsMultiCell;
        if (!multi && before.Length == after.Length && before.SequenceEqual(after)) return true;   // nothing to change
        if (GroundRules != null)
        {
            var why = GroundRules.Check(data, before, after, e.Kind == PNGridEditKind.GroundShape ? e.Index : -1, ProtectIndestructible);
            if (why != null) return Reject("Ground cell (" + gx + "," + gz + "): " + why);
        }
        try
        {
            switch (e.Kind)
            {
                case PNGridEditKind.Ground: case PNGridEditKind.GroundStack: data.SetStack(gx, gz, after); break;
                case PNGridEditKind.GroundLayer: if (e.Layers == null) data.RemoveLayer(gx, gz, e.Index); else data.SetLayer(gx, gz, e.Index, e.Layers[0]); break;
                case PNGridEditKind.GroundDig: data.RemoveLayer(gx, gz, e.Index); break;
                default:
                    data.SetShape(gx, gz, e.Index, e.Value, e.Variant, e.Pinned, e.Hold);
                    if (e.Surface >= 0) data.SetSurface(gx, gz, e.Index, e.Surface);
                    var shape = data.Shapes[e.Value];
                    applied.Add(((gx + shape.SizeX) * data.GroundFactor - 1, (gz + shape.SizeZ) * data.GroundFactor - 1));
                    break;
            }
        }
        catch (InvalidOperationException error) { return Reject(error.Message); }
        catch (ArgumentException error) { return Reject(error.Message); }
        // A split cluster can reach up to three ground cells on each side; the region covers them so meshes and the derived field around are looked at again.
        int reach = before.Any(l => l.InCluster || data.Shapes[l.Shape].IsMultiCell) ? (PNGroundLimits.MaxShapeCells - 1) : 0;
        applied.Add((Math.Max(0, (gx - reach) * data.GroundFactor), Math.Max(0, (gz - reach) * data.GroundFactor)));
        applied.Add((Math.Min(data.Width - 1, (gx + 1 + reach) * data.GroundFactor - 1), Math.Min(data.Depth - 1, (gz + 1 + reach) * data.GroundFactor - 1)));
        return true;
    }
    private bool Reject(string reason) { RejectedEdits++; LastRejection = reason; return false; }
    // True (default false) when a sandbox edit may not take away or replace a layer of an indestructible material; the map tool leaves it off.
    public bool ProtectIndestructible { get; set; }
    // PL3: raised after a Tick with the clusters of cells that changed (cells, ground, height), so the placed things can look again at what holds them.
    public event Action<IReadOnlyList<PNGridRegion>> Applied;
    // TW4: every GroundDig edit a Tick took, after Applied, and whether the layer is gone.
    public event Action<PNGridEdit, bool> Dug;
    private readonly List<(PNGridEdit Edit, bool Done)> digs = new List<(PNGridEdit, bool)>();

    // Applies up to `budget` queued edits (never more than PNGridEditLimits.MaxCellsPerTick) and returns the clusters of cells that changed in `regions`; the clearance field is already recomputed for them.
    // Returns the number of edits taken from the queue.
    public int Tick(int budget, List<PNGridRegion> regions) => Tick(budget, regions, 0, 0);

    // With a `deadline` (a Stopwatch tick count) the edits are applied until it passes, at least `minimum` of them and at most `budget` (up to MaxCellsPerTickTimed): a blast or a mod's structure takes as many cells
    // as the frame can spare instead of a fixed number. The clock is looked at every 128 edits.
    public int Tick(int budget, List<PNGridRegion> regions, long deadline, int minimum)
    {
        if (regions == null) throw new ArgumentNullException(nameof(regions));
        budget = Math.Min(budget, deadline != 0 ? PNGridEditLimits.MaxCellsPerTickTimed : PNGridEditLimits.MaxCellsPerTick);
        if (budget <= 0 || queue.Count == 0) { ReleaseSettle(); return 0; }
        applied.Clear(); digs.Clear(); int taken = 0; bool solidChanged = false;
        while (taken < budget && queue.Count > 0)
        {
            var e = queue.Dequeue(); taken++;
            switch (e.Kind)
            {
                case PNGridEditKind.Solid:
                    if (data.IsSolid(e.X, e.Z) == (e.Value != 0)) continue;
                    data.SetSolid(e.X, e.Z, e.Value != 0, false); solidChanged = true; break;
                case PNGridEditKind.Ground: case PNGridEditKind.GroundStack: case PNGridEditKind.GroundLayer: case PNGridEditKind.GroundShape: case PNGridEditKind.GroundDig:
                    // The whole 2 m ground cell (and a cluster it belongs to) changed, so the region covers all their navigation cells.
                    bool done = ApplyGround(e); if (e.Kind == PNGridEditKind.GroundDig) digs.Add((e, done)); continue;
                case PNGridEditKind.Height:
                    if (data.HeightRaw(e.X, e.Z) == e.Value) continue;
                    data.SetHeightRaw(e.X, e.Z, (short)e.Value); break;
            }
            applied.Add((e.X, e.Z));
            if (deadline != 0 && taken >= minimum && (taken & 127) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() > deadline) break;
        }
        AppliedCells += taken;
        var found = PNGridClusters.Group(applied);
        if (solidChanged) foreach (var region in found) data.RecomputeClearance(region);
        regions.AddRange(found);
        ReleaseSettle();
        if (found.Count > 0) Applied?.Invoke(found);
        if (digs.Count > 0) foreach (var dig in digs.ToArray()) Dug?.Invoke(dig.Edit, dig.Done);
        return taken;
    }
}
