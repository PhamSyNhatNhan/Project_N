using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: The saved form of a container store (Docs/ItemFoundationPlan.md IT2, section 3.6), and the file that keeps a person's profile storage.
//     { "schema": 1, "containers": [ { "type", "owner", "version", "slots", "items": [ { "slot", "stack" } ] } ], "outbox": [ ... ], "received": [ ids ] }
//     Nothing is lost when content changes: a stack of a removed mod is kept exactly (PNItemStack.Parse), a container of a removed type, or one with more slots than its type now
//     allows, is kept as read ("dormant") and written back, and comes back when the mod does. A file from a newer schema is never overwritten.
// VI: Dạng lưu của kho nơi chứa và tệp kho cá nhân. Đổi nội dung không mất gì: chồng của mod đã gỡ giữ nguyên, nơi chứa loại lạ giữ dạng thô và ghi lại. Tệp schema mới hơn không bị ghi đè.
public static class PNContainerSave
{
    public const int Schema = 1;

    public static JObject ToJson(PNContainerStore store) => ToJson(store, null, null, true);

    // Part of a store (a world keeps only its own containers): `keep` is asked with "type|owner" of every live and dormant container, `send` with every handoff of the outbox.
    public static JObject ToJson(PNContainerStore store, Func<string, bool> keep, Func<PNItemHandoff, bool> send, bool received)
    {
        var containers = new List<(string Sort, JObject Json)>();
        foreach (var c in store.All)
        {
            if (keep != null && !keep(c.Key.ToString())) continue;
            var items = new JArray(c.Filled().Select(x => new JObject { ["slot"] = x.Key, ["stack"] = x.Value.ToJson() }));
            var json = c.Key.ToJson();
            json["version"] = c.Version; json["slots"] = c.Count; json["items"] = items;
            containers.Add((c.Key.ToString(), json));
        }
        foreach (var d in store.Dormant) if (keep == null || keep(d.Key)) containers.Add((d.Key, (JObject)d.Value.DeepClone()));
        return new JObject
        {
            ["schema"] = Schema,
            ["containers"] = new JArray(containers.OrderBy(x => x.Sort, StringComparer.Ordinal).Select(x => x.Json)),
            ["outbox"] = new JArray(store.Outbox.Where(h => send == null || send(h)).Select(h => new JObject { ["id"] = h.Id, ["from"] = h.From.ToJson(), ["fromSlot"] = h.FromSlot, ["target"] = h.Target, ["stack"] = h.Stack.ToJson(), ["stuck"] = h.Stuck })),
            ["received"] = new JArray(received ? store.ReceivedIds : Enumerable.Empty<string>()),
        };
    }

    // True when the text comes from a newer schema: the caller keeps it untouched and does not save over it.
    public static bool IsNewer(JObject json) => json?["schema"]?.Type == JTokenType.Integer && json["schema"].Value<long>() > Schema;

    // Fills an EMPTY store from saved JSON. Malformed data is a FormatException and the store stays empty. Returns what was kept dormant (type|owner).
    public static List<string> Load(PNContainerStore store, JObject json)
    {
        if (store.All.Any() || store.Dormant.Count > 0 || store.Outbox.Count > 0) throw new InvalidOperationException("A container store is loaded once, while empty.");
        return Read(store, json, false);
    }

    // Adds a part saved with a world to a store that already holds others: its containers replace any of the same key, its handoffs join the outbox (an id already there is kept as is),
    // its received ids join the list. All or nothing, like Load. Returns every container it brought ("type|owner"), dormant ones included.
    public static List<string> Merge(PNContainerStore store, JObject json, out List<string> dormant)
    {
        var all = new List<string>();
        dormant = Read(store, json, true, all);
        return all;
    }

