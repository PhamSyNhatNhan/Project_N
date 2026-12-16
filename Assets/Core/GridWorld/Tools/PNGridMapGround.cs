using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: The ground side of the map tool's core (Docs/GroundSurfacePlan.md section 8, GS7): layers, the shape hammer, multi-cell shapes, pins, auto-shaping, per-map surface weights, and the ground checks.
//     Every operation is one undoable step. Ground changes go through the same gateway as a running world; undo and redo put the touched ground cells' stacks back exactly (clusters included).
//     `PNGridMapContent` is what the registry knows about the ground (materials, shaping rules, shapes); without it only the plain layer painting works.
// VI: Phần nền của lõi công cụ map (GS7): lớp, búa hình, hình nhiều ô, ghim, tự bo, trọng số bề mặt theo map, kiểm nền. Mỗi thao tác là một bước hoàn tác được.
public sealed class PNGridMapContent
{
    public Func<string, PNGroundDefinition> Ground { get; }
    public Func<EveId, IPNGroundShapeRules> Rules { get; }
    public IReadOnlyList<(string id, PNGroundShape shape)> Shapes { get; }
    private readonly Dictionary<string, PNGroundShape> byId;

    public PNGridMapContent(IEnumerable<PNGroundDefinition> grounds, Func<EveId, IPNGroundShapeRules> rules, IEnumerable<(string id, PNGroundShape shape)> shapes)
    {
        var materials = (grounds ?? throw new ArgumentNullException(nameof(grounds))).ToDictionary(x => x.Id.ToString(), StringComparer.Ordinal);
        Definitions = materials.Values.ToArray();
        Ground = id => id != null && materials.TryGetValue(id, out var d) ? d : null;
        Rules = rules ?? throw new ArgumentNullException(nameof(rules));
        // The square first and the rest by id, the numbering the world provider gives.
        Shapes = (shapes ?? throw new ArgumentNullException(nameof(shapes))).OrderBy(x => x.id == PNGroundShape.SquareId ? "" : x.id, StringComparer.Ordinal).ToArray();
        byId = Shapes.ToDictionary(x => x.id, x => x.shape, StringComparer.Ordinal);
    }
    public IReadOnlyList<PNGroundDefinition> Definitions { get; }
    // The placement rules and ground tags (Docs/PlaceablePlan.md PL1); given by From(hub). Without it a document places only things without `requires`.
    public PNPlacementContent Placement { get; set; }
    // The session's map steps (PL9a/PL9: a map's steps after the build); given by From(hub).
    public Func<string, PNMapStepDefinition> Steps { get; set; }
    public PNGroundShape Shape(string id) => id != null && byId.TryGetValue(id, out var s) ? s : null;

    // One per registry hub, made on first use (a sealed session's content does not change).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EveRegistryHub, PNGridMapContent> cached = new System.Runtime.CompilerServices.ConditionalWeakTable<EveRegistryHub, PNGridMapContent>();
    public static PNGridMapContent Of(EveRegistryHub hub) => cached.GetValue(hub ?? throw new ArgumentNullException(nameof(hub)), From);
    public static PNGridMapContent From(EveRegistryHub hub) => new PNGridMapContent(hub.Grounds().Snapshot().Values,
        id => hub.GroundShapeRules().TryGet(id, out var d) ? d.Rules : null, PNGroundValidation.RegisteredShapes(hub)) { Placement = PNPlacementContent.From(hub), Steps = PNMapSteps.Of(hub) };
}

// What a ground operation did: cells (per layer) changed, and cells it left alone because they could not take the change.
public struct PNMapGroundResult
{
    public int Changed, Skipped;
    public override string ToString() => Changed + " changed" + (Skipped > 0 ? ", " + Skipped + " skipped" : "");
}

public sealed partial class PNGridMapDoc
{
    private PNGridMapContent content;
    private PNGroundRules materialRules;

    // Giving the content also puts every registered shape into the document's shape palette (as the world provider does) and turns on the material rules of the gateway.
    public PNGridMapContent Content
    {
        get => content;
        set
        {
            content = value;
            Placements.Content = value?.Placement;
            if (value == null) { materialRules = null; Editor.GroundRules = null; return; }
            foreach (var (id, shape) in value.Shapes) if (Data.ShapeIndexOf(id) < 0) Data.AddShape(shape);
            materialRules = new PNGroundRules(value.Definitions);
            Editor.GroundRules = materialRules;
        }
    }
    private PNGridMapContent Required => content ?? throw new InvalidOperationException("This needs the ground content (materials, shapes and rules), which the document was not given.");

