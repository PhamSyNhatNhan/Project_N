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

// Pictures of the Starreaper's Sidus skills and of its arrows (Docs/StarSidusSkillsPlan.md, SS5): the REAL Actions, shadows, arrows and rain on a real prefab with a real floor, one numbered frame per 1/30 s. Edit Mode, throw-away
// world, no network, no AI. Body motions that are still drafts are read from a file and added to the documents in memory only: nothing is written into the content.
public static class PNStarreaperSidusPreview
{
    private sealed class View : IPNViewCameraService { public Camera Camera; public Camera ViewCamera => Camera; public PNCameraOrientation Orientation => new PNCameraOrientation(38, 0, false); public event Action Updated { add { } remove { } } }

    // Writes the source materials and the export prefab of PNStarreaperSurge again (Assets/VFX/AllIn1/.../StarreaperSurge) and exports them to Resources/PNVfx/StarreaperSurge; needs the local All In 1 pack.
    public static string Author()
    {
        const string Textures = "Assets/Pack/AllIn1VfxToolkit/Demo & Assets/Textures/", Authored = "Assets/VFX/AllIn1/Materials/StarreaperSurge", Prefab = "Assets/VFX/AllIn1/Prefabs/StarreaperSurge.prefab"; Directory.CreateDirectory(Authored); AssetDatabase.Refresh(); var root = new GameObject("StarreaperSurge");
        try
        {
            Texture2D Tex(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + path + ".png") ?? throw new FileNotFoundException(path); var noise = Tex("Noise/Noise17"); int order = 0;
            // The vertex alpha dissolves each shape through a noise. What lies along the line is on the floor, under everybody; the burst is not.
            foreach (var (name, texture, from, full, grain) in new[] { ("TornUnder", "Trails/MagicTrail5", .06f, .40f, 1.4f), ("TornBody", "Trails/MagicTrail4", .20f, .80f, 1.4f), ("TornVein", "Trails/SmokeTrail12", .30f, .95f, 1.4f), ("RaysUnder", "Shapes/Impact26", .10f, .62f, 2f), ("RaysLight", "Shapes/Impact26", .20f, 1f, 2f), ("CloudUnder", "Shapes/Impact24", .06f, .55f, 2f), ("CloudLight", "Shapes/Impact24", .24f, 1f, 2f), ("Dart", "Trails/TrailHead6", .12f, .70f, 2f) })
            {
                string path = Authored + "/" + name + ".mat"; var material = AssetDatabase.LoadAssetAtPath<Material>(path); if (material == null) { material = new Material(Shader.Find("AllIn1Vfx/AllIn1VfxURP")); AssetDatabase.CreateAsset(material, path); }
                foreach (var keyword in material.shaderKeywords) material.DisableKeyword(keyword); material.SetTexture("_MainTex", Tex(texture)); foreach (var keyword in new[] { "SHAPE1SHAPECOLOR_ON", "ALPHASMOOTHSTEP_ON", "FADE_ON" }) material.EnableKeyword(keyword);
                material.SetFloat("_AlphaStepMin", from); material.SetFloat("_AlphaStepMax", full); material.SetTexture("_FadeTex", noise); material.SetTextureScale("_FadeTex", new Vector2(grain, grain > 1.9f ? grain : 1f)); material.SetFloat("_FadeTransition", .20f); material.SetFloat("_FadeAmount", -.1f);
                material.SetFloat("_SrcMode", 5f); material.SetFloat("_DstMode", 10f); material.SetFloat("_CullingOption", 0f); material.SetFloat("_ZWrite", 0f); material.renderQueue = (name.StartsWith("Cloud") || name == "Dart" ? 3003 : 2970) + order; order++;
                EditorUtility.SetDirty(material); var child = new GameObject(name); child.transform.SetParent(root.transform, false); child.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
            AssetDatabase.SaveAssets(); PrefabUtility.SaveAsPrefabAsset(root, Prefab);
        }
        finally { Object.DestroyImmediate(root); }
        // Through reflection: the exporter lives in the editor assembly of the game, which the checks do not reference.
        var exporter = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("PNVfxExporter")).First(x => x != null); return (string)exporter.GetMethod("Export").Invoke(null, new object[] { Prefab, "StarreaperSurge" });
    }

