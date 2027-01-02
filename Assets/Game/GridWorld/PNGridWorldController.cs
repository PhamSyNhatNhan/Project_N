#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: The live side of editing a grid world (Docs/SandboxPlan.md, step G3), one per world, on the authority. It owns the edit gateway (PNGridEditor) and the placed things (PNGridPlacements), applies a limited
//     number of queued cell edits per frame, hands the regions that changed to the navigation lease (which updates its graph and tells the enemies that follow a route) and gives the chunk mesh host nothing to do:
//     the host sees the chunk versions change and rebuilds by itself. A placed thing that blocks the way is drawn by the wall mesh of its cells; one that does not block gets a small placeholder marker, kept
//     in a separate root (children added to the registered world root would be scanned by the presentation). Clients never edit: they send a command and later receive the result (step G8).
// VI: Phía chạy của việc sửa world lưới (G3), mỗi world một cái, ở authority: giữ cổng sửa ô và danh sách vật đặt, áp một số ô mỗi frame, đưa vùng đổi cho lease điều hướng; host mesh tự dựng lại theo phiên bản mảnh.
public sealed class PNGridWorldController : MonoBehaviour
{
    // The edits applied per frame: at least this many, and more while the frame's edit budget (EditBudgetMilliseconds) lasts, up to PNGridEditLimits.MaxCellsPerTickTimed (G8b).
    public const int CellsPerFrame = 512;
    public const double EditBudgetMilliseconds = 1.5;
    private static readonly Dictionary<EveWorldContext, PNGridWorldController> controllers = new Dictionary<EveWorldContext, PNGridWorldController>();
    private readonly List<PNGridRegion> regions = new List<PNGridRegion>();
    private readonly Dictionary<int, GameObject> markers = new Dictionary<int, GameObject>();
    private readonly Dictionary<int, GameObject> interactables = new Dictionary<int, GameObject>();
    private GameObject markerRoot;
    private Material markerMaterial;
    private bool disposed;

    public EveWorldContext World { get; private set; }
    public PNGridWorldData Data { get; private set; }
    public PNGridEditor Editor { get; private set; }
    public PNGridPlacements Placements { get; private set; }
    // TW4: the digging of this world's ground, on the host and as a copy on a client; null in a world without `project_n:item_tools`.
    public PNGroundWork Ground => Placements.Ground;
    public PNGroundCrackView GroundCracks { get; private set; }
    public void EnableDigging(PNGroundRules rules) { if (Placements.Ground != null) return; Placements.Ground = new PNGroundWork(Data, Editor, rules, World.Session.Registry); GroundCracks = PNGroundCrackView.Create(Host.transform, Data, Placements.Ground); }
    public PNGridWorldHost Host { get; private set; }
    // The map block of the map this world was made from (spawn points, gates, zones, groups; G9), or null for a world without one. Read by the spawner and the run frame; the save keeps it.
    public PNGridMapMeta Meta { get; set; }
    // This world has the feature `project_n:item_tools`, on the host and on every client alike (PNGridWorldProvider): its things are outlined for a held tool.
    public bool ItemTools { get; set; }
    // Where the round bodies of placed things are told to the path finding; null on a client, which has none.
    public PNPathClosures Closures { get; set; }
    private void Close(PNPlacedObject placed, bool close)
    {
        var round = placed.Definition.Settings.Round; if (round == null || Closures == null) return; var area = placed.Area(Data.CellSize);
        PNWorldNavigation.Find(World)?.ApplyGridChanges(new[] { Closures.Disc(area.X + round.X, area.Z + round.Z, round.Radius, Data.CellSize, close) });
    }
    public int TicksWithEdits { get; private set; }
    public int CellsPerFrameLimit { get; set; } = CellsPerFrame;
    // The time one frame may spend applying edits (0 turns the time budget off and applies exactly CellsPerFrameLimit).
    public double EditBudget { get; set; } = EditBudgetMilliseconds;
    public int LastTaken { get; private set; }

