using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Ambience (Docs/PlaceablePlan.md 3.10, decision 24, PL8): things only to look at that have no fixed place (petals, motes, fireflies, mist). Pure data and maths, checked by the smoke suite.
//     A KIND is a registered definition (registry "ambience", JSON `ambience` in `extensions.project_n`):
//       { "id", "description", "pictures": [png, ...] (1-8, inside its pack), "size": m or [min, max] (0.02-4), "motion": "drift" | "fall" | "rise" | "wander" | "bob", "speed": m/s (0-8, default 0.5),
//         "depth": [min, max] metres above the play surface (-32..32, default [0.3, 3]; below 0 is under the floor, for the void), "life": seconds a piece lives (0.5-60, default 8),
//         "spin": degrees per second (0-720), "color": "#RRGGBB" (white), "alpha" (0-1, default 0.8), "sync" (false) }
//     A ZONE is data: { "kind", "shape": "room" | "rect" | "circle" | "void_band", "rect": [x0, z0, x1, z1], "circle": [x, z, r], "band": metres, "density": pieces per 100 square metres (0-50),
//       "depth" (overrides the kind's), "wind": [x, z] m/s (|w| <= 8), "condition": { "rule": id, ...arguments } }. Zones live in a map's meta (world metres, every shape), on a placeable (`ambience`,
//       rect or circle around the thing's centre) and on an area definition (`ambience`, rect or circle around the area). Several zones may overlap.
//     A piece is a pure function of (seed, piece index, time): every machine computes it alone. A `sync` kind takes the world's seed and the host's clock, so the group sees the same moment;
//     otherwise each machine picks its own seed. Nothing is sent, nothing is saved besides the zones, and ambience never reads or writes play state (no collision, no effect).
//     A condition is a registered rule (registry "ambienceConditions") reading what every machine already has (the world's cells); a rule that throws counts as "no" and is reported once.
// VI: Khong khi (PL8): do chi de nhin, khong gan cho. Loai la dinh nghia dang ky; vung la du lieu (map, vat dat, vung chien dau). Manh la ham thuan cua hat giong, so thu tu va thoi gian.
public enum PNAmbienceMotion : byte { Drift = 0, Fall = 1, Rise = 2, Wander = 3, Bob = 4 }
public enum PNAmbienceShape : byte { Room = 0, Rect = 1, Circle = 2, VoidBand = 3 }

public static class PNAmbienceLimits
{
    public const int MaxPictures = 8, MaxText = 128, MaxDescription = 512;
    public const double MinSize = .02, MaxSize = 4, MaxSpeed = 8, MaxDepth = 32, MinLife = .5, MaxLife = 60, MaxSpin = 720, MaxDensity = 50, MaxWind = 8;
    // Zones: a map holds at most 32; a placeable or an area at most 2, each within 64 m of its centre.
    public const int MaxMapZones = 32, MaxAttachedZones = 2;
    public const double MaxAttachedMetres = 64, MaxBand = 64, MaxMapMetres = 1 << 16;
    // Pieces (proposal): at most 512 per zone; all zones of a machine together at most 1500 on a PC, 400 on a phone (scaled down evenly beyond that).
    public const int MaxPiecesPerZone = 512, PcPieces = 1500, PhonePieces = 400;
}

public sealed class PNAmbienceDefinition : EveIIdentified
{
    public static readonly string[] Fields = { "id", "description", "pictures", "size", "motion", "speed", "depth", "life", "spin", "color", "alpha", "sync" };
    public EveId Id { get; }
    public string Description { get; }
    [JsonIgnore] public IReadOnlyList<PNLookPicture> Pictures { get; }
    public double SizeMin { get; }
    public double SizeMax { get; }
    public PNAmbienceMotion Motion { get; }
    public double Speed { get; }
    public double DepthMin { get; }
    public double DepthMax { get; }
    public double Life { get; }
    public double Spin { get; }
    public byte Red { get; }
    public byte Green { get; }
    public byte Blue { get; }
    public double Alpha { get; }
    public bool Sync { get; }

