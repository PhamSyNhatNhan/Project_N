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

// Pictures of the Starforger's Sidus skills (Docs/StarSidusSkillsPlan.md, SS2): the REAL Actions and projectiles on a real prefab with a real floor, one numbered frame per 1/30 s. Edit Mode, throw-away world,
// no network, no AI. Body motions that are still drafts are read from a file and added to the documents in memory only: nothing is written into the content.
public static class PNStarforgerSidusPreview
{
    private sealed class View : IPNViewCameraService { public Camera Camera; public Camera ViewCamera => Camera; public PNCameraOrientation Orientation => new PNCameraOrientation(38, 0, false); public event Action Updated { add { } remove { } } }

    // `skill`: "slam" or "strike". `dodge`: the target walks out of every hammer / aside from every star. `heading`: where the fight points, in degrees (0 = to the right of the picture, 90 = away from the camera).
    // `pale`: a near-white floor. `far`: the arena's camera instead of a closer one.
    public static string Run(string skill, bool dodge, string motionFile, string output, float heading = 0f, bool pale = false, bool far = false)
    {
        if (Application.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required.");
        if (PNViewCamera.Service != null) throw new InvalidOperationException("Another view camera is registered.");
        if (Directory.Exists(output)) Directory.Delete(output, true); Directory.CreateDirectory(output);
        var made = new List<GameObject>(); RenderTexture rt = null; Material tone = null; bool started = false, ended = false; var view = new View(); Action unwalkable = null; PNProjectileManager projectiles = null;
        PNSkillAction action = null; PNSkillActionContext context = null; var log = new System.Text.StringBuilder(); PNSidusCrownPresenter crown = null; var scope = new PNBuffResourceScope();
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            if (motionFile != null) docs = docs.Select(d => WithMotions(d, JArray.Parse(File.ReadAllText(motionFile)))).ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNWorldFixtureModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starforger-sidus-preview"));
            var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); unwalkable = PNStarforgerSidusEditorChecks.Walkable(world); var scene = world.PhysicsOwner;
            foreach (var filler in scene.GetRootGameObjects()) filler.SetActive(false);            // the fixture world brings its own pale floor
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus preview managers")); managers.AddComponent<PNAreaManager>().Initialize(session); projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(session, new PNProjectileProfile { MaxActive = 20 }); projectiles.ManualAdvance = true;

            bool slam = skill == "slam"; var turn = Quaternion.AngleAxis(-heading, Vector3.up); var floorTone = pale ? new Color(.86f, .85f, .80f) : new Color(.42f, .40f, .52f);
            var node = Put(new GameObject("Sidus preview camera")); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = floorTone; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            rt = new RenderTexture(960, 600, 24); rt.Create(); cam.targetTexture = rt; cam.fieldOfView = far ? 38 : slam ? 33 : 28;
            var centre = turn * new Vector3(slam ? 1.85f : 1.4f, .2f, 0); cam.transform.SetPositionAndRotation(centre + Quaternion.Euler(38, 0, 0) * Vector3.back * 6.73f, Quaternion.Euler(38, 0, 0));
            view.Camera = cam; PNViewCamera.Register(view); PNHeraldArt.PreviewCamera = cam; PNHeraldArt.PreviewScene = scene;

            var plane = Put(GameObject.CreatePrimitive(PrimitiveType.Plane)); Object.DestroyImmediate(plane.GetComponent<Collider>()); plane.transform.localScale = new Vector3(3, 1, 3);
            tone = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; tone.SetColor("_BaseColor", floorTone); tone.SetFloat("_ZWrite", 0); tone.renderQueue = 1000; plane.GetComponent<MeshRenderer>().sharedMaterial = tone;
            var ground = Put(new GameObject("Sidus preview floor")); ground.layer = 13; ground.transform.position = new Vector3(0, -.075f, 0); ground.AddComponent<BoxCollider>().size = new Vector3(20, .15f, 20);

            var go = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starforger/Prefab/Starforger.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978710), EveId.Parse("project_n:starforger"), 0); go.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starforger")), hub); body.Actor.HideStrings(); body.Actor.Play("idle", true);
            var enemy = go.GetComponent<PNEnemyStat>(); enemy.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) });
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(enemy)));
            var size = PNBodyScale.Ensure(go); for (int i = 0; i < 40; i++) size.Tick(1f / 60f); crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(enemy, hub.Buffs().Get(PNSidusBuffContent.Star), scope));

            var dummy = Put(new GameObject("Sidus preview target")); dummy.SetActive(false); dummy.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(978711), EveId.Parse("project_n:eve"), 0); dummy.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0");
            var target = dummy.AddComponent<PNPlayerStat>().AsPlayer(); dummy.AddComponent<Rigidbody>().isKinematic = true; var hull = dummy.AddComponent<CapsuleCollider>(); hull.radius = .11f; hull.height = .4f; hull.center = Vector3.up * .06f; dummy.layer = PNLayers.Player;
            dummy.AddComponent<EveEntityLoader>().Load(hub); dummy.SetActive(true); target.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); target.SetCurrent(PNContentIds.Health, target.GetMax(PNContentIds.Health));
            var look = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"))); look.SetActive(false); foreach (var b in look.GetComponents<MonoBehaviour>()) b.enabled = false;
            foreach (var c in look.GetComponentsInChildren<Collider>(true)) c.enabled = false; float drop = look.GetComponent<CapsuleCollider>() is CapsuleCollider lc ? lc.center.y - lc.height * .5f : 0f;
            look.SetActive(true); var lookBody = look.GetComponent<PNVisualBody>(); lookBody.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); lookBody.Actor.HideStrings(); lookBody.Actor.SetFacingLeft(heading < 90 || heading > 270); lookBody.Actor.Play("idle", true);

            Vector3 place = turn * new Vector3(slam ? 2.0f : 2.9f, 0, 0) + Vector3.up * .14f; go.transform.position = Vector3.zero; go.GetComponent<Rigidbody>().position = Vector3.zero; dummy.transform.position = place; Physics.SyncTransforms();
            var caster = go.GetComponent<PNStarforgerSkill>(); var weapon = go.GetComponent<PNStarforgerPresentation>(); var aim = turn * Vector3.right; var landing = turn * new Vector3(2.0f, 0, 0);
            action = caster.CreateAction(slam ? PNStarforgerCombatContent.SlamSidus : PNStarforgerCombatContent.StrikeStars, out context, new[] { target }, aim, slam ? landing : (Vector3?)null);
            if (action is IPNSkillMotionAction motion) motion.BindMovementOwner(() => { });
            bool over = false; void Step(float d) { using (var frame = caster.BeginActionExecutionFrame(d)) { if (d <= 0f) frame.Hold(context); else frame.Advance(context, d, 1, step => over = action.AdvanceAuxiliary(step)); } }
            const float Before = .3f; float dt = 1f / 60f, total = Before + 3.4f + .3f, health = (float)target.GetCurrent(PNContentIds.Health); bool cast = false, done = false; var contacts = new Dictionary<PNStarforgerBoltImpact, float>();
            for (int tick = 0; tick <= total / dt; tick++)
            {
                float t = tick * dt, age = t - Before;
                if (!cast && age >= 0f) { cast = true; body.FaceAction(aim); action.Start(context); Step(0f); action.Perform(context); }
                else if (cast && !done) { if (over) { done = ended = true; action.Exit(context); body.EndAction(); body.Actor.Play("idle", false); } else Step(dt); }
                projectiles.Advance(dt); target.AdvanceCombatTime(dt);
                float left = (float)target.GetCurrent(PNContentIds.Health); if (left < health) { log.Append(age.ToString("0.00") + "s hit " + (health - left).ToString("0.0") + "\n"); health = left; }
                if (cast)
                {
                    var way = Vector3.zero;
                    if (slam)
                    {
                        // out of the first two circles and then of the last one / hit by the landing, too slow for the hammers and followed by the step
                        if (dodge) { if (age > .75f && age < 1.36f) way = new Vector3(1f, 0f, -1f).normalized; else if (age > 2.0f && age < 2.55f) way = new Vector3(1f, 0f, .5f).normalized; }
                        else if (age > 1.35f && age < 1.72f || age > 1.83f && age < 2.12f) way = Vector3.right;
                    }
                    else if (dodge) { if (age > 1.41f && age < 1.62f || age > 1.91f && age < 2.12f || age > 2.41f && age < 2.62f) way = age > 1.9f && age < 2.2f ? Vector3.back : Vector3.forward; }     // a step aside once each direction is locked
                    dummy.transform.position += turn * way * 3f * dt; Physics.SyncTransforms();
                }
                look.transform.position = dummy.transform.position - Vector3.up * drop - Vector3.up * .14f; look.transform.position = new Vector3(look.transform.position.x, -drop, look.transform.position.z);
                size.Tick(dt); body.Actor.Tick(dt); lookBody.Actor.Tick(dt);
                foreach (var a in new[] { body.Actor, lookBody.Actor }) { var f = a.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align(); }
                weapon.Tick(dt); crown.Update(new[] { new PNBuffWireState(7, 1, PNSidusBuffContent.Star, PNSidusBuffContent.Star, default, null, false, default, PNBuffClock.Game, 0, 0, 1, 15) }, t + 3); crown.Advance(t + 3); crown.View.Align();
                PNViewCamera.RaiseUpdated();
                foreach (var contact in scene.GetRootGameObjects().Select(o => o.GetComponent<PNStarforgerBoltImpact>()).Where(x => x != null).ToArray())
                { if (!contacts.TryGetValue(contact, out float since)) contacts[contact] = since = t; if (t - since >= contact.Lasts) { contacts.Remove(contact); contact.Dispose(); } else contact.Render(t - since, cam); }
                if (tick % 2 == 0) Shot(Path.Combine(output, (tick / 2).ToString("D3") + ".png"));
            }
            log.Append("end: " + (done ? "done" : "still running") + ", body state " + body.Actor.Animator.BaseState + ", failures " + caster.ActionViewFailures); return log.ToString();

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
            try { projectiles?.Shutdown(); unwalkable?.Invoke(); foreach (var o in made) { var loader = o != null ? o.GetComponent<EveEntityLoader>() : null; if (loader != null && loader.IsReady) { loader.Unload(); o.GetComponent<EveEntityIdentity>().ResetIdentity(); } } if (started) EveRegistrySession.End(); }
            finally { foreach (var o in made) if (o != null) Object.DestroyImmediate(o); if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); } if (tone != null) Object.DestroyImmediate(tone); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        }
    }

    // The document of the Starforger's puppet with the drafts, each played under the state that has its name without the character's prefix. A motion the content already has is left as it is there.
    private static EveContentDocument WithMotions(EveContentDocument document, JArray motions)
    {
        if (document.Json.IndexOf("project_n:starforger_cast_star", StringComparison.Ordinal) < 0 || document.Json.IndexOf("visualMotionSets", StringComparison.Ordinal) < 0) return document;
        var root = JObject.Parse(document.Json); var ext = (JObject)root["extensions"]["project_n"];
        foreach (var motion in motions)
        {
            string id = (string)motion["id"]; if (((JArray)ext["visualMotions"]).Any(m => (string)m["id"] == id)) continue;
            ((JArray)ext["visualMotions"]).Add(motion); ext["visualMotionSets"][0]["states"][id.Substring("project_n:starforger_".Length)] = id;
        }
        return new EveContentDocument(document.Name, root.ToString(), document.ContentNamespace, document.IsMetadata, document.Dependencies, document.RequiresStage);
    }
}
#endif
