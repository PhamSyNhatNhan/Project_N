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

// A behavior that only lists a skill, so a fixture can watch what the runner does with its cooldown.
public sealed class PNSidusFillProbeBehavior : PNEnemyBehavior
{
    public static readonly EveId Skill = EveId.Parse("test:blessed_skill"), Plain = EveId.Parse("test:plain_skill");
    public override IEnumerable<EveId> SkillIds => new[] { Skill, Plain };
    public override void Tick(float delta) { }
}

// The Starkeeper's two Sidus skills and what they stand on (Docs/StarSidusSkillsPlan.md, SS1): the cast gate and the filled cooldown on real components, then the REAL Actions on a real prefab with a real floor,
// walls and targets in a disposable scene. Not covered here: the enemy's own decisions, a network, a rendered frame.
public static class PNStarkeeperSidusEditorChecks
{
    private sealed class ProbeModule : EveIContentModule
    {
        public void Register(EveRegistryHub hub)
        {
            var skills = hub.GetOrCreate<EveSkillDefinition>();
            foreach (var (id, needs) in new[] { (PNSidusFillProbeBehavior.Skill, true), (PNSidusFillProbeBehavior.Plain, false) })
            {
                var data = (JObject)((JObject)skills.Get(PNStarkeeperCombatContent.StarSweep).Data).DeepClone(); data["skill"]["abilities"][0]["id"] = id + "_ready"; if (needs) data["requires"] = new JArray("sidus");
                skills.Register(new EveSkillDefinition(id, data));
            }
        }
        public void RegisterTest(EveRegistryHub hub) { }
    }

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required");
        var scene = EditorSceneManager.NewPreviewScene(); bool started = false; int n = 0; var made = new List<GameObject>();
        void Check(bool ok, string what) { if (!ok) throw new Exception("Starkeeper Sidus check " + n + ": " + what); n++; }
        try
        {
            var docs = new PNGameContentSource(Application.streamingAssetsPath + "/BaseContent", "unused", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new ProbeModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starkeeper-sidus")); PNVisualPacks.Set("project_n", Application.streamingAssetsPath + "/BaseContent");
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }

            // ================= the cooldown of a skill that needs Sidus =================
            var probe = Put(new GameObject("Sidus fill probe")); probe.SetActive(false); probe.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(978500), EveId.Parse("project_n:starkeeper"), 0);
            var probeStat = probe.AddComponent<PNStarkeeperStat>(); probe.AddComponent<Rigidbody>(); var probeHull = probe.AddComponent<CapsuleCollider>(); probeHull.radius = .2f; probeHull.height = 1.4f; probeHull.center = Vector3.up * .7f;
            probe.AddComponent<PNEnemyMove>();     // PNEnemySkill would wait for a map to walk on; the rule under test is its base's
            probe.AddComponent<PNSidusFillProbeBehavior>(); var runner = probe.AddComponent<PNBehaviorSkill>(); probe.AddComponent<EveEntityLoader>().Load(hub); probe.SetActive(true);
            runner.Advance(.1f); Check(runner.Failure == null && runner.ActiveBehaviorId == "default", "the runner runs its behavior (" + runner.Failure?.Message + ")");
            var blessed = runner.Abilities.GetCooldown(EveId.Parse(PNSidusFillProbeBehavior.Skill + "_ready")); var plain = runner.Abilities.GetCooldown(EveId.Parse(PNSidusFillProbeBehavior.Plain + "_ready"));
            Check(blessed.TryConsume() && plain.TryConsume() && !blessed.CanConsume(), "both cooldowns are spent"); runner.Advance(.1f); Check(!blessed.CanConsume(), "and stay spent without Sidus");
            var lease = probeStat.LockSidus("test:a"); runner.Advance(.1f); Check(blessed.CanConsume() && !plain.CanConsume(), "Sidus arriving fills the skill that needs it, and only that one");
            Check(blessed.TryConsume(), "it is cast"); var again = probeStat.LockSidus("test:b"); lease.Dispose(); runner.Advance(.1f); runner.Advance(.1f);
            Check(probeStat.IsSidus && !blessed.CanConsume(), "a blessing renewed before the old one ended fills nothing");
            again.Dispose(); runner.Advance(.1f); Check(!probeStat.IsSidus && !blessed.CanConsume(), "losing it fills nothing");
            using (probeStat.LockSidus("test:c")) { runner.Advance(.1f); Check(blessed.CanConsume(), "a new blessing after a gap fills it again"); }

