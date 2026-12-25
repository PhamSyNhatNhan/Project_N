#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// Fixture for Docs/GroundSurfacePlan.md GS3 (Play Mode in the main Editor, no scene file touched, nothing saved): the production content and the flat grid test world, edited through the gateway into a diagonal
// river of stone (diagonal banks) and a round lake of stone made of four 2 x 2 arcs meeting at a chunk corner. Then: the barriers follow the polygons (rays stop on the diagonal and on the arc), real bodies driven into the
// banks stop at the polygon edge plus their radius and slide along it, the fall rule reads the exact point (a body over stone in a land cell falls back, a body on land in a stone cell does not), a flyer crosses
// the lake and falls back when its push ends, and a real enemy finds its way around the lake and along the river bank without ever standing on stone. Start it with `PNGroundRulesPlayReview.Begin(outputDirectory)`
// in Play Mode (or the trigger file `.utmp/GroundRulesTrigger.txt`: line 1 the output directory, line 2 optionally the ground of the river and lake, e.g. `project_n:water` (GS9)); read `results.txt`. Check texts say stone for whichever ground it is.
public sealed class PNGroundRulesPlayReview : MonoBehaviour
{
    public static event Action<bool, string> Finished;
    private const int L = PNGroundLimits.Lattice;
    private static readonly Vector2 LakeCentre = new Vector2(16, 16);
    private const float LakeRadius = 4f, BodyRadius = .2f;
    private readonly List<string> evidence = new List<string>();
    private readonly List<GameObject> actors = new List<GameObject>();
    private static readonly System.Reflection.FieldInfo RouteField = typeof(PNEnemyNavigationRequest).GetField("Route", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    private long nextEntity = 993700;
    private EveEntityPreparationScheduler scheduler;
    private PNWorldRuntime worlds;
    private EveSessionContext session;
    private PNGridReviewRuntime runtime;
    private EveWorldContext world;
    private PNGridWorldHost host;
    private PNGridWorldData data;
    private Camera camera;
    private string output;
    private string barrierGround = "project_n:stone"; private EveId barrier = PNTerrainIds.Rock;
    private int errors, checks;
    private float previousTimeScale; private int previousFrameRate, previousVSync; private bool previousBackground;

#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin()
    {
        var trigger = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "GroundRulesTrigger.txt");
        if (!File.Exists(trigger)) return;
        var lines = File.ReadAllText(trigger).Trim().Split('\n'); File.Delete(trigger);
        Begin(lines[0].Trim(), lines.Length > 1 ? lines[1].Trim() : null);
    }
#endif

    public static void Begin(string directory, string ground = null)
    {
        if (!Application.isPlaying) throw new InvalidOperationException("Start the ground rules review in Play Mode.");
        var root = new GameObject("Ground Rules Review"); DontDestroyOnLoad(root);
        var review = root.AddComponent<PNGroundRulesPlayReview>(); if (!string.IsNullOrEmpty(ground)) review.barrierGround = ground; review.Go(directory);
    }

