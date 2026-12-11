#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Upgrading and socketing in a play (Docs/ItemFoundationPlan.md decision 0.23, IT8). One service per play session; the host decides, every change is one transaction through the container gate.
//     - `project_n:upgrade_item {slot}`: the stack in that bag slot goes up one level. Its upgrade rule's station (the anvil) must be within range; the price leaves the bag, then the chests near.
//     - `project_n:socket_gem {socket, gem?}`: the sender has a hold station open (the socket station) whose slot holds an item with sockets filled at that station. With `gem` (a bag slot) one gem
//       goes into the socket; without it the gem in the socket goes back into the bag (a full bag refuses). Nothing is paid either way.
//     What changed travels in the stack itself, so a late joiner, a save and a drop carry it without anything more.
// VI: Nâng cấp và khảm: máy chủ quyết, mỗi lần là một giao dịch qua cổng. Nâng cấp ở trong túi khi đứng gần đe; khảm / tháo chỉ khi đang mở trạm khảm.
public sealed class PNForgeService : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNForgeService> services = new Dictionary<EveSessionContext, PNForgeService>();
    public static PNForgeService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    private readonly PNCraftService craft;
    // Evidence for checks.
    public int Upgraded { get; private set; }
    public int Socketed { get; private set; }
    public int Unsocketed { get; private set; }
    public string LastRefusal { get; private set; }

    static PNForgeService() { PNForgeContent.Report = error => Debug.LogException(error); }
    public PNForgeService(EveSessionContext session, PNContainerService containers, PNCraftService craft)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        this.craft = craft ?? throw new ArgumentNullException(nameof(craft));
        services[session] = this;
    }
    public void Dispose() { if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session); }

    // Kept for checks and reported to the person (PNRefusals); a reason that is not a code becomes `refused`.
    private long refusing;
    private string Refuse(string why) { LastRefusal = PNRefusalCodes.Of(why); PNRefusals.Report(Session, refusing, PNRefusals.ForgeSource, LastRefusal); return LastRefusal; }
    // The sender's world, person and living body, or why not.
    private string Actor(long owner, out EveWorldContext world, out string person, out EveEntityLoader body)
    {
        world = containers.WorldOf(owner); person = PNPlayerDirectories.Current.PlayerIdOf(owner); body = null;
        if (containers.World == null) return PNRefusalCodes.NotHost;
        if (world == null || person == null || !craft.IsEnabled(world)) return PNRefusalCodes.NotHere;
        body = Session.Entities.Snapshot(world).FirstOrDefault(x => x != null && x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);
        var stat = body == null ? null : body.GetComponent<PNStat>();
        if (stat == null || stat.IsDead) return PNRefusalCodes.NoPlayer;
        if (PNControlLayoutService.Of(Session)?.AllowsItems(body) == false) return PNRefusalCodes.HandsBusy;
        return null;
    }

    // ---- upgrading ----
    public string Upgrade(long owner, int slot)
    {
        refusing = owner;
        var said = Actor(owner, out var world, out var person, out var body); if (said != null) return Refuse(said);
        var hub = Session.Registry;
        if (!containers.World.TryGet(PNContainerService.BagOf(person, world), out var bag)) return Refuse(PNRefusalCodes.NoBag);
        var stack = slot >= 0 && slot < bag.Count ? bag[slot] : null;
        if (stack == null || !PNItemCatalog.Of(hub).TryGet(stack.Item, out var entry)) return Refuse(PNRefusalCodes.SlotEmpty);
        var rule = PNUpgrades.RuleFor(hub, entry); if (rule == null) return Refuse(PNRefusalCodes.NotUpgraded);
        if (!craft.StationsNear(world, body.transform.position).Contains(hub.Stations().ResolveIdentity(rule.Station))) return Refuse(PNRefusalCodes.StationFar);
        var sources = new List<PNContainer> { bag };
        foreach (var key in craft.ChestsNear(world, body.transform.position)) if (containers.World.TryGet(key, out var chest)) sources.Add(chest);
        var plan = PNUpgrades.Plan(hub, sources, slot, out var why);
        if (plan == null) return Refuse(why);
        var result = containers.World.Apply(plan);
        if (!result.Ok) return Refuse(result.Refusal);
        Upgraded++;
        return null;
    }

    // ---- socketing ----
    // The hold station container the sender has open, and the sockets part of what lies in its slot 0 (filled at that station).
    private string Station(long owner, out PNContainer station, out PNSocketsItemPart sockets)
    {
        station = null; sockets = null;
        var hub = Session.Registry; var catalog = PNItemCatalog.Of(hub);
        foreach (var pair in containers.OpenPairs.Where(x => x.Owner == owner).ToList())
        {
            var definition = hub.Stations().Snapshot().Values.FirstOrDefault(s => s.Mode == PNStationMode.Hold && s.Container.HasValue && hub.ContainerTypes().ResolveIdentity(s.Container.Value) == pair.Key.Type);
            if (definition == null || !containers.World.TryGet(pair.Key, out var c)) continue;
            station = c;
            var held = c.Count > 0 ? c[0] : null;
            if (held == null || !catalog.TryGet(held.Item, out var entry)) return PNRefusalCodes.NothingInStation;
            sockets = entry.PartsOf<PNSocketsItemPart>().FirstOrDefault(p => hub.Stations().ResolveIdentity(p.Station) == hub.Stations().ResolveIdentity(definition.Id));
            return sockets == null ? "this item has no sockets here" : null;
        }
        return PNRefusalCodes.NoStationOpen;
    }

    public string Socket(long owner, int socket, int? gemSlot)
    {
        refusing = owner;
        var said = Actor(owner, out var world, out var person, out _); if (said != null) return Refuse(said);
        said = Station(owner, out var station, out var sockets); if (said != null) return Refuse(said);
        var hub = Session.Registry;
        var type = hub.ContainerTypes().GetEffective(hub.ContainerTypes().ResolveIdentity(sockets.Container));
        if (socket < 0 || socket >= type.Slots) return Refuse(PNRefusalCodes.NoSocket);
        if (!containers.World.TryGet(PNContainerService.BagOf(person, world), out var bag)) return Refuse(PNRefusalCodes.NoBag);
        var item = station[0];
        PNItemTransaction plan;
        try
        {
            if (gemSlot.HasValue)
            {
                var gem = gemSlot.Value >= 0 && gemSlot.Value < bag.Count ? bag[gemSlot.Value] : null;
                if (gem == null) return Refuse(PNRefusalCodes.GemSlotEmpty);
                if (PNSockets.At(item, type.Id, socket) != null) return Refuse(PNRefusalCodes.SocketTaken);
                var one = gem.WithCount(1);
                plan = new PNItemTransaction(new PNItemOp[] { new PNItemReplace(station.Key, 0, item, PNSockets.Insert(item, type.Id, socket, one)), new PNItemRemove(bag.Key, gemSlot.Value, 1, gem.Item) },
                    new Dictionary<PNContainerKey, ulong> { [station.Key] = station.Version, [bag.Key] = bag.Version });
            }
            else
            {
                if (PNSockets.At(item, type.Id, socket) == null) return Refuse(PNRefusalCodes.SocketEmpty);
                var emptied = PNSockets.Take(item, type.Id, socket, out var gem);
                plan = new PNItemTransaction(new PNItemOp[] { new PNItemReplace(station.Key, 0, item, emptied), new PNItemAdd(bag.Key, gem) },
                    new Dictionary<PNContainerKey, ulong> { [station.Key] = station.Version, [bag.Key] = bag.Version });
            }
        }
        catch (ArgumentException error) { return Refuse(error.Message); }
        var result = containers.World.Apply(plan);
        if (!result.Ok) return Refuse(result.Refusal);
        if (gemSlot.HasValue) Socketed++; else Unsocketed++;
        return null;
    }
}

public sealed class PNUpgradeCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNForgeService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["slot"]?.Type != JTokenType.Integer) return;
        long slot = (long)p["slot"]; if (slot < 0 || slot >= PNContainerLimits.MaxSlots) return;
        service.Upgrade(context.SenderOwnerId, (int)slot);
    }
}

public sealed class PNSocketCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNForgeService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["socket"]?.Type != JTokenType.Integer) return;
        long socket = (long)p["socket"]; if (socket < 0 || socket >= PNItemLimits.MaxInnerSlots) return;
        int? gem = null;
        if (p["gem"] != null)
        {
            if (p["gem"].Type != JTokenType.Integer) return;
            long g = (long)p["gem"]; if (g < 0 || g >= PNContainerLimits.MaxSlots) return;
            gem = (int)g;
        }
        service.Socket(context.SenderOwnerId, (int)socket, gem);
    }
}
#endif
