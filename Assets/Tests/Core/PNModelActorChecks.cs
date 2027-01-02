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

// EN: Edit Mode checks and pictures of a 3D body (Docs/Entity3DPlan.md E1): Orlo beside the real Gura, seen from the game's angle. `frames` > 0 also writes an animated walk round her.
// VI: Kiểm và chụp thân 3D ở Edit Mode: Orlo cạnh Gura, đúng góc máy quay của game.
public static class PNModelActorChecks
{
    public static string Run(string output = null, int frames = 0, bool pale = false)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        int passed = 0; void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("FAILED: " + what); passed++; }
        var made = new List<Object>(); var active = RenderTexture.active; var scene = EditorSceneManager.NewPreviewScene(); string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
        try
        {
            T Keep<T>(T o) where T : Object { made.Add(o); return o; } GameObject Put(string name) { var g = Keep(new GameObject(name)); SceneManager.MoveGameObjectToScene(g, scene); return g; }
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray(); var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            var cam = Put("camera").AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.fieldOfView = 38; cam.nearClipPlane = .1f; cam.farClipPlane = 200; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = pale ? new Color(.80f, .82f, .86f) : new Color(.20f, .22f, .38f); cam.gameObject.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); cam.transform.rotation = Quaternion.Euler(38, 0, 0);
            var screen = Keep(new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 }); cam.targetTexture = screen; var shot = Keep(new Texture2D(1280, 720, TextureFormat.RGB24, false)); void Aim(Vector3 at, float far) => cam.transform.position = at - cam.transform.forward * far;
            var go = Keep(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"))); go.SetActive(false); SceneManager.MoveGameObjectToScene(go, scene); foreach (var b in go.GetComponents<MonoBehaviour>()) b.enabled = false; foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false; go.SetActive(true);
            var puppet = go.GetComponent<PNVisualBody>(); puppet.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); puppet.Actor.HideStrings(); puppet.Actor.Play("idle", true); puppet.Actor.Tick(.2f); var capsule = go.GetComponent<CapsuleCollider>(); go.transform.position = -Vector3.up * (capsule.center.y - capsule.height * .5f); var facing = puppet.Actor.GetComponent<PNCameraFacingTarget>(); facing.ViewCamera = cam; Aim(Vector3.up * .3f, 3.1f); facing.Align();

            var orlo = hub.Get<PNVisualModelDefinition>().Get(EveId.Parse("project_n:orlo")); PNModelActor Body(PNVisualModelDefinition d) { var a = Put(d.Id.ToString()).AddComponent<PNModelActor>(); a.ViewCamera = cam; a.Bind(d, hub); a.Align(); return a; }
            var body = Body(orlo); var mesh = body.Renderer.sharedMesh; Check(!body.Broken && mesh.subMeshCount == 2 && body.Renderer.sharedMaterials.Length == 2, "four flat paints are one piece, and one more for the shadow"); Check(mesh.bindposes.Length == 7 && body.Renderer.bones.Length == 7, "seven bones");
            foreach (var name in new[] { "PNVisualModel", "PNVisualModelShade", "PNVisualWorn" }) { var shader = Resources.Load<Shader>(name); cam.Render(); Check(shader != null && !ShaderUtil.ShaderHasError(shader), name + " compiles" + string.Join("; ", ShaderUtil.GetShaderMessages(shader).Select(m => " " + m.message + " line " + m.line))); }
            Check(Resources.Load<Shader>("PNVisualModel").passCount == 3 && Enumerable.Range(0, 3).Select(i => Resources.Load<Shader>("PNVisualModel").FindPassTagValue(i, new UnityEngine.Rendering.ShaderTagId("LightMode")).name).Intersect(new[] { "UniversalForward", "Universal2D" }).Count() == 2, "it is drawn by both renderers");
            // the card's skinning and the plain C# one agree: the baked mesh in a pose against PNBodyModel.Posed
            body.Play("greet", true); body.DriveAction(.45, 1.5); body.Tick(.5f); body.Tick(.5f); body.Align(); var baked = Keep(new Mesh()); body.Renderer.BakeMesh(baked, true); var model = PNBodyModels.Of(hub, orlo); var want = model.Model.Posed(body.Animator.Pose); var got = baked.vertices; float worst = 0; for (int i = 0; i < got.Length; i++) worst = Mathf.Max(worst, (got[i] - new Vector3(want[i * 3], want[i * 3 + 1], want[i * 3 + 2])).magnitude); Check(worst < 1e-3f, "Unity's skinning and ours agree (" + worst + ")");
            Check(body.TryGetSocketWorld("head_top", out var head) && head.y > .2f && !body.TryGetSocketWorld("tail", out _), "the top of the head is a place on it (" + head + ")"); body.ReleaseAction(); body.Play("idle", true); for (int i = 0; i < 30; i++) body.Tick(1f / 30);
            var other = Body(orlo); Check(other.Renderer.sharedMesh == mesh && other.Renderer.sharedMaterials[0] != body.Renderer.sharedMaterials[0], "two bodies share the mesh, each has its own foot"); Object.DestroyImmediate(other.gameObject); Check(mesh != null && body.Renderer.sharedMaterials[0] != null, "one goes, the other stays");
            body.Face(Vector3.right, true); body.Tick(0); Check(Vector3.Dot(body.transform.GetChild(0).forward, Vector3.left) > .95f, "it looks where it is told"); body.Face(Vector3.left); body.Tick(1f / 60); Check(Vector3.Dot(body.transform.GetChild(0).forward, Vector3.left) > .9f, "and turns there at its own pace");
            long start = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 200; i++) { body.Tick(1f / 60); body.Align(); } long spent = GC.GetAllocatedBytesForCurrentThread() - start; Check(spent < 2048, "no garbage per frame (" + spent + " bytes in 200)");
            bool said = false; void Hear(string text, string stack, LogType type) { if (type == LogType.Error && text.Contains("plain block")) said = true; } Application.logMessageReceived += Hear; try
            { var lost = Body(new PNVisualModelDefinition(EveId.Parse("project_n:test_lost_" + (int)(EditorApplication.timeSinceStartup * 100)), "", PNLookModel.Parse("visual/none.glb", "project_n"), .3f, .3f, .1f, PNInkIds.Puppet, .002f, 1, 500, "", new Dictionary<string, PNVisualModelState> { ["idle"] = new PNVisualModelState("Idle", true, 1, 0, .1f, false) }, null)); Check(lost.Broken && said && lost.Play("idle"), "a model that is not there stands as a block, and it is said"); lost.Tick(1); cam.Render(); Object.DestroyImmediate(lost.gameObject); } finally { Application.logMessageReceived -= Hear; }

            void Pose(Vector3 at, string state, double age, float yaw) { body.transform.position = at; body.Face(Quaternion.Euler(0, yaw, 0) * Vector3.back, true); body.Play(state, true); body.DriveAction(age, 1); body.Tick(0); body.Align(); }
            Color32[] Take(string name) { cam.Render(); RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false); shot.Apply(false); RenderTexture.active = active; if (!string.IsNullOrEmpty(output) && name != null) { Directory.CreateDirectory(output); File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG()); } return shot.GetPixels32(); }
            int Differ(Color32[] a, Color32[] b) { int n = 0; for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b) > 24) n++; return n; }
            // who stands before whom: near her side, a hand's breadth behind and before. Behind, nothing of her changes; before, she is covered.
            body.gameObject.SetActive(false); cam.backgroundColor = Color.black; var alone = Take(null); body.gameObject.SetActive(true); var back = new Color32[0]; foreach (float z in new[] { .06f, -.06f })
            {
                Pose(new Vector3(.03f, 0, z), "idle", .5, 15); var both = Take(null); int hers = 0, kept = 0; for (int i = 0; i < alone.Length; i++) { if (alone[i].r + alone[i].g + alone[i].b < 60) continue; hers++; if (Math.Abs(alone[i].r - both[i].r) + Math.Abs(alone[i].g - both[i].g) + Math.Abs(alone[i].b - both[i].b) < 30) kept++; }
                float share = kept / (float)hers; Check(z > 0 ? share > .97f : share < .85f, (z > 0 ? "behind her it covers nothing of her (" : "before her it covers her (") + share.ToString("0.000") + " kept)");
            }
            cam.backgroundColor = pale ? new Color(.80f, .82f, .86f) : new Color(.20f, .22f, .38f);
            Pose(new Vector3(.45f, 0, 0), "idle", .5, 15); var whole = Take(null); body.SetFade(0); body.Align(); var gone = Take(null); Check(Differ(whole, gone) > 800, "it is on the picture"); body.SetFade(1); body.Align();
            if (!string.IsNullOrEmpty(output))
            {
                Aim(new Vector3(0, .15f, 0), 3.1f); var crowd = new List<PNModelActor> { body }; var spots = new (string state, double age, float yaw)[] { ("idle", .5, 0), ("walk", .1, 70), ("greet", .48, -20), ("doze", .6, 30), ("walk", .5, 180) };
                while (crowd.Count < spots.Length) crowd.Add(Body(orlo)); for (int i = 0; i < spots.Length; i++) { body = crowd[i]; Pose(new Vector3((i - 2) * .42f + (i >= 2 ? .1f : -.1f), 0, i == 2 ? -.12f : .08f), spots[i].state, spots[i].age, spots[i].yaw); } go.transform.position += new Vector3(-.02f, 0, .18f); facing.Align(); Take("states"); Aim(new Vector3(-.2f, .15f, 0), 1.6f); facing.Align(); Take("near"); Aim(new Vector3(0, .15f, 0), 6.5f); Take("game_distance");
                go.transform.position -= new Vector3(-.02f, 0, .18f); facing.Align(); for (int i = 1; i < crowd.Count; i++) Object.DestroyImmediate(crowd[i].gameObject); body = crowd[0]; body.ReleaseAction(); Aim(Vector3.up * .18f, 2.4f); string folder = Path.Combine(output, "walk"); if (frames > 0) Directory.CreateDirectory(folder); body.Play("walk", true); Vector3 was = Vector3.zero; float round = 0;
                for (int i = 0; i < frames; i++)
                {
                    // round her, then a greeting and a doze in front of her
                    float t = i / 24f; if (t < 6.5f) { float a = .9f + 2 * Mathf.PI * t / 6.5f; var at = new Vector3(Mathf.Sin(a) * .50f, 0, -Mathf.Cos(a) * .34f); body.transform.position = at; if (i > 0) body.Face(at - was); was = at; if (i == 0) body.Play("walk", true); } else if (t < 8.2f) { body.Face(Vector3.back); if (body.Animator.State == "walk") body.Play("greet", true); } else if (body.Animator.State == "greet") body.Play("idle"); else if (t > 9.3f && body.Animator.State == "idle") body.Play("doze"); round = t;
                    body.Tick(1f / 24); body.Align(); puppet.Actor.Tick(1f / 24); cam.Render(); RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false); shot.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(folder, i.ToString("000") + ".png"), shot.EncodeToPNG());
                }
            }
            return passed + " checks";
        }
        finally { RenderTexture.active = active; foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); }
    }
}
#endif