    // `pack`: where a picture without a pack is read from (the id's namespace).
    public PNAmbienceDefinition(EveId id, JObject data, string pack = null)
    {
        if (!id.IsValid || id.ToString().Length > PNAmbienceLimits.MaxText) throw new FormatException("An ambience kind needs a valid id of at most " + PNAmbienceLimits.MaxText + " characters.");
        if (data == null) throw new FormatException("Ambience " + id + " is an object.");
        foreach (var p in data.Properties()) if (Array.IndexOf(Fields, p.Name) < 0) throw new FormatException("Ambience " + id + ": unknown field " + p.Name + ".");
        Id = id; pack = pack ?? id.Namespace;
        Description = data["description"] == null ? "" : data["description"].Type == JTokenType.String ? (string)data["description"] : throw new FormatException("Ambience " + id + ": description is a string.");
        if (Description.Length > PNAmbienceLimits.MaxDescription) throw new FormatException("Ambience " + id + ": the description is at most " + PNAmbienceLimits.MaxDescription + " characters.");
        if (!(data["pictures"] is JArray pictures) || pictures.Count < 1 || pictures.Count > PNAmbienceLimits.MaxPictures) throw new FormatException("Ambience " + id + ": pictures is a list of 1 to " + PNAmbienceLimits.MaxPictures + " PNG paths.");
        try { Pictures = pictures.Select(p => PNPlaceableLook.ParsePicture(p, pack)).ToList().AsReadOnly(); }
        catch (FormatException error) { throw new FormatException("Ambience " + id + ": " + error.Message); }
        (SizeMin, SizeMax) = Range(data["size"], .2, .2, PNAmbienceLimits.MinSize, PNAmbienceLimits.MaxSize, "size", true);
        string motion = data["motion"] == null ? "drift" : data["motion"].Type == JTokenType.String ? (string)data["motion"] : null;
        switch (motion)
        {
            case "drift": Motion = PNAmbienceMotion.Drift; break;
            case "fall": Motion = PNAmbienceMotion.Fall; break;
            case "rise": Motion = PNAmbienceMotion.Rise; break;
            case "wander": Motion = PNAmbienceMotion.Wander; break;
            case "bob": Motion = PNAmbienceMotion.Bob; break;
            default: throw new FormatException("Ambience " + id + ": motion is drift, fall, rise, wander or bob.");
        }
        Speed = Number(data["speed"], .5, 0, PNAmbienceLimits.MaxSpeed, "speed");
        (DepthMin, DepthMax) = Range(data["depth"], .3, 3, -PNAmbienceLimits.MaxDepth, PNAmbienceLimits.MaxDepth, "depth", false);
        Life = Number(data["life"], 8, PNAmbienceLimits.MinLife, PNAmbienceLimits.MaxLife, "life");
        Spin = Number(data["spin"], 0, 0, PNAmbienceLimits.MaxSpin, "spin");
        Alpha = Number(data["alpha"], .8, 0, 1, "alpha");
        Red = Green = Blue = 255;
        if (data["color"] != null)
        {
            var text = data["color"].Type == JTokenType.String ? (string)data["color"] : null;
            if (text == null || text.Length != 7 || text[0] != '#' || !int.TryParse(text.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out int rgb)) throw new FormatException("Ambience " + id + ": color is \"#RRGGBB\".");
            Red = (byte)(rgb >> 16); Green = (byte)(rgb >> 8); Blue = (byte)rgb;
        }
        Sync = data["sync"] == null ? false : data["sync"].Type == JTokenType.Boolean ? (bool)data["sync"] : throw new FormatException("Ambience " + id + ": sync is true or false.");
        if ((Motion == PNAmbienceMotion.Fall || Motion == PNAmbienceMotion.Rise) && !(Speed > 0)) throw new FormatException("Ambience " + id + ": a falling or rising kind has a speed above 0.");

        double Number(JToken token, double fallback, double min, double max, string field)
        {
            if (token == null) return fallback;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException("Ambience " + id + ": " + field + " is a number.");
            double v = (double)token;
            if (!(v >= min && v <= max)) throw new FormatException("Ambience " + id + ": " + field + " is " + min + " to " + max + ".");
            return v;
        }
        (double, double) Range(JToken token, double a, double b, double min, double max, string field, bool single)
        {
            if (token == null) return (a, b);
            if (single && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)) { double v = Number(token, a, min, max, field); return (v, v); }
            if (!(token is JArray pair) || pair.Count != 2) throw new FormatException("Ambience " + id + ": " + field + " is [min, max]" + (single ? " or one number." : "."));
            double lo = Number(pair[0], a, min, max, field), hi = Number(pair[1], b, min, max, field);
            if (hi < lo) throw new FormatException("Ambience " + id + ": " + field + " has its smaller number first.");
            return (lo, hi);
        }
    }
}

