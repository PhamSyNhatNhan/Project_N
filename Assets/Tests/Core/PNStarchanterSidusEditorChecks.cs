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

// The Starchanter's strike and its Sidus skills (Docs/StarSidusSkillsPlan.md, SS3): the REAL Actions, projectile and blast on a real prefab with a real floor, walls and targets that have a player's body, in a disposable scene;
// then their views placed by age alone. Not covered here: the enemy's own decisions, a network, a rendered frame.
public static class PNStarchanterSidusEditorChecks
{
    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required");
        Scene scene = default; bool started = false; int n = 0; var made = new List<GameObject>(); PNProjectileManager projectiles = null; PNBlastManager blasts = null; Action unwalkable = null;
        void Check(bool ok, string what) { if (!ok) throw new Exception("Starchanter Sidus check " + n + ": " + what); n++; }
        try
        {
            var docs = new PNGameContentSource(Application.streamingAssetsPath + "/BaseContent", "unused", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNWorldFixtureModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starchanter-sidus")); PNVisualPacks.Set("project_n", Application.streamingAssetsPath + "/BaseContent");
            var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); Check(world.CanExecute, "(the fixture world is ready)"); unwalkable = PNStarforgerSidusEditorChecks.Walkable(world); scene = world.PhysicsOwner;
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus check managers")); managers.AddComponent<PNAreaManager>().Initialize(session); blasts = managers.AddComponent<PNBlastManager>(); blasts.Initialize(session);
            projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(session, new PNProjectileProfile { MaxActive = 20 }); projectiles.ManualAdvance = true;

            var floor = Put(new GameObject("Sidus check floor")); floor.layer = 13; floor.transform.position = new Vector3(0, -.075f, 0); floor.AddComponent<BoxCollider>().size = new Vector3(24, .15f, 24);
            GameObject Monster(string name, int id)
            {
                var o = Put(UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/" + name + "/Prefab/" + name + ".prefab"))); o.SetActive(false);
                o.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(id), EveId.Parse("project_n:" + name.ToLowerInvariant()), 0); o.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); o.GetComponent<EveEntityLoader>().Load(hub); o.SetActive(true); return o;
            }
            var go = Monster("Starchanter", 978810); var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starchanter")), hub);
            var friend = Monster("Starkeeper", 978814).GetComponent<PNStat>(); friend.transform.position = new Vector3(0, 0, -9);
            // A real player's body: 0.4 m tall, on the floor.
            PNStat Dummy(string name, int id)
            {
                var d = Put(new GameObject(name)); d.SetActive(false); var who = d.AddComponent<EveEntityIdentity>(); who.Assign(new EveEntityId(id), EveId.Parse("project_n:eve"), 0); who.BindWorld(world, "chunk-0"); var s = d.AddComponent<PNPlayerStat>().AsPlayer(); d.AddComponent<Rigidbody>().isKinematic = true;
                var c = d.AddComponent<CapsuleCollider>(); c.radius = .11f; c.height = .4f; c.center = Vector3.up * .06f; d.layer = PNLayers.Player; d.AddComponent<EveEntityLoader>().Load(hub); d.SetActive(true);
                s.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); s.SetCurrent(PNContentIds.Health, s.GetMax(PNContentIds.Health)); return s;
            }
            var a = Dummy("Sidus dummy A", 978811); var b = Dummy("Sidus dummy B", 978812); PNStat aimed = a; var skill = go.GetComponent<PNSkill>(); var stat = go.GetComponent<PNEnemyStat>(); var clocks = new[] { a, b };
            float Health(PNStat s) => (float)s.GetCurrent(PNContentIds.Health); Vector3 At(float x, float z = 0f) => new Vector3(x, .14f, z); var far = At(-9, 9);
            stat.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) });

            var forms = new[] { PNStarchanterCombatContent.HealSidus, PNStarchanterCombatContent.BoostSidus, PNStarchanterCombatContent.Combo, PNStarchanterCombatContent.Leap, PNStarchanterCombatContent.Throw };
            Check(new[] { PNStarchanterCombatContent.Heal, PNStarchanterCombatContent.Boost, PNStarchanterCombatContent.Strike }.All(f => skill.CanActivateSkill(f)) && forms.All(f => !skill.CanActivateSkill(f)), "without Sidus only the ordinary skills may be cast");
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(stat)));
            Check(stat.IsSidus && forms.All(f => skill.CanActivateSkill(f)), "a Starherald's blessing opens the five Sidus skills");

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
                    projectiles.Advance(d); blasts.Advance(d); age += d; Rest(d);
                }
            }
            void Walk(PNStat who, Vector3 way, float until, float speed = 3f) { while (age < until - 1e-4f) { who.transform.position += way * speed * .01f; Until(age + .01f); } }
            void Done() { if (!over) throw new Exception("the run is still going at " + age); running.Exit(context); running.Dispose(); }
            void Cancelled() { running.Cancel(context); running.Dispose(); }
            int Rings() => scene.GetRootGameObjects().Count(o => o != null && o.activeInHierarchy && o.name.IndexOf("warning", StringComparison.OrdinalIgnoreCase) >= 0);
            int Flying() => projectiles.Snapshot().Count(x => x.IsRunning); int Ringing() => blasts.Snapshot().Count;
            bool Stands(float x, float z = 0f, float within = .05f) => Vector3.Distance(go.transform.position, new Vector3(x, 0, z)) < within; string Here() => go.transform.position.ToString("F2");

            var eye = Put(new GameObject("Sidus check camera")).AddComponent<Camera>(); eye.enabled = false; eye.transform.SetPositionAndRotation(new Vector3(0, 9, -11), Quaternion.Euler(38, 0, 0));
            bool Marked(Vector3 where) { var ring = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarchanterForkBlast>()).Single(x => x.Visual != null && x.Visual.Standing).Visual; ring.Render(eye); return ring.Warned.HasValue && Mathf.Abs(ring.Warned.Value.Radius - 1.5f) < 1e-3f && Vector3.ProjectOnPlane(ring.Warned.Value.Centre - where, Vector3.up).magnitude < .02f; }

            // ================= the ordinary strike =================
            Place(Vector3.zero, At(1.1f), At(0, 1.1f)); float h = Health(a), hb = Health(b); Begin(PNStarchanterCombatContent.Strike, Vector3.right, At(1.1f)); Until(.48f); Check(Health(a) == h, "nothing falls in the first 0.5 s"); Until(.52f); float full = h - Health(a);
            Check(full > 0 && Health(b) == hb && Stands(0), "the strike hits in front of it, not beside it, and it does not move (took " + full.ToString("0.0") + ")"); Until(.86f); Check(!over, "it rests 0.4 s"); Until(.95f); Done();
            Place(Vector3.zero, At(1.45f), At(.8f, .8f)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Strike, Vector3.right, At(1.45f)); Until(.6f); Check(Health(a) == h && Health(b) < hb, "it reaches 1.2 m, 50 degrees to each side: 1.45 m away is out, 1.13 m at 45 degrees is in"); Until(1f); Done();
            Place(Vector3.zero, At(1.1f), far); h = Health(a); Begin(PNStarchanterCombatContent.Strike, Vector3.right, At(1.1f)); Until(.32f); Walk(a, Vector3.right, .6f); Check(Health(a) == h, "someone 1.1 m away who steps back at 3 m/s once the direction is locked is out of it"); Until(1f); Check(over, "and the strike is swung to the end all the same"); Done();
            Place(Vector3.zero, At(1.0f), far); h = Health(a); Begin(PNStarchanterCombatContent.Strike, Vector3.right, At(1.0f)); Until(.1f); a.transform.position = At(0, 1.0f); Until(.6f); Check(Health(a) < h, "until 0.2 s before the hit it still turns after its target"); Until(1f); Done();

            // ================= the combo =================
            float ten = full / 1000f; bool Took(float amount, float percent) => Mathf.Abs(amount - ten * percent) < ten * percent * .02f + .11f;
            Place(Vector3.zero, At(1.9f), At(0, -1f)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Combo, Vector3.right, At(1.9f)); Until(.29f); Check(Stands(0), "it stands until 0.2 s before the first blow"); Until(.48f); Check(Health(a) == h && go.transform.position.x > .8f, "then steps in (" + Here() + ")"); Until(.52f); float one = h - Health(a);
            Check(Stands(1f) && Took(one, 250), "1 m closer, 0.5 s: 250% to the strike's 1000% (" + one.ToString("0.0") + ")"); h = Health(a); Until(.93f); Check(Health(a) == h, ""); Until(.97f); float two = h - Health(a); Check(Stands(1.3f) && Took(two, 250), "0.45 s later again, 0.6 m short of the target (" + Here() + ", " + two.ToString("0.0") + ")");
            Check(!stat.ReceiveDamage(new PNDamage(stat.SessionId, a.EntityId, 5, new[] { PNContentIds.Physical })).Ignored, "it can be hurt all the way"); h = Health(a); Until(1.33f); Check(Stands(1.3f), "it stands until the jump"); Until(1.6f); float up = go.transform.position.y; Check(up > .9f && up < 1.05f, "the jump is 1 m high (" + up.ToString("F2") + ")");
            Until(1.83f); Check(Health(a) == h, "nobody is hit in the air"); Until(1.88f); float three = h - Health(a); Check(Stands(1.55f) && Took(three, 1200), "0.9 s after the second it lands 0.35 m short: 1200% (" + Here() + ", " + three.ToString("0.0") + ")"); Check(Health(b) == hb, "someone behind it is not hit");
            h = Health(a); Until(2.8f); Check(!over && Health(a) == h, "it rests 1 s after the last"); Until(2.9f); Done(); Check(Rings() == 0, "nothing is left on the floor");
            Place(Vector3.zero, At(8f), far); Begin(PNStarchanterCombatContent.Combo, Vector3.right, At(8f)); Until(.52f); Check(Stands(1f), ""); Until(.97f); Check(Stands(2f), "each step is 1 m at most (" + Here() + ")"); Until(1.88f); Check(Stands(4.5f), "and the jump 2.5 m (" + Here() + ")"); Until(2.9f); Done();
            Place(Vector3.zero, At(1.9f), far); Begin(PNStarchanterCombatContent.Combo, Vector3.right, At(1.9f)); Until(1.05f); h = Health(a); Walk(a, Vector3.right, 1.5f); Until(1.9f); Check(Health(a) == h, "someone who runs 1.4 m from the ring is out of the last blow"); Until(2.9f); Done();
            Place(Vector3.zero, At(1.9f), At(1.55f, .9f)); Begin(PNStarchanterCombatContent.Combo, Vector3.right, At(1.9f)); Until(1.7f); hb = Health(b); Until(1.9f); Check(Took(hb - Health(b), 1200), "the last blow falls all around: 0.97 m beside its middle is in"); Until(2.9f); Done();
            var wall = Put(new GameObject("Sidus check wall")); wall.layer = LayerMask.NameToLayer("Wall"); wall.AddComponent<BoxCollider>().size = new Vector3(.12f, 2, 6);
            wall.transform.position = new Vector3(.7f, 1, 0); Place(Vector3.zero, At(1.9f), far); Begin(PNStarchanterCombatContent.Combo, Vector3.right, At(1.9f)); Until(1.9f); Check(go.transform.position.x < .6f && Mathf.Abs(go.transform.position.y) < .03f, "a wall 0.7 m away: it stops in front of it, on the floor (" + Here() + ")"); Until(2.9f); Done();
            wall.transform.position = new Vector3(0, 1, -20); Physics.SyncTransforms();
            Place(new Vector3(11.7f, 0, 0), At(14), far); Begin(PNStarchanterCombatContent.Leap, Vector3.right, At(14)); Until(.95f); Check(Stands(11.7f), "no floor on the way: it hammers where it stands (" + Here() + ")"); Until(2f); Done();
            foreach (float when in new[] { .2f, .42f, .7f, 1.2f, 1.6f })
            {
                Place(Vector3.zero, At(1.2f), far); Begin(PNStarchanterCombatContent.Combo, Vector3.right, At(1.2f)); Until(when); Rest(2); h = Health(a); Cancelled(); Rest(2); blasts.Advance(1f);
                Check(Rings() == 0 && Health(a) == h && !stat.ReceiveDamage(new PNDamage(stat.SessionId, a.EntityId, 5, new[] { PNContentIds.Physical })).Ignored, "stopped at " + when + " s: no blow comes after");
            }
            Place(Vector3.zero, At(2.8f), far); h = Health(a); Begin(PNStarchanterCombatContent.Leap, Vector3.right, At(2.8f)); Until(.88f); Check(Health(a) == h, ""); Until(.92f); Check(Stands(2.45f) && Took(h - Health(a), 1200), "the leap alone: 0.9 s, 2.45 m, 1200% (" + Here() + ")"); Until(1.95f); Done();

            // ================= the throw =================
            Place(Vector3.zero, At(4), At(4, 1.3f)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(4)); Until(.48f); Check(Flying() == 0 && Ringing() == 0, "the arm goes back for 0.5 s"); Until(.51f);
            var fork = projectiles.Snapshot().Single(x => x.IsRunning); Check(fork.DefinitionId == PNStarchanterCombatContent.Fork && Vector3.Angle(fork.Forward, Vector3.right) < .5f && Ringing() == 1, "the fork leaves, and the place where it will ring is known at once"); Until(.75f); Check(over, "the cast is over 0.2 s later"); Done();
            Until(.95f); Check(Health(a) == h, "7 m/s: 4 m take half a second"); Until(1.06f); float shot = h - Health(a); Check(Took(shot, 500) && Flying() == 0 && Health(b) == hb, "it hits for 500% and stops where the target stood (" + shot.ToString("0.0") + ")"); Until(1.49f); Check(Health(b) == hb && Marked(At(4)), "it stands there, the floor it will hit marked: 1.5 m around it"); Until(1.56f); float rang = hb - Health(b);
            Check(Took(rang, 150), "0.5 s after it arrived it rings: 150% within 1.5 m (" + rang.ToString("0.0") + ")"); Until(3f); Check(Ringing() == 0, "and the fork with the blast");
            Place(Vector3.zero, At(4), At(4, 1.75f)); hb = Health(b); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(4)); Until(.42f); h = Health(a); Walk(a, Vector3.back, 1.7f); Check(Health(a) == h && Health(b) == hb, "a target that walks aside from the lock on is hit by neither, and 1.75 m away is out"); Until(3f); Cancelled();
            Place(Vector3.zero, At(4), At(2)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(4)); Until(1.1f); Check(Took(hb - Health(b), 500) && Took(h - Health(a), 500), "it goes through whoever stands on the way"); Until(3f); Cancelled();
            Place(Vector3.zero, At(8), At(6, 1f)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(8)); Until(2f); Check(Health(a) == h && Took(hb - Health(b), 150), "it goes 6 m at most and rings there"); Until(3f); Cancelled();
            wall.transform.position = new Vector3(2, 1, 0); Place(Vector3.zero, At(4), At(1.6f, .9f)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(4)); Until(1.6f); Check(Health(a) == h && Took(hb - Health(b), 150), "a wall stops it: it stands and rings in front of it"); Until(3f); Cancelled(); wall.transform.position = new Vector3(0, 1, -20); Physics.SyncTransforms();
            foreach (float near in new[] { .15f, .4f, .8f }) { Place(Vector3.zero, At(near), far); h = Health(a); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(near)); Until(.75f); Check(Health(a) < h, "a target " + near + " m away is hit"); Until(3f); Cancelled(); }
            Place(Vector3.zero, At(4), far); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(4)); Until(.4f); Cancelled(); Until(1.8f); Check(Flying() == 0 && Ringing() == 0, "stopped before it lets go: nothing flies");
            Place(Vector3.zero, At(4), At(4, 1.2f)); h = Health(a); hb = Health(b); Begin(PNStarchanterCombatContent.Throw, Vector3.right, At(4)); Until(.6f); Cancelled(); Until(1.7f); Check(Health(a) < h && Took(hb - Health(b), 150), "stopped after it: the fork flies on and rings"); Until(3f);

            // ================= the boost and the heal =================
            bool Rushed() => buffs.Buffs.PresentationSnapshot().Any(x => x.Id == PNStarchanterCombatContent.Rush); int Rushes() => buffs.Buffs.PresentationSnapshot().Count(x => x.Id == PNStarchanterCombatContent.Rush);
            double Speed() => stat.Evaluate(EveBuiltInContentModule.MoveSpeed); double before = Speed(); friend.transform.position = new Vector3(1.5f, 0, 0); Place(Vector3.zero, far, far); aimed = friend; Check(!Rushed(), "");
            Begin(PNStarchanterCombatContent.Boost, Vector3.right, null); Until(.65f); Done(); double boosted = Speed(); Check(!Rushed() && boosted > before, "the ordinary boost gives it no rush"); buffs.Advance(30); before = Speed();
            Begin(PNStarchanterCombatContent.BoostSidus, Vector3.right, null); Until(.65f); Done(); double rushed = Speed(); Check(Rushes() == 1 && rushed > boosted * 1.3, "the Sidus boost adds its own rush (" + before.ToString("0.00") + " -> " + boosted.ToString("0.00") + " -> " + rushed.ToString("0.00") + ")");
            Check(friend.GetComponent<PNBuffManager>().Buffs.PresentationSnapshot().All(x => x.Id != PNStarchanterCombatContent.Rush), "the rush is its own, its friend has only the boost"); buffs.Advance(4); Begin(PNStarchanterCombatContent.BoostSidus, Vector3.right, null); Until(.65f); Done(); buffs.Advance(4); Check(Rushes() == 1, "given again it starts over (one of it)"); buffs.Advance(2); Check(!Rushed(), "and lasts 5 s"); buffs.Advance(30);
            double Max(PNStat s) => s.GetMax(PNContentIds.Health); stat.SetCurrent(PNContentIds.Health, Max(stat) * .4); friend.SetCurrent(PNContentIds.Health, Max(friend) * .4); aimed = stat; var pulses = 0; float last = Health(friend);
            Begin(PNStarchanterCombatContent.HealSidus, Vector3.right, Vector3.zero); while (age < 2.15f) { Until(age + .01f); if (Health(friend) != last) { pulses++; last = Health(friend); } } Check(pulses == 0, "it teleports for 1.3 s and holds for 0.9 s"); while (age < 2.45f) { Until(age + .01f); if (Health(friend) != last) { pulses++; last = Health(friend); } } Done();
            Check(pulses == 1 && Math.Abs(friend.GetCurrent(PNContentIds.Health) / Max(friend) - .6) < .01 && Math.Abs(stat.GetCurrent(PNContentIds.Health) / Max(stat) - .6) < .01 && Rushed(), "it heals once: 20% for its friend and itself, and has its rush"); var mercy = go.GetComponent<PNStarchanterPresentation>().MercyLight; Check(mercy != null && mercy.Given && mercy.Healed == 1 && Mathf.Abs(mercy.Radius - 2f) < 1e-3f && go.GetComponent<PNStarchanterPresentation>().ZoneBurst, "its light falls on the friend it healed (" + (mercy != null ? mercy.Healed : -1) + "), 2 m wide, and the mist bursts out once"); buffs.Advance(30); aimed = a;
            Check(skill.ActionViewFailures == 0, "no picture code failed (" + skill.ActionViewFailures + ")");

            // ================= the pictures, by age alone =================
            PNActionViewBuild Build(EveId id, Vector3? position, double scale = 1) => new PNActionViewBuild(skill, skill.GetData(id), Vector3.right, position, scale); var hand = go.GetComponent<PNStarchanterPresentation>(); bool drawn = docs.Any(d => d.Json.Contains("\"project_n:starchanter_combo\""));      // the body's motions are drafts until the user approves them
            Place(Vector3.zero, far, far); var view = (PNStarchanterStrikesView)PNStarchanterStrikesView.Create(Build(PNStarchanterCombatContent.Combo, new Vector3(1.9f, 0, 0), 2)); view.Advance(.1, 1, true);
            Check(view.Count == 3 && Rings() == 0 && Mathf.Abs(view.Radius(0) - 2.2f) < 1e-3f && Vector3.Distance(view.Point(0), new Vector3(1, 0, 0)) < .01f, "the first blow is drawn where the step will end, scaled like the hit, with no warning on the floor");
            view.Fact(PNStarchanterStrikesView.AimFact, new[] { 0d, .8, 0, 0, 0, 1, 1 }, .3); view.Fact(PNStarchanterStrikesView.AimFact, new[] { 0d, 5, 0, 5, 1, 0, 0 }, .35); view.Advance(.4, 1, false); Check(Vector3.Distance(view.Point(0), new Vector3(.8f, 0, 0)) < .01f && Vector3.Angle(view.Way(0), Vector3.forward) < .1f, "a locked place stays");
            foreach (var junk in new[] { new[] { 3d, 0, 0, 0, 1, 0, 1 }, new[] { -1d, 0, 0, 0, 1, 0, 1 }, new[] { 1d, 2 }, new double[0] }) view.Fact(PNStarchanterStrikesView.AimFact, junk, .4); view.Advance(.55, 1, false); Check(Vector3.Distance(view.Point(0), new Vector3(.8f, 0, 0)) < .01f && body.Actor.IsDriven == drawn, "malformed facts change nothing");
            view.Hide(); view.Fact(PNStarchanterStrikesView.AimFact, new[] { 2d, 3, 0, 0, 1, 0, 1 }, .96); view.Advance(1.0, 1, false); Check(Mathf.Abs(view.Radius(2) - 2f) < 1e-3f && Vector3.Distance(view.Point(2), new Vector3(3f, 0, 0)) < .01f, "the last one falls at the landing place");
            hand.Preview(body.Actor, eye); hand.Advance(0f); Check(hand.Warned.HasValue && Mathf.Abs(hand.Warned.Value.Radius - 2f) < 1e-3f && Vector3.Distance(hand.Warned.Value.Centre, new Vector3(3.35f, 0, 0)) < .01f, "its floor is marked from then on, in front of the landing place, as large as the hit");
            view.Advance(1.9, 1, false); hand.Advance(0f); Check(!hand.Warned.HasValue, "the mark is gone with the blow"); view.End(PNActionViewEnd.Completed); Check(view.Ended && !body.Actor.IsDriven && Rings() == 0, "End leaves nothing"); hand.Advance(1f);
            var late = (PNStarchanterStrikesView)PNStarchanterStrikesView.Create(Build(PNStarchanterCombatContent.Leap, new Vector3(2, 0, 0))); late.Fact(PNStarchanterStrikesView.AimFact, new[] { 0d, 1.65, 0, 0, 1, 0, 1 }, .5); late.Advance(.6, 1, true); Check(late.IsState(PNStarchanterStrikesView.AimFact) && Vector3.Distance(late.Point(0), new Vector3(1.65f, 0, 0)) < .01f, "a machine that begins to look late has the place too"); late.End(PNActionViewEnd.Cancelled);
            var toss = (PNStarchanterThrowView)PNStarchanterThrowView.Create(Build(PNStarchanterCombatContent.Throw, null)); hand.Advance(9f); toss.Advance(.3, 1, true); Check(hand.ForkInHand, ""); toss.Fact(PNStarchanterThrowView.ThrownFact, new[] { 4d, 0, 0, .5 }, .5); toss.Advance(.6, 1, false); hand.Advance(.1f); Check(toss.Thrown && !hand.ForkInHand, "the hand is empty once the fork is thrown"); toss.End(PNActionViewEnd.Completed);
            hand.Advance(.9f); Check(!hand.ForkInHand, "until it has rung"); hand.Advance(.2f); Check(hand.ForkInHand, "then it is back");
            return "PASS " + n + " Starchanter Sidus checks (strike " + full.ToString("0.0") + ", combo " + one.ToString("0.0") + " + " + two.ToString("0.0") + " + " + three.ToString("0.0") + ", fork " + shot.ToString("0.0") + " + " + rang.ToString("0.0") + "; move speed " + before.ToString("0.00") + " -> " + rushed.ToString("0.00") + "); enemy decisions and network not covered";
        }
        finally
        {
            try { projectiles?.Shutdown(); blasts?.Shutdown(); unwalkable?.Invoke(); foreach (var o in made) { var loader = o != null ? o.GetComponent<EveEntityLoader>() : null; if (loader != null) { loader.Unload(); o.GetComponent<EveEntityIdentity>().ResetIdentity(); } } if (started) EveRegistrySession.End(); }
            finally { foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        }
    }
}
#endif
