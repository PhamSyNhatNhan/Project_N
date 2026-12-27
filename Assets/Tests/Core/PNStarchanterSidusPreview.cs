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

// Pictures of the Starchanter's blows and its Sidus skills (Docs/StarSidusSkillsPlan.md, SS3): the REAL Actions, projectile and blast on a real prefab with a real floor, one numbered frame per 1/30 s. Edit Mode, throw-away
// world, no network, no AI. Body motions that are still drafts are read from a file and added to the documents in memory only: nothing is written into the content.
public static class PNStarchanterSidusPreview
{
    private sealed class View : IPNViewCameraService { public Camera Camera; public Camera ViewCamera => Camera; public PNCameraOrientation Orientation => new PNCameraOrientation(38, 0, false); public event Action Updated { add { } remove { } } }

    // Writes the source materials and the export prefab of the look again (Assets/VFX/AllIn1/.../StarchanterTone) and exports them to Resources/PNVfx/StarchanterTone; needs the local All In 1 pack.
    public static string Author()
    {
        const string Textures = "Assets/Pack/AllIn1VfxToolkit/Demo & Assets/Textures/", Authored = "Assets/VFX/AllIn1/Materials/StarchanterTone", Prefab = "Assets/VFX/AllIn1/Prefabs/StarchanterTone.prefab", Own = "Assets/VFX/AllIn1/Textures/Starchanter/", Atlas = Own + "ToneAtlas.png";
        Directory.CreateDirectory(Authored); AssetDatabase.Refresh(); var root = new GameObject("StarchanterTone");
        try
        {
            Texture2D Tex(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(path) ?? throw new FileNotFoundException(path); var noise = Tex(Textures + "Noise/Noise17.png"); int order = 0;
            // `fade`: the vertex alpha dissolves the shape through a noise; without it the alpha is plain brightness.
            foreach (var (name, texture, from, full, fade) in new[] { ("Under", Own + "StrokeBody.png", .10f, 1f, true), ("Floor", null, 0f, 0f, false), ("Beam", Textures + "Trails/ToonBeamTrail3.png", .05f, .95f, false), ("Blade", Own + "StrokeBody.png", .03f, .92f, true), ("Edge", Textures + "Trails/SlashCore5.png", .30f, .72f, true), ("Light", null, 0f, 0f, false) })
            {
                string path = Authored + "/" + name + ".mat"; var material = AssetDatabase.LoadAssetAtPath<Material>(path); if (material == null) { material = new Material(Shader.Find("AllIn1Vfx/AllIn1VfxURP")); AssetDatabase.CreateAsset(material, path); }
                foreach (var keyword in material.shaderKeywords) material.DisableKeyword(keyword); material.SetTexture("_MainTex", Tex(texture ?? Atlas));
                if (texture != null)
                {
                    foreach (var keyword in new[] { "SHAPE1SHAPECOLOR_ON", "ALPHASMOOTHSTEP_ON" }) material.EnableKeyword(keyword); material.SetFloat("_AlphaStepMin", from); material.SetFloat("_AlphaStepMax", full);
                    if (fade) { material.EnableKeyword("FADE_ON"); material.SetTexture("_FadeTex", noise); material.SetTextureScale("_FadeTex", new Vector2(3f, 1f)); material.SetFloat("_FadeTransition", .22f); material.SetFloat("_FadeAmount", -.1f); }
                }
                material.SetFloat("_SrcMode", 5f); material.SetFloat("_DstMode", 10f); material.SetFloat("_CullingOption", 0f); material.SetFloat("_ZWrite", 0f); material.renderQueue = name == "Floor" ? 2990 : 3000 + order; order++;      // what lies on the floor is under everybody who stands on it
                EditorUtility.SetDirty(material); var child = new GameObject(name); child.transform.SetParent(root.transform, false); child.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
            AssetDatabase.SaveAssets(); PrefabUtility.SaveAsPrefabAsset(root, Prefab);
        }
        finally { Object.DestroyImmediate(root); }
        // Through reflection: the exporter lives in the editor assembly of the game, which the checks do not reference.
        var exporter = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("PNVfxExporter")).First(x => x != null); return (string)exporter.GetMethod("Export").Invoke(null, new object[] { Prefab, "StarchanterTone" });
    }

    // `skill`: "strike", "combo", "leap", "throw", "boost" or "heal". `dodge`: the target walks out of every blow, or aside from the fork and out of its ring. `heading`: where the fight points, in degrees (0 = to the right of the picture, 90 = away from the camera).
    // `pale`: a near-white floor. `far`: the arena's camera instead of a closer one. `reach`: the size of the blows, hit and picture alike (melee_scale).
    public static string Run(string skill, bool dodge, string motionFile, string output, float heading = 0f, bool pale = false, bool far = false, float reach = 1f)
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
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starchanter-sidus-preview"));
            var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); unwalkable = PNStarforgerSidusEditorChecks.Walkable(world); var scene = world.PhysicsOwner;
            foreach (var filler in scene.GetRootGameObjects()) filler.SetActive(false);            // the fixture world brings its own pale floor
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus preview managers")); managers.AddComponent<PNAreaManager>().Initialize(session); blasts = managers.AddComponent<PNBlastManager>(); blasts.Initialize(session); projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(session, new PNProjectileProfile { MaxActive = 20 }); projectiles.ManualAdvance = true;