// The condition under which a zone shows (proposal of the plan, chosen with PL8): a registered rule over what every machine already has.
public interface IPNAmbienceCondition
{
    void Validate(JObject args, PNContentReferenceContext references);
    bool Holds(in PNAmbienceQuery query, JObject args);
}

public readonly struct PNAmbienceQuery
{
    // The world's cells (null outside a grid world) and the zone's centre in world metres.
    public PNGridWorldData Data { get; }
    public double X { get; }
    public double Z { get; }
    public PNAmbienceQuery(PNGridWorldData data, double x, double z) { Data = data; X = x; Z = z; }
}

public sealed class PNAmbienceConditionDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Implementation => ImplementationType.FullName;
    [JsonIgnore] public Type ImplementationType { get; }
    public string Description { get; }
    // Always the guarded view.
    [JsonIgnore] public IPNAmbienceCondition Condition { get; }
    public PNAmbienceConditionDefinition(EveId id, Type implementation, Func<IPNAmbienceCondition> create, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNAmbienceLimits.MaxText) throw new ArgumentException("An ambience condition needs a valid id.", nameof(id));
        if (implementation == null || implementation.IsAbstract || implementation.IsInterface || !typeof(IPNAmbienceCondition).IsAssignableFrom(implementation)) throw new ArgumentException("An ambience condition implementation is a concrete IPNAmbienceCondition.", nameof(implementation));
        if (create == null) throw new ArgumentNullException(nameof(create));
        if (description != null && description.Length > PNAmbienceLimits.MaxDescription) throw new ArgumentException("An ambience condition description is at most " + PNAmbienceLimits.MaxDescription + " characters.", nameof(description));
        var made = create() ?? throw new InvalidOperationException("Ambience condition " + id + " made nothing.");
        if (made.GetType() != implementation) throw new InvalidOperationException("Ambience condition " + id + " made a " + made.GetType().FullName + ", not its " + implementation.FullName + ".");
        Id = id; ImplementationType = implementation; Description = description ?? ""; Condition = new PNGuardedAmbienceCondition(id, made);
    }
}

// A condition that throws never leaves the guard: the zone does not show and the rule is reported once.
public sealed class PNGuardedAmbienceCondition : IPNAmbienceCondition
{
    private readonly IPNAmbienceCondition inner;
    private bool warned;
    public EveId Id { get; }
    internal PNGuardedAmbienceCondition(EveId id, IPNAmbienceCondition condition) { Id = id; inner = condition; }
    public void Validate(JObject args, PNContentReferenceContext references)
    {
        try { inner.Validate(args, references); }
        catch (FormatException) { throw; }
        catch (Exception error) when (!(error is OutOfMemoryException)) { throw new FormatException("Ambience condition " + Id + " failed to read its arguments: " + error.Message); }
    }
    public bool Holds(in PNAmbienceQuery query, JObject args)
    {
        try { return inner.Holds(query, args); }
        catch (Exception error) when (!(error is OutOfMemoryException))
        {
            if (!warned) { warned = true; PNGroundModWarnings.Warn("Ambience condition " + Id + " (" + inner.GetType().FullName + ") threw " + error.GetType().Name + ": " + error.Message + ". Its zones do not show."); }
            return false;
        }
    }
}

public static class PNAmbienceConditionIds
{
    public static readonly EveId GroundIs = EveId.Parse("project_n:ground_is");
}

