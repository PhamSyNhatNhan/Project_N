using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;
using Mirror;

namespace ProjectN.Coop
{
    // EN: The wire of the container channel (Docs/ItemFoundationPlan.md IT2b). The data side is Core (PNContainerSender / PNContainerReplica); the game's containers are reached through IPNContainerEndpoint.
    //     Host -> client: PNContainerPacketMessage (a full image, then the slots that changed; split at 8 KB and applied by the client only at the part marked Final; a closing packet when the client may
    //     no longer see a container). Each client sees only what the game allows (its own bag, a chest it opened). Commands go through the sync command path (`project_n:container_move`).
    //     Handoffs to a person's storage: host -> that person's machine PNContainerHandoffMessage; the machine writes its file, then answers PNContainerHandoffReply. A lost answer is tried again when
    //     the person comes back; a second delivery of the same id is answered "accepted" without taking the items twice.
    // VI: Đường dây của kênh nơi chứa. Host gửi ảnh đầy đủ rồi các ô đổi, chỉ cho người được thấy; bàn giao sang kho cá nhân đi bằng hai thông điệp, máy nhận ghi tệp xong mới trả lời.
    public struct PNContainerPacketMessage : NetworkMessage
    {
        public PNContainerPacket Packet;
    }
    public struct PNContainerHandoffMessage : NetworkMessage
    {
        public string Id;
        public string Stack;
    }
    public struct PNContainerHandoffReply : NetworkMessage
    {
        public string Id;
        public bool Accepted;
    }

    public static class PNContainerWire
    {
        private const byte Schema = 1;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static void Text(NetworkWriter w, string value, int maximum)
        {
            var bytes = string.IsNullOrEmpty(value) ? Array.Empty<byte>() : Utf8.GetBytes(value);
            if (bytes.Length > maximum) throw new FormatException("Container string bound.");
            w.WriteUShort((ushort)bytes.Length); if (bytes.Length > 0) w.WriteBytes(bytes, 0, bytes.Length);
        }
        private static string Text(NetworkReader r, int maximum)
        {
            int size = r.ReadUShort(); if (size > maximum) throw new FormatException("Container string bound.");
            if (size == 0) return ""; var b = r.ReadBytesSegment(size); return Utf8.GetString(b.Array, b.Offset, b.Count);
        }