            var id = EveId.Parse("project_n:starchanter_" + (skill == "boost" || skill == "heal" ? skill + "_sidus" : skill)); bool ranged = skill == "throw", self = skill == "boost" || skill == "heal"; float away = skill == "strike" ? 1.0f : skill == "combo" ? 1.9f : skill == "leap" ? 2.6f : ranged ? 3.4f : skill == "heal" ? 2.9f : 1.6f, seconds = skill == "strike" ? 1.3f : skill == "combo" ? 3.2f : skill == "leap" ? 2.3f : ranged ? 2.6f : skill == "heal" ? 3.3f : 1.9f; var turn = Quaternion.AngleAxis(-heading, Vector3.up); var floorTone = pale ? new Color(.86f, .85f, .80f) : new Color(.42f, .40f, .52f);
            var node = Put(new GameObject("Sidus preview camera")); var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = floorTone; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            rt = new RenderTexture(960, 600, 24); rt.Create(); cam.targetTexture = rt; cam.fieldOfView = far ? 38 : ranged ? 31 : skill == "combo" || skill == "heal" ? 28 : 22;
            var centre = turn * new Vector3(ranged ? 1.9f : skill == "combo" ? 1.15f : skill == "leap" ? 1.3f : self ? .3f : .5f, .25f, 0); cam.transform.SetPositionAndRotation(centre + Quaternion.Euler(38, 0, 0) * Vector3.back * 6.73f, Quaternion.Euler(38, 0, 0));
            view.Camera = cam; PNViewCamera.Register(view); PNHeraldArt.PreviewCamera = cam; PNHeraldArt.PreviewScene = scene;

            var plane = Put(GameObject.CreatePrimitive(PrimitiveType.Plane)); Object.DestroyImmediate(plane.GetComponent<Collider>()); plane.transform.localScale = new Vector3(3, 1, 3);
            tone = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; tone.SetColor("_BaseColor", floorTone); tone.SetFloat("_ZWrite", 0); tone.renderQueue = 1000; plane.GetComponent<MeshRenderer>().sharedMaterial = tone;
            var ground = Put(new GameObject("Sidus preview floor")); ground.layer = 13; ground.transform.position = new Vector3(0, -.075f, 0); ground.AddComponent<BoxCollider>().size = new Vector3(20, .15f, 20);

