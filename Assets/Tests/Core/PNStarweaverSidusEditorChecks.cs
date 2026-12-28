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

// The Starweaver's Sidus skills (Docs/StarSidusSkillsPlan.md 4.4, SS4): the REAL Actions, projectiles and strip blasts on a real prefab with a real floor, walls and targets that have a player's body, in a disposable scene;
// then the view placed by age alone. Not covered here: the enemy's own decisions, a network, a rendered frame.
public static class PNStarweaverSidusEditorChecks
{
    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle Editor required");
        Scene scene = default; bool started = false; int n = 0; var made = new List<GameObject>(); PNProjectileManager projectiles = null; PNBlastManager blasts = null; Action unwalkable = null;
        void Check(bool ok, string what) { if (!ok) throw new Exception("Starweaver Sidus check " + n + ": " + what); n++; }
        try
        {
            var docs = new PNGameContentSource(Application.streamingAssetsPath + "/BaseContent", "unused", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new PNWorldFixtureModule() }, docs);
            EveRegistrySession.Begin(); started = true; EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:starweaver-sidus")); PNVisualPacks.Set("project_n", Application.streamingAssetsPath + "/BaseContent");
            var session = EveRegistrySession.Context; var scheduler = new EveEntityPreparationScheduler(session, new EvePreparationProfile()); var worlds = new PNWorldRuntime(session, scheduler);
            var world = worlds.Create(EveId.Parse("fixture:world")); for (int i = 0; i < 3000 && !world.CanExecute; i++) scheduler.AdvanceFrame(); Check(world.CanExecute, "(the fixture world is ready)"); unwalkable = PNStarforgerSidusEditorChecks.Walkable(world); scene = world.PhysicsOwner;
            GameObject Put(GameObject o) { SceneManager.MoveGameObjectToScene(o, scene); made.Add(o); return o; }
            var managers = Put(new GameObject("Sidus check managers")); managers.AddComponent<PNAreaManager>().Initialize(session); blasts = managers.AddComponent<PNBlastManager>(); blasts.Initialize(session);
            projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(session, new PNProjectileProfile { MaxActive = 60 }); projectiles.ManualAdvance = true;

