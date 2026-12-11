using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Registries of ground shapes, auto-shaping rules and ground inks (Docs/GroundSurfacePlan.md section 4, GS1).
//     - A shape FACTORY (`groundShapeFactories`, registered in code: `project_n:shape_polygon`, a mod's DLL adds more) is an implementation of IPNGroundShapeImplementation.
//     - A SHAPE (`groundShapes`, JSON `extensions.project_n.groundShapes`) names its factory, its frame (1x1..4x4 ground cells), its variant count and the factory's `params`. Its canonical geometry
//       (PNGroundShape) is built and checked once when the definition is made, for every variant; nothing calls the implementation again.
//     - A RULES FACTORY (`groundShapeRuleFactories`, code: `project_n:shape_rules_table`) makes an IPNGroundShapeRules from `params`; RULES (`groundShapeRules`, JSON) are what a material points at.
//     - An INK (`groundInks`, JSON) is a set of ink numbers for the bake (the numbers of PNInkBake.Preset plus a scale for the ground texel density).
//     The implementation contract (4.3): pure (same inputs give the same output on every machine; no clock, no randomness beside the given seed, no outside state), run while building, never per frame.
// VI: Registry hình nền, luật tự bo và mực nền. Factory đăng ký bằng mã; hình/luật/mực khai bằng JSON. Hình học chuẩn dựng và kiểm một lần lúc tạo định nghĩa.
public interface IPNGroundShapeImplementation
{
    // Per variant, the polygons (lists of lattice points) of a shape with this frame; FormatException for parameters it does not accept.
    IReadOnlyList<IReadOnlyList<IReadOnlyList<(int x, int z)>>> Build(JObject parameters, int sizeX, int sizeZ, int variants);
}

public sealed class PNGroundShapeFactoryDefinition : EveIIdentified
{
    private readonly Func<IPNGroundShapeImplementation> create;
    public EveId Id { get; }
    public string Implementation => ImplementationType.FullName;
    [JsonIgnore] public Type ImplementationType { get; }
    public string Description { get; }
    public PNGroundShapeFactoryDefinition(EveId id, Type implementation, Func<IPNGroundShapeImplementation> create, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new ArgumentException("A shape factory needs a valid id of at most " + PNGroundDefinition.MaxText + " characters.", nameof(id));
        if (implementation == null || implementation.IsAbstract || implementation.IsInterface || !typeof(IPNGroundShapeImplementation).IsAssignableFrom(implementation)) throw new ArgumentException("A shape factory implementation is a concrete IPNGroundShapeImplementation.", nameof(implementation));
        Id = id; ImplementationType = implementation; this.create = create ?? throw new ArgumentNullException(nameof(create)); Description = description ?? "";
    }
    public IPNGroundShapeImplementation Create()
    {
        var made = create() ?? throw new InvalidOperationException("Shape factory " + Id + " made nothing.");
        if (made.GetType() != ImplementationType) throw new InvalidOperationException("Shape factory " + Id + " made a " + made.GetType().FullName + ", not its " + ImplementationType.FullName + ".");
        return made;
    }
}

public sealed class PNGroundShapeDefinition : EveIIdentified
{
    public EveId Id { get; }
    public EveId FactoryId { get; }
    public int SizeX { get; }
    public int SizeZ { get; }
    public int Variants { get; }
    public string Description { get; }
    private readonly JObject parameters;
    // A copy: definitions stay immutable.
    public JObject Parameters => (JObject)parameters.DeepClone();
    [JsonIgnore] public PNGroundShape Geometry { get; }

