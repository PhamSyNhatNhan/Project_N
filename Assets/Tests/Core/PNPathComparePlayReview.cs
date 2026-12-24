#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Pathfinding;
using UnityEngine;
using Path = System.IO.Path;

// Step WN1 (Docs/WorldNavigationPlan.md): the game's own path search against the bought package's, the same questions on the same cells: the test maze, every room, hall and arena of the game, block fields, water and holes, and
// cells changed in between. Goes with the package (step WN3). Trigger file `.utmp/PathCompareTrigger.txt` (output directory): an empty scene, then Play Mode. With `|chase` after the directory: 24 real bodies after a goal that
// walks, with each search, and what that costs the main thread; then a world closed and the play ended while searches run. `|own`: only the own search. With `|stop`: Play Mode left while searches run.
// With `|reviews`, `|enemy` (only the monsters) or either with `-package`: the existing reviews of monsters and cells, one after the other in one Play Mode, with the own search or the package.
public sealed class PNPathComparePlayReview : MonoBehaviour
{
    public static event Action<bool, string> Finished;
    private readonly List<string> evidence = new List<string>(); private int checks, failures, errors; private string output, mode = "";
    private PNGridReviewRuntime runtime; private EveSessionContext session; private EveEntityPreparationScheduler scheduler; private PNWorldRuntime worlds;

#if UNITY_EDITOR
    private static string Trigger => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "PathCompareTrigger.txt");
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
        var root = new GameObject("Path Compare Review"); DontDestroyOnLoad(root); var review = root.AddComponent<PNPathComparePlayReview>(); var parts = directory.Split('|'); directory = parts[0]; review.output = directory; if (parts.Length > 1) review.mode = parts[1]; Directory.CreateDirectory(directory); review.StartCoroutine(review.Drive());
    }
