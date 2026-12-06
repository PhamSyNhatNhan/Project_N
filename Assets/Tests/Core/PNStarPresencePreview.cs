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

// EN: Edit Mode preview of the DRAFT Star entrance / exit look (PNStarPresenceFx; Docs/EnemyEntranceExitPlan.md P4/P5) on real puppets, sampled by age:
//     two Starweavers come in staggered (falling star, landing flash and ripple, lying grey while the strings come down, pulled up as the colour returns),
//     a Dummy (not a puppet) comes in with the fallback (off while arriving, on from Dormant), then all die (grey, lie still, dissolve with rising motes).
//     The phase is set on a real PNEntityPresence (ShowForPreview) and the game's own views draw it: PNVisualBody.DrivePresence (dissolve, grey, drop) and PNPresenceFallbackView (Dummy, the needle). Frames go to <folder>/{wide,close}/NNN.png. Nothing is saved.
// VI: Xem trước NHÁP sao rơi / bụi sao trên con rối thật, theo tuổi, trong scene xem trước.
public static class PNStarPresencePreview
{
    private sealed class Entity
    {
        public GameObject Node; public PNVisualBody Body; public PNVisualActor Actor; public PNEntityPresence Presence; public PNPresenceFallbackView View;
        public float Enter, Die; public int Seed; public bool Puppet; public int Shown = -1;
    }