    // `skill`: "reap", "grand", "ring", "moon", "eclipse", "rush", or the ordinary "pierce", "echo" and "rain". `dodge`: the target walks out of what is announced. `heading`: where the fight points, in degrees (0 = to the right of the picture, 90 = away from the camera).
    // `pale`: a near-white floor. `zoom`: smaller = closer.
    public static string Run(string skill, bool dodge, string motionFile, string output, float heading = 0f, bool pale = false, float zoom = 1f)
    {
        if (Application.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required.");
        if (PNViewCamera.Service != null) throw new InvalidOperationException("Another view camera is registered.");
        if (Directory.Exists(output)) Directory.Delete(output, true); Directory.CreateDirectory(output);
        var made = new List<GameObject>(); RenderTexture rt = null; Material tone = null; bool started = false, ended = false; var view = new View(); Action unwalkable = null; PNProjectileManager projectiles = null; PNBlastManager blasts = null;
        PNSkillAction action = null; PNSkillActionContext context = null; var log = new System.Text.StringBuilder(); PNSidusCrownPresenter crown = null; EveEntityPreparationScheduler scheduler = null; var scope = new PNBuffResourceScope();
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            if (motionFile != null) docs = docs.Select(d => WithMotions(d, JArray.Parse(File.ReadAllText(motionFile)))).ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNWorldFixtureModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starreaper-sidus-preview"));
            var session = EveRegistrySession.Context; scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var factory = new PNEntityFactory(session, worlds) { Scheduler = scheduler }; PNEntityHosts.Set(session, new PNLocalEntityHost(session, factory, scheduler)); var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); unwalkable = PNStarforgerSidusEditorChecks.Walkable(world); var scene = world.PhysicsOwner;
            foreach (var filler in scene.GetRootGameObjects()) filler.SetActive(false);            // the fixture world brings its own pale floor
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus preview managers")); managers.AddComponent<PNAreaManager>().Initialize(session); blasts = managers.AddComponent<PNBlastManager>(); blasts.Initialize(session); projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(session, new PNProjectileProfile { MaxActive = 60 }); projectiles.ManualAdvance = true;

            var ids = new Dictionary<string, EveId> { ["reap"] = PNStarreaperCombatContent.Reap, ["grand"] = PNStarreaperCombatContent.GrandReap, ["ring"] = PNStarreaperCombatContent.Ring, ["moon"] = PNStarreaperScytheContent.MoonCut, ["eclipse"] = PNStarreaperScytheContent.Eclipse, ["rush"] = PNStarreaperScytheContent.Rush, ["rain"] = PNStarreaperCombatContent.Rain, ["pierce"] = PNStarreaperCombatContent.Pierce, ["echo"] = PNStarreaperCombatContent.Afterimage }; var id = ids[skill];
            float away = skill == "reap" || skill == "grand" ? 2.2f : skill == "ring" ? 1.7f : skill == "echo" ? 1.4f : skill == "moon" || skill == "eclipse" ? 3.0f : skill == "rush" ? 3.4f : 2.4f, seconds = skill == "reap" ? 4.7f : skill == "grand" ? 2.3f : skill == "ring" ? 3.0f : skill == "rain" ? 4.6f : skill == "moon" ? 3.4f : skill == "eclipse" ? 3.2f : skill == "rush" ? 2.5f : skill == "echo" ? 2.9f : 2.4f; var turn = Quaternion.AngleAxis(-heading, Vector3.up); var floorTone = pale ? new Color(.80f, .82f, .80f) : new Color(.23f, .25f, .27f);
            var node = Put(new GameObject("Sidus preview camera")); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = floorTone; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); made.Add(PNDamagePopupBloom.Ensure(cam).gameObject);            // the bloom the game has once the first number popped up
            rt = new RenderTexture(960, 600, 24); rt.Create(); cam.targetTexture = rt; cam.fieldOfView = (skill == "grand" ? 40f : skill == "reap" ? 34f : skill == "ring" ? 38f : skill == "eclipse" ? 62f : skill == "moon" ? 50f : skill == "rush" ? 46f : 32f) * zoom;
            var centre = turn * new Vector3(skill == "reap" || skill == "grand" ? 2.2f : skill == "ring" ? 1.2f : skill == "moon" ? 1.4f : skill == "eclipse" ? 2.2f : skill == "rush" ? 2.3f : 1.3f, .2f, 0); cam.transform.SetPositionAndRotation(centre + Quaternion.Euler(38, 0, 0) * Vector3.back * 6.73f, Quaternion.Euler(38, 0, 0));
            view.Camera = cam; PNViewCamera.Register(view); PNHeraldArt.PreviewCamera = cam; PNHeraldArt.PreviewScene = scene;

            var plane = Put(GameObject.CreatePrimitive(PrimitiveType.Plane)); Object.DestroyImmediate(plane.GetComponent<Collider>()); plane.transform.localScale = new Vector3(3, 1, 3);
            tone = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; tone.SetColor("_BaseColor", floorTone); tone.SetFloat("_ZWrite", 0); tone.renderQueue = 1000; plane.GetComponent<MeshRenderer>().sharedMaterial = tone;
            var ground = Put(new GameObject("Sidus preview floor")); ground.layer = 13; ground.transform.position = new Vector3(0, -.075f, 0); ground.AddComponent<BoxCollider>().size = new Vector3(20, .15f, 20);

