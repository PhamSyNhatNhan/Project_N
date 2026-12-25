#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

// The worlds of the floor review: 1 km (4096 chunks), and two that hold the same corner, one just small enough to be built whole and one just too large for it. And a bolt that only a wall ends.
public sealed class PNFloorReviewContent : EveIContentModule
{
    public static readonly EveId Big = EveId.Parse("review:floor_big"), Whole = EveId.Parse("review:floor_whole"), Edge = EveId.Parse("review:floor_edge"), Ground = EveId.Parse("review:floor_ground"), Bolt = EveId.Parse("review:floor_bolt"), Huge = EveId.Parse("review:floor_huge"), Phone = EveId.Parse("review:floor_phone");
    public void RegisterTest(EveRegistryHub hub) { }
    public void Register(EveRegistryHub hub)
    {
        // Grass, sand and lakes with shaped edges: a chunk of a map somebody drew, unlike one of a flat field, has barriers to look for.
        const string lakes = "review:floor_lakes"; hub.GridMaps().Register(PNGridMapDefinition.Generate(hub, lakes, JArray.Parse("[{'step':'project_n:noise_ground','ground':'project_n:grass','threshold':0},{'step':'project_n:noise_ground','ground':'project_n:sand','scale':6,'threshold':0.5},{'step':'project_n:noise_ground','ground':'project_n:water','scale':24,'threshold':0.68}]")));
        // One ground all over (a map of no steps: bedrock, which nobody walks over by itself), so nothing but what a player did lies in the cells. Making 5 km from noise takes minutes: generated maps are for the sizes players choose. The built-in flat map is a board of two grounds: every chunk of it holds cells of its own.
        const string empty = "review:floor_empty"; hub.GridMaps().Register(PNGridMapDefinition.Generate(hub, empty, new JArray()));
        foreach (var (id, cells) in new[] { (Big, 2048), (Whole, 288), (Edge, 320), (Ground, 1024), (Huge, PNGridWorldLimits.MaxCells), (Phone, PNGridPhoneLimits.MaxCells) })
        {
            var descriptor = new PNGridWorldDescriptor(cells, cells, .5f, id == Ground ? lakes : id == Huge ? empty : PNGridIds.FlatMap.ToString(), 7);
            hub.GetOrCreate<PNWorldDefinition>().Register(new PNWorldDefinition(id, PNWorldDefinition.HashContent(id.ToString()), typeof(PNGridWorldProvider), () => new PNGridWorldProvider(descriptor),
                new PNWorldPolicy(PNEmptyWorldPolicy.Continue, null, null, null, default(EveId), id == Huge ? new[] { PNGridIds.GridWorldFeature, PNGridSaveIds.Feature } : new[] { PNGridIds.GridWorldFeature })));
        }
        hub.Instances().Register(new PNProjectileDefinition(Bolt, typeof(PNFloorReviewBolt), JObject.Parse("{'speed':40,'acceleration':0,'speedMin':0,'speedMax':200,'life':{'mode':'Time','value':1.5},'volume':{'size':[0.4,0.4,0.4]},'environmentMask':['Wall'],'hitLimit':1}"),
            PNDirectionalSettings.ValidateDefinition, PNDirectionalSettings.ValidateInput));
    }
}
public sealed class PNFloorReviewBolt : PNDirectionalProjectile
{
    public static readonly List<(PNProjectileEndReason Why, Vector3 At)> Ends = new List<(PNProjectileEndReason, Vector3)>();
    protected override void OnEnd(PNProjectileEndReason reason) { Ends.Add((reason, Position)); base.OnEnd(reason); }
}

// EN: WN4 review (Docs/WorldNavigationPlan.md 5): Play Mode from an empty scene (trigger file `.utmp/FloorTrigger.txt` with the output folder) or a Player started with `--pn-floor=<folder>`; nothing of the user's is touched. In a
//     world of 1 km that is built only around those who need it, a player runs at 5 to 30 m/s, dashes, is thrown 64 m over and against things nobody built yet, is put 600 m away; two players stand 300 m apart, each
//     with a monster and a bolt; a monster nobody is near walks home through a door; seventy bodies are far from everybody. Nobody may fall or pass a wall, the net under the bodies may have nothing to do, no hole may
//     show on the screen. Then a floor is taken away on purpose, and the pictures of a streamed world are compared with those of one built whole. Read `results.txt` and the PNGs.
// VI: Kiểm WN4: world 1 km chỉ dựng quanh người cần. Chạy nhanh, lướt, bị hất, dịch chuyển xa, hai người đứng xa nhau, quái ở xa đi về, 70 thân ở xa; không ai rơi hay xuyên tường.
public sealed class PNFloorPlayReview : MonoBehaviour
{
    private readonly List<string> evidence = new List<string>(); private readonly List<GameObject> actors = new List<GameObject>(); private readonly List<UnityEngine.Object> made = new List<UnityEngine.Object>();
    private EveEntityPreparationScheduler scheduler; private PNWorldRuntime worlds; private EveSessionContext session; private PNGridEditReviewRuntime runtime; private PNSyncService sync; private PNSyncWorldBinder binder; private PNLocalWorldContext local; private PNProjectileManager bolts;
    private EveWorldContext world; private PNGridWorldController controller; private PNGridWorldHost host; private PNGridFloorKeeper keeper; private PNGroundView ground; private Camera eye; private long nextBody = 996000;
    private string output; private int errors, warnings, checks, failed, previousFrameRate, previousVSync; private bool previousBackground;

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod] private static void Watch() { UnityEditor.EditorApplication.update += Poll; }
    private static string TriggerPath => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "FloorTrigger.txt");
    private static void Poll()
    {
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating || !File.Exists(TriggerPath)) return;
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.EditorApplication.isPlaying = true;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin() { if (!File.Exists(TriggerPath)) return; var directory = File.ReadAllText(TriggerPath).Trim(); File.Delete(TriggerPath); Begin(directory); }
    // the Console may be set to pause on errors, and an error need not be this review's
    private static void GoOn() { if (UnityEditor.EditorApplication.isPaused) UnityEditor.EditorApplication.isPaused = false; }
    private void OnEnable() { UnityEditor.EditorApplication.update += GoOn; }
    private void OnDisable() { UnityEditor.EditorApplication.update -= GoOn; }
#else
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void PlayerBegin()
    {
        var folder = Environment.GetCommandLineArgs().Where(x => x.StartsWith("--pn-floor=")).Select(x => x.Substring("--pn-floor=".Length)).FirstOrDefault(); if (folder == null) return;
        string place = folder.Split('|')[0]; Directory.CreateDirectory(place); PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(place, "profile")));   // the real profile is not touched
        var old = SceneManager.GetActiveScene(); SceneManager.SetActiveScene(SceneManager.CreateScene("Floor Review")); SceneManager.UnloadSceneAsync(old); Begin(folder);
    }
