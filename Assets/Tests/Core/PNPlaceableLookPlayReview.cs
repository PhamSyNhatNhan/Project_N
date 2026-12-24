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
    public static readonly string[] Ids = { "building", "crate_fine", "damaged", "table", "cup", "candle", "tree", "rock", "rock_plain", "crate", "rug", "wall", "frame", "chair", "stone", "pebble", "missing", "crate3d", "crate3d_bundle", "crate3d_plain", "crate3d_hand", "conveyor3d", "conveyor3d_bundle", "model_missing" };
    private static void Add(EveRegistryHub hub, string name, string json)
    {
        var id = EveId.Parse("review:look_" + name);
        hub.Instances().Register(new PNPlaceableDefinition(id, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(), JObject.Parse(json.Replace('\'', '"'))));
    }
    // The pictures of the PP2 looks, written beside the placeholder art.
    public static void WriteExtra(string pack)
    {
        Directory.CreateDirectory(Path.Combine(pack, "things"));
        void Write(string name, int side, Func<float, float, Color32> draw)
        {
            var pixels = new Color32[side * side]; for (int y = 0; y < side; y++) for (int x = 0; x < side; x++) pixels[y * side + x] = draw((x + .5f) / side, (y + .5f) / side);
            var t = new Texture2D(side, side, TextureFormat.RGBA32, false); t.SetPixels32(pixels); File.WriteAllBytes(Path.Combine(pack, "things", name), t.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(t);
        }
        Write("building.png", 1024, (x, y) => Building(x * 16, y * 16)); Write("crate_fine.png", 1024, Crate); Write("damaged.png", 128, Crate);
        var damaged = Path.Combine(pack, "things", "damaged.png"); var bytes = File.ReadAllBytes(damaged); for (int i = 60; i < bytes.Length - 20; i++) bytes[i] = (byte)(i * 37); File.WriteAllBytes(damaged, bytes);
    }
    private static readonly Color32 None = new Color32(0, 0, 0, 0);
    private static Color32 Crate(float x, float y) => x < .04f || x > .96f || y > .96f ? None : x < .14f || x > .86f || y < .1f || y > .86f || Mathf.Abs(x - y) < .05f ? new Color32(104, 70, 44, 255) : Mathf.Repeat(y, .2f) < .015f ? new Color32(130, 92, 58, 255) : new Color32(176, 130, 84, 255);
    // Metres, 0 to 16: walls with windows, a door, a roof with a hole one sees through.
    private static Color32 Building(float x, float y)
    {
        float cx = Mathf.Abs(x - 8);
        if (y > 9.5f)
        {
            float edge = (16 - y) * 1.15f; if (cx > edge) return None; if (cx > edge - .18f) return new Color32(92, 52, 46, 255);
            if (cx < .7f && y > 11 && y < 12.4f) return cx < .08f || Mathf.Abs(y - 11.7f) < .05f ? new Color32(70, 48, 36, 255) : None;
            return Mathf.Repeat(y, .42f) < .035f || Mathf.Repeat(x + Mathf.Floor(y / .42f) % 2 * .3f, .6f) < .03f ? new Color32(118, 58, 50, 255) : new Color32(176, 88, 72, 255);
        }
        if (cx > 7.2f) return None;
        if (cx > 6.95f || Mathf.Abs(y - 4.8f) < .12f || Mathf.Abs(cx - 3.4f) < .12f) return new Color32(96, 66, 46, 255);
        if (cx < .9f && y < 2.7f) return cx > .78f || y > 2.58f ? new Color32(70, 46, 34, 255) : new Color32(124, 84, 52, 255);
        float wx = Mathf.Repeat(x - .8f, 2.4f), wy = Mathf.Repeat(y, 4.8f);
        if (wx > .7f && wx < 1.7f && wy > 1.9f && wy < 3.4f) return wx < .78f || wx > 1.62f || wy < 1.98f || wy > 3.32f || Mathf.Abs(wx - 1.2f) < .035f || Mathf.Abs(wy - 2.65f) < .035f ? new Color32(84, 58, 44, 255) : new Color32(120, 164, 184, 255);
        return Mathf.Repeat(y, .8f) < .03f ? new Color32(188, 168, 136, 255) : new Color32(222, 204, 170, 255);
    }
    public void RegisterTest(EveRegistryHub hub) { }
    public void Register(EveRegistryHub hub)
    {
        Add(hub, "table", "{'footprint':{'width':2,'depth':1},'blocksPath':false,'provides':[{'tag':'project_n:surface_top','at':'top'}],'look':{'pictures':['things/table.png','things/table_dark.png'],'size':[1.0,0.9],'top':0.7}}");
        Add(hub, "cup", "{'small':{'circle':0.1},'tier':'top','requires':[{'rule':'project_n:under_tag','tag':'project_n:surface_top'}],'look':{'pictures':['things/cup.png'],'size':[0.2,0.22]}}");
        Add(hub, "candle", "{'small':{'circle':0.06},'tier':'top','dislodge':'vanish','requires':[{'rule':'project_n:under_tag','tag':'project_n:surface_top'}],'look':{'pictures':['things/candle.png'],'size':[0.12,0.3]}}");
        Add(hub, "tree", "{'footprint':{'width':1,'depth':1},'health':30,'look':{'pictures':['things/tree.png'],'size':[1.6,2.6],'pivot':[0,0.25]}}");
        Add(hub, "rock", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/rock.png'],'size':[1.0,0.7],'pivot':[0,0.25]}}");
        Add(hub, "rock_plain", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/rock.png'],'size':[1.0,0.7],'pivot':[0,0.25],'ink':null}}");   // PL4b: the same picture without ink
        Add(hub, "crate", "{'footprint':{'width':1,'depth':1},'health':20,'look':{'pictures':['things/crate.png'],'size':[0.9,0.9],'pivot':[0,0.05]}}");
        Add(hub, "crate_hatch", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/crate.png'],'size':[0.9,0.9],'pivot':[0,0.05],'hatch':true}}");   // 10.28: the same crate with hatching
        Add(hub, "crate_noshadow", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/crate.png'],'size':[0.9,0.9],'pivot':[0,0.05],'shadow':false}}");   // 10.13: no drawn shadow
        Add(hub, "rock_half", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/rock.png'],'size':[1.0,0.7],'pivot':[0,0.25],'shadow':{'cast':0.4,'foot':2}}}");
        Add(hub, "rug", "{'footprint':{'width':2,'depth':2},'tier':'floor','look':{'pictures':['things/rug.png'],'size':[1.0,1.0],'flat':true,'pivot':[0,0]}}");
        Add(hub, "wall", "{'footprint':{'width':1,'depth':1},'provides':[{'tag':'project_n:hang_face','at':'faces'}]}");
        Add(hub, "frame", "{'footprint':{'width':1,'depth':1},'tier':'hang','requires':[{'rule':'project_n:face_tag','tag':'project_n:hang_face'}],'look':{'pictures':['things/frame.png'],'size':[0.5,0.4],'lift':1.0}}");
        Add(hub, "chair", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':[['things/chair_0.png','things/chair_1.png','things/chair_2.png','things/chair_3.png']],'rotate':'four','size':[0.6,0.9]}}");
        Add(hub, "stone", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':['things/stone_floating.png'],'size':[0.9,0.6],'lift':0.8,'bob':{'amplitude':0.15,'period':2.5}}}");
        Add(hub, "pebble", "{'small':{'circle':0.2},'look':{'pictures':['things/rock.png'],'size':[0.4,0.28]}}");
        // PL7: decor (no id, in the chunk's decor list), standing and flat
        Add(hub, "decor", "{'small':{'circle':0.15},'tier':'floor','decor':true,'look':{'pictures':['things/rock.png','things/candle.png'],'size':[0.3,0.21]}}");
        Add(hub, "decor_model", "{'small':{'box':[0.4,0.4]},'tier':'floor','decor':true,'look':{'models':['models/crate.glb'],'size':[0.4,0.4],'rotate':'four'}}");   // 10.32
        Add(hub, "decor_flat", "{'small':{'circle':0.3},'tier':'floor','decor':true,'look':{'pictures':['things/rug.png'],'size':[0.6,0.6],'flat':true}}");
        // PL4c: 3D models, each shape from a glTF file of the pack and from the Unity bundle `review:pl4c_models` (the same meshes), one without ink, one missing
        Add(hub, "crate3d", "{'footprint':{'width':2,'depth':2},'health':20,'look':{'models':['models/crate.glb'],'size':[0.9,0.9]}}");
        Add(hub, "crate3d_bundle", "{'footprint':{'width':2,'depth':2},'look':{'models':[{'bundle':'pl4c_models','asset':'crate'}],'size':[0.9,0.9],'hatch':true}}");   // 10.28: hatched, beside the glTF one which is not
        Add(hub, "crate3d_hand", "{'footprint':{'width':2,'depth':2},'look':{'models':['models/crate_hand.glb'],'size':[0.95,0.95]}}");   // 10.31: the crate by the drawing rules for models
        Add(hub, "crate3d_plain", "{'footprint':{'width':2,'depth':2},'look':{'models':['models/crate.glb'],'size':[0.9,0.9],'ink':null}}");
        Add(hub, "conveyor3d", "{'footprint':{'width':2,'depth':2},'blocksPath':false,'look':{'models':['models/conveyor.glb'],'size':[1.0,0.6],'perspective':true}}");
        Add(hub, "conveyor3d_bundle", "{'footprint':{'width':2,'depth':2},'blocksPath':false,'look':{'models':[{'bundle':'pl4c_models','asset':'conveyor'}],'size':[1.0,0.6]}}");
        Add(hub, "model_missing", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'models':['models/none.glb'],'size':[1,1]}}");
        Add(hub, "missing", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':['things/none.png'],'size':[1,1]}}");
        // PP2 (Docs/PlaceablePagesPlan.md): a building of many tiles, a picture drawn much finer than it is kept, a file with a good header that is damaged inside
        Add(hub, "building", "{'footprint':{'width':8,'depth':2},'look':{'pictures':['things/building.png'],'size':[16,16],'pivot':[0,-0.4]}}");
        Add(hub, "crate_fine", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/crate_fine.png'],'size':[0.9,0.9],'pivot':[0,0.05]}}");
        Add(hub, "damaged", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/damaged.png'],'size':[0.9,0.9]}}");
        // PL8: ambience kinds (pictures given by the review, white; the kind colours them) and a lantern with a zone of motes around it
        hub.Ambience().Register(new PNAmbienceDefinition(EveId.Parse("review:amb_petals"), JObject.Parse("{'pictures':['amb/petal.png'],'motion':'fall','speed':0.45,'depth':[0,4],'size':[0.12,0.2],'spin':160,'color':'#F4A8C0','alpha':0.95,'sync':true}".Replace('\'', '"')), "review"));
        hub.Ambience().Register(new PNAmbienceDefinition(EveId.Parse("review:amb_motes"), JObject.Parse("{'pictures':['amb/mote.png'],'motion':'wander','speed':0.25,'depth':[0.3,1.6],'size':[0.08,0.16],'life':5,'color':'#FFE79A','alpha':1}".Replace('\'', '"')), "review"));
        Add(hub, "lantern", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':['things/candle.png'],'size':[0.3,0.75]},'ambience':[{'kind':'review:amb_motes','shape':'circle','circle':[0,0,2.2],'density':40}]}");
    }
}

// EN: PL4 review (Docs/PlaceablePlan.md 3.6-3.7, 8): Play Mode in the main Editor from an EMPTY scene, nothing saved. Writes the placeholder pictures into a scratch pack, starts an offline session with
//     the review placeables, creates the flat sandbox test world and checks: the pages of tiles (a 16 m building, a damaged file, a phone's few pages, pages the card dropped), pictures instead of markers (a thing without look and one with a broken picture keep the marker), walls hidden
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
    private AssetBundle modelBundle;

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

    // In a Player: `--pn-look-review=<output folder>` (a folder whose name starts with "Solid" runs only the steps of 10.31). The model bundle is read from `.utmp/PL4/ModelBundle` beside the exe.
#if !UNITY_EDITOR
    private static string PlayerFolder => Environment.GetCommandLineArgs().Where(x => x.StartsWith("--pn-look-review=")).Select(x => x.Substring("--pn-look-review=".Length)).FirstOrDefault();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void PlayerBegin()
    {
        var folder = PlayerFolder; if (folder == null) return;
        Directory.CreateDirectory(folder); PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));   // the real profile is not touched
        var old = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        UnityEngine.SceneManagement.SceneManager.SetActiveScene(UnityEngine.SceneManagement.SceneManager.CreateScene("Look Review")); UnityEngine.SceneManagement.SceneManager.UnloadSceneAsync(old);
        var root = new GameObject("Look Review"); DontDestroyOnLoad(root); root.AddComponent<PNPlaceableLookPlayReview>().Go(folder);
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
        PNPlaceableLooks.DetailOverride = PNPlaceableLooks.PageSizeOverride = PNPlaceableLooks.MaxPagesOverride = 0; PNPlaceableLooks.Invalidate();
        PNPlaceableModels.Invalidate(); PNPlaceableModels.BundleOverride = null; if (modelBundle != null) modelBundle.Unload(true);
        PNVisualPacks.Clear();   // the packs this review set (the game publishes its own when a session starts)
        Application.logMessageReceived -= Logged;
        Application.targetFrameRate = previousFrameRate; QualitySettings.vSyncCount = previousVSync; Application.runInBackground = previousBackground;
        bool pass = failure == null && errors == 0 && EveRegistrySession.State == EveSessionState.Stopped;
        evidence.Add($"RESULT {(pass ? "PASS" : "FAIL")} checks={checks} errors={errors} session={EveRegistrySession.State}");
        File.WriteAllLines(Path.Combine(output, "results.txt"), evidence);
        Destroy(gameObject);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;   // leave Play Mode; the caller reopens the authored scene
#else
        Application.Quit(pass ? 0 : 1);
#endif
    }

    private PNPlaceableDefinition Def(string name) => session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse("review:look_" + name));

    private IEnumerator Run()
    {
        Check(Application.isPlaying && EveRegistrySession.State == EveSessionState.Stopped, "starts in Play Mode with no running session");
        var pack = Path.Combine(output, "pack");
        Check(PNPlaceablePlaceholderArt.WriteAll(pack, t => t.EncodeToPNG()) == PNPlaceablePlaceholderArt.Base.Length, "the placeholder pictures are written into a scratch pack");
        PNPlaceableLookReviewContent.WriteExtra(pack); PNVisualPacks.Set("review", pack);
        Check(PNPlaceablePlaceholderModels.WriteGlb(pack) == 3, "the placeholder models are written as glTF into the scratch pack");
        var bundlePath = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "PL4", "ModelBundle", PNPlaceablePlaceholderModels.BundleName);
        modelBundle = File.Exists(bundlePath) ? AssetBundle.LoadFromFile(bundlePath) : null;
        Check(modelBundle != null, "the placeholder model bundle (built in the Editor before Play Mode) loads: " + bundlePath);
        PNPlaceableModels.BundleOverride = id => id == "review:pl4c_models" ? modelBundle : null;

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
        int lookPictures = PNPlaceableLooks.Definitions(session.Registry).SelectMany(d => d.Settings.Look.AllPictures().Select(pic => PNPlaceableLooks.Key(d.Settings.Look, pic))).Distinct().Count();
        var tiles = PNPlaceableLooks.Tiles;
        Check(PNPlaceableLooks.Ready && PNPlaceableLooks.Pages != null && PNPlaceableLooks.PictureCount == lookPictures - 2 && PNPlaceableLooks.BrokenCount == 2 && tiles.Waiting == 0 && tiles.RefusedSharp == 0,
            "the pages hold every look picture of the session, the missing and the damaged one are broken (" + PNPlaceableLooks.PictureCount + " pictures, " + PNPlaceableLooks.BakedTiles + " tiles on " + tiles.Pages + " pages of " + tiles.PageSize + ", " + (PNPlaceableLooks.PageBytes >> 20) + " MB, " + PNPlaceableLooks.LoadMilliseconds.ToString("F1") + " ms)");
        Check(controller.Looks != null && !PNPlaceableLooks.Drawable(Def("missing")) && !PNPlaceableLooks.Drawable(Def("damaged")) && PNPlaceableLooks.Drawable(Def("table")), "the world has a look view; a definition with a broken picture is not drawable");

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
        var tree = Put("tree", 26, 32); var rock = Put("rock", 38, 30); var rockPlain = Put("rock_plain", 40, 30); var crate = Put("crate", 29, 31);
        var wall = Put("wall", 36, 33); var frame = Put("frame", 36, 33, 2);
        var chairs = Enumerable.Range(0, 4).Select(d => Put("chair", 30 + d * 2, 22, d)).ToList();
        var stone = Put("stone", 40, 26);
        var plain = Put("missing", 22, 30); var damaged = Put("damaged", 18, 22);
        var marker = p.TryPlace(session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(PNPlaceableIds.Marker), 20, 26, 0, out var m, out _) ? m : null;
        for (int i = 0; i < 8; i++) { controller.Pump(); yield return null; }
        var shown = new[] { rug, table, table2, cup, candle, tree, rock, rockPlain, crate, frame, stone }.Concat(chairs).ToList();
        Check(shown.All(x => controller.Looks.Shows(x.Id)) && !controller.Looks.Shows(wall.Id) && !controller.Looks.Shows(plain.Id), "every thing with a loaded look is drawn as a picture; the wall (no look) and the broken one are not");
        Check(GameObject.Find("marker " + plain.Id) != null && marker != null && GameObject.Find("marker " + marker.Id) != null && GameObject.Find("marker " + cup.Id) == null && GameObject.Find("marker " + table.Id) == null,
            "a thing without a look and one with a broken picture keep the placeholder marker; pictured things have none");
        Check(host.HideWall(26, 32) && host.HideWall(29, 31) && !host.HideWall(36, 33) && !host.HideWall(18, 22) && !controller.Looks.Shows(damaged.Id), "the wall blocks of a pictured tree and crate are hidden; a plain wall and a thing with a damaged picture keep their block");
        Check(controller.Looks.ChunkMeshes >= 2, "the pictures are gathered into chunk meshes (" + controller.Looks.ChunkMeshes + " meshes, one standing and one flat at least)");

        // ---- PL4b: ink baked into the pictures ----
        var rockLook = Def("rock").Settings.Look; var plainLook = Def("rock_plain").Settings.Look;
        Check(rockLook.Ink == PNPlaceableLook.DefaultInk && !plainLook.Ink.IsValid && PNInks.TryFind(session.Registry, PNPlaceableLook.DefaultInk, out _),
            "a look without `ink` uses the registered default ink of placed things; `ink: null` has none");
        int inkedEntries = PNPlaceableLooks.Definitions(session.Registry).SelectMany(d => d.Settings.Look.AllPictures().Where(pic => d.Settings.Look.Ink.IsValid).Select(pic => PNPlaceableLooks.Key(d.Settings.Look, pic))).Distinct().Count() - 2;   // minus the missing and the damaged picture
        Check(PNPlaceableLooks.InkedCount == inkedEntries, "every readable picture with an ink is baked (" + PNPlaceableLooks.InkedCount + " of " + inkedEntries + ", " + PNPlaceableLooks.BakeMilliseconds.ToString("F1") + " ms)");
        var rockPicture = rockLook.AllPictures().First();
        int Of(string id) { var look = Def(id).Settings.Look; if (!PNPlaceableLooks.TryGet(look, look.AllPictures().First(), out int index)) throw new Exception(id + " has no picture"); return index; }
        int inkedRock = Of("rock"), plainRock = Of("rock_plain"); int border = tiles.Tiling(inkedRock).Border;
        Check(inkedRock != plainRock && border == PNLookTiling.InkBorder && tiles.Tiling(plainRock).Border == 0, "one picture with and without ink is kept twice; the inked one carries a border (" + border + " pixels), the plain one none");
        {
            // the baked copy differs from the plain one inside the picture (the marks), put together from the tiles
            var inked = PNPlaceableLooks.ReadBack(inkedRock); var bare = PNPlaceableLooks.ReadBack(plainRock); int samples = 0, differ = 0, outside = 0;
            for (int i = 0; i < 40; i++) for (int k = 0; k < 40; k++)   // the plain one is kept as it was drawn, the inked one denser
            {
                float u = (i + .5f) / 40, v = (k + .5f) / 40; var a = bare.GetPixelBilinear(u, v); var drawn = inked.GetPixelBilinear((border + u * (inked.width - 2 * border)) / inked.width, (border + v * (inked.height - 2 * border)) / inked.height);
                if (a.a > .5f) { samples++; if (Mathf.Abs(a.r - drawn.r) + Mathf.Abs(a.g - drawn.g) + Mathf.Abs(a.b - drawn.b) > .04f) differ++; }
            }
            for (int y = 0; y < inked.height; y++) if (inked.GetPixel(border / 2, y).a > .1f) outside++;
            Destroy(inked); Destroy(bare);
            Check(samples > 100 && differ > samples / 5, "the inked picture differs from the plain one inside the silhouette (" + differ + " of " + samples + " samples)");
            Note("ink marks in the left border column of the inked rock: " + outside + " pixels");
        }
        {
            // plan 10.26: an inked picture is kept at 192 to 384 px/m (the hatching does not fit in less) whatever size the file has, and one picture drawn at two sizes is baked for each of them
            double Density(string id) => tiles.Tiling(Of(id)).Density; var asked = new[] { "rock", "chair", "table", "tree", "crate", "pebble", "crate_fine", "building" };
            Check(asked.All(x => Density(x) >= (PNPlaceableLooks.Low ? 95 : 190) && Density(x) <= 385), "every picture is kept dense enough for the hatching and no denser than needed (" + string.Join(", ", asked.Select(x => x + " " + Density(x).ToString("F0"))) + " px/m)");
            Check(!Def("crate").Settings.Look.Hatch && Def("crate_hatch").Settings.Look.Hatch && Of("crate") != Of("crate_hatch"), "one picture with and without `hatch` is kept twice (plan 10.28)");
            Check(Of("rock") != Of("pebble"), "the rock picture drawn 1 m and 0.4 m wide is kept twice, each with strokes of its own size");
            var building = tiles.Tiling(Of("building")); int seen = Enumerable.Range(0, building.Count).Count(i => !tiles.IsEmpty(tiles.SharpNumber(Of("building"), i)));
            Check(building.Count > 100 && seen < building.Count, "the 16 m building is cut into " + building.Count + " tiles, " + (building.Count - seen) + " of them see-through and not kept; the fine crate into " + tiles.Tiling(Of("crate_fine")).Count);
        }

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
        var unlit = new Material(Plain); unlit.SetColor("_BaseColor", new Color(.95f, .25f, .2f)); made.Add(unlit); body.GetComponent<Renderer>().sharedMaterial = unlit;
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
        if (Path.GetFileName(output.TrimEnd('/', '\\')).StartsWith("Solid")) { yield return Solid(camera, hostPosition, Put); yield break; }   // only the steps of 10.31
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
        {
            // PL4b close-ups: the inked rock beside the plain one, then the same at the Low ground sharpness and under a tiny memory budget
            var rocks = hostPosition + new Vector3(19.75f, 0, 15.25f);
            void Close(float pitch, float distance) { cameraObject.transform.rotation = Quaternion.Euler(pitch, 0, 0); cameraObject.transform.position = rocks - cameraObject.transform.forward * distance; }
            Close(50, 6); yield return Capture(camera, "ink_rocks.png");
            {
                // PL4b2: a real puppet (the Starweaver prop) beside the rocks, to compare stroke widths in one frame
                var propObject = new GameObject("Look Review Puppet"); made.Add(propObject);
                propObject.transform.position = hostPosition + new Vector3(21.9f, 0, 15.1f);
                var prop = propObject.AddComponent<PNVisualProp>();
                try { prop.Build(session.Registry); Note("puppet beside the rocks: built"); }
                catch (Exception e) { Note("puppet beside the rocks could not be built: " + e.Message); }
                for (int i = 0; i < 10; i++) yield return null;
                Close(50, 7); cameraObject.transform.position += new Vector3(1f, 0, 0); yield return Capture(camera, "ink_rocks_puppet.png");
                Close(50, 3.5f); cameraObject.transform.position += new Vector3(1.4f, 0, 0); yield return Capture(camera, "ink_rocks_puppet_close.png");
                // plan 10.26: a chair, a table and a 2D crate beside the same puppet
                propObject.transform.position = hostPosition + new Vector3(16f, 0, 10.6f); for (int i = 0; i < 4; i++) yield return null;
                shotWidth = 1920; shotHeight = 1080; cameraObject.transform.position = hostPosition + new Vector3(16f, 0, 11.4f) - cameraObject.transform.forward * 5.5f; yield return Capture(camera, "ink_chairs_puppet.png");
                var hatched = Put("crate_hatch", 33, 31); controller.Pump();   // 10.28: right of the puppet, the plain one is left
                propObject.transform.position = hostPosition + new Vector3(15.9f, 0, 15.2f); for (int i = 0; i < 4; i++) yield return null;
                cameraObject.transform.position = hostPosition + new Vector3(15.6f, 0, 15.6f) - cameraObject.transform.forward * 5.5f; yield return Capture(camera, "ink_crate_puppet.png"); p.Remove(hatched.Id); controller.Pump();
                shotWidth = 1280; shotHeight = 720;
                Destroy(propObject);
            }
            Close(50, 12); cameraObject.transform.position = centre - cameraObject.transform.forward * 12 + new Vector3(-1.5f, 0, -1f); yield return Capture(camera, "ink_table.png");
            {
                // PP2: the 16 m building, near its door and whole; the same with a phone's few pages, where most of it is drawn from the blurry copy
                var building = Put("building", 28, 48); controller.Pump(); yield return null; var door = hostPosition + new Vector3(16f, 0, 24.4f);
                void Before(float up, float pitch, float distance) { cameraObject.transform.rotation = Quaternion.Euler(pitch, 0, 0); cameraObject.transform.position = door + cameraObject.transform.up * up - cameraObject.transform.forward * distance; }
                shotWidth = 1920; shotHeight = 1080; Before(2.5f, 38, 14); yield return Capture(camera, "building_door.png"); Before(8f, 50, 34); yield return Capture(camera, "building.png");
                var few = PNPlaceableLooks.PageBytes; PNPlaceableLooks.PageSizeOverride = PNPictureBudget.PhonePageSize; PNPlaceableLooks.MaxPagesOverride = PNPictureBudget.Of(true, 0, 0, true).Pages; yield return Rebuild();
                Check(PNPlaceableLooks.Tiles.RefusedSharp > 0 && PNPlaceableLooks.Tiles.RefusedBlurry == 0 && PNPlaceableLooks.PageBytes < few && controller.Looks.Shows(building.Id), "with the pages of a phone " + PNPlaceableLooks.Tiles.RefusedSharp + " tiles do not fit and every picture still shows (" + (PNPlaceableLooks.PageBytes >> 20) + " MB)");
                Before(2.5f, 38, 14); yield return Capture(camera, "building_door_phone.png"); Before(8f, 50, 34); yield return Capture(camera, "building_phone.png");
                PNPlaceableLooks.PageSizeOverride = PNPlaceableLooks.MaxPagesOverride = 0; yield return Rebuild(); p.Remove(building.Id); controller.Pump(); shotWidth = 1280; shotHeight = 720;
            }
            long fullBytes = PNPlaceableLooks.PageBytes; int fullTiles = PNPlaceableLooks.BakedTiles;
            Note("pages at the device sharpness: " + PNPlaceableLooks.Tiles.Pages + " of " + PNPlaceableLooks.Tiles.PageSize + ", " + (fullBytes / 1024) + " KB with mips, " + fullTiles + " tiles");
            IEnumerator Rebuild()
            {
                PNPlaceableLooks.Invalidate();
                while (!PNPlaceableLooks.Prepare(session.Registry, 8)) yield return null;
                for (int i = 0; i < 4; i++) { controller.Pump(); yield return null; }
            }
            PNPlaceableLooks.DetailOverride = PNGroundDetails.LowPixelsPerMetre;
            yield return Rebuild();
            Check(PNPlaceableLooks.Low && PNPlaceableLooks.PageBytes <= fullBytes && PNPlaceableLooks.BakedTiles < fullTiles && controller.Looks.Shows(rock.Id) && controller.Looks.Shows(rockPlain.Id),
                "at the Low sharpness every picture is kept at half the density (" + PNPlaceableLooks.BakedTiles + " tiles of " + fullTiles + ", " + (PNPlaceableLooks.PageBytes / 1024) + " KB) and the things are drawn again");
            Close(50, 6); yield return Capture(camera, "ink_rocks_low.png");
            PNPlaceableLooks.DetailOverride = 0;
            yield return Rebuild();
            Check(!PNPlaceableLooks.Low && PNPlaceableLooks.PageBytes == fullBytes && PNPlaceableLooks.BakedTiles == fullTiles, "back at the device sharpness the pages are full size again");
            {
                // PP2: the card drops the pages (a phone back from another app); they are baked again while the game runs, and look the same
                Aim(50, 5); cameraObject.transform.position += new Vector3(0, 0, .8f); yield return Capture(camera, "pages_before_loss.png"); /* nothing here bobs */ PNPlaceableLooks.Pages.Release(); int waited = 0;
                do { yield return null; waited++; } while (waited < 600 && (PNPlaceableLooks.Losses == 0 || PNPlaceableLooks.Tiles.Waiting > 0));
                Check(PNPlaceableLooks.Losses == 1 && PNPlaceableLooks.Tiles.Waiting == 0 && PNPlaceableLooks.Pages.IsCreated(), "pages the card dropped are baked again within " + waited + " frames"); yield return Capture(camera, "pages_after_loss.png");
                Check(File.ReadAllBytes(Path.Combine(output, "pages_before_loss.png")).SequenceEqual(File.ReadAllBytes(Path.Combine(output, "pages_after_loss.png"))), "and the picture on the screen is the same as before");
                // a file that is damaged by the time it is read again: the thing falls back to its block while the game runs, and has its picture again after the next loading
                var file = Path.Combine(output, "pack", "things", "crate.png"); var good = File.ReadAllBytes(file); var bad = (byte[])good.Clone(); for (int i = 60; i < bad.Length - 20; i++) bad[i] = (byte)(i * 37); File.WriteAllBytes(file, bad);
                PNPlaceableLooks.Pages.Release(); waited = 0; do { yield return null; waited++; } while (waited < 600 && (PNPlaceableLooks.Losses < 2 || PNPlaceableLooks.Tiles.Waiting > 0)); yield return null;
                bool fell = !controller.Looks.Shows(crate.Id) && !host.HideWall(29, 31) && controller.Looks.Shows(rock.Id); File.WriteAllBytes(file, good); yield return Rebuild();
                Check(fell && controller.Looks.Shows(crate.Id) && host.HideWall(29, 31), "a picture that turns out damaged while the game runs is replaced by the block, and comes back with the next loading");
            }
            Aim(50, 22);
        }

        // ---- PL4c: 3D models (glTF and bundle), with and without ink, beside the pictures ----
        {
            int modelKeys = PNPlaceableModels.Definitions(session.Registry).SelectMany(d => d.Settings.Look.Models.Select(mm => PNPlaceableModels.Key(d.Settings.Look, mm))).Distinct().Count();
            Check(PNPlaceableModels.Ready && PNPlaceableModels.Count == modelKeys - 1 && PNPlaceableModels.BrokenCount == 1,
                "every model of the session loads, the missing one is broken (" + PNPlaceableModels.Count + " models, " + PNPlaceableModels.LoadMilliseconds.ToString("F1") + " ms, mesh about " + (PNPlaceableModels.MeshBytes / 1024) + " KB, textures " + (PNPlaceableModels.TextureBytes / 1024) + " KB)");
            Check(PNPlaceableModels.TryGet(Def("crate3d").Settings.Look, Def("crate3d").Settings.Look.Models[0], out var inkedCrate) && inkedCrate.Materials[0].GetFloat("_InkIndex") > 0
                && PNPlaceableModels.TryGet(Def("crate3d_plain").Settings.Look, Def("crate3d_plain").Settings.Look.Models[0], out var plainCrate) && plainCrate.Materials[0].GetFloat("_InkIndex") == 0,
                "an inked model names its ink's row of the screen ink table, a model without ink names none (PL4c2 B)");
            Check(PNPlaceableModels.TryGet(Def("crate3d").Settings.Look, Def("crate3d").Settings.Look.Models[0], out var glbCrate) && PNPlaceableModels.TryGet(Def("crate3d_bundle").Settings.Look, Def("crate3d_bundle").Settings.Look.Models[0], out var bundleCrate)
                && glbCrate.Mesh.vertexCount == bundleCrate.Mesh.vertexCount && Vector3.Distance(glbCrate.BottomCentre, bundleCrate.BottomCentre) < 1e-3f && Mathf.Abs(glbCrate.Bounds.Y1 - bundleCrate.Bounds.Y1) < 1e-3f,
                "the glTF crate and the bundle crate come out the same (" + glbCrate.Mesh.vertexCount + " vertices, same box)");
            Check(PNPlaceableModels.TryGet(Def("crate3d_bundle").Settings.Look, Def("crate3d_bundle").Settings.Look.Models[0], out var hatchedCrate) && hatchedCrate.Materials[0].GetFloat("_InkIndex") > 0 && hatchedCrate.Materials[0].GetFloat("_InkIndex") != glbCrate.Materials[0].GetFloat("_InkIndex"), "a model with `hatch` uses another row of the ink table than one without (plan 10.28)");
            Check(!PNPlaceableModels.Drawable(Def("model_missing")) && PNPlaceableModels.Drawable(Def("conveyor3d_bundle")) && !PNPlaceableLooks.Drawable(Def("crate3d")), "a definition with a missing model is not drawable; a model look is not a picture");
            var c1 = Put("crate3d", 44, 28); var c2 = Put("crate3d_bundle", 47, 28); var c3 = Put("crate3d_plain", 50, 28);
            var belts = Enumerable.Range(0, 4).Select(d => Put("conveyor3d", 44 + d * 3, 24, d)).ToList();
            var beltB = Put("conveyor3d_bundle", 44, 20, 0);
            var gone = Put("model_missing", 50, 20);
            for (int i = 0; i < 4; i++) { controller.Pump(); yield return null; }
            var models = new[] { c1, c2, c3, beltB }.Concat(belts).ToList();
            Check(models.All(x => controller.Looks.Shows(x.Id) && controller.Looks.Models.Shows(x.Id)) && !controller.Looks.Shows(gone.Id) && GameObject.Find("marker " + gone.Id) != null,
                "every thing with a loaded model is drawn as a model; the missing one keeps the marker");
            Check(host.HideWall(44, 28) && host.HideWall(45, 29), "the wall blocks under a blocking model are hidden");
            Check(PNPlaceableModelInk.Flatness == 1 && PNPlaceableModelInk.Tones == 1 && PNPlaceableModelInk.CreaseWidth == 2 && Def("conveyor3d").Settings.Look.Perspective && !Def("crate3d").Settings.Look.Perspective,
                "models are drawn flattened, with face tones and lines between faces; the conveyor keeps its perspective (10.31)");
            var pose = PNLookPlacement.ModelPose(belts[1], data.CellSize, null);
            Check(pose.Turns == 1 && PNLookPlacement.ModelPose(belts[0], data.CellSize, null).Turns == 0, "a conveyor turned once is drawn turned a quarter (four real directions)");
            p.Damage(c1.Id, 1);
            yield return null; yield return null;
            Check(controller.Looks.Models.Shows(c1.Id), "a hit model shakes and stays drawn");
            yield return new WaitForSeconds(PNPlaceableLookView.ShakeSeconds + .2f);
            Note("model draw calls in the last frame: " + controller.Looks.Models.DrawCallsLastFrame + ", rebuild " + controller.Looks.Models.RebuildMilliseconds.ToString("F2") + " ms");
            var spot = hostPosition + new Vector3(23f, 0, 13f);
            void Look(float pitch, float distance) { cameraObject.transform.rotation = Quaternion.Euler(pitch, 0, 0); cameraObject.transform.position = spot - cameraObject.transform.forward * distance; }
            yield return Drawn(camera, hostPosition + new Vector3(22.5f, .45f, 14.5f), "the inked crate"); yield return Drawn(camera, hostPosition + new Vector3(25.5f, .45f, 14.5f), "the crate without ink");
            Look(50, 9); yield return Capture(camera, "models_50.png");
            Look(30, 8); yield return Capture(camera, "models_30.png");
            Look(65, 8); yield return Capture(camera, "models_65.png");
            {
                // PL4c2: two inked crates overlapping on the screen (the farther one behind and to the side) and a plain one beside them: each front thing draws its own contour
                var front = Put("crate3d", 47, 33); var back = Put("crate3d_bundle", 48, 35, 1); var plainNear = Put("crate3d_plain", 44, 33);
                for (int i = 0; i < 3; i++) { controller.Pump(); yield return null; }
                Check(controller.Looks.Models.Shows(front.Id) && controller.Looks.Models.Shows(back.Id), "the overlapping crates are drawn");
                var overlapSpot = hostPosition + new Vector3(23.5f, 0, 17f);
                cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = overlapSpot - cameraObject.transform.forward * 7; yield return Capture(camera, "models_overlap.png");
                cameraObject.transform.position = overlapSpot - cameraObject.transform.forward * 3.5f; yield return Capture(camera, "models_overlap_close.png");
                Note("model contour: mask draws " + PNPlaceableModelInk.MaskDrawsLastFrame + ", coverage " + PNPlaceableModelInk.ReachSizeLastFrame);
                PNPlaceableModelInk.Enabled = false; yield return Capture(camera, "models_overlap_close_nocontour.png"); PNPlaceableModelInk.Enabled = true;
                // a thing (it writes depth) 15 cm in front, and a character's kind of picture (transparent queue, no depth) half a metre in front
                yield return Through(camera, "model_solid", hostPosition, front, .15f, false); yield return Through(camera, "model_character", hostPosition, front, .5f, true);
                var chair2d = Put("chair", 45, 37, 1); for (int i = 0; i < 3; i++) { controller.Pump(); yield return null; }
                cameraObject.transform.position = hostPosition + new Vector3(22.7f, 0, 18.7f) - cameraObject.transform.forward * 3.5f;
                yield return Through(camera, "picture_solid", hostPosition, chair2d, .15f, false); yield return Through(camera, "picture_character", hostPosition, chair2d, .5f, true);
                p.Remove(chair2d.Id);
                p.Remove(front.Id); p.Remove(back.Id); p.Remove(plainNear.Id);
                for (int i = 0; i < 3; i++) { controller.Pump(); yield return null; }
            }
            // beside the pictures (the inked rock, the pictured crate) and the stand-in character
            body.transform.rotation = Quaternion.Euler(50, 0, 0); body.transform.position = hostPosition + new Vector3(21.25f, 0, 14.25f) + body.transform.up * .8f;
            var near = hostPosition + new Vector3(20.5f, 0, 14.5f);
            cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = near - cameraObject.transform.forward * 7;
            yield return Capture(camera, "models_beside_pictures.png");
            // the fade: the character just behind a crate
            var behindCrate = hostPosition + new Vector3(22.5f, 0, 15.2f); var target = new GameObject("model fade target"); made.Add(target); target.transform.position = behindCrate;
            body.transform.position = behindCrate + body.transform.up * .8f;
            PNPlaceableLookView.FadeTarget = target.transform; Look(50, 9);
            yield return Capture(camera, "models_fade.png");
            PNPlaceableLookView.FadeTarget = null;
            Stand(50);
            Aim(50, 22);
            {
                // PL11 leftovers (Docs/PlaceablePlan.md 10.24): the 3D crates beside a real puppet in one frame at each ink mode (the crates bake their ink at every mode, only the puppet changes),
                // at the standard 1080p zoom, and once with an orthographic camera.
                var propObject = new GameObject("Ink Mode Puppet"); made.Add(propObject);
                propObject.transform.position = hostPosition + new Vector3(24f, 0, 13.2f);
                var prop = propObject.AddComponent<PNVisualProp>();
                bool built = true; try { prop.Build(session.Registry); } catch (Exception e) { built = false; Note("ink mode puppet could not be built: " + e.Message); }
                var crateSpot = hostPosition + new Vector3(23.75f, 0, 14f);
                void InkView(float distance) { cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = crateSpot - cameraObject.transform.forward * distance; }
                var firstMode = PNVisualPaperSettings.Ink; shotWidth = 1920; shotHeight = 1080;
                foreach (var mode in new[] { PNInkMode.Baked, PNInkMode.LiveKeyActors, PNInkMode.LiveActors, PNInkMode.LiveAll })
                {
                    PNVisualPaperSettings.Ink = mode;
                    for (int i = 0; i < 12; i++) yield return null;
                    InkView(5.5f); yield return Capture(camera, "ink_mode_" + PNInkModes.Id(mode) + ".png");
                    Check(controller.Looks.Models.Shows(c1.Id) && controller.Looks.Models.Shows(c3.Id), "at the ink mode " + PNInkModes.Id(mode) + " the 3D crates are still drawn");
                    Check(PNPlaceableModels.TryGet(Def("crate3d").Settings.Look, Def("crate3d").Settings.Look.Models[0], out var modeCrate) && modeCrate.Materials[0].GetFloat("_InkIndex") > 0, "at the ink mode " + PNInkModes.Id(mode) + " the crate keeps its baked ink row");
                }
                PNVisualPaperSettings.Ink = PNInkMode.Baked; for (int i = 0; i < 12; i++) yield return null;
                foreach (float distance in new[] { 5.5f, 14f })
                {
                    InkView(distance); sampleWidth = 1920; sampleHeight = 1080; yield return Sample(camera, 120, () => controller.Looks.Models.Draw(camera)); sampleWidth = 1280; sampleHeight = 720;
                    Note("the models of this scene at " + distance + " m, 1080p, GPU time of the contour passes: " + lastPasses);
                }
                InkView(3f); cameraObject.transform.position += new Vector3(.8f, 0, 0); yield return Capture(camera, "ink_models_puppet_close.png");
                InkView(5.5f);
                bool wasOrtho = camera.orthographic; float wasSize = camera.orthographicSize;
                camera.orthographic = true; camera.orthographicSize = 2.2f; camera.nearClipPlane = -50; yield return Capture(camera, "models_ortho.png");
                camera.orthographic = wasOrtho; camera.orthographicSize = wasSize; camera.nearClipPlane = .3f;
                shotWidth = 1280; shotHeight = 720; PNVisualPaperSettings.Ink = firstMode;
                Note("PL11 ink modes: puppet built " + built + ", frames ink_mode_*.png, ink_models_puppet_close.png, models_ortho.png (1920 x 1080)");
                Destroy(propObject);
            }
        }

        {
            // drawn shadows (Docs/PlaceablePlan.md 10.12): on by default; the same views with and without; frames inspected by eye
            Check(PNDrawnShadows.Enabled, "drawn shadows are on by default");
            var scene = hostPosition + new Vector3(16f, 0, 14.5f);
            void View(float pitch, float distance) { cameraObject.transform.rotation = Quaternion.Euler(pitch, 0, 0); cameraObject.transform.position = scene - cameraObject.transform.forward * distance; }
            View(50, 16);
            PNDrawnShadows.Enabled = false; yield return Capture(camera, "shade_off.png"); var off = lastImage;
            PNDrawnShadows.Enabled = true; yield return Capture(camera, "shade_on.png"); var on = lastImage;
            {
                var pa = off.GetPixels32(); var pb = on.GetPixels32(); int darker = 0;
                for (int i = 0; i < pa.Length; i++) if (pa[i].r + pa[i].g + pa[i].b - (pb[i].r + pb[i].g + pb[i].b) > 30) darker++;
                Destroy(off); Destroy(on); lastImage = null;
                Check(darker > pa.Length / 100, "the drawn shadows darken the ground (" + (darker * 100f / pa.Length).ToString("F1") + "% of the pixels)");
            }
            View(30, 14); yield return Capture(camera, "shade_pitch30.png");
            View(65, 12); yield return Capture(camera, "shade_pitch65.png");
            View(50, 7); cameraObject.transform.position += new Vector3(-1.5f, 0, 0); yield return Capture(camera, "shade_close.png");
            {   // things on a top (10.14): the cup and the candle shadow the drawn table top
                var tableSpot = hostPosition + new Vector3(15.5f, 0, 13.2f);
                cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = tableSpot - cameraObject.transform.forward * 3.2f; yield return Capture(camera, "shade_table_top.png");
                View(50, 7); cameraObject.transform.position += new Vector3(-1.5f, 0, 0);
            }
            { float st = PNDrawnShadows.Strength, ft = PNDrawnShadows.FootStrength; PNDrawnShadows.Strength = 0; PNDrawnShadows.FootStrength = 1; yield return Capture(camera, "shade_close_foot_only.png"); PNDrawnShadows.Strength = st; PNDrawnShadows.FootStrength = ft; }
            var models = hostPosition + new Vector3(23f, 0, 13f); cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = models - cameraObject.transform.forward * 9;
            yield return Capture(camera, "shade_models.png");
            Note("model draw calls with shadows: " + controller.Looks.Models.DrawCallsLastFrame);
            int FootDraws() => controller.Looks.GetComponentsInChildren<MeshRenderer>(true).Count(r => r.gameObject.activeSelf && r.sharedMaterials.Any(m => m != null && m.name.Contains("(foot)")));
            Check(FootDraws() == 0, "no thing has a foot patch by default, and no mesh draws the patch pass (plan 10.29)");
            // the look's `shadow` (10.13): a crate without and a rock with a light shadow and a strong patch, beside the plain crate
            var noShadow = Put("crate_noshadow", 32, 31); var half = Put("rock_half", 33, 29);
            for (int i = 0; i < 3; i++) { controller.Pump(); yield return null; }
            View(50, 7); cameraObject.transform.position += new Vector3(-0.5f, 0, 0); yield return Capture(camera, "shade_look_field.png");
            Check(FootDraws() == 1, "a look with `shadow.foot` brings the patch pass back for its chunk (" + FootDraws() + ")");
            p.Remove(noShadow.Id); p.Remove(half.Id);
            for (int i = 0; i < 3; i++) { controller.Pump(); yield return null; }
            // a puppet's slanted shadow (Gura, from its own mesh through PNGroundShadow) beside the tree and the crate; jumping (drawn higher), facing left
            var puppetObject = new GameObject("shade puppet"); made.Add(puppetObject);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(puppetObject, host.gameObject.scene);   // the ground ray goes through the world's own physics scene, like a spawned body's
            puppetObject.transform.position = hostPosition + new Vector3(13.9f, 0, 14.6f);
            var puppet = puppetObject.AddComponent<PNVisualProp>(); puppet.Build(session.Registry);
            Check(puppet.Actor != null, "the review puppet is built");
            var ground = PNGroundShadow.Ensure(puppetObject, null);
            for (int i = 0; i < 6; i++) yield return null;
            Check(ground != null && ground.Visible && ground.Slanted && !ground.GetComponent<SpriteRenderer>().enabled, "the puppet's shadow shows as the slanted shadow alone (the soft ellipse is hidden, plan 10.14)");
            var puppetSpot = hostPosition + new Vector3(14f, 0, 15f);
            void PuppetView(float distance) { cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = puppetSpot - cameraObject.transform.forward * distance; }
            PuppetView(7); yield return Capture(camera, "shade_puppet.png");
            PNDrawnShadows.Puppets = false; yield return null; yield return Capture(camera, "shade_puppet_off.png");
            Check(ground.Visible && !ground.Slanted && ground.GetComponent<SpriteRenderer>().enabled, "with puppet shadows off the soft ellipse comes back");
            PNDrawnShadows.Puppets = true; yield return null;
            puppet.Actor.SetFacingLeft(true); yield return null; yield return Capture(camera, "shade_puppet_left.png"); puppet.Actor.SetFacingLeft(false);
            puppet.Actor.transform.parent.position += Vector3.up * .6f; yield return null; yield return null; yield return Capture(camera, "shade_puppet_jump.png");
            Destroy(puppetObject);
            // the hand's preview (PlaceablePlan 3.5, PL5): a see-through chair turned once where it may stand (white) and a table over the crate (red); never a placed thing, one at a time
            int placedBefore = p.All.Count();
            View(50, 7); cameraObject.transform.position += new Vector3(-1.5f, 0, 0);
            Check(controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("chair"), 27, 28, 1, 0), new Color(1, 1, 1, .62f)), "the preview of a chair shows its picture");
            yield return null; yield return Capture(camera, "ghost_allowed.png");
            Check(controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("table"), 29, 31, 0, 1), new Color(1f, .42f, .38f, .62f)), "the preview moves to a table over the crate, tinted red");
            yield return null; yield return Capture(camera, "ghost_refused.png");
            Check(p.All.Count() == placedBefore && !controller.Looks.Shows(PNPlacedObject.PreviewId), "a preview is not a placed thing");
            // 10.32: the preview of 3D things, over a crate that stands in front, refused, and a joined belt that turns
            bool ModelGhost() => GameObject.Find("model preview") != null;
            Check(controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("crate3d"), 27, 28, 1, 0), new Color(1, 1, 1, .62f)) && ModelGhost(), "the preview of a 3D crate shows its model");
            yield return null; yield return Capture(camera, "ghost_model_allowed.png");
            Check(controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("crate3d"), 29, 31, 0, 0), new Color(1f, .42f, .38f, .62f)), "it moves over the crate, tinted red");
            yield return null; yield return Capture(camera, "ghost_model_refused.png");
            Check(controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("conveyor3d_bundle"), 27, 28, 1, 0), new Color(1, 1, 1, .62f)), "the preview of a bundle's conveyor, turned");
            yield return null; yield return Capture(camera, "ghost_model_belt.png");
            Check(!controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("model_missing"), 27, 28, 0, 0), Color.white) && !ModelGhost(), "a model that did not load has no preview");
            Check(controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("crate3d"), 27, 28, 0, 0), Color.white) && controller.Looks.ShowGhost(PNPlacedObject.Preview(Def("chair"), 27, 28, 0, 0), Color.white) && !ModelGhost(), "a picture's preview replaces a model's");
            Check(!controller.Looks.ShowGhost(null, default) && !ModelGhost(), "the preview hides");
            yield return null; yield return Capture(camera, "ghost_hidden.png");
            Aim(50, 22);
        }

        // ---- PL7: the map's decor, drawn into the chunk meshes; a change of the chunk's decor rebuilds it ----
        {
            var grid = controller.Data; int f = grid.GroundFactor;
            int Tick(float cell) => (int)(cell * PNGroundLimits.Lattice / f);
            int drawnBefore = controller.Looks.DecorDrawn;
            var standing = new List<PNGridDecor>();
            for (int i = 0; i < 6; i++) standing.Add(new PNGridDecor("review:look_decor", Tick(24.5f + i * .9f), Tick(26.3f + (i % 2) * .7f), i % 2, 0, i == 5 ? 40 : 0));
            var flat = new PNGridDecor("review:look_decor_flat", Tick(26f), Tick(24.6f));
            foreach (var d in standing) Check(grid.AddDecor(d, out _), "decor goes into the chunk's list");
            Check(grid.AddDecor(flat, out _), "a flat decor too");
            // 10.32: decor with a 3D model, one turned, one lifted
            var solid = new List<PNGridDecor>(); for (int i = 0; i < 4; i++) solid.Add(new PNGridDecor("review:look_decor_model", Tick(24.5f + i * 1.6f), Tick(28.2f), 0, i, i == 3 ? 40 : 0));
            foreach (var d in solid) Check(grid.AddDecor(d, out var why), "a 3D decor goes into the chunk's list" + why);
            yield return null; yield return null;
            Check(controller.Looks.DecorDrawn == drawnBefore + 11 && controller.Looks.Models.DecorDrawn == 4, "the seven decor and the four 3D ones are drawn (" + controller.Looks.DecorDrawn + ")");
            var decorSpot = hostPosition + new Vector3(13.5f * grid.CellSize * 2f, 0, 13f * grid.CellSize * 2f);
            cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = decorSpot - cameraObject.transform.forward * 5f;
            yield return Capture(camera, "decor.png");
            Check(grid.RemoveDecor(standing[5]), "a decor comes out again");
            yield return null; yield return null;
            Check(controller.Looks.DecorDrawn == drawnBefore + 10, "and is no longer drawn");
            controller.Looks.Models.Reload(); yield return null;
            Check(controller.Looks.Models.DecorDrawn == 4, "the 3D decor stay when the models are loaded again");
            Check(grid.RemoveDecor(solid[3]), "a 3D decor comes out again"); yield return null; yield return null;
            Check(controller.Looks.DecorDrawn == drawnBefore + 9 && controller.Looks.Models.DecorDrawn == 3, "and is no longer drawn");
            yield return Capture(camera, "decor_removed.png");
            Aim(50, 22);
        }

        // ---- PL8: ambience, a map zone of falling petals and a lantern with motes around it ----
        {
            var amb = controller.Ambience;
            Check(amb != null, "the world has an ambience view");
            Texture2D Soft(bool petal)
            {
                var t = new Texture2D(64, 64, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp }; made.Add(t);
                for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
                {
                    float u = (x + .5f) / 32 - 1, v = (y + .5f) / 32 - 1;
                    float d = petal ? Mathf.Sqrt(u * u / .36f + v * v) : Mathf.Sqrt(u * u + v * v);
                    float a = petal ? Mathf.Clamp01((1 - d) * 6) : Mathf.Pow(Mathf.Clamp01(1 - d), 2.2f);
                    float shade = petal ? Mathf.Lerp(1, .82f, Mathf.Clamp01(v * .5f + .5f)) : 1;
                    t.SetPixel(x, y, new Color(shade, shade, shade, a));
                }
                t.Apply(); return t;
            }
            var petals = session.Registry.Ambience().Get(EveId.Parse("review:amb_petals")); var motes = session.Registry.Ambience().Get(EveId.Parse("review:amb_motes"));
            PNAmbienceLooks.Provide(petals.Pictures.First(), Soft(true)); PNAmbienceLooks.Provide(motes.Pictures.First(), Soft(false));
            var meta = controller.Meta ?? new PNGridMapMeta(); controller.Meta = meta;
            int metaBefore = meta.Ambience.Count;
            meta.Ambience.Add(new PNAmbienceZone(JObject.Parse("{\"kind\":\"review:amb_petals\",\"shape\":\"rect\",\"rect\":[8,6,24,22],\"density\":30,\"wind\":[0.3,0.1]}"), false));
            var lantern = Put("lantern", 33, 29);
            amb.Refresh();
            for (int i = 0; i < 4; i++) yield return null;
            Check(amb.ZonesKnown == metaBefore + 2, "the map zone and the lantern's zone are known (" + amb.ZonesKnown + ")");
            Check(amb.ZonesShown == 2 && amb.PiecesDrawn > 60, "both are in view and drawn (" + amb.PiecesDrawn + " pieces)");
            yield return Capture(camera, "ambience.png");
            var lanternSpot = hostPosition + new Vector3(33.5f * data.CellSize, 0, 29.5f * data.CellSize);
            cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = lanternSpot - cameraObject.transform.forward * 7f;
            yield return null; yield return Capture(camera, "ambience_lantern.png");
            yield return new WaitForSeconds(1f); yield return Capture(camera, "ambience_lantern_later.png");
            // pieces passing in front of pictures: the pictures' smoothed edges (no depth) must not lay over them
            var chairSpot = hostPosition + new Vector3(33f * data.CellSize, .4f, 22.5f * data.CellSize);
            cameraObject.transform.rotation = Quaternion.Euler(50, 0, 0); cameraObject.transform.position = chairSpot - cameraObject.transform.forward * 3.2f;
            for (int i = 0; i < 4; i++) { yield return new WaitForSeconds(.35f); yield return Capture(camera, "ambience_chairs_" + i + ".png"); }
            Aim(50, 22);
            amb.TimeShift = 0; yield return null; int first = amb.PiecesDrawn;
            Check(p.Break(lantern.Id), "the lantern is broken");
            amb.Refresh(); yield return null; yield return null;
            Check(amb.ZonesKnown == metaBefore + 1 && amb.PiecesDrawn < first, "its zone goes with it (" + amb.PiecesDrawn + " pieces left)");
            Aim(50, 70); yield return null; yield return null;
            Note("ambience far out: " + amb.ZonesShown + " zones, " + amb.PiecesDrawn + " pieces");
            meta.Ambience.RemoveRange(metaBefore, meta.Ambience.Count - metaBefore); amb.Refresh(); yield return null; yield return null;
            Check(amb.ZonesKnown == metaBefore && amb.PiecesDrawn == 0, "without zones nothing is drawn");
            Aim(50, 22);
        }

        // ---- the table is broken: the cup falls (PL3) and leaves the picture list ----
        p.Break(table.Id);
        yield return null; yield return null;
        Check(!controller.Looks.Shows(table.Id) && !controller.Looks.Shows(cup.Id) && !controller.Looks.Shows(candle.Id), "breaking the table takes its picture and the cup's and candle's");
        yield return Capture(camera, "after_break.png");
        Check(throughLines.Count == 0, "no line of a placed thing is drawn over what stands in front of it (" + string.Join(", ", throughLines) + ")");
        Destroy(body); Destroy(foot);

        // ---- measurement: chunk meshes against GPU instancing ----
        if (Application.isEditor) yield return Measure(camera); else Note("the draw measurements need the Editor's probe shader; not run in a Player");
    }

    // Something stands in front of `thing` (a block of its size, moved towards the camera): no line of the thing may be drawn over it. Every pixel well inside the
    // cover must have the cover's plain colour.
    private readonly List<string> throughLines = new List<string>();
    private IEnumerator Through(Camera camera, string name, Vector3 origin, PNPlacedObject thing, float ahead, bool character)
    {
        var cover = GameObject.CreatePrimitive(PrimitiveType.Cube); Destroy(cover.GetComponent<Collider>()); made.Add(cover);
        var material = new Material(character ? Shader.Find("Sprites/Default") : Plain); made.Add(material);
        if (character) material.color = new Color(1, 0, 1); else material.SetColor("_BaseColor", new Color(1, 0, 1));
        cover.GetComponent<Renderer>().sharedMaterial = material;
        float cell = controller.Data.CellSize, side = thing.CellsX * cell, size = side * 1.6f; cover.transform.localScale = Vector3.one * size;
        cover.transform.position = origin + new Vector3((thing.X + thing.CellsX * .5f) * cell, size * .5f, (thing.Z + thing.CellsZ * .5f) * cell) - camera.transform.forward * (ahead + size * .5f);
        yield return Capture(camera, "shade_o_" + name + ".png"); var image = lastImage;
        var pixels = image.GetPixels32(); int wide = shotWidth, high = shotHeight, inside = 0, through = 0;
        bool Cover(int x, int y) { var c = pixels[y * wide + x]; return c.r > 200 && c.b > 200 && c.g < 60; }
        // well inside: covered pixels far on all four sides
        const int Far = 24;
        for (int y = Far; y < high - Far; y++) for (int x = Far; x < wide - Far; x++)
        {
            int near = 0; for (int d = Far - 4; d <= Far; d += 2) near += (Cover(x - d, y) ? 1 : 0) + (Cover(x + d, y) ? 1 : 0) + (Cover(x, y - d) ? 1 : 0) + (Cover(x, y + d) ? 1 : 0);
            if (near < 10) continue;
            inside++; if (!Cover(x, y)) through++;
        }
        Destroy(image); cover.SetActive(false);
        Note("lines through a cover, " + name + ": " + through + " of " + inside + " pixels");
        if (through > 0 || inside < 5000) throughLines.Add(name + " " + through + "/" + inside);
    }
    private Texture2D lastImage; private bool keepImage; private int shotWidth = 1280, shotHeight = 720;
    // The steps of plan 10.31, a run of its own (an output folder whose name starts with "Solid"): the same views with each step added, the crates seen from all round, belts joined end to end
    // away from the middle of the screen (their look keeps its perspective, or the joints would open), and the GPU time.
    private IEnumerator Solid(Camera camera, Vector3 origin, Func<string, int, int, int, int, PNPlacedObject> put)
    {
        foreach (var t in new[] { ("crate3d", 41, 28, 0), ("crate3d_hand", 44, 28, 0), ("crate", 47, 28, 0), ("chair", 50, 28, 0), ("conveyor3d", 41, 24, 0), ("conveyor3d", 44, 24, 1), ("rock", 50, 24, 0) }) put(t.Item1, t.Item2, t.Item3, t.Item4, 0);
        for (int i = 0; i < 5; i++) { put("conveyor3d", 52 + i * 2, 33, 0, 0); put("conveyor3d", 56, 20 + i * 2, 1, 0); }
        var puppet = new GameObject("Solid Puppet"); made.Add(puppet); puppet.transform.position = origin + new Vector3(24.1f, 0, 12.9f);
        try { puppet.AddComponent<PNVisualProp>().Build(session.Registry); } catch (Exception e) { Note("puppet could not be built: " + e.Message); }
        for (int i = 0; i < 20; i++) { controller.Pump(); yield return null; }
        void View(Vector3 spot, float yaw, float distance) { camera.transform.rotation = Quaternion.Euler(50, yaw, 0); camera.transform.position = origin + spot - camera.transform.forward * distance; }
        void Set(float flat, float tones, float crease) { PNPlaceableModelInk.Flatness = flat; PNPlaceableModelInk.Tones = tones; PNPlaceableModelInk.CreaseWidth = crease; }
        yield return Drawn(camera, origin + new Vector3(21f, .45f, 14.5f), "the crate");
        shotWidth = 1920; shotHeight = 1080;
        var steps = new[] { ("0_now", 0f, 0f, 0f), ("1_flat", 1f, 0f, 0f), ("2_tones", 1f, 1f, 0f), ("3_creases", 1f, 1f, 2f), ("only_tones", 0f, 1f, 0f), ("only_creases", 0f, 0f, 2f), ("half_flat", .5f, 1f, 2f) };
        foreach (var s in steps)
        {
            Set(s.Item2, s.Item3, s.Item4);
            View(new Vector3(22.9f, 0, 13.6f), 0, 6.5f); yield return Capture(camera, "solid_" + s.Item1 + ".png");
            View(new Vector3(22f, 0, 13.5f), 0, 14f); yield return Capture(camera, "far_" + s.Item1 + ".png");
        }
        Set(1, 1, 2);
        View(new Vector3(22.9f, 0, 13.6f), 0, 6.5f); yield return Capture(camera, "solid_4_default.png");
        View(new Vector3(22f, 0, 13.5f), 0, 14f); yield return Capture(camera, "far_4_default.png");
        View(new Vector3(26f, 0, 13.5f), 0, 14f); yield return Capture(camera, "far_belts_mid.png");
        foreach (bool on in new[] { false, true })
        {
            Set(on ? 1 : 0, on ? 1 : 0, on ? 2 : 0);
            for (int yaw = 0; yaw < 360; yaw += 45) { View(new Vector3(21.6f, 0, 14.4f), yaw, 4.5f); yield return Capture(camera, "turn_" + (on ? "new_" : "now_") + yaw + ".png"); }
        }
        shotWidth = 1280; shotHeight = 720;
        foreach (int count in new[] { 50, 2500 })
        {
            var data = new PNGridWorldData(new PNGridWorldDescriptor(512, 512, .5f, "project_n:flat", 1), new[] { "project_n:grass" });
            var editor = new PNGridEditor(data); var list = new PNGridPlacements(data, editor, i => true); int side = (int)Math.Ceiling(Math.Sqrt(count));
            for (int i = 0; i < count; i++) if (!list.TryPlace(Def("crate3d"), 4 + (i % side) * 3, 4 + (i / side) * 3, i & 3, null, 0, out _, out var why)) throw new Exception("crate " + i + ": " + why);
            var root = new GameObject("Solid Measure " + count); made.Add(root); root.transform.position = new Vector3(0, 0, 400);
            camera.transform.rotation = Quaternion.Euler(50, 0, 0); camera.transform.position = new Vector3(8, 0, 408) - camera.transform.forward * 14;
            var view = PNPlaceableLookView.Create(root.transform, data, list); yield return null; yield return null;
            sampleWidth = 1920; sampleHeight = 1080;
            foreach (var s in new[] { ("now", 0f, 0f, 0f), ("flat + tones", 1f, 1f, 0f), ("flat + tones + creases", 1f, 1f, 2f), ("now again", 0f, 0f, 0f) })
            {
                Set(s.Item2, s.Item3, s.Item4); yield return Sample(camera, 120, () => view.Models.Draw(camera));
                Note($"SOLID {count} crates, 14 m, 1920 x 1080, {s.Item1}: {lastPasses}, CPU render {lastSample.ms:F2} ms");
            }
            sampleWidth = 1280; sampleHeight = 720; view.Dispose(); Destroy(view.gameObject); Destroy(root);
        }
        Set(PNPlaceableModelInk.DefaultFlatness, PNPlaceableModelInk.DefaultTones, PNPlaceableModelInk.DefaultCreaseWidth);
    }

    // A model really is on the screen: the middle of the picture, aimed at a wooden crate, is brown (the ground is green or purple). In a Player a model whose shader lost its instancing variants
    // draws nothing, with no error (PNPlaceableModelKeep.mat).
    private IEnumerator Drawn(Camera camera, Vector3 at, string what)
    {
        camera.transform.rotation = Quaternion.Euler(50, 0, 0); camera.transform.position = at - camera.transform.forward * 5;
        yield return Capture(camera, "shade_o_drawn.png"); var image = lastImage; int brown = 0;
        for (int y = -20; y <= 20; y += 4) for (int x = -20; x <= 20; x += 4) { Color32 c = image.GetPixel(image.width / 2 + x, image.height / 2 + y); if (c.r > c.g + 15 && c.g > c.b + 10) brown++; }
        Destroy(image); lastImage = null;
        Check(brown > 100, what + " is drawn on the screen (" + brown + " of 121 samples are wood)");
    }

    // a plain solid colour that writes depth; a Player does not contain the pipeline's Unlit, the models' own shader does the same there
    private static Shader Plain => Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("PN/PlaceableModel") ?? Resources.Load<Shader>("PNPlaceableModel");
    private IEnumerator Capture(Camera camera, string name)
    {
        keepImage = name.StartsWith("shade_o");
        yield return new WaitForEndOfFrame();
        var target = RenderTexture.GetTemporary(shotWidth, shotHeight, 24, RenderTextureFormat.ARGB32);
        // the temporary may be the one of the last frame, and URP does not clear its stencil: where that frame had a drawn shadow this one would have none
        var active = RenderTexture.active; RenderTexture.active = target; GL.Clear(true, true, Color.clear); RenderTexture.active = active;
        var before = camera.targetTexture; camera.targetTexture = target; controller?.Looks?.Models?.Draw(camera); PNGroundShadow.DrawSlantedAll(camera); camera.Render(); camera.targetTexture = before;
        var previous = RenderTexture.active; RenderTexture.active = target;
        var image = new Texture2D(shotWidth, shotHeight, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, shotWidth, shotHeight), 0, 0); image.Apply();
        RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target);
        File.WriteAllBytes(Path.Combine(output, name), image.EncodeToPNG());
        if (keepImage) { lastImage = image; keepImage = false; } else Destroy(image);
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

            if (count == 10000) { yield return Sample(camera, 120); Note("GPU baseline (nothing of ours drawn): frame GPU time " + (lastGpu < 0 ? "not reported by FrameTimingManager" : lastGpu.ToString("F2") + " ms")); }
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
            var chunkResult = lastSample; double chunkGpu = lastGpu;
            view.Dispose(); Destroy(view.gameObject);
            yield return null;

            // B: GPU instancing (the probe shader), the same things, arrays built once
