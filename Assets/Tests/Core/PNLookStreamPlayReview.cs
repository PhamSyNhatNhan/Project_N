#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The placeables of the stream review: 300 kinds of many sizes and densities, five different buildings of 16 m, two damaged pictures (a small one and one large enough to be cut), and a world of 256 m.
public sealed class PNLookStreamReviewContent : EveIContentModule
{
    public const int Kinds = 300, Buildings = 5, Cells = 512;
    public static readonly EveId World = EveId.Parse("review:look_stream");
    public static readonly int[] BuildingSides = { 1024, 2048, 1536, 3000, 4096 };
    // The size of a kind in metres and the pixels per metre its picture is drawn at.
    public static void SizeOf(int kind, out float width, out float height, out int density)
    {
        var random = new System.Random(900 + kind); float In(double a, double b) => (float)(a + random.NextDouble() * (b - a));
        width = kind % 10 < 3 ? In(.25, .6) : kind % 10 < 8 ? In(.6, 1.6) : In(1.6, 3.6); height = width * In(.7, 1.6); density = kind % 10 < 7 ? 64 : (int)In(50, 260);
    }
    private static void Add(EveRegistryHub hub, string name, string json) => hub.Instances().Register(new PNPlaceableDefinition(EveId.Parse("review:stream_" + name), typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(), JObject.Parse(json.Replace('\'', '"'))));
    private static string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    public void RegisterTest(EveRegistryHub hub) { }
    public void Register(EveRegistryHub hub)
    {
        for (int i = 0; i < Kinds; i++)
        {
            SizeOf(i, out float w, out float h, out _); int cells = Mathf.Clamp(Mathf.CeilToInt(w / .5f), 1, 6);
            Add(hub, "kind_" + i, "{'footprint':{'width':" + cells + ",'depth':1},'blocksPath':false,'look':{'pictures':['stream/kind_" + i + ".png'],'size':[" + N(w) + "," + N(h) + "]" + (i % 4 == 0 ? ",'hatch':true" : "") + "}}");
        }
        for (int i = 0; i < Buildings; i++) Add(hub, "building_" + i, "{'footprint':{'width':16,'depth':2},'blocksPath':false,'look':{'pictures':['stream/building_" + i + ".png'],'size':[16,16]" + (i % 2 == 0 ? ",'hatch':true" : "") + "}}");
        Add(hub, "bad", "{'footprint':{'width':1,'depth':1},'blocksPath':false,'look':{'pictures':['stream/bad.png'],'size':[0.9,0.9]}}");
        Add(hub, "bad_large", "{'footprint':{'width':6,'depth':1},'blocksPath':false,'look':{'pictures':['stream/bad_large.png'],'size':[3,3]}}");
        var descriptor = new PNGridWorldDescriptor(Cells, Cells, .5f, PNGridIds.FlatMap.ToString(), 1);
        hub.GetOrCreate<PNWorldDefinition>().Register(new PNWorldDefinition(World, PNWorldDefinition.HashContent("review/look_stream"), typeof(PNGridWorldProvider), () => new PNGridWorldProvider(descriptor),
            new PNWorldPolicy(PNEmptyWorldPolicy.Continue, null, null, null, default(EveId), new[] { PNGridIds.GridWorldFeature })));
    }

    // Writes the pictures into a pack, one per step.
    public static IEnumerable<string> Write(string pack)
    {
        Directory.CreateDirectory(Path.Combine(pack, "stream"));
        void Save(string name, int w, int h, Func<float, float, Color32> draw)
        {
            var pixels = new Color32[w * h]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) pixels[y * w + x] = draw((x + .5f) / w, (y + .5f) / h);
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false); t.SetPixels32(pixels); File.WriteAllBytes(Path.Combine(pack, "stream", name), t.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(t);
        }
        void Damage(string name) { var path = Path.Combine(pack, "stream", name); var bytes = File.ReadAllBytes(path); for (int i = bytes.Length / 2; i < bytes.Length - 20; i++) bytes[i] = (byte)(i * 37); File.WriteAllBytes(path, bytes); }
        var none = new Color32(0, 0, 0, 0);
        for (int i = 0; i < Kinds; i++)
        {
            SizeOf(i, out float w, out float h, out int density); Color body = Color.HSVToRGB(i * .381966f % 1, .35f + .3f * (i % 3) / 2f, .85f), line = Color.HSVToRGB(i * .381966f % 1, .5f, .4f); int form = i % 5, stripes = 2 + i % 6;
            Save("kind_" + i + ".png", Mathf.Max(4, Mathf.RoundToInt(w * density)), Mathf.Max(4, Mathf.RoundToInt(h * density)), (u, v) =>
            {
                float dx = Mathf.Abs(u - .5f) * 2, dy = Mathf.Abs(v - .5f) * 2, edge = form == 0 ? dx * dx + dy * dy : form == 1 ? Mathf.Max(dx, dy) * 1.05f : form == 2 ? dx + v : form == 3 ? (v < .35f ? dx * 4 : dx * dx + (v - .67f) * (v - .67f) * 9.5f) : Mathf.Max(dx * (1.4f - v * .4f), dy);
                return edge > 1 ? none : edge > .88f || Mathf.Repeat(v * stripes, 1) < .06f ? (Color32)line : (Color32)body;
            });
            if (i % 20 == 19) yield return "kind " + i;
        }
        for (int i = 0; i < Buildings; i++)
        {
            Color wall = Color.HSVToRGB(.08f + i * .17f, .2f, .88f), roof = Color.HSVToRGB((.02f + i * .21f) % 1, .55f, .7f), line = new Color(.36f, .24f, .18f); int floors = 2 + i % 3, side = BuildingSides[i]; float eaves = .5f + .05f * i;
            Save("building_" + i + ".png", side, side, (u, v) =>
            {
                float x = u * 16, y = v * 16, cx = Mathf.Abs(x - 8); if (y > eaves * 16) { float edge = (16 - y) / (1 - eaves) * .5f; return cx > edge ? none : cx > edge - .15f || Mathf.Repeat(y, .4f) < .04f || Mathf.Repeat(x + Mathf.Floor(y / .4f) % 2 * .3f, .6f) < .03f ? (Color32)(roof * .7f + Color.black * .3f) : (Color32)roof; }
                if (cx > 7.6f) return none; float floor = eaves * 16 / floors, wx = Mathf.Repeat(x, 2), wy = Mathf.Repeat(y, floor); if (cx > 7.4f || wy < .1f) return line; if (cx < .8f && y < 2.4f) return cx > .7f || y > 2.3f ? (Color32)line : new Color32(124, 84, 52, 255);
                return wx > .5f && wx < 1.5f && wy > floor * .35f && wy < floor * .75f ? (wx < .58f || wx > 1.42f || Mathf.Abs(wx - 1) < .03f ? (Color32)line : new Color32(120, 164, 184, 255)) : (Color32)wall;
            });
            yield return "building " + i;
        }
        Save("bad.png", 60, 60, (u, v) => new Color32((byte)(u * 255), (byte)(v * 255), 90, 255)); Damage("bad.png"); Save("bad_large.png", 700, 700, (u, v) => new Color32((byte)(u * 255), (byte)(Mathf.PerlinNoise(u * 90, v * 90) * 255), 90, 255)); Damage("bad_large.png");
    }
}

