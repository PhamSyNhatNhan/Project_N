#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Using items in a play (Docs/ItemFoundationPlan.md 3.8, IT4). One service per play session, host (or offline) only decides:
//     - For every world with `project_n:item_use`: each living player there has a sandbox bag and an equipment container (kept with the world), and what they wear is a stat source on them
//       (`project_n:equipment`), rebuilt when the container changes and removed when they leave such a world.
//     - `project_n:item_use_slot {slot[, x, z]}`: the item in that bag slot is used by its part. Wearing swaps at once. Drinking and placing run as the shared player cast (PNPlayerSkill.TryUseItem), so a
//       dash, a stun, death or another cast cuts them. Everything is checked again when the use completes; an item is taken only when it took effect.
//     - Placing needs `project_n:item_building` and a cell within the part's reach.
//     - The cooldown of an item is per player and counts after a use that took effect.
// VI: Dùng vật phẩm: máy chủ quyết. World có tính năng thì người chơi có túi và ô trang bị; đồ đang mặc là một nguồn chỉ số. Uống và đặt chạy bằng cast chung nên bị cắt được; chỉ mất đồ khi có tác dụng.
public sealed class PNItemUseService : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNItemUseService> services = new Dictionary<EveSessionContext, PNItemUseService>();
    public static PNItemUseService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    private sealed class Worn { public EveEntityLoader Body; public PNStat Stat; public ulong Version; public bool Applied; }
    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    // The worlds with items, and whether building is allowed there.
    private readonly Dictionary<Guid, (EveWorldContext World, bool Building)> worlds = new Dictionary<Guid, (EveWorldContext, bool)>();
    private readonly Dictionary<EveEntityId, Worn> worn = new Dictionary<EveEntityId, Worn>();
    private readonly Dictionary<(string Person, EveId Item), float> cooldowns = new Dictionary<(string, EveId), float>();
    private float sinceSweep = 1f;
    // Chests that players opened, and where they stand: a player who walks away (or whose chest is gone) no longer has it open.
    private readonly Dictionary<(long Owner, PNContainerKey Key), (Guid World, int Placed, Vector3 At)> chests = new Dictionary<(long, PNContainerKey), (Guid, int, Vector3)>();
    private readonly Dictionary<Guid, Action<PNPlacedObject>> broken = new Dictionary<Guid, Action<PNPlacedObject>>();
    public const float ChestKeepRadius = 4f;
    // Evidence for checks.
    public int Used { get; private set; }
    public int Placed { get; private set; }
    public string LastRefusal { get; private set; }

    public PNItemUseService(EveSessionContext session, PNContainerService containers)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        services[session] = this;
    }
    public void Dispose()
    {
        foreach (var w in worlds.Values.ToList()) Disable(w.World);
        foreach (var w in worn.Values) Strip(w);
        worn.Clear(); cooldowns.Clear(); chests.Clear();
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    // Called by the grid world provider on the authority.
    public void Enable(EveWorldContext world, bool building)
    {
        if (!Session.HasAuthority) throw new InvalidOperationException("Only the host decides item use.");
        worlds[world.InstanceId] = (world, building); sinceSweep = 1f;
        var placements = PNGridWorldController.Find(world)?.Placements;
        if (placements != null && !broken.ContainsKey(world.InstanceId))
        {
            Action<PNPlacedObject> broke = placed => Spill(world, placed);
            broken[world.InstanceId] = broke; placements.Broke += broke;
        }
    }
    public void Disable(EveWorldContext world)
    {
        if (world == null) return;
        if (broken.TryGetValue(world.InstanceId, out var broke))
        {
            var placements = PNGridWorldController.Find(world)?.Placements; if (placements != null) placements.Broke -= broke;
            broken.Remove(world.InstanceId);
        }
        foreach (var open in chests.Where(x => x.Value.World == world.InstanceId).Select(x => x.Key).ToList()) CloseChest(open);
        worlds.Remove(world.InstanceId); sinceSweep = 1f;
    }

    // ---- chests ----
    private static bool IsChest(PNPlacedObject placed) => placed.Definition.Settings.Interactable == PNItemUseIds.OpenChestInteraction.ToString();
    public static PNContainerKey ChestKeyOf(PNPlacedObject placed, EveWorldContext world) => PNContainerService.ChestOf(placed.EffectiveKey, world);
    // The interaction: the actor now has this chest open.
    public bool OpenChest(EveWorldContext world, long owner, string worldKey)
    {
        var controller = PNGridWorldController.Find(world); var placed = controller?.Placements.ByKey(worldKey);
        if (placed == null || !IsChest(placed) || !worlds.ContainsKey(world.InstanceId) || containers.World == null) return false;
        return OpenAt(world, owner, placed, ChestKeyOf(placed, world));
    }
    // Any placed thing's own container (a chest, a furnace): open for this person until they walk away or the thing is gone. One at a time.
    public bool OpenAt(EveWorldContext world, long owner, PNPlacedObject placed, PNContainerKey key)
    {
        var controller = PNGridWorldController.Find(world);
        if (controller == null || placed == null || !worlds.ContainsKey(world.InstanceId) || containers.World == null) return false;
        foreach (var other in chests.Keys.Where(x => x.Owner == owner && x.Key != key).ToList()) CloseChest(other);
        containers.OpenIn(key, world); containers.SetOpen(owner, key, true);
        var interactable = controller.InteractableOf(placed.Id);
        chests[(owner, key)] = (world.InstanceId, placed.Id, interactable != null ? interactable.transform.position : Vector3.zero);
        return true;
    }
    private void CloseChest((long Owner, PNContainerKey Key) open) { containers.SetOpen(open.Owner, open.Key, false); chests.Remove(open); }
    // A broken chest leaves what it held on the ground.
    private void Spill(EveWorldContext world, PNPlacedObject placed)
    {
        if (!IsChest(placed) || containers.World == null) return;
        var key = ChestKeyOf(placed, world);
        foreach (var open in chests.Keys.Where(x => x.Key == key).ToList()) CloseChest(open);
        if (!containers.World.TryGet(key, out var held)) return;
        var drops = PNDropService.Of(Session);
        var data = PNGridWorldController.Find(world)?.Data; float cell = data?.CellSize ?? 1f;
        var at = new Vector3((placed.X + placed.CellsX * .5f) * cell, 0, (placed.Z + placed.CellsZ * .5f) * cell);
        for (int i = 0; i < held.Count; i++)
        {
            var stack = held[i]; if (stack == null) continue;
            if (drops == null || !drops.Spawn(world, stack, at)) return;   // nowhere to put it: keep the container
            containers.World.Apply(new PNItemTransaction(new PNItemRemove(key, i, stack.Count)));
        }
        containers.Discard(key);
    }
    private void SweepChests()
    {
        foreach (var w in worlds.Values)
        {
            var controller = PNGridWorldController.Find(w.World); if (controller == null) continue;
            foreach (var placed in controller.Placements.All.Where(IsChest))
            {
                var interactable = controller.InteractableOf(placed.Id);
                if (interactable != null && interactable.IsBound && !interactable.Available) interactable.SetAvailable(true);
            }
        }
        foreach (var pair in chests.ToList())
        {
            // The client or the screen may have closed it already.
            if (!containers.IsOpen(pair.Key.Owner, pair.Key.Key)) { chests.Remove(pair.Key); continue; }
            if (!worlds.TryGetValue(pair.Value.World, out var w)) { CloseChest(pair.Key); continue; }
            var body = Players(w.World).FirstOrDefault(x => x.LoadContext.Identity.OwnerId == pair.Key.Owner);
            if (body == null || PNControlLayoutService.Of(Session)?.AllowsItems(body) == false || new Vector2(body.transform.position.x - pair.Value.At.x, body.transform.position.z - pair.Value.At.z).magnitude > ChestKeepRadius) CloseChest(pair.Key);
        }
    }
    public bool IsEnabled(EveWorldContext world) => world != null && worlds.ContainsKey(world.InstanceId);
    public bool AllowsBuilding(EveWorldContext world) => world != null && worlds.TryGetValue(world.InstanceId, out var w) && w.Building;
    public static PNContainerKey EquipmentOf(string playerId, EveWorldContext world) => new PNContainerKey(PNItemUseIds.Equipment, playerId + "@" + world.DefinitionId);
    public float CooldownOf(string playerId, EveId item) => cooldowns.TryGetValue((playerId, item), out var left) ? Math.Max(0f, left) : 0f;

    public void Tick(float delta)
    {
        if (!Session.HasAuthority) return;
        if (cooldowns.Count > 0)
            foreach (var key in cooldowns.Keys.ToList()) { float left = cooldowns[key] - delta; if (left <= 0f) cooldowns.Remove(key); else cooldowns[key] = left; }
        sinceSweep += delta;
        if (sinceSweep < 0.2f) return;
        sinceSweep = 0f;
        if (containers.World == null || worlds.Count == 0 && worn.Count == 0) return;
        SweepChests();
        var seen = new HashSet<EveEntityId>();
        foreach (var w in worlds.Values.ToList())
            foreach (var loader in Players(w.World))
            {
                string person = PNPlayerDirectories.Current.PlayerIdOf(loader.LoadContext.Identity.OwnerId); if (person == null) continue;
                var identity = loader.GetComponent<EveEntityIdentity>(); var stat = loader.GetComponent<PNStat>();
                if (identity == null || !identity.HasId || stat == null || !stat.IsReady) continue;
                var bag = PNContainerService.BagOf(person, w.World); var equipment = EquipmentOf(person, w.World);
                if (!containers.World.TryGet(bag, out _)) containers.OpenIn(bag, w.World);
                if (!containers.World.TryGet(equipment, out var c)) c = containers.OpenIn(equipment, w.World);
                seen.Add(identity.Id);
                // A body that is still arriving (or leaving) takes no stat change yet: the next sweep does it.
                if (loader.LoadContext.CanMutate) Wear(identity.Id, loader, stat, c);
            }
        foreach (var id in worn.Keys.Where(x => !seen.Contains(x)).ToList()) { Strip(worn[id]); worn.Remove(id); }
    }

    private void Wear(EveEntityId id, EveEntityLoader body, PNStat stat, PNContainer equipment)
    {
        if (worn.TryGetValue(id, out var have) && ReferenceEquals(have.Stat, stat) && have.Version == equipment.Version) return;
        bool had = have != null && ReferenceEquals(have.Stat, stat) && have.Applied;
        var modifiers = new List<EveStatModifier>();
        var catalog = PNItemCatalog.Of(Session.Registry);
        for (int i = 0; i < equipment.Count; i++)
            if (equipment[i] != null && catalog.TryGet(equipment[i].Item, out var entry))
                foreach (var part in entry.PartsOf<PNEquipItemPart>())
                    // Its level and gems add to it (IT8).
                    foreach (var m in PNItemStats.Of(Session.Registry, equipment[i], part.Modifiers)) modifiers.Add(new EveStatModifier(m.Stat, m.Value, m.Group));
        try
        {
            if (modifiers.Count > 0) stat.SetSource(PNItemUseIds.EquipmentSource, modifiers); else if (had) stat.RemoveSource(PNItemUseIds.EquipmentSource);
        }
        catch (Exception error) { Debug.LogException(error, stat); }
        worn[id] = new Worn { Body = body, Stat = stat, Version = equipment.Version, Applied = modifiers.Count > 0 };
    }
    private static void Strip(Worn entry)
    {
        // A body that is gone took its stats with it.
        if (!entry.Applied || entry.Stat == null || !entry.Stat.IsReady || entry.Body == null || entry.Body.LoadContext == null || !entry.Body.LoadContext.CanMutate) return;
        try { entry.Stat.RemoveSource(PNItemUseIds.EquipmentSource); } catch (Exception error) { Debug.LogException(error, entry.Stat); }
    }

    private IEnumerable<EveEntityLoader> Players(EveWorldContext world)
        => Session.Entities.Snapshot(world).Where(x => x != null && x.IsReady && PNEntityRoles.IsPlayer(x));

    // The use command of the person behind `owner`. Returns null when it was started (or done), else why not. `x`, `z` name the cell of a placement.
    public string Use(long owner, int slot, int? x, int? z)
    {
        var said = TryUse(owner, slot, x, z);
        if (said != null) LastRefusal = said;
        return said;
    }
    private string TryUse(long owner, int slot, int? x, int? z)
    {
        var world = containers.WorldOf(owner); string person = PNPlayerDirectories.Current.PlayerIdOf(owner);
        if (containers.World == null || world == null || person == null || !worlds.ContainsKey(world.InstanceId)) return "items are not used here";
        var body = Players(world).FirstOrDefault(b => b.LoadContext.Identity.OwnerId == owner);
        var stat = body == null ? null : body.GetComponent<PNStat>(); var skill = body == null ? null : body.GetComponent<PNPlayerSkill>();
        if (stat == null || stat.IsDead || skill == null) return "no living player";
        if (PNControlLayoutService.Of(Session)?.AllowsItems(body) == false) return "the hands are busy";
        var bag = PNContainerService.BagOf(person, world);
        if (!containers.World.TryGet(bag, out var c) || slot < 0 || slot >= c.Count || c[slot] == null) return "the slot is empty";
        if (!PNItemCatalog.Of(Session.Registry).TryGet(c[slot].Item, out var entry)) return "unknown item";
        var item = entry.Identity;
        if (entry.PartsOf<PNEquipItemPart>().Any())
        {
            var r = PNItemEquip.Wear(containers.World, bag, slot, EquipmentOf(person, world));
            if (!r.Ok) return r.Refusal;
            Used++; sinceSweep = 1f; return null;
        }
        var timed = entry.Parts.Select(p => p.Value).OfType<PNTimedItemPart>().FirstOrDefault();
        if (timed == null) return "this item is not used";
        if (CooldownOf(person, item) > 0f) return "not ready yet";
        Func<PNSkillActionContext, string> act;
        if (timed is PNUsableItemPart usable) act = context => Run(context, usable, bag, slot, item);
        else
        {
            if (!AllowsBuilding(world)) return "nothing is built here";
            if (!x.HasValue || !z.HasValue) return "a placement needs a cell";
            var already = CheckPlace(world, body.transform, timed, x.Value, z.Value); if (already != null) return already;
            act = context => Place(world, body.transform, timed, bag, slot, item, x.Value, z.Value);
        }
        // `complete` runs inside the cast, so a refusal then keeps the item.
        bool started = skill.TryUseItem(timed.Time, context =>
        {
            var why = act(context);
            if (why != null) { LastRefusal = why; return false; }
            Used++;
            if (timed.Cooldown > 0f) cooldowns[(person, item)] = timed.Cooldown;
            return true;
        });
        return started ? null : "cannot use now";
    }

    private bool Holds(PNContainerKey bag, int slot, EveId item, int count)
        => containers.World.TryGet(bag, out var c) && slot < c.Count && c[slot] != null && c[slot].Count >= count && Session.Registry.Items().ResolveIdentity(c[slot].Item) == item;

    private string Run(PNSkillActionContext context, PNUsableItemPart part, PNContainerKey bag, int slot, EveId item)
    {
        if (!Holds(bag, slot, item, Math.Max(1, part.Consume))) return "the item is gone";
        foreach (var step in part.Operations)
            using (var operation = Session.Registry.Operations().Get(step.Operation).Create()) operation.Execute(context, step.Data);
        if (part.Consume > 0) containers.World.Apply(new PNItemTransaction(new PNItemRemove(bag, slot, part.Consume)));
        return null;
    }

    // Everything that can be checked without changing the world; null = the placement may go ahead.
    private string CheckPlace(EveWorldContext world, Transform body, PNTimedItemPart part, int x, int z)
    {
        var controller = PNGridWorldController.Find(world); if (controller == null) return "no grid here";
        var data = controller.Data; if (!data.InBounds(x, z)) return "outside the world";
        var position = body.position - controller.Host.transform.position;
        if (part is PNPlaceObjectItemPart thing)
        {
            var definition = Session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable);
            if (!PNItemPlacing.InReach(data.CellSize, position.x, position.z, new PNGridRegion(x, z, x + definition.Settings.Width - 1, z + definition.Settings.Depth - 1), thing.Reach)) return "too far";
            return controller.Placements.CanPlace(definition, x, z, 0, out var why) ? null : why;
        }
        if (part is PNPlaceGroundItemPart ground)
        {
            if (!PNItemPlacing.InReach(data.CellSize, position.x, position.z, PNItemPlacing.GroundCell(data, x, z), ground.Reach)) return "too far";
            return PNItemPlacing.CanPlaceGround(Session.Registry, data, ground.Ground, x, z, out _, out var why) ? null : why;
        }
        return "this item is not placed";
    }

    private string Place(EveWorldContext world, Transform body, PNTimedItemPart part, PNContainerKey bag, int slot, EveId item, int x, int z)
    {
        if (body == null || !Holds(bag, slot, item, 1)) return "the item is gone";
        var already = CheckPlace(world, body, part, x, z); if (already != null) return already;
        var controller = PNGridWorldController.Find(world);
        if (part is PNPlaceObjectItemPart thing)
        {
            if (!controller.Placements.TryPlace(Session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable), x, z, 0, out _, out var why)) return why;
        }
        else if (!PNItemPlacing.PlaceGround(Session.Registry, controller.Data, controller.Editor, ((PNPlaceGroundItemPart)part).Ground, x, z, out var why)) return why ?? "refused";
        containers.World.Apply(new PNItemTransaction(new PNItemRemove(bag, slot, 1)));
        Placed++;
        return null;
    }
}

public sealed class PNItemUseCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNItemUseService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["slot"]?.Type != JTokenType.Integer) return;
        long slot = (long)p["slot"]; if (slot < 0 || slot > PNContainerLimits.MaxSlots) return;
        int? x = Cell(p["x"]), z = Cell(p["z"]);
        service.Use(context.SenderOwnerId, (int)slot, x, z);
    }
    private static int? Cell(JToken token)
    {
        if (token == null || token.Type != JTokenType.Integer) return null;
        long value = (long)token; return value < 0 || value >= PNGridWorldLimits.MaxCells ? (int?)null : (int)value;
    }
}
#endif
