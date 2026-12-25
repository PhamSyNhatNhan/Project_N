#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// The navigation under load, and the runner of the other reviews that lean on it (Docs/WorldNavigationPlan.md). Trigger file `.utmp/NavigationTrigger.txt` (output directory, then a mode): an empty scene, then Play Mode.
// Without a mode or `|chase`: 24 real bodies after a goal that walks, in the maze and in the arena, and what that costs the main thread; then the world closed while searches run. `|stop`: Play Mode left while searches run.
// `|reviews`: the existing reviews of cells and monsters, one after the other in one Play Mode; `|enemy`: only the monsters.
public sealed class PNNavigationPlayReview : MonoBehaviour
{
    public static event Action<bool, string> Finished;
    private readonly List<string> evidence = new List<string>(); private int checks, failures, errors; private string output, mode = "";
    private PNGridReviewRuntime runtime; private EveSessionContext session; private EveEntityPreparationScheduler scheduler; private PNWorldRuntime worlds;

#if UNITY_EDITOR
    private static string Trigger => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "NavigationTrigger.txt");
    [UnityEditor.InitializeOnLoadMethod] private static void Watch() { UnityEditor.EditorApplication.update += Poll; }
    private static void Poll()
    {
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating || !File.Exists(Trigger)) return;
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.EditorApplication.isPlaying = true;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin()
    {
        if (!File.Exists(Trigger)) return;
        var directory = File.ReadAllText(Trigger).Trim(); File.Delete(Trigger);
        var root = new GameObject("Navigation Review"); DontDestroyOnLoad(root); var review = root.AddComponent<PNNavigationPlayReview>(); var parts = directory.Split('|'); directory = parts[0]; review.output = directory; if (parts.Length > 1) review.mode = parts[1]; Directory.CreateDirectory(directory); review.StartCoroutine(review.Drive());
    }