// EN: PP3 review (Docs/PlaceablePagesPlan.md): Play Mode from an empty scene or a Player started with `--pn-look-stream=<folder>`; nothing of the user's is touched. A world of 256 m with about 6000 things of 300 kinds
//     and 5 buildings of 16 m is walked, dashed and jumped through with the game's camera, once with a PC's pages and once with a phone's: the pages never grow past their limit, nothing on the screen is ever blank,
//     how often something is drawn from the blurry copy, how long the loading takes per frame. Then: one building near and whole with a phone's pages, pages the card dropped, two worlds, a cut file that is damaged,
//     damaged pictures met late, and the time of uncapped frames with and without loading. Trigger file `.utmp/LookStreamTrigger.txt` (output directory). Read `results.txt` and the PNGs.
// VI: Kiểm PP3: đi, lướt, nhảy xa trong thế giới 256 m có 300 loại đồ và 5 công trình 16 m; mức bộ nhớ của PC và của điện thoại.
public sealed class PNLookStreamPlayReview : MonoBehaviour
{
    private readonly List<string> evidence = new List<string>();
    private EveEntityPreparationScheduler scheduler; private PNWorldRuntime worlds; private EveSessionContext session; private PNGridEditReviewRuntime runtime; private PNSyncService sync; private PNSyncWorldBinder binder; private PNLocalWorldContext local;
    private string output; private int errors, checks, failed; private readonly List<UnityEngine.Object> made = new List<UnityEngine.Object>(); private Camera eye; private Vector3 origin;
    private int previousFrameRate, previousVSync; private bool previousBackground;

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod] private static void Watch() { UnityEditor.EditorApplication.update += Poll; }
    private static string TriggerPath => Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "LookStreamTrigger.txt");
    private static void Poll()
    {
        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating || !File.Exists(TriggerPath)) return;
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.EditorApplication.isPlaying = true;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBegin()
    {
        if (!File.Exists(TriggerPath)) return; var directory = File.ReadAllText(TriggerPath).Trim(); File.Delete(TriggerPath); Begin(directory);
    }
#else
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void PlayerBegin()
    {
        var folder = Environment.GetCommandLineArgs().Where(x => x.StartsWith("--pn-look-stream=")).Select(x => x.Substring("--pn-look-stream=".Length)).FirstOrDefault(); if (folder == null) return;
        Directory.CreateDirectory(folder); PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));   // the real profile is not touched
        var old = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        UnityEngine.SceneManagement.SceneManager.SetActiveScene(UnityEngine.SceneManagement.SceneManager.CreateScene("Look Stream")); UnityEngine.SceneManagement.SceneManager.UnloadSceneAsync(old); Begin(folder);
    }
