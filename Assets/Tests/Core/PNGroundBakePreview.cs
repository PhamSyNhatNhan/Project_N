#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: Edit Mode preview of the `baked` ground look (Docs/GroundSurfacePlan.md GS4; the look the user approved is in the base pack since 2026-12-07). Materials, inks and pictures are read from
//     BaseContent; the pictures of the bake go to `outputDirectory`. A 32 x 32 m demo world (2 x 2 chunks) holds every base material: soil over bedrock, grass with rounded and diagonal edges and
//     pinned flowers, a withered patch on top of the grass, a sand beach, a round lake (four 2 x 2 arcs), a stone outcrop with diagonal corners, a path and a room floor patch, one empty (void) cell.
//     Variants (density, ink, shadow, stroke width) are baked with PNGroundBaker and saved top-down (the chunk centres) and through a perspective camera at the game view (38 degrees down, 6.5 m, FOV 38,
//     1920 x 1080). Runs in a preview scene; the open scene is not touched. `PNGroundBakePreview.Run(dir)` from a RunCommand.
// VI: Xem trước hình nền `baked` trong Edit Mode, đọc vật liệu và ảnh từ BaseContent; ảnh chụp ra thư mục được chỉ định.
public static class PNGroundBakePreview
{
    // The materials, inks and pictures come from the base pack (BaseContent/world/grounds.json and world/ground/*.png) since the export of 2026-12-07.
    public static string Pictures => Path.Combine(Application.streamingAssetsPath, "BaseContent");

    private sealed class Variant
    {
        public string Name; public float Density = 64; public bool Ink = true, Shadow = true; public float InkReference = 2f, Hatch = 1f;
    }
    // The look the user chose (2026-12-07): 64 px/m on PC, the default ink width, no hatching (hatch 0 in grounds.json), paper shadow on. 32 and 16 px/m stay for comparison (16 = phone).
    private static readonly Variant[] Variants =
    {
        new Variant { Name = "chosen_64" },
        new Variant { Name = "compare_32", Density = 32 },
        new Variant { Name = "phone_16", Density = 16 },
    };
    // Game view targets (world x, z): the lake shore and the stone, grass and path.
    private static readonly Vector2[] Views = { new Vector2(21f, 19f), new Vector2(9f, 9f), new Vector2(5f, 26f) };

