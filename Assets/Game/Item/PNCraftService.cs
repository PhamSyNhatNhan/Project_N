#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Crafting in a play (Docs/ItemFoundationPlan.md decision 0.22, IT7). One service per play session. In every world with item use:
//     - `project_n:craft {recipe, count}`: the host makes up to `count` of the recipe for the sender, as ONE transaction: the inputs leave the bag and the chests within 3 m, the outputs go into the bag.
//       A recipe of a station needs a placed thing of that station within the station's range. A full bag refuses it and nothing is lost. A chest another player has open still lends its items.
//     - Process stations (the furnace): the host works the item in each one's slot 0 while the world runs (scaled time: a paused game pauses it), one at a time, into slot 1. What each is working on
//       is one block per world (`project_n:station_work`: start and length on the host's clock), so every machine draws its own bar and a late joiner gets it. The progress is kept with the world's
//       save (section `project_n:stations`). A broken station spills what it held.
//     - The chests near each player are sent to that player (to count what can be made), and the containers each person has open are one session block (`project_n:opened_containers`), so a
//       client can tell the chest it opened from the ones that are only near.
// VI: Chế tạo: máy chủ quyết, một lần làm là một giao dịch nguyên khối từ túi và rương trong 3 m. Lò nung chạy theo thời gian của world; tiến độ là một khối đồng bộ theo world và được lưu cùng world.
public sealed class PNCraftService : IDisposable, IPNGridSaveSection
{
    public const string Section = "project_n:stations";
    public const int StationStateBytes = 4096, OpenedStateBytes = 2048, MaxWorks = 64;
    private static readonly Dictionary<EveSessionContext, PNCraftService> services = new Dictionary<EveSessionContext, PNCraftService>();
    public static PNCraftService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    private sealed class Work { public EveId Recipe; public double Done, Length, At; }
    private sealed class Enabled
    {
        public EveWorldContext World;
        public Action<PNPlacedObject> Broke;
        public readonly Dictionary<string, Work> Works = new Dictionary<string, Work>(StringComparer.Ordinal);
        public WorkBlock Block;
        public long Signature;
    }
    // What a world's process stations are working on: written by the host, read everywhere.
    private sealed class WorkBlock : IPNSyncStateSource, IPNSyncStateSink, IDisposable
    {
        private readonly PNCraftService owner; private readonly PNSyncTarget target; private IDisposable source, sink;
        public Enabled Host;
        public readonly Dictionary<string, (double Done, double Length, double At)> Seen = new Dictionary<string, (double, double, double)>(StringComparer.Ordinal);
        public EveId StateId => PNCraftIds.StationState;
        public WorkBlock(PNCraftService owner, EveWorldContext world)
        {
            this.owner = owner; target = PNSyncTarget.ForWorldObject(world.InstanceId, world.Incarnation, "$stations", "work");
            sink = owner.sync.RegisterSink(target, this);
        }
        public void Write(Enabled host) { Host = host; if (source == null) source = owner.sync.RegisterSource(target, this); Dirty(); }
        public void Dirty() { if (source != null && !owner.sync.IsDisposed) owner.sync.MarkDirty(target, PNCraftIds.StationState); }
        public JToken Capture()
        {
            var list = new JArray();
            if (Host != null)
                foreach (var pair in Host.Works.OrderBy(x => x.Key, StringComparer.Ordinal).Take(MaxWorks))
                    list.Add(new JArray(pair.Key, Math.Round(pair.Value.Done, 3), Math.Round(pair.Value.Length, 3), Math.Round(pair.Value.At, 3)));
            return new JObject { ["w"] = list };
        }
        public void Apply(JToken value, ulong revision)
        {
            if (!(value is JObject o) || !(o["w"] is JArray list) || list.Count > MaxWorks) throw new FormatException("Station work: {w: [[key, done, length, at]]} expected.");
            var next = new Dictionary<string, (double, double, double)>(StringComparer.Ordinal);
            foreach (var row in list)
            {
                if (!(row is JArray r) || r.Count != 4 || r[0].Type != JTokenType.String) throw new FormatException("Station work row: [key, done, length, at].");
                double done = Finite(r[1]), length = Finite(r[2]), at = Finite(r[3]);
                if (length <= 0 || length > PNRecipeLimits.MaxTime || done < 0) throw new FormatException("Station work row out of range.");
                next[(string)r[0]] = (done, length, at);
            }
            Seen.Clear(); foreach (var p in next) Seen[p.Key] = p.Value;
        }
        public void Dispose() { source?.Dispose(); sink?.Dispose(); source = sink = null; }
    }
    // Which containers each person has open (session block).
    private sealed class OpenedBlock : IPNSyncStateSource, IPNSyncStateSink, IDisposable
    {
        private readonly PNCraftService owner; private IDisposable source, sink;
        public EveId StateId => PNCraftIds.OpenedState;
        public OpenedBlock(PNCraftService owner)
        {
            this.owner = owner; sink = owner.sync.RegisterSink(PNSyncTarget.Session, this);
            if (owner.sync.IsAuthority) source = owner.sync.RegisterSource(PNSyncTarget.Session, this);
        }
        public void Dirty() { if (source != null && !owner.sync.IsDisposed) owner.sync.MarkDirty(PNSyncTarget.Session, PNCraftIds.OpenedState); }
        public JToken Capture()
        {
            var list = new JArray();
            foreach (var pair in owner.containers.OpenPairs.OrderBy(x => x.Owner).ThenBy(x => x.Key.ToString(), StringComparer.Ordinal).Take(32))
            {
                var person = PNPlayerDirectories.Current.PlayerIdOf(pair.Owner); if (person == null) continue;
                list.Add(new JArray(person, pair.Key.Type.ToString(), pair.Key.Owner));
            }
            return new JObject { ["o"] = list };
        }
        public void Apply(JToken value, ulong revision)
        {
            if (!(value is JObject o) || !(o["o"] is JArray list) || list.Count > 32) throw new FormatException("Opened containers: {o: [[person, type, owner]]} expected.");
            var mine = new HashSet<PNContainerKey>();
            foreach (var row in list)
            {
                if (!(row is JArray r) || r.Count != 3 || r.Any(x => x.Type != JTokenType.String)) throw new FormatException("Opened container row: [person, type, owner].");
                if (!EveId.TryParse((string)r[1], out var type) || !PNContainerKey.ValidOwner((string)r[2])) throw new FormatException("Opened container row: bad key.");
                if ((string)r[0] == PNPlayerProfileService.PlayerId) mine.Add(new PNContainerKey(type, (string)r[2]));
            }
            if (owner.sync.IsAuthority) return;
            owner.containers.ClientOpened.Clear(); owner.containers.ClientOpened.UnionWith(mine);
        }
        public void Dispose() { source?.Dispose(); sink?.Dispose(); source = sink = null; }
    }

    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    private readonly PNSyncService sync;
    private readonly PNWorldRuntime worlds;
    private readonly Dictionary<Guid, Enabled> enabled = new Dictionary<Guid, Enabled>();
    private readonly Dictionary<EveWorldContext, WorkBlock> blocks = new Dictionary<EveWorldContext, WorkBlock>();
    // Progress a save brought back, per world instance, until that station works again.
    private readonly Dictionary<Guid, Dictionary<string, (EveId Recipe, double Done)>> restored = new Dictionary<Guid, Dictionary<string, (EveId, double)>>();
    private readonly OpenedBlock openedBlock;
    private float sinceSweep, sinceOpened;
    private long openedRevision = -1;
    // Evidence for checks.
    public int Crafted { get; private set; }
    public int Smelted { get; private set; }
    public string LastRefusal { get; private set; }

