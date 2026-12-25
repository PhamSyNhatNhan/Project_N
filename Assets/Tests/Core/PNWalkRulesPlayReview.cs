#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.SceneManagement;
using Path = System.IO.Path;

// Step WN2 (Docs/WorldNavigationPlan.md 4): real bodies in a running grid world. A goal behind walls or on the water is walked up to and waited for, a way that opens is taken at once, a body that knows there is no way does not keep
// searching, bodies of three widths take the doors they fit, and open ground is crossed without a search.
// Trigger file `.utmp/WalkRulesTrigger.txt` (output directory): an empty scene, then Play Mode; `result.txt` there. About a minute.
// With `|arena` after the directory: the test arena as it is played (scene ErMode), its five kinds of monsters and a Starweaver around a real player on an island (behind walls the Star kinds lose sight of it and stop, as before), then with a bridge; two frames beside the result.
public sealed class PNWalkRulesPlayReview : MonoBehaviour
{
    private const float Speed = 4f;
    private readonly List<string> evidence = new List<string>(); private int checks, failures; private string output, mode = "";
    private PNGridReviewRuntime runtime; private EveSessionContext session; private EveEntityPreparationScheduler scheduler; private PNWorldRuntime worlds;
    private EveWorldContext world; private PNWorldNavigationLease lease; private PNGridWorldController controller; private readonly List<GameObject> actors = new List<GameObject>(); private long nextBody = 997500;

#if UNITY_EDITOR
    private static string Trigger => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "WalkRulesTrigger.txt");
    [UnityEditor.InitializeOnLoadMethod] private static void Watch() { UnityEditor.EditorApplication.update += Poll; }
    private static void Poll()
    {
        // the walking review neither goes on after a pause nor leaves Play Mode by itself
        var grid = UnityEditor.EditorApplication.isPlaying ? UnityEditor.SessionState.GetString("PNWalkRules.grid", "") : "";
        if (grid != "") { if (UnityEditor.EditorApplication.isPaused) UnityEditor.EditorApplication.isPaused = false; if (File.Exists(Path.Combine(grid, "results.txt"))) { UnityEditor.SessionState.EraseString("PNWalkRules.grid"); UnityEditor.EditorApplication.isPlaying = false; } }
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating || !File.Exists(Trigger)) return;
        // `|gridnav`: starts PNGridNavPlayReview instead, which waits for somebody to press Play on an empty scene.
        var asked = File.ReadAllText(Trigger).Trim(); if (asked.EndsWith("|gridnav")) { File.WriteAllText(Path.Combine(Path.GetDirectoryName(Trigger), "GridNavTrigger.txt"), asked.Split('|')[0]); File.Delete(Trigger); UnityEditor.SessionState.SetString("PNWalkRules.grid", asked.Split('|')[0]); }
        if (asked.EndsWith("|arena")) UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Game/Scenes/Test/ErMode/ErMode.unity"); else
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.EditorApplication.isPlaying = true;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin()
    {
        if (!File.Exists(Trigger)) return;
        var directory = File.ReadAllText(Trigger).Trim(); File.Delete(Trigger);
        var root = new GameObject("Walk Rules Review"); DontDestroyOnLoad(root); var review = root.AddComponent<PNWalkRulesPlayReview>(); var parts = directory.Split('|'); directory = parts[0]; review.output = directory; if (parts.Length > 1) review.mode = parts[1]; Directory.CreateDirectory(directory); review.StartCoroutine(review.Drive());
    }
#endif

#if UNITY_EDITOR
    private static void GoOn() { if (UnityEditor.EditorApplication.isPaused) UnityEditor.EditorApplication.isPaused = false; }
    private void OnEnable() { UnityEditor.EditorApplication.update += GoOn; }
    private void OnDisable() { UnityEditor.EditorApplication.update -= GoOn; }
