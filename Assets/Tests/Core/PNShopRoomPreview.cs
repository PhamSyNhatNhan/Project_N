#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Edit Mode DRAFT of the roguelite shop as a clock shop (Docs/FirstMapRoomPlan.md). Pictures: ArtSource/Rooms/shop_room.py; shaders: ArtSource/Rooms/shop_*.shader, compiled in memory. Nothing is written into the content and the open
// scene is not touched. `PNShopRoomPreview.Run(images, output, frames)` from a RunCommand: stills, then `frames` pictures at 20 a second of a player walking to a stand.
public static class PNShopRoomPreview
{
    public static string Run(string images, string output, int frames)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(Path.Combine(output, "walk")); var made = new List<Object>(); var pictures = new Dictionary<string, Texture2D>(); var active = RenderTexture.active;
        string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root); var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            T Keep<T>(T o) where T : Object { made.Add(o); return o; }
            Texture2D Picture(string file)
            {
                if (pictures.TryGetValue(file, out var t)) return t;
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = file.Contains("space") ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, anisoLevel = 8, filterMode = FilterMode.Trilinear }; t.LoadImage(File.ReadAllBytes(file)); return pictures[file] = t;
            }
            Shader Draft(string name) { var s = Keep(ShaderUtil.CreateShaderAsset(File.ReadAllText("ArtSource/Rooms/" + name + ".shader"))); if (ShaderUtil.ShaderHasError(s)) throw new InvalidOperationException(name + " does not compile"); return s; }
            var spriteShader = Draft("shop_sprite"); var skyMaterial = Keep(new Material(Draft("shop_sky")) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 2800 });
            skyMaterial.SetTexture("_Nebula", Picture(root + "/world/space/nebula.png")); skyMaterial.SetTexture("_Stars", Picture(root + "/world/space/stars.png"));
            Transform Quad(string name, Material m)
            {
                var q = Keep(GameObject.CreatePrimitive(PrimitiveType.Quad)); q.name = name; SceneManager.MoveGameObjectToScene(q, scene); Object.DestroyImmediate(q.GetComponent<Collider>()); q.GetComponent<MeshRenderer>().sharedMaterial = m; return q.transform;
            }
            Material Paint(string picture, Color colour, float add, int queue) { var m = Keep(new Material(spriteShader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = queue }); m.SetTexture("_Map", Picture(Path.Combine(images, picture + ".png"))); m.SetColor("_Tint", colour); m.SetFloat("_Add", add); return m; }
            // Things that stand in the room get the ink and the paper of the sandbox's things (ink.placeable, no hatching, as PNPlaceableLooks bakes it). `metres`: how wide the picture is in the room.
            var inkOf = hub.Inks().Get(EveId.Parse("project_n:ink.placeable")); var preset = PNInkBake.PresetOf(hub, inkOf); preset.Hatch = 0;
            Material Thing(string picture, float metres, int queue)
            {
                var m = Paint(picture, Color.white, 0, queue); var from = Picture(Path.Combine(images, picture + ".png")); var drawn = PNInkBake.Window(from, 0, 0, from.width, from.height, 0, 1, preset, from.width / metres / PNPlaceableModelInk.ReferencePixelsPerMetre * (float)inkOf.Value("scale"));
                var copy = Keep(new Texture2D(from.width, from.height, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, anisoLevel = 8, filterMode = FilterMode.Trilinear });
                RenderTexture.active = drawn; copy.ReadPixels(new Rect(0, 0, from.width, from.height), 0, 0, false); copy.Apply(true); RenderTexture.active = active; RenderTexture.ReleaseTemporary(drawn); m.SetTexture("_Map", copy); return m;
            }
            // `frames` -1: only write the inked pictures, from which shop_export.py makes the content's
            if (frames < 0)
            {
                void Write(string picture, float metres) { File.WriteAllBytes(Path.Combine(output, picture + ".png"), ((Texture2D)Thing(picture, metres, 3000).GetTexture("_Map")).EncodeToPNG()); }
                Write("orbit", 3.40f); for (int i = 0; i < 6; i++) Write("moon" + i, i == 5 ? .66f : .48f); foreach (int teeth in new[] { 24, 18, 30 }) Write("wheel" + teeth, teeth * 1.204f / (2 * Mathf.PI) * 2.2f * .5f); return "inked";
            }
            var centre = new Vector3(16, 0, 16); var node = Keep(new GameObject("Shop camera")); SceneManager.MoveGameObjectToScene(node, scene); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.fieldOfView = 38; cam.nearClipPlane = .1f; cam.farClipPlane = 200;
            cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); cam.transform.rotation = Quaternion.Euler(38, 0, 0);
            var screen = Keep(new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 }); cam.targetTexture = screen; var shot = Keep(new Texture2D(1600, 900, TextureFormat.RGB24, false));
            var sky = Quad("sky", skyMaterial); sky.localScale = new Vector3(70, 40, 1);

            void Flat(string name, Material m, Vector3 at, float size, float turn = 0) { var q = Quad(name, m); q.SetPositionAndRotation(at, Quaternion.Euler(90, turn, 0)); q.localScale = new Vector3(size, size, 1); }
            // A picture facing the camera; `foot` is the point of the picture that stands on `at` (0..1 from the lower left).
            void Place(Transform q, Vector3 at, Vector2 size, Vector2 foot, bool flip, float swing, float nearer)
            {
                var turn = cam.transform.rotation * Quaternion.Euler(0, 0, swing); var off = new Vector3((.5f - (flip ? 1 - foot.x : foot.x)) * size.x, (.5f - foot.y) * size.y, 0);
                q.SetPositionAndRotation(at + turn * off - cam.transform.forward * nearer, turn); q.localScale = new Vector3(flip ? -size.x : size.x, size.y, 1);
            }
            Vector3 Round(float r, float degrees) { float a = degrees * Mathf.Deg2Rad; return centre + new Vector3(Mathf.Sin(a) * r, 0, Mathf.Cos(a) * r); }
            // The slanted shadow of a sandbox thing (PNDrawnShadows): the picture laid on the floor, leaning its own way
            void Shadow(string picture, Vector3 at, Vector2 size, float lift)
            {
                var lean = PNDrawnShadows.Direction; var mesh = Keep(new Mesh { hideFlags = HideFlags.HideAndDontSave }); var corners = new Vector3[4]; var uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
                for (int i = 0; i < 4; i++) { float high = lift + uv[i].y * size.y; corners[i] = at + new Vector3((uv[i].x - .5f) * size.x + lean.x * high, .007f, lean.y * high); }
                mesh.vertices = corners; mesh.uv = uv; mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 }; mesh.RecalculateBounds(); Quad("shadow", Paint(picture, new Color(0, 0, .01f, .62f), 0, 2973)).GetComponent<MeshFilter>().sharedMesh = mesh;
            }
            Flat("floor", Paint("floor", Color.white, 0, 2950), centre, 11);
            Flat("dial", Paint("dial", Color.white, 0, 2951), centre + Vector3.up * .002f, 4.2f);
            // Three toothed rings in mesh, 3 m under the glass. Their ink is asked for at twice its size: they lie far from the eye
            const float Pitch = 1.204f; float Radius(int teeth) => teeth * Pitch / (2 * Mathf.PI); float r0 = Radius(24), r1 = Radius(18), r2 = Radius(30), q1 = 3.62f, q2 = -.20f; var wheels = new Transform[3];
            Transform Wheel(int teeth, Vector2 from, int queue) { float wide = Radius(teeth) * 2.2f; var m = Thing("wheel" + teeth, wide * .5f, queue); m.SetFloat("_Under", 1); var q = Quad("wheel", m); q.position = centre + new Vector3(from.x, -3, 3.6f + from.y); q.localScale = new Vector3(wide, wide, 1); return q; }
            wheels[0] = Wheel(24, Vector2.zero, 2812); wheels[1] = Wheel(18, (r0 + r1 + .05f) * new Vector2(Mathf.Cos(q1), Mathf.Sin(q1)), 2811); wheels[2] = Wheel(30, (r0 + r2 + .05f) * new Vector2(Mathf.Cos(q2), Mathf.Sin(q2)), 2810);
            void Turn(float time)
            {
                // One step a second, half a tooth, with the small recoil of a clock; the others follow so that the teeth stay in mesh
                float beat = Mathf.Repeat(time, 1), t0 = (Mathf.Floor(time) + 1 - Mathf.Exp(-beat * 15) * Mathf.Cos(beat * 26)) * Mathf.PI / 24; float Mesh(float q, float teeth) => (Mathf.PI - 24 * (q + t0)) / teeth - q - Mathf.PI;
                float[] turns = { t0, Mesh(q1, 18), Mesh(q2, 30) }; for (int i = 0; i < 3; i++) wheels[i].rotation = Quaternion.Euler(90, turns[i] * Mathf.Rad2Deg, 0);
            }
            // One silver orbit round the room, tilted: high at the back, under the floor's edge in front, so it never crosses a player. It carries six moons, clockwise from a thin one to the full one at the back
            Vector3 Orbit(float degrees) { float a = degrees * Mathf.Deg2Rad; return centre + new Vector3(Mathf.Sin(a) * 6.5f, .20f + .60f * Mathf.Cos(a), Mathf.Cos(a) * 6.5f); }
            const int Steps = 12; var points = new List<Vector3>(); var uvs = new List<Vector2>(); var tris = new List<int>();
            for (int s = 0; s < 12; s++) for (int i = 0; i <= Steps; i++)
            {
                float a = 30 * (s + i / (float)Steps); var at = Orbit(a); var side = Vector3.Cross(cam.transform.forward, Orbit(a + .5f) - Orbit(a - .5f)).normalized * .08f; if (Vector3.Dot(side, at - centre) < 0) side = -side;      // outward, all the way round
                points.Add(at - side); points.Add(at + side); uvs.Add(new Vector2(i / (float)Steps, 0)); uvs.Add(new Vector2(i / (float)Steps, 1)); if (i < Steps) { int n = points.Count - 2; tris.AddRange(new[] { n, n + 1, n + 2, n + 2, n + 1, n + 3 }); }
            }
            var band = Keep(new Mesh { hideFlags = HideFlags.HideAndDontSave }); band.SetVertices(points); band.SetUVs(0, uvs); band.SetTriangles(tris, 0); band.RecalculateBounds();
            var hoop = Quad("orbit", Thing("orbit", 3.40f, 2990)); hoop.GetComponent<MeshFilter>().sharedMesh = band;
            var moons = new List<(Transform moon, Transform halo, float angle, float full)>(); var pearl = new Color(.70f, .82f, 1);
            for (int i = 0; i < 6; i++) { float a = 60 * (i + 1), full = i / 5f; Flat("pool", Paint("glow", new Color(pearl.r, pearl.g, pearl.b, .07f + .10f * full), 1, 2965), Round(4.5f, a) + Vector3.up * .006f, 3.2f); moons.Add((Quad("moon", Thing("moon" + i, full == 1 ? .66f : .48f, 3000)), Quad("halo", Paint("glow", new Color(pearl.r, pearl.g, pearl.b, .08f + .16f * full), 1, 2999)), a, full)); }
            // The two things for sale float over the floor in a faint pool of their own light (no stands, no ring: the user)
            var goods = new List<(Transform thing, Transform glow, Vector3 at, Vector2 size, float phase)>(); var motes = new List<(Transform q, Material m, Vector3 at, float phase, float speed, float side, float ahead)>(); var random = new System.Random(5);
            foreach (var (x, name, size, colour) in new[] { (-2f, "star", new Vector2(.30f, .30f), new Color(.62f, .78f, 1)), (2f, "hourglass", new Vector2(.25f, .305f), new Color(1, .80f, .58f)) })
            {
                var at = centre + Vector3.right * x; Shadow(name, at, size, .10f); Flat("pool", Paint("glow", new Color(colour.r, colour.g, colour.b, .20f), 1, 2971), at + Vector3.up * .006f, 2.2f);
                goods.Add((Quad(name, Thing(name, size.x, 3002)), Quad("glow", Paint("glow", new Color(colour.r, colour.g, colour.b, .26f), 1, 3001)), at + cam.transform.up * .12f, size, x));
                for (int i = 0; i < 16; i++) { var m = Paint("glow", colour, 1, 3003); motes.Add((Quad("mote", m), m, at, (float)random.NextDouble(), .10f + .10f * (float)random.NextDouble(), ((float)random.NextDouble() - .5f) * .95f, ((float)random.NextDouble() - .5f) * .7f)); }
            }
            var go = Keep(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"))); go.SetActive(false); SceneManager.MoveGameObjectToScene(go, scene); foreach (var b in go.GetComponents<MonoBehaviour>()) b.enabled = false;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false; go.SetActive(true); var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); body.Actor.HideStrings(); body.Actor.Play("idle", true);
            var hull = go.GetComponent<CapsuleCollider>(); float drop = hull.center.y - hull.height * .5f;

            void At(float time, Vector3 player, float away)
            {
                cam.transform.position = player - cam.transform.forward * away; sky.SetPositionAndRotation(cam.transform.position + cam.transform.forward * 50, cam.transform.rotation); skyMaterial.SetFloat("_Clock", time); Turn(time);
                go.transform.position = player - Vector3.up * drop; var f = body.Actor.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align();
                foreach (var m in moons) { float size = m.full == 1 ? .66f : .48f; var at = Orbit(m.angle); Place(m.moon, at, Vector2.one * size, new Vector2(.5f, .5f), false, 0, .02f); Place(m.halo, at, Vector2.one * size * (2.8f + .12f * Mathf.Sin(time * 1.3f + m.angle)), new Vector2(.5f, .5f), false, 0, .01f); }
                foreach (var g in goods) { var at = g.at + cam.transform.up * (.05f + .025f * Mathf.Sin(time * 1.7f + g.phase)); Place(g.thing, at, g.size, new Vector2(.5f, 0), false, Mathf.Sin(time * .9f + g.phase) * 3, .06f); Place(g.glow, at + cam.transform.up * g.size.y * .5f, Vector2.one * .95f, new Vector2(.5f, .5f), false, 0, .04f); }
                foreach (var m in motes) { float u = Mathf.Repeat(m.phase + time * m.speed, 1); var c = m.m.GetColor("_Tint"); c.a = Mathf.Sin(u * Mathf.PI) * .9f; m.m.SetColor("_Tint", c); float s = .035f + .03f * m.phase; Place(m.q, m.at + new Vector3(m.side + .05f * Mathf.Sin(time + m.phase * 9), .02f + u * .85f, m.ahead), new Vector2(s, s), new Vector2(.5f, .5f), false, 0, 0); }
            }
            void Shoot(string name) { cam.Render(); RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0, false); shot.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG()); }
            body.Actor.Tick(.2f); foreach (var (name, x, z, away) in new[] { ("enter", 0f, -2f, 6.5f), ("stand", 1.9f, -.8f, 6.5f), ("north", 0f, 2.6f, 6.5f), ("south", -1f, -4f, 6.5f), ("whole", 0f, -.4f, 15f), ("close", -1.6f, -.6f, 2.6f) }) { At(3, centre + new Vector3(x, 0, z), away); Shoot(name); }
            bool running = false; var from = new Vector3(0, 0, -2); var to = new Vector3(1.55f, 0, -.35f);
            for (int i = 0; i < frames; i++) { float u = Mathf.Clamp01((i - 40) / 40f); bool run = u > 0 && u < 1; if (run != running) { running = run; body.Actor.Play(run ? "run" : "idle", true); body.Actor.SetFacingLeft(false); } body.Actor.Tick(1 / 20f); At(i / 20f, centre + Vector3.Lerp(from, to, u), 6.5f); Shoot("walk/" + i.ToString("D3")); }
        }
        finally
        {
            RenderTexture.active = active; foreach (var t in pictures.Values) Object.DestroyImmediate(t); made.Reverse(); foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); PNInkBake.Release(); PNVisualRuntime.Release(); PNVisualPacks.Clear();
        }
        return "drawn";
    }
}
#endif
