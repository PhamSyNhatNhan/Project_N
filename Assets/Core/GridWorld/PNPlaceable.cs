using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Placeable things of a grid world (Docs/SandboxPlan.md, step G3): a wall, a crafting table, a bush that is put down and broken. Kind `placeable` of the shared `instances` registry. A definition holds the tuning
//     (footprint in cells, whether it blocks the way, how much it takes to break it, the spawn rules it carries for the future spawner) and names a LOGIC class that decides what happens when it is broken. Logic
//     does not own the footprint: the cells are the single truth, so a placed thing that blocks the way turns its footprint cells solid (rule 2 of the plan: nothing blocks a body that the grid does not know about),
//     and the wall mesh and colliders follow from the cells like any other wall. `PNGridPlacements` keeps the list of what is placed and goes through the edit gateway (PNGridEditor) for every cell it changes.
// VI: Vật đặt của world lưới (G3): kind `placeable` của registry `instances`. Định nghĩa giữ phần chỉnh (dấu chân, chặn đường, độ bền, luật sinh) và chọn LỚP LOGIC cho việc xảy ra khi bị phá. Ô là sự thật duy nhất:
//     vật chặn đường biến các ô dấu chân thành ô đặc qua cổng sửa ô, mesh và collider theo ô.
public static class PNPlaceableLimits
{
    public const int MaxFootprint = 16, MaxHealth = 100000, MaxPlaced = 100000, MaxText = 128;
    public const double MaxSpawnRateScale = 4, MaxSafetyRadius = 32;
}

// EN: The `data` payload of a placeable. Required: footprint ({"width","depth"} in cells, 1 to 16). Optional: blocksPath (default true), blocksSight (false), breakable (true), health (10, 1 to 100000, needs
//     breakable), spawnBlock (false: monsters do not spawn within safetyRadius), spawnRateScale (1, 0 to 4: scales the spawn rate within safetyRadius), safetyRadius (0, metres, 0 to 32), work ({"types","left","minPower","enemy"}, see PNWorkDemand: a thing that can be brought down by work packets), interactable, loot, station (IT7: the crafting station it is), params (for the logic class).
//     PL1 (Docs/PlaceablePlan.md 3.1): tier ("floor" | "stand" (default) | "top" | "hang"; only a standing thing blocks the way, so blocksPath defaults to false elsewhere; a hanging thing is one cell deep),
//     provides ([{"tag", "at": "footprint" | "top" | "faces"}], at most 16; a top or faces only on a standing thing), requires ([{"rule", ...arguments}], at most 8; registered placement rules; a top or
//     hanging thing needs at least one; without it a floor or standing thing needs buildable ground), origin ([x, z]: the footprint cell under the pointer, unturned; default the centre).
//     PL3: dislodge ("drop" default: broken like any break when its requires no longer hold; "vanish": taken away).
//     PL2: small ({"circle": r} or {"box": [w, d]} in metres, instead of footprint; tier floor (default) or top; never blocks the way; placed by a fine position), a top's area ([x0, z0, x1, z1] metres).
//     PL8: ambience ([zones] around the thing, at most 2, rect or circle relative to its centre; see PNAmbienceZone).
//     TW1 (Docs/ToolWorkPlan.md): loot (a table id, "self" = the item that places it, or {"item","count"}), becomes (the placeable that takes its place once broken), pickup ({"loot","becomes"}: taken by
//     hand, see PNThingPickup). TW5: PNGridPlacements.Break puts what it becomes in its place, PickUp takes it by hand.
//     PL7: decor (false; true = only to look at: small, floor, none of interactable/station/requires/provides/dislodge/blocks*/spawn*; see Decor). A decor may name health and loot (breakable then
//     defaults to true): they apply to a player's placed copy only, so a player can break what they put down; map decor has no id and is never hit.
//     blocksSight, spawnBlock, spawnRateScale and safetyRadius are data for the spawner and the sight rules of later steps; this step only stores and validates them.
public sealed class PNPlaceableRound
{
    public const double MaxRadius = 8;
    public double Radius { get; } public double X { get; } public double Z { get; }
    public PNPlaceableRound(JToken token)
    {
        var obj = token as JObject ?? throw new FormatException("placeable round is an object."); foreach (var p in obj.Properties()) if (p.Name != "radius" && p.Name != "at") throw new FormatException("Unknown placeable round field: " + p.Name);
        Radius = Metres(obj["radius"]); if (Radius < .05 || Radius > MaxRadius) throw new FormatException("placeable round.radius is 0.05 to " + MaxRadius + " m.");
        if (obj["at"] == null) return; if (!(obj["at"] is JArray at) || at.Count != 2) throw new FormatException("placeable round.at is [x, z]."); X = Metres(at[0]); Z = Metres(at[1]); if (Math.Abs(X) > MaxRadius || Math.Abs(Z) > MaxRadius) throw new FormatException("placeable round.at is within " + MaxRadius + " m of the middle.");
    }
    private static double Metres(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) && !double.IsNaN((double)t) && !double.IsInfinity((double)t) ? (double)t : throw new FormatException("placeable round is in metres.");
}

public sealed class PNPlaceableSettings
{
    public int Width { get; }
    public int Depth { get; }
    public bool BlocksPath { get; }
    public bool BlocksSight { get; }
    public bool Breakable { get; }
    public int Health { get; }
    public bool SpawnBlock { get; }
    public double SpawnRateScale { get; }
    public double SafetyRadius { get; }
    // Null for a thing that takes no work. Work and health are separate ways to bring a thing down; either one running out breaks it.
    [JsonIgnore] public PNWorkDemand Work { get; }
    // The id of the registered interactable definition this thing carries (G9c), or null. A thing with one gets a world object (key) and a PNInteractable when it is placed.
    [JsonIgnore] public string Interactable { get; }
    // IT3: what the thing gives when it is broken (not when it is taken away), or null: a loot table, itself or an item (PNThingLoot). The grid world only carries it; the game's drop service reads it.
    [JsonIgnore] public PNThingLoot Loot { get; }
    // TW1 (Docs/ToolWorkPlan.md 3.1): the placeable that stands in its place after it is broken, or null; what a bare hand takes, or null.
    [JsonIgnore] public EveId? Becomes { get; }
    [JsonIgnore] public PNThingPickup Pickup { get; }
    // IT7: the registered crafting station this thing is (Docs/ItemFoundationPlan.md 3.10), or null.
    [JsonIgnore] public string Station { get; }
    [JsonIgnore] public JToken Params { get; }
    // PL1: the tier, the tags it provides, the conditions it requires, the origin cell (null = the centre).
    public PNPlaceTier Tier { get; }
    [JsonIgnore] public IReadOnlyList<PNPlacementProvide> Provides { get; }
    [JsonIgnore] public IReadOnlyList<PNPlacementRequire> Requires { get; }
    [JsonIgnore] public (int X, int Z)? Origin { get; }
    // PL2: a small thing placed freely by fine position (Docs/PlaceablePlan.md decision 8); null for a thing on cells. Its Width and Depth are 1 and unused.
    [JsonIgnore] public PNSmallSize Small { get; }
    // PL3: what happens when its `requires` no longer hold ("drop" default, "vanish").
    public PNDislodge Dislodge { get; }
    // PL4: its 2D picture (Docs/PlaceablePlan.md 3.6); null = the placeholder marker as before.
    [JsonIgnore] public PNPlaceableLook Look { get; }
    // Instead of a look: several pictures hung round its middle, some of them moving (a floating counter, something for sale). The same pieces a map's backdrop is made of (PNMapBackdropPiece), `at` counted from the middle of the
    // thing in metres; drawn by every machine from its own clock. Empty when it has none.
    public const int MaxPieces = 48;
    [JsonIgnore] public IReadOnlyList<PNMapBackdropPiece> Pieces { get; } = Array.Empty<PNMapBackdropPiece>();
    // A round body nobody walks through, in metres: { "radius", "at": [x, z] from the middle }; null = none. For a thing that keeps its cells open (`blocksPath` false); path finding leads round it (PNPathClosures), nothing else of the cells changes.
    [JsonIgnore] public PNPlaceableRound Round { get; }
    // PL7 (Docs/PlaceablePlan.md 3.9): only to look at. A decor is small (placed by a fine position), lies on the floor, takes no room (other things and decor overlap it), blocks nothing, has no
    // conditions; it has no interactable or station. From a map or a scatter step it goes into the chunk's decor list (PNGridWorldData, no id, no code, never broken); a player's goes
    // into the placed list like any thing, needs only reach and room in the world's count, and breaks by its health (and drops its loot) like any thing when the decor names them.
    public bool Decor { get; }
    // PL8 (Docs/PlaceablePlan.md 3.10): ambience zones around the thing; empty when it has none. A map decor does not show them (only a placed copy).
    [JsonIgnore] public IReadOnlyList<PNAmbienceZone> Ambience { get; }

