#if UNITY_EDITOR
using System;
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

// Pictures of the Starkeeper's two Sidus skills (Docs/StarSidusSkillsPlan.md, SS1): the REAL Actions on a real prefab with a real floor, one numbered frame per 1/30 s. Edit Mode, throw-away scene, no network, no AI.
// A body motion that is still a draft is read from a file and added to the documents in memory only: nothing is written into the content.
public static class PNStarkeeperSidusPreview
{
    private sealed class View : IPNViewCameraService { public Camera Camera; public Camera ViewCamera => Camera; public PNCameraOrientation Orientation => new PNCameraOrientation(38, 0, false); public event Action Updated { add { } remove { } } }

    // `skill`: "sweep" or "point". `dodge`: the target walks out of the thrust / away from the second star. `close`: a side camera near the action instead of the arena's.
    // `heading`: where the fight points, in degrees (0 = to the right of the picture, 90 = away from the camera). `pale`: a near-white floor.
    public static string Run(string skill, bool dodge, bool close, string motionFile, string output, float heading = 0f, bool pale = false)
    {
        if (Application.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required.");
        if (PNViewCamera.Service != null) throw new InvalidOperationException("Another view camera is registered.");
        if (Directory.Exists(output)) Directory.Delete(output, true); Directory.CreateDirectory(output);
        var scene = EditorSceneManager.NewPreviewScene(); GameObject go = null, dummy = null, look = null, ground = null; RenderTexture rt = null; Material tone = null; bool started = false, ended = false; var view = new View();
        PNSkillAction action = null; PNSkillActionContext context = null; var log = new System.Text.StringBuilder(); PNSidusCrownPresenter crown = null; var scope = new PNBuffResourceScope();
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            if (motionFile != null) docs = docs.Select(d => WithMotion(d, JObject.Parse(File.ReadAllText(motionFile)))).ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starkeeper-sidus-preview"));

            var node = new GameObject("Sidus preview camera"); SceneManager.MoveGameObjectToScene(node, scene); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.clearFlags = CameraClearFlags.SolidColor;
            var floorTone = pale ? new Color(.86f, .85f, .80f) : new Color(.42f, .40f, .52f); var turn = Quaternion.AngleAxis(-heading, Vector3.up); cam.backgroundColor = floorTone; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            rt = new RenderTexture(960, 600, 24); rt.Create(); cam.targetTexture = rt; cam.fieldOfView = close ? 26 : 38;
            var centre = turn * new Vector3(close && skill == "sweep" ? 1.4f : 1f, .15f, 0); cam.transform.SetPositionAndRotation(centre + Quaternion.Euler(38, 0, 0) * Vector3.back * (close ? 6.4f : 6.73f), Quaternion.Euler(38, 0, 0));
            view.Camera = cam; PNViewCamera.Register(view); PNHeraldArt.PreviewCamera = cam; PNHeraldArt.PreviewScene = scene;

            var plane = GameObject.CreatePrimitive(PrimitiveType.Plane); SceneManager.MoveGameObjectToScene(plane, scene); Object.DestroyImmediate(plane.GetComponent<Collider>()); plane.transform.localScale = new Vector3(3, 1, 3);
            tone = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; tone.SetColor("_BaseColor", floorTone); tone.SetFloat("_ZWrite", 0); tone.renderQueue = 1000; plane.GetComponent<MeshRenderer>().sharedMaterial = tone;
            ground = new GameObject("Sidus preview floor"); SceneManager.MoveGameObjectToScene(ground, scene); ground.layer = 13; ground.transform.position = new Vector3(0, -.075f, 0); ground.AddComponent<BoxCollider>().size = new Vector3(20, .15f, 20);

            go = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starkeeper/Prefab/Starkeeper.prefab")); go.SetActive(false); SceneManager.MoveGameObjectToScene(go, scene);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978310), EveId.Parse("project_n:starkeeper"), 0); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starkeeper")), hub); body.Actor.HideStrings(); body.Actor.Play("idle", true);
            var enemy = go.GetComponent<PNEnemyStat>(); var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(enemy)));
            var size = PNBodyScale.Ensure(go); for (int i = 0; i < 40; i++) size.Tick(1f / 60f);
            crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(enemy, hub.Buffs().Get(PNSidusBuffContent.Star), scope));

            dummy = new GameObject("Sidus preview target"); dummy.SetActive(false); SceneManager.MoveGameObjectToScene(dummy, scene); dummy.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(978311), EveId.Parse("project_n:eve"), 0);
            var target = dummy.AddComponent<PNPlayerStat>().AsPlayer(); dummy.AddComponent<Rigidbody>().isKinematic = true; var hull = dummy.AddComponent<CapsuleCollider>(); hull.radius = .2f; hull.height = 1.4f; hull.center = Vector3.up * .7f; dummy.layer = PNLayers.Player;
            dummy.AddComponent<EveEntityLoader>().Load(hub); dummy.SetActive(true);
            look = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab")); look.SetActive(false); SceneManager.MoveGameObjectToScene(look, scene); foreach (var b in look.GetComponents<MonoBehaviour>()) b.enabled = false;
            foreach (var c in look.GetComponentsInChildren<Collider>(true)) c.enabled = false; float drop = look.GetComponent<CapsuleCollider>() is CapsuleCollider lc ? lc.center.y - lc.height * .5f : 0f;
            look.SetActive(true); var lookBody = look.GetComponent<PNVisualBody>(); lookBody.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); lookBody.Actor.HideStrings(); lookBody.Actor.SetFacingLeft(true); lookBody.Actor.Play("idle", true);

            bool sweep = skill == "sweep"; Vector3 place = turn * (sweep ? new Vector3(1.25f, 0, 0) : new Vector3(2.4f, 0, .2f));
            go.transform.position = sweep ? Vector3.zero : turn * new Vector3(-.6f, 0, 0); go.GetComponent<Rigidbody>().position = go.transform.position; dummy.transform.position = place; Physics.SyncTransforms();
            var caster = go.GetComponent<PNStarkeeperSkill>(); var weapon = go.GetComponent<PNStarkeeperPresentation>(); var aim = (place - go.transform.position).normalized;
            action = caster.CreateAction(sweep ? PNStarkeeperCombatContent.StarSweepSidus : PNStarkeeperCombatContent.StarPointSidus, out context, new[] { target }, aim, sweep ? (Vector3?)null : place);
            if (action is IPNSkillMotionAction motion) motion.BindMovementOwner(() => { });
            bool over = false; void Step(float d) { using (var frame = caster.BeginActionExecutionFrame(d)) { if (d <= 0f) frame.Hold(context); else frame.Advance(context, d, 1, step => over = action.AdvanceAuxiliary(step)); } }
            const float Before = .3f; float dt = 1f / 60f, total = sweep ? 2.35f : 4.0f, health = (float)target.GetCurrent(PNContentIds.Health); bool cast = false, done = false;
            for (int tick = 0; tick <= total / dt; tick++)
            {
                float t = tick * dt, age = t - Before;
                if (!cast && age >= 0f) { cast = true; body.FaceAction(aim); action.Start(context); Step(0f); action.Perform(context); }
                else if (cast && !done) { if (over) { done = ended = true; action.Exit(context); body.EndAction(); body.Actor.Play("idle", false); } else Step(dt); }
                float left = (float)target.GetCurrent(PNContentIds.Health); if (left < health) { log.Append(age.ToString("0.00") + "s hit " + (health - left).ToString("0.0") + " at " + go.transform.position.ToString("F2") + "\n"); health = left; }
                if (cast)
                {   // the target steps back from the sweeps; with `dodge` it then runs across the thrust, or away from the star
                    float speed = 3f; var way = Vector3.zero;
                    if (sweep) { if (age > .45f && age < .62f) way = Vector3.right; if (dodge && age > .85f && age < 1.2f) way = Vector3.forward; }
                    else if (dodge ? age > 1.0f && age < 1.9f : age > 1.2f && age < 1.6f) way = new Vector3(.25f, 0, -1).normalized;
                    dummy.transform.position += turn * way * speed * dt; Physics.SyncTransforms();
                }
                look.transform.position = dummy.transform.position - Vector3.up * drop;
                size.Tick(dt); body.Actor.Tick(dt); lookBody.Actor.Tick(dt);
                foreach (var a in new[] { body.Actor, lookBody.Actor }) { var f = a.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align(); }
                weapon.TickWeapon(dt); crown.Update(new[] { new PNBuffWireState(7, 1, PNSidusBuffContent.Star, PNSidusBuffContent.Star, default, null, false, default, PNBuffClock.Game, 0, 0, 1, 15) }, t + 3); crown.Advance(t + 3); crown.View.Align();
                foreach (var o in scene.GetRootGameObjects()) { o.GetComponent<PNStarkeeperSweepVisual>()?.Align(); o.GetComponent<PNStarkeeperPointVisual>()?.Align(); }
                if (tick % 2 == 0) Shot(Path.Combine(output, (tick / 2).ToString("D3") + ".png"));
            }
            log.Append("end at " + go.transform.position.ToString("F2") + ", target " + dummy.transform.position.ToString("F2") + ", " + (done ? "done" : "still running") + ", body state " + body.Actor.Animator.BaseState);
            return log.ToString();

            void Shot(string path)
            {
                cam.Render(); var saved = RenderTexture.active; RenderTexture.active = rt; var pic = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false); pic.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); pic.Apply(); RenderTexture.active = saved;
                File.WriteAllBytes(path, pic.EncodeToPNG()); Object.DestroyImmediate(pic);
            }
        }
        finally
        {
            try { crown?.Dispose(); scope.Dispose(); if (action != null) { if (!ended) action.Cancel(context); action.Dispose(); } } catch (Exception error) { Debug.LogException(error); }
            PNViewCamera.Unregister(view); PNHeraldArt.PreviewCamera = null; PNHeraldArt.PreviewScene = default; if (view.Camera != null) view.Camera.targetTexture = null;
            try { if (started) EveRegistrySession.End(); }
            finally
            {
                foreach (var o in new[] { go, look, dummy, ground }) if (o != null) Object.DestroyImmediate(o);
                if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); } EditorSceneManager.ClosePreviewScene(scene); if (tone != null) Object.DestroyImmediate(tone); PNVisualRuntime.Release(); PNVisualPacks.Clear();
            }
        }
    }

    // Writes the source material and the export prefab of the warning strip's wash again (Assets/VFX/AllIn1/.../StarkeeperStrip) and exports them to Resources/PNVfx/StarkeeperStrip; it needs the local
    // All In 1 pack. The thrust itself needs no material of its own: it is drawn with the layers of the two sweeps (PNStarkeeperSweepVisual).
    public static string Author()
    {
        const string Texture = "Assets/Pack/AllIn1VfxToolkit/Demo & Assets/Textures/Trails/ToonBeamTrail1.png", Authored = "Assets/VFX/AllIn1/Materials/StarkeeperStrip", Prefab = "Assets/VFX/AllIn1/Prefabs/StarkeeperStrip.prefab";
        Directory.CreateDirectory(Authored); AssetDatabase.Refresh(); var root = new GameObject("StarkeeperStrip");
        try
        {
            string path = Authored + "/Wash.mat"; var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) { material = new Material(Shader.Find("AllIn1Vfx/AllIn1VfxURP")); AssetDatabase.CreateAsset(material, path); }
            material.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(Texture) ?? throw new FileNotFoundException(Texture));
            material.EnableKeyword("ALPHASMOOTHSTEP_ON"); material.EnableKeyword("SHAPE1SHAPECOLOR_ON"); material.SetFloat("_AlphaStepMin", 0f); material.SetFloat("_AlphaStepMax", .9f);
            material.SetFloat("_SrcMode", 5f); material.SetFloat("_DstMode", 10f); material.SetFloat("_CullingOption", 0f); material.SetFloat("_ZWrite", 0f); material.renderQueue = 2990;
            EditorUtility.SetDirty(material); var child = new GameObject("Wash"); child.transform.SetParent(root.transform, false); child.AddComponent<MeshRenderer>().sharedMaterial = material;
            AssetDatabase.SaveAssets(); PrefabUtility.SaveAsPrefabAsset(root, Prefab);
        }
        finally { Object.DestroyImmediate(root); }
        // Through reflection: the exporter lives in the editor assembly of the game, which the checks do not reference.
        var exporter = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("PNVfxExporter")).First(x => x != null);
        return (string)exporter.GetMethod("Export").Invoke(null, new object[] { Prefab, "StarkeeperStrip" });
    }

    // The document of the Starkeeper's puppet with one more motion, played under the state that has its name without the character's prefix.
    private static EveContentDocument WithMotion(EveContentDocument document, JObject motion)
    {
        if (document.Json.IndexOf("project_n:starkeeper_star_sweep", StringComparison.Ordinal) < 0 || document.Json.IndexOf("visualMotionSets", StringComparison.Ordinal) < 0) return document;
        var root = JObject.Parse(document.Json); var ext = (JObject)root["extensions"]["project_n"]; string id = (string)motion["id"];
        if (((JArray)ext["visualMotions"]).Any(m => (string)m["id"] == id)) return document;                  // already in the content: the content's own is shown
        ((JArray)ext["visualMotions"]).Add(motion); ext["visualMotionSets"][0]["states"][id.Substring("project_n:starkeeper_".Length)] = id;
        return new EveContentDocument(document.Name, root.ToString(), document.ContentNamespace, document.IsMetadata, document.Dependencies, document.RequiresStage);
    }
}
#endif