    public PNGroundShapeDefinition(EveId id, PNGroundShapeFactoryDefinition factory, int sizeX, int sizeZ, int variants, JObject parameters, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new FormatException("A ground shape needs a valid id of at most " + PNGroundDefinition.MaxText + " characters.");
        if (factory == null) throw new ArgumentNullException(nameof(factory));
        if (variants < 1 || variants > PNGroundLimits.MaxVariants) throw new FormatException("Shape " + id + " has 1 to " + PNGroundLimits.MaxVariants + " variants.");
        if (description != null && description.Length > PNGroundDefinition.MaxDescription) throw new FormatException("A shape description is at most " + PNGroundDefinition.MaxDescription + " characters.");
        Id = id; FactoryId = factory.Id; SizeX = sizeX; SizeZ = sizeZ; Variants = variants; Description = description ?? "";
        this.parameters = (JObject)(parameters ?? new JObject()).DeepClone();
        IReadOnlyList<IReadOnlyList<IReadOnlyList<(int x, int z)>>> built;
        try { built = factory.Create().Build((JObject)this.parameters.DeepClone(), sizeX, sizeZ, variants); }
        catch (FormatException error) { throw new FormatException("Shape " + id + ": " + error.Message); }
        catch (Exception error) when (!(error is OutOfMemoryException)) { throw new FormatException("Shape " + id + ": its implementation " + factory.Implementation + " failed: " + error.Message); }
        if (built == null || built.Count != variants) throw new FormatException("Shape " + id + ": the implementation gave " + (built?.Count ?? 0) + " variants, not " + variants + ".");
        Geometry = PNGroundShape.Create(id.ToString(), sizeX, sizeZ, built);
        if (id.ToString() == PNGroundShape.SquareId && (sizeX != 1 || sizeZ != 1 || Enumerable.Range(0, variants).Any(v => !Geometry.IsFull(v)))) throw new FormatException("Shape " + id + " is the full square of one ground cell in every variant.");
    }
}

// The built-in shape implementation (`project_n:shape_polygon`): polygons and arcs given as data.
//   params: exactly one of
//     "outline":  [ point | arc, ... ]                       one polygon, the same for every variant
//     "polygons": [ [ point | arc, ... ], ... ]               several polygons, the same for every variant
//     "variants": [ { "outline": [...] } | { "polygons": [...] }, ... ]   one entry per variant
//   point = [x, z] in lattice units (PNGroundLimits.Lattice per ground cell); arc = { "arc": { "center": [x, z], "radius": r, "from": degrees, "to": degrees } } (multiples of 15; to < from runs clockwise).
public sealed class PNGroundPolygonShapes : IPNGroundShapeImplementation
{
    public static readonly EveId FactoryId = EveId.Parse("project_n:shape_polygon");

    public IReadOnlyList<IReadOnlyList<IReadOnlyList<(int x, int z)>>> Build(JObject parameters, int sizeX, int sizeZ, int variants)
    {
        if (parameters == null) throw new FormatException("A polygon shape needs params.");
        foreach (var p in parameters.Properties()) if (p.Name != "outline" && p.Name != "polygons" && p.Name != "variants") throw new FormatException("Unknown polygon shape field " + p.Name + ".");
        if (parameters.Properties().Count() != 1) throw new FormatException("A polygon shape gives exactly one of outline, polygons or variants.");
        if (parameters["variants"] is JArray list)
        {
            if (list.Count != variants) throw new FormatException("The polygon shape lists " + list.Count + " variants, the definition " + variants + ".");
            return list.Select(v => One(v as JObject ?? throw new FormatException("A variant is an object."))).ToArray();
        }
        var single = One(parameters);
        return Enumerable.Repeat(single, variants).ToArray();
    }

    private static IReadOnlyList<IReadOnlyList<(int x, int z)>> One(JObject obj)
    {
        foreach (var p in obj.Properties()) if (p.Name != "outline" && p.Name != "polygons") throw new FormatException("Unknown polygon shape field " + p.Name + ".");
        if (obj.Properties().Count() != 1) throw new FormatException("A variant gives exactly one of outline or polygons.");
        if (obj["outline"] != null) return new[] { Outline(obj["outline"]) };
        var polygons = obj["polygons"] as JArray ?? throw new FormatException("polygons is an array of outlines.");
        if (polygons.Count < 1 || polygons.Count > PNGroundLimits.MaxPolygons) throw new FormatException("A shape has 1 to " + PNGroundLimits.MaxPolygons + " polygons.");
        return polygons.Select(Outline).ToArray();
    }