#endif
    private static void Begin(string folder) { var root = new GameObject("Look Stream Review"); DontDestroyOnLoad(root); root.AddComponent<PNLookStreamPlayReview>().Go(folder); }
    private void Go(string directory)
    {
        output = directory; Directory.CreateDirectory(output); previousFrameRate = Application.targetFrameRate; previousVSync = QualitySettings.vSyncCount; previousBackground = Application.runInBackground;
        Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0; Application.runInBackground = true; Application.logMessageReceived += Logged; StartCoroutine(Drive(Run()));
    }
    private void Check(bool ok, string name) { checks += ok ? 1 : 0; failed += ok ? 0 : 1; evidence.Add((ok ? "PASS " : "FAIL ") + name); File.WriteAllLines(Path.Combine(output, "progress.txt"), evidence); }
    private void Must(bool ok, string name) { Check(ok, name); if (!ok) throw new Exception(name); }
    private void Note(string text) => evidence.Add("NOTE " + text);
    private void Logged(string message, string stack, LogType type) { if (type != LogType.Error && type != LogType.Exception) return; errors++; File.AppendAllText(Path.Combine(output, "errors.txt"), message + "\n" + stack + "\n"); }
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
        foreach (var o in made) if (o != null) Destroy(o);
        try { local?.Clear(); binder?.Dispose(); } catch (Exception e) { failure = failure ?? e; evidence.Add("BINDER " + e); }
        try { runtime?.EndSession(); } catch (Exception e) { failure = failure ?? e; evidence.Add("STOP " + e); }
        float deadline = Time.realtimeSinceStartup + 20; while (EveRegistrySession.State != EveSessionState.Stopped && Time.realtimeSinceStartup < deadline) { EveRegistrySession.PumpCleanup(); yield return null; }
        try { if (EveRegistrySession.State == EveSessionState.Stopped) runtime?.UnloadContent(); } catch (Exception e) { failure = failure ?? e; evidence.Add("CONTENT CLEANUP " + e); }
        PNPlaceableLooks.PageSizeOverride = PNPlaceableLooks.MaxPagesOverride = 0; PNPlaceableLooks.PhoneOverride = false; PNPlaceableLooks.Invalidate(); PNPlaceableLookReader.FolderOverride = null; PNVisualPacks.Clear();
        Application.logMessageReceived -= Logged; Application.targetFrameRate = previousFrameRate; QualitySettings.vSyncCount = previousVSync; Application.runInBackground = previousBackground;
        bool pass = failure == null && failed == 0 && errors == 0 && EveRegistrySession.State == EveSessionState.Stopped; evidence.Add("RESULT " + (pass ? "PASS" : "FAIL") + " checks=" + checks + " failed=" + failed + " errors=" + errors + " session=" + EveRegistrySession.State);
        File.WriteAllLines(Path.Combine(output, "results.txt"), evidence); Destroy(gameObject);
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;   // the caller reopens the authored scene
#else
        Application.Quit(pass ? 0 : 1);
