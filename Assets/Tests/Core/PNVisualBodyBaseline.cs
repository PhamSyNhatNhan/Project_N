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

// EN: Every puppet character drawn THROUGH PNVisualBody, state by state (Docs/Entity3DPlan.md E2): the frames a change of the shared body is compared with (PNInkBaseline.Compare). Driven by Feed with fixed steps, so two runs give
//     the same pictures; health, presence and Buffs are not loaded here (the break is given by BreakTimingSource), their own checks cover them. Also the slanted shadow, the size and the picture of the armour break.
// VI: Mọi nhân vật 2D vẽ qua PNVisualBody ở từng trạng thái, làm mốc so trước và sau khi sửa phần thân dùng chung.
public static class PNVisualBodyBaseline
{
    public static string Run(string directory)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(directory); PNVisualSystem.Prune(); var scene = EditorSceneManager.NewPreviewScene(); var made = new List<UnityEngine.Object>(); var active = RenderTexture.active; int frames = 0, characters = 0;
        var oldCamera = PNVisualStringSystem.CameraOverride; float oldTime = PNVisualStringSystem.FixedTime; var screen = new RenderTexture(360, 420, 24); var image = new Texture2D(360, 420, TextureFormat.RGBA32, false);
        try
        {
            var hub = PNInkBaseline.Hub(); var light = new PNVisualGlowDefinition(EveId.Parse("test:baseline_glow"), null, null, new PNVisualColor(.35f, .75f, 1f, 1f), new PNVisualColor(.7f, .9f, 1f, 1f), tolerance: 1f, amount: .7f, spill: .6f); var cameraNode = new GameObject("body baseline camera"); made.Add(cameraNode); SceneManager.MoveGameObjectToScene(cameraNode, scene);
            var camera = cameraNode.AddComponent<Camera>(); camera.enabled = false; camera.scene = scene; camera.fieldOfView = 12; camera.aspect = 360f / 420; camera.nearClipPlane = .1f; camera.farClipPlane = 60; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.55f, .58f, .66f); camera.targetTexture = screen; camera.transform.rotation = Quaternion.Euler(38, 0, 0);
            cameraNode.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); PNVisualStringSystem.CameraOverride = camera; PNVisualStringSystem.FixedTime = 1;
            var floor = new GameObject("floor") { layer = PNGridWorldHost.GroundLayer }; made.Add(floor); SceneManager.MoveGameObjectToScene(floor, scene); var slab = floor.AddComponent<BoxCollider>(); slab.size = new Vector3(40, .1f, 40); slab.center = Vector3.down * .05f;
            foreach (var character in hub.Characters.Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal))
            {
                var settings = PNBodySettings.Parse(character.Data); if (!settings.Visual.HasValue || !hub.Get<PNVisualAppearanceDefinition>().TryGet(settings.Visual.Value, out _)) continue;
                characters++; var root = new GameObject("baseline " + character.Id.Path); made.Add(root); SceneManager.MoveGameObjectToScene(root, scene); var capsule = root.AddComponent<CapsuleCollider>(); capsule.height = .4f; capsule.radius = .1f; capsule.center = Vector3.up * .2f;
                var body = root.AddComponent<PNVisualBody>(); body.Begin(character, hub); var actor = body.Actor; var facing = actor.GetComponent<PNCameraFacingTarget>(); facing.ViewCamera = camera; var shadow = PNGroundShadow.Ensure(root, settings.Shadow); shadow.BindGround(slab); var size = PNBodyScale.Ensure(root); double scale = 1; size.Source = () => scale;
                bool broken = false; double left = 7; body.BreakTimingSource = () => new PNBuffTimingView(broken, 1, left, false, 1, PNBuffClock.Entity);
                void Step(float seconds, float speed = 0) { for (float t = 0; t < seconds - 1e-4f; t += 1f / 30) { root.transform.position += Vector3.right * speed / 30; size.Tick(1f / 30); body.Feed(1f / 30); actor.Tick(1f / 30); } }
                void Shot(string name)
                {
                    facing.Align(); camera.transform.position = root.transform.position + Vector3.up * (actor.CapsuleHeight * .6f) - camera.transform.forward * (actor.CapsuleHeight * 12f); shadow.SendMessage("LateUpdate", SendMessageOptions.DontRequireReceiver); PNVisualStringSystem.Draw(); PNGroundShadow.DrawSlantedAll(camera); camera.Render();
                    RenderTexture.active = screen; image.ReadPixels(new Rect(0, 0, 360, 420), 0, 0, false); image.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(directory, character.Id.Path + "_" + name + ".png"), image.EncodeToPNG()); frames++;
                }
                Step(.5f); Shot("idle"); Step(.4f, .5f); Shot("walk"); Step(.4f, -2f); Shot("run_left"); Step(.4f); actor.Play("hurt", true); Step(.1f); Shot("hurt"); Step(.6f);
                if (body.PlayActionAt("walk", .3, 1, true)) { body.FaceAction(Vector3.right); Step(.05f); Shot("driven"); } body.EndAction(); Step(.3f);
                actor.SetFlash(.6f); Step(.05f); Shot("flash"); actor.SetFlash(0); actor.SetDissolve(.45f); Step(.05f); Shot("dissolve"); actor.SetDissolve(0);
                int glow = body.AddGlow(light, null); Step(.3f); Shot("glow"); body.RemoveGlow(glow, true); body.SetLift(Vector3.up * .15f); Step(.05f); Shot("lift"); body.SetLift(Vector3.zero);
                broken = true; Step(.8f); Shot("broken"); left = .3; Step(.05f); Shot("lowering"); broken = false; Step(.4f); Shot("recover"); Step(1.2f); scale = 1.5; Step(.8f); Shot("large"); scale = 1; Step(.6f);
                using (var capture = PNVisualReflectionCapture.Capture(actor, camera)) if (capture != null) { RenderTexture.active = capture.Texture; var c = new Texture2D(capture.Texture.width, capture.Texture.height, TextureFormat.RGBA32, false); c.ReadPixels(new Rect(0, 0, c.width, c.height), 0, 0); c.Apply(); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(directory, character.Id.Path + "_capture.png"), c.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(c); frames++; }
                body.Clear(); UnityEngine.Object.DestroyImmediate(root);
            }
            return characters + " characters, " + frames + " frames";
        }
        finally
        {
            PNVisualStringSystem.CameraOverride = oldCamera; PNVisualStringSystem.FixedTime = oldTime; RenderTexture.active = active; foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); screen.Release(); UnityEngine.Object.DestroyImmediate(screen); UnityEngine.Object.DestroyImmediate(image); EditorSceneManager.ClosePreviewScene(scene); PNVisualSystem.Prune(); PNVisualRuntime.Release();
        }
    }
}
#endif