#if UNITY_EDITOR
            var probeShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Tests/Core/LookProbe/PNPlaceableLookInstancedProbe.shader");
#else
            Shader probeShader = null;
#endif
            Check(probeShader != null && probeShader.isSupported, "the instancing probe shader loads");
            var material = new Material(probeShader) { enableInstancing = true }; made.Add(material);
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
                    var q = PNLookPlacement.Quad(things[start + k], data.CellSize, null); PNPlaceableLooks.TryGet(things[start + k].Definition.Settings.Look, q.Picture, out int shown); var part = PNPlaceableLooks.Tiles.Tiling(shown).Tile(0);
                    anchors[k] = new Vector4(q.X, q.Y, q.Z, q.Phase); rects[k] = new Vector4(PNPlaceableLooks.Tiles.SharpNumber(shown, 0), part.Width, part.Height, q.Mirror ? 1 : 0); sizes[k] = new Vector4(q.Width, q.Height, q.BobAmplitude, q.BobPeriod);
                    matrices[k] = Matrix4x4.Translate(new Vector3(q.X, q.Y, q.Z));
                }
                var block = new MaterialPropertyBlock(); block.SetVectorArray("_Anchor", anchors); block.SetVectorArray("_Rect", rects); block.SetVectorArray("_Size", sizes);
                batches.Add((matrices, block, n));
            }
            double instBuild = buildClock.Elapsed.TotalMilliseconds;
            long instBytes = (long)things.Count * (64 + 48);
            yield return Sample(camera, 120, () => { foreach (var batch in batches) Graphics.DrawMeshInstanced(quad, 0, material, batch.m, batch.n, batch.b, UnityEngine.Rendering.ShadowCastingMode.Off, false, 0, camera); });
            var instResult = lastSample; double instGpu = lastGpu;
            Note($"instancing, {count} things: arrays {instBuild:F1} ms, {batches.Count} batches of up to 1023, about {instBytes / 1024} KB (matrices + three vectors, rebuilt for any change in a batch)");
            Note($"COMPARE {count}: chunk meshes draw calls {chunkResult.draws:F0}, batches {chunkResult.batches:F0}, render {chunkResult.ms:F2} ms | instancing draw calls {instResult.draws:F0}, batches {instResult.batches:F0}, render {instResult.ms:F2} ms | GPU frame time chunk meshes {chunkGpu:F2} ms, instancing {instGpu:F2} ms (-1 = not reported)");
            yield return Capture(camera, "measure_" + count + ".png");
            Destroy(root);
        }
        // PL4c: 3D models drawn instanced (the model view), 2 500 and 10 000 crates
        foreach (int count in new[] { 50, 2500, 10000 })
        {
            var data = new PNGridWorldData(new PNGridWorldDescriptor(512, 512, .5f, "project_n:flat", 1), new[] { "project_n:grass" });
            var editor = new PNGridEditor(data); var list = new PNGridPlacements(data, editor, i => true);
            var crateDef = Def("crate3d"); int side = (int)Math.Ceiling(Math.Sqrt(count)), step = Math.Max(2, 500 / side);
            for (int i = 0; i < count; i++) if (!list.TryPlace(crateDef, 4 + (i % side) * step, 4 + (i / side) * step, i & 3, null, 0, out _, out var why)) throw new Exception("crate " + i + ": " + why);
            var root = new GameObject("Model Measure " + count); made.Add(root);
            camera.transform.rotation = Quaternion.Euler(50, 0, 0); camera.transform.position = new Vector3(128, 0, 128) - camera.transform.forward * 330; camera.farClipPlane = 800;
            var view = PNPlaceableLookView.Create(root.transform, data, list);
            yield return null; yield return null;
            PNPlaceableModelInk.Enabled = false;
            yield return Sample(camera, 120, () => view.Models.Draw(camera));
            var bare = lastSample; double bareGpu = lastGpu; PNPlaceableModelInk.Enabled = true;
            yield return Sample(camera, 120, () => view.Models.Draw(camera));
            var r = lastSample; double inkedGpu = lastGpu;
            Note($"MODELS {count} crates GPU frame time: {inkedGpu:F2} ms with the contour, {bareGpu:F2} ms without (-1 = not reported)");
            Note($"MODELS {count} crates GPU time of the contour passes, far camera: {lastPasses}");
            // the same crates at the distance the game is played at (the far camera above makes the coarse picture as large as the screen, which never happens in play), at 720p and 1080p
            var farPosition = camera.transform.position; camera.transform.position = new Vector3(10, 0, 10) - camera.transform.forward * 14;
            yield return Sample(camera, 120, () => view.Models.Draw(camera)); Note($"MODELS {count} crates GPU time of the contour passes, play distance 14 m, 1280 x 720, coverage {PNPlaceableModelInk.ReachSizeLastFrame}: {lastPasses}");
            sampleWidth = 1920; sampleHeight = 1080;
            yield return Sample(camera, 120, () => view.Models.Draw(camera)); Note($"MODELS {count} crates GPU time of the contour passes, play distance 14 m, 1920 x 1080, coverage {PNPlaceableModelInk.ReachSizeLastFrame}: {lastPasses}");
            yield return Capture(camera, "measure_models_near_" + count + ".png");
            sampleWidth = 1280; sampleHeight = 720; camera.transform.position = farPosition;
            Note($"MODELS {count} crates contour (PL4c2): render {r.ms:F2} ms with the contour, {bare.ms:F2} ms without (CPU time of the Render call), coverage {PNPlaceableModelInk.ReachSizeLastFrame}, mask draws {PNPlaceableModelInk.MaskDrawsLastFrame}");
            var crate = PNPlaceableModels.TryGet(crateDef.Settings.Look, crateDef.Settings.Look.Models[0], out var mm) ? mm : null;
            Note($"MODELS {count} crates instanced: rebuild {view.Models.RebuildMilliseconds:F1} ms, draw calls {r.draws:F0}, batches {r.batches:F0}, render {r.ms:F2} ms, model mesh {crate?.Mesh.vertexCount} vertices, per thing 64 + 32 bytes of arrays (about {count * 96 / 1024} KB)");
            yield return Capture(camera, "measure_models_" + count + ".png");
            view.Dispose(); Destroy(view.gameObject); Destroy(root);
        }
        camera.farClipPlane = 200;
    }

    private (double draws, double batches, double ms) lastSample; private double lastGpu = -1; private string lastPasses = ""; private int sampleWidth = 1280, sampleHeight = 720;
    private static readonly string[] contourPasses = { "Project_N Placeable Model Mask", "Project_N Placeable Model Reach", "Project_N Placeable Model Ink" };
    // Renders the camera `frames` times (each in its own frame), averaging the Draw Calls and Batches counters and the CPU time of the Render call.
    private IEnumerator Sample(Camera camera, int frames, Action before = null)
    {
        var target = RenderTexture.GetTemporary(sampleWidth, sampleHeight, 24, RenderTextureFormat.ARGB32);
        using var draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        using var batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
        double drawSum = 0, batchSum = 0, msSum = 0, gpuSum = 0; int n = 0, gpuN = 0; var timings = new FrameTiming[1];
        // the GPU time of each contour pass by its own marker: the whole-frame GPU time also holds the Editor's own drawing and the clock changes of the card, so it cannot be split
        var recorders = contourPasses.Select(x => UnityEngine.Profiling.Recorder.Get(x)).ToArray(); foreach (var r in recorders) r.enabled = true;
        var passSum = new double[recorders.Length]; var passN = new int[recorders.Length];
        camera.targetTexture = target;
        for (int i = 0; i < frames + 10; i++)
        {
            yield return new WaitForEndOfFrame();
            before?.Invoke();
            var clock = System.Diagnostics.Stopwatch.StartNew(); camera.Render(); double ms = clock.Elapsed.TotalMilliseconds;
            yield return null;
            if (i < 10) continue;   // warm up
            drawSum += draws.LastValue; batchSum += batches.LastValue; msSum += ms; n++;
            FrameTimingManager.CaptureFrameTimings(); if (FrameTimingManager.GetLatestTimings(1, timings) > 0 && timings[0].gpuFrameTime > 0) { gpuSum += timings[0].gpuFrameTime; gpuN++; }
            for (int k = 0; k < recorders.Length; k++) if (recorders[k].gpuSampleBlockCount > 0) { passSum[k] += recorders[k].gpuElapsedNanoseconds * 1e-6; passN[k]++; }
        }
        camera.targetTexture = null; RenderTexture.ReleaseTemporary(target);
        lastSample = (drawSum / n, batchSum / n, msSum / n); lastGpu = gpuN > 0 ? gpuSum / gpuN : -1;
        double total = 0; for (int k = 0; k < passSum.Length; k++) total += passN[k] > 0 ? passSum[k] / passN[k] : 0;
        lastPasses = "total " + total.ToString("F3") + " ms = " + string.Join(", ", contourPasses.Select((x, k) => x.Substring("Project_N Placeable Model ".Length) + " " + (passN[k] > 0 ? (passSum[k] / passN[k]).ToString("F3") : "not reported")));
        foreach (var r in recorders) r.enabled = false;
    }
}
