using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: The shared placement rules (Docs/PlaceablePlan.md, stage PL1). One check decides whether a placeable may go down, for the host, the map tool, the generator steps and (later) the client's preview:
//     PNGridPlacements.Check. A placeable stands on one of four fixed TIERS (floor: a rug; stand: a table, a chest, a wall; top: a cup on a table; hang: a picture on a wall face), and the four tiers of a cell
//     are independent. Things and ground materials PROVIDE placement tags (a table gives `project_n:surface_top` over its footprint, a wall gives `project_n:hang_face` on its outer faces, soil gives
//     `project_n:soil`); a placeable REQUIRES conditions, each a registered rule with arguments (`project_n:under_tag`, `project_n:face_tag`, ...). Only one level of support exists: only a standing thing
//     provides a top or faces. A placeable without `requires` keeps the old rule (buildable ground) on the floor and stand tiers. Rules are pure and called through a guard (PNGuardedPlacementRule): a mod
//     rule that throws refuses the placement and is reported once. A refusal is a public reason code (`project_n:refusal.*`, also the text key) plus an English detail.
// VI: Luật đặt chung (PL1). Một hàm kiểm duy nhất cho máy chủ, công cụ map, bước sinh và hình xem trước. Bốn tầng cố định (sàn, đứng, mặt trên, treo) độc lập trên một ô. Vật và nền CUNG CẤP nhãn; vật ĐÒI HỎI
//     điều kiện, mỗi điều kiện là một luật đăng ký kèm tham số. Chỉ một mức dựa vào. Luật thuần, gọi qua lớp bảo vệ. Lý do từ chối là mã công khai cộng chi tiết.
public enum PNPlaceTier : byte { Floor = 0, Stand = 1, Top = 2, Hang = 3 }

public enum PNProvideAt : byte { Footprint = 0, Top = 1, Faces = 2 }

// PL3: what happens to a thing that lost what holds it: broken as usual (its logic runs, its loot drops, a chest spills) or taken away without anything.
public enum PNDislodge : byte { Drop = 0, Vanish = 1 }

public static class PNPlacementLimits
{
    // Tags a thing or a ground provides; conditions a thing requires; the widest `project_n:near_tag` radius in metres.
    public const int MaxProvides = 16, MaxRequires = 8, MaxText = 128, MaxDescription = 256, MaxArgsChars = 1024;
    public const double MaxNearMetres = 8;
    // PL2: a small thing's circle radius and box sides, and how far a top `area` reaches from the footprint centre, in metres.
    public const double MaxSmallRadius = 1, MaxSmallSide = 2, MaxAreaMetres = 8;
    public static string TierName(PNPlaceTier tier) => tier == PNPlaceTier.Floor ? "floor" : tier == PNPlaceTier.Top ? "top" : tier == PNPlaceTier.Hang ? "hang" : "stand";
    public static bool TryTier(string text, out PNPlaceTier tier)
    {
        switch (text)
        {
            case "floor": tier = PNPlaceTier.Floor; return true;
            case "stand": tier = PNPlaceTier.Stand; return true;
            case "top": tier = PNPlaceTier.Top; return true;
            case "hang": tier = PNPlaceTier.Hang; return true;
            default: tier = PNPlaceTier.Stand; return false;
        }
    }
    // Direction d faces Unity yaw d * 90: 0 +Z, 1 +X, 2 -Z, 3 -X. A hanging thing with direction d hangs on face d of its cells.
    public static int FaceDx(int face) => face == 1 ? 1 : face == 3 ? -1 : 0;
    public static int FaceDz(int face) => face == 0 ? 1 : face == 2 ? -1 : 0;
}

