#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// A sandbox body in the hand of one player (Docs/SandboxControlsPlan.md, SC2a): its buttons, what is held, Enter and Exit exactly once, swapping in the middle of a strike both ways, attack speed. Edit Mode,
// the shipped prefab and content, the authority, no Mirror. The bag, the world and other machines are checked in the Player.
public static class PNSandboxControlsChecks
{
    private const float Step = 1f / 60f;
    // A moveset with a class of its own, as a mod registers one: it writes down what it is told.
    private sealed class Diary : PNHeldMoveset
    {
        public static readonly List<string> Lines = new List<string>();
        public Diary(PNHeldMovesetContext context) : base(context) { }
        public override void Enter() => Lines.Add("enter " + Context.Item.Path + " " + Power(Context.Skill));
        public override void Exit(PNHeldExit reason) => Lines.Add("exit " + reason + " " + Power(Context.Skill));
        public override void OnHitConfirmed(PNSkillActionContext context, PNStat target, PNDamageResult result) => Lines.Add("hit " + context.SkillId.Path);
        public override void Dispose() => Lines.Add("dispose");
    }
    private sealed class Module : EveIContentModule
    {
        public void RegisterTest(EveRegistryHub hub) { }
        public void Register(EveRegistryHub hub)
        {
            hub.HeldMovesetTypes().Register(new PNHeldMovesetTypeDefinition(EveId.Parse("test:diary_moveset"), c => new Diary(c)));
            hub.HeldMovesets().Register(new PNHeldMovesetDefinition(EveId.Parse("test:diary"), Array.Empty<EveId>(), new[] { new PNHeldButton(EveId.Parse("project_n:hand_2"), PNHeldItemContent.PracticeSlashProfile) }, implementation: EveId.Parse("test:diary_moveset")));
        }
    }
    private static double Power(PNPlayerSkill skill) => Math.Round(skill.GetComponent<PNStat>().Evaluate(PNContentModule.AttackPower), 3);

