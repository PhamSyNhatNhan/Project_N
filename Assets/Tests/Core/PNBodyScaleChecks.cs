#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// The live size of a body (PNBodyScale, tag project_n:body_scale) on real components in a disposable preview scene: the Starherald's blessing on a loaded enemy that is drawn as a rig puppet, the capsule that is hit, the feet,
// the way back, a dead body, a sprite body whose feet are below its origin, a summon that is also made bigger, and a body that grows beside a wall.
public static class PNBodyScaleChecks
{
    [MenuItem("Tools/PN/Run Body Scale Checks")]
    private static void Menu() { try { Debug.Log(Run()); } catch (Exception error) { Debug.LogError("Body scale checks failed: " + error); } }

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Body scale checks require idle Edit Mode and a stopped session.");
        var original = SceneManager.GetActiveScene(); bool dirty = original.isDirty; int checks = 0; bool started = false;
        void Check(bool ok, string text) { if (!ok) throw new Exception(text); checks++; }
        bool Near(float a, float b, float e = 1e-4f) => Mathf.Abs(a - b) < e;
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
        PNVisualPacks.Set("project_n", Path.Combine(Application.streamingAssetsPath, "BaseContent"));   // the puppet's pictures
        var preview = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); started = true;
            EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:body_scale"));
            Check(PNSkillScaleState.SelectFactors(hub).Contains(PNContentIds.BodyScale), "the size of a body is one of the factors the authority sends");
            long next = 991200;
            GameObject Root(string name, string character, Vector3 at)
            {
                var root = new GameObject(name); root.SetActive(false); SceneManager.MoveGameObjectToScene(root, preview); root.transform.position = at;
                root.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(++next), EveId.Parse(character), 0); return root;
            }

            // ---- a rig puppet, the real blessing ----
            var body = Root("blessed", "project_n:starkeeper", new Vector3(0, 0, 0));
            var capsule = body.AddComponent<CapsuleCollider>(); capsule.radius = .11f; capsule.height = .4f; capsule.center = new Vector3(0, .2f, 0);
            var stat = body.AddComponent<PNEnemyStat>(); var loader = body.AddComponent<EveEntityLoader>(); var puppet = body.AddComponent<PNVisualBody>();
            puppet.Begin(hub.Characters.Get(EveId.Parse("project_n:starkeeper")), hub); loader.Load(hub); body.SetActive(true);
            var buffs = body.GetComponent<PNBuffManager>(); buffs.Advance(0); var size = PNBodyScale.Ensure(body);
            float h = capsule.height, r = capsule.radius; var c = capsule.center; float bottom = c.y - h * .5f; var feet = puppet.Actor.transform.localPosition;
            size.Tick(0f); Check(size.Shown == 1f && capsule.height == h && puppet.Actor.transform.localScale == Vector3.one, "a body without a modifier keeps its own size and nothing is written");
            void Bless() => buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(stat)));
            Bless(); float top = 1f, last = 1f; bool rising = true; int steps = 0;
            for (; steps < 60 && !(steps > 3 && size.Shown == size.Target); steps++) { size.Tick(1f / 60f); if (size.Shown > top) top = size.Shown; if (steps < 12 && size.Shown < last) rising = false; last = size.Shown; }
            Check(Near(size.Shown, 1.2f) && Near(size.Target, 1.2f), "the blessing makes the body 1.2 times its size (" + size.Shown + ")");
            Check(rising && top > 1.205f && top < 1.25f && steps >= 24 && steps <= 32, "it grows over about 0.45 s with a small overshoot (top " + top + ", " + steps + " frames)");
            Check(Near(capsule.height, h * 1.2f) && Near(capsule.radius, r * 1.2f) && Near(capsule.center.y - capsule.height * .5f, bottom), "the capsule grows with it and its feet stay where they were");
            Check(Near(puppet.Actor.transform.localScale.x, 1.2f) && (puppet.Actor.transform.localPosition - feet).sqrMagnitude < 1e-8f && body.transform.localScale == Vector3.one, "the puppet grows about its feet; the object itself is not scaled");
            var physics = preview.GetPhysicsScene(); var found = new Collider[8]; Physics.SyncTransforms();
            bool Hit(float height) { int n = physics.OverlapSphere(body.transform.position + Vector3.up * (bottom + height), .002f, found, ~0, QueryTriggerInteraction.Collide); for (int i = 0; i < n; i++) if (found[i] == capsule) return true; return false; }
            Check(Hit(h * 1.12f) && !Hit(h * 1.25f), "a blow above the old head lands, one above the new head does not");
            Bless(); for (int i = 0; i < 40; i++) { size.Tick(1f / 60f); Check(Near(size.Shown, 1.2f), "being blessed again does not bounce"); }
            // the end of the blessing
            var handle = buffs.Buffs.Snapshot().First(x => x.Id == PNSidusBuffContent.Star).Handle; buffs.Buffs.Remove(handle, PNBuffEndReason.Dispelled);
            last = size.Shown; bool falling = true; steps = 0;
            for (; steps < 60 && !(steps > 3 && size.Shown == size.Target); steps++) { size.Tick(1f / 60f); if (size.Shown > last + 1e-6f || size.Shown < 1f - 1e-6f) falling = false; last = size.Shown; }
            Check(size.Shown == 1f && falling && steps >= 18 && steps <= 26, "it shrinks back over about 0.35 s without dipping under its own size (" + steps + " frames)");
            Check(capsule.height == h && capsule.radius == r && capsule.center == c && puppet.Actor.transform.localScale == Vector3.one && Hit(h * .9f) && !Hit(h * 1.12f), "every number is exactly what it was");
            // a dead body, a returned one
            Bless(); for (int i = 0; i < 40; i++) size.Tick(1f / 60f);
            stat.SetCurrent(PNContentIds.Health, 0); for (int i = 0; i < 40; i++) size.Tick(1f / 60f);
            Check(stat.IsDead && Near(size.Shown, 1.2f), "a dead body keeps its size");
            size.Clear(); Check(capsule.height == h && capsule.center == c && puppet.Actor.transform.localScale == Vector3.one, "a body given back to its pool has its own size again");
            puppet.Clear();

            // ---- a mod's modifier: bounds, the first value at once ----
            var plain = Root("plain", "project_n:starkeeper", new Vector3(20, 0, 0)); var box = plain.AddComponent<CapsuleCollider>(); box.radius = .1f; box.height = .5f; box.center = new Vector3(0, .25f, 0);
            var plainStat = plain.AddComponent<PNEnemyStat>(); plain.AddComponent<EveEntityLoader>().Load(hub); plain.SetActive(true); plain.GetComponent<PNBuffManager>().Advance(0);
            void Set(double value) => plainStat.SetSource(EveId.Parse("test:size"), new[] { new EveStatModifier(PNContentIds.BodyScale, value, 0) });
            Set(.5); var plainSize = PNBodyScale.Ensure(plain); plainSize.Tick(0f); Check(Near(plainSize.Shown, 1.5f) && Near(box.height, .75f), "a body that is big when it is first seen is big at once");
            Set(50); for (int i = 0; i < 60; i++) plainSize.Tick(1f / 60f); Check(plainSize.Shown == PNBodyScale.Max, "the size has an upper bound");
            Set(-.95); for (int i = 0; i < 60; i++) plainSize.Tick(1f / 60f); Check(plainSize.Shown == PNBodyScale.Min, "and a lower one");
            Set(-1); for (int i = 0; i < 60; i++) plainSize.Tick(1f / 60f); Check(plainSize.Shown == 1f && box.height == .5f, "a size of nothing is refused: the body has its own size");
            // turned round in the middle of growing: no jump
            Set(.2); for (int i = 0; i < 9; i++) plainSize.Tick(1f / 60f); float mid = plainSize.Shown; plainStat.RemoveSource(EveId.Parse("test:size")); float before = mid; bool smooth = mid > 1.02f;
            for (int i = 0; i < 40; i++) { plainSize.Tick(1f / 60f); if (Mathf.Abs(plainSize.Shown - before) > .06f) smooth = false; before = plainSize.Shown; }
            Check(smooth && plainSize.Shown == 1f, "a blessing lost while the body still grows turns it round without a jump");

            // ---- a sprite body whose feet are below its origin (a player, a dummy) ----
            var sprite = Root("sprite body", "project_n:starkeeper", new Vector3(40, 0, 0)); var low = sprite.AddComponent<CapsuleCollider>(); low.radius = .11f; low.height = .4f; low.center = new Vector3(0, .06f, 0);
            var picture = new GameObject("Placeholder", typeof(MeshFilter), typeof(MeshRenderer)); picture.transform.SetParent(sprite.transform, false); picture.transform.localPosition = new Vector3(0, .06f, 0); picture.transform.localScale = new Vector3(.2f, .2f, .2f);
            var spriteSize = PNBodyScale.Ensure(sprite); double given = 1.2; spriteSize.Source = () => given; spriteSize.Tick(0f);
            Check(Near(low.center.y - low.height * .5f, -.14f) && Near(picture.transform.localScale.y, .24f) && Near(picture.transform.localPosition.y, -.14f + .2f * 1.2f), "a body whose feet are 0.14 under its origin grows from its feet, picture and capsule alike");
            given = 1; for (int i = 0; i < 40; i++) spriteSize.Tick(1f / 60f); Check(low.center == new Vector3(0, .06f, 0) && picture.transform.localPosition == new Vector3(0, .06f, 0) && picture.transform.localScale == new Vector3(.2f, .2f, .2f), "and goes back exactly");

            // ---- a summon: made bigger (summon_scale) and big (body_scale) ----
            var pet = Root("summon", "project_n:starkeeper", new Vector3(60, 0, 0)); var petBody = pet.AddComponent<CapsuleCollider>(); petBody.radius = .1f; petBody.height = .4f; petBody.center = new Vector3(0, .2f, 0);
            pet.AddComponent<PNScaleView>().Apply(1.5f); var petSize = PNBodyScale.Ensure(pet); double petGiven = 1.2; petSize.Source = () => petGiven; petSize.Tick(0f); pet.SetActive(true); Physics.SyncTransforms();
            Check(Near(petBody.bounds.size.y, .4f * 1.5f * 1.2f, 1e-3f) && Near(pet.transform.localScale.x, 1.5f), "the size a summon is made with and its live size multiply");
            petSize.Clear(); pet.GetComponent<PNScaleView>().Clear(); Check(pet.transform.localScale == Vector3.one && petBody.height == .4f, "and each gives back its own part");

            // ---- beside a wall ----
            var ground = GameObject.CreatePrimitive(PrimitiveType.Cube); SceneManager.MoveGameObjectToScene(ground, preview); ground.transform.position = new Vector3(80, -.5f, 0); ground.transform.localScale = new Vector3(10, 1, 10);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube); SceneManager.MoveGameObjectToScene(wall, preview); wall.transform.position = new Vector3(80.612f, 1, 0); wall.transform.localScale = new Vector3(1, 2, 10);   // its face at x = 80.112
            var walker = Root("beside a wall", "project_n:starkeeper", new Vector3(80, 0, 0)); var side = walker.AddComponent<CapsuleCollider>(); side.radius = .11f; side.height = .4f; side.center = new Vector3(0, .2f, 0);
            var rigid = walker.AddComponent<Rigidbody>(); rigid.constraints = RigidbodyConstraints.FreezeRotation; rigid.useGravity = true; var walkerSize = PNBodyScale.Ensure(walker); double wide = 1; walkerSize.Source = () => wide; walker.SetActive(true);
            Physics.SyncTransforms(); for (int i = 0; i < 10; i++) physics.Simulate(.02f);
            wide = 1.2; float highest = -1, fastest = 0; for (int i = 0; i < 60; i++) { walkerSize.Tick(.02f); physics.Simulate(.02f); highest = Mathf.Max(highest, rigid.position.y); fastest = Mathf.Max(fastest, rigid.linearVelocity.magnitude); }
            Check(Near(walkerSize.Shown, 1.2f) && rigid.position.x < 79.985f && rigid.position.x > 79.95f && Mathf.Abs(rigid.position.y) < .02f && highest < .03f && fastest < .5f, "a body that grows beside a wall is moved aside by the width it gained, stays on the ground and is not thrown (x " + rigid.position.x + ", y " + rigid.position.y + ", highest " + highest + ", fastest " + fastest + ")");
        }
        finally
        {
            if (started) EveRegistrySession.End();
            EditorSceneManager.ClosePreviewScene(preview);
        }
        Check(SceneManager.GetActiveScene() == original && original.isDirty == dirty, "the authored scene is untouched");
        return "PASS " + checks + " body scale checks";
    }
}
#endif