// The public reason codes of a refused placement. Each is also the localisation key of its text (Docs/PlaceablePlan.md 3.13). A mod rule returns its own code.
public static class PNPlacementReasons
{
    public const string NoPlaceable = "project_n:refusal.no_placeable", Direction = "project_n:refusal.direction", WorldFull = "project_n:refusal.world_full", Outside = "project_n:refusal.outside",
        Solid = "project_n:refusal.solid", Taken = "project_n:refusal.taken", Ground = "project_n:refusal.ground", Height = "project_n:refusal.height", Body = "project_n:refusal.body",
        NeedsGround = "project_n:refusal.needs_ground", NeedsTop = "project_n:refusal.needs_top", NeedsFace = "project_n:refusal.needs_face", NeedsNear = "project_n:refusal.needs_near",
        RuleFailed = "project_n:refusal.rule_failed", NoRules = "project_n:refusal.no_rules", Busy = "project_n:refusal.busy", Key = "project_n:refusal.key";
}

// The answer of a placement check: Ok, or a reason code with an English detail for logs and tools.
public readonly struct PNPlacementCheck
{
    public readonly string Code;
    public readonly string Detail;
    public bool Ok => Code == null;
    public PNPlacementCheck(string code, string detail) { Code = code; Detail = detail ?? code; }
    public static PNPlacementCheck Pass => default;
    public override string ToString() => Ok ? "ok" : Code + " (" + Detail + ")";
}

// A placement tag (registry `placementTags`): vocabulary that things and grounds provide and rules ask for. Registered in code or JSON (`placementTags`), like work types.
public sealed class PNPlacementTagDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Description { get; }
    public PNPlacementTagDefinition(EveId id, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNPlacementLimits.MaxText) throw new ArgumentException("A placement tag needs a valid id of at most " + PNPlacementLimits.MaxText + " characters.", nameof(id));
        if (description != null && description.Length > PNPlacementLimits.MaxDescription) throw new ArgumentException("A placement tag description is at most " + PNPlacementLimits.MaxDescription + " characters.", nameof(description));
        Id = id; Description = description ?? "";
    }
}

public static class PNPlacementTagIds
{
    public static readonly EveId SurfaceTop = EveId.Parse("project_n:surface_top");
    public static readonly EveId HangFace = EveId.Parse("project_n:hang_face");
    public static readonly EveId Soil = EveId.Parse("project_n:soil");
}

// One `provides` entry of a placeable: a tag over its footprint (read by `project_n:near_tag`), as a top surface (a standing thing only) or on its outer faces (a standing thing only).
// PL2: a top may name an `area`, a rectangle in metres from the footprint centre before turning (x0, z0, x1, z1); it turns with the thing and is cut to the footprint. Null = the whole footprint.
public sealed class PNPlacementProvide
{
    public EveId Tag { get; }
    public PNProvideAt At { get; }
    public (double X0, double Z0, double X1, double Z1)? Area { get; }
    public PNPlacementProvide(EveId tag, PNProvideAt at, (double X0, double Z0, double X1, double Z1)? area = null) { Tag = tag; At = at; Area = area; }
}

// PL2: the size of a small thing (`small` of the payload): a circle of `radius` metres, or a box of `width` x `depth` metres (unturned; a quarter turn swaps the sides).
public sealed class PNSmallSize
{
    public bool Circle { get; }
    public double Radius { get; }
    public double Width { get; }
    public double Depth { get; }
    public PNSmallSize(JToken token)
    {
        if (!(token is JObject obj) || obj.Count != 1) throw new FormatException("placeable small is {\"circle\": radius} or {\"box\": [width, depth]} in metres.");
        if (obj["circle"] != null)
        {
            Circle = true; Radius = Metres(obj["circle"], PNPlacementLimits.MaxSmallRadius, "small circle radius"); Width = Depth = Radius * 2;
        }
        else if (obj["box"] is JArray box && box.Count == 2)
        {
            Width = Metres(box[0], PNPlacementLimits.MaxSmallSide, "small box width"); Depth = Metres(box[1], PNPlacementLimits.MaxSmallSide, "small box depth");
        }
        else throw new FormatException("placeable small is {\"circle\": radius} or {\"box\": [width, depth]} in metres.");
    }
    private static double Metres(JToken token, double max, string name)
    {
        if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)) throw new FormatException("placeable " + name + " is a number of metres.");
        double value = token.Value<double>();
        if (!(value > 0) || value > max) throw new FormatException("placeable " + name + " is above 0 and at most " + max + " metres.");
        return value;
    }
    public JToken ToJson() => Circle ? new JObject { ["circle"] = Radius } : new JObject { ["box"] = new JArray(Width, Depth) };
}