    public static PNGridWorldController Find(EveWorldContext world) => world != null && controllers.TryGetValue(world, out var value) ? value : null;

    // `buildable[i]` says whether something may be put on palette entry i.
    public static PNGridWorldController Create(EveWorldContext world, PNGridWorldHost host, bool[] buildable)
    {
        if (world == null || host == null) throw new ArgumentNullException(world == null ? nameof(world) : nameof(host));
        if (controllers.ContainsKey(world)) throw new InvalidOperationException("This world already has a grid controller.");
        var controller = host.gameObject.AddComponent<PNGridWorldController>();
        controller.World = world; controller.Host = host; controller.Data = host.Data;
        controller.Editor = new PNGridEditor(host.Data);
        controller.Placements = new PNGridPlacements(host.Data, controller.Editor, index => index >= 0 && index < buildable.Length && buildable[index]);
        controller.Placements.Added += controller.OnAdded; controller.Placements.Removed += controller.OnRemoved;
        controller.Placements.BlockedByBody = controller.BodyInRegion;
        // PL4: things with a look are drawn as pictures (chunk meshes); a blocking one hides the wall block of its cells.
        var instances = world.Session.Registry.Instances();
        controller.Looks = PNPlaceableLookView.Create(host.transform, host.Data, controller.Placements, id => EveId.TryParse(id, out var decorId) ? instances.GetEffectiveKind<PNPlaceableDefinition>(decorId) : null);   // PL7: and the map's decor
        PNPlaceableLooks.Changed += controller.OnPictures;
        host.HideWall = (x, z) => { var p = controller.Placements.AtTier(x, z, PNPlaceTier.Stand); return p != null && p.Definition.Settings.BlocksPath && Pictured(p); };
        controller.Ambience = PNAmbienceView.Create(host.transform, world, controller);   // PL8: each machine draws the ambience zones by itself
        controllers[world] = controller; return controller;
    }

    private void Update()
    {
        if (disposed || World == null || !World.CanExecute || !World.Session.HasAuthority) return;
        Pump();
    }

    // Applies queued edits (one frame's worth) and passes what changed on to the navigation lease. Public so a test can drive it without waiting for frames.
    public int Pump()
    {
        regions.Clear();
        int taken = EditBudget > 0
            ? Editor.Tick(PNGridEditLimits.MaxCellsPerTickTimed, regions, System.Diagnostics.Stopwatch.GetTimestamp() + (long)(EditBudget * System.Diagnostics.Stopwatch.Frequency / 1000.0), CellsPerFrameLimit)
            : Editor.Tick(CellsPerFrameLimit, regions);
        LastTaken = taken;
        if (taken > 0) TicksWithEdits++;
        if (regions.Count == 0) return taken;
        PushOutOfSolid(regions);
        PNWorldNavigation.Find(World)?.ApplyGridChanges(regions);   // only marks what changed; the tables are made again when a search asks for them
        return taken;
    }

    // ---- bodies and solid cells (G8b) ----
    public int PushedOut { get; private set; }
    private static readonly List<Transform> bodies = new List<Transform>();

    // The things that walk in this world (the ones with a PNMove): players, enemies, summons. A projectile or a prop does not count.
    private List<Transform> Bodies()
    {
        bodies.Clear();
        foreach (var entity in World.Session.Entities.Snapshot(World))
            if (entity != null && entity.IsReady && entity.GetComponent<PNMove>() != null) bodies.Add(entity.transform);
        return bodies;
    }
    // True when a body's footprint touches the region (a thing is not put down on someone).
    public bool BodyInRegion(PNGridRegion region)
    {
        foreach (var body in Bodies()) if (PNGridBodies.Overlaps(PNGridBodies.Footprint(Data, body.position.x, body.position.z), region)) return true;
        return false;
    }