    private static IReadOnlyList<(int x, int z)> Outline(JToken token)
    {
        var items = token as JArray ?? throw new FormatException("An outline is an array of points and arcs.");
        if (items.Count > PNGroundLimits.MaxVertices * 4) throw new FormatException("An outline lists at most " + PNGroundLimits.MaxVertices * 4 + " items.");
        var points = new List<(int x, int z)>();
        foreach (var item in items)
        {
            if (item is JArray pair) { points.Add(Point(pair)); continue; }
            var obj = item as JObject ?? throw new FormatException("An outline item is a point [x, z] or an arc.");
            if (obj.Count != 1 || !(obj["arc"] is JObject arc)) throw new FormatException("An outline object is { \"arc\": { center, radius, from, to } }.");
            foreach (var p in arc.Properties()) if (p.Name != "center" && p.Name != "radius" && p.Name != "from" && p.Name != "to") throw new FormatException("Unknown arc field " + p.Name + ".");
            var center = Point(arc["center"] as JArray ?? throw new FormatException("An arc needs its center [x, z]."));
            PNGroundArcs.Append(points, center.x, center.z, Int(arc, "radius"), Int(arc, "from"), Int(arc, "to"));
        }
        if (points.Count > PNGroundLimits.MaxVertices * 4) throw new FormatException("An outline makes at most " + PNGroundLimits.MaxVertices * 4 + " points.");
        return points;
    }
    private static (int x, int z) Point(JArray pair)
    {
        if (pair.Count != 2 || pair[0].Type != JTokenType.Integer || pair[1].Type != JTokenType.Integer) throw new FormatException("A point is [x, z] of two integers.");
        long x = (long)pair[0], z = (long)pair[1];
        if (Math.Abs(x) > 4096 || Math.Abs(z) > 4096) throw new FormatException("A point lies within +-4096 lattice units.");
        return ((int)x, (int)z);
    }
    private static int Int(JObject obj, string field)
    {
        if (obj[field]?.Type != JTokenType.Integer) throw new FormatException("Arc field " + field + " is an integer.");
        long v = (long)obj[field]; if (Math.Abs(v) > 4096) throw new FormatException("Arc field " + field + " is within +-4096."); return (int)v;
    }
}

// ---- auto-shaping rules (4.2) ----

// The neighbourhood of one cell at one layer index: a square window (3 or 5 cells on a side) of codes, north row first, west to east, the cell itself in the middle.
public readonly struct PNGroundRuleInput
{
    public const byte Empty = 0, Same = 1, Other = 2;
    public readonly int Window;
    private readonly byte[] cells;
    public readonly long Seed;
    public readonly int Gx, Gz, Layer;
    public PNGroundRuleInput(int window, byte[] cells, long seed, int gx, int gz, int layer)
    {
        if (window != 3 && window != 5) throw new ArgumentException("The window is 3 or 5 cells on a side.", nameof(window));
        if (cells == null || cells.Length != window * window || cells.Any(c => c > Other)) throw new ArgumentException("One code (0 empty, 1 same, 2 other) per window cell.", nameof(cells));
        Window = window; this.cells = (byte[])cells.Clone(); Seed = seed; Gx = gx; Gz = gz; Layer = layer;
    }
    // dx east, dz north of the cell.
    public byte At(int dx, int dz) { int r = Window / 2; return cells[(r - dz) * Window + dx + r]; }
    public byte Index(int i) => cells[i];
}

public readonly struct PNGroundRuleResult
{
    public readonly EveId Shape;
    // -1 = take the variant from the seed (unpinned).
    public readonly int Variant;
    public PNGroundRuleResult(EveId shape, int variant = -1) { Shape = shape; Variant = variant; }
}

public interface IPNGroundShapeRules
{
    // 8 (a 3 x 3 window) or 24 (5 x 5).
    int Neighbours { get; }
    // Every shape the rules can give (checked against the registry when content loads).
    IReadOnlyCollection<EveId> Shapes { get; }
    PNGroundRuleResult Evaluate(in PNGroundRuleInput input);
}

// Optional (GS7 follow-up): rules that can also put their material INTO an empty cell, to round the inner corners of a region. The input is read with the material as "same" and the cell itself
// empty; off-world cells read as another material, so nothing grows at the world's edge. The shapes it can give are in `Shapes` too (checked when content loads).
public interface IPNGroundFillRules
{
    // The shapes a fill can give. Auto-shaping leaves a cell of the material that already holds one of them as it is (a filled corner reads like an outer corner to the other rules).
    IReadOnlyCollection<EveId> FillShapes { get; }
    bool TryFill(in PNGroundRuleInput input, out PNGroundRuleResult result);
}

