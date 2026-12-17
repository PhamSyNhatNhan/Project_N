#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

public enum PNInkTile { Puppet, Ground, Picture, Model }
public enum PNInkScreen { Pc1080, Pc4K, Phone }

// The content the ink editor shows: the base pack and, when one is chosen, a mod (with the mods the player has enabled, which it may depend on). JSON and pictures only: a mod's DLL is not loaded. Three sample things
// with hatching are added under the namespace `ink_sample`, because the base content has no 3D model and no hatched picture yet; nothing of them is written into a pack.
public sealed class PNInkEditorContent
{
    // Set by the check alone: the window then reads and saves a copy.
    public static string BaseFolderOverride, ModsFolderOverride;
    public static string BaseFolder => BaseFolderOverride ?? Path.Combine(Application.streamingAssetsPath, "BaseContent");
    public static string ModsFolder => ModsFolderOverride ?? Path.Combine(Application.persistentDataPath, "Mods");
    public const string SamplePack = "ink_sample";
    private static string SampleFolder => Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "PNInkEditor", "samples");

    public EveRegistryHub Hub { get; private set; }
    public string PackFolder { get; private set; }          // the pack whose files are edited
    public List<PNInkFile.Entry> Inks { get; private set; }  // of that pack
    public List<PNInkFile.Entry> Patterns { get; private set; }
    private IReadOnlyList<EveContentPack> packs;

    private sealed class Samples : EveIContentModule
    {
        private static void Add(EveRegistryHub hub, string name, string json)
            => hub.Instances().Register(new PNPlaceableDefinition(EveId.Parse(SamplePack + ":" + name), typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(), JObject.Parse(json.Replace('\'', '"'))));
        public void Register(EveRegistryHub hub)
        {
            Add(hub, "crate_picture", "{'footprint':{'width':1,'depth':1},'look':{'pictures':['things/crate.png'],'size':[0.9,0.9],'pivot':[0,0.05],'hatch':true}}");
            Add(hub, "crate_model", "{'footprint':{'width':2,'depth':2},'look':{'models':['models/crate.glb'],'size':[0.9,0.9],'hatch':true}}");
            Add(hub, "conveyor_model", "{'footprint':{'width':2,'depth':2},'blocksPath':false,'look':{'models':['models/conveyor.glb'],'size':[1.0,0.6],'hatch':true}}");
        }
        public void RegisterTest(EveRegistryHub hub) { }
    }

    // `mod`: a folder of `modsFolder`, or null for the base pack.
    public static PNInkEditorContent Load(string mod, string baseFolder = null, string modsFolder = null)
    {
        baseFolder = baseFolder ?? BaseFolder; modsFolder = modsFolder ?? ModsFolder;
        var enabled = new List<string>();
        if (!string.IsNullOrEmpty(mod)) { enabled.AddRange(EveDirectoryContentSource.ReadEnabledMods(Path.Combine(modsFolder, "enabled.json"))); if (!enabled.Contains(mod)) enabled.Add(mod); }
        if (!File.Exists(Path.Combine(SampleFolder, "models", "crate.glb"))) { PNPlaceablePlaceholderArt.WriteAll(SampleFolder, t => t.EncodeToPNG()); PNPlaceablePlaceholderModels.WriteGlb(SampleFolder); }
        var source = new PNGameContentSource(baseFolder, modsFolder, enabled); var content = new PNInkEditorContent { packs = source.ReadPacks(), PackFolder = string.IsNullOrEmpty(mod) ? baseFolder : Path.Combine(modsFolder, mod) };
        content.Hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new Samples() }, source.ReadDocuments(content.packs).ToArray(), null, EveGameRuntime.TestContentOn);
        content.Inks = PNInkFile.Find(content.PackFolder); content.Patterns = PNInkFile.FindPatterns(content.PackFolder);
        return content;
    }
    public static List<string> Mods(string modsFolder = null)
    {
        modsFolder = modsFolder ?? ModsFolder;
        return Directory.Exists(modsFolder) ? Directory.GetDirectories(modsFolder).Where(d => File.Exists(Path.Combine(d, "manifest.json"))).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList() : new List<string>();
    }
    // Where the pictures are read from. Set again before every load: other tools and checks use the same table.
    public void PublishPacks() { PNVisualPacks.Publish(packs); PNVisualPacks.Set(SamplePack, SampleFolder); }
}