    // TW4: someone (a player, a monster) stands on ground cell (gx, gz) and could not stand on what is under its top layer (water under sand): it is not dug away under them.
    public bool WouldLoseFooting(int gx, int gz)
    {
        int f = Data.GroundFactor; var cell = new PNGridRegion(gx * f, gz * f, gx * f + f - 1, gz * f + f - 1);
        foreach (var body in Bodies())
        {
            var locomotion = body.GetComponent<PNTraversal>()?.Locomotion; if (locomotion == null) continue;
            var foot = PNGridBodies.Footprint(Data, body.position.x - Host.transform.position.x, body.position.z - Host.transform.position.z); if (!PNGridBodies.Overlaps(foot, cell)) continue;
            for (int z = Math.Max(foot.Z0, cell.Z0); z <= Math.Min(foot.Z1, cell.Z1); z++) for (int x = Math.Max(foot.X0, cell.X0); x <= Math.Min(foot.X1, cell.X1); x++)
                if (locomotion.CanStandOn(Host.TerrainAt(x, z)) && !locomotion.CanStandOn(Host.TerrainOfPalette(Data.GroundUnderTop(x, z)))) return true;
        }
        return false;
    }

    // After edits were applied: a body whose footprint is now inside solid cells is moved to the nearest free spot with PNMove.RelocateToPoint (works while the body is stunned or held, cancels the running command).
    // A body that a CLIENT owns is left to that client (PNGridChunkReceiver moves it when the walls reach its copy of the world, the way Minecraft and Terraria let the owner's machine free the owner); the host's
    // copy of it follows from its reports. Returns how many bodies were moved.
    public int PushOutOfSolid(List<PNGridRegion> changed)
    {
        if (changed == null || changed.Count == 0) return 0;
        int moved = 0;
        foreach (var body in Bodies().ToArray())
        {
            var f = PNGridBodies.Footprint(Data, body.position.x, body.position.z); bool touched = false;
            foreach (var region in changed) if (PNGridBodies.Overlaps(f, region.Expand(1))) { touched = true; break; }
            if (!touched || PNGridBodies.FootprintFree(Data, body.position.x, body.position.z)) continue;
            if (!PNGridBodies.FindFreeSpot(Data, body.position.x, body.position.z, out float spotX, out float spotZ)) continue;
            var move = body.GetComponent<PNMove>();
            if (move.NetworkRole == PNMoveNetworkRole.RemoteOwnerHost) continue;
            try { move.RelocateToPoint(new Vector2(spotX, spotZ)); moved++; }
            catch (Exception error) { Debug.LogWarning("Could not move " + body.name + " out of a new wall: " + error.Message, body); }
        }
        PushedOut += moved;
        return moved;
    }

    // The slot the grid world's root is registered in (PNGridWorldProvider), where the world objects of placed things are found.
    public const string SlotId = "main";

    // A thing with an interactable gets a world object (its key) and a PNInteractable under the world root (G9c), so the room frame and the interaction scanner find it like an authored one. It is closed:
    // whoever uses it (the room director, a mode) opens it. A thing placed before the world is ready is found by the ready scan; one placed later is made addressable here.
    private void AddInteractable(PNPlacedObject placed)
    {
        float cell = Data.CellSize;
        var go = new GameObject("interactable " + placed.EffectiveKey);
        go.transform.SetParent(Host.transform, false);
        var area = placed.Area(cell);
        go.transform.localPosition = new Vector3(area.X, 0f, area.Z);
        var worldObject = go.AddComponent<PNWorldObject>(); worldObject.Configure(placed.EffectiveKey);
        go.AddComponent<PNInteractable>().Configure(placed.Definition.Settings.Interactable);
        interactables[placed.Id] = go;
        if (!placed.Definition.Settings.BlocksPath && !Pictured(placed)) AddInteractablePicture(placed, go);
        PNSyncWorldBinder.Find(World)?.AddLate(World, SlotId, worldObject);
    }