    // `pack`: the namespace a look picture without a pack is read from (the definition id's namespace).
    public PNPlaceableSettings(JToken data, string pack = "project_n")
    {
        var obj = data as JObject ?? throw new FormatException("A placeable's data is an object.");
        foreach (var property in obj.Properties())
            if (Array.IndexOf(Fields, property.Name) < 0) throw new FormatException("Unknown placeable field: " + property.Name);
        if (obj["decor"] != null && obj["decor"].Type != JTokenType.Boolean) throw new FormatException("placeable decor must be a boolean.");
        Decor = obj["decor"] != null && (bool)obj["decor"];
        if (Decor)
        {
            if (obj["small"] == null) throw new FormatException("a decor placeable is small ({\"circle\": r} or {\"box\": [w, d]} in metres): it is placed by a fine position.");
            foreach (var field in new[] { "interactable", "station", "requires", "provides", "dislodge", "blocksPath", "blocksSight", "spawnBlock", "spawnRateScale", "safetyRadius" })
                if (obj[field] != null) throw new FormatException("a decor placeable has no " + field + " (it is only to look at).");
            if (obj["tier"] != null && (string)obj["tier"] != "floor") throw new FormatException("a decor placeable lies on the floor tier.");
        }
        if (obj["small"] != null)
        {
            if (obj["footprint"] != null) throw new FormatException("a placeable has a footprint (cells) or small (metres), not both.");
            Small = new PNSmallSize(obj["small"]); Width = Depth = 1;
        }
        else
        {
            if (!(obj["footprint"] is JObject foot)) throw new FormatException("placeable footprint is required ({\"width\",\"depth\"}), or small for a small thing.");
            foreach (var property in foot.Properties()) if (property.Name != "width" && property.Name != "depth") throw new FormatException("Unknown placeable footprint field: " + property.Name);
            Width = Int(foot, "width", "footprint.width"); Depth = Int(foot, "depth", "footprint.depth");
            if (Width < 1 || Width > PNPlaceableLimits.MaxFootprint || Depth < 1 || Depth > PNPlaceableLimits.MaxFootprint)
                throw new FormatException("placeable footprint is 1 to " + PNPlaceableLimits.MaxFootprint + " cells on a side.");
        }
        if (obj["tier"] == null) Tier = Small != null ? PNPlaceTier.Floor : PNPlaceTier.Stand;
        else if (obj["tier"].Type != JTokenType.String || !PNPlacementLimits.TryTier((string)obj["tier"], out var tier)) throw new FormatException("placeable tier is floor, stand, top or hang.");
        else Tier = tier;
        if (Small != null && Tier != PNPlaceTier.Floor && Tier != PNPlaceTier.Top) throw new FormatException("a small placeable lies on the floor or on a top (tier floor or top).");
        if (Tier == PNPlaceTier.Hang && Depth != 1) throw new FormatException("a hanging placeable is one cell deep (footprint.depth 1).");
        BlocksPath = Bool(obj, "blocksPath", Tier == PNPlaceTier.Stand);
        if (BlocksPath && Tier != PNPlaceTier.Stand) throw new FormatException("only a standing placeable blocks the way.");
        BlocksSight = Bool(obj, "blocksSight", false); Breakable = Bool(obj, "breakable", !Decor || obj["health"] != null); SpawnBlock = Bool(obj, "spawnBlock", false);
        Health = obj["health"] == null ? 10 : Int(obj, "health", "health");
        if (Health < 1 || Health > PNPlaceableLimits.MaxHealth) throw new FormatException("placeable health is 1 to " + PNPlaceableLimits.MaxHealth + ".");
        if (!Breakable && obj["health"] != null) throw new FormatException("placeable health needs breakable.");
        SpawnRateScale = obj["spawnRateScale"] == null ? 1 : Number(obj, "spawnRateScale");
        if (SpawnRateScale < 0 || SpawnRateScale > PNPlaceableLimits.MaxSpawnRateScale) throw new FormatException("placeable spawnRateScale is 0 to " + PNPlaceableLimits.MaxSpawnRateScale + ".");
        SafetyRadius = obj["safetyRadius"] == null ? 0 : Number(obj, "safetyRadius");
        if (SafetyRadius < 0 || SafetyRadius > PNPlaceableLimits.MaxSafetyRadius) throw new FormatException("placeable safetyRadius is 0 to " + PNPlaceableLimits.MaxSafetyRadius + " metres.");
        if (obj["work"] != null) Work = new PNWorkDemand(obj["work"]);
        // PL8: ambience zones around the thing (rect or circle relative to its centre, at most 2); drawn by each machine while the thing stands.
        Ambience = obj["ambience"] == null ? (IReadOnlyList<PNAmbienceZone>)Array.Empty<PNAmbienceZone>() : PNAmbienceZone.ParseList(obj["ambience"], true);
        if (obj["interactable"] != null)
        {
            if (obj["interactable"].Type != JTokenType.String || !EveId.TryParse((string)obj["interactable"], out var interactableId)) throw new FormatException("placeable interactable must be a registered interactable definition id.");
            Interactable = interactableId.ToString();
        }
        if (obj["loot"] != null) Loot = PNThingLoot.Parse(obj["loot"], "placeable");
        if (obj["becomes"] != null) Becomes = PNThingPickup.ReadBecomes(obj["becomes"], "placeable");
        if (obj["pickup"] != null)
        {
            Pickup = new PNThingPickup(obj["pickup"]);
            if (Pickup.Loot == null && Loot == null) throw new FormatException("placeable pickup needs loot (its own or the thing's): a hand takes something.");
        }
        if (obj["station"] != null)
        {
            if (obj["station"].Type != JTokenType.String || !EveId.TryParse((string)obj["station"], out var stationId)) throw new FormatException("placeable station must be a registered station id.");
            Station = stationId.ToString();
        }
        if (obj["params"] != null && !(obj["params"] is JObject)) throw new FormatException("placeable params must be an object.");
        Params = obj["params"]?.DeepClone();
        Provides = ParseProvides(obj["provides"], Tier);
        Requires = ParseRequires(obj["requires"]);
        if (obj["look"] != null) Look = new PNPlaceableLook(obj["look"], pack);
        if (obj["pieces"] != null)
        {
            if (!(obj["pieces"] is JArray list) || list.Count < 1 || list.Count > MaxPieces) throw new FormatException("placeable pieces is a list of 1 to " + MaxPieces + " pictures."); if (Look != null || Small != null || Decor) throw new FormatException("a placeable with pieces stands on cells and has no look.");
            Pieces = list.Select(x => new PNMapBackdropPiece(x)).ToArray(); if (Pieces.Any(x => x.Layer == PNBackdropLayer.Under || x.Beyond != 1)) throw new FormatException("a placeable's piece has the layer floor or stand, and no beyond.");
        }
        if (obj["round"] != null) { Round = new PNPlaceableRound(obj["round"]); if (BlocksPath || Small != null || Decor) throw new FormatException("a placeable with a round body takes cells and keeps them open (blocksPath false)."); }
        if (obj["dislodge"] == null) Dislodge = PNDislodge.Drop;
        else if (obj["dislodge"].Type == JTokenType.String && (string)obj["dislodge"] == "drop") Dislodge = PNDislodge.Drop;
        else if (obj["dislodge"].Type == JTokenType.String && (string)obj["dislodge"] == "vanish") Dislodge = PNDislodge.Vanish;
        else throw new FormatException("placeable dislodge is drop or vanish.");
        if ((Tier == PNPlaceTier.Top || Tier == PNPlaceTier.Hang) && Requires.Count == 0) throw new FormatException("a top or hanging placeable needs at least one requires entry (what holds it).");
        if (obj["origin"] != null)
        {
            if (Small != null) throw new FormatException("a small placeable has no origin cell (it is placed by its centre).");
            if (!(obj["origin"] is JArray origin) || origin.Count != 2 || origin.Any(t => t.Type != JTokenType.Integer)) throw new FormatException("placeable origin is [x, z] in footprint cells.");
            int ox = (int)(long)origin[0], oz = (int)(long)origin[1];
            if (ox < 0 || ox >= Width || oz < 0 || oz >= Depth) throw new FormatException("placeable origin lies inside the footprint.");
            Origin = (ox, oz);
        }
    }
    private static IReadOnlyList<PNPlacementProvide> ParseProvides(JToken token, PNPlaceTier tier)
    {
        if (token == null) return Array.Empty<PNPlacementProvide>();
        if (!(token is JArray list) || list.Count > PNPlacementLimits.MaxProvides) throw new FormatException("placeable provides is a list of at most " + PNPlacementLimits.MaxProvides + " entries.");
        var result = new List<PNPlacementProvide>();
        foreach (var item in list)
        {
            if (!(item is JObject entry)) throw new FormatException("a provides entry is {\"tag\", \"at\"}.");
            foreach (var property in entry.Properties()) if (property.Name != "tag" && property.Name != "at" && property.Name != "area") throw new FormatException("Unknown provides field: " + property.Name);
            if (entry["tag"]?.Type != JTokenType.String || !EveId.TryParse((string)entry["tag"], out var tag)) throw new FormatException("a provides entry needs a placement tag id in tag.");
            var atText = entry["at"]?.Type == JTokenType.String ? (string)entry["at"] : null;
            PNProvideAt at = atText == "footprint" ? PNProvideAt.Footprint : atText == "top" ? PNProvideAt.Top : atText == "faces" ? PNProvideAt.Faces : throw new FormatException("a provides entry's at is footprint, top or faces.");
            if (at != PNProvideAt.Footprint && tier != PNPlaceTier.Stand) throw new FormatException("only a standing placeable provides a top or faces (one level of support).");
            if (result.Any(x => x.Tag == tag && x.At == at)) throw new FormatException("provides lists " + tag + " at " + atText + " twice.");
            (double, double, double, double)? area = null;
            if (entry["area"] != null)
            {
                if (at != PNProvideAt.Top) throw new FormatException("only a top has an area.");
                if (!(entry["area"] is JArray box) || box.Count != 4 || box.Any(t => t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) throw new FormatException("a top area is [x0, z0, x1, z1] in metres from the footprint centre.");
                var v = box.Select(t => t.Value<double>()).ToArray();
                if (v.Any(x => double.IsNaN(x) || Math.Abs(x) > PNPlacementLimits.MaxAreaMetres) || !(v[0] < v[2]) || !(v[1] < v[3]))
                    throw new FormatException("a top area has x0 < x1 and z0 < z1, each within " + PNPlacementLimits.MaxAreaMetres + " metres of the centre.");
                area = (v[0], v[1], v[2], v[3]);
            }
            result.Add(new PNPlacementProvide(tag, at, area));
        }
        return result.AsReadOnly();
    }
    private static IReadOnlyList<PNPlacementRequire> ParseRequires(JToken token)
    {
        if (token == null) return Array.Empty<PNPlacementRequire>();
        if (!(token is JArray list) || list.Count > PNPlacementLimits.MaxRequires) throw new FormatException("placeable requires is a list of at most " + PNPlacementLimits.MaxRequires + " entries.");
        var result = new List<PNPlacementRequire>();
        foreach (var item in list)
        {
            if (!(item is JObject entry)) throw new FormatException("a requires entry is {\"rule\", ...arguments}.");
            if (entry["rule"]?.Type != JTokenType.String || !EveId.TryParse((string)entry["rule"], out var rule)) throw new FormatException("a requires entry needs a placement rule id in rule.");
            var args = (JObject)entry.DeepClone(); args.Remove("rule");
            if (args.ToString(Formatting.None).Length > PNPlacementLimits.MaxArgsChars) throw new FormatException("a requires entry's arguments are at most " + PNPlacementLimits.MaxArgsChars + " characters.");
            result.Add(new PNPlacementRequire(rule, args));
        }
        return result.AsReadOnly();
    }
    private static readonly string[] Fields = { "footprint", "blocksPath", "blocksSight", "breakable", "health", "spawnBlock", "spawnRateScale", "safetyRadius", "work", "interactable", "loot", "station", "params", "tier", "provides", "requires", "origin", "small", "dislodge", "look", "decor", "ambience", "becomes", "pickup", "pieces", "round" };
    private static int Int(JObject obj, string field, string name)
        => obj[field]?.Type == JTokenType.Integer ? checked(obj[field].Value<int>()) : throw new FormatException("placeable " + name + " must be an integer.");
    private static bool Bool(JObject obj, string field, bool fallback)
        => obj[field] == null ? fallback : obj[field].Type == JTokenType.Boolean ? obj[field].Value<bool>() : throw new FormatException("placeable " + field + " must be a boolean.");
    private static double Number(JObject obj, string field)
    {
        var token = obj[field];
        if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)) throw new FormatException("placeable " + field + " must be a number.");
        double value = token.Value<double>();
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new FormatException("placeable " + field + " must be finite.");
        return value;
    }
}

// What the logic class sees when a placed thing is broken. The cells of the footprint are already free (if the thing blocked the way); the logic changes the world only through the editor.
public sealed class PNPlaceableBreakContext
{
    public PNGridWorldData Data { get; }
    public PNGridEditor Editor { get; }
    public PNPlacedObject Object { get; }
    public JToken Params { get; }
    public PNPlaceableBreakContext(PNGridWorldData data, PNGridEditor editor, PNPlacedObject placed, JToken parameters) { Data = data; Editor = editor; Object = placed; Params = parameters; }
}

public interface IPNPlaceableLogic { void Broken(PNPlaceableBreakContext context); }

// The default logic: the thing is gone and nothing else changes.
public sealed class PNPlaceableVanishLogic : IPNPlaceableLogic { public void Broken(PNPlaceableBreakContext context) { } }

// A sample logic: the ground under the footprint becomes another ground type (params: {"ground": "namespace:id"}).
public sealed class PNPlaceableLeaveGroundLogic : IPNPlaceableLogic
{
    public static void ValidateParams(JToken parameters)
    {
        var obj = parameters as JObject ?? throw new FormatException("placeable leave_ground needs params {\"ground\"}.");
        foreach (var property in obj.Properties()) if (property.Name != "ground") throw new FormatException("Unknown leave_ground param: " + property.Name);
        if (obj["ground"]?.Type != JTokenType.String || !EveId.TryParse(obj["ground"].Value<string>(), out _)) throw new FormatException("leave_ground ground must be a registered ground id.");
    }
    public static void ValidateReferences(JToken data, PNContentReferenceContext context)
    {
        var parameters = (data as JObject)?["params"] as JObject;
        if (parameters != null) context.Require<PNGroundDefinition>(parameters["ground"], "placeable params.ground");
    }
    public void Broken(PNPlaceableBreakContext context)
    {
        var id = (string)(context.Params as JObject)?["ground"]; if (id == null) return;
        int index = -1; for (int i = 0; i < context.Data.Palette.Count; i++) if (context.Data.Palette[i] == id) { index = i; break; }
        if (index < 0) return;   // this world's palette does not have the ground: the thing just vanishes
        var batch = new PNGridEditBatch(); var o = context.Object; var data = context.Data; int f = data.GroundFactor;
        // GS3 (Docs/GroundSurfacePlan.md 6): every ground cell under the footprint gets the ground as its TOP layer, a full square, over what it had (a full stack has its top replaced). A cell whose top is already
        // that ground as a plain square keeps its stack. The void stays the old meaning: the cell becomes empty.
        for (int gz = o.Z / f; gz <= (o.Z + o.CellsZ - 1) / f; gz++) for (int gx = o.X / f; gx <= (o.X + o.CellsX - 1) / f; gx++)
        {
            int x = gx * f, z = gz * f;
            if (index == data.VoidIndex) { batch.AddGround(x, z, index); continue; }
            int n = data.LayerCount(gx, gz); var square = PNGroundLayer.Square((ushort)index);
            if (n > 0 && data.Layer(gx, gz, n - 1) == square) continue;
            if (n == 0) batch.Add(PNGridEdit.GroundStack(x, z, new[] { square }));
            else batch.Add(PNGridEdit.SetLayer(x, z, n < PNGroundLimits.MaxLayers ? n : n - 1, square));
        }
        context.Editor.Submit(batch);
    }
}