// Base condition `project_n:ground_is` {"grounds": [ground ids]}: the ground at the zone's centre is one of them (by the world's cells, the same on every machine once the chunk arrived).
public sealed class PNAmbienceGroundIs : IPNAmbienceCondition
{
    public void Validate(JObject args, PNContentReferenceContext references)
    {
        foreach (var p in args.Properties()) if (p.Name != "grounds") throw new FormatException("ground_is takes only grounds.");
        if (!(args["grounds"] is JArray list) || list.Count < 1 || list.Count > 16) throw new FormatException("ground_is grounds is a list of 1 to 16 ground ids.");
        if (references != null) foreach (var g in list) references.Require<PNGroundDefinition>(g, "ambience condition ground");
        else foreach (var g in list) if (g.Type != JTokenType.String || !EveId.TryParse((string)g, out _)) throw new FormatException("ground_is grounds are ground ids.");
    }
    public bool Holds(in PNAmbienceQuery q, JObject args)
    {
        if (q.Data == null) return false;
        int x = (int)Math.Floor(q.X / q.Data.CellSize), z = (int)Math.Floor(q.Z / q.Data.CellSize);
        if (!q.Data.InBounds(x, z)) return false;
        string here = q.Data.GroundId(x, z);
        foreach (var g in (JArray)args["grounds"]) if ((string)g == here) return true;
        return false;
    }
}

public sealed class PNAmbienceZone
{
    public static readonly string[] Fields = { "kind", "shape", "rect", "circle", "band", "density", "depth", "wind", "condition" };
    public string Kind { get; }
    public PNAmbienceShape Shape { get; }
    // rect: X0 Z0 X1 Z1; circle: X0 Z0 = centre, Radius. Metres (world for a map, relative to the centre when attached).
    public double X0 { get; }
    public double Z0 { get; }
    public double X1 { get; }
    public double Z1 { get; }
    public double Radius { get; }
    public double Band { get; }
    public double Density { get; }
    public double? DepthMin { get; }
    public double? DepthMax { get; }
    public double WindX { get; }
    public double WindZ { get; }
    public EveId? ConditionRule { get; }
    // The condition's arguments (the object without `rule`), or null.
    [JsonIgnore] public JObject ConditionArgs { get; }

    // `attached`: on a placeable or an area (rect or circle around the centre, within PNAmbienceLimits.MaxAttachedMetres).
    public PNAmbienceZone(JToken token, bool attached)
    {
        var obj = token as JObject ?? throw new FormatException("An ambience zone is an object.");
        foreach (var p in obj.Properties()) if (Array.IndexOf(Fields, p.Name) < 0) throw new FormatException("An ambience zone has no field " + p.Name + ".");
        if (obj["kind"]?.Type != JTokenType.String || !EveId.TryParse((string)obj["kind"], out var kind)) throw new FormatException("An ambience zone names its kind (an ambience id).");
        Kind = kind.ToString();
        string shape = obj["shape"]?.Type == JTokenType.String ? (string)obj["shape"] : null;
        switch (shape)
        {
            case "room": Shape = PNAmbienceShape.Room; break;
            case "rect": Shape = PNAmbienceShape.Rect; break;
            case "circle": Shape = PNAmbienceShape.Circle; break;
            case "void_band": Shape = PNAmbienceShape.VoidBand; break;
            default: throw new FormatException("An ambience zone's shape is room, rect, circle or void_band.");
        }
        if (attached && Shape != PNAmbienceShape.Rect && Shape != PNAmbienceShape.Circle) throw new FormatException("An ambience zone on a placeable or an area is a rect or a circle around it.");
        double limit = attached ? PNAmbienceLimits.MaxAttachedMetres : PNAmbienceLimits.MaxMapMetres;
        if (Shape == PNAmbienceShape.Rect)
        {
            var r = Numbers(obj["rect"], 4, "rect is [x0, z0, x1, z1] in metres.");
            if (r.Any(v => Math.Abs(v) > limit) || !(r[2] > r[0]) || !(r[3] > r[1])) throw new FormatException("An ambience rect has x0 < x1 and z0 < z1 within " + limit + " m.");
            X0 = r[0]; Z0 = r[1]; X1 = r[2]; Z1 = r[3];
        }
        else if (obj["rect"] != null) throw new FormatException("Only a rect zone has rect.");
        if (Shape == PNAmbienceShape.Circle)
        {
            var c = Numbers(obj["circle"], 3, "circle is [x, z, radius] in metres.");
            if (Math.Abs(c[0]) > limit || Math.Abs(c[1]) > limit || !(c[2] > 0) || c[2] > (attached ? limit : PNAmbienceLimits.MaxMapMetres)) throw new FormatException("An ambience circle has a radius above 0, within " + limit + " m.");
            X0 = X1 = c[0]; Z0 = Z1 = c[1]; Radius = c[2];
        }
        else if (obj["circle"] != null) throw new FormatException("Only a circle zone has circle.");
        if (Shape == PNAmbienceShape.VoidBand)
        {
            Band = Num(obj["band"], "band is metres around the world (above 0, at most " + PNAmbienceLimits.MaxBand + ").");
            if (!(Band > 0) || Band > PNAmbienceLimits.MaxBand) throw new FormatException("band is metres around the world (above 0, at most " + PNAmbienceLimits.MaxBand + ").");
        }
        else if (obj["band"] != null) throw new FormatException("Only a void_band zone has band.");
        Density = Num(obj["density"], "density is pieces per 100 square metres (0 to " + PNAmbienceLimits.MaxDensity + ").");
        if (!(Density >= 0 && Density <= PNAmbienceLimits.MaxDensity)) throw new FormatException("density is pieces per 100 square metres (0 to " + PNAmbienceLimits.MaxDensity + ").");
        if (obj["depth"] != null)
        {
            var d = Numbers(obj["depth"], 2, "depth is [min, max] metres above the play surface.");
            if (d.Any(v => Math.Abs(v) > PNAmbienceLimits.MaxDepth) || d[1] < d[0]) throw new FormatException("depth is [min, max] within " + PNAmbienceLimits.MaxDepth + " m, the smaller first.");
            DepthMin = d[0]; DepthMax = d[1];
        }
        if (obj["wind"] != null)
        {
            var w = Numbers(obj["wind"], 2, "wind is [x, z] in metres per second.");
            if (Math.Sqrt(w[0] * w[0] + w[1] * w[1]) > PNAmbienceLimits.MaxWind) throw new FormatException("wind is at most " + PNAmbienceLimits.MaxWind + " m/s.");
            WindX = w[0]; WindZ = w[1];
        }
        if (obj["condition"] != null)
        {
            if (!(obj["condition"] is JObject condition) || condition["rule"]?.Type != JTokenType.String || !EveId.TryParse((string)condition["rule"], out var rule)) throw new FormatException("An ambience condition is {\"rule\": id, ...arguments}.");
            ConditionRule = rule; var args = (JObject)condition.DeepClone(); args.Remove("rule"); ConditionArgs = args;
            if (args.ToString(Formatting.None).Length > 1024) throw new FormatException("An ambience condition's arguments are at most 1024 characters.");
        }
    }

