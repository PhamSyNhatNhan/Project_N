#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// EN: The frames every ink change is compared with (Docs/InkPlan.md IK0). Edit Mode, from RunCommand, nothing saved, the open scene is not touched:
//     `Puppets(dir)`    every registered appearance x (baked, live ink) x (no, dynamic, pre-baked overlap shadow), close up, a glow, the game scale; and how far a slowly moving puppet is from its
//                       own supersampled picture (the aliasing of thin strokes, plan 2.1 V12).
//     `Grounds(dir)`    PNGroundBakePreview into <dir>/ground.
//     `Placeables(dir)` the atlas of the review pictures and a rendered frame of the review models (the pictures of PNPlaceablePlaceholderArt, scratch pack under <dir>).
//     `Compare(a, b)`   every PNG of `a` against the same name in `b`: pixels that differ, the largest step of one channel; the pictures over the limit are listed (allowed: one step on a few pixels).
//     Frames are kept in G:\ProjectN_Camera\InkBaseline\<tag>.
// VI: Ảnh mốc của mọi thay đổi về mực (IK0): con rối, nền, vật đặt 2D và 3D; chạy lại được và so từng điểm ảnh.
public static class PNInkBaseline
{
    public const int AllowedStep = 1; public const double AllowedShare = .001;   // of the picture's pixels
    private const int CloseWidth = 768, CloseHeight = 768;
    private const float GamePixelsPerMetre = 264f;