    private int Factor => Data.GroundFactor;

    // The ground cells a region of navigation cells touches.
    private PNGridRegion GroundCells(PNGridRegion cells)
    {
        var r = Clip(cells);
        return new PNGridRegion(r.X0 / Factor, r.Z0 / Factor, r.X1 / Factor, r.Z1 / Factor);
    }

    // The cells whose stacks a change to ground cell (gx, gz) can touch: itself, or with multi-cell shapes involved the ones a split or a placed cluster reaches.
    private void Touches(HashSet<(int, int)> area, int gx, int gz, bool placingCluster)
    {
        bool involved = placingCluster || Data.Stack(gx, gz).Any(l => l.InCluster || Data.Shapes[l.Shape].IsMultiCell);
        if (!involved) { area.Add((gx, gz)); return; }
        int reach = PNGroundLimits.MaxShapeCells - 1;
        for (int z = Math.Max(0, gz - reach); z <= Math.Min(Data.GroundRows - 1, gz + 2 * reach); z++)
            for (int x = Math.Max(0, gx - reach); x <= Math.Min(Data.GroundColumns - 1, gx + 2 * reach); x++) area.Add((x, z));
    }

    // Runs `mutate` as one undoable step over the ground cells of `area`. A refused edit inside puts the cells back and throws.
    private bool GroundStep(string name, HashSet<(int gx, int gz)> area, Action mutate)
    {
        var cells = area.OrderBy(c => c.gz).ThenBy(c => c.gx).ToArray();
        var before = cells.Select(c => Data.Stack(c.gx, c.gz)).ToArray();
        void Restore(PNGroundLayer[][] stacks) { for (int i = 0; i < cells.Length; i++) Data.ReplicaStack(cells[i].gx, cells[i].gz, stacks[i]); }
        try { mutate(); }
        catch { Restore(before); throw; }
        var after = cells.Select(c => Data.Stack(c.gx, c.gz)).ToArray();
        if (Enumerable.Range(0, cells.Length).All(i => before[i].SequenceEqual(after[i]))) return false;
        Do(name, () => Restore(after), () => Restore(before));
        return true;
    }

    // Applies ground edits and throws when the gateway refuses one.
    private void Submit(IReadOnlyList<PNGridEdit> edits)
    {
        if (edits.Count == 0) return;
        long refused = Editor.RejectedEdits;
        Apply(edits);
        if (Editor.RejectedEdits != refused) throw new InvalidOperationException(Editor.LastRejection);
    }

    private void GroundEdits(string name, IReadOnlyList<PNGridEdit> edits)
    {
        if (edits.Count == 0) return;
        var area = new HashSet<(int, int)>();
        foreach (var e in edits) Touches(area, e.X / Factor, e.Z / Factor, e.Kind == PNGridEditKind.GroundShape && Data.Shapes[e.Value].IsMultiCell);
        GroundStep(name, area, () => Submit(edits));
    }

    private bool StackAllowed(IReadOnlyList<PNGroundLayer> stack) => materialRules == null || materialRules.CheckStack(Data, stack) == null;

    // Puts a full square of the material at `layer` of every ground cell the region touches (layer == the cell's layer count adds one on top). A cell with fewer layers than `layer`, or where the
    // material rules refuse it, is skipped. A layer that already is that material keeps its shape. The void material takes the layer away.
    public PNMapGroundResult PaintLayer(PNGridRegion region, int layer, int material) => PaintLayer(CellsOf(region), layer, material);

    // The ground cells (column, row) of a region of navigation cells.
    private IEnumerable<(int gx, int gz)> CellsOf(PNGridRegion region)
    {
        var g = GroundCells(region);
        for (int gz = g.Z0; gz <= g.Z1; gz++) for (int gx = g.X0; gx <= g.X1; gx++) yield return (gx, gz);
    }