            var go = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starchanter/Prefab/Starchanter.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978910), EveId.Parse("project_n:starchanter"), 0); go.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starchanter")), hub); body.Actor.HideStrings(); body.Actor.Play("idle", true);
            var enemy = go.GetComponent<PNEnemyStat>(); enemy.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0), new EveStatModifier(PNContentIds.MeleeScale, reach - 1d, 1) });
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(enemy)));
            var size = PNBodyScale.Ensure(go); for (int i = 0; i < 40; i++) size.Tick(1f / 60f); crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(enemy, hub.Buffs().Get(PNSidusBuffContent.Star), scope));

            var dummy = Put(new GameObject("Sidus preview target")); dummy.SetActive(false); dummy.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(978911), EveId.Parse("project_n:eve"), 0); dummy.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0");
            var target = dummy.AddComponent<PNPlayerStat>().AsPlayer(); dummy.AddComponent<Rigidbody>().isKinematic = true; var hull = dummy.AddComponent<CapsuleCollider>(); hull.radius = .11f; hull.height = .4f; hull.center = Vector3.up * .06f; dummy.layer = PNLayers.Player;
            dummy.AddComponent<EveEntityLoader>().Load(hub); dummy.SetActive(true); target.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); target.SetCurrent(PNContentIds.Health, target.GetMax(PNContentIds.Health));
            var look = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab"))); look.SetActive(false); foreach (var b in look.GetComponents<MonoBehaviour>()) b.enabled = false;
            foreach (var c in look.GetComponentsInChildren<Collider>(true)) c.enabled = false; float drop = look.GetComponent<CapsuleCollider>() is CapsuleCollider lc ? lc.center.y - lc.height * .5f : 0f;
            look.SetActive(true); var lookBody = look.GetComponent<PNVisualBody>(); lookBody.Begin(hub.Characters.Get(EveId.Parse("project_n:gura")), hub); lookBody.Actor.HideStrings(); lookBody.Actor.SetFacingLeft(heading < 90 || heading > 270); lookBody.Actor.Play("idle", true);

            // The heal is given to a wounded friend some way off, and to the Starchanter itself.
            PNEnemyStat friend = null; PNVisualBody friendBody = null; if (skill == "heal")
            {
                var other = Put(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starkeeper/Prefab/Starkeeper.prefab"))); other.SetActive(false); other.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978912), EveId.Parse("project_n:starkeeper"), 0);
                other.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); other.GetComponent<EveEntityLoader>().Load(hub); other.SetActive(true); friendBody = other.GetComponent<PNVisualBody>(); friendBody.Begin(hub.Characters.Get(EveId.Parse("project_n:starkeeper")), hub); friendBody.Actor.HideStrings();
                friendBody.Actor.SetFacingLeft(true); friendBody.Actor.Play("idle", true); friend = other.GetComponent<PNEnemyStat>(); friend.SetCurrent(PNContentIds.Health, friend.GetMax(PNContentIds.Health) * .3); other.transform.position = turn * new Vector3(.95f, 0, .15f); other.GetComponent<Rigidbody>().position = other.transform.position;
            }

            Vector3 place = turn * new Vector3(away, 0, 0) + Vector3.up * .14f; var home = skill == "heal" ? turn * new Vector3(-1.5f, 0, -.35f) : Vector3.zero; go.transform.position = home; go.GetComponent<Rigidbody>().position = home; dummy.transform.position = place; Physics.SyncTransforms();
            var caster = go.GetComponent<PNSkill>(); var hand = go.GetComponent<PNStarchanterPresentation>(); hand.Preview(body.Actor, cam); var aim = turn * Vector3.right; if (skill == "heal") enemy.SetCurrent(PNContentIds.Health, enemy.GetMax(PNContentIds.Health) * .3);
            action = caster.CreateAction(id, out context, new[] { friend != null ? friend : self ? enemy : (PNStat)target }, aim, skill == "boost" ? (Vector3?)null : skill == "heal" ? turn * new Vector3(.15f, 0, .15f) : place - Vector3.up * .14f);
            if (action is IPNSkillMotionAction motion) motion.BindMovementOwner(() => { });
            bool over = false; void Step(float d) { using (var frame = caster.BeginActionExecutionFrame(d)) { if (d <= 0f) frame.Hold(context); else frame.Advance(context, d, 1, step => over = action.AdvanceAuxiliary(step)); } }
            const float Before = .3f; float dt = 1f / 60f, total = Before + seconds + .3f, health = (float)target.GetCurrent(PNContentIds.Health); bool cast = false, done = false;
            for (int tick = 0; tick <= total / dt; tick++)
            {
                float t = tick * dt, age = t - Before;
                if (!cast && age >= 0f) { cast = true; body.FaceAction(aim); action.Start(context); Step(0f); action.Perform(context); }
                else if (cast && !done) { if (over) { done = ended = true; action.Exit(context); body.EndAction(); body.Actor.Play("idle", false); } else Step(dt); }
                if (skill == "heal") { go.transform.position = go.GetComponent<Rigidbody>().position; Physics.SyncTransforms(); }            // it teleports its physics body; no physics step runs here to bring the rest along
                projectiles.Advance(dt); blasts.Advance(dt); target.AdvanceCombatTime(dt);
                float left = (float)target.GetCurrent(PNContentIds.Health); if (left < health) { log.Append(age.ToString("0.00") + "s hit " + (health - left).ToString("0.0") + "\n"); health = left; }
                if (cast)
                {
                    var way = Vector3.zero;
                    if (dodge && skill == "strike") { if (age > .12f && age < .5f) way = Vector3.right; }
                    else if (dodge && skill == "combo") { if (age > .22f && age < .55f) way = new Vector3(.8f, 0, -.6f); else if (age > 1.05f && age < 1.6f) way = new Vector3(.75f, 0, .66f); }
                    else if (dodge && skill == "leap") { if (age > .1f && age < .6f) way = new Vector3(.4f, 0, -.9f); }
                    else if (dodge && ranged) { if (age > .42f && age < 1.05f) way = new Vector3(.45f, 0, .9f); }
                    dummy.transform.position += turn * way * 3f * dt; Physics.SyncTransforms();
                }
                look.transform.position = dummy.transform.position - Vector3.up * drop - Vector3.up * .14f; look.transform.position = new Vector3(look.transform.position.x, -drop, look.transform.position.z);
                size.Tick(dt); body.Actor.Tick(dt); lookBody.Actor.Tick(dt); friendBody?.Actor.Tick(dt);
                foreach (var a in new[] { body.Actor, lookBody.Actor, friendBody?.Actor }.Where(x => x != null)) { var f = a.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align(); }
                hand.Advance(dt); crown.Update(new[] { new PNBuffWireState(7, 1, PNSidusBuffContent.Star, PNSidusBuffContent.Star, default, null, false, default, PNBuffClock.Game, 0, 0, 1, 15) }, t + 3); crown.Advance(t + 3); crown.View.Align();
                PNViewCamera.RaiseUpdated();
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

    // The document of the Starchanter's puppet with the drafts, each played under the state that has its name without the character's prefix. A motion the content already has is left as it is there.
    private static EveContentDocument WithMotions(EveContentDocument document, JArray motions)
    {
        if (document.Json.IndexOf("project_n:starchanter_heal_channel", StringComparison.Ordinal) < 0 || document.Json.IndexOf("visualMotionSets", StringComparison.Ordinal) < 0) return document;
        var root = JObject.Parse(document.Json); var ext = (JObject)root["extensions"]["project_n"];
        foreach (var motion in motions)
        {
            string id = (string)motion["id"]; if (((JArray)ext["visualMotions"]).Any(m => (string)m["id"] == id)) continue;
            ((JArray)ext["visualMotions"]).Add(motion); ext["visualMotionSets"][0]["states"][id.Substring("project_n:starchanter_".Length)] = id;
        }
        return new EveContentDocument(document.Name, root.ToString(), document.ContentNamespace, document.IsMetadata, document.Dependencies, document.RequiresStage);
    }
}
#endif