public sealed class PNGroundShapeRulesFactoryDefinition : EveIIdentified
{
    private readonly Func<JObject, IPNGroundShapeRules> create;
    public EveId Id { get; }
    public string Implementation => ImplementationType.FullName;
    [JsonIgnore] public Type ImplementationType { get; }
    public string Description { get; }
    public PNGroundShapeRulesFactoryDefinition(EveId id, Type implementation, Func<JObject, IPNGroundShapeRules> create, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new ArgumentException("A rules factory needs a valid id.", nameof(id));
        if (implementation == null || implementation.IsAbstract || implementation.IsInterface || !typeof(IPNGroundShapeRules).IsAssignableFrom(implementation)) throw new ArgumentException("A rules factory implementation is a concrete IPNGroundShapeRules.", nameof(implementation));
        Id = id; ImplementationType = implementation; this.create = create ?? throw new ArgumentNullException(nameof(create)); Description = description ?? "";
    }
    public IPNGroundShapeRules Create(JObject parameters)
    {
        var made = create((JObject)(parameters ?? new JObject()).DeepClone()) ?? throw new InvalidOperationException("Rules factory " + Id + " made nothing.");
        if (made.GetType() != ImplementationType) throw new InvalidOperationException("Rules factory " + Id + " made a " + made.GetType().FullName + ", not its " + ImplementationType.FullName + ".");
        if (made.Neighbours != 8 && made.Neighbours != 24) throw new FormatException("Rules look at 8 or 24 neighbours.");
        return made;
    }
}

public sealed class PNGroundShapeRulesDefinition : EveIIdentified
{
    public EveId Id { get; }
    public EveId FactoryId { get; }
    public string Description { get; }
    private readonly JObject parameters;
    public JObject Parameters => (JObject)parameters.DeepClone();
    // Shared and immutable: rules are pure, so one instance serves every world. Always the guarded view (PNGuardedGroundRules) of the factory's instance: the engine never calls mod rules directly.
    [JsonIgnore] public IPNGroundShapeRules Rules { get; }
    public PNGroundShapeRulesDefinition(EveId id, PNGroundShapeRulesFactoryDefinition factory, JObject parameters, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new FormatException("Ground shape rules need a valid id.");
        if (factory == null) throw new ArgumentNullException(nameof(factory));
        Id = id; FactoryId = factory.Id; Description = description ?? ""; this.parameters = (JObject)(parameters ?? new JObject()).DeepClone();
        try { Rules = PNGuardedGroundRules.Wrap(id, factory.Create(this.parameters)); }
        catch (FormatException error) { throw new FormatException("Rules " + id + ": " + error.Message); }
        catch (Exception error) when (!(error is OutOfMemoryException)) { throw new FormatException("Rules " + id + ": its implementation " + factory.Implementation + " failed: " + error.Message); }
    }
}

// The engine's view of one rules instance (4.3). What the rules declare (Neighbours, Shapes, FillShapes) is read ONCE, here, and checked, so a faulty declaration refuses the definition at content load.
// At run time (building a map, auto-shaping) an exception, or an answer outside what was declared, never leaves the guard: that cell takes the full square (a fill leaves the cell empty) and the rules
// are reported once (PNGroundModWarnings). The guard cannot detect rules that are not pure: that stays the author's contract.
public class PNGuardedGroundRules : IPNGroundShapeRules
{
    public const int MaxShapes = 1024;
    protected readonly IPNGroundShapeRules inner;
    public EveId Id { get; }
    public int Neighbours { get; }
    public IReadOnlyCollection<EveId> Shapes { get; }
    private readonly HashSet<EveId> declared;
    private bool warned;

    protected PNGuardedGroundRules(EveId id, IPNGroundShapeRules rules)
    {
        Id = id; inner = rules; Neighbours = rules.Neighbours;
        Shapes = Declared(rules.Shapes, "Shapes"); declared = new HashSet<EveId>(Shapes);
    }
    public static PNGuardedGroundRules Wrap(EveId id, IPNGroundShapeRules rules) => rules is IPNGroundFillRules ? new PNGuardedGroundFillRules(id, rules) : new PNGuardedGroundRules(id, rules);

    protected EveId[] Declared(IReadOnlyCollection<EveId> shapes, string what)
    {
        if (shapes == null) throw new FormatException(what + " is missing.");
        var list = shapes.ToArray();
        if (list.Length > MaxShapes || list.Any(s => !s.IsValid)) throw new FormatException(what + " lists at most " + MaxShapes + " valid shape ids.");
        return list.Distinct().ToArray();
    }

