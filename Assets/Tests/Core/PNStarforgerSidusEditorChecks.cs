#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// The Starforger's Sidus skills (Docs/StarSidusSkillsPlan.md, SS2): the REAL Actions and projectiles on a real prefab with a real floor, a wall and targets that have a player's body, in a disposable scene;
// then their views placed by age alone. Not covered here: the enemy's own decisions, a network, a rendered frame.
public static class PNStarforgerSidusEditorChecks
{
    // Flat land everywhere: the jump asks the walkable map of its world before it starts.
    private sealed class FlatLand : IPNNavigationSource
    {
        public int Width => 48; public int Depth => 48; public float CellSize => .5f; public float OriginX => -12f; public float OriginZ => -12f; public bool IsFlat => true;
        public int Tag(int x, int z) => 0; public uint GroundMask => 1u; public uint MaskOf(PNLocomotionDefinition locomotion) => 1u; public bool Blocks(int x, int z) => BlocksFor(x, z, 1u);
        public bool BlocksFor(int x, int z, uint mask) => x < 0 || z < 0 || x >= Width || z >= Depth;
    }
    // The navigation of a play lives on an object that outlasts scenes, which Edit Mode cannot make: the same service without that object, with the one lease the jump asks.
    internal static Action Walkable(EveWorldContext world)
    {
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        var type = typeof(PNWorldNavigation); System.Reflection.FieldInfo Field(string name) => type.GetField(name, Hidden) ?? throw new MissingFieldException(type.Name, name);
        var service = (PNWorldNavigation)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type); var worker = new PNGridPathWorker(); var leases = new Dictionary<EveWorldContext, PNWorldNavigationLease>();
        Field("session").SetValue(service, world.Session); Field("worker").SetValue(service, worker); Field("worlds").SetValue(service, leases);
        var lease = new PNWorldNavigationLease(service, world, new FlatLand()); lease.ReadCells(); lease.Publish(); leases.Add(world, lease);
        var sessions = (Dictionary<EveSessionContext, PNWorldNavigation>)Field("sessions").GetValue(null); sessions.Add(world.Session, service);
        return () => { sessions.Remove(world.Session); worker.Stop(); };
    }

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required");
        Scene scene = default; bool started = false; int n = 0; var made = new List<GameObject>(); PNProjectileManager projectiles = null; Action unwalkable = null;
        void Check(bool ok, string what) { if (!ok) throw new Exception("Starforger Sidus check " + n + ": " + what); n++; }
        try
        {
            var docs = new PNGameContentSource(Application.streamingAssetsPath + "/BaseContent", "unused", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNWorldFixtureModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starforger-sidus")); PNVisualPacks.Set("project_n", Application.streamingAssetsPath + "/BaseContent");
            var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); Check(world.CanExecute, "(the fixture world is ready)"); unwalkable = Walkable(world); scene = world.PhysicsOwner;
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus check managers")); managers.AddComponent<PNAreaManager>().Initialize(EveRegistrySession.Context);
            projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(EveRegistrySession.Context, new PNProjectileProfile { MaxActive = 20 }); projectiles.ManualAdvance = true;

            var floor = Put(new GameObject("Sidus check floor")); floor.layer = 13; floor.transform.position = new Vector3(0, -.075f, 0); floor.AddComponent<BoxCollider>().size = new Vector3(24, .15f, 24);
            var go = Put(UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starforger/Prefab/Starforger.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978610), EveId.Parse("project_n:starforger"), 0); go.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starforger")), hub);
            // A real player's body: 0.4 m tall, on the floor.
            PNStat Dummy(string name, int id)
            {
                var d = Put(new GameObject(name)); d.SetActive(false); var who = d.AddComponent<EveEntityIdentity>(); who.Assign(new EveEntityId(id), EveId.Parse("project_n:eve"), 0); who.BindWorld(world, "chunk-0"); var s = d.AddComponent<PNPlayerStat>().AsPlayer(); d.AddComponent<Rigidbody>().isKinematic = true;
                var c = d.AddComponent<CapsuleCollider>(); c.radius = .11f; c.height = .4f; c.center = Vector3.up * .06f; d.layer = PNLayers.Player; d.AddComponent<EveEntityLoader>().Load(hub); d.SetActive(true);
                s.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); s.SetCurrent(PNContentIds.Health, s.GetMax(PNContentIds.Health)); return s;
            }
            var a = Dummy("Sidus dummy A", 978611); var b = Dummy("Sidus dummy B", 978612); var gone = Dummy("Sidus dummy C", 978613); PNStat aimed = a; var skill = go.GetComponent<PNStarforgerSkill>(); var stat = go.GetComponent<PNEnemyStat>(); var clocks = new[] { a, b };
            float Health(PNStat s) => (float)s.GetCurrent(PNContentIds.Health); Vector3 At(float x, float z = 0f) => new Vector3(x, .14f, z); var far = At(-9, 9);
            stat.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) });

            var forms = new[] { PNStarforgerCombatContent.SlamSidus, PNStarforgerCombatContent.StarSidus, PNStarforgerCombatContent.StrikeStars };
            Check(skill.CanActivateSkill(PNStarforgerCombatContent.Slam) && skill.CanActivateSkill(PNStarforgerCombatContent.Star) && forms.All(f => !skill.CanActivateSkill(f)), "without Sidus only the ordinary skills may be cast");
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(stat)));
            Check(stat.IsSidus && forms.All(f => skill.CanActivateSkill(f)), "a Starherald's blessing opens the three Sidus skills");

            PNSkillAction running = null; PNSkillActionContext context = null; float age = 0; bool over = false;
            void Rest(float seconds) { foreach (var c in clocks) c.AdvanceCombatTime(seconds); }
            void Place(Vector3 self, Vector3 pa, Vector3 pb) { go.transform.position = self; go.GetComponent<Rigidbody>().position = self; a.transform.position = pa; b.transform.position = pb; Physics.SyncTransforms(); Rest(5); }
            void Begin(EveId id, Vector3 direction, Vector3? mark)
            {
                running = skill.CreateAction(id, out context, new[] { aimed }, direction, mark); age = 0; over = false; if (running is IPNSkillMotionAction motion) motion.BindMovementOwner(() => { });
                running.Start(context); using (var frame = skill.BeginActionExecutionFrame(0)) frame.Hold(context); running.Perform(context);
            }
            void Until(float t)
            {
                while (age < t - 1e-4f)
                {
                    float d = Mathf.Min(.01f, t - age); Physics.SyncTransforms();
                    if (!over) using (var frame = skill.BeginActionExecutionFrame(d)) frame.Advance(context, d, 1, step => over = running.AdvanceAuxiliary(step));
                    projectiles.Advance(d); age += d; Rest(d);
                }
            }
            void Done() { if (!over) throw new Exception("the run is still going at " + age); running.Exit(context); running.Dispose(); }
            void Cancelled() { running.Cancel(context); running.Dispose(); }
            int Rings() => scene.GetRootGameObjects().Count(o => o != null && o.activeInHierarchy && o.name == "Starforger slam warning");
            int Flying() => projectiles.Snapshot().Count(x => x.IsRunning);

            // ================= the slam and its hammers =================
            var mark = new Vector3(2, 0, 0); Place(Vector3.zero, At(2), At(3.3f)); float h = Health(a), hb = Health(b); Begin(PNStarforgerCombatContent.Slam, Vector3.right, mark); Until(1.4f); float landing = h - Health(a);
            Check(landing > 0 && Health(b) == hb, "the ordinary slam hits at its landing only what is within 0.7 m (took " + landing + ", the other " + (hb - Health(b)) + ", it stands at " + go.transform.position.ToString("F2") + ", " + ((PNAgentTrajectoryAction)running).Outcome + ")"); h = Health(a); Until(2.0f); Check(!over && Rings() <= 1, "it rests 0.8 s"); Until(2.2f); Check(over && Health(a) == h, "and hits once: no hammer without Sidus"); Done(); Check(Rings() == 0, "nothing is left");

            float above = 0f; Place(Vector3.zero, At(2), At(3.3f)); h = Health(a); hb = Health(b); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(.9f);
            Check(stat.ReceiveDamage(new PNDamage(stat.SessionId, a.EntityId, 5, new[] { PNContentIds.Physical })).Ignored, "it cannot be hurt in the air");
            Until(1.4f); Check(Mathf.Abs(h - Health(a) - landing) < .1f && Vector3.Distance(go.transform.position, mark) < .05f, "the Sidus slam lands the same way (" + landing.ToString("0.0") + ")");
            Check(!stat.ReceiveDamage(new PNDamage(stat.SessionId, a.EntityId, 5, new[] { PNContentIds.Physical })).Ignored, "and is open again between its hammers");
            a.transform.position = At(2.9f); Rest(2); h = Health(a); Until(1.78f); Check(Health(a) == h, "no hit before the first hammer"); Until(1.82f); float one = h - Health(a);
            Check(Mathf.Abs(one - landing * .4f) < landing * .02f && Health(b) == hb, "0.5 s after the landing the first hammer hits 0.9 m away for 120% to the landing's 300%, not 1.3 m away (" + one.ToString("0.0") + ")");
            Rest(2); h = Health(a); Until(2.08f); Check(Vector3.Distance(go.transform.position, mark) < .05f, "it stands where it landed until its second jump"); while (age < 2.345f) { Until(age + .01f); if (go.transform.position.y > .3f) above += .01f; } float along = go.transform.position.x, up = go.transform.position.y;
            Check(along > 2.1f && along < 2.45f && up > .93f && up < 1.03f, "then jumps 1 m high (x " + along.ToString("F2") + ", " + up.ToString("F2") + " m off the floor)");
            Check(!stat.ReceiveDamage(new PNDamage(stat.SessionId, a.EntityId, 5, new[] { PNContentIds.Physical })).Ignored, "and can be hurt during it, unlike in the first jump"); while (age < 2.575f) { Until(age + .01f); if (go.transform.position.y > .3f) above += .01f; } Check(Health(a) == h && Health(b) == hb, "nobody is hit between the two"); Until(2.62f); float two = h - Health(a);
            Check(Vector3.Distance(go.transform.position, new Vector3(2.5f, 0, 0)) < .05f, "0.4 m short of the target (" + go.transform.position.ToString("F2") + ")");
            Check(Mathf.Abs(two - one) < .1f && Mathf.Abs(hb - Health(b) - one) < .1f, "0.8 s after the first hammer the second hits 1.5 m around the new place: both are hit"); h = Health(a); Until(3.35f); Check(!over && Health(a) == h, "it rests 0.8 s after the last"); Until(3.5f); Done(); Check(Rings() == 0, "nothing is left after the cast");

            Place(Vector3.zero, At(2), far); h = Health(a); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.4f); float s1 = h - Health(a); h = Health(a); Until(1.85f); float s2 = h - Health(a); h = Health(a); Until(2.65f); float s3 = h - Health(a); Until(3.6f); Done();
            string stays = s1.ToString("0.0") + " + " + s2.ToString("0.0") + " + " + s3.ToString("0.0"); Check(s1 > 0 && s2 > 0 && s3 > 0 && s2 <= one + .1f && s3 <= one + .1f, "someone who never leaves is hit by all three, the later ones by the ordinary iframe rule (" + stays + ")");

            // The step: at most 1.5 m, to a place locked 0.7 s before the blow, never into a wall or off the floor.
            void Step(Vector3 target, float until = 2.62f) { a.transform.position = target; Rest(2); Until(1.92f); h = Health(a); Until(until); }
            Place(Vector3.zero, At(2), far); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.4f); Step(At(5.2f)); Check(Vector3.Distance(go.transform.position, new Vector3(3.5f, 0, 0)) < .05f && Health(a) == h, "a target 3.2 m away: it goes 1.5 m and no farther, and hits nobody (" + go.transform.position.ToString("F2") + ")"); Until(3.6f); Done();
            Place(Vector3.zero, At(2), far); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.4f); Step(At(2, 1.4f), 1.95f); a.transform.position = At(2, -2f); Until(2.62f); Check(Vector3.Distance(go.transform.position, new Vector3(2, 0, 1)) < .05f && Health(a) == h, "it goes where the target stood when the place was locked (" + go.transform.position.ToString("F2") + ")"); Until(3.6f); Done();
            Place(Vector3.zero, At(2), far); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.4f); Step(At(2.9f), 2.2f); while (age < 2.62f) { a.transform.position += Vector3.right * .03f; Until(age + .01f); }
            Check(Health(a) == h, "someone 0.4 m from the new place who walks off at 3 m/s 0.3 s after the ring shows is out of it"); Until(3.6f); Done();
            var stop = Put(new GameObject("Sidus check step wall")); stop.layer = LayerMask.NameToLayer("Wall"); stop.AddComponent<BoxCollider>().size = new Vector3(.12f, 2, 6); stop.transform.position = new Vector3(3, 1, 0);
            Place(Vector3.zero, At(2), far); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.4f); Step(At(3.4f)); Check(go.transform.position.x > 2.4f && go.transform.position.x < 2.85f && Mathf.Abs(go.transform.position.y) < .03f, "a wall 1 m away: it stops in front of it, on the floor (" + go.transform.position.ToString("F2") + ")"); Until(3.6f); Done(); UnityEngine.Object.DestroyImmediate(stop); Physics.SyncTransforms();
            var edge = new Vector3(11, 0, 0); Place(new Vector3(9, 0, 0), At(11), At(12.2f)); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, edge); Until(1.9f); hb = Health(b); Step(At(13.5f)); Check(Vector3.Distance(go.transform.position, edge) < .05f && Health(b) < hb, "no floor on the way: it hammers where it stands (" + go.transform.position.ToString("F2") + ")"); Until(3.6f); Done();
            aimed = gone; Place(Vector3.zero, far, far); gone.transform.position = At(2); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.4f); gone.SetCurrent(PNContentIds.Health, 0); Check(gone.IsDead, "(the target dies)"); a.transform.position = At(3.2f); Step(At(3.2f)); Check(Vector3.Distance(go.transform.position, mark) < .05f && Health(a) < h, "with nobody to follow it hammers where it stands"); Until(3.6f); Done(); aimed = a; gone.transform.position = far;
            foreach (var (when, left) in new[] { (.3f, 0), (.9f, 0), (1.5f, 1), (2.0f, 2), (2.35f, 2) })
            {
                Place(Vector3.zero, At(2), far); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(when); Rest(2); h = Health(a); Cancelled(); Rest(2);
                Check(Rings() == 0 && Health(a) == h && !stat.ReceiveDamage(new PNDamage(stat.SessionId, a.EntityId, 5, new[] { PNContentIds.Physical })).Ignored, "stopped at " + when + " s (" + left + " blows given): no hammer comes after, no ring stays, and it can be hurt");
            }
            stat.SetSource(EveId.Parse("test:reach"), new[] { new EveStatModifier(PNContentIds.MeleeScale, 1d, 1) }); Place(Vector3.zero, At(2), At(4.7f)); hb = Health(b); Begin(PNStarforgerCombatContent.SlamSidus, Vector3.right, mark); Until(1.9f); Check(Health(b) == hb, "(2.7 m is beyond the first hammer at +100%)");
            Until(2.65f); Check(Health(b) < hb, "melee_scale widens the hammers like the landing (2.7 m at +100%)"); Until(3.6f); Done(); stat.RemoveSource(EveId.Parse("test:reach"));

            // ================= the struck stars =================
            Place(Vector3.zero, At(3), far); h = Health(a); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(1.48f); Check(Flying() == 0 && Health(a) == h, "forging takes 1 s and the first star is hit 0.5 s later"); Until(1.51f);
            var star = projectiles.Snapshot().Single(x => x.IsRunning); Check(star.DefinitionId == PNStarforgerCombatContent.Ingot && Vector3.Angle(star.Forward, Vector3.right) < .5f && star.Position.x > .35f && star.Position.x < .55f && Mathf.Abs(star.Position.y - .25f) < .02f, "it leaves from 0.4 m in front of the body, level, toward the target (" + star.Position.ToString("F2") + ")");
            Until(1.98f); float shot = h - Health(a); Check(shot > 0 && Mathf.Abs(shot - landing / 3f) < landing * .02f && Flying() == 0, "it hits once for 100% to the landing's 300% and is gone (" + shot.ToString("0.0") + ")");
            Check(scene.GetRootGameObjects().Select(o => o.GetComponent<PNStarforgerBoltImpact>()).Count(x => x != null && x.HasTail) == 1, "its tail stays behind at the place of the hit");
            Rest(2); a.transform.position = At(0, 3); h = Health(a); Until(2.02f); Check(Vector3.Angle(projectiles.Snapshot().Single(x => x.IsRunning).Forward, Vector3.right) < 2f, "the second one keeps the direction it had 0.1 s before its hit: a target that then moved is missed");
            Until(2.52f); Check(Flying() == 2 && Vector3.Angle(projectiles.Snapshot().Where(x => x.IsRunning).OrderBy(x => x.Position.x).First().Forward, Vector3.forward) < 2f, "the third goes to where the target stands now"); Until(2.95f); Check(Health(a) < h, "and hits it");
            Until(3.05f); Check(!over, "it is open for the 0.6 s rest"); Until(3.15f); Done(); Until(5f); Check(Flying() == 0, "a star that met nobody ends after 8 m");

            Place(Vector3.zero, At(3), far); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(1.42f); h = Health(a); for (float t = 1.42f; t < 2.1f; t += .02f) { if (t < 1.75f) a.transform.position += Vector3.forward * .06f; Until(t + .02f); if (t > 1.88f) break; }
            Check(Health(a) == h, "a target 3 m away that walks aside at 3 m/s once the direction is locked is not hit"); Cancelled(); Until(4f); Check(Flying() == 0, "");
            foreach (float near in new[] { .02f, .12f, .25f, .4f, .6f }) { Place(Vector3.zero, At(near), far); h = Health(a); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(1.6f); Check(Health(a) < h, "a target " + near + " m away is hit"); Cancelled(); Until(4f); }
            Place(Vector3.zero, At(3), At(1.5f)); h = Health(a); hb = Health(b); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(1.98f); Check(Health(b) < hb && Health(a) == h, "someone standing in between takes the star instead"); Cancelled(); Until(4f);

            var wall = Put(new GameObject("Sidus check wall")); wall.layer = LayerMask.NameToLayer("Wall"); wall.AddComponent<BoxCollider>().size = new Vector3(.12f, 2, 3);
            foreach (float x in new[] { .30f, 1.5f }) { wall.transform.position = new Vector3(x, 1, 0); Place(Vector3.zero, At(x + .8f), far); h = Health(a); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(1.95f); Check(Health(a) == h && Flying() == 0, "a wall " + x + " m away stops the star"); Cancelled(); Until(3f); }
            UnityEngine.Object.DestroyImmediate(wall); Physics.SyncTransforms();

            foreach (var (when, fly) in new[] { (.5f, 0), (1.2f, 0), (1.55f, 1), (2.05f, 1), (2.55f, 1) })
            {
                Place(Vector3.zero, At(5.9f), far); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(when); int air = Flying(); Cancelled(); Check(air >= fly && Flying() == air, "stopped at " + when + " s: a star already hit flies on (" + air + ")");
                Until(when + 1.6f); Check(Flying() == 0, "and no other star is hit"); Check(skill.transform.Find("Starforger forged stars") == null, "the forged ones are gone");
            }
            Place(Vector3.zero, At(5), far); Begin(PNStarforgerCombatContent.StrikeStars, Vector3.right, null); Until(1.55f); a.SetCurrent(PNContentIds.Health, 0); Check(a.IsDead, "(the target dies)"); Until(2.2f); Check(!over && Flying() <= 1, "with nobody left it hits no more stars"); Until(2.4f); Done(); Until(4f);
            Check(skill.ActionViewFailures == 0, "no picture code failed");

            // ================= the pictures, by age alone =================
            PNActionViewBuild Build(EveId id, Vector3? position, double scale = 1) => new PNActionViewBuild(skill, skill.GetData(id), Vector3.right, position, scale);
            Place(Vector3.zero, far, far); bool Driven() => body.Actor.IsDriven;
            var view = (PNStarforgerSlamView)PNStarforgerSlamView.Create(Build(PNStarforgerCombatContent.SlamSidus, mark, 2)); view.Advance(1.2, 1, true); Check(Rings() == 1 && view.Hammer(0) == null, "in the air only the landing's ring is shown");
            int Cracked() => scene.GetRootGameObjects().Count(o => o != null && o.activeInHierarchy && o.name == "Starforger ground cracks");
            view.Fact(PNStarforgerSlamView.LandFact, new[] { 1d }, 1.3); view.Advance(1.4, 1, false); Check(view.Cracks == null && Cracked() == 0, "the floor is whole before the first hammer"); Check(view.Hammer(0) != null && Mathf.Abs(view.Hammer(0).Radius - 2.2f) < 1e-3f && !view.Hammer(0).Impacted && view.Hammer(1) == null, "after the landing the first hammer's ring fills, as wide as its hit");
            view.Advance(1.85, 1, false); Check(view.Hammer(0).Impacted && view.Hammer(1) == null && Driven(), "it bursts on its beat");
            Check(Cracked() == 1 && view.Cracks.Reach > .5f && view.Cracks.Reach <= 2.2f, "the first hammer cracks the floor, no farther than it hits (" + view.Cracks.Reach + ")"); view.Advance(1.95, 1, false); Check(view.Hammer(1) == null, "the second ring waits until it is told where the step goes");
            foreach (var junk in new[] { new double[0], new[] { 3d } }) view.Fact(PNStarforgerSlamView.StepFact, junk, 1.95); view.Advance(1.97, 1, false); Check(view.Hammer(1) == null, "half a place is no place"); var there = new Vector3(3, 0, .5f);
            view.Fact(PNStarforgerSlamView.StepFact, new[] { 3d, 0, .5 }, 1.98); view.Fact(PNStarforgerSlamView.StepFact, new[] { 9d, 0, 9 }, 2.0); view.Advance(2.1, 1, false); Check(view.IsState(PNStarforgerSlamView.StepFact) && !view.IsState(PNStarforgerSlamView.LandFact) && view.Hammer(1) != null && Mathf.Abs(view.Hammer(1).Radius - 3f) < 1e-3f && Vector3.Distance(view.Hammer(1).Centre, there) < 1e-3f && !view.Hammer(1).Impacted, "then it fills there, as wide as its hit; the first word counts");
            Check(Mathf.Abs(view.Cracks.Reach - 2.2f) < 1e-3f && view.LastCracks == null, "the first cracks stay where they are");
            view.Hide(); Check(Rings() == 0 && Cracked() == 0, "a hidden view shows no ring and no crack"); view.Advance(2.65, 1, false); Check(view.Hammer(1).Impacted && view.LastCracks != null && view.LastCracks.Reach > .5f && view.LastCracks.Reach <= 3f && Mathf.Abs(view.Cracks.Reach - 2.2f) < 1e-3f, "the second bursts on its beat and breaks the floor of its own place, the first cracks grow no more"); view.Advance(2.9, 1, false); Check(Mathf.Abs(view.LastCracks.Reach - 3f) < 1e-3f, "to its own reach"); Check(view.Hammer(0) == null, "a burst that is over is taken away"); view.End(PNActionViewEnd.Completed); Check(Rings() == 0 && Cracked() == 0 && !Driven(), "End leaves nothing");
            var late = (PNStarforgerSlamView)PNStarforgerSlamView.Create(Build(PNStarforgerCombatContent.SlamSidus, mark)); late.Fact(PNStarforgerSlamView.StepFact, new[] { 3d, 0, .5 }, 1.9); late.Advance(2.0, 1, true); Check(late.Landed && late.Hammer(1) != null && !late.Hammer(1).Impacted && Vector3.Distance(late.Hammer(1).Centre, there) < 1e-3f, "a machine that begins to look between the hammers sees the ring of the next one, where it will fall"); Check(Cracked() == 1 && Mathf.Abs(late.Cracks.Reach - 1.1f) < 1e-3f, "and the floor the first one broke"); late.End(PNActionViewEnd.Cancelled); Check(Rings() == 0 && Cracked() == 0, "and a stopped run leaves none");
            var untold = (PNStarforgerSlamView)PNStarforgerSlamView.Create(Build(PNStarforgerCombatContent.SlamSidus, mark)); untold.Advance(2.5, 1, true); Check(untold.Hammer(1) == null, ""); untold.Advance(2.62, 1, false); Check(untold.Hammer(1).Impacted && Vector3.Distance(untold.Hammer(1).Centre, go.transform.position) < .05f, "a machine that was never told shows the blow where the body stands"); untold.End(PNActionViewEnd.Completed);
            var plainView = (PNStarforgerSlamView)PNStarforgerSlamView.Create(Build(PNStarforgerCombatContent.Slam, mark)); plainView.Fact(PNStarforgerSlamView.StepFact, new[] { 3d, 0, .5 }, 1.0); plainView.Advance(1.6, 1, true); Check(plainView.Hammer(0) == null && Cracked() == 0, "the ordinary slam has no step to be told"); plainView.End(PNActionViewEnd.Completed);
            var blocked = (PNStarforgerSlamView)PNStarforgerSlamView.Create(Build(PNStarforgerCombatContent.SlamSidus, mark)); blocked.Advance(.7, 1, true); blocked.Fact(PNStarforgerSlamView.LandFact, new[] { 0d }, .9); blocked.Advance(1.9, 1, false); Check(blocked.Hammer(0) == null && blocked.Cracks == null && Cracked() == 0, "a jump that never landed shows no hammer and breaks no floor"); blocked.End(PNActionViewEnd.Cancelled);

            var strikes = (PNStarforgerStrikeView)PNStarforgerStrikeView.Create(Build(PNStarforgerCombatContent.StrikeStars, null)); strikes.Advance(.1, 1, true); Check(strikes.IsState(PNStarforgerStrikeView.AimFact) && Driven() && strikes.Stars != null && !strikes.Stars.Aimed(0), "forging: the body is driven, no star knows its way yet");
            strikes.Fact(PNStarforgerStrikeView.AimFact, new[] { 0d, 0, 1, 0 }, 1.2); strikes.Advance(1.3, 1, false); Check(strikes.Stars.Aimed(0) && Vector3.Angle(strikes.Stars.Way(0, 1.3f), Vector3.forward) < .1f, "the star comes forward the way it is told");
            strikes.Fact(PNStarforgerStrikeView.AimFact, new[] { 0d, 1, 0, 1 }, 1.4); strikes.Advance(1.49, 1, false); Check(Vector3.Angle(strikes.Stars.Way(0, 1.49f), Vector3.right) < .1f && Vector3.Distance(strikes.Stars.StrikePoint(0, 1.49f), new Vector3(.4f, .25f, 0)) < .01f, "and is hit where the projectile starts, along the locked way");
            foreach (var junk in new[] { new[] { 3d, 1, 0, 1 }, new[] { -1d, 1, 0, 1 }, new[] { 1d, 0, 0, 1 }, new[] { 1d } }) strikes.Fact(PNStarforgerStrikeView.AimFact, junk, 1.5); Check(!strikes.Stars.Aimed(1), "a fact that names no star or no way changes nothing");
            strikes.Hide(); strikes.Advance(2.4, 1, false); strikes.End(PNActionViewEnd.Completed); Check(go.transform.Find("Starforger forged stars") == null && !Driven(), "End leaves nothing");
            return "PASS " + n + " Starforger Sidus checks (landing " + landing.ToString("0.0") + ", hammer " + one.ToString("0.0") + ", struck star " + shot.ToString("0.0") + "; never leaving: " + stays + "; its feet are above 0.3 m for " + above.ToString("0.00") + " s of the second jump); enemy decisions and network not covered";
        }
        finally
        {
            // Edit Mode calls no OnDestroy: a contact still on its way out would keep listening to the camera after its scene is gone.
            try { foreach (var contact in Resources.FindObjectsOfTypeAll<PNStarforgerBoltImpact>()) if (contact.gameObject.scene.IsValid()) contact.Dispose(); projectiles?.Shutdown(); unwalkable?.Invoke(); foreach (var o in made) { var loader = o != null ? o.GetComponent<EveEntityLoader>() : null; if (loader != null) { loader.Unload(); o.GetComponent<EveEntityIdentity>().ResetIdentity(); } } if (started) EveRegistrySession.End(); }
            finally { foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        }
    }
}
#endif
