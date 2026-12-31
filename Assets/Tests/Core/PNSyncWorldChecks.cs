#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

// Native checks for the world side of the sync layer and the roguelite frame (Docs/NetworkStatePlan.md N1-N2, Docs/RogueliteFramePlan.md F0/F2): the real base content loads with the
// roguelite definitions and their worlds, authored world objects are registered per world instance and per content slot, a world that repeats or misspells a key refuses to load,
// unloading a world forgets its objects and blocks, and spawn groups pick the same places for the same seed. Run: PNSyncWorldChecks.Run().
public sealed class PNSyncFixtureProvider : IPNWorldProvider
{
    public enum Variant { Good, DuplicateKey, BadKey, DuplicateGroup }
    private readonly Variant variant;
    public PNSyncFixtureProvider(Variant variant) { this.variant = variant; }
    private static void SetKey(PNWorldObject item, string key) { typeof(PNWorldObject).GetField("key", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(item, key); }
    private static void AddObject(GameObject root, string key)
    {
        var go = new GameObject("object " + key); go.transform.SetParent(root.transform);
        SetKey(go.AddComponent<PNWorldObject>(), key);
    }
    private static void AddGroup(GameObject root, string key, float radius)
    {
        var go = new GameObject("group " + key); go.transform.SetParent(root.transform); go.transform.position = new Vector3(10, 0, 5);
        go.AddComponent<PNRoomSpawnGroup>().Configure(key, PNRoomSpawnGroup.Shape.Circle, null, radius);
    }
    public IEnumerator Load(PNWorldBuildContext context)
    {
        for (int slot = 0; slot < 2; slot++)
        {
            var root = new GameObject("Sync fixture " + slot); SceneManager.MoveGameObjectToScene(root, context.PhysicsScene);
            context.Own(() => { if (root != null) UnityEngine.Object.DestroyImmediate(root); });
            // the same keys in the two slots are fine: a key is unique inside its content slot
            AddObject(root, "a"); AddObject(root, variant == Variant.DuplicateKey && slot == 0 ? "a" : variant == Variant.BadKey && slot == 0 ? "Bad Key" : "b");
            if (slot == 0) { AddGroup(root, "north", 3f); if (variant == Variant.DuplicateGroup) AddGroup(root, "north", 2f); }
            context.AddSlot("chunk-" + slot, context.PhysicsScene, new[] { root });
            yield return null;
        }
    }
}

public sealed class PNSyncFixtureModule : EveIContentModule
{
    public static readonly EveId State = EveId.Parse("fixture:sync_state");
    public void RegisterTest(EveRegistryHub hub) { }
    public void Register(EveRegistryHub hub)
    {
        var worlds = hub.GetOrCreate<PNWorldDefinition>();
        worlds.Register(new PNWorldDefinition(EveId.Parse("fixture:sync_good"), new string('a', 64), typeof(PNSyncFixtureProvider), () => new PNSyncFixtureProvider(PNSyncFixtureProvider.Variant.Good)));
        worlds.Register(new PNWorldDefinition(EveId.Parse("fixture:sync_dup_key"), new string('b', 64), typeof(PNSyncFixtureProvider), () => new PNSyncFixtureProvider(PNSyncFixtureProvider.Variant.DuplicateKey)));
        worlds.Register(new PNWorldDefinition(EveId.Parse("fixture:sync_bad_key"), new string('c', 64), typeof(PNSyncFixtureProvider), () => new PNSyncFixtureProvider(PNSyncFixtureProvider.Variant.BadKey)));
        worlds.Register(new PNWorldDefinition(EveId.Parse("fixture:sync_dup_group"), new string('d', 64), typeof(PNSyncFixtureProvider), () => new PNSyncFixtureProvider(PNSyncFixtureProvider.Variant.DuplicateGroup)));
        hub.SyncStates().Register(new PNSyncStateDefinition(State, 1, 256, PNSyncTargets.WorldObject));
    }
}

public static class PNSyncWorldChecks
{
    private sealed class Source : IPNSyncStateSource { public EveId StateId => PNSyncFixtureModule.State; public JToken Value = new JObject(); public JToken Capture() => Value.DeepClone(); }
    private sealed class Sink : IPNSyncStateSink { public EveId StateId => PNSyncFixtureModule.State; public readonly List<ulong> Revisions = new List<ulong>(); public void Apply(JToken value, ulong revision) { Revisions.Add(revision); } }

