#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// EN: Edit Mode preview of the Herald's Sidus effects with the GAME code (PNHeraldPresentation for the cast, PNSidusCrownPresenter / PNSidusCrownEnding for the
//     crown on two targets), in a throw-away preview scene with the real Herald, Starchanter and Starkeeper puppets, sampled by age. Each target gets the crown when
//     the spreading wall reaches it; the Buff is shortened to `buffSeconds` so the warning and the shatter fit. Frames go to <folder>/{wide,close,head}/NNN.png.
//     Nothing is saved; PNHeraldArt.PreviewCamera/PreviewScene are reset at the end.
// VI: Xem trước hiệu ứng Sidus của Herald bằng mã game thật, trong scene xem trước, theo tuổi.
public static class PNHeraldFxPreview
{
    public static string Render(string folder, int fps = 30, float until = 6f, float buffSeconds = 4f, bool dispel = false)
    {
        if (Application.isPlaying) throw new InvalidOperationException("Edit Mode only.");
        var views = new[] { "wide", "close", "head" };
        foreach (var sub in views) { var d = Path.Combine(folder, sub); Directory.CreateDirectory(d); foreach (var old in Directory.GetFiles(d, "*.png")) File.Delete(old); }
        Scene scene = EditorSceneManager.NewPreviewScene();
        var targets = new List<RenderTexture>(); var materials = new List<Material>(); Texture2D picture = null;
        var presenters = new List<PNBuffResourceScope>(); var endings = new List<PNSidusCrownEnding>(); PNHeraldPresentation presentation = null;
        PNHeraldArt.PreviewScene = scene;
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            var sidus = hub.Buffs().Get(EveId.Parse("project_n:sidus_star"));
            if (sidus.PresenterId != PNSidusCrownContent.Id) throw new Exception("sidus_star does not name the crown: " + sidus.PresenterId);

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane); SceneManager.MoveGameObjectToScene(floor, scene); Object.DestroyImmediate(floor.GetComponent<Collider>());
            floor.transform.localScale = new Vector3(3f, 1f, 3f);
            var floorMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; floorMaterial.SetColor("_BaseColor", new Color(.63f, .58f, .73f)); materials.Add(floorMaterial);
            floor.GetComponent<MeshRenderer>().sharedMaterial = floorMaterial;
            Camera MakeCamera(string name, Vector3 position, Vector3 look, float fov, int w, int h)
            {
                var node = new GameObject(name); SceneManager.MoveGameObjectToScene(node, scene);
                var c = node.AddComponent<Camera>(); c.enabled = false; c.scene = scene; c.fieldOfView = fov; c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = new Color(.63f, .58f, .73f);
                node.transform.position = position; node.transform.LookAt(look); node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
                var rt = new RenderTexture(w, h, 24); rt.Create(); c.targetTexture = rt; targets.Add(rt); return c;
            }
            var focus = new Vector3(.3f, 0f, .9f);
            var wide = MakeCamera("wide", focus + new Vector3(0f, 4.14f, -5.12f), focus, 29f, 960, 540);
            var closeFocus = new Vector3(.2f, .5f, .2f);
            var close = MakeCamera("close", closeFocus + new Vector3(0f, 1.3f, -2.2f), closeFocus, 36f, 960, 540);
            var headFocus = new Vector3(2.1f, .62f, 1.1f);
            var head = MakeCamera("head", headFocus + new Vector3(0f, .95f, -1.75f), headFocus, 32f, 720, 540);
            var cameras = new[] { wide, close, head };