public sealed class PNPlaceableDefinition : PNInstanceDefinition
{
    public const string KindName = "placeable";
    public override string Kind => KindName;
    [JsonIgnore] public PNPlaceableSettings Settings { get; }
    private readonly Func<IPNPlaceableLogic> create;
    private readonly Action<JToken> validateParams;
    private readonly Action<JToken, PNContentReferenceContext> references;
    private IPNPlaceableLogic logic;
    [JsonIgnore] public IPNPlaceableLogic Logic => logic ?? (logic = Make());

    // validateParams checks the logic class's own `params` object (null = the logic takes none).
    public PNPlaceableDefinition(EveId id, Type logicType, Func<IPNPlaceableLogic> create, JToken data, Action<JToken> validateParams = null, Action<JToken, PNContentReferenceContext> references = null)
        : base(id, RequireLogic(logicType), data, (payload, hub) => Check(payload, validateParams, id.Namespace), input => { }, WithWork(references))
    {
        this.create = create ?? throw new ArgumentNullException(nameof(create));
        this.validateParams = validateParams; this.references = references;
        Settings = Check(data, validateParams, id.Namespace);
    }
    // The work types a thing names must be registered, besides whatever its logic class references.
    private static Action<JToken, PNContentReferenceContext> WithWork(Action<JToken, PNContentReferenceContext> logic)
        => (data, context) =>
        {
            logic?.Invoke(data, context);
            var work = (data as JObject)?["work"];
            if (work != null) new PNWorkDemand(work).ValidateReferences(context);
            var interactable = (data as JObject)?["interactable"];
            if (interactable != null) context.Require<PNInteractableDefinition>(interactable, "placeable interactable");
            var loot = (data as JObject)?["loot"];
            if (loot != null) PNThingLoot.Parse(loot, "placeable").ValidateReferences(context, "placeable loot");
            var becomes = (data as JObject)?["becomes"];
            if (becomes != null) context.Require<PNPlaceableDefinition>(becomes, "placeable becomes");
            if ((data as JObject)?["pickup"] is JObject hand)
            {
                var pickup = new PNThingPickup(hand);
                pickup.Loot?.ValidateReferences(context, "placeable pickup loot");
                if (pickup.Becomes.HasValue) context.Require<PNPlaceableDefinition>(pickup.Becomes.Value, "placeable pickup becomes");
            }
            var station = (data as JObject)?["station"];
            if (station != null) context.Require<PNStationDefinition>(station, "placeable station");
            var ambience = (data as JObject)?["ambience"];
            if (ambience != null) foreach (var zone in PNAmbienceZone.ParseList(ambience, true)) zone.ValidateReferences(context);
            // PL4b: a look that names an ink names a registered ink (no field = PNPlaceableLook.DefaultInk, checked by the smoke suite for the base content; null = none).
            var lookInk = ((data as JObject)?["look"] as JObject)?["ink"];
            if (lookInk != null && lookInk.Type == JTokenType.String) context.Require<PNInkDefinition>(lookInk, "placeable look ink");
            // PL1: the tags it provides are registered; each condition names a registered rule that accepts its arguments.
            if ((data as JObject)?["provides"] is JArray provides) foreach (var entry in provides) context.Require<PNPlacementTagDefinition>(entry["tag"], "placeable provides tag");
            if ((data as JObject)?["requires"] is JArray requires)
                foreach (var entry in requires.OfType<JObject>())
                {
                    var ruleId = context.Read(entry["rule"], "placeable requires rule");
                    context.Require<PNPlacementRuleDefinition>(ruleId, "placeable requires rule");
                    var args = (JObject)entry.DeepClone(); args.Remove("rule");
                    context.Registry.PlacementRules().Get(ruleId).Rule.Validate(args, context);
                }
        };
    private static PNPlaceableSettings Check(JToken data, Action<JToken> validateParams, string pack = "project_n")
    {
        var settings = new PNPlaceableSettings(data, pack);
        if (validateParams != null) validateParams(settings.Params);
        else if (settings.Params != null && settings.Params.HasValues) throw new FormatException("this placeable takes no params.");
        return settings;
    }
    private IPNPlaceableLogic Make()
    {
        var made = create();
        if (made == null || made.GetType() != ImplementationType) throw new InvalidOperationException("Placeable " + Id + " logic factory must return a " + ImplementationType.Name + ".");
        return made;
    }
    private static Type RequireLogic(Type type)
    {
        if (type == null || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters || !typeof(IPNPlaceableLogic).IsAssignableFrom(type))
            throw new ArgumentException("Placeable implementation must be a concrete IPNPlaceableLogic class.");
        return type;
    }
    public override PNInstanceDefinition Derive(EveId id, JToken data, JObject entry) => new PNPlaceableDefinition(id, ImplementationType, create, data, validateParams, references);
}

public static class PNPlaceableIds
{
    public static readonly EveId Vanish = EveId.Parse("project_n:placeable_vanish");
    public static readonly EveId LeaveGround = EveId.Parse("project_n:placeable_leave_ground");
    public static readonly EveId Marker = EveId.Parse("project_n:placeable_marker");
    public static readonly EveId Tree = EveId.Parse("project_n:placeable_tree");
    public static readonly EveId Rock = EveId.Parse("project_n:placeable_rock");
    public static readonly EveId Wall = EveId.Parse("project_n:placeable_wall");
    public static readonly EveId Fountain = EveId.Parse("project_n:placeable_fountain");
    // A crate that drops the loot table `project_n:loot.crate` when broken (Docs/ItemFoundationPlan.md IT3).
    public static readonly EveId LootCrate = EveId.Parse("project_n:placeable_loot_crate");
    // The interactables of a roguelite room (G10a): the start switch, a gate (three cells wide), the two shop stands.
    public static readonly EveId RoomStart = EveId.Parse("project_n:placeable_room_start");
    public static readonly EveId RoomExit = EveId.Parse("project_n:placeable_room_exit");
    public static readonly EveId ShopHeal = EveId.Parse("project_n:placeable_shop_heal");
    public static readonly EveId ShopRogue = EveId.Parse("project_n:placeable_shop_rogue");
}

// One placed thing: where its footprint starts (the lowest cell), which way it faces (0 to 3, a quarter turn each; an odd direction swaps the footprint's sides) and how much health is left.
public sealed class PNPlacedObject
{
    public int Id { get; }
    public PNPlaceableDefinition Definition { get; }
    public int X { get; }
    public int Z { get; }
    public int Direction { get; }
    public int CellsX { get; }
    public int CellsZ { get; }
    public int Health { get; internal set; }
    // The world object key a thing with an interactable is addressed by (G9c). Authored in a map (`gate_a`) or null, in which case the thing is `placed_<id>`; null for a thing without an interactable.
    public string Key { get; internal set; }
    public string EffectiveKey => Definition.Settings.Interactable == null ? null : Key ?? PNGridPlacements.GeneratedKeyPrefix + Id;
    // Work still to do before the thing is brought down (0 for a thing that takes no work). Not kept by a save on purpose (health is): a restored thing starts with all its work.
    public int WorkLeft { get; internal set; }
    // TW3 (Docs/ToolWorkPlan.md 6): what every machine is told of it. `WorkShare`: the work left as a part of 255 (255 = untouched, also for a thing that takes no work; at least 1 while it stands).
    // `WorkHits`: counts the hits of work, and wraps; a copy shakes the thing when it moved. A copy only knows the share, so its `WorkLeft` is an estimate (for the drawing).
    public byte WorkShare => told ?? PNWorkShare.Of(WorkLeft, Definition.Settings.Work?.Left ?? 0);
    public byte WorkHits { get; internal set; }
    private byte? told;
    internal void Tell(byte share, byte hits) { told = share; WorkHits = hits; WorkLeft = PNWorkShare.Left(share, Definition.Settings.Work?.Left ?? 0); }
    // PL2: a small thing's centre in fine ticks (PNPlacementFine) and its shape; X, Z and the cells are then the cells its bounds overlap. Null for a thing on cells.
    public (int X, int Z)? Fine { get; }
    public bool IsSmall => Fine != null;
    public PNPlacementShape Shape { get; }
    // PL4: which of its look's pictures it shows (0..15, modulo the look's styles; Docs/PlaceablePlan.md decision 12). Saved, stamped and sent; only the picture changes.
    public int Style { get; internal set; }
    internal PNPlacedObject(int id, PNPlaceableDefinition definition, int x, int z, int direction)
    {
        Id = id; Definition = definition; X = x; Z = z; Direction = direction;
        bool turned = (direction & 1) == 1; CellsX = turned ? definition.Settings.Depth : definition.Settings.Width; CellsZ = turned ? definition.Settings.Width : definition.Settings.Depth;
        Health = definition.Settings.Health; WorkLeft = definition.Settings.Work?.Left ?? 0;
    }
    internal PNPlacedObject(int id, PNPlaceableDefinition definition, int px, int pz, int direction, int groundFactor)
    {
        Id = id; Definition = definition; Direction = direction; Fine = (px, pz);
        Shape = PNPlacementFine.Shape(definition.Settings.Small, px, pz, direction, groundFactor);
        var cells = PNPlacementFine.Cells(Shape); X = cells.X0; Z = cells.Z0; CellsX = cells.X1 - cells.X0 + 1; CellsZ = cells.Z1 - cells.Z0 + 1;
        Health = definition.Settings.Health; WorkLeft = definition.Settings.Work?.Left ?? 0;
    }
    // PL5: a thing that is not in any list (id -1), for the hand's preview picture; a small one at fine (px, pz).
    public const int PreviewId = -1;
    public static PNPlacedObject Preview(PNPlaceableDefinition definition, int x, int z, int direction, int style)
        => new PNPlacedObject(PreviewId, definition ?? throw new ArgumentNullException(nameof(definition)), x, z, direction & 3) { Style = style };
    public static PNPlacedObject PreviewSmall(PNPlaceableDefinition definition, int px, int pz, int direction, int groundFactor, int style)
        => new PNPlacedObject(PreviewId, definition ?? throw new ArgumentNullException(nameof(definition)), px, pz, direction & 3, groundFactor) { Style = style };
    public bool Covers(int x, int z) => x >= X && x < X + CellsX && z >= Z && z < Z + CellsZ;
    // Where the thing lies in the world's local metres: its centre and its size (a small thing by its shape, a thing on cells by its footprint).
    public (float X, float Z, float SizeX, float SizeZ) Area(float cellSize)
    {
        if (!IsSmall) return ((X + CellsX * .5f) * cellSize, (Z + CellsZ * .5f) * cellSize, CellsX * cellSize, CellsZ * cellSize);
        float unit = cellSize / PNPlacementFine.CellUnits;
        return (Shape.X * unit, Shape.Z * unit, Shape.Hx * 2 * unit, Shape.Hz * 2 * unit);
    }
    public PNGridRegion Region => new PNGridRegion(X, Z, X + CellsX - 1, Z + CellsZ - 1);
    // Where it stands in the list of its kind (PNPlacedKind), so it leaves that list at once.
    internal int KindAt;
}

