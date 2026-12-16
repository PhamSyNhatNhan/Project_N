using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: A ground MATERIAL a grid world can be built with (Docs/SandboxPlan.md G1; Docs/GroundSurfacePlan.md 4.4, GS1). Registered in registry `grounds`, normally from JSON (`extensions.project_n.grounds`,
//     base content in BaseContent/world/grounds.json). A world keeps a palette of the ids it uses and stores palette indices in its layers, so a mod adds materials without renumbering anything.
//     The material decides how shapes are used: which shapes it allows (ids or patterns with `*`), its auto-shaping rules, the draw order among materials on the same layer index, whether a sandbox may dig it
//     (`indestructible`), which materials may lie right under it (`allowedBelow`, empty = any) and its look (`look`: mode, ink, edge, surfaces; drawn from GS4 on). `mapColor` is the placeholder look and the
//     colour of the map tool. Which terrain it makes (so who can stand on it) is a fact of the material, not of the picture.
// VI: Vật liệu nền (định nghĩa nền). Đăng ký ở registry `grounds`, thường từ JSON. Vật liệu quyết định hình được phép, luật tự bo, thứ tự vẽ, có phá được không, vật liệu nào được nằm ngay dưới, và cách vẽ.
public sealed class PNGroundDefinition : EveIIdentified
{
    public const int MaxText = 128, MaxDescription = 256, MaxShapePatterns = 64, MaxAllowedBelow = 64, MaxOrder = 1000000;
    public EveId Id { get; }
    // The terrain this ground makes (registry `terrains`): what a body's locomotion has to stand on.
    public EveId Terrain { get; }
    // True when the default locomotion (walking) can stand on it: the terrain is land. Navigation, placement and the map tool use this.
    public bool Walkable => Terrain == PNTerrainIds.Land;
    public byte Red { get; }
    public byte Green { get; }
    public byte Blue { get; }
    public string Description { get; }
    // False for a ground that is nothing: no floor is drawn over it (the colour is only what a tool shows for it). Only `project_n:void` is invisible; it is how format 1 maps and saves write an empty cell.
    public bool Visible { get; }
    // The material this one was derived from (`extends`; its fields are already merged in); default when none.
    public EveId Extends { get; }
    // The pack (id namespace) whose folder the surface pictures and the drawn pictures are read from: this material's own, unless `extends` took them over from a parent of another pack.
    public string SurfacePack { get => surfacePack ?? Id.Namespace; internal set => surfacePack = value; }
    public string DrawnPack { get => drawnPack ?? Id.Namespace; internal set => drawnPack = value; }
    private string surfacePack, drawnPack;
    // How many `extends` steps lead to this material (0 when it extends nothing); at most PNGroundLimits.MaxExtendsDepth.
    public int ExtendsDepth { get; private set; }
    public bool Indestructible { get; }
    public IReadOnlyList<EveId> AllowedBelow { get; }
    // Shape ids or patterns (`*` matches any run of characters).
    public IReadOnlyList<string> Shapes { get; }
    // Auto-shaping rules (registry `groundShapeRules`); default when the material has none.
    public EveId Rules { get; }
    public int Order { get; }
    public PNGroundLook Look { get; }
    // Placement tags the ground provides (registry `placementTags`, Docs/PlaceablePlan.md PL1): what `project_n:ground_tag` asks for (soil for a sapling). Empty by default.
    public IReadOnlyList<EveId> Provides { get; private set; } = Array.Empty<EveId>();
    // PL6 (Docs/PlaceablePlan.md 3.8, decision 21): a player who puts this ground down has it (and the same material around it) rounded by its `rules` right after, on the host; needs `rules`.
    // Grass, dirt and sand say yes; a floor of planks or paving stones does not. Default false.
    public bool AutoShape { get; private set; }
    // TW1 (Docs/ToolWorkPlan.md 3.2): the work that takes one layer of it away and what that layer gives; null = it cannot be dug / gives nothing. Both come along with `extends` (null in JSON clears one).
    public PNWorkDemand Work { get; private set; }
    public PNThingLoot Loot { get; private set; }
    public bool Diggable => Work != null && !Indestructible;

    public PNGroundDefinition(EveId id, EveId terrain, byte red, byte green, byte blue, string description = "", bool visible = true)
        : this(id, terrain, red, green, blue, description, visible, default, false, null, null, default, 0, null) { }

    public PNGroundDefinition(EveId id, EveId terrain, byte red, byte green, byte blue, string description, bool visible, EveId extends, bool indestructible, IEnumerable<EveId> allowedBelow,
        IEnumerable<string> shapes, EveId rules, int order, PNGroundLook look)
    {
        if (!id.IsValid || id.ToString().Length > MaxText) throw new ArgumentException("A ground type needs a valid id of at most " + MaxText + " characters.", nameof(id));
        if (description != null && description.Length > MaxDescription) throw new ArgumentException("A ground description is at most " + MaxDescription + " characters.", nameof(description));
        if (!terrain.IsValid || terrain.ToString().Length > MaxText) throw new ArgumentException("A ground type needs a valid terrain id of at most " + MaxText + " characters.", nameof(terrain));
        var below = (allowedBelow ?? Enumerable.Empty<EveId>()).ToArray();
        if (below.Length > MaxAllowedBelow || below.Any(x => !x.IsValid) || below.Distinct().Count() != below.Length) throw new ArgumentException("allowedBelow names at most " + MaxAllowedBelow + " distinct valid ids.", nameof(allowedBelow));
        var patterns = (shapes ?? new[] { PNGroundShape.SquareId }).ToArray();
        if (patterns.Length < 1 || patterns.Length > MaxShapePatterns || patterns.Any(p => string.IsNullOrEmpty(p) || p.Length > MaxText || p.Any(char.IsWhiteSpace)) || patterns.Distinct(StringComparer.Ordinal).Count() != patterns.Length)
            throw new ArgumentException("shapes lists 1 to " + MaxShapePatterns + " distinct ids or patterns.", nameof(shapes));
        if (order < -MaxOrder || order > MaxOrder) throw new ArgumentException("order is within +-" + MaxOrder + ".", nameof(order));
        Id = id; Terrain = terrain; Red = red; Green = green; Blue = blue; Description = description ?? ""; Visible = visible;
        Extends = extends; Indestructible = indestructible; AllowedBelow = below; Shapes = patterns; Rules = rules; Order = order; Look = look;
    }

    public bool AllowsShape(string shapeId)
    {
        foreach (var pattern in Shapes) if (Matches(pattern, shapeId)) return true;
        return false;
    }
    public bool AllowsBelow(string materialId) => AllowedBelow.Count == 0 || AllowedBelow.Any(x => x.ToString() == materialId);

    // Glob with `*` only, ordinal.
    public static bool Matches(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == text[t] && pattern[p] != '*') { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    // ---- JSON (4.4) ----
    public static readonly string[] Fields = { "id", "terrain", "extends", "indestructible", "allowedBelow", "shapes", "rules", "order", "look", "mapColor", "description", "visible", "provides", "autoShape", "work", "loot" };

    // The effective fields of this definition (what a material that extends it starts from).
    public JObject ToJson()
    {
        var json = new JObject { ["terrain"] = Terrain.ToString(), ["indestructible"] = Indestructible, ["allowedBelow"] = new JArray(AllowedBelow.Select(x => x.ToString())), ["shapes"] = new JArray(Shapes),
            ["order"] = Order, ["mapColor"] = PNGroundColor.Format(Red, Green, Blue), ["description"] = Description, ["visible"] = Visible };
        if (Rules.IsValid) json["rules"] = Rules.ToString();
        if (Look != null) json["look"] = Look.ToJson();
        if (Provides.Count > 0) json["provides"] = new JArray(Provides.Select(x => x.ToString()));
        if (AutoShape) json["autoShape"] = true;
        if (Work != null) json["work"] = Work.ToJson();
        if (Loot != null) json["loot"] = Loot.ToJson();
        return json;
    }

    // `json` holds the effective fields (an entry merged over its parent); `extends` is kept for information.
    public static PNGroundDefinition Parse(EveId id, JObject json, EveId extends, int extendsDepth = 0)
    {
        foreach (var p in json.Properties()) if (!Fields.Contains(p.Name)) throw new FormatException("Unknown ground field " + p.Name + ".");
        string what = "Ground " + id;
        string Text(string field, bool required)
        {
            var token = json[field];
            if (token == null || token.Type == JTokenType.Null) { if (required) throw new FormatException(what + " needs " + field + "."); return null; }
            return token.Type == JTokenType.String ? (string)token : throw new FormatException(what + ": " + field + " is a string.");
        }
        EveId Id(string text, string field) => EveId.TryParse(text, out var parsed) ? parsed : throw new FormatException(what + ": " + field + " is not an id.");
        bool Flag(string field) { var t = json[field]; if (t == null) return false; return t.Type == JTokenType.Boolean ? (bool)t : throw new FormatException(what + ": " + field + " is true or false."); }
        var terrain = Id(Text("terrain", true), "terrain");
        var rgb = PNGroundColor.Parse(Text("mapColor", true), "mapColor");
        string rulesText = Text("rules", false);
        int order = 0;
        if (json["order"] != null) { if (json["order"].Type != JTokenType.Integer || Math.Abs((long)json["order"]) > MaxOrder) throw new FormatException(what + ": order is an integer within +-" + MaxOrder + "."); order = (int)json["order"]; }
        IEnumerable<string> Strings(string field)
        {
            var token = json[field]; if (token == null || token.Type == JTokenType.Null) return null;
            var array = token as JArray ?? throw new FormatException(what + ": " + field + " is an array of strings.");
            return array.Select(x => x.Type == JTokenType.String ? (string)x : throw new FormatException(what + ": " + field + " is an array of strings.")).ToArray();
        }
        var below = Strings("allowedBelow")?.Select(x => Id(x, "allowedBelow")).ToArray();
        var shapes = Strings("shapes");
        var provides = Strings("provides")?.Select(x => Id(x, "provides")).ToArray() ?? Array.Empty<EveId>();
        if (provides.Length > PNPlacementLimits.MaxProvides || provides.Distinct().Count() != provides.Length) throw new FormatException(what + ": provides lists at most " + PNPlacementLimits.MaxProvides + " distinct placement tags.");
        bool visible = json["visible"] == null || (json["visible"].Type == JTokenType.Boolean ? (bool)json["visible"] : throw new FormatException(what + ": visible is true or false."));
        var look = json["look"] == null || json["look"].Type == JTokenType.Null ? null : PNGroundLook.Parse(json["look"] as JObject ?? throw new FormatException(what + ": look is an object."), what);
        bool autoShape = Flag("autoShape");
        if (autoShape && rulesText == null) throw new FormatException(what + ": autoShape needs rules (the shaping rules it rounds with).");
        bool Has(string field) => json[field] != null && json[field].Type != JTokenType.Null;
        var work = Has("work") ? new PNWorkDemand(json["work"], what, false) : null;
        var loot = Has("loot") ? PNThingLoot.Parse(json["loot"], what) : null;
        try
        {
            return new PNGroundDefinition(id, terrain, rgb[0], rgb[1], rgb[2], Text("description", false) ?? "", visible, extends, Flag("indestructible"), below, shapes,
                rulesText == null ? default : Id(rulesText, "rules"), order, look) { ExtendsDepth = extendsDepth, Provides = provides, AutoShape = autoShape, Work = work, Loot = loot };
        }
        catch (ArgumentException error) { throw new FormatException(what + ": " + error.Message); }
    }

    // Merges an entry over its parent's effective fields: top-level fields replace, `look` is merged one level deeper (a child that only lists `surfaces` keeps the parent's ink and edge).
    public static JObject Merge(JObject parent, JObject child)
    {
        var merged = (JObject)parent.DeepClone();
        foreach (var p in child.Properties())
        {
            if (p.Name == "id" || p.Name == "extends") continue;
            if (p.Name == "look" && merged["look"] is JObject parentLook && p.Value is JObject childLook)
            {
                var look = (JObject)parentLook.DeepClone();
                foreach (var q in childLook.Properties()) look[q.Name] = q.Value.DeepClone();
                merged["look"] = look;
            }
            else merged[p.Name] = p.Value.DeepClone();
        }
        return merged;
    }
}

// How a material is drawn (4.4, 5.3, 5.4). Mode `baked` (GS4/GS5) or `drawn` (GS6: block `drawn`, PNGroundDrawn). A `drawn` material still lists its surfaces: the `strokes` kind fills its inside
// from them and a cell a `frames` material has no frame for is drawn `baked`.
public sealed class PNGroundLook
{
    public static readonly string[] Fields = { "mode", "ink", "edge", "surfaces", "surfacePatch", "surfaceBlend", "tint", "drawn" };
    public static readonly string[] EdgeFields = { "soften", "noise", "noiseScale", "overlap", "shadow" };
    public const double MaxNoise = .1, MaxSoften = .5, MaxOverlap = .5, MaxNoiseScale = 16, MaxPatch = 64, MaxWeight = 1000;
    public const int MaxImagePath = 128;
    public string Mode { get; }
    // An ink of the shared registry `inks`; default = no ink.
    public EveId Ink { get; }
    public double Soften { get; }
    public double Noise { get; }
    public double NoiseScale { get; }
    public double Overlap { get; }
    public double Shadow { get; }
    public IReadOnlyList<PNGroundSurface> Surfaces { get; }
    public double SurfacePatch { get; }
    public double SurfaceBlend { get; }
    public string Tint { get; }
    // Mode `drawn` only (GS6).
    public PNGroundDrawn Drawn { get; }

    private PNGroundLook(string mode, EveId ink, double[] edge, PNGroundSurface[] surfaces, double patch, double blend, string tint, PNGroundDrawn drawn)
    { Mode = mode; Ink = ink; Soften = edge[0]; Noise = edge[1]; NoiseScale = edge[2]; Overlap = edge[3]; Shadow = edge[4]; Surfaces = surfaces; SurfacePatch = patch; SurfaceBlend = blend; Tint = tint; Drawn = drawn; }

    public static PNGroundLook Parse(JObject json, string what)
    {
        what += " look";
        foreach (var p in json.Properties()) if (!Fields.Contains(p.Name)) throw new FormatException(what + ": unknown field " + p.Name + ".");
        if (json["mode"]?.Type != JTokenType.String) throw new FormatException(what + " needs mode.");
        string mode = (string)json["mode"];
        if (mode != "baked" && mode != "drawn") throw new FormatException(what + ": mode is baked or drawn.");
        PNGroundDrawn drawn = null;
        if (mode == "drawn") drawn = PNGroundDrawn.Parse(json["drawn"] as JObject ?? throw new FormatException(what + ": mode drawn needs a drawn block."), what);
        else if (json["drawn"] != null && json["drawn"].Type != JTokenType.Null) throw new FormatException(what + ": a drawn block needs mode drawn.");
        EveId ink = default;
        if (json["ink"] != null && json["ink"].Type != JTokenType.Null)
        {
            if (json["ink"].Type != JTokenType.String || !EveId.TryParse((string)json["ink"], out ink)) throw new FormatException(what + ": ink is an ink id or null.");
        }
        var edge = new[] { .04, .05, .25, .06, .5 };
        if (json["edge"] != null)
        {
            var obj = json["edge"] as JObject ?? throw new FormatException(what + ": edge is an object.");
            foreach (var p in obj.Properties())
            {
                int i = Array.IndexOf(EdgeFields, p.Name); if (i < 0) throw new FormatException(what + ": unknown edge field " + p.Name + ".");
                edge[i] = Number(p.Value, what + " edge." + p.Name);
            }
        }
        if (edge[0] < 0 || edge[0] > MaxSoften) throw new FormatException(what + ": edge.soften is 0 to " + MaxSoften + " m.");
        if (edge[1] < 0 || edge[1] > MaxNoise) throw new FormatException(what + ": edge.noise is 0 to " + MaxNoise + " m (the edge never leaves where it was built).");
        if (edge[2] <= 0 || edge[2] > MaxNoiseScale) throw new FormatException(what + ": edge.noiseScale is above 0 and at most " + MaxNoiseScale + " m.");
        if (edge[3] < 0 || edge[3] > MaxOverlap) throw new FormatException(what + ": edge.overlap is 0 to " + MaxOverlap + " m.");
        if (edge[4] < 0 || edge[4] > 1) throw new FormatException(what + ": edge.shadow is 0 to 1.");
        var surfaces = new List<PNGroundSurface>();
        var list = json["surfaces"] as JArray ?? throw new FormatException(what + " needs surfaces (1 to " + PNGroundLimits.MaxSurfaces + ").");
        if (list.Count < 1 || list.Count > PNGroundLimits.MaxSurfaces) throw new FormatException(what + " has 1 to " + PNGroundLimits.MaxSurfaces + " surfaces.");
        foreach (var token in list)
        {
            var obj = token as JObject ?? throw new FormatException(what + ": a surface is an object.");
            foreach (var p in obj.Properties()) if (p.Name != "image" && p.Name != "weight") throw new FormatException(what + ": unknown surface field " + p.Name + ".");
            if (obj["image"]?.Type != JTokenType.String) throw new FormatException(what + ": a surface needs its image.");
            string image = (string)obj["image"];
            CheckImage(image, what);
            double weight = Number(obj["weight"] ?? throw new FormatException(what + ": a surface needs its weight."), what + " surface weight");
            if (weight <= 0 || weight > MaxWeight) throw new FormatException(what + ": a surface weight is above 0 and at most " + MaxWeight + ".");
            if (surfaces.Any(s => s.Image == image)) throw new FormatException(what + ": surface " + image + " is listed twice.");
            surfaces.Add(new PNGroundSurface(image, weight));
        }
        double patch = json["surfacePatch"] == null ? 3 : Number(json["surfacePatch"], what + " surfacePatch");
        if (patch <= 0 || patch > MaxPatch) throw new FormatException(what + ": surfacePatch is above 0 and at most " + MaxPatch + " m.");
        double blend = json["surfaceBlend"] == null ? .4 : Number(json["surfaceBlend"], what + " surfaceBlend");
        if (blend < 0 || blend > 1) throw new FormatException(what + ": surfaceBlend is 0 to 1.");
        string tint = json["tint"] == null ? "#ffffff" : json["tint"].Type == JTokenType.String ? (string)json["tint"] : throw new FormatException(what + ": tint is a colour.");
        PNGroundColor.Parse(tint, "tint");
        return new PNGroundLook(mode, ink, edge, surfaces.ToArray(), patch, blend, tint, drawn);
    }

    // A path inside the pack: relative, forward slashes, no `..`, a .png file.
    public static void CheckImage(string image, string what)
    {
        if (string.IsNullOrEmpty(image) || image.Length > MaxImagePath || image.StartsWith("/") || image.Contains("\\") || image.Contains(":") || image.Split('/').Any(part => part.Length == 0 || part == "." || part == "..") ||
            !image.EndsWith(".png", StringComparison.Ordinal)) throw new FormatException(what + ": image " + image + " is a relative .png path inside the pack.");
    }

    private static double Number(JToken token, string what)
    {
        if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException(what + " is a number.");
        double v = (double)token; if (double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException(what + " is a finite number."); return v;
    }

    public JObject ToJson()
    {
        var json = new JObject
        {
            ["mode"] = Mode, ["ink"] = Ink.IsValid ? (JToken)Ink.ToString() : JValue.CreateNull(),
            ["edge"] = new JObject { ["soften"] = Soften, ["noise"] = Noise, ["noiseScale"] = NoiseScale, ["overlap"] = Overlap, ["shadow"] = Shadow },
            ["surfaces"] = new JArray(Surfaces.Select(s => new JObject { ["image"] = s.Image, ["weight"] = s.Weight })), ["surfacePatch"] = SurfacePatch, ["surfaceBlend"] = SurfaceBlend, ["tint"] = Tint
        };
        if (Drawn != null) json["drawn"] = Drawn.ToJson();
        return json;
    }
}

public sealed class PNGroundSurface
{
    public string Image { get; }
    public double Weight { get; }
    public PNGroundSurface(string image, double weight) { Image = image; Weight = weight; }
}

public static class PNGridIds
{
    // The world feature every grid world has (registered in PNContentModule).
    public static readonly EveId GridWorldFeature = EveId.Parse("project_n:grid_world");
    public static readonly EveId Grass = EveId.Parse("project_n:grass");
    public static readonly EveId Sand = EveId.Parse("project_n:sand");
    public static readonly EveId Stone = EveId.Parse("project_n:stone");
    // The floor of the roguelite room maps (the violet of the first scene room).
    public static readonly EveId RoomFloor = EveId.Parse("project_n:room_floor");
    // Nothing under the cell: no floor, cannot be walked on. Since GS1 an empty ground cell IS this; the material stays registered because format 1 maps and saves write empty cells with it.
    public static readonly EveId Void = EveId.Parse("project_n:void");
    public static readonly EveId FlatMap = EveId.Parse("project_n:flat");
    public static readonly EveId TestMazeMap = EveId.Parse("project_n:test_maze");
    public static readonly EveId SandboxTestFlat = EveId.Parse("project_n:sandbox_test_flat");
    public static readonly EveId SandboxTestMaze = EveId.Parse("project_n:sandbox_test_maze");
    public static readonly EveId SquareShape = EveId.Parse(PNGroundShape.SquareId);
}