// One state of the inks: the registered ones, with `Edited` in the place of the ink that has its id, and of the inks in `triedOn` (what it is tried on although the game does not).
public sealed class PNInkSide
{
    private readonly EveRegistryHub hub; private readonly HashSet<EveId> triedOn = new HashSet<EveId>(); public readonly PNInkDefinition Edited; public readonly PNInkPatternDefinition Pattern;      // `Pattern`: what the edited ink has instead of the registered pattern it names; null = that one
    public PNInkSide(EveRegistryHub hub, PNInkDefinition edited, IEnumerable<EveId> triedOn = null, PNInkPatternDefinition pattern = null)
    { this.hub = hub; Edited = edited; Pattern = pattern; foreach (var id in triedOn ?? Enumerable.Empty<EveId>()) if (id.IsValid && hub.Inks().TryGet(id, out _)) this.triedOn.Add(hub.Inks().GetEffective(id).Id); }
    // What something that names `id` wears here; null = `id` is not an ink.
    public PNInkDefinition Of(EveId id)
    {
        if (!id.IsValid || !hub.Inks().TryGet(id, out _)) return null;
        var ink = hub.Inks().GetEffective(id); return Edited != null && (ink.Id == Edited.Id || triedOn.Contains(ink.Id)) ? Edited : ink;
    }
    public PNInkPatternDefinition PatternOf(PNInkDefinition ink) => Edited != null && ReferenceEquals(ink, Edited) ? Pattern : null;
    public bool Wears(EveId id) => Edited != null && ReferenceEquals(Of(id), Edited);
}

// EN: The small world the ink editor photographs (Docs/InkPlan.md 3.6, IK3a): a row of grounds, puppets, placed pictures or 3D models, all made by the game's own code (PNGridWorldHost + PNGroundView,
//     PNVisualPageBuilder + PNVisualActor, PNPlaceableLooks / PNPlaceableModels + PNPlaceableLookView) and seen by the game camera. A picture is a cut of the middle of the game's screen, pixel for pixel; a close-up narrows the view.
//     Edit Mode only. Its objects are hidden, unsaved, on layer 31 of the open scene (a preview scene does not show the models, which are drawn with Graphics calls) and inactive except during a picture.
// VI: Thế giới nhỏ mà bảng chỉnh mực chụp: một hàng nền, con rối, vật 2D hoặc vật 3D, đều do mã của game dựng và máy quay game nhìn. Hình là phần giữa màn hình game, đúng từng điểm ảnh; cận cảnh thì thu hẹp góc nhìn.
public sealed class PNInkStage : IDisposable
{
    public const float Pitch = 38f, FieldOfView = 38f, Distance = 6.5f;        // the game view (as PNGroundBakePreview and PNInkBaseline)
    public const int Layer = 31;
    private const float Cell = .5f; private const int CellsX = 64, CellsZ = 32;
    private static readonly Vector3 RowAt = new Vector3(21f, 0f, 8f);         // the middle of the row of puppets or things, on the floor
    // the row of ground samples: single ground cells that touch corner to corner, each with that corner rounded, so a picture holds straight and round edges
    private static readonly Vector2Int[] PatchCells = { new Vector2Int(1, 2), new Vector2Int(2, 3), new Vector2Int(3, 2) }; private static readonly string[] PatchShapes = { "arc_ne", "arc_sw", "arc_nw" }; private const int FloorFrom = 7;
    public static int MostShown(PNInkTile tile) => tile == PNInkTile.Ground ? 3 : 5;
    // Screen pixels of one metre at the aim, in the game.
    public static float PixelsPerMetre(PNInkScreen screen) => ScreenHeight(screen) / (2f * Distance * Mathf.Tan(FieldOfView * .5f * Mathf.Deg2Rad));

