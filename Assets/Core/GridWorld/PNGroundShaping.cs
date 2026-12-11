using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EveEngine;

// EN: Auto-shaping as a plan of edits (Docs/GroundSurfacePlan.md 4.2; PL6, Docs/PlaceablePlan.md 3.8). The materials' shaping rules look at the ground cells around each layer and say which shape it
//     takes; this turns their answers into gateway edits and changes nothing itself. The map tool (PNGridMapDoc.AutoShape), the `auto_shape` map step and the host after a player puts a ground down all
//     use it, so the three agree. A HELD layer (a hammer chose its shape, PNGroundLayer.Held) is never touched, nor is a multi-cell frame with a held member.
// VI: Tự bo thành danh sách sửa ô: luật bo của vật liệu nhìn ô quanh mỗi lớp và chọn hình; lớp bị búa giữ hình thì bỏ qua. Công cụ map, bước auto_shape và máy chủ (sau khi người chơi đặt nền) dùng chung.
public sealed class PNGroundShaping
{
    private readonly PNGridWorldData data;
    private readonly PNGridMapContent content;
    private readonly PNGroundRules materialRules;

    public PNGroundShaping(PNGridWorldData data, PNGridMapContent content, PNGroundRules materialRules = null)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data)); this.content = content ?? throw new ArgumentNullException(nameof(content)); this.materialRules = materialRules;
    }

    // The ground cells (gx, gz) of layer `layer` (-1 = every layer above the bottom) in `ground` (a region of GROUND cells), for one material (`material` null = every material with rules) and, when
    // `eligible` is given, only materials it accepts (the host passes the materials that declare `autoShape`). The rules read the state before the run, so the order of the cells does not matter;
    // a result the material does not allow, or a multi-cell result whose frame is not all that material, is skipped. `fill`: rules that can fill (IPNGroundFillRules) also put their material into the
    // empty cells of the inner corners; without it the ground never grows.
    public List<PNGridEdit> Plan(PNGridRegion ground, int layer, string material, bool fill, Func<PNGroundDefinition, bool> eligible, ref PNMapGroundResult result)
    {
        if (layer == 0 || layer >= PNGroundLimits.MaxLayers) throw new ArgumentOutOfRangeException(nameof(layer), "Auto-shaping works on layers 1 to " + (PNGroundLimits.MaxLayers - 1) + " (the bottom is a full square).");
        var g = new PNGridRegion(Math.Max(0, ground.X0), Math.Max(0, ground.Z0), Math.Min(data.GroundColumns - 1, ground.X1), Math.Min(data.GroundRows - 1, ground.Z1));
        var edits = new List<PNGridEdit>();
        if (!g.IsValid) return edits;
        int factor = data.GroundFactor;
        var chosen = new List<(int gx, int gz, int layer, string shape, int variant, int put)>();
        for (int gz = g.Z0; gz <= g.Z1; gz++) for (int gx = g.X0; gx <= g.X1; gx++)
        {
            int count = data.LayerCount(gx, gz);
            for (int i = layer < 0 ? 1 : layer; i < count && (layer < 0 || i == layer); i++)
            {
                var own = data.Layer(gx, gz, i); string id = data.Palette[own.Material];
                if (material != null && id != material) continue;
                if (own.Held || own.InCluster && HeldAnchor(gx, gz, i)) continue;
                var definition = content.Ground(id);
                if (definition == null || !definition.Rules.IsValid || eligible != null && !eligible(definition)) continue;
                var rules = content.Rules(definition.Rules);
                if (rules == null) { result.Skipped++; continue; }
                if (rules is IPNGroundFillRules filled && filled.FillShapes.Any(s => s.ToString() == ShapeAt(gx, gz, i))) continue;   // a filled inner corner stays
                var answer = rules.Evaluate(Window(rules.Neighbours == 8 ? 3 : 5, gx, gz, i, own.Material, Filled(rules)));
                var shape = content.Shape(answer.Shape.ToString());
                // the full square is always allowed (it is also what a faulting mod rule gives, PNGuardedGroundRules)
                if (shape == null || (answer.Shape != PNGridIds.SquareShape && !definition.AllowsShape(answer.Shape.ToString())) || answer.Variant >= shape.Variants) { result.Skipped++; continue; }
                chosen.Add((gx, gz, i, answer.Shape.ToString(), answer.Variant, -1));
            }
            if (fill) Fills(chosen, ref result, gx, gz, count, layer, material, eligible);
        }
        // Multi-cell results first (their frames are claimed), then the one-cell results of the cells nothing claimed.
        var claimed = new HashSet<(int, int, int)>();
        foreach (var multi in new[] { true, false })
            foreach (var x in chosen.OrderBy(x => x.put >= 0 ? 1 : 0))
            {
                var shape = content.Shape(x.shape);
                if (shape.IsMultiCell != multi || claimed.Contains((x.gx, x.gz, x.layer))) continue;
                if (x.put >= 0)
                {
                    // A fill: every cell of the frame ends just under the layer, is not taken, and accepts the material on top.
                    var put = PNGroundLayer.Square((ushort)x.put);
                    bool free = x.gx + shape.SizeX <= data.GroundColumns && x.gz + shape.SizeZ <= data.GroundRows;
                    for (int dz = 0; free && dz < shape.SizeZ; dz++) for (int dx = 0; free && dx < shape.SizeX; dx++)
                    {
                        int fx = x.gx + dx, fz = x.gz + dz;
                        free = !claimed.Contains((fx, fz, x.layer)) && data.LayerCount(fx, fz) == x.layer && StackAllowed(data.Stack(fx, fz).Append(put).ToList());
                    }
                    if (!free) { result.Skipped++; continue; }
                    for (int dz = 0; dz < shape.SizeZ; dz++) for (int dx = 0; dx < shape.SizeX; dx++)
                    {
                        claimed.Add((x.gx + dx, x.gz + dz, x.layer));
                        edits.Add(PNGridEdit.SetLayer((x.gx + dx) * factor, (x.gz + dz) * factor, x.layer, put));
                    }
                    edits.Add(PNGridEdit.Shape(x.gx * factor, x.gz * factor, x.layer, data.ShapeIndexOf(x.shape), Math.Max(0, x.variant), x.variant >= 0)); result.Changed++;
                    continue;
                }
                var own = data.Layer(x.gx, x.gz, x.layer);
                if (multi)
                {
                    bool fits = x.gx + shape.SizeX <= data.GroundColumns && x.gz + shape.SizeZ <= data.GroundRows;
                    for (int dz = 0; fits && dz < shape.SizeZ; dz++) for (int dx = 0; fits && dx < shape.SizeX; dx++)
                    {
                        int fx = x.gx + dx, fz = x.gz + dz;
                        fits = !claimed.Contains((fx, fz, x.layer)) && data.LayerCount(fx, fz) > x.layer && data.Layer(fx, fz, x.layer).Material == own.Material && !data.Layer(fx, fz, x.layer).Held;
                    }
                    if (!fits) { result.Skipped++; continue; }
                    for (int dz = 0; dz < shape.SizeZ; dz++) for (int dx = 0; dx < shape.SizeX; dx++) claimed.Add((x.gx + dx, x.gz + dz, x.layer));
                }
                bool pinned = x.variant >= 0;
                if (!own.InCluster && data.Shapes[own.Shape].Id == x.shape && own.Pinned == pinned && (!pinned || own.Variant == x.variant)) continue;   // already that shape (a multi-cell anchor keeps its members)
                edits.Add(PNGridEdit.Shape(x.gx * factor, x.gz * factor, x.layer, data.ShapeIndexOf(x.shape), Math.Max(0, x.variant), pinned)); result.Changed++;
            }
        return edits;
    }

    // A cluster member is held when its anchor is.
    private bool HeldAnchor(int gx, int gz, int layer) => data.TryClusterOf(gx, gz, layer, out int ax, out int az, out _) && data.Layer(ax, az, layer).Held;

    private bool StackAllowed(IReadOnlyList<PNGroundLayer> stack) => materialRules == null || materialRules.CheckStack(data, stack) == null;

    // The fill candidates of the empty cell (gx, gz): for the layer just above its stack, each material within two cells (a 5 x 5 window; the anchor of a 2 x 2 fill can sit diagonally away
    // from the land) with fill rules, by id; the first that fills wins.
    private void Fills(List<(int gx, int gz, int layer, string shape, int variant, int put)> chosen, ref PNMapGroundResult result, int gx, int gz, int count, int layer, string material, Func<PNGroundDefinition, bool> eligible)
    {
        int i = count;
        if (i < 1 || i >= PNGroundLimits.MaxLayers || (layer >= 0 && i != layer)) return;
        var near = new SortedSet<string>(StringComparer.Ordinal);
        for (int dz = -2; dz <= 2; dz++) for (int dx = -2; dx <= 2; dx++)
        {
            int x = gx + dx, z = gz + dz;
            if ((dx != 0 || dz != 0) && x >= 0 && z >= 0 && x < data.GroundColumns && z < data.GroundRows && data.LayerCount(x, z) > i) near.Add(data.Palette[data.Layer(x, z, i).Material]);
        }
        foreach (var id in near)
        {
            if (material != null && id != material) continue;
            var definition = content.Ground(id);
            if (definition == null || !definition.Rules.IsValid || eligible != null && !eligible(definition) || !(content.Rules(definition.Rules) is IPNGroundFillRules rules)) continue;
            int m = data.GroundIndexOf(id);
            if (!rules.TryFill(Window(((IPNGroundShapeRules)rules).Neighbours == 8 ? 3 : 5, gx, gz, i, (ushort)m, Filled(rules), PNGroundRuleInput.Other), out var answer)) continue;
            var shape = content.Shape(answer.Shape.ToString());
            if (shape == null || !definition.AllowsShape(answer.Shape.ToString()) || answer.Variant >= shape.Variants) { result.Skipped++; continue; }
            chosen.Add((gx, gz, i, answer.Shape.ToString(), answer.Variant, m));
            return;
        }
    }

    private static HashSet<string> Filled(object rules) => rules is IPNGroundFillRules f && f.FillShapes.Count > 0 ? new HashSet<string>(f.FillShapes.Select(s => s.ToString()), StringComparer.Ordinal) : null;

    public (int gx, int gz) AnchorOf(int gx, int gz, int layer)
    {
        var l = data.Layer(gx, gz, layer);
        return l.InCluster && data.TryClusterOf(gx, gz, layer, out int ax, out int az, out _) ? (ax, az) : (gx, gz);
    }
    public string ShapeAt(int gx, int gz, int layer) { var (ax, az) = AnchorOf(gx, gz, layer); return data.Shapes[data.Layer(ax, az, layer).Shape].Id; }

    // The neighbourhood of a cell at one layer index; a cell past the world's edge counts as the same material (`offWorld`), so a region that runs off the map is not rounded there.
    // A cell of the material holding one of its fill shapes (`filled`, an inner corner already rounded) reads as empty, so the fill never feeds itself and a second run changes nothing.
    private PNGroundRuleInput Window(int window, int gx, int gz, int layer, ushort material, HashSet<string> filled, byte offWorld = PNGroundRuleInput.Same)
    {
        var codes = new byte[window * window]; int r = window / 2;
        for (int dz = -r; dz <= r; dz++) for (int dx = -r; dx <= r; dx++)
        {
            int x = gx + dx, z = gz + dz; byte code;
            if (x < 0 || z < 0 || x >= data.GroundColumns || z >= data.GroundRows) code = offWorld;
            else if (data.LayerCount(x, z) <= layer) code = PNGroundRuleInput.Empty;
            else if (data.Layer(x, z, layer).Material != material) code = PNGroundRuleInput.Other;
            else code = filled != null && (dx != 0 || dz != 0) && filled.Contains(ShapeAt(x, z, layer)) ? PNGroundRuleInput.Empty : PNGroundRuleInput.Same;
            codes[(r - dz) * window + dx + r] = code;
        }
        return new PNGroundRuleInput(window, codes, data.Seed, gx, gz, layer);
    }
}