    public PNGroundRuleResult Evaluate(in PNGroundRuleInput input)
    {
        try
        {
            var answer = inner.Evaluate(input);
            if (declared.Contains(answer.Shape)) return answer;
            Fault("answered " + (answer.Shape.IsValid ? answer.Shape.ToString() : "no shape") + ", which it does not list in Shapes", input);
        }
        catch (Exception error) when (!(error is OutOfMemoryException)) { Fault("threw " + error.GetType().Name + ": " + error.Message, input); }
        return new PNGroundRuleResult(PNGridIds.SquareShape);
    }

    protected void Fault(string what, in PNGroundRuleInput input)
    {
        if (warned) return;
        warned = true;
        PNGroundModWarnings.Warn("Ground rules " + Id + " (" + inner.GetType().FullName + ") " + what + " at ground cell (" + input.Gx + "," + input.Gz + ") layer " + input.Layer + ". Such cells take the full square.");
    }
}

public sealed class PNGuardedGroundFillRules : PNGuardedGroundRules, IPNGroundFillRules
{
    public IReadOnlyCollection<EveId> FillShapes { get; }
    internal PNGuardedGroundFillRules(EveId id, IPNGroundShapeRules rules) : base(id, rules)
    {
        FillShapes = Declared(((IPNGroundFillRules)rules).FillShapes, "FillShapes");
        if (FillShapes.Any(s => !Shapes.Contains(s))) throw new FormatException("Every fill shape is also listed in Shapes.");
    }
    public bool TryFill(in PNGroundRuleInput input, out PNGroundRuleResult result)
    {
        try
        {
            if (!((IPNGroundFillRules)inner).TryFill(input, out result)) { result = default; return false; }
            if (FillShapes.Contains(result.Shape)) return true;
            Fault("filled with a shape it does not list in FillShapes", input);
        }
        catch (Exception error) when (!(error is OutOfMemoryException)) { Fault("threw " + error.GetType().Name + " while filling: " + error.Message, input); }
        result = default; return false;
    }
}

// Where a mod fault the engine absorbed is reported. The default writes to the Unity console (standard error outside Unity); a check may listen instead.
public static class PNGroundModWarnings
{
    public static Action<string> Sink;
    public static void Warn(string message)
    {
        if (Sink != null) { Sink(message); return; }
#if UNITY_5_3_OR_NEWER
        UnityEngine.Debug.LogWarning(message);
#else
        Console.Error.WriteLine(message);
#endif
    }
}

// The built-in rules (`project_n:shape_rules_table`): rows of neighbour masks, the first matching row wins; no row matches -> `default` (absent: the square).
//   params: { "neighbours": 8 | 24, "table": [ { "mask": "...", "shape": id, "variant": n (optional) } ], "default": id (optional), "fill": [ rows like table's ] (optional) }
//   `fill` rows are read at an EMPTY cell next to the material (IPNGroundFillRules): the first match puts the material there with that shape (the inner corners); no match leaves the cell empty.
//   A mask has one character per window cell, north row first, west to east (`/` and spaces are ignored): `x` the cell itself (the middle), `?` anything, `1` the same material, `0` not the same
//   (another material or empty), `e` empty, `o` another material.
public sealed class PNGroundRulesTable : IPNGroundShapeRules, IPNGroundFillRules
{
    public static readonly EveId FactoryId = EveId.Parse("project_n:shape_rules_table");
    public const int MaxRows = 256;
    private readonly int window;
    private readonly (string mask, EveId shape, int variant)[] rows, fills;
    private readonly EveId fallback;
    public int Neighbours { get; }
    public IReadOnlyCollection<EveId> Shapes { get; }
    public IReadOnlyCollection<EveId> FillShapes { get; private set; }

