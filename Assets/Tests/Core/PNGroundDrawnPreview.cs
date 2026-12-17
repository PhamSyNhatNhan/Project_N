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
using UnityEngine.SceneManagement;

// EN: Edit Mode preview of the `drawn` ground look (Docs/GroundSurfacePlan.md 5.4, GS6). Since the export (2026-12-07) draft_flagstone and draft_meadow are the base `project_n:flagstone` and
//     `project_n:meadow` (pictures from the pack); draft_partial is the base flagstone with only its square frames. The draft pictures are still generated (PNGroundDrawnArt) into `<dir>/images/ground_draft/`
//     for comparison. Originally (before the export) all three were drafts:
//       draft_flagstone  `frames`, shapes square + diag_*, every frame (the frame sheet, three copies of the plain square);
//       draft_partial    the same atlas with only the square frames listed: its diagonal cells are drawn baked (the fallback a mod with missing frames gets, warned once);
//       draft_meadow     `strokes` over the grass surfaces, every base shape (round and diagonal corners, an L notch, a hole).
//     The 32 x 32 m demo world sits on base soil; variants are baked with PNGroundBaker and saved top-down and at the game view (as PNGroundBakePreview). The open scene is not touched.
//     `PNGroundDrawnPreview.Run(dir)` from a RunCommand. Also writes the template sheet for artists (`template.png`, `frames.json`, `legend.txt`).
// VI: Bản nháp hình nền `drawn` trong Edit Mode: vật liệu nháp và ảnh tạm sinh ra, không đưa vào BaseContent.
public static class PNGroundDrawnPreview
{
    public const int ArtPixelsPerMetre = 64;
    public const double StrokeWidth = .5, StrokeTile = 4;

    private sealed class Variant { public string Name; public float Density = 64; public bool Ink = true; }
    private static readonly Variant[] Variants = { new Variant { Name = "draft_64" }, new Variant { Name = "draft_64_noink", Ink = false }, new Variant { Name = "phone_16", Density = 16 } };
    // Game view targets (world x, z): the flagstones, the partial flagstones, the meadow's hole and its L corner, the meadow's round corner.
    private static readonly Vector2[] Views = { new Vector2(7f, 6f), new Vector2(23f, 6f), new Vector2(12f, 24f), new Vector2(20f, 20f), new Vector2(4f, 18f) };

