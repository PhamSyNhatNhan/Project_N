#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Items lying in worlds (Docs/ItemFoundationPlan.md 3.7, IT3). One service per play session:
//     - On the host (or offline) a PNDropList for every world that declares the feature `project_n:item_drops`; one service for every source: an enemy dying (its `body.loot` table, PNLootSource),
//       a placed thing broken (its `loot` field), a player throwing items out of their bag (`project_n:drop_throw`), and code (Spawn). Loot is rolled from the world's own random stream.
//     - Picking up: a player standing within AutoPickupRadius takes what is allowed into their sandbox bag (what does not fit stays); `project_n:drop_pickup` takes one drop within PressPickupRadius.
//       A world that declares `project_n:item_drops_press` has no automatic pickup.
//     - A world that also declares `project_n:item_drops_saved` keeps its drops in its grid save (section `project_n:drops`); otherwise they go with the world.
//     - On a client: read-only copies per world, filled by the drop channel (Assets/Coop). PNDropView draws either side the same way.
//     A roguelite world has `project_n:loot` (the enemies carry PNLootSource) but not `project_n:item_drops`, so nothing drops there (plan decision 0.4).
// VI: Đồ rơi của một phiên: máy chủ giữ danh sách cho world có tính năng `project_n:item_drops`; mọi nguồn đi qua một dịch vụ; nhặt vào túi sandbox; máy khách giữ bản sao.
public sealed class PNDropService : IDisposable, IPNGridSaveSection, IPNDropEndpoint
{
    private static readonly Dictionary<EveSessionContext, PNDropService> services = new Dictionary<EveSessionContext, PNDropService>();
    public static PNDropService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    private sealed class WorldDrops
    {
        public EveWorldContext World; public PNDropList List; public PNGridRandom Random; public bool Saved, Press; public PNGridPlacements Placements; public Action<PNPlacedObject> OnBroke; public Action<int, int, PNGroundDefinition> OnDug;
    }
    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    private readonly Dictionary<Guid, WorldDrops> worlds = new Dictionary<Guid, WorldDrops>();
    private readonly Dictionary<Guid, JObject> pendingLoads = new Dictionary<Guid, JObject>();
    private readonly Dictionary<Guid, PNDropReplica> replicas = new Dictionary<Guid, PNDropReplica>();
    private float sincePickup;
    // Evidence: what was picked up and thrown since the play started.
    public int PickedUp { get; private set; }
    public int Thrown { get; private set; }
    public int Rolled { get; private set; }
    public double Now => Time.unscaledTimeAsDouble;