    public static string Run()
    {
        var rows = new List<string>(); void Check(bool value, string label) { if (!value) throw new Exception(label); rows.Add("PASS " + label); }
        void Reject(Action action, string label) { bool rejected = false; try { action(); } catch (Exception) { rejected = true; } Check(rejected, label); }
        var baseDocs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
        var modules = new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNSyncFixtureModule() };
        var hub = new EveContentBootstrap().Build(modules, baseDocs);

        // ---- the real base content: the frame's sample run, its rooms, and the map world they name ----
        var run = hub.RogueliteRuns().Get(EveId.Parse("project_n:standard_run"));
        Check(run.Floors.Count == 3 && run.Floors.All(f => hub.RogueliteFloors().Get(f).Rooms.Count >= 1) && hub.RogueliteFloors().Get(run.Floors[1]).Choices == 2, "the base content carries the sample run with three floors, the second one offering two gates");
        // Roguelite Buff of the base content (Docs/RogueBuffPlan.md R4): the run has the rogue block, combat rooms offer items, two sample constellations of stats only
        var rogue = PNRogueCatalog.Build(hub);
        Check(run.Rogue != null && run.Rogue.Offer == 3 && run.Rogue.EmptyOfferShards == 20 && run.Rogue.ShopStock == 4 && run.Rogue.RerollBase == 20 && run.Rogue.RerollStep == 10 && run.Rogue.SellRatio == 0.5 && run.Rogue.ExchangeRatio == 0.5, "the sample run carries the numbers of its Roguelite Buff");
        Check(rogue.Constellations.Count == 2 && hub.RogueLodestars().Snapshot().Count == 4 && hub.RogueSparks().Snapshot().Count == 7 && rogue.Items.All(x => x.FactoryId == PNRogueBuiltIn.StatsOnly && x.Modifiers.Count > 0), "the base content has two constellations of stats-only items (4 Lodestars, 7 Sparks; the two forbidden ones are test content)");
        Check(PNRogueOffer.Eligible(rogue, new PNRogueSet(rogue, new List<string>()), a => a == PNRogueAvailability.Default).Count == 10 && rogue.Items.Count(x => x.Availability == PNRogueAvailability.Forbidden) == 0, "ten of them may be offered at the start: the Spark that needs a Lodestar stays out");
        Check(hub.RogueliteRooms().Get(EveId.Parse("project_n:room_star_combat_a")).Reward.Rogue && hub.RogueliteRooms().Get(EveId.Parse("project_n:room_star_combat_b")).Reward.Rogue && !hub.RogueliteRooms().Get(EveId.Parse("project_n:room_star_boss")).Reward.Rogue && !hub.RogueliteRooms().Get(EveId.Parse("project_n:room_rest")).Reward.Rogue, "the combat rooms offer items, the others do not");
        var rooms = hub.RogueliteRooms().Snapshot().Values.Where(x => x.Id.Namespace == "project_n").ToArray();
        Check(rooms.Length == 14 && rooms.All(x => hub.Get<PNWorldDefinition>().TryGet(x.World, out _)), "its fourteen rooms (five of the sample run, nine of the Star Trial) are played on registered map worlds");
        var worldOf = rooms.ToDictionary(x => x.Id.ToString(), x => x.World.ToString());
        Check(rooms.Where(x => !x.Id.ToString().Contains("room_trial_")).All(x => x.World == EveId.Parse("project_n:map_star_room_01")) && worldOf["project_n:room_trial_shop"] == "project_n:map_trial_shop" && worldOf["project_n:room_trial_boss"] == "project_n:map_trial_boss" && rooms.Where(x => x.Kind == PNRoomKind.Combat && x.Id.ToString().Contains("room_trial_")).All(x => x.World == EveId.Parse("project_n:map_trial_arena")), "the sample run stays on the star room map; the Star Trial has its own arena, shop room and boss arena");
        var trial = hub.RogueliteRuns().Get(EveId.Parse("project_n:star_trial_run"));
        Check(trial.Floors.Count == 5 && trial.Floors.Take(3).All(f => hub.RogueliteFloors().Get(f).Choices == 1 && hub.RogueliteFloors().Get(f).Rooms.Count == 2) && hub.RogueliteFloors().Get(trial.Floors[3]).Choices == 2 && hub.RogueliteFloors().Get(trial.Floors[3]).Rooms.Any(r => hub.RogueliteRooms().Get(r.Room).Kind == PNRoomKind.Shop) && hub.RogueliteRooms().Get(hub.RogueliteFloors().Get(trial.Floors[4]).Rooms[0].Room).Kind == PNRoomKind.Boss, "the Star Trial run has five floors: three combat floors of two rooms, a shop-or-fight floor, then the boss");
        {
            // The planner walks the Star Trial from 200 seeds: one gate on floors 1-3, two on floor 4 (a shop and a fight are both reachable), the boss at the end; every wave names a spawn group the map has.
            var planner = new PNRunPlanner(trial, id => hub.RogueliteFloors().Get(id)); int shops = 0, fights = 0, bosses = 0; bool gates = true;
            for (ulong seed = 1; seed <= 200; seed++)
            {
                var walk = planner.Begin(Guid.NewGuid(), seed, new[] { new KeyValuePair<long, EveId>(0, EveId.Parse("project_n:eve")) }); int length = 1;
                while (!planner.IsLastRoom(walk))
                {
                    var options = planner.PrepareExits(walk); gates &= options.Count == (walk.Floor == 2 ? 2 : 1);
                    int index = (int)(seed % (ulong)options.Count);
                    if (walk.Floor == 2) { if (hub.RogueliteRooms().Get(options[index]).Kind == PNRoomKind.Shop) shops++; else fights++; }
                    planner.Choose(walk, index); length++;
                }
                if (length == 5 && hub.RogueliteRooms().Get(walk.Room).Kind == PNRoomKind.Boss) bosses++;
            }
            Check(gates && bosses == 200 && shops > 0 && fights > 0, "200 seeds walk the Star Trial: right gate counts, a shop and a fight both reachable on floor 4 (" + shops + "/" + fights + "), the boss at the end");
            var groups = new HashSet<string> { "north", "south", "center" };
            Check(hub.RogueliteRooms().Snapshot().Values.Where(x => x.Id.Namespace == "project_n").SelectMany(x => x.Waves).SelectMany(w => w.Spawns).All(s => groups.Contains(s.Group)), "every wave of the base rooms names a spawn group the room map has");
        }
        var mapDefinition = hub.Get<PNWorldDefinition>().Get(EveId.Parse("project_n:map_star_room_01"));
        Check(mapDefinition.Policy.Empty == PNEmptyWorldPolicy.Continue && hub.Get<PNWorldDefinition>().Get(EveId.Parse("base:map_star_room_01")) == mapDefinition, "the map world is not discarded when empty (a new room is empty until the team arrives) and has its base: alias");
        var unknownWorld = new JObject { ["schemaVersion"] = 1, ["extensions"] = new JObject { ["project_n"] = new JObject { ["rogueliteRooms"] = new JArray(new JObject {
            ["id"] = "test:orphan", ["kind"] = "rest", ["world"] = "test:no_such_map", ["start"] = new JObject { ["mode"] = "none" }, ["clear"] = "none" }) } } };
        Reject(() => new EveContentBootstrap().Build(modules, baseDocs.Concat(new[] { new EveContentDocument("orphan", unknownWorld.ToString(), "test", dependencies: new[] { "project_n" }) }).ToArray()), "a room on a world nobody registered is refused when the content loads");
        // A point the room names must be in its map (a grid map's meta), before anybody plays it.
        EveContentDocument OnStarMap(string id, JObject gate, JArray things) => new EveContentDocument(id, new JObject { ["schemaVersion"] = 1, ["extensions"] = new JObject { ["project_n"] = new JObject { ["rogueliteRooms"] = new JArray(new JObject {
            ["id"] = "test:" + id, ["kind"] = "rest", ["world"] = "project_n:map_star_room_01", ["start"] = new JObject { ["mode"] = "none" }, ["clear"] = "none", ["gate"] = gate, ["things"] = things }) } } }.ToString(), "test", dependencies: new[] { "project_n" });
        EveRegistryHub WithRoom(string gateAt, string thingAt, string placeable = "project_n:placeable_fountain") => new EveContentBootstrap().Build(modules, baseDocs.Concat(new[] { OnStarMap("pointed", new JObject { ["at"] = gateAt }, new JArray(new JObject { ["placeable"] = placeable, ["at"] = thingAt })) }).ToArray());
        Check(WithRoom("gates", "fountain").RogueliteRooms().Get(EveId.Parse("test:pointed")).Things.Count == 1, "a room whose points are in its map loads");
        Reject(() => WithRoom("nowhere", "fountain"), "a gate at a point the map does not have is refused when the content loads"); Reject(() => WithRoom("gates", "nowhere"), "and so is a thing at one"); Reject(() => WithRoom("gates", "fountain", "project_n:rest_heal"), "a thing that is no placeable is refused too");