#endif
    }

    private PNPlaceableDefinition Def(string name) => session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse("review:stream_" + name));
    private static readonly Vector3 Middle = new Vector3(0, .9f, 0);
    // The game's camera: 38 degrees down, 6.5 m away (PP0 measured it), looking a little above the feet.
    private void Aim(Vector3 at, float distance = 6.5f, float pitch = 38) { eye.transform.rotation = Quaternion.Euler(pitch, 0, 0); eye.transform.position = origin + at + Middle - eye.transform.forward * distance; }

    // What one way through the world showed, counted at the end of every frame.
    private sealed class Seen
    {
        public int Frames, BlurryFrames, BlankFrames, MostBlurry, MostBlank, Loading, Rebuilds, Long, LongLoading, LongGround, LongChunks, LongGarbage; public string Hole; public long Moved, MovedBefore, Asked, Looked; public long Bytes; public double Keep, Look, LookSum, PlanSum; public int Looks; public readonly List<float> Times = new List<float>(); public readonly List<double> Keeps = new List<double>();
        public override string ToString()
        {
            var keeps = Keeps.OrderBy(x => x).ToList(); var times = Times.OrderBy(x => x).ToList();
            return Frames + " frames, " + BlurryFrames + " with something blurry on the screen (at most " + MostBlurry + " tiles), " + BlankFrames + " with something blank (at most " + MostBlank + "), " + (Bytes >> 20) + " MB of pages; " + Looks + " looks (" + (Looks > 0 ? Asked / Looks : 0) + " things asked, " + (Looks > 0 ? Looked / Looks : 0) + " near) of " + (LookSum / Math.Max(1, Looks)).ToString("F2") + " ms (" + (PlanSum / Math.Max(1, Looks)).ToString("F2") + " of it deciding), at most " + Look.ToString("F2")
                + "; loading in " + Loading + " frames, " + (keeps.Count == 0 ? "-" : keeps[keeps.Count / 2].ToString("F2") + " ms, 99 of 100 within " + keeps[(int)(keeps.Count * .99)].ToString("F2")) + ", at most " + Keep.ToString("F2") + " ms; frames " + (times[times.Count / 2] * 1000).ToString("F1") + " ms, 99 of 100 within " + (times[(int)(times.Count * .99)] * 1000).ToString("F1") + ", longest " + (times[times.Count - 1] * 1000).ToString("F1")
                + "; " + Long + " frames over 25 ms, " + LongLoading + " of them after loading a picture, " + LongGround + " after baking ground, " + LongChunks + " after building a chunk of the world, " + LongGarbage + " with garbage collected; " + (Moved - MovedBefore) + " tiles moved" + (Hole != null ? "; first hole: " + Hole : "");
        }
    }
    private int looksBefore, bakedBefore, chunksBefore, garbageBefore; private double groundBefore; private bool loadedBefore, groundDid, chunksDid; private PNGridWorldHost host; private PNGroundView ground;
    private void Count(Seen seen)
    {
        PNPlaceableLooks.CountView(out _, out int blurry, out int blank); seen.Frames++; if (blurry > 0) seen.BlurryFrames++; if (blank > 0) { seen.BlankFrames++; seen.Hole = seen.Hole ?? "frame " + seen.Frames + ", " + PNPlaceableLooks.DescribeHole(); } seen.MostBlurry = Math.Max(seen.MostBlurry, blurry); seen.MostBlank = Math.Max(seen.MostBlank, blank);
        seen.Bytes = Math.Max(seen.Bytes, PNPlaceableLooks.PageBytes); seen.Moved = PNPlaceableLooks.Tiles.Repacked; seen.Times.Add(Time.unscaledDeltaTime);
        // the time of a frame is known in the next one
        int garbage = GC.CollectionCount(0); if (Time.unscaledDeltaTime > .025f) { seen.Long++; if (loadedBefore) seen.LongLoading++; if (groundDid) seen.LongGround++; if (chunksDid) seen.LongChunks++; if (garbage != garbageBefore) seen.LongGarbage++; }
        garbageBefore = garbage; loadedBefore = PNPlaceableLooks.BakedTiles != bakedBefore; double baking = ground != null ? ground.TotalBakeMs : 0; groundDid = baking != groundBefore; groundBefore = baking; chunksDid = host.ChunksBuilt != chunksBefore; chunksBefore = host.ChunksBuilt;
        if (PNPlaceableLooks.Looks != looksBefore) { looksBefore = PNPlaceableLooks.Looks; seen.Looks++; seen.LookSum += PNPlaceableLooks.LookMilliseconds; seen.PlanSum += PNPlaceableLooks.PlanMilliseconds; seen.Asked += PNPlaceableLooks.Asked; seen.Looked += PNPlaceableLooks.Looked; seen.Look = Math.Max(seen.Look, PNPlaceableLooks.LookMilliseconds); }
        if (PNPlaceableLooks.BakedTiles != bakedBefore) { bakedBefore = PNPlaceableLooks.BakedTiles; seen.Loading++; seen.Keeps.Add(PNPlaceableLooks.KeepMilliseconds); seen.Keep = Math.Max(seen.Keep, PNPlaceableLooks.KeepMilliseconds); }
    }
    private IEnumerator Settle(string what, int most = 1200) { int frames = 0; float began = Time.realtimeSinceStartup; do { yield return new WaitForEndOfFrame(); frames++; } while (frames < most && !PNPlaceableLooks.Settled(local.World)); settledFrames = frames; settledSeconds = Time.realtimeSinceStartup - began; if (what != null) Must(frames < most, what + " (" + frames + " frames, " + settledSeconds.ToString("F2") + " s)"); }
    private int settledFrames; private float settledSeconds;
    // Along a line of points, at `speed` metres per second; with `dash` every second a dash of 5 m at 20 m/s.
    private IEnumerator Walk(Seen seen, Vector3[] way, float speed, float distance, bool dash)
    {
        var at = way[0]; float dashed = 0, since = 0; Aim(at, distance); yield return Settle(null); seen.MovedBefore = PNPlaceableLooks.Tiles.Repacked; looksBefore = PNPlaceableLooks.Looks; bakedBefore = PNPlaceableLooks.BakedTiles;
        for (int i = 1; i < way.Length; i++)
            while (at != way[i])
            {
                float step = Mathf.Min(.05f, Time.unscaledDeltaTime); since += step; if (dash && since > 1) { since = 0; dashed = .25f; }
                at = Vector3.MoveTowards(at, way[i], (dashed > 0 ? 20 : speed) * step); dashed -= step; Aim(at, distance); yield return new WaitForEndOfFrame(); Count(seen);
            }
    }

    private IEnumerator Run()
    {
        Must(Application.isPlaying && EveRegistrySession.State == EveSessionState.Stopped, "starts with no running session");
        var pack = Path.Combine(output, "pack"); foreach (var _ in PNLookStreamReviewContent.Write(pack)) yield return null;
        PNPlaceableLookReader.FolderOverride = Path.Combine(output, "cuts"); if (Directory.Exists(PNPlaceableLookReader.FolderOverride)) Directory.Delete(PNPlaceableLookReader.FolderOverride, true);
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        runtime = gameObject.AddComponent<PNGridEditReviewRuntime>(); runtime.Documents = documents; runtime.More = new EveIContentModule[] { new PNLookStreamReviewContent() };
        runtime.BeginSession(EveSessionRole.Offline); session = EveRegistrySession.Context; local = new PNLocalWorldContext(session);
        scheduler = new EveEntityPreparationScheduler(session, PNGameBootstrap.Config.Preparation); worlds = new PNWorldRuntime(session, scheduler); gameObject.AddComponent<PNWorldPhysicsLoop>().Bind(session);
        sync = new PNSyncService(session.Registry, true, 0, session); binder = new PNSyncWorldBinder(worlds, sync); PNVisualPacks.Set("review", pack); PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));
        var world = worlds.Create(PNLookStreamReviewContent.World); float deadline = Time.realtimeSinceStartup + 120; while (!world.CanExecute && world.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null;
        Must(world.CanExecute && PNPlaceableLooks.Ready, "the large world is ready; the headers of " + PNPlaceableLooks.Total + " pictures took " + PNPlaceableLooks.LoadMilliseconds.ToString("F0") + " ms and no picture was baked (" + PNPlaceableLooks.BakedTiles + ")");
        Check(PNPlaceableLooks.BakedTiles == 0 && PNPlaceableLooks.BrokenCount == 0, "nothing is read before something is looked at, so the damaged pictures are not known yet");
        var controller = PNGridWorldController.Find(world); var things = controller.Placements; origin = controller.Host.transform.position; host = controller.Host; ground = host.GetComponentInChildren<PNGroundView>(); var random = new System.Random(77); int cells = PNLookStreamReviewContent.Cells;
        // the buildings: five in a row where the way leads past them, three more elsewhere
        var homes = new List<Vector3>(); foreach (var (x, z, k) in new[] { (60, 120, 0), (110, 124, 1), (160, 118, 2), (210, 126, 3), (260, 120, 4), (120, 300, 2), (300, 260, 4), (400, 420, 1) })
            if (things.TryPlace(Def("building_" + k), x, z, 0, null, 0, out var home, out var why)) homes.Add(new Vector3((x + 8) * .5f, 0, z * .5f)); else throw new Exception("building at " + x + "," + z + ": " + why);
        things.TryPlace(Def("bad"), 470, 60, 0, null, 0, out var bad, out _); things.TryPlace(Def("bad_large"), 474, 64, 0, null, 0, out var badLarge, out _);
        int placed = 0; for (int i = 0; i < 12000 && placed < 6000; i++) if (things.TryPlace(Def("kind_" + random.Next(PNLookStreamReviewContent.Kinds)), random.Next(4, cells - 8), random.Next(4, cells - 8), 0, null, 0, out _, out _)) placed++;
        Must(placed > 4000 && bad != null && badLarge != null, placed + " things and " + homes.Count + " buildings stand in a world of " + cells / 2 + " m");
        for (int i = 0; i < 40; i++) { controller.Pump(); yield return null; }

        var eyeObject = new GameObject("Look Stream Camera") { tag = "MainCamera" }; made.Add(eyeObject); eye = eyeObject.AddComponent<Camera>(); eye.fieldOfView = 38; eye.nearClipPlane = .3f; eye.farClipPlane = 200; eye.clearFlags = CameraClearFlags.SolidColor; eye.backgroundColor = new Color(.62f, .7f, .78f);
        eyeObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>().SetRenderer(1);
        var way = new[] { new Vector3(40, 0, 56), new Vector3(110, 0, 58), new Vector3(110, 0, 80), new Vector3(90, 0, 96) }; Aim(way[0]); yield return new WaitForSeconds(3);   // the ground near the camera is baked meanwhile
        local.Select(world); yield return Settle("the first view is as sharp as it gets"); PNPlaceableLooks.CountView(out int sharp, out int soft, out int blank); Check(sharp > 0 && soft == 0 && blank == 0, "and nothing on it is blurry or blank (" + sharp + " tiles)");
        yield return Capture("start.png"); var cold = new Seen(); yield return Walk(cold, new[] { way[0], new Vector3(75, 0, 57) }, 8, 6.5f, false); Note("the very first time, while the large pictures on the way are cut (" + PNPlaceableLookReader.Cache.Made + " so far): " + cold); Aim(way[0]);
        int large = Enumerable.Range(0, PNPlaceableLooks.PictureCount).Count(i => Math.Max(PNPlaceableLooks.Tiles.Tiling(i).SourceWidth, PNPlaceableLooks.Tiles.Tiling(i).SourceHeight) > PNPlaceableLookReader.LargeSide) - 1;   // one of them is damaged
        float cutting = Time.realtimeSinceStartup; while (PNPlaceableLookReader.Cache.Made < large && Time.realtimeSinceStartup - cutting < 60) yield return null;
        Check(PNPlaceableLookReader.Cache.Made >= large, "the " + large + " large pictures are cut (" + PNPlaceableLookReader.Cache.Made + " files, the last of them while one stands still for " + (Time.realtimeSinceStartup - cutting).ToString("F1") + " s, " + (Directory.GetFiles(PNPlaceableLookReader.FolderOverride).Sum(f => new FileInfo(f).Length) >> 10) + " kB)");

        // ---- through the world, with a PC's pages and with a phone's ----
        foreach (bool phone in new[] { false, true })
        {
            string who = phone ? "phone" : "PC"; PNPlaceableLooks.PhoneOverride = phone; if (phone) eye.aspect = 19.5f / 9; else eye.ResetAspect(); PNPlaceableLooks.Invalidate(); while (!PNPlaceableLooks.Prepare(session.Registry, 8)) yield return null; for (int i = 0; i < 6; i++) yield return null;
            long most = (long)(phone ? PNPlaceableLooks.PhonePages : PNPlaceableLooks.PcPages) * PNPlaceableLooks.Tiles.PageSize * PNPlaceableLooks.Tiles.PageSize * 16 / 3 + 1024;
            Aim(way[0]); yield return Settle(who + ": the pictures are loaded anew"); for (int i = 0; i < 600 && PNPlaceableLooks.BrokenCount == 0; i++) yield return null;   /* every large picture is opened, and the damaged one among them known */ for (int i = 0; i < 4; i++) yield return null; int rebuilds = controller.Looks.Rebuilds;
            var walk = new Seen(); yield return Walk(walk, way, 8, 6.5f, false); Note(who + " walking: " + walk);
            Check(walk.BlankFrames == 0 && walk.Bytes <= most, who + ": walking 118 m at 8 m/s nothing on the screen is ever blank and the pages stay within their limit"); if (!phone) Check(walk.BlurryFrames <= walk.Frames / 100, who + ": and hardly ever blurry (" + walk.BlurryFrames + " of " + walk.Frames + " frames)");
            var dash = new Seen(); yield return Walk(dash, way, 8, 6.5f, true); Note(who + " dashing: " + dash); Check(dash.BlankFrames == 0 && dash.Bytes <= most, who + ": with a dash every second nothing is blank (" + dash.BlurryFrames + " of " + dash.Frames + " frames show something blurry)");
            var wide = new Seen(); yield return Walk(wide, way, 8, 13, false); Note(who + " from twice as far: " + wide); Check(wide.BlankFrames <= wide.Frames / 50 && wide.MostBlank <= 10 && wide.Bytes <= most, who + ": with the camera twice as far, more than the pages hold, a tile is missing in at most 2 of 100 frames (" + wide.BlankFrames + ", at most " + wide.MostBlank + "; " + wide.BlurryFrames + " of " + wide.Frames + " frames show something blurry)");
            Check(controller.Looks.Rebuilds == rebuilds, who + ": no chunk mesh was built again because pictures came and went");
            if (!phone)
            {
                PNPlaceableLooks.KeepEverything = true; for (int i = 0; i < 1200 && !(PNPlaceableLooks.Everything && PNPlaceableLooks.Tiles.Waiting == 0 && i > 3); i++) yield return null; var none = new Seen(); yield return Walk(none, way, 8, 6.5f, false); PNPlaceableLooks.KeepEverything = false;
                Note("the same way with every tile kept, so nothing to find or load: " + none); yield return Settle(null);
            }
            Check(walk.LookSum / walk.Looks < .5 && dash.LookSum / dash.Looks < .5, who + ": finding what is on the screen takes " + (walk.LookSum / walk.Looks).ToString("F2") + " ms a time, less than half a millisecond");
            // jumps nobody covers: how long until the new place shows, and until it is sharp
            var whole = new List<int>(); var sharpAt = new List<int>(); var seconds = new List<float>();
            for (int i = 0; i < 12; i++)
            {
                Aim(i % 3 == 0 ? homes[i / 3] - new Vector3(0, 0, 1.5f) : new Vector3(random.Next(10, 245), 0, random.Next(10, 245))); int frames = 0, shown = -1; float began = Time.realtimeSinceStartup;
                do { yield return new WaitForEndOfFrame(); frames++; PNPlaceableLooks.CountView(out _, out _, out int hole); if (shown < 0 && PNPlaceableLooks.Looks > 0 && hole == 0 && frames > 1) shown = frames; } while (frames < 1200 && !PNPlaceableLooks.Settled(world));
                whole.Add(shown < 0 ? 1200 : shown); sharpAt.Add(frames); seconds.Add(Time.realtimeSinceStartup - began);
            }
            Check(sharpAt.Max() < 1200, who + ": after a jump across the world everything shows within " + whole.Max() + " frames (" + string.Join(" ", whole) + ") and is sharp within " + sharpAt.Max() + " (" + string.Join(" ", sharpAt) + "), at most " + seconds.Max().ToString("F2") + " s");
        }

        // ---- one building of 16 m with a phone's pages: sharp where one stands, blurry far away, never blank ----
        {
            eye.aspect = 19.5f / 9; var door = homes[4] + new Vector3(0, 0, -1.2f); Aim(door); yield return Settle("a phone in front of the largest building"); PNPlaceableLooks.CountView(out sharp, out soft, out blank); Check(sharp > 10 && soft == 0 && blank == 0, "all of it that shows is sharp (" + sharp + " tiles)"); yield return Capture("phone_building_door.png");
            for (int side = -1; side <= 1; side++) { Aim(door + new Vector3(side * 6, 0, 0), 9); yield return Settle(null); PNPlaceableLooks.CountView(out sharp, out soft, out blank); Check(soft == 0 && blank == 0 && settledFrames < 1200, "walking along it, 9 m away: " + sharp + " tiles, " + soft + " blurry"); }
            eye.transform.rotation = Quaternion.Euler(38, 0, 0); eye.transform.position = origin + door + new Vector3(0, 6, 0) - eye.transform.forward * 26; yield return Settle("the whole building and its surroundings"); PNPlaceableLooks.CountView(out sharp, out soft, out blank);
            Check(blank == 0 && sharp > 0, "from 26 m away nothing is blank; " + sharp + " tiles are sharp, " + soft + " drawn from the blurry copy, " + (PNPlaceableLooks.PageBytes >> 20) + " MB"); yield return Capture("phone_building_whole.png");
        }

        // ---- the card drops the pages (a phone back from another app) ----
        {
            Check(Moves(out var how), "a tile moved on its page, or to another, keeps every pixel of every mip level (" + how + ")");
            Aim(homes[1] + new Vector3(3, 0, -1.2f)); yield return Settle(null); yield return Capture("loss_before.png"); int losses = PNPlaceableLooks.Losses; PNPlaceableLooks.Pages.Release(); int frames = 0; do { yield return new WaitForEndOfFrame(); frames++; } while (frames < 1200 && (PNPlaceableLooks.Losses == losses || !PNPlaceableLooks.Settled(world)));
            Check(PNPlaceableLooks.Losses == losses + 1 && frames < 1200, "pages the card dropped are loaded again within " + frames + " frames"); yield return Capture("loss_after.png"); int differ = Differ("loss_before.png", "loss_after.png"); Check(differ < 2500, "and the screen looks the same (" + differ + " of 2.5 million pixels off by more than one step: a small tile in another place of a page is halved a little differently)");
        }
        PNPlaceableLooks.PhoneOverride = false; eye.ResetAspect(); PNPlaceableLooks.Invalidate(); while (!PNPlaceableLooks.Prepare(session.Registry, 8)) yield return null; yield return Settle(null);

        // ---- two worlds on one machine: only the one that is looked at loads ----
        {
            var second = worlds.Create(PNGridIds.SandboxTestFlat); deadline = Time.realtimeSinceStartup + 60; while (!second.CanExecute && second.State != EveWorldState.Failed && Time.realtimeSinceStartup < deadline) yield return null; Must(second.CanExecute, "a second world is ready beside the first");
            var other = PNGridWorldController.Find(second); int kind = Enumerable.Range(0, 300).First(i => i % 10 == 9 && !things.All.Any(t => t.Definition == Def("kind_" + i) && (new Vector3(t.X * .5f, 0, t.Z * .5f) - homes[1]).magnitude < 40)); bool put = other.Placements.TryPlace(Def("kind_" + kind), 30, 30, 0, null, 0, out _, out var why); Must(put, "a thing stands in it" + (put ? "" : ": " + why));
            for (int i = 0; i < 10; i++) { other.Pump(); yield return null; } var look = Def("kind_" + kind).Settings.Look; PNPlaceableLooks.TryGet(look, look.AllPictures().First(), out int picture); int number = PNPlaceableLooks.Tiles.SharpNumber(picture, 0);
            Check(!PNPlaceableLooks.Tiles.IsKept(number) && PNPlaceableLooks.Settled(world), "what stands in the other world is not loaded"); var home = origin; int before = PNPlaceableLooks.Tiles.Kept;
            origin = other.Host.transform.position; Aim(new Vector3(15.5f, 0, 14.6f)); local.Select(second); yield return Settle("the other world is looked at now"); Check(PNPlaceableLooks.Tiles.IsKept(number), "its pictures are loaded"); yield return Capture("second_world.png");
            origin = home; Aim(homes[1] + new Vector3(3, 0, -1.2f)); local.Select(world); yield return Settle("and back"); PNPlaceableLooks.CountView(out sharp, out soft, out blank); Check(sharp > 0 && soft == 0 && blank == 0, "the first world shows again as before (" + sharp + " tiles)");
            local.Select(null); yield return null; yield return null; int looks = PNPlaceableLooks.Looks; eye.transform.position += Vector3.right * 30; yield return null; yield return null; Check(PNPlaceableLooks.Looks == looks && PNPlaceableLooks.Settled(null), "with no world selected nothing is looked for, and a cover does not wait"); local.Select(world);
        }

        // ---- files that turn out to be damaged ----
        {
            var cuts = Directory.GetFiles(PNPlaceableLookReader.FolderOverride, "*.cut"); PNPlaceableLooks.Invalidate(); for (int i = 0; i < 30; i++) yield return null; int hurt = 0;
            foreach (var file in cuts) { var bytes = File.ReadAllBytes(file); for (int i = bytes.Length / 2; i < bytes.Length; i++) bytes[i] = 0xFF; try { File.WriteAllBytes(file, bytes); hurt++; } catch (IOException) { } }
            int cutBefore = PNPlaceableLookReader.Cache.Made; while (!PNPlaceableLooks.Prepare(session.Registry, 8)) yield return null; Aim(homes[4] + new Vector3(0, 0, -1.2f)); yield return Settle("with every cut file damaged (" + hurt + ") the building is loaded", 3600); PNPlaceableLooks.CountView(out sharp, out soft, out blank);
            Check(PNPlaceableLookReader.Cache.Made > cutBefore && soft == 0 && blank == 0, "from the picture, cut anew (" + (PNPlaceableLookReader.Cache.Made - cutBefore) + " so far)");
            Check(controller.Looks.Shows(bad.Id), "a damaged picture nobody came near counts as good"); Aim(new Vector3(236, 0, 29)); yield return Settle(null); for (int i = 0; i < 240 && (controller.Looks.Shows(bad.Id) || controller.Looks.Shows(badLarge.Id)); i++) { controller.Pump(); yield return null; }
            Check(!controller.Looks.Shows(bad.Id) && !controller.Looks.Shows(badLarge.Id) && PNPlaceableLooks.BrokenCount == 2, "once near, both things with a damaged picture lose it (" + controller.Looks.Shows(bad.Id) + ", " + controller.Looks.Shows(badLarge.Id) + ", " + PNPlaceableLooks.BrokenCount + ")"); for (int i = 0; i < 6; i++) { controller.Pump(); yield return null; }
            Check(GameObject.Find("marker " + bad.Id) != null && GameObject.Find("marker " + badLarge.Id) != null, "and stand there as markers"); yield return Capture("damaged.png");
        }

        // ---- uncapped: the time of a frame that loads against one that does not ----
        {
            Application.targetFrameRate = -1; PNPlaceableLooks.Invalidate(); while (!PNPlaceableLooks.Prepare(session.Registry, 8)) yield return null; Aim(way[0]); yield return Settle(null, 6000); for (int i = 0; i < 120; i++) yield return null;
            var still = new List<float>(); for (int i = 0; i < 600; i++) { yield return null; still.Add(Time.unscaledDeltaTime * 1000); }
            var busy = new List<float>(); var idle = new List<float>(); var at = way[0]; int baked = PNPlaceableLooks.BakedTiles; bool did = false;
            for (int i = 1; i < 3; i++) while (at != way[i]) { at = Vector3.MoveTowards(at, way[i], 8 * Mathf.Min(.05f, Time.unscaledDeltaTime)); Aim(at); yield return new WaitForEndOfFrame(); bool now = PNPlaceableLooks.BakedTiles != baked; baked = PNPlaceableLooks.BakedTiles; (did ? busy : idle).Add(Time.unscaledDeltaTime * 1000); did = now; }   // the time of a frame is known in the next one
            string Of(List<float> list) { list.Sort(); return list.Count == 0 ? "none" : list.Count + " frames, " + list[list.Count / 2].ToString("F1") + " ms, 99 of 100 within " + list[(int)(list.Count * .99)].ToString("F1") + ", longest " + list[list.Count - 1].ToString("F1"); }
            Note("uncapped, standing: " + Of(still)); Note("uncapped, walking, frames that load nothing: " + Of(idle)); Note("uncapped, walking, frames after loading: " + Of(busy)); Application.targetFrameRate = 60;
        }
    }

    private IEnumerator Capture(string name)
    {
        yield return new WaitForEndOfFrame(); int wide = Mathf.RoundToInt(1080 * eye.aspect); var target = RenderTexture.GetTemporary(wide, 1080, 24, RenderTextureFormat.ARGB32); var active = RenderTexture.active; RenderTexture.active = target; GL.Clear(true, true, Color.clear); RenderTexture.active = active;
        var before = eye.targetTexture; eye.targetTexture = target; eye.Render(); eye.targetTexture = before; var previous = RenderTexture.active; RenderTexture.active = target; var image = new Texture2D(wide, 1080, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, wide, 1080), 0, 0); image.Apply();
        RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); File.WriteAllBytes(Path.Combine(output, name), image.EncodeToPNG()); Destroy(image);
    }
    // What PNLookTileCache.Copy relies on: a part of a page of noise, copied within its page and to the other one.
    public static bool Moves(out string how)
    {
        const int size = 256; how = "the card copies"; bool right = true;
        var pages = new RenderTexture(new RenderTextureDescriptor(size, size, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, 0, 4) { dimension = UnityEngine.Rendering.TextureDimension.Tex2DArray, volumeDepth = 2, useMipMap = true, autoGenerateMips = false, msaaSamples = 1 });
        var noise = new Texture2D(size, size, TextureFormat.RGBA32, 4, false); var random = new System.Random(5);
        try
        {
            pages.Create(); for (int level = 0; level < 4; level++) { var pixels = new Color32[(size >> level) * (size >> level)]; for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)); noise.SetPixels32(pixels, level); }
            noise.Apply(false, false); for (int level = 0; level < 4; level++) for (int page = 0; page < 2; page++) Graphics.CopyTexture(noise, 0, level, pages, page, level);
            var from = new RectInt(80, 0, 80, 80); if (!PNInkBake.MovePart(pages, from, 0, 160, 80, 0) || !PNInkBake.MovePart(pages, from, 0, 0, 160, 1)) { how = "the card cannot copy: tiles are baked again"; return true; }
            for (int level = 0; level < 4; level++) foreach (var (page, x, y) in new[] { (0, 160, 80), (1, 0, 160), (0, 80, 0) })
            {
                int side = 80 >> level, wrong = 0; var before = noise.GetPixels32(level); var asked = UnityEngine.Rendering.AsyncGPUReadback.Request(pages, level, x >> level, side, y >> level, side, page, 1, TextureFormat.RGBA32); asked.WaitForCompletion();
                if (asked.hasError) { how = "a page could not be read back"; return false; } var after = asked.GetData<Color32>();
                for (int py = 0; py < side; py++) for (int px = 0; px < side; px++) if (!before[((from.y >> level) + py) * (size >> level) + (from.x >> level) + px].Equals(after[py * side + px])) wrong++;
                if (wrong > 0) { right = false; how = wrong + " of " + side * side + " pixels wrong on level " + level + " at " + x + ", " + y + " of page " + page; }
            }
        }
        finally { pages.Release(); DestroyImmediate(pages); DestroyImmediate(noise); }
        return right;
    }
    private int Differ(string one, string two)
    {
        Texture2D Load(string n) { var t = new Texture2D(2, 2); t.LoadImage(File.ReadAllBytes(Path.Combine(output, n))); return t; }
        var a = Load(one); var b = Load(two); var x = a.GetPixels32(); var y = b.GetPixels32(); int count = 0; for (int i = 0; i < x.Length; i++) if (Math.Abs(x[i].r - y[i].r) > 1 || Math.Abs(x[i].g - y[i].g) > 1 || Math.Abs(x[i].b - y[i].b) > 1) count++; Destroy(a); Destroy(b); return count;
    }
}
#endif