// PL2: where a small thing lies. Positions are FINE ticks of the ground lattice (256 to a 2 m ground cell, about 0.8 cm), counted from the world's corner: that is what saves, maps and the channel carry.
// The checks work in units of 1 / (2 * GroundFactor) tick, so a navigation cell is exactly 2 * 256 units in every world (cell i spans [512 i, 512 (i + 1))) and half sizes stay whole numbers.
// A shape is a circle (H the radius) or a box (Hx, Hz the half sides) around (X, Z). Overlaps are strict: things may touch.
public readonly struct PNPlacementShape
{
    public readonly long X, Z, Hx, Hz;
    public readonly bool Circle;
    public PNPlacementShape(long x, long z, long hx, long hz, bool circle) { X = x; Z = z; Hx = hx; Hz = hz; Circle = circle; }
    public long X0 => X - Hx;
    public long X1 => X + Hx;
    public long Z0 => Z - Hz;
    public long Z1 => Z + Hz;
}

public static class PNPlacementFine
{
    public const int Lattice = PNGroundLimits.Lattice;
    // One navigation cell, in units.
    public const long CellUnits = 2L * Lattice;
    // The tick nearest a position in metres from the world's corner (the same lattice as the ground).
    public static int Ticks(double metres) => (int)Math.Floor(metres / PNGridWorldLimits.GroundMeters * Lattice);
    public static double Metres(int ticks) => ticks * (double)PNGridWorldLimits.GroundMeters / Lattice;
    // The tick at the centre of a cell (rounded down where a cell is not a whole number of ticks).
    public static int CellCentre(int cell, int groundFactor) => (int)(((2L * cell + 1) * Lattice) / (2L * groundFactor));
    public static long Units(int ticks, int groundFactor) => 2L * groundFactor * ticks;
    private static long SizeTicks(double metres) => Math.Max(1, (long)Math.Round(metres / PNGridWorldLimits.GroundMeters * Lattice, MidpointRounding.AwayFromZero));
    public static PNPlacementShape Shape(PNSmallSize size, int px, int pz, int direction, int groundFactor)
    {
        long x = Units(px, groundFactor), z = Units(pz, groundFactor);
        if (size.Circle) { long r = 2L * groundFactor * SizeTicks(size.Radius); return new PNPlacementShape(x, z, r, r, true); }
        long w = groundFactor * SizeTicks(size.Width), d = groundFactor * SizeTicks(size.Depth);
        return (direction & 1) == 1 ? new PNPlacementShape(x, z, d, w, false) : new PNPlacementShape(x, z, w, d, false);
    }
    // The cells a shape's bounds overlap.
    public static PNGridRegion Cells(in PNPlacementShape s) => new PNGridRegion((int)FloorDiv(s.X0, CellUnits), (int)FloorDiv(s.Z0, CellUnits), (int)(CeilDiv(s.X1, CellUnits) - 1), (int)(CeilDiv(s.Z1, CellUnits) - 1));
    public static (long X0, long Z0, long X1, long Z1) CellRect(int x, int z) => (x * CellUnits, z * CellUnits, (x + 1) * CellUnits, (z + 1) * CellUnits);
    public static (long X0, long Z0, long X1, long Z1) RegionRect(PNGridRegion r) => (r.X0 * CellUnits, r.Z0 * CellUnits, (r.X1 + 1) * CellUnits, (r.Z1 + 1) * CellUnits);
    public static bool OverlapsRect(in PNPlacementShape s, (long X0, long Z0, long X1, long Z1) r)
    {
        if (s.X1 <= r.X0 || s.X0 >= r.X1 || s.Z1 <= r.Z0 || s.Z0 >= r.Z1) return false;
        if (!s.Circle) return true;
        long nx = Math.Max(r.X0, Math.Min(s.X, r.X1)), nz = Math.Max(r.Z0, Math.Min(s.Z, r.Z1)), dx = s.X - nx, dz = s.Z - nz;
        return dx * dx + dz * dz < s.Hx * s.Hx;
    }
    public static bool Overlaps(in PNPlacementShape a, in PNPlacementShape b)
    {
        if (a.Circle && b.Circle) { long dx = a.X - b.X, dz = a.Z - b.Z, r = a.Hx + b.Hx; return dx * dx + dz * dz < r * r; }
        if (a.Circle) return OverlapsRect(a, (b.X0, b.Z0, b.X1, b.Z1));
        return OverlapsRect(b, (a.X0, a.Z0, a.X1, a.Z1));
    }
    // The whole shape lies inside the rectangle (edges may touch).
    public static bool Inside(in PNPlacementShape s, (long X0, long Z0, long X1, long Z1) r) => s.X0 >= r.X0 && s.X1 <= r.X1 && s.Z0 >= r.Z0 && s.Z1 <= r.Z1;
    public static bool Contains(in PNPlacementShape s, long x, long z)
    {
        if (x < s.X0 || x > s.X1 || z < s.Z0 || z > s.Z1) return false;
        if (!s.Circle) return true;
        long dx = x - s.X, dz = z - s.Z; return dx * dx + dz * dz <= s.Hx * s.Hx;
    }
    // A top's rectangle: the footprint, or the provide's area turned with the thing and cut to the footprint; null when nothing is left.
    public static (long X0, long Z0, long X1, long Z1)? TopRect(PNGridRegion footprint, int direction, PNPlacementProvide provide, int groundFactor)
    {
        var foot = RegionRect(footprint);
        if (provide.Area == null) return foot;
        var a = provide.Area.Value; long cx = (foot.X0 + foot.X1) / 2, cz = (foot.Z0 + foot.Z1) / 2;
        var (ax, az) = Turn(a.X0, a.Z0, direction); var (bx, bz) = Turn(a.X1, a.Z1, direction);
        long x0 = Math.Max(foot.X0, cx + MetreUnits(Math.Min(ax, bx), groundFactor)), x1 = Math.Min(foot.X1, cx + MetreUnits(Math.Max(ax, bx), groundFactor));
        long z0 = Math.Max(foot.Z0, cz + MetreUnits(Math.Min(az, bz), groundFactor)), z1 = Math.Min(foot.Z1, cz + MetreUnits(Math.Max(az, bz), groundFactor));
        return x0 < x1 && z0 < z1 ? (x0, z0, x1, z1) : ((long, long, long, long)?)null;
    }
    // A quarter turn per direction, the same way PNPlacementOrigin.Turn turns cells: 1 takes (x, z) to (z, -x).
    private static (double X, double Z) Turn(double x, double z, int direction)
        => direction == 1 ? (z, -x) : direction == 2 ? (-x, -z) : direction == 3 ? (-z, x) : (x, z);
    private static long MetreUnits(double metres, int groundFactor) => (long)Math.Round(metres / PNGridWorldLimits.GroundMeters * Lattice * 2 * groundFactor, MidpointRounding.AwayFromZero);
    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    private static long CeilDiv(long a, long b) => -FloorDiv(-a, b);
}