    // The same for a list of ground cells (a brush stroke, a fill), each listed once.
    public PNMapGroundResult PaintLayer(IEnumerable<(int gx, int gz)> cells, int layer, int material)
    {
        if (material == Data.VoidIndex) return RemoveLayers(cells, layer);
        if (material < 0 || material >= Data.Palette.Count) throw new ArgumentOutOfRangeException(nameof(material));
        if (layer < 0 || layer >= PNGroundLimits.MaxLayers) throw new ArgumentOutOfRangeException(nameof(layer));
        var result = new PNMapGroundResult(); var edits = new List<PNGridEdit>();
        foreach (var (gx, gz) in cells)
        {
            var stack = Data.Stack(gx, gz).ToList();
            if (layer > stack.Count) { result.Skipped++; continue; }
            if (layer < stack.Count && stack[layer].Material == material) continue;
            var put = PNGroundLayer.Square((ushort)material);
            if (layer == stack.Count) stack.Add(put); else stack[layer] = put;
            if (!StackAllowed(stack)) { result.Skipped++; continue; }
            edits.Add(PNGridEdit.SetLayer(gx * Factor, gz * Factor, layer, put)); result.Changed++;
        }
        GroundEdits("paint layer " + layer, edits);
        return result;
    }

    // A new map starts as one square of the first palette material per ground cell (`bedrock`, not walkable, in the base content). This lays a full square of `material` on top of every cell as the
    // map's starting state: not an undo step, and the document stays unchanged (not dirty).
    public void LayStartingGround(int material)
    {
        if (material < 0 || material >= Data.Palette.Count || material == Data.VoidIndex) throw new ArgumentOutOfRangeException(nameof(material));
        var all = new List<(int, int)>(Data.GroundColumns * Data.GroundRows);
        for (int gz = 0; gz < Data.GroundRows; gz++) for (int gx = 0; gx < Data.GroundColumns; gx++) all.Add((gx, gz));
        var done = PaintLayer(all, 1, material);
        if (done.Skipped > 0) throw new InvalidOperationException(Data.Palette[material] + " cannot lie on " + Data.Palette[Data.Layer(0, 0, 0).Material] + ".");
        undo.Clear(); redo.Clear(); Dirty = false; Revision++;
    }

    // Takes layer `layer` away; the layers above move down. Skips cells without it and cells that would be left with a shaped bottom layer or a refused material order.
    public PNMapGroundResult RemoveLayers(PNGridRegion region, int layer) => RemoveLayers(CellsOf(region), layer);
    public PNMapGroundResult RemoveLayers(IEnumerable<(int gx, int gz)> cells, int layer)
    {
        if (layer < 0 || layer >= PNGroundLimits.MaxLayers) throw new ArgumentOutOfRangeException(nameof(layer));
        var result = new PNMapGroundResult(); var edits = new List<PNGridEdit>();
        foreach (var (gx, gz) in cells)
        {
            var stack = Data.Stack(gx, gz).ToList();
            if (layer >= stack.Count) continue;
            stack.RemoveAt(layer);
            if (stack.Count > 0 && (stack[0].Shape != 0 || stack[0].InCluster) || !StackAllowed(stack)) { result.Skipped++; continue; }
            edits.Add(PNGridEdit.RemoveLayer(gx * Factor, gz * Factor, layer)); result.Changed++;
        }
        GroundEdits("remove layer " + layer, edits);
        return result;
    }

    // The anchor of the shape a layer belongs to (itself outside a multi-cell shape).
    public (int gx, int gz) AnchorOf(int gx, int gz, int layer)
    {
        var l = Data.Layer(gx, gz, layer);
        return l.InCluster && Data.TryClusterOf(gx, gz, layer, out int ax, out int az, out _) ? (ax, az) : (gx, gz);
    }
    public string ShapeAt(int gx, int gz, int layer) { var (ax, az) = AnchorOf(gx, gz, layer); return Data.Shapes[Data.Layer(ax, az, layer).Shape].Id; }