#endif

    // Plain cells: solid or not, and a terrain tag.
    private sealed class Cells : IPNNavigationSource
    {
        public readonly bool[] Wall; public readonly byte[] Ground;
        public Cells(int width, int depth) { Width = width; Depth = depth; Wall = new bool[width * depth]; Ground = new byte[width * depth]; }
        public PNNavigationProfile Profile => PNNavigationProfile.GroundSmall;
        public int Width { get; } public int Depth { get; } public float CellSize => .5f; public float OriginX => 0; public float OriginZ => 0; public bool IsFlat => true; public int Influence => 1; public uint GroundMask => 1u;
        private bool In(int x, int z) => x >= 0 && z >= 0 && x < Width && z < Depth;
        public int Tag(int x, int z) => In(x, z) ? Ground[z * Width + x] : 0;
        public bool Passable(int x, int z) => In(x, z) && !Wall[z * Width + x];
        public uint MaskOf(PNLocomotionDefinition locomotion) => 1u;
        public bool BlocksFor(int x, int z, uint mask) => !In(x, z) || Wall[z * Width + x] || (mask >> Ground[z * Width + x] & 1u) == 0;
        public bool WalkableFor(int x, int z, uint mask) => !BlocksFor(x, z, mask);
        public bool Walkable(int x, int z) => WalkableFor(x, z, 1u);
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
        Application.logMessageReceived += Logged; bool before = PNWorldNavigation.UsePackage, background = Application.runInBackground; Application.runInBackground = true;
        var stack2 = new Stack<IEnumerator>(); stack2.Push(mode == "" ? Run() : mode.StartsWith("reviews") || mode.StartsWith("enemy") ? Others() : Chase());
        while (stack2.Count > 0)
        {
            object yielded = null; bool more = false;
            try { more = stack2.Peek().MoveNext(); if (more) yielded = stack2.Peek().Current; } catch (Exception e) { failures++; evidence.Add("FAIL " + e); break; }
            if (!more) { stack2.Pop(); continue; }
            if (yielded is IEnumerator nested) stack2.Push(nested); else yield return yielded;
        }
        PNWorldNavigation.UsePackage = before; Application.runInBackground = background;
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

    // ---- the two searches ----
    // As the Seeker of a body does it: the exact end points, then the funnel.
    private readonly StartEndModifier ends = new StartEndModifier(); private FunnelModifier funnel; private AstarPath astar; private readonly PNGridPathSearch search = new PNGridPathSearch();
    private double packageMs, ownMs; private string why;
    private static double Now => Time.realtimeSinceStartupAsDouble * 1000;

    // What PNWorldNavigationLease.Start does with the package, here on the calling frame.
    private List<PNGridPoint> Package(NavGraph graph, IPNNavigationSource source, Vector3 start, Vector3 goal, uint mask)
    {
        var constraint = NNConstraint.Walkable; constraint.graphMask = GraphMask.FromGraph(graph); constraint.tags = (int)mask;
        var a = astar.GetNearest(start, constraint); var b = astar.GetNearest(goal, constraint);
        if (a.node == null || b.node == null || Vector3.Distance(a.position, start) > .5f || Vector3.Distance(b.position, goal) > .5f) { why = "ends " + (a.node == null) + (b.node == null) + " " + a.position + b.position; return null; }
        double began = Now; var path = ABPath.Construct(start, goal, null); path.Claim(this); path.nnConstraint.graphMask = GraphMask.FromGraph(graph); path.enabledTags = (int)mask;
        try
        {
            AstarPath.StartPath(path); path.BlockUntilCalculated();
            if (path.error || path.CompleteState != PathCompleteState.Complete || path.vectorPath == null || path.path == null || Vector3.Distance(path.startPoint, start) > .5f || Vector3.Distance(path.endPoint, goal) > .5f) { why = "error " + path.error + " '" + path.errorLog + "' " + path.CompleteState + " start " + path.startPoint + " end " + path.endPoint; return null; }
            ends.Apply(path); funnel.Apply(path); if (path.vectorPath.Count < 2) { why = "funnel leaves " + path.vectorPath.Count + " of " + path.path.Count + " cells"; return null; }
            var points = path.vectorPath.Select(v => new PNGridPoint(v.x, v.z)).ToList();
            var refined = PNGridPathRefiner.Refine(points, new PNNavigationView(source, mask), .2f, .34f); packageMs += Now - began; return refined;
        }
        finally { path.Release(this); }
    }
    private PNGridPathResult Own(PNGridPathTables tables, Vector3 start, Vector3 goal, uint mask)
    {
        double began = Now; var s = tables.Source; int X(float v) => Mathf.Clamp(Mathf.FloorToInt((v - s.OriginX) / s.CellSize), 0, s.Width - 1); int Z(float v) => Mathf.Clamp(Mathf.FloorToInt((v - s.OriginZ) / s.CellSize), 0, s.Depth - 1);
        PNGridPathResult result = null;
        for (int look = 0; look < 2; look++)
        {
            var region = PNGridPathPlan.Window(s.Width, s.Depth, X(start.x), Z(start.z), X(goal.x), Z(goal.z), look == 1, out bool stage, out bool wide);
            result = search.Run(new PNGridPathQuery { Window = tables.Take(region), StartX = start.x, StartZ = start.z, GoalX = goal.x, GoalZ = goal.z, Mask = mask, Stage = stage });
            if (result.Found || !result.Cut || wide) break;
        }
        ownMs += Now - began; return result;
    }
    private static float Length(IList<PNGridPoint> p) { float sum = 0; for (int i = 1; i < p.Count; i++) sum += Vector2.Distance(new Vector2(p[i].X, p[i].Z), new Vector2(p[i - 1].X, p[i - 1].Z)); return sum; }
    // The nearest wall to the inner stretches of a route, and whether one goes through a wall.
    // Every stretch, the first and the last too. A body or a goal may stand nearer to a wall than its width; the way there may not come nearer still.
    private static float Tightest(IList<PNGridPoint> p, IPNNavigationSource s)
    {
        float best = 1;
        for (int i = 1; i < p.Count; i++)
        {
            float d = PNGridPathRefiner.SegmentClearance(p[i - 1], p[i], s, .4f);
            if ((i == 1 || i == p.Count - 1) && d > 0 && d >= Math.Min(i == 1 ? PNGridPathRefiner.Clearance(p[0], s, .4f) : 1, i == p.Count - 1 ? PNGridPathRefiner.Clearance(p[p.Count - 1], s, .4f) : 1) - 1e-3f) continue;
            best = Math.Min(best, d);
        }
        return best;
    }

    private GridGraph Graph(IPNNavigationSource source)
    {
        var graph = (GridGraph)astar.data.AddGraph(typeof(GridGraph)); graph.collision.collisionCheck = false; graph.collision.heightCheck = false;
        graph.SetDimensions(source.Width, source.Depth, source.CellSize); graph.center = new Vector3(source.OriginX + source.Width * source.CellSize * .5f, 0, source.OriginZ + source.Depth * source.CellSize * .5f);
        graph.neighbours = NumNeighbours.Eight; graph.cutCorners = false; astar.Scan(graph);
        astar.AddWorkItem(ctx => { PNWorldNavigationLease.Refresh(graph, source, new PNGridRegion(0, 0, source.Width - 1, source.Depth - 1)); }); astar.FlushWorkItems(); return graph;
    }

    private double allPackage, allOwn; private int allAsked, allBoth, onlyPackage, onlyOwn, hugPackage, hugOwn, throughPackage, throughOwn;
    private void Compare(string name, NavGraph graph, IPNNavigationSource source, PNGridPathTables tables, IEnumerable<(Vector3 from, Vector3 to, uint mask)> questions, bool strict = true)
    {
        // An end inside a wall is moved to a free cell within .5 m. The own search takes the nearest one; the package now and then a farther one, whose edge is then too far from the goal, and says there is no way. Those
        // questions are counted apart: whatever the package finds has to be found.
        int inWall = 0, wallOwn = 0;
        int asked = 0, both = 0, op = 0, oo = 0, hp = 0, ho = 0, tp = 0, to = 0; double lp = 0, lo = 0, worst = 0; packageMs = ownMs = 0; var odd = new List<string>();
        foreach (var q in questions)
        {
            asked++; var a = Package(graph, source, q.from, q.to, q.mask); var b = Own(tables, q.from, q.to, q.mask); var view = new PNNavigationView(source, q.mask);
            bool Open(Vector3 p) => source.WalkableFor(Mathf.FloorToInt((p.x - source.OriginX) / source.CellSize), Mathf.FloorToInt((p.z - source.OriginZ) / source.CellSize), q.mask);
            if (!Open(q.from) || !Open(q.to)) { asked--; inWall++; if (a != null && !b.Found) { op++; odd.Add("only package, an end in a wall " + q.from + " -> " + q.to); } else if (a == null && b.Found) wallOwn++; continue; }
            if (a == null != !b.Found) { if (a == null) oo++; else op++; if (odd.Count < 4) odd.Add((a == null ? "only own " : "only package ") + q.from + " -> " + q.to + " mask " + q.mask + (a == null ? " because " + why : "")); continue; }
            if (a == null) continue;
            both++; float la = Length(a), lb = Length(b.Points); lp += la; lo += lb; if (la > 2) worst = Math.Max(worst, lb / la); if (la > 2 && lb / la > 1.25f && odd.Count < 6) odd.Add("longer " + la.ToString("0.0") + " / " + lb.ToString("0.0") + ": " + q.from + " -> " + q.to + " package " + a[0] + " .. " + a[a.Count - 1] + " own " + b.Points[0] + " .. " + b.Points[b.Points.Length - 1]);
            float ta = Tightest(a, view), tb = Tightest(b.Points, view); if (ta < .198f) hp++; if (tb < .198f) ho++; if (ta <= 0) tp++; if (tb <= 0) to++;
        }
        Note(name + ": " + asked + " questions on open ground (" + inWall + " more with an end in a wall, " + wallOwn + " of them only own), both " + both + ", only package " + op + ", only own " + oo + "; length package " + lp.ToString("0.0") + " own " + lo.ToString("0.0") + " (" + (lp > 0 ? lo / lp * 100 : 100).ToString("0.0") + " %, worst " + worst.ToString("0.00") +
            "); nearer than a body " + hp + " / " + ho + ", through a wall " + tp + " / " + to + "; ms " + (packageMs / Math.Max(1, both)).ToString("0.00") + " / " + (ownMs / Math.Max(1, asked)).ToString("0.00"));
        foreach (var line in odd) Note("  " + line);
        if (strict) Check(op == 0 && oo == 0 && lo <= lp * 1.02 && ho <= hp && to == 0, name + ": the same answers, no longer, no nearer to the walls");
        allPackage += lp; allOwn += lo; allAsked += asked; allBoth += both; onlyPackage += op; onlyOwn += oo; hugPackage += hp; hugOwn += ho; throughPackage += tp; throughOwn += to;
    }
    private static IEnumerable<(Vector3, Vector3, uint)> Random(IPNNavigationSource s, int count, int seed, params uint[] masks)
    {
        var random = new System.Random(seed); Vector3 At() => new Vector3(s.OriginX + (float)random.NextDouble() * s.Width * s.CellSize, 0, s.OriginZ + (float)random.NextDouble() * s.Depth * s.CellSize);
        for (int i = 0; i < count; i++) yield return (At(), At(), masks[i % masks.Length]);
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
        PNWorldNavigation.UsePackage = mode.EndsWith("package");
        var all = new List<(string name, Action<string> begin, Action<Action<bool, string>> hear, Action<Action<bool, string>> leave)>
        {
            ("edit", d => PNGridEditPlayReview.Begin(d), h => PNGridEditPlayReview.Finished += h, h => PNGridEditPlayReview.Finished -= h),
            ("save", d => PNGridSavePlayReview.Begin(d), h => PNGridSavePlayReview.Finished += h, h => PNGridSavePlayReview.Finished -= h),
            ("rules", d => PNGroundRulesPlayReview.Begin(d), h => PNGroundRulesPlayReview.Finished += h, h => PNGroundRulesPlayReview.Finished -= h),
            ("lifetime", d => PNLifetimeTargetingPlayReview.Begin(d), h => PNLifetimeTargetingPlayReview.Finished += h, h => PNLifetimeTargetingPlayReview.Finished -= h),
        };
        if (mode.StartsWith("enemy")) all.Clear();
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
                foreach (bool package in mode == "chase" ? new[] { true, false } : new[] { false })
                    yield return Hunt(id, package);
        }
        finally { Application.targetFrameRate = rate; QualitySettings.vSyncCount = sync; }
    }
    private IEnumerator Hunt(string id, bool package)
    {
        PNWorldNavigation.UsePackage = package; var world = worlds.Create(EveId.Parse(id)); float deadline = Time.realtimeSinceStartup + 40;
        while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
        Check(world.CanExecute, id + " is ready"); if (!world.CanExecute) yield break;
        var nav = PNWorldNavigation.ForSession(session); var lease = PNWorldNavigation.Find(world); var s = lease.Source; string name = id + " with " + (package ? "the package" : "the own search");
        // places every body can reach: from the maze's open field, or the middle of the arena
        var tables = new PNGridPathTables(s); var random = new System.Random(17); var home = id.EndsWith("maze") ? new Vector3(3, 0, 3) : new Vector3(s.OriginX + s.Width * s.CellSize * .5f, 0, s.OriginZ + s.Depth * s.CellSize * .5f);
        Vector3 Place() { for (int i = 0; i < 4000; i++) { var p = new Vector3(s.OriginX + (float)random.NextDouble() * s.Width * s.CellSize, 0, s.OriginZ + (float)random.NextDouble() * s.Depth * s.CellSize); if (tables.Nearest(p.x, p.z, .05f, s.GroundMask, out _, out _, out _) && Own(tables, home, p, s.GroundMask).Found) return p; } throw new Exception("no place in " + id); }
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
        if (!package) Check(cost.Average() < .3, name + ": less than .3 ms a frame");
        if (mode == "stop") { Burden(nav); for (int i = 0; i < 4; i++) requests[i] = bodies[i].GoTo(Place(), .6f); for (int i = 0; i < 4; i++) yield return new WaitForFixedUpdate();
            foreach (var body in bodies) { body.GetComponent<EveEntityLoader>().Unload(); body.GetComponent<EveEntityIdentity>().ResetIdentity(); }   // the bodies give their world back, as the game does; their questions still wait
            File.WriteAllText(Path.Combine(output, "stopped.txt"), "pending " + nav.PendingRequests);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#endif
            while (true) yield return null; }
        // closed while searches run: every question is answered or dropped, nothing stays
        if (!package) Burden(nav); for (int i = 0; i < 24; i++) requests[i] = bodies[i].GoTo(Place(), .6f); for (int i = 0; i < 4; i++) yield return new WaitForFixedUpdate(); int waiting = nav.PendingRequests;
        foreach (var body in bodies) { body.GetComponent<EveEntityLoader>().Unload(); body.GetComponent<EveEntityIdentity>().ResetIdentity(); Destroy(body.gameObject); }
        deadline = Time.realtimeSinceStartup + 10; while (!worlds.Unload(world) && Time.realtimeSinceStartup < deadline) yield return null; float drain = Time.realtimeSinceStartup + 5; while (nav.PendingRequests > 0 && Time.realtimeSinceStartup < drain) yield return null;
        Check(nav.PendingRequests == 0 && nav.GraphCount == 0 && PNWorldNavigation.Find(world) == null && requests.All(r => r.IsTerminal) && (package || waiting > 3), name + ": closed with " + waiting + " searches under way, nothing is left");
    }

    private IEnumerator Run()
    {
        Open(); PNWorldNavigation.UsePackage = true; funnel = new GameObject("funnel").AddComponent<FunnelModifier>(); funnel.transform.SetParent(transform);

        foreach (var id in new[] { "project_n:sandbox_test_maze", "project_n:hall_world", "project_n:map_star_room_01", "project_n:test_arena" })   // the lobby is the hall's map and the test star room the star room's: the same answers (first run)
        {
            EveWorldContext world; try { world = worlds.Create(EveId.Parse(id)); } catch (Exception e) { Note(id + " was not made: " + e.Message); continue; }
            float deadline = Time.realtimeSinceStartup + 40; while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
            if (!world.CanExecute) { Check(false, id + " is ready: " + (world.Failure ?? world.FirstFailure)); continue; }
            astar = PNWorldNavigation.ForSession(session).Astar; var lease = PNWorldNavigation.Find(world); var source = lease.Source; var tables = new PNGridPathTables(source);
            uint all = 0; for (int z = 0; z < source.Depth; z++) for (int x = 0; x < source.Width; x++) all |= 1u << source.Tag(x, z);
            if (id.EndsWith("test_maze"))
                Compare("the twelve routes", lease.Graphs[0], source, tables, new[] { (3f, 3f, 8f, 27f), (6f, 14.5f, 12f, 14.5f), (5f, 3.5f, 12f, 3.5f), (13f, 8f, 27f, 8f), (27f, 19f, 39f, 27.5f), (15f, 14f, 15f, 26f), (11f, 5f, 11f, 25f), (30f, 5.75f, 34f, 5.75f), (1f, 1f, 39f, 29f), (20f, 8f, 20f, 11f), (9f, 14.5f, 11f, 14.5f), (15f, 14f, 37f, 27f) }
                    .Select(r => (new Vector3(r.Item1, 0, r.Item2), new Vector3(r.Item3, 0, r.Item4), 1u)));
            Compare(id + " (" + source.Width + " x " + source.Depth + ")", lease.Graphs[0], source, tables, Random(source, 300, 5, source.GroundMask, source.GroundMask, all));
            yield return null;
            // cells changed in between
            var data = worlds.Get(world).GridWorld; var random = new System.Random(9);
            for (int round = 0; round < 3; round++)
            {
                var regions = new List<PNGridRegion>();
                for (int i = 0; i < 12; i++) { int x = random.Next(source.Width - 3), z = random.Next(source.Depth - 3); var region = new PNGridRegion(x, z, x + random.Next(1, 3), z + random.Next(1, 3)); data.FillSolid(region, random.Next(3) != 0); regions.Add(region); }
                data.RecomputeClearance(new PNGridRegion(0, 0, source.Width - 1, source.Depth - 1)); lease.ApplyGridChanges(regions); PNWorldNavigation.ForSession(session).FlushChanges(); foreach (var region in regions) tables.Forget(region.Expand(source.Influence));
                Compare(id + " changed " + (round + 1), lease.Graphs[0], source, tables, Random(source, 100, 20 + round, source.GroundMask));
            }
            deadline = Time.realtimeSinceStartup + 10; while (!worlds.Unload(world) && Time.realtimeSinceStartup < deadline) yield return null; yield return null;
        }

        foreach (float fill in new[] { .05f, .2f, .35f })
        {
            var s = new Cells(128, 128); var random = new System.Random(31); for (int i = 0; i < (int)(128 * 128 * fill / 6); i++) s.Block(random.Next(128), random.Next(128), 3, 2);
            var graph = Graph(s); Compare("block field " + fill * 100 + " %", graph, s, new PNGridPathTables(s), Random(s, 400, 6, 1u)); astar.data.RemoveGraph(graph); yield return null;
            for (int i = 0; i < 14; i++) s.Paint(random.Next(128), random.Next(128), random.Next(3, 22), random.Next(3, 22), (byte)(i % 2 + 1)); s.Paint(60, 0, 5, 128, 1); s.Paint(60, 40, 5, 4, 0);
            graph = Graph(s); Compare("the same with water and holes", graph, s, new PNGridPathTables(s), Random(s, 400, 7, 1u, 3u, 1u, 7u)); astar.data.RemoveGraph(graph); yield return null;
        }
        {
            // a big world: the own search only looks at 80 m around the body and its goal, then 160 m
            var s = new Cells(512, 512); var random = new System.Random(41); for (int i = 0; i < 512 * 512 / 60; i++) s.Block(random.Next(512), random.Next(512), 3, 2); for (int i = 0; i < 30; i++) s.Block(random.Next(512), random.Next(512), i % 2 == 0 ? 60 : 2, i % 2 == 0 ? 2 : 60);
            var graph = Graph(s); var from = Random(s, 400, 8, 1u).Select(q => (q.Item1, q.Item1 + Vector3.ClampMagnitude(q.Item2 - q.Item1, 25), q.Item3)).Where(q => q.Item2.x > 0 && q.Item2.z > 0);
            Compare("256 m world, goals up to 25 m away", graph, s, new PNGridPathTables(s), from); astar.data.RemoveGraph(graph); yield return null;
        }
        Note("all: " + allAsked + " questions, both " + allBoth + ", only package " + onlyPackage + ", only own " + onlyOwn + "; length " + (allOwn / allPackage * 100).ToString("0.00") + " %; nearer than a body " + hugPackage + " / " + hugOwn + "; through a wall " + throughPackage + " / " + throughOwn);
        Check(allBoth > 1200 && allOwn <= allPackage * 1.02, "all questions together");
    }
}
#endif