    public static IReadOnlyList<PNAmbienceZone> ParseList(JToken token, bool attached)
    {
        int max = attached ? PNAmbienceLimits.MaxAttachedZones : PNAmbienceLimits.MaxMapZones;
        if (!(token is JArray list) || list.Count > max) throw new FormatException("ambience is a list of at most " + max + " zones.");
        return list.Select(x => new PNAmbienceZone(x, attached)).ToList().AsReadOnly();
    }

    // Checks the kind and the condition against the registries (load time of a pack or a map).
    public void ValidateReferences(PNContentReferenceContext context)
    {
        context.Require<PNAmbienceDefinition>(EveId.Parse(Kind), "ambience kind");
        if (ConditionRule.HasValue)
        {
            context.Require<PNAmbienceConditionDefinition>(ConditionRule.Value, "ambience condition");
            context.Registry.AmbienceConditions().Get(ConditionRule.Value).Condition.Validate((JObject)ConditionArgs.DeepClone(), context);
        }
    }
    // The same without a pack context (a map file): every name must be registered.
    public void ValidateReferences(EveRegistryHub hub)
    {
        if (!hub.Ambience().TryGet(EveId.Parse(Kind), out _)) throw new FormatException("Ambience zone kind " + Kind + " is not registered.");
        if (ConditionRule.HasValue)
        {
            if (!hub.AmbienceConditions().TryGet(ConditionRule.Value, out var rule)) throw new FormatException("Ambience condition " + ConditionRule.Value + " is not registered.");
            rule.Condition.Validate((JObject)ConditionArgs.DeepClone(), null);
        }
    }