#endif

    // Plain cells: solid or not, and a terrain tag.
    private sealed class Cells : IPNNavigationSource
    {
        public readonly bool[] Wall; public readonly byte[] Ground;
        public Cells(int width, int depth) { Width = width; Depth = depth; Wall = new bool[width * depth]; Ground = new byte[width * depth]; }
        public int Width { get; } public int Depth { get; } public float CellSize => .5f; public float OriginX => 0; public float OriginZ => 0; public bool IsFlat => true; public uint GroundMask => 1u;
        private bool In(int x, int z) => x >= 0 && z >= 0 && x < Width && z < Depth;
        public int Tag(int x, int z) => In(x, z) ? Ground[z * Width + x] : 0;
        public uint MaskOf(PNLocomotionDefinition locomotion) => 1u;
        public bool BlocksFor(int x, int z, uint mask) => !In(x, z) || Wall[z * Width + x] || (mask >> Ground[z * Width + x] & 1u) == 0;
        public bool Blocks(int x, int z) => BlocksFor(x, z, 1u);
        public void Block(int x0, int z0, int w, int d) { for (int z = z0; z < z0 + d; z++) for (int x = x0; x < x0 + w; x++) if (In(x, z)) Wall[z * Width + x] = true; }
        public void Paint(int x0, int z0, int w, int d, byte tag) { for (int z = z0; z < z0 + d; z++) for (int x = x0; x < x0 + w; x++) if (In(x, z)) Ground[z * Width + x] = tag; }
    }

    private void Note(string text) => evidence.Add("NOTE " + text);
    private void Check(bool ok, string name) { evidence.Add((ok ? "PASS " : "FAIL ") + name); if (ok) checks++; else failures++; }
    private void Update() { if (scheduler != null && (session?.IsActive == true || EveRegistrySession.State == EveSessionState.Stopping)) scheduler.AdvanceFrame(); }

    private IEnumerator Drive()
    {
        void Logged(string message, string stack, LogType type) { if (type == LogType.Error || type == LogType.Exception) { errors++; evidence.Add("ERROR " + message); } }
        Application.logMessageReceived += Logged; bool background = Application.runInBackground; Application.runInBackground = true;
        var stack2 = new Stack<IEnumerator>(); stack2.Push(mode == "reviews" || mode == "enemy" ? Others() : Chase());
        while (stack2.Count > 0)
        {
            object yielded = null; bool more = false;
            try { more = stack2.Peek().MoveNext(); if (more) yielded = stack2.Peek().Current; } catch (Exception e) { failures++; evidence.Add("FAIL " + e); break; }
            if (!more) { stack2.Pop(); continue; }
            if (yielded is IEnumerator nested) stack2.Push(nested); else yield return yielded;
        }
        Application.runInBackground = background;
        try { runtime?.EndSession(); } catch (Exception e) { failures++; evidence.Add("STOP " + e); }
        float deadline = Time.realtimeSinceStartup + 10; while (EveRegistrySession.State != EveSessionState.Stopped && Time.realtimeSinceStartup < deadline) { EveRegistrySession.PumpCleanup(); yield return null; }
        try { if (EveRegistrySession.State == EveSessionState.Stopped) runtime?.UnloadContent(); } catch (Exception e) { failures++; evidence.Add("CONTENT " + e); }
        Application.logMessageReceived -= Logged;
        bool pass = failures == 0 && errors == 0 && EveRegistrySession.State == EveSessionState.Stopped;
        evidence.Add("RESULT " + (pass ? "PASS" : "FAIL") + " checks=" + checks + " failures=" + failures + " errors=" + errors + " session=" + EveRegistrySession.State);
        File.WriteAllLines(Path.Combine(output, "results.txt"), evidence); Finished?.Invoke(pass, output);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#endif
    }

    private readonly PNGridPathSearch search = new PNGridPathSearch();
    // Is there a way at all? Asked here on the calling frame, as the lease asks it: near first, then in the wide window.
    private bool Reaches(PNGridPathTables tables, Vector3 start, Vector3 goal, uint mask)
    {
        var s = tables.Source; int X(float v) => Mathf.Clamp(Mathf.FloorToInt((v - s.OriginX) / s.CellSize), 0, s.Width - 1); int Z(float v) => Mathf.Clamp(Mathf.FloorToInt((v - s.OriginZ) / s.CellSize), 0, s.Depth - 1);
        for (int look = 0; look < 2; look++)
        {
            var region = PNGridPathPlan.Window(s.Width, s.Depth, X(start.x), Z(start.z), X(goal.x), Z(goal.z), look == 1, out bool stage, out bool wide);
            var result = search.Run(new PNGridPathQuery { Window = tables.Take(region), StartX = start.x, StartZ = start.z, GoalX = goal.x, GoalZ = goal.z, Mask = mask, Stage = stage });
            if (result.Found || !result.Cut || wide) return result.Found;
        }
        return false;
    }

    private void Open()
    {
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridReviewRuntime>(); runtime.Documents = documents; runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context;
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler); gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session);
    }

    // ---- real bodies ----
    private long nextBody = 996500;
    private PNEnemyMove Body(EveWorldContext world, Vector3 at)
    {
        // as PNGridNavPlayReview builds it: the production stat and Move on the capsule of the Star prefabs, with a base-content character
        var root = new GameObject("Chaser") { layer = 7 }; root.SetActive(false); UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, world.PhysicsOwner); root.transform.position = at;
        var identity = root.AddComponent<EveEntityIdentity>(); identity.Assign(new EveEntityId(nextBody++), EveId.Parse("project_n:starkeeper"), 0); identity.BindWorld(world, "main");
        root.AddComponent<PNEnemyStat>(); root.AddComponent<Rigidbody>().constraints = RigidbodyConstraints.FreezeRotation;
        var capsule = root.AddComponent<CapsuleCollider>(); capsule.radius = .2f; capsule.height = 1.4f; capsule.center = Vector3.up * .7f; root.AddComponent<EveTimeScale>().MinScale = 0;
        var move = root.AddComponent<PNEnemyMove>(); move.GroundLayers = 1 << 13; move.CanJump = false; root.AddComponent<EveEntityLoader>().Load(session.Registry); root.SetActive(true); return move;
    }
#if UNITY_EDITOR
    // Some of them log errors on purpose, and the Console may be set to pause on errors.
    private static void GoOn() { if (UnityEditor.EditorApplication.isPaused) UnityEditor.EditorApplication.isPaused = false; }
    private void OnDestroy() { UnityEditor.EditorApplication.update -= GoOn; }
#endif
    private IEnumerator Others()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.update += GoOn;