// One `requires` entry: a registered rule and its arguments (the entry without "rule"). The arguments are shared and must not be changed by a rule.
public sealed class PNPlacementRequire
{
    public EveId Rule { get; }
    [JsonIgnore] public JObject Args { get; }
    public PNPlacementRequire(EveId rule, JObject args) { Rule = rule; Args = args ?? new JObject(); }
}

// What a rule may read: the cells and the derived indexes of the placed things. Read only.
public interface IPNPlacementView
{
    PNGridWorldData Data { get; }
    // The ground at the cell takes things (the world's buildable flag of the ground, today: walkable).
    bool Buildable(int x, int z);
    bool GroundHas(int x, int z, EveId tag);
    // A standing thing whose footprint covers the cell provides the tag as its top.
    bool TopHas(int x, int z, EveId tag);
    // A standing thing provides the tag on face `face` (0..3) of the cell.
    bool FaceHas(int x, int z, int face, EveId tag);
    // A thing that provides the tag over its footprint lies within `metres` of the cells (edge to edge).
    bool NearHas(PNGridRegion cells, double metres, EveId tag);
    // PL2: one standing thing's top area that provides the tag holds the whole small shape.
    bool TopHolds(in PNPlacementShape shape, EveId tag);
}

public readonly struct PNPlacementQuery
{
    public readonly PNPlaceableDefinition Definition;
    public readonly PNPlaceTier Tier;
    // The footprint after turning.
    public readonly PNGridRegion Cells;
    public readonly int Direction;
    public readonly IPNPlacementView View;
    // PL2: a small thing has its shape (in fine units, PNPlacementFine); Cells are then the cells its bounds overlap.
    public readonly bool IsSmall;
    public readonly PNPlacementShape Shape;
    public PNPlacementQuery(PNPlaceableDefinition definition, PNGridRegion cells, int direction, IPNPlacementView view)
    { Definition = definition; Tier = definition.Settings.Tier; Cells = cells; Direction = direction; View = view; IsSmall = false; Shape = default; }
    public PNPlacementQuery(PNPlaceableDefinition definition, in PNPlacementShape shape, int direction, IPNPlacementView view)
    { Definition = definition; Tier = definition.Settings.Tier; Cells = PNPlacementFine.Cells(shape); Direction = direction; View = view; IsSmall = true; Shape = shape; }
}

