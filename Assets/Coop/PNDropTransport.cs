using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;
using Mirror;

namespace ProjectN.Coop
{
    // EN: The wire of the drop channel (Docs/ItemFoundationPlan.md IT3). Data side: Core PNDropSender / PNDropReplica; the game's drops are reached through IPNDropEndpoint.
    //     Host -> client PNDropPacketMessage (Reliable): one sender per connection and world the client's player stands in; what lies within PNDropLimits.InterestRadius of that player and is visible to
    //     them, as differences (added or changed drops whole, gone drops by id); the first packet of a world (and after starting over) empties the client's copy. A client never changes its copy: it
    //     sends `project_n:drop_pickup` / `project_n:drop_throw` through the sync layer, and the host checks distance and ownership.
    // VI: Đường dây đồ rơi: máy chủ gửi phần đồ gần người chơi của từng máy khách, theo khác biệt; máy khách chỉ gửi lệnh nhặt / vứt.
    public struct PNDropPacketMessage : NetworkMessage
    {
        public PNDropPacket Packet;
    }

    public static class PNDropWire
    {
        private const byte Schema = 1;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        public static void WriteDropPacket(this NetworkWriter w, PNDropPacketMessage m)
        {
            var p = m.Packet ?? throw new FormatException("No drop packet.");
            if (p.Entries.Count > PNDropLimits.MaxEntriesPerPacket) throw new FormatException("Drop packet entries.");
            w.WriteByte(Schema); w.WriteGuid(p.World); w.WriteBool(p.Reset); w.WriteUShort((ushort)p.Entries.Count);
            foreach (var e in p.Entries)
            {
                w.WriteInt(e.Id); w.WriteBool(e.Gone);
                if (e.Gone) continue;
                w.WriteFloat(e.X); w.WriteFloat(e.Y); w.WriteFloat(e.Z);
                var bytes = Utf8.GetBytes(e.Stack ?? ""); if (bytes.Length > PNItemLimits.MaxStackBytes) throw new FormatException("Drop stack bound.");
                w.WriteUShort((ushort)bytes.Length); w.WriteBytes(bytes, 0, bytes.Length);
            }
        }
        public static PNDropPacketMessage ReadDropPacket(this NetworkReader r)
        {
            if (r.Remaining > PNDropLimits.MaxPacketBytes + PNItemLimits.MaxStackBytes + 512) throw new FormatException("Drop packet bound.");
            if (r.ReadByte() != Schema) throw new FormatException("Drop packet schema.");
            var p = new PNDropPacket { World = r.ReadGuid(), Reset = r.ReadBool() };
            int count = r.ReadUShort(); if (count > PNDropLimits.MaxEntriesPerPacket) throw new FormatException("Drop packet entries.");
            for (int i = 0; i < count; i++)
            {
                var e = new PNDropEntry { Id = r.ReadInt(), Gone = r.ReadBool() };
                if (!e.Gone)
                {
                    e.X = r.ReadFloat(); e.Y = r.ReadFloat(); e.Z = r.ReadFloat();
                    int size = r.ReadUShort(); if (size > PNItemLimits.MaxStackBytes) throw new FormatException("Drop stack bound.");
                    var b = r.ReadBytesSegment(size); e.Stack = Utf8.GetString(b.Array, b.Offset, b.Count);
                }
                p.Entries.Add(e);
            }
            if (r.Remaining != 0) throw new FormatException("Drop packet length.");
            return new PNDropPacketMessage { Packet = p };
        }
    }

    public sealed partial class PNNetworkManager
    {
        // Set by the composition once the play session exists (PNGameSession.Drops).
        public Func<IPNDropEndpoint> DropsProvider;
        private IPNDropEndpoint drops;
        private readonly Dictionary<(int Connection, Guid World), PNDropSender> dropSenders = new Dictionary<(int, Guid), PNDropSender>();
        private readonly List<(int, Guid)> dropScratch = new List<(int, Guid)>();
        // Evidence for the drop channel.
        public long DropBytesSent { get; private set; }
        public int DropPacketsSent { get; private set; }
        public int DropLargestPacket { get; private set; }
        public IPNDropEndpoint DropEndpoint => drops;

        private void InitializeDrops() { drops = DropsProvider?.Invoke(); }
        private void DisposeDrops() { drops?.ClearReplicas(); drops = null; dropSenders.Clear(); }

        // ---- host ----
        private void PumpDrops()
        {
            if (drops == null || !NetworkServer.active || stopping) return;
            var worlds = drops.HostWorlds.ToList();
            foreach (var connection in NetworkServer.connections.Values.ToArray())
            {
                if (connection is LocalConnectionToClient || !connection.isAuthenticated || !(connection.authenticationData is PNPeer peer) || string.IsNullOrEmpty(peer.PlayerId) || peer.PlayRevision != PlayRevision) continue;
                foreach (var world in worlds)
                {
                    var key = (connection.connectionId, world);
                    if (!drops.PlayerAt(peer.Owner, world, out float x, out float z))
                    {
                        // The player is not (or no longer) in that world: start over if they come back.
                        dropSenders.Remove(key); continue;
                    }
                    var list = drops.HostList(world); if (list == null) continue;
                    if (!dropSenders.TryGetValue(key, out var sender)) dropSenders[key] = sender = new PNDropSender(list, world) { PlayerId = peer.PlayerId };
                    sender.Center(x, z);
                    for (int packets = 0; packets < PNDropLimits.PacketsPerFrame; packets++)
                    {
                        var packet = sender.Peek(); if (packet == null) break;
                        var message = new PNDropPacketMessage { Packet = packet }; int size;
                        using (var writer = NetworkWriterPool.Get())
                        {
                            writer.WriteDropPacket(message); size = writer.Position;
                            if (size > NetworkMessages.MaxContentSize(Channels.Reliable)) throw new FormatException("Drop packet exceeds the configured channel.");
                            if (!TakeSendBudget(connection.connectionId, size + 16)) break;
                        }
                        connection.Send(message, Channels.Reliable); sender.Commit();
                        DropPacketsSent++; DropBytesSent += size; DropLargestPacket = Math.Max(DropLargestPacket, size);
                    }
                }
            }
            // Senders of worlds that no longer keep drops.
            dropScratch.Clear();
            foreach (var key in dropSenders.Keys) if (!worlds.Contains(key.World)) dropScratch.Add(key);
            foreach (var key in dropScratch) dropSenders.Remove(key);
        }
        private void ForgetDropPeer(NetworkConnectionToClient connection)
        {
            dropScratch.Clear();
            foreach (var key in dropSenders.Keys) if (key.Connection == connection.connectionId) dropScratch.Add(key);
            foreach (var key in dropScratch) dropSenders.Remove(key);
        }

        // ---- client ----
        private void ReceiveDropPacket(PNDropPacketMessage message)
        {
            if (NetworkServer.active || drops == null) return;
            try { drops.Replica(message.Packet.World).Offer(message.Packet); }
            catch (Exception error) when (error is FormatException || error is ArgumentException) { ProtocolFailure(error, false); }
        }
    }
}