    public JObject ToJson()
    {
        var o = new JObject { ["kind"] = Kind, ["shape"] = Shape == PNAmbienceShape.Room ? "room" : Shape == PNAmbienceShape.Rect ? "rect" : Shape == PNAmbienceShape.Circle ? "circle" : "void_band" };
        if (Shape == PNAmbienceShape.Rect) o["rect"] = new JArray(X0, Z0, X1, Z1);
        if (Shape == PNAmbienceShape.Circle) o["circle"] = new JArray(X0, Z0, Radius);
        if (Shape == PNAmbienceShape.VoidBand) o["band"] = Band;
        o["density"] = Density;
        if (DepthMin.HasValue) o["depth"] = new JArray(DepthMin.Value, DepthMax.Value);
        if (WindX != 0 || WindZ != 0) o["wind"] = new JArray(WindX, WindZ);
        if (ConditionRule.HasValue) { var c = (JObject)ConditionArgs.DeepClone(); c.AddFirst(new JProperty("rule", ConditionRule.Value.ToString())); o["condition"] = c; }
        return o;
    }

    private static double Num(JToken token, string message) => token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) ? (double)token : throw new FormatException(message);
    private static double[] Numbers(JToken token, int count, string message)
    {
        if (!(token is JArray list) || list.Count != count) throw new FormatException(message);
        return list.Select(x => Num(x, message)).ToArray();
    }
}

// Where a zone stands this moment: its bounds in world metres (an attached zone moved to its owner's centre). VoidBand: the band around the world rect [0, W] x [0, D].
public readonly struct PNAmbienceRegion
{
    public PNAmbienceShape Shape { get; }
    public double X0 { get; }
    public double Z0 { get; }
    public double X1 { get; }
    public double Z1 { get; }
    // circle: centre (Cx, Cz) and radius; void band: the inner (world) rect is [Ix0, Ix1] x [Iz0, Iz1].
    public double Cx => (X0 + X1) / 2;
    public double Cz => (Z0 + Z1) / 2;
    public double Radius => Shape == PNAmbienceShape.Circle ? (X1 - X0) / 2 : 0;
    public double Ix0 { get; }
    public double Iz0 { get; }
    public double Ix1 { get; }
    public double Iz1 { get; }
    private PNAmbienceRegion(PNAmbienceShape shape, double x0, double z0, double x1, double z1, double ix0 = 0, double iz0 = 0, double ix1 = 0, double iz1 = 0)
    { Shape = shape; X0 = x0; Z0 = z0; X1 = x1; Z1 = z1; Ix0 = ix0; Iz0 = iz0; Ix1 = ix1; Iz1 = iz1; }

    // `worldWidth`/`worldDepth`: the world's size in metres; (ox, oz): the owner's centre for an attached zone (0 for a map zone).
    public static PNAmbienceRegion Of(PNAmbienceZone zone, double worldWidth, double worldDepth, double ox = 0, double oz = 0)
    {
        switch (zone.Shape)
        {
            case PNAmbienceShape.Room: return new PNAmbienceRegion(PNAmbienceShape.Rect, 0, 0, worldWidth, worldDepth);
            case PNAmbienceShape.Rect: return new PNAmbienceRegion(PNAmbienceShape.Rect, ox + zone.X0, oz + zone.Z0, ox + zone.X1, oz + zone.Z1);
            case PNAmbienceShape.Circle: return new PNAmbienceRegion(PNAmbienceShape.Circle, ox + zone.X0 - zone.Radius, oz + zone.Z0 - zone.Radius, ox + zone.X0 + zone.Radius, oz + zone.Z0 + zone.Radius);
            default: return new PNAmbienceRegion(PNAmbienceShape.VoidBand, -zone.Band, -zone.Band, worldWidth + zone.Band, worldDepth + zone.Band, 0, 0, worldWidth, worldDepth);
        }
    }
    public double Area
    {
        get
        {
            double outer = (X1 - X0) * (Z1 - Z0);
            if (Shape == PNAmbienceShape.Circle) return Math.PI * Radius * Radius;
            if (Shape == PNAmbienceShape.VoidBand) return outer - (Ix1 - Ix0) * (Iz1 - Iz0);
            return outer;
        }
    }
    public bool Contains(double x, double z)
    {
        if (Shape == PNAmbienceShape.Circle) { double dx = x - Cx, dz = z - Cz; return dx * dx + dz * dz <= Radius * Radius; }
        bool outer = x >= X0 && x <= X1 && z >= Z0 && z <= Z1;
        if (Shape == PNAmbienceShape.VoidBand) return outer && !(x > Ix0 && x < Ix1 && z > Iz0 && z < Iz1);
        return outer;
    }
}

