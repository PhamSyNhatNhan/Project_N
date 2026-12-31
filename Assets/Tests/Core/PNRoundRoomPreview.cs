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
using Object = UnityEngine.Object;

// Edit Mode DRAFT of the round roguelite room (Docs/FirstMapRoomPlan.md, RM1): the 16 m floor made of four quarter circles, baked with the game's own PNGroundBaker, over a starry sky, seen with the camera the game uses.
// Pictures come from ArtSource/Rooms/round_room.py; shapes and materials exist in memory only, nothing is written into the content and the open scene is not touched. `PNRoundRoomPreview.Run(images, output)` from a RunCommand.
public static class PNRoundRoomPreview
{
    private const int Radius = 1024;                    // lattice units: 8 m
    private static readonly string[] Floors = { "astrolabe" };

    public static string Run(string images, string output)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(output); var report = new StringBuilder(); var made = new List<Object>(); var pictures = new Dictionary<string, Texture2D>(); var active = RenderTexture.active;
        string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root); var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            T Keep<T>(T o) where T : Object { made.Add(o); return o; }
            Texture2D Picture(string image)
            {
                if (pictures.TryGetValue(image, out var t)) return t;
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, anisoLevel = 4 }; t.LoadImage(File.ReadAllBytes(Path.Combine(images, Path.GetFileName(image)))); return pictures[image] = t;
            }
            Material Lit(string shader, Texture2D texture, int queue)
            {
                var m = Keep(new Material(Shader.Find(shader)) { hideFlags = HideFlags.HideAndDontSave }); m.renderQueue = queue;
                if (shader == "PN/GroundSurface") { m.SetTexture("_Baked", texture); m.SetFloat("_BakedOn", 1); } else m.SetTexture("_BaseMap", texture); return m;
            }
            GameObject Quad(string name, Vector3 at, Vector2 size, Material m)
            {
                var q = Keep(GameObject.CreatePrimitive(PrimitiveType.Quad)); q.name = name; SceneManager.MoveGameObjectToScene(q, scene); Object.DestroyImmediate(q.GetComponent<Collider>()); q.transform.SetPositionAndRotation(at, Quaternion.Euler(90, 0, 0));
                q.transform.localScale = new Vector3(size.x, size.y, 1); q.GetComponent<MeshRenderer>().sharedMaterial = m; return q;
            }
            var node = Keep(new GameObject("Round room camera")); SceneManager.MoveGameObjectToScene(node, scene); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.fieldOfView = 38; cam.nearClipPlane = .1f; cam.farClipPlane = 200;
            cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.05f, .035f, .1f); node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            var screen = Keep(new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 }); cam.targetTexture = screen; var shot = Keep(new Texture2D(1600, 900, TextureFormat.RGB24, false));
            // Space under the room and through the rifts of its floor: one draft shader, compiled in memory from ArtSource.
            var space = Keep(ShaderUtil.CreateShaderAsset(File.ReadAllText("ArtSource/Rooms/space_view.shader"))); if (ShaderUtil.ShaderHasError(space)) throw new InvalidOperationException("space_view.shader does not compile");
            Material Space(float rift, int queue) { var m = Keep(new Material(space) { hideFlags = HideFlags.HideAndDontSave }); foreach (var name in new[] { "nebula", "stars" }) Picture(name + ".png").wrapMode = TextureWrapMode.Repeat; m.SetTexture("_Nebula", Picture("nebula.png")); m.SetTexture("_Stars", Picture("stars.png")); m.SetTexture("_Mask", Picture("rifts.png")); m.SetFloat("_Rift", rift); m.renderQueue = queue; return m; }
            var under = Space(0, 2800); var through = Space(1, 2960); var sky = Quad("sky", Vector3.zero, new Vector2(60, 33.75f), under); Quad("rifts", new Vector3(16, .003f, 16), new Vector2(16, 16), through);

            // Who stands there: a player and three Stars, for scale and for the colours.
            var actors = new List<(PNVisualBody body, float drop, GameObject go)>();
            void Stand(string name, string id, bool left)
            {
                var go = Keep(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/" + name + ".prefab"))); go.SetActive(false); SceneManager.MoveGameObjectToScene(go, scene); foreach (var b in go.GetComponents<MonoBehaviour>()) b.enabled = false;
                foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false; go.SetActive(true); var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse(id)), hub); body.Actor.HideStrings(); body.Actor.SetFacingLeft(left); body.Actor.Play("idle", true); body.Actor.Tick(.2f);
                actors.Add((body, go.GetComponent<CapsuleCollider>() is CapsuleCollider hull ? hull.center.y - hull.height * .5f : 0f, go));
            }
            Stand("Character/Gura/Prefab/Gura", "project_n:gura", false); Stand("Enemy/Starweaver/Prefab/Starweaver", "project_n:starweaver", true); Stand("Enemy/Starkeeper/Prefab/Starkeeper", "project_n:starkeeper", true); Stand("Enemy/Starreaper/Prefab/Starreaper", "project_n:starreaper", false);
            var stands = new[] { Vector3.zero, new Vector3(1.6f, 0, 2.2f), new Vector3(2.6f, 0, .8f), new Vector3(-1.9f, 0, 1.6f) };

            // The four quarters, given as data exactly like shape.arc2_*.
            var factory = hub.GroundShapeFactories().Get(PNGroundPolygonShapes.FactoryId);
            PNGroundShape Quarter(string name, int cx, int cz, int from) => new PNGroundShapeDefinition(EveId.Parse("project_n:shape.arc4_" + name), factory, 4, 4, 1, new JObject { ["outline"] = new JArray(new JArray(cx, cz), new JObject { ["arc"] = new JObject { ["center"] = new JArray(cx, cz), ["radius"] = Radius, ["from"] = from, ["to"] = from + 90 } }) }).Geometry;
            var quarters = new[] { (Quarter("ne", 0, 0, 0), 8, 8), (Quarter("nw", Radius, 0, 90), 4, 8), (Quarter("sw", Radius, Radius, 180), 4, 4), (Quarter("se", 0, Radius, 270), 8, 4) };

            void Shoot(string name) { RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0, false); shot.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG()); }
            foreach (string floor in Floors)
            {
                PNGroundDefinition Ground(string id, string json) => PNGroundDefinition.Parse(EveId.Parse(id), JObject.Parse(json), default);
                var open = Ground("project_n:open_sky", "{'terrain':'project_n:void','mapColor':'#1e2028','visible':false}");
                var slab = Ground("project_n:draft_floor", "{'terrain':'project_n:land','mapColor':'#3c3e50','shapes':['project_n:shape.*'],'order':100,'look':{'mode':'drawn','ink':null,'drawn':{'kind':'strokes','strokes':{'straight':'d/rim_straight.png','convex':'d/rim_convex.png','concave':'d/rim_concave.png','width':0.5}},'edge':{'soften':0,'noise':0,'shadow':0},'surfaces':[{'image':'d/floor_" + floor + ".png','weight':1}]}}");
                var data = new PNGridWorldData(new PNGridWorldDescriptor(64, 64, .5f, "project_n:round_room_draft", 11), new[] { "project_n:draft_floor", "project_n:open_sky" });
                ushort sky0 = (ushort)data.GroundIndexOf("project_n:open_sky"), top = (ushort)data.GroundIndexOf("project_n:draft_floor");
                for (int z = 0; z < data.GroundRows; z++) for (int x = 0; x < data.GroundColumns; x++) { var stack = new List<PNGroundLayer> { PNGroundLayer.Square(sky0) }; if (x >= 4 && x < 12 && z >= 4 && z < 12) stack.Add(PNGroundLayer.Square(top)); data.SetStack(x, z, stack); }
                foreach (var (shape, gx, gz) in quarters) data.SetShape(gx, gz, 1, data.AddShape(shape), 0, false);
                if (floor == Floors[0])
                {
                    double least = 99, most = 0, length = 0; int pieces = 0;
                    for (int c = 0; c < 4; c++) foreach (var b in PNGroundBorders.ForChunk(data, c % 2, c / 2, g => g == top ? 1 : 0)) { pieces++; length += b.Length; foreach (var (x, z) in new[] { (b.X0, b.Z0), (b.X1, b.Z1), ((b.X0 + b.X1) / 2, (b.Z0 + b.Z1) / 2) }) { double r = Math.Sqrt((x - 16) * (x - 16) + (z - 16) * (z - 16)); least = Math.Min(least, r); most = Math.Max(most, r); } }
                    report.AppendLine("border: " + pieces + " pieces, " + length.ToString("F2") + " m (a true circle 50.27), radius " + least.ToString("F4") + " to " + most.ToString("F4"));
                }
                var look = PNGroundBaker.Look.Create(hub, slab, null, Picture, PNGroundLooks.PictureSizeFor(64)); var chunks = new List<Object>();
                try
                {
                    using (var baker = new PNGroundBaker(data, g => g == top ? look : null, 64))
                    {
                        var rect = baker.ChunkPixels; var target = new RenderTexture(baker.CanvasPixels, baker.CanvasPixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); chunks.Add(target);
                        for (int c = 0; c < 4; c++)
                        {
                            baker.Bake(c % 2, c / 2, target); RenderTexture.active = target; var t = new Texture2D(rect.width, rect.width, TextureFormat.RGBA32, true, false) { filterMode = FilterMode.Trilinear, anisoLevel = 4, wrapMode = TextureWrapMode.Clamp }; chunks.Add(t);
                            t.ReadPixels(new Rect(rect.x, rect.y, rect.width, rect.width), 0, 0, false); t.Apply(true); chunks.Add(Quad("chunk", new Vector3(c % 2 * 16 + 8, 0, c / 2 * 16 + 8), new Vector2(16, 16), Lit("PN/GroundSurface", t, 2950)));
                        }
                        RenderTexture.active = active;
                    }
                    // Where the player stands, from the room's centre; the camera's distance.
                    foreach (var (name, x, z, away, people) in new[] { ("enter", 0f, -3f, 6.5f, true), ("fight", 0f, 0f, 6.5f, true), ("south", 0f, -7.2f, 6.5f, true), ("west", -7f, 0f, 6.5f, true), ("north", 0f, 6.6f, 6.5f, true), ("edge", 5.6f, -5.6f, 2.2f, false), ("seam", 0f, -7.9f, 2.2f, false), ("whole", 0f, -1f, 27f, true) })
                    {
                        var at = new Vector3(16 + x, 0, 16 + z); cam.transform.rotation = Quaternion.Euler(38, 0, 0); cam.transform.position = at - cam.transform.forward * away; sky.transform.SetPositionAndRotation(cam.transform.position + cam.transform.forward * 48, cam.transform.rotation);
                        for (int i = 0; i < actors.Count; i++)
                        {
                            var a = actors[i]; var p = at + stands[i]; bool on = people && new Vector2(p.x - 16, p.z - 16).magnitude < 7.6f; a.go.SetActive(on); if (!on) continue; a.go.transform.position = p - Vector3.up * a.drop; a.body.Actor.Tick(.02f);
                            var f = a.body.Actor.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align();
                        }
                        cam.Render(); Shoot(floor + "_" + name);
                    }
                    // The player walks a round; the camera goes with it. 6 seconds at 12 frames a second.
                    Directory.CreateDirectory(Path.Combine(output, "walk")); var walker = actors[0]; walker.body.Actor.Play("run", true);
                    for (int i = 1; i < actors.Count; i++) { var a = actors[i]; a.go.SetActive(true); a.go.transform.position = new Vector3(16, 0, 16) + new[] { new Vector3(-2.6f, 0, 1.2f), new Vector3(2.9f, 0, .6f), new Vector3(.4f, 0, 2.6f) }[i - 1] - Vector3.up * a.drop; }
                    for (int frame = 0; frame < 72; frame++)
                    {
                        float q = frame / 72f * 2 * Mathf.PI; var at = new Vector3(16 - Mathf.Sin(q) * 3.6f, 0, 16 - 2.2f - Mathf.Cos(q) * 2.6f); walker.go.SetActive(true); walker.go.transform.position = at - Vector3.up * walker.drop; walker.body.Actor.SetFacingLeft(Mathf.Cos(q) > 0);
                        cam.transform.position = at - cam.transform.forward * 6.5f; sky.transform.position = cam.transform.position + cam.transform.forward * 48; under.SetFloat("_Clock", frame / 12f); through.SetFloat("_Clock", frame / 12f);
                        foreach (var a in actors) { a.body.Actor.Tick(1 / 12f); var f = a.body.Actor.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align(); }
                        cam.Render(); Shoot("walk/" + frame.ToString("D3"));
                    }
                }
                finally { look.Dispose(); foreach (var o in chunks) if (o != null) { made.Remove(o); Object.DestroyImmediate(o); } }
            }
        }
        finally
        {
            RenderTexture.active = active; foreach (var t in pictures.Values) Object.DestroyImmediate(t); made.Reverse(); foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); PNInkBake.Release(); PNVisualRuntime.Release(); PNVisualPacks.Clear();
        }
        File.WriteAllText(Path.Combine(output, "report.txt"), report.ToString()); return report.ToString();
    }
}
#endif
