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

// Pictures of the Starweaver's Sidus skills (Docs/StarSidusSkillsPlan.md, SS4): the REAL Actions, projectiles and strip blasts on a real prefab with a real floor, one numbered frame per 1/30 s. Edit Mode, throw-away world, no
// network, no AI. A body motion that is still a draft is read from a file and added to the documents in memory only: nothing is written into the content.
public static class PNStarweaverSidusPreview
{
    private sealed class View : IPNViewCameraService { public Camera Camera; public Camera ViewCamera => Camera; public PNCameraOrientation Orientation => new PNCameraOrientation(38, 0, false); public event Action Updated { add { } remove { } } }
    // `skill`: "web", "weave_sidus" or "weave". `dodge`: the target walks into holes of the web. `pale`: a near-white floor. `near`: the camera on the Starweaver itself, else the game's camera on both. `seed`: which web (its random numbers).
    // `stop`: the cast is cancelled at that second (0 = never). `fight`: metres between the two.
    public static string Run(string skill, bool dodge, string motionFile, string output, bool pale = false, bool near = false, int seed = 1, float stop = 0f, float fight = 3.2f)
    {
        if (Application.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required.");
        if (PNViewCamera.Service != null) throw new InvalidOperationException("Another view camera is registered.");
        if (Directory.Exists(output)) Directory.Delete(output, true); Directory.CreateDirectory(output);
        var made = new List<GameObject>(); RenderTexture rt = null; Material tone = null; bool started = false, ended = false; var view = new View(); Action unwalkable = null; PNProjectileManager projectiles = null; PNBlastManager blasts = null;
        PNSkillAction action = null; PNSkillActionContext context = null; var log = new System.Text.StringBuilder(); PNSidusCrownPresenter crown = null; var scope = new PNBuffResourceScope();
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            if (motionFile != null) docs = docs.Select(d => WithMotions(d, JArray.Parse(File.ReadAllText(motionFile)))).ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNWorldFixtureModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starweaver-sidus-preview"));
            var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); unwalkable = PNStarforgerSidusEditorChecks.Walkable(world); var scene = world.PhysicsOwner;
            foreach (var filler in scene.GetRootGameObjects()) filler.SetActive(false);            // the fixture world brings its own pale floor
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus preview managers")); managers.AddComponent<PNAreaManager>().Initialize(session); blasts = managers.AddComponent<PNBlastManager>(); blasts.Initialize(session); projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(session, new PNProjectileProfile { MaxActive = 60 }); projectiles.ManualAdvance = true;

            bool web = skill == "web"; var id = EveId.Parse("project_n:starweaver_" + skill); float seconds = web ? 5.9f : 1.9f; var floorTone = pale ? new Color(.86f, .87f, .88f) : new Color(.10f, .11f, .13f);
            var node = Put(new GameObject("Sidus preview camera")); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = floorTone; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 }; rt.Create(); cam.targetTexture = rt; cam.fieldOfView = near ? 11 : 38; var centre = near ? new Vector3(.1f, .3f, 0) : new Vector3(fight * (web ? .62f : .5f), .2f, 0); cam.transform.SetPositionAndRotation(centre + Quaternion.Euler(38, 0, 0) * Vector3.back * 6.73f, Quaternion.Euler(38, 0, 0));
            view.Camera = cam; PNViewCamera.Register(view); PNHeraldArt.PreviewCamera = cam; PNHeraldArt.PreviewScene = scene;
            var plane = Put(GameObject.CreatePrimitive(PrimitiveType.Plane)); Object.DestroyImmediate(plane.GetComponent<Collider>()); plane.transform.localScale = new Vector3(5, 1, 5);
            tone = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; tone.SetColor("_BaseColor", floorTone); tone.SetFloat("_ZWrite", 0); tone.renderQueue = 1000; plane.GetComponent<MeshRenderer>().sharedMaterial = tone;
            var ground = Put(new GameObject("Sidus preview floor")); ground.layer = 13; ground.transform.position = new Vector3(0, -.075f, 0); ground.AddComponent<BoxCollider>().size = new Vector3(40, .15f, 40);

