using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: The data side of the container channel (Docs/ItemFoundationPlan.md IT2, section 3.5). Pure C#: the Mirror message and the pump are in Assets/Coop.
//     STATE (host -> client): for each container a client may see, the host sends a full image the first time, then the slots changed since the version the client has. A change too
//     large for one packet is split; the client applies it only when the part marked Final arrives, so it never shows half a change. A container the client may no longer see is closed.
//     COMMANDS (client -> host): a client sends only Move and QuickMove, with the versions it saw, through the existing sync command path (512 bytes). The host checks who may change
//     each container (the game's rule over the type's visibility) and runs the transaction through the gate; a stale or refused one changes nothing and the client keeps what it was sent.
//     A client never changes its copy itself (no prediction): what it shows is what the host decided.
// VI: Phần dữ liệu của kênh nơi chứa. Host gửi ảnh đầy đủ lần đầu rồi chỉ ô đã đổi; gói lớn được chia, client chỉ áp khi tới phần cuối. Client gửi Move/QuickMove kèm phiên bản đã thấy;
//     host kiểm quyền và chạy qua cổng. Client không tự đổi bản sao.
public static class PNContainerChannelLimits
{
    // A stack is at most 4096 bytes, so a packet always fits at least one slot.
    public const int MaxPacketBytes = 8192, MaxEntriesPerPacket = 64, PacketsPerFrame = 4, MaxWatched = 64, MaxCommandOps = 8;
}

public struct PNContainerSlotEntry
{
    public int Slot;
    // The stack's canonical JSON; empty = the slot is empty.
    public string Stack;
}

public sealed class PNContainerPacket
{
    public string Type;
    public string Owner;
    // 0 = a full image; otherwise the version the client must already have.
    public ulong Base;
    public ulong Version;
    public int Slots;
    public bool Final;
    // The client forgets the container (gone, or it may no longer see it).
    public bool Closed;
    public List<PNContainerSlotEntry> Entries = new List<PNContainerSlotEntry>();
    public int Bytes => 32 + (Type?.Length ?? 0) + (Owner?.Length ?? 0) + Entries.Sum(x => 6 + Encoding.UTF8.GetByteCount(x.Stack ?? ""));

    public PNContainerKey Key()
    {
        if (Type == null || !EveId.TryParse(Type, out var type) || !PNContainerKey.ValidOwner(Owner)) throw new FormatException("A container packet names a container.");
        return new PNContainerKey(type, Owner);
    }
}

// What the room (Assets/Coop) reaches of the game's containers (Game: PNContainerService). Core types only, so the room never sees the game layer.
public interface IPNContainerEndpoint
{
    // The host's containers (null on a client) and a client's copies (null on the host).
    PNContainerStore HostStore { get; }
    PNContainerReplica Replica { get; }
    // Rises whenever a host container or who may see it changes.
    long Revision { get; }
    // Host: the containers the person behind `owner` may see now.
    void VisibleTo(long owner, string playerId, List<PNContainerKey> into);
    // Host: the room's way to the other machines, for handoffs to a person's storage.
    IPNContainerLink Link { get; set; }
    // Host: that person's machine answered a handoff (only the person it was for may answer), or their connection went away.
    void HandoffAnswered(string id, bool accepted, string playerId);
    void PersonLeft(string playerId);
    // Client: items for this person's storage; true once they are written to the file (or were already taken).
    bool ReceiveHandoff(string id, PNItemStack stack);
}

public interface IPNContainerLink
{
    // Hands the items to the machine of `playerId`. False when that person is not reachable now (the handoff waits and is tried again). The answer comes back through HandoffAnswered.
    bool Deliver(string playerId, PNItemHandoff handoff);
}

// Who may see and change a container of this type. `owner`: the asking person owns it; `opened`: they have it open (a chest they stand at). The game decides both.
public static class PNContainerAccess
{
    public static bool MaySee(PNContainerTypeDefinition type, bool owner, bool opened)
    {
        switch (type.Visibility)
        {
            case PNContainerVisibility.Everyone: return true;
            case PNContainerVisibility.Openers: return owner || opened;
            default: return owner;
        }
    }
}

// What a host keeps for ONE client: which containers it may see (watched) and which version of each it was told.
public sealed class PNContainerSender
{
    private readonly PNContainerStore store;
    private readonly HashSet<PNContainerKey> watched = new HashSet<PNContainerKey>();
    private readonly Dictionary<PNContainerKey, ulong> known = new Dictionary<PNContainerKey, ulong>();
    private readonly Queue<PNContainerPacket> pending = new Queue<PNContainerPacket>();
    private readonly HashSet<PNContainerKey> closing = new HashSet<PNContainerKey>();