    public static string Run()
    {
        if (EditorApplication.isPlaying || EveRegistrySession.State != EveSessionState.Stopped) throw new InvalidOperationException("Idle stopped Edit Mode required.");
        int n = 0; void Check(bool ok, string what) { if (!ok) throw new Exception("Sandbox controls check " + n + ": " + what); n++; }
        var docs = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "Mods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule(), new Module() }, docs, null, EveGameRuntime.TestContentOn);
        EveId Hand(int i) => EveId.Parse(i == 5 ? "project_n:test_hand_5" : "project_n:hand_" + i);
        var tap = new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap); var release = new PNSkillInputEvent(PNSkillInputPhase.Canceled, PNSkillInteraction.Tap);
        var advance = typeof(PNSkill).GetMethod("AdvanceBindings", BindingFlags.Instance | BindingFlags.NonPublic);
        var speeds = new List<string>(); var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            EveRegistrySession.Begin(); EveRegistrySession.Start(hub, EveSessionRole.Offline, EveContentCompatibility.Create(hub, docs, "test:sandbox_controls"));
            foreach (var character in new[] { "gura", "eve" })
            {
                var body = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Character/Sandbox/Prefab/SandboxPlayer.prefab"), scene);
                body.SetActive(false); body.GetComponent<EveEntityIdentity>().Assign(new EveEntityId(character == "gura" ? 995181 : 995182), EveId.Parse("project_n:" + character), 0);
                body.GetComponent<EveEntityLoader>().Load(hub); body.SetActive(true);
                var skill = body.GetComponent<PNSandboxSkill>(); var stat = body.GetComponent<PNStat>(); double bare = Power(skill);
                void Frames(int count) { for (int i = 0; i < count; i++) advance.Invoke(skill, new object[] { Step }); }
                bool Press(int hand) { int before = PNHeldStrikeBehavior.Strikes; bool taken = skill.RequestSlot(Hand(hand), tap); skill.RequestSlot(Hand(hand), release); return taken && PNHeldStrikeBehavior.Strikes == before + 1; }
                int CastFrames() { int f = 0; while (skill.CurrentInvocation != null) { Frames(1); if (++f > 1200) throw new Exception("The strike never ended."); } return f; }
                PNHeldMovesetDefinition Set(string id) => hub.HeldMovesets().Get(EveId.Parse(id));
                EveStatModifier[] More(double value) => new[] { new EveStatModifier(PNContentModule.AttackPower, value, 0) };
                var blade = EveId.Parse("project_n:practice_blade"); var five = EveId.Parse("project_n:test_five_blade"); var diary = EveId.Parse("test:diary_item");

                Check(string.Join(",", skill.Slots) == string.Join(",", Enumerable.Range(1, 5).Select(Hand)), character + " has the five registered buttons: " + string.Join(",", skill.Slots));
                Check(skill.Slots.All(s => !skill.HasWork(s)) && !Press(1) && !Press(5), "with empty hands no button does anything");
                Check(!skill.RequestSlot(PNSkillSlots.Attack, tap) && !skill.RequestSlot(PNSkillSlots.Dash, tap), "the slots of a roguelite body are not there");
                Check(body.GetComponent<PNAbilityManager>().Abilities.Instances.All(x => x.Id == EveId.Parse("project_n:potion_wait") && !x.IsActive), "none of the character's Abilities is there: " + string.Join(",", body.GetComponent<PNAbilityManager>().Abilities.Instances.Select(x => x.Id)));

                // Holding.
                int changes = 0; skill.HoldChanged += () => changes++;
                var ten = More(10);
                Check(skill.Take(blade, null, Set("project_n:practice_blade_moveset"), ten) && skill.Hold.Item == blade && skill.Entered == 1 && skill.Exited == 0, "the practice sword is taken");
                Check(skill.HasWork(Hand(1)) && !skill.HasWork(Hand(2)) && Power(skill) > bare, "it gives button 1 and its attack power: " + bare + " -> " + Power(skill));
                double armed = Power(skill); for (int i = 0; i < 10; i++) { skill.Take(blade, null, Set("project_n:practice_blade_moveset"), ten); Frames(1); }
                Check(skill.Entered == 1 && changes == 1, "asking again every frame is not a new hold");
                Check(skill.Take(blade, null, Set("project_n:practice_blade_moveset"), More(25)) && skill.Entered == 1 && Power(skill) > armed, "an upgrade changes the numbers and nothing else"); skill.Take(blade, null, Set("project_n:practice_blade_moveset"), ten);
                Check(!Press(2) && Press(1), "only button 1 strikes"); Check(!Press(1), "not twice at once"); CastFrames();
                // A Buff that changes a button of a roguelite body runs its time here and changes nothing.
                body.GetComponent<PNBuffManager>().Buffs.Suspend(false);   // Edit Mode never enables the manager
                var rebind = body.GetComponent<PNBuffManager>().Buffs.Apply(new PNBuffApplyRequest(EveId.Parse("project_n:buff_skill_binding_template"), PNCombatSource.Capture(stat))); Frames(1);
                Check(rebind.Error == null && rebind.Handle.IsAlive && skill.HasWork(Hand(1)) && !skill.HasWork(Hand(2)) && Press(1), "a Buff for a roguelite button does no harm here: " + rebind.Status + " " + rebind.Message + " " + rebind.Error); CastFrames();

                // Attack speed: a strike of 0.4 s.
                var source = EveId.Parse("test:attack_speed"); double speed = stat.Evaluate(PNContentIds.AttackSpeed); var line = character + " slash";
                foreach (double wanted in new[] { 50d, 100d, 200d })
                {
                    stat.SetSource(source, new[] { new EveStatModifier(PNContentIds.AttackSpeed, wanted - speed, 0) });
                    double real = stat.Evaluate(PNContentIds.AttackSpeed); Check(Math.Abs(real - wanted) < .01, "attack speed is set to " + wanted + " (" + real + ")");
                    Check(Press(1), "a strike at " + wanted); double seconds = CastFrames() * Step; line += " " + wanted + "%=" + seconds.ToString("0.000");
                    Check(Math.Abs(seconds - .4 / (wanted / 100)) <= 2 * Step, "at " + wanted + "% the strike takes " + seconds + " s");
                }
                stat.RemoveSource(source); speeds.Add(line);

                // Swapping while a strike runs: finished first, with its own numbers.
                Check(Press(1), "a strike begins"); Frames(3);
                Check(!skill.Take(five, null, Set("project_n:test_five_moveset"), More(30)) && skill.SwapPending && skill.Hold.Item == blade && Power(skill) == armed && skill.CurrentInvocation != null, "the next item waits for the strike, which keeps its numbers");
                Check(!Press(1), "and nothing new starts meanwhile"); int waited = 0;
                while (!skill.Take(five, null, Set("project_n:test_five_moveset"), More(30))) { Frames(1); if (++waited > 60) throw new Exception("The swap never came."); }
                Check(waited > 10 && skill.CurrentInvocation == null && skill.Hold.Item == five && skill.Entered == 2 && skill.Exited == 1 && skill.LastExit == PNHeldExit.Switched && !skill.SwapPending, "then it is in the hand (" + waited + " frames)");
                Check(Power(skill) > armed, "with its own attack power");
                for (int i = 1; i <= 5; i++) { Check(Press(i), "button " + i + " of five strikes"); CastFrames(); }
                // A moveset that cuts instead.
                Check(Press(1), "the slow strike begins"); Frames(3); var cut = skill.CurrentInvocation;
                Check(skill.Take(blade, null, Set("project_n:practice_blade_moveset"), ten) && cut != null && skill.CurrentInvocation == null && skill.Hold.Item == blade, "a moveset with CancelCurrent is left at once");

                // Closed buttons (carrying something) do not put the item away.
                int entered = skill.Entered; skill.SetClosedSlots(skill.Slots); Check(!Press(1) && skill.Hold != null && skill.Entered == entered, "closed buttons are refused and the item stays");
                skill.SetClosedSlots(null); Check(Press(1) && skill.Entered == entered, "opened again they work, without a new hold");
                // The thing is gone in the middle of the strike.
                Check(!skill.LetGo(PNHeldExit.Gone) && skill.Hold != null, "letting go waits for the strike too"); CastFrames();
                Check(skill.LetGo(PNHeldExit.Gone) && skill.Hold == null && skill.LastExit == PNHeldExit.Gone && Power(skill) == bare && skill.Slots.All(s => !skill.HasWork(s)), "nothing is left of it"); int left = skill.Exited;
                Check(skill.LetGo(PNHeldExit.Gone) && skill.Exited == left, "empty hands let go of nothing");

                // Reasons and order, seen by a moveset of its own.
                Diary.Lines.Clear(); var list = Set("test:diary");
                skill.Take(diary, null, list, ten); skill.LetGo(PNHeldExit.Switched);
                skill.Take(diary, null, list, ten); Check(Press(2), "its button strikes"); Frames(2); Check(skill.LetGo(PNHeldExit.Died) && skill.CurrentInvocation == null, "death does not wait for the strike");
                skill.Take(diary, null, list, ten); Press(2); Check(skill.LetGo(PNHeldExit.LeftWorld) && skill.CurrentInvocation == null, "nor does leaving the world");
                string held = " " + armed; Check(string.Join("|", Diary.Lines) == string.Join("|", new[] { "enter diary_item" + held, "exit Switched" + held, "dispose", "enter diary_item" + held, "exit Died" + held, "dispose", "enter diary_item" + held, "exit LeftWorld" + held, "dispose" }),
                    "Enter and Exit come once each, while the item's stats count: " + string.Join("|", Diary.Lines));
                skill.LetGo(PNHeldExit.Switched);
                // A button held on the owner's machine: its strokes here follow that machine (PNSkillRemoteInput). A repeat that found the stroke still running there ("b") begins none here; one that began a stroke
                // there ("g") waits for the stroke that still runs here and then begins under its own key.
                skill.Take(blade, null, Set("project_n:practice_blade_moveset"), ten); if (character == "gura") PNAbilityOwnerFixture.Attach();
                var target = PNSyncTarget.ForEntity(new EveEntityId(character == "gura" ? 995181 : 995182), 1); var service = new PNSyncService(hub, true, 0, EveRegistrySession.Context);
                var view = body.AddComponent<PNSkillOwnerView>(); var remote = body.AddComponent<PNSkillRemoteInput>(); service.RegisterObject(target, skill); view.OnBound(service, target); remote.OnBound(service, target);
                skill.Bindings.TryGet(Hand(1), out var bladeProfile); long key = 100;
                void Send(PNSkillInputPhase phase, string flag) { var row = new Newtonsoft.Json.Linq.JObject { ["k"] = ++key, ["s"] = Hand(1).ToString(), ["p"] = (int)phase, ["i"] = (int)PNSkillInteraction.Repeat, ["f"] = bladeProfile.ToString() }; if (flag != null) row[flag] = 1; service.ReceiveCommand(0, target, PNSkillRemoteInput.Command, row); }
                int strokes = PNHeldStrikeBehavior.Strikes; Send(PNSkillInputPhase.Started, null); Send(PNSkillInputPhase.Performed, "g"); long firstKey = key;
                Check(PNHeldStrikeBehavior.Strikes == strokes + 1 && skill.CurrentInvocation != null, "the first repeat of a held button strikes"); Frames(3);
                Send(PNSkillInputPhase.Performed, "b"); Check(remote.QueuedCount == 0 && remote.AckedKey == key, "a repeat during the stroke on both machines is used up");
                Send(PNSkillInputPhase.Performed, "g"); long nextKey = key; Check(remote.QueuedCount == 1 && PNHeldStrikeBehavior.Strikes == strokes + 1, "a stroke the owner began while this one still runs waits");
                var early = skill.CurrentInvocation; int behind = 0; while (remote.QueuedCount > 0) { Frames(1); remote.Pump(0); if (++behind > 60) throw new Exception("The next stroke never came."); }
                Check(PNHeldStrikeBehavior.Strikes == strokes + 2 && skill.CurrentInvocation != null && !ReferenceEquals(skill.CurrentInvocation, early) && PNSkillCastKey.InputOf(skill.CurrentInvocation.CastKey) == nextKey, "and begins when it is over, under its own key"); CastFrames();
                Send(PNSkillInputPhase.Performed, "b"); Check(PNHeldStrikeBehavior.Strikes == strokes + 2 && skill.CurrentInvocation == null && remote.AckedKey == key, "a repeat that came while the owner's stroke still ran begins none here");
                Send(PNSkillInputPhase.Performed, null); Check(PNHeldStrikeBehavior.Strikes == strokes + 3, "an owner that could not guess leaves it to this machine"); CastFrames(); Send(PNSkillInputPhase.Canceled, null);
                // The owner's machine holds the next item at once; here the last strike of the old one still runs. A press for the next item waits for the swap instead of being refused, and not for ever.
                var fiveSet = Set("project_n:test_five_moveset"); var oldProfile = bladeProfile; bladeProfile = fiveSet.Buttons.First(b => b.Slot == Hand(1)).Profile;
                Send(PNSkillInputPhase.Started, null); Check(remote.QueuedCount == 0 && remote.Refusals.Any(r => r.Key == key && r.Reason == "binding"), "a press for an item nobody is changing to is refused"); Send(PNSkillInputPhase.Canceled, null);
                Check(Press(1), "a strike of the old item begins"); Frames(3); strokes = PNHeldStrikeBehavior.Strikes; Check(!skill.Take(five, null, fiveSet, ten) && skill.SwapPending, "and the next item waits for it");
                Send(PNSkillInputPhase.Started, null); long earlyKey = key; Send(PNSkillInputPhase.Performed, null); Send(PNSkillInputPhase.Canceled, null);
                Check(remote.QueuedCount == 3 && remote.Refusals.All(r => r.Key != earlyKey) && PNHeldStrikeBehavior.Strikes == strokes, "its press waits here, with what follows it"); waited = 0;
                while (!skill.Take(five, null, fiveSet, ten)) { remote.Pump(0); Frames(1); if (++waited > 60) throw new Exception("The swap never came."); }
                remote.Pump(0); Check(remote.QueuedCount == 0 && remote.AckedKey == key && PNHeldStrikeBehavior.Strikes == strokes + 1 && PNSkillCastKey.InputOf(skill.CurrentInvocation.CastKey) >= earlyKey, "and strikes with the next item as soon as it is there"); CastFrames();
                skill.Take(blade, null, Set("project_n:practice_blade_moveset"), ten); Check(Press(1), "another strike of the old item"); Frames(1); skill.Take(five, null, fiveSet, ten); strokes = PNHeldStrikeBehavior.Strikes; Send(PNSkillInputPhase.Started, null); earlyKey = key; Send(PNSkillInputPhase.Canceled, null);
                for (int i = 0; i < 60 && remote.QueuedCount > 0; i++) remote.Pump(.005);
                Check(remote.QueuedCount == 0 && remote.Refusals.Any(r => r.Key == earlyKey && r.Reason == "binding") && PNHeldStrikeBehavior.Strikes == strokes, "past 0.25 s it is refused like any press for something not in the hand"); CastFrames(); bladeProfile = oldProfile;
                remote.OnUnbound(); view.OnUnbound(); service.Dispose(); skill.LetGo(PNHeldExit.Switched);
                skill.Take(diary, null, list, ten); Diary.Lines.Clear(); body.GetComponent<EveEntityLoader>().Unload(); Check(string.Join("|", Diary.Lines) == "dispose" && skill.Hold == null, "a body that is unloaded disposes what it held"); body.SetActive(false);
            }
        }
        finally
        {
            try
            {
                foreach (var root in scene.GetRootGameObjects()) if (root != null) foreach (var loader in root.GetComponentsInChildren<EveEntityLoader>(true)) { try { loader.Unload(); } catch (Exception) { } }
                foreach (var root in scene.GetRootGameObjects()) if (root != null) root.SetActive(false);
            }
            finally { try { if (EveRegistrySession.State != EveSessionState.Stopped) EveRegistrySession.End(); } finally { EditorSceneManager.ClosePreviewScene(scene); } }
        }
        return "PASS " + n + " sandbox controls checks; " + string.Join("; ", speeds);
    }
}
#endif
