using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;
using UnityEngine.UIElements;

// EN: A real Player review (made for a release Player) of what its usual screens cannot reach there (Docs/ContentStagePlan.md section 16): the mobile button styles in Settings, the crafting list of the bag, and
//     the bundled scene of the sample `WorldAssetMod`. Active only with `--pn-release-list=<folder> --pn-auto-start=hall`; windowed, not batch mode, with an own `-pn-player-id=`.
//     A release has no sandbox world of its own, so the crafting list needs a mod that registers the world `check_sandbox:flat` (item use and building, flat map); each part is skipped, and says so, when its mod is not enabled.
// VI: Kiểm trong bản phát hành những màn bình thường không mở được ở đó: kiểu nút điện thoại, danh sách chế tạo, và cảnh trong gói Unity của `WorldAssetMod`.
public sealed class PNReleaseListPlayReview : MonoBehaviour
{
    private static readonly EveId BundleWorld = EveId.Parse("world_assets:scene"), SandboxWorld = EveId.Parse("check_sandbox:flat");
    private string folder;
    private int passes, fails;
    private readonly List<string> log = new List<string>();
    private static readonly List<string> errors = new List<string>();
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Say(string text) { log.Add(text); Debug.Log("ReleaseList " + text); }
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-release-list=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-release-list=") == null) return;
        var go = new GameObject("PNReleaseListPlayReview"); DontDestroyOnLoad(go); go.AddComponent<PNReleaseListPlayReview>();
    }
    private IEnumerator Start()
    {
        folder = Arg("--pn-release-list="); Directory.CreateDirectory(folder); Application.runInBackground = true; PNBagView.IgnoreFocus = true;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
        foreach (var part in new Func<IEnumerator>[] { Styles, Bundle, Crafting })
        {
            var stack = new Stack<IEnumerator>(); stack.Push(part());
            while (stack.Count > 0)
            {
                var top = stack.Peek(); bool more;
                try { more = top.MoveNext(); } catch (Exception error) { Verdict("no exception in " + part.Method.Name, false, error.ToString()); break; }
                if (!more) { stack.Pop(); continue; }
                if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
            }
        }
        lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
        File.WriteAllText(Path.Combine(folder, "result.txt"), string.Join("\n", log));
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
        yield return new WaitForSecondsRealtime(.5f); yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png"));
        yield return new WaitForSecondsRealtime(.5f);
    }

    // ---- the mobile button styles ----
    private IEnumerator Styles()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        var hub = EveRegistrySession.Context.Registry;
        Say("build " + (Debug.isDebugBuild ? "development" : "release") + ", game test content " + (hub.TestPacks.Allows(null) ? "on" : "off") + ", worlds of mods: " + hub.Get<PNWorldDefinition>().TryGet(BundleWorld, out _) + " " + hub.Get<PNWorldDefinition>().TryGet(SandboxWorld, out _));
        yield return new WaitForSecondsRealtime(2f);
        var root = FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).Select(d => d.rootVisualElement).First(r => r != null && r.Q("bag-root") != null);
        // the phone rows are asked for here; a PC does not show them
        var view = new PNSettingsView(root, () => { }, () => { }, null, true);
        IEnumerator Run(float seconds) { float until = Time.realtimeSinceStartup + seconds; while (Time.realtimeSinceStartup < until) { view.Tick(Time.unscaledDeltaTime); yield return null; } }
        IEnumerator Look(string row, string[] expected)
        {
            var trigger = view.Root.Q<Button>("pn-settings-" + row + "-trigger");
            Verdict("the row " + row + " is there", trigger != null); if (trigger == null) yield break;
            view.Root.Q<ScrollView>("pn-settings-rows").ScrollTo(trigger); yield return Run(.4f);
            using (var e = NavigationSubmitEvent.GetPooled()) { e.target = trigger; trigger.SendEvent(e); }
            yield return Run(.6f);
            string prefix = "pn-settings-" + row + "-option-";
            var options = view.Root.panel.visualTree.Query<Button>().Where(b => b.name != null && b.name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var ids = options.Select(b => b.name.Substring(prefix.Length)).ToArray();
            Verdict(row + " offers exactly the released entries", ids.Length > 0 && ids.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x => x, StringComparer.Ordinal)), string.Join(", ", options.Select(b => b.name.Substring(prefix.Length) + " \"" + b.text + "\"")));
            Verdict(row + " has a written name for each", options.All(b => b.text.Trim().Length > 0 && !b.text.Contains("ui.") && !b.text.Contains("project_n:")));
            yield return Shot("styles_" + row);
            using (var e = NavigationSubmitEvent.GetPooled()) { e.target = trigger; trigger.SendEvent(e); }
            yield return Run(.4f);
        }
        yield return Run(1.5f);
        yield return Look("mobile-icons", hub.MobileIconSets().Snapshot().Keys.Select(x => x.ToString()).ToArray());
        yield return Look("mobile-palette", hub.MobilePalettes().Snapshot().Keys.Select(x => x.ToString()).ToArray());
        view.Dispose(); yield return null;
    }

    // ---- the bundled scene of WorldAssetMod ----
    private IEnumerator Bundle()
    {
        var game = Game; var session = game.Session;
        if (!session.Registry.Get<PNWorldDefinition>().TryGet(BundleWorld, out _)) { Say("SKIPPED the bundled scene: world_assets is not enabled"); yield break; }
        Exception preparing = null;
        void Enrol(EveWorldContext world)
        {
            foreach (var request in ((PNEntityFactory)game.Factory).SceneEntities(world))
            {
                var local = request;
                var candidate = game.Scheduler.Enqueue(() => game.Factory.Get(local), l => game.Factory.Configure(l, local), game.Factory.Return, game.Factory.Published, e => preparing = e);
                game.Scheduler.AssociateWorld(candidate, world);
            }
        }
        var first = game.Worlds.Create(BundleWorld); var second = game.Worlds.Create(BundleWorld);
        yield return Wait("both bundled worlds", () => (first.CanExecute || first.State == EveWorldState.Failed) && (second.CanExecute || second.State == EveWorldState.Failed), 60);
        Verdict("the bundled scene loads twice side by side", first.CanExecute && second.CanExecute, first.State + " " + first.Failure + " / " + second.State + " " + second.Failure);
        if (!first.CanExecute || !second.CanExecute) yield break;
        Verdict("both share the loaded bundles", game.WorldAssets.LoadedCount == 2 && game.WorldAssets.LeaseReferences == 4, game.WorldAssets.LoadedCount + " bundles, " + game.WorldAssets.LeaseReferences + " leases");
        Enrol(first); Enrol(second);
        yield return Wait("the scenes' characters", () => preparing != null || session.Entities.Snapshot(first).Count == 2 && session.Entities.Snapshot(second).Count == 2, 60);
        Verdict("the two authored characters of each scene are ready", preparing == null && session.Entities.Snapshot(first).Count == 2 && session.Entities.Snapshot(second).Count == 2, preparing?.ToString());
        if (preparing == null)
        {
            var home = session.Entities.Snapshot(game.Worlds.DefaultWorld).FirstOrDefault(a => PNEntityRoles.IsPlayer(a));
            game.Local.Select(first, session.Entities.Snapshot(first)[0]);
            yield return Wait("the scene's view", () => PNViewCamera.Current != null && PNViewCamera.Current.cullingMask != 0 && (PNTransitionController.Current == null || !PNTransitionController.Current.IsShowing), 30);
            yield return new WaitForSecondsRealtime(1f); yield return Shot("bundle_scene");
            game.Local.Select(game.Worlds.DefaultWorld, home); yield return new WaitForSecondsRealtime(1f);
        }
        bool gone = false; yield return Wait("the first unload", () => gone = gone || game.Worlds.Unload(first), 60);
        Verdict("unloading one leaves the other and its bundles", second.CanExecute && session.Entities.Snapshot(second).Count == 2 && game.WorldAssets.LoadedCount == 2, game.WorldAssets.LoadedCount + " bundles, " + game.WorldAssets.LeaseReferences + " leases");
        gone = false; yield return Wait("the second unload", () => gone = gone || game.Worlds.Unload(second), 60);
        Verdict("the last unload frees every bundle", game.WorldAssets.LoadedCount == 0 && game.WorldAssets.LeaseReferences == 0, game.WorldAssets.LoadedCount + " bundles, " + game.WorldAssets.LeaseReferences + " leases");

        // a changed file is refused before the world is ready; the errors it logs are expected
        string path = Path.Combine(Application.persistentDataPath, "Mods", "world_assets", "world-scene"); var bytes = File.ReadAllBytes(path); int before; lock (errors) before = errors.Count;
        EveWorldContext broken = null;
        try { var changed = (byte[])bytes.Clone(); changed[0] ^= 1; File.WriteAllBytes(path, changed); broken = game.Worlds.Create(BundleWorld); yield return Wait("the refusal", () => broken.State == EveWorldState.Failed || broken.CanExecute, 60); }
        finally { File.WriteAllBytes(path, bytes); }
        Verdict("a changed bundle file is refused", broken.State == EveWorldState.Failed, broken.State + " " + broken.FirstFailure?.Message);
        gone = false; yield return Wait("the failed world's cleanup", () => gone = gone || broken.State == EveWorldState.Disposed || game.Worlds.Unload(broken), 60);
        lock (errors) { if (errors.Count > before) { Say("expected errors of the changed file: " + (errors.Count - before) + " first=" + errors[before]); errors.RemoveRange(before, errors.Count - before); } }
    }

    // ---- the crafting list ----
    private IEnumerator Crafting()
    {
        if (!EveRegistrySession.Context.Registry.Get<PNWorldDefinition>().TryGet(SandboxWorld, out _)) { Say("SKIPPED the crafting list: check_sandbox is not enabled"); yield break; }
        PNGameFlow.StartRoguelite(PNFlowMode.Host);
        PNNetworkManager manager = null;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && (manager = NetworkManager.singleton as PNNetworkManager) != null && manager.IsPlaying, 120);
        var ui = FindAnyObjectByType<PNUiRuntime>(); var session = EveRegistrySession.Context; var registry = session.Registry;
        var grid = manager.Worlds.Create(SandboxWorld); yield return Wait("the mod's sandbox world", () => grid.State == EveWorldState.Ready, 60);
        EveEntityLoader Body(EveWorldContext world) => (world == null ? session.Entities.Snapshot() : session.Entities.Snapshot(world)).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0);
        EveEntityLoader body = null; yield return Wait("a body in the lobby", () => (body = Body(null)) != null, 60);
        var entry = manager.Worlds.Get(grid).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
        entry.Character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString();
        entry.Prefab = body.GetComponent<PNFactoryEntity>()?.Prototype;
        PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
            yield return Wait("the move", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        yield return Wait("a body in the sandbox", () => Body(grid) != null, 30); body = Body(grid);
        Verdict("the player is in the mod's sandbox world", body != null, receipt.State + " " + receipt.Error); if (body == null) yield break;
        var containers = PNContainerService.Of(session); var bagKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid);
        yield return Wait("the bag", () => containers.World.TryGet(bagKey, out _), 20);
        Verdict("wood is in the bag", containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(registry, Id("wood"), 60), 0))).Ok);
        yield return Wait("the quick bar", () => ui.Bag.Available, 20); yield return new WaitForSecondsRealtime(2f);
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude))
            foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement.Q(name)?.RemoveFromHierarchy();

        var book = PNRecipeBook.Of(registry); string List(IEnumerable<string> ids) => string.Join(", ", ids);
        string[] Expected(string station) => registry.Recipes().Snapshot().Keys.Select(x => registry.Recipes().GetEffective(x)).Where(r => !r.Station.HasValue || station != null && r.Station.Value == Id(station)).Select(r => r.Id.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        ui.Bag.Open(); yield return new WaitForSecondsRealtime(1f);
        var shown = ui.Bag.RecipesShown.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Verdict("away from a station only the recipes made by hand are listed", shown.Length > 0 && shown.SequenceEqual(Expected(null)), List(shown));
        yield return Shot("craft_hand");
        var controller = PNGridWorldController.Find(grid); var definition = registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id("placeable_workbench"));
        var local = body.transform.position - controller.Host.transform.position; float cell = controller.Data.CellSize; int px = Mathf.FloorToInt(local.x / cell), pz = Mathf.FloorToInt(local.z / cell);
        PNPlacedObject bench = null; foreach (var (dx, dz) in new[] { (2, 0), (2, 1), (-3, 0), (-3, 1), (0, 2) }) if (controller.Placements.TryPlace(definition, px + dx, pz + dz, 0, out bench, out _)) break;
        Verdict("a workbench stands beside the player", bench != null);
        yield return new WaitForSecondsRealtime(1.5f);
        shown = ui.Bag.RecipesShown.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Verdict("beside a workbench its recipes are listed too", shown.Length > 1 && shown.SequenceEqual(Expected("workbench")), List(shown));
        Verdict("the list holds no test entry", registry.List<PNRecipeDefinition>(PNContentLists.Recipes).All(r => !r.IsTest) && !registry.TestPacks.Allows(null));
        yield return Shot("craft_workbench");
    }
}
