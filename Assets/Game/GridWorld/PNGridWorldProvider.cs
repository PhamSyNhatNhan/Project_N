#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The world provider of the grid worlds (Docs/SandboxPlan.md, step G1). It builds the cells from a descriptor (size, cell size, a built-in map, a seed), makes the chunk objects, hands the cells and the navigation
//     source to the build context and adds ONE slot, `main`, whose root is the grid host. It is portable: the descriptor is what a save would keep. A world definition only differs by its default descriptor; a restored world
//     brings its own through the build context.
// VI: Provider của world lưới: dựng ô từ descriptor, tạo các đối tượng mảnh, đưa ô và nguồn điều hướng cho build context, thêm một slot `main`. Portable: descriptor là thứ một bản lưu sẽ giữ.
public sealed class PNGridWorldProvider : IPNWorldProvider, IPNPortableWorldProvider
{
    public static int WholeWorldChunks = PNFloorHolds.WholeWorldChunks;   // a check sets it to measure a large world built whole against one built around its players
    private readonly PNGridWorldDescriptor defaultDescriptor;
    private PNGridWorldDescriptor used;
    public PNGridWorldDescriptor DefaultDescriptor => defaultDescriptor;

    public PNGridWorldProvider(PNGridWorldDescriptor defaultDescriptor)
    { this.defaultDescriptor = defaultDescriptor ?? throw new ArgumentNullException(nameof(defaultDescriptor)); }

    public JToken CaptureLoadDescriptor(PNWorldBuildContext context) => (used ?? defaultDescriptor).ToJson();

    public void ValidateLoadDescriptor(JToken descriptor)
    {
        var parsed = PNGridWorldDescriptor.Parse(descriptor);
        // PL9a: maps live in the session's registry; outside a session (nothing to ask) only the shape is checked here, and Load checks the map.
        var hub = EveRegistrySession.Context?.Registry;
        if (hub != null && !PNGridTestMaps.Knows(parsed.Map) && PNGridMaps.Find(hub, parsed.Map) == null) throw new FormatException("Unknown grid map: " + parsed.Map);
    }

    private const int RestoreMilliseconds = 8;
    private static long Share => System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * RestoreMilliseconds / 1000;

