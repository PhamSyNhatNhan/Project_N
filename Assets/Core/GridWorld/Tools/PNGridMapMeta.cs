using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What a map says besides its cells (Docs/SandboxPlan.md, step G9): where players and monsters may appear, the gates to other places, zones with spawn rules and fixed monster groups. Plain data, pure C#: the
//     map tool edits it, the save file carries it (field "map" of the grid save, optional) and the spawner and the run frame read it. Coordinates are cells. Parsing is strict: unknown fields, wrong types and
//     out-of-range values are refused, names are lower-case words so they can be referenced from content.
// VI: Phần dữ liệu của một map ngoài các ô (G9): điểm sinh, cổng, vùng có luật sinh, nhóm quái cố định. Thuần dữ liệu; công cụ sửa, file lưu mang (trường "map" tùy chọn), bộ sinh quái và khung run đọc.
public static class PNGridMapLimits
{
    public const int MaxEach = 256, MaxName = 32, MaxEntries = 16, MaxCount = 64;
    public const double MaxRateScale = 4;
}

public sealed class PNMapSpawn
{
    // kind "player": where players enter (entry name = Name); kind "monster": a fixed point a spawner may use.
    public string Name, Kind;
    public int X, Z;
    // The point is the middle of the cell, or with `corner` its lower-left corner: the exact middle of a room with an even number of cells lies on a corner (FirstMapRoomPlan RM3).
    public bool Corner;
    public double CentreX => X + (Corner ? 0 : .5);   // in cells
    public double CentreZ => Z + (Corner ? 0 : .5);
}

public sealed class PNMapGate
{
    public string Name, To;   // To: the id of the place the gate leads to ("" when the run frame decides)
    public PNGridRegion Region;
}

public sealed class PNMapZone
{
    public string Name;
    public PNGridRegion Region;
    public bool SpawnBlock;
    public double RateScale = 1;
}

public sealed class PNMapGroupEntry { public string Entity; public int Count; }

// A named place at a point. A sandbox group holds fixed monsters (Entries); a roguelite room map names the places its waves use and leaves Entries empty (the room definition says which monsters) -
// the room director picks a spot within Radius metres of the point (G10a).
public sealed class PNMapGroup
{
    public const double DefaultRadius = 3, MaxRadius = 50;
    public string Name;
    public int X, Z;
    public bool Corner;
    public double CentreX => X + (Corner ? 0 : .5);   // in cells
    public double CentreZ => Z + (Corner ? 0 : .5);
    public double Radius = DefaultRadius;
    public List<PNMapGroupEntry> Entries = new List<PNMapGroupEntry>();
}

public sealed class PNGridMapMeta
{
    public const string PlayerKind = "player", MonsterKind = "monster";
    public List<PNMapSpawn> Spawns { get; } = new List<PNMapSpawn>();
    public List<PNMapGate> Gates { get; } = new List<PNMapGate>();
    public List<PNMapZone> Zones { get; } = new List<PNMapZone>();
    public List<PNMapGroup> Groups { get; } = new List<PNMapGroup>();
    // Docs/GroundSurfacePlan.md 4.6 (GS2): per material id, the surface weights this map uses instead of the material's (by surface image); a surface not named keeps its weight. Optional.
    public SortedDictionary<string, SortedDictionary<string, double>> SurfaceWeights { get; } = new SortedDictionary<string, SortedDictionary<string, double>>(StringComparer.Ordinal);
    // PL8 (Docs/PlaceablePlan.md 3.10): the map's ambience zones, in world metres (room, rect, circle, void_band); optional, at most PNAmbienceLimits.MaxMapZones. Every machine draws them.
    public List<PNAmbienceZone> Ambience { get; } = new List<PNAmbienceZone>();
    // PL9 (Docs/PlaceablePlan.md 3.11): generator steps run after the map is built (a file map: after it is read), on the host, with the WORLD's seed, so a drawn room gets its scatter per run. Full step ids; at most PNGridMapGen.MaxSteps.
    public JArray Steps { get; } = new JArray();
    // What shows where the map has no floor (PNMapBackdrop); optional, drawn by every machine.
    public PNMapBackdrop Backdrop { get; set; }
    public bool IsEmpty => Spawns.Count == 0 && Gates.Count == 0 && Zones.Count == 0 && Groups.Count == 0 && SurfaceWeights.Count == 0 && Ambience.Count == 0 && Steps.Count == 0 && Backdrop == null;