    public static string Render(string folder, int fps = 30, float until = 5.2f)
    {
        if (Application.isPlaying) throw new InvalidOperationException("Edit Mode only.");
        var views = new[] { "wide", "close" };
        foreach (var sub in views) { var d = Path.Combine(folder, sub); Directory.CreateDirectory(d); foreach (var old in Directory.GetFiles(d, "*.png")) File.Delete(old); }
        Scene scene = EditorSceneManager.NewPreviewScene();
        var targets = new List<RenderTexture>(); var materials = new List<Material>(); Texture2D picture = null; PNStarPresenceFx fx = null;
        PNHeraldArt.PreviewScene = scene;
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            hub.Entrances().TryGet(PNPresenceIds.FallingStar, out var entranceDefinition); hub.Exits().TryGet(PNPresenceIds.StarDust, out var exitDefinition);
            var character = hub.Characters.Get(EveId.Parse("project_n:starweaver"));
            var body0 = PNBodySettings.Parse(character.Data);
            var entrance = entranceDefinition.Timing.With(body0.Entrance?.Overrides); var exit = exitDefinition.Timing.With(body0.Exit?.Overrides);

            var floorNode = GameObject.CreatePrimitive(PrimitiveType.Plane); SceneManager.MoveGameObjectToScene(floorNode, scene); Object.DestroyImmediate(floorNode.GetComponent<Collider>());
            floorNode.transform.localScale = new Vector3(3f, 1f, 3f);
            var floorMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; floorMaterial.SetColor("_BaseColor", new Color(.63f, .58f, .73f)); materials.Add(floorMaterial);
            floorNode.GetComponent<MeshRenderer>().sharedMaterial = floorMaterial;
            Camera MakeCamera(string name, Vector3 position, Vector3 look, float fov, int w, int h)
            {
                var node = new GameObject(name); SceneManager.MoveGameObjectToScene(node, scene);
                var c = node.AddComponent<Camera>(); c.enabled = false; c.scene = scene; c.fieldOfView = fov; c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = new Color(.63f, .58f, .73f);
                node.transform.position = position; node.transform.LookAt(look); node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
                var rt = new RenderTexture(w, h, 24); rt.Create(); c.targetTexture = rt; targets.Add(rt); return c;
            }
            var focus = new Vector3(.3f, .6f, .6f);
            var wide = MakeCamera("wide", focus + new Vector3(0f, 4.14f, -5.12f), focus, 34f, 960, 540);
            var closeFocus = new Vector3(-.4f, .45f, 0f);
            var close = MakeCamera("close", closeFocus + new Vector3(0f, 1.1f, -2.3f), closeFocus, 38f, 960, 540);
            var cameras = new[] { wide, close };

            Entity Spawn(string prefabPath, string id, Vector3 position, float enter, float die, int seed)
            {
                var node = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)); node.SetActive(false); SceneManager.MoveGameObjectToScene(node, scene);
                foreach (var b in node.GetComponents<MonoBehaviour>()) b.enabled = false;
                node.transform.position = position; node.SetActive(true);
                var e = new Entity { Node = node, Enter = enter, Die = die, Seed = seed };
                e.Body = node.GetComponent<PNVisualBody>();
                if (e.Body != null) { e.Body.enabled = true; if (e.Body.Begin(hub.Characters.Get(EveId.Parse(id)), hub) && e.Body.Actor != null) { e.Actor = e.Body.Actor; e.Puppet = true; } }
                // The game's own presence views: the puppet's (PNVisualBody.DrivePresence) and the fallback / prop view.
                e.Presence = node.AddComponent<PNEntityPresence>(); e.View = node.AddComponent<PNPresenceFallbackView>();
                return e;
            }
            var entities = new List<Entity>
            {
                Spawn("Assets/Game/Entity/Enemy/Starweaver/Prefab/Starweaver.prefab", "project_n:starweaver", new Vector3(-.4f, 0f, 0f), .1f, 2.4f, 7),
                Spawn("Assets/Game/Entity/Enemy/Starweaver/Prefab/Starweaver.prefab", "project_n:starweaver", new Vector3(1.3f, 0f, 1.3f), .25f, 2.55f, 12),
                Spawn("Assets/Game/Entity/Enemy/Dummy/Prefab/Dummy.prefab", "project_n:dummy", new Vector3(2.1f, 0f, -.1f), .4f, 2.7f, 21),
            };
            float arriving = (float)entrance.Arriving, dormant = (float)entrance.Dormant, waking = (float)entrance.Waking;
            fx = new PNStarPresenceFx(scene);
            int frames = Mathf.CeilToInt(until * fps) + 1; float previous = 0f;
            for (int frame = 0; frame < frames; frame++)
            {
                float age = frame / (float)fps, dt = frame == 0 ? 0f : age - previous; previous = age;
                foreach (var e in entities)
                {
                    float t = age - e.Enter;
                    PNPresencePhase phase; float elapsed;
                    if (age >= e.Die) { phase = PNPresencePhase.Departing; elapsed = age - e.Die; }
                    else if (t < arriving) { phase = PNPresencePhase.Arriving; elapsed = Mathf.Max(0f, t); }
                    else if (t < arriving + dormant) { phase = PNPresencePhase.Dormant; elapsed = t - arriving; }
                    else if (t < arriving + dormant + waking) { phase = PNPresencePhase.Waking; elapsed = t - arriving - dormant; }
                    else { phase = PNPresencePhase.Active; elapsed = t - arriving - dormant - waking; }
                    bool changed = (int)phase != e.Shown; e.Shown = (int)phase;
                    e.Presence.ShowForPreview(entrance, exit, phase, elapsed);
                    if (e.Puppet)
                    {
                        // The death itself comes from the replicated health in the game (PNVisualBody.Feed); there is no health here.
                        if (changed && phase == PNPresencePhase.Departing) { e.Actor.CutStrings(); e.Actor.Play("dead"); }
                        e.Actor.Tick(dt); e.Body.Feed(dt);
                    }
                    e.View.Refresh();
                }
                for (int ci = 0; ci < cameras.Length; ci++)
                {
                    var camera = cameras[ci];
                    fx.Begin();
                    foreach (var e in entities)
                    {
                        if (e.Shown == (int)PNPresencePhase.Departing) fx.Exit(camera, e.Node.transform.position, age - e.Die, exit, e.Seed, e.Puppet ? .35f : .9f, e.Puppet ? .9f : .5f);
                        else
                        {
                            float t = age - e.Enter; if (t < 0f) continue;
                            var phase = (PNPresencePhase)e.Shown;
                            float elapsed = phase == PNPresencePhase.Arriving ? t : phase == PNPresencePhase.Dormant ? t - arriving : phase == PNPresencePhase.Waking ? t - arriving - dormant : t - arriving - dormant - waking;
                            fx.Entrance(camera, e.Node.transform.position, phase, elapsed, entrance, e.Seed);
                        }
                    }
                    fx.End();
                    foreach (var e in entities) if (e.Actor != null) { var f = e.Actor.GetComponent<PNCameraFacingTarget>(); if (f != null) { f.ViewCamera = camera; f.Align(); } }
                    var rt = targets[ci]; camera.Render(); RenderTexture.active = rt;
                    if (picture == null || picture.width != rt.width) { if (picture != null) Object.DestroyImmediate(picture); picture = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false); }
                    picture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); picture.Apply(); RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(folder, views[ci], frame.ToString("D3") + ".png"), picture.EncodeToPNG());
                }
            }
            foreach (var e in entities) e.Body?.Clear();
            return frames + " frames x 2 framings in " + folder + " (entrance " + arriving + "/" + dormant + "/" + waking + ", exit " + exit.Grey + "/" + exit.Hold + "/" + exit.Vanish + ")";
        }
        finally
        {
            fx?.Dispose();
            PNHeraldArt.PreviewCamera = null; PNHeraldArt.PreviewScene = default;
            RenderTexture.active = null;
            if (picture != null) Object.DestroyImmediate(picture);
            foreach (var rt in targets) if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
            EditorSceneManager.ClosePreviewScene(scene);
            foreach (var m in materials) if (m != null) Object.DestroyImmediate(m);
            PNVisualPacks.Clear();
        }
    }
}
#endif