            GameObject Puppet(string prefabPath, string id, Vector3 position, out PNVisualActor actor)
            {
                var node = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)); node.SetActive(false); SceneManager.MoveGameObjectToScene(node, scene);
                foreach (var b in node.GetComponents<MonoBehaviour>()) b.enabled = false;
                node.transform.position = position; node.SetActive(true);
                var body = node.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse(id)), hub); actor = body.Actor;
                actor.HideStrings(); return node;
            }
            var herald = Puppet("Assets/Game/Entity/Enemy/Starherald/Prefab/Starherald.prefab", "project_n:starherald", Vector3.zero, out var heraldActor);
            var chanter = Puppet("Assets/Game/Entity/Enemy/Starchanter/Prefab/Starchanter.prefab", "project_n:starchanter", new Vector3(2.1f, 0f, 1.1f), out var chanterActor);
            var keeper = Puppet("Assets/Game/Entity/Enemy/Starkeeper/Prefab/Starkeeper.prefab", "project_n:starkeeper", new Vector3(-1.5f, 0f, 1.9f), out var keeperActor);
            chanterActor.Play("idle", true); keeperActor.Play("idle", true);
            var actors = new[] { heraldActor, chanterActor, keeperActor }; var recipients = new[] { chanter, keeper };
            presentation = herald.GetComponent<PNHeraldPresentation>(); presentation.enabled = true;
            var heraldBody = herald.GetComponent<PNVisualBody>();
            var action = (JObject)JObject.Parse(File.ReadAllText(Path.Combine(root, "characters", "StarheraldCharacter.json"))).Descendants().OfType<JObject>().First(x => (string)x["id"] == "project_n:herald_sidus_action")["perform"];
            float windup = action["windup"].Value<float>(), release = action["release"].Value<float>(), recovery = action["recovery"].Value<float>(), radius = action["radius"].Value<float>(), total = windup + release + recovery;

            var presenters2 = new PNSidusCrownPresenter[recipients.Length]; var receive = new float[recipients.Length]; var ended = new bool[recipients.Length]; var scopes = new PNBuffResourceScope[recipients.Length];
            for (int k = 0; k < recipients.Length; k++)
            {
                var flat = recipients[k].transform.position; flat.y = 0; float d = flat.magnitude, t = windup;
                presentation.Cast(0, windup, release, recovery, radius);   // RingRadius needs the cast's numbers
                while (presentation.RingRadius(t) < d && t < windup + PNHeraldPresentation.RingSeconds) t += .002f; receive[k] = t;
            }
            int frames = Mathf.CeilToInt(until * fps) + 1; float previous = 0f; bool castEnded = false;
            for (int frame = 0; frame < frames; frame++)
            {
                float age = frame / (float)fps, dt = age - previous; previous = age;
                if (age < total) { heraldBody.PlayActionAt("cast", age, total, true); presentation.Cast(age, windup, release, recovery, radius); }
                else if (!castEnded) { castEnded = true; heraldBody.EndAction(); presentation.EndCast(true); presentation.AdvanceTail(age - total); }
                else presentation.AdvanceTail(dt);
                foreach (var a in actors) a.Tick(dt);
                for (int k = 0; k < recipients.Length; k++)
                {
                    float buffAge = age - receive[k];
                    if (presenters2[k] == null && buffAge >= 0 && !ended[k])
                    {
                        var scope = new PNBuffResourceScope(); presenters.Add(scope); scopes[k] = scope;
                        presenters2[k] = new PNSidusCrownPresenter(new PNBuffPresenterContext(recipients[k].GetComponent<PNStat>(), sidus, scope));
                    }
                    if (presenters2[k] == null) continue;
                    double now = age;
                    var state = new PNBuffWireState(100 + k, 1, sidus.Id, sidus.Id, default, null, false, default, PNBuffClock.Game, 0, receive[k], 1, buffSeconds);
                    presenters2[k].Update(new[] { state }, now); presenters2[k].Advance(now);
                    bool over = buffAge >= buffSeconds || dispel && buffAge >= buffSeconds * .5f;
                    if (over)
                    {
                        var end = dispel ? PNSidusCrownEnd.Shatter : PNSidusCrownTimeline.EndFor(PNBuffEndReason.Expired);
                        foreach (var c in cameras) { PNHeraldArt.PreviewCamera = c; presenters2[k].View.Align(); }
                        if (presenters2[k].View.TryFreeze(out var pose)) endings.Add(new PNSidusCrownEnding(pose, end, 0, () => previous));
                        presenters2[k].Dispose(); scopes[k].Dispose(); presenters2[k] = null; ended[k] = true;
                    }
                }
                for (int ci = 0; ci < cameras.Length; ci++)
                {
                    PNHeraldArt.PreviewCamera = cameras[ci];
                    foreach (var a in actors) { var f = a.GetComponent<PNCameraFacingTarget>(); if (f != null) { f.ViewCamera = cameras[ci]; f.Align(); } }
                    presentation.Align(); foreach (var p in presenters2) p?.View?.Align(); foreach (var e in endings) e.Align();
                    var rt = targets[ci]; cameras[ci].Render(); RenderTexture.active = rt;
                    if (picture == null || picture.width != rt.width) { if (picture != null) Object.DestroyImmediate(picture); picture = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false); }
                    picture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); picture.Apply(); RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(folder, views[ci], frame.ToString("D3") + ".png"), picture.EncodeToPNG());
                }
            }
            return frames + " frames x 3 framings in " + folder + " (crown at " + string.Join(", ", receive.Select(x => x.ToString("0.00"))) + " s, buff " + buffSeconds + " s" + (dispel ? ", dispelled halfway" : "") + ")";
        }
        finally
        {
            foreach (var e in endings) e.Dispose();
            foreach (var s in presenters) s.Dispose();
            presentation?.Dispose();
            PNHeraldArt.PreviewCamera = null; PNHeraldArt.PreviewScene = default;
            RenderTexture.active = null;
            if (picture != null) Object.DestroyImmediate(picture);
            foreach (var rt in targets) if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
            EditorSceneManager.ClosePreviewScene(scene);
            foreach (var m in materials) if (m != null) Object.DestroyImmediate(m);
        }
    }
}
#endif
