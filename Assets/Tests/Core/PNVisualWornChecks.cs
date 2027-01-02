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

// Edit Mode: the solid things a puppet wears (PNVisualWornView), on Kronii out of the game's own content: what is built, where it hangs, that it turns with her, hides with her and leaves nothing behind. With an `output` folder it also draws her
// standing, running and turning. `PNVisualWornChecks.Run(output, frames, pale)`; the open scene is not touched.
public static class PNVisualWornChecks
{
    public static string Run(string output = null, int frames = 0, bool pale = false)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        int passed = 0; void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("FAILED: " + what); passed++; }
        var made = new List<Object>(); var active = RenderTexture.active; string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root); var scene = EditorSceneManager.NewPreviewScene(); int before = PNVisualWornView.SharedCount;
        try
        {
            var hub = PNInkBaseline.Hub(); T Keep<T>(T o) where T : Object { made.Add(o); return o; } GameObject Put(string name) { var g = Keep(new GameObject(name)); SceneManager.MoveGameObjectToScene(g, scene); return g; }
            var cam = Put("camera").AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.nearClipPlane = .1f; cam.farClipPlane = 60; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = pale ? new Color(.80f, .82f, .86f) : new Color(.075f, .085f, .17f); cam.gameObject.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); cam.transform.rotation = Quaternion.Euler(38, 0, 0);
            var look = hub.Get<PNVisualAppearanceDefinition>().Get(EveId.Parse("project_n:kronii")); var puppet = Put("Kronii"); var actor = puppet.AddComponent<PNVisualActor>(); actor.Bind(look, hub, Vector3.zero); actor.HideStrings(); actor.Play("idle", true);
            Check(actor.Worn.Count == 1 && actor.Worn[0].Definition.Id.ToString() == "project_n:kronii_clock", "she wears her clock"); var clock = actor.Worn[0].Root; var parts = clock.GetComponentsInChildren<MeshRenderer>();
            Check(parts.Length == 4 && parts.All(r => r.sharedMaterial.shader.name == "PN/VisualWorn" && r.sharedMaterial.renderQueue < 3000) && parts.All(r => r.sharedMaterial == parts[0].sharedMaterial), "four turning groups in one material, drawn before the puppets");
            float x = 0; bool left = false; string now = "idle"; void Step(float dt, string motion, bool faceLeft, float speed) { if (motion != now) { now = motion; actor.Play(motion, true); } if (left != faceLeft) { left = faceLeft; actor.SetFacingLeft(left); } x += speed * dt; puppet.transform.SetPositionAndRotation(new Vector3(x, 0, 0), cam.transform.rotation); actor.Tick(dt); }
            for (int i = 0; i < 60; i++) Step(1f / 60, "idle", false, 0);
            actor.TryGetSocketLocal("head_top", out var head); var at = clock.localPosition; Check(at.z > .25f && at.x < head.x && at.y > head.y, "it hangs behind her head, over her back (" + at + ")");
            var hand = parts.Last().transform; var was = hand.localRotation; Step(.5f, "idle", false, 0); Check(Mathf.Abs(Quaternion.Angle(was, hand.localRotation) - 14) < .5f, "the thin hand turns 28 degrees a second"); was = hand.localRotation; Step(0, "idle", false, 0); Check(Quaternion.Angle(was, hand.localRotation) < .01f, "and stands while time stands");
            for (int i = 0; i < 60; i++) Step(1f / 60, "idle", true, 0); actor.TryGetSocketLocal("head_top", out head); Check(clock.localPosition.x > head.x, "facing left it is on the other side"); for (int i = 0; i < 60; i++) Step(1f / 60, "idle", false, 0);
            actor.SetFade(.5f); Step(.01f, "idle", false, 0); Check(parts.All(r => r.enabled && r.HasPropertyBlock()), "it thins out with her"); actor.SetFade(0); Step(.01f, "idle", false, 0); Check(parts.All(r => !r.enabled), "it is gone with her"); actor.SetFade(1); Step(.01f, "idle", false, 0); Check(parts.All(r => r.enabled && !r.HasPropertyBlock()), "and comes back whole");
            var second = Put("another"); var other = second.AddComponent<PNVisualActor>(); other.Bind(look, hub, Vector3.zero); Check(PNVisualWornView.SharedCount == before + 1 && other.Worn[0].Root.GetComponentInChildren<MeshFilter>().sharedMesh == parts[0].GetComponent<MeshFilter>().sharedMesh, "two wearers share the meshes"); Object.DestroyImmediate(second); Check(parts[0].GetComponent<MeshFilter>().sharedMesh != null, "one of them leaving keeps them for the other");
            cam.Render(); Check(!UnityEditor.ShaderUtil.ShaderHasError(parts[0].sharedMaterial.shader), "the shader compiles");
            long start = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 200; i++) actor.Worn[0].Advance(1f / 60, true); long spent = GC.GetAllocatedBytesForCurrentThread() - start; Check(spent < 1024, "no garbage per frame (" + spent + " bytes in 200)");
            if (!string.IsNullOrEmpty(output))
            {
                Directory.CreateDirectory(output); var screen = Keep(new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 }); cam.targetTexture = screen; var shot = Keep(new Texture2D(800, 800, TextureFormat.RGB24, false));
                void Shoot(string name, float fov) { cam.fieldOfView = fov; cam.transform.position = new Vector3(x, .54f, 0) - cam.transform.forward * 6.5f; cam.Render(); RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 800, 800), 0, 0, false); shot.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG()); }
                for (int i = 0; i < 30; i++) Step(1f / 30, "idle", false, 0); Shoot("close", 11); Shoot("game", 22); actor.SetFade(.5f); Step(.01f, "idle", false, 0); Shoot("half", 11); actor.SetFade(1); Step(.01f, "idle", false, 0);
                // as large as in the game at 720p, 1080p and 4K, without smoothing: a thin ring must not break into dots
                foreach (int side in new[] { 200, 300, 600 })
                {
                    var low = Keep(new RenderTexture(side, side, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)); var seen = Keep(new Texture2D(side, side, TextureFormat.RGB24, false)); cam.targetTexture = low; cam.fieldOfView = 15.8f; cam.transform.position = new Vector3(x, .54f, 0) - cam.transform.forward * 6.5f; cam.Render();
                    RenderTexture.active = low; seen.ReadPixels(new Rect(0, 0, side, side), 0, 0, false); seen.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(output, "far" + side + ".png"), seen.EncodeToPNG());
                }
                cam.targetTexture = screen;
                for (int i = 0; i < frames; i++) { int q = i % 120; for (int k = 0; k < 3; k++) Step(1f / 60, q >= 30 && q < 54 || q >= 84 && q < 108 ? "run" : "idle", q >= 76, q >= 30 && q < 54 ? 1.2f : q >= 84 && q < 108 ? -1.2f : 0); Shoot(i.ToString("000"), 12); }
            }
            Object.DestroyImmediate(puppet); Check(PNVisualWornView.SharedCount == before && parts.All(r => r == null), "nothing is left after her");
        }
        finally { RenderTexture.active = active; made.Reverse(); foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); PNInkBake.Release(); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        return passed + " checks";
    }
}
#endif
