using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Items lying in a world (Docs/ItemFoundationPlan.md 3.7, IT3). A drop is an entry in a light list, not an entity: a stack, a free position, when it may be picked up, when it goes away, and
//     optionally a person: Private (a share-each loot roll: only they see and take it) or reserved until OwnerUntil (only they take it for a while). The host owns the list; every source (an enemy dying,
//     a placed thing broken, a player throwing, a container ending) adds through Add. Equal stacks close together merge; a world holds at most MaxPerWorld (the oldest goes first).
//     Picking up goes through the container gate (PickUp): what does not fit stays on the ground. Times are seconds of the host's clock, given by the caller.
//     Channel data: PNDropSender (host, per client and world: what is near the client's player and visible to them, as differences) and PNDropReplica (client, read-only copies).
// VI: Đồ nằm trong world: một mục trong danh sách nhẹ ở máy chủ. Gộp đồ giống nhau gần nhau, trần mỗi world, nhặt qua cổng nơi chứa (phần không vừa nằm lại).
// The public ids of the drop system (IT3): world features, sync commands and the grid save section. In Core so content validation (and the standalone suite) can name them.
public static class PNDropIds
{
    public static readonly EveId Feature = EveId.Parse("project_n:item_drops");
    public static readonly EveId SavedFeature = EveId.Parse("project_n:item_drops_saved");
    public static readonly EveId PressFeature = EveId.Parse("project_n:item_drops_press");
    public static readonly EveId PickupCommand = EveId.Parse("project_n:drop_pickup");
    public static readonly EveId ThrowCommand = EveId.Parse("project_n:drop_throw");
    public const string Section = "project_n:drops";
}

public static class PNDropLimits
{
    public const int MaxPerWorld = 512;
    public const float MergeRadius = 1f;
    public const double LifetimeSeconds = 300;
    public const double PickupDelaySeconds = 0.6;
    public const float AutoPickupRadius = 1.2f;
    public const float PressPickupRadius = 2.5f;
    public const float InterestRadius = 32f;
    public const float LeaveRadius = 36f;
    public const float MaxCoordinate = 100000f;
    // Metres a drop keeps from the edge of a grid world.
    public const float EdgeMargin = 0.3f;
    public const int MaxEntriesPerPacket = 32;
    public const int MaxPacketBytes = 8192;
    public const int PacketsPerFrame = 4;
    public const int MaxSavedBytes = 1 << 20;
}

public sealed class PNDrop
{
    public int Id { get; }
    public PNItemStack Stack { get; internal set; }
    public float X { get; internal set; }
    public float Y { get; internal set; }
    public float Z { get; internal set; }
    public double Expires { get; internal set; }
    public double PickupAt { get; internal set; }
    // The person this drop is for (a PlayerId), or null.
    public string Owner { get; }
    public double OwnerUntil { get; }
    public bool Private { get; }
    // Rises whenever the drop changes (the channel sends it again).
    public int Version { get; internal set; }
    internal PNDrop(int id, PNItemStack stack, float x, float y, float z, double expires, double pickupAt, string owner, double ownerUntil, bool isPrivate)
    { Id = id; Stack = stack; X = x; Y = y; Z = z; Expires = expires; PickupAt = pickupAt; Owner = owner; OwnerUntil = ownerUntil; Private = isPrivate; Version = 1; }
    public bool VisibleTo(string playerId) => !Private || Owner == playerId;
    public bool MayTake(string playerId, double now) => now >= PickupAt && VisibleTo(playerId) && (Owner == null || now >= OwnerUntil && !Private || Owner == playerId);
    public float DistanceSquared(float x, float z) { float dx = X - x, dz = Z - z; return dx * dx + dz * dz; }
}

