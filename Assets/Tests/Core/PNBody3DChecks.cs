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

// EN: A fighting entity whose body is in 3D (Docs/Entity3DPlan.md E2), through everything the bodies share: PNVisualBody, size, ground shadow, glow, ink, crown, armour break, aim. The test monster is Starkeeper's prefab with Orlo's model.
//     `output` also writes each picture.
// VI: Quái thử có thân 3D đi qua mọi phần dùng chung của thân: trạng thái, cỡ, bóng, sáng, mực, vương miện, vỡ giáp, hướng nhìn.
public static class PNBody3DChecks
{
    public static string Run(string output = null)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required."); int passed = 0;
        void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("FAILED: " + what); passed++; }
        var scene = EditorSceneManager.NewPreviewScene(); var made = new List<Object>(); var active = RenderTexture.active; string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root); int captures = PNVisualReflectionCapture.ActiveCount; PNVisualBody body = null;
        try
        {
            T Keep<T>(T o) where T : Object { made.Add(o); return o; } GameObject Put(string name) { var g = Keep(new GameObject(name)); SceneManager.MoveGameObjectToScene(g, scene); return g; }
            EveRegistryHub Build() => new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray(), null, EveGameRuntime.TestContentOn);
            var hub = Build(); var id = EveId.Parse("project_n:test_orlo_keeper"); var character = hub.Characters.Get(id);
            var cam = Put("camera").AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.fieldOfView = 12; cam.nearClipPlane = .1f; cam.farClipPlane = 60; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.55f, .58f, .66f); cam.transform.rotation = Quaternion.Euler(38, 0, 0); cam.gameObject.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            var screen = Keep(new RenderTexture(360, 420, 24)); cam.targetTexture = screen; cam.aspect = 360f / 420; var shot = Keep(new Texture2D(360, 420, TextureFormat.RGBA32, false));
            var floor = Put("floor"); floor.layer = PNGridWorldHost.GroundLayer; var slab = floor.AddComponent<BoxCollider>(); slab.size = new Vector3(40, .1f, 40); slab.center = Vector3.down * .05f;
            var node = Keep(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starkeeper/Prefab/Starkeeper.prefab"))); node.SetActive(false); SceneManager.MoveGameObjectToScene(node, scene); foreach (var b in node.GetComponents<MonoBehaviour>()) b.enabled = false; foreach (var r in node.GetComponentsInChildren<MeshRenderer>(true)) r.enabled = false; node.SetActive(true); node.transform.position = Vector3.zero;
            body = node.GetComponent<PNVisualBody>(); if (body == null) body = node.AddComponent<PNVisualBody>(); Check(body.Begin(character, hub) && body.Active && body.Actor == null && body.Picture is PNModelActor, "a character whose body.visual is a 3D body gets one, and no puppet");
            var model = (PNModelActor)body.Picture; model.ViewCamera = cam; var capsule = node.GetComponent<CapsuleCollider>(); Check(Mathf.Abs(capsule.height - .55f) < .2f, "its capsule is the model's (" + capsule.height + ")"); float feet = capsule.bounds.min.y; node.transform.position = -Vector3.up * feet; var home = node.transform.position;
            var shadow = PNGroundShadow.Ensure(node, PNBodySettings.Parse(character.Data).Shadow); shadow.BindGround(slab); var size = PNBodyScale.Ensure(node); double scale = 1; size.Source = () => scale;
            bool broken = false; double left = 7; body.BreakTimingSource = () => new PNBuffTimingView(broken, 1, left, false, 1, PNBuffClock.Entity);
            void Step(float seconds, Vector3 speed = default) { for (float t = 0; t < seconds - 1e-4f; t += 1f / 30) { node.transform.position += speed / 30; size.Tick(1f / 30); body.Feed(1f / 30); model.Tick(1f / 30); } }
            Color32[] Shot(string name)
            {
                cam.transform.position = node.transform.position - home + Vector3.up * .33f - cam.transform.forward * 6.6f; shadow.SendMessage("LateUpdate", SendMessageOptions.DontRequireReceiver); PNGroundShadow.DrawSlantedAll(cam); model.Align(); RenderTexture.active = screen; GL.Clear(true, true, Color.clear); cam.Render();      // the stencil that keeps one shadow per pixel is not cleared by the camera on a texture of its own
                RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 360, 420), 0, 0, false); shot.Apply(false); RenderTexture.active = active; if (output != null) { Directory.CreateDirectory(output); File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG()); } return shot.GetPixels32();
            }
            int Differ(Color32[] a, Color32[] b) { int n = 0; for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b) > 24) n++; return n; }
            int Colourful(Color32[] a) => a.Count(c => Math.Max(c.r, Math.Max(c.g, c.b)) - Math.Min(c.r, Math.Min(c.g, c.b)) > 40);
            Step(1.5f);
            var idle = Shot("idle"); Check(model.Animator.State == "idle", "it stands"); model.SetFade(0); var empty = Shot("empty"); model.SetFade(1); int drawn = Differ(idle, empty); Check(drawn > 6000, "it is on the picture (" + drawn + " points)");
            Step(.5f, Vector3.right * .6f); Shot("walk"); Check(model.Animator.State == "walk" && Vector3.Dot(model.transform.GetChild(0).forward, Vector3.left) > .9f, "moving it walks and looks there"); Step(.5f, Vector3.forward * -2f); Shot("run"); Check(model.Animator.State == "walk" || model.Animator.State == "run", "running is the walk, faster"); Check(Vector3.Dot(model.transform.GetChild(0).forward, Vector3.forward) > .9f, "and it turns toward the camera");
            Step(.6f); Check(model.Animator.State == "idle", "and stands again (" + model.Animator.State + ")"); body.FaceAction(Vector3.right); Step(.5f); Check(Vector3.Dot(model.transform.GetChild(0).forward, Vector3.left) > .95f, "an action turns it to its aim"); node.transform.position = home; Step(1f); body.FaceAction(Vector3.back); Step(1f); idle = Shot("idle"); model.SetFade(0); Step(.1f); empty = Shot("empty"); model.SetFade(1);
            model.Play("hurt", true); Step(.1f); Shot("hurt"); Check(model.Animator.State == "hurt", "a blow shows"); model.Play("walk"); Check(model.Animator.State == "hurt", "what the body does then waits for the blow to end"); Step(1f); Check(model.Animator.State == "walk" || model.Animator.State == "idle", "and comes back after it (" + model.Animator.State + ")"); model.Play("idle"); Step(.5f);
            Check(body.PlayActionAt("walk", .3, 1, true) && model.IsDriven, "an action drives it by its age"); body.EndAction(); Step(.3f); Check(!model.IsDriven, "and lets it go");
            // the effects, each against the plain picture
            model.SetFlash(1); var flash = Shot("flash"); Check(Colourful(flash) < 40 && Differ(flash, empty) > 4000, "a full flash leaves no colour (" + Colourful(flash) + ")"); model.SetFlash(0); model.SetGrey(1); var grey = Shot("grey"); Check(Colourful(grey) < 40 && Colourful(idle) > 800, "grey takes the colour (" + Colourful(idle) + " to " + Colourful(grey) + ")"); model.SetGrey(0);
            int Upper(Color32[] a) { int n = 0; for (int y = 230; y < 420; y++) for (int x = 0; x < 360; x++) { int i = y * 360 + x; if (Math.Abs(a[i].r - empty[i].r) + Math.Abs(a[i].g - empty[i].g) + Math.Abs(a[i].b - empty[i].b) > 24) n++; } return n; }
            model.SetDissolve(.45f); var half = Shot("dissolve"); int whole = Differ(idle, empty), rest = Differ(half, empty); Check(rest < whole * .9f && rest > whole * .2f && Upper(half) / (float)Mathf.Max(1, Upper(idle)) < rest / (float)whole, "it comes apart from the top (" + rest + " of " + whole + ", upper " + Upper(half) + " of " + Upper(idle) + ")"); model.SetDissolve(1); Check(Differ(Shot("gone"), empty) < 30, "and is gone, shadow too"); model.SetDissolve(0);
            PNVisualGlowDefinition Light(string[] parts) => new PNVisualGlowDefinition(EveId.Parse("test:body3d_glow"), parts, null, new PNVisualColor(.2f, .5f, 1f, 1f), new PNVisualColor(.6f, .85f, 1f, 1f), tolerance: 1f, amount: 1f, spill: .6f);
            int glow = body.AddGlow(Light(null), null); Step(.1f); var all = Shot("glow"); body.RemoveGlow(glow, true); Step(.1f); var plain = Shot("idle"); string first = PNBodyModels.Of(hub, model.Definition).Model.Mesh.Materials[0].Name; glow = body.AddGlow(Light(new[] { first }), null); Step(.1f); var part = Shot("glow_part"); int a1 = Differ(all, plain), p1 = Differ(part, plain); Check(a1 > 4000 && p1 > 100 && p1 < a1 * .95f, "a glow covers the body, or one material of it by name (" + first + ": " + p1 + " of " + a1 + ")"); body.RemoveGlow(glow, true); Check(model.GlowCount == 0, "and is let go"); Step(.1f);
            var inks = EveId.Parse("project_n:ink.placeable_large"); model.SetInk(inks); var other = Shot("ink"); model.SetInk(default); var mine = Shot("idle"); Check(Differ(other, mine) > 300 && Differ(mine, plain) < 1500, "another ink shows at once and its own comes back");
            // size, feet and shadow
            float Top() { model.TryGetSocketWorld("head_top", out var h); return h.y; } float top = Top(); scale = 1.5; Step(1f); Shot("large"); Check(Mathf.Abs(model.transform.lossyScale.y - 1.5f) < .02f && Top() > top * 1.35f, "the size of the entity is its size (" + model.transform.lossyScale.y + ", top " + top + " to " + Top() + ")"); Check(Mathf.Abs(model.transform.position.y) < .03f, "on the same feet (" + model.transform.position.y + ")"); scale = 1; Step(1f);
            body.SetLift(Vector3.up * .3f); Step(.05f); Shot("lift"); Check(Mathf.Abs(model.transform.position.y - .3f) < .03f && Mathf.Abs(model.GroundY) < .03f, "lifted, its shadow stays on the ground (" + model.transform.position.y + ", " + model.GroundY + ")"); body.SetLift(Vector3.zero); Step(.05f);
            // armour
            broken = true; Step(.8f); Shot("broken"); Check(body.LoricaBroken && model.Animator.State == "stun" && model.Grey > 0f, "broken armour stuns and greys it"); left = .2; Step(.1f); broken = false; Step(1f); Check(!body.LoricaBroken && model.Animator.State == "idle" && model.Grey < .01f, "and it recovers without strings (" + model.Animator.State + ", grey " + model.Grey + ")");
            using (var capture = model.Reflect(cam))
            {
                Check(capture != null && capture.Size.y > .2f && capture.Size.y < 1f, "its mirror image is its own size"); var c = Keep(new Texture2D(capture.Texture.width, capture.Texture.height, TextureFormat.RGBA32, false)); RenderTexture.active = capture.Texture; c.ReadPixels(new Rect(0, 0, c.width, c.height), 0, 0); c.Apply(); RenderTexture.active = active; var px = c.GetPixels32(); if (output != null) File.WriteAllBytes(Path.Combine(output, "capture.png"), c.EncodeToPNG());
                Check(px.Count(x => x.a > 200) > px.Length * .15f && px.Count(x => x.a == 0) > px.Length * .05f && px.Count(x => x.a > 200 && x.r + x.g + x.b > 100) > px.Length * .3f, "with the body on it and nothing round it");
            }
            Check(PNVisualReflectionCapture.ActiveCount == captures, "and it is given back"); PNLoricaShatter.PlayRig(scene, body.Picture, null, cam); var glass = scene.GetRootGameObjects().SingleOrDefault(x => x.name == "Lorica shatter"); Check(glass != null, "the armour break plays for it"); Object.DestroyImmediate(glass); Check(PNVisualReflectionCapture.ActiveCount == captures, "and cleans up");
            // the crown finds its head
            var scope = new PNBuffResourceScope(); var sidus = hub.Buffs().Get(EveId.Parse("project_n:sidus_star")); PNHeraldArt.PreviewCamera = cam; try
            {
                var crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(node.GetComponent<PNStat>(), sidus, scope)); crown.Update(new[] { new PNBuffWireState(7, 1, sidus.Id, sidus.Id, default, null, false, default, PNBuffClock.Game, 2, 10, 1, 15) }, 10.5); crown.Advance(10.5); Shot("crown"); crown.View.Align(); Check(crown.View.TryFreeze(out var pose), "the crown draws");
                model.TryGetSocketWorld("head_top", out var head); Check(Vector3.Distance(pose.Center, head + Vector3.up * PNSidusCrownTimeline.Height(pose.Time)) < 1e-3f, "over the head of the 3D body"); Shot("crown"); crown.Dispose();
            }
            finally { scope.Dispose(); PNHeraldArt.PreviewCamera = null; }
            body.Clear(); Check(!body.Active && body.Picture == null && node.GetComponentInChildren<PNModelActor>() == null, "cleared, nothing is left"); Check(body.Begin(character, hub) && body.Active, "and it can begin again"); body.Clear();
            return passed + " checks";
        }
        finally { if (body != null) body.Clear(); RenderTexture.active = active; foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); }
    }
}
#endif