// A placement rule (registry `placementRules`, registered in code). Validate checks the arguments of one `requires` entry at content load (throw FormatException; tags through `references`).
// Check returns null when the placement may go ahead, else a public reason code. Pure: the same query and arguments give the same answer, no state, no side effects; that is the author's contract.
public interface IPNPlacementRule
{
    void Validate(JObject args, PNContentReferenceContext references);
    string Check(in PNPlacementQuery query, JObject args);
}

public sealed class PNPlacementRuleDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Implementation => ImplementationType.FullName;
    [JsonIgnore] public Type ImplementationType { get; }
    public string Description { get; }
    // Shared: rules are pure, so one instance serves every world. Always the guarded view.
    [JsonIgnore] public IPNPlacementRule Rule { get; }
    public PNPlacementRuleDefinition(EveId id, Type implementation, Func<IPNPlacementRule> create, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNPlacementLimits.MaxText) throw new ArgumentException("A placement rule needs a valid id.", nameof(id));
        if (implementation == null || implementation.IsAbstract || implementation.IsInterface || !typeof(IPNPlacementRule).IsAssignableFrom(implementation)) throw new ArgumentException("A placement rule implementation is a concrete IPNPlacementRule.", nameof(implementation));
        if (create == null) throw new ArgumentNullException(nameof(create));
        if (description != null && description.Length > PNPlacementLimits.MaxDescription) throw new ArgumentException("A placement rule description is at most " + PNPlacementLimits.MaxDescription + " characters.", nameof(description));
        var made = create() ?? throw new InvalidOperationException("Placement rule " + id + " made nothing.");
        if (made.GetType() != implementation) throw new InvalidOperationException("Placement rule " + id + " made a " + made.GetType().FullName + ", not its " + implementation.FullName + ".");
        Id = id; ImplementationType = implementation; Description = description ?? ""; Rule = new PNGuardedPlacementRule(id, made);
    }
}

// The engine's view of a rule: at run time an exception, or an answer that is not a valid id, never leaves the guard; the placement is refused (rule_failed) and the rule is reported once.
public sealed class PNGuardedPlacementRule : IPNPlacementRule
{
    private readonly IPNPlacementRule inner;
    private bool warned;
    public EveId Id { get; }
    internal PNGuardedPlacementRule(EveId id, IPNPlacementRule rule) { Id = id; inner = rule; }
    public void Validate(JObject args, PNContentReferenceContext references)
    {
        try { inner.Validate(args, references); }
        catch (FormatException) { throw; }
        catch (Exception error) when (!(error is OutOfMemoryException)) { throw new FormatException("Placement rule " + Id + " failed to read its arguments: " + error.Message); }
    }
    public string Check(in PNPlacementQuery query, JObject args)
    {
        try
        {
            var answer = inner.Check(query, args);
            if (answer == null || EveId.TryParse(answer, out _)) return answer;
            Fault("answered '" + answer + "', which is not a reason id");
        }
        catch (Exception error) when (!(error is OutOfMemoryException)) { Fault("threw " + error.GetType().Name + ": " + error.Message); }
        return PNPlacementReasons.RuleFailed;
    }
    private void Fault(string what)
    {
        if (warned) return;
        warned = true;
        PNGroundModWarnings.Warn("Placement rule " + Id + " (" + inner.GetType().FullName + ") " + what + ". Such placements are refused.");
    }
}