public sealed class PNDropList
{
    private readonly EveRegistryHub hub;
    private readonly Dictionary<int, PNDrop> drops = new Dictionary<int, PNDrop>();
    private readonly List<JObject> dormant = new List<JObject>();
    private int nextId = 1;
    public PNDropList(EveRegistryHub hub) { this.hub = hub ?? throw new ArgumentNullException(nameof(hub)); }
    public IEnumerable<PNDrop> All => drops.Values;
    public int Count => drops.Count;
    // Rises with every change (add, merge, take, remove); the save and the channel watch it.
    public long Revision { get; private set; }
    public PNDrop Get(int id) => drops.TryGetValue(id, out var d) ? d : null;
    public event Action<PNDrop> Removed;

    // Puts a stack on the ground (merged into an equal stack within MergeRadius when it fits). Returns the drop that holds it.
    public PNDrop Add(PNItemStack stack, float x, float y, float z, double now, string owner = null, double ownerSeconds = 0, bool isPrivate = false, double lifetime = PNDropLimits.LifetimeSeconds, double pickupDelay = PNDropLimits.PickupDelaySeconds)
    {
        if (stack == null) throw new ArgumentNullException(nameof(stack));
        if (!Finite(x) || !Finite(y) || !Finite(z) || Math.Abs(x) > PNDropLimits.MaxCoordinate || Math.Abs(y) > PNDropLimits.MaxCoordinate || Math.Abs(z) > PNDropLimits.MaxCoordinate) throw new ArgumentException("A drop lies at a finite place.");
        if (isPrivate && string.IsNullOrEmpty(owner)) throw new ArgumentException("A private drop names its person.");
        if (ownerSeconds < 0 || ownerSeconds > PNLootLimits.MaxOwnerSeconds || lifetime <= 0 || pickupDelay < 0) throw new ArgumentException("Drop times out of range.");
        var entry = PNItemCatalog.Of(hub).Get(stack.Item);
        double ownerUntil = owner == null ? 0 : now + ownerSeconds;
        foreach (var other in drops.Values)
        {
            if (other.Private != isPrivate || other.Owner != owner || !other.Stack.CanStackWith(stack) || other.Stack.Count + stack.Count > entry.MaxStack) continue;
            if (other.DistanceSquared(x, z) > PNDropLimits.MergeRadius * PNDropLimits.MergeRadius || Math.Abs(other.Y - y) > PNDropLimits.MergeRadius) continue;
            other.Stack = other.Stack.WithCount(other.Stack.Count + stack.Count);
            other.Expires = Math.Max(other.Expires, now + lifetime); other.PickupAt = Math.Max(other.PickupAt, now + pickupDelay);
            other.Version++; Revision++;
            return other;
        }
        while (drops.Count >= PNDropLimits.MaxPerWorld) Remove(drops.Values.OrderBy(d => d.Expires).ThenBy(d => d.Id).First().Id);
        var drop = new PNDrop(nextId++, stack, x, y, z, now + lifetime, now + pickupDelay, owner, ownerUntil, isPrivate);
        drops.Add(drop.Id, drop); Revision++;
        return drop;
    }

    public bool Remove(int id)
    {
        if (!drops.TryGetValue(id, out var drop)) return false;
        drops.Remove(id); Revision++; Removed?.Invoke(drop);
        return true;
    }

    // Takes away drops whose time is up. Returns how many went.
    public int Expire(double now)
    {
        var gone = drops.Values.Where(d => d.Expires <= now).Select(d => d.Id).ToList();
        foreach (var id in gone) Remove(id);
        return gone.Count;
    }

