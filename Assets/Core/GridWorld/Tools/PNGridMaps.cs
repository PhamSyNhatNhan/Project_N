using System;
using EveEngine;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

// EN: The maps a grid world can be made from (Docs/SandboxPlan.md, step G9), by id. A map is either a FILE (a snapshot made with the map tool: cells, placed things, the map block) or a GENERATED one (a chain of
//     generator steps run once with the world's seed). The world provider asks for a map by the id in the world's descriptor; the built-in test maps (`PNGridTestMaps`) stay as they are. A map file is the snapshot of step G7
//     plus its descriptor, not wrapped in the world-save envelope (a map belongs to no world definition). Since PL9a (Docs/PlaceablePlan.md 3.14) maps are definitions of the session registry `gridMaps`
//     (`hub.GridMaps()`), registered by content modules at startup; the editor's play test registers its file map in its own session the same way, nothing is removed or registered twice.
// VI: Các map mà world lưới có thể dựng từ, theo id: FILE (snapshot do công cụ tạo) hoặc SINH (chuỗi bước chạy một lần với seed của world). Provider hỏi map theo id trong descriptor; map thử dựng sẵn giữ nguyên.
public sealed class PNGridMapEntry
{
    public string Id { get; }
    // The map block, known without building (a client uses it for the player entries; it never builds the cells).
    public PNGridMapMeta Meta { get; }
    private readonly PNGridWorldSnapshot snapshot;
    private readonly JArray chain;
    private readonly Func<string, PNGridStamp> stamps;
    private readonly Func<string, PNMapStepDefinition> steps;
    public bool Generated => chain != null;
    // The generator chain of a generated map (a copy), or null.
    public JArray Chain => (JArray)chain?.DeepClone();

    internal PNGridMapEntry(string id, PNGridWorldSnapshot snapshot) { Id = id; this.snapshot = snapshot; Meta = snapshot.Meta; }
    internal PNGridMapEntry(string id, JArray chain, Func<string, PNMapStepDefinition> steps, Func<string, PNGridStamp> stamps, PNGridMapMeta meta) { Id = id; this.chain = chain; this.steps = steps; this.stamps = stamps; Meta = meta; }

    // The cells of the map for a world of this shape. A generated map is made now (same seed, same cells).
    // PL9: the map block's `steps` run after the build (a file map: after it is read) with the world's seed; they need the session's steps (`content.Steps`).
    // A world being opened runs this beside the main thread (PNGridWorldProvider), so a registered step, shape rule or placement rule works on the document it is given and touches no Unity object.
    public PNGridWorldSnapshot Build(PNGridWorldDescriptor descriptor, IReadOnlyList<string> palette, bool[] walkable, Func<string, PNPlaceableDefinition> resolve, PNGridMapContent content = null, System.Threading.CancellationToken stop = default)
    {
        if (snapshot != null)
        {
            if (Meta == null || Meta.Steps.Count == 0) return snapshot;
            var after = PNGridMapDoc.FromSnapshot(snapshot, walkable, resolve, content, descriptor);   // the world's descriptor: its seed and scatter factors
            RunAfter(after, descriptor.Seed, content, stop);
            return after.ToSnapshot();
        }
        var doc = new PNGridMapDoc(descriptor, palette, walkable, resolve) { Content = content };
        PNGridMapGen.Run(doc, chain, descriptor.Seed, steps, stamps, stop: stop);
        if (Meta != null)
        {
            foreach (var s in Meta.Spawns) doc.SetSpawn(s.Name, s.Kind, s.X, s.Z);
            foreach (var g in Meta.Gates) doc.SetGate(g.Name, g.Region, g.To);
            foreach (var z in Meta.Zones) doc.SetZone(z.Name, z.Region, z.SpawnBlock, z.RateScale);
            foreach (var g in Meta.Groups) doc.SetGroup(g.Name, g.X, g.Z, g.Entries.Select(e => (e.Entity, e.Count)), g.Radius);
            foreach (var a in Meta.Ambience) doc.Meta.Ambience.Add(a);   // PL11: the world takes its meta from this snapshot, so the ambience zones go with it (they are read-only data)
            doc.Meta.Backdrop = Meta.Backdrop;
            foreach (var s in Meta.Spawns) if (s.Corner) doc.Meta.Spawns.First(x => x.Name == s.Name).Corner = true;
            foreach (var g in Meta.Groups) if (g.Corner) doc.Meta.Groups.First(x => x.Name == g.Name).Corner = true;
            RunAfter(doc, descriptor.Seed, content, stop);
        }
        return doc.ToSnapshot();
    }

    // The seed the steps after the build run with, from the world's seed (the map tool's preview uses the same).
    public static long AfterSeed(long worldSeed) => unchecked((long)PNGridRandom.Mix(unchecked((ulong)worldSeed) ^ PNGridRandom.Fnv("after")));

    private void RunAfter(PNGridMapDoc doc, long seed, PNGridMapContent content, System.Threading.CancellationToken stop)
    {
        if (Meta == null || Meta.Steps.Count == 0) return;
        var registered = content?.Steps ?? steps ?? throw new InvalidOperationException("Map " + Id + " runs steps after it is built; that needs the session's steps.");
        // the after-steps draw from their own streams: the world's seed mixed with "after"
        PNGridMapGen.Run(doc, Meta.Steps, AfterSeed(seed), registered, null, decorOnly: true, stop: stop);
    }
}