    // Gives layer `layer` of ground cell (gx, gz) a shape; a multi-cell shape takes this cell as its lower-left anchor and needs the same material under its whole frame. `variant` -1 = from the seed.
    // PL6: a shape chosen by hand is HELD (auto-shaping leaves it) unless `hold` is false.
    public void SetShape(int gx, int gz, int layer, string shapeId, int variant = -1, bool hold = true)
    {
        var geometry = Required.Shape(shapeId) ?? throw new ArgumentException("No such ground shape: " + shapeId);
        int shape = Data.ShapeIndexOf(shapeId);
        if (gx < 0 || gz < 0 || gx >= Data.GroundColumns || gz >= Data.GroundRows || layer < 0 || layer >= Data.LayerCount(gx, gz)) throw new InvalidOperationException("Ground cell (" + gx + "," + gz + ") has no layer " + layer + ".");
        if (variant < -1 || variant >= geometry.Variants) throw new ArgumentOutOfRangeException(nameof(variant), shapeId + " has " + geometry.Variants + " variants.");
        GroundEdits("shape " + shapeId, new[] { PNGridEdit.Shape(gx * Factor, gz * Factor, layer, shape, Math.Max(0, variant), variant >= 0, -1, hold ? 1 : 0) });
    }

    // The choices of the hammer for a material: its allowed one-cell shapes, each variant, the square first.
    public List<(string shape, int variant)> HammerChoices(PNGroundDefinition material)
    {
        var list = new List<(string, int)>();
        foreach (var (id, shape) in Required.Shapes)
        {
            if (shape.IsMultiCell || material == null || !material.AllowsShape(id)) continue;
            for (int v = 0; v < shape.Variants; v++) list.Add((id, v));
        }
        return list;
    }

    // What CycleShape returns for the last stop of the turn: the shape is freed and the material's rules choose it again.
    public const string AutomaticShape = "automatic";

    // The next (or with a negative step the previous) one-cell shape of the material, like a hammer in a block game. PL6 (decision 36): the shape the hammer gives is HELD; after the last shape
    // comes AutomaticShape, which frees the layer and lets the rules round it (one undo step).
    public string CycleShape(int gx, int gz, int layer, int step)
    {
        if (layer <= 0) throw new InvalidOperationException("The bottom layer of a ground cell is a full square; paint a layer above it to shape it.");
        if (layer >= Data.LayerCount(gx, gz)) throw new InvalidOperationException("Ground cell (" + gx + "," + gz + ") has no layer " + layer + ".");
        var now = Data.Layer(gx, gz, layer);
        var choices = HammerChoices(Required.Ground(Data.Palette[now.Material]));
        if (choices.Count == 0) throw new InvalidOperationException(Data.Palette[now.Material] + " has no shape to turn through.");
        // the stops: every choice, then the automatic one
        // a free layer stands at the automatic stop (the next hit gives the square, the previous the last shape); so does a held shape the list does not have (a multi-cell one)
        int stops = choices.Count + 1, at = !now.Held || now.InCluster || Data.Shapes[now.Shape].IsMultiCell ? -1 : choices.IndexOf((Data.Shapes[now.Shape].Id, Data.EffectiveVariant(gx, gz, layer)));
        if (at < 0) at = choices.Count;
        int stop = ((at + step) % stops + stops) % stops;
        if (stop == choices.Count) { FreeShape(gx, gz, layer); return AutomaticShape; }
        var next = choices[stop];
        bool several = Required.Shape(next.shape).Variants > 1;
        SetShape(gx, gz, layer, next.shape, several ? next.variant : -1);
        return next.shape;
    }

    // Frees a held layer and lets its material's rules shape it (with the cells around as they are), as one undo step.
    public void FreeShape(int gx, int gz, int layer)
    {
        var c = Required;
        if (layer <= 0 || layer >= Data.LayerCount(gx, gz)) throw new InvalidOperationException("Ground cell (" + gx + "," + gz + ") has no layer " + layer + " above the bottom.");
        var area = new HashSet<(int, int)>(); Touches(area, gx, gz, true);
        GroundStep("automatic shape", area, () =>
        {
            var now = Data.Layer(gx, gz, layer);
            int shape = now.InCluster ? 0 : now.Shape;
            Submit(new[] { PNGridEdit.Shape(gx * Factor, gz * Factor, layer, shape, now.Variant, now.Pinned && !now.InCluster, -1, 0) });
            var result = new PNMapGroundResult();
            Submit(new PNGroundShaping(Data, c, materialRules).Plan(new PNGridRegion(gx, gz, gx, gz), layer, null, false, null, ref result));
        });
    }