    private static List<string> Read(PNContainerStore store, JObject json, bool merge, List<string> all = null)
    {
        if (json == null || json["schema"]?.Type != JTokenType.Integer) throw new FormatException("A container save has a schema.");
        long schema = json["schema"].Value<long>();
        if (schema > Schema) throw new FormatException("A container save from a newer version (schema " + schema + ").");
        if (schema < 1) throw new FormatException("Unknown container save schema " + schema + ".");
        var restored = new List<(PNContainerKey Key, PNItemStack[] Slots, ulong Version)>();
        var dormant = new List<(string Key, JObject Raw)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in Array(json, "containers"))
        {
            if (!(token is JObject c)) throw new FormatException("A saved container is an object.");
            var key = PNContainerKey.Parse(new JObject { ["type"] = c["type"], ["owner"] = c["owner"] });
            if (!seen.Add(key.ToString())) throw new FormatException("Container " + key + " is saved twice.");
            long version = c["version"]?.Type == JTokenType.Integer ? PNItemState.Whole(c["version"], "A container version") : throw new FormatException("A saved container has a version.");
            long count = c["slots"]?.Type == JTokenType.Integer ? PNItemState.Whole(c["slots"], "A container's slot count") : throw new FormatException("A saved container has a slot count.");
            if (version < 0 || count < 1 || count > PNContainerLimits.MaxSlots) throw new FormatException("Container " + key + ": version >= 0, 1 to " + PNContainerLimits.MaxSlots + " slots.");
            var slots = new PNItemStack[count];
            foreach (var entry in Array(c, "items"))
            {
                if (!(entry is JObject e) || e.Count != 2) throw new FormatException("A saved slot is { slot, stack }.");
                long slot = PNItemState.Whole(e["slot"], "A saved slot index");
                if (slot < 0 || slot >= count || slots[slot] != null) throw new FormatException("Container " + key + ": slot " + slot + " is outside or saved twice.");
                slots[slot] = PNItemStack.Parse(e["stack"]);
            }
            foreach (var p in c.Properties()) if (p.Name != "type" && p.Name != "owner" && p.Name != "version" && p.Name != "slots" && p.Name != "items") throw new FormatException("A saved container has no field " + p.Name + ".");
            bool known = store.Registry.ContainerTypes().TryGet(key.Type, out var type);
            if (!known || count > type.MaxSlots) dormant.Add((key.ToString(), c));
            else restored.Add((key, slots, (ulong)version));
        }
        var handoffs = new List<PNItemHandoff>();
        foreach (var token in Array(json, "outbox"))
        {
            if (!(token is JObject h) || h["id"]?.Type != JTokenType.String || h["target"]?.Type != JTokenType.String || h["stuck"]?.Type != JTokenType.Boolean) throw new FormatException("A saved handoff is { id, from, fromSlot, target, stack, stuck }.");
            try { handoffs.Add(new PNItemHandoff((string)h["id"], PNContainerKey.Parse(h["from"]), checked((int)PNItemState.Whole(h["fromSlot"], "A handoff slot")), (string)h["target"], PNItemStack.Parse(h["stack"])) { Stuck = (bool)h["stuck"] }); }
            catch (Exception error) when (error is ArgumentException || error is OverflowException) { throw new FormatException(error.Message, error); }
        }
        if (handoffs.Count > PNContainerLimits.MaxOutbox || handoffs.Select(x => x.Id).Distinct().Count() != handoffs.Count) throw new FormatException("At most " + PNContainerLimits.MaxOutbox + " distinct handoffs.");
        var ids = Array(json, "received").Select(x => x.Type == JTokenType.String && PNItemHandoff.ValidId((string)x) ? (string)x : throw new FormatException("A received id is a handoff id.")).ToList();
        if (ids.Count > PNContainerLimits.MaxReceivedIds) throw new FormatException("At most " + PNContainerLimits.MaxReceivedIds + " received ids.");
        if (merge && store.Outbox.Count + handoffs.Count(h => store.Outbox.All(x => x.Id != h.Id)) > PNContainerLimits.MaxOutbox) throw new FormatException("Too many items on their way.");
        foreach (var r in restored) store.Restore(r.Key, r.Slots, r.Version);
        foreach (var d in dormant) store.KeepDormant(d.Key, d.Raw);
        if (merge) store.MergeHandoffs(handoffs, ids); else store.RestoreHandoffs(handoffs, ids);
        all?.AddRange(restored.Select(x => x.Key.ToString()).Concat(dormant.Select(x => x.Key)));
        return dormant.Select(x => x.Key).ToList();
    }

    private static JArray Array(JObject json, string name)
    {
        var token = json[name];
        if (token == null) return new JArray();
        return token as JArray ?? throw new FormatException("'" + name + "' is a list.");
    }
}