// One piece at one moment, in world metres (Y above the play surface).
public struct PNAmbiencePiece
{
    public float X, Y, Z, Size, Alpha, Angle;
    public int Picture;
}

// The pieces of one zone: a pure function of (seed, index, time). Same inputs, same pieces, on every machine.
public sealed class PNAmbienceField
{
    public PNAmbienceDefinition Kind { get; }
    public PNAmbienceZone Zone { get; }
    public ulong Seed { get; }
    private readonly double depthMin, depthMax, life;

    public PNAmbienceField(PNAmbienceDefinition kind, PNAmbienceZone zone, ulong seed)
    {
        Kind = kind ?? throw new ArgumentNullException(nameof(kind)); Zone = zone ?? throw new ArgumentNullException(nameof(zone)); Seed = seed;
        depthMin = zone.DepthMin ?? kind.DepthMin; depthMax = zone.DepthMax ?? kind.DepthMax;
        // A falling or rising piece lives as long as it takes to cross the depth (at least half a second, at most a minute).
        life = kind.Motion == PNAmbienceMotion.Fall || kind.Motion == PNAmbienceMotion.Rise ? Math.Max(PNAmbienceLimits.MinLife, Math.Min(PNAmbienceLimits.MaxLife, (depthMax - depthMin) / kind.Speed)) : kind.Life;
    }

    // How many pieces the zone wants in that region (density per 100 square metres, times the graphics scale), at most PNAmbienceLimits.MaxPiecesPerZone.
    public int Wanted(in PNAmbienceRegion region, double scale)
        => (int)Math.Max(0, Math.Min(PNAmbienceLimits.MaxPiecesPerZone, Math.Round(Zone.Density * region.Area / 100.0 * Math.Max(0, scale))));

    // Fills `into[0..count)` for time `t` (seconds). Returns how many were written.
    public int Sample(in PNAmbienceRegion region, double t, int count, PNAmbiencePiece[] into)
    {
        count = Math.Min(count, into.Length);
        for (int i = 0; i < count; i++) into[i] = Piece(region, t, i);
        return count;
    }

    public PNAmbiencePiece Piece(in PNAmbienceRegion region, double t, int index)
    {
        ulong pieceSeed = Mix(Seed ^ ((ulong)(uint)index * 0x9E3779B97F4A7C15UL));
        double offset = Unit(pieceSeed, 0) * life, shifted = t + offset;
        long cycle = (long)Math.Floor(shifted / life);
        double age = shifted - cycle * life, u = age / life;
        ulong c = Mix(pieceSeed ^ (ulong)cycle * 0xD1B54A32D192ED03UL);
        Point(region, c, out double bx, out double bz);
        double size = Kind.SizeMin + (Kind.SizeMax - Kind.SizeMin) * Unit(c, 3);
        double heading = Unit(c, 4) * Math.PI * 2, phase = Unit(c, 5) * Math.PI * 2;
        double by = depthMin + (depthMax - depthMin) * Unit(c, 6);
        double s = Kind.Speed, dx = Math.Cos(heading), dz = Math.Sin(heading);
        double x = bx, y = by, z = bz;
        switch (Kind.Motion)
        {
            case PNAmbienceMotion.Drift:
                x += (dx * s + Zone.WindX) * age; z += (dz * s + Zone.WindZ) * age; break;
            case PNAmbienceMotion.Fall:
                y = depthMax - s * age; x += Zone.WindX * age + Math.Sin(age * 1.7 + phase) * .25; z += Zone.WindZ * age + Math.Cos(age * 1.3 + phase) * .25; break;
            case PNAmbienceMotion.Rise:
                y = depthMin + s * age; x += Zone.WindX * age + Math.Sin(age * 1.1 + phase) * .2; z += Zone.WindZ * age; break;
            case PNAmbienceMotion.Wander:
                x += (dx * s + Zone.WindX) * age - dz * Math.Sin(age * 1.3 + phase) * .6; z += (dz * s + Zone.WindZ) * age + dx * Math.Sin(age * 1.3 + phase) * .6;
                y += Math.Sin(age * .9 + phase) * .25; break;
            default:   // bob: stays near its spot
                y += Math.Sin(age * 2.5 + phase) * .15; x += Math.Cos(age * .8 + phase) * .1; z += Math.Sin(age * .8 + phase) * .1; break;
        }
        // Fades in and out over the first and last 15% of its life.
        double fade = Math.Max(0, Math.Min(1, Math.Min(u / .15, (1 - u) / .15)));
        return new PNAmbiencePiece
        {
            X = (float)x, Y = (float)y, Z = (float)z, Size = (float)size, Alpha = (float)(Kind.Alpha * fade),
            Angle = (float)(phase * 180 / Math.PI + Kind.Spin * age), Picture = (int)(Mix(c ^ 7UL) % (ulong)Kind.Pictures.Count)
        };
    }