    // How big the plain block of an interactable thing without a picture is, in metres, and how high it floats. A player is 0.4 m tall, so a thing is measured against that (Docs/Roadmap.md, the size standard), not
    // against the cells it takes. Goes away with the blocks once the things have their pictures (`look.size`).
    private static (Vector3 size, float lift) Block(EveId id, float areaX, float areaZ)
        => id == PNPlaceableIds.RoomStart ? (new Vector3(.35f, .4f, .35f), .15f)
         : id == PNPlaceableIds.RoomExit ? (new Vector3(.8f, .9f, .2f), .1f)
         : id == PNPlaceableIds.Fountain ? (new Vector3(.5f, .5f, .5f), 0f)
         : (new Vector3(Mathf.Min(areaX * .6f, .8f), .5f, Mathf.Min(areaZ * .6f, .8f)), 0f);

    private void AddInteractablePicture(PNPlacedObject placed, GameObject go)
    {
        EnsureMarkerRoot(); var area = placed.Area(Data.CellSize);
        var picture = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var collider = picture.GetComponent<Collider>(); if (collider != null) DestroyImmediate(collider);
        picture.name = "picture"; picture.transform.SetParent(go.transform, false);
        var (size, lift) = Block(placed.Definition.Id, area.SizeX, area.SizeZ);
        picture.transform.localPosition = new Vector3(0f, lift + size.y * .5f, 0f); picture.transform.localScale = size;
        if (markerMaterial != null) picture.GetComponent<Renderer>().sharedMaterial = markerMaterial;
    }

    private void RemoveInteractable(PNPlacedObject placed)
    {
        if (!interactables.TryGetValue(placed.Id, out var go)) return;
        interactables.Remove(placed.Id);
        if (go == null) return;
        PNSyncWorldBinder.Find(World)?.RemoveLate(World, go.GetComponent<PNWorldObject>());
        DestroyImmediate(go);
    }

    // The world object of a placed thing with an interactable (null when it has none or is gone).
    public PNInteractable InteractableOf(int placedId) => interactables.TryGetValue(placedId, out var go) && go != null ? go.GetComponent<PNInteractable>() : null;

    private void EnsureMarkerRoot()
    {
        if (markerRoot != null) return;
        markerRoot = new GameObject("PN Grid Markers");
        markerRoot.SetActive(false);
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(markerRoot, gameObject.scene);
        markerRoot.SetActive(true);
        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
        if (shader != null) markerMaterial = new Material(shader) { name = "PN Grid Marker (placeholder)", color = new Color(1f, .85f, .3f, 1f) };
    }

    public PNPlaceableLookView Looks { get; private set; }
    public PNAmbienceView Ambience { get; private set; }

    // It is drawn: by its look, or by its pieces.
    private static bool Pictured(PNPlacedObject placed) => placed.Definition.Settings.Pieces.Count > 0 || PNPlaceableLookView.Draws(placed);
    // What a thing with pieces or a round body has in the world, on every machine.
    private readonly Dictionary<int, GameObject> stood = new Dictionary<int, GameObject>();
    private void Stand(PNPlacedObject placed)
    {
        var settings = placed.Definition.Settings; var area = placed.Area(Data.CellSize); var go = new GameObject("thing " + placed.Id); go.transform.SetParent(Host.transform, false); go.transform.localPosition = new Vector3(area.X, 0f, area.Z); stood[placed.Id] = go;
        if (settings.Round != null)
        {
            // An upright cylinder from below the floor to above any jump: the round ends of the capsule lie outside that stretch
            go.layer = PNGridWorldHost.WallLayer; float r = (float)settings.Round.Radius, high = PNGridWorldLimits.WallHeight + 1f; var body = go.AddComponent<CapsuleCollider>();
            body.radius = r; body.height = high + 2f * r; body.center = new Vector3((float)settings.Round.X, high * .5f - .5f, (float)settings.Round.Z);
        }
        if (settings.Pieces.Count > 0) PNMapBackdropView.CreateThing(go.transform, settings.Pieces);
    }
    private void OnAdded(PNPlacedObject placed)
    {
        if (placed.Definition.Settings.Pieces.Count > 0 || placed.Definition.Settings.Round != null) Stand(placed);
        Close(placed, true);
        if (Pictured(placed))
        {
            if (placed.Definition.Settings.BlocksPath) Host.MarkChunks(placed.Region);
            if (placed.Definition.Settings.Interactable != null) AddInteractable(placed);
            return;
        }
        if (placed.Definition.Settings.Interactable != null) { if (!placed.Definition.Settings.BlocksPath) EnsureMarkerRoot(); AddInteractable(placed); return; }   // it has its own picture
        if (placed.Definition.Settings.BlocksPath) return;
        AddMarker(placed);
    }
    private void AddMarker(PNPlacedObject placed)
    {
        EnsureMarkerRoot();
        float cell = Data.CellSize;
        var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var collider = marker.GetComponent<Collider>(); if (collider != null) DestroyImmediate(collider);   // the marker is a picture; bodies walk over it
        marker.name = "marker " + placed.Id; marker.transform.SetParent(markerRoot.transform, false);
        var area = placed.Area(cell);
        marker.transform.localPosition = new Vector3(area.X, .15f, area.Z);
        marker.transform.localScale = new Vector3(area.SizeX * .8f, .3f, area.SizeZ * .8f);
        if (markerMaterial != null) marker.GetComponent<Renderer>().sharedMaterial = markerMaterial;
        markers[placed.Id] = marker;
    }