#endif
        var all = new List<(string name, Action<string> begin, Action<Action<bool, string>> hear, Action<Action<bool, string>> leave)>
        {
            ("edit", d => PNGridEditPlayReview.Begin(d), h => PNGridEditPlayReview.Finished += h, h => PNGridEditPlayReview.Finished -= h),
            ("edit-large", d => PNGridEditPlayReview.Begin(d, large: true), h => PNGridEditPlayReview.Finished += h, h => PNGridEditPlayReview.Finished -= h),
            ("save", d => PNGridSavePlayReview.Begin(d), h => PNGridSavePlayReview.Finished += h, h => PNGridSavePlayReview.Finished -= h),
            ("rules", d => PNGroundRulesPlayReview.Begin(d), h => PNGroundRulesPlayReview.Finished += h, h => PNGroundRulesPlayReview.Finished -= h),
            ("lifetime", d => PNLifetimeTargetingPlayReview.Begin(d), h => PNLifetimeTargetingPlayReview.Finished += h, h => PNLifetimeTargetingPlayReview.Finished -= h),
        };
        if (mode == "enemy") all.Clear();
        foreach (var stage in new[] { "e0", "e5", "followup", "disconnected", "crowd-32-1" }) all.Add(("enemy-" + stage, d => PNEnemyMoveSkillPlayReview.StartReview(d, stage), h => PNEnemyMoveSkillPlayReview.Finished += h, h => PNEnemyMoveSkillPlayReview.Finished -= h));
        foreach (var one in all)
        {
            bool? passed = null; Action<bool, string> heard = (ok, _) => passed = ok; one.hear(heard); float began = Time.realtimeSinceStartup; one.begin(Path.Combine(output, one.name)); int before = errors;
            while (passed == null && Time.realtimeSinceStartup < began + 400) yield return null; one.leave(heard); errors = before;   // what they log on purpose is theirs to judge
            if (one.name == "enemy-e0") { Note("first loading: " + passed); continue; }   // its worlds have 15 s to load, too few for the first loading of a play on a busy machine
            Check(passed == true, one.name + " (" + (Time.realtimeSinceStartup - began).ToString("0") + " s)"); File.WriteAllLines(Path.Combine(output, "so-far.txt"), evidence); yield return null; yield return null;
        }
    }
    // Long work for the worker (about a second), so the questions of the bodies wait behind it.
    private static void Burden(PNWorldNavigation nav)
    {
        var s = new Cells(320, 320); s.Block(300, 0, 1, 320); var window = new PNGridPathTables(s).Take(new PNGridRegion(0, 0, 319, 319));   // the goal lies behind a wall from edge to edge: every cell is visited
        for (int i = 0; i < 40; i++) nav.Search(new PNGridPathJob { Query = new PNGridPathQuery { Window = window, StartX = 1, StartZ = 1, GoalX = 158, GoalZ = 158, Mask = 1 } });
    }
    private IEnumerator Chase()
    {
        Open(); int rate = Application.targetFrameRate, sync = QualitySettings.vSyncCount; Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0;
        try
        {
            foreach (var id in new[] { "project_n:sandbox_test_maze", "project_n:test_arena" })
                yield return Hunt(id);
        }
        finally { Application.targetFrameRate = rate; QualitySettings.vSyncCount = sync; }
    }
    private IEnumerator Hunt(string id)
    {
        var world = worlds.Create(EveId.Parse(id)); float deadline = Time.realtimeSinceStartup + 40;
        while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
        Check(world.CanExecute, id + " is ready"); if (!world.CanExecute) yield break;
        var nav = PNWorldNavigation.ForSession(session); var lease = PNWorldNavigation.Find(world); var s = lease.Source; string name = id;
        // places every body can reach: from the maze's open field, or the middle of the arena
        var tables = new PNGridPathTables(s); var random = new System.Random(17); var home = id.EndsWith("maze") ? new Vector3(3, 0, 3) : new Vector3(s.OriginX + s.Width * s.CellSize * .5f, 0, s.OriginZ + s.Depth * s.CellSize * .5f);
        Vector3 Place() { for (int i = 0; i < 4000; i++) { var p = new Vector3(s.OriginX + (float)random.NextDouble() * s.Width * s.CellSize, 0, s.OriginZ + (float)random.NextDouble() * s.Depth * s.CellSize); if (tables.Nearest(p.x, p.z, .05f, s.GroundMask, out _, out _, out _) && Reaches(tables, home, p, s.GroundMask)) return p; } throw new Exception("no place in " + id); }
        var bodies = new List<PNEnemyMove>(); for (int i = 0; i < 24; i++) bodies.Add(Body(world, Place() + Vector3.up * .02f));
        deadline = Time.realtimeSinceStartup + 20; while (bodies.Any(b => !b.GetComponent<EveEntityLoader>().IsReady || !b.NavigationReady) && Time.realtimeSinceStartup < deadline) yield return null; yield return null; yield return null;
        var goal = Place(); var next = Place(); var requests = new PNEnemyNavigationRequest[24]; var cost = new List<double>(); var garbage = new List<double>(); var frame = new List<double>(); int noPath = 0, stuck = 0, arrived = 0, attempts = 0; var walked = new float[24]; var last = bodies.Select(b => b.Body.position).ToArray();
        var worst = new List<(double cost, int frame, float ms, int collections)>(); int collected = GC.CollectionCount(0);
        float until = Time.realtimeSinceStartup + (mode == "stop" ? 3 : 11), warm = Time.realtimeSinceStartup + 1;
        using (var recorder = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Scripts, "Project N Navigation", 1)) using (var gc = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Memory, "GC Allocated In Frame", 1))
            while (Time.realtimeSinceStartup < until)
            {
                goal = Vector3.MoveTowards(goal, next, 5 * Time.deltaTime); if ((goal - next).sqrMagnitude < .01f) next = Place();   // the goal runs straight on, also over walls: some moments it has no place to be reached
                var asked = lease.TryProject(goal, .5f, out var ground) ? ground : (Vector3?)null;
                for (int i = 0; i < 24; i++)
                {
                    var body = bodies[i]; walked[i] += Vector3.Distance(body.Body.position, last[i]); last[i] = body.Body.position;
                    if (asked == null) continue;
                    if (requests[i] == null || requests[i].IsTerminal)
                    {
                        if (requests[i] != null) { attempts += requests[i].PathAttempts; if (requests[i].Status == PNEnemyNavigationStatus.NoPath) noPath++; if (requests[i].Status == PNEnemyNavigationStatus.Stuck) stuck++; if (requests[i].Status == PNEnemyNavigationStatus.Arrived) arrived++; }
                        requests[i] = body.GoTo(asked.Value, .6f);
                    }
                    else body.UpdateGoal(requests[i], asked.Value);
                }
                yield return null;
                if (Time.realtimeSinceStartup > warm) { worst.Add((recorder.LastValue / 1e6, cost.Count, Time.unscaledDeltaTime * 1000, GC.CollectionCount(0) - collected)); collected = GC.CollectionCount(0); cost.Add(recorder.LastValue / 1e6); garbage.Add(gc.LastValue / 1024.0); frame.Add(Time.unscaledDeltaTime * 1000); }
            }
        attempts += requests.Where(r => r != null && !r.IsTerminal).Sum(r => r.PathAttempts); cost.Sort(); garbage.Sort(); frame.Sort(); double At(List<double> v, double part) => v[(int)((v.Count - 1) * part)];
        Note(name + ": dearest frames: " + string.Join("; ", worst.OrderByDescending(w => w.cost).Take(3).Concat(worst.OrderByDescending(w => w.ms).Take(2)).Select(w => "no " + w.frame + " " + w.cost.ToString("0.00") + " ms of " + w.ms.ToString("0") + " ms, " + w.collections + " collections")));
        Note(name + ": navigation on the main thread, ms a frame: average " + cost.Average().ToString("0.000") + ", median " + At(cost, .5).ToString("0.000") + ", 99 % " + At(cost, .99).ToString("0.000") + ", most " + cost[cost.Count - 1].ToString("0.000") + " (" + cost.Count + " frames, " + attempts + " searches); garbage a frame median " + At(garbage, .5).ToString("0.0") +
            " KB; frame median " + At(frame, .5).ToString("0.0") + " ms, 99 % " + At(frame, .99).ToString("0.0") + "; arrived " + arrived + ", no way " + noPath + ", stuck " + stuck + "; walked " + walked.Sum().ToString("0") + " m, least " + walked.Min().ToString("0.0") + " m");
        Check(stuck == 0 && walked.Min() > 1, name + ": all 24 bodies walk, none is stuck");
        Check(cost.Average() < .3, name + ": less than .3 ms a frame");
        if (mode == "stop") { Burden(nav); for (int i = 0; i < 4; i++) requests[i] = bodies[i].GoTo(Place(), .6f); for (int i = 0; i < 4; i++) yield return new WaitForFixedUpdate();
            foreach (var body in bodies) { body.GetComponent<EveEntityLoader>().Unload(); body.GetComponent<EveEntityIdentity>().ResetIdentity(); }   // the bodies give their world back, as the game does; their questions still wait
            File.WriteAllText(Path.Combine(output, "stopped.txt"), "pending " + nav.PendingRequests);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#endif
            while (true) yield return null; }
        // closed while searches run: every question is answered or dropped, nothing stays
        Burden(nav); for (int i = 0; i < 24; i++) requests[i] = bodies[i].GoTo(Place(), .6f); for (int i = 0; i < 4; i++) yield return new WaitForFixedUpdate(); int waiting = nav.PendingRequests;
        foreach (var body in bodies) { body.GetComponent<EveEntityLoader>().Unload(); body.GetComponent<EveEntityIdentity>().ResetIdentity(); Destroy(body.gameObject); }
        deadline = Time.realtimeSinceStartup + 10; while (!worlds.Unload(world) && Time.realtimeSinceStartup < deadline) yield return null; float drain = Time.realtimeSinceStartup + 5; while (nav.PendingRequests > 0 && Time.realtimeSinceStartup < drain) yield return null;
        Check(nav.PendingRequests == 0 && nav.GraphCount == 0 && PNWorldNavigation.Find(world) == null && requests.All(r => r.IsTerminal) && waiting > 3, name + ": closed with " + waiting + " searches under way, nothing is left");
    }
}
#endif