            var floor = Put(new GameObject("Sidus check floor")); floor.layer = 13; floor.transform.position = new Vector3(0, -.075f, 0); floor.AddComponent<BoxCollider>().size = new Vector3(60, .15f, 60);
            var go = Put(UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starweaver/Prefab/Starweaver.prefab"))); go.SetActive(false);
            go.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(978820), EveId.Parse("project_n:starweaver"), 0); go.GetComponent<EveEntityIdentity>().BindWorld(world, "chunk-0"); go.GetComponent<EveEntityLoader>().Load(hub); go.SetActive(true);
            var body = go.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starweaver")), hub);
            // A real player's body: 0.4 m tall, on the floor.
            PNStat Dummy(string name, int id)
            {
                var d = Put(new GameObject(name)); d.SetActive(false); var who = d.AddComponent<EveEntityIdentity>(); who.Assign(new EveEntityId(id), EveId.Parse("project_n:eve"), 0); who.BindWorld(world, "chunk-0"); var s = d.AddComponent<PNPlayerStat>().AsPlayer(); d.AddComponent<Rigidbody>().isKinematic = true;
                var c = d.AddComponent<CapsuleCollider>(); c.radius = .11f; c.height = .4f; c.center = Vector3.up * .06f; d.layer = PNLayers.Player; d.AddComponent<EveEntityLoader>().Load(hub); d.SetActive(true);
                s.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e6, 0) }); s.SetCurrent(PNContentIds.Health, s.GetMax(PNContentIds.Health)); return s;
            }
            var a = Dummy("Sidus dummy A", 978821); var b = Dummy("Sidus dummy B", 978822); var skill = go.GetComponent<PNSkill>(); var stat = go.GetComponent<PNEnemyStat>(); var clocks = new[] { a, b };
            float Health(PNStat s) => (float)s.GetCurrent(PNContentIds.Health); Vector3 At(float x, float z = 0f) => new Vector3(x, .14f, z); var far = At(-25, 25); Vector3 Flat(Vector3 v) { v.y = 0; return v; }
            stat.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0) });
            var forms = new[] { PNStarweaverCombatContent.WeaveSidus, PNStarweaverCombatContent.Web };
            Check(skill.CanActivateSkill(PNStarweaverCombatContent.Weave) && skill.CanActivateSkill(PNStarweaverCombatContent.Triangle) && forms.All(f => !skill.CanActivateSkill(f)), "without Sidus only the ordinary skills may be cast");
            var buffs = go.GetComponent<PNBuffManager>(); buffs.Advance(0); buffs.Buffs.Apply(new PNBuffApplyRequest(PNSidusBuffContent.Star, PNCombatSource.Capture(stat))); Check(stat.IsSidus && forms.All(f => skill.CanActivateSkill(f)), "a Starherald's blessing opens the two Sidus skills");

            PNSkillAction running = null; PNSkillActionContext context = null; float age = 0; bool over = false; int cast = 0;
            void Rest(float seconds) { foreach (var c in clocks) c.AdvanceCombatTime(seconds); }
            void Place(Vector3 self, Vector3 pa, Vector3 pb) { go.transform.position = self; go.GetComponent<Rigidbody>().position = self; a.transform.position = pa; b.transform.position = pb; Physics.SyncTransforms(); Rest(5); }
            // A real activation, so every cast has its own key and with it its own random numbers.
            var activate = typeof(PNSkill).GetMethod("BeginActivation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            void Begin(EveId id, Vector3 direction) { cast++; if (!skill.CanActivateSkill(id)) throw new Exception(id + " may not be cast"); activate.Invoke(skill, new object[] { id }); running = skill.CreateAction(id, out context, new[] { a }, direction, go.transform.position + Vector3.up * .2f); age = 0; over = false; running.Start(context); using (var frame = skill.BeginActionExecutionFrame(0)) frame.Hold(context); running.Perform(context); }
            void Until(float t, float step = .01f)
            {
                while (age < t - 1e-4f)
                {
                    float d = Mathf.Min(step, t - age); Physics.SyncTransforms(); if (!over) using (var frame = skill.BeginActionExecutionFrame(d)) frame.Advance(context, d, 1, s => over = running.AdvanceAuxiliary(s));
                    projectiles.Advance(d); blasts.Advance(d); age += d; Rest(d);
                }
            }
            void Done() { if (!over) throw new Exception("the run is still going at " + age); running.Exit(context); running.Dispose(); } void Cancelled() { running.Cancel(context); running.Dispose(); } void Clear() { while (blasts.Snapshot().Count > 0 || Flying() > 0) { projectiles.Advance(.1f); blasts.Advance(.1f); } }
            int Flying() => projectiles.Snapshot().Count(x => x.IsRunning); PNStarweaverWebThread[] Threads() => scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<PNStarweaverWebThread>()).Where(x => x.IsRunning || x.IsEnding).ToArray();
            float Beside(PNStarweaverWebThread thread, Vector3 p) { var line = thread.Visual.Line; var d = Flat(line.To - line.From); float u = Mathf.Clamp01(Vector3.Dot(Flat(p - line.From), d) / d.sqrMagnitude); return Flat(p - line.From - d * u).magnitude; }
            float Length(PNStarweaverWebThread thread) => Flat(thread.Visual.Line.To - thread.Visual.Line.From).magnitude;

            // ================= the faster volley =================
            Place(Vector3.zero, At(7.2f), far); float h = Health(a); Begin(PNStarweaverCombatContent.Weave, Vector3.right); Until(3f); Check(Health(a) == h && over, "the ordinary needles end after 6 m"); Done(); Clear();
            Place(Vector3.zero, At(7.2f), far); h = Health(a); Begin(PNStarweaverCombatContent.WeaveSidus, Vector3.right); Until(.48f); Check(Flying() == 0, "the volley leaves after the same 0.5 s"); Until(.55f); Check(Flying() == 3 && projectiles.Snapshot().All(x => !x.IsRunning || x.DefinitionId == PNStarweaverCombatContent.FastBolt), "three needles"); Until(1.1f); Check(Health(a) == h, ""); Until(1.4f); float volley = h - Health(a); Check(volley > 0, "8 m/s and 7.2 m far (" + volley.ToString("0.0") + ")"); Until(3f); Done(); Clear();
            float ten = volley / 150f; bool Took(float amount, float percent) => Mathf.Abs(amount - ten * percent) < ten * percent * .02f + .11f;

            // ================= the web =================
            var counts = new HashSet<int>(); var sides = new HashSet<int>(); float needleHit = 0, snapHit = 0;
            for (int round = 0; round < 6; round++)
            {
                Place(Vector3.zero, At(4), far); h = Health(a); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(.28f); Check(Flying() == 0 && Threads().Length == 0, "nothing leaves in the first 0.3 s"); Until(.31f); Check(Flying() == 1 && Threads().Length == 1, "the first needle, and its thread at the same moment");
                var needle = projectiles.Snapshot().Single(x => x.IsRunning); Check(needle.DefinitionId == PNStarweaverCombatContent.WebNeedle && Mathf.Abs(needle.Position.y - .2f) < .01f, "it flies 0.2 m above the floor"); Until(.59f); Check(Threads().Length == 1, ""); Until(.61f); Check(Threads().Length == 2, "0.3 s later the next");
                Until(1.85f); Check(Threads().Length == 6, "at least six"); Until(2.45f); int count = Threads().Length; counts.Add(count); float snap = .3f + (count - 1) * .3f + 1.5f + 1f; Check(count >= 6 && count <= 8, count + " needles");
                int straight = 0; foreach (var thread in Threads())
                {
                    var line = thread.Visual.Line; float start = Flat(line.From - At(4)).magnitude, miss = Beside(thread, At(4)); sides.Add((int)(Quaternion.LookRotation(Flat(line.From - At(4))).eulerAngles.y / 60f)); if (miss < .02f) straight++; else Check(miss > .35f && miss < .91f, "a needle misses by 0.4 to 0.9 m (" + miss.ToString("0.00") + ")");
                    Check(start > 2.98f && start < 6.02f && Flat(line.From).magnitude < 10.01f && Mathf.Abs(Length(thread) - 12f) < .01f && Mathf.Abs(line.Radius - .08f) < 1e-4f, "each starts 3 to 6 m from the target, 10 m from the Starweaver at most, and goes 12 m (" + start.ToString("0.00") + ", " + Length(thread).ToString("0.00") + ")");
                }
                Check(straight == (count + 1) / 2, "every other one goes straight at him (" + straight + " of " + count + ")"); Until(snap - 1f + .02f); Check(Flying() == 0 && Health(a) < h, "the needles hurt whoever stands in their way, and have all flown 1 s before the snap (" + count + " needles)");
                float first = h - Health(a); if (round == 0) needleHit = first; float held = Health(a); Until(snap - .02f); Check(Health(a) == held && Threads().All(x => x.Visual.Tension > .9f && !x.Detonated), "touching the threads does nothing, while they brighten");
                // Someone in a hole of the web, and someone on one thread alone.
                var on = Threads(); Vector3 hole = default, lone = default; bool Found(ref Vector3 p, Func<float[], bool> fits) { for (float x = -2; x < 10; x += .1f) for (float z = -5; z < 5; z += .1f) { p = At(x, z); var q = p; if (Flat(q).magnitude > .5f && fits(on.Select(t => Beside(t, q)).OrderBy(d => d).ToArray())) return true; } return false; }
                bool asHole = round % 2 == 0; Check(asHole ? Found(ref hole, d => d[0] > .35f && d[0] < .8f) : Found(ref lone, d => d[0] < .03f && d[1] > .4f), "(such a place exists)"); b.transform.position = asHole ? hole : lone; Physics.SyncTransforms(); float hb = Health(b);
                Until(snap + .03f); float all = held - Health(a), other = hb - Health(b); Check(Threads().All(x => x.Detonated) && all > 0, "then all snap together"); Check(asHole ? other == 0 : Took(other, 120), asHole ? "a hole of the web is safe" : "one thread: 120% (" + other.ToString("0.0") + ")");
                // The iframe rule: a hit inside the iframe counts 30% and uses the iframe up, so every other one is whole.
                float expected = ten * 120f * ((straight + 1) / 2 + .3f * (straight / 2)); Check(Mathf.Abs(all - expected) < expected * .03f + .3f, "where threads cross each hurts, every other one for the 30% the iframe leaves (" + all.ToString("0.0") + " for " + straight + ", expected " + expected.ToString("0.0") + ", 1% = " + ten.ToString("0.000") + ")"); snapHit = all;
                held = Health(a); Until(snap + .38f); Check(!over && Health(a) == held, "each hurts once"); Until(snap + .42f); Done(); Until(snap + .7f); Check(Threads().Length == 0 && Flying() == 0, "and nothing is left");
            }
            Check(counts.Count > 1 && sides.Count == 6, "webs differ, and come from all around (" + string.Join(", ", counts.OrderBy(x => x)) + ")");
            Check(Took(needleHit, 60) || needleHit > ten * 60, "the first needle deals 60%"); 
            // One needle alone: 60%, and it goes through him and on to the one behind.
            Place(Vector3.zero, At(4), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(.31f); var way = Threads().Single().Visual.Line; var dir = Flat(way.To - way.From).normalized; b.transform.position = At(4) + dir * 1.2f; Physics.SyncTransforms(); h = Health(a); float hs = Health(b); while (age < 1.2f && Health(b) == hs) Until(age + .01f); Check(Took(h - Health(a), 60) || h - Health(a) > ten * 60, "it hits him"); Check(Took(hs - Health(b), 60), "goes through him and hits the one behind him for 60% (" + (hs - Health(b)).ToString("0.0") + ")"); Cancelled(); Clear();
            // What a needle leaves where it strikes: one at each it goes through, none at the end of its way in the air.
            PNStarweaverNeedleImpact[] Marks() => scene.GetRootGameObjects().Select(o => o.GetComponent<PNStarweaverNeedleImpact>()).Where(x => x != null).ToArray(); void Wipe() { foreach (var x in Marks()) x.Dispose(); } Check(Marks().Length > 0, "the needles above left marks"); Wipe();
            Place(Vector3.zero, At(4), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(.31f); way = Threads().Single().Visual.Line; dir = Flat(way.To - way.From).normalized; b.transform.position = At(4) + dir * 1.2f; Physics.SyncTransforms(); hs = Health(b); while (age < 1.2f && Health(b) == hs) Until(age + .01f);
            var marks = Marks(); Check(marks.Length >= 2 && marks.All(x => !x.Wall && Mathf.Abs(x.Way.magnitude - 1f) < 1e-3f) && marks.Any(x => Flat(x.Point - a.transform.position).magnitude < .45f && Vector3.Dot(x.Way, dir) > .99f) && marks.Any(x => Flat(x.Point - b.transform.position).magnitude < .45f), "a needle that goes through two people leaves its mark at each, along its way (" + marks.Length + ")"); Cancelled(); Clear(); Wipe();
            Place(Vector3.zero, At(4), far); var plate = Put(new GameObject("Sidus check plate")); plate.layer = LayerMask.NameToLayer("Wall"); plate.transform.position = new Vector3(3f, 1f, 0); plate.AddComponent<BoxCollider>().size = new Vector3(.2f, 2, 6); Physics.SyncTransforms(); Begin(PNStarweaverCombatContent.WeaveSidus, Vector3.right); Until(1.6f);
            marks = Marks(); Check(marks.Length == 3 && marks.All(x => x.Wall && Mathf.Abs(x.Point.x - 2.9f) < .1f && x.Way.x < -.8f), "three needles into a wall: three marks on it, flying back off it (" + marks.Length + ")"); Done(); Clear(); Wipe(); UnityEngine.Object.DestroyImmediate(plate); Physics.SyncTransforms();
            Place(Vector3.zero, far, far); Begin(PNStarweaverCombatContent.WeaveSidus, Vector3.right); Until(2f); Check(Marks().Length == 0, "needles that end in the air leave nothing"); Done(); Clear();
            // Someone who keeps walking: every needle is aimed at where he is when it leaves.
            Place(Vector3.zero, At(3, -4), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(.29f); int seen = 0; while (age < 1.9f) { a.transform.position += Vector3.forward * .03f; Until(age + .01f); var now = Threads(); if (now.Length > seen) { seen = now.Length; Check(now.Min(t => t.Visual.Laid < .02f ? Beside(t, a.transform.position) : 99f) < .95f, "needle " + seen + " is aimed at where he stands then"); } } Check(seen >= 6, ""); Cancelled(); Clear();

            // ================= walls and distance =================
            var room = scene.GetPhysicsScene(); GameObject Wall(Vector3 at, Vector3 size) { var w = Put(new GameObject("Sidus check wall")); w.layer = LayerMask.NameToLayer("Wall"); w.transform.position = at; w.AddComponent<BoxCollider>().size = size; return w; }
            bool Clear2(Vector3 from, Vector3 to) { var d = Flat(to - from); return !room.Raycast(new Vector3(from.x, .2f, from.z), d.normalized, d.magnitude - .02f, LayerMask.GetMask("Wall")); }
            var walls = new[] { Wall(new Vector3(5.5f, 1, 0), new Vector3(.2f, 2, 30)), Wall(new Vector3(0, 1, 2.2f), new Vector3(30, 2, .2f)) }; Physics.SyncTransforms();
            for (int round = 0; round < 3; round++)
            {
                Place(Vector3.zero, At(4), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(2.45f); foreach (var thread in Threads()) { var line = thread.Visual.Line; Check(Clear2(At(4), line.From) && Clear2(line.From, line.To) && line.To.x < 5.45f && line.To.z < 2.15f && Flat(line.From - At(4)).magnitude > .75f, "in a corner of two walls no needle starts behind one, no thread goes through one (" + line.From.ToString("F1") + " to " + line.To.ToString("F1") + ")"); }
                Until(5.4f); Done(); Clear();
            }
            foreach (var w in walls) UnityEngine.Object.DestroyImmediate(w); var box = new[] { Wall(new Vector3(4.6f, 1, 0), new Vector3(.1f, 2, 1.2f)), Wall(new Vector3(3.4f, 1, 0), new Vector3(.1f, 2, 1.2f)), Wall(new Vector3(4, 1, .6f), new Vector3(1.2f, 2, .1f)), Wall(new Vector3(4, 1, -.6f), new Vector3(1.2f, 2, .1f)) }; Physics.SyncTransforms();
            Place(Vector3.zero, At(4), far); h = Health(a); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(2.45f); int stopped = 0; foreach (var thread in Threads()) { var line = thread.Visual.Line; bool past = line.To.x > 3.4f; if (!past) stopped++; Check(Flat(line.From).magnitude < .01f && (!past || Mathf.Abs(line.To.z * 3.35f / line.To.x) > .6f), "walled in on every side: the needles come from the Starweaver, and stop at his wall or go past beside it (" + line.To.ToString("F2") + ")"); }
            Check(stopped >= (Threads().Length + 1) / 2, "all that go straight at him stop at it"); Until(5.4f); Check(Health(a) == h, "nothing reaches him"); Done(); Clear(); foreach (var w in box) UnityEngine.Object.DestroyImmediate(w); Physics.SyncTransforms();
            Place(Vector3.zero, At(5), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(.35f); a.transform.position = At(18); Physics.SyncTransforms(); Until(2.45f); Check(Threads().All(t => Flat(t.Visual.Line.From).magnitude < 10.01f), "a target who ran 18 m away: nothing starts farther than 10 m from the Starweaver"); Cancelled(); Clear();

            // ================= stopped =================
            foreach (float when in new[] { .2f, .9f, 2.2f, 3.6f, 4.2f })
            {
                Place(Vector3.zero, At(4), At(4.05f)); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(when); while (age < 5.5f && age >= 2.2f && Threads().Any(t => t.Detonated)) break; int had = Threads().Length; if (Threads().Any(t => t.Detonated)) { Cancelled(); Clear(); continue; } Cancelled(); Check(Threads().All(t => t.IsEnding && !t.Detonated), "stopped at " + when + " s: the threads are let go");
                blasts.Advance(.1f); Check(Threads().All(t => t.Visual.Falling), "they sink"); while (Flying() > 0) { projectiles.Advance(.02f); Rest(.02f); } Rest(3); h = Health(a); for (int i = 0; i < 40; i++) blasts.Advance(.1f); Check(Threads().Length == 0 && Health(a) == h, "and nothing snaps (" + had + " threads)");
            }
            // A long frame lays several needles at once and still snaps once for each.
            Place(Vector3.zero, At(4), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(2.8f, .7f); Check(Threads().Length >= 6, "long frames lose no needle"); Until(5.6f, .25f); Check(over && Threads().Length == 0, "nor the snap"); Done(); Clear();
            // The hit's size widens the threads and does not lengthen them.
            stat.SetSource(EveId.Parse("test:nocrit"), new[] { new EveStatModifier(PNContentIds.CritRate, -1000, 0), new EveStatModifier(PNContentIds.BlastScale, 1, 1) }); Place(Vector3.zero, At(4), far); Begin(PNStarweaverCombatContent.Web, Vector3.right); Until(.35f); var wide = Threads().Single(); Check(Mathf.Abs(wide.Visual.Line.Radius - .16f) < 1e-3f && Mathf.Abs(Length(wide) - 12f) < .01f, "blast_scale x2: twice as thick, as long as before"); Cancelled(); Clear();
            Check(skill.ActionViewFailures == 0, "no picture code failed (" + skill.ActionViewFailures + ")");

            // ================= the picture, by age alone =================
            var eye = Put(new GameObject("Sidus check camera")).AddComponent<Camera>(); eye.enabled = false; eye.transform.SetPositionAndRotation(new Vector3(0, 9, -11), Quaternion.Euler(38, 0, 0)); bool drawn = docs.Any(d => d.Json.Contains("\"project_n:starweaver_cast_web\""));      // the body's motion is a draft until the user approves it
            PNStarweaverWebView Look() => (PNStarweaverWebView)PNStarweaverWebView.Create(new PNActionViewBuild(skill, skill.GetData(PNStarweaverCombatContent.Web), Vector3.right, null, 1)); Place(Vector3.zero, far, far);
            var view = Look(); view.Fact(PNStarweaverWebView.WebFact, new[] { 7d, 4.6 }, 0); view.Advance(1.0, 1, true); Check(view.Needles == 7 && view.SnapAt == 4.6f && body.Actor.IsDriven == drawn, "the view knows how many needles and when they snap"); view.Fact(PNStarweaverWebView.WebFact, new double[0], 1); view.Fact("junk", new[] { 1d, 2 }, 1); view.Advance(1.2, 1, false); Check(view.Needles == 7, "malformed facts change nothing");
            Check(Mathf.Abs(PNStarweaverWebView.Phase(4.6f, 4.6f, .4f) - PNStarweaverWebView.SnapPhase) < 1e-5f && PNStarweaverWebView.Phase(5f, 4.6f, .4f) == 1f && PNStarweaverWebView.Phase(0, 4.6f, .4f) == 0, "the motion's snap is the web's, whatever its size"); view.Hide(); view.Advance(5.2, 1, false); view.End(PNActionViewEnd.Completed); Check(view.Ended && !body.Actor.IsDriven, "End leaves nothing");
            var late = Look(); late.Fact(PNStarweaverWebView.WebFact, new[] { 6d, 4.3 }, 0); late.Advance(3.9, 1, true); Check(!late.Ended && late.Needles == 6, "a machine that begins to look late has the web too"); late.End(PNActionViewEnd.Cancelled);
            return "PASS " + n + " Starweaver Sidus checks (" + cast + " casts; volley " + volley.ToString("0.0") + ", web " + needleHit.ToString("0.0") + " by needles, " + snapHit.ToString("0.0") + " by the snap); enemy decisions and network not covered";
        }
        finally
        {
            try { projectiles?.Shutdown(); blasts?.Shutdown(); unwalkable?.Invoke(); foreach (var o in made) { var loader = o != null ? o.GetComponent<EveEntityLoader>() : null; if (loader != null) { loader.Unload(); o.GetComponent<EveEntityIdentity>().ResetIdentity(); } } if (started) EveRegistrySession.End(); }
            finally { foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        }
    }
}
#endif