// The things of one definition that stand in a world now (PNGridPlacements.Kinds). A world has tens of kinds and up to 100,000 things: who looks for chests asks each kind once, not each thing.
public sealed class PNPlacedKind
{
    internal readonly List<PNPlacedObject> List = new List<PNPlacedObject>();
    public PNPlaceableDefinition Definition { get; }
    // In no particular order.
    public IReadOnlyList<PNPlacedObject> Things => List;
    internal PNPlacedKind(PNPlaceableDefinition definition) { Definition = definition; }
    internal void Add(PNPlacedObject placed) { placed.KindAt = List.Count; List.Add(placed); }
    internal void Remove(PNPlacedObject placed) { int last = List.Count - 1; var moved = List[last]; List[placed.KindAt] = moved; moved.KindAt = placed.KindAt; List.RemoveAt(last); }
}

// The placed things of one grid world. Every cell it changes goes through the edit gateway, so the navigation, the colliders and the meshes follow.
// PL1 (Docs/PlaceablePlan.md 3.2, 3.3): one check (Check) for every caller, four independent tiers per cell, and the derived indexes the rules read (who holds each tier, the hang slot of each face, the tags
// things provide). The indexes follow the list on every machine (place, restore, replica, remove); they are never saved or sent.
// PL2: small things (CheckSmall, TryPlaceSmall; a fine position) sit on the floor or on a top area, never overlap each other, and are not covered by a standing thing (or a top thing on cells).
public sealed class PNGridPlacements : IPNPlacementView
{
    private readonly PNGridWorldData data;
    private readonly PNGridEditor editor;
    private readonly Func<int, bool> buildableGround;
    private readonly Dictionary<int, PNPlacedObject> byId = new Dictionary<int, PNPlacedObject>();
    // Who holds each tier of a cell (key: cell), and each hang slot (key: cell * 4 + face).
    private readonly Dictionary<long, int> stand = new Dictionary<long, int>(), floor = new Dictionary<long, int>(), top = new Dictionary<long, int>(), hang = new Dictionary<long, int>();
    // The tags things provide: over their footprint and as a top (key: cell), on their outer faces (key: cell * 4 + face).
    private readonly Dictionary<long, List<(EveId Tag, int Id)>> footTags = new Dictionary<long, List<(EveId, int)>>(), topTags = new Dictionary<long, List<(EveId, int)>>(), faceTags = new Dictionary<long, List<(EveId, int)>>();
    private readonly Dictionary<int, IReadOnlyList<EveId>> groundTags = new Dictionary<int, IReadOnlyList<EveId>>();
    // PL2: the small things whose bounds overlap each cell (key: cell).
    private readonly Dictionary<long, List<int>> smalls = new Dictionary<long, List<int>>();
    // PL7: a player's decor per cell, only to find it (a break, a pointer); it is never asked for room.
    private readonly Dictionary<long, List<int>> decors = new Dictionary<long, List<int>>();
    // PL3: the LEANING TABLE: the things with `requires`, by block of BlockCells x BlockCells cells their cells reach into. A change asks only the blocks near it, never the whole list.
    private readonly Dictionary<long, List<int>> leaning = new Dictionary<long, List<int>>();
    public const int BlockCells = 16;
    // Every thing, by what it is and by the blocks (BlockCells) its cells reach into: nothing that runs while a world is played walks the whole list (`All`), which holds up to 100,000 things.
    private readonly Dictionary<PNPlaceableDefinition, PNPlacedKind> kinds = new Dictionary<PNPlaceableDefinition, PNPlacedKind>();
    private readonly Dictionary<long, List<PNPlacedObject>> blocks = new Dictionary<long, List<PNPlacedObject>>();
    // TW5: the things a bare hand takes, by every cell they reach into, so a player's list asks only the cells around them and never walks the things of the world.
    private readonly Dictionary<long, List<int>> pickables = new Dictionary<long, List<int>>();
    private readonly Queue<PNGridRegion> unsettled = new Queue<PNGridRegion>();
    private bool settling;
    private readonly Dictionary<string, int> byKey = new Dictionary<string, int>();
    private int nextId = 1;
    private PNPlacementContent content;
    // Keys that a thing gets by itself (`placed_<id>`); an authored key may not start with it, so the two never meet.
    public const string GeneratedKeyPrefix = "placed_";
    public event Action<PNPlacedObject> Added;
    public event Action<PNPlacedObject> Removed;
    // A thing was broken (health or work ran out, or Break was called), after its logic ran; not raised when it is only taken away. The drop service listens for loot.
    public event Action<PNPlacedObject> Broke;
    // G9c part 2: counts every change a client would have to be told about (a thing added, removed, or its health changed). The removal log keeps the last RemovalLogSize removals with the revision they happened at,
    // so a sender that was behind can tell a client which things are gone even if it never sent them (the client built them from the map).
    public const int RemovalLogSize = 4096;
    public int Revision { get; private set; }
    private readonly List<(int Revision, int Id)> removalLog = new List<(int, int)>();
    private int removalLogFloor;
    // Appends the ids removed after `revision` to `into`. False when the log no longer reaches back that far (the caller then has to compare sets instead).
    public bool RemovedSince(int revision, List<int> into)
    {
        if (revision < removalLogFloor) return false;
        foreach (var entry in removalLog) if (entry.Revision > revision) into.Add(entry.Id);
        return true;
    }
    private void Bump() { Revision++; }
    public static bool StyleOk(int style) => style >= 0 && style < PNLookLimits.MaxStyles;
    public const string StyleProblem = "A style is 0 to 15.";
    // PL4: a thing took a hit (damage, work, or a lower health told to a copy). Only the drawing listens (a short shake); nothing gameplay hangs on it.
    public event Action<PNPlacedObject> Hit;
    // TW3: the work left changed (a hit of work, it came back, or a copy was told). Only the drawing listens (the cracks).
    public event Action<PNPlacedObject> Reworked;
    private void LogRemoval(int id)
    {
        Bump(); removalLog.Add((Revision, id));
        if (removalLog.Count > RemovalLogSize) { int drop = removalLog.Count - RemovalLogSize; removalLogFloor = removalLog[drop - 1].Revision; removalLog.RemoveRange(0, drop); }
    }
    public int Count => byId.Count;
    // Set by the live world: true when a body stands inside the region. A thing that blocks the way is not placed on top of one (G8b); a restored save is not asked.
    public Func<PNGridRegion, bool> BlockedByBody { get; set; }
    // Every thing: for a save, a tool or a picture that is made anew. What runs again and again asks Kinds, Of, InRegion or the cells.
    public IEnumerable<PNPlacedObject> All => byId.Values;
    // The definitions that stand in the world now, each with its things.
    public IReadOnlyCollection<PNPlacedKind> Kinds => kinds.Values;
    // The things whose definition passes, by id. A copy: things may come and go while it is read. `which` is asked once per definition, so it depends on the definition only.
    public List<PNPlacedObject> Of(Func<PNPlaceableDefinition, bool> which)
    {
        if (which == null) throw new ArgumentNullException(nameof(which));
        var found = new List<PNPlacedObject>();
        foreach (var kind in kinds.Values) if (which(kind.Definition)) found.AddRange(kind.List);
        found.Sort(ById); return found;
    }
    private static readonly Comparison<PNPlacedObject> ById = (a, b) => a.Id.CompareTo(b.Id);
    public PNGridWorldData Data => data;
    // TW4: the digging of this world's ground (null in a world nobody set it for): its half done cells travel with the placed things.
    public PNGroundWork Ground { get; set; }
    // The registered rules and the tags of the grounds (PNPlacementContent.From(hub)). Without it only placeables without `requires` can be placed (the default rule: buildable ground).
    public PNPlacementContent Content { get => content; set { content = value; groundTags.Clear(); } }
    // PL3 (Docs/PlaceablePlan.md 3.4): true on the host of a live world. Then a thing leaving the list (broken, taken away, dislodged) and every batch of cell edits the gateway applies make the things
    // leaning near it look again at their `requires`; one that no longer holds is broken (dislodge drop) or taken away (vanish). False on a client (it only applies the removals it is sent), in the map tool
    // (it lists such things instead) and while a save is restored.
    public bool Dislodges { get; set; }
    // A thing broken or taken away because it lost its support, after it left the list.
    public event Action<PNPlacedObject> Dislodged;

