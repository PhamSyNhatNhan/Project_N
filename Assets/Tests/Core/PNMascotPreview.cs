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

// EN: A draft picture of a 3D mascot that is not in the game: `Run(folder of <name>.glb, output, frames)`, beside Kronii and Orlo. VI: Xem nháp linh vật 3D chưa vào game.
public static class PNMascotPreview
{
    public static string Run(string folder, string output, int frames)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        var made = new List<Object>(); var active = RenderTexture.active; var scene = EditorSceneManager.NewPreviewScene(); string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root); PNVisualPacks.Set("draft", Path.GetFullPath(folder));
        try
        {
            Directory.CreateDirectory(Path.Combine(output, "film")); T Keep<T>(T o) where T : Object { made.Add(o); return o; } GameObject Put(string name) { var g = Keep(new GameObject(name)); SceneManager.MoveGameObjectToScene(g, scene); return g; }
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray(); var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            var cam = Put("camera").AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.fieldOfView = 38; cam.nearClipPlane = .1f; cam.farClipPlane = 200; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.13f, .15f, .30f); cam.gameObject.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); cam.transform.rotation = Quaternion.Euler(38, 0, 0);
            var screen = Keep(new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 }); cam.targetTexture = screen; var shot = Keep(new Texture2D(1280, 720, TextureFormat.RGB24, false)); void Aim(Vector3 at, float far) => cam.transform.position = at - cam.transform.forward * far;
            void Take(string name) { cam.Render(); RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false); shot.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(output, name + ".png"), shot.EncodeToPNG()); }
            PNModelActor Body(PNVisualModelDefinition d) { var a = Put(d.Id.ToString()).AddComponent<PNModelActor>(); a.ViewCamera = cam; a.Bind(d, hub); a.Align(); if (a.Broken) throw new InvalidOperationException("the model cannot be read"); return a; }
            PNVisualModelState S(string clip, bool loop, float stride = 0, float blend = .15f) => new PNVisualModelState(clip, loop, 1, stride, blend, false);
            var boros = new PNVisualModelDefinition(EveId.Parse("project_n:draft_boros_" + (int)(EditorApplication.timeSinceStartup * 10)), "", PNLookModel.Parse("draft:boros.glb", "project_n"), .29f, .26f, .1f, PNInkIds.Puppet, .0026f, .63f, 360, "Body", new Dictionary<string, PNVisualModelState> { ["idle"] = S("Idle", true), ["walk"] = S("Walk", true, .30f), ["greet"] = S("Greet", false), ["doze"] = S("Doze", true, 0, .4f), ["look"] = S("Look", false), ["joy"] = S("Joy", false) }, null);
            var poses = new (string state, double age, float yaw)[] { ("idle", .1, 0), ("idle", .1, 55), ("walk", .1, 75), ("walk", .5, 180), ("greet", .35, 0), ("doze", .3, 20), ("look", .35, 0), ("joy", .5, 0) }; var lengths = new Dictionary<string, double> { ["idle"] = 4.8, ["walk"] = .8, ["greet"] = 1.7, ["doze"] = 3.6, ["look"] = 3.2, ["joy"] = 1.6 }; var crowd = poses.Select(_ => Body(boros)).ToArray();
            for (int i = 0; i < crowd.Length; i++) { var b = crowd[i]; b.transform.position = new Vector3((i % 4 - 1.5f) * .62f, 0, i < 4 ? .36f : -.36f); b.Face(Quaternion.Euler(0, poses[i].yaw, 0) * Vector3.back, true); b.Play(poses[i].state, true); b.DriveAction(poses[i].age * lengths[poses[i].state], lengths[poses[i].state]); b.Tick(.5f); b.Tick(.5f); b.Align(); }
            Aim(new Vector3(0, .1f, 0), 2.5f); Take("states"); crowd[0].transform.position = Vector3.zero; crowd[0].Align(); for (int i = 1; i < crowd.Length; i++) Object.DestroyImmediate(crowd[i].gameObject); Aim(new Vector3(0, .12f, 0), .95f); Take("near"); var body = crowd[0];
            var kronii = Put("Kronii").AddComponent<PNVisualActor>(); kronii.Bind(hub.Get<PNVisualAppearanceDefinition>().Get(EveId.Parse("project_n:kronii")), hub, Vector3.zero); kronii.HideStrings(); kronii.Play("idle", true); kronii.Tick(.2f); var facing = kronii.GetComponent<PNCameraFacingTarget>() ?? null; void Turn() { kronii.transform.rotation = cam.transform.rotation; }
            var orlo = Body(hub.Get<PNVisualModelDefinition>().Get(EveId.Parse("project_n:orlo"))); orlo.transform.position = new Vector3(-.62f, 0, .05f); orlo.Face(new Vector3(.4f, 0, -1), true); orlo.Play("idle", true); orlo.Tick(.1f); orlo.Align(); body.ReleaseAction(); body.transform.position = new Vector3(.5f, 0, -.05f); body.Play("idle", true); body.Tick(.1f); body.Align(); Turn(); Aim(new Vector3(0, .3f, 0), 2.6f); Take("beside"); Aim(new Vector3(0, .3f, 0), 6.5f); Take("game");
            Object.DestroyImmediate(orlo.gameObject); Object.DestroyImmediate(kronii.gameObject); Aim(new Vector3(0, .1f, 0), 1.75f); Vector3 was = Vector3.zero; string now = "";
            for (int i = 0; i < frames; i++)
            {
                float t = i / 24f; string want = t < 2.4f ? "idle" : t < 8 ? "walk" : t < 9.8f ? "greet" : t < 13 ? "look" : t < 14.7f ? "joy" : "doze"; if (want != now) { now = want; body.Play(want, true); }
                if (t < 2.4f) { body.transform.position = was = new Vector3(0, 0, -.2f); body.Face(Vector3.back, i == 0); } else if (t < 8) { float a = (t - 2.4f) / 5.6f * 2 * Mathf.PI; var at = new Vector3(Mathf.Sin(a) * .42f, 0, -.2f * Mathf.Cos(a)); if ((at - was).sqrMagnitude > 1e-8f) body.Face(at - was); body.transform.position = was = at; } else body.Face(Vector3.back);
                body.Tick(1 / 24f); body.Align(); Take("film/" + i.ToString("000"));
            }
            return "drawn";
        }
        finally { RenderTexture.active = active; foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); }
    }
}
#endif
