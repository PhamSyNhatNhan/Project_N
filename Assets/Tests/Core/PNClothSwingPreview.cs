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
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Edit Mode: how far spring bones swing while a puppet stands, walks or runs and stops (Visual skill, dynamics). Prints each bone's turn against its parent, spread and fastest change, and draws the walk.
// `PNClothSwingPreview.Run("Enemy/Starreaper/Prefab/Starreaper", "project_n:starreaper", new[]{"hood","hat_tail_a",...}, "run", .9f, output)`; each bone is measured against the one before it.
public static class PNClothSwingPreview
{
    public static string Run(string prefab, string character, string[] chain, string motion, float speed, string output)
    {
        if (Application.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(output); var made = new List<Object>(); var active = RenderTexture.active; var report = new StringBuilder();
        string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root); var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray(); var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            T Keep<T>(T o) where T : Object { made.Add(o); return o; }
            var node = Keep(new GameObject("Cloth camera")); SceneManager.MoveGameObjectToScene(node, scene); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.orthographic = true; cam.orthographicSize = .5f; cam.nearClipPlane = .1f; cam.farClipPlane = 30; cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(.80f, .82f, .86f); node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); var screen = Keep(new RenderTexture(480, 480, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 }); cam.targetTexture = screen; var shot = Keep(new Texture2D(480, 480, TextureFormat.RGB24, false));
            var go = Keep(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/" + prefab + ".prefab"))); go.SetActive(false); SceneManager.MoveGameObjectToScene(go, scene); foreach (var b in go.GetComponents<MonoBehaviour>()) b.enabled = false; foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false; go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse(character)), hub); var actor = body.Actor; actor.HideStrings(); actor.Play("idle", true); var rig = hub.Get<PNVisualRigDefinition>().Get(EveId.Parse(character)).Resolve(id => hub.Get<PNVisualRigDefinition>().Get(id));
            float Angle(string bone) { int o = rig.BoneIndex(bone) * 6; var m = actor.Animator.BoneAffine; return Mathf.Atan2(m[o + 1], m[o]) * Mathf.Rad2Deg; }
            var low = new Dictionary<string, float>(); var high = new Dictionary<string, float>(); var fast = new Dictionary<string, float>(); var last = new Dictionary<string, float>(); string now = "idle"; float x = 0; int picture = 0;
            for (int i = 0; i < 300; i++)                      // 1 s standing, 2.5 s moving, 1.5 s stopping, at 60 a second
            {
                string want = i >= 60 && i < 210 ? motion : "idle"; if (want != now) { now = want; actor.Play(want, true); foreach (var b in chain.Skip(1)) { low.Remove(b); high.Remove(b); fast.Remove(b); } } if (want == motion) x += speed / 60;
                go.transform.position = new Vector3(x, 0, 0); actor.Tick(1f / 60);
                for (int k = 1; k < chain.Length; k++)
                {
                    string b = chain[k]; float a = Mathf.DeltaAngle(Angle(chain[k - 1]), Angle(b)); low[b] = Mathf.Min(low.TryGetValue(b, out var l) ? l : a, a); high[b] = Mathf.Max(high.TryGetValue(b, out var h) ? h : a, a);
                    if (last.TryGetValue(b, out var p)) fast[b] = Mathf.Max(fast.TryGetValue(b, out var f) ? f : 0, Mathf.Abs(a - p) * 60); last[b] = a;
                }
                if (i == 59 || i == 209 || i == 299) report.AppendLine((i == 59 ? "idle" : i == 209 ? motion : "stop") + ": " + string.Join(", ", chain.Skip(1).Select(b => b + " spread " + (high[b] - low[b]).ToString("F1") + " deg, fastest " + fast[b].ToString("F0") + "/s")));
                if (i >= 48 && i % 3 == 0) { cam.transform.position = new Vector3(x, .30f, -6); cam.transform.rotation = Quaternion.identity; var facing = actor.GetComponent<PNCameraFacingTarget>(); if (facing != null) { facing.ViewCamera = cam; facing.Align(); } cam.Render(); RenderTexture.active = screen; shot.ReadPixels(new Rect(0, 0, 480, 480), 0, 0, false); shot.Apply(false); RenderTexture.active = active; File.WriteAllBytes(Path.Combine(output, (picture++).ToString("D3") + ".png"), shot.EncodeToPNG()); }
            }
        }
        finally { RenderTexture.active = active; made.Reverse(); foreach (var o in made) if (o != null) Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); PNInkBake.Release(); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        return report.ToString();
    }
}
#endif