            var go = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starreaper/Prefab/Starreaper.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978930), EveId.Parse("project_n:starreaper"), 0); go.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starreaper")), hub); body.Actor.Play("idle", true);
            var enemy = go.GetComponent<PNEnemyStat>(); enemy.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) }); bool blessed = skill != "pierce" && skill != "echo" && skill != "rain";
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); var size = PNBodyScale.Ensure(go); if (blessed) buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(enemy)));
            for (int i = 0; i < 40; i++) size.Tick(1f / 60f); if (blessed) crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(enemy, hub.Buffs().Get(PNSidusBuffContent.Star), scope));

            var dummy = Put(new GameObject("Sidus preview target")); dummy.SetActive(false); dummy.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(978931), EveId.Parse("project_n:eve"), 0); dummy.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0");
            var target = dummy.AddComponent<PNPlayerStat>().AsPlayer(); dummy.AddComponent<Rigidbody>().isKinematic = true; var hull = dummy.AddComponent<CapsuleCollider>(); hull.radius = .11f; hull.height = .4f; hull.center = Vector3.up * .06f; dummy.layer = PNLayers.Player;
            dummy.AddComponent<EveEntityLoader>().Load(hub); dummy.SetActive(true); target.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); target.SetCurrent(PNContentIds.Health, target.GetMax(PNContentIds.Health));
            var look = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"))); look.SetActive(false); foreach (var b in look.GetComponents<MonoBehaviour>()) b.enabled = false;
            foreach (var c in look.GetComponentsInChildren<Collider>(true)) c.enabled = false; float drop = look.GetComponent<CapsuleCollider>() is CapsuleCollider lc ? lc.center.y - lc.height * .5f : 0f;
            look.SetActive(true); var lookBody = look.GetComponent<PNVisualBody>(); lookBody.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); lookBody.Actor.HideStrings(); lookBody.Actor.SetFacingLeft(heading < 90 || heading > 270); lookBody.Actor.Play("idle", true);

            Vector3 place = turn * new Vector3(away, 0, 0) + Vector3.up * .14f; dummy.transform.position = place; go.GetComponent<Rigidbody>().position = Vector3.zero; Physics.SyncTransforms();
            var caster = go.GetComponent<PNSkill>(); var hand = go.GetComponent<PNStarreaperPresentation>(); hand.BindEchoActor(body.Actor); var aim = turn * Vector3.right;
            if (!caster.CanActivateSkill(id)) throw new InvalidOperationException(id + " may not be cast");
            typeof(PNSkill).GetMethod("BeginActivation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(caster, new object[] { id });        // a real activation, so the cast has its own random numbers
            action = caster.CreateAction(id, out context, new[] { (PNStat)target }, aim, skill == "rain" || skill == "rush" ? place - Vector3.up * .14f : go.transform.position); if (action is IPNSkillMotionAction motion) motion.BindMovementOwner(() => { });
            bool over = false; void Step(float d) { using (var frame = caster.BeginActionExecutionFrame(d)) { if (d <= 0f) frame.Hold(context); else frame.Advance(context, d, 1, step => over = action.AdvanceAuxiliary(step)); } }
            PNStarreaperShadowSummon[] Shadows() => Resources.FindObjectsOfTypeAll<PNStarreaperShadowSummon>().Where(x => x.gameObject.scene == scene && x.GetComponent<PNSummon>().IsActive).ToArray();
            const float Before = .3f; float dt = 1f / 60f, total = Before + seconds, health = (float)target.GetCurrent(PNContentIds.Health); bool cast = false, done = false; int arrows = 0; var seen = new HashSet<PNStarreaperProjectile>(); var fading = new Dictionary<PNStarreaperArrowFade, float>();
            for (int tick = 0; tick <= total / dt; tick++)
            {
                float t = tick * dt, age = t - Before; go.transform.position = go.GetComponent<Rigidbody>().position; Physics.SyncTransforms();            // no physics step runs here: the body is where its last command put it
                if (!cast && age >= 0f) { cast = true; body.FaceAction(aim); action.Start(context); Step(0f); action.Perform(context); }
                else if (cast && !done) { if (over) { done = ended = true; action.Exit(context); body.EndAction(); body.Actor.Play("idle", false); } else Step(dt); }
                scheduler.AdvanceFrame(); foreach (var s in Shadows()) { if (!made.Contains(s.gameObject)) made.Add(s.gameObject); s.GetComponent<PNBehaviorSkill>().Advance(dt); if (s != null && s.GetComponent<PNSummon>() != null) s.GetComponent<PNSummon>().Tick(); }
                projectiles.Advance(dt); blasts.Advance(dt); target.AdvanceCombatTime(dt);
                foreach (var arrow in scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarreaperProjectile>()).Where(x => x.IsRunning)) if (seen.Add(arrow)) arrows++;
                float left = (float)target.GetCurrent(PNContentIds.Health); if (left < health) { log.Append(age.ToString("0.00") + "s hit " + (health - left).ToString("0.0") + "\n"); health = left; }
                if (cast && dodge)
                {
                    var way = Vector3.zero;
                    if (skill == "reap" && (age > .42f && age < .72f || age > 1.62f && age < 1.93f || age > 2.62f && age < 2.93f)) { way = go.transform.position - dummy.transform.position; way.y = 0; way = Quaternion.Inverse(turn) * (way.magnitude > .28f ? way.normalized : Vector3.zero); }          // toward it: next to it is safe
                    else if (skill == "grand" && age > .45f && age < .95f) { way = go.transform.position - dummy.transform.position; way.y = 0; way = Quaternion.Inverse(turn) * (way.magnitude > .30f ? way.normalized : Vector3.zero); }
                    else if (skill == "ring" && age > .92f && age < 2.25f) way = new Vector3(.75f, 0, -.65f);          // straight out between two of them
                    else if (skill == "moon" && age > .95f) way = age < 1.35f ? new Vector3(0, 0, -1f) : age < 1.80f ? new Vector3(0, 0, 1f) : age < 2.3f ? new Vector3(0, 0, -.9f) : Vector3.zero;
                    else if (skill == "eclipse" && age > .30f && age < 1.35f) { var disc = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarreaperEclipseBlast>()).FirstOrDefault(x => x.IsRunning); way = disc != null && disc.Visual != null ? Quaternion.Inverse(turn) * disc.Visual.Lit : Vector3.zero; }          // toward the light
                    else if (skill == "rush" && age > .25f && age < 1.0f) way = new Vector3(.45f, 0, -.9f);
                    else if (skill == "rain" && age > .6f && age < 2f) way = new Vector3(.6f, 0, -.8f);
                    dummy.transform.position += turn * way * 3f * dt; Physics.SyncTransforms();
                }
                look.transform.position = new Vector3(dummy.transform.position.x, -drop, dummy.transform.position.z); size.Tick(dt); body.Actor.Tick(dt); lookBody.Actor.Tick(dt);
                foreach (var a in new[] { body.Actor, lookBody.Actor }) { var f = a.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align(); }
                hand.Tick(dt); foreach (var s in Shadows()) s.RenderPreview(cam); if (crown != null) { crown.Update(new[] { new PNBuffWireState(7, 1, PNSidusBuffContent.Star, PNSidusBuffContent.Star, default, null, false, default, PNBuffClock.Game, 0, 0, 1, 15) }, t + 3); crown.Advance(t + 3); crown.View.Align(); }
                PNViewCamera.RaiseUpdated();
                foreach (var fade in scene.GetRootGameObjects().Select(o => o.GetComponent<PNStarreaperArrowFade>()).Where(x => x != null).ToArray())            // the world's clock stands still here
                { if (!fading.TryGetValue(fade, out float since)) fading[fade] = since = t; if (t - since >= PNStarreaperArrowFade.Duration) { fading.Remove(fade); fade.Dispose(); } else fade.Render(t - since, cam); }
                if (tick % 2 == 0) Shot(Path.Combine(output, (tick / 2).ToString("D3") + ".png"));
            }
            log.Append("end: " + (done ? "done" : "still running") + ", body state " + body.Actor.Animator.BaseState + ", arrows " + arrows + ", failures " + caster.ActionViewFailures); return log.ToString();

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

    // The document of the Starreaper's puppet with the drafts, each played under the state that has its name without the character's prefix. A motion the content already has is left as it is there.
    private static EveContentDocument WithMotions(EveContentDocument document, JArray motions)
    {
        if (document.Json.IndexOf("project_n:starreaper_rain_charge", StringComparison.Ordinal) < 0 || document.Json.IndexOf("visualMotionSets", StringComparison.Ordinal) < 0) return document;
        var root = JObject.Parse(document.Json); var ext = (JObject)root["extensions"]["project_n"];
        foreach (var motion in motions)
        {
            string id = (string)motion["id"]; if (((JArray)ext["visualMotions"]).Any(m => (string)m["id"] == id)) continue;
            ((JArray)ext["visualMotions"]).Add(motion); ext["visualMotionSets"][0]["states"][id.Substring("project_n:starreaper_".Length)] = id;
        }
        return new EveContentDocument(document.Name, root.ToString(), document.ContentNamespace, document.IsMetadata, document.Dependencies, document.RequiresStage);
    }
}
#endif