// What a placement list needs from the registry: the rules by id and the tags a ground provides (by palette id). A list without it knows only the default rule (buildable ground).
public sealed class PNPlacementContent
{
    private readonly Func<EveId, IPNPlacementRule> rules;
    private readonly Func<string, IReadOnlyList<EveId>> groundTags;
    private readonly Func<EveId, PNPlaceableDefinition> things;
    // `things` finds a placeable by its id (what a thing `becomes`); without it nothing becomes anything.
    public PNPlacementContent(Func<EveId, IPNPlacementRule> rules, Func<string, IReadOnlyList<EveId>> groundTags, Func<EveId, PNPlaceableDefinition> things = null)
    {
        this.things = things;
        this.rules = rules ?? throw new ArgumentNullException(nameof(rules)); this.groundTags = groundTags ?? throw new ArgumentNullException(nameof(groundTags));
    }
    public IPNPlacementRule Rule(EveId id) => rules(id);
    public PNPlaceableDefinition Thing(EveId id) => things?.Invoke(id);
    public IReadOnlyList<EveId> GroundTags(string ground) => groundTags(ground) ?? Array.Empty<EveId>();
    public static PNPlacementContent From(EveRegistryHub hub)
    {
        if (hub == null) throw new ArgumentNullException(nameof(hub));
        var ruleRegistry = hub.PlacementRules(); var grounds = hub.Grounds();
        // A rule is found by its id or its `base:` alias; an override a mod selected for a base rule is the one used (GetEffective).
        return new PNPlacementContent(id => ruleRegistry.TryGet(id, out _) ? ruleRegistry.GetEffective(ruleRegistry.ResolveIdentity(id)).Rule : null,
            ground => EveId.TryParse(ground, out var id) && grounds.TryGet(id, out var definition) ? definition.Provides : null,
            id => hub.Instances().TryGet(id, out _) ? hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(id) : null);
    }
}

// Where a footprint goes for a pointer (Docs/PlaceablePlan.md 0.19): by default the footprint's centre is under the pointer (an even side takes the placement whose centre is nearest); a definition may name
// its own origin cell (`origin`, in unturned footprint cells), which turns with the direction. Saves and the wire keep the lowest cell and the direction; this only turns a pointer into that cell.
public static class PNPlacementOrigin
{
    public static (int W, int D) Cells(PNPlaceableSettings settings, int direction)
        => (direction & 1) == 1 ? (settings.Depth, settings.Width) : (settings.Width, settings.Depth);

    // The turned position of unturned footprint cell (u, v) for direction 0..3 (a quarter turn each, clockwise seen from above, like Unity yaw).
    public static (int X, int Z) Turn(int u, int v, int width, int depth, int direction)
    {
        switch (direction & 3)
        {
            case 1: return (v, width - 1 - u);
            case 2: return (width - 1 - u, depth - 1 - v);
            case 3: return (depth - 1 - v, u);
            default: return (u, v);
        }
    }

    // The lowest cell for a pointer at (x, z) metres in the world's own frame.
    public static (int X, int Z) Corner(PNPlaceableSettings settings, int direction, float cellSize, double x, double z)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        if (!(cellSize > 0)) throw new ArgumentOutOfRangeException(nameof(cellSize));
        var (w, d) = Cells(settings, direction);
        double cx = x / cellSize, cz = z / cellSize;
        if (settings.Origin == null) return ((int)Math.Floor(cx - w * .5 + .5), (int)Math.Floor(cz - d * .5 + .5));
        var (ox, oz) = Turn(settings.Origin.Value.X, settings.Origin.Value.Z, settings.Width, settings.Depth, direction);
        return ((int)Math.Floor(cx) - ox, (int)Math.Floor(cz) - oz);
    }
}

