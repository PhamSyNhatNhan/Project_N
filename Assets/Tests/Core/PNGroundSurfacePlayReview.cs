#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// Fixture for Docs/GroundSurfacePlan.md GS5 (Play Mode in the main Editor, no scene file touched, nothing saved): the production content and the flat grid test world (4 chunks, grass with room floor squares).
// Checks that the world comes up with the baked ground (PN/GroundSurface, a picture per chunk, made under the loading cover), that an edit through the gateway (a round stone lake at the corner of the four
// chunks) is baked again into every chunk it touches, that the LRU releases pictures past the memory budget (the released chunk falls back to the placeholder colours) and bakes them again when they are wanted,
// and that ending the session leaves no chunk picture, canvas or surface array behind. Pictures: the game view (perspective 38 degrees, 6.5 m, FOV 38) before and after the edit, and the chunk pictures.
// Start it with `PNGroundSurfacePlayReview.Begin(outputDirectory)` in Play Mode (or the trigger file `.utmp/GroundSurfaceTrigger.txt`); read `results.txt`.
public sealed class PNGroundSurfacePlayReview : MonoBehaviour
{
    public static event Action<bool, string> Finished;
    private readonly List<string> evidence = new List<string>();
    private EveEntityPreparationScheduler scheduler;
    private PNWorldRuntime worlds;
    private EveSessionContext session;
    private PNGridReviewRuntime runtime;
    private EveWorldContext world;
    private PNGridWorldHost host;
    private PNGridWorldData data;
    private PNGroundView view;
    private Camera camera;
    private string output;
    private int errors, checks, arraysBefore;
    private int previousRadius; private long previousBudget = -1;
    private int previousFrameRate, previousVSync; private bool previousBackground;

#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin()
    {
        var trigger = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "GroundSurfaceTrigger.txt");
        if (!File.Exists(trigger)) return;
        var directory = File.ReadAllText(trigger).Trim(); File.Delete(trigger);
        Begin(directory);
    }
#else
    // In a Player: `--pn-ground-review=<output folder>`.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void PlayerBegin()
    {
        const string flag = "--pn-ground-review="; var folder = Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(flag, StringComparison.Ordinal)); if (folder == null) return;
        var old = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        UnityEngine.SceneManagement.SceneManager.SetActiveScene(UnityEngine.SceneManagement.SceneManager.CreateScene("Ground Review")); UnityEngine.SceneManagement.SceneManager.UnloadSceneAsync(old);
        Begin(folder.Substring(flag.Length));
    }
