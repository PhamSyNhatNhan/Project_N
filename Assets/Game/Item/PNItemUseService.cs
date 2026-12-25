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
//     - `UseHeld`: the item in a body's hand takes effect inside the cast of its hand button (PNHandItemAction, Docs/SandboxControlsPlan.md 6): put down, laid, shaped, drunk or put on. Everything is judged at that
//       moment, on the host only; the item is taken only when it took effect.
//     - `project_n:item_use_slot {slot}`: drinking or putting on from the bag screen, the item in any slot. Wearing swaps at once; drinking runs as the shared player cast (PNPlayerSkill.TryUseItem), so a dash, a
//       stun, death or another cast cuts it.
//     - Placing needs `project_n:item_building` and a cell within the part's reach (measured to the turned footprint, PL5); the direction must be one the thing's look allows (PNPlaceTurns), the
//       style one of its pictures, a small thing goes to its fine position when one is sent.
//     - A refused use is reported to that player (PNRefusals, owner-only `project_n:refusals`, Docs/PlaceablePlan.md 3.13) with a public reason code; `LastRefusal` keeps the code for checks.
//     - What keeps a drink from being used again at once is a State Ability on the body (PNUsableItemPart.Ability), granted after a use that took effect; hand and bag ask the same one.
// VI: Dùng vật phẩm: máy chủ quyết. World có tính năng thì người chơi có túi và ô trang bị; đồ đang mặc là một nguồn chỉ số. Món trên tay có tác dụng trong chiêu của nút; uống từ túi chạy bằng cast chung. Chỉ mất đồ khi có tác dụng. Thời gian chờ của thuốc là một Ability trạng thái trên thân.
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
    private float sinceSweep = 1f;
    // Chests that players opened, and where they stand: a player who walks away (or whose chest is gone) no longer has it open.
    private readonly Dictionary<(long Owner, PNContainerKey Key), (Guid World, int Placed, Vector3 At)> chests = new Dictionary<(long, PNContainerKey), (Guid, int, Vector3)>();
    private readonly Dictionary<Guid, Action<PNPlacedObject>> broken = new Dictionary<Guid, Action<PNPlacedObject>>();
    public const float ChestKeepRadius = 4f;
    // Evidence for checks.
    public int Used { get; private set; }
    public int Placed { get; private set; }
    public int Hammered { get; private set; }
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
        worn.Clear(); chests.Clear();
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
    public static bool IsChest(PNPlaceableDefinition thing) => thing.Settings.Interactable == PNItemUseIds.OpenChestInteraction.ToString();
    private static bool IsChest(PNPlacedObject placed) => IsChest(placed.Definition);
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
            foreach (var placed in controller.Placements.Of(IsChest))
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

    public void Tick(float delta)
    {
        if (!Session.HasAuthority) return;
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

    // Drinks or puts on what stands in the slot of the bag of the person behind `owner`, whatever they hold. Null when it was started (or done), else the refusal code (also reported to that person).
    public string Use(long owner, int slot)
    {
        var said = TryUse(owner, slot);
        if (said != null) Refuse(owner, said);
        return said;
    }
    // A refusal: kept for checks and sent to the person (only the newest of a use that was started and then refused inside its cast too).
    public void Refuse(long owner, string code)
    {
        LastRefusal = PNRefusalCodes.Of(code);
        PNRefusals.Report(Session, owner, PNRefusals.ItemUseSource, LastRefusal);
    }
    private string TryUse(long owner, int slot)
    {
        var world = containers.WorldOf(owner); string person = PNPlayerDirectories.Current.PlayerIdOf(owner);
        if (containers.World == null || world == null || person == null || !worlds.ContainsKey(world.InstanceId)) return PNRefusalCodes.NotHere;
        var body = Players(world).FirstOrDefault(b => b.LoadContext.Identity.OwnerId == owner);
        var stat = body == null ? null : body.GetComponent<PNStat>(); var skill = body == null ? null : body.GetComponent<PNPlayerSkill>();
        if (stat == null || stat.IsDead || skill == null) return PNRefusalCodes.NoPlayer;
        if (PNControlLayoutService.Of(Session)?.AllowsItems(body) == false) return PNRefusalCodes.HandsBusy;
        var bag = PNContainerService.BagOf(person, world);
        if (!containers.World.TryGet(bag, out var c) || slot < 0 || slot >= c.Count || c[slot] == null) return PNRefusalCodes.SlotEmpty;
        if (!PNItemCatalog.Of(Session.Registry).TryGet(c[slot].Item, out var entry)) return PNRefusalCodes.UnknownItem;
        if (entry.PartsOf<PNEquipItemPart>().Any()) return Wear(person, world, bag, slot);
        var usable = entry.PartsOf<PNUsableItemPart>().FirstOrDefault(); if (usable == null) return PNRefusalCodes.NotUsed;
        var item = entry.Identity; var early = CheckDrink(skill, usable); if (early != null) return early;
        // `complete` runs inside the cast, so a refusal then keeps the item.
        bool started = skill.TryUseItem(usable.Time, context =>
        {
            var why = CheckDrink(skill, usable) ?? Drink(context, skill, usable, bag, slot, item);
            if (why != null) Refuse(owner, why);
            return why == null;
        });
        return started ? null : PNRefusalCodes.CannotUseNow;
    }

    // The item in the hand of the body whose cast this is; with `spend` it only gives that many of its stack. A guess on the player's own machine changes nothing and says yes: the host decides, and what changed comes back with the world.
    public static bool UseHeld(PNSkillActionContext context, PNPlaceRequest request, int spend = 0)
    {
        if (context.Mode != PNSkillMode.Authority) return true;
        var body = context.Skill.GetComponent<EveEntityLoader>(); var identity = body.LoadContext.Identity;
        var service = Of(identity.World?.Session); if (service == null) return false;
        var why = service.UseInHand(body, context, request, spend);
        if (why != null) service.Refuse(identity.OwnerId, why);
        return why == null;
    }
    private string UseInHand(EveEntityLoader body, PNSkillActionContext context, PNPlaceRequest request, int spend)
    {
        var world = body.LoadContext.Identity.World; string person = PNPlayerDirectories.Current.PlayerIdOf(body.LoadContext.Identity.OwnerId);
        if (containers.World == null || person == null || !worlds.ContainsKey(world.InstanceId)) return PNRefusalCodes.NotHere;
        if (PNControlLayoutService.Of(Session)?.AllowsItems(body) == false) return PNRefusalCodes.HandsBusy;
        // The slot travels with the choice: the player's machine meant that thing and no other.
        if (PNHeldItemService.Of(Session)?.InHand(body, out var entry, out _, out int slot) != true || slot != request.Slot) return PNRefusalCodes.ItemGone;
        var bag = PNContainerService.BagOf(person, world); var item = entry.Identity;
        if (spend > 0) return Holds(bag, slot, item, spend) && containers.World.Apply(new PNItemTransaction(new PNItemRemove(bag, slot, spend, item))).Ok ? null : PNRefusalCodes.ItemGone;
        if (entry.PartsOf<PNEquipItemPart>().Any()) return Holds(bag, slot, item, 1) ? Wear(person, world, bag, slot) : PNRefusalCodes.ItemGone;
        var part = entry.PartsOf<PNTimedItemPart>().FirstOrDefault(); if (part == null) return PNRefusalCodes.NotUsed;
        if (part is PNUsableItemPart usable) { var skill = body.GetComponent<PNPlayerSkill>(); return CheckDrink(skill, usable) ?? Drink(context, skill, usable, bag, slot, item); }
        if (!AllowsBuilding(world)) return PNRefusalCodes.NoBuilding;
        var why = Place(world, body.transform, part, bag, slot, item, request);
        if (why == null) Used++;
        return why;
    }

    private string Wear(string person, EveWorldContext world, PNContainerKey bag, int slot)
    {
        var r = PNItemEquip.Wear(containers.World, bag, slot, EquipmentOf(person, world));
        if (!r.Ok) return PNRefusalCodes.Of(r.Refusal);
        Used++; sinceSweep = 1f; return null;
    }
    // A body that does not know the Ability could drink without end, so it cannot drink that at all.
    private static string CheckDrink(PNPlayerSkill skill, PNUsableItemPart part)
        => !part.Ability.IsValid ? null : !skill.Abilities.Defines(part.Ability) ? PNRefusalCodes.CannotUseNow : skill.Abilities.IsActive(part.Ability) ? PNRefusalCodes.NotReady : null;
    private string Drink(PNSkillActionContext context, PNPlayerSkill skill, PNUsableItemPart part, PNContainerKey bag, int slot, EveId item)
    {
        var why = Run(context, part, bag, slot, item); if (why != null) return why;
        Used++;
        if (part.Ability.IsValid) skill.Abilities.GrantState(part.Ability, part.Cooldown);
        return null;
    }

    private bool Holds(PNContainerKey bag, int slot, EveId item, int count)
        => containers.World.TryGet(bag, out var c) && slot < c.Count && c[slot] != null && c[slot].Count >= count && Session.Registry.Items().ResolveIdentity(c[slot].Item) == item;

    private string Run(PNSkillActionContext context, PNUsableItemPart part, PNContainerKey bag, int slot, EveId item)
    {
        if (!Holds(bag, slot, item, Math.Max(1, part.Consume))) return PNRefusalCodes.ItemGone;
        foreach (var step in part.Operations)
            using (var operation = Session.Registry.Operations().Get(step.Operation).Create()) operation.Execute(context, step.Data);
        if (part.Consume > 0) containers.World.Apply(new PNItemTransaction(new PNItemRemove(bag, slot, part.Consume)));
        return null;
    }

    // Everything that can be checked without changing the world; null = the placement may go ahead, else a refusal code.
    private string CheckPlace(EveWorldContext world, Transform body, PNTimedItemPart part, PNPlaceRequest request)
    {
        var controller = PNGridWorldController.Find(world); if (controller == null) return PNRefusalCodes.NoGrid;
        var data = controller.Data;
        var position = body.position - controller.Host.transform.position;
        if (part is PNPlaceObjectItemPart thing)
        {
            var definition = Session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable);
            if (definition == null) return PNPlacementReasons.NoPlaceable;
            var settings = definition.Settings; int dir = request.Direction;
            if (!PNPlaceTurns.Allows(settings, dir)) return PNPlacementReasons.Direction;
            if (request.Style >= PNPlaceTurns.Styles(settings)) return PNRefusalCodes.Style;
            var fine = settings.Small != null ? request.Fine : null;
            if (fine == null && !request.HasCell) return PNRefusalCodes.NeedsCell;
            if (fine == null && !data.InBounds(request.X.Value, request.Z.Value)) return PNPlacementReasons.Outside;
            int x = request.X ?? 0, z = request.Z ?? 0;
            if (!PNItemPlacing.InReach(data.CellSize, position.x, position.z, PNItemPlacing.Region(data, settings, x, z, dir, fine), thing.Reach)) return PNRefusalCodes.TooFar;
            var check = fine.HasValue ? controller.Placements.CheckSmall(definition, fine.Value.X, fine.Value.Z, dir) : controller.Placements.Check(definition, x, z, dir);
            return check.Ok ? null : check.Code;
        }
        if (part is PNPlaceGroundItemPart ground)
        {
            if (!request.HasCell) return PNRefusalCodes.NeedsCell;
            int x = request.X.Value, z = request.Z.Value; if (!data.InBounds(x, z)) return PNPlacementReasons.Outside;
            if (!PNItemPlacing.InReach(data.CellSize, position.x, position.z, PNItemPlacing.GroundCell(data, x, z), ground.Reach)) return PNRefusalCodes.TooFar;
            return PNItemPlacing.CanPlaceGround(Session.Registry, data, ground.Ground, x, z, out _, out var why) ? null : why;
        }
        if (part is PNShapeHammerItemPart hammer)
        {
            if (!request.HasCell) return PNRefusalCodes.NeedsCell;
            int x = request.X.Value, z = request.Z.Value; if (!data.InBounds(x, z)) return PNPlacementReasons.Outside;
            if (request.Shape == null) return PNRefusalCodes.ShapeNotAllowed;
            if (!PNItemPlacing.InReach(data.CellSize, position.x, position.z, PNItemPlacing.GroundCell(data, x, z), hammer.Reach)) return PNRefusalCodes.TooFar;
            return PNItemPlacing.CanHammer(Session.Registry, data, x, z, request.Shape, request.Variant, out _, out var why) ? null : why;
        }
        return PNRefusalCodes.NotPlaced;
    }

    private string Place(EveWorldContext world, Transform body, PNTimedItemPart part, PNContainerKey bag, int slot, EveId item, PNPlaceRequest request)
    {
        if (body == null || !Holds(bag, slot, item, 1)) return PNRefusalCodes.ItemGone;
        var already = CheckPlace(world, body, part, request); if (already != null) return already;
        var controller = PNGridWorldController.Find(world);
        if (part is PNPlaceObjectItemPart thing)
        {
            var definition = Session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable);
            var fine = definition.Settings.Small != null ? request.Fine : null;
            bool ok = fine.HasValue ? controller.Placements.TryPlaceSmall(definition, fine.Value.X, fine.Value.Z, request.Direction, null, request.Style, out _, out var why)
                : controller.Placements.TryPlace(definition, request.X.Value, request.Z.Value, request.Direction, null, request.Style, out _, out why);
            if (!ok) return PNRefusalCodes.Of(why);
        }
        else if (part is PNShapeHammerItemPart)
        {
            // the hammer stays in the bag
            if (!PNItemPlacing.HammerShape(Session.Registry, controller.Data, controller.Editor, request.X.Value, request.Z.Value, request.Shape, request.Variant, out var hammered)) return PNRefusalCodes.Of(hammered);
            Hammered++;
            return null;
        }
        else if (!PNItemPlacing.PlaceGround(Session.Registry, controller.Data, controller.Editor, ((PNPlaceGroundItemPart)part).Ground, request.X.Value, request.Z.Value, out var why, request.Plain)) return PNRefusalCodes.Of(why);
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
        if (service == null) return;
        if (!(context.Payload is JObject p) || p["slot"]?.Type != JTokenType.Integer) return;
        long slot = (long)p["slot"]; if (slot < 0 || slot >= PNContainerLimits.MaxSlots) return;
        service.Use(context.SenderOwnerId, (int)slot);
    }
}
#endif