    public IEnumerator Load(PNWorldBuildContext context)
    {
        // A client's world is a replica (Docs/SandboxPlan.md G8): it never generates or restores the ground. It builds an empty world of the shape the host offered and receives the chunks the host chooses for it.
        bool replica = !context.World.Session.HasAuthority;
        PNGridChunkInbox inbox = null;
        PNGridWorldDescriptor descriptor;
        if (replica)
        {
            inbox = PNGridChunkInboxes.Find(context.World.Session, context.World.InstanceId) ?? throw new InvalidOperationException("The host offered this grid world without a descriptor.");
            descriptor = inbox.Shape;
        }
        else if (context.LoadDescriptor != null) { ValidateLoadDescriptor(context.LoadDescriptor); descriptor = PNGridWorldDescriptor.Parse(context.LoadDescriptor); }
        else descriptor = defaultDescriptor;
        // PL9: a creator's seed (a run's room) gives this world its own seed; a load descriptor (a saved or travelling world) already holds the seed it was made with.
        if (!replica && context.LoadDescriptor == null && context.CreatorSeed.HasValue) descriptor = descriptor.WithSeed(unchecked((long)PNGridRandom.Mix(unchecked((ulong)descriptor.Seed) ^ context.CreatorSeed.Value)));
        // A restored world carries a one-time token; the save it names is taken out of the staging area now, and the world is filled from it instead of from its map (Docs/SandboxPlan.md G7).
        PNGridWorldSnapshot restored = null;
        if (descriptor.Restore != null)
        {
            restored = PNGridRestoreStaging.Take(descriptor.Restore) ?? throw new InvalidOperationException("The save this world should be restored from is no longer waiting.");
            if (!context.Features.Has(PNGridSaveIds.Feature)) throw new InvalidOperationException("Only a world with the feature " + PNGridSaveIds.Feature + " is restored from a save.");
        }
        descriptor = descriptor.WithoutRestore();
        // A client was asked already, before it took the offer (PNNetworkManager.AcceptGridOffer).
        if (!replica && PNGridPhoneLimits.Refuses(descriptor)) throw new InvalidOperationException(PNGridPhoneLimits.Refusal(descriptor));
        used = descriptor;

        var grounds = context.World.Session.Registry.Get<PNGroundDefinition>();
        var definitions = grounds.Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToArray();
        if (definitions.Length == 0) throw new InvalidOperationException("A grid world needs at least one registered ground type.");
        if (definitions.Length > PNGridWorldLimits.MaxPalette) throw new InvalidOperationException("More than " + PNGridWorldLimits.MaxPalette + " ground materials are registered.");
        var data = new PNGridWorldData(descriptor, definitions.Select(x => x.Id.ToString()).ToArray());
        // The shape palette (Docs/GroundSurfacePlan.md 3.4, GS1): every registered shape, the square first and the rest by id, so every machine with the same content numbers them alike. GS2 sends it with the chunks.
        var registry = context.World.Session.Registry;
        foreach (var shape in registry.GroundShapes().Snapshot().Values.Where(x => x.Id != PNGridIds.SquareShape).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal)) data.AddShape(shape.Geometry);
        var groundRules = new PNGroundRules(definitions);
        // A map made with the map tool (a file or a generated one, step G9) fills the world like a restored save does; the built-in test maps are still filled by code.
        var mapEntry = PNGridMaps.Find(registry, descriptor.Map);
        if (mapEntry == null && !PNGridTestMaps.Knows(descriptor.Map)) throw new FormatException("Unknown grid map: " + descriptor.Map);
        var mapContent = mapEntry == null ? null : PNGridMapContent.From(registry);
        // A map is made beside the frames: it is plain data (cells, things, registered steps), and a large one takes seconds. The loading screen keeps moving and a room's connections stay alive meanwhile.
        var walkable = definitions.Select(x => x.Walkable).ToArray(); var known = registry.Instances(); var stop = new CancellationTokenSource();
        context.Own(stop.Cancel);
        Task<PNGridWorldSnapshot> Make() => Task.Run(() => mapEntry.Build(descriptor, data.Palette, walkable, id => EveId.TryParse(id, out var parsedId) ? known.GetEffectiveKind<PNPlaceableDefinition>(parsedId) : null, mapContent, stop.Token));
        if (!replica && restored == null && mapEntry != null)
        {
            mapEntry.Meta?.CheckSteps(PNMapSteps.Of(registry));   // PL9: the steps after the build name registered steps with their fields (checked before anything is built)
            var made = Make(); while (!made.IsCompleted) yield return null;
            restored = made.GetAwaiter().GetResult();
        }
        var meta = replica ? mapEntry?.Meta : restored?.Meta ?? mapEntry?.Meta;
        // GS2: the map's surface weights name registered materials and their surfaces (Docs/GroundSurfacePlan.md 4.6).
        meta?.CheckSurfaces(id => definitions.FirstOrDefault(x => x.Id.ToString() == id)?.Look);
        meta?.CheckAmbience(registry);
        if (replica) { }
        else if (restored == null) PNGridTestMaps.Fill(data, descriptor.Map, descriptor.Seed);
        else
        {
            // As many chunks a frame as fit in its share of time, so a large world neither stalls a frame nor takes a frame for every few chunks that are one ground all over.
            restored.CheckAgainst(data);
            for (int next = 0; next < restored.ChunkCount;) { next = restored.ApplyChunks(data, next, restored.ChunkCount, null, Share); yield return null; }
            // Nothing else reads or writes the cells yet, so the two walks over all of them run beside the frames too.
            var filled = restored; var checking = Task.Run(() => { filled.Finish(data); return groundRules.CheckWorld(data); }); while (!checking.IsCompleted) yield return null;
            var broken = checking.GetAwaiter().GetResult();
            if (broken != null) throw new FormatException("The map or save of " + descriptor.Map + " breaks a ground material rule. " + broken);
            // PL7: every decor of the map or save names a registered decor placeable (by id, like the grounds)
            var decorKinds = context.World.Session.Registry.Instances();
            foreach (var id in data.AllDecor.Select(x => x.Definition).Distinct(StringComparer.Ordinal))
            {
                var definition = EveId.TryParse(id, out var decorId) ? decorKinds.GetEffectiveKind<PNPlaceableDefinition>(decorId) : null;
                if (definition == null || !definition.Settings.Decor) throw new FormatException("The map or save of " + descriptor.Map + " has decor " + id + ", which this game does not register as decor.");
            }
        }

