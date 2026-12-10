using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using Unity.Profiling;
using UnityEngine;

// The placeables with pictures of the look review (namespace `review`; the pictures are the placeholder art written into a scratch pack that PNVisualPacks maps to `review`).
public sealed class PNPlaceableLookReviewContent : EveIContentModule
{
    public static readonly string[] Ids = { "table", "cup", "candle", "tree", "rock", "crate", "rug", "wall", "frame", "chair", "stone", "pebble", "missing" };
    private static void Add(EveRegistryHub hub, string name, string json)
    {
        var id = EveId.Parse("review:look_" + name);
        hub.Instances().Register(new PNPlaceableDefinition(id, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(), JObject.Parse(json.Replace('\'', '"'))));
    }
    public void Register(EveRegistryHub hub)
    {
        Add(hub, "table", "{'footprint':{'width':2,'depth':1},'blocksPath':false,'provides':[{'tag':'project_n:surface_top','at':'top'}],'look':{'pictures':['things/table.png','things/table_dark.png'],'size':[1.0,0.9],'top':0.7}}");
        Add(hub, "cup", "{'small':{'circle':0.1},'tier':'top','requires':[{'rule':'project_n:under_tag','tag':'project_n:surface_top'}],'look':{'pictures':['things/cup.png'],'size':[0.2,0.22]}}");
        Add(hub, "candle", "{'small':{'circle':0.06},'tier':'top','dislodge':'vanish','requires':[{'rule':'project_n:under_tag','tag':'project_n:surface_top'}],'look':{'pictures':['things/candle.png'],'size':[0.12,0.3]}}");
        Add(hub, "tree", "{'footprint':{'width':1,'depth':1},'health':30,'look':{'pictures':['things/tree.png'],'size':[1.6,2.6],'pivot':[0,0.25]}}");
        Add(hub, "rock", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/rock.png'],'size':[1.0,0.7],'pivot':[0,0.25]}}");
        Add(hub, "crate", "{'footprint':{'width':1,'depth':1},'health':20,'look':{'pictures':['things/crate.png'],'size':[0.9,0.9],'pivot':[0,0.05]}}");
        Add(hub, "rug", "{'footprint':{'width':2,'depth':2},'tier':'floor','look':{'pictures':['things/rug.png'],'size':[1.0,1.0],'flat':true,'pivot':[0,0]}}");
        Add(hub, "wall", "{'footprint':{'width':1,'depth':1},'provides':[{'tag':'project_n:hang_face','at':'faces'}]}");
        Add(hub, "frame", "{'footprint':{'width':1,'depth':1},'tier':'hang','requires':[{'rule':'project_n:face_tag','tag':'project_n:hang_face'}],'look':{'pictures':['things/frame.png'],'size':[0.5,0.4],'lift':1.0}}");
        Add(hub, "chair", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':[['things/chair_0.png','things/chair_1.png','things/chair_2.png','things/chair_3.png']],'rotate':'four','size':[0.6,0.9]}}");
        Add(hub, "stone", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':['things/stone_floating.png'],'size':[0.9,0.6],'lift':0.8,'bob':{'amplitude':0.15,'period':2.5}}}");
        Add(hub, "pebble", "{'small':{'circle':0.2},'look':{'pictures':['things/rock.png'],'size':[0.4,0.28]}}");
        Add(hub, "missing", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':['things/none.png'],'size':[1,1]}}");
    }
}

// EN: PL4 review (Docs/PlaceablePlan.md 3.6-3.7, 8): Play Mode in the main Editor from an EMPTY scene, nothing saved. Writes the placeholder pictures into a scratch pack, starts an offline session with
//     the review placeables, creates the flat sandbox test world and checks: the atlas, pictures instead of markers (a thing without look and one with a broken picture keep the marker), walls hidden
//     under blocking pictures, a top thing at its support's height, a hit shaking a thing out of its chunk mesh and back, then renders real frames (overview, a fade behind a tree, a lower camera pitch)
//     into the output folder. Then measures, on a 512 x 512-cell list of its own, chunk meshes against GPU instancing (draw calls, batches, CPU time of a camera render, build time, memory).
//     Trigger file `.utmp/LooksTrigger.txt` (output directory). Read `results.txt` and the PNGs.
// VI: Kiểm PL4 trong Play Mode: bảng ảnh, hình thay khối đánh dấu, ẩn khối tường, cốc trên bàn, rung khi bị đánh, chụp khung hình thật, đo gom chunk và nhân bản.
public sealed class PNPlaceableLookPlayReview : MonoBehaviour
{
    private readonly List<string> evidence = new List<string>();
    private EveEntityPreparationScheduler scheduler;
    private PNWorldRuntime worlds;
    private EveSessionContext session;
    private PNGridEditReviewRuntime runtime;
    private PNSyncService sync;
    private PNSyncWorldBinder binder;
    private EveWorldContext world;
    private PNGridWorldController controller;
    private string output;
    private int errors, checks;
    private readonly List<UnityEngine.Object> made = new List<UnityEngine.Object>();
    private int previousFrameRate, previousVSync; private bool previousBackground;

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod] private static void Watch() { UnityEditor.EditorApplication.update += Poll; }
    private static string TriggerPath => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "LooksTrigger.txt");
    private static void Poll()
    {
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating) return;
        if (!File.Exists(TriggerPath)) return;
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.EditorApplication.isPlaying = true;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin()
    {
        if (!File.Exists(TriggerPath)) return;
        var directory = File.ReadAllText(TriggerPath).Trim(); File.Delete(TriggerPath);
        var root = new GameObject("Look Review"); DontDestroyOnLoad(root);
        root.AddComponent<PNPlaceableLookPlayReview>().Go(directory);
    }
#endif

    private void Go(string directory)
    {
        output = directory; Directory.CreateDirectory(output);
        previousFrameRate = Application.targetFrameRate; previousVSync = QualitySettings.vSyncCount; previousBackground = Application.runInBackground;
        Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0; Application.runInBackground = true;
        Application.logMessageReceived += Logged;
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
        if (failure != null) { evidence.Add("FAIL " + failure); Debug.LogWarning("Look review failure: " + failure); }
        PNPlaceableLookView.FadeTarget = null;
        foreach (var o in made) if (o != null) Destroy(o);
        try { binder?.Dispose(); } catch (Exception e) { failure = failure ?? e; evidence.Add("BINDER " + e); }
        try { runtime?.EndSession(); } catch (Exception e) { failure = failure ?? e; evidence.Add("STOP " + e); }
        float deadline = Time.realtimeSinceStartup + 20;
        while (EveRegistrySession.State != EveSessionState.Stopped && Time.realtimeSinceStartup < deadline) { EveRegistrySession.PumpCleanup(); yield return null; }
        try { if (EveRegistrySession.State == EveSessionState.Stopped) runtime?.UnloadContent(); } catch (Exception e) { failure = failure ?? e; evidence.Add("CONTENT CLEANUP " + e); }
        PNPlaceableLooks.Release();
        PNVisualPacks.Clear();   // the packs this review set (the game publishes its own when a session starts)
        Application.logMessageReceived -= Logged;
        Application.targetFrameRate = previousFrameRate; QualitySettings.vSyncCount = previousVSync; Application.runInBackground = previousBackground;
        bool pass = failure == null && errors == 0 && EveRegistrySession.State == EveSessionState.Stopped;
        evidence.Add($"RESULT {(pass ? "PASS" : "FAIL")} checks={checks} errors={errors} session={EveRegistrySession.State}");
        File.WriteAllLines(Path.Combine(output, "results.txt"), evidence);
        Destroy(gameObject);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;   // leave Play Mode; the caller reopens the authored scene
#endif
    }

    private PNPlaceableDefinition Def(string name) => session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse("review:look_" + name));

    private IEnumerator Run()
    {
        Check(Application.isPlaying && EveRegistrySession.State == EveSessionState.Stopped, "starts in Play Mode with no running session");
        var pack = Path.Combine(output, "pack");
        Check(PNPlaceablePlaceholderArt.WriteAll(pack, t => t.EncodeToPNG()) == PNPlaceablePlaceholderArt.Base.Length, "the placeholder pictures are written into a scratch pack");
        PNVisualPacks.Set("review", pack);

        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridEditReviewRuntime>(); runtime.Documents = documents; runtime.Looks = true;
        runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context;
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler);
        gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session);
        sync = new PNSyncService(session.Registry, true, 0, session); binder = new PNSyncWorldBinder(worlds, sync);
        PNVisualPacks.Set("review", pack);
        PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));   // the review runtime publishes no packs: the ground pictures come from here

        world = worlds.Create(PNGridIds.SandboxTestFlat);
        float deadline = Time.realtimeSinceStartup + 60;
        while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
        Check(world.CanExecute, "the flat sandbox test world is ready");
        controller = PNGridWorldController.Find(world);
        var data = controller.Data; var p = controller.Placements; var host = controller.Host;
        int lookPictures = PNPlaceableLooks.Definitions(session.Registry).SelectMany(d => d.Settings.Look.AllPictures()).Select(PNPlaceableLooks.Key).Distinct().Count();
        Check(PNPlaceableLooks.Ready && PNPlaceableLooks.Atlas != null && PNPlaceableLooks.PictureCount == lookPictures - 1 && PNPlaceableLooks.BrokenCount == 1,
            "the atlas holds every look picture of the session, the missing one is broken (" + PNPlaceableLooks.PictureCount + " pictures, " + PNPlaceableLooks.Atlas?.width + " x " + PNPlaceableLooks.Atlas?.height + ", " + PNPlaceableLooks.LoadMilliseconds.ToString("F1") + " ms)");
        Check(controller.Looks != null && !PNPlaceableLooks.Drawable(Def("missing")) && PNPlaceableLooks.Drawable(Def("table")), "the world has a look view; a definition with a broken picture is not drawable");

        // ---- a small scene around (32, 30) ----
        PNPlacedObject Put(string name, int x, int z, int dir = 0, int style = 0)
        {
            if (!p.TryPlace(Def(name), x, z, dir, null, style, out var placed, out var why)) throw new Exception(name + " at " + x + "," + z + ": " + why);
            return placed;
        }
        int gf = data.GroundFactor;
        var rug = Put("rug", 24, 26);
        var table = Put("table", 30, 26); var table2 = Put("table", 34, 26, 0, 1);
        Check(p.TryPlaceSmall(Def("cup"), PNPlacementFine.CellCentre(30, gf), PNPlacementFine.CellCentre(26, gf), 0, null, 0, out var cup, out var w1), "a cup on the table: " + w1);
        Check(p.TryPlaceSmall(Def("candle"), PNPlacementFine.CellCentre(31, gf), PNPlacementFine.CellCentre(26, gf), 0, null, 0, out var candle, out var w2), "a candle on the table: " + w2);
        var tree = Put("tree", 26, 32); var rock = Put("rock", 38, 30); var crate = Put("crate", 29, 31);
        var wall = Put("wall", 36, 33); var frame = Put("frame", 36, 33, 2);
        var chairs = Enumerable.Range(0, 4).Select(d => Put("chair", 30 + d * 2, 22, d)).ToList();
        var stone = Put("stone", 40, 26);
        var plain = Put("missing", 22, 30);
        var marker = p.TryPlace(session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(PNPlaceableIds.Marker), 20, 26, 0, out var m, out _) ? m : null;
        for (int i = 0; i < 8; i++) { controller.Pump(); yield return null; }
        var shown = new[] { rug, table, table2, cup, candle, tree, rock, crate, frame, stone }.Concat(chairs).ToList();
        Check(shown.All(x => controller.Looks.Shows(x.Id)) && !controller.Looks.Shows(wall.Id) && !controller.Looks.Shows(plain.Id), "every thing with a loaded look is drawn as a picture; the wall (no look) and the broken one are not");
        Check(GameObject.Find("marker " + plain.Id) != null && marker != null && GameObject.Find("marker " + marker.Id) != null && GameObject.Find("marker " + cup.Id) == null && GameObject.Find("marker " + table.Id) == null,
            "a thing without a look and one with a broken picture keep the placeholder marker; pictured things have none");
        Check(host.HideWall(26, 32) && host.HideWall(29, 31) && !host.HideWall(36, 33), "the wall blocks of a pictured tree and crate are hidden; a plain wall keeps its block");
        Check(controller.Looks.ChunkMeshes >= 2, "the pictures are gathered into chunk meshes (" + controller.Looks.ChunkMeshes + " meshes, one standing and one flat at least)");

        // ---- a hit shakes a thing out of its chunk mesh and back ----
        p.Damage(crate.Id, 1);
        yield return null; yield return null;
        Check(controller.Looks.IsLoose(crate.Id) && controller.Looks.LooseCount == 1, "a hit crate leaves its chunk mesh for a shake");
        yield return new WaitForSeconds(PNPlaceableLookView.ShakeSeconds + .2f);
        Check(!controller.Looks.IsLoose(crate.Id), "after the shake it is back in its chunk mesh");

        // ---- real frames ----
        var cameraObject = new GameObject("Look Review Camera") { tag = "MainCamera" }; made.Add(cameraObject);
        var camera = cameraObject.AddComponent<Camera>(); camera.fieldOfView = 30; camera.nearClipPlane = .3f; camera.farClipPlane = 200; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.62f, .7f, .78f);
        cameraObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>().SetRenderer(1);   // the 3D renderer, like the game camera (PNHall)
        var hostPosition = host.transform.position;
        var centre = hostPosition + new Vector3(15.5f, 0, 14f);
        void Aim(float pitch, float distance) { cameraObject.transform.rotation = Quaternion.Euler(pitch, 0, 0); cameraObject.transform.position = centre - cameraObject.transform.forward * distance; }
        Aim(50, 22);
        // a stand-in character right behind the tree, the fade target: a 0.6 x 1.6 m red card standing up to the camera pitch like a puppet
        var body = GameObject.CreatePrimitive(PrimitiveType.Quad); made.Add(body); Destroy(body.GetComponent<Collider>());
        var unlit = new Material(Shader.Find("Universal Render Pipeline/Unlit")); unlit.SetColor("_BaseColor", new Color(.95f, .25f, .2f)); made.Add(unlit); body.GetComponent<Renderer>().sharedMaterial = unlit;
        var behindTree = hostPosition + new Vector3(13.25f, 0, 16.9f);
        void Stand(float pitch) { body.transform.rotation = Quaternion.Euler(pitch, 0, 0); body.transform.localScale = new Vector3(.6f, 1.6f, 1); body.transform.position = behindTree + body.transform.up * .8f; }
        Stand(50);
        {
            var ground = host.ChunkRenderer(0); var block = new MaterialPropertyBlock();
            float Cover()
            {
                ground.GetPropertyBlock(block); var rt = block.GetTexture("_Baked") as RenderTexture; if (rt == null) return -1;
                var previous = RenderTexture.active; RenderTexture.active = rt; var read = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false); read.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); read.Apply(); RenderTexture.active = previous;
                var pixels = read.GetPixels32(); Destroy(read); return pixels.Count(x => x.a > 128) / (float)pixels.Length;
            }
            float waited = 0; float cover = Cover();
            while (cover < .9f && waited < 5) { yield return new WaitForSeconds(.25f); waited += .25f; cover = Cover(); }
            Check(cover >= .9f, "the ground under the pictures is baked (chunk 0 covers " + cover.ToString("P0") + " after " + waited + " s)");
        }
        var foot = new GameObject("foot"); made.Add(foot); foot.transform.position = behindTree;
        yield return Capture(camera, "overview.png");
        PNPlaceableLookView.FadeTarget = foot.transform;
        yield return Capture(camera, "fade.png");
        Check(PNPlaceableLookView.FadeRect(camera, behindTree, out var rect, out float depth) && depth > 0 && rect.z > rect.x, "the followed character's rectangle and distance are measured for the fade");
        PNPlaceableLookView.FadeTarget = null;
        Aim(30, 18); Stand(30);
        yield return Capture(camera, "pitch30.png");
        Aim(65, 14); Stand(65);
        yield return Capture(camera, "pitch65_close.png");
        Aim(50, 22);

        // ---- the table is broken: the cup falls (PL3) and leaves the picture list ----
        p.Break(table.Id);
        yield return null; yield return null;
        Check(!controller.Looks.Shows(table.Id) && !controller.Looks.Shows(cup.Id) && !controller.Looks.Shows(candle.Id), "breaking the table takes its picture and the cup's and candle's");
        yield return Capture(camera, "after_break.png");
        Destroy(body); Destroy(foot);

        // ---- measurement: chunk meshes against GPU instancing ----
        yield return Measure(camera);
    }

    private IEnumerator Capture(Camera camera, string name)
    {
        yield return new WaitForEndOfFrame();
        var target = RenderTexture.GetTemporary(1280, 720, 24, RenderTextureFormat.ARGB32);
        var before = camera.targetTexture; camera.targetTexture = target; camera.Render(); camera.targetTexture = before;
        var previous = RenderTexture.active; RenderTexture.active = target;
        var image = new Texture2D(1280, 720, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0); image.Apply();
        RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target);
        File.WriteAllBytes(Path.Combine(output, name), image.EncodeToPNG()); Destroy(image);
        Note("frame " + name);
    }

    private IEnumerator Measure(Camera camera)
    {
        var pebble = Def("pebble");
        foreach (int count in new[] { 10000, 40000 })
        {
            var data = new PNGridWorldData(new PNGridWorldDescriptor(512, 512, .5f, "project_n:flat", 1), new[] { "project_n:grass" });
            var editor = new PNGridEditor(data); var list = new PNGridPlacements(data, editor, i => true);
            int side = (int)Math.Ceiling(Math.Sqrt(count)); float step = 250f / side;
            var placeClock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                float x = 3 + (i % side) * step, z = 3 + (i / side) * step;
                if (!list.TryPlaceSmall(pebble, PNPlacementFine.Ticks(x), PNPlacementFine.Ticks(z), 0, null, i % 2, out _, out var why)) throw new Exception("pebble " + i + ": " + why);
            }
            Note(count + " things placed in " + placeClock.Elapsed.TotalMilliseconds.ToString("F0") + " ms (list only)");
            var root = new GameObject("Look Measure " + count); made.Add(root);
            camera.transform.rotation = Quaternion.Euler(50, 0, 0); camera.transform.position = new Vector3(128, 0, 128) - camera.transform.forward * 330; camera.farClipPlane = 800;

            // A: chunk meshes (the view)
            var view = PNPlaceableLookView.Create(root.transform, data, list);
            yield return null; yield return null;
            double build = view.RebuildMilliseconds;
            int vertices = 0; long meshBytes = 0;
            foreach (var f in root.GetComponentsInChildren<MeshFilter>(true)) { if (f.sharedMesh == null) continue; vertices += f.sharedMesh.vertexCount; meshBytes += (long)f.sharedMesh.vertexCount * (12 + 8 + 16 + 16) + f.sharedMesh.GetIndexCount(0) * 2; }
            var a = Sample(camera, 120);
            list.TryPlaceSmall(pebble, PNPlacementFine.Ticks(1), PNPlacementFine.Ticks(1), 0, out var one, out _);
            yield return null;
            double oneChunk = view.RebuildMilliseconds;
            Note($"chunk meshes, {count} things: build {build:F1} ms, one chunk after a placement {oneChunk:F2} ms, {view.ChunkMeshes} meshes, {vertices} vertices, about {meshBytes / 1024} KB");
            yield return a;
            var chunkResult = lastSample;
            view.Dispose(); Destroy(view.gameObject);
            yield return null;

            // B: GPU instancing (the probe shader), the same things, arrays built once
#if UNITY_EDITOR
            var probeShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Tests/Core/LookProbe/PNPlaceableLookInstancedProbe.shader");
#else
            Shader probeShader = null;
#endif
            Check(probeShader != null && probeShader.isSupported, "the instancing probe shader loads");
            var material = new Material(probeShader) { enableInstancing = true, mainTexture = PNPlaceableLooks.Atlas }; made.Add(material);
            var quad = new Mesh(); made.Add(quad);
            quad.SetVertices(new[] { new Vector3(-.5f, 0, 0), new Vector3(.5f, 0, 0), new Vector3(.5f, 1, 0), new Vector3(-.5f, 1, 0) });
            quad.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) }); quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0); quad.bounds = new Bounds(Vector3.zero, Vector3.one * 4);
            var buildClock = System.Diagnostics.Stopwatch.StartNew();
            var batches = new List<(Matrix4x4[] m, MaterialPropertyBlock b, int n)>();
            var things = list.All.OrderBy(x => x.Id).ToList();
            for (int start = 0; start < things.Count; start += 1023)
            {
                int n = Math.Min(1023, things.Count - start); var matrices = new Matrix4x4[n]; var anchors = new Vector4[n]; var rects = new Vector4[n]; var sizes = new Vector4[n];
                for (int k = 0; k < n; k++)
                {
                    var q = PNLookPlacement.Quad(things[start + k], data.CellSize, null); PNPlaceableLooks.TryGet(q.Picture, out var uv);
                    anchors[k] = new Vector4(q.X, q.Y, q.Z, q.Phase); rects[k] = new Vector4(q.Mirror ? uv.xMax : uv.xMin, uv.yMin, q.Mirror ? uv.xMin : uv.xMax, uv.yMax); sizes[k] = new Vector4(q.Width, q.Height, q.BobAmplitude, q.BobPeriod);
                    matrices[k] = Matrix4x4.Translate(new Vector3(q.X, q.Y, q.Z));
                }
                var block = new MaterialPropertyBlock(); block.SetVectorArray("_Anchor", anchors); block.SetVectorArray("_Rect", rects); block.SetVectorArray("_Size", sizes);
                batches.Add((matrices, block, n));
            }
            double instBuild = buildClock.Elapsed.TotalMilliseconds;
            long instBytes = (long)things.Count * (64 + 48);
            yield return Sample(camera, 120, () => { foreach (var batch in batches) Graphics.DrawMeshInstanced(quad, 0, material, batch.m, batch.n, batch.b, UnityEngine.Rendering.ShadowCastingMode.Off, false, 0, camera); });
            var instResult = lastSample;
            Note($"instancing, {count} things: arrays {instBuild:F1} ms, {batches.Count} batches of up to 1023, about {instBytes / 1024} KB (matrices + three vectors, rebuilt for any change in a batch)");
            Note($"COMPARE {count}: chunk meshes draw calls {chunkResult.draws:F0}, batches {chunkResult.batches:F0}, render {chunkResult.ms:F2} ms | instancing draw calls {instResult.draws:F0}, batches {instResult.batches:F0}, render {instResult.ms:F2} ms");
            yield return Capture(camera, "measure_" + count + ".png");
            Destroy(root);
        }
        camera.farClipPlane = 200;
    }

    private (double draws, double batches, double ms) lastSample;
    // Renders the camera `frames` times (each in its own frame), averaging the Draw Calls and Batches counters and the CPU time of the Render call.
    private IEnumerator Sample(Camera camera, int frames, Action before = null)
    {
        var target = RenderTexture.GetTemporary(1280, 720, 24, RenderTextureFormat.ARGB32);
        using var draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        using var batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
        double drawSum = 0, batchSum = 0, msSum = 0; int n = 0;
        camera.targetTexture = target;
        for (int i = 0; i < frames + 10; i++)
        {
            yield return new WaitForEndOfFrame();
            before?.Invoke();
            var clock = System.Diagnostics.Stopwatch.StartNew(); camera.Render(); double ms = clock.Elapsed.TotalMilliseconds;
            yield return null;
            if (i < 10) continue;   // warm up
            drawSum += draws.LastValue; batchSum += batches.LastValue; msSum += ms; n++;
        }
        camera.targetTexture = null; RenderTexture.ReleaseTemporary(target);
        lastSample = (drawSum / n, batchSum / n, msSum / n);
    }
}