    public PNCraftService(EveSessionContext session, PNContainerService containers, PNSyncService sync, PNWorldRuntime worlds)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        this.sync = sync ?? throw new ArgumentNullException(nameof(sync));
        this.worlds = worlds ?? throw new ArgumentNullException(nameof(worlds));
        openedBlock = new OpenedBlock(this);
        worlds.WorldReady += OnReady; worlds.WorldUnloading += OnUnloading;
        foreach (var world in session.Worlds.Snapshot()) if (world.State == EveWorldState.Ready) OnReady(world);
        if (session.HasAuthority) PNGridSaveSections.Add(session, this);
        services[session] = this;
    }
    public void Dispose()
    {
        foreach (var w in enabled.Values.ToList()) Disable(w.World);
        worlds.WorldReady -= OnReady; worlds.WorldUnloading -= OnUnloading;
        foreach (var b in blocks.Values) b.Dispose();
        blocks.Clear(); openedBlock.Dispose();
        if (Session.HasAuthority) PNGridSaveSections.Remove(Session, this);
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    private WorkBlock BlockOf(EveWorldContext world)
    {
        if (blocks.TryGetValue(world, out var block)) return block;
        if (world.State == EveWorldState.Unloading || world.State == EveWorldState.Failed || world.State == EveWorldState.Disposed) return null;
        blocks[world] = block = new WorkBlock(this, world);
        return block;
    }
    private void OnReady(EveWorldContext world) => BlockOf(world);
    private void OnUnloading(EveWorldContext world) { if (blocks.TryGetValue(world, out var b)) { blocks.Remove(world); b.Dispose(); } }

    // ---- the host's worlds ----
    // Called by the grid world provider on the authority for a world with item use.
    public void Enable(EveWorldContext world)
    {
        if (!Session.HasAuthority) throw new InvalidOperationException("Only the host decides crafting.");
        Disable(world);
        var entry = new Enabled { World = world };
        var placements = PNGridWorldController.Find(world)?.Placements;
        if (placements != null) { entry.Broke = placed => Spill(entry, placed); placements.Broke += entry.Broke; }
        enabled[world.InstanceId] = entry;
        BlockOf(world)?.Write(entry);
        sinceSweep = 1f;
    }
    public void Disable(EveWorldContext world)
    {
        if (world == null || !enabled.TryGetValue(world.InstanceId, out var entry)) return;
        var placements = PNGridWorldController.Find(world)?.Placements;
        if (placements != null && entry.Broke != null) placements.Broke -= entry.Broke;
        enabled.Remove(world.InstanceId); restored.Remove(world.InstanceId);
        if (blocks.TryGetValue(world, out var block) && ReferenceEquals(block.Host, entry)) { block.Host = null; block.Dirty(); }
    }
    public bool IsEnabled(EveWorldContext world) => world != null && enabled.ContainsKey(world.InstanceId);

    // ---- what every machine asks ----
    public static PNContainerKey StationKeyOf(PNPlacedObject placed, PNStationDefinition station, EveWorldContext world)
        => new PNContainerKey(station.Container.Value, placed.EffectiveKey + "@" + world.DefinitionId);
    public PNStationDefinition StationOf(PNPlacedObject placed) => StationOf(placed.Definition);
    public PNStationDefinition StationOf(PNPlaceableDefinition definition)
    {
        var id = definition.Settings.Station;
        if (id == null || !EveId.TryParse(id, out var station) || !Session.Registry.Stations().TryGet(station, out _)) return null;
        return Session.Registry.Stations().GetEffective(Session.Registry.Stations().ResolveIdentity(station));
    }
    private static Vector3 Local(PNGridWorldController controller, Vector3 at) => at - controller.Host.transform.position;
    private static double DistanceTo(PNGridWorldController controller, PNPlacedObject placed, Vector3 local)
        => PNCraft.Distance(controller.Data.CellSize, placed.X, placed.Z, placed.CellsX, placed.CellsZ, local.x, local.z);

    // The instant stations within reach of a point of the world (their ids), and the chests within 3 m that this machine knows (the bag comes first in the sources).
    public HashSet<EveId> StationsNear(EveWorldContext world, Vector3 at)
    {
        var found = new HashSet<EveId>(); var controller = PNGridWorldController.Find(world); if (controller == null) return found;
        var local = Local(controller, at);
        // Each kind of thing is asked once what it is; only the stations themselves are measured.
        foreach (var kind in controller.Placements.Kinds)
        {
            var station = StationOf(kind.Definition); if (station == null || station.Mode != PNStationMode.Instant || found.Contains(station.Id)) continue;
            for (int i = 0; i < kind.Things.Count; i++) if (DistanceTo(controller, kind.Things[i], local) <= station.Range) { found.Add(station.Id); break; }
        }
        return found;
    }
    public List<PNContainerKey> ChestsNear(EveWorldContext world, Vector3 at)
    {
        var found = new List<PNContainerKey>(); var controller = PNGridWorldController.Find(world); if (controller == null) return found;
        var local = Local(controller, at);
        var near = new List<PNPlacedObject>();
        foreach (var kind in controller.Placements.Kinds)
        {
            if (!PNItemUseService.IsChest(kind.Definition)) continue;
            for (int i = 0; i < kind.Things.Count; i++) if (DistanceTo(controller, kind.Things[i], local) <= PNRecipeLimits.DefaultRange) near.Add(kind.Things[i]);
        }
        near.Sort((a, b) => a.Id.CompareTo(b.Id));
        foreach (var placed in near) if (placed.EffectiveKey != null) found.Add(PNItemUseService.ChestKeyOf(placed, world));
        return found;
    }
    // How far the work of a process station is (0 to 1), or null when it works on nothing. The host reads its own works; a client reads the block and moves the bar on with the host's clock.
    public float? Progress(EveWorldContext world, string worldKey)
    {
        if (world == null || worldKey == null) return null;
        if (enabled.TryGetValue(world.InstanceId, out var entry)) return entry.Works.TryGetValue(worldKey, out var w) ? (float)Math.Min(1, w.Done / w.Length) : (float?)null;
        if (!blocks.TryGetValue(world, out var block) || !block.Seen.TryGetValue(worldKey, out var seen)) return null;
        return (float)Math.Max(0, Math.Min(1, (seen.Done + Math.Max(0, HostNow() - seen.At)) / seen.Length));
    }
    private double HostNow()
    {
        try { var sample = PNTimeService.For(Session).Sample(); if (sample.Ready) return sample.Host; } catch (InvalidOperationException) { }
        return Time.unscaledTimeAsDouble;
    }

    // ---- crafting (host) ----
    public string Craft(long owner, EveId recipeId, int count)
    {
        var said = TryCraft(owner, recipeId, count);
        if (said != null) { LastRefusal = PNRefusalCodes.Of(said); PNRefusals.Report(Session, owner, PNRefusals.CraftSource, LastRefusal); return LastRefusal; }
        return null;
    }
    private string TryCraft(long owner, EveId recipeId, int count)
    {
        if (containers.World == null) return PNRefusalCodes.NotHost;
        if (count < 1 || count > PNRecipeLimits.MaxBatch) return PNRefusalCodes.Count;
        var world = containers.WorldOf(owner); string person = PNPlayerDirectories.Current.PlayerIdOf(owner);
        if (world == null || person == null || !enabled.ContainsKey(world.InstanceId)) return PNRefusalCodes.NotHere;
        var body = Session.Entities.Snapshot(world).FirstOrDefault(x => x != null && x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);
        var stat = body == null ? null : body.GetComponent<PNStat>();
        if (stat == null || stat.IsDead) return PNRefusalCodes.NoPlayer;
        if (PNControlLayoutService.Of(Session)?.AllowsItems(body) == false) return PNRefusalCodes.HandsBusy;
        var book = PNRecipeBook.Of(Session.Registry);
        if (!book.TryGet(recipeId, out var recipe)) return PNRefusalCodes.UnknownRecipe;
        var station = book.StationOf(recipe);
        if (recipe.Station.HasValue && station == null) return PNRefusalCodes.UnknownStation;
        if (station != null && station.Mode != PNStationMode.Instant) return PNRefusalCodes.InStation;
        if (station != null && !StationsNear(world, body.transform.position).Contains(station.Id)) return PNRefusalCodes.StationFar;
        var bag = PNContainerService.BagOf(person, world);
        if (!containers.World.TryGet(bag, out var bagContainer)) return PNRefusalCodes.NoBag;
        var sources = new List<PNContainer> { bagContainer };
        foreach (var key in ChestsNear(world, body.transform.position)) if (containers.World.TryGet(key, out var chest)) sources.Add(chest);
        int times = PNCraft.Possible(Session.Registry, recipe, sources, count);
        if (times < 1) return PNRefusalCodes.MissingIngredients;
        PNItemTransaction plan = null;
        for (; times > 0 && plan == null; ) { plan = PNCraft.Plan(Session.Registry, recipe, times, sources, bag); if (plan == null) times--; }
        if (plan == null) return PNRefusalCodes.TooManyStacks;
        var result = containers.World.Apply(plan);
        if (!result.Ok) return PNRefusalCodes.Of(result.Refusal);
        Crafted += times;
        return null;
    }

    // ---- opening a process station (its interaction) ----
    public bool OpenStation(EveWorldContext world, long owner, string worldKey)
    {
        if (containers.World == null || world == null || !enabled.ContainsKey(world.InstanceId)) return false;
        var placed = PNGridWorldController.Find(world)?.Placements.ByKey(worldKey); if (placed == null) return false;
        // A process station (the furnace) or a hold station (the socket station, IT8).
        var station = StationOf(placed); if (station == null || !station.Container.HasValue) return false;
        return PNItemUseService.Of(Session)?.OpenAt(world, owner, placed, StationKeyOf(placed, station, world)) == true;
    }

    // ---- the sweep ----
    public void Tick(float delta)
    {
        if (!Session.HasAuthority || containers.World == null) return;
        sinceOpened += Time.unscaledDeltaTime;
        if (sinceOpened >= .1f) { sinceOpened = 0; if (containers.Revision != openedRevision) { openedRevision = containers.Revision; openedBlock.Dirty(); } }
        sinceSweep += delta;
        if (sinceSweep < .1f) return;
        float passed = sinceSweep; sinceSweep = 0f;
        var present = new HashSet<long>();
        foreach (var entry in enabled.Values.ToList())
        {
            Near(entry.World, present);
            // A world that is not running (paused, on its way out) does not smelt.
            if (entry.World.State == EveWorldState.Ready) Process(entry, passed);
        }
        containers.KeepNear(present);
    }

    private void Near(EveWorldContext world, HashSet<long> present)
    {
        foreach (var body in Session.Entities.Snapshot(world).Where(x => x != null && x.IsReady && PNEntityRoles.IsPlayer(x)))
        {
            long owner = body.LoadContext.Identity.OwnerId; present.Add(owner);
            containers.SetNear(owner, ChestsNear(world, body.transform.position).Where(k => containers.World.TryGet(k, out _)).ToList());
        }
    }

    private void Process(Enabled entry, float passed)
    {
        var world = entry.World; var controller = PNGridWorldController.Find(world); if (controller == null) return;
        var book = PNRecipeBook.Of(Session.Registry); var catalog = PNItemCatalog.Of(Session.Registry);
        bool changed = false; var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var placed in controller.Placements.Of(d => StationOf(d)?.Container.HasValue == true))
        {
            var station = StationOf(placed); if (placed.EffectiveKey == null) continue;
            string worldKey = placed.EffectiveKey; var key = StationKeyOf(placed, station, world);
            if (!containers.World.TryGet(key, out var c)) c = containers.OpenIn(key, world);
            var interactable = controller.InteractableOf(placed.Id);
            if (interactable != null && interactable.IsBound && !interactable.Available) interactable.SetAvailable(true);
            // A hold station makes nothing by itself.
            if (station.Mode != PNStationMode.Process) continue;
            var input = c[0];
            var recipe = PNItemCopies.IsPlain(input) ? book.ProcessFor(station.Id, input.Item) : null;
            if (recipe == null || input.Count < recipe.Inputs[0].Count || !Fits(c, recipe, catalog))
            {
                if (entry.Works.Remove(worldKey)) changed = true;
                continue;
            }
            seen.Add(worldKey);
            if (!entry.Works.TryGetValue(worldKey, out var work) || work.Recipe != recipe.Id)
            {
                double done = 0;
                if (restored.TryGetValue(world.InstanceId, out var kept) && kept.TryGetValue(worldKey, out var was)) { if (was.Recipe == recipe.Id) done = Math.Min(was.Done, recipe.Time); kept.Remove(worldKey); }
                entry.Works[worldKey] = work = new Work { Recipe = recipe.Id, Done = done, Length = recipe.Time, At = HostNow() };
                changed = true;
            }
            work.Done += passed;
            if (work.Done < work.Length) continue;
            var output = recipe.Outputs[0];
            var r = containers.World.Apply(new PNItemTransaction(new PNItemRemove(key, 0, recipe.Inputs[0].Count, input.Item), new PNItemAdd(key, PNItems.Create(Session.Registry, catalog.Get(output.Item).Identity, output.Count), 1)));
            if (r.Ok) Smelted++;
            // The next item starts from nothing (a refused one tries again from the start).
            work.Done = 0; work.At = HostNow(); changed = true;
        }
        foreach (var gone in entry.Works.Keys.Where(k => !seen.Contains(k)).ToList()) { entry.Works.Remove(gone); changed = true; }
        if (changed) { entry.Signature++; BlockOf(world)?.Dirty(); }
    }
    // The out slot takes what the recipe makes.
    private static bool Fits(PNContainer c, PNRecipeDefinition recipe, PNItemCatalog catalog)
    {
        if (c.Count < 2 || !catalog.TryGet(recipe.Outputs[0].Item, out var entry)) return false;
        var there = c[1];
        if (!c.Type.Accepts(1, entry)) return false;
        if (there == null) return recipe.Outputs[0].Count <= c.Type.StackLimit(1, entry);
        return there.Item == entry.Identity && PNItemCopies.IsPlain(there) && there.Count + recipe.Outputs[0].Count <= c.Type.StackLimit(1, entry);
    }

    // A broken station leaves what it held on the ground.
    private void Spill(Enabled entry, PNPlacedObject placed)
    {
        var station = StationOf(placed);
        if (station == null || !station.Container.HasValue || placed.EffectiveKey == null || containers.World == null) return;
        var world = entry.World; var key = StationKeyOf(placed, station, world);
        if (entry.Works.Remove(placed.EffectiveKey)) { entry.Signature++; BlockOf(world)?.Dirty(); }
        if (!containers.World.TryGet(key, out var held)) return;
        var drops = PNDropService.Of(Session); var controller = PNGridWorldController.Find(world); float cell = controller?.Data.CellSize ?? 1f;
        var at = (controller != null ? controller.Host.transform.position : Vector3.zero) + new Vector3((placed.X + placed.CellsX * .5f) * cell, 0, (placed.Z + placed.CellsZ * .5f) * cell);
        for (int i = 0; i < held.Count; i++)
        {
            var stack = held[i]; if (stack == null) continue;
            if (drops == null || !drops.Spawn(world, stack, at)) return;   // nowhere to put it: keep the container
            containers.World.Apply(new PNItemTransaction(new PNItemRemove(key, i, stack.Count)));
        }
        containers.Discard(key);
    }

    // ---- the save section of a grid world ----
    string IPNGridSaveSection.Name => Section;
    long IPNGridSaveSection.Signature(EveWorldContext world)
    {
        if (!enabled.TryGetValue(world.InstanceId, out var entry)) return 0;
        // Every whole second of work changes the save too, so a save keeps the progress to the second.
        long seconds = 0; foreach (var w in entry.Works.Values) seconds += (long)w.Done;
        return entry.Signature * 7919 + seconds;
    }
    JObject IPNGridSaveSection.Write(EveWorldContext world)
    {
        if (!enabled.TryGetValue(world.InstanceId, out var entry)) return null;
        var works = new JObject();
        foreach (var pair in entry.Works.OrderBy(x => x.Key, StringComparer.Ordinal).Take(PNContainerLimits.MaxSlots))
            works[pair.Key] = new JObject { ["recipe"] = pair.Value.Recipe.ToString(), ["done"] = Math.Round(pair.Value.Done, 3) };
        if (restored.TryGetValue(world.InstanceId, out var kept))
            foreach (var pair in kept) if (works[pair.Key] == null) works[pair.Key] = new JObject { ["recipe"] = pair.Value.Recipe.ToString(), ["done"] = Math.Round(pair.Value.Done, 3) };
        return works.Count == 0 ? null : new JObject { ["works"] = works };
    }
    void IPNGridSaveSection.Read(EveWorldContext world, JObject data)
    {
        var kept = new Dictionary<string, (EveId, double)>(StringComparer.Ordinal);
        if (data?["works"] is JObject works)
            foreach (var p in works.Properties())
            {
                // A save of another version may name a recipe this game does not have: that progress is let go.
                if (!(p.Value is JObject w) || w["recipe"]?.Type != JTokenType.String || !EveId.TryParse((string)w["recipe"], out var recipe)) continue;
                if (w["done"] == null || w["done"].Type != JTokenType.Float && w["done"].Type != JTokenType.Integer) continue;
                double done = w["done"].Value<double>(); if (double.IsNaN(done) || double.IsInfinity(done) || done < 0) continue;
                if (p.Name.Length > PNContainerLimits.MaxOwnerChars) continue;
                kept[p.Name] = (recipe, Math.Min(done, PNRecipeLimits.MaxTime));
            }
        restored[world.InstanceId] = kept;
    }

    private static double Finite(JToken token)
    {
        if (token == null || token.Type != JTokenType.Float && token.Type != JTokenType.Integer) throw new FormatException("A number is expected.");
        double value = token.Value<double>(); if (double.IsNaN(value) || double.IsInfinity(value)) throw new FormatException("A finite number is expected.");
        return value;
    }
}

public sealed class PNCraftCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNCraftService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["recipe"]?.Type != JTokenType.String || !EveId.TryParse((string)p["recipe"], out var recipe)) return;
        long count = p["count"] == null ? 1 : p["count"].Type == JTokenType.Integer ? (long)p["count"] : 0;
        if (count < 1 || count > PNRecipeLimits.MaxBatch) return;
        service.Craft(context.SenderOwnerId, recipe, (int)count);
    }
}
#endif