    public PNContainerSender(PNContainerStore store) { this.store = store ?? throw new ArgumentNullException(nameof(store)); }
    public int PacketsSent { get; private set; }
    public long BytesSent { get; private set; }
    public int LargestPacket { get; private set; }
    public IEnumerable<PNContainerKey> Watched => watched;
    public bool Knows(PNContainerKey key) => known.ContainsKey(key);

    public void Watch(PNContainerKey key)
    {
        if (watched.Contains(key)) return;
        if (watched.Count >= PNContainerChannelLimits.MaxWatched) throw new InvalidOperationException("A client sees at most " + PNContainerChannelLimits.MaxWatched + " containers.");
        watched.Add(key); closing.Remove(key);
    }
    public void Unwatch(PNContainerKey key) { if (watched.Remove(key) && known.ContainsKey(key)) closing.Add(key); }

    // The next packet, or null. Nothing counts as told until Commit; a packet not committed is offered again.
    public PNContainerPacket Peek()
    {
        if (pending.Count == 0) Scan();
        return pending.Count > 0 ? pending.Peek() : null;
    }
    public void Commit()
    {
        var packet = pending.Dequeue();
        var key = packet.Key();
        if (packet.Closed) known.Remove(key);
        else if (packet.Final) known[key] = packet.Version;
        PacketsSent++; BytesSent += packet.Bytes; LargestPacket = Math.Max(LargestPacket, packet.Bytes);
    }
    // The connection went away or the client asks to start over: everything is sent again as full images.
    public void Discard() { pending.Clear(); known.Clear(); closing.Clear(); }

    private void Scan()
    {
        foreach (var key in closing) pending.Enqueue(new PNContainerPacket { Type = key.Type.ToString(), Owner = key.Owner, Closed = true, Final = true, Slots = 1 });
        closing.Clear();
        foreach (var key in watched.OrderBy(x => x.ToString(), StringComparer.Ordinal))
        {
            if (!store.TryGet(key, out var container))
            {
                if (known.ContainsKey(key)) pending.Enqueue(new PNContainerPacket { Type = key.Type.ToString(), Owner = key.Owner, Closed = true, Final = true, Slots = 1 });
                continue;
            }
            known.TryGetValue(key, out ulong have);
            if (have == container.Version && known.ContainsKey(key)) continue;
            // A container made again after it was closed starts over at a lower version: the client gets a full image.
            bool full = !known.ContainsKey(key) || have > container.Version;
            var entries = new List<PNContainerSlotEntry>();
            for (int i = 0; i < container.Count; i++)
            {
                if (full ? container[i] == null : container.SlotVersion(i) <= have) continue;
                entries.Add(new PNContainerSlotEntry { Slot = i, Stack = container[i]?.ToJson().ToString(Formatting.None) ?? "" });
            }
            Split(key, full ? 0 : have, container.Version, container.Count, entries);
        }
    }

    private void Split(PNContainerKey key, ulong from, ulong version, int slots, List<PNContainerSlotEntry> entries)
    {
        var packet = New(key, from, version, slots);
        foreach (var entry in entries)
        {
            int size = 6 + Encoding.UTF8.GetByteCount(entry.Stack);
            if (packet.Entries.Count > 0 && (packet.Entries.Count >= PNContainerChannelLimits.MaxEntriesPerPacket || packet.Bytes + size > PNContainerChannelLimits.MaxPacketBytes))
            {
                pending.Enqueue(packet); packet = New(key, from, version, slots);
            }
            packet.Entries.Add(entry);
        }
        packet.Final = true;
        pending.Enqueue(packet);
    }
    private static PNContainerPacket New(PNContainerKey key, ulong from, ulong version, int slots) => new PNContainerPacket { Type = key.Type.ToString(), Owner = key.Owner, Base = from, Version = version, Slots = slots };
}