// ---- the base rules (registered by PNContentModule) ----
public static class PNPlacementRuleIds
{
    public static readonly EveId GroundBuildable = EveId.Parse("project_n:ground_buildable");
    public static readonly EveId GroundTag = EveId.Parse("project_n:ground_tag");
    public static readonly EveId UnderTag = EveId.Parse("project_n:under_tag");
    public static readonly EveId FaceTag = EveId.Parse("project_n:face_tag");
    public static readonly EveId NearTag = EveId.Parse("project_n:near_tag");
}

internal static class PNPlacementRuleArgs
{
    public static void Only(JObject args, string rule, params string[] fields)
    {
        foreach (var p in args.Properties()) if (Array.IndexOf(fields, p.Name) < 0) throw new FormatException(rule + " has no argument " + p.Name + ".");
    }
    public static EveId Tag(JObject args, string rule, PNContentReferenceContext references)
    {
        if (args["tag"]?.Type != JTokenType.String || !EveId.TryParse((string)args["tag"], out var tag)) throw new FormatException(rule + " needs a placement tag id in \"tag\".");
        references?.Require<PNPlacementTagDefinition>(tag, rule + " tag");
        return tag;
    }
    public static EveId Tag(JObject args) => EveId.Parse((string)args["tag"]);
}

// Every cell of the footprint is on ground that takes things (the rule a placeable without `requires` has on the floor and stand tiers).
public sealed class PNGroundBuildableRule : IPNPlacementRule
{
    public void Validate(JObject args, PNContentReferenceContext references) => PNPlacementRuleArgs.Only(args, "ground_buildable");
    public string Check(in PNPlacementQuery q, JObject args)
    {
        for (int z = q.Cells.Z0; z <= q.Cells.Z1; z++) for (int x = q.Cells.X0; x <= q.Cells.X1; x++) if (!q.View.Buildable(x, z)) return PNPlacementReasons.Ground;
        return null;
    }
}

// {"tag"}: the ground of every cell provides the tag (a sapling on soil).
public sealed class PNGroundTagRule : IPNPlacementRule
{
    public void Validate(JObject args, PNContentReferenceContext references) { PNPlacementRuleArgs.Only(args, "ground_tag", "tag"); PNPlacementRuleArgs.Tag(args, "ground_tag", references); }
    public string Check(in PNPlacementQuery q, JObject args)
    {
        var tag = PNPlacementRuleArgs.Tag(args);
        for (int z = q.Cells.Z0; z <= q.Cells.Z1; z++) for (int x = q.Cells.X0; x <= q.Cells.X1; x++) if (!q.View.GroundHas(x, z, tag)) return PNPlacementReasons.NeedsGround;
        return null;
    }
}

// {"tag"}: every cell lies on a standing thing that provides the tag as its top (a cup on a table).
public sealed class PNUnderTagRule : IPNPlacementRule
{
    public void Validate(JObject args, PNContentReferenceContext references) { PNPlacementRuleArgs.Only(args, "under_tag", "tag"); PNPlacementRuleArgs.Tag(args, "under_tag", references); }
    public string Check(in PNPlacementQuery q, JObject args)
    {
        var tag = PNPlacementRuleArgs.Tag(args);
        if (q.IsSmall) return q.View.TopHolds(q.Shape, tag) ? null : PNPlacementReasons.NeedsTop;
        for (int z = q.Cells.Z0; z <= q.Cells.Z1; z++) for (int x = q.Cells.X0; x <= q.Cells.X1; x++) if (!q.View.TopHas(x, z, tag)) return PNPlacementReasons.NeedsTop;
        return null;
    }
}