    private void Go(string directory)
    {
        output = directory; Directory.CreateDirectory(output);
        previousTimeScale = Time.timeScale; previousFrameRate = Application.targetFrameRate; previousVSync = QualitySettings.vSyncCount; previousBackground = Application.runInBackground;
        Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0; Application.runInBackground = true;
        Application.logMessageReceived += Logged;
        var cameraObject = new GameObject("Ground rules camera"); cameraObject.transform.SetParent(transform);
        camera = cameraObject.AddComponent<Camera>(); camera.orthographic = true; camera.orthographicSize = 16.5f; camera.transform.position = new Vector3(16, 40, 16); camera.transform.rotation = Quaternion.Euler(90, 0, 0);
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.07f, .09f, .13f); camera.enabled = false;
        StartCoroutine(Drive(Run()));
    }

    private void Check(bool ok, string name) { checks += ok ? 1 : 0; evidence.Add((ok ? "PASS " : "FAIL ") + name); if (!ok) throw new Exception(name); }
    private void Note(string text) => evidence.Add("NOTE " + text);
    private void Logged(string message, string stack, LogType type)
    {
        if (type != LogType.Error && type != LogType.Exception) return;
        errors++; File.AppendAllText(Path.Combine(output, "errors.txt"), message + "\n" + stack + "\n");
    }
    private void Update() { if (scheduler != null && (session?.IsActive == true || EveRegistrySession.State == EveSessionState.Stopping)) scheduler.AdvanceFrame(); }

    private IEnumerator Drive(IEnumerator routine)
    {
        var stack = new Stack<IEnumerator>(); stack.Push(routine); Exception failure = null;
        while (stack.Count > 0)
        {
            object yielded = null; bool more = false;
            try { more = stack.Peek().MoveNext(); if (more) yielded = stack.Peek().Current; }
            catch (Exception e) { failure = e; break; }
            if (!more) { stack.Pop(); continue; }
            if (yielded is IEnumerator nested) stack.Push(nested); else yield return yielded;
        }
        if (failure != null) { evidence.Add("FAIL " + failure); Debug.LogWarning("Ground rules review failure: " + failure); }
        Time.timeScale = previousTimeScale;
        foreach (var actor in actors.Where(x => x != null))
        { try { actor.GetComponent<EveEntityLoader>()?.Unload(); actor.GetComponent<EveEntityIdentity>()?.ResetIdentity(); } catch (Exception e) { failure = failure ?? e; evidence.Add("CLEANUP " + e); } Destroy(actor); }
        actors.Clear();
        if (world != null && failure != null) { try { worlds?.Unload(world); } catch (Exception e) { evidence.Add("UNLOAD " + e); } }
        try { runtime?.EndSession(); } catch (Exception e) { failure = failure ?? e; evidence.Add("STOP " + e); }
        float deadline = Time.realtimeSinceStartup + 10;
        while (EveRegistrySession.State != EveSessionState.Stopped && Time.realtimeSinceStartup < deadline) { EveRegistrySession.PumpCleanup(); yield return null; }
        try { if (EveRegistrySession.State == EveSessionState.Stopped) runtime?.UnloadContent(); } catch (Exception e) { failure = failure ?? e; evidence.Add("CONTENT CLEANUP " + e); }
        PNGroundView.CameraOverride = null;
        Application.logMessageReceived -= Logged;
        Application.targetFrameRate = previousFrameRate; QualitySettings.vSyncCount = previousVSync; Application.runInBackground = previousBackground;
        bool pass = failure == null && errors == 0 && EveRegistrySession.State == EveSessionState.Stopped;
        evidence.Add($"RESULT {(pass ? "PASS" : "FAIL")} checks={checks} errors={errors} session={EveRegistrySession.State}");
        File.WriteAllLines(Path.Combine(output, "results.txt"), evidence);
        Finished?.Invoke(pass, output); Destroy(gameObject);
    }

    private IEnumerator Until(Func<bool> condition, float seconds, string name)
    {
        float deadline = Time.realtimeSinceStartup + seconds;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Check(condition(), name);
    }

    private void Capture(string name)
    {
        var texture = RenderTexture.GetTemporary(1024, 1024, 24); var previous = RenderTexture.active; Texture2D image = null;
        try
        {
            camera.targetTexture = texture; camera.Render(); RenderTexture.active = texture;
            image = new Texture2D(1024, 1024, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, 1024, 1024), 0, 0); image.Apply();
            File.WriteAllBytes(Path.Combine(output, name + ".png"), image.EncodeToPNG());
        }
        finally { if (image != null) Destroy(image); camera.targetTexture = null; RenderTexture.active = previous; RenderTexture.ReleaseTemporary(texture); }
    }

    // A shape of the world's palette: the first whose id starts with `prefix` and that covers every `inside` point and none of the `outside` points of its frame (lattice units).
    private int FindShape(string prefix, (int x, int z)[] inside, (int x, int z)[] outside)
    {
        for (int i = 1; i < data.Shapes.Count; i++)
        {
            var s = data.Shapes[i]; if (!s.Id.StartsWith(prefix, StringComparison.Ordinal) || s.Variants != 1) continue;
            if (inside.All(p => s.Contains(0, p.x, p.z)) && outside.All(p => !s.Contains(0, p.x, p.z))) return i;
        }
        throw new Exception("no shape " + prefix + " covers " + string.Join(" ", inside) + " and not " + string.Join(" ", outside));
    }

    private IEnumerator Run()
    {
        Check(Application.isPlaying && EveRegistrySession.State == EveSessionState.Stopped, "starts in Play Mode with no running session");
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridReviewRuntime>(); runtime.Documents = documents;
        runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context;
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler);
        gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session);
        PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));   // the review runtime publishes no packs: without this every ground is a placeholder colour
        world = worlds.Create(PNGridIds.SandboxTestFlat);
        float readyDeadline = Time.realtimeSinceStartup + 60;
        while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < readyDeadline) yield return null;
        if (!world.CanExecute) throw new Exception("the flat grid world did not become ready: " + world.State + " " + (world.Failure ?? world.FirstFailure));
        var build = worlds.Get(world); data = build.GridWorld; host = build.Slots[0].Roots[0].GetComponent<PNGridWorldHost>();
        var controller = PNGridWorldController.Find(world);
        Check(data.Width == 64 && data.Depth == 64 && data.ChunkCount == 4 && host != null && controller != null, "the flat world is 64 x 64 cells of 0.5 m in 4 chunks, with its host and edit gateway");
        Check(host.BarrierBoxCount == 0 && host.BarrierPrismCount == 0, "a world of land only has no barrier");

        // ---- a changed ground sharpness bakes the loaded world again ----
        var view = host.GetComponent<PNGroundView>();
        Check(view != null && PNGroundView.Live.Contains(view), "the world has a live ground view");
        PNGroundView.CameraOverride = camera;   // the review has no view camera: without this, edits would leave the pictures stale
        var middle = new Vector3(16, 0, 16);
        yield return view.Prepare(middle);
        float fullDensity = view.PixelsPerMetre; int fullPixels = view.ChunkPixels;
        Check(view.Resident > 0, "pictures are baked at " + fullDensity + " px/m (" + fullPixels + " px a chunk)");
        view.Suspend();
        Check(view.Suspended && view.Resident == 0, "suspending gives every picture back");
        while (!PNGroundLooks.Prepare(session.Registry, PNGroundLooks.PictureSizeFor(16), 8)) yield return null;
        view.Resume(16); yield return view.Prepare(middle);
        Check(!view.Suspended && view.PixelsPerMetre == 16 && view.ChunkPixels == Mathf.RoundToInt(fullPixels * 16 / fullDensity) && view.PictureOf(0) != null && view.PictureOf(0).width == view.PicturePixels,
            "resumed at 16 px/m with smaller pictures (" + view.ChunkPixels + " px)");
        Check(PNGroundDetailApply.Request(), "the apply step starts for a loaded grid world");
        yield return Until(() => !PNGroundDetailApply.Busy && !view.Suspended && view.Resident > 0, 60, "the apply step finishes");
        Note("after apply: " + view.PixelsPerMetre + " px/m, chunk " + view.ChunkPixels + ", picture " + (view.PictureOf(0) != null ? view.PictureOf(0).width : -1) + ", looks " + PNGroundLooks.Count + ", resident " + view.Resident + ", views " + PNGroundView.Live.Count);
        Check(view.PixelsPerMetre == PNGroundView.Density && view.PictureOf(0).width == view.PicturePixels && PNGroundLooks.Count > 0, "it ends at the density in force (" + PNGroundView.Density + " px/m)");

        // ---- the river and the lake, through the gateway ----
        int stone = data.GroundIndexOf(barrierGround); barrier = session.Registry.Grounds().Get(EveId.Parse(barrierGround)).Terrain;
        Note("river and lake of " + barrierGround + ", terrain " + barrier);
        int neHalf = FindShape("project_n:shape.diag_", new[] { (L - 8, L - 8) }, new[] { (8, 8) });
        int swHalf = FindShape("project_n:shape.diag_", new[] { (8, 8) }, new[] { (L - 8, L - 8) });
        int c = 8, far = 2 * L - 8, mid = 343;   // 343 = 1.9 ground cells / sqrt 2: inside a convex quarter disc of radius 2 cells around the corner, outside a concave one
        int arcNE = FindShape("project_n:shape.arc2_", new[] { (c, c), (mid, mid) }, new[] { (far, far) });
        int arcNW = FindShape("project_n:shape.arc2_", new[] { (2 * L - c, c), (2 * L - mid, mid) }, new[] { (2 * L - far, far) });
        int arcSE = FindShape("project_n:shape.arc2_", new[] { (c, 2 * L - c), (mid, 2 * L - mid) }, new[] { (far, 2 * L - far) });
        int arcSW = FindShape("project_n:shape.arc2_", new[] { (2 * L - c, 2 * L - c), (2 * L - mid, 2 * L - mid) }, new[] { (2 * L - far, 2 * L - far) });
        Note("shapes: NE half " + data.Shapes[neHalf].Id + ", SW half " + data.Shapes[swHalf].Id + ", lake " + data.Shapes[arcNE].Id + " " + data.Shapes[arcNW].Id + " " + data.Shapes[arcSE].Id + " " + data.Shapes[arcSW].Id);
        var stacks = new PNGridEditBatch(); var shapes = new PNGridEditBatch(); int f = data.GroundFactor;
        for (int gz = 0; gz < data.GroundRows; gz++) for (int gx = 0; gx < data.GroundColumns; gx++)
        {
            var bottom = data.Layer(gx, gz, 0); int s = gx + gz;
            // The river: stone where x + z is 8..14 m; the banks are diagonals.
            if (s == 4 || s == 5) stacks.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { bottom, PNGroundLayer.Square((ushort)stone) }));
            else if (s == 3) stacks.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { bottom, new PNGroundLayer((ushort)stone, (byte)neHalf) }));
            else if (s == 6) stacks.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { bottom, new PNGroundLayer((ushort)stone, (byte)swHalf) }));
            // The lake: four 2 x 2 frames around (16, 16) m = ground cell 8, so it sits on the corner of the four chunks.
            else if (gx >= 6 && gx < 10 && gz >= 6 && gz < 10) stacks.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { bottom, PNGroundLayer.Square((ushort)stone) }));
        }
        shapes.Add(PNGridEdit.Shape(8 * f, 8 * f, 1, arcNE)).Add(PNGridEdit.Shape(6 * f, 8 * f, 1, arcNW)).Add(PNGridEdit.Shape(8 * f, 6 * f, 1, arcSE)).Add(PNGridEdit.Shape(6 * f, 6 * f, 1, arcSW));
        double barrierBefore = host.BarrierMilliseconds;
        Check(controller.Editor.Submit(stacks).Accepted, "the river and the lake's stone are accepted by the gateway");
        controller.Pump(); controller.Pump();
        Check(controller.Editor.Submit(shapes).Accepted, "the four 2 x 2 arcs of the lake are accepted");
        controller.Pump(); controller.Pump(); PNWorldNavigation.ForSession(session).FlushChanges();
        yield return Until(() => host.PendingChunks == 0 && controller.Editor.QueuedCells == 0, 5, "the edited chunks are rebuilt");
        Check(controller.Editor.RejectedEdits == 0, "no edit was rejected");
        Note("barriers: " + host.BarrierBoxCount + " boxes, " + host.BarrierPrismCount + " slanted prisms over 4 chunks; building them took " + (host.BarrierMilliseconds - barrierBefore).ToString("F2") + " ms in the rebuild");
        // Every border here is slanted: the river's banks are diagonals and the lake is four arcs whose straight legs meet stone; the band ends at the world's edge, which is no border.
        Check(host.BarrierPrismCount > 0 && host.BarrierBoxCount == 0, "the slanted borders (diagonals, arcs) are prisms, and there is no axis-aligned border on this map");
        var lakeCentre = new Vector3(LakeCentre.x, 0, LakeCentre.y);
        Check(host.TerrainAtPoint(16, 16) == barrier && host.TerrainAtPoint(16, 12.05f) == barrier && host.TerrainAtPoint(16, 11.95f) == PNTerrainIds.Land && host.TerrainAtPoint(20.05f, 16) == PNTerrainIds.Land && host.TerrainAtPoint(19.95f, 16) == barrier, "the lake is round: stone up to 4 m from its centre");
        Check(host.TerrainAtPoint(7.1f, 7.1f) == PNTerrainIds.Land && host.TerrainAtPoint(6.9f, 6.9f) == barrier && host.TerrainAtPoint(4.1f, 4.1f) == barrier && host.TerrainAtPoint(3.9f, 3.9f) == PNTerrainIds.Land, "the river is stone where x + z is 8 to 14 m");
        yield return null;
        Capture("river-and-lake");

        // ---- barriers on the polygons ----
        int rockLayer = host.BarrierLayers[barrier];
        var physics = world.PhysicsOwner.GetPhysicsScene();
        bool lakeHit = physics.Raycast(new Vector3(16, 1, 8), Vector3.forward, out var lakeRay, 10, 1 << rockLayer, QueryTriggerInteraction.Ignore);
        Check(lakeHit && Mathf.Abs(lakeRay.point.z - 12f) < .03f, "a ray along the floor towards the lake stops on the rock barrier at the arc (z " + (lakeHit ? lakeRay.point.z.ToString("F3") : "none") + ", edge 12.000)");
        var diagonal = new Vector3(-1, 0, -1).normalized;
        bool riverHit = physics.Raycast(new Vector3(11, 1, 11), diagonal, out var riverRay, 10, 1 << rockLayer, QueryTriggerInteraction.Ignore);
        Check(riverHit && Mathf.Abs(riverRay.point.x + riverRay.point.z - 14f) < .03f, "a ray towards the river stops on the rock barrier at the diagonal bank (x + z " + (riverHit ? (riverRay.point.x + riverRay.point.z).ToString("F3") : "none") + ", edge 14.000)");
        bool sideHit = physics.Raycast(new Vector3(20.3f, 1, 16.3f), new Vector3(-1, 0, 0), out var sideRay, 10, 1 << rockLayer, QueryTriggerInteraction.Ignore);
        float expectedSide = 16 + Mathf.Sqrt(LakeRadius * LakeRadius - .3f * .3f);
        Check(sideHit && Mathf.Abs(sideRay.point.x - expectedSide) < .03f, "a ray from the east stops at the arc too (x " + (sideHit ? sideRay.point.x.ToString("F3") : "none") + ", circle " + expectedSide.ToString("F3") + ")");

        // ---- bodies driven into the banks ----
        yield return Push("lake from the south", new Vector3(16, .02f, 9), new Vector3(0, 0, 1), 2f, p => Vector2.Distance(new Vector2(p.x, p.z), LakeCentre), LakeRadius + BodyRadius, .08f);
        yield return Push("lake from the south-west", new Vector3(10, .02f, 10.5f), new Vector3(1, 0, 1).normalized, 2f, p => Vector2.Distance(new Vector2(p.x, p.z), LakeCentre), LakeRadius + BodyRadius, .08f);
        yield return Push("river bank head on", new Vector3(10, .02f, 10), diagonal, 2f, p => (p.x + p.z - 14f) / Mathf.Sqrt(2), BodyRadius, .08f);
        yield return Slide("along the river bank", new Vector3(11, .02f, 5), new Vector3(-1f, 0, .3f).normalized, p => (p.x + p.z - 14f) / Mathf.Sqrt(2), BodyRadius, (from, to) => to.x < from.x - 1.5f && to.z > from.z + 1f);
        yield return Slide("round the lake", new Vector3(16.6f, .02f, 9), new Vector3(.25f, 0, 1).normalized, p => Vector2.Distance(new Vector2(p.x, p.z), LakeCentre) - LakeRadius, BodyRadius, (from, to) => to.x > from.x + .8f);

        // ---- the fall rule reads the exact point ----
        Vector3 stoneInLand = default, landInStone = default; bool foundA = false, foundB = false;
        for (int z = 0; z < data.Depth && !(foundA && foundB); z++) for (int x = 0; x < data.Width && !(foundA && foundB); x++)
        {
            bool landCell = host.TerrainAt(x, z) == PNTerrainIds.Land;
            for (int k = 1; k < 8; k++) for (int j = 1; j < 8; j++)
            {
                float px = (x + k / 8f) * data.CellSize, pz = (z + j / 8f) * data.CellSize; var at = host.TerrainAtPoint(px, pz);
                if (!foundA && landCell && at == barrier && Vector2.Distance(new Vector2(px, pz), LakeCentre) < LakeRadius - .02f) { stoneInLand = new Vector3(px, .02f, pz); foundA = true; }
                if (!foundB && !landCell && host.TerrainAt(x, z) == barrier && at == PNTerrainIds.Land && Vector2.Distance(new Vector2(px, pz), LakeCentre) > LakeRadius + .05f) { landInStone = new Vector3(px, .02f, pz); foundB = true; }
            }
        }
        Check(foundA && foundB, "the lake's rim has points of stone in land cells and points of land in stone cells");
        Note("stone point in a land cell (" + stoneInLand.x.ToString("F3") + ", " + stoneInLand.z.ToString("F3") + "); land point in a stone cell (" + landInStone.x.ToString("F3") + ", " + landInStone.z.ToString("F3") + ")");
        {
            var body = Body("fall over stone", new Vector3(16, .02f, 9), out var traversal, out var rigidbody);
            rigidbody.isKinematic = true;   // the points are next to the barrier: no depenetration may move the body before the rule looks at it
            yield return Settle(10);
            Check(traversal.HasSafePoint && traversal.Falls == 0, "a walker on land has a safe point and has not fallen");
            Teleport(rigidbody, stoneInLand);
            yield return Until(() => traversal.Falls > 0, 2, "a walker put on a stone point of a land cell falls back (the rule reads the point, not the cell)");
            var back = rigidbody.position;
            Check(host.TerrainAtPoint(back.x, back.z) == PNTerrainIds.Land, "and it is back on land at (" + back.x.ToString("F2") + ", " + back.z.ToString("F2") + ")");
            int falls = traversal.Falls;
            Teleport(rigidbody, landInStone);
            yield return Settle(20);
            Check(traversal.Falls == falls, "a walker on a land point of a stone cell does not fall");
            Kill(body);
        }
        {
            // The flyer: air locomotion over the lake (the rock barrier is not its wall), then the push ends over stone.
            var body = Body("flyer", new Vector3(16, .02f, 9), out var traversal, out var rigidbody);
            yield return Settle(10);
            int handle = traversal.Push(PNTerrainIds.Air);
            for (int i = 0; i < 150 && rigidbody.position.z < 16; i++) { Drive(rigidbody, Vector3.forward, 3f); yield return new WaitForFixedUpdate(); }
            Drive(rigidbody, Vector3.zero, 0); yield return Settle(3);
            Check(rigidbody.position.z >= 15.5f && traversal.Falls == 0, "a flyer crosses the lake's rim (z " + rigidbody.position.z.ToString("F2") + ") and does not fall");
            traversal.Pop(handle);
            yield return Until(() => traversal.Falls > 0, 2, "when its push ends over the lake it falls back");
            var back = rigidbody.position;
            Check(host.TerrainAtPoint(back.x, back.z) == PNTerrainIds.Land && host.TerrainAt(Mathf.FloorToInt(back.x / data.CellSize), Mathf.FloorToInt(back.z / data.CellSize)) == PNTerrainIds.Land, "onto a land cell centre at (" + back.x.ToString("F2") + ", " + back.z.ToString("F2") + ")");
            Kill(body);
        }

        // ---- the ground changes under a standing body: its last safe cell is the very one that is gone ----
        {
            const int gx = 12, gz = 12; var kept = data.Layer(gx, gz, 0); float side = f * data.CellSize; var at = new Vector3((gx + .5f) * side, .02f, (gz + .5f) * side);
            IEnumerator Lay(bool wet)
            {
                var edit = new PNGridEditBatch(); edit.Add(PNGridEdit.GroundStack(gx * f, gz * f, wet ? new[] { kept, PNGroundLayer.Square((ushort)stone) } : new[] { kept }));
                Check(controller.Editor.Submit(edit).Accepted, wet ? "stone is laid over one ground cell" : "and taken away again"); controller.Pump(); controller.Pump();
                yield return Until(() => host.PendingChunks == 0 && controller.Editor.QueuedCells == 0, 5, "the chunk is rebuilt");
            }
            bool Dry(Vector3 p) => host.TerrainAtPoint(p.x, p.z) == PNTerrainIds.Land && !data.IsSolid(Mathf.FloorToInt(p.x / data.CellSize), Mathf.FloorToInt(p.z / data.CellSize));
            var body = Body("ground changes below", at, out var traversal, out var rigidbody);
            yield return Settle(10); Check(traversal.HasSafePoint && traversal.Falls == 0, "a walker stands on land");
            yield return Lay(true);
            yield return Until(() => traversal.Falls > 0, 2, "when the ground under it becomes stone the rule acts"); yield return Settle(20);
            var back = rigidbody.position; float off = Vector2.Distance(new Vector2(back.x, back.z), new Vector2(at.x, at.z));
            Check(traversal.Falls == 1 && Dry(back) && off < side, "once: it stands on the nearest land, " + off.ToString("F2") + " m away, not in the stone for ever (falls " + traversal.Falls + ")");
            Kill(body); yield return Lay(false);

            // A wall is built on the safe cell of a body that is in the air.
            body = Body("wall on the safe cell", at, out traversal, out rigidbody); yield return Settle(10);
            var safe = traversal.SafePoint; int sx = Mathf.FloorToInt(safe.x / data.CellSize), sz = Mathf.FloorToInt(safe.z / data.CellSize); int handle = traversal.Push(PNTerrainIds.Air);
            rigidbody.isKinematic = true; Teleport(rigidbody, new Vector3(16, .02f, 16)); yield return Settle(3);
            controller.Editor.Submit(new PNGridEditBatch().AddSolid(sx, sz, true)); controller.Pump(); controller.Pump(); Check(data.IsSolid(sx, sz) && traversal.Falls == 0, "a wall stands on the safe cell of a body that flies over the lake");
            traversal.Pop(handle); yield return Until(() => traversal.Falls > 0, 2, "when its flight ends it is put back"); yield return Settle(5); back = rigidbody.position;
            Check(traversal.Falls == 1 && Dry(back), "on land beside the lake, not into the wall: (" + back.x.ToString("F2") + ", " + back.z.ToString("F2") + ")");
            controller.Editor.Submit(new PNGridEditBatch().AddSolid(sx, sz, false)); controller.Pump(); controller.Pump(); Check(!data.IsSolid(sx, sz), "the wall is gone again"); Kill(body);
            PNWorldNavigation.ForSession(session).FlushChanges();
        }

        // ---- the edge of the world (Docs/ToolWorkPlan.md TW0): this map is land up to its rim ----
        yield return Edge("a walker going west", new Vector3(1, .02f, 20), Vector3.left, 3f, false);
        yield return Edge("a walker going south", new Vector3(20, .02f, 1), Vector3.back, 3f, false);
        yield return Edge("a walker going east", new Vector3(31, .02f, 12), Vector3.right, 3f, false);
        yield return Edge("a walker going north", new Vector3(12, .02f, 31), Vector3.forward, 3f, false);
        yield return Edge("a walker going into the corner", new Vector3(31, .02f, 31), new Vector3(1, 0, 1).normalized, 3f, false);
        yield return Edge("a flyer", new Vector3(31, .02f, 20), Vector3.right, 3f, true);
        yield return Edge("a body thrown at 60 m/s", new Vector3(26, .02f, 20), Vector3.right, 60f, false);
        {
            bool shot = physics.Raycast(new Vector3(30, 1, 20), Vector3.right, out _, 10, 1 << PNLayers.Wall, QueryTriggerInteraction.Ignore);
            Check(!shot, "a ray that looks for walls only (projectiles) does not meet the edge");
            var body = Body("put outside", new Vector3(30, .02f, 20), out var traversal, out var rigidbody);
            yield return Settle(10);
            Teleport(rigidbody, new Vector3(45, -6, 20));
            yield return Until(() => traversal.Falls > 0, 2, "a body put outside the world comes back");
            yield return Settle(10);
            var back = rigidbody.position;
            Check(Mathf.Abs(back.x - 30.25f) < .3f && Mathf.Abs(back.z - 20.25f) < .3f && back.y > -.1f && back.y < .5f, "to its last safe cell, on the floor: " + back.ToString("F2"));
            Kill(body);
            body = Body("born outside", new Vector3(-9, -3, 20), out traversal, out rigidbody);
            yield return Until(() => traversal.Falls > 0, 2, "a body that never stood inside is brought in");
            yield return Settle(10); back = rigidbody.position;
            Check(back.x > 0 && back.x < 1.5f && Mathf.Abs(back.z - 20) < 1.5f && back.y > -.1f, "to the nearest standable cell: " + back.ToString("F2"));
            Kill(body);
        }
        {
            // The same for a real enemy: its Move carries it back.
            var root = Enemy(new Vector3(30, .02f, 20), out _, out var traversal, out var loader);
            yield return Until(() => loader.IsReady, 20, "the enemy at the edge is loaded");
            yield return Settle(10);
            var rigidbody = root.GetComponent<Rigidbody>();
            Teleport(rigidbody, new Vector3(45, -6, 20));
            yield return Until(() => traversal.Falls > 0, 2, "a real enemy put outside the world comes back");
            yield return Settle(10);
            var back = rigidbody.position;
            Check(traversal.Falls == 1 && back.x > 29 && back.x < 31.8f && Mathf.Abs(back.z - 20) < 1 && back.y > -.1f && back.y < .5f, "once, to its last safe cell on the floor: " + back.ToString("F2"));
            loader.Unload(); Kill(root);
        }
        {
            // Dashes and every other skill motion are stopped by this sweep, whoever they are told to pass through.
            var body = Body("dash", new Vector3(30, .02f, 20), out _, out _);
            yield return Settle(3);
            var hits = new RaycastHit[16];
            float way = PNBodyMotion.Clip(body.scene, body.GetComponent<CapsuleCollider>(), body.transform, Vector3.right, 8f, PNMotionActorCollision.IgnoreAllActors, .03f, ref hits, out _);
            Check(way > 1.5f && way < 1.85f, "an 8 m dash from 2 m before the edge is cut to " + way.ToString("F2") + " m");
            Kill(body);
        }
        {
            var containers = new PNContainerService(session, Path.Combine(output, "profile")); var drops = new PNDropService(session, containers);
            try
            {
                var list = drops.Enable(world, controller.Placements, false, false, 1);
                var item = new PNItemStack(EveId.Parse("project_n:wood"), 1); bool inside = true;
                for (int k = 0; k < 20; k++) drops.Spawn(world, item, new Vector3(k % 2 == 0 ? 31.95f : .05f, 0, k % 3 == 0 ? 31.95f : .05f));
                foreach (var d in list.All) inside &= d.X >= .29f && d.Z >= .29f && d.X <= 31.71f && d.Z <= 31.71f;
                Check(inside && list.All.Any(), "what drops at the corners lies inside the world (" + list.All.Count() + " heaps)");
                // TW1: the short forms of `loot`, through a real break: an item with a count, and the thing itself (the torch item puts the torch down).
                PNPlaceableDefinition Broken(string id, Newtonsoft.Json.Linq.JToken loot) => new PNPlaceableDefinition(EveId.Parse(id), typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
                    new Newtonsoft.Json.Linq.JObject { ["footprint"] = new Newtonsoft.Json.Linq.JObject { ["width"] = 1, ["depth"] = 1 }, ["blocksPath"] = false, ["health"] = 1, ["loot"] = loot });
                int Held(string id) => list.All.Where(d => d.Stack.Item == EveId.Parse(id)).Sum(d => d.Stack.Count);
                int wood = Held("project_n:wood");
                bool put = controller.Placements.TryPlace(Broken("project_n:review_crate", new Newtonsoft.Json.Linq.JObject { ["item"] = "project_n:wood", ["count"] = 3 }), 40, 8, 0, out var crate, out var why);
                put &= controller.Placements.TryPlace(Broken("project_n:placeable_workbench", "self"), 44, 8, 0, out var bench, out var why2);
                Check(put, "two things are put down to be broken (" + why + why2 + ")");
                if (put)
                {
                    controller.Placements.Damage(crate.Id, 5); controller.Placements.Damage(bench.Id, 5);
                    Check(Held("project_n:wood") == wood + 3 && Held("project_n:workbench") == 1, "a broken thing drops the item it names (3 wood) and one with loot self drops the item that places it (1 workbench)");
                }
            }
            finally { drops.Dispose(); containers.Dispose(); }
        }

        // ---- a real enemy walks around the lake and along the river bank ----
        var lease = PNWorldNavigation.Find(world);
        Check(lease != null && !lease.TryProject(lakeCentre, .1f, out _) && lease.TryProject(new Vector3(16, 0, 9), .3f, out _), "the navigation has the lake as rock");
        Time.timeScale = 4f;
        yield return Walk(new Vector3(16, .02f, 9), new Vector3(16, 0, 23), "around the lake (16, 9) -> (16, 23)", 16f);
        yield return Walk(new Vector3(14.6f, .02f, .5f), new Vector3(.5f, 0, 14.6f), "along the river bank, 0.6 m from it", 0);
        yield return Walk(new Vector3(9.5f, .02f, 21.5f), new Vector3(22.5f, 0, 10.5f), "past the lake on the river side", 0);
        Time.timeScale = previousTimeScale;
        Capture("after-walks");

        // ---- cleanup ----
        bool done = false; float deadline = Time.realtimeSinceStartup + 10;
        while (!done && Time.realtimeSinceStartup < deadline) { done = worlds.Unload(world); if (!done) yield return null; }
        Check(done, "the world unloads"); world = null;
        yield return null; yield return null;
        int left = Resources.FindObjectsOfTypeAll<Mesh>().Count(m => m != null && m.name.StartsWith("barrier "));
        int surfaces = Resources.FindObjectsOfTypeAll<PhysicsMaterial>().Count(m => m != null && m.name == "barrier");
        Check(left == 0 && surfaces == 0, "no barrier mesh or barrier surface is left (" + left + ", " + surfaces + ")");
    }

    private GameObject Body(string name, Vector3 at, out PNTraversal traversal, out Rigidbody rigidbody)
    {
        var root = new GameObject("Ground rules body " + name) { layer = 7 }; root.SetActive(false); actors.Add(root);
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, world.PhysicsOwner); root.transform.position = at;
        var identity = root.AddComponent<EveEntityIdentity>(); identity.Assign(new EveEntityId(nextEntity++), EveId.Parse("project_n:starkeeper"), 0); identity.BindWorld(world, "main");
        rigidbody = root.AddComponent<Rigidbody>(); rigidbody.constraints = RigidbodyConstraints.FreezeRotation; rigidbody.interpolation = RigidbodyInterpolation.None;
        var capsule = root.AddComponent<CapsuleCollider>(); capsule.radius = BodyRadius; capsule.height = 1.4f; capsule.center = Vector3.up * .7f;
        traversal = PNTraversal.Begin(root, session.Registry, PNTerrainIds.Ground);
        root.SetActive(true);
        return root;
    }
    private void Kill(GameObject body) { if (body == null) return; actors.Remove(body); body.GetComponent<EveEntityIdentity>()?.ResetIdentity(); Destroy(body); }
    private static void Drive(Rigidbody body, Vector3 direction, float speed) => body.linearVelocity = new Vector3(direction.x * speed, body.linearVelocity.y, direction.z * speed);
    private static void Teleport(Rigidbody body, Vector3 at) { body.position = at; body.transform.position = at; if (!body.isKinematic) body.linearVelocity = Vector3.zero; Physics.SyncTransforms(); }
    private static IEnumerator Settle(int steps) { for (int i = 0; i < steps; i++) yield return new WaitForFixedUpdate(); }

    // Drives a body straight into a bank for `seconds`; it must stop with its centre `expected` from the edge (measured by `distance`), give or take `tolerance`, without falling.
    private IEnumerator Push(string name, Vector3 from, Vector3 direction, float seconds, Func<Vector3, float> distance, float expected, float tolerance)
    {
        var body = Body(name, from, out var traversal, out var rigidbody);
        yield return Settle(5);
        float least = float.MaxValue;
        for (float t = 0; t < seconds; t += Time.fixedDeltaTime) { Drive(rigidbody, direction, 3f); yield return new WaitForFixedUpdate(); least = Mathf.Min(least, distance(rigidbody.position)); }
        Drive(rigidbody, Vector3.zero, 0); yield return Settle(3);
        float end = distance(rigidbody.position);
        Check(Mathf.Abs(end - expected) < tolerance && least > expected - tolerance && traversal.Falls == 0, "a body driven into the " + name + " stops at the polygon edge plus its radius: " + end.ToString("F3") + " m (expected " + expected.ToString("F3") + ", closest " + least.ToString("F3") + "), no fall");
        Kill(body);
    }

    // Drives a body at the edge of the world for 2 s: it stays inside, on the floor, and the fall rule has nothing to do.
    private IEnumerator Edge(string name, Vector3 from, Vector3 direction, float speed, bool fly)
    {
        var body = Body(name, from, out var traversal, out var rigidbody);
        yield return Settle(5);
        if (fly) traversal.Push(PNTerrainIds.Air);
        bool outside = false; float lowest = 0, reached = 0;
        for (float t = 0; t < 2; t += Time.fixedDeltaTime)
        {
            Drive(rigidbody, direction, speed); yield return new WaitForFixedUpdate();
            var p = rigidbody.position; lowest = Mathf.Min(lowest, p.y); reached = Mathf.Max(reached, Vector3.Dot(p - from, direction));
            if (p.x < 0 || p.z < 0 || p.x > data.Width * data.CellSize || p.z > data.Depth * data.CellSize) outside = true;
        }
        Check(!outside && lowest > -.1f && reached > .5f && traversal.Falls == 0, name + " reaches the edge of the world and stays inside at " + rigidbody.position.ToString("F2") + " (lowest " + lowest.ToString("F2") + ")");
        Kill(body);
    }

    // Drives a body at a slant into a bank for 2.5 s: it must slide along it (`moved`), never come closer than its radius minus a little, never stand on stone and never fall.
    private IEnumerator Slide(string name, Vector3 from, Vector3 direction, Func<Vector3, float> edgeDistance, float radius, Func<Vector3, Vector3, bool> moved, bool frictionless = false)
    {
        var body = Body(name, from, out var traversal, out var rigidbody);
        PhysicsMaterial slippery = null;
        if (frictionless) body.GetComponent<CapsuleCollider>().sharedMaterial = slippery = new PhysicsMaterial("no friction") { dynamicFriction = 0, staticFriction = 0, frictionCombine = PhysicsMaterialCombine.Minimum };
        yield return Settle(5);
        var start = rigidbody.position; float least = float.MaxValue; bool onStone = false;
        for (float t = 0; t < 2.5f; t += Time.fixedDeltaTime)
        {
            Drive(rigidbody, direction, 3f); yield return new WaitForFixedUpdate();
            var p = rigidbody.position; least = Mathf.Min(least, edgeDistance(p));
            if (host.TerrainAtPoint(p.x, p.z) != PNTerrainIds.Land) onStone = true;
            if (Mathf.Abs(t - 1.5f) < Time.fixedDeltaTime * .5f) Note(name + " at 1.5 s: position (" + p.x.ToString("F2") + ", " + p.z.ToString("F2") + "), velocity (" + rigidbody.linearVelocity.x.ToString("F2") + ", " + rigidbody.linearVelocity.z.ToString("F2") + ")");
        }
        Drive(rigidbody, Vector3.zero, 0); yield return Settle(3);
        var end = rigidbody.position;
        Check(moved(start, end) && least > radius - .08f && !onStone && traversal.Falls == 0, "a body driven at a slant " + name + " slides along the edge from (" + start.x.ToString("F2") + ", " + start.z.ToString("F2") + ") to (" + end.x.ToString("F2") + ", " + end.z.ToString("F2") + "), keeps " + least.ToString("F3") + " m from it, never on stone, no fall");
        Kill(body); if (slippery != null) Destroy(slippery);
    }

    private GameObject Enemy(Vector3 from, out PNEnemyMove move, out PNTraversal traversal, out EveEntityLoader loader)
    {
        var root = new GameObject("Ground rules enemy") { layer = 7 }; root.SetActive(false); actors.Add(root);
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, world.PhysicsOwner); root.transform.position = from;
        var identity = root.AddComponent<EveEntityIdentity>(); identity.Assign(new EveEntityId(nextEntity++), EveId.Parse("project_n:starkeeper"), 0); identity.BindWorld(world, "main");
        root.AddComponent<PNEnemyStat>(); var rigidbody = root.AddComponent<Rigidbody>(); rigidbody.constraints = RigidbodyConstraints.FreezeRotation;
        var capsule = root.AddComponent<CapsuleCollider>(); capsule.radius = BodyRadius; capsule.height = 1.4f; capsule.center = Vector3.up * .7f;
        root.AddComponent<EveTimeScale>().MinScale = 0;
        traversal = PNTraversal.Begin(root, session.Registry, PNTerrainIds.Ground);
        move = root.AddComponent<PNEnemyMove>(); move.GroundLayers = 1 << 13; move.CanJump = false;
        loader = root.AddComponent<EveEntityLoader>(); loader.Load(session.Registry); root.SetActive(true);
        return root;
    }

    // A real enemy (production stat, Move, Seeker and its base-content character) goes to a goal; it must arrive and never stand on a stone point. `longer` > 0: the route must be at least that long (a detour).
    private IEnumerator Walk(Vector3 from, Vector3 to, string name, float longer)
    {
        var root = Enemy(from, out var move, out var traversal, out var loader);
        yield return Until(() => loader.IsReady, 20, "the enemy for " + name + " is loaded");
        yield return null; yield return null;
        var navigation = move.GoTo(to, .15f); float t0 = Time.time; Vector3[] route = null; bool onStone = false; float closest = float.MaxValue;
        while (!navigation.IsTerminal && Time.time - t0 < 120f)
        {
            var current = (Vector3[])RouteField.GetValue(navigation); if (current != null) route = (Vector3[])current.Clone();
            var p = move.Body.position;
            if (host.TerrainAtPoint(p.x, p.z) != PNTerrainIds.Land) onStone = true;
            closest = Mathf.Min(closest, Mathf.Min(Vector2.Distance(new Vector2(p.x, p.z), LakeCentre) - LakeRadius, (p.x + p.z - 14f) / Mathf.Sqrt(2)));
            yield return new WaitForFixedUpdate();
        }
        float length = 0; if (route != null) for (int i = 1; i < route.Length; i++) length += Vector3.Distance(route[i - 1], route[i]);
        float distance = Vector2.Distance(new Vector2(move.Body.position.x, move.Body.position.z), new Vector2(to.x, to.z));
        Note("enemy " + name + ": " + navigation.Status + " " + navigation.EndReason + " in " + (Time.time - t0).ToString("F1") + " s, route " + length.ToString("F1") + " m, closest to a bank " + closest.ToString("F3") + " m, ends " + distance.ToString("F2") + " m from the goal");
        Check(navigation.Status == PNEnemyNavigationStatus.Arrived && distance <= .5f && !onStone && traversal.Falls == 0 && (longer <= 0 || length >= longer), "a real enemy goes " + name + ", arrives, never stands on stone and never falls" + (longer > 0 ? " (route " + length.ToString("F1") + " m, a detour)" : ""));
        loader.Unload(); Kill(root);
        yield return null;
    }
}
#endif