    public PNGroundRulesTable(JObject parameters)
    {
        foreach (var p in parameters.Properties()) if (p.Name != "neighbours" && p.Name != "table" && p.Name != "default" && p.Name != "fill") throw new FormatException("Unknown rules table field " + p.Name + ".");
        if (parameters["neighbours"]?.Type != JTokenType.Integer || ((int)parameters["neighbours"] != 8 && (int)parameters["neighbours"] != 24)) throw new FormatException("neighbours is 8 or 24.");
        Neighbours = (int)parameters["neighbours"]; window = Neighbours == 8 ? 3 : 5;
        var table = parameters["table"] as JArray ?? throw new FormatException("table is an array of rows.");
        if (table.Count < 1 || table.Count > MaxRows) throw new FormatException("A table has 1 to " + MaxRows + " rows.");
        rows = Rows(table);
        if (parameters["fill"] != null)
        {
            var fill = parameters["fill"] as JArray ?? throw new FormatException("fill is an array of rows.");
            if (fill.Count > MaxRows) throw new FormatException("fill has at most " + MaxRows + " rows.");
            fills = Rows(fill);
        }
        else fills = new (string, EveId, int)[0];
        FillShapes = fills.Select(r => r.shape).Distinct().ToArray();
        if (parameters["default"] != null)
        {
            if (parameters["default"].Type != JTokenType.String || !EveId.TryParse((string)parameters["default"], out fallback)) throw new FormatException("default names a shape id.");
        }
        else fallback = EveId.Parse(PNGroundShape.SquareId);
        Shapes = rows.Concat(fills).Select(r => r.shape).Append(fallback).Distinct().ToArray();
    }

    private (string mask, EveId shape, int variant)[] Rows(JArray table)
    {
        var list = new List<(string, EveId, int)>();
        foreach (var token in table)
        {
            var row = token as JObject ?? throw new FormatException("A table row is an object.");
            foreach (var p in row.Properties()) if (p.Name != "mask" && p.Name != "shape" && p.Name != "variant") throw new FormatException("Unknown table row field " + p.Name + ".");
            if (row["mask"]?.Type != JTokenType.String || row["shape"]?.Type != JTokenType.String) throw new FormatException("A table row needs a mask and a shape.");
            string mask = new string(((string)row["mask"]).Where(c => c != '/' && c != ' ').ToArray());
            if (mask.Length != window * window) throw new FormatException("Mask \"" + row["mask"] + "\" has " + mask.Length + " cells, not " + window * window + ".");
            if (mask[mask.Length / 2] != 'x') throw new FormatException("Mask \"" + row["mask"] + "\" has the cell itself (x) in the middle.");
            for (int i = 0; i < mask.Length; i++) if (i != mask.Length / 2 && "?10eo".IndexOf(mask[i]) < 0) throw new FormatException("Mask \"" + row["mask"] + "\" uses only ? 1 0 e o around the x.");
            if (!EveId.TryParse((string)row["shape"], out var shape)) throw new FormatException("A table row names a shape id.");
            int variant = -1;
            if (row["variant"] != null)
            {
                if (row["variant"].Type != JTokenType.Integer || (long)row["variant"] < 0 || (long)row["variant"] >= PNGroundLimits.MaxVariants) throw new FormatException("A row variant is 0 to " + (PNGroundLimits.MaxVariants - 1) + ".");
                variant = (int)row["variant"];
            }
            list.Add((mask, shape, variant));
        }
        return list.ToArray();
    }

    public PNGroundRuleResult Evaluate(in PNGroundRuleInput input) => Match(rows, input, out var found) ? found : new PNGroundRuleResult(fallback);

    public bool TryFill(in PNGroundRuleInput input, out PNGroundRuleResult result) => Match(fills, input, out result);

    private bool Match((string mask, EveId shape, int variant)[] list, in PNGroundRuleInput input, out PNGroundRuleResult result)
    {
        if (input.Window != window) throw new ArgumentException("These rules read a " + window + " x " + window + " window.");
        foreach (var row in list)
        {
            bool match = true;
            for (int i = 0; i < row.mask.Length && match; i++)
            {
                byte code = input.Index(i);
                switch (row.mask[i])
                {
                    case '1': match = code == PNGroundRuleInput.Same; break;
                    case '0': match = code != PNGroundRuleInput.Same; break;
                    case 'e': match = code == PNGroundRuleInput.Empty; break;
                    case 'o': match = code == PNGroundRuleInput.Other; break;
                }
            }
            if (match) { result = new PNGroundRuleResult(row.shape, row.variant); return true; }
        }
        result = default; return false;
    }
}

// ---- inks (4.4 look.ink) ----