// {"tag"}: every cell has the tag on the face the thing faces (a picture on a wall; all cells of a wide picture on the same side).
public sealed class PNFaceTagRule : IPNPlacementRule
{
    public void Validate(JObject args, PNContentReferenceContext references) { PNPlacementRuleArgs.Only(args, "face_tag", "tag"); PNPlacementRuleArgs.Tag(args, "face_tag", references); }
    public string Check(in PNPlacementQuery q, JObject args)
    {
        var tag = PNPlacementRuleArgs.Tag(args);
        if (q.IsSmall) return PNPlacementReasons.NeedsFace;   // a small thing does not hang
        for (int z = q.Cells.Z0; z <= q.Cells.Z1; z++) for (int x = q.Cells.X0; x <= q.Cells.X1; x++) if (!q.View.FaceHas(x, z, q.Direction, tag)) return PNPlacementReasons.NeedsFace;
        return null;
    }
}

// {"tag", "radius"}: a thing providing the tag over its footprint lies within `radius` metres (0 < radius <= 8) of the footprint, edge to edge (an altar near a furnace).
public sealed class PNNearTagRule : IPNPlacementRule
{
    public void Validate(JObject args, PNContentReferenceContext references)
    {
        PNPlacementRuleArgs.Only(args, "near_tag", "tag", "radius"); PNPlacementRuleArgs.Tag(args, "near_tag", references);
        var r = args["radius"];
        if (r == null || (r.Type != JTokenType.Integer && r.Type != JTokenType.Float) || !((double)r > 0) || (double)r > PNPlacementLimits.MaxNearMetres)
            throw new FormatException("near_tag radius is a number of metres above 0 and at most " + PNPlacementLimits.MaxNearMetres + ".");
    }
    public string Check(in PNPlacementQuery q, JObject args)
        => q.View.NearHas(q.Cells, (double)args["radius"], PNPlacementRuleArgs.Tag(args)) ? null : PNPlacementReasons.NeedsNear;
}

public static class PNPlacementRegistries
{
    // Called by PNContentModule: the two registries, the base tags and the base rules.
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNPlacementTagDefinition>(); hub.NameRegistry<PNPlacementTagDefinition>("placementTags");
        hub.GetOrCreate<PNPlacementRuleDefinition>(); hub.NameRegistry<PNPlacementRuleDefinition>("placementRules");
        hub.PlacementTags().Register(new PNPlacementTagDefinition(PNPlacementTagIds.SurfaceTop, "A top surface small things stand on (a table)."));
        hub.PlacementTags().Register(new PNPlacementTagDefinition(PNPlacementTagIds.HangFace, "A face things hang on (a wall)."));
        hub.PlacementTags().Register(new PNPlacementTagDefinition(PNPlacementTagIds.Soil, "Ground things can be planted in."));
        hub.PlacementRules().Register(new PNPlacementRuleDefinition(PNPlacementRuleIds.GroundBuildable, typeof(PNGroundBuildableRule), () => new PNGroundBuildableRule(), "Every cell is on ground that takes things."));
        hub.PlacementRules().Register(new PNPlacementRuleDefinition(PNPlacementRuleIds.GroundTag, typeof(PNGroundTagRule), () => new PNGroundTagRule(), "Every cell's ground provides a tag."));
        hub.PlacementRules().Register(new PNPlacementRuleDefinition(PNPlacementRuleIds.UnderTag, typeof(PNUnderTagRule), () => new PNUnderTagRule(), "Every cell lies on a top that provides a tag."));
        hub.PlacementRules().Register(new PNPlacementRuleDefinition(PNPlacementRuleIds.FaceTag, typeof(PNFaceTagRule), () => new PNFaceTagRule(), "Every cell has a tag on the face the thing faces."));
        hub.PlacementRules().Register(new PNPlacementRuleDefinition(PNPlacementRuleIds.NearTag, typeof(PNNearTagRule), () => new PNNearTagRule(), "A thing providing a tag is within a radius."));
        // Public aliases (`base:ground_tag`, ...): a mod may override a base rule with its own implementation of the same arguments.
        foreach (var id in new[] { PNPlacementRuleIds.GroundBuildable, PNPlacementRuleIds.GroundTag, PNPlacementRuleIds.UnderTag, PNPlacementRuleIds.FaceTag, PNPlacementRuleIds.NearTag })
            hub.PlacementRules().RegisterBase(EveId.Parse("base:" + id.Path), id, "project_n", compatible: (a, b) => true);
    }
}