    // A person picks a drop up into a container through the gate. Returns how many came off the ground (0 = nothing: not allowed, or no room).
    public int PickUp(PNContainerStore store, PNContainerKey into, int id, string playerId, double now)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));
        if (!drops.TryGetValue(id, out var drop) || !drop.MayTake(playerId, now)) return 0;
        var result = store.Apply(new PNItemTransaction(new PNItemAdd(into, drop.Stack, -1, partial: true)));
        if (!result.Ok) return 0;
        int left = result.Leftovers.Where(s => s.CanStackWith(drop.Stack)).Sum(s => s.Count);
        int taken = drop.Stack.Count - left;
        if (taken <= 0) return 0;
        if (left == 0) Remove(id);
        else { drop.Stack = drop.Stack.WithCount(left); drop.Version++; Revision++; }
        return taken;
    }

    // ---- saved form: { "schema": 1, "drops": [ { "stack", "x", "y", "z", "life", "owner", "ownerLeft", "private" } ] }. Times are kept as what is left, so a world saved and loaded later keeps them.
    // A drop whose item this game does not know (a removed mod) is kept as it was and written back.
    public const int SaveSchema = 1;
    public JObject ToJson(double now)
    {
        var list = new JArray();
        foreach (var d in drops.Values.OrderBy(x => x.Id))
        {
            var o = new JObject { ["stack"] = d.Stack.ToJson(), ["x"] = d.X, ["y"] = d.Y, ["z"] = d.Z, ["life"] = Math.Max(1, d.Expires - now) };
            if (d.Owner != null) { o["owner"] = d.Owner; if (d.OwnerUntil > now) o["ownerLeft"] = d.OwnerUntil - now; if (d.Private) o["private"] = true; }
            list.Add(o);
        }
        foreach (var raw in dormant) list.Add(raw.DeepClone());
        return new JObject { ["schema"] = SaveSchema, ["drops"] = list };
    }

    // Replaces the list with a saved one. All or nothing: a malformed save changes nothing (FormatException).
    public void Load(JObject json, double now)
    {
        if (json == null) throw new ArgumentNullException(nameof(json));
        if (Encoding.UTF8.GetByteCount(json.ToString(Formatting.None)) > PNDropLimits.MaxSavedBytes) throw new FormatException("Saved drops are at most " + PNDropLimits.MaxSavedBytes + " bytes.");
        if (json.Properties().Any(p => p.Name != "schema" && p.Name != "drops")) throw new FormatException("Unknown saved drops field.");
        if (json["schema"]?.Type != JTokenType.Integer) throw new FormatException("Saved drops need a schema.");
        if ((long)json["schema"] > SaveSchema) throw new FormatException("Saved drops are of a newer schema.");
        if (!(json["drops"] is JArray array) || array.Count > PNDropLimits.MaxPerWorld) throw new FormatException("Saved drops are a list of at most " + PNDropLimits.MaxPerWorld + ".");
        var made = new List<PNDrop>(); var kept = new List<JObject>(); int id = 1;
        var catalog = PNItemCatalog.Of(hub);
        foreach (var token in array)
        {
            if (!(token is JObject o) || o.Properties().Any(p => Array.IndexOf(SavedFields, p.Name) < 0)) throw new FormatException("A saved drop has unknown fields.");
            var stack = PNItemStack.Parse(o["stack"] ?? throw new FormatException("A saved drop has a stack."));
            float x = Coordinate(o, "x"), y = Coordinate(o, "y"), z = Coordinate(o, "z");
            double life = Seconds(o, "life", PNDropLimits.LifetimeSeconds), ownerLeft = o["ownerLeft"] == null ? 0 : Seconds(o, "ownerLeft", PNLootLimits.MaxOwnerSeconds);
            string owner = o["owner"] == null ? null : o["owner"].Type == JTokenType.String && PNPlayerIdText.Valid((string)o["owner"]) ? (string)o["owner"] : throw new FormatException("A saved drop owner is a person id.");
            bool isPrivate = o["private"] != null && (o["private"].Type == JTokenType.Boolean ? (bool)o["private"] : throw new FormatException("A saved drop's private is true or false."));
            if (isPrivate && owner == null) throw new FormatException("A private saved drop names its person.");
            if (!catalog.TryGet(stack.Item, out var entry)) { kept.Add((JObject)o.DeepClone()); continue; }
            var status = PNItems.Check(hub, stack);
            if (status != PNItemStatus.Ok) throw new FormatException("A saved drop holds a bad stack: " + status + ".");
            made.Add(new PNDrop(id++, stack, x, y, z, now + life, now, owner, owner == null ? 0 : now + ownerLeft, isPrivate));
        }
        drops.Clear(); dormant.Clear(); dormant.AddRange(kept);
        foreach (var d in made) drops.Add(d.Id, d);
        nextId = id; Revision++;
    }
    private static readonly string[] SavedFields = { "stack", "x", "y", "z", "life", "owner", "ownerLeft", "private" };
    private static float Coordinate(JObject o, string field)
    {
        var t = o[field]; if (t == null || (t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) throw new FormatException("A saved drop has " + field + ".");
        double v = (double)t; if (!Finite((float)v) || Math.Abs(v) > PNDropLimits.MaxCoordinate) throw new FormatException("A saved drop's " + field + " is out of range.");
        return (float)v;
    }
    private static double Seconds(JObject o, string field, double most)
    {
        var t = o[field]; if (t == null || (t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) throw new FormatException("A saved drop has " + field + ".");
        double v = (double)t; if (double.IsNaN(v) || v <= 0 || v > most) throw new FormatException("A saved drop's " + field + " is 0 to " + most + ".");
        return v;
    }
    private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}

// A person id as saved (32 lowercase hex, PNPlayerId's form; Core keeps its own check so the item code stays free of the profile).
internal static class PNPlayerIdText
{
    public static bool Valid(string text) => text != null && text.Length == 32 && text.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
}

// ---- the channel ----
public sealed class PNDropEntry
{
    public int Id;
    public bool Gone;
    public string Stack;
    public float X, Y, Z;
    public int Bytes => 16 + (Stack == null ? 0 : Encoding.UTF8.GetByteCount(Stack));
}
public sealed class PNDropPacket
{
    public Guid World;
    // The first packet a client gets for a world (or after starting over): its copy is emptied first.
    public bool Reset;
    public readonly List<PNDropEntry> Entries = new List<PNDropEntry>();
    public int Bytes => 24 + Entries.Sum(e => e.Bytes);
}

// The host's side for one client in one world: what lies near the client's player and is visible to them, sent as differences.
public sealed class PNDropSender
{
    private readonly PNDropList list;
    private readonly Guid world;
    private readonly Dictionary<int, int> known = new Dictionary<int, int>();
    private readonly Queue<PNDropPacket> pending = new Queue<PNDropPacket>();
    private long seenRevision = -1;
    private float scanX = float.NaN, scanZ = float.NaN, centerX, centerZ;
    private bool reset = true;
    public string PlayerId { get; set; }
    public int Known => known.Count;
    public PNDropSender(PNDropList list, Guid world) { this.list = list ?? throw new ArgumentNullException(nameof(list)); this.world = world; }

    // Where the client's player is now (the centre of interest).
    public void Center(float x, float z) { centerX = x; centerZ = z; }

    public PNDropPacket Peek()
    {
        if (pending.Count == 0) Scan();
        return pending.Count > 0 ? pending.Peek() : null;
    }
    public void Commit()
    {
        var p = pending.Dequeue();
        foreach (var e in p.Entries) if (e.Gone) known.Remove(e.Id); else known[e.Id] = list.Get(e.Id)?.Version ?? 0;
    }
    // The connection started over: everything is sent again after an emptying packet.
    public void Discard() { known.Clear(); pending.Clear(); seenRevision = -1; reset = true; }

    private void Scan()
    {
        bool moved = float.IsNaN(scanX) || (centerX - scanX) * (centerX - scanX) + (centerZ - scanZ) * (centerZ - scanZ) > 4f;
        if (!reset && !moved && seenRevision == list.Revision) return;
        seenRevision = list.Revision; scanX = centerX; scanZ = centerZ;
        var entries = new List<PNDropEntry>();
        float near = PNDropLimits.InterestRadius * PNDropLimits.InterestRadius, far = PNDropLimits.LeaveRadius * PNDropLimits.LeaveRadius;
        foreach (var id in known.Keys.ToList())
        {
            var d = list.Get(id);
            if (d == null || !d.VisibleTo(PlayerId) || d.DistanceSquared(centerX, centerZ) > far) entries.Add(new PNDropEntry { Id = id, Gone = true });
        }
        foreach (var d in list.All.Where(d => d.VisibleTo(PlayerId) && d.DistanceSquared(centerX, centerZ) <= near).OrderBy(d => d.DistanceSquared(centerX, centerZ)))
            if (!known.TryGetValue(d.Id, out var v) || v != d.Version)
                entries.Add(new PNDropEntry { Id = d.Id, Stack = d.Stack.ToJson().ToString(Formatting.None), X = d.X, Y = d.Y, Z = d.Z });
        if (entries.Count == 0 && !reset) return;
        var packet = new PNDropPacket { World = world, Reset = reset }; reset = false;
        foreach (var e in entries)
        {
            if (packet.Entries.Count >= PNDropLimits.MaxEntriesPerPacket || packet.Bytes + e.Bytes > PNDropLimits.MaxPacketBytes) { pending.Enqueue(packet); packet = new PNDropPacket { World = world }; }
            packet.Entries.Add(e);
        }
        pending.Enqueue(packet);
    }
}

// What a client holds of one world's drops (read-only; a client never changes it itself).
public sealed class PNDropReplica
{
    public sealed class Copy { public int Id; public PNItemStack Stack; public float X, Y, Z; }
    private readonly Dictionary<int, Copy> drops = new Dictionary<int, Copy>();
    public IEnumerable<Copy> All => drops.Values;
    public int Count => drops.Count;
    public Copy Get(int id) => drops.TryGetValue(id, out var c) ? c : null;
    public event Action<Copy> Added;
    public event Action<Copy> Changed;
    public event Action<Copy> Removed;
    public long PacketsReceived { get; private set; }

    // A malformed packet is a FormatException; nothing of it is applied.
    public void Offer(PNDropPacket packet)
    {
        if (packet == null) throw new FormatException("No drop packet.");
        if (packet.Entries.Count > PNDropLimits.MaxEntriesPerPacket) throw new FormatException("A drop packet has at most " + PNDropLimits.MaxEntriesPerPacket + " entries.");
        var parsed = new List<(PNDropEntry Entry, PNItemStack Stack)>();
        foreach (var e in packet.Entries)
        {
            if (e == null || e.Id < 1) throw new FormatException("A drop entry has a positive id.");
            if (e.Gone) { parsed.Add((e, null)); continue; }
            if (!Ok(e.X) || !Ok(e.Y) || !Ok(e.Z)) throw new FormatException("A drop lies at a finite place.");
            parsed.Add((e, PNContainerReplica.ParseStack(e.Stack ?? throw new FormatException("A drop entry has a stack."))));
        }
        PacketsReceived++;
        if (packet.Reset) Clear();
        foreach (var (e, stack) in parsed)
        {
            if (e.Gone) { if (drops.TryGetValue(e.Id, out var old)) { drops.Remove(e.Id); Removed?.Invoke(old); } continue; }
            if (drops.TryGetValue(e.Id, out var copy)) { copy.Stack = stack; copy.X = e.X; copy.Y = e.Y; copy.Z = e.Z; Changed?.Invoke(copy); }
            else { if (drops.Count >= PNDropLimits.MaxPerWorld) throw new FormatException("Too many drops."); copy = new Copy { Id = e.Id, Stack = stack, X = e.X, Y = e.Y, Z = e.Z }; drops.Add(e.Id, copy); Added?.Invoke(copy); }
        }
    }
    public void Clear() { foreach (var c in drops.Values.ToList()) { drops.Remove(c.Id); Removed?.Invoke(c); } }
    private static bool Ok(float v) => !float.IsNaN(v) && !float.IsInfinity(v) && Math.Abs(v) <= PNDropLimits.MaxCoordinate;
}

// The game side the drop channel talks to (Coop does not reference Game).
public interface IPNDropEndpoint
{
    // Host: the drop list of a world, or null when the world keeps none.
    PNDropList HostList(Guid world);
    // Host: the worlds that keep drops now.
    IEnumerable<Guid> HostWorlds { get; }
    // Host: where the player of `owner` stands in `world` (false when they have none there).
    bool PlayerAt(long owner, Guid world, out float x, out float z);
    // Client: the copy of a world's drops (made on first use).
    PNDropReplica Replica(Guid world);
    // Client: forget every copy (the connection ended).
    void ClearReplicas();
}