#endif
    private void Update() { if (scheduler != null && (session?.IsActive == true || EveRegistrySession.State == EveSessionState.Stopping)) scheduler.AdvanceFrame(); }
    // What was found so far is on disk at every step, so a run that hangs shows where.
    private void Save() { try { File.WriteAllLines(Path.Combine(output, "progress.txt"), evidence); } catch (IOException) { } }
    private void Note(string text) => evidence.Add("NOTE " + text);
    private void Check(bool ok, string name) { evidence.Add((ok ? "PASS " : "FAIL ") + name); if (ok) checks++; else failures++; Save(); }
    private IEnumerator Until(Func<bool> done, float seconds) { float end = Time.time + seconds, real = Time.realtimeSinceStartup + 40; while (!done() && Time.time < end && Time.realtimeSinceStartup < real) yield return null; }
    private static Vector3 At(float x, float z) => new Vector3(x, .02f, z);
    private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

    private IEnumerator Drive()
    {
        float scale = Time.timeScale; bool background = Application.runInBackground; Application.runInBackground = true; Application.logMessageReceived += Log;
        var steps = new Stack<IEnumerator>(); steps.Push(mode == "arena" ? Monsters() : Run());
        while (steps.Count > 0)
        {
            bool more; try { more = steps.Peek().MoveNext(); } catch (Exception e) { Check(false, "stopped by " + e); break; }
            if (!more) { steps.Pop(); continue; }
            if (steps.Peek().Current is IEnumerator inner) { steps.Push(inner); continue; }
            yield return steps.Peek().Current;
        }
        Time.timeScale = scale; Application.runInBackground = background; Application.logMessageReceived -= Log;
        foreach (var actor in actors) if (actor != null) { actor.GetComponent<EveEntityLoader>()?.Unload(); Destroy(actor); }
        evidence.Add("checks " + checks + ", failures " + failures); File.WriteAllLines(Path.Combine(output, "result.txt"), evidence);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#endif
    }
    private int errors;
    // The Unity AI Assistant logs an error now and then (no subscription); it is not the game's, but the Console may be set to pause on errors.
    private static bool Foreign(string text, string trace) => text.Contains("ai.unity.com") || trace.Contains("AiEditorToolsSdk") || trace.Contains("SuperProxy");
    // Known, and not about walking: the Starherald's blessing raises the walking speed of a training dummy, which has none (the test arena has two of them).
    private static bool Dummy(string trace) => trace.Contains("PNBuffSidusBehavior.Acquire") || trace.Contains("PNBuffSidusBehavior:Acquire");
    private int dummies;
    private void Log(string text, string trace, LogType type) { if (Foreign(text, trace)) return; if (type == LogType.Exception && Dummy(trace)) { dummies++; return; } if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert) { if (errors++ < 6) evidence.Add("ERROR " + text + " " + trace.Split('\n').FirstOrDefault()); } }

    private GameObject Root(string name, int layer, Vector3 at, string character)
    {
        var root = new GameObject(name) { layer = layer }; root.SetActive(false); actors.Add(root); SceneManager.MoveGameObjectToScene(root, world.PhysicsOwner); root.transform.position = at;
        var identity = root.AddComponent<EveEntityIdentity>(); identity.Assign(new EveEntityId(nextBody++), EveId.Parse(character), 0); identity.BindWorld(world, "main"); return root;
    }
    private PNEnemyMove Body(Vector3 at, float radius = .2f, bool melee = false, bool traversal = false)
    {
        var root = Root("Walker " + radius, 7, at, melee ? "project_n:sentinel" : "project_n:starkeeper");
        root.AddComponent<PNEnemyStat>(); root.AddComponent<Rigidbody>().constraints = RigidbodyConstraints.FreezeRotation;
        var capsule = root.AddComponent<CapsuleCollider>(); capsule.radius = radius; capsule.height = Mathf.Max(1.4f, radius * 2 + .4f); capsule.center = Vector3.up * capsule.height * .5f; root.AddComponent<EveTimeScale>().MinScale = 0;
        if (traversal) PNTraversal.Begin(root, session.Registry, PNTerrainIds.Ground);
        var move = root.AddComponent<PNEnemyMove>(); move.GroundLayers = 1 << 13; move.CanJump = false;
        if (melee) { root.AddComponent<PNEnemySkill>().ConfigureInitialBehavior("melee"); root.AddComponent<PNEnemyMeleeBehavior>().ConfigureId("melee"); }
        root.AddComponent<EveEntityLoader>().Load(session.Registry); root.SetActive(true); return move;
    }
    private PNStat Target(Vector3 at)
    {
        var root = Root("Player", 6, at, "project_n:sentinel"); var body = root.AddComponent<Rigidbody>(); body.isKinematic = true;
        var capsule = root.AddComponent<CapsuleCollider>(); capsule.radius = .2f; capsule.height = 1.4f; capsule.center = Vector3.up * .7f; root.AddComponent<EveTimeScale>().MinScale = 0;
        var stat = root.AddComponent<PNPlayerStat>().AsPlayer(); root.AddComponent<EveEntityLoader>().Load(session.Registry); root.SetActive(true); return stat;
    }
    private IEnumerator Ready(params PNEnemyMove[] bodies)
    { yield return Until(() => bodies.All(b => b.GetComponent<EveEntityLoader>().IsReady && b.NavigationReady && b.IsReady), 60); yield return null; yield return null; Check(bodies.All(b => b.IsReady), bodies.Length + " bodies are loaded"); }
    private void Remove(params PNEnemyMove[] bodies) { foreach (var b in bodies) { actors.Remove(b.gameObject); b.GetComponent<EveEntityLoader>().Unload(); Destroy(b.gameObject); } }

    // Cells of half a metre, from the corner of the world.
    private void Solid(int x0, int z0, int x1, int z1, bool value)
    { foreach (var batch in PNGridEditBatch.SolidRegionBatches(new PNGridRegion(x0, z0, x1, z1), value)) controller.Editor.Submit(batch); Flush(); }
    private void Ground(int x0, int z0, int x1, int z1, int index)
    { var batch = new PNGridEditBatch(); for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) batch.AddGround(x, z, index); if (!controller.Editor.Submit(batch).Accepted) Check(false, "the ground is painted"); Flush(); }
    private void Flush() { for (int i = 0; i < 60; i++) { controller.Pump(); if (controller.Editor.QueuedCells == 0) break; } Physics.SyncTransforms(); }

    private IEnumerator Run()
    {
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridReviewRuntime>(); runtime.Documents = documents; runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context;
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler); gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session);
        world = worlds.Create(EveId.Parse("project_n:sandbox_test_maze")); float deadline = Time.realtimeSinceStartup + 40;
        while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
        Check(world.CanExecute, "the world is ready"); if (!world.CanExecute) yield break;
        lease = PNWorldNavigation.Find(world); controller = PNGridWorldController.Find(world); var palette = controller.Data.Palette.ToList();
        Solid(1, 1, lease.Source.Width - 2, lease.Source.Depth - 2, false); int grass = palette.IndexOf("project_n:grass"); Note("palette " + string.Join(" ", palette)); yield return null; yield return null;
        Time.timeScale = Speed;
        yield return Pen(); yield return Crowd(); yield return Water(palette, grass); yield return Widths(); yield return Open();
        Check(errors == 0, "no errors in the log (" + errors + ")");
    }

    // ---- a player that walled itself in, and a melee monster ----
    private IEnumerator Pen()
    {
        // walls one cell thick around (20, 12): cells 36..44 x 20..28, 3.5 m free inside
        Solid(36, 20, 44, 20, true); Solid(36, 28, 44, 28, true); Solid(36, 20, 36, 28, true); Solid(44, 20, 44, 28, true);
        var player = Target(At(20.25f, 12.25f)); var enemy = Body(At(9, 12), .2f, true); yield return Ready(enemy); var skill = enemy.GetComponent<PNEnemySkill>();
        yield return Until(() => enemy.NavigationRequest != null && enemy.NavigationRequest.Status == PNEnemyNavigationStatus.Waiting, 25);
        Check(enemy.NavigationRequest != null && enemy.NavigationRequest.Status == PNEnemyNavigationStatus.Waiting, "a melee monster comes up to the wall of a walled-in player and waits (" + enemy.NavigationRequest?.Status + ")");
        float gap = 18 - enemy.Body.position.x; Check(gap > .15f && gap < .3f && Mathf.Abs(enemy.Body.position.z - 12.25f) < .6f, "right in front of it (" + gap.ToString("0.00") + " m from the wall, z " + enemy.Body.position.z.ToString("0.00") + ")");
        var stood = enemy.Body.position; int searched = lease.SearchedRoutes; float walked = 0; var last = stood; float from = Time.time; while (Time.time - from < 8) { walked += Flat(enemy.Body.position, last); last = enemy.Body.position; yield return null; }
        Check(lease.SearchedRoutes == searched && walked < .05f, "while nothing changes it neither searches nor moves (" + (lease.SearchedRoutes - searched) + " searches, " + walked.ToString("0.00") + " m in 8 s)");
        Check(skill.CastCount == 0, "and does not strike through the wall");
        // the player walks about inside
        searched = lease.SearchedRoutes; from = Time.time; int terminal = 0; bool inside = false; PNEnemyNavigationRequest seen = null;
        while (Time.time - from < 12) { float a = (Time.time - from) * 1.6f; player.transform.position = At(20.25f + Mathf.Cos(a) * 1.2f, 12.25f + Mathf.Sin(a) * 1.2f); var r = enemy.NavigationRequest; if (r != null && r.IsTerminal && r != seen && (r.Status == PNEnemyNavigationStatus.NoPath || r.Status == PNEnemyNavigationStatus.Stuck)) { terminal++; seen = r; } var p = enemy.Body.position; inside |= p.x > 18 && p.x < 22.5f && p.z > 10 && p.z < 14.5f; yield return null; }
        Check(lease.SearchedRoutes - searched <= 15, "a player that walks about inside costs at most a search a second, and a wide one every ten (" + (lease.SearchedRoutes - searched) + " in 12 s)"); Check(terminal == 0, "and never ends the walk (" + terminal + ")");
        Check(!inside, "the monster never gets into the walls"); Check(skill.CastCount == 0, "and never strikes through them (" + skill.CastCount + ")");
        // a way opens on the far side
        player.transform.position = At(20.25f, 12.25f); yield return Until(() => false, 1.5f); int before = lease.SearchedRoutes;
        Solid(44, 23, 44, 25, false); from = Time.time; yield return Until(() => enemy.NavigationRequest != null && enemy.NavigationRequest.Status == PNEnemyNavigationStatus.Following, 3); float reacted = Time.time - from;
        Check(reacted < .6f, "when a wall is broken it goes at once (" + reacted.ToString("0.00") + " s, " + (lease.SearchedRoutes - before) + " searches)");
        long casts = skill.CastCount; yield return Until(() => skill.CastCount > casts, 25); Check(skill.CastCount > casts && enemy.Body.position.x > 18.4f, "around and in, and strikes (" + (Time.time - from).ToString("0.0") + " s, at " + enemy.Body.position.x.ToString("0.0") + ", " + enemy.Body.position.z.ToString("0.0") + ")");
        Remove(enemy); actors.Remove(player.gameObject); player.GetComponent<EveEntityLoader>().Unload(); Destroy(player.gameObject); Solid(44, 23, 44, 25, true); yield return null;
    }

    // ---- twelve bodies want the same place in front of the pen ----
    private IEnumerator Crowd()
    {
        var bodies = new List<PNEnemyMove>(); for (int i = 0; i < 12; i++) bodies.Add(Body(At(5 + i % 3 * 1.2f, 7 + i / 3 * 2.4f))); yield return Ready(bodies.ToArray());
        var requests = bodies.Select(b => b.GoTo(At(20.25f, 12.25f), .6f)).ToArray(); int ended = 0; float from = Time.time; int searched = lease.SearchedRoutes; float settled = -1;
        while (Time.time - from < 30)
        {
            for (int i = 0; i < 12; i++) if (requests[i].IsTerminal) { ended++; requests[i] = bodies[i].GoTo(At(20.25f, 12.25f), .6f); }
            if (settled < 0 && requests.All(r => r.Status == PNEnemyNavigationStatus.Waiting)) { settled = Time.time - from; Note("all wait after " + settled.ToString("0.0") + " s, " + (lease.SearchedRoutes - searched) + " searches"); }
            yield return null;
        }
        Check(settled > 0 && ended == 0, "twelve bodies that want one place all wait there, nobody is stuck (" + ended + " ended; " + string.Join(" ", requests.Select(r => r.Status)) + ")");
        Check(bodies.All(b => Flat(b.Body.position, At(17.8f, 12.25f)) < 3.2f), "all of them near it (farthest " + bodies.Max(b => Flat(b.Body.position, At(17.8f, 12.25f))).ToString("0.0") + " m)");
        Check(lease.SearchedRoutes - searched < 12 * 6, "with few searches (" + (lease.SearchedRoutes - searched) + " in 30 s)");
        // the same goal asked for again and again, as a behavior does between its attacks
        searched = lease.SearchedRoutes; for (int round = 0; round < 10; round++) { for (int i = 0; i < 12; i++) requests[i] = bodies[i].GoTo(At(20.25f, 12.25f), .6f); yield return Until(() => false, .4f); }
        Check(lease.SearchedRoutes - searched <= 12, "asking for the same goal again does not start the search anew (" + (lease.SearchedRoutes - searched) + " searches for 120 walks)");
        Remove(bodies.ToArray()); Solid(36, 20, 44, 28, false); yield return null;
    }

    // ---- a goal on the water ----
    private IEnumerator Water(List<string> palette, int grass)
    {
        var air = session.Registry.Locomotions().Get(PNTerrainIds.Air); uint airMask = lease.Source.MaskOf(air); int wet = -1;
        foreach (var name in new[] { "project_n:water", "project_n:shallow_water", "project_n:stone", "project_n:bedrock" }) if (wet < 0) wet = palette.IndexOf(name);
        Ground(36, 20, 47, 31, wet); Check(lease.Source.Blocks(40, 24) && !lease.Source.BlocksFor(40, 24, airMask), "ground nobody walks on is laid (" + palette[wet] + ")"); yield return null;
        var goal = At(20.75f, 12.75f); var walker = Body(At(9, 12), .2f, false, true); var flyer = Body(At(9, 15), .2f, false, true); yield return Ready(walker, flyer); int handle = flyer.GetComponent<PNTraversal>().Push(PNTerrainIds.Air);
        var a = walker.GoTo(goal, .3f); var b = flyer.GoTo(goal, .3f); yield return Until(() => a.Status == PNEnemyNavigationStatus.Waiting && b.IsTerminal, 25);
        float shore = 18 - walker.Body.position.x; Check(a.Status == PNEnemyNavigationStatus.Waiting && shore > .1f && shore < .35f, "a walker goes to the edge and waits (" + a.Status + ", " + shore.ToString("0.00") + " m from it)");
        Check(b.Status == PNEnemyNavigationStatus.Arrived && Flat(flyer.Body.position, goal) < .4f, "a body whose locomotion crosses it goes in (" + b.Status + ", " + Flat(flyer.Body.position, goal).ToString("0.00") + " m)");
        // the goal leaves the water on the other side
        float from = Time.time; walker.UpdateGoal(a, At(26, 12.75f)); yield return Until(() => a.Status == PNEnemyNavigationStatus.Following, 3); float reacted = Time.time - from; yield return Until(() => a.IsTerminal, 25);
        Check(reacted < .6f && a.Status == PNEnemyNavigationStatus.Arrived, "when the goal comes ashore it follows at once (" + reacted.ToString("0.00") + " s, " + a.Status + ")");
        // whoever has another place to try is told at once
        var fail = walker.GoTo(goal, new PNLocomotionOptions(.1f, unreachable: PNUnreachableGoal.Fail)); yield return Until(() => fail.IsTerminal, 3); Check(fail.Status == PNEnemyNavigationStatus.NoPath, "with the other choice there is no path, as before (" + fail.Status + ")");
        bool? reach = null; yield return Until(() => lease.StartProbe(walker.GetComponent<EveEntityLoader>().LoadContext, walker.Body.position, goal, .2f, ok => reach = ok), 3); yield return Until(() => reach.HasValue, 3); Check(reach == false, "a place on the water is still out of reach for whoever asks");
        reach = null; yield return Until(() => lease.StartProbe(walker.GetComponent<EveEntityLoader>().LoadContext, walker.Body.position, At(10, 10), .2f, ok => reach = ok), 3); yield return Until(() => reach.HasValue, 3); Check(reach == true, "and one on land is not");
        // near enough to a goal in the water, with no wall between
        var near = walker.GoTo(At(23.6f, 12.75f), 1.2f); yield return Until(() => near.IsTerminal, 15); Check(near.Status == PNEnemyNavigationStatus.Arrived, "within its stop distance of a goal in the water it has arrived (" + near.Status + ")");
        flyer.GetComponent<PNTraversal>().Pop(handle); Remove(walker, flyer); Ground(36, 20, 47, 31, grass); yield return null;
    }

    // ---- doors of 0.5, 1 and 2 m, bodies of 0.4, 0.9 and 1.8 m ----
    private IEnumerator Widths()
    {
        Solid(40, 1, 41, 62, true); Solid(40, 40, 41, 40, false); Solid(40, 30, 41, 31, false); Solid(40, 16, 41, 19, false); yield return null;
        var doors = new[] { 20.25f, 15.5f, 9f }; var radii = new[] { .2f, .45f, .9f }; var bodies = radii.Select(r => Body(At(12, 20.25f), r)).ToArray();
        for (int i = 0; i < 3; i++) bodies[i].transform.position = At(12 - i * 2.2f, 20.25f);
        yield return Ready(bodies); var requests = bodies.Select((m, i) => m.GoTo(At(27 + i * 2.2f, 20.25f), .15f)).ToArray(); var crossed = new float[3]; float from = Time.time;
        while (requests.Any(r => !r.IsTerminal) && Time.time - from < 45) { for (int i = 0; i < 3; i++) if (crossed[i] == 0 && bodies[i].Body.position.x > 20.5f) crossed[i] = bodies[i].Body.position.z; yield return null; }
        for (int i = 0; i < 3; i++)
            Check(requests[i].Status == PNEnemyNavigationStatus.Arrived && Mathf.Abs(crossed[i] - doors[i]) < .3f, "a body " + radii[i] * 2 + " m wide takes the first door it fits (" + requests[i].Status + ", crossed at z " + crossed[i].ToString("0.00") + ", " + requests[i].PathAttempts + " questions)");
        // the wide door closes: the widest one comes up to the wall
        Solid(40, 16, 41, 19, true); var back = bodies[2].GoTo(At(12, 20.25f), .15f); yield return Until(() => back.Status == PNEnemyNavigationStatus.Waiting || back.IsTerminal, 25);
        float gap = bodies[2].Body.position.x - 21; Check(back.Status == PNEnemyNavigationStatus.Waiting && gap > .8f && gap < 1.15f, "without its door it waits at the wall (" + back.Status + ", its middle " + gap.ToString("0.00") + " m from it)");
        var giant = Body(At(35, 25), 2.3f); yield return Until(() => giant.IsReady && giant.NavigationReady, 20); yield return null; string refused = null; try { giant.GoTo(At(30, 25), .1f); } catch (InvalidOperationException e) { refused = e.Message; } Check(refused != null && refused.Contains("wider"), "a body wider than 4 m is refused with a plain reason (" + refused + ")");
        Remove(bodies); Remove(giant); Solid(40, 1, 41, 62, false); yield return null;
    }

    // ---- open ground ----
    private IEnumerator Open()
    {
        var body = Body(At(5, 5)); yield return Ready(body); int searched = lease.SearchedRoutes, straight = lease.StraightRoutes; var request = body.GoTo(At(30, 24), .1f);
        yield return new WaitForFixedUpdate(); yield return new WaitForFixedUpdate(); Check(request.Status == PNEnemyNavigationStatus.Following, "over open ground a body sets out in the same step");
        float from = Time.time; while (!request.IsTerminal && Time.time - from < 25) { yield return null; }
        Check(request.Status == PNEnemyNavigationStatus.Arrived && lease.SearchedRoutes == searched && lease.StraightRoutes == straight + 1, "and arrives without a search (" + request.Status + ", " + (lease.SearchedRoutes - searched) + " searches, " + (lease.StraightRoutes - straight) + " straight)");
        // a goal that walks: followed without a search as well
        searched = lease.SearchedRoutes; var goal = At(25, 20); request = body.GoTo(goal, .5f); from = Time.time; while (Time.time - from < 12) { float t = Time.time - from; goal = At(22 + Mathf.Cos(t) * 8, 16 + Mathf.Sin(t) * 8); if (request.IsTerminal) request = body.GoTo(goal, .5f); else body.UpdateGoal(request, goal); yield return null; }
        Check(lease.SearchedRoutes == searched && Flat(body.Body.position, goal) < 12, "a goal that walks over open ground is followed without one (" + (lease.SearchedRoutes - searched) + ")"); Remove(body);
    }

    // A skill that carries its body (the Starforger's slam) lands where it is thrown.
    private static bool Jumping(PNEnemyStat x) => x.GetComponent<PNBehaviorSkill>().IsExecutingEnemyAction;
    // ---- the game's own monsters in the test arena, and a real player on an island: in sight, out of reach ----
    private IEnumerator Monsters()
    {
        float real = Time.realtimeSinceStartup + 90; while (!(EveRegistrySession.IsReady && PNLocalWorldContext.Current?.World != null && PNLocalWorldContext.Current.Actor != null) && Time.realtimeSinceStartup < real) yield return null;
        Check(PNLocalWorldContext.Current?.Actor != null, "the test arena is played"); if (failures > 0) yield break;
        session = EveRegistrySession.Context; world = PNLocalWorldContext.Current.World; lease = PNWorldNavigation.Find(world); controller = PNGridWorldController.Find(world); var player = PNLocalWorldContext.Current.Actor.GetComponent<PNStat>();
        string[] wanted = { "project_n:starkeeper", "project_n:starchanter", "project_n:starreaper", "project_n:starforger", "project_n:starherald" };
        real = Time.realtimeSinceStartup + 30; while (wanted.Any(id => !FindObjectsByType<PNEnemyStat>().Any(x => x.CharacterDefinitionId == id && x.IsReady)) && Time.realtimeSinceStartup < real) yield return null;
        PNEnemyStat weaver = null; var request = new PNEntityRequest { World = world, WorldIncarnation = world.Incarnation, ContentSlot = "main", Entity = "project_n:enemy", Template = "project_n:enemy", SceneKey = "walk-rules-review", EntityKey = "", Character = "project_n:starweaver", Position = player.transform.position + new Vector3(3, 0, 3) };
        PNEntityHosts.For(session).TrySpawn(request, null, l => weaver = l.GetComponent<PNEnemyStat>(), e => Check(false, "the Starweaver is spawned: " + e.Message)); real = Time.realtimeSinceStartup + 20; while ((weaver == null || !weaver.IsReady) && Time.realtimeSinceStartup < real) yield return null;
        var all = FindObjectsByType<PNEnemyStat>().Where(x => x.IsReady && x.GetComponent<PNEnemyMove>() != null && x.GetComponent<PNBehaviorSkill>() != null && x.CharacterDefinitionId.Contains(":star")).OrderBy(x => x.CharacterDefinitionId, StringComparer.Ordinal).ToArray();   // the same seats every run
        bool Fights(PNEnemyStat x) => x.CharacterDefinitionId != "project_n:starherald" && x.CharacterDefinitionId != "project_n:starchanter";   // both help their own kind as long as one is near
        Check(all.Length == 6, "six kinds of monsters are there (" + string.Join(" ", all.Select(x => x.CharacterDefinitionId)) + ")");
        // an island of about 6 x 6 m with a ring of water around it (one ground cell, which is wider than a grid cell), on ground without anything in it; everybody else outside, within sight
        var data = controller.Data; int px = -1, pz = -1; const int half = 5;
        for (int z = half + 9; z < data.Depth - half - 9 && px < 0; z += 2) for (int x = half + 9; x < data.Width - half - 9 && px < 0; x += 2) { bool free = true; for (int j = -half - 8; j <= half + 8 && free; j++) for (int i = -half - 8; i <= half + 8 && free; i++) free = !lease.Source.Blocks(x + i, z + j); if (free) { px = x; pz = z; } }
        Check(px > 0, "the arena has open ground for it (cell " + px + ", " + pz + ")"); if (px < 0) yield break;
        int water = data.GroundIndexOf("project_n:water"), dry = data.GroundAt(px, pz); if (water < 0) water = data.GroundIndexOf("project_n:void"); Check(water >= 0, "the arena knows a ground nobody walks on (" + string.Join(" ", data.Palette) + ")"); if (water < 0) yield break;
        const int outer = half + 2; Ground(px - outer, pz - outer, px + outer, pz + outer, water); Ground(px - half, pz - half, px + half, pz + half, dry); Check(lease.Source.Blocks(px + half + 1, pz) && !lease.Source.Blocks(px, pz), "the island is laid");
        int x0 = px, x1 = px, z0 = pz, z1 = pz; while (!lease.Source.Blocks(x0 - 1, pz)) x0--; while (!lease.Source.Blocks(x1 + 1, pz)) x1++; while (!lease.Source.Blocks(px, z0 - 1)) z0--; while (!lease.Source.Blocks(px, z1 + 1)) z1++;
        // exactly on a corner of four cells, on purpose: there every third open line of sight to a target was called blocked (found here, mended 2026-12-25)
        var middle = new Vector3((x0 + x1 + 1) / 2 * data.CellSize, player.transform.position.y, (z0 + z1 + 1) / 2 * data.CellSize); double full = player.GetCurrent(PNContentIds.Health);
        void Hold() { player.SetCurrent(PNContentIds.Health, full); if (Flat(player.transform.position, middle) > .05f) { var b = player.GetComponent<Rigidbody>(); if (b != null) { b.position = middle; b.linearVelocity = Vector3.zero; } player.transform.position = middle; } }
        bool Wet(Vector3 p) => lease.Source.Blocks(Mathf.FloorToInt(p.x / data.CellSize), Mathf.FloorToInt(p.z / data.CellSize));
        // They see six metres far and only what no wall hides: a place at the shore from where the player is seen, two metres from the next one.
        var spots = new List<Vector3>();
        for (int turn = 0; turn < 360 && spots.Count < all.Length; turn += 5)
        {
            var along = Quaternion.Euler(0, turn, 0) * Vector3.forward; float far = 2; while (!Wet(middle + along * far)) far += .1f; while (Wet(middle + along * far)) far += .1f; var at = middle + along * (far + .3f);
            if (!Wet(at) && far < 5.4f && spots.All(s => Flat(s, at) > 2) && PNGridSight.Clear(data, at.x, at.z, middle.x, middle.z)) spots.Add(at);
        }
        Check(spots.Count == all.Length, "there is a place at the shore for each of them (" + string.Join(", ", spots.Select(s => Flat(s, middle).ToString("0.0"))) + " m out)"); if (spots.Count < all.Length) yield break;
        // Everybody at the height it stands at: one put a hand's breadth lower is inside the floor, and falls out of the world.
        for (int i = 0; i < all.Length; i++) { var at = spots[i]; at.y = Mathf.Max(all[i].transform.position.y, player.transform.position.y) + .02f; spots[i] = at; }
        // whoever is in the middle of a skill (some carry the body) is put there again until it is over
        float settle = Time.time, calm = Time.time; while (Time.time - settle < 12 && Time.time - calm < .4f) { Hold(); for (int i = 0; i < all.Length; i++) { var b = all[i].GetComponent<Rigidbody>(); b.position = spots[i]; b.linearVelocity = Vector3.zero; all[i].transform.position = spots[i]; if (Jumping(all[i])) calm = Time.time; } Physics.SyncTransforms(); yield return null; }
        { var host = controller.Host; for (int i = 0; i <= 12; i++) Note("cell +" + i + ": ground " + data.Palette[data.GroundAt(px + i, pz)] + ", terrain " + host.TerrainAt(px + i, pz) + ", blocked " + lease.Source.Blocks(px + i, pz) + ", at -.2/0/.2 " + host.TerrainAtPoint(middle.x + i * .5f - .2f, middle.z) + "/" + host.TerrainAtPoint(middle.x + i * .5f, middle.z) + "/" + host.TerrainAtPoint(middle.x + i * .5f + .2f, middle.z)); }
        string Feet(PNEnemyStat x) { var p = x.transform.position; int cx = Mathf.FloorToInt(p.x / data.CellSize), cz = Mathf.FloorToInt(p.z / data.CellSize); return " at " + (p.x - middle.x).ToString("0.00") + " " + (p.z - middle.z).ToString("0.00") + " falls " + (x.GetComponent<PNTraversal>()?.Falls ?? -1) + " terrain " + controller.Host.TerrainAt(cx, cz) + "/" + controller.Host.TerrainAtPoint(p.x, p.z) + " blocked " + lease.Source.Blocks(cx, cz) + " radius " + (x.GetComponent<PNEnemyMove>().NavigationRequest?.BodyRadius ?? 0).ToString("0.00"); }
        string Mind(PNEnemyStat x)
        {
            var skill = x.GetComponent<PNBehaviorSkill>(); var behavior = x.GetComponentInChildren<PNEnemyBehavior>(); var held = behavior?.GetType().GetField("target", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(behavior) as PNStat; var clock = x.GetComponent<EveTimeScale>();
            var move = x.GetComponent<PNEnemyMove>().NavigationRequest;
            return " height " + x.transform.position.y.ToString("0.00") + " player " + player.transform.position.y.ToString("0.00") + ", walk " + (move == null ? "none" : move.Status + " asked " + move.PathAttempts) + ", at " + (x.transform.position.x - middle.x).ToString("0.00") + " " + (x.transform.position.z - middle.z).ToString("0.00") + ", health " + x.GetCurrent(PNContentIds.Health).ToString("0") + ", thinks " + skill.CanExecuteBehavior + ", acts " + skill.IsExecutingEnemyAction + ", behavior " + skill.ActiveBehaviorId + ", can move " + x.GetComponent<PNEnemyMove>().CanMove + ", clock " + (clock == null ? "-" : clock.DeltaTime.ToString("0.000")) + ", target " + (held == null ? "none" : held.name + " " + Flat(held.transform.position, x.transform.position).ToString("0.0") + " m") + ", sees " + (x.GetComponent<PNEntityRole>()?.Vision ?? 0) + " m, clear " + PNGridSight.Clear(data, x.transform.position.x, x.transform.position.z, player.transform.position.x, player.transform.position.z) + ", hostile " + x.Targets(player) + ", eligible " + PNTargetSelector.IsAggroEligible(player);
        }
        Hold(); Physics.SyncTransforms(); foreach (var x in all) Note(x.CharacterDefinitionId + Feet(x)); yield return null; yield return new WaitForFixedUpdate(); foreach (var x in all) Note("a step later " + x.CharacterDefinitionId + Feet(x)); Time.timeScale = 2;
        var trace = new List<string>(); var followed = new Dictionary<PNEnemyStat, (PNEnemyNavigationRequest request, string what)>(); var ends = new Dictionary<PNEnemyStat, int>(); var last = new Dictionary<PNEnemyStat, PNEnemyNavigationRequest>(); var waited = new HashSet<PNEnemyStat>(); var casts = all.ToDictionary(x => x, x => x.GetComponent<PNBehaviorSkill>().CastCount); bool inside = false;
        int searched = lease.SearchedRoutes; float from = Time.time, look = 0;
        while (Time.time - from < 25)
        {
            Hold(); if (Time.time - from > look) { look += 3; foreach (var x in all) trace.Add(Time.time.ToString("0.00") + " " + x.CharacterDefinitionId + Mind(x)); }
            foreach (var x in all)
            {
                if (x == null) continue; var r = x.GetComponent<PNEnemyMove>().NavigationRequest; if (r == null) continue;
                followed.TryGetValue(x, out var old); if (old.request != r || old.what != r.Status + "/" + r.PathAttempts) { if (old.request != null && old.request != r) trace.Add(Time.time.ToString("0.00") + " " + x.CharacterDefinitionId + " " + old.request.Id + " was left as " + old.request.Status + " " + old.request.EndReason + " " + old.request.Diagnostic); var at = x.transform.position - middle; trace.Add(Time.time.ToString("0.00") + " " + x.CharacterDefinitionId + " " + r.Id + " " + r.Status + " asked " + r.PathAttempts + " short " + r.Short + " queued " + r.Queued + " pending " + r.Pending + " needs " + r.NeedsPath + " held " + r.Held + " retries " + r.Retries + " corners " + (r.Route?.Length ?? 0) + " at " + at.x.ToString("0.00") + " " + at.z.ToString("0.00") + " searches " + lease.SearchedRoutes); followed[x] = (r, r.Status + "/" + r.PathAttempts); } if (r.Status == PNEnemyNavigationStatus.Waiting) waited.Add(x);
                if (r.IsTerminal && (!last.TryGetValue(x, out var before) || before != r)) { last[x] = r; if (r.Status == PNEnemyNavigationStatus.NoPath || r.Status == PNEnemyNavigationStatus.Stuck) ends[x] = (ends.TryGetValue(x, out int n) ? n : 0) + 1; }
                var p = x.transform.position - middle; inside |= !Jumping(x) && (Wet(x.transform.position) || Mathf.Abs(p.x) < 2.2f && Mathf.Abs(p.z) < 2.2f);
            }
            yield return null;
        }
        File.WriteAllLines(Path.Combine(output, "trace.txt"), trace); foreach (var x in all) Note("in the end " + x.CharacterDefinitionId + Feet(x) + Mind(x));
        foreach (var x in all) { var r = x.GetComponent<PNEnemyMove>().NavigationRequest; Note(x.CharacterDefinitionId + ": waited " + waited.Contains(x) + ", casts " + (x.GetComponent<PNBehaviorSkill>().CastCount - casts[x]) + ", ended without a way " + (ends.TryGetValue(x, out int n) ? n : 0) + ", now " + (r == null ? "no walk" : r.Status.ToString()) + ", " + Flat(x.transform.position, middle).ToString("0.0") + " m from the player"); }
        Check(all.All(x => x.transform.position.y > -1), "everybody stands on the floor (" + string.Join(" ", all.Select(x => x.transform.position.y.ToString("0.00"))) + ")");
        Check(!inside, "nobody walks over the water"); Check(all.Count(x => waited.Contains(x)) >= 3, "those that have to come nearer stand at the shore and wait (" + all.Count(x => waited.Contains(x)) + " of 6)"); Check(all.Where(Fights).All(x => waited.Contains(x) || x.GetComponent<PNBehaviorSkill>().CastCount > casts[x]), "every kind that fights waits there or strikes across"); Check(lease.SearchedRoutes - searched <= all.Length * 25, "no kind keeps searching (" + (lease.SearchedRoutes - searched) + " searches of six monsters in 25 s)");
        Check(ends.Values.Sum() <= 12, "and none falls into asking and failing without end (" + ends.Values.Sum() + ")");
        yield return new WaitForEndOfFrame(); var shot = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, "waiting.png"), shot.EncodeToPNG()); Destroy(shot);
        // bridges on all four sides (nobody has to walk round a corner, which is out of their sight)
        Ground(px - 2, pz - outer - 4, px + 2, pz + outer + 4, dry); Ground(px - outer - 4, pz - 2, px + outer + 4, pz + 2, dry); casts = all.ToDictionary(x => x, x => x.GetComponent<PNBehaviorSkill>().CastCount); var came = new HashSet<PNEnemyStat>(); from = Time.time;
        trace.Add("---- bridges"); look = 0;
        while (Time.time - from < 25) { Hold(); if (Time.time - from > look) { look += 2; foreach (var x in all) trace.Add(Time.time.ToString("0.00") + " " + x.CharacterDefinitionId + Mind(x)); } foreach (var x in all) { var p = x.transform.position - middle; if (Mathf.Abs(p.x) < 2.2f && Mathf.Abs(p.z) < 2.2f) came.Add(x); } yield return null; }
        File.WriteAllLines(Path.Combine(output, "trace.txt"), trace);
        foreach (var x in all) Note(x.CharacterDefinitionId + ": came in " + came.Contains(x) + ", casts " + (x.GetComponent<PNBehaviorSkill>().CastCount - casts[x]) + ", " + Flat(x.transform.position, middle).ToString("0.0") + " m from the player");
        var fighters = all.Where(Fights).ToArray();
        Check(fighters.All(x => came.Contains(x) || x.GetComponent<PNBehaviorSkill>().CastCount > casts[x]), "with bridges, every kind that fights comes over or strikes from where it stands");
        yield return new WaitForEndOfFrame(); shot = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, "entered.png"), shot.EncodeToPNG()); Destroy(shot);
        if (dummies > 0) Note("the Starherald blessed a training dummy that has no walking speed: " + dummies + " logged");
        Check(errors == 0, "no errors in the log (" + errors + ")");
    }
}
#endif