public enum PNContainerFileStatus { Missing, Loaded, RestoredFromBackup, Corrupt, NewerVersion }

// The one file of a person's own containers (scope profile: the storage). Kept like the profile: temp file then replace, `.bak`, a corrupt file renamed `.corrupt`, a newer file untouched.
public sealed class PNContainerFile
{
    public const string FileName = "containers.json";
    public const int MaxBytes = 1 << 20;
    private readonly string folder, path, backup, corrupt, temp;
    private bool locked;

    public PNContainerFile(string folder)
    {
        this.folder = Path.GetFullPath(folder ?? throw new ArgumentNullException(nameof(folder)));
        Directory.CreateDirectory(this.folder);
        PNWorldFileStore.RejectReparse(this.folder);
        path = Path.Combine(this.folder, FileName); backup = path + ".bak"; corrupt = path + ".corrupt"; temp = path + ".tmp";
        foreach (var p in new[] { path, backup, corrupt, temp }) PNWorldFileStore.RejectReparse(p);
    }
    public string FilePath => path;
    public bool SaveRefused => locked;

    private static JObject Read(string file)
    {
        PNWorldFileStore.RejectReparse(file);
        var info = new FileInfo(file);
        if (!info.Exists) return null;
        if (info.Length > MaxBytes) throw new FormatException("The container file is too large.");
        using (var reader = new JsonTextReader(new StringReader(new UTF8Encoding(false, true).GetString(File.ReadAllBytes(file)))) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
        {
            try { return JObject.Load(reader); }
            catch (JsonException error) { throw new FormatException(error.Message, error); }
        }
    }

    // Fills an empty store. On a corrupt file the store stays empty or holds the backup; on a newer file it stays empty and Save refuses.
    public PNContainerFileStatus Load(PNContainerStore store)
    {
        locked = false;
        bool TryBackup()
        {
            try
            {
                var b = File.Exists(backup) ? Read(backup) : null;
                if (b == null || PNContainerSave.IsNewer(b)) return false;
                PNContainerSave.Load(store, b); return true;
            }
            catch (Exception e) when (e is FormatException || e is IOException || e is DecoderFallbackException) { return false; }
        }
        if (!File.Exists(path)) return TryBackup() ? PNContainerFileStatus.RestoredFromBackup : PNContainerFileStatus.Missing;
        try
        {
            var json = Read(path);
            if (PNContainerSave.IsNewer(json)) { locked = true; return PNContainerFileStatus.NewerVersion; }
            PNContainerSave.Load(store, json);
            return PNContainerFileStatus.Loaded;
        }
        catch (Exception e) when (e is FormatException || e is DecoderFallbackException || e is IOException)
        {
            if (e is IOException && !File.Exists(path)) return PNContainerFileStatus.Missing;
            try { File.Copy(path, corrupt, true); File.Delete(path); } catch (IOException) { }
            return TryBackup() ? PNContainerFileStatus.RestoredFromBackup : PNContainerFileStatus.Corrupt;
        }
    }

    public void Save(PNContainerStore store)
    {
        if (locked) throw new InvalidOperationException("The container file comes from a newer version and is not overwritten.");
        var bytes = new UTF8Encoding(false).GetBytes(PNContainerSave.ToJson(store).ToString(Formatting.None));
        if (bytes.Length > MaxBytes) throw new InvalidOperationException("The container file would pass " + MaxBytes + " bytes.");
        foreach (var p in new[] { folder, path, temp, backup }) PNWorldFileStore.RejectReparse(p);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
        if (File.Exists(path)) File.Replace(temp, path, backup, true); else File.Move(temp, path);
    }
}