    // Pins the surface (0 = automatic, 1.. = the material's n-th surface) of a layer, without touching its shape.
    public void PinSurface(int gx, int gz, int layer, int surface)
    {
        var now = Data.Layer(gx, gz, layer);
        var look = content?.Ground(Data.Palette[now.Material])?.Look;
        if (surface < 0 || surface > PNGroundLimits.MaxSurfaces || look != null && surface > look.Surfaces.Count) throw new ArgumentOutOfRangeException(nameof(surface), Data.Palette[now.Material] + " has " + (look?.Surfaces.Count ?? 0) + " surfaces.");
        GroundStep("pin surface", new HashSet<(int, int)> { (gx, gz) }, () => Data.SetSurface(gx, gz, layer, surface));
    }

    // Runs the materials' shaping rules (4.2) over the ground cells of the region, on layer `layer` (-1 = every layer above the bottom), for one material (`material` null = every material with rules).
    // The rules read the state before the run, so the order of the cells does not matter; a result the material does not allow, or a multi-cell result whose frame is not all that material, is skipped.
    // `fill`: rules that can fill (IPNGroundFillRules) also put their material into the empty cells of the inner corners (a cell whose stack ends just under that layer); a multi-cell fill needs its
    // whole frame empty like that. Without `fill` the region never grows. PL6: a held layer (the hammer chose its shape) is left alone (PNGroundShaping).
    public PNMapGroundResult AutoShape(PNGridRegion region, int layer = -1, string material = null, bool fill = false)
    {
        var result = new PNMapGroundResult();
        var edits = new PNGroundShaping(Data, Required, materialRules).Plan(GroundCells(region), layer, material, fill, null, ref result);
        GroundEdits("auto shape", edits);
        return result;
    }

    // The map's own weight for one surface picture of a material (null = back to the material's weight).
    public void SetSurfaceWeight(string material, string image, double? weight)
    {
        var look = content?.Ground(material)?.Look;
        if (content != null && (look == null || !look.Surfaces.Any(s => s.Image == image))) throw new ArgumentException(material + " has no surface " + image + ".");
        Meta2("surface weight", m =>
        {
            if (!m.SurfaceWeights.TryGetValue(material, out var map)) m.SurfaceWeights[material] = map = new SortedDictionary<string, double>(StringComparer.Ordinal);
            if (weight.HasValue) map[image] = weight.Value; else map.Remove(image);
            if (map.Count == 0) m.SurfaceWeights.Remove(material);
            if (content != null) m.CheckSurfaces(id => content.Ground(id)?.Look);
        });
    }

    // Material rules, cluster integrity and drawn cells without a frame (those are drawn baked).
    private void ValidateGround(Action<PNMapIssueLevel, string, string, int, int> add)
    {
        var broken = Data.FindBrokenCluster();
        if (broken != null) add(PNMapIssueLevel.Error, "ground-cluster", broken, -1, -1);
        if (content == null) return;
        for (int gz = 0; gz < Data.GroundRows; gz++) for (int gx = 0; gx < Data.GroundColumns; gx++)
        {
            var why = materialRules.CheckStack(Data, Data.Stack(gx, gz));
            if (why != null) add(PNMapIssueLevel.Error, "ground-rule", "Ground cell (" + gx + "," + gz + "): " + why, gx * Factor, gz * Factor);
        }
        for (int m = 0; m < Data.Palette.Count; m++)
        {
            var definition = content.Ground(Data.Palette[m]); var drawn = definition?.Look?.Drawn;
            if (drawn == null || drawn.Kind != PNGroundDrawn.Frames) continue;
            var have = new HashSet<(string, int, int)>(drawn.FrameList.Where(f => f.Surface == 0).Select(f => f.Key));
            var pinned = new HashSet<(string, int, int, int)>(drawn.FrameList.Where(f => f.Surface != 0).Select(f => (f.Shape, f.Exposed, f.Variant, f.Surface)));
            for (int i = 0; i < PNGroundLimits.MaxLayers; i++)
                foreach (var p in PNGroundDrawnGeometry.Placements(Data, i, (ushort)m, 0, 0, Data.GroundColumns, Data.GroundRows))
                {
                    if (have.Contains((p.Shape.Id, p.Exposed, p.Variant)) || pinned.Contains((p.Shape.Id, p.Exposed, p.Variant, p.Surface))) continue;
                    add(PNMapIssueLevel.Warning, "frame-missing", definition.Id + " has no frame for " + p.Shape.Id + " [" + PNGroundSides.Format(p.Exposed) + "] variant " + p.Variant + " (drawn baked).", p.Ax * Factor, p.Az * Factor);
                }
        }
    }
}