    private void OnRemoved(PNPlacedObject placed)
    {
        Close(placed, false);
        if (placed.Definition.Settings.BlocksPath && Pictured(placed)) Host.MarkChunks(placed.Region);
        if (stood.TryGetValue(placed.Id, out var thing)) { stood.Remove(placed.Id); if (thing != null) DestroyImmediate(thing); }
        RemoveMarker(placed);
        RemoveInteractable(placed);
    }
    private void RemoveMarker(PNPlacedObject placed) { if (markers.TryGetValue(placed.Id, out var marker)) { markers.Remove(placed.Id); if (marker != null) DestroyImmediate(marker); } }

    // What can be drawn as a picture is not what it was (PNPlaceableLooks.Changed: loaded anew, or a file that turned out damaged): a thing that lost its picture gets the placeholder it would have been
    // given, one that has it again loses the placeholder. Nothing that is known to other machines changes.
    private void OnPictures()
    {
        if (disposed) return;
        foreach (var placed in Placements.All)
        {
            var settings = placed.Definition.Settings; if (settings.Look == null || settings.Look.IsModel) continue;
            bool draws = PNPlaceableLookView.Draws(placed);
            if (settings.BlocksPath) { Host.MarkChunks(placed.Region); continue; }   // its block is hidden while the picture is drawn
            if (interactables.TryGetValue(placed.Id, out var go) && go != null)
            {
                var picture = go.transform.Find("picture");
                if (draws && picture != null) DestroyImmediate(picture.gameObject); else if (!draws && picture == null) AddInteractablePicture(placed, go);
            }
            else if (settings.Interactable == null) { if (draws) RemoveMarker(placed); else if (!markers.ContainsKey(placed.Id)) AddMarker(placed); }
        }
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (World != null) controllers.Remove(World);
        PNPlaceableLooks.Changed -= OnPictures;
        if (Placements != null) { Placements.Added -= OnAdded; Placements.Removed -= OnRemoved; }
        markers.Clear(); interactables.Clear(); foreach (var thing in stood.Values) if (thing != null) DestroyImmediate(thing); stood.Clear();
        if (Looks != null) { Looks.Dispose(); if (Looks != null) DestroyImmediate(Looks.gameObject); Looks = null; }
        if (Ambience != null) { Ambience.Dispose(); if (Ambience != null) DestroyImmediate(Ambience.gameObject); Ambience = null; }
        if (markerRoot != null) DestroyImmediate(markerRoot);
        if (markerMaterial != null) DestroyImmediate(markerMaterial);
        markerRoot = null; markerMaterial = null;
    }

    private void OnDestroy() { if (!disposed) Dispose(); }
}
#endif