#endif
    private static void Begin(string folder) { var root = new GameObject("Floor Review"); DontDestroyOnLoad(root); root.AddComponent<PNFloorPlayReview>().Go(folder); }
    private string[] parts;
    private void Go(string directory)
    {
        parts = directory.Split('|'); directory = parts[0]; output = directory; Directory.CreateDirectory(output); previousFrameRate = Application.targetFrameRate; previousVSync = QualitySettings.vSyncCount; previousBackground = Application.runInBackground;
        Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0; Application.runInBackground = true; Application.logMessageReceived += Logged; StartCoroutine(Drive(Run()));
    }
    private void Check(bool ok, string name) { checks += ok ? 1 : 0; failed += ok ? 0 : 1; evidence.Add((ok ? "PASS " : "FAIL ") + name); File.WriteAllLines(Path.Combine(output, "progress.txt"), evidence); }
    private void Must(bool ok, string name) { Check(ok, name); if (!ok) throw new Exception(name); }
    private void Note(string text) { evidence.Add("NOTE " + text); File.WriteAllLines(Path.Combine(output, "progress.txt"), evidence); }
    private void Logged(string message, string stack, LogType type)
    {
        if (refusing && (message + stack).Contains("Map too large for a mobile device")) return;   // asked for, in Limit
        if (message.Contains("ai.unity.com") || stack.Contains("AiEditorToolsSdk") || stack.Contains("SuperProxy")) return;   // the Editor's assistant, not the game
        if (type == LogType.Warning && message.StartsWith("Grid world:")) { warnings++; Note("warning: " + message); }
        if (type != LogType.Error && type != LogType.Exception) return; errors++; File.AppendAllText(Path.Combine(output, "errors.txt"), message + "\n" + stack + "\n");
    }
    private void Update() { if (scheduler != null && (session?.IsActive == true || EveRegistrySession.State == EveSessionState.Stopping)) scheduler.AdvanceFrame(); }

    private IEnumerator Drive(IEnumerator routine)
    {
        var stack = new Stack<IEnumerator>(); stack.Push(routine); Exception failure = null;
        while (stack.Count > 0)
        {
            object yielded = null; bool more = false; try { more = stack.Peek().MoveNext(); if (more) yielded = stack.Peek().Current; } catch (Exception e) { failure = e; break; }
            if (!more) { stack.Pop(); continue; } if (yielded is IEnumerator nested) stack.Push(nested); else yield return yielded;
        }
        if (failure != null) evidence.Add("FAIL " + failure);
        foreach (var actor in actors) if (actor != null) { actor.GetComponent<EveEntityLoader>()?.Unload(); Destroy(actor); }
        foreach (var o in made) if (o != null) Destroy(o); PNGroundView.CameraOverride = null;
        try { local?.Clear(); binder?.Dispose(); } catch (Exception e) { failure = failure ?? e; evidence.Add("BINDER " + e); }
        try { runtime?.EndSession(); } catch (Exception e) { failure = failure ?? e; evidence.Add("STOP " + e); }
        float deadline = Time.realtimeSinceStartup + 20; while (EveRegistrySession.State != EveSessionState.Stopped && Time.realtimeSinceStartup < deadline) { EveRegistrySession.PumpCleanup(); yield return null; }
        try { if (EveRegistrySession.State == EveSessionState.Stopped) runtime?.UnloadContent(); } catch (Exception e) { failure = failure ?? e; evidence.Add("CONTENT CLEANUP " + e); }
        for (int i = 0; i < 3; i++) yield return null; if (Meshes(out _) != 0) { failed++; evidence.Add("FAIL " + Meshes(out _) + " meshes of the ground are left after everything ended"); }
        Application.logMessageReceived -= Logged; Application.targetFrameRate = previousFrameRate; QualitySettings.vSyncCount = previousVSync; Application.runInBackground = previousBackground;
        bool pass = failure == null && failed == 0 && errors == 0 && EveRegistrySession.State == EveSessionState.Stopped; evidence.Add("RESULT " + (pass ? "PASS" : "FAIL") + " checks=" + checks + " failed=" + failed + " errors=" + errors + " session=" + EveRegistrySession.State);
        File.WriteAllLines(Path.Combine(output, "results.txt"), evidence); Destroy(gameObject);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;   // the caller reopens the authored scene
#else
        Application.Quit(pass ? 0 : 1);
#endif
    }

    // ---- bodies ----
    private PNMove Body(string name, Vector3 at, bool player, bool enemy = false)
    {
        var root = new GameObject(name) { layer = player ? 6 : 7 }; root.SetActive(false); actors.Add(root); SceneManager.MoveGameObjectToScene(root, world.PhysicsOwner); root.transform.position = at;
        var identity = root.AddComponent<EveEntityIdentity>(); identity.Assign(new EveEntityId(nextBody++), EveId.Parse("project_n:starkeeper"), 0); identity.BindWorld(world, "main");
        if (player) root.AddComponent<PNPlayerStat>().AsPlayer(); else root.AddComponent<PNEnemyStat>(); root.AddComponent<Rigidbody>().constraints = RigidbodyConstraints.FreezeRotation;
        var capsule = root.AddComponent<CapsuleCollider>(); capsule.radius = .2f; capsule.height = 1.4f; capsule.center = Vector3.up * .7f; root.AddComponent<EveTimeScale>().MinScale = 0;
        var move = enemy ? root.AddComponent<PNEnemyMove>() : root.AddComponent<PNMove>(); move.GroundLayers = 1 << 13; move.CanJump = false;
        root.AddComponent<EveEntityLoader>().Load(session.Registry); root.SetActive(true); lowest[move] = at.y; return move;
    }
    private IEnumerator Ready(params PNMove[] bodies) { float until = Time.realtimeSinceStartup + 30; while (!bodies.All(b => b.IsReady && b.GetComponent<EveEntityLoader>().IsReady && (!(b is PNEnemyMove e) || e.NavigationReady)) && Time.realtimeSinceStartup < until) yield return null; Must(bodies.All(b => b.IsReady), bodies.Length + " bodies are loaded"); yield return Steps(3); }
    private void Remove(PNMove b) { lowest.Remove(b); actors.Remove(b.gameObject); b.GetComponent<EveEntityLoader>().Unload(); Destroy(b.gameObject); }
    // The lowest every body ever was, read after every physics step.
    private readonly Dictionary<PNMove, float> lowest = new Dictionary<PNMove, float>();
    private void Sample()
    {
        foreach (var move in lowest.Keys.ToArray())
        {
            if (move == null || move.Body == null) continue; float y = move.Body.position.y; if (y < -.01f && y < lowest[move] && sunk.Count < 40) { var at = Of(move); sunk.Add(move.name + " y " + y.ToString("0.000") + " at " + at.x.ToString("0.0") + "," + at.z.ToString("0.0") + " (" + (at.x % 16).ToString("0.0") + "," + (at.z % 16).ToString("0.0") + ") v " + move.Body.linearVelocity.ToString("0.0") + " floor " + host.HasFloor(host.Data.ChunkIndex((int)(at.x / 16), (int)(at.z / 16)))); }
            lowest[move] = Mathf.Min(lowest[move], y);
        }
    }
    private readonly List<string> sunk = new List<string>();
    private bool Standing(out string who) { Sample(); var worst = lowest.OrderBy(x => x.Value).FirstOrDefault(); who = worst.Key == null ? "nobody" : worst.Key.name + " at " + worst.Value.ToString("0.000"); return lowest.Values.All(y => y > Fallen); }
    // From about 25 m/s on a body trips over the seams between the chunks' floors and dips up to 20 cm when it lands, in a world built whole just the same (`sink` compares the two); whoever has no floor is metres down within a second.
    private const float Fallen = -.25f;
    private static readonly WaitForFixedUpdate Step = new WaitForFixedUpdate();
    private IEnumerator Steps(int n) { for (int i = 0; i < n; i++) { yield return Step; Sample(); } }

    // ---- what the camera sees ----
    private int holes, frames, bare, longest; private double busiest; private readonly List<float> times = new List<float>();
    private void Aim(Vector3 at) { eye.transform.rotation = Quaternion.Euler(38, 0, 0); eye.transform.position = host.transform.position + new Vector3(at.x, .9f, at.z) - eye.transform.forward * 6.5f; }
    // Points of the screen over chunks without a frame (the background would show), and without their picture.
    private void Look()
    {
        frames++; var data = host.Data; float side = PNGridWorldLimits.ChunkCells * data.CellSize; var origin = host.transform.position; bool hole = false, plain = false;
        for (int v = 0; v <= 8; v++) for (int u = 0; u <= 16; u++)
        {
            var ray = eye.ViewportPointToRay(new Vector3(u / 16f, v / 8f, 0)); if (ray.direction.y > -.01f) continue; var at = ray.origin - ray.direction * ((ray.origin.y - origin.y) / ray.direction.y) - origin; int x = Mathf.FloorToInt(at.x / side), z = Mathf.FloorToInt(at.z / side);
            if (x < 0 || z < 0 || x >= data.ChunksX || z >= data.ChunksZ) continue; int i = data.ChunkIndex(x, z); if (!host.HasPicture(i)) hole = true; else if (ground != null && !ground.HasPicture(i)) plain = true;
        }
        if (hole) holes++; if (plain) bare++; busiest = Math.Max(busiest, keeper != null ? keeper.LastMilliseconds : 0); int collected = GC.CollectionCount(0); if (times.Count == 0 || Time.unscaledDeltaTime > times.Max()) slowest = "frame " + frames + ", " + (collected - collections) + " collections in it, camera at " + (eye.transform.position - origin).ToString("0") + ", " + host.ChunksBuilt + " chunks built so far, a save " + (PNGridWorldSaveService.Find(world)?.Busy == true ? "under way" : "not under way"); collections = collected; times.Add(Time.unscaledDeltaTime);
    }
    private string slowest = ""; private int collections;
    private void Fresh() { holes = frames = bare = 0; busiest = 0; times.Clear(); if (keeper != null) caughtBefore = keeper.Caught; }
    private int caughtBefore;
    private string Seen() { var sorted = times.OrderBy(x => x).ToList(); return frames + " frames, " + holes + " with a hole on the screen, " + bare + " with ground without its picture, floors and frames of chunks at most " + busiest.ToString("0.0") + " ms a frame, frame time " + (sorted.Count == 0 ? "-" : (sorted[sorted.Count / 2] * 1000).ToString("0.0") + " ms, at most " + (sorted[sorted.Count - 1] * 1000).ToString("0.0")); }
    // Follows a body with the camera until `done`.
    private IEnumerator Follow(PNMove body, Func<bool> done, float seconds)
    {
        float until = Time.time + seconds; while (!done() && Time.time < until) { Aim(body.Body.position); yield return new WaitForEndOfFrame(); Sample(); Look(); }
    }
    private void Passed(string what, bool ground = true)
    {
        bool stand = Standing(out var who); Check(stand && keeper.Caught == caughtBefore && holes == 0, what + ": nobody fell (lowest: " + who + "), the net had nothing to do (" + (keeper.Caught - caughtBefore) + (keeper.Caught > caughtBefore ? ", " + keeper.LastCaught : "") + "), no hole on the screen"); Note(what + ": " + Seen());
    }

    private static int Meshes(out long bytes) { bytes = 0; int n = 0; foreach (var mesh in Resources.FindObjectsOfTypeAll<Mesh>()) if (mesh != null && (mesh.name.StartsWith("ground ") || mesh.name.StartsWith("walls ") || mesh.name.StartsWith("barrier "))) { n++; bytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(mesh); } return n; }
    // Metres from the corner of the world; a wall over [x0, x1) x [z0, z1).
    private void Wall(float x0, float z0, float x1, float z1, bool value = true) { foreach (var batch in PNGridEditBatch.SolidRegionBatches(new PNGridRegion((int)(x0 * 2), (int)(z0 * 2), (int)(x1 * 2) - 1, (int)(z1 * 2) - 1), value)) controller.Editor.Submit(batch); for (int i = 0; i < 200; i++) { controller.Pump(); if (controller.Editor.QueuedCells == 0) break; } }
    private static Vector3 At(float x, float z) => new Vector3(x, .02f, z);
    private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    private Vector3 Of(PNMove move) => move.Body.position - host.transform.position;

    // ---- WN5 (Docs/WorldNavigationPlan.md 6): the size limits ----
    private bool refusing;
    private IEnumerator Limit()
    {
        PNGridPhoneLimits.Simulated = true; refusing = true;
        yield return Open(PNFloorReviewContent.Phone); Check(host.Data.Width == PNGridPhoneLimits.MaxCells, "a phone opens a world of " + host.Data.Width * host.Data.CellSize + " m (" + opened.ToString("0") + " ms)"); yield return Shut();
        world = worlds.Create(PNFloorReviewContent.Huge); float deadline = Time.realtimeSinceStartup + 30; while (world.State != EveWorldState.Failed && !world.CanExecute && Time.realtimeSinceStartup < deadline) yield return null;
        string why = (world.Failure ?? world.FirstFailure)?.ToString() ?? ""; Check(world.State == EveWorldState.Failed && why.Contains("Map too large for a mobile device (" + PNGridWorldLimits.MaxCells + " x " + PNGridWorldLimits.MaxCells), "and refuses one of 5 km, with the reason (" + why.Split('\n')[0].Trim() + ")");
        bool done = false; deadline = Time.realtimeSinceStartup + 20; while (!done && Time.realtimeSinceStartup < deadline) { try { done = worlds.Unload(world); } catch (Exception) { done = true; } if (!done) yield return null; } for (int i = 0; i < 4; i++) yield return null; PNGridPhoneLimits.Simulated = null; refusing = false;
    }

    // A world of 5 km, the largest there is: made, walked at its far corner while it is saved, closed, opened again from the save, and its ground looked at beside the ground near the corner it is counted from.
    private const float LongFrame = 50;
    private void Quick(string what) { float most = times.Count == 0 ? 0 : times.Max() * 1000; if (Application.isEditor) Note(what + ": longest frame " + most.ToString("0") + " ms (in the Editor; judged in a Player; " + slowest + ")"); else Check(most < LongFrame, what + ": no frame over " + LongFrame + " ms (longest " + most.ToString("0") + ", " + times.Count + " frames; " + slowest + ")"); }
    private IEnumerator Largest()
    {
        long before = GC.GetTotalMemory(true); yield return Open(PNFloorReviewContent.Huge); var data = host.Data; int own = data.OwnedChunks; double used = (GC.GetTotalMemory(true) - before) / 1048576.0;
        Check(data.ChunkCount == 102400 && host.HeldChunks.Count == 49 && own == 0, "a world of 5 km opens with 49 of " + data.ChunkCount + " chunks built and none with cells of its own, in " + opened.ToString("0") + " ms"); Check(used < 60, "everything it keeps in managed memory (cells, floors, looks, saving) is " + used.ToString("0.0") + " MB");
        var service = PNGridWorldSaveService.Find(world); service.Interval = float.MaxValue; service.Configure(new PNWorldFileStore(Path.Combine(output, "store")), "huge");
        Wall(5000, 5088, 5030, 5089); Wall(5118, 5110, 5120, 5120); { int grass = data.GroundIndexOf("project_n:grass"); var lawn = new PNGridEditBatch(); for (int z = 5068; z < 5110; z += 2) for (int x = 5000; x < 5042; x += 2) lawn.AddGround(x * 2 + 1, z * 2 + 1, grass); controller.Editor.Submit(lawn); } Pattern(data, 32, 32); Pattern(data, 5040, 4960); for (int i = 0; i < 300 && (controller.Editor.QueuedCells > 0 || i < 5); i++) { controller.Pump(); yield return null; }
        first = Body("Player one", At(2560, 2560), true); Aim(first.transform.position); yield return Ready(first); first.RelocateToPoint(new Vector2(5100, 5060)); for (int i = 0; i < 90; i++) { Aim(Of(first)); yield return null; }
        Check(Flat(Of(first), At(5100, 5060)) < .3f && Of(first).y > Fallen, "a player put 3.5 km away at the far corner stands there (" + Of(first).ToString("0.00") + ")"); GC.Collect(); yield return null; Fresh();
        Check(service.SaveNow(), "the first save starts"); var files = 0; first.MoveToXZ(new Vector2(4900, 5060), 20, 20); yield return Follow(first, () => Flat(Of(first), At(4900, 5060)) < .3f, 13); Check(Flat(Of(first), At(4900, 5060)) < .3f, "200 m run (" + Of(first).ToString("0.0") + ")"); Passed("running 200 m at the far corner while the world is saved"); Quick("that run");
        for (int i = 0; i < 1200 && service.Busy; i++) yield return null; files = service.LastBytes; Check(!service.Busy && service.LastError == null && service.LastChunksCopied == data.OwnedChunks && service.LastChunksShared < 100 && files < 1 << 20, "the save looks at the chunks that differ from the map: " + service.LastChunksCopied + " copied, " + service.LastChunksShared + " alike, " + files / 1024 + " KB, longest slice " + service.LongestSliceMilliseconds.ToString("0.0") + " ms " + service.LastError);
        Fresh(); Wall(4890, 5050, 4892, 5052); Check(service.SaveNow(), "a second save starts"); first.MoveToXZ(new Vector2(4960, 5000), 10, 20); yield return Follow(first, () => !service.Busy && Flat(Of(first), At(4960, 5000)) < .3f, 12); Check(Flat(Of(first), At(4960, 5000)) < .3f, "85 m more (" + Of(first).ToString("0.0") + ")"); Check(!service.Busy && service.LastError == null && service.LastChunksCopied == 1 && service.LastChunksShared == 0, "and looks only at what changed: " + service.LastChunksCopied + " chunk"); Quick("one more wall and a save");
        var walk = (PNEnemyMove)Body("Monster at the far corner", At(5023, 5094), false, true); first.RelocateToPoint(new Vector2(5028, 5103)); yield return Ready(walk); float set = Time.time; var way = walk.GoTo(At(5023, 5082), .3f); yield return Follow(first, () => way.IsTerminal, 30); Check(way.Status == PNEnemyNavigationStatus.Arrived, "a monster finds its way around a wall out there (" + way.Status + ", at " + Of(walk).ToString("0.0") + " after " + (Time.time - set).ToString("0.0") + " s)"); Remove(walk);
        yield return Compare(); string cells = Cells(data); int owned = data.OwnedChunks, alike = 0; for (int i = 0; i < data.ChunkCount; i++) if (data.PlainForm(i) == null && Uniform(data, i)) alike++; Remove(first); yield return Steps(3); yield return Shut();

        var task = PNGridWorldSaves.ReadAsync(new PNWorldFileStore(Path.Combine(output, "store")), "huge", session.Compatibility); while (!task.IsCompleted) yield return null; if (task.IsFaulted) throw task.Exception.GetBaseException(); double began = Time.realtimeSinceStartupAsDouble; world = PNGridWorldSaves.Restore(worlds, session, task.Result);
        float until = Time.realtimeSinceStartup + 60; while (world.State != EveWorldState.Ready && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < until) yield return null; Must(world.State == EveWorldState.Ready, "the saved world opens again (" + (world.Failure ?? world.FirstFailure) + ")"); worlds.PublishStaged(world); Bind(began);
        Check(Cells(host.Data) == cells, "with the same cells, in " + opened.ToString("0") + " ms"); Check(host.Data.OwnedChunks == owned - alike, "and only the chunks that need cells of their own have them: " + host.Data.OwnedChunks + " (" + owned + " before, " + alike + " of them one ground all over)"); first = Body("Player one", At(2560, 2560), true); yield return Ready(first); first.RelocateToPoint(new Vector2(5100, 5060)); for (int i = 0; i < 60; i++) { Aim(Of(first)); yield return null; }
        Fresh(); first.MoveToXZ(new Vector2(5117.4f, 5115), 20, 10); yield return Follow(first, () => false, 3.5f); Check(Of(first).x < 5118 && Of(first).x > 5117, "the wall in the last cells still stops a run (x " + Of(first).x.ToString("0.00") + ")"); Passed("running in the world opened again"); Quick("running there"); Remove(first); yield return Steps(3); yield return Shut();
    }
    // One plain square layer everywhere, flat, open, no decor: read cell by cell, not from the shared forms.
    private static bool Uniform(PNGridWorldData data, int index)
    {
        int cx = index % data.ChunksX, cz = index / data.ChunksX, g = data.GroundPerChunk; if (data.DecorOf(index).Count > 0) return false; PNGroundLayer? one = null;
        for (int z = 0; z < g; z++) for (int x = 0; x < g; x++) { if (data.LayerCount(cx * g + x, cz * g + z) != 1) return false; var l = data.Layer(cx * g + x, cz * g + z, 0); if (one.HasValue && one.Value != l || l.Shape != 0 || l.InCluster) return false; one = l; }
        var r = data.ChunkRegion(cx, cz); for (int z = r.Z0; z <= r.Z1; z++) for (int x = r.X0; x <= r.X1; x++) if (data.IsSolid(x, z) || data.HeightRaw(x, z) != 0) return false; return true;
    }
    private string Cells(PNGridWorldData data) => PNGridWorldSnapshot.Build(data, new PNGridWorldDescriptor(data.Width, data.Depth, data.CellSize, PNGridIds.FlatMap.ToString(), 7), null, null).ToJson().ToString(Newtonsoft.Json.Formatting.None);
    // Every ground that is seen, in patches over 64 x 64 m from (x, z), the same patches wherever it is laid.
    private void Pattern(PNGridWorldData data, float x0, float z0)
    {
        var kinds = Enumerable.Range(0, data.Palette.Count).Where(i => i != data.VoidIndex).ToArray(); var batch = new PNGridEditBatch(); var random = new System.Random(12);
        for (int z = 0; z < 32; z++) for (int x = 0; x < 32; x++) { int kind = kinds[random.Next(kinds.Length)]; if (x < 16) batch.AddGround((int)(x0 * 2) + x * 4 + 1, (int)(z0 * 2) + z * 4 + 1, kind); } controller.Editor.Submit(batch);
    }
    // Numbers seen in a picture that go wrong when positions far from the corner are rounded: how much neighbouring points differ along each side (a stripe or a stair changes one of them), and how many colours there are.
    private static (double Across, double Down, int Colours) Texture(Color32[] shot, int wide)
    {
        double across = 0, down = 0; int high = shot.Length / wide; double Light(int i) => shot[i].r * .3 + shot[i].g * .6 + shot[i].b * .1; for (int y = 0; y < high - 1; y++) for (int x = 0; x < wide - 1; x++) { int i = y * wide + x; across += Math.Abs(Light(i + 1) - Light(i)); down += Math.Abs(Light(i + wide) - Light(i)); }
        return (across / shot.Length, down / shot.Length, shot.Distinct().Count());
    }
    private IEnumerator Compare()
    {
        var sums = new List<(double Across, double Down, int Colours)>[2]; var places = new[] { new Vector2(12, 12), new Vector2(24, 40), new Vector2(46, 20), new Vector2(52, 50) };
        for (int side = 0; side < 2; side++)
        {
            sums[side] = new List<(double, double, int)>(); var corner = side == 0 ? new Vector2(32, 32) : new Vector2(5040, 4960); first.RelocateToPoint(corner + new Vector2(32, 32));
            for (int k = 0; k < places.Length; k++)
            {
                var at = corner + places[k]; Aim(new Vector3(at.x, 0, at.y)); for (int i = 0; i < 600 && (i < 30 || ground != null && ground.MissingWanted + ground.PendingWanted > 0 || host.PendingChunks > 0); i++) yield return null;
                yield return new WaitForEndOfFrame(); sums[side].Add(Texture(Shoot((side == 0 ? "ground_near_" : "ground_far_") + k + ".png"), 960));
            }
        }
        string Line(List<(double Across, double Down, int Colours)> of) => string.Join(", ", of.Select(s => s.Across.ToString("0.00") + "/" + s.Down.ToString("0.00") + "/" + s.Colours)); Note("near the corner: " + Line(sums[0])); Note("5 km away: " + Line(sums[1]));
        bool Near(double a, double b) => Math.Abs(a - b) <= .12 * Math.Max(a, b); double Mean(int s, Func<(double Across, double Down, int Colours), double> f) => sums[s].Average(f);
        Check(Near(Mean(0, s => s.Across), Mean(1, s => s.Across)) && Near(Mean(0, s => s.Down), Mean(1, s => s.Down)) && Mean(1, s => s.Colours) > 50, "the ground 5 km away is drawn as finely as near the corner");
    }

    private IEnumerator Open(EveId id)
    {
        double began = Time.realtimeSinceStartupAsDouble; world = worlds.Create(id); float deadline = Time.realtimeSinceStartup + 60; while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
        Must(world.CanExecute, id + " is ready"); Bind(began);
    }
    private void Bind(double began)
    {
        opened = (Time.realtimeSinceStartupAsDouble - began) * 1000; controller = PNGridWorldController.Find(world); host = controller.Host; keeper = PNGridFloorKeeper.Of(host); ground = host.GetComponentInChildren<PNGroundView>(); Aim(new Vector3(host.Data.Width / 4f, 0, host.Data.Depth / 4f)); local.Select(world);
    }
    private double opened;
    private IEnumerator Shut() { local.Clear(); float deadline = Time.realtimeSinceStartup + 20; bool done = false; while (!done && Time.realtimeSinceStartup < deadline) { done = worlds.Unload(world); if (!done) yield return null; } Check(done, "the world is closed"); for (int i = 0; i < 4; i++) yield return null; Check(Meshes(out _) == 0, "and its meshes are gone (" + Meshes(out _) + ")"); }

    private IEnumerator Run()
    {
        Must(Application.isPlaying && EveRegistrySession.State == EveSessionState.Stopped, "starts with no running session");
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridEditReviewRuntime>(); runtime.Documents = documents; runtime.More = new EveIContentModule[] { new PNFloorReviewContent() }; runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context; local = new PNLocalWorldContext(session);
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler); gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session); bolts = PNProjectileManager.Attach(runtime);
        sync = new PNSyncService(session.Registry, true, 0, session); binder = new PNSyncWorldBinder(worlds, sync); PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));
        var eyeObject = new GameObject("Floor Camera") { tag = "MainCamera" }; made.Add(eyeObject); eye = eyeObject.AddComponent<Camera>(); eye.fieldOfView = 38; eye.nearClipPlane = .3f; eye.farClipPlane = 200; eye.clearFlags = CameraClearFlags.SolidColor; eye.backgroundColor = Color.magenta;
        eyeObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>().SetRenderer(1); PNGroundView.CameraOverride = eye;

        string only = parts.Length > 1 ? parts[1] : ""; if (only == "sink") { yield return Sink(); yield break; } if (only == "" || only == "ground") yield return Drawn(); if (only == "ground") yield break;
        if (only == "huge") { yield return Limit(); yield return Largest(); yield break; }
        // `|run`, `|far`, `|pictures`, `|huge` (WN5): a part alone (each about a minute); everything but the last otherwise.
        if (only != "pictures")
        {
            yield return Enter(); if (only != "far") { yield return Runs(); yield return Thrown(); yield return Away(); } else first.RelocateToPoint(new Vector2(950, 950));
            if (only != "run") { yield return Two(); yield return Home(); yield return Crowd(); yield return OnPurpose(); } foreach (var move in lowest.Keys.ToArray()) Remove(move); yield return Steps(3); yield return Shut();
        }
        if (only == "" || only == "pictures") yield return Pictures();
    }

    // The same jumps over a map with grass, sand and lakes: what one chunk costs there, and how soon the screen is whole again.
    private IEnumerator Drawn()
    {
        yield return Open(PNFloorReviewContent.Ground); Check(host.Streams && host.HeldChunks.Count == 49, "a world of 512 m with lakes opens with 49 of " + host.Data.ChunkCount + " chunks in " + opened.ToString("0") + " ms");
        double land = 0, shore = 0, landMost = 0, shoreMost = 0, barrier = 0; int lands = 0, shores = 0; var clock = new System.Diagnostics.Stopwatch();
        for (int i = 3; i < host.Data.ChunkCount && lands + shores < 120; i += 7)
        {
            if (host.HasFloor(i)) continue; int had = host.BarrierBoxCount + host.BarrierPrismCount; double looked = host.BarrierMilliseconds; clock.Restart(); host.HoldPicture(i); double ms = clock.Elapsed.TotalMilliseconds; barrier += host.BarrierMilliseconds - looked; int barriers = host.BarrierBoxCount + host.BarrierPrismCount - had; host.DropFloor(i);
            if (barriers > 0) { shores++; shore += ms; shoreMost = Math.Max(shoreMost, ms); } else { lands++; land += ms; landMost = Math.Max(landMost, ms); } if (i % 5 == 0) yield return null;
        }
        Note("one chunk: " + (land / Math.Max(1, lands)).ToString("0.00") + " ms (at most " + landMost.ToString("0.0") + ") without a shore (" + lands + "), " + (shore / Math.Max(1, shores)).ToString("0.00") + " ms (at most " + shoreMost.ToString("0.0") + ") with one (" + shores + "); looking for barriers took " + (barrier / Math.Max(1, lands + shores)).ToString("0.00") + " ms of each");
        var random = new System.Random(5); int worst = 0; Aim(At(256, 256)); yield return Follow2(1); Fresh(); var each = new List<int>();
        for (int i = 0; i < 12; i++) { var to = new Vector3(random.Next(30, 480), 0, random.Next(30, 480)); Aim(to); int waited = 0; for (int k = 0; k < 40; k++) { yield return new WaitForEndOfFrame(); holes = 0; Look(); if (holes > 0 || host.MissingChunks > 0) waited = k + 1; } each.Add(waited); worst = Math.Max(worst, waited); }
        holes = 0; Note("the camera jumped twelve times: " + Seen()); Check(worst <= 5, "over grass, sand and lakes all 7 x 7 chunks (a camera that sees further needs them) are there again after " + worst + " frames at most (" + string.Join(" ", each) + ")");
        yield return Shut();
    }

    // How deep a fast body dips into the floor, in a world that is built whole and in one that is not.
    private IEnumerator Sink()
    {
        foreach (var id in new[] { PNFloorReviewContent.Whole, PNFloorReviewContent.Edge })
        {
            yield return Open(id); foreach (float speed in new[] { 5f, 25f, 30f, 60f, 100f })
            {
                var body = Body("Runner", At(12, 20), true); yield return Ready(body); sunk.Clear(); body.MoveToXZ(new Vector2(130, 118), speed, 40); float until = Time.time + 154 / speed + 1.5f, high = 0; while (Time.time < until) { yield return Step; Sample(); high = Mathf.Max(high, body.Body.position.y); Aim(Of(body)); }
                Note(id + " at " + speed + " m/s: lowest " + lowest[body].ToString("0.000") + ", highest " + high.ToString("0.000") + ", at " + Of(body).ToString("0.0")); foreach (var line in sunk.Take(6)) Note("   " + line); Remove(body);
            }
            yield return Shut();
        }
    }

    private PNMove first, second;
    private IEnumerator Enter()
    {
        yield return Open(PNFloorReviewContent.Big); int meshes = Meshes(out long bytes);
        Check(keeper != null && host.Streams && host.HeldChunks.Count == 49 && host.HeldChunks.All(host.HasPicture) && host.PendingChunks == 0, "a world of 1 km opens with the 7 x 7 chunks around its middle (" + host.HeldChunks.Count + " of " + host.Data.ChunkCount + ") in " + opened.ToString("0") + " ms");
        Check(bytes < 30L << 20, "their frames take " + (bytes / 1048576f).ToString("0.0") + " MB (" + meshes + " meshes)");
        // what is built far from everybody is in the cells, not in the scene
        Wall(100, 230, 104, 300); Wall(90, 410, 170, 412); Wall(560, 900, 562, 1000); Wall(470, 640, 471, 699); Wall(470, 701, 471, 760); Wall(652, 960, 660, 961);
        yield return Steps(10); Check(host.HeldChunks.Count == 49 && host.WallObjectCount == 0, "walls laid far away build nothing (" + host.HeldChunks.Count + " chunks)");
        first = Body("Player one", At(512, 512), true); Aim(first.transform.position); yield return Ready(first); for (int i = 0; i < 30; i++) { Aim(Of(first)); yield return null; } Check(keeper.Caught == 0, "a new body stands on the floor that is there");
    }

    private IEnumerator Runs()
    {
        var way = new[] { (5f, new Vector2(512, 488)), (10f, new Vector2(512, 440)), (20f, new Vector2(512, 320)), (30f, new Vector2(212, 262)) };
        foreach (var (speed, to) in way)
        {
            Fresh(); int built = host.ChunksBuilt; float length = (to - new Vector2(Of(first).x, Of(first).z)).magnitude, began = Time.time; first.MoveToXZ(to, speed, 60); yield return Follow(first, () => Flat(Of(first), At(to.x, to.y)) < .3f, length / speed + 3);
            float took = Time.time - began; Check(Flat(Of(first), At(to.x, to.y)) < .6f && took < length / speed * 1.15f + .5f, length.ToString("0") + " m at " + speed + " m/s took " + took.ToString("0.0") + " s"); Passed("running at " + speed + " m/s"); Note((host.ChunksBuilt - built) + " chunks built, " + host.HeldChunks.Count + " held, " + keeper.LetGo + " let go so far");
        }
        // against a wall that was laid when nobody was near
        Fresh(); first.MoveToXZ(new Vector2(80, 262), 30, 8); yield return Follow(first, () => false, 5); first.StopMovement(); Check(Of(first).x > 104.1f && Of(first).x < 104.6f, "a wall nobody saw laid stops a run at 30 m/s (at x " + Of(first).x.ToString("0.00") + ", the wall ends at 104)"); Passed("running into a wall");
        yield return Capture("wall.png");
    }

    private IEnumerator Push(PNMove body, Vector3 by, float seconds, float height)
    {
        uint id = PNForcedMotion.Of(body).Issue(by, seconds, height); Check(id != 0, "the push is taken"); yield return Follow(body, () => false, seconds + .3f);
    }
    private IEnumerator Thrown()
    {
        Fresh(); for (int i = 0; i < 6; i++) yield return Push(first, new Vector3(0, 0, 5), .25f, 0); Check(Math.Abs(Of(first).z - 292) < 1.5f, "six dashes of 5 m in a row (z " + Of(first).z.ToString("0.0") + ")"); Passed("dashing");
        Fresh(); yield return Push(first, new Vector3(0, 0, 64), 1f, 6); Check(Math.Abs(Of(first).z - 356) < 2.5f, "a throw of 64 m in one second lands 64 m away (z " + Of(first).z.ToString("0.0") + ")"); Passed("thrown 64 m high");
        Fresh(); yield return Push(first, new Vector3(0, 0, 64), .5f, 0); Check(Of(first).z > 409 && Of(first).z < 410f, "a throw of 64 m in half a second ends at the wall 54 m away (z " + Of(first).z.ToString("0.00") + ", the wall begins at 410)"); Passed("thrown at a wall beyond the square");
    }

    private IEnumerator Away()
    {
        var random = new System.Random(4); int worst = 0, plain = 0; Fresh();
        for (int i = 0; i < 8; i++)
        {
            var to = i == 7 ? new Vector2(950, 950) : new Vector2(random.Next(20, 1000), random.Next(600, 1000)); int placed = keeper.AtOnce; first.RelocateToPoint(to); Aim(new Vector3(to.x, 0, to.y)); int at = host.Data.ChunkIndex((int)(to.x / 16), (int)(to.y / 16));
            if (!host.HasFloor(at) || keeper.AtOnce == placed && i == 0) Check(false, "the floor is there when the body is put on it"); int waited = 0, unpainted = 0;
            for (int k = 0; k < 40; k++) { yield return new WaitForEndOfFrame(); Sample(); holes = 0; bare = 0; Look(); if (holes > 0) waited = k + 1; if (bare > 0) unpainted = k + 1; Aim(Of(first)); }
            worst = Math.Max(worst, waited); plain = Math.Max(plain, unpainted); if (Flat(Of(first), At(to.x, to.y)) > .3f) Check(false, "it stays where it was put (" + Of(first) + ")");
        }
        holes = 0; bare = 0; Passed("put somewhere far away eight times"); Check(worst <= 4, "the screen is whole again after " + worst + " frames at most (and every picture of the ground is there after " + plain + ")");
    }

    private IEnumerator Two()
    {
        second = Body("Player two", At(650, 950), true); var beast = (PNEnemyMove)Body("Monster at two", At(656, 966), false, true); var near = (PNEnemyMove)Body("Monster at one", At(940, 940), false, true); yield return Ready(second, beast, near); Fresh(); yield return Follow(first, () => host.MissingChunks == 0, 3); yield return Follow(first, () => false, 2.5f);   // what was drawn before a jump goes a second later
        int pictures = host.HeldChunks.Count(host.HasPicture); bool Square(PNMove p) { int cx = (int)(Of(p).x / 16), cz = (int)(Of(p).z / 16); for (int z = cz - 3; z <= cz + 3; z++) for (int x = cx - 3; x <= cx + 3; x++) if (x >= 0 && z >= 0 && x < 64 && z < 64 && !host.HasFloor(z * 64 + x)) return false; return true; }
        Check(Square(first) && Square(second), "two players 300 m apart have a floor each (" + host.HeldChunks.Count + " chunks), and only what the camera sees is drawn (" + pictures + ")"); Check(pictures <= 81, "never more than one square is drawn");
        // both monsters walk, the far one around a wall
        var a = beast.GoTo(At(656, 952), .3f); var b = near.GoTo(At(952, 952), .3f); float until = Time.time + 20; while (!(a.IsTerminal && b.IsTerminal) && Time.time < until) { yield return Follow(first, () => false, .1f); if (Of(beast).z < 961.1f && Of(beast).z > 960 && Of(beast).x > 652 && Of(beast).x < 660) Check(false, "the monster walks through the wall"); }
        Check(a.Status == PNEnemyNavigationStatus.Arrived && b.Status == PNEnemyNavigationStatus.Arrived, "a monster beside each of them arrives (" + a.Status + ", " + b.Status + ")");
        // a bolt from beside player two, and one that leaves the square around it
        Vector3 origin = host.transform.position; PNFloorReviewBolt.Ends.Clear(); var source = PNCombatSource.Capture(beast.GetComponent<PNStat>()); void Shoot(float x, float z) => bolts.Create(new PNProjectileLaunch(PNFloorReviewContent.Bolt, null, source, PNTargetLayers.Of(PNLayers.Player)), new PNProjectileSpawn(world.PhysicsOwner, origin + new Vector3(x, .7f, z), Vector3.left));
        int wall = host.Data.ChunkIndex(35, 59); Check(!host.HasFloor(wall), "the wall 88 m from player two is not built"); Shoot(606, 950); yield return Follow(first, () => PNFloorReviewBolt.Ends.Count > 0, 3); Check(PNFloorReviewBolt.Ends.Count == 1 && PNFloorReviewBolt.Ends[0].Why == PNProjectileEndReason.Environment && Math.Abs(PNFloorReviewBolt.Ends[0].At.x - origin.x - 562) < .6f, "and still stops a bolt that flies out of the square (" + string.Join(" ", PNFloorReviewBolt.Ends) + ")");
        // the other one runs away from the camera
        second.MoveToXZ(new Vector2(700, 700), 25, 20); yield return Follow(first, () => Flat(Of(second), At(700, 700)) < .3f, 14); Check(Flat(Of(second), At(700, 700)) < .6f, "player two runs 255 m at 25 m/s where no camera looks"); Passed("two players far apart"); Remove(beast); Remove(near);
    }

    private IEnumerator Home()
    {
        Fresh(); var beast = (PNEnemyMove)Body("Monster far from everybody", At(460, 696), false, true); yield return Ready(beast); yield return Follow(first, () => false, .5f); int cx = (int)(Of(beast).x / 16), cz = (int)(Of(beast).z / 16), floors = 0; for (int z = cz - 1; z <= cz + 1; z++) for (int x = cx - 1; x <= cx + 1; x++) if (host.HasFloor(z * 64 + x)) floors++;
        Check(floors == 9 && Flat(Of(beast), Of(second)) > 200, "a monster " + Flat(Of(beast), Of(second)).ToString("0") + " m from the nearest player has 3 x 3 chunks of its own"); var walk = beast.GoTo(At(482, 696), .3f); bool door = false, through = false; float until = Time.time + 40;
        while (!walk.IsTerminal && Time.time < until) { yield return Follow(first, () => false, .05f); var at = Of(beast); if (at.x > 470 && at.x < 471) { if (at.z > 699 && at.z < 701) door = true; else through = true; } }
        Check(walk.Status == PNEnemyNavigationStatus.Arrived && door && !through, "it walks 22 m home through the only door (" + walk.Status + ", at " + Of(beast).ToString("0.0") + ")"); Passed("a monster nobody is near"); Remove(beast);
    }

    private IEnumerator Crowd()
    {
        Fresh(); warnings = 0; var many = new List<PNMove>(); for (int i = 0; i < 70; i++) many.Add(Body("Far body " + i, At(40 + i % 10 * 48, 40 + i / 10 * 48), false)); yield return Ready(many.ToArray()); yield return Follow(first, () => false, 2);
        Check(keeper.Frozen == 6 && many.Count(x => x.WaitsForFloor) == 6 && warnings == 1, "of 70 bodies far from everybody 64 hold a floor, " + keeper.Frozen + " stand still, and that is said once (" + warnings + ")"); int held = host.HeldChunks.Count; var still = many.First(x => x.WaitsForFloor); Note(held + " chunks held");
        Passed("seventy far bodies"); Fresh(); foreach (var body in many) if (!body.WaitsForFloor) body.MoveToXZ(new Vector2(Of(body).x + 20, Of(body).z), 6, 5); yield return Follow(first, () => false, 4); Check(many.Count(x => Of(x).y > Fallen) == 70, "they walk"); Passed("sixty-four far bodies walking");
        // somebody comes to one that stood still
        Fresh(); var stood = Of(still); second.RelocateToPoint(new Vector2(stood.x + 6, stood.z)); yield return Follow(first, () => false, 1); Check(!still.WaitsForFloor && Flat(Of(still), stood) < .1f, "one that stood still goes on when a player comes"); still.MoveToXZ(new Vector2(stood.x, stood.z + 4), 4, 3); yield return Follow(first, () => false, 1.5f); Check(Flat(Of(still), stood) > 3, "and walks again"); Passed("a player comes to a body that stood still");
        foreach (var body in many) Remove(body); yield return Follow(first, () => host.HeldChunks.Count <= 162, 12); Check(host.HeldChunks.Count <= 162 && keeper.Frozen == 0, "when they are gone their chunks are let go (" + held + " to " + host.HeldChunks.Count + ")"); int parts = host.transform.childCount; Note(parts + " children of the ground's root, " + (Meshes(out long bytes)) + " meshes, " + (bytes / 1048576f).ToString("0.0") + " MB"); Check(bytes < 30L << 20, "and what is drawn still takes less than 30 MB");
    }

    // The net itself: a floor is taken from under a body, a body is moved behind the game's back, one flies faster than anything in the game.
    private IEnumerator OnPurpose()
    {
        Fresh(); int before = keeper.Caught, chunk = holds(second); bool there = true;
        // A frame without a physics step gives the floor back by itself (LateUpdate) before the net is asked, so it is taken away until a step comes first.
        for (int i = 0; i < 20 && keeper.Caught == before; i++) { yield return new WaitForEndOfFrame(); host.DropFloor(chunk); yield return Steps(1); there &= host.HasFloor(chunk); }
        Check(keeper.Caught == before + 1 && there, "a floor taken away under a body is there again in the next step, and the net says so (" + keeper.LastCaught + ")");
        yield return Steps(20); Check(Standing(out var who), "nobody falls (" + who + ")"); before = keeper.Caught; int put = keeper.Placed; second.Body.position = host.transform.position + At(60, 900); yield return Steps(20); Check(Standing(out who) && keeper.Placed > put && keeper.Caught == before, "a body moved behind the game's back stands on a floor as well (" + (keeper.Placed - put) + " chunks, " + who + ")");
        second.Body.linearVelocity = Vector3.zero; second.MoveToXZ(new Vector2(460, 880), 100, 6); yield return Follow(first, () => Flat(Of(second), At(460, 880)) < 1, 6); yield return Steps(60); Check(Standing(out who) && Flat(Of(second), At(460, 880)) < 1 && Of(second).y < .1f, "400 m at 100 m/s and still nobody fell (" + who + ", at " + Of(second).ToString("0.0") + ", the net built " + (keeper.Caught - before) + ")");
        int holds(PNMove move) => host.Data.ChunkIndex((int)(Of(move).x / 16), (int)(Of(move).z / 16));
        // cells changed where nobody is, then seen
        Wall(300, 300, 304, 304); first.RelocateToPoint(new Vector2(302, 296)); yield return Follow(first, () => false, 1); Check(world.PhysicsOwner.GetPhysicsScene().Raycast(host.transform.position + new Vector3(302, 5, 302), Vector3.down, out var hit, 10) && hit.distance < 4, "a wall laid meanwhile is there when somebody comes"); yield return Capture("away.png");
        foreach (var move in new[] { first, second }) Remove(move); yield return Follow2(1.5f); Check(host.HeldChunks.Count <= 81, "without players only what the camera sees stays (" + host.HeldChunks.Count + ")");
    }
    private IEnumerator Follow2(float seconds) { float until = Time.time + seconds; while (Time.time < until) yield return null; }

    // The same corner in a world that is built whole and in one that is built around the camera: every pixel alike, from places the camera walked to.
    private IEnumerator Pictures()
    {
        var shots = new Dictionary<EveId, List<Color32[]>>(); var places = new[] { new Vector3(40, 0, 40), new Vector3(70, 0, 52), new Vector3(118, 0, 100), new Vector3(20, 0, 120) };
        foreach (var id in new[] { PNFloorReviewContent.Whole, PNFloorReviewContent.Edge })
        {
            yield return Open(id); Check(host.Streams == (id == PNFloorReviewContent.Edge) && (keeper != null) == host.Streams, id + " is " + (host.Streams ? "built around the camera" : "built whole") + " (" + host.HeldChunks.Count + " held of " + host.Data.ChunkCount + ", " + opened.ToString("0") + " ms)"); if (!host.Streams) Check(host.ChunkObjectCount == host.Data.ChunkCount && host.PendingChunks == 0, "all of it");
            var data = host.Data; var kinds = Enumerable.Range(0, data.Palette.Count).Where(i => i != data.VoidIndex).ToArray(); var batch = new PNGridEditBatch(); var random = new System.Random(12); for (int i = 0; i < 1600; i++) { int x = random.Next(4, 280), z = random.Next(4, 280); batch.AddGround(x, z, kinds[random.Next(kinds.Length)]); if (batch.Count >= 200) { controller.Editor.Submit(batch); batch = new PNGridEditBatch(); } }
            controller.Editor.Submit(batch); for (int i = 0; i < 300 && (controller.Editor.QueuedCells > 0 || i < 5); i++) { controller.Pump(); yield return null; } var list = shots[id] = new List<Color32[]>(); var from = places[0];
            foreach (var place in places)
            {
                for (var at = from; at != place;) { at = Vector3.MoveTowards(at, place, 20 * Time.unscaledDeltaTime); Aim(at); yield return null; } from = place; Aim(place); for (int i = 0; i < 400 && (i < 20 || ground != null && ground.MissingWanted + ground.PendingWanted > 0 || host.PendingChunks > 0); i++) yield return null;
                yield return new WaitForEndOfFrame(); list.Add(Shoot(id == PNFloorReviewContent.Edge && place == places[2] ? "streamed.png" : null));
            }
            yield return Shut();
        }
        var whole = shots[PNFloorReviewContent.Whole]; var streamed = shots[PNFloorReviewContent.Edge]; var other = whole.Select((s, i) => s.Where((c, k) => c.r != streamed[i][k].r || c.g != streamed[i][k].g || c.b != streamed[i][k].b).Count()).ToList(); var colours = whole.Select(s => s.Distinct().Count()).ToList();
        Check(other.All(n => n == 0) && colours.All(n => n > 50), "seen from four places the ground looks the same to the last pixel (" + string.Join(", ", other) + " different of " + whole[0].Length + "; " + string.Join(", ", colours) + " colours)"); Check(whole.All(s => !s.Any(c => c.r > 240 && c.g < 20 && c.b > 240)), "and nowhere the background shows");
    }

    private Color32[] Shoot(string name)
    {
        const int wide = 960, high = 540; var target = RenderTexture.GetTemporary(wide, high, 24, RenderTextureFormat.ARGB32); var before = eye.targetTexture; eye.targetTexture = target; eye.Render(); eye.targetTexture = before; var previous = RenderTexture.active; RenderTexture.active = target;
        var image = new Texture2D(wide, high, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, wide, high), 0, 0); image.Apply(); RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); if (name != null) File.WriteAllBytes(Path.Combine(output, name), image.EncodeToPNG()); var pixels = image.GetPixels32(); Destroy(image); return pixels;
    }
    private IEnumerator Capture(string name) { yield return new WaitForEndOfFrame(); Shoot(name); }
}
#endif