    private readonly PNInkEditorContent content; private EveRegistryHub Hub => content.Hub;
    public PNInkScreen Screen { get; }
    public static int ScreenHeight(PNInkScreen screen) => screen == PNInkScreen.Pc4K ? 2160 : 1080;
    private bool Phone => Screen == PNInkScreen.Phone;
    private int GroundDensity => Phone ? (int)PNGroundBaker.PhonePixelsPerMetre : (int)PNGroundBaker.PcPixelsPerMetre;

    // What is shown.
    private sealed class Body { public PNVisualAppearanceDefinition Appearance; public GameObject Root; public PNVisualActor Actor; public PNGroundShadow Shadow; public readonly PNVisualPage.Lease[] Pages = new PNVisualPage.Lease[2]; public float Left, Right; }
    private readonly List<Body> bodies = new List<Body>();
    private PNGroundDefinition[] grounds = new PNGroundDefinition[0];
    private readonly PNPlaceableDefinition[][] shownThings = { new PNPlaceableDefinition[0], new PNPlaceableDefinition[0] };     // pictures, models
    private readonly List<PNPlacedObject> placed = new List<PNPlacedObject>(); private int placedKind = -1;
    public bool HasWorld => host != null;
    public string State { get; private set; } = "idle";
    public float StateTime { get; private set; } = .4f;
    public bool Live; public bool PartShadow = true;
    public string Problem { get; private set; } = "";           // of the last thing placed
    public double LastMilliseconds { get; private set; }

    private GameObject cameraObject; private Camera camera;
    private PNGridWorldHost host; private PNGroundView groundView; private PNGridWorldData data; private PNGridPlacements placements; private PNPlaceableLookView things;
    private readonly Dictionary<string, PNGroundBaker.Look> looks = new Dictionary<string, PNGroundBaker.Look>(StringComparer.Ordinal);
    private string groundState, pictureState, modelState; private readonly Dictionary<PNInkDefinition, int> names = new Dictionary<PNInkDefinition, int>(); private bool disposed;