// What a client holds: read-only copies of the containers it was sent, changed only by what arrives.
public sealed class PNContainerReplica
{
    private readonly EveRegistryHub hub;
    private readonly Dictionary<PNContainerKey, PNContainer> containers = new Dictionary<PNContainerKey, PNContainer>();
    private readonly Dictionary<PNContainerKey, (PNContainerPacket Head, Dictionary<int, string> Entries)> parts = new Dictionary<PNContainerKey, (PNContainerPacket, Dictionary<int, string>)>();
    public event Action<PNContainer> Changed;
    public event Action<PNContainerKey> Closed;
    public PNContainerReplica(EveRegistryHub hub) { this.hub = hub ?? throw new ArgumentNullException(nameof(hub)); }
    public IEnumerable<PNContainer> All => containers.Values;
    public bool TryGet(PNContainerKey key, out PNContainer container) => containers.TryGetValue(key, out container);
    public long PacketsReceived { get; private set; }

    // A malformed packet, or a change built on a version this client does not have, is a protocol failure (FormatException); nothing is applied.
    public void Offer(PNContainerPacket packet)
    {
        if (packet == null) throw new FormatException("No container packet.");
        var key = packet.Key();
        PacketsReceived++;
        if (packet.Closed)
        {
            if (packet.Entries.Count > 0 || !packet.Final) throw new FormatException("A closing packet holds nothing.");
            parts.Remove(key);
            if (containers.Remove(key)) Closed?.Invoke(key);
            return;
        }
        if (!hub.ContainerTypes().TryGet(key.Type, out var type)) throw new FormatException("Unknown container type " + key.Type + ".");
        if (packet.Slots < 1 || packet.Slots > type.MaxSlots) throw new FormatException("Container " + key + " has 1 to " + type.MaxSlots + " slots.");
        // A change moves the version forward; the only exception is the full image of a container nothing has touched yet (version 0, empty).
        bool untouched = packet.Base == 0 && packet.Version == 0;
        if (!untouched && packet.Base >= packet.Version) throw new FormatException("A container change moves its version forward.");
        if (untouched && packet.Entries.Count > 0) throw new FormatException("A container at version 0 is empty.");
        if (packet.Entries.Count > PNContainerChannelLimits.MaxEntriesPerPacket || packet.Bytes > PNContainerChannelLimits.MaxPacketBytes) throw new FormatException("A container packet is too large.");
        if (!parts.TryGetValue(key, out var buffer))
            parts[key] = buffer = (packet, new Dictionary<int, string>());
        else if (buffer.Head.Base != packet.Base || buffer.Head.Version != packet.Version || buffer.Head.Slots != packet.Slots) throw new FormatException("A container change mixes two versions.");
        foreach (var entry in packet.Entries)
        {
            if (entry.Slot < 0 || entry.Slot >= packet.Slots || buffer.Entries.ContainsKey(entry.Slot)) throw new FormatException("Slot " + entry.Slot + " of " + key + " is outside or sent twice.");
            buffer.Entries.Add(entry.Slot, entry.Stack ?? "");
        }
        if (!packet.Final) return;
        parts.Remove(key);

        PNItemStack[] slots;
        if (packet.Base == 0) slots = new PNItemStack[packet.Slots];
        else
        {
            if (!containers.TryGetValue(key, out var have) || have.Version != packet.Base) throw new FormatException("A change of " + key + " builds on version " + packet.Base + ", which this client does not have.");
            slots = new PNItemStack[packet.Slots];
            var old = have.CopySlots();
            System.Array.Copy(old, slots, Math.Min(old.Length, slots.Length));
        }
        foreach (var entry in buffer.Entries) slots[entry.Key] = entry.Value.Length == 0 ? null : ParseStack(entry.Value);
        if (!containers.TryGetValue(key, out var container)) containers.Add(key, container = new PNContainer(key, type, slots.Length));
        container.Load(slots, packet.Version);
        Changed?.Invoke(container);
    }
    public void Clear() { containers.Clear(); parts.Clear(); }

    public static PNItemStack ParseStack(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > PNItemLimits.MaxStackBytes) throw new FormatException("A stack is at most " + PNItemLimits.MaxStackBytes + " bytes.");
        using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
        {
            try { return PNItemStack.Parse(JToken.Load(reader)); }
            catch (JsonException error) { throw new FormatException(error.Message, error); }
        }
    }
}