    public static string Run(string outputDirectory)
    {
        if (EditorApplication.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(outputDirectory);
        var report = new StringBuilder();
        // Materials and inks from the base pack.
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "NoProbeMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, documents);
        var definitions = hub.Get<PNGroundDefinition>().Snapshot().Values.Where(x => x.Look != null).ToDictionary(x => x.Id.ToString(), x => x);
        var palette = definitions.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
        report.AppendLine("materials with a look: " + palette.Count + " (" + string.Join(", ", palette) + ")");

        // The demo world: 64 x 64 navigation cells of .5 m = 16 x 16 ground cells of 2 m = 2 x 2 chunks.
        var data = new PNGridWorldData(new PNGridWorldDescriptor(64, 64, .5f, "project_n:ground_bake_preview", 7), palette);
        int Shape(string name) { var g = hub.GroundShapes().Get(EveId.Parse("project_n:shape." + name)).Geometry; int i = data.ShapeIndexOf(g.Id); return i >= 0 ? i : data.AddShape(g); }
        ushort M(string name) => (ushort)data.GroundIndexOf("project_n:" + name);
        Layout(data, M, Shape);

        var scene = EditorSceneManager.NewPreviewScene();
        var looks = new Dictionary<ushort, PNGroundBaker.Look>();
        var pictures = new Dictionary<string, Texture2D>();
        var objects = new List<UnityEngine.Object>();
        var previousActive = RenderTexture.active;
        try
        {
            Texture2D Picture(string image)
            {
                if (pictures.TryGetValue(image, out var t)) return t;
                t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                t.LoadImage(File.ReadAllBytes(Path.Combine(Pictures, image.Replace('/', Path.DirectorySeparatorChar)))); pictures[image] = t; return t;
            }
            foreach (var pair in definitions)
            {
                var look = pair.Value.Look;
                looks[(ushort)data.GroundIndexOf(pair.Key)] = PNGroundBaker.Look.Create(hub, pair.Value, PNInks.TryFind(hub, look.Ink, out var ink) ? ink : null, Picture);
            }

            // Camera and four chunk quads in the preview scene.
            var cameraObject = new GameObject("ground bake camera"); SceneManager.MoveGameObjectToScene(cameraObject, scene); objects.Add(cameraObject);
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
                using (var baker = new PNGroundBaker(data, g => looks.TryGetValue(g, out var l) ? l : null, variant.Density) { InkEnabled = variant.Ink, ShadowEnabled = variant.Shadow, InkReference = variant.InkReference, HatchMultiplier = variant.Hatch })
                {
                    int canvas = baker.CanvasPixels; var rect = baker.ChunkPixels; int chunkPx = rect.width;
                    var target = new RenderTexture(canvas, canvas, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    var top = new Texture2D(chunkPx * 2, chunkPx * 2, TextureFormat.RGBA32, false);
                    var chunkTextures = new Texture2D[4];
                    double ms = 0; int groups = 0;
                    try
                    {
                        // Warm-up (shader compile) on chunk 0, then the measured bakes.
                        baker.Bake(0, 0, target);
                        for (int c = 0; c < 4; c++)
                        {
                            baker.Bake(c % 2, c / 2, target); ms += baker.LastMilliseconds; groups += baker.LastGroups;
                            RenderTexture.active = target;
                            var chunk = new Texture2D(chunkPx, chunkPx, TextureFormat.RGBA32, true, false) { filterMode = FilterMode.Trilinear, anisoLevel = 4, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                            chunk.ReadPixels(new Rect(rect.x, rect.y, chunkPx, chunkPx), 0, 0, false); chunk.Apply(true);
                            top.SetPixels32((c % 2) * chunkPx, (c / 2) * chunkPx, chunkPx, chunkPx, chunk.GetPixels32(0));
                            chunkTextures[c] = chunk;
                            if (variant.Name == "chosen_64" && c == 0) { var whole = new Texture2D(canvas, canvas, TextureFormat.RGBA32, false); whole.ReadPixels(new Rect(0, 0, canvas, canvas), 0, 0, false); whole.Apply(false); File.WriteAllBytes(Path.Combine(outputDirectory, "canvas_chunk0_with_border.png"), whole.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(whole); }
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
                        report.AppendLine(variant.Name + ": " + variant.Density + " px/m, canvas " + canvas + " px, chunk " + chunkPx + " px, ink " + variant.Ink + " (reference " + variant.InkReference + "), shadow " + variant.Shadow +
                            "; 4 chunks " + ms.ToString("F1") + " ms (" + (ms / 4).ToString("F1") + " ms per chunk, " + groups + " layer groups)");
                    }
                    finally
                    {
                        RenderTexture.active = previousActive;
                        UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(top);
                        foreach (var t in chunkTextures) if (t != null) UnityEngine.Object.DestroyImmediate(t);
                    }
                }
            }
            float pxPerMetre = 1080f / (2 * 6.5f * Mathf.Tan(19 * Mathf.Deg2Rad));
            report.AppendLine("game view: about " + pxPerMetre.ToString("F0") + " screen px per metre across at the view centre at 1080p (" + (pxPerMetre / 32).ToString("F1") + " screen px per texel at 32 px/m, " + (pxPerMetre / 64).ToString("F1") + " at 64)");
        }
        finally
        {
            RenderTexture.active = previousActive;
            foreach (var look in looks.Values) look.Dispose();
            foreach (var t in pictures.Values) UnityEngine.Object.DestroyImmediate(t);
            foreach (var o in objects) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            EditorSceneManager.ClosePreviewScene(scene);
            PNInkBake.Release();
        }
        File.WriteAllText(Path.Combine(outputDirectory, "report.txt"), report.ToString());
        return report.ToString();
    }

    // The demo layout (ground cells 0..15 on each side).
    internal static void Layout(PNGridWorldData data, Func<string, ushort> m, Func<string, int> shape)
    {
        int n = data.GroundColumns;
        var stacks = new List<PNGroundLayer>[n, n];
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) stacks[x, z] = new List<PNGroundLayer> { PNGroundLayer.Square(x >= 12 && z <= 3 ? m("bedrock") : m("soil")) };
        void Put(int x0, int z0, int x1, int z1, string material, int index) { for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) { var s = stacks[x, z]; while (s.Count > index) s.RemoveAt(s.Count - 1); if (s.Count == index) s.Add(PNGroundLayer.Square(m(material))); } }
        Put(0, 7, 8, 15, "grass", 1);          // meadow
        Put(9, 7, 15, 15, "sand", 1);          // beach
        Put(10, 10, 13, 13, "water", 2);       // lake on the sand
        Put(3, 1, 6, 4, "stone", 1);           // outcrop
        Put(0, 5, 11, 5, "path", 1);           // path
        Put(13, 4, 15, 6, "room_floor", 1);    // floor patch
        Put(1, 11, 4, 14, "grass_withered", 2); // withered patch on the meadow
        stacks[0, 0].Clear();                  // one void cell
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) data.SetStack(x, z, stacks[x, z]);
        // Shapes: the meadow's rounded corner and a diagonal edge, the lake's four 2 x 2 arcs, the outcrop's diagonal corners, the withered patch's round corners, the path's end, pinned flowers.
        data.SetShape(8, 15, 1, shape("arc_ne"), 0, false);
        data.SetShape(8, 7, 1, shape("arc_se"), 0, false);
        data.SetShape(8, 10, 1, shape("diag_nw"), 0, false); data.SetShape(8, 11, 1, shape("diag_sw"), 0, false);
        data.SetShape(10, 10, 2, shape("arc2_sw"), 0, false); data.SetShape(12, 10, 2, shape("arc2_se"), 0, false);
        data.SetShape(10, 12, 2, shape("arc2_nw"), 0, false); data.SetShape(12, 12, 2, shape("arc2_ne"), 0, false);
        data.SetShape(3, 1, 1, shape("diag_ne"), 0, false); data.SetShape(6, 1, 1, shape("diag_nw"), 0, false);
        data.SetShape(3, 4, 1, shape("diag_se"), 0, false); data.SetShape(6, 4, 1, shape("diag_sw"), 0, false);
        data.SetShape(1, 11, 2, shape("arc_sw"), 0, false); data.SetShape(4, 11, 2, shape("arc_se"), 0, false);
        data.SetShape(1, 14, 2, shape("arc_nw"), 0, false); data.SetShape(4, 14, 2, shape("arc_ne"), 0, false);
        data.SetShape(11, 5, 1, shape("half_w"), 0, false);
        data.SetShape(13, 6, 1, shape("notch_nw"), 0, false);
        data.SetSurface(6, 9, 1, 2); data.SetSurface(7, 9, 1, 2); data.SetSurface(6, 10, 1, 2);
    }
}
#endif