    // `buildableGround(paletteIndex)` says whether something may be put down on that ground type.
    public PNGridPlacements(PNGridWorldData data, PNGridEditor editor, Func<int, bool> buildableGround)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data)); this.editor = editor ?? throw new ArgumentNullException(nameof(editor));
        this.buildableGround = buildableGround ?? throw new ArgumentNullException(nameof(buildableGround));
        editor.Applied += regions => { if (!Dislodges) return; foreach (var region in regions) unsettled.Enqueue(region); Settle(); };
    }
    private long Key(int x, int z) => (long)z * data.Width + x;
    private Dictionary<long, int> Slots(PNPlaceTier tier) => tier == PNPlaceTier.Floor ? floor : tier == PNPlaceTier.Top ? top : tier == PNPlaceTier.Hang ? hang : stand;
    private long SlotKey(PNPlaceTier tier, int x, int z, int direction) => tier == PNPlaceTier.Hang ? Key(x, z) * 4 + direction : Key(x, z);
    private PNPlacedObject Find(Dictionary<long, int> slots, long key) => slots.TryGetValue(key, out var id) ? byId[id] : null;
    public PNPlacedObject Get(int id) => byId.TryGetValue(id, out var value) ? value : null;
    public PNPlacedObject ByKey(string key) => key != null && byKey.TryGetValue(key, out var id) ? byId[id] : null;
    // The thing a cell shows first: what stands on a top (on cells, then small), else the standing thing, else a small thing on the floor, else the floor thing, else a player's decor (the latest
    // placed first; a hanging thing is found with HangAt).
    public PNPlacedObject At(int x, int z)
    {
        long key = Key(x, z);
        return Find(top, key) ?? SmallIn(x, z, PNPlaceTier.Top) ?? Find(stand, key) ?? SmallIn(x, z, PNPlaceTier.Floor) ?? Find(floor, key) ?? DecorIn(x, z);
    }
    private PNPlacedObject DecorIn(int x, int z)
    {
        if (!data.InBounds(x, z) || !decors.TryGetValue(Key(x, z), out var ids)) return null;
        var cell = PNPlacementFine.CellRect(x, z);
        for (int i = ids.Count - 1; i >= 0; i--) { var o = byId[ids[i]]; if (PNPlacementFine.OverlapsRect(o.Shape, cell)) return o; }
        return null;
    }
    // PL2: the small things whose shape reaches into a cell, and the one under a fine point (the latest placed first).
    public IEnumerable<PNPlacedObject> SmallsAt(int x, int z)
    {
        if (!data.InBounds(x, z) || !smalls.TryGetValue(Key(x, z), out var ids)) yield break;
        var cell = PNPlacementFine.CellRect(x, z);
        for (int i = ids.Count - 1; i >= 0; i--) { var o = byId[ids[i]]; if (PNPlacementFine.OverlapsRect(o.Shape, cell)) yield return o; }
    }
    // Whether any small thing or a player's decor may reach into a cell (cheap: nothing is made or measured).
    public bool HasLoose(int x, int z) => data.InBounds(x, z) && (smalls.ContainsKey(Key(x, z)) || decors.ContainsKey(Key(x, z)));
    // PL7, TW5: the same for a player's decor.
    public IEnumerable<PNPlacedObject> DecorsAt(int x, int z)
    {
        if (!data.InBounds(x, z) || !decors.TryGetValue(Key(x, z), out var ids)) yield break;
        var cell = PNPlacementFine.CellRect(x, z);
        for (int i = ids.Count - 1; i >= 0; i--) { var o = byId[ids[i]]; if (PNPlacementFine.OverlapsRect(o.Shape, cell)) yield return o; }
    }
    public PNPlacedObject SmallAt(int px, int pz)
    {
        long ux = PNPlacementFine.Units(px, data.GroundFactor), uz = PNPlacementFine.Units(pz, data.GroundFactor);
        int x = (int)Math.Floor(ux / (double)PNPlacementFine.CellUnits), z = (int)Math.Floor(uz / (double)PNPlacementFine.CellUnits);
        if (!data.InBounds(x, z) || !smalls.TryGetValue(Key(x, z), out var ids)) return null;
        for (int i = ids.Count - 1; i >= 0; i--) { var o = byId[ids[i]]; if (PNPlacementFine.Contains(o.Shape, ux, uz)) return o; }
        return null;
    }
    private PNPlacedObject SmallIn(int x, int z, PNPlaceTier tier)
    {
        foreach (var o in SmallsAt(x, z)) if (o.Definition.Settings.Tier == tier) return o;
        return null;
    }
    public PNPlacedObject AtTier(int x, int z, PNPlaceTier tier) => tier == PNPlaceTier.Hang ? null : Find(Slots(tier), Key(x, z));
    public PNPlacedObject HangAt(int x, int z, int face) => face < 0 || face > 3 ? null : Find(hang, Key(x, z) * 4 + face);
    // The things whose cells reach into a region, by id. A copy, like Of.
    public List<PNPlacedObject> InRegion(PNGridRegion region)
    {
        var found = new List<PNPlacedObject>();
        bool In(PNPlacedObject o) => o.X <= region.X1 && o.X + o.CellsX - 1 >= region.X0 && o.Z <= region.Z1 && o.Z + o.CellsZ - 1 >= region.Z0;
        int bx0 = Math.Max(0, region.X0) / BlockCells, bz0 = Math.Max(0, region.Z0) / BlockCells, bx1 = Math.Min(data.Width - 1, region.X1) / BlockCells, bz1 = Math.Min(data.Depth - 1, region.Z1) / BlockCells;
        if ((long)(bx1 - bx0 + 1) * (bz1 - bz0 + 1) > byId.Count) { foreach (var o in byId.Values) if (In(o)) found.Add(o); }
        else
            for (int bz = bz0; bz <= bz1; bz++) for (int bx = bx0; bx <= bx1; bx++)
            {
                if (!blocks.TryGetValue(BlockKey(bx, bz), out var here)) continue;
                // A thing over several blocks is taken at the first of them that is read.
                foreach (var o in here) if (Math.Max(Math.Max(0, o.X) / BlockCells, bx0) == bx && Math.Max(Math.Max(0, o.Z) / BlockCells, bz0) == bz && In(o)) found.Add(o);
            }
        found.Sort(ById); return found;
    }
    // The things whose LOWEST cell lies in a chunk (PNGridWorldLimits.ChunkCells): each thing belongs to exactly one.
    public void InChunk(int chunkX, int chunkZ, List<PNPlacedObject> into)
    {
        const int per = PNGridWorldLimits.ChunkCells / BlockCells;
        for (int bz = chunkZ * per; bz < (chunkZ + 1) * per; bz++) for (int bx = chunkX * per; bx < (chunkX + 1) * per; bx++)
            if (blocks.TryGetValue(BlockKey(bx, bz), out var here))
                foreach (var o in here) if (Math.Max(0, o.X) / BlockCells == bx && Math.Max(0, o.Z) / BlockCells == bz) into.Add(o);
    }

    // ---- the check (PL1) ----
    // Whether the placement may go ahead, and if not why. Order: the definition and direction, room in the world, inside the world; per cell the tier's slot, a solid cell (floor and stand only) and one
    // level; then the conditions (`requires`, or buildable ground on the floor and stand tiers), last a body in the way of a blocking thing.
    // A small thing asked for by cell goes to the cell's centre (callers before PL5 place by cell).
    public PNPlacementCheck Check(PNPlaceableDefinition definition, int x, int z, int direction)
    {
        if (definition == null) return new PNPlacementCheck(PNPlacementReasons.NoPlaceable, "No such placeable.");
        if (definition.Settings.Small != null)
            return data.InBounds(x, z) ? CheckSmall(definition, PNPlacementFine.CellCentre(x, data.GroundFactor), PNPlacementFine.CellCentre(z, data.GroundFactor), direction)
                : new PNPlacementCheck(PNPlacementReasons.Outside, "The cell is outside the world.");
        if (direction < 0 || direction > 3) return new PNPlacementCheck(PNPlacementReasons.Direction, "Direction is 0 to 3.");
        if (byId.Count >= PNPlaceableLimits.MaxPlaced) return new PNPlacementCheck(PNPlacementReasons.WorldFull, "The world holds no more placed things.");
        var settings = definition.Settings; var (w, d) = PNPlacementOrigin.Cells(settings, direction);
        if (!data.InBounds(x, z) || !data.InBounds(x + w - 1, z + d - 1)) return new PNPlacementCheck(PNPlacementReasons.Outside, "The footprint leaves the world.");
        var slots = Slots(settings.Tier); bool onGround = settings.Tier == PNPlaceTier.Floor || settings.Tier == PNPlaceTier.Stand; short level = data.HeightRaw(x, z);
        for (int cz = z; cz < z + d; cz++) for (int cx = x; cx < x + w; cx++)
        {
            if (onGround && data.IsSolid(cx, cz) && !Vacated(cx, cz)) return new PNPlacementCheck(PNPlacementReasons.Solid, "Cell (" + cx + "," + cz + ") is solid.");
            if (slots.ContainsKey(SlotKey(settings.Tier, cx, cz, direction))) return new PNPlacementCheck(PNPlacementReasons.Taken, "Cell (" + cx + "," + cz + ") is taken.");
            if (SmallInTheWay(settings.Tier, cx, cz)) return new PNPlacementCheck(PNPlacementReasons.Taken, "A small thing lies on cell (" + cx + "," + cz + ").");
            if (data.HeightRaw(cx, cz) != level) return new PNPlacementCheck(PNPlacementReasons.Height, "The footprint is not level at (" + cx + "," + cz + ").");
        }
        var cells = new PNGridRegion(x, z, x + w - 1, z + d - 1);
        if (settings.Requires.Count == 0)
        {
            if (onGround)
                for (int cz = z; cz < z + d; cz++) for (int cx = x; cx < x + w; cx++)
                    if (!Buildable(cx, cz)) return new PNPlacementCheck(PNPlacementReasons.Ground, "Cell (" + cx + "," + cz + ") is not buildable ground.");
        }
        else
        {
            if (content == null) return new PNPlacementCheck(PNPlacementReasons.NoRules, "This world was given no placement rules.");
            var query = new PNPlacementQuery(definition, cells, direction, this);
            foreach (var need in settings.Requires)
            {
                var rule = content.Rule(need.Rule);
                if (rule == null) return new PNPlacementCheck(PNPlacementReasons.RuleFailed, "Placement rule " + need.Rule + " is not registered.");
                var code = rule.Check(query, need.Args);
                if (code != null) return new PNPlacementCheck(code, need.Rule + " refused: " + code + ".");
            }
        }
        // Where a thing that blocked the way stood a moment ago nobody can stand, however close to its edge they are.
        if (settings.BlocksPath && replaced?.Definition.Settings.BlocksPath != true && BlockedByBody != null && BlockedByBody(cells)) return new PNPlacementCheck(PNPlacementReasons.Body, "Something stands there.");
        return PNPlacementCheck.Pass;
    }

    // PL2: a standing thing may not cover a small thing, a top thing on cells may not cover a small thing on a top.
    private bool SmallInTheWay(PNPlaceTier tier, int x, int z)
    {
        if (tier != PNPlaceTier.Stand && tier != PNPlaceTier.Top) return false;
        // What stood on a thing does not keep the one it becomes away: it stays on it, or falls when the new one does not hold it.
        bool takesOver = tier == PNPlaceTier.Stand && replaced != null && replaced.Definition.Settings.Tier == PNPlaceTier.Stand && replaced.Covers(x, z);
        foreach (var o in SmallsAt(x, z)) if (o.Definition.Settings.Tier == PNPlaceTier.Top ? !takesOver : tier == PNPlaceTier.Stand) return true;
        return false;
    }

    // ---- small things (PL2) ----
    // A small thing at a fine position (its centre, in ticks). Order: the definition and direction, room, inside the world; per cell its shape reaches into: a solid cell (floor), a thing on cells in the way
    // (a standing thing for a floor thing, a top thing for a top thing), one level, another small thing; then the conditions (`requires`, or buildable ground for a floor thing). Never blocks the way.
    public PNPlacementCheck CheckSmall(PNPlaceableDefinition definition, int px, int pz, int direction)
    {
        if (definition == null) return new PNPlacementCheck(PNPlacementReasons.NoPlaceable, "No such placeable.");
        if (definition.Settings.Small == null) return new PNPlacementCheck(PNPlacementReasons.NoPlaceable, definition.Id + " is not a small thing.");
        if (direction < 0 || direction > 3) return new PNPlacementCheck(PNPlacementReasons.Direction, "Direction is 0 to 3.");
        if (byId.Count >= PNPlaceableLimits.MaxPlaced) return new PNPlacementCheck(PNPlacementReasons.WorldFull, "The world holds no more placed things.");
        var shape = PNPlacementFine.Shape(definition.Settings.Small, px, pz, direction, data.GroundFactor);
        if (shape.X0 < 0 || shape.Z0 < 0 || shape.X1 > data.Width * PNPlacementFine.CellUnits || shape.Z1 > data.Depth * PNPlacementFine.CellUnits)
            return new PNPlacementCheck(PNPlacementReasons.Outside, "The thing leaves the world.");
        if (definition.Settings.Decor) return PNPlacementCheck.Pass;   // PL7: a decor takes no room and needs nothing (decision 38: only reach, which the caller checks, and the count)
        var tier = definition.Settings.Tier; var cells = PNPlacementFine.Cells(shape); short? level = null;
        for (int cz = cells.Z0; cz <= cells.Z1; cz++) for (int cx = cells.X0; cx <= cells.X1; cx++)
        {
            var rect = PNPlacementFine.CellRect(cx, cz);
            if (!PNPlacementFine.OverlapsRect(shape, rect)) continue;
            if (tier == PNPlaceTier.Floor && data.IsSolid(cx, cz) && Find(stand, Key(cx, cz)) == null) return new PNPlacementCheck(PNPlacementReasons.Solid, "Cell (" + cx + "," + cz + ") is solid.");
            var inTheWay = tier == PNPlaceTier.Floor ? Find(stand, Key(cx, cz)) : Find(top, Key(cx, cz));
            if (inTheWay != null) return new PNPlacementCheck(PNPlacementReasons.Taken, "Cell (" + cx + "," + cz + ") is taken.");
            if (level == null) level = data.HeightRaw(cx, cz);
            else if (data.HeightRaw(cx, cz) != level) return new PNPlacementCheck(PNPlacementReasons.Height, "The thing is not level at (" + cx + "," + cz + ").");
            if (smalls.TryGetValue(Key(cx, cz), out var ids))
                foreach (var id in ids) if (PNPlacementFine.Overlaps(shape, byId[id].Shape)) return new PNPlacementCheck(PNPlacementReasons.Taken, "Another small thing lies there.");
        }
        if (definition.Settings.Requires.Count == 0)
        {
            for (int cz = cells.Z0; cz <= cells.Z1; cz++) for (int cx = cells.X0; cx <= cells.X1; cx++)
                if (PNPlacementFine.OverlapsRect(shape, PNPlacementFine.CellRect(cx, cz)) && !Buildable(cx, cz)) return new PNPlacementCheck(PNPlacementReasons.Ground, "Cell (" + cx + "," + cz + ") is not buildable ground.");
            return PNPlacementCheck.Pass;
        }
        if (content == null) return new PNPlacementCheck(PNPlacementReasons.NoRules, "This world was given no placement rules.");
        var query = new PNPlacementQuery(definition, shape, direction, this);
        foreach (var need in definition.Settings.Requires)
        {
            var rule = content.Rule(need.Rule);
            if (rule == null) return new PNPlacementCheck(PNPlacementReasons.RuleFailed, "Placement rule " + need.Rule + " is not registered.");
            var code = rule.Check(query, need.Args);
            if (code != null) return new PNPlacementCheck(code, need.Rule + " refused: " + code + ".");
        }
        return PNPlacementCheck.Pass;
    }

    public bool TryPlaceSmall(PNPlaceableDefinition definition, int px, int pz, int direction, out PNPlacedObject placed, out string reason) => TryPlaceSmall(definition, px, pz, direction, null, out placed, out reason);
    public bool TryPlaceSmall(PNPlaceableDefinition definition, int px, int pz, int direction, string key, out PNPlacedObject placed, out string reason) => TryPlaceSmall(definition, px, pz, direction, key, 0, out placed, out reason);
    public bool TryPlaceSmall(PNPlaceableDefinition definition, int px, int pz, int direction, string key, int style, out PNPlacedObject placed, out string reason)
    {
        placed = null;
        if (!StyleOk(style)) { reason = StyleProblem; return false; }
        var check = CheckSmall(definition, px, pz, direction);
        if (!check.Ok) { reason = check.Detail; return false; }
        reason = KeyProblem(definition, key, 0); if (reason != null) return false;
        var candidate = new PNPlacedObject(nextId, definition, px, pz, direction, data.GroundFactor) { Key = key, Style = style };
        nextId++; Attach(candidate);
        placed = candidate; Bump(); Added?.Invoke(candidate); return true;
    }

    // The same check with the English detail as the reason (the callers before PL1 keep their signature).
    public bool CanPlace(PNPlaceableDefinition definition, int x, int z, int direction, out string reason)
    {
        var check = Check(definition, x, z, direction);
        reason = check.Ok ? null : check.Detail;
        return check.Ok;
    }

    // ---- what the rules read (IPNPlacementView) ----
    public bool Buildable(int x, int z)
    {
        if (!data.InBounds(x, z)) return false;
        int ground = GroundSeen(x, z);
        return ground != PNGridWorldData.NoGround && buildableGround(ground);
    }
    public bool GroundHas(int x, int z, EveId tag)
    {
        if (content == null || !data.InBounds(x, z)) return false;
        int ground = GroundSeen(x, z); if (ground == PNGridWorldData.NoGround) return false;
        if (!groundTags.TryGetValue(ground, out var tags)) groundTags[ground] = tags = content.GroundTags(data.Palette[ground]);
        for (int i = 0; i < tags.Count; i++) if (tags[i] == tag) return true;
        return false;
    }
    // The ground of a cell as the rules see it: while WouldFallIfDug asks, the asked ground cell is without its top layer.
    private (int X, int Z)? dug;
    private int GroundSeen(int x, int z) => dug.HasValue && x / data.GroundFactor == dug.Value.X && z / data.GroundFactor == dug.Value.Z ? data.GroundUnderTop(x, z) : data.GroundAt(x, z);
    // PL2: the whole cell lies inside a top area that provides the tag.
    public bool TopHas(int x, int z, EveId tag) => data.InBounds(x, z) && TopHolding(Key(x, z), tag, PNPlacementFine.CellRect(x, z));
    public bool TopHolds(in PNPlacementShape shape, EveId tag)
    {
        var cells = PNPlacementFine.Cells(shape); var bounds = (shape.X0, shape.Z0, shape.X1, shape.Z1);
        for (int z = Math.Max(0, cells.Z0); z <= Math.Min(data.Depth - 1, cells.Z1); z++) for (int x = Math.Max(0, cells.X0); x <= Math.Min(data.Width - 1, cells.X1); x++)
            if (TopHolding(Key(x, z), tag, bounds)) return true;
        return false;
    }
    private bool TopHolding(long key, EveId tag, (long X0, long Z0, long X1, long Z1) bounds)
    {
        if (!topTags.TryGetValue(key, out var list)) return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Tag != tag) continue;
            if (absent.Contains(list[i].Id)) continue;
            var holder = byId[list[i].Id];
            foreach (var provide in holder.Definition.Settings.Provides)
            {
                if (provide.At != PNProvideAt.Top || provide.Tag != tag) continue;
                var rect = PNPlacementFine.TopRect(holder.Region, holder.Direction, provide, data.GroundFactor);
                if (rect != null && bounds.X0 >= rect.Value.X0 && bounds.X1 <= rect.Value.X1 && bounds.Z0 >= rect.Value.Z0 && bounds.Z1 <= rect.Value.Z1) return true;
            }
        }
        return false;
    }
    // A face counts only when the cell in front of it is inside the world and open: the face between two walls is hidden.
    public bool FaceHas(int x, int z, int face, EveId tag)
    {
        if (face < 0 || face > 3 || !data.InBounds(x, z)) return false;
        int fx = x + PNPlacementLimits.FaceDx(face), fz = z + PNPlacementLimits.FaceDz(face);
        return data.InBounds(fx, fz) && !data.IsSolid(fx, fz) && Has(faceTags, Key(x, z) * 4 + face, tag);
    }
    public bool NearHas(PNGridRegion cells, double metres, EveId tag)
    {
        if (!(metres >= 0)) return false;
        int reach = (int)Math.Ceiling(metres / data.CellSize);
        int x0 = Math.Max(0, cells.X0 - reach), z0 = Math.Max(0, cells.Z0 - reach), x1 = Math.Min(data.Width - 1, cells.X1 + reach), z1 = Math.Min(data.Depth - 1, cells.Z1 + reach);
        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
        {
            if (!Has(footTags, Key(x, z), tag)) continue;
            // The gap between cell (x, z) and the footprint, in cells, edge to edge.
            int gx = Math.Max(0, Math.Max(cells.X0 - (x + 1), x - (cells.X1 + 1))), gz = Math.Max(0, Math.Max(cells.Z0 - (z + 1), z - (cells.Z1 + 1)));
            if (Math.Sqrt((double)gx * gx + (double)gz * gz) * data.CellSize <= metres) return true;
        }
        return false;
    }
    private bool Has(Dictionary<long, List<(EveId Tag, int Id)>> index, long key, EveId tag)
    {
        if (!index.TryGetValue(key, out var list)) return false;
        for (int i = 0; i < list.Count; i++) if (list[i].Tag == tag && !absent.Contains(list[i].Id)) return true;
        return false;
    }
    // The things the rules do not see while WouldFall asks (empty otherwise).
    private readonly HashSet<int> absent = new HashSet<int>();

    // ---- the indexes ----
    private void Attach(PNPlacedObject placed)
    {
        byId[placed.Id] = placed; AddKey(placed); if (placed.Id >= nextId) nextId = placed.Id + 1;
        if (!kinds.TryGetValue(placed.Definition, out var kind)) kinds[placed.Definition] = kind = new PNPlacedKind(placed.Definition);
        kind.Add(placed);
        ForBlocks(placed.Region, key => { if (!blocks.TryGetValue(key, out var here)) blocks[key] = here = new List<PNPlacedObject>(1); here.Add(placed); });
        var settings = placed.Definition.Settings; var slots = Slots(settings.Tier);
        for (int cz = placed.Z; cz < placed.Z + placed.CellsZ; cz++) for (int cx = placed.X; cx < placed.X + placed.CellsX; cx++)
        {
            if (settings.Pickup != null && data.InBounds(cx, cz)) { if (!pickables.TryGetValue(Key(cx, cz), out var hand)) pickables[Key(cx, cz)] = hand = new List<int>(1); hand.Add(placed.Id); }
            if (!placed.IsSmall) { slots[SlotKey(settings.Tier, cx, cz, placed.Direction)] = placed.Id; continue; }
            if (!data.InBounds(cx, cz)) continue;
            var index = settings.Decor ? decors : smalls;   // a decor takes no room: it has its own index, only to be found
            if (!index.TryGetValue(Key(cx, cz), out var ids)) index[Key(cx, cz)] = ids = new List<int>(1);
            ids.Add(placed.Id);
        }
        foreach (var provide in settings.Provides) ForProvided(placed, provide, (index, key) =>
        {
            if (!index.TryGetValue(key, out var list)) index[key] = list = new List<(EveId, int)>(1);
            list.Add((provide.Tag, placed.Id));
        });
        if (settings.Requires.Count > 0) ForBlocks(placed.Region, key => { if (!leaning.TryGetValue(key, out var ids)) leaning[key] = ids = new List<int>(1); ids.Add(placed.Id); });
    }
    private void ForBlocks(PNGridRegion region, Action<long> visit)
    {
        int bx0 = Math.Max(0, region.X0) / BlockCells, bz0 = Math.Max(0, region.Z0) / BlockCells, bx1 = Math.Min(data.Width - 1, region.X1) / BlockCells, bz1 = Math.Min(data.Depth - 1, region.Z1) / BlockCells;
        for (int bz = bz0; bz <= bz1; bz++) for (int bx = bx0; bx <= bx1; bx++) visit(BlockKey(bx, bz));
    }
    private static long BlockKey(int bx, int bz) => (long)bz * 65536 + bx;
    private void Unattach(PNPlacedObject placed)
    {
        byId.Remove(placed.Id); worked.Remove(placed.Id); var effectiveKey = placed.EffectiveKey; if (effectiveKey != null) byKey.Remove(effectiveKey);
        var kind = kinds[placed.Definition]; kind.Remove(placed); if (kind.List.Count == 0) kinds.Remove(placed.Definition);
        ForBlocks(placed.Region, key => { if (blocks.TryGetValue(key, out var here)) { here.Remove(placed); if (here.Count == 0) blocks.Remove(key); } });
        var settings = placed.Definition.Settings; var slots = Slots(settings.Tier);
        for (int cz = placed.Z; cz < placed.Z + placed.CellsZ; cz++) for (int cx = placed.X; cx < placed.X + placed.CellsX; cx++)
        {
            if (settings.Pickup != null && data.InBounds(cx, cz) && pickables.TryGetValue(Key(cx, cz), out var hand)) { hand.Remove(placed.Id); if (hand.Count == 0) pickables.Remove(Key(cx, cz)); }
            if (placed.IsSmall)
            {
                var index = settings.Decor ? decors : smalls;
                if (data.InBounds(cx, cz) && index.TryGetValue(Key(cx, cz), out var ids)) { ids.Remove(placed.Id); if (ids.Count == 0) index.Remove(Key(cx, cz)); }
                continue;
            }
            long key = SlotKey(settings.Tier, cx, cz, placed.Direction);
            if (slots.TryGetValue(key, out var holder) && holder == placed.Id) slots.Remove(key);
        }
        foreach (var provide in settings.Provides) ForProvided(placed, provide, (index, key) =>
        {
            if (!index.TryGetValue(key, out var list)) return;
            list.RemoveAll(x => x.Id == placed.Id); if (list.Count == 0) index.Remove(key);
        });
        if (settings.Requires.Count > 0) ForBlocks(placed.Region, key => { if (leaning.TryGetValue(key, out var ids)) { ids.Remove(placed.Id); if (ids.Count == 0) leaning.Remove(key); } });
    }

    // ---- losing support (PL3) ----
    // Whether a placed thing's `requires` still hold where it is. Only the conditions are asked (its own slot and cells are its own). A rule that faults (rule_failed) or a list without rules counts as
    // holding: a broken mod rule must not tear the world down. A thing without `requires` always holds (the default rule is checked when it is placed, not afterwards).
    public bool IsHeld(PNPlacedObject placed) => HeldReason(placed) == null;
    public string HeldReason(PNPlacedObject placed)
    {
        if (placed == null) throw new ArgumentNullException(nameof(placed));
        var settings = placed.Definition.Settings;
        if (settings.Requires.Count == 0 || content == null) return null;
        var query = placed.IsSmall ? new PNPlacementQuery(placed.Definition, placed.Shape, placed.Direction, this) : new PNPlacementQuery(placed.Definition, placed.Region, placed.Direction, this);
        foreach (var need in settings.Requires)
        {
            var rule = content.Rule(need.Rule); if (rule == null) continue;
            var code = rule.Check(query, need.Args);
            if (code != null && code != PNPlacementReasons.RuleFailed) return code;
        }
        return null;
    }
    // TW2 (Docs/ToolWorkPlan.md decision 18): the things that would lose their support if this one went, and what would go with them, in the order they would fall. Nothing is changed. Only a world whose
    // things fall at all (`Dislodges`) has any.
    public List<PNPlacedObject> WouldFall(int id)
    {
        var falling = new List<PNPlacedObject>();
        if (!Dislodges || settling || !byId.TryGetValue(id, out var first)) return falling;
        absent.Add(id);
        try { Fall(first.Region, falling); } finally { absent.Clear(); }
        return falling;
    }
    // TW4: the same for the top layer of ground cell (gx, gz) going (what its going does to the shapes around it is not looked at).
    public List<PNPlacedObject> WouldFallIfDug(int gx, int gz)
    {
        var falling = new List<PNPlacedObject>();
        if (!Dislodges || settling) return falling;
        dug = (gx, gz); int f = data.GroundFactor;
        try { Fall(new PNGridRegion(gx * f, gz * f, gx * f + f - 1, gz * f + f - 1), falling); } finally { dug = null; absent.Clear(); }
        return falling;
    }
    private void Fall(PNGridRegion from, List<PNPlacedObject> falling)
    {
        var ask = new Queue<PNGridRegion>(); ask.Enqueue(from);
        while (ask.Count > 0)
            foreach (var o in LeaningNear(ask.Dequeue()))
                if (!absent.Contains(o.Id) && !IsHeld(o)) { absent.Add(o.Id); falling.Add(o); ask.Enqueue(o.Region); }
    }
    // The things leaning within reach of a region (the widest a rule may look: PNPlacementLimits.MaxNearMetres), by id.
    public List<PNPlacedObject> LeaningNear(PNGridRegion region)
    {
        int reach = (int)Math.Ceiling(PNPlacementLimits.MaxNearMetres / data.CellSize) + 1;
        var wide = new PNGridRegion(region.X0 - reach, region.Z0 - reach, region.X1 + reach, region.Z1 + reach);
        var found = new SortedSet<int>();
        ForBlocks(wide, key => { if (leaning.TryGetValue(key, out var ids)) foreach (var id in ids) found.Add(id); });
        var result = new List<PNPlacedObject>(found.Count);
        foreach (var id in found) { var o = byId[id]; if (o.X <= wide.X1 && o.X + o.CellsX - 1 >= wide.X0 && o.Z <= wide.Z1 && o.Z + o.CellsZ - 1 >= wide.Z0) result.Add(o); }
        return result;
    }
    // Looks again at the things leaning near the regions that changed; the ones that lost their support go (by id order, so every host does the same), and what their going changes is looked at in turn.
    // Called after a break or removal has finished (its logic ran, its loot dropped), so what fell from it comes after it.
    private void Settle()
    {
        if (settling || unsettled.Count == 0) return;
        settling = true;
        try
        {
            while (unsettled.Count > 0)
                foreach (var o in LeaningNear(unsettled.Dequeue()))
                {
                    if (!byId.ContainsKey(o.Id) || IsHeld(o)) continue;
                    bool gone = o.Definition.Settings.Dislodge == PNDislodge.Vanish ? Remove(o.Id) : Break(o.Id);
                    if (gone) Dislodged?.Invoke(o);
                }
        }
        finally { settling = false; unsettled.Clear(); }
    }
    // The index entries one `provides` entry of a thing makes: its footprint cells, the cells its top area reaches into, or the outer faces of its footprint.
    private void ForProvided(PNPlacedObject placed, PNPlacementProvide provide, Action<Dictionary<long, List<(EveId Tag, int Id)>>, long> visit)
    {
        if (provide.At == PNProvideAt.Top)
        {
            var rect = PNPlacementFine.TopRect(placed.Region, placed.Direction, provide, data.GroundFactor); if (rect == null) return;
            var r = rect.Value; long c = PNPlacementFine.CellUnits;
            for (long cz = r.Z0 / c; cz * c < r.Z1; cz++) for (long cx = r.X0 / c; cx * c < r.X1; cx++) visit(topTags, Key((int)cx, (int)cz));
            return;
        }
        for (int cz = placed.Z; cz < placed.Z + placed.CellsZ; cz++) for (int cx = placed.X; cx < placed.X + placed.CellsX; cx++)
        {
            if (!data.InBounds(cx, cz)) continue;
            if (provide.At == PNProvideAt.Footprint) visit(footTags, Key(cx, cz));
            else for (int face = 0; face < 4; face++)
                if (!placed.Covers(cx + PNPlacementLimits.FaceDx(face), cz + PNPlacementLimits.FaceDz(face))) visit(faceTags, Key(cx, cz) * 4 + face);
        }
    }
    // The things already in the way of a thing (a save, a replica): the same tier's slots, and between small things and things on cells the pairs the check refuses (PL2).
    private IEnumerable<int> Holders(PNPlacedObject placed)
    {
        var settings = placed.Definition.Settings; var slots = Slots(settings.Tier);
        if (settings.Decor) yield break;   // a decor is in nobody's way and nothing is in its way
        for (int cz = placed.Z; cz < placed.Z + placed.CellsZ; cz++) for (int cx = placed.X; cx < placed.X + placed.CellsX; cx++)
        {
            if (!data.InBounds(cx, cz)) continue;
            if (!placed.IsSmall)
            {
                if (slots.TryGetValue(SlotKey(settings.Tier, cx, cz, placed.Direction), out var id)) yield return id;
                if (settings.Tier == PNPlaceTier.Stand || settings.Tier == PNPlaceTier.Top)
                    foreach (var o in SmallsAt(cx, cz)) if (settings.Tier == PNPlaceTier.Stand || o.Definition.Settings.Tier == PNPlaceTier.Top) yield return o.Id;
                continue;
            }
            var rect = PNPlacementFine.CellRect(cx, cz);
            if (!PNPlacementFine.OverlapsRect(placed.Shape, rect)) continue;
            var cellThing = settings.Tier == PNPlaceTier.Floor ? Find(stand, Key(cx, cz)) : Find(top, Key(cx, cz));
            if (cellThing != null) yield return cellThing.Id;
            if (smalls.TryGetValue(Key(cx, cz), out var ids)) foreach (var id in ids) if (PNPlacementFine.Overlaps(placed.Shape, byId[id].Shape)) yield return id;
        }
    }
    // A placed thing as a save or a client copy names it: by cell, or a small thing by its fine centre (cell centre when a save gives none).
    private PNPlacedObject Make(PNPlaceableDefinition definition, int id, int x, int z, int direction, (int X, int Z)? fine)
    {
        if (definition.Settings.Small == null)
        {
            if (fine != null) throw new FormatException("Only a small thing has a fine position (" + definition.Id + ").");
            return new PNPlacedObject(id, definition, x, z, direction);
        }
        var (px, pz) = fine ?? (PNPlacementFine.CellCentre(x, data.GroundFactor), PNPlacementFine.CellCentre(z, data.GroundFactor));
        var made = new PNPlacedObject(id, definition, px, pz, direction, data.GroundFactor);
        var s = made.Shape;
        if (s.X0 < 0 || s.Z0 < 0 || s.X1 > data.Width * PNPlacementFine.CellUnits || s.Z1 > data.Depth * PNPlacementFine.CellUnits) throw new FormatException("A small thing leaves the world.");
        return made;
    }

    // An authored key: only a thing with an interactable has one; a valid sync key, not the reserved `grid` object, not a generated one, not used.
    private string KeyProblem(PNPlaceableDefinition definition, string key, int exceptId)
    {
        if (key == null) return null;
        if (definition.Settings.Interactable == null) return "Only a thing with an interactable has a key.";
        if (!PNSyncKey.IsValid(key)) return "A key is 1-" + PNSyncLimits.KeyChars + " characters of a-z, 0-9, '_', '.' or '-'.";
        if (key == "grid" || key.StartsWith(GeneratedKeyPrefix, StringComparison.Ordinal)) return "The key " + key + " is reserved.";
        if (byKey.TryGetValue(key, out var other) && other != exceptId) return "The key " + key + " is used.";
        return null;
    }
    private void AddKey(PNPlacedObject placed)
    {
        var key = placed.EffectiveKey; if (key != null) byKey[key] = placed.Id;
    }

    public bool TryPlace(PNPlaceableDefinition definition, int x, int z, int direction, out PNPlacedObject placed, out string reason) => TryPlace(definition, x, z, direction, null, out placed, out reason);

    public bool TryPlace(PNPlaceableDefinition definition, int x, int z, int direction, string key, out PNPlacedObject placed, out string reason) => TryPlace(definition, x, z, direction, key, 0, out placed, out reason);
    // PL4: `style` (0..15) picks the picture of its look.
    public bool TryPlace(PNPlaceableDefinition definition, int x, int z, int direction, string key, int style, out PNPlacedObject placed, out string reason)
    {
        placed = null;
        if (!StyleOk(style)) { reason = StyleProblem; return false; }
        if (definition?.Settings.Small != null)
        {
            if (!data.InBounds(x, z)) { reason = "The cell is outside the world."; return false; }
            return TryPlaceSmall(definition, PNPlacementFine.CellCentre(x, data.GroundFactor), PNPlacementFine.CellCentre(z, data.GroundFactor), direction, key, style, out placed, out reason);
        }
        if (!CanPlace(definition, x, z, direction, out reason)) return false;
        reason = KeyProblem(definition, key, 0); if (reason != null) return false;
        var candidate = new PNPlacedObject(nextId, definition, x, z, direction) { Key = key, Style = style };
        if (definition.Settings.BlocksPath)
        {
            var batch = new PNGridEditBatch().AddSolidRegion(candidate.Region, true);
            var result = editor.Submit(batch);
            if (!result.Accepted) { reason = result.Reason; return false; }
        }
        nextId++; Attach(candidate);
        placed = candidate; Bump(); Added?.Invoke(candidate); return true;
    }

    // Puts back a thing that a save kept (Docs/SandboxPlan.md G7): the cells were restored with the world, so nothing is edited, but the footprint is checked against them. The id and the health are the saved ones.
    // The placement rules are not asked again (a save keeps what was allowed when it was placed); only the tier's slots must be free.
    // PL2: `fine` is a small thing's centre in ticks (a save before PL2 has none: the cell's centre).
    public PNPlacedObject Restore(PNPlaceableDefinition definition, int id, int x, int z, int direction, int health, string key = null, (int X, int Z)? fine = null, int style = 0)
    {
        if (definition == null) throw new ArgumentNullException(nameof(definition));
        if (!StyleOk(style)) throw new FormatException(StyleProblem);
        if (id < 1 || byId.ContainsKey(id)) throw new FormatException("A saved placed thing needs a free positive id (" + id + ").");
        if (direction < 0 || direction > 3) throw new FormatException("A saved direction is 0 to 3.");
        if (byId.Count >= PNPlaceableLimits.MaxPlaced) throw new FormatException("The world holds no more placed things.");
        var problem = KeyProblem(definition, key, 0); if (problem != null) throw new FormatException("A saved placed thing: " + problem);
        var placed = Make(definition, id, x, z, direction, fine); placed.Key = key; placed.Style = style;
        if (health < 0 || health > definition.Settings.Health) throw new FormatException("A saved health is 0 to the definition's " + definition.Settings.Health + ".");
        placed.Health = health;
        if (!placed.IsSmall && (!data.InBounds(x, z) || !data.InBounds(x + placed.CellsX - 1, z + placed.CellsZ - 1))) throw new FormatException("A saved footprint leaves the world.");
        if (Holders(placed).Any()) throw new FormatException("A saved footprint overlaps another thing in its way near (" + placed.X + "," + placed.Z + ").");
        if (definition.Settings.BlocksPath)
            for (int cz = z; cz < z + placed.CellsZ; cz++) for (int cx = x; cx < x + placed.CellsX; cx++)
                if (!data.IsSolid(cx, cz)) throw new FormatException("A saved blocking thing stands on a cell that is not solid at (" + cx + "," + cz + ").");
        if (placed.EffectiveKey != null && byKey.ContainsKey(placed.EffectiveKey)) throw new FormatException("A saved placed thing's key " + placed.EffectiveKey + " is used.");
        Attach(placed);
        Bump(); Added?.Invoke(placed); return placed;
    }

    // ---- the client's copy (G9c part 2) ----
    // A client never edits: it is told what the host's list holds. These three change the list and the objects that follow it (markers, interactables) but not the cells (they arrive as chunks) and never run a logic class.
    // Adding a thing that is already there (the client built it from the map) only brings its health up to date; a thing in the way of the new one (same tier) is a stale copy and goes first.
    public PNPlacedObject ReplicaAdd(PNPlaceableDefinition definition, int id, int x, int z, int direction, int health, string key, (int X, int Z)? fine = null, int style = 0)
    {
        if (definition == null) throw new ArgumentNullException(nameof(definition));
        if (!StyleOk(style)) throw new FormatException(StyleProblem);
        if (id < 1) throw new FormatException("A placed thing needs a positive id (" + id + ").");
        if (direction < 0 || direction > 3) throw new FormatException("A direction is 0 to 3.");
        if (health < 0 || health > definition.Settings.Health) throw new FormatException("A health is 0 to the definition's " + definition.Settings.Health + ".");
        if (byId.TryGetValue(id, out var same))
        {
            if (same.Definition.Id == definition.Id && same.Direction == direction && same.Style == style && (same.IsSmall ? fine != null && same.Fine == fine : same.X == x && same.Z == z)) { ReplicaHealth(id, health); return same; }
            Detach(same, false);
        }
        var problem = KeyProblem(definition, key, 0); if (problem != null) throw new FormatException("A placed thing: " + problem);
        var placed = Make(definition, id, x, z, direction, fine); placed.Key = key; placed.Style = style;
        if (!placed.IsSmall && (!data.InBounds(x, z) || !data.InBounds(x + placed.CellsX - 1, z + placed.CellsZ - 1))) throw new FormatException("A footprint leaves the world.");
        foreach (var other in Holders(placed).Distinct().ToList()) if (byId.TryGetValue(other, out var stale)) Detach(stale, false);
        if (placed.EffectiveKey != null && byKey.TryGetValue(placed.EffectiveKey, out var keyOwner) && byId.TryGetValue(keyOwner, out var keyStale)) Detach(keyStale, false);
        if (byId.Count >= PNPlaceableLimits.MaxPlaced) throw new FormatException("The world holds no more placed things.");
        placed.Health = health;
        Attach(placed);
        Bump(); Added?.Invoke(placed); return placed;
    }
    public bool ReplicaRemove(int id) => byId.TryGetValue(id, out var placed) && Detach(placed, false);
    public bool ReplicaHealth(int id, int health)
    {
        if (!byId.TryGetValue(id, out var placed)) return false;
        if (health < 0 || health > placed.Definition.Settings.Health) throw new FormatException("A health is 0 to the definition's " + placed.Definition.Settings.Health + ".");
        if (placed.Health != health) { bool lower = health < placed.Health; placed.Health = health; Bump(); if (lower && health > 0) Hit?.Invoke(placed); }
        return true;
    }
    // TW3: the work left (PNPlacedObject.WorkShare) and the running number of hits. `fresh`: the thing was only just told to this machine, so an earlier hit is not shown again.
    public bool ReplicaWork(int id, byte share, byte hits, bool fresh = false)
    {
        if (share < 1) throw new FormatException("A work share is 1 to 255.");
        if (!byId.TryGetValue(id, out var placed)) return false;
        if (placed.Definition.Settings.Work == null && share != PNWorkShare.Full) throw new FormatException("A thing that takes no work has no work done.");
        bool struck = placed.WorkHits != hits; if (!struck && placed.WorkShare == share) return true;
        placed.Tell(share, hits); Bump(); Reworked?.Invoke(placed);
        if (struck && !fresh) Hit?.Invoke(placed);
        return true;
    }

    // Gives a thing with an interactable another authored key (null = back to the generated one). Used by the map tool; the thing's world object is made when the thing is placed, so a live world does not rename.
    public bool SetKey(int id, string key, out string reason)
    {
        reason = null;
        if (!byId.TryGetValue(id, out var placed)) { reason = "No such thing."; return false; }
        reason = KeyProblem(placed.Definition, key, id); if (reason != null) return false;
        var old = placed.EffectiveKey; if (old != null) byKey.Remove(old);
        placed.Key = key; AddKey(placed); return true;
    }

    // Takes `amount` of health; at zero the thing is broken. Returns true when it was broken.
    public bool Damage(int id, int amount)
    {
        if (amount <= 0 || !byId.TryGetValue(id, out var placed) || !placed.Definition.Settings.Breakable) return false;
        placed.Health = Math.Max(0, placed.Health - amount); Bump();
        if (placed.Health > 0) Hit?.Invoke(placed);
        return placed.Health == 0 && Break(id);
    }

    // The work gate: a packet of work on the thing standing on a cell. Refused when the thing takes no work, a monster is not allowed, or no work type of the packet is accepted with enough power; otherwise the packet's
    // amount comes off the thing's work and it breaks (logic class and all) when none is left. Health is not touched: work and damage are separate ways down.
    public PNWorkOutcome Work(int x, int z, PNWorkPacket packet)
    {
        if (packet == null) throw new ArgumentNullException(nameof(packet));
        var placed = data.InBounds(x, z) ? At(x, z) : null; return placed == null ? PNWorkOutcome.None : Work(placed.Id, packet);
    }
    public PNWorkOutcome Work(int id, PNWorkPacket packet)
    {
        if (packet == null) throw new ArgumentNullException(nameof(packet));
        if (!byId.TryGetValue(id, out var placed)) return PNWorkOutcome.None;
        var work = placed.Definition.Settings.Work;
        if (work == null || !work.Accepts(packet)) return PNWorkOutcome.Refused;
        placed.WorkLeft = Math.Max(0, placed.WorkLeft - packet.Amount);
        worked[id] = PNWorkLimits.RecoverSeconds;
        if (placed.WorkLeft > 0) { placed.WorkHits = unchecked((byte)(placed.WorkHits + 1)); Bump(); Reworked?.Invoke(placed); Hit?.Invoke(placed); }
        return placed.WorkLeft == 0 && Break(id) ? PNWorkOutcome.Broken : PNWorkOutcome.Worked;
    }

    // TW2 (Docs/ToolWorkPlan.md decision 19): a half worked thing nobody works for a while has all its work again. Only the authority calls it, with its game time.
    private readonly Dictionary<int, float> worked = new Dictionary<int, float>();
    public int HalfWorked => worked.Count;
    public void RecoverWork(float delta)
    {
        if (worked.Count == 0 || !(delta > 0)) return;
        foreach (var id in worked.Keys.ToList())
        {
            float left = worked[id] - delta;
            if (left > 0) { worked[id] = left; continue; }
            worked.Remove(id);
            if (byId.TryGetValue(id, out var placed)) { placed.WorkLeft = placed.Definition.Settings.Work?.Left ?? 0; Bump(); Reworked?.Invoke(placed); }
        }
    }

    // Breaks a thing: it leaves, its cells are freed, the logic class runs and what it `becomes` stands in its place (TW5), before anything that leaned on it is looked at: a thing the new one still holds
    // stays. An unbreakable thing can still be taken away with Remove.
    public bool Break(int id)
    {
        if (!byId.TryGetValue(id, out var placed) || !Detach(placed)) return false;
        placed.Definition.Logic.Broken(new PNPlaceableBreakContext(data, editor, placed, placed.Definition.Settings.Params));
        Broke?.Invoke(placed);
        Become(placed, placed.Definition.Settings.Becomes);
        Settle();
        return true;
    }

    // TW5 (Docs/ToolWorkPlan.md 4.3): a bare hand takes a thing that declares `pickup`. It is not broken: neither its logic class nor Broke (its loot on the ground) runs; the caller gives what the
    // pickup gives. False when it is gone (someone else was quicker), is not for hands, or the edit queue is full.
    public bool PickUp(int id)
    {
        if (!byId.TryGetValue(id, out var placed) || placed.Definition.Settings.Pickup == null || !Detach(placed)) return false;
        Become(placed, placed.Definition.Settings.Pickup.Becomes);
        Settle();
        return true;
    }

    // TW5: what a thing becomes stands where it stood: the same cells (or fine position), direction and style; not its authored key. Where the check refuses it (the ground is gone, another thing took the
    // cells, a body stands there) there is simply nothing.
    // The thing that just left, while the one that takes its place is checked.
    private PNPlacedObject replaced;
    // The cells of a thing that blocked the way are freed with the next edits, so until then they still read as solid.
    private bool Vacated(int x, int z) => replaced != null && replaced.Definition.Settings.BlocksPath && replaced.Covers(x, z);
    private void Become(PNPlacedObject old, EveId? next)
    {
        if (!next.HasValue) return;
        var definition = content?.Thing(next.Value); if (definition == null) return;
        replaced = old;
        try
        {
            if (old.Fine.HasValue) TryPlaceSmall(definition, old.Fine.Value.X, old.Fine.Value.Z, old.Direction, null, old.Style, out _, out _);
            else TryPlace(definition, old.X, old.Z, old.Direction, null, old.Style, out _, out _);
        }
        finally { replaced = null; }
    }

    // TW5: the things a bare hand can take whose edge is within `range` metres of a spot (the world's local metres), nearest edge first; at most `most`. Only the cells around the spot are read.
    public void PickablesNear(float x, float z, float range, int most, List<(PNPlacedObject Thing, float Distance)> into)
    {
        into.Clear(); if (pickables.Count == 0 || !(range >= 0)) return;
        int x0 = Math.Max(0, (int)Math.Floor((x - range) / data.CellSize)), x1 = Math.Min(data.Width - 1, (int)Math.Floor((x + range) / data.CellSize));
        int z0 = Math.Max(0, (int)Math.Floor((z - range) / data.CellSize)), z1 = Math.Min(data.Depth - 1, (int)Math.Floor((z + range) / data.CellSize));
        for (int cz = z0; cz <= z1; cz++) for (int cx = x0; cx <= x1; cx++)
        {
            if (!pickables.TryGetValue(Key(cx, cz), out var ids)) continue;
            foreach (var id in ids)
            {
                var thing = byId[id];
                // A thing over several cells is taken at the first of them that is read.
                if (Math.Max(thing.X, x0) != cx || Math.Max(thing.Z, z0) != cz) continue;
                float distance = EdgeDistance(thing, x, z); if (distance <= range) into.Add((thing, distance));
            }
        }
        into.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Thing.Id.CompareTo(b.Thing.Id));
        if (into.Count > most) into.RemoveRange(most, into.Count - most);
    }
    // Metres from a spot to the nearest edge of a thing; 0 inside it.
    public float EdgeDistance(PNPlacedObject thing, float x, float z)
    {
        var area = thing.Area(data.CellSize);
        float dx = Math.Max(0, Math.Abs(x - area.X) - area.SizeX * .5f), dz = Math.Max(0, Math.Abs(z - area.Z) - area.SizeZ * .5f);
        return (float)Math.Sqrt(dx * dx + dz * dz);
    }

    // Takes a thing away without running its logic (a tool or a save that rebuilds the world).
    public bool Remove(int id)
    {
        if (!byId.TryGetValue(id, out var placed) || !Detach(placed)) return false;
        Settle(); return true;
    }

    private bool Detach(PNPlacedObject placed, bool editCells = true)
    {
        if (editCells && placed.Definition.Settings.BlocksPath)
        {
            var result = editor.Submit(new PNGridEditBatch().AddSolidRegion(placed.Region, false));
            if (!result.Accepted) return false;   // the queue is full: keep the thing and try again later
        }
        Unattach(placed);
        LogRemoval(placed.Id); Removed?.Invoke(placed);
        if (editCells && Dislodges) unsettled.Enqueue(placed.Region);
        return true;
    }
}