    public PNGridMapMeta Clone()
    {
        var copy = new PNGridMapMeta();
        copy.Spawns.AddRange(Spawns.Select(x => new PNMapSpawn { Name = x.Name, Kind = x.Kind, X = x.X, Z = x.Z, Corner = x.Corner }));
        copy.Gates.AddRange(Gates.Select(x => new PNMapGate { Name = x.Name, To = x.To, Region = x.Region }));
        copy.Zones.AddRange(Zones.Select(x => new PNMapZone { Name = x.Name, Region = x.Region, SpawnBlock = x.SpawnBlock, RateScale = x.RateScale }));
        copy.Groups.AddRange(Groups.Select(x => new PNMapGroup { Name = x.Name, X = x.X, Z = x.Z, Corner = x.Corner, Radius = x.Radius, Entries = x.Entries.Select(e => new PNMapGroupEntry { Entity = e.Entity, Count = e.Count }).ToList() }));
        foreach (var m in SurfaceWeights) copy.SurfaceWeights[m.Key] = new SortedDictionary<string, double>(m.Value, StringComparer.Ordinal);
        copy.Ambience.AddRange(Ambience);   // zones are immutable
        foreach (var step in Steps) copy.Steps.Add(step.DeepClone());
        copy.Backdrop = Backdrop;   // immutable
        return copy;
    }

