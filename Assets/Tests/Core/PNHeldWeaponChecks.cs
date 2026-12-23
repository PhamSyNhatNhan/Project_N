#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Weapons with a moveset of several mechanics on the authority (Docs/SandboxControlsPlan.md, SC2c): the two test weapons, a State of the moveset's own entry with its stat source and look, what ends it, a
// cooldown that goes on while the weapon is away, and one charge per copy. Edit Mode, the shipped prefab and content, no Mirror; the crows, other machines and pictures are checked in the Player.
public static class PNHeldWeaponChecks
{
    private const float Step = 1f / 60f;

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle stopped Edit Mode required.");
        int n = 0; void Check(bool ok, string what) { if (!ok) throw new Exception("Held weapon check " + n + ": " + what); n++; }
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        // Only here: the crow's burst (button 4) takes the presses of button 3 while it runs, as Gura's ultimate takes those of Attack.
        const string Burst = "\"entrySkillId\": \"project_n:test_crow_burst\","; int lent = Array.FindIndex(docs, x => x.Json.Contains(Burst)); var plain = docs[lent];
        docs[lent] = new EveContentDocument(plain.Name, plain.Json.Replace(Burst, Burst + " \"borrowSlots\": [\"project_n:hand_3\"],"), plain.ContentNamespace, plain.IsMetadata, plain.Dependencies, plain.RequiresStage);
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs, null, EveGameRuntime.TestContentOn);
        EveId Hand(int i) => EveId.Parse("project_n:hand_" + i);
        var tap = new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap); var release = new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap);
        var advance = typeof(PNSkill).GetMethod("AdvanceBindings", BindingFlags.Instance | BindingFlags.NonPublic); var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:held_weapons"));
            var managers = new GameObject("Held weapon managers"); UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(managers, scene);
            managers.AddComponent<PNAreaManager>().Initialize(EveRegistrySession.Context); managers.AddComponent<PNBlastManager>().Initialize(EveRegistrySession.Context);
            var projectiles = managers.AddComponent<PNProjectileManager>(); projectiles.Initialize(EveRegistrySession.Context, new PNProjectileProfile()); projectiles.ManualAdvance = true;
            var body = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Sandbox/Prefab/SandboxPlayer.prefab"), scene);
            body.SetActive(false); body.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(995191), EveId.Parse("project_n:gura"), 0); body.GetComponent<EveEntityLoader>().Load(hub); body.SetActive(true);
            var skill = body.GetComponent<PNSandboxSkill>(); var stat = body.GetComponent<PNStat>(); var abilities = body.GetComponent<PNAbilityManager>().Abilities;
            void Frames(int count) { for (int i = 0; i < count; i++) { advance.Invoke(skill, new object[] { Step }); abilities.Advance(Step); } }
            void Rest() { int f = 0; while (skill.CurrentInvocation != null) { Frames(1); if (++f > 600) throw new Exception("The cast never ended."); } }
            bool Press(int hand) { long before = skill.ActivationSerial; skill.RequestSlot(Hand(hand), tap); skill.RequestSlot(Hand(hand), release); return skill.ActivationSerial == before + 1; }
            double Power() => Math.Round(stat.Evaluate(PNContentModule.AttackPower), 3);
            PNHeldMovesetDefinition Set(EveId id) => hub.HeldMovesets().Get(id); var none = Array.Empty<EveStatModifier>();
            var staff = PNTestCrowStaff.Item; var staffSet = Set(PNTestCrowStaff.Moveset); var shot = PNTestOneShotBehavior.Item; var shotSet = Set(EveId.Parse("project_n:test_one_shot_moveset")); var blade = Set(EveId.Parse("project_n:practice_blade_moveset"));

            // ---- the crow staff
            Check(!abilities.Defines(PNTestCrowStaff.Form), "a body that never held the staff does not know its form"); double bare = Power();
            Check(skill.Take(staff, null, staffSet, none) && abilities.Defines(PNTestCrowStaff.Form) && !abilities.IsActive(PNTestCrowStaff.Form) && Power() == bare, "holding it brings the form, which is off");
            Check(skill.SelectedBindingAbilityIds.Contains(PNTestCrowStaff.Form) && skill.SelectedBindingAbilityIds.Contains(PNTestCrowStaff.FormReady), "its Abilities are shown while it is held: " + string.Join(",", skill.SelectedBindingAbilityIds));
            Check(!Press(3) && !Press(4), "buttons 3 and 4 do nothing out of the form"); PNTestCrowButton.Strikes.Clear();
            var ready = abilities.GetCooldown(PNTestCrowStaff.FormReady);
            Check(Press(2) && abilities.IsActive(PNTestCrowStaff.Form) && ready.Current == 0 && PNTestCrowButton.Strikes.Count == 0, "button 2 turns into a crow and spends the form's charge");
            Check(Power() == bare + 10, "the form's stat source counts: " + bare + " -> " + Power()); Rest(); Check(abilities.IsActive(PNTestCrowStaff.Form), "the form outlives the cast that began it");
            foreach (var pair in new[] { (1, "test_crow_claw"), (2, "test_crow_feather"), (3, "test_crow_flock"), (4, "test_crow_burst") })
            { Check(Press(pair.Item1) && skill.CurrentInvocation != null, "as a crow button " + pair.Item1 + " strikes"); Rest(); Check(PNTestCrowButton.Strikes.TryGetValue(EveId.Parse("project_n:" + pair.Item2), out int made) && made == 1, "with its own skill " + pair.Item2); }
            long borrowed = skill.BorrowedInputSerial; Check(Press(4) && !Press(3) && skill.BorrowedInputSerial == borrowed + 2 && PNTestCrowButton.Strikes[EveId.Parse("project_n:test_crow_flock")] == 1, "a running strike takes another hand button's press when its profile borrows it"); Rest();
            // time runs out
            int seconds = 0; while (abilities.IsActive(PNTestCrowStaff.Form)) { Frames(60); if (++seconds > 10) throw new Exception("The form never ended."); }
            Check(Power() == bare && !Press(3) && !Press(2), "when its time is over the numbers and the buttons are the calm ones again, and the form still recovers (" + seconds + " s)");
            // put away in the middle
            for (int i = 0; i < 60 * 21 && ready.Current == 0; i++) Frames(1); Check(ready.Current == 1 && Press(2), "after 20 s it can be done again"); Rest(); Check(Power() == bare + 10, "and counts again");
            Check(Press(4), "a strike of the crow begins"); Frames(3); Check(!skill.Take(EveId.Parse("project_n:practice_blade"), null, blade, none) && abilities.IsActive(PNTestCrowStaff.Form), "putting it away waits for the strike, still as a crow"); int wait = 0;
            while (!skill.Take(EveId.Parse("project_n:practice_blade"), null, blade, none)) { Frames(1); if (++wait > 120) throw new Exception("The swap never came."); }
            Check(!abilities.IsActive(PNTestCrowStaff.Form) && Power() == bare && skill.Hold.Moveset.Id == blade.Id, "then the form is over with it, and its numbers");
            Check(!skill.SelectedBindingAbilityIds.Contains(PNTestCrowStaff.Form) && !skill.SelectedBindingAbilityIds.Contains(PNTestCrowStaff.FormReady), "nothing of it is shown any more"); double left = ready.CooldownRemaining; Frames(120);
            Check(Math.Abs(left - ready.CooldownRemaining - 2) < .05, "its cooldown goes on while it is away: " + left.ToString("0.0") + " -> " + ready.CooldownRemaining.ToString("0.0"));
            Check(skill.Take(staff, null, staffSet, none) && !Press(2) && ready.CooldownRemaining > 0, "taking it out again does not bring the charge back");
            // death
            ready.ResetToFull(); Check(Press(2), "a crow once more"); Check(skill.LetGo(PNHeldExit.Died) && !abilities.IsActive(PNTestCrowStaff.Form) && Power() == bare && skill.CurrentInvocation == null, "death ends the form at once");

            // ---- one shot per copy
            var marks = new[] { "a", "b", "c", "d", "e" }; PNTestOneShotBehavior.Shots = 0;
            foreach (var mark in marks) { Check(skill.Take(shot, mark, shotSet, none) && skill.Hold.Copy == mark, "copy " + mark + " is in the hand"); Check(Press(1) && !Press(1), "it fires once and only once"); Rest(); Check(!Press(1), "and not again after the cast"); }
            Check(PNTestOneShotBehavior.Shots == 5 && abilities.PutAwayCopies.Count == 4, "five copies, five shots; four recover put away: " + abilities.PutAwayCopies.Count);
            Frames(60 * 10); Check(skill.Take(shot, "a", shotSet, none), "back to the first"); double a = abilities.GetCooldown(PNTestOneShotBehavior.Ready).CooldownRemaining; Check(skill.Take(shot, "e", shotSet, none), "and to the last");
            double e = abilities.GetCooldown(PNTestOneShotBehavior.Ready).CooldownRemaining; Check(a < e - 1 && e < 20.5 && !Press(1), "each has its own time left: " + a.ToString("0.0") + " and " + e.ToString("0.0"));
            Frames(60 * 21); foreach (var mark in marks) Check(skill.Take(shot, mark, shotSet, none) && Press(1) == true, "copy " + mark + " fires again after 30 s, wherever it was"); Rest();
            // a gesture that is held does not go over to the next copy
            Frames(60 * 31); skill.Take(shot, "a", shotSet, none); skill.RequestSlot(Hand(1), tap); Rest(); int shots = PNTestOneShotBehavior.Shots; Check(skill.Take(shot, "b", shotSet, none), "swapped with the button down");
            skill.RequestSlot(Hand(1), new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.Repeat)); skill.RequestSlot(Hand(1), release); Check(PNTestOneShotBehavior.Shots == shots && Press(1), "the button still down fires nothing with the next copy; pressed again it does");
            Rest(); skill.LetGo(PNHeldExit.Switched);

            // ---- marks
            var made0 = PNItems.Create(hub, shot, 1); var marked = PNItemCopies.Marked(made0);
            Check(PNItemCopies.MarkOf(made0) == null && PNItemCopies.MarkOf(marked)?.Length == PNItemCopies.MarkLength && PNItemCopies.Marked(marked) == marked && PNItemCopies.MarkOf(PNItemCopies.Marked(made0)) != PNItemCopies.MarkOf(marked), "a mark is given once and differs from copy to copy");
            Check(PNItemCopies.Needed(hub, shotSet) && !PNItemCopies.Needed(hub, staffSet) && !PNItemCopies.Needed(hub, blade) && PNItemCopies.IsPlain(marked) && PNItemCopies.IsPlain(made0), "only a weapon that counts per copy needs one, and it is still a plain item");
        }
        finally
        {
            try
            {
                foreach (var root in scene.GetRootGameObjects()) if (root != null) foreach (var loader in root.GetComponentsInChildren<EveEntityLoader>(true)) { try { loader.Unload(); } catch (Exception) { } }
                foreach (var root in scene.GetRootGameObjects()) if (root != null) foreach (var areas in root.GetComponentsInChildren<PNAreaManager>(true)) areas.Shutdown(); // Edit Mode calls no OnDisable: a slow area would stay in the renderer's list.
                foreach (var root in scene.GetRootGameObjects()) if (root != null) root.SetActive(false);
            }
            finally { try { if (EveRegistrySession.State != EveSessionState.Stopped) EveRegistrySession.End(); } finally { EditorSceneManager.ClosePreviewScene(scene); } }
        }
        return "PASS " + n + " held weapon checks";
    }
}
#endif