// A map of the session registry `gridMaps` (PL9a): a file map (its snapshot) or a generated one (a chain checked against the session's steps when it is made).
public sealed class PNGridMapDefinition : EveEngine.EveIIdentified
{
    public EveEngine.EveId Id { get; }
    public string Description { get; }
    [Newtonsoft.Json.JsonIgnore] public PNGridMapEntry Entry { get; }
    public bool Generated => Entry.Generated;
    private PNGridMapDefinition(EveEngine.EveId id, PNGridMapEntry entry, string description) { Id = id; Entry = entry; Description = description ?? ""; }

    public static PNGridMapDefinition File(string id, PNGridWorldSnapshot snapshot, string description = "")
        => new PNGridMapDefinition(EveEngine.EveId.Parse(PNGridMaps.CheckId(id)), new PNGridMapEntry(id, snapshot ?? throw new ArgumentNullException(nameof(snapshot))), description);

    // `meta` (optional) is the map block of a generated map: spawn points, gates, zones and groups are all put into the built map. The chain is checked against the steps of `hub` (the session making it).
    public static PNGridMapDefinition Generate(EveEngine.EveRegistryHub hub, string id, JArray chain, Func<string, PNGridStamp> stamps = null, PNGridMapMeta meta = null, string description = "")
    {
        var steps = PNMapSteps.Of(hub);
        PNGridMapGen.Validate(chain ?? throw new ArgumentNullException(nameof(chain)), steps);
        meta?.CheckSteps(steps);
        return new PNGridMapDefinition(EveEngine.EveId.Parse(PNGridMaps.CheckId(id)), new PNGridMapEntry(id, (JArray)chain.DeepClone(), steps, stamps, meta), description);
    }
}

public static class PNGridMaps
{
    // A file's world is of the file's format (PNGridSaveLimits): 4 is written; 3 (PL6/PL7: held bits, decor), 2 (Docs/GroundSurfacePlan.md GS2) and 1 are still read.
    public const int MaxFileBytes = 64 * 1024 * 1024, FileFormat = PNGridSaveLimits.Format, StackFileFormat = 2, LegacyFileFormat = 1;
    internal static string CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > PNGridWorldLimits.MaxMapIdLength || !EveEngine.EveId.TryParse(id, out _)) throw new ArgumentException("A map id of the form namespace:name is required.", nameof(id));
        if (PNGridTestMaps.Knows(id)) throw new ArgumentException("Map " + id + " is a built-in test map.", nameof(id));
        return id;
    }

    // The map `id` of a session's registry, or null (also for the built-in test maps, which PNGridTestMaps fills by code).
    public static PNGridMapEntry Find(EveEngine.EveRegistryHub hub, string id)
        => hub != null && id != null && EveEngine.EveId.TryParse(id, out var parsed) && hub.GridMaps().TryGet(parsed, out var definition) ? definition.Entry : null;

    // ---- the file ----
    public static string ToFileJson(PNGridWorldSnapshot snapshot)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        var file = new JObject { ["format"] = FileFormat, ["descriptor"] = snapshot.Descriptor.ToJson(), ["world"] = snapshot.ToJson() };
        return file.ToString(Newtonsoft.Json.Formatting.None);
    }

    public static PNGridWorldSnapshot ParseFile(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxFileBytes) throw new FormatException("A map file is 1 byte to " + MaxFileBytes + " bytes.");
        JObject file;
        try { file = JObject.Parse(json); } catch (Newtonsoft.Json.JsonException error) { throw new FormatException("A map file is not valid JSON: " + error.Message); }
        foreach (var p in file.Properties()) if (p.Name != "format" && p.Name != "descriptor" && p.Name != "world") throw new FormatException("Unknown map file field: " + p.Name);
        if (file["format"]?.Type != JTokenType.Integer || (int)file["format"] < LegacyFileFormat || (int)file["format"] > FileFormat) throw new FormatException("Unknown map file format.");
        int worldFormat = (int)file["format"];
        if (!(file["world"] is JObject world) || world["format"]?.Type != JTokenType.Integer || (int)world["format"] != worldFormat) throw new FormatException("A map file of format " + (int)file["format"] + " holds a world of format " + worldFormat + ".");
        var descriptor = PNGridWorldDescriptor.Parse(file["descriptor"]);
        return PNGridWorldSnapshot.Parse(file["world"], descriptor);
    }

    public static void WriteFile(string path, PNGridWorldSnapshot snapshot)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("A path is required.", nameof(path));
        var bytes = new UTF8Encoding(false).GetBytes(ToFileJson(snapshot));
        if (bytes.Length > MaxFileBytes) throw new InvalidOperationException("The map is too large for a map file.");
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
    }

    public static PNGridWorldSnapshot ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("No map file at " + path);
        if (info.Length > MaxFileBytes) throw new FormatException("A map file is at most " + MaxFileBytes + " bytes.");
        return ParseFile(File.ReadAllText(path, Encoding.UTF8));
    }
}