        var barrierLayers = PNTerrainLayers.Assign(context.World.Session.Registry.Get<PNTerrainDefinition>().Snapshot().Values.Select(x => x.Id));
        var placeholders = definitions.Select(x => new Color32(x.Red, x.Green, x.Blue, x.Visible ? (byte)255 : (byte)0)).ToArray(); var terrains = definitions.Select(x => x.Terrain).ToArray();
        var host = PNGridWorldHost.Create(data, placeholders, terrains, barrierLayers);
        context.Own(host.Dispose);   // registered before the chunk objects exist, so a failed or cancelled load cannot leak them
        context.SetGridWorld(data, descriptor);
        PNGridNavigationSource paths = null;
        if (!replica)
        {
            var terrainTags = PNTerrainLayers.Tags(context.World.Session.Registry.Get<PNTerrainDefinition>().Snapshot().Values.Select(x => x.Id));
            context.SetNavigation(paths = new PNGridNavigationSource(data, definitions.Select(x => x.Walkable).ToArray(), 0, 0, definitions.Select(x => (byte)terrainTags[x.Terrain]).ToArray(), terrainTags));
        }

        // A small world is built whole. A larger one gets floor and pictures only around its players (PNGridFloorKeeper, WN4); what the first of them needs is built below, once the cells and the things on them are there.
        var focus = GroundFocus(data, meta);
        var keeper = data.ChunkCount > WholeWorldChunks ? PNGridFloorKeeper.Create(context.World, host, focus) : null;
        if (keeper == null) { var build = host.BuildAll(16); while (build.MoveNext()) yield return null; }
        // PL4: the pictures of every placeable look of the session (PNPlaceableLooks), under the loading cover (shared by every grid world of the session; nothing is sent).
        while (!PNPlaceableLooks.Prepare(context.World.Session.Registry, 8)) yield return null;
        // PL4c: the 3D models of every model look of the session (glTF from packs, Unity bundles of the session), the same way.
        { var bundles = PNWorldBundleService.TryResolve(context.World.Session); while (!PNPlaceableModels.Prepare(context.World.Session.Registry, bundles, 8)) yield return null; }
        // The edit gateway and the placed things (step G3); the root is also the world object `grid` that the place and break commands are sent to.
        var controller = PNGridWorldController.Create(context.World, host, definitions.Select(x => x.Walkable).ToArray());
        controller.Placements.Content = PNPlacementContent.From(context.World.Session.Registry);   // the placement rules and ground tags (Docs/PlaceablePlan.md PL1)
        controller.Placements.Dislodges = !replica;   // PL3: only the host breaks things that lost their support; a client only applies the removals it is sent
        context.Own(controller.Dispose);
        controller.Meta = meta; controller.Closures = paths?.Closures;
        controller.Editor.GroundRules = groundRules;
        // The first real edit is then as quick as the next ones. Nothing depends on it: content it cannot try out only leaves that edit slower.
        if (!replica) try { if (PNGridWorldHost.Rehearse(data, groundRules, placeholders, terrains, barrierLayers)) { controller.Pump(); controller.PushOutOfSolid(new List<PNGridRegion> { PNGridRegion.Cell(0, 0) }); } } catch (Exception error) { Debug.LogWarning("The trial edits of the ground failed: " + error); }
        controller.ItemTools = context.Features.Has(PNToolIds.Feature); if (controller.ItemTools) controller.EnableDigging(groundRules);   // TW4: on a client too (its copy of the half dug cells)
        context.SetGridPlacements(controller.Placements);
        host.gameObject.AddComponent<PNWorldObject>().Configure(PNGridCommands.ObjectKey);
        if (replica && mapEntry != null)
        {
            // A client builds the interactables of a generated map by itself: the map makes the same things with the same keys on every machine (G10a), so the world objects the host addresses are there. Only things
            // that keep the way open are taken, because the client's cells arrive later from the host.
            var made = Make(); while (!made.IsCompleted) yield return null;
            long until = Share;
            foreach (var item in made.GetAwaiter().GetResult().Placed)
            {
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= until) { yield return null; until = Share; }
                var definition = known.GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse(item.Definition));
                if (definition != null && definition.Settings.Interactable != null && !definition.Settings.BlocksPath) controller.Placements.Restore(definition, item.Id, item.X, item.Z, item.Direction, item.Health, item.Key, item.Fine, item.Style);
            }
        }
        if (restored != null)
        {
            var placeables = context.World.Session.Registry.Instances(); long until = Share;
            foreach (var item in restored.Placed)
            {
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= until) { yield return null; until = Share; }
                var definition = placeables.GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse(item.Definition)) ?? throw new FormatException("The save places " + item.Definition + ", which this game does not register.");
                controller.Placements.Restore(definition, item.Id, item.X, item.Z, item.Direction, item.Health, item.Key, item.Fine, item.Style);
            }
        }
        if (replica)
        {
            // The world is ready when the host has sent the first set (the chunks around this client's players), they are in the cells and their meshes and colliders are built (step G8).
            var receiver = PNGridChunkReceiver.Create(host.gameObject, context.World, data, inbox);
            context.Own(() => PNGridChunkInboxes.Remove(context.World.Session, context.World.InstanceId));
            while (!inbox.Ready) { receiver.Pump(); yield return null; }
            if (keeper != null && inbox.TryMiddle(out float middleX, out float middleZ)) { focus = new Vector3(middleX, 0, middleZ) * (PNGridWorldLimits.ChunkCells * data.CellSize); keeper.LookAt(focus); }
            while (host.RebuildDirty(8) > 0) yield return null;
        }
        else
        {
            // The save service (step G7) for worlds that have the feature; it stays idle until a mode configures a folder and a key.
            if (context.Features.Has(PNGridSaveIds.Feature)) context.Own(PNGridWorldSaveService.Create(context.World, context.PhysicsScene, controller, descriptor, restored).Dispose);
            // The despawn service (step G4) for worlds that have the feature; a world without it keeps every enemy.
            if (context.Features.Has(PNDespawnIds.Feature)) context.Own(PNDespawnService.Create(context.World, context.PhysicsScene).Dispose);
            // The spawner (step G9) for worlds that have the feature; it stays idle until a mode configures it.
            if (context.Features.Has(PNSpawnerIds.Feature)) context.Own(PNSpawnerService.Create(context.World, context.PhysicsScene, controller, definitions.Select(x => x.Walkable).ToArray(), descriptor.Seed).Dispose);
        }
        // Drops (Docs/ItemFoundationPlan.md IT3): the host keeps the world's list (after the save service, which hands over what the save kept); every machine draws them.
        if (context.Features.Has(PNDropIds.Feature))
        {
            var drops = PNDropService.Of(context.World.Session);
            if (!replica && drops != null)
            {
                drops.Enable(context.World, controller.Placements, context.Features.Has(PNDropIds.SavedFeature), context.Features.Has(PNDropIds.PressFeature), (ulong)descriptor.Seed);
                var world = context.World; context.Own(() => drops.Disable(world));
            }
            else if (drops != null) { var id = context.World.InstanceId; context.Own(() => drops.ForgetReplica(id)); }
            PNDropView.Attach(host.gameObject, context.World);
        }
        // Using items (Docs/ItemFoundationPlan.md IT4): the host gives the world's players a bag and equipment.
        if (!replica && context.Features.Has(PNItemUseIds.Feature) && PNItemUseService.Of(context.World.Session) is PNItemUseService itemUse)
        {
            itemUse.Enable(context.World, context.Features.Has(PNItemUseIds.BuildFeature));
            var itemWorld = context.World; context.Own(() => itemUse.Disable(itemWorld));
            // Crafting and process stations (IT7) come with item use.
            if (PNCraftService.Of(context.World.Session) is PNCraftService craft) { craft.Enable(itemWorld); context.Own(() => craft.Disable(itemWorld)); }
        }
        // Tools (Docs/ToolWorkPlan.md TW2): the host lets players work things with what they hold.
        if (!replica && context.Features.Has(PNToolIds.Feature) && PNToolWorkService.Of(context.World.Session) is PNToolWorkService tools)
        {
            tools.Enable(context.World);
            var toolWorld = context.World; context.Own(() => tools.Disable(toolWorld));
        }
        // Carrying and installing (IT6): the host gives the world's players hands and its machines a slot.
        if (!replica && context.Features.Has(PNCarryIds.Feature) && PNCarryService.Of(context.World.Session) is PNCarryService carry)
        {
            carry.Enable(context.World);
            var carryWorld = context.World; context.Own(() => carry.Disable(carryWorld));
        }
        if (keeper != null) while (!keeper.Work(8)) yield return null;
        // What shows where the map has no floor: one picture a frame, under the loading cover; every machine draws it by itself.
        if (meta?.Backdrop != null) { var backdrop = PNMapBackdropView.Create(host.transform, meta.Backdrop); while (!backdrop.Work()) yield return null; }
        // The baked ground (Docs/GroundSurfacePlan.md GS5): the looks of the registered materials (shared by the session) and the first ring of chunk pictures, under the loading cover. Every machine bakes
        // its own cells; nothing is sent. A run without a GPU (headless) keeps the placeholder colours.
        if (PNGroundView.CanBake && host.GroundMaterial != null && host.GroundMaterial.shader.name == "PN/GroundSurface")
        {
            float density = PNGroundView.Density;
            while (!PNGroundLooks.Prepare(context.World.Session.Registry, PNGroundLooks.PictureSizeFor(density), 8)) yield return null;
            // The bake shaders are in the shader warm-up (PNShaderWarmup, run by the cover): bake only after it, so the first bake does not compile them (and their pipeline states) itself.
            // The cover waits for the warm-up anyway, so this adds no time; nothing waits when nobody pumps it (no cover). The cap only guards against a stuck warm-up.
            float warmStart = Time.realtimeSinceStartup;
            while (PNShaderWarmup.Warming && Time.realtimeSinceStartup - warmStart < 20f) yield return null;
            float warmWait = Time.realtimeSinceStartup - warmStart;
            var view = PNGroundView.Create(host, PNGroundLooks.Get, density, meta?.SurfaceWeights);
            float bakeStart = Time.realtimeSinceStartup;
            var prepare = view.Prepare(focus);
            while (prepare.MoveNext()) yield return null;
            Debug.Log("Ground bake " + descriptor.Map + ": " + view.Bakes + " of " + data.ChunkCount + " chunks under the cover in " + ((Time.realtimeSinceStartup - bakeStart) * 1000).ToString("F0") + " ms (CPU submit max " +
                view.MaxBakeMs.ToString("F1") + " ms), " + view.PixelsPerMetre + " px/m, " + view.Resident + " pictures " + (view.Resident * view.BytesPerChunk >> 20) +  " MB; looks " + PNGroundLooks.Count + " in " + PNGroundLooks.LoadMilliseconds.ToString("F0") + " ms; waited " + (warmWait * 1000).ToString("F0") + " ms for the shader warm-up (done=" + PNShaderWarmup.IsDone + ")");
        }
        AddPlayerSpawn(context, data, host, meta);   // a client's copy has it too: the client side of a transfer looks the entry up in its own copy of the world
        // AddSlot wants the root to be in the scene it names as the source: the world's own physics scene.
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(host.gameObject, context.PhysicsScene);
        context.AddSlot("main", context.PhysicsScene, new[] { host.gameObject });
        host.gameObject.SetActive(true);
    }

    // The entry for players (G8b-2): a transfer or a mode puts a player into a grid world through the slot `main` and the spawn entry `player`, like any other world. One spawn point, on the free ground nearest to the middle of the
    // world; skipped when no ground collider exists yet, the default character is not registered, or no free spot is near the middle (a map with a tool-placed entry replaces this in G9).
    public const string PlayerSpawnEntry = "player", PlayerSpawnCharacter = "project_n:eve_2", PlayerSpawnSceneKey = "project_n:grid_world";
    private static void AddPlayerSpawn(PNWorldBuildContext context, PNGridWorldData data, PNGridWorldHost host, PNGridMapMeta meta)
    {
        var session = context.World.Session;
        if (!session.Registry.Characters.TryGet(EveId.Parse(PlayerSpawnCharacter), out _)) { Debug.LogWarning("Grid world: no player spawn point (character " + PlayerSpawnCharacter + " is not registered)."); return; }
        var prefab = PNEntityPrefabs.For(session, PlayerSpawnCharacter, null);
        if (prefab == null) { Debug.LogWarning("Grid world: no player spawn point (" + PlayerSpawnCharacter + " names no prefab)."); return; }
        // A map with player spawn points (G9) names its own entries; the first one is also the entry `player` when none is called that.
        var named = meta?.Spawns.Where(x => x.Kind == PNGridMapMeta.PlayerKind).ToList();
        if (named != null && named.Count > 0)
        {
            foreach (var spawn in named) MakeSpawn(host, prefab, spawn.Name, (float)spawn.CentreX * data.CellSize, (float)spawn.CentreZ * data.CellSize);
            if (!named.Any(x => x.Name == PlayerSpawnEntry)) MakeSpawn(host, prefab, PlayerSpawnEntry, (float)named[0].CentreX * data.CellSize, (float)named[0].CentreZ * data.CellSize);
            return;
        }
        if (!PNGridBodies.FindFreeSpot(data, data.Width * data.CellSize / 2f, data.Depth * data.CellSize / 2f, out float x, out float z)) { Debug.LogWarning("Grid world: no player spawn point (no free ground near the middle)."); return; }
        MakeSpawn(host, prefab, PlayerSpawnEntry, x, z);
    }

    // Where players will first look: the map's first player spawn, else the middle of the world (the default spawn is near it).
    private static Vector3 GroundFocus(PNGridWorldData data, PNGridMapMeta meta)
    {
        var spawn = meta?.Spawns.FirstOrDefault(x => x.Kind == PNGridMapMeta.PlayerKind);
        if (spawn != null) return new Vector3((float)spawn.CentreX * data.CellSize, 0, (float)spawn.CentreZ * data.CellSize);
        return new Vector3(data.Width * data.CellSize / 2f, 0, data.Depth * data.CellSize / 2f);
    }

    private static void MakeSpawn(PNGridWorldHost host, GameObject prefab, string entry, float x, float z)
    {
        var point = new GameObject("PN Player Spawn " + entry).AddComponent<PNPlayerSpawnPoint>();
        point.transform.SetParent(host.transform, false); point.transform.position = new Vector3(x, .05f, z);
        // The "ground" a spawn point names is a collider of its own (a thin trigger on the Ignore Raycast layer): the chunk colliders are replaced whenever a chunk is rebuilt, so none of them can be held.
        var box = point.gameObject.AddComponent<BoxCollider>(); box.isTrigger = true; point.gameObject.layer = 2;
        box.center = new Vector3(0, -.05f, 0); box.size = new Vector3(1f, .1f, 1f);
        point.Prefab = prefab; point.Ground = box; point.Character = PlayerSpawnCharacter; point.SceneKey = PlayerSpawnSceneKey; point.SpawnEntry = entry;
    }
}
#endif
