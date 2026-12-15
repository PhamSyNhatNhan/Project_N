using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // EN: What saves made with test content do without it (Docs/ContentStagePlan.md section 7, S5), in THREE Player runs over one folder. Active only with `--pn-stage-save=<folder>
    //     --pn-stage-save-phase=<on|off|again> -pn-run-save-dir=<folder>/run --pn-auto-start=hall` (same `-pn-player-id` each time); `--pn-stage-save-world=<folder>` names the store of a world
    //     that PNItemSavePlayChecks wrote with test content on.
    //     on (with `--pn-content-test`): a test item goes into the personal storage, and a run is started as a test character, which saves it. off (without the flag, also a release build): the
    //     world, the run and the character are refused or replaced, the stack is kept as an unknown item, and no save file changes. again (with the flag): everything is back.
    // VI: Bản lưu tạo khi bật đồ thử, mở ở lần chạy không bật, rồi mở lại khi bật.
    public sealed class PNStageSavePlayChecks : MonoBehaviour
    {
        private const string TestItem = "project_n:practice_charm", TestCharacter = "project_n:visual_hero", WorldKey = "item-save";
        private static readonly EveId Wood = EveId.Parse("project_n:wood");
        private string folder, phase;
        private int passes, fails;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private static PNContainerService Containers => EveRegistrySession.IsReady ? PNContainerService.Of(EveRegistrySession.Context) : null;
        private void Say(string text) { log.Add(text); Debug.Log("StageSave " + phase + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-stage-save=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-stage-save=") == null) return;
            var go = new GameObject("PNStageSavePlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNStageSavePlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-stage-save="); phase = Arg("--pn-stage-save-phase=") ?? "on"; Directory.CreateDirectory(folder); Application.runInBackground = true;
            // The profile and the storage file live in the test folder; nothing of the real ones is written.
            PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
            var run = Run();
            while (true)
            {
                bool more; try { more = run.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
                if (!more) break; yield return run.Current;
            }
            lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 240 ? e.Substring(0, 240) : e)));
            Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
            File.WriteAllText(Path.Combine(folder, phase + ".txt"), (fails == 0 ? "PASS " : "FAIL ") + passes + "\n" + string.Join("\n", log));
            Application.Quit(fails == 0 ? 0 : 1);
        }

        private IEnumerator Wait(string what, Func<bool> condition, float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
            Verdict("in time: " + what, false);
        }
        private IEnumerator Shot(string name)
        {
            yield return new WaitForSecondsRealtime(1f); yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, phase + "_" + name + ".png"));
            yield return new WaitForSecondsRealtime(.5f);
        }

        // Every file below a folder with the hash of its bytes.
        private static string Fingerprint(string path)
        {
            if (!Directory.Exists(path)) return "none";
            using (var sha = SHA256.Create())
                return string.Join(";", Directory.GetFiles(path, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal)
                    .Select(x => Path.GetFileName(x) + "=" + BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(x)), 0, 6)));
        }
        private static PNItemStack Kept(out int slot)
        {
            slot = -1; var storage = Containers.Find(Containers.StorageKey);
            for (int i = 0; i < storage.Count; i++) if (storage[i]?.Item.ToString() == TestItem) { slot = i; return storage[i]; }
            return null;
        }
        private static string SavedStorage() => string.Join("\n", Directory.GetFiles(PNPlayerProfileService.Folder, "*.json").Select(File.ReadAllText));

        private IEnumerator ReadWorld(Action<PNGridSaveRead, Exception> done)
        {
            var compatibility = PNGameBootstrap.Runtime.Content.Compatibility;
            var read = PNGridWorldSaves.ReadAsync(new PNWorldFileStore(Arg("--pn-stage-save-world=")), WorldKey, compatibility);
            yield return Wait("the world file is read", () => read.IsCompleted, 30);
            if (read.IsFaulted) done(null, read.Exception.GetBaseException()); else done(read.Result, null);
        }

        private IEnumerator Run()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady && Containers != null, 120);
            var registry = EveRegistrySession.Current; bool on = phase != "off";
            bool known = PNItemCatalog.Of(registry).TryGet(EveId.Parse(TestItem), out _);
            Verdict(on ? "test content is on" : "test content is off", known == on && (PNGameBootstrap.Runtime.Content.Compatibility.TestContent != null) == on, "development build " + Debug.isDebugBuild);
            string worldFolder = Arg("--pn-stage-save-world="), runFolder = Arg("-pn-run-save-dir=");
            string worldBefore = worldFolder == null ? null : Fingerprint(worldFolder), runBefore = Fingerprint(runFolder);

            if (phase == "on")
            {
                var given = Containers.Profile.Apply(new PNItemTransaction(new PNItemAdd(Containers.StorageKey, PNItems.Create(registry, EveId.Parse(TestItem)), 2), new PNItemAdd(Containers.StorageKey, PNItems.Create(registry, Wood, 5), 3)));
                Verdict("a test item goes into the personal storage", given.Ok && Containers.SaveProfile() && SavedStorage().Contains(TestItem), given.Refusal);
                PNPlayerProfileService.SetLastCharacter(TestCharacter);
                PNGameFlow.StartRoguelite(PNFlowMode.Offline);
                yield return Wait("the run is saved", () => PNGameFlow.Phase == PNFlowPhase.Run && !PNGameFlow.Busy && PNRunSaveService.Peek().Save != null, 120);
                var save = PNRunSaveService.Peek().Save;
                Verdict("a run of the test character is saved", save != null && PNRunSaveService.SeatOf(save, PNPlayerProfileService.PlayerId)?.Character.ToString() == TestCharacter, save?.Definition.ToString());
                yield return new WaitForSecondsRealtime(2f);
                yield break;
            }

            // the world
            if (worldFolder != null)
            {
                PNGridSaveRead read = null; Exception refused = null;
                yield return ReadWorld((r, e) => { read = r; refused = e; });
                if (on) Verdict("the world file opens again", read != null, refused?.Message);
                else Verdict("the world file is refused and says test content is why", refused != null && refused.Message.Contains("Test content differs"), refused?.GetType().Name + ": " + refused?.Message);
                Verdict("the world files are as they were", Fingerprint(worldFolder) == worldBefore, worldBefore);
            }

            // the personal storage
            var stack = Kept(out int slot);
            Verdict("storage was read and keeps the stack", Containers.ProfileStatus == PNContainerFileStatus.Loaded && stack != null && slot == 2, Containers.ProfileStatus + " slot " + slot);
            if (stack != null)
            {
                var status = PNItems.Check(registry, stack);
                Verdict(on ? "the item is known again" : "the item is an unknown item", status == (on ? PNItemStatus.Ok : PNItemStatus.UnknownItem), status.ToString());
                // The file is written again by a change beside it: the stack must be in the new file too.
                var beside = Containers.Profile.Apply(new PNItemTransaction(new PNItemAdd(Containers.StorageKey, PNItems.Create(registry, Wood, 1), 3)));
                Verdict("a change beside it is saved and the stack stays in the file", beside.Ok && Containers.SaveProfile() && SavedStorage().Contains(TestItem) && Kept(out _) != null, beside.Refusal);
            }

            // the saved run and the last character
            var kept = PNRunSaveService.Peek().Save;
            Verdict("the saved run is still there", kept != null);
            if (kept != null)
            {
                var problem = PNRunSaveService.Check(kept, registry);
                Verdict(on ? "the saved run can be continued" : "the saved run cannot be continued, with a reason", problem == (on ? PNRunSaveProblem.None : PNRunSaveProblem.Content), problem.ToString());
            }
            var ui = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>(); var flow = ui.MenuFlow;
            Verdict("the last character is still the test character in the profile", PNPlayerProfileService.Current.LastCharacter == TestCharacter, PNPlayerProfileService.Current.LastCharacter);
            Verdict("the menu opens", new PNMenuController(ui).OpenHall());
            yield return Wait("mode screen", () => flow.Current is PNModeScreen && !flow.IsBusy, 15);
            ((PNModeScreen)flow.Current).Pick();
            yield return Wait("setup screen", () => flow.Current is PNSetupScreen && !flow.IsBusy, 15);
            ((PNSetupScreen)flow.Current).Choose(0);
            yield return Wait("resume screen", () => flow.Current is PNResumeScreen && !flow.IsBusy, 15);
            var resume = flow.Current as PNResumeScreen;
            Verdict(on ? "Continue can be pressed" : "Continue is off", resume != null && resume.CanContinue == on);
            yield return Shot("resume");
            Verdict("the run files are as they were", Fingerprint(runFolder) == runBefore, runBefore);
            if (!on || resume == null) yield break;
            resume.Continue();
            yield return Wait("the run goes on", () => PNGameFlow.Phase == PNFlowPhase.Run && !PNGameFlow.Busy && EveRegistrySession.IsReady && EveRegistrySession.Context.Entities.Snapshot().Any(x => x.IsReady && PNEntityRoles.IsPlayer(x)), 120);
            string played = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => PNEntityRoles.IsPlayer(x))?.GetComponent<PNStat>().CharacterId.ToString();
            Verdict("the run goes on as the test character", played == TestCharacter, played);
            yield return Shot("run");
        }
    }
}