        public static void WriteContainerPacket(this NetworkWriter w, PNContainerPacketMessage m)
        {
            var p = m.Packet ?? throw new FormatException("No container packet.");
            if (p.Entries.Count > PNContainerChannelLimits.MaxEntriesPerPacket) throw new FormatException("Container packet entries.");
            w.WriteByte(Schema); Text(w, p.Type, 128); Text(w, p.Owner, PNContainerLimits.MaxOwnerChars);
            w.WriteULong(p.Base); w.WriteULong(p.Version); w.WriteInt(p.Slots); w.WriteByte((byte)((p.Final ? 1 : 0) | (p.Closed ? 2 : 0)));
            w.WriteUShort((ushort)p.Entries.Count);
            foreach (var e in p.Entries) { w.WriteUShort((ushort)e.Slot); Text(w, e.Stack, PNItemLimits.MaxStackBytes); }
        }
        public static PNContainerPacketMessage ReadContainerPacket(this NetworkReader r)
        {
            if (r.Remaining > PNContainerChannelLimits.MaxPacketBytes + 512) throw new FormatException("Container packet bound.");
            if (r.ReadByte() != Schema) throw new FormatException("Container packet schema.");
            var p = new PNContainerPacket { Type = Text(r, 128), Owner = Text(r, PNContainerLimits.MaxOwnerChars), Base = r.ReadULong(), Version = r.ReadULong(), Slots = r.ReadInt() };
            byte flags = r.ReadByte(); if ((flags & ~3) != 0) throw new FormatException("Container packet flags.");
            p.Final = (flags & 1) != 0; p.Closed = (flags & 2) != 0;
            int count = r.ReadUShort(); if (count > PNContainerChannelLimits.MaxEntriesPerPacket) throw new FormatException("Container packet entries.");
            for (int i = 0; i < count; i++) p.Entries.Add(new PNContainerSlotEntry { Slot = r.ReadUShort(), Stack = Text(r, PNItemLimits.MaxStackBytes) });
            if (r.Remaining != 0) throw new FormatException("Container packet length.");
            return new PNContainerPacketMessage { Packet = p };
        }
        public static void WriteContainerHandoff(this NetworkWriter w, PNContainerHandoffMessage m)
        {
            if (!PNItemHandoff.ValidId(m.Id)) throw new FormatException("Handoff id.");
            w.WriteByte(Schema); Text(w, m.Id, PNContainerLimits.MaxHandoffIdChars); Text(w, m.Stack, PNItemLimits.MaxStackBytes);
        }
        public static PNContainerHandoffMessage ReadContainerHandoff(this NetworkReader r)
        {
            if (r.Remaining > PNItemLimits.MaxStackBytes + 128) throw new FormatException("Handoff bound.");
            if (r.ReadByte() != Schema) throw new FormatException("Handoff schema.");
            var m = new PNContainerHandoffMessage { Id = Text(r, PNContainerLimits.MaxHandoffIdChars), Stack = Text(r, PNItemLimits.MaxStackBytes) };
            if (!PNItemHandoff.ValidId(m.Id) || r.Remaining != 0) throw new FormatException("Handoff message.");
            return m;
        }
        public static void WriteContainerHandoffReply(this NetworkWriter w, PNContainerHandoffReply m)
        {
            if (!PNItemHandoff.ValidId(m.Id)) throw new FormatException("Handoff id.");
            w.WriteByte(Schema); Text(w, m.Id, PNContainerLimits.MaxHandoffIdChars); w.WriteBool(m.Accepted);
        }
        public static PNContainerHandoffReply ReadContainerHandoffReply(this NetworkReader r)
        {
            if (r.Remaining > 128) throw new FormatException("Handoff reply bound.");
            if (r.ReadByte() != Schema) throw new FormatException("Handoff reply schema.");
            var m = new PNContainerHandoffReply { Id = Text(r, PNContainerLimits.MaxHandoffIdChars), Accepted = r.ReadBool() };
            if (!PNItemHandoff.ValidId(m.Id) || r.Remaining != 0) throw new FormatException("Handoff reply.");
            return m;
        }
    }

    public sealed partial class PNNetworkManager
    {
        // Set by the composition once the play session exists (PNGameSession.Containers).
        public Func<IPNContainerEndpoint> ContainersProvider;
        private IPNContainerEndpoint containers;
        private sealed class ContainerPeer { public PNContainerSender Sender; public readonly List<PNContainerKey> Visible = new List<PNContainerKey>(); public long Revision = -1; public bool Busy; }
        private readonly Dictionary<int, ContainerPeer> containerPeers = new Dictionary<int, ContainerPeer>();
        private readonly List<PNContainerKey> containerScratch = new List<PNContainerKey>();
        private ContainerLink containerLink;
        // Evidence for the container channel.
        public long ContainerBytesSent { get; private set; }
        public int ContainerPacketsSent { get; private set; }
        public int ContainerLargestPacket { get; private set; }
        public int ContainerHandoffsSent { get; private set; }
        public IPNContainerEndpoint ContainerEndpoint => containers;

        private void InitializeContainers()
        {
            containers = ContainersProvider?.Invoke();
            if (containers != null && NetworkServer.active) { containerLink = new ContainerLink(this); containers.Link = containerLink; }
        }
        private void DisposeContainers()
        {
            if (containers != null && ReferenceEquals(containers.Link, containerLink)) containers.Link = null;
            containers?.Replica?.Clear();
            containerLink = null; containers = null; containerPeers.Clear();
        }

