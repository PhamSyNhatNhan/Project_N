#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Carrying and installing in a play (Docs/ItemFoundationPlan.md IT6). One service per play session; only the host (or offline) decides. For every world with `project_n:carrying`:
//     - each player there has a "hands" container (one slot, kept with the world, seen by its owner), and each machine a slot of its own (seen by everyone);
//     - picking up takes a placed thing into the hands; putting down stands it on a free cell beside the player (else it falls as a drop);
//     - a machine takes what is carried, or gives it back into empty hands; what is installed works while it stays, and falls out when the machine is broken;
//     - a carrier who dies puts the thing down where they fell; one who left the world or the game puts it down where they last stood. A carried thing saved with a world nobody has returned to stays
//       in that person's hands.
//     The controls follow from the hands container (PNControlLayoutService); nothing here knows about screens.
// VI: Cầm và lắp: máy chủ quyết. Người chơi có ô "tay", máy có ô lắp. Chết, rời world hay rời game thì món được đặt xuống; linh kiện trong máy chạy khi còn trong ô, máy vỡ thì rơi ra.
public sealed class PNCarryService : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNCarryService> services = new Dictionary<EveSessionContext, PNCarryService>();
    public static PNCarryService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    private sealed class Holder { public Vector3 At; public Vector2 Facing; public float Away; }
    private sealed class Enabled
    {
        public EveWorldContext World;
        public Action<PNPlacedObject> Broke;
        public readonly Dictionary<string, Holder> Holders = new Dictionary<string, Holder>(StringComparer.Ordinal);
        public readonly Dictionary<int, float> Working = new Dictionary<int, float>();
    }
    private const float Sweep = 0.2f;
    // How long a carrier must be gone from the world before the thing is put down (a body is briefly absent while it is moved).
    public const float AwaySeconds = 1f;
    private const int PutRings = 3;

    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    private readonly Dictionary<Guid, Enabled> worlds = new Dictionary<Guid, Enabled>();
    private float sinceSweep;
    // Evidence for checks.
    public int PickedUp { get; private set; }
    public int PutDownCount { get; private set; }
    public int Installed { get; private set; }
    public int Removed { get; private set; }
    public int Produced { get; private set; }

    public PNCarryService(EveSessionContext session, PNContainerService containers)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        services[session] = this;
    }
    public void Dispose()
    {
        foreach (var w in worlds.Values.ToList()) Disable(w.World);
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    // Called by the grid world provider on the authority.
    public void Enable(EveWorldContext world)
    {
        if (!Session.HasAuthority) throw new InvalidOperationException("Only the host decides what is carried.");
        Disable(world);
        var entry = new Enabled { World = world };
        var placements = PNGridWorldController.Find(world)?.Placements;
        if (placements != null) { entry.Broke = placed => Spill(world, placed); placements.Broke += entry.Broke; }
        worlds[world.InstanceId] = entry; sinceSweep = Sweep;
    }
    public void Disable(EveWorldContext world)
    {
        if (world == null || !worlds.TryGetValue(world.InstanceId, out var entry)) return;
        var placements = PNGridWorldController.Find(world)?.Placements;
        if (placements != null && entry.Broke != null) placements.Broke -= entry.Broke;
        worlds.Remove(world.InstanceId);
    }
    public bool IsEnabled(EveWorldContext world) => world != null && worlds.ContainsKey(world.InstanceId);

    public static PNContainerKey HandsOf(string playerId, EveWorldContext world) => new PNContainerKey(PNCarryIds.Hands, playerId + "@" + world.DefinitionId);
    public static PNContainerKey SlotOf(string worldKey, EveWorldContext world) => new PNContainerKey(PNCarryIds.MachineSlot, worldKey + "@" + world.DefinitionId);
    private static bool IsPart(PNPlaceableDefinition thing) => thing.Settings.Interactable == PNCarryIds.PickUpInteraction.ToString();
    private static bool IsMachine(PNPlaceableDefinition thing) => thing.Settings.Interactable == PNCarryIds.MachineInteraction.ToString();
    private static bool IsPart(PNPlacedObject placed) => IsPart(placed.Definition);
    private static bool IsMachine(PNPlacedObject placed) => IsMachine(placed.Definition);

    // ---- what a player asks ----
    public bool PickUp(EveWorldContext world, long owner, string worldKey)
    {
        if (!Actor(world, owner, out var body, out var person)) return false;
        var controller = PNGridWorldController.Find(world); var placed = controller?.Placements.ByKey(worldKey);
        if (placed == null || !IsPart(placed)) return false;
        var hands = HandsOf(person, world);
        if (!containers.World.TryGet(hands, out var c) || c[0] != null) return false;
        if (!ItemFor(placed.Definition.Id, out var item)) return false;
        var added = containers.World.Apply(new PNItemTransaction(new PNItemAdd(hands, PNItems.Create(Session.Registry, item, 1), 0)));
        if (!added.Ok || !containers.World.TryGet(hands, out c) || c[0] == null) return false;
        controller.Placements.Remove(placed.Id);
        Remember(world, person, body);
        PickedUp++; return true;
    }

    // A machine: empty slot and something in the hands installs it; a filled slot and empty hands takes it back.
    public bool UseMachine(EveWorldContext world, long owner, string worldKey)
    {
        if (!Actor(world, owner, out var body, out var person)) return false;
        var controller = PNGridWorldController.Find(world); var placed = controller?.Placements.ByKey(worldKey);
        if (placed == null || !IsMachine(placed)) return false;
        var hands = HandsOf(person, world); var slot = SlotOf(placed.EffectiveKey, world);
        if (!containers.World.TryGet(hands, out var carried)) return false;
        if (!containers.World.TryGet(slot, out var machine)) machine = containers.OpenIn(slot, world);
        if (machine[0] == null)
        {
            if (carried[0] == null) return false;
            if (!containers.World.Apply(new PNItemTransaction(new PNItemMove(hands, 0, slot, 0, carried[0].Count))).Ok) return false;
            Installed++;
        }
        else
        {
            if (carried[0] != null) return false;
            if (!containers.World.Apply(new PNItemTransaction(new PNItemMove(slot, 0, hands, 0, machine[0].Count))).Ok) return false;
            Remember(world, person, body);
            Removed++;
        }
        sinceSweep = Sweep;
        return true;
    }

    // The put-down command of the person behind `owner`.
    public bool PutDown(long owner)
    {
        var world = containers.WorldOf(owner);
        if (world == null || !worlds.ContainsKey(world.InstanceId) || !Actor(world, owner, out var body, out var person)) return false;
        return PutDown(worlds[world.InstanceId], person, body.transform.position, FacingOf(body));
    }

    // Stands what the person carries beside `at`; falls as a drop when no cell takes it (or the item carries state a placed thing cannot keep). False when it stays in the hands.
    private bool PutDown(Enabled entry, string person, Vector3 at, Vector2 facing)
    {
        var world = entry.World; var hands = HandsOf(person, world);
        if (containers.World == null || !containers.World.TryGet(hands, out var c) || c[0] == null) return false;
        var stack = c[0];
        if (!Stand(world, stack, at, facing))
        {
            var drops = PNDropService.Of(Session);
            if (drops == null || !drops.Spawn(world, stack, at)) return false;
        }
        containers.World.Apply(new PNItemTransaction(new PNItemRemove(hands, 0, stack.Count)));
        entry.Holders.Remove(person);
        PutDownCount++; return true;
    }

    private bool Stand(EveWorldContext world, PNItemStack stack, Vector3 at, Vector2 facing)
    {
        if (stack.Count != 1 || !PNItemCopies.IsPlain(stack)) return false;
        var controller = PNGridWorldController.Find(world);
        if (controller == null || !PNItemCatalog.Of(Session.Registry).TryGet(stack.Item, out var found)) return false;
        var part = found.PartsOf<PNPlaceObjectItemPart>().FirstOrDefault(); if (part == null) return false;
        var definition = Session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(part.Placeable);
        var data = controller.Data; float cell = data.CellSize;
        var local = at - controller.Host.transform.position;
        var forward = facing.sqrMagnitude > 0f ? facing.normalized : Vector2.down;
        var wanted = new Vector2(local.x + forward.x, local.z + forward.y);
        int cx = Mathf.FloorToInt(wanted.x / cell), cz = Mathf.FloorToInt(wanted.y / cell), rings = Mathf.Max(PutRings, Mathf.CeilToInt(1.5f / cell));
        var cells = new List<(int X, int Z)>();
        for (int dx = -rings; dx <= rings; dx++) for (int dz = -rings; dz <= rings; dz++) cells.Add((cx + dx, cz + dz));
        foreach (var next in cells.OrderBy(p => (new Vector2((p.X + definition.Settings.Width * .5f) * cell, (p.Z + definition.Settings.Depth * .5f) * cell) - wanted).sqrMagnitude))
            if (data.InBounds(next.X, next.Z) && controller.Placements.TryPlace(definition, next.X, next.Z, 0, out _, out _)) return true;
        return false;
    }

    // The item that a placed thing becomes in the hands: the one that places it and fits the hands.
    private bool ItemFor(EveId placeable, out EveId item)
    {
        var registry = Session.Registry; var type = registry.ContainerTypes().Get(PNCarryIds.Hands);
        var wanted = registry.Instances().ResolveIdentity(placeable);
        foreach (var id in registry.Items().Snapshot().Keys.OrderBy(x => x.ToString(), StringComparer.Ordinal))
        {
            if (!PNItemCatalog.Of(registry).TryGet(id, out var entry) || !type.Accepts(0, entry)) continue;
            if (entry.PartsOf<PNPlaceObjectItemPart>().Any(p => registry.Instances().ResolveIdentity(p.Placeable) == wanted)) { item = entry.Identity; return true; }
        }
        item = default; return false;
    }

    // ---- the sweep ----
    public void Tick(float delta)
    {
        if (!Session.HasAuthority || containers.World == null) return;
        sinceSweep += delta;
        if (sinceSweep < Sweep) return;
        float passed = sinceSweep; sinceSweep = 0f;
        foreach (var entry in worlds.Values.ToList()) { Carriers(entry, passed); Things(entry, passed); }
    }

    private void Carriers(Enabled entry, float passed)
    {
        var world = entry.World; var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var body in Players(world))
        {
            string person = PNPlayerDirectories.Current.PlayerIdOf(body.LoadContext.Identity.OwnerId); if (person == null) continue;
            present.Add(person);
            var hands = HandsOf(person, world);
            if (!containers.World.TryGet(hands, out var c)) c = containers.OpenIn(hands, world);
            if (c[0] == null) { entry.Holders.Remove(person); continue; }
            var stat = body.GetComponent<PNStat>();
            if (stat != null && stat.IsReady && stat.IsDead) PutDown(entry, person, body.transform.position, FacingOf(body));
            else Remember(world, person, body);
        }
        foreach (var pair in entry.Holders.Where(x => !present.Contains(x.Key)).ToList())
        {
            pair.Value.Away += passed;
            if (pair.Value.Away < AwaySeconds) continue;
            // Nowhere to put it: it stays in that person's hands in this world.
            if (!PutDown(entry, pair.Key, pair.Value.At, pair.Value.Facing)) entry.Holders.Remove(pair.Key);
        }
    }

    private void Things(Enabled entry, float passed)
    {
        var world = entry.World; var controller = PNGridWorldController.Find(world); if (controller == null) return;
        var working = new HashSet<int>();
        foreach (var placed in controller.Placements.Of(d => IsPart(d) || IsMachine(d)))
        {
            bool part = IsPart(placed);
            var interactable = controller.InteractableOf(placed.Id);
            if (part) { if (interactable != null && interactable.IsBound && !interactable.Available) interactable.SetAvailable(true); continue; }
            var slot = SlotOf(placed.EffectiveKey, world);
            if (!containers.World.TryGet(slot, out var c)) c = containers.OpenIn(slot, world);
            if (interactable != null && interactable.IsBound) interactable.SetAvailable(true, c[0] == null ? PNCarryIds.InstallLabel : PNCarryIds.RemoveLabel);
            if (c[0] == null || !PNItemCatalog.Of(Session.Registry).TryGet(c[0].Item, out var installed)) continue;
            var effect = installed.PartsOf<PNMachinePartItemPart>().FirstOrDefault(); if (effect == null) continue;
            working.Add(placed.Id);
            entry.Working.TryGetValue(placed.Id, out var time); time += passed;
            if (time >= effect.Every)
            {
                time -= effect.Every;
                var drops = PNDropService.Of(Session);
                if (drops != null && drops.Spawn(world, PNItems.Create(Session.Registry, effect.Produces, effect.Count), CentreOf(controller, placed))) Produced += effect.Count;
            }
            entry.Working[placed.Id] = time;
        }
        // A machine that no longer works starts over when it works again.
        foreach (var id in entry.Working.Keys.Where(x => !working.Contains(x)).ToList()) entry.Working.Remove(id);
    }

    // A broken machine leaves what was installed on the ground.
    private void Spill(EveWorldContext world, PNPlacedObject placed)
    {
        if (!IsMachine(placed) || containers.World == null) return;
        var slot = SlotOf(placed.EffectiveKey, world);
        if (!containers.World.TryGet(slot, out var c)) return;
        var stack = c[0];
        if (stack != null)
        {
            var drops = PNDropService.Of(Session); var controller = PNGridWorldController.Find(world);
            if (drops == null || controller == null || !drops.Spawn(world, stack, CentreOf(controller, placed))) return;   // nowhere to put it: keep the container
            containers.World.Apply(new PNItemTransaction(new PNItemRemove(slot, 0, stack.Count)));
        }
        containers.Discard(slot);
    }

    // ---- helpers ----
    private static Vector3 CentreOf(PNGridWorldController controller, PNPlacedObject placed)
    {
        float cell = controller.Data.CellSize;
        return controller.Host.transform.position + new Vector3((placed.X + placed.CellsX * .5f) * cell, 0f, (placed.Z + placed.CellsZ * .5f) * cell);
    }
    private static Vector2 FacingOf(EveEntityLoader body)
    {
        var move = body.GetComponent<PNMove>();
        return move != null && move.LastMoveDirection.sqrMagnitude > 0f ? move.LastMoveDirection : Vector2.down;
    }
    private void Remember(EveWorldContext world, string person, EveEntityLoader body)
    {
        if (!worlds.TryGetValue(world.InstanceId, out var entry)) return;
        if (!entry.Holders.TryGetValue(person, out var holder)) entry.Holders[person] = holder = new Holder();
        holder.At = body.transform.position; holder.Facing = FacingOf(body); holder.Away = 0f;
    }
    private IEnumerable<EveEntityLoader> Players(EveWorldContext world)
        => Session.Entities.Snapshot(world).Where(x => x != null && x.IsReady && PNEntityRoles.IsPlayer(x));
    private bool Actor(EveWorldContext world, long owner, out EveEntityLoader body, out string person)
    {
        body = null; person = PNPlayerDirectories.Current.PlayerIdOf(owner);
        if (containers.World == null || person == null || world == null || !worlds.ContainsKey(world.InstanceId)) return false;
        body = Players(world).FirstOrDefault(x => x.LoadContext.Identity.OwnerId == owner);
        var stat = body == null ? null : body.GetComponent<PNStat>();
        return stat != null && !stat.IsDead;
    }
}

public sealed class PNCarryPutDownCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context) => PNCarryService.Of(context.Session)?.PutDown(context.SenderOwnerId);
}
#endif