            // ================= the Starkeeper =================
            var floor = Put(new GameObject("Sidus check floor")); floor.layer = 13; floor.transform.position = new Vector3(0, -.075f, 0); floor.AddComponent<BoxCollider>().size = new Vector3(24, .15f, 24);
            var go = Put(UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starkeeper/Prefab/Starkeeper.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978510), EveId.Parse("project_n:starkeeper"), 0); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starkeeper")), hub);
            PNStat Dummy(string name, int id, bool player = false)
            {
                var d = Put(new GameObject(name)); d.SetActive(false); d.AddComponent<EveEntityIdentity>().Assign(new EveEntityId(id), EveId.Parse("project_n:eve"), 0); var s = d.AddComponent<PNPlayerStat>().AsPlayer(); d.AddComponent<Rigidbody>().isKinematic = true;
                var c = d.AddComponent<CapsuleCollider>(); c.radius = .2f; c.height = 1.4f; c.center = Vector3.up * .7f; if (player) { c.radius = .11f; c.height = .4f; c.center = Vector3.up * .06f; } d.layer = PNLayers.Player; d.AddComponent<EveEntityLoader>().Load(hub); d.SetActive(true);
                s.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); s.SetCurrent(PNContentIds.Health, s.GetMax(PNContentIds.Health)); return s;
            }
            var a = Dummy("Sidus dummy A", 978511); var b = Dummy("Sidus dummy B", 978512); var real = Dummy("Sidus dummy with a player's body", 978513, true); real.transform.position = new Vector3(-9, .14f, 9); var skill = go.GetComponent<PNStarkeeperSkill>(); var stat = go.GetComponent<PNEnemyStat>(); var clocks = new[] { a, b, real };
            float Health(PNStat s) => (float)s.GetCurrent(PNContentIds.Health);
            stat.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) });

            Check(skill.CanActivateSkill(PNStarkeeperCombatContent.StarSweep) && skill.CanActivateSkill(PNStarkeeperCombatContent.StarPoint), "the ordinary skills may be cast");
            Check(!skill.CanActivateSkill(PNStarkeeperCombatContent.StarSweepSidus) && !skill.CanActivateSkill(PNStarkeeperCombatContent.StarPointSidus), "the Sidus forms may not, without Sidus");
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(stat)));
            Check(stat.IsSidus && skill.CanActivateSkill(PNStarkeeperCombatContent.StarSweepSidus) && skill.CanActivateSkill(PNStarkeeperCombatContent.StarPointSidus) && skill.CanActivateSkill(PNStarkeeperCombatContent.StarSweep), "a Starherald's blessing opens them");
            Check(!a.MeetsSkillRequirement(PNSkillMetadata.RequiresSidus) && !stat.MeetsSkillRequirement("anything"), "a player is never Sidus, and a word nobody answers is not met");

            // The run of one cast: `at` is called before each step with the age of the run. Every clock of the targets runs too, so an iframe ends in time.
            PNSkillAction running = null; PNSkillActionContext context = null; float age = 0; bool over = false; int owners = 0;
            void Place(Vector3 self, Vector3 pa, Vector3 pb)
            {
                go.transform.position = self; go.GetComponent<Rigidbody>().position = self; a.transform.position = pa; b.transform.position = pb; Physics.SyncTransforms(); foreach (var c in clocks) c.AdvanceCombatTime(5);
            }
            void Begin(EveId id, Vector3 direction, Vector3? mark)
            {
                running = skill.CreateAction(id, out context, new[] { a }, direction, mark); age = 0; over = false; owners = 0; if (running is IPNSkillMotionAction motion) motion.BindMovementOwner(() => owners++);
                running.Start(context); using (var frame = skill.BeginActionExecutionFrame(0)) frame.Hold(context); running.Perform(context);
            }
            void Until(float t, float dt = .01f)
            {
                while (!over && age < t - 1e-4f) { float d = Mathf.Min(dt, t - age); Physics.SyncTransforms(); using (var frame = skill.BeginActionExecutionFrame(d)) frame.Advance(context, d, 1, step => over = running.AdvanceAuxiliary(step)); age += d; foreach (var c in clocks) c.AdvanceCombatTime(d); }
            }
            void Done() { if (!over) throw new Exception("the run is still going at " + age); running.Exit(context); running.Dispose(); }
            void Cancelled() { running.Cancel(context); running.Dispose(); }
            int Marks() => scene.GetRootGameObjects().Count(o => o != null && o.name.StartsWith("Starkeeper ") && o.GetComponent<EveEntityLoader>() == null);
            bool Free() { var probeAction = skill.CreateAction(PNStarkeeperCombatContent.StarPoint, out var pc, new[] { a }, Vector3.right, go.transform.position + Vector3.right); try { ((PNAgentTrajectoryAction)probeAction).BindMovementOwner(() => { }); probeAction.Start(pc); return ((PNAgentTrajectoryAction)probeAction).Outcome == PNMotionOutcome.Running; } finally { probeAction.Cancel(pc); probeAction.Dispose(); } }

            // ---- the thrust ----
            var far = new Vector3(-8, 0, 0);
            Place(Vector3.zero, new Vector3(1f, 0, 0), far); float h = Health(a); Begin(PNStarkeeperCombatContent.StarSweepSidus, Vector3.right, null);
            Until(.41f); float first = h - Health(a); Check(first > 0, "the first sweep hits as before"); Until(.74f); h = Health(a); Until(.76f); float second = h - Health(a); Check(second > first * 1.3f, "the second sweep hits in full");
            Check(scene.GetRootGameObjects().Any(o => o.name == "Starkeeper thrust"), "the strip is shown from the second sweep on");
            a.transform.position = go.transform.position + new Vector3(0, 0, 1.8f); foreach (var c in clocks) c.AdvanceCombatTime(2); Until(.94f); h = Health(a); Until(1.14f); Check(Health(a) == h, "no hit during the 0.4 s warning");
            Until(1.16f); float thrust = h - Health(a); Check(thrust > first * 1.5f && thrust < first * 1.75f, "the thrust follows the target until 0.2 s before it lands, 1.8 m away, 130% to the first sweep's 80% (" + first.ToString("0.0") + " -> " + thrust.ToString("0.0") + ")");
            Check(!scene.GetRootGameObjects().Any(o => o.name == "Starkeeper thrust"), "the strip is gone once it lands"); h = Health(a); Until(1.70f); Check(!over && Health(a) == h, "it hits once and the Starkeeper is open for the 0.6 s recovery"); Until(1.8f); Done(); Check(Marks() == 0, "nothing is left after the cast");

            Place(Vector3.zero, new Vector3(1f, 0, 0), new Vector3(2.9f, 0, 0)); Begin(PNStarkeeperCombatContent.StarSweepSidus, Vector3.right, null); Until(.96f); float hb = Health(b); var self = go.transform.position; h = Health(a);
            a.transform.position += Vector3.forward * .6f; Until(1.16f); Check(Health(a) == h, "0.6 m to the side after the direction locked: dodged"); Check(go.transform.position == self, "the Starkeeper thrusts on the spot");
            Check(Health(b) < hb == (b.transform.position.x - .2f < self.x + 2.2f), "someone else in the strip is hit up to its 2.2 m"); Until(2f); Done();
            Place(Vector3.zero, new Vector3(1f, 0, 0), far); Begin(PNStarkeeperCombatContent.StarSweepSidus, Vector3.right, null); Until(1.14f); h = Health(a); Until(1.16f); float damped = h - Health(a);
            Check(Math.Abs(damped - thrust * .3f) < .1f, "right after a sweep that landed, the target's own iframe leaves 30% of the thrust (" + damped.ToString("0.0") + ")"); Until(2f); Done();
            Place(Vector3.zero, new Vector3(1f, 0, 0), far); Begin(PNStarkeeperCombatContent.StarSweepSidus, Vector3.right, null); Until(1.05f); foreach (var c in clocks) c.AdvanceCombatTime(2); h = Health(a); Cancelled(); Check(Health(a) == h && Marks() == 0, "a cast cancelled during the warning hurts nobody and leaves no strip");
            stat.SetSource(EveId.Parse("test:reach"), new[] { new EveStatModifier(PNContentIds.MeleeScale, 1d, 1) }); Place(Vector3.zero, new Vector3(1f, 0, 0), far); Begin(PNStarkeeperCombatContent.StarSweepSidus, Vector3.right, null); Until(.9f); a.transform.position = go.transform.position + Vector3.right * 4f; foreach (var c in clocks) c.AdvanceCombatTime(2);
            h = Health(a); Until(1.16f); Check(Health(a) < h, "melee_scale lengthens the thrust like the sweeps (4 m at +100%)"); Until(2f); Done(); stat.RemoveSource(EveId.Parse("test:reach"));

            // ---- the second lunge ----
            var mark1 = new Vector3(2, 0, 0); var start = Vector3.zero; Place(start, mark1, far); h = Health(a); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, mark1); var trajectory = (PNAgentTrajectoryAction)running;
            Until(1.29f); Check(go.transform.position == start && Health(a) == h, "it stands still for the first charge (1.3 s)"); a.transform.position = new Vector3(2, 0, 2.5f); Until(1.57f);
            Check(Vector3.Distance(go.transform.position, mark1) < .05f && Health(a) == h, "the first lunge goes to the first star; the target has left"); var here = go.transform.position;
            Until(2.08f); Check(go.transform.position == here, "it charges again for 0.55 s"); Check(scene.GetRootGameObjects().Count(o => o.name == "Starkeeper star point") == 1, "one star is up: the first picture is gone by then");
            Until(2.40f); Check(trajectory.Outcome == PNMotionOutcome.Completed && Vector3.Distance(go.transform.position, new Vector3(2, 0, 2.5f)) < .06f && Health(a) < h, "the second lunge goes to where the target was when the first ended, and hits");
            float lunge = h - Health(a); h = Health(a); Until(3.40f); Check(!over && Health(a) == h, "one hit per lunge, then the recovery of 1.2 s"); Until(3.8f); Done(); Check(Marks() == 0 && owners == 0, "nothing is left after the cast"); Check(Free(), "the Starkeeper can move again");
            Check(go.transform.Find("Star spear").GetComponent<MeshRenderer>().enabled, "the real spear is shown again");

            Place(start, new Vector3(1f, 0, 0), far); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(1.6f, 0, 0)); h = Health(a); Until(1.6f); float one = h - Health(a); Check(Math.Abs(one - lunge) < .1f, "a target that stays is hit by the first lunge");
            h = Health(a); Until(2.4f); float two = h - Health(a); Check(Math.Abs(two - lunge * .3f) < .1f, "and by the second, 0.8 s later, inside its own iframe (30%)"); Until(4f); Done();
            Place(start, new Vector3(2, 0, 0), far); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(2, 0, 0)); Until(1.57f); Until(2.4f); Check(Math.Abs(Vector3.Distance(go.transform.position, new Vector3(2, 0, 0)) - .8f) < .08f, "a target it already stands on is run through: at least 0.8 m (" + go.transform.position.ToString("F2") + ")"); Until(4f); Done();
            Place(start, new Vector3(2, 0, 0), far); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(2, 0, 0)); Until(1.4f); a.transform.position = new Vector3(-7, 0, 0); Until(2.4f); Check(Math.Abs(go.transform.position.x - (2 - 4.5f)) < .08f, "a target far away: no further than the registered 4.5 m"); Until(4f); Done();

            var wall = Put(new GameObject("Sidus check wall")); wall.transform.position = new Vector3(1f, 1, 0); wall.AddComponent<BoxCollider>().size = new Vector3(.12f, 2, 3); Place(start, new Vector3(2, 0, 0), far); h = Health(a);
            Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(2, 0, 0)); Until(1.29f); a.transform.position = new Vector3(-1.5f, 0, 0); Until(1.6f); Check(go.transform.position.x > .5f && go.transform.position.x < .9f && Health(a) == h, "a wall stops the first lunge");
            Until(2.4f); Check(go.transform.position.x < -1f || Health(a) < h, "and the second star is thrown all the same, the other way (" + go.transform.position.ToString("F2") + ")"); Until(4f); Done(); UnityEngine.Object.DestroyImmediate(wall); Physics.SyncTransforms();

            // A real player's body is 0.4 m tall and stands on the floor (its root 0.14 m up); a monster's root may stand a little above the floor.
            foreach (float feet in new[] { 0f, .05f, .14f }) foreach (float aside in new[] { .3f, .55f })
            {
                Place(new Vector3(0, feet, 0), far, far); real.transform.position = new Vector3(1f, .14f, aside); h = Health(real); Begin(PNStarkeeperCombatContent.StarPoint, Vector3.right, new Vector3(2, feet, 0)); Until(2.4f); float took = h - Health(real); Cancelled();
                Check(aside < .5f ? took > 0 : took == 0, "a lunge " + (aside < .5f ? "hits" : "misses") + " a player " + aside + " m from its path, the monster's root " + feet + " m up (" + took.ToString("0.0") + ")");
            }
            foreach (var form in new[] { 0, 1 })
            {
                Place(new Vector3(0, .05f, 0), new Vector3(6, 0, 0), far); real.transform.position = new Vector3(form == 0 ? 1f : 1.9f, .14f, 0); h = Health(real); Begin(PNStarkeeperCombatContent.StarSweepSidus, Vector3.right, null); Until(form == 0 ? .41f : 1.16f); float took = h - Health(real); Cancelled();
                Check(took > 0, (form == 0 ? "a sweep" : "the thrust") + " hits a player's body too (" + took.ToString("0.0") + ")");
            }
            real.transform.position = new Vector3(-9, .14f, 9);

            Place(new Vector3(9, 0, 0), new Vector3(11, 0, 0), far); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(11, 0, 0)); Until(1.4f); a.transform.position = new Vector3(14, 0, 0); Until(2.7f);
            Check(Math.Abs(go.transform.position.x - 11f) < .08f && scene.GetRootGameObjects().Count(o => o.name == "Starkeeper star point") == 1, "no floor on the way to the second star: it stays where the first lunge ended (" + go.transform.position.ToString("F2") + ")"); Until(2.9f); Done(); Check(Marks() == 0, "and the cast ends after its recovery");

            foreach (var when in new[] { .5f, 1.4f, 1.8f, 2.2f })
            {
                Place(start, new Vector3(2, 0, .5f), far); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(2, 0, 0)); Until(when); foreach (var c in clocks) c.AdvanceCombatTime(2); h = Health(a); Cancelled();
                Check(Marks() == 0 && Free() && go.transform.Find("Star spear").GetComponent<MeshRenderer>().enabled, "cancelled at " + when + " s: no picture, no lock, the spear is back");
            }
            Place(start, new Vector3(2, 0, 0), far); Begin(PNStarkeeperCombatContent.StarPointSidus, Vector3.right, new Vector3(2, 0, 0)); Until(1.4f); a.SetCurrent(PNContentIds.Health, 0); Check(a.IsDead, "the target died during the first lunge"); Until(1.7f); here = go.transform.position;
            Until(2.7f); Check(go.transform.position == here, "with nobody left there is no second lunge"); Until(2.9f); Done(); Check(Marks() == 0, "and it rests after the first one as usual");
            Check(skill.ActionViewFailures == 0, "no picture code failed");
            return "PASS " + n + " Starkeeper Sidus checks (sweep " + first.ToString("0.0") + " + " + second.ToString("0.0") + ", thrust " + thrust.ToString("0.0") + "; lunge " + lunge.ToString("0.0") + " + " + two.ToString("0.0") + " in the iframe); enemy decisions and network not covered";
        }
        finally
        {
            try { if (started) EveRegistrySession.End(); }
            finally { foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); EditorSceneManager.ClosePreviewScene(scene); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        }
    }
}
#endif