    public PNDropService(EveSessionContext session, PNContainerService containers)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        if (session.HasAuthority) PNGridSaveSections.Add(session, this);
        services[session] = this;
    }
    public void Dispose()
    {
        if (Session.HasAuthority) PNGridSaveSections.Remove(Session, this);
        foreach (var w in worlds.Values.ToList()) Disable(w.World);
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
        replicas.Clear();
    }

    // ---- worlds (host) ----
    // Called by the grid world provider on the authority for a world with the feature (tests may call it for any world). The list starts empty, or with what the world's save kept.
    public PNDropList Enable(EveWorldContext world, PNGridPlacements placements, bool saved, bool press, ulong seed)
    {
        if (!Session.HasAuthority) throw new InvalidOperationException("Only the host keeps drops.");
        if (worlds.TryGetValue(world.InstanceId, out var have)) return have.List;
        var w = new WorldDrops { World = world, List = new PNDropList(Session.Registry), Random = new PNGridRandom(seed ^ (ulong)world.InstanceId.GetHashCode() * 0x9E3779B97F4A7C15UL), Saved = saved, Press = press, Placements = placements };
        if (pendingLoads.TryGetValue(world.InstanceId, out var saveData))
        {
            pendingLoads.Remove(world.InstanceId);
            try { w.List.Load(saveData, Now); }
            catch (FormatException error) { Debug.LogWarning("Drops of " + world.DefinitionId + " were not restored: " + error.Message); }
        }
        if (placements != null) { w.OnBroke = placed => Broken(w, placed); placements.Broke += w.OnBroke; }
        if (placements?.Ground != null) { w.OnDug = (gx, gz, material) => Dug(w, gx, gz, material); placements.Ground.Dug += w.OnDug; }
        worlds[world.InstanceId] = w;
        return w.List;
    }
    public void Disable(EveWorldContext world)
    {
        if (world == null || !worlds.TryGetValue(world.InstanceId, out var w)) return;
        if (w.Placements != null && w.OnBroke != null) w.Placements.Broke -= w.OnBroke;
        if (w.Placements?.Ground != null && w.OnDug != null) w.Placements.Ground.Dug -= w.OnDug;
        worlds.Remove(world.InstanceId);
    }
    public PNDropList ListOf(EveWorldContext world) => world != null && worlds.TryGetValue(world.InstanceId, out var w) ? w.List : null;

    // ---- sources ----
    // Rolls a table at a place. `cause` is the person who caused it (the owner window and share-each); null = nobody in particular.
    public int Roll(EveWorldContext world, EveId table, Vector3 at, string cause)
    {
        if (world == null || !worlds.TryGetValue(world.InstanceId, out var w)) return 0;
        if (!Session.Registry.LootTables().TryGet(table, out var definition)) { Debug.LogWarning("Unknown loot table " + table + "."); return 0; }
        int made = 0; Rolled++;
        if (definition.Share == PNLootShare.Each)
        {
            foreach (var person in PeopleIn(world).Distinct())
                foreach (var stack in PNLoot.Roll(Session.Registry, table, n => w.Random.NextInt(n))) { Place(w, stack, at, person, 0, true); made++; }
        }
        else foreach (var stack in PNLoot.Roll(Session.Registry, table, n => w.Random.NextInt(n))) { Place(w, stack, at, cause, cause == null ? 0 : definition.OwnerSeconds, false); made++; }
        return made;
    }
    // Puts a stack on the ground of a world (a container that ended, a mechanism). False when the world keeps no drops or the loaded content does not know the item (the caller keeps it).
    public bool Spawn(EveWorldContext world, PNItemStack stack, Vector3 at, string owner = null, double ownerSeconds = 0)
    {
        if (world == null || !worlds.TryGetValue(world.InstanceId, out var w) || !PNItemCatalog.Of(Session.Registry).TryGet(stack.Item, out _)) return false;
        Place(w, stack, at, owner, ownerSeconds, false); return true;
    }
    private void Place(WorldDrops w, PNItemStack stack, Vector3 at, string owner, double ownerSeconds, bool isPrivate)
    {
        // Spread a little around the place so a heap does not stand in one point (from the world stream, so it is the same for a seed).
        double angle = w.Random.NextDouble() * Math.PI * 2, radius = 0.25 + w.Random.NextDouble() * 0.5;
        at = Inside(w, new Vector3(at.x + (float)(Math.Cos(angle) * radius), at.y, at.z + (float)(Math.Sin(angle) * radius)));
        w.List.Add(stack, at.x, at.y, at.z, Now, owner, ownerSeconds, isPrivate);
    }
    // TW0: nothing lies outside a grid world, where nobody can walk to it (its edge is closed): a place past the edge is moved just inside.
    private static Vector3 Inside(WorldDrops w, Vector3 at)
    {
        var data = w.Placements?.Data; if (data == null) return at;
        float width = data.Width * data.CellSize, depth = data.Depth * data.CellSize, margin = PNDropLimits.EdgeMargin;
        return new Vector3(Mathf.Clamp(at.x, margin, width - margin), at.y, Mathf.Clamp(at.z, margin, depth - margin));
    }

    // An enemy with PNLootSource died on the host.
    public void EnemyDied(EveEntityLoader enemy, Vector3 at, EveEntityId killer)
    {
        var world = enemy?.LoadContext.Identity.World; var role = enemy == null ? null : enemy.GetComponent<PNEntityRole>();
        if (world == null || role == null || !role.Loot.HasValue || !worlds.ContainsKey(world.InstanceId)) return;
        Roll(world, role.Loot.Value, at, PersonOf(killer));
    }
    private void Broken(WorldDrops w, PNPlacedObject placed)
    {
        var loot = placed.Definition.Settings.Loot; if (loot == null) return;
        var data = PNGridWorldController.Find(w.World)?.Data; float cell = data?.CellSize ?? 1f;
        Give(w, loot, placed.Definition.Id, false, new Vector3((placed.X + placed.CellsX * .5f) * cell, 0, (placed.Z + placed.CellsZ * .5f) * cell));
    }
    // TW4: a layer of ground was dug away.
    private void Dug(WorldDrops w, int gx, int gz, PNGroundDefinition material)
    {
        if (material.Loot == null) return;
        float side = w.Placements.Data.GroundFactor * w.Placements.Data.CellSize;
        Give(w, material.Loot, material.Id, true, new Vector3((gx + .5f) * side, 0, (gz + .5f) * side));
    }
    private void Give(WorldDrops w, PNThingLoot loot, EveId from, bool ground, Vector3 at)
    {
        if (loot.Kind == PNThingLootKind.Table) { Roll(w.World, loot.Id, at, null); return; }
        Rolled++;
        foreach (var stack in PNHarvest.Roll(Session.Registry, loot, from, ground, n => w.Random.NextInt(n))) Place(w, stack, at, null, 0, false);
    }

    // TW5: what a bare hand took goes straight into that player's bag; what does not fit (or a person without a bag) leaves it on the ground at the place. A table's `share` is not asked: the hand that took
    // the thing gets what it gives. Returns how many items went into the bag.
    public int Hand(EveWorldContext world, long owner, PNThingLoot loot, EveId from, Vector3 at)
    {
        if (loot == null || world == null || !worlds.TryGetValue(world.InstanceId, out var w)) return 0;
        Rolled++; int taken = 0; string person = PNPlayerDirectories.Current.PlayerIdOf(owner); var bag = person == null ? default : PNContainerService.BagOf(person, world);
        if (person != null) containers.OpenIn(bag, world);
        foreach (var stack in PNHarvest.Roll(Session.Registry, loot, from, false, n => w.Random.NextInt(n)))
        {
            int left = stack.Count;
            if (person != null && containers.World != null)
            {
                var result = containers.World.Apply(new PNItemTransaction(new PNItemAdd(bag, stack, -1, partial: true)));
                if (result.Ok) left = result.Leftovers.Sum(x => x.Count);
            }
            taken += stack.Count - left; if (left > 0) Place(w, stack.WithCount(left), at, null, 0, false);
        }
        return taken;
    }

    // A player throws items out of their sandbox bag in front of them (the host checks the bag is theirs).
    public PNItemResult Throw(long owner, int slot, int count)
    {
        var world = containers.WorldOf(owner); string person = PNPlayerDirectories.Current.PlayerIdOf(owner);
        if (world == null || person == null || !worlds.TryGetValue(world.InstanceId, out var w) || containers.World == null) return PNItemResult.Refuse("no drops here");
        var bag = PNContainerService.BagOf(person, world);
        if (!containers.World.TryGet(bag, out var c) || slot < 0 || slot >= c.Count || c[slot] == null || count < 1 || count > c[slot].Count) return PNItemResult.Refuse("nothing to throw");
        // An item this content does not know stays where it is: the ground cannot hold it, and it must not be lost.
        if (!PNItemCatalog.Of(Session.Registry).TryGet(c[slot].Item, out _)) return PNItemResult.Refuse(PNRefusalCodes.UnknownItem);
        var stack = c[slot].WithCount(count);
        var r = containers.World.Apply(new PNItemTransaction(new PNItemRemove(bag, slot, count)));
        if (!r.Ok) return r;
        var body = PlayerBody(owner, world);
        var at = body == null ? Vector3.zero : body.position + body.forward * 1.5f;
        at = Inside(w, at);
        // A thrown stack waits longer before anyone (the thrower too) can take it again.
        w.List.Add(stack, at.x, at.y, at.z, Now, null, 0, false, PNDropLimits.LifetimeSeconds, 1.5);
        Thrown += count;
        return r;
    }

    // A player asks to pick up one drop.
    public int PickUp(long owner, int id)
    {
        var world = containers.WorldOf(owner); string person = PNPlayerDirectories.Current.PlayerIdOf(owner);
        if (world == null || person == null || !worlds.TryGetValue(world.InstanceId, out var w)) return 0;
        var drop = w.List.Get(id); var body = PlayerBody(owner, world);
        if (drop == null || body == null || drop.DistanceSquared(body.position.x, body.position.z) > PNDropLimits.PressPickupRadius * PNDropLimits.PressPickupRadius) return 0;
        return Take(w, person, drop);
    }
    private int Take(WorldDrops w, string person, PNDrop drop)
    {
        var bag = PNContainerService.BagOf(person, w.World);
        containers.OpenIn(bag, w.World);
        int taken = w.List.PickUp(containers.World, bag, drop.Id, person, Now);
        PickedUp += taken;
        return taken;
    }

    public void Tick(float delta)
    {
        if (worlds.Count == 0) return;
        sincePickup += delta;
        if (sincePickup < 0.1f) return;
        sincePickup = 0;
        double now = Now; float r2 = PNDropLimits.AutoPickupRadius * PNDropLimits.AutoPickupRadius;
        foreach (var w in worlds.Values.ToList())
        {
            w.List.Expire(now);
            if (w.Press || w.List.Count == 0) continue;
            foreach (var (owner, body) in Players(w.World))
            {
                string person = PNPlayerDirectories.Current.PlayerIdOf(owner); if (person == null) continue;
                var p = body.position;
                foreach (var drop in w.List.All.Where(d => d.DistanceSquared(p.x, p.z) <= r2 && Math.Abs(d.Y - p.y) < 2f && d.MayTake(person, now)).ToList()) Take(w, person, drop);
            }
        }
    }

    // ---- people and bodies ----
    private IEnumerable<(long Owner, Transform Body)> Players(EveWorldContext world)
    {
        foreach (var loader in Session.Entities.Snapshot(world))
        {
            if (loader == null || !loader.IsReady || !PNEntityRoles.IsPlayer(loader)) continue;
            var stat = loader.GetComponent<PNStat>(); if (stat != null && stat.IsDead) continue;
            yield return (loader.LoadContext.Identity.OwnerId, loader.transform);
        }
    }
    private IEnumerable<string> PeopleIn(EveWorldContext world) => Players(world).Select(x => PNPlayerDirectories.Current.PlayerIdOf(x.Owner)).Where(x => x != null);
    private Transform PlayerBody(long owner, EveWorldContext world) => Players(world).Where(x => x.Owner == owner).Select(x => x.Body).FirstOrDefault();
    private string PersonOf(EveEntityId entity)
    {
        if (!entity.IsValid) return null;
        foreach (var loader in Session.Entities.Snapshot())
            if (loader != null && loader.IsReady && loader.GetComponent<EveEntityIdentity>() is EveEntityIdentity identity && identity.HasId && identity.Id == entity && PNEntityRoles.IsPlayer(loader))
                return PNPlayerDirectories.Current.PlayerIdOf(loader.LoadContext.Identity.OwnerId);
        return null;
    }

    // ---- the channel's side (IPNDropEndpoint) ----
    PNDropList IPNDropEndpoint.HostList(Guid world) => worlds.TryGetValue(world, out var w) ? w.List : null;
    IEnumerable<Guid> IPNDropEndpoint.HostWorlds => worlds.Keys;
    bool IPNDropEndpoint.PlayerAt(long owner, Guid world, out float x, out float z)
    {
        x = z = 0;
        if (!worlds.TryGetValue(world, out var w)) return false;
        var body = PlayerBody(owner, w.World); if (body == null) return false;
        x = body.position.x; z = body.position.z; return true;
    }
    public PNDropReplica Replica(Guid world)
    {
        if (!replicas.TryGetValue(world, out var r)) replicas[world] = r = new PNDropReplica();
        return r;
    }
    public PNDropReplica ReplicaIfAny(Guid world) => replicas.TryGetValue(world, out var r) ? r : null;
    public void ClearReplicas() { foreach (var r in replicas.Values) r.Clear(); replicas.Clear(); }
    public void ForgetReplica(Guid world) { if (replicas.TryGetValue(world, out var r)) { r.Clear(); replicas.Remove(world); } }

    // ---- the save section ----
    string IPNGridSaveSection.Name => PNDropIds.Section;
    long IPNGridSaveSection.Signature(EveWorldContext world) => worlds.TryGetValue(world.InstanceId, out var w) && w.Saved ? w.List.Revision : 0;
    JObject IPNGridSaveSection.Write(EveWorldContext world) => worlds.TryGetValue(world.InstanceId, out var w) && w.Saved && (w.List.Count > 0) ? w.List.ToJson(Now) : null;
    void IPNGridSaveSection.Read(EveWorldContext world, JObject data)
    {
        // The save is read before the provider enables the world's drops: keep it until then.
        if (worlds.TryGetValue(world.InstanceId, out var w)) w.List.Load(data, Now);
        else { var probe = new PNDropList(Session.Registry); probe.Load(data, Now); pendingLoads[world.InstanceId] = data; }
    }
}

public sealed class PNDropPickupCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNDropService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["id"]?.Type != JTokenType.Integer) return;
        long id = (long)p["id"]; if (id < 1 || id > int.MaxValue) return;
        service.PickUp(context.SenderOwnerId, (int)id);
    }
}

public sealed class PNDropThrowCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNDropService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["slot"]?.Type != JTokenType.Integer || p["count"]?.Type != JTokenType.Integer) return;
        long slot = (long)p["slot"], count = (long)p["count"];
        if (slot < 0 || slot > PNContainerLimits.MaxSlots || count < 1 || count > PNItemLimits.MaxStack) return;
        service.Throw(context.SenderOwnerId, (int)slot, (int)count);
    }
}
#endif