    public static string Run(string outputDirectory)
    {
        if (EditorApplication.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(outputDirectory);
        string imageDir = Path.Combine(outputDirectory, "images", "ground_draft"); Directory.CreateDirectory(imageDir);
        var report = new StringBuilder();
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "NoProbeMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, documents);
        var registered = PNGroundValidation.RegisteredShapes(hub).ToList();
        PNGroundShape ShapeOf(string id) => registered.FirstOrDefault(x => x.id == id).shape;
        var baseGrounds = hub.Get<PNGroundDefinition>().Snapshot().Values.ToDictionary(x => x.Id.ToString(), x => x);

        // ---- the draft pictures ----
        var generated = new Dictionary<string, (byte[] rgba, int w, int h)>();
        var flagstoneShapes = new JArray("project_n:shape.square", "project_n:shape.diag_*");
        var probe = PNGroundDefinition.Parse(EveId.Parse("project_n:draft_probe"), Draft(baseGrounds["project_n:stone"], flagstoneShapes, FramesBlock(new JArray(new JObject { ["shape"] = "project_n:shape.square", ["exposed"] = "", ["variant"] = 0, ["rect"] = new JArray(0, 0, 128, 128) }))), default);
        var keys = PNGroundDrawnGeometry.RequiredKeys(probe, registered);
        var sheet = PNGroundDrawnArt.Layout(keys, ShapeOf, ArtPixelsPerMetre, 0, k => k.Item1 == "project_n:shape.square" && k.Item2 == 0 ? 2 : 0);
        generated["ground_draft/flagstone_atlas.png"] = (PNGroundDrawnArt.FlagstoneAtlas(sheet), sheet.Width, sheet.Height);
        generated["ground_draft/template.png"] = (PNGroundDrawnArt.Template(sheet), sheet.Width, sheet.Height);
        var straight = PNGroundDrawnArt.StrokeStraight(ArtPixelsPerMetre, StrokeWidth, StrokeTile, out int sw, out int sh);
        generated["ground_draft/meadow_straight.png"] = (straight, sw, sh);
        generated["ground_draft/meadow_convex.png"] = (PNGroundDrawnArt.StrokeCorner(ArtPixelsPerMetre, StrokeWidth, true, out int cs), cs, cs);
        generated["ground_draft/meadow_concave.png"] = (PNGroundDrawnArt.StrokeCorner(ArtPixelsPerMetre, StrokeWidth, false, out _), cs, cs);
        File.WriteAllText(Path.Combine(imageDir, "frames.json"), sheet.Frames().ToString());
        File.WriteAllText(Path.Combine(imageDir, "legend.txt"), sheet.Legend());

        // ---- the draft materials ----
        // Since the export (2026-12-07) the flagstones and the meadow are the base materials `project_n:flagstone` / `project_n:meadow` with their pictures from the pack; only the partial one is a draft
        // (the base flagstone with the square frames only, to show the fallback).
        var baseFlagstone = baseGrounds["project_n:flagstone"];
        var partial = baseFlagstone.ToJson(); partial["look"]["drawn"]["frames"] = new JArray(((JArray)partial["look"]["drawn"]["frames"]).Where(f => (string)f["shape"] == "project_n:shape.square"));
        var drafts = new Dictionary<string, PNGroundDefinition>
        {
            ["project_n:draft_flagstone"] = baseFlagstone,
            ["project_n:draft_partial"] = PNGroundDefinition.Parse(EveId.Parse("project_n:draft_partial"), partial, default),
            ["project_n:draft_meadow"] = baseGrounds["project_n:meadow"],
        };
        foreach (var d in drafts.Values)
        {
            PNGroundValidation.ValidateDrawn(d, hub.GroundShapes(), "draft " + d.Id);
            var missing = PNGroundDrawnGeometry.MissingFrames(d, registered);
            report.AppendLine(d.Id + ": " + d.Look.Drawn.Kind + (d.Look.Drawn.Kind == PNGroundDrawn.Frames ? ", " + d.Look.Drawn.FrameList.Count + " frames, " + missing.Count + " keys missing (drawn baked)" : ", strokes width " + d.Look.Drawn.Width + " m"));
        }
        report.AppendLine("frame sheet: " + sheet.Cells.Count + " cells, " + sheet.Width + " x " + sheet.Height + " px at " + ArtPixelsPerMetre + " px/m; strokes " + sw + " x " + sh + " px, corners " + cs + " px");

        // The demo world: base soil, the drafts on layer 1.
        var palette = new[] { "project_n:soil" }.Concat(drafts.Keys).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var definitions = palette.ToDictionary(x => x, x => drafts.TryGetValue(x, out var d) ? d : baseGrounds[x]);
        var data = new PNGridWorldData(new PNGridWorldDescriptor(64, 64, .5f, "project_n:ground_drawn_preview", 11), palette);
        int Shape(string name) { var g = hub.GroundShapes().Get(EveId.Parse("project_n:shape." + name)).Geometry; int i = data.ShapeIndexOf(g.Id); return i >= 0 ? i : data.AddShape(g); }
        ushort M(string name) => (ushort)data.GroundIndexOf("project_n:" + name);
        Layout(data, M, Shape);

        var scene = EditorSceneManager.NewPreviewScene();
        var pictures = new Dictionary<string, Texture2D>();
        var objects = new List<UnityEngine.Object>();
        var previousActive = RenderTexture.active;
        try
        {
            foreach (var pair in generated)
            {
                var t = new Texture2D(pair.Value.w, pair.Value.h, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                t.LoadRawTextureData(pair.Value.rgba); t.Apply(false);
                File.WriteAllBytes(Path.Combine(imageDir, Path.GetFileName(pair.Key)), t.EncodeToPNG());
                pictures[pair.Key] = t;
            }
            Texture2D Picture(string image)
            {
                if (pictures.TryGetValue(image, out var t)) return t;
                t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                t.LoadImage(File.ReadAllBytes(Path.Combine(PNGroundBakePreview.Pictures, image.Replace('/', Path.DirectorySeparatorChar)))); pictures[image] = t; return t;
            }

            var cameraObject = new GameObject("ground drawn camera"); SceneManager.MoveGameObjectToScene(cameraObject, scene); objects.Add(cameraObject);
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false; camera.scene = scene; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.10f, .11f, .14f);
            camera.orthographic = false; camera.fieldOfView = 38; camera.nearClipPlane = .1f; camera.farClipPlane = 200; camera.cullingMask = 1 << 31;
            var screen = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 1 }; objects.Add(screen);
            camera.targetTexture = screen;
            var shot = new Texture2D(1920, 1080, TextureFormat.RGB24, false); objects.Add(shot);
            var unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
            var quads = new MeshRenderer[4];
            for (int c = 0; c < 4; c++)
            {
                var quad = GameObject.CreatePrimitive(PrimitiveType.Quad); SceneManager.MoveGameObjectToScene(quad, scene); objects.Add(quad);
                UnityEngine.Object.DestroyImmediate(quad.GetComponent<Collider>());
                quad.layer = 31; quad.transform.rotation = Quaternion.Euler(90, 0, 0); quad.transform.localScale = new Vector3(16, 16, 1);
                quad.transform.position = new Vector3((c % 2) * 16 + 8, 0, (c / 2) * 16 + 8);
                var m = new Material(unlit) { hideFlags = HideFlags.HideAndDontSave }; objects.Add(m);
                if (m.HasProperty("_Surface")) { m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0); m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha); m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); m.renderQueue = 3000; }
                quads[c] = quad.GetComponent<MeshRenderer>(); quads[c].sharedMaterial = m;
            }

            foreach (var variant in Variants)
            {
                var looks = new Dictionary<ushort, PNGroundBaker.Look>();
                try
                {
                    int maxSize = PNGroundLooks.PictureSizeFor(variant.Density);
                    foreach (var pair in definitions)
                    {
                        var look = pair.Value.Look;
                        looks[(ushort)data.GroundIndexOf(pair.Key)] = PNGroundBaker.Look.Create(hub, pair.Value, PNInks.TryFind(hub, look.Ink, out var ink) ? ink : null, Picture, maxSize);
                    }
                    using (var baker = new PNGroundBaker(data, g => looks.TryGetValue(g, out var l) ? l : null, variant.Density) { InkEnabled = variant.Ink })
                    {
                        int canvas = baker.CanvasPixels; var rect = baker.ChunkPixels; int chunkPx = rect.width;
                        var target = new RenderTexture(canvas, canvas, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                        var top = new Texture2D(chunkPx * 2, chunkPx * 2, TextureFormat.RGBA32, false);
                        var chunkTextures = new Texture2D[4];
                        double ms = 0; int framesDrawn = 0, fallback = 0, strips = 0, corners = 0;
                        try
                        {
                            baker.Bake(0, 0, target);
                            for (int c = 0; c < 4; c++)
                            {
                                baker.Bake(c % 2, c / 2, target); ms += baker.LastMilliseconds;
                                framesDrawn += baker.LastFrames; fallback += baker.LastFallbackCells; strips += baker.LastStrips; corners += baker.LastCorners;
                                RenderTexture.active = target;
                                var chunk = new Texture2D(chunkPx, chunkPx, TextureFormat.RGBA32, true, false) { filterMode = FilterMode.Trilinear, anisoLevel = 4, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                                chunk.ReadPixels(new Rect(rect.x, rect.y, chunkPx, chunkPx), 0, 0, false); chunk.Apply(true);
                                top.SetPixels32((c % 2) * chunkPx, (c / 2) * chunkPx, chunkPx, chunkPx, chunk.GetPixels32(0));
                                chunkTextures[c] = chunk;
                            }
                            top.Apply(false);
                            File.WriteAllBytes(Path.Combine(outputDirectory, variant.Name + "_top.png"), top.EncodeToPNG());
                            for (int c = 0; c < 4; c++) { quads[c].sharedMaterial.SetTexture("_BaseMap", chunkTextures[c]); quads[c].sharedMaterial.SetTexture("_MainTex", chunkTextures[c]); }
                            for (int v = 0; v < Views.Length; v++)
                            {
                                var at = new Vector3(Views[v].x, 0, Views[v].y);
                                camera.transform.position = at + new Vector3(0, Mathf.Sin(38 * Mathf.Deg2Rad) * 6.5f, -Mathf.Cos(38 * Mathf.Deg2Rad) * 6.5f); camera.transform.LookAt(at);
                                camera.Render(); RenderTexture.active = screen;
                                shot.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0, false); shot.Apply(false);
                                File.WriteAllBytes(Path.Combine(outputDirectory, variant.Name + "_game" + v + ".png"), shot.EncodeToPNG());
                            }
                            report.AppendLine(variant.Name + ": " + variant.Density + " px/m (pictures " + maxSize + " px per 16 m), ink " + variant.Ink + "; 4 chunks " + ms.ToString("F1") + " ms (" + (ms / 4).ToString("F1") +
                                " ms per chunk); frames " + framesDrawn + ", fallback cells " + fallback + ", strips " + strips + ", corners " + corners + " (counted per canvas, borders overlap)");
                        }
                        finally
                        {
                            RenderTexture.active = previousActive;
                            UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(top);
                            foreach (var t in chunkTextures) if (t != null) UnityEngine.Object.DestroyImmediate(t);
                        }
                    }
                }
                finally { foreach (var look in looks.Values) look.Dispose(); }
            }
        }
        finally
        {
            RenderTexture.active = previousActive;
            foreach (var t in pictures.Values) UnityEngine.Object.DestroyImmediate(t);
            foreach (var o in objects) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            EditorSceneManager.ClosePreviewScene(scene);
            PNInkBake.Release();
        }
        File.WriteAllText(Path.Combine(outputDirectory, "report.txt"), report.ToString());
        return report.ToString();
    }

    private static JObject FramesBlock(JArray frames) => new JObject { ["kind"] = "frames", ["atlas"] = "ground_draft/flagstone_atlas.png", ["frames"] = frames };
    // A base material's effective JSON with the look switched to `drawn`.
    private static JObject Draft(PNGroundDefinition source, JArray shapes, JObject drawn)
    {
        var json = source.ToJson();
        if (shapes != null) json["shapes"] = shapes;
        json["look"]["mode"] = "drawn"; json["look"]["drawn"] = drawn;
        return json;
    }

    // The demo layout (ground cells 0..15): flagstones (south-west), partial flagstones (south-east), the meadow (north) with round and diagonal corners, an L notch and a hole.
    private static void Layout(PNGridWorldData data, Func<string, ushort> m, Func<string, int> shape)
    {
        int n = data.GroundColumns;
        var stacks = new List<PNGroundLayer>[n, n];
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) stacks[x, z] = new List<PNGroundLayer> { PNGroundLayer.Square(m("soil")) };
        void Put(int x0, int z0, int x1, int z1, string material) { for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) { var s = stacks[x, z]; while (s.Count > 1) s.RemoveAt(s.Count - 1); if (material != null) s.Add(PNGroundLayer.Square(m(material))); } }
        Put(1, 1, 6, 5, "draft_flagstone"); Put(3, 3, 3, 3, null);           // flagstones with a one-cell hole
        Put(9, 1, 14, 5, "draft_partial");
        Put(1, 8, 13, 14, "draft_meadow"); Put(10, 8, 13, 9, null); Put(5, 11, 6, 12, null);   // meadow, L notch, 2 x 2 hole
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) data.SetStack(x, z, stacks[x, z]);
        // Diagonal corners on both flagstone patches (the partial one draws these baked).
        foreach (int x0 in new[] { 1, 9 })
        {
            int x1 = x0 + 5;
            data.SetShape(x0, 1, 1, shape("diag_ne"), 0, false); data.SetShape(x1, 1, 1, shape("diag_nw"), 0, false);
            data.SetShape(x0, 5, 1, shape("diag_se"), 0, false); data.SetShape(x1, 5, 1, shape("diag_sw"), 0, false);
        }
        data.SetShape(1, 8, 1, shape("arc_sw"), 0, false); data.SetShape(1, 14, 1, shape("arc_nw"), 0, false); data.SetShape(13, 14, 1, shape("arc_ne"), 0, false);
        data.SetShape(9, 8, 1, shape("diag_nw"), 0, false); data.SetShape(13, 10, 1, shape("diag_nw"), 0, false);
    }
}
#endif