#endif

    public static void Begin(string directory)
    {
        if (!Application.isPlaying) throw new InvalidOperationException("Start the ground surface review in Play Mode.");
        var root = new GameObject("Ground Surface Review"); DontDestroyOnLoad(root);
        root.AddComponent<PNGroundSurfacePlayReview>().Go(directory);
    }

    private void Go(string directory)
    {
        output = directory; Directory.CreateDirectory(output);
        previousFrameRate = Application.targetFrameRate; previousVSync = QualitySettings.vSyncCount; previousBackground = Application.runInBackground;
        Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0; Application.runInBackground = true;
        Application.logMessageReceived += Logged;
        var cameraObject = new GameObject("Ground surface camera"); cameraObject.transform.SetParent(transform);
        camera = cameraObject.AddComponent<Camera>(); camera.orthographic = false; camera.fieldOfView = 38; camera.nearClipPlane = .1f; camera.farClipPlane = 200;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.07f, .09f, .13f); camera.enabled = false;
        previousRadius = PNGroundView.ViewRadius;
        PNGroundView.CameraOverride = camera;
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
        if (failure != null) { evidence.Add("FAIL " + failure); Debug.LogWarning("Ground surface review failure: " + failure); }
        PNGroundView.ViewRadius = previousRadius; PNGroundView.WholeScreen = true; PNGroundView.CameraOverride = null;
        if (view != null && previousBudget >= 0) view.MemoryBudget = previousBudget;
        if (world != null && failure != null) { try { worlds?.Unload(world); } catch (Exception e) { evidence.Add("UNLOAD " + e); } }
        try { runtime?.EndSession(); } catch (Exception e) { failure = failure ?? e; evidence.Add("STOP " + e); }
        float deadline = Time.realtimeSinceStartup + 10;
        while (EveRegistrySession.State != EveSessionState.Stopped && Time.realtimeSinceStartup < deadline) { EveRegistrySession.PumpCleanup(); yield return null; }
        try { if (EveRegistrySession.State == EveSessionState.Stopped) runtime?.UnloadContent(); } catch (Exception e) { failure = failure ?? e; evidence.Add("CONTENT CLEANUP " + e); }
        PNGroundLooks.Release();   // the review runtime is not EveGameRuntime, whose UnloadContent does this
        yield return null; yield return null;
        // Nothing of the ground view outlives the session.
        int leftPictures = Resources.FindObjectsOfTypeAll<RenderTexture>().Count(x => x != null && (x.name == "ground chunk" || x.name == "ground canvas"));
        int leftArrays = Resources.FindObjectsOfTypeAll<Texture2DArray>().Count(x => !x.name.StartsWith("PN Ink patterns")) - arraysBefore;
        if (leftPictures != 0 || leftArrays > 0) { failure = failure ?? new Exception("left behind"); evidence.Add("FAIL cleanup: " + leftPictures + " chunk pictures/canvas, " + leftArrays + " surface arrays left"); }
        else { evidence.Add("PASS cleanup: no chunk picture, canvas or surface array left after the session"); checks++; }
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

    // The game view looking at `target` (perspective, 38 degrees down, 6.5 m, FOV 38); also the focus the ground view uses.
    private void Aim(Vector3 target)
    {
        camera.transform.position = target + new Vector3(0, Mathf.Sin(38 * Mathf.Deg2Rad) * 6.5f, -Mathf.Cos(38 * Mathf.Deg2Rad) * 6.5f); camera.transform.LookAt(target);
    }

    private void Capture(string name)
    {
        var texture = RenderTexture.GetTemporary(1920, 1080, 24); var previous = RenderTexture.active; Texture2D image = null;
        try
        {
            camera.targetTexture = texture; camera.Render(); RenderTexture.active = texture;
            image = new Texture2D(1920, 1080, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0); image.Apply();
            File.WriteAllBytes(Path.Combine(output, name + ".png"), image.EncodeToPNG());
        }
        finally { if (image != null) Destroy(image); camera.targetTexture = null; RenderTexture.active = previous; RenderTexture.ReleaseTemporary(texture); }
    }

    private Color32[] Pixels(int index)
    {
        var rt = view.PictureOf(index); var previous = RenderTexture.active; var image = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
        try { RenderTexture.active = rt; image.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); return image.GetPixels32(); }
        finally { RenderTexture.active = previous; Destroy(image); }
    }
    private void SavePicture(int index, string name)
    {
        var rt = view.PictureOf(index); if (rt == null) return;
        var previous = RenderTexture.active; var image = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
        try { RenderTexture.active = rt; image.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); image.Apply(); File.WriteAllBytes(Path.Combine(output, name + ".png"), image.EncodeToPNG()); }
        finally { RenderTexture.active = previous; Destroy(image); }
    }

    // The mean colour of a 16 x 16 texel block of chunk `index`'s picture around (u, v).
    private Color32 Mean(int index, float u, float v)
    {
        var rt = view.PictureOf(index); var previous = RenderTexture.active; var image = new Texture2D(16, 16, TextureFormat.RGBA32, false);
        try
        {
            RenderTexture.active = rt; image.ReadPixels(new Rect(Mathf.Clamp(u * rt.width - 8, 0, rt.width - 16), Mathf.Clamp(v * rt.height - 8, 0, rt.height - 16), 16, 16), 0, 0); image.Apply();
            int r = 0, g = 0, b = 0, a = 0; foreach (var c in image.GetPixels32()) { r += c.r; g += c.g; b += c.b; a += c.a; }
            return new Color32((byte)(r / 256), (byte)(g / 256), (byte)(b / 256), (byte)(a / 256));
        }
        finally { RenderTexture.active = previous; Destroy(image); }
    }
    private static string Text(Color32 c) => "(" + c.r + "," + c.g + "," + c.b + "," + c.a + ")";
    private float BakedOn(int index) { var block = new MaterialPropertyBlock(); host.ChunkRenderer(index).GetPropertyBlock(block); return block.GetFloat("_BakedOn"); }

    private IEnumerator Run()
    {
        Check(Application.isPlaying && EveRegistrySession.State == EveSessionState.Stopped, "starts in Play Mode with no running session");
        arraysBefore = Resources.FindObjectsOfTypeAll<Texture2DArray>().Count(x => !x.name.StartsWith("PN Ink patterns"));
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridReviewRuntime>(); runtime.Documents = documents;
        runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context;
        PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));   // the review runtime publishes no packs
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler);
        gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session);
        Aim(new Vector3(16, 0, 14));
        float loadStart = Time.realtimeSinceStartup;
        world = worlds.Create(PNGridIds.SandboxTestFlat);
        float readyDeadline = Time.realtimeSinceStartup + 60;
        while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < readyDeadline) yield return null;
        if (!world.CanExecute) throw new Exception("the flat grid world did not become ready: " + world.State + " " + (world.Failure ?? world.FirstFailure));
        var build = worlds.Get(world); data = build.GridWorld; host = build.Slots[0].Roots[0].GetComponent<PNGridWorldHost>();
        view = host.GetComponent<PNGroundView>();
        var controller = PNGridWorldController.Find(world);
        Note("world ready in " + (Time.realtimeSinceStartup - loadStart).ToString("F2") + " s; looks loaded in " + PNGroundLooks.LoadMilliseconds.ToString("F0") + " ms");

        // ---- the world comes up baked ----
        Check(view != null && host.GroundMaterial.shader.name == "PN/GroundSurface", "the grid world draws its ground with PN/GroundSurface and has a ground view");
        int withLook = session.Registry.Get<PNGroundDefinition>().Snapshot().Values.Count(x => x.Look != null && x.Visible);
        Check(withLook >= 11 && PNGroundLooks.Count == withLook && PNGroundLooks.Get("project_n:grass") != null && PNGroundLooks.Get("project_n:void") == null, "the " + withLook + " visible materials have looks (the void has none), loaded " + PNGroundLooks.Count);
        var flagstoneLook = PNGroundLooks.Get("project_n:flagstone"); var meadowLook = PNGroundLooks.Get("project_n:meadow");
        Check(flagstoneLook != null && flagstoneLook.IsFrames && flagstoneLook.UnusableFrames == 0 && meadowLook != null && meadowLook.StrokeStraight != null && meadowLook.StrokeConvex != null && meadowLook.StrokeConcave != null,
            "the drawn base materials (GS6) load their atlas and stroke pictures from the pack");
        Check(Mathf.Approximately(view.PixelsPerMetre, PNGroundView.Density) && view.ChunkPixels == Mathf.RoundToInt(16 * PNGroundView.Density) && view.PictureOf(0).width == view.ChunkPixels + 2 * PNGroundView.PictureBorder, "the density in force, " + PNGroundView.Density + " px/m: a chunk is " + view.ChunkPixels + " px, its picture " + view.PicturePixels + " with the border");
        Check(Enumerable.Range(0, data.ChunkCount).All(i => view.HasPicture(i) && BakedOn(i) > .5f), "every chunk was baked under the loading cover and shows its picture (" + view.Bakes + " bakes, max " + view.MaxBakeMs.ToString("F1") + " ms CPU)");
        var grassBefore = Mean(0, 14f / 16, 14f / 16);
        Check(grassBefore.a > 250 && grassBefore.g > grassBefore.r && grassBefore.g > grassBefore.b, "the picture is grass where the map has grass " + Text(grassBefore));
        var roomBefore = Mean(0, 4f / 16, 12f / 16);
        Check(roomBefore.a > 250 && roomBefore.b > roomBefore.g, "and room floor in its squares " + Text(roomBefore));
        int bakesAfterLoad = view.Bakes;
        yield return null; yield return null;
        Check(view.Bakes == bakesAfterLoad, "nothing is baked again while nothing changes");
        Capture("game_before"); SavePicture(0, "chunk0_before");

        // ---- an edit is baked again ----
        int stone = data.GroundIndexOf("project_n:stone");
        int Shape(string id) { for (int i = 1; i < data.Shapes.Count; i++) if (data.Shapes[i].Id == id) return i; throw new Exception("no shape " + id); }
        var stacks = new PNGridEditBatch(); var shapes = new PNGridEditBatch(); int f = data.GroundFactor;
        for (int gz = 6; gz < 10; gz++) for (int gx = 6; gx < 10; gx++) stacks.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { data.Layer(gx, gz, 0), PNGroundLayer.Square((ushort)stone) }));
        int bakesBeforeEdit = view.Bakes;
        Check(controller.Editor.Submit(stacks).Accepted, "a stone patch at the corner of the four chunks is accepted");
        controller.Pump(); controller.Pump();
        shapes.Add(PNGridEdit.Shape(8 * f, 8 * f, 1, Shape("project_n:shape.arc2_ne"))).Add(PNGridEdit.Shape(6 * f, 8 * f, 1, Shape("project_n:shape.arc2_nw")))
              .Add(PNGridEdit.Shape(8 * f, 6 * f, 1, Shape("project_n:shape.arc2_se"))).Add(PNGridEdit.Shape(6 * f, 6 * f, 1, Shape("project_n:shape.arc2_sw")));
        Check(controller.Editor.Submit(shapes).Accepted, "its four 2 x 2 arcs (a round lake) are accepted");
        controller.Pump(); controller.Pump();
        yield return Until(() => host.PendingChunks == 0 && controller.Editor.QueuedCells == 0, 5, "the edited chunks are rebuilt");
        yield return Until(() => view.PendingWanted == 0 && view.Bakes >= bakesBeforeEdit + 4, 10, "every chunk the lake touches is baked again (" + (view.Bakes - bakesBeforeEdit) + " bakes)");
        int frames = 0; int settled = view.Bakes; while (frames++ < 10) yield return null;
        Check(view.Bakes == settled && view.Bakes - bakesBeforeEdit <= 8, "the bakes stop once the pictures match the cells: " + (view.Bakes - bakesBeforeEdit) + " bakes for 4 chunks over two edit batches (one bake per chunk per frame at most)");
        var stoneAfter = Mean(0, 14.5f / 16, 14.5f / 16);
        Check(stoneAfter.a > 250 && Math.Abs(stoneAfter.r - stoneAfter.b) < 30 && Math.Abs(stoneAfter.g - stoneAfter.b) < 30 && !(stoneAfter.g > stoneAfter.r + 15 && stoneAfter.g > stoneAfter.b + 15), "the picture is stone inside the lake " + Text(stoneAfter) + " (was " + Text(grassBefore) + ")");
        var outside = Mean(0, 4f / 16, 4f / 16);
        Check(outside.g > outside.r && outside.g > outside.b, "and still grass away from it " + Text(outside));
        Note("bake CPU submit: last " + view.LastBakeMs.ToString("F1") + " ms, max " + view.MaxBakeMs.ToString("F1") + " ms, mean " + (view.TotalBakeMs / Math.Max(1, view.Bakes)).ToString("F1") + " ms over " + view.Bakes + " bakes");
        yield return null;
        Capture("game_after"); SavePicture(0, "chunk0_after"); SavePicture(3, "chunk3_after");

        // ---- the drawn materials (GS6) are baked in the game ----
        var drawn = new PNGridEditBatch(); int flagstone = data.GroundIndexOf("project_n:flagstone"), meadow = data.GroundIndexOf("project_n:meadow");
        for (int gz = 1; gz < 4; gz++) for (int gx = 1; gx < 4; gx++) drawn.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { data.Layer(gx, gz, 0), PNGroundLayer.Square((ushort)flagstone) }));
        for (int gz = 1; gz < 4; gz++) for (int gx = 9; gx < 12; gx++) drawn.Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { data.Layer(gx, gz, 0), PNGroundLayer.Square((ushort)meadow) }));
        int bakesBeforeDrawn = view.Bakes;
        Check(flagstone > 0 && meadow > 0 && controller.Editor.Submit(drawn).Accepted, "a flagstone patch (chunk 0) and a meadow patch (chunk 1) are accepted");
        controller.Pump(); controller.Pump();
        yield return Until(() => host.PendingChunks == 0 && controller.Editor.QueuedCells == 0, 5, "the drawn patches' chunks are rebuilt");
        yield return Until(() => view.PendingWanted == 0 && view.Bakes >= bakesBeforeDrawn + 2, 10, "the chunks under the drawn patches are baked again (" + (view.Bakes - bakesBeforeDrawn) + " bakes)");
        for (int k = 0; k < 3; k++) yield return null;
        var paved = Mean(0, 5f / 16, 5f / 16);
        Check(paved.a > 250 && Math.Abs(paved.r - paved.g) < 30 && Math.Abs(paved.g - paved.b) < 30, "the picture is grey flagstone in its patch " + Text(paved));
        SavePicture(0, "chunk0_flagstone"); SavePicture(1, "chunk1_meadow");
        Aim(new Vector3(5, 0, 4)); yield return null; yield return null; Capture("game_flagstone");
        Aim(new Vector3(21, 0, 4)); yield return null; yield return null; Capture("game_meadow");
        Aim(new Vector3(16, 0, 14));

        // ---- only what looks different is drawn again, and it ends as if all were drawn anew (Docs/PlaceablePagesPlan.md 16) ----
        int grassIndex = data.GroundIndexOf("project_n:grass"), side = view.Baker.Parts.Count; yield return Until(() => view.PendingWanted == 0, 10, "the ground is at rest");
        int partsBefore = view.PartsDrawn, bakesBeforeDig = view.Bakes, startedAt = Time.frameCount; data.SetStack(4, 11, new[] { data.Layer(4, 11, 0), PNGroundLayer.Square((ushort)stone) }); yield return Until(() => view.PendingWanted == 0, 5, "stone laid on one cell in the middle of a chunk");
        Check(view.Bakes == bakesBeforeDig + 1 && view.PartsDrawn - partsBefore >= 1 && view.PartsDrawn - partsBefore <= Math.Min(4, side), "draws " + (view.PartsDrawn - partsBefore) + " of the " + side + " parts of that chunk again and touches no other, in " + (Time.frameCount - startedAt) + " frames");
        partsBefore = view.PartsDrawn; bakesBeforeDig = view.Bakes; data.SetStack(4, 11, new[] { data.Layer(4, 11, 0) }); yield return Until(() => view.PendingWanted == 0, 5, "and dug away"); Check(view.Bakes == bakesBeforeDig + 1 && view.PartsDrawn - partsBefore <= Math.Min(4, side), "draws " + (view.PartsDrawn - partsBefore) + " parts again");
        Check(data.LayerCount(8, 8) > 1, "the cell at the corner of four chunks has something to dig"); partsBefore = view.PartsDrawn; data.SetStack(8, 8, new[] { data.Layer(8, 8, 0) }); yield return Until(() => view.PendingWanted == 0, 5, "one cell dug where four chunks meet"); Check(view.PartsDrawn > partsBefore && view.PartsDrawn - partsBefore <= Math.Min(16, 4 * side), "draws " + (view.PartsDrawn - partsBefore) + " parts again");
        partsBefore = view.PartsDrawn; data.SetStack(4, 11, new[] { data.Layer(4, 11, 0) }); yield return Until(() => view.PendingWanted == 0, 5, "the same written again"); Check(view.PartsDrawn == partsBefore, "draws nothing");
        for (int round = 0; round < 4; round++)
        {
            var random = new System.Random(40 + round); int done = 0; partsBefore = view.PartsDrawn;
            for (int n = 0; n < 24; n++)
            {
                int gx = random.Next(data.GroundColumns), gz = random.Next(data.GroundRows), count = data.LayerCount(gx, gz); if (count == 0) continue;
                try
                {
                    switch (random.Next(4))
                    {
                        case 0: data.SetStack(gx, gz, new[] { data.Layer(gx, gz, 0) }); break;
                        case 1: data.SetStack(gx, gz, new[] { data.Layer(gx, gz, 0), PNGroundLayer.Square((ushort)new[] { grassIndex, stone, flagstone, meadow }[random.Next(round == 0 ? 2 : 4)]) }); break;
                        case 2: data.SetShape(gx, gz, count - 1, 1 + random.Next(data.Shapes.Count - 1), 0, false); break;
                        default: data.SetSurface(gx, gz, count - 1, random.Next(3)); break;
                    }
                    done++;
                }
                catch (Exception) { }                    // not every shape fits everywhere
                if (n % 6 == 5) yield return null;       // some of it while the last is being drawn
            }
            yield return Until(() => view.PendingWanted == 0, 20, "round " + round + ": " + done + " random edits are drawn (" + (view.PartsDrawn - partsBefore) + " parts)");
            int off = 0; for (int i = 0; i < data.ChunkCount; i++) { var shown = Pixels(i); view.BakeChunk(i); var anew = Pixels(i); for (int k = 0; k < shown.Length; k++) if (!shown[k].Equals(anew[k])) off++; }
            Check(off == 0, "round " + round + ": and every chunk looks as if drawn anew (" + off + " pixels differ)");
        }
        // A chunk of a drawn material written to in every frame still shows what was done so far, and ends right.
        {
            int bakesBeforeStream = view.Bakes, longest = 0, last = view.Bakes, since = 0; for (int n = 0; n < 90; n++) { int gx = 1 + n % 5, gz = 1 + n / 5 % 5; data.SetStack(gx, gz, new[] { data.Layer(gx, gz, 0), PNGroundLayer.Square((ushort)(n / 25 % 2 == 0 ? meadow : flagstone)) }); yield return null; if (view.Bakes != last) { last = view.Bakes; since = 0; } else longest = Math.Max(longest, ++since); }
            Check(view.Bakes - bakesBeforeStream >= 2 && longest < 70, "written to in each of 90 frames, pictures still appear: " + (view.Bakes - bakesBeforeStream) + ", at most " + longest + " frames apart"); yield return Until(() => view.PendingWanted == 0, 20, "and all is drawn when it stops");
            int off = 0; for (int i = 0; i < data.ChunkCount; i++) { var shown = Pixels(i); view.BakeChunk(i); var anew = Pixels(i); for (int k = 0; k < shown.Length; k++) if (!shown[k].Equals(anew[k])) off++; }
            Check(off == 0, "every chunk looks as if drawn anew (" + off + " pixels differ)");
        }

        // ---- the LRU ----
        previousBudget = view.MemoryBudget;
        PNGroundView.ViewRadius = 0; PNGroundView.WholeScreen = false; view.MemoryBudget = view.BytesPerChunk * 2;
        int releasedBefore = view.Released;
        var order = new[] { new Vector3(8, 0, 8), new Vector3(24, 0, 8), new Vector3(24, 0, 24), new Vector3(8, 0, 24) };
        foreach (var target in order)
        {
            Aim(target); int index = data.ChunkIndex((int)(target.x / 16), (int)(target.z / 16));
            for (int k = 0; k < 3; k++) yield return null;   // the view runs in LateUpdate: let it see the new focus
            yield return Until(() => view.HasPicture(index), 5, "the chunk under the view (" + index + ") has its picture");
        }
        Check(view.Resident <= 2 && view.Released - releasedBefore >= 2, "past the budget of 2 pictures the least recently wanted are released (" + view.Resident + " resident, " + (view.Released - releasedBefore) + " released)");
        Check(!view.HasPicture(0) && BakedOn(0) < .5f && !view.HasPicture(1), "a released chunk falls back to the placeholder colours");
        Capture("game_lru_fallback_far");
        Aim(new Vector3(16, 0, 14)); yield return null; yield return null; Capture("game_lru_partial");
        PNGroundView.ViewRadius = previousRadius; PNGroundView.WholeScreen = true; view.MemoryBudget = previousBudget; previousBudget = -1;
        yield return Until(() => Enumerable.Range(0, data.ChunkCount).All(i => view.HasPicture(i) && BakedOn(i) > .5f), 10, "with the budget back every chunk is baked again, one per frame");
        var stoneAgain = Mean(0, 14.5f / 16, 14.5f / 16);
        Check(Math.Abs(stoneAgain.r - stoneAfter.r) <= 2 && Math.Abs(stoneAgain.g - stoneAfter.g) <= 2 && Math.Abs(stoneAgain.b - stoneAfter.b) <= 2, "a chunk baked again is the same picture " + Text(stoneAgain));
        Capture("game_final");
    }
}
#endif