// The numbers of one ink preset for the ground bake: the fields of PNInkBake.Preset (defaults: its Strong preset) and `scale`, which adapts stroke widths to the ground texel density (GS4 tunes it).
// The numbers of an ink look (PNInkBake.Preset plus `scale`), shared by ground inks and placeable inks (Docs/PlaceablePlan.md 3.15, PL4b): both registries take the same JSON so they can be merged
// into one later (plan 10.5). `kind` names the registry in messages.
public abstract class PNInkNumbersDefinition : EveIIdentified
{
    public static readonly string[] Numbers = { "paper", "paperScale", "outline", "sketch", "drawn", "dryInk", "hatch", "hatchCoverage", "pigment", "wobble", "loose", "dryFiber", "scale" };
    private static readonly double[] Defaults = { .025, 3, .55, .12, 1, .9, .8, 1, .30, .7, .32, .12, 1 };
    public EveId Id { get; }
    public string Description { get; }
    private readonly double[] values;
    public double Value(string name) { int i = Array.IndexOf(Numbers, name); if (i < 0) throw new ArgumentException("Unknown ink number " + name); return values[i]; }
    public IReadOnlyList<double> Values => values;
    public byte InkRed { get; }
    public byte InkGreen { get; }
    public byte InkBlue { get; }
    public byte InkAlpha { get; }

    protected PNInkNumbersDefinition(EveId id, JObject json, string kind)
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new FormatException("A " + kind + " needs a valid id.");
        Id = id; values = (double[])Defaults.Clone();
        json = json ?? new JObject();
        foreach (var p in json.Properties())
        {
            if (p.Name == "id" || p.Name == "description" || p.Name == "color") continue;
            int i = Array.IndexOf(Numbers, p.Name);
            if (i < 0) throw new FormatException("Unknown " + kind + " field " + p.Name + ".");
            if (p.Value.Type != JTokenType.Integer && p.Value.Type != JTokenType.Float) throw new FormatException("Ink " + p.Name + " is a number.");
            double v = (double)p.Value;
            bool scaleLike = p.Name == "paperScale" || p.Name == "scale";
            if (double.IsNaN(v) || double.IsInfinity(v) || (scaleLike ? v <= 0 || v > 64 : v < 0 || v > 4)) throw new FormatException("Ink " + p.Name + " is " + (scaleLike ? "above 0 and at most 64" : "0 to 4") + ".");
            values[i] = v;
        }
        Description = json["description"] == null ? "" : json["description"].Type == JTokenType.String ? (string)json["description"] : throw new FormatException("An ink description is a string.");
        if (Description.Length > PNGroundDefinition.MaxDescription) throw new FormatException("An ink description is at most " + PNGroundDefinition.MaxDescription + " characters.");
        var color = json["color"] == null ? "#291f33" : json["color"].Type == JTokenType.String ? (string)json["color"] : throw new FormatException("An ink color is a string.");
        var rgba = PNGroundColor.Parse(color, "ink color");
        InkRed = rgba[0]; InkGreen = rgba[1]; InkBlue = rgba[2]; InkAlpha = rgba[3];
    }
}

public sealed class PNGroundInkDefinition : PNInkNumbersDefinition
{
    public PNGroundInkDefinition(EveId id, JObject json) : base(id, json, "ground ink") { }
}

// An ink of placeable pictures (registry `placeableInks`, JSON field of the same name). A look names one in `ink`; without the field it uses PNPlaceableLook.DefaultInk, with `null` it has none.
public sealed class PNPlaceableInkDefinition : PNInkNumbersDefinition
{
    public PNPlaceableInkDefinition(EveId id, JObject json) : base(id, json, "placeable ink") { }
}

public static class PNGroundColor
{
    // "#rrggbb" or "#rrggbbaa".
    public static byte[] Parse(string text, string what)
    {
        if (text == null || (text.Length != 7 && text.Length != 9) || text[0] != '#' || !text.Skip(1).All(Uri.IsHexDigit)) throw new FormatException("A " + what + " is #rrggbb or #rrggbbaa.");
        byte Part(int at) => Convert.ToByte(text.Substring(at, 2), 16);
        return new[] { Part(1), Part(3), Part(5), text.Length == 9 ? Part(7) : (byte)255 };
    }
    public static string Format(byte r, byte g, byte b, byte a = 255) => "#" + r.ToString("x2") + g.ToString("x2") + b.ToString("x2") + (a == 255 ? "" : a.ToString("x2"));
}