    public PNInkStage(PNInkEditorContent content, PNInkScreen screen)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("The ink editor works in Edit Mode.");
        this.content = content ?? throw new ArgumentNullException(nameof(content)); Screen = screen;
    }
    // A camera for one picture: what is queued with Graphics calls (the models, the slanted shadow) stays queued for its camera until the editor's frame ends, so a second picture by the same camera in that
    // frame would show the first one's draws too.
    private void NewCamera()
    {
        DropCamera(); cameraObject = new GameObject("PN ink editor camera") { hideFlags = HideFlags.HideAndDontSave }; camera = cameraObject.AddComponent<Camera>();
        camera.enabled = false; camera.cullingMask = 1 << Layer; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.10f, .11f, .14f); camera.nearClipPlane = .1f; camera.farClipPlane = 100f; camera.allowHDR = false;
        cameraObject.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);     // the 3D renderer, as the game camera
    }

    private void DropCamera() { if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject); cameraObject = null; camera = null; }

    // ---- what can be shown ----
    public static IEnumerable<PNVisualAppearanceDefinition> Puppets(EveRegistryHub hub) => hub.Get<PNVisualAppearanceDefinition>().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);
    public static IEnumerable<PNGroundDefinition> Grounds(EveRegistryHub hub) => hub.Grounds().Snapshot().Values.Where(x => x.Look != null && x.Visible).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);
    public static IEnumerable<PNPlaceableDefinition> Pictures(EveRegistryHub hub) => PNPlaceableLooks.Definitions(hub).Where(x => !x.Settings.Decor).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);
    public static IEnumerable<PNPlaceableDefinition> Models(EveRegistryHub hub) => PNPlaceableModels.Definitions(hub).Where(x => !x.Settings.Decor).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);
    public static IEnumerable<string> States(EveRegistryHub hub, PNVisualAppearanceDefinition puppet) => hub.Get<PNVisualMotionSetDefinition>().Get(puppet.MotionSet).States.Keys.OrderBy(x => x, StringComparer.Ordinal);

    private static T[] Row<T>(PNInkTile tile, IEnumerable<T> all) where T : class
    {
        var row = all.Where(x => x != null).Distinct().ToArray(); if (row.Length > MostShown(tile)) throw new ArgumentException("At most " + MostShown(tile) + " at once."); return row;
    }
    public void ShowPuppet(PNVisualAppearanceDefinition appearance) => ShowPuppets(new[] { appearance });
    // Side by side in this order. Those already shown keep their pages.
    public void ShowPuppets(IEnumerable<PNVisualAppearanceDefinition> row)
    {
        var all = Row(PNInkTile.Puppet, row); if (all.Length == 0) throw new ArgumentException("No puppet was chosen.");
        foreach (var gone in bodies.Where(b => !all.Contains(b.Appearance)).ToList()) { bodies.Remove(gone); Drop(gone); }
        foreach (var appearance in all) if (bodies.All(b => b.Appearance != appearance)) bodies.Add(MakeBody(appearance));
        bodies.Sort((a, b) => Array.IndexOf(all, a.Appearance).CompareTo(Array.IndexOf(all, b.Appearance)));
        float wide = bodies.Sum(b => b.Right - b.Left) + .15f * (bodies.Count - 1), at = RowAt.x - wide * .5f;
        if (bodies.Count == 1) bodies[0].Root.transform.position = RowAt;
        else foreach (var b in bodies) { b.Root.transform.position = new Vector3(at - b.Left, 0, RowAt.z); at += b.Right - b.Left + .15f; }
    }
    private Body MakeBody(PNVisualAppearanceDefinition appearance)
    {
        content.PublishPacks(); var body = new Body { Appearance = appearance, Root = new GameObject("PN ink editor puppet") }; body.Root.transform.position = RowAt;
        try
        {
            var visual = new GameObject("Visual"); visual.transform.SetParent(body.Root.transform, false); body.Actor = visual.AddComponent<PNVisualActor>();
            WithSize(() => body.Actor.Bind(appearance, Hub, Vector3.zero, null, Live)); body.Actor.HideStrings();
            // how wide it stands at rest: the place it takes in the row
            body.Actor.Play("idle", true); body.Actor.Tick(0); var drawn = body.Actor.Renderer.transform; body.Left = -.3f; body.Right = .3f;
            foreach (var v in body.Actor.Mesh.vertices) { float x = v.x * Mathf.Abs(drawn.lossyScale.x); body.Left = Mathf.Min(body.Left, x); body.Right = Mathf.Max(body.Right, x); }
            body.Shadow = PNGroundShadow.Ensure(body.Root, null); return body;
        }
        catch { Drop(body); throw; }
        finally { if (body.Root != null) { Hide(body.Root); body.Root.SetActive(false); } }
    }
    public void Pose(string state, float time) { State = state; StateTime = time; }
    public void ShowGround(PNGroundDefinition ground) => ShowGrounds(new[] { ground });
    public void ShowGrounds(IEnumerable<PNGroundDefinition> row)
    {
        var all = Row(PNInkTile.Ground, row); if (all.Length == 0) throw new ArgumentException("No ground was chosen."); if (host != null && all.SequenceEqual(grounds)) return; grounds = all; BuildWorld();
    }
    public void ShowPicture(PNPlaceableDefinition thing) => ShowThings(PNInkTile.Picture, new[] { thing });
    public void ShowModel(PNPlaceableDefinition thing) => ShowThings(PNInkTile.Model, new[] { thing });
    public void ShowThings(PNInkTile tile, IEnumerable<PNPlaceableDefinition> row) { shownThings[KindOf(tile)] = Row(tile, row); PlaceThings(KindOf(tile)); }
    private static int KindOf(PNInkTile tile) => tile == PNInkTile.Picture ? 0 : tile == PNInkTile.Model ? 1 : throw new ArgumentException("Not a placed thing: " + tile);

    // The ink ids the things of a tile name.
    public IEnumerable<EveId> Subjects(PNInkTile tile)
        => tile == PNInkTile.Puppet ? bodies.Select(x => x.Appearance.Ink) : tile == PNInkTile.Ground ? grounds.Select(x => x.Look.Ink) : shownThings[KindOf(tile)].Select(x => x.Settings.Look.Ink);
    // All the ink ids a tile can show: the ground they stand on is in the picture too.
    public IEnumerable<EveId> Worn(PNInkTile tile)
        => Subjects(tile).Concat((tile == PNInkTile.Ground ? grounds.Select(Under) : new[] { Floor }).Select(id => Hub.Grounds().Get(EveId.Parse(id)).Look.Ink));

    // ---- the picture ----
    // `slot` 0 or 1: the two sides being compared; each keeps its puppet pages. `target` any size: it shows that many pixels of the middle of the game's screen, whose aim is the middle of the row.
    // `zoom` draws again from closer by narrowing the view (not the same as enlarging the game's pixels); `pan` moves the aim over the ground, in metres.
    public void Render(PNInkTile tile, PNInkSide side, int slot, RenderTexture target, float zoom = 1f, Vector2 pan = default)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNInkStage));
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("The ink editor works in Edit Mode.");
        if (host == null) throw new InvalidOperationException("No ground was chosen.");
        if (target.depth < 24) throw new ArgumentException("The target needs a depth and stencil buffer.", nameof(target));
        var clock = System.Diagnostics.Stopwatch.StartNew(); var active = RenderTexture.active; var mode = PNVisualPaperSettings.Mode;
        content.PublishPacks(); NewCamera(); var tryOn = PNInkPatterns.TryOn;
        try
        {
            PNInkPatterns.TryOn = side.PatternOf;
            host.gameObject.SetActive(true); foreach (var b in bodies) b.Root.SetActive(tile == PNInkTile.Puppet); things.gameObject.SetActive(tile == PNInkTile.Picture || tile == PNInkTile.Model);
            InkGround(side); Vector3 at;
            if (tile == PNInkTile.Puppet)
            {
                if (bodies.Count == 0) throw new InvalidOperationException("No puppet was chosen.");
                at = RowAt + Vector3.up * bodies.Max(b => b.Actor.BodyTopLocal) * .5f;
            }
            else if (tile == PNInkTile.Ground)
            {
                // on the edges, that is where a ground is inked: the rounded corner of one, the point two share, the middle of three
                float m = PNGridWorldLimits.GroundMeters; at = grounds.Length == 1 ? new Vector3(1.7f, 0, 2.7f) * m : grounds.Length == 2 ? new Vector3(2, 0, 3) * m : new Vector3(2.5f, 0, 3) * m;
            }
            else
            {
                int kind = KindOf(tile); if (placedKind != kind) PlaceThings(kind); InkThings(side, kind == 1);
                if (placed.Count == 0) throw new InvalidOperationException(Problem.Length > 0 ? Problem : "Nothing was chosen.");
                float top = placed.Max(x => { var look = x.Definition.Settings.Look; return (float)(look.Lift + Support(x)) + (look.Flat ? 0f : (float)look.Height * .5f); }), left = placed.Min(x => x.Area(Cell).X), right = placed.Max(x => x.Area(Cell).X);
                at = new Vector3((left + right) * .5f, top, placed[0].Area(Cell).Z);
            }
            at += new Vector3(pan.x, 0, pan.y);
            var offset = new Vector3(0, Mathf.Sin(Pitch * Mathf.Deg2Rad), -Mathf.Cos(Pitch * Mathf.Deg2Rad)) * Distance;
            camera.transform.SetPositionAndRotation(at + offset, Quaternion.LookRotation(-offset));
            camera.targetTexture = target; camera.aspect = (float)target.width / target.height;
            camera.fieldOfView = 2f * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(FieldOfView * .5f * Mathf.Deg2Rad) * target.height / (ScreenHeight(Screen) * zoom));
            if (tile == PNInkTile.Puppet)
            {
                PNVisualPage.RestoreLost(); PNVisualPaperSettings.Mode = PartShadow ? PNPaperShadowMode.Actors : PNPaperShadowMode.Off; Physics.SyncTransforms();
                foreach (var b in bodies)
                {
                    InkPuppet(b, side, slot); b.Actor.RefreshShadowMode();
                    // the aim moved since the last picture and the puppet turned to it: that step must not swing the parts that trail behind, so it is taken and forgotten first
                    var facing = b.Actor.GetComponent<PNCameraFacingTarget>(); facing.ViewCamera = camera; facing.Align(); b.Actor.Tick(.001f, false); b.Actor.Animator.ResetDynamics();
                    b.Actor.Play(b.Actor.Animator.HasState(State) ? State : "idle", true); b.Actor.Tick(StateTime); b.Shadow.BindGround(host.ChunkRenderer(1).GetComponent<Collider>());
                }
            }
            PNDrawnShadows.SetGlobals(true); Hide(host.gameObject);
            // the screen ink of the models asks only for the layer, not for an active object: without this the contour of the last models stays in the pictures of the puppets and the grounds
            bool withThings = tile == PNInkTile.Picture || tile == PNInkTile.Model; things.gameObject.layer = withThings ? Layer : 0;
            // twice: the first picture of a camera lets the ink steps of the models make their targets
            for (int i = 0; i < (tile == PNInkTile.Model ? 2 : 1); i++)
            {
                if (tile == PNInkTile.Puppet) foreach (var b in bodies) b.Shadow.DrawSlanted(camera); else if (tile != PNInkTile.Ground) { things.DrawFor(camera); Hide(things.gameObject); }
                // URP does not clear the stencil of a target: the "already shaded" marks of the picture before would stay and cut holes into the slanted shadows
                RenderTexture.active = target; GL.Clear(true, true, camera.backgroundColor); RenderTexture.active = null;
                camera.Render();
            }
        }
        finally
        {
            PNInkPatterns.TryOn = tryOn; camera.targetTexture = null; DropCamera(); RenderTexture.active = active; PNVisualPaperSettings.Mode = mode; foreach (var b in bodies) if (b.Root != null) b.Root.SetActive(false); if (host != null) host.gameObject.SetActive(false);
            LastMilliseconds = clock.Elapsed.TotalMilliseconds;
        }
    }

    // ---- inks onto things ----
    private string Name(PNInkDefinition ink) { if (ink == null) return "-"; if (!names.TryGetValue(ink, out int n)) names[ink] = n = names.Count; return n.ToString(); }
    private string StateOf(PNInkSide side, IEnumerable<EveId> ids) => string.Join(",", ids.Select(id => Name(side.Of(id))));

    private void InkPuppet(Body body, PNInkSide side, int slot)
    {
        var ink = side.Of(body.Appearance.Ink) ?? PNInks.Of(Hub, body.Appearance); var page = body.Pages[slot]?.Page;
        if (page != null && ReferenceEquals(page.Ink, ink) && page.Live == Live) { body.Actor.ShowPage(page); return; }
        WithSize(() =>
        {
            using (var builder = new PNVisualPageBuilder(Hub, body.Appearance, ink, !Live, Live)) { var made = builder.Finish(); var old = body.Pages[slot]; body.Pages[slot] = made[0]; body.Actor.ShowPage(made[0].Page); old?.Dispose(); }
        });
    }
    private void WithSize(Action action) { int size = PNVisualPage.SizeOverride; PNVisualPage.SizeOverride = Phone ? 4 : 2; try { action(); } finally { PNVisualPage.SizeOverride = size; } }

    private void InkGround(PNInkSide side)
    {
        var state = StateOf(side, data.Palette.Select(id => Hub.Grounds().Get(EveId.Parse(id)).Look.Ink)); if (state == groundState) return;
        foreach (var id in data.Palette)
        {
            var look = looks[id]; var ink = side.Of(look.Definition.Look.Ink); look.HasInk = ink != null; if (ink == null) continue;
            look.Ink = PNInkBake.PresetOf(Hub, ink); look.InkScale = (float)ink.Value("scale");
        }
        for (int i = 0; i < data.ChunkCount; i++) groundView.BakeChunk(i);
        groundState = state;
    }

    private void InkThings(PNInkSide side, bool models)
    {
        // every loaded look counts, not only the one shown: the loaders make them all
        var state = StateOf(side, Hub.Inks().Snapshot().Keys.OrderBy(x => x.ToString(), StringComparer.Ordinal));
        if (state == (models ? modelState : pictureState) && (models ? PNPlaceableModels.Ready : PNPlaceableLooks.Ready && PNPlaceableLooks.Atlas != null)) return;
        int detail = PNPlaceableLooks.DetailOverride; var tryOn = PNInks.TryOn;
        try
        {
            PNInks.TryOn = side.Of; PNPlaceableLooks.DetailOverride = GroundDensity; bool done = false;
            if (models) { PNPlaceableModels.Invalidate(); for (int i = 0; i < 2000 && !done; i++) done = PNPlaceableModels.Prepare(Hub, null, 50); modelState = state; }
            else { PNPlaceableLooks.Invalidate(); for (int i = 0; i < 2000 && !done; i++) done = PNPlaceableLooks.Prepare(Hub, 50); pictureState = state; }
            if (!done) throw new InvalidOperationException("The placed things could not be loaded (a model in a Unity bundle is not shown here).");
        }
        finally { PNInks.TryOn = tryOn; PNPlaceableLooks.DetailOverride = detail; }
    }

    // ---- the world ----
    private const string Floor = "project_n:grass";
    private static string Under(PNGroundDefinition ground) => ground.Id.ToString() == "project_n:soil" ? "project_n:sand" : "project_n:soil";     // what a sample lies on
    private PNGroundBaker.Look LookOf(string id)
    {
        if (looks.TryGetValue(id, out var look)) return look;
        var definition = Hub.Grounds().Get(EveId.Parse(id)); var loaded = new List<Texture2D>();
        try
        {
            Texture2D Image(string pack, string path)
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave }; loaded.Add(texture);
                if (!texture.LoadImage(PNVisualPacks.Read(pack, path), false)) throw new InvalidDataException("not a readable PNG: " + path); return texture;
            }
            return looks[id] = PNGroundBaker.Look.Create(Hub, definition, null, path => Image(definition.SurfacePack, path), PNGroundLooks.PictureSizeFor(GroundDensity), keepReadable: false, drawnImage: path => Image(definition.DrawnPack, path));
        }
        finally { foreach (var t in loaded) UnityEngine.Object.DestroyImmediate(t); }
    }
    private void BuildWorld()
    {
        DropWorld(); content.PublishPacks();
        var palette = grounds.Select(Under).Append(Floor).Concat(grounds.Select(x => x.Id.ToString())).Distinct().ToArray(); foreach (var id in palette) LookOf(id);
        data = new PNGridWorldData(new PNGridWorldDescriptor(CellsX, CellsZ, Cell, "project_n:ink_editor", 7), palette); ushort M(string id) => (ushort)data.GroundIndexOf(id);
        int Shape(string name) { var g = Hub.GroundShapes().Get(EveId.Parse("project_n:shape." + name)).Geometry; int i = data.ShapeIndexOf(g.Id); return i >= 0 ? i : data.AddShape(g); }
        // left: the samples on another ground; right: the floor the puppets and the things stand on
        for (int z = 0; z < data.GroundRows; z++) for (int x = 0; x < data.GroundColumns; x++)
        {
            var near = grounds[Mathf.Clamp(x - 1, 0, grounds.Length - 1)]; var stack = new List<PNGroundLayer> { PNGroundLayer.Square(M(x < FloorFrom ? Under(near) : Floor)) };
            int i = Array.IndexOf(PatchCells, new Vector2Int(x, z)); if (i >= 0 && i < grounds.Length) stack.Add(PNGroundLayer.Square(M(grounds[i].Id.ToString())));
            data.SetStack(x, z, stack);
        }
        for (int i = 0; i < grounds.Length; i++) data.SetShape(PatchCells[i].x, PatchCells[i].y, 1, Shape(PatchShapes[i]), 0, false);
        var definitions = palette.Select(id => Hub.Grounds().Get(EveId.Parse(id))).ToArray(); var barriers = PNTerrainLayers.Assign(Hub.Get<PNTerrainDefinition>().Snapshot().Values.Select(x => x.Id));
        host = PNGridWorldHost.Create(data, definitions.Select(x => new Color32(x.Red, x.Green, x.Blue, 255)).ToArray(), definitions.Select(x => x.Terrain).ToArray(), barriers); host.gameObject.name = "PN ink editor world";
        for (int z = 0; z < data.ChunksZ; z++) for (int x = 0; x < data.ChunksX; x++) host.BuildChunk(x, z);
        groundView = PNGroundView.Create(host, LookOf, GroundDensity); groundState = null;
        // every placement rule answers yes: the thing is shown, not played with
        placements = new PNGridPlacements(data, new PNGridEditor(data), i => true) { Content = new PNPlacementContent(id => new AnyRule(), id => Array.Empty<EveId>()) };
        things = PNPlaceableLookView.Create(host.transform, data, placements); if (placedKind >= 0) PlaceThings(placedKind); Hide(host.gameObject);
    }
    private sealed class AnyRule : IPNPlacementRule { public void Validate(JObject args, PNContentReferenceContext references) { } public string Check(in PNPlacementQuery query, JObject args) => null; }

    private void PlaceThings(int kind)
    {
        placedKind = kind; placed.Clear(); Problem = ""; if (placements == null) return;
        foreach (var old in placements.All.ToList()) placements.Remove(old.Id);
        // something for the top of a table stands on the first table the content has
        var table = Pictures(Hub).FirstOrDefault(x => x.Settings.Tier == PNPlaceTier.Stand && x.Settings.Look.Top > 0); PNPlaceableDefinition Under(PNPlaceableDefinition x) => x.Settings.Tier == PNPlaceTier.Top ? table : null;
        var row = shownThings[kind]; var wide = row.Select(x => Math.Max(x.Settings.Width, Under(x)?.Settings.Width ?? 0) + 1).ToArray(); int cell = Mathf.RoundToInt(RowAt.x / Cell) - (wide.Sum() - 1) / 2, z = Mathf.RoundToInt(RowAt.z / Cell);
        for (int i = 0; i < row.Length; cell += wide[i], i++)
        {
            var under = Under(row[i]); if (under != null) placements.TryPlace(under, cell, z, 0, out _, out _);
            if (placements.TryPlace(row[i], cell, z, 0, out var made, out var why)) placed.Add(made); else Problem = row[i].Id + ": " + why;
        }
    }
    private double Support(PNPlacedObject placed) => placed.Definition.Settings.Tier == PNPlaceTier.Top ? placements.AtTier(placed.X, placed.Z, PNPlaceTier.Stand)?.Definition.Settings.Look?.Top ?? 0 : 0;

    private static void Hide(GameObject root) { if (root == null) return; foreach (var t in root.GetComponentsInChildren<Transform>(true)) { t.gameObject.hideFlags = HideFlags.HideAndDontSave; t.gameObject.layer = Layer; } }
    private static void Drop(Body body)
    {
        if (body.Root != null) UnityEngine.Object.DestroyImmediate(body.Root); for (int i = 0; i < 2; i++) { body.Pages[i]?.Dispose(); body.Pages[i] = null; }
    }
    private void DropWorld()
    {
        placed.Clear(); things?.Dispose(); things = null; groundView?.Dispose(); groundView = null; host?.Dispose(); if (host != null) UnityEngine.Object.DestroyImmediate(host.gameObject); host = null; data = null; placements = null;
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var b in bodies) Drop(b); bodies.Clear(); DropWorld(); foreach (var look in looks.Values) look.Dispose(); looks.Clear(); DropCamera();
        if (Application.isPlaying) return;                   // Play Mode made its own state already
        PNPlaceableLooks.Invalidate(); PNPlaceableModels.Invalidate(); PNVisualRuntime.Release(); PNVisualPacks.Clear(); PNInkBake.Release();
    }
}
#endif