    public static bool ValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > PNGridMapLimits.MaxName) return false;
        foreach (char c in name) if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_')) return false;
        return true;
    }

    // Shape check against the world size (not about the cells: that is the tool's validation). Throws FormatException.
    public void CheckShape(int width, int depth)
    {
        void Names(IEnumerable<string> names, string what)
        {
            var list = names.ToList();
            if (list.Count > PNGridMapLimits.MaxEach) throw new FormatException("A map holds at most " + PNGridMapLimits.MaxEach + " " + what + ".");
            if (list.Any(x => !ValidName(x))) throw new FormatException("A " + what + " name is 1 to " + PNGridMapLimits.MaxName + " characters of a-z, 0-9 and _.");
            if (list.Distinct(StringComparer.Ordinal).Count() != list.Count) throw new FormatException("Two " + what + " share a name.");
        }
        Names(Spawns.Select(x => x.Name), "spawn points"); Names(Gates.Select(x => x.Name), "gates"); Names(Zones.Select(x => x.Name), "zones"); Names(Groups.Select(x => x.Name), "groups");
        bool In(int x, int z) => x >= 0 && z >= 0 && x < width && z < depth;
        foreach (var s in Spawns)
        {
            if (s.Kind != PlayerKind && s.Kind != MonsterKind) throw new FormatException("A spawn point is of kind player or monster.");
            if (!In(s.X, s.Z)) throw new FormatException("Spawn point " + s.Name + " is outside the world.");
        }
        foreach (var g in Gates)
        {
            if (!g.Region.IsValid || !In(g.Region.X0, g.Region.Z0) || !In(g.Region.X1, g.Region.Z1)) throw new FormatException("Gate " + g.Name + " is outside the world.");
            if (g.To == null || g.To.Length > 128 || g.To.Length > 0 && !EveId.TryParse(g.To, out _)) throw new FormatException("Gate " + g.Name + " leads to a place id of the form namespace:name, or nowhere.");
        }
        foreach (var z in Zones)
        {
            if (!z.Region.IsValid || !In(z.Region.X0, z.Region.Z0) || !In(z.Region.X1, z.Region.Z1)) throw new FormatException("Zone " + z.Name + " is outside the world.");
            if (double.IsNaN(z.RateScale) || z.RateScale < 0 || z.RateScale > PNGridMapLimits.MaxRateScale) throw new FormatException("Zone " + z.Name + " rate scale is 0 to " + PNGridMapLimits.MaxRateScale + ".");
        }
        foreach (var g in Groups)
        {
            if (!In(g.X, g.Z)) throw new FormatException("Group " + g.Name + " is outside the world.");
            if (g.Entries.Count > PNGridMapLimits.MaxEntries) throw new FormatException("Group " + g.Name + " has 0 to " + PNGridMapLimits.MaxEntries + " entries.");
            if (double.IsNaN(g.Radius) || double.IsInfinity(g.Radius) || g.Radius <= 0 || g.Radius > PNMapGroup.MaxRadius) throw new FormatException("Group " + g.Name + " radius is above 0 and at most " + PNMapGroup.MaxRadius + " metres.");
            foreach (var e in g.Entries)
                if (e.Entity == null || e.Entity.Length > 128 || !EveId.TryParse(e.Entity, out _) || e.Count < 1 || e.Count > PNGridMapLimits.MaxCount) throw new FormatException("Group " + g.Name + " has a bad entry.");
        }
        if (Steps.Count > PNGridMapGen.MaxSteps) throw new FormatException("A map runs at most " + PNGridMapGen.MaxSteps + " steps after it is built.");
        if (Steps.Any(x => !(x is JObject))) throw new FormatException("A map's steps are generator step objects.");
        if (Ambience.Count > PNAmbienceLimits.MaxMapZones) throw new FormatException("A map has at most " + PNAmbienceLimits.MaxMapZones + " ambience zones.");
        if (SurfaceWeights.Count > PNGridMapLimits.MaxEach) throw new FormatException("A map overrides the surfaces of at most " + PNGridMapLimits.MaxEach + " materials.");
        foreach (var m in SurfaceWeights)
        {
            if (m.Key == null || m.Key.Length > 128 || !EveId.TryParse(m.Key, out _)) throw new FormatException("surfaceWeights names a material id of the form namespace:name.");
            if (m.Value == null || m.Value.Count < 1 || m.Value.Count > PNGroundLimits.MaxSurfaces) throw new FormatException("surfaceWeights of " + m.Key + " lists 1 to " + PNGroundLimits.MaxSurfaces + " surfaces.");
            foreach (var w in m.Value)
            {
                if (string.IsNullOrEmpty(w.Key) || w.Key.Length > 256) throw new FormatException("surfaceWeights of " + m.Key + " names a surface image.");
                if (double.IsNaN(w.Value) || w.Value < 0 || w.Value > PNGroundLook.MaxWeight) throw new FormatException("A surface weight of " + m.Key + " is 0 to " + PNGroundLook.MaxWeight + ".");
            }
        }
    }

    // Against the registered materials (a map load): every material named exists and every image named is one of its surfaces, and a material keeps a surface above weight 0. Throws FormatException.
    // PL8: against the registries (a map load): every ambience zone names a registered kind and condition. Throws FormatException.
    public void CheckAmbience(EveRegistryHub hub) { foreach (var zone in Ambience) zone.ValidateReferences(hub); }
    // PL9: against the session's steps (a map load): every step after the build is registered, with its declared fields.
    public void CheckSteps(Func<string, PNMapStepDefinition> steps) { if (Steps.Count > 0) PNGridMapGen.Validate(Steps, steps); }

    public void CheckSurfaces(Func<string, PNGroundLook> look)
    {
        foreach (var m in SurfaceWeights)
        {
            var l = look(m.Key) ?? throw new FormatException("surfaceWeights names " + m.Key + ", which is not a registered material with surfaces.");
            foreach (var w in m.Value) if (!l.Surfaces.Any(s => s.Image == w.Key)) throw new FormatException("surfaceWeights of " + m.Key + " names " + w.Key + ", which is not one of its surfaces.");
            if (l.Surfaces.All(s => (m.Value.TryGetValue(s.Image, out double v) ? v : s.Weight) <= 0)) throw new FormatException("surfaceWeights of " + m.Key + " leaves no surface above weight 0.");
        }
    }

    public JObject ToJson()
    {
        var json = new JObject
        {
            ["spawns"] = new JArray(Spawns.Select(x => new JObject { ["name"] = x.Name, ["kind"] = x.Kind, ["x"] = x.X, ["z"] = x.Z })),
            ["gates"] = new JArray(Gates.Select(x => new JObject { ["name"] = x.Name, ["to"] = x.To, ["x0"] = x.Region.X0, ["z0"] = x.Region.Z0, ["x1"] = x.Region.X1, ["z1"] = x.Region.Z1 })),
            ["zones"] = new JArray(Zones.Select(x => new JObject { ["name"] = x.Name, ["x0"] = x.Region.X0, ["z0"] = x.Region.Z0, ["x1"] = x.Region.X1, ["z1"] = x.Region.Z1, ["spawnBlock"] = x.SpawnBlock, ["rateScale"] = x.RateScale })),
            ["groups"] = new JArray(Groups.Select(x => new JObject { ["name"] = x.Name, ["x"] = x.X, ["z"] = x.Z, ["radius"] = x.Radius, ["entries"] = new JArray(x.Entries.Select(e => new JObject { ["entity"] = e.Entity, ["count"] = e.Count })) }))
        };
        for (int i = 0; i < Spawns.Count; i++) if (Spawns[i].Corner) json["spawns"][i]["corner"] = true;
        for (int i = 0; i < Groups.Count; i++) if (Groups[i].Corner) json["groups"][i]["corner"] = true;
        if (SurfaceWeights.Count > 0)
        {
            var weights = new JObject();
            foreach (var m in SurfaceWeights) { var o = new JObject(); foreach (var w in m.Value) o[w.Key] = w.Value; weights[m.Key] = o; }
            json["surfaceWeights"] = weights;
        }
        if (Ambience.Count > 0) json["ambience"] = new JArray(Ambience.Select(x => x.ToJson()));
        if (Steps.Count > 0) json["steps"] = Steps.DeepClone();
        if (Backdrop != null) json["backdrop"] = Backdrop.ToJson();
        return json;
    }

    public static PNGridMapMeta Parse(JToken token, int width, int depth)
    {
        var obj = token as JObject ?? throw new FormatException("A map block is an object.");
        foreach (var p in obj.Properties()) if (p.Name != "spawns" && p.Name != "gates" && p.Name != "zones" && p.Name != "groups" && p.Name != "surfaceWeights" && p.Name != "ambience" && p.Name != "steps" && p.Name != "backdrop") throw new FormatException("Unknown map field: " + p.Name);
        JArray Items(string name) => obj[name] == null ? new JArray() : obj[name] as JArray ?? throw new FormatException("Map field " + name + " must be an array.");
        var meta = new PNGridMapMeta();
        foreach (var item in Items("spawns"))
        {
            var o = Obj(item, new[] { "name", "kind", "x", "z" }, "corner");
            meta.Spawns.Add(new PNMapSpawn { Name = Str(o, "name"), Kind = Str(o, "kind"), X = Int(o, "x"), Z = Int(o, "z"), Corner = Corner(o) });
        }
        foreach (var item in Items("gates"))
        {
            var o = Obj(item, "name", "to", "x0", "z0", "x1", "z1");
            meta.Gates.Add(new PNMapGate { Name = Str(o, "name"), To = Str(o, "to"), Region = new PNGridRegion(Int(o, "x0"), Int(o, "z0"), Int(o, "x1"), Int(o, "z1")) });
        }
        foreach (var item in Items("zones"))
        {
            var o = Obj(item, "name", "x0", "z0", "x1", "z1", "spawnBlock", "rateScale");
            if (o["spawnBlock"]?.Type != JTokenType.Boolean) throw new FormatException("Zone spawnBlock must be a boolean.");
            if (o["rateScale"] == null || o["rateScale"].Type != JTokenType.Integer && o["rateScale"].Type != JTokenType.Float) throw new FormatException("Zone rateScale must be a number.");
            meta.Zones.Add(new PNMapZone { Name = Str(o, "name"), Region = new PNGridRegion(Int(o, "x0"), Int(o, "z0"), Int(o, "x1"), Int(o, "z1")), SpawnBlock = (bool)o["spawnBlock"], RateScale = (double)o["rateScale"] });
        }
        foreach (var item in Items("groups"))
        {
            var o = Obj(item, new[] { "name", "x", "z", "entries" }, "radius", "corner");
            var group = new PNMapGroup { Name = Str(o, "name"), X = Int(o, "x"), Z = Int(o, "z"), Corner = Corner(o) };
            if (o["radius"] != null)
            {
                if (o["radius"].Type != JTokenType.Integer && o["radius"].Type != JTokenType.Float) throw new FormatException("Group radius must be a number.");
                group.Radius = (double)o["radius"];
            }
            if (!(o["entries"] is JArray entries)) throw new FormatException("Group entries must be an array.");
            foreach (var entry in entries)
            {
                var e = Obj(entry, "entity", "count");
                group.Entries.Add(new PNMapGroupEntry { Entity = Str(e, "entity"), Count = Int(e, "count") });
            }
            meta.Groups.Add(group);
        }
        if (obj["surfaceWeights"] != null)
        {
            if (!(obj["surfaceWeights"] is JObject weights)) throw new FormatException("surfaceWeights is an object of materials.");
            foreach (var m in weights.Properties())
            {
                if (!(m.Value is JObject surfaces)) throw new FormatException("surfaceWeights of " + m.Name + " is an object of surface images.");
                var map = new SortedDictionary<string, double>(StringComparer.Ordinal);
                foreach (var w in surfaces.Properties())
                {
                    if (w.Value.Type != JTokenType.Integer && w.Value.Type != JTokenType.Float) throw new FormatException("A surface weight is a number.");
                    map[w.Name] = (double)w.Value;
                }
                meta.SurfaceWeights[m.Name] = map;
            }
        }
        if (obj["backdrop"] != null) meta.Backdrop = new PNMapBackdrop(obj["backdrop"]);
        if (obj["ambience"] != null) meta.Ambience.AddRange(PNAmbienceZone.ParseList(obj["ambience"], false));
        if (obj["steps"] != null) { if (!(obj["steps"] is JArray steps)) throw new FormatException("Map field steps must be an array."); foreach (var step in steps) meta.Steps.Add(step.DeepClone()); }
        meta.CheckShape(width, depth);
        return meta;
    }

    private static bool Corner(JObject o) => o["corner"] != null && (o["corner"].Type == JTokenType.Boolean ? (bool)o["corner"] : throw new FormatException("A map point's corner is true or false."));
    private static JObject Obj(JToken token, params string[] fields) => Obj(token, fields, new string[0]);
    // `optional` fields may be missing; any other field not in `fields` is refused.
    private static JObject Obj(JToken token, string[] fields, params string[] optional)
    {
        var o = token as JObject ?? throw new FormatException("A map entry is an object.");
        foreach (var p in o.Properties()) if (Array.IndexOf(fields, p.Name) < 0 && Array.IndexOf(optional, p.Name) < 0) throw new FormatException("Unknown map entry field: " + p.Name);
        foreach (var f in fields) if (o[f] == null) throw new FormatException("Map entry field missing: " + f);
        return o;
    }
    private static string Str(JObject o, string f) => o[f].Type == JTokenType.String ? (string)o[f] : throw new FormatException("Map entry field " + f + " must be a string.");
    private static int Int(JObject o, string f) => o[f].Type == JTokenType.Integer ? checked((int)o[f]) : throw new FormatException("Map entry field " + f + " must be an integer.");
}