    public static EveRegistryHub Hub(bool reviewThings = false)
    {
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "NoProbeMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var modules = new List<EveIContentModule> { new PNContentModule(), new PNGameplayContentModule() };
        if (reviewThings) modules.Add(new PNPlaceableLookReviewContent());
        PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));
        return new EveContentBootstrap().Build(modules.ToArray(), documents, null, EveGameRuntime.TestContentOn);   // with the base test content: its puppets are compared too
    }
    private static void Idle() { if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required."); }

    // ---- puppets ----
    private sealed class Stage : IDisposable
    {
        public readonly Scene Scene = EditorSceneManager.NewPreviewScene(); public readonly Camera Camera;
        public Stage()
        {
            var go = new GameObject("ink baseline camera"); SceneManager.MoveGameObjectToScene(go, Scene);
            Camera = go.AddComponent<Camera>(); Camera.enabled = false; Camera.scene = Scene; Camera.orthographic = true; Camera.nearClipPlane = .1f; Camera.farClipPlane = 20f;
            Camera.clearFlags = CameraClearFlags.SolidColor; Camera.backgroundColor = new Color(.86f, .88f, .9f, 1f); go.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
        }
        public Texture2D Shot(int w, int h, Vector2 centre, float orthographicSize)
        {
            var target = new RenderTexture(w, h, 24); target.Create(); var previous = RenderTexture.active;
            Camera.targetTexture = target; Camera.aspect = (float)w / h; Camera.orthographicSize = orthographicSize; Camera.transform.position = new Vector3(centre.x, centre.y, -5f);
            Camera.Render(); RenderTexture.active = target;
            var image = new Texture2D(w, h, TextureFormat.RGBA32, false); image.ReadPixels(new Rect(0, 0, w, h), 0, 0); image.Apply();
            RenderTexture.active = previous; Camera.targetTexture = null; target.Release(); UnityEngine.Object.DestroyImmediate(target); return image;
        }
        public void Dispose() => EditorSceneManager.ClosePreviewScene(Scene);
    }
    private static PNVisualActor Spawn(Stage stage, EveRegistryHub hub, PNVisualAppearanceDefinition appearance)
    {
        var root = new GameObject("ink baseline " + appearance.Id.Path); SceneManager.MoveGameObjectToScene(root, stage.Scene);
        var visual = new GameObject("Visual"); visual.transform.SetParent(root.transform, false);
        var actor = visual.AddComponent<PNVisualActor>(); actor.Bind(appearance, hub, Vector3.zero);
        var facing = visual.GetComponent<PNCameraFacingTarget>(); facing.ViewCamera = stage.Camera; facing.Align();
        actor.HideStrings(); actor.Play("idle", true); actor.Tick(.4f);
        return actor;
    }
    private static void Save(Texture2D image, string path, bool keep = false) { File.WriteAllBytes(path, image.EncodeToPNG()); if (!keep) UnityEngine.Object.DestroyImmediate(image); }

    public static string Puppets(string directory)
    {
        Idle(); directory = Path.Combine(directory, "puppets"); Directory.CreateDirectory(directory); PNVisualSystem.Prune();
        var report = new StringBuilder(); var mode = PNVisualPaperSettings.Mode; var ink = PNVisualPaperSettings.Ink; bool bake = PNVisualPaperSettings.BakeInk; int frames = 0;
        try
        {
            PNVisualPaperSettings.BakeInk = true; var hub = Hub();
            var appearances = hub.Get<PNVisualAppearanceDefinition>().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
            foreach (var (inkName, inkMode) in new[] { ("baked", PNInkMode.Baked), ("live", PNInkMode.LiveAll) })
            {
                PNVisualPaperSettings.Ink = inkMode; PNVisualRuntime.Release();
                using (var stage = new Stage())
                    foreach (var appearance in appearances)
                    {
                        PNVisualPaperSettings.Mode = PNPaperShadowMode.Off;
                        var actor = Spawn(stage, hub, appearance); string name = appearance.Id.Path + "_" + inkName;
                        if (!actor.TryGetWorldBounds(out var bounds)) throw new InvalidOperationException(appearance.Id + " has no bounds");
                        float half = Mathf.Max(actor.CapsuleHeight * 1.05f, .2f); var centre = new Vector2(0, actor.CapsuleHeight * .75f);
                        foreach (var (shadowName, shadow) in new[] { ("off", PNPaperShadowMode.Off), ("dynamic", PNPaperShadowMode.Actors), ("shade", PNPaperShadowMode.Baked) })
                        { PNVisualPaperSettings.Mode = shadow; actor.Tick(0); Save(stage.Shot(CloseWidth, CloseHeight, centre, half), Path.Combine(directory, name + "_" + shadowName + ".png")); frames++; }
                        PNVisualPaperSettings.Mode = PNPaperShadowMode.Off; actor.Tick(0);
                        Save(stage.Shot(320, 400, centre, 200f / GamePixelsPerMetre), Path.Combine(directory, name + "_game.png")); frames++;
                        // a light on the whole puppet (the glow widths count in atlas texels)
                        actor.AddGlow(new PNVisualGlow { Tolerance = 1f, Color = new Color(.35f, .75f, 1f), Core = new Color(.7f, .9f, 1f), Amount = .5f, Spill = .6f }); actor.Tick(0);
                        Save(stage.Shot(CloseWidth, CloseHeight, centre, half), Path.Combine(directory, name + "_glow.png")); frames++;
                        actor.ClearGlows(); actor.Tick(0);
                        if (inkMode == PNInkMode.Baked || appearance.Id.Path == "starweaver") report.AppendLine(name + ": aliasing " + Aliasing(stage, centre, appearance.Id.Path == "starweaver" ? Path.Combine(directory, name) : null).ToString("F2"));
                        UnityEngine.Object.DestroyImmediate(actor.transform.parent.gameObject);
                    }
            }
            report.Insert(0, appearances.Count + " appearances (" + string.Join(", ", appearances.Select(x => x.Id.Path)) + "), " + frames + " frames\n" +
                "aliasing: mean step (0-255) between a frame at the game scale and the same frame at 8 x 8 samples a pixel, over the pixels of the puppet, 12 places a third of a pixel apart\n");
        }
        finally
        {
            PNVisualPaperSettings.Mode = mode; PNVisualPaperSettings.Ink = ink; PNVisualPaperSettings.BakeInk = bake; PNVisualSystem.Prune(); PNVisualRuntime.Release(); PNVisualPacks.Clear();
        }
        File.WriteAllText(Path.Combine(directory, "report.txt"), report.ToString()); return report.ToString();
    }
    private static double Aliasing(Stage stage, Vector2 centre, string saveAs)
    {
        const int w = 160, h = 200, k = 8; double sum = 0; long count = 0; float half = h * .5f / GamePixelsPerMetre; var background = (Color32)stage.Camera.backgroundColor;
        for (int step = 0; step < 12; step++)
        {
            var at = centre + new Vector2(step / 3f, step / 7f) / GamePixelsPerMetre;
            var frame = stage.Shot(w, h, at, half); var fine = stage.Shot(w * k, h * k, at, half); var a = frame.GetPixels32(); var b = fine.GetPixels32();
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int r = 0, g = 0, bl = 0; for (int j = 0; j < k; j++) for (int i = 0; i < k; i++) { var c = b[(y * k + j) * w * k + x * k + i]; r += c.r; g += c.g; bl += c.b; }
                float R = r / 64f, G = g / 64f, B = bl / 64f; if (Math.Abs(R - background.r) + Math.Abs(G - background.g) + Math.Abs(B - background.b) < 6) continue;
                var p = a[y * w + x]; sum += (Math.Abs(p.r - R) + Math.Abs(p.g - G) + Math.Abs(p.b - B)) / 3; count++;
            }
            if (saveAs != null && step < 4) Save(frame, saveAs + "_move" + step + ".png"); else UnityEngine.Object.DestroyImmediate(frame);
            UnityEngine.Object.DestroyImmediate(fine);
        }
        return count == 0 ? 0 : sum / count;
    }

    // How well a slowly moving puppet is drawn at a scale, for tuning the mips (IK2b): the mean step from the supersampled frame averaged as LIGHT (the true picture), and the contrast of neighbouring
    // pixels against that picture's (over 1 = broken, flickering strokes; under 1 = softer than it could be). `appearances` = paths; live = with the live ink.
    public static string Motion(float pixelsPerMetre, bool live, params string[] appearances)
    {
        Idle(); var report = new StringBuilder(); var mode = PNVisualPaperSettings.Mode; var ink = PNVisualPaperSettings.Ink; bool bake = PNVisualPaperSettings.BakeInk; PNVisualSystem.Prune(); PNVisualRuntime.Release();
        try
        {
            PNVisualPaperSettings.BakeInk = true; PNVisualPaperSettings.Mode = PNPaperShadowMode.Off; PNVisualPaperSettings.Ink = live ? PNInkMode.LiveAll : PNInkMode.Baked; var hub = Hub(); double errors = 0, contrasts = 0;
            var light = new float[256]; for (int i = 0; i < 256; i++) light[i] = Mathf.GammaToLinearSpace(i / 255f);
            using (var stage = new Stage())
                foreach (var name in appearances)
                {
                    var actor = Spawn(stage, hub, hub.Get<PNVisualAppearanceDefinition>().Get(EveId.Parse("project_n:" + name))); var centre = new Vector2(0, actor.CapsuleHeight * .75f);
                    int w = Mathf.RoundToInt(.6f * pixelsPerMetre), h = Mathf.RoundToInt(.75f * pixelsPerMetre); const int k = 8; float half = h * .5f / pixelsPerMetre; double error = 0, own = 0, good = 0; long count = 0;
                    var want = new float[w * h]; var have = new float[w * h];
                    for (int step = 0; step < 6; step++)
                    {
                        var at = centre + new Vector2(step / 3f, step / 7f) / pixelsPerMetre; var frame = stage.Shot(w, h, at, half); var fine = stage.Shot(w * k, h * k, at, half); var a = frame.GetPixels32(); var b = fine.GetPixels32();
                        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                        {
                            float r = 0, g = 0, bl = 0; for (int j = 0; j < k; j++) for (int i = 0; i < k; i++) { var c = b[(y * k + j) * w * k + x * k + i]; r += light[c.r]; g += light[c.g]; bl += light[c.b]; }
                            float G(float v) => Mathf.LinearToGammaSpace(v / (k * k)) * 255f; want[y * w + x] = (G(r) + G(g) + G(bl)) / 3f; var p = a[y * w + x]; have[y * w + x] = (p.r + p.g + p.b) / 3f;
                        }
                        for (int y = 1; y < h; y++) for (int x = 1; x < w; x++)
                        {
                            int i = y * w + x; float wx = want[i] - want[i - 1], wy = want[i] - want[i - w], hx = have[i] - have[i - 1], hy = have[i] - have[i - w]; if (Math.Abs(wx) + Math.Abs(wy) + Math.Abs(hx) + Math.Abs(hy) < 2) continue;
                            error += Math.Abs(want[i] - have[i]); own += hx * hx + hy * hy; good += wx * wx + wy * wy; count++;
                        }
                        UnityEngine.Object.DestroyImmediate(frame); UnityEngine.Object.DestroyImmediate(fine);
                    }
                    double e = error / Math.Max(1, count), q = Math.Sqrt(own / Math.Max(1, good)); errors += e; contrasts += q; report.Append(name + " " + e.ToString("F2") + "/" + q.ToString("F2") + "  "); UnityEngine.Object.DestroyImmediate(actor.transform.parent.gameObject);
                }
            return "mean error " + (errors / appearances.Length).ToString("F2") + ", contrast " + (contrasts / appearances.Length).ToString("F2") + "   [" + report.ToString().Trim() + "]";
        }
        finally { PNVisualPaperSettings.Mode = mode; PNVisualPaperSettings.Ink = ink; PNVisualPaperSettings.BakeInk = bake; PNVisualSystem.Prune(); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
    }

    // ---- grounds ----
    public static string Grounds(string directory) { Idle(); return PNGroundBakePreview.Run(Path.Combine(directory, "ground")); }

    // ---- placeables ----
    // The models are drawn with Graphics calls for one camera, which a preview scene does not show: the two helper objects live unsaved in the open scene on layer 31 and are removed at once.
    public static string Placeables(string directory)
    {
        Idle(); directory = Path.Combine(directory, "placeables"); Directory.CreateDirectory(directory); string pack = Path.Combine(directory, "pack");
        var active = SceneManager.GetActiveScene(); bool dirty = active.isDirty; var report = new StringBuilder(); AssetBundle bundle = null; GameObject rootObject = null, cameraObject = null; RenderTexture screen = null; PNPlaceableModelView view = null;
        PNPlaceablePlaceholderArt.WriteAll(pack, t => t.EncodeToPNG()); PNPlaceablePlaceholderModels.WriteGlb(pack); int detail = PNPlaceableLooks.DetailOverride;
        try
        {
            var hub = Hub(true); PNVisualPacks.Set("review", pack);
            var bundlePath = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "PL4", "ModelBundle", PNPlaceablePlaceholderModels.BundleName);
            bundle = File.Exists(bundlePath) ? AssetBundle.LoadFromFile(bundlePath) : null; PNPlaceableModels.BundleOverride = id => bundle;
            PNPlaceableLooks.Invalidate(); PNPlaceableModels.Invalidate(); PNPlaceableLooks.DetailOverride = 64;
            for (int i = 0; i < 500 && !PNPlaceableLooks.Prepare(hub, 50); i++) { }
            for (int i = 0; i < 500 && !PNPlaceableModels.Prepare(hub, null, 50); i++) { }
            if (!PNPlaceableLooks.Ready || PNPlaceableLooks.Atlas == null || !PNPlaceableModels.Ready) throw new InvalidOperationException("the review looks are not ready");
            File.WriteAllBytes(Path.Combine(directory, "atlas.png"), PNPlaceableLooks.Atlas.EncodeToPNG());
            report.AppendLine("pictures " + PNPlaceableLooks.PictureCount + " (inked " + PNPlaceableLooks.InkedCount + "), broken " + PNPlaceableLooks.BrokenCount + "; models " + PNPlaceableModels.Count + ", broken " + PNPlaceableModels.BrokenCount + " (one of each is missing on purpose)");

            var data = new PNGridWorldData(new PNGridWorldDescriptor(64, 64, .5f, "project_n:ink_baseline", 7), new[] { "project_n:grass" });
            var placements = new PNGridPlacements(data, new PNGridEditor(data), i => true);
            rootObject = new GameObject("ink baseline things") { hideFlags = HideFlags.HideAndDontSave, layer = 31 }; view = new PNPlaceableModelView(data, placements, rootObject.transform, p => null);
            int column = 0;
            foreach (var name in new[] { "crate3d", "crate3d_bundle", "crate3d_hand", "crate3d_plain", "conveyor3d", "conveyor3d_bundle" })
            {
                var definition = hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse("review:look_" + name));
                if (!PNPlaceableModels.Drawable(definition)) { report.AppendLine(name + " is not drawable"); column++; continue; }
                if (!placements.TryPlace(definition, 24 + column % 3 * 4, 30 - column / 3 * 4, 0, out var placed, out var why)) throw new InvalidOperationException(name + ": " + why);
                view.Added(placed); column++;
            }
            cameraObject = new GameObject("ink baseline camera") { hideFlags = HideFlags.HideAndDontSave }; var camera = cameraObject.AddComponent<Camera>(); camera.enabled = false; camera.cullingMask = 1 << 31;
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.62f, .66f, .60f); camera.fieldOfView = 38; camera.nearClipPlane = .1f; camera.farClipPlane = 100; cameraObject.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);   // the 3D renderer, like the game camera
            var at = new Vector3(14.5f, .3f, 14.5f); cameraObject.transform.position = at + new Vector3(0, Mathf.Sin(38 * Mathf.Deg2Rad) * 6.5f, -Mathf.Cos(38 * Mathf.Deg2Rad) * 6.5f); cameraObject.transform.LookAt(at);
            screen = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); camera.targetTexture = screen;
            var previous = RenderTexture.active; var image = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
            // what PNPlaceableLookView sets every frame: the camera pitch and display clock (0), nothing to fade for
            Shader.SetGlobalVector("_PNLookFacing", new Vector4(Mathf.Cos(38 * Mathf.Deg2Rad), Mathf.Sin(38 * Mathf.Deg2Rad), 0, 0)); Shader.SetGlobalVector("_PNLookFadeDepth", Vector4.zero); PNDrawnShadows.SetGlobals();
            for (int i = 0; i < 2; i++) { view.Draw(camera); camera.Render(); }
            RenderTexture.active = screen; image.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0); image.Apply(); RenderTexture.active = previous; Save(image, Path.Combine(directory, "models.png"));
            report.AppendLine("model draws " + view.DrawCallsLastFrame + ", mask draws " + PNPlaceableModelInk.MaskDrawsLastFrame);
        }
        finally
        {
            view?.Dispose(); if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject); if (rootObject != null) UnityEngine.Object.DestroyImmediate(rootObject); if (screen != null) { screen.Release(); UnityEngine.Object.DestroyImmediate(screen); }
            PNPlaceableLooks.DetailOverride = detail; PNPlaceableLooks.Invalidate(); PNPlaceableModels.Invalidate(); PNPlaceableModels.BundleOverride = null; if (bundle != null) bundle.Unload(true); PNVisualPacks.Clear(); PNInkBake.Release();
        }
        report.AppendLine("open scene unchanged: " + (active.isDirty == dirty)); File.WriteAllText(Path.Combine(directory, "report.txt"), report.ToString()); return report.ToString();
    }

    // ---- comparison ----
    public static string Compare(string expected, string actual, string only = "")
    {
        var report = new StringBuilder(); int same = 0, small = 0, wrong = 0;
        var files = Directory.GetFiles(expected, "*.png", SearchOption.AllDirectories).Select(f => f.Substring(expected.Length).TrimStart('\\', '/').Replace('\\', '/')).Where(f => !f.Contains("/pack/") && f.StartsWith(only, StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).ToList();
        foreach (var file in files)
        {
            var other = Path.Combine(actual, file); if (!File.Exists(other)) { wrong++; report.AppendLine("MISSING " + file); continue; }
            var a = new Texture2D(2, 2); var b = new Texture2D(2, 2);
            try
            {
                a.LoadImage(File.ReadAllBytes(Path.Combine(expected, file))); b.LoadImage(File.ReadAllBytes(other));
                if (a.width != b.width || a.height != b.height) { wrong++; report.AppendLine("SIZE " + file + " " + a.width + "x" + a.height + " / " + b.width + "x" + b.height); continue; }
                var pa = a.GetPixels32(); var pb = b.GetPixels32(); int differ = 0, step = 0;
                for (int i = 0; i < pa.Length; i++)
                {
                    int d = Math.Max(Math.Max(Math.Abs(pa[i].r - pb[i].r), Math.Abs(pa[i].g - pb[i].g)), Math.Max(Math.Abs(pa[i].b - pb[i].b), Math.Abs(pa[i].a - pb[i].a)));
                    if (d > 0) { differ++; if (d > step) step = d; }
                }
                if (differ == 0) same++;
                else if (step <= AllowedStep && differ <= pa.Length * AllowedShare) { small++; report.AppendLine("small " + file + ": " + differ + " pixels, step " + step); }
                else { wrong++; report.AppendLine("DIFFERENT " + file + ": " + differ + " pixels (" + (100.0 * differ / pa.Length).ToString("F2") + "%), largest step " + step); }
            }
            finally { UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b); }
        }
        return (wrong == 0 && files.Count > 0 ? "PASS " : "FAIL ") + files.Count + " pictures: " + same + " identical, " + small + " within one step, " + wrong + " different\n" + report;
    }
}
#endif