            var go = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starweaver/Prefab/Starweaver.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978930 + seed), EveId.Parse("project_n:starweaver"), 0); go.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starweaver")), hub); body.Actor.HideStrings(); body.Actor.Play("idle", true); body.Actor.SetFacingLeft(false); var enemy = go.GetComponent<PNEnemyStat>(); enemy.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) });
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); if (skill != "weave") buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(enemy)));
            var size = PNBodyScale.Ensure(go); for (int i = 0; i < 40; i++) size.Tick(1f / 60f); if (skill != "weave") crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(enemy, hub.Buffs().Get(PNSidusBuffContent.Star), scope));

            var dummy = Put(new GameObject("Sidus preview target")); dummy.SetActive(false); dummy.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(978929), EveId.Parse("project_n:eve"), 0); dummy.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0");
            var target = dummy.AddComponent<PNPlayerStat>().AsPlayer(); dummy.AddComponent<Rigidbody>().isKinematic = true; var hull = dummy.AddComponent<CapsuleCollider>(); hull.radius = .11f; hull.height = .4f; hull.center = Vector3.up * .06f; dummy.layer = PNLayers.Player;
            dummy.AddComponent<EveEntityLoader>().Load(hub); dummy.SetActive(true); target.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); target.SetCurrent(PNContentIds.Health, target.GetMax(PNContentIds.Health));
            var look = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"))); look.SetActive(false); foreach (var b in look.GetComponents<MonoBehaviour>()) b.enabled = false;
            foreach (var x in look.GetComponentsInChildren<Collider>(true)) x.enabled = false; float drop = look.GetComponent<CapsuleCollider>() is CapsuleCollider lc ? lc.center.y - lc.height * .5f : 0f; look.SetActive(true); var lookBody = look.GetComponent<PNVisualBody>(); lookBody.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); lookBody.Actor.HideStrings(); lookBody.Actor.SetFacingLeft(true); lookBody.Actor.Play("idle", true);

            dummy.transform.position = new Vector3(fight, .14f, 0); go.transform.position = Vector3.zero; go.GetComponent<Rigidbody>().position = Vector3.zero; Physics.SyncTransforms(); var caster = go.GetComponent<PNSkill>(); var weapon = go.GetComponent<PNStarweaverPresentation>();
            // A real activation, for the cast's own random numbers.
            if (!caster.CanActivateSkill(id)) throw new InvalidOperationException(id + " may not be cast."); typeof(PNSkill).GetMethod("BeginActivation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(caster, new object[] { id });
            action = caster.CreateAction(id, out context, new[] { (PNStat)target }, Vector3.right, new Vector3(0, .2f, 0));
            bool over = false; void Step(float d) { using (var frame = caster.BeginActionExecutionFrame(d)) { if (d <= 0f) frame.Hold(context); else frame.Advance(context, d, 1, step => over = action.AdvanceAuxiliary(step)); } }
            PNStarweaverWebThread[] Threads() => scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarweaverWebThread>()).Where(x => x.IsRunning && x.Visual != null).ToArray();
            float Beside(Vector3 p) { float best = 9f; foreach (var thread in Threads()) { var line = thread.Visual.Line; var d = line.To - line.From; d.y = 0; var q = p - line.From; q.y = 0; best = Mathf.Min(best, (q - d * Mathf.Clamp01(Vector3.Dot(q, d) / d.sqrMagnitude)).magnitude); } return best; }
            const float Before = .3f; float dt = 1f / 60f, total = Before + seconds, health = (float)target.GetCurrent(PNContentIds.Health); bool cast = false, done = false; var goal = dummy.transform.position; var contacts = new Dictionary<PNStarweaverNeedleImpact, float>();
            for (int tick = 0; tick <= total / dt; tick++)
            {
                float t = tick * dt, age = t - Before;
                if (!cast && age >= 0f) { cast = true; body.FaceAction(Vector3.right); action.Start(context); Step(0f); action.Perform(context); }
                else if (cast && !done)
                {
                    if (stop > 0f && age >= stop) { done = ended = true; action.Cancel(context); body.Actor.Play("stun", true); log.Append(age.ToString("0.00") + "s stopped\n"); }
                    else if (over) { done = ended = true; action.Exit(context); body.EndAction(); body.Actor.Play("idle", false); } else Step(dt);
                }
                projectiles.Advance(dt); blasts.Advance(dt); target.AdvanceCombatTime(dt); float left = (float)target.GetCurrent(PNContentIds.Health); if (left < health) { log.Append(age.ToString("0.00") + "s hit " + (health - left).ToString("0.0") + "\n"); health = left; }
                if (cast && dodge)
                {   // walks at 3 m/s: out of the way of each needle, then into the nearest hole of the web
                    if (tick % 6 == 0) { float best = -1f; for (int i = 0; i < 25; i++) { var way = i == 0 ? Vector3.zero : Quaternion.Euler(0, i * 45f, 0) * Vector3.forward * (.3f * ((i + 7) / 8)); var p = dummy.transform.position + way; if ((p - new Vector3(fight, .14f, 0)).magnitude > 1.4f) continue; float score = Mathf.Min(Beside(p), .5f) - way.magnitude * .12f; if (score > best) { best = score; goal = p; } } }
                    dummy.transform.position = Vector3.MoveTowards(dummy.transform.position, goal, 3f * dt); Physics.SyncTransforms();
                }
                look.transform.position = new Vector3(dummy.transform.position.x, -drop, dummy.transform.position.z); size.Tick(dt); body.Actor.Tick(dt); lookBody.Actor.Tick(dt); foreach (var a in new[] { body.Actor, lookBody.Actor }) { var f = a.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align(); }
                weapon.TickWeapon(dt); foreach (var shot in scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarweaverProjectile>()).Where(x => x.IsRunning)) shot.GetComponentInChildren<PNStarweaverNeedleVisual>()?.Render(shot.Position, shot.Forward, shot.Age);
                foreach (var light in scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarweaverCastVisual>())) light.Align();
                if (crown != null) { crown.Update(new[] { new PNBuffWireState(7, 1, PNSidusBuffContent.Star, PNSidusBuffContent.Star, default, null, false, default, PNBuffClock.Game, 0, 0, 1, 15) }, t + 3); crown.Advance(t + 3); crown.View.Align(); }
                PNViewCamera.RaiseUpdated();
                foreach (var contact in scene.GetRootGameObjects().Select(o => o.GetComponent<PNStarweaverNeedleImpact>()).Where(x => x != null).ToArray())
                { if (!contacts.TryGetValue(contact, out float since)) contacts[contact] = since = t; if (t - since >= PNStarweaverNeedleImpact.Duration) { contacts.Remove(contact); contact.Dispose(); } else contact.Render(t - since, cam); }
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
            try { projectiles?.Shutdown(); blasts?.Shutdown(); unwalkable?.Invoke(); foreach (var o in made) { var loader = o != null ? o.GetComponent<EveEntityLoader>() : null; if (loader != null && loader.IsReady) { loader.Unload(); o.GetComponent<EveEntityIdentity>().ResetIdentity(); } } if (started) EveRegistrySession.End(); }
            finally { foreach (var o in made) if (o != null) Object.DestroyImmediate(o); if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); } if (tone != null) Object.DestroyImmediate(tone); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        }
    }

    // The document of the Starweaver's puppet with the drafts, each played under the state that has its name without the character's prefix. A motion the content already has is left as it is there.
    private static EveContentDocument WithMotions(EveContentDocument document, JArray motions)
    {
        if (document.Json.IndexOf("project_n:starweaver_cast_constellation", StringComparison.Ordinal) < 0 || document.Json.IndexOf("visualMotionSets", StringComparison.Ordinal) < 0) return document;
        var root = JObject.Parse(document.Json); var ext = (JObject)root["extensions"]["project_n"];
        foreach (var motion in motions)
        {
            string id = (string)motion["id"]; if (((JArray)ext["visualMotions"]).Any(m => (string)m["id"] == id)) continue;
            ((JArray)ext["visualMotions"]).Add(motion); ext["visualMotionSets"][0]["states"][id.Substring("project_n:starweaver_".Length)] = id;
        }
        return new EveContentDocument(document.Name, root.ToString(), document.ContentNamespace, document.IsMetadata, document.Dependencies, document.RequiresStage);
    }
}
#endif