// The command a client sends: Move and QuickMove only, with the version it saw of every container named. Compact JSON within PNSyncLimits.CommandBytes:
// { "k": [ [type, owner, version], ... ], "o": [ [0, from, fromSlot, to, toSlot, count] | [1, from, fromSlot, to] ] } where from/to index "k".
public static class PNContainerCommand
{
    public static string Encode(IReadOnlyList<PNItemOp> ops, Func<PNContainerKey, ulong> seen)
    {
        if (ops == null || ops.Count < 1 || ops.Count > PNContainerChannelLimits.MaxCommandOps) throw new ArgumentException("A container command has 1 to " + PNContainerChannelLimits.MaxCommandOps + " operations.");
        var keys = new List<PNContainerKey>();
        int Index(PNContainerKey key) { int i = keys.IndexOf(key); if (i < 0) { keys.Add(key); i = keys.Count - 1; } return i; }
        var o = new JArray();
        foreach (var op in ops)
        {
            if (op is PNItemMove m) o.Add(new JArray(0, Index(m.From), m.FromSlot, Index(m.To), m.ToSlot, m.Count));
            else if (op is PNItemQuickMove q) o.Add(new JArray(1, Index(q.From), q.FromSlot, Index(q.To)));
            else throw new ArgumentException("A client sends only moves.");
        }
        var json = new JObject { ["k"] = new JArray(keys.Select(k => new JArray(k.Type.ToString(), k.Owner, seen(k)))), ["o"] = o };
        var text = json.ToString(Formatting.None);
        if (Encoding.UTF8.GetByteCount(text) > PNSyncLimits.CommandBytes) throw new ArgumentException("The container command is over " + PNSyncLimits.CommandBytes + " bytes.");
        return text;
    }

    // The same, as the payload of the sync command.
    public static PNItemTransaction Decode(JToken payload, out IReadOnlyList<PNContainerKey> keys)
    {
        if (!(payload is JObject)) throw new FormatException("A container command is an object.");
        return Decode(payload.ToString(Formatting.None), out keys);
    }
    public static JObject Payload(IReadOnlyList<PNItemOp> ops, Func<PNContainerKey, ulong> seen) => JObject.Parse(Encode(ops, seen));

    // Reads a client's command. Anything but well-formed moves is a FormatException. The host still checks access to every key (Keys) before applying.
    public static PNItemTransaction Decode(string text, out IReadOnlyList<PNContainerKey> keys)
    {
        if (text == null || Encoding.UTF8.GetByteCount(text) > PNSyncLimits.CommandBytes) throw new FormatException("A container command is at most " + PNSyncLimits.CommandBytes + " bytes.");
        JObject json;
        using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 8 })
        {
            try { json = JObject.Load(reader); } catch (JsonException error) { throw new FormatException(error.Message, error); }
        }
        if (json.Count != 2 || !(json["k"] is JArray k) || !(json["o"] is JArray o) || k.Count < 1 || k.Count > 2 * PNContainerChannelLimits.MaxCommandOps || o.Count < 1 || o.Count > PNContainerChannelLimits.MaxCommandOps)
            throw new FormatException("A container command is { k, o }.");
        var list = new List<PNContainerKey>(); var expect = new Dictionary<PNContainerKey, ulong>();
        foreach (var entry in k)
        {
            if (!(entry is JArray e) || e.Count != 3 || e[0].Type != JTokenType.String || e[1].Type != JTokenType.String) throw new FormatException("A command key is [type, owner, version].");
            var key = PNContainerKey.Parse(new JObject { ["type"] = e[0], ["owner"] = e[1] });
            long version = PNItemState.Whole(e[2], "A seen version");
            if (version < 0 || expect.ContainsKey(key)) throw new FormatException("A command names each container once.");
            list.Add(key); expect.Add(key, (ulong)version);
        }
        int Int(JToken t) { long v = PNItemState.Whole(t, "A command number"); if (v < 0 || v > PNContainerLimits.MaxSlots * PNItemLimits.MaxStack) throw new FormatException("A command number is out of range."); return (int)v; }
        PNContainerKey Key(JToken t) { int i = Int(t); if (i >= list.Count) throw new FormatException("A command names an unlisted container."); return list[i]; }
        var ops = new List<PNItemOp>();
        foreach (var entry in o)
        {
            if (!(entry is JArray e) || e.Count < 4) throw new FormatException("A command operation is a list.");
            int kind = Int(e[0]);
            if (kind == 0 && e.Count == 6) ops.Add(new PNItemMove(Key(e[1]), Int(e[2]), Key(e[3]), Int(e[4]), Int(e[5])));
            else if (kind == 1 && e.Count == 4) ops.Add(new PNItemQuickMove(Key(e[1]), Int(e[2]), Key(e[3])));
            else throw new FormatException("A client sends only moves.");
        }
        keys = list;
        return new PNItemTransaction(ops, expect);
    }
}