    // A point of the region from a seed: uniform in a rect or a circle; in a void band, uniform in the outer rect outside the world (a few tries, then the nearest band edge).
    private static void Point(in PNAmbienceRegion r, ulong seed, out double x, out double z)
    {
        if (r.Shape == PNAmbienceShape.Circle)
        {
            double a = Unit(seed, 1) * Math.PI * 2, d = Math.Sqrt(Unit(seed, 2)) * r.Radius;
            x = r.Cx + Math.Cos(a) * d; z = r.Cz + Math.Sin(a) * d; return;
        }
        for (ulong k = 0; k < 6; k++)
        {
            x = r.X0 + (r.X1 - r.X0) * Unit(seed, 1 + k * 16); z = r.Z0 + (r.Z1 - r.Z0) * Unit(seed, 2 + k * 16);
            if (r.Contains(x, z)) return;
        }
        // Still inside the world: push it out across the nearest world edge.
        x = r.X0 + (r.X1 - r.X0) * Unit(seed, 1); z = r.Z0 + (r.Z1 - r.Z0) * Unit(seed, 2);
        double toLeft = x - r.Ix0, toRight = r.Ix1 - x, toBottom = z - r.Iz0, toTop = r.Iz1 - z, least = Math.Min(Math.Min(toLeft, toRight), Math.Min(toBottom, toTop));
        double band = Unit(seed, 9) * (r.Ix0 - r.X0);
        if (least == toLeft) x = r.Ix0 - band; else if (least == toRight) x = r.Ix1 + band; else if (least == toBottom) z = r.Iz0 - band; else z = r.Iz1 + band;
    }

    // splitmix64
    internal static ulong Mix(ulong v)
    {
        v += 0x9E3779B97F4A7C15UL; v = (v ^ (v >> 30)) * 0xBF58476D1CE4E5B9UL; v = (v ^ (v >> 27)) * 0x94D049BB133111EBUL; return v ^ (v >> 31);
    }
    private static double Unit(ulong seed, ulong lane) => (Mix(seed ^ (lane * 0x632BE59BD9B4E019UL)) >> 11) * (1.0 / (1UL << 53));

    // The seed of a synced zone: the world's seed, the zone's place in its list and its owner (0 for the map, a placed thing's id, an area's id), and the kind.
    public static ulong SyncedSeed(long worldSeed, long owner, int zoneIndex, string kind)
    {
        ulong h = 1469598103934665603UL; foreach (char ch in kind) { h ^= ch; h *= 1099511628211UL; }
        return Mix((ulong)worldSeed ^ Mix((ulong)owner * 31 + (ulong)zoneIndex) ^ h);
    }
}

public static class PNAmbienceRegistries
{
    // Called by PNContentModule: the kinds (JSON `ambience`) and the conditions (code), with the base condition and its `base:` alias.
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNAmbienceDefinition>(); hub.NameRegistry<PNAmbienceDefinition>("ambience");
        hub.GetOrCreate<PNAmbienceConditionDefinition>(); hub.NameRegistry<PNAmbienceConditionDefinition>("ambienceConditions");
        hub.AmbienceConditions().Register(new PNAmbienceConditionDefinition(PNAmbienceConditionIds.GroundIs, typeof(PNAmbienceGroundIs), () => new PNAmbienceGroundIs(), "The ground at the zone's centre is one of a list."));
        hub.AmbienceConditions().RegisterBase(EveId.Parse("base:" + PNAmbienceConditionIds.GroundIs.Path), PNAmbienceConditionIds.GroundIs, "project_n", compatible: (a, b) => true);
    }
}