// EN: The host's rounding after a player puts a ground down (PL6, Docs/PlaceablePlan.md 3.8). The placement is queued at the edit gateway like any edit, so the rounding waits for it: once the gateway has
//     applied the cell, the materials that declare `autoShape` are shaped (PNGroundShaping, held layers left alone) over the cells whose rules can see it (two ground cells around), and those edits go
//     back through the gateway as one more batch, so a client gets the change like any other (the chunk channel holds updates while a batch settles, so both arrive together). One per editor.
// VI: Máy chủ tự bo sau khi người chơi đặt nền: chờ cổng sửa ô áp ô vừa đặt, rồi bo các vật liệu có autoShape quanh đó (bỏ lớp bị giữ hình) và gửi qua cổng thành một lô nữa.
public sealed class PNGroundAutoShaper
{
    // Cells waiting for their placement to be applied; more than this and the oldest wait is dropped (the cell then simply is not rounded).
    public const int MaxPending = 256;
    // How far around the placed cell the rules can see a change: a 5 x 5 window.
    public const int Reach = 2;
    private static readonly ConditionalWeakTable<PNGridEditor, PNGroundAutoShaper> byEditor = new ConditionalWeakTable<PNGridEditor, PNGroundAutoShaper>();
    private static readonly ConditionalWeakTable<EveRegistryHub, PNGridMapContent> contents = new ConditionalWeakTable<EveRegistryHub, PNGridMapContent>();
    private readonly PNGridEditor editor;
    private readonly EveRegistryHub hub;
    private readonly List<(int gx, int gz)> pending = new List<(int, int)>();
    public int Shaped { get; private set; }
    public int Submitted { get; private set; }