        private sealed class ContainerLink : IPNContainerLink
        {
            private readonly PNNetworkManager owner;
            public ContainerLink(PNNetworkManager owner) { this.owner = owner; }
            public bool Deliver(string playerId, PNItemHandoff handoff)
            {
                if (!NetworkServer.active || owner.stopping) return false;
                foreach (var connection in NetworkServer.connections.Values)
                {
                    if (connection is LocalConnectionToClient || !connection.isAuthenticated || !(connection.authenticationData is PNPeer peer) || peer.PlayerId != playerId) continue;
                    connection.Send(new PNContainerHandoffMessage { Id = handoff.Id, Stack = handoff.Stack.ToJson().ToString(Newtonsoft.Json.Formatting.None) }, Channels.Reliable);
                    owner.ContainerHandoffsSent++;
                    return true;
                }
                return false;
            }
        }

        // ---- host ----
        private void PumpContainers()
        {
            if (containers?.HostStore == null || !NetworkServer.active || stopping) return;
            foreach (var connection in NetworkServer.connections.Values.ToArray())
            {
                if (connection is LocalConnectionToClient || !connection.isAuthenticated || !(connection.authenticationData is PNPeer peer) || string.IsNullOrEmpty(peer.PlayerId) || peer.PlayRevision != PlayRevision) continue;
                if (!containerPeers.TryGetValue(connection.connectionId, out var state)) containerPeers[connection.connectionId] = state = new ContainerPeer { Sender = new PNContainerSender(containers.HostStore) };
                if (state.Revision != containers.Revision)
                {
                    containers.VisibleTo(peer.Owner, peer.PlayerId, containerScratch);
                    foreach (var key in state.Visible.Where(x => !containerScratch.Contains(x)).ToList()) state.Sender.Unwatch(key);
                    foreach (var key in containerScratch) state.Sender.Watch(key);
                    state.Visible.Clear(); state.Visible.AddRange(containerScratch);
                    state.Revision = containers.Revision; state.Busy = true;
                }
                if (!state.Busy) continue;
                for (int packets = 0; packets < PNContainerChannelLimits.PacketsPerFrame; packets++)
                {
                    var packet = state.Sender.Peek();
                    if (packet == null) { state.Busy = false; break; }
                    var message = new PNContainerPacketMessage { Packet = packet };
                    int size;
                    using (var writer = NetworkWriterPool.Get())
                    {
                        writer.WriteContainerPacket(message); size = writer.Position;
                        if (size > NetworkMessages.MaxContentSize(Channels.Reliable)) throw new FormatException("Container packet exceeds the configured channel.");
                        if (!TakeSendBudget(connection.connectionId, size + 16)) break;
                    }
                    connection.Send(message, Channels.Reliable); state.Sender.Commit();
                    ContainerPacketsSent++; ContainerBytesSent += size; ContainerLargestPacket = Math.Max(ContainerLargestPacket, size);
                }
            }
        }
        private void ReceiveContainerHandoffReply(NetworkConnectionToClient connection, PNContainerHandoffReply reply)
        {
            if (containers == null || !(connection.authenticationData is PNPeer peer) || string.IsNullOrEmpty(peer.PlayerId)) return;
            containers.HandoffAnswered(reply.Id, reply.Accepted, peer.PlayerId);
        }
        private void ForgetContainerPeer(NetworkConnectionToClient connection)
        {
            containerPeers.Remove(connection.connectionId);
            if (containers != null && connection.authenticationData is PNPeer peer && !string.IsNullOrEmpty(peer.PlayerId)) containers.PersonLeft(peer.PlayerId);
        }

        // ---- client ----
        private void ReceiveContainerPacket(PNContainerPacketMessage message)
        {
            if (NetworkServer.active || containers?.Replica == null) return;
            try { containers.Replica.Offer(message.Packet); }
            catch (Exception error) when (error is FormatException || error is ArgumentException) { ProtocolFailure(error, false); }
        }
        private void ReceiveContainerHandoff(PNContainerHandoffMessage message)
        {
            if (NetworkServer.active || containers == null) return;
            bool accepted;
            try { accepted = containers.ReceiveHandoff(message.Id, PNContainerReplica.ParseStack(message.Stack)); }
            catch (FormatException) { accepted = false; }
            NetworkClient.Send(new PNContainerHandoffReply { Id = message.Id, Accepted = accepted }, Channels.Reliable);
        }
    }
}