        // ---- worlds, objects, blocks ----
        EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, baseDocs, "fixture:sync"));
        var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
        var sync = new PNSyncService(session.Registry, true, 0, session); var binder = new PNSyncWorldBinder(worlds, sync);
        void Pump(Func<bool> ready) { for (int i = 0; i < 2000 && !ready(); i++) scheduler.AdvanceFrame(); if (!ready()) throw new Exception("Sync fixture did not drain."); }
        try
        {
            var first = worlds.Create(EveId.Parse("fixture:sync_good")); Pump(() => first.CanExecute);
            var a0 = PNSyncTarget.ForWorldObject(first.InstanceId, first.Incarnation, "chunk-0", "a"); var a1 = PNSyncTarget.ForWorldObject(first.InstanceId, first.Incarnation, "chunk-1", "a");
            object o0 = null, o1 = null;
            Check(sync.ObjectCount == 4 && sync.TryGetObject(a0, out o0) && sync.TryGetObject(a1, out o1) && !ReferenceEquals(o0, o1) && ((PNWorldObject)o0).IsBound && ((PNWorldObject)o0).Target == a0, "a ready world registers its objects, the same key once per content slot");
            Check(!sync.TryGetObject(PNSyncTarget.ForWorldObject(first.InstanceId, first.Incarnation, "chunk-0", "zzz"), out _) && !sync.TryGetObject(PNSyncTarget.ForWorldObject(first.InstanceId, first.Incarnation + 1, "chunk-0", "a"), out _), "another key or another incarnation names nothing");

            var source = new Source(); var sink = new Sink();
            using (sync.RegisterSource(a0, source)) using (sync.RegisterSink(a0, sink))
            {
                source.Value = new JObject { ["open"] = true }; sync.MarkDirty(a0, PNSyncFixtureModule.State);
                Check(sync.Flush() == 1 && sink.Revisions.SequenceEqual(new ulong[] { 1 }), "a block on a world object reaches its reader");
            }

            var second = worlds.Create(EveId.Parse("fixture:sync_good")); Pump(() => second.CanExecute);
            var b0 = PNSyncTarget.ForWorldObject(second.InstanceId, second.Incarnation, "chunk-0", "a");
            Check(sync.ObjectCount == 8 && b0 != a0 && sync.TryGetObject(b0, out var other) && !ReferenceEquals(other, o0), "two worlds built from one map keep their objects apart");
            using (sync.RegisterSource(b0, new Source())) { sync.MarkDirty(b0, PNSyncFixtureModule.State); sync.Flush(); Check(sync.TryGetLatest(b0, PNSyncFixtureModule.State, out var rb, out var vb) && sync.TryGetLatest(a0, PNSyncFixtureModule.State, out var ra, out var va) && rb == 1 && ra == 1 && va["open"] != null && vb["open"] == null, "each world has its own value of the block"); }

            var kept = new Source(); sync.RegisterSource(a1, kept);
            Pump(() => worlds.Unload(first));
            Check(sync.ObjectCount == 4 && !sync.TryGetObject(a0, out _) && sync.TryGetObject(b0, out _) && !((PNWorldObject)o0).IsBound, "unloading a world forgets its objects and unbinds them");
            Check(!sync.TryGetLatest(a0, PNSyncFixtureModule.State, out _, out _) && sync.TryGetLatest(b0, PNSyncFixtureModule.State, out _, out _), "and its blocks, while the other world keeps its own");
            Reject(() => sync.MarkDirty(a1, PNSyncFixtureModule.State), "a writer of an unloaded world is gone");

            // ---- worlds that must refuse to load ----
            int objectsBefore = sync.ObjectCount;
            foreach (var bad in new[] { ("fixture:sync_dup_key", "a world that repeats a key in one slot"), ("fixture:sync_bad_key", "a world with a misspelled key"), ("fixture:sync_dup_group", "a world that repeats a spawn group") })
            {
                var failing = worlds.Create(EveId.Parse(bad.Item1)); Pump(() => failing.State == EveWorldState.Failed);
                Check(failing.Failure != null && sync.ObjectCount == objectsBefore, bad.Item2 + " fails to load and registers nothing");
                Pump(() => worlds.Unload(failing));
            }

            // ---- spawn groups ----
            var holder = new GameObject("groups"); holder.transform.position = new Vector3(2, 0.5f, -3);
            var circle = holder.AddComponent<PNRoomSpawnGroup>(); circle.Configure("round", PNRoomSpawnGroup.Shape.Circle, null, 4f);
            var one = new PNRunRandom(77); var two = new PNRunRandom(77); bool same = true, inside = true;
            for (int i = 0; i < 200; i++)
            {
                var p = circle.Pick(one); var q = circle.Pick(two);
                same &= p == q; inside &= new Vector2(p.x - 2, p.z + 3).magnitude <= 4.0001f && Mathf.Approximately(p.y, 0.5f);
            }
            Check(same && inside, "a circle group puts the same seed in the same places, all inside the disc at the group's height");
            var pointsHolder = new GameObject("points"); var p1 = new GameObject("p1").transform; var p2 = new GameObject("p2").transform; p1.position = new Vector3(1, 0, 1); p2.position = new Vector3(-1, 0, -1);
            var points = pointsHolder.AddComponent<PNRoomSpawnGroup>(); points.Configure("pair", PNRoomSpawnGroup.Shape.Points, new[] { p1, p2 }, 1f);
            var rng = new PNRunRandom(3); int hits1 = 0; for (int i = 0; i < 400; i++) if (points.Pick(rng) == p1.position) hits1++;
            Check(hits1 > 140 && hits1 < 260, "a points group picks each point about half of the time");
            var tempA = new GameObject("tempA"); var tempB = new GameObject("tempB");
            Reject(() => tempA.AddComponent<PNRoomSpawnGroup>().Configure("empty", PNRoomSpawnGroup.Shape.Points, new Transform[0], 1f), "a points group without points is refused");
            Reject(() => tempB.AddComponent<PNRoomSpawnGroup>().Configure("huge", PNRoomSpawnGroup.Shape.Circle, null, 51f), "a disc wider than 50 m is refused");
            UnityEngine.Object.DestroyImmediate(tempA); UnityEngine.Object.DestroyImmediate(tempB);
            UnityEngine.Object.DestroyImmediate(holder); UnityEngine.Object.DestroyImmediate(pointsHolder); UnityEngine.Object.DestroyImmediate(p1.gameObject); UnityEngine.Object.DestroyImmediate(p2.gameObject);

            Pump(() => worlds.Unload(second));
            Check(sync.ObjectCount == 0, "after every world is gone no object is left");
        }
        finally { binder.Dispose(); sync.Dispose(); EveRegistrySession.End(); }
        return "PASS " + rows.Count + " native sync world and roguelite content cases\n" + string.Join("\n", rows);
    }
}
#endif