    private PNGroundAutoShaper(PNGridEditor editor, EveRegistryHub hub)
    {
        this.editor = editor; this.hub = hub;
        editor.Applied += OnApplied;
    }
    public static PNGroundAutoShaper For(PNGridEditor editor, EveRegistryHub hub)
    {
        if (editor == null) throw new ArgumentNullException(nameof(editor)); if (hub == null) throw new ArgumentNullException(nameof(hub));
        return byEditor.GetValue(editor, e => new PNGroundAutoShaper(e, hub));
    }
    public static PNGroundAutoShaper Find(PNGridEditor editor) => editor != null && byEditor.TryGetValue(editor, out var shaper) ? shaper : null;
    public int Pending => pending.Count;

    public void Request(int gx, int gz)
    {
        if (pending.Contains((gx, gz))) return;
        if (pending.Count >= MaxPending) pending.RemoveAt(0);
        pending.Add((gx, gz));
    }

    private void OnApplied(IReadOnlyList<PNGridRegion> regions)
    {
        if (pending.Count == 0) return;
        var data = editor.Data; int factor = data.GroundFactor;
        var ready = new List<(int gx, int gz)>();
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var (gx, gz) = pending[i];
            foreach (var r in regions)
                if (r.X0 <= gx * factor + factor - 1 && r.X1 >= gx * factor && r.Z0 <= gz * factor + factor - 1 && r.Z1 >= gz * factor) { ready.Add((gx, gz)); pending.RemoveAt(i); break; }
        }
        if (ready.Count == 0) return;
        var content = contents.GetValue(hub, PNGridMapContent.From);
        var shaping = new PNGroundShaping(data, content, editor.GroundRules);
        var seen = new HashSet<(int, int, int)>(); var batch = new PNGridEditBatch();
        foreach (var (gx, gz) in ready)
        {
            var result = new PNMapGroundResult();
            foreach (var e in shaping.Plan(new PNGridRegion(gx - Reach, gz - Reach, gx + Reach, gz + Reach), -1, null, false, d => d.AutoShape, ref result))
                if (seen.Add((e.X, e.Z, e.Index))) batch.Add(e);
            Shaped++;
        }
        if (batch.Count == 0) return;
        if (editor.Submit(batch).Accepted) Submitted++;
    }
}
