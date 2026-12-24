using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;
using Phase = UnityEngine.InputSystem.TouchPhase;

// EN: The sandbox on a phone, with simulated fingers on the real path (Docs/SandboxControlsPlan.md SC3): a host goes from the Hall to the flat sandbox world and uses every kind of thing by its buttons (tap,
//     pull) and by touching the scene, walks at the same time, changes its mind. It cannot say how the controls FEEL: speeds, places and sizes are settled by hand on a phone.
//     Start: the Editor in Play Mode from PNTitle with the trigger file `.utmp/HandTouchTrigger.txt` (line 1 = output directory); or a development Player with
//     `--pn-hand-touch-review=<dir> --pn-auto-start=hall --pn-content-test`. Read `result.txt` and the PNG files. Saves nothing (its profile lies in the output directory).
//     With `--pn-hand-touch-play` as well it only stocks the bag and sets up things to work on and to strike (dummies that do not fight back), then leaves the sandbox to a real hand: this is how the feel is judged on a phone.
// VI: Sandbox trên điện thoại, kiểm bằng ngón tay giả lập trên đường chạy thật: từng món bằng nút (chạm, kéo) và bằng chạm thẳng, vừa đi vừa chạm, đổi ý giữa chừng. Không nói được cảm giác tay.
public sealed class PNHandTouchPlayReview : MonoBehaviour
{
    public static string Result { get; private set; } = "";
    private const string Switch = "--pn-hand-touch-review=";
    private string folder; private bool player;
    private static bool Play => Environment.GetCommandLineArgs().Contains("--pn-hand-touch-play");
    private int passes, fails;
    private readonly List<string> log = new List<string>(), errors = new List<string>();
    private Touchscreen screen;
    private InputSettings.BackgroundBehavior background;
#if UNITY_EDITOR
    private InputSettings.EditorInputBehaviorInPlayMode editorInput;
#endif
    private PNUiRuntime ui; private EveWorldContext grid; private PNGridWorldController controller; private EveEntityLoader body; private PNSandboxSkill skill; private PNContainerService containers; private PNContainerKey bagKey;
    private Vector3 home;
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; var text = (ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : ""); log.Add(text); Debug.Log("HandTouch " + text); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        var output = Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(Switch, StringComparison.Ordinal))?.Substring(Switch.Length); bool built = output != null;
        if (!built)
        {
            var trigger = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "HandTouchTrigger.txt"); if (!Application.isEditor || !File.Exists(trigger)) return;
            output = File.ReadAllText(trigger).Trim(); File.Delete(trigger);
        }
        Result = ""; var go = new GameObject("PNHandTouchPlayReview"); DontDestroyOnLoad(go); var review = go.AddComponent<PNHandTouchPlayReview>(); review.folder = output; review.player = built;
    }

    private IEnumerator Start()
    {
        Directory.CreateDirectory(folder); Application.runInBackground = true; background = InputSystem.settings.backgroundBehavior; if (!Play) InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
#if UNITY_EDITOR
        editorInput = InputSystem.settings.editorInputBehaviorInPlayMode; InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
#endif
        PNBagView.IgnoreFocus = !Play; Application.logMessageReceived += Logged;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
        if (player) PNPlayerProfileService.SetLastCharacter("project_n:gura");
        // The switch for touching is changed on the way: never in the settings of whoever runs this.
        PNSettingsService.Shutdown(); PNSettingsService.Load(new PNSettingsStore(Path.Combine(folder, "settings")));
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Verdict("exception", false, error.ToString()); break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        if (Play && fails == 0) yield break;
        PNSettingsService.Shutdown();
        Verdict("no Error or Exception in the log", errors.Count == 0, errors.Count + " " + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Result = (fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed"; log.Add(Result);
        File.WriteAllText(Path.Combine(folder, "result.txt"), string.Join("\n", log)); Debug.Log("HandTouch " + Result);
        Restore(); if (player) Application.Quit(fails == 0 ? 0 : 1);
    }
    private void Logged(string message, string stack, LogType type) { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add(type + ": " + message); }
    private void Restore()
    {
        if (!PNBagView.IgnoreFocus) return;
        Application.logMessageReceived -= Logged; PNBagView.IgnoreFocus = false; InputSystem.settings.backgroundBehavior = background;
#if UNITY_EDITOR
        InputSystem.settings.editorInputBehaviorInPlayMode = editorInput;
#endif
        if (ui != null) ui.ShowMobileControls = false; if (screen != null) InputSystem.RemoveDevice(screen); screen = null;
        if (!Play) PNReviewInput.Restore();
    }
    private void OnDestroy() => Restore();

    // ---- fingers ----
    private IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds; while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        log.Add("TIMEOUT waiting for " + what);
    }
    private static IEnumerator Frames(int n = 3) { for (int i = 0; i < n; i++) yield return null; }
    private static IEnumerator Seconds(float s) { float until = Time.time + s; while (Time.time < until) yield return null; }
    private IEnumerator Shot(string name) { yield return Frames(2); var path = Path.Combine(folder, name + ".png"); if (Application.isMobilePlatform && path.StartsWith(Application.persistentDataPath, StringComparison.Ordinal)) path = path.Substring(Application.persistentDataPath.Length + 1); ScreenCapture.CaptureScreenshot(path); yield return Frames(4); }
    private float Unit => Screen.width / ui.HudRoot.resolvedStyle.width;
    private void Touch(int finger, Vector2 at, Phase phase) => InputSystem.QueueStateEvent(screen, new TouchState { touchId = finger, phase = phase, position = at });
    private Vector2 On(VisualElement element) { var p = element.worldBound.center; return new Vector2(p.x * Unit, Screen.height - p.y * Unit); }
    private Vector2 On(string name) => On(ui.HudRoot.Q(name) ?? throw new InvalidOperationException("no element " + name));
    private Vector2 At(Vector3 local) { var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main; return camera.WorldToScreenPoint(controller.Host.transform.position + local); }
    private Vector2 Cell(int x, int z) { float s = controller.Data.CellSize; return At(new Vector3((x + .5f) * s, 0, (z + .5f) * s)); }
    private IEnumerator Tap(Vector2 at, float held = .07f, int finger = 7) { Touch(finger, at, Phase.Began); yield return Seconds(held); Touch(finger, at, Phase.Ended); yield return Frames(6); }
    // From a button, `way` in interface units with +y up; the finger stays down.
    private IEnumerator PullFrom(string button, Vector2 way, float seconds, int finger = 7)
    { var from = On(button); Touch(finger, from, Phase.Began); yield return Frames(2); for (int i = 1; i <= 4; i++) { Touch(finger, from + way * Unit * i / 4f, Phase.Moved); yield return null; } yield return Seconds(seconds); }
    private IEnumerator Lift(string button, Vector2 way, int finger = 7) { Touch(finger, On(button) + way * Unit, Phase.Ended); yield return Frames(6); }
    private IEnumerator Slide(Vector2 from, Vector2 to, float seconds, int finger = 7) { for (float t = 0; t < seconds; t += Time.deltaTime) { Touch(finger, Vector2.Lerp(from, to, t / seconds), Phase.Moved); yield return null; } Touch(finger, to, Phase.Moved); yield return Frames(3); }

    // ---- the world ----
    private bool Shown(string name) { for (var e = ui.HudRoot.Q(name); e != null; e = e.parent) if (e.resolvedStyle.display == DisplayStyle.None) return false; return ui.HudRoot.Q(name) != null; }
    private string Buttons => string.Join(",", new[] { "attack", "skill", "ulti", "dash", "burst", "hand-1", "hand-2", "hand-3", "hand-4" }.Where(x => Shown("mobile-" + x)));
    private Rect Zone => ui.HudRoot.Q("mobile-move-zone").worldBound;
    private bool SmallZone { get { var all = ui.HudRoot.Q("mobile-safe-area").worldBound; return Mathf.Abs(Zone.width / all.width - .4f) < .01f && Mathf.Abs(Zone.height / all.height - .6f) < .01f && Mathf.Abs(Zone.yMax - all.yMax) < 1f; } }
    private bool FullZone { get { var all = ui.HudRoot.Q("mobile-safe-area").worldBound; return Mathf.Abs(Zone.width / all.width - .5f) < .01f && Mathf.Abs(Zone.height / all.height - 1f) < .01f; } }
    private PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var c) ? c : null;
    private int Count(string item) { var bag = Get(bagKey); return Enumerable.Range(0, bag.Count).Where(i => bag[i] != null && bag[i].Item == Id(item)).Sum(i => bag[i].Count); }
    private PNPlaceableDefinition Def(string name) => EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id(name));
    private PNPlacedObject Put(string name, int x, int z) { if (!controller.Placements.TryPlace(Def(name), x, z, 0, null, out var placed, out var why)) throw new InvalidOperationException(name + " at " + x + "," + z + ": " + why); return placed; }
    private List<PNPlacedObject> All(string name) => controller.Placements.All.Where(x => x.Definition.Id == Id(name)).ToList();
    private Vector3 Here => body.transform.position - controller.Host.transform.position;
    private int Cx => Mathf.FloorToInt(Here.x / controller.Data.CellSize); private int Cz => Mathf.FloorToInt(Here.z / controller.Data.CellSize);
    private float Off(PNPlacedObject o, int x, int z) { float s = controller.Data.CellSize; var a = o.Area(s); return new Vector2(a.X - (x + .5f) * s, a.Z - (z + .5f) * s).magnitude; }
    private void Touchable(bool on) { PNSettingsService.Apply(PNSettingsService.Current.WithTouchScene(on)); }
    private IEnumerator Tidy(bool ground = false)
    {
        foreach (var o in controller.Placements.All.ToList()) controller.Placements.Remove(o.Id);
        body.transform.position = home; var rigid = body.GetComponent<Rigidbody>(); if (rigid != null) { rigid.position = home; rigid.linearVelocity = Vector3.zero; }
        if (ground)
        {
            var data = controller.Data; int f = data.GroundFactor, gx = Cx / f, gz = Cz / f; var batch = new PNGridEditBatch(); PNGroundLayer L(string name) => PNGroundLayer.Square((ushort)data.Palette.ToList().IndexOf("project_n:" + name));
            for (int z = gz - 3; z <= gz + 3; z++) for (int x = gx - 4; x <= gx + 4; x++) batch.Add(PNGridEdit.GroundStack(x * f, z * f, new[] { L("grass") })); controller.Editor.Submit(batch);
        }
        yield return Seconds(.45f);
    }
    private int slot;
    // Takes a quick slot by touching it, as a player does.
    private IEnumerator Hold(int index)
    { if (ui.HudRoot.Q("quick-" + index).resolvedStyle.display == DisplayStyle.None) { yield return Tap(On("quick-page")); yield return Seconds(.15f); } yield return Tap(On("quick-" + index)); yield return Wait("slot " + index, () => ui.Bag.Selected == index, 2); yield return Seconds(.25f); slot = index; }

    private IEnumerator Run()
    {
        // From the title the Hall has to be asked for: until something boots, the flow calls the title "Hall" too.
        bool Title() => UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "PNTitle";
        if (Application.isEditor && Title()) { yield return new WaitForSecondsRealtime(1f); PNGameFlow.StartBoot(PNBootTarget.Hall); }
        yield return Wait("hall", () => !Title() && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        PNGameFlow.StartRoguelite(PNFlowMode.Host); PNNetworkManager manager = null;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && (manager = NetworkManager.singleton as PNNetworkManager) != null && manager.IsPlaying, 120);
        ui = FindAnyObjectByType<PNUiRuntime>(); if (ui == null || manager == null) { Verdict("the host is up", false); yield break; }
        if (!Play) PNReviewInput.Silence();
        ui.ShowMobileControls = true; if (!Play) screen = InputSystem.AddDevice<Touchscreen>("PNHandTouch");
        yield return Wait("the phone's buttons", () => Buttons.Length > 0, 10); yield return Seconds(1f);
        Verdict("a roguelite body keeps its five buttons and half the screen to walk", Buttons == "attack,skill,ulti,dash,burst" && FullZone && !Shown("mobile-scene"), Buttons);

        grid = manager.Worlds.Create(PNGridIds.SandboxTestFlat); yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60);
        var session = EveRegistrySession.Context;
        EveEntityLoader Own(EveWorldContext world) => session.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0 && (world == null || ReferenceEquals(x.LoadContext.Identity.World, world)));
        yield return Wait("lobby body", () => Own(null) != null, 60); var first = Own(null); if (first == null) { Verdict("the host has a body", false); yield break; }
        var entry = manager.Worlds.Get(grid).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
        entry.Character = first.LoadContext.Identity.CharacterId.ToString(); entry.Prefab = first.GetComponent<PNFactoryEntity>()?.Prototype; PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { first }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
            yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        yield return Wait("body", () => Own(grid) != null, 30); body = Own(grid); skill = body != null ? body.GetComponent<PNSandboxSkill>() : null;
        Verdict("the player is in the sandbox test world", skill != null, receipt.State + " " + receipt.Error); if (skill == null) yield break;
        controller = PNGridWorldController.Find(grid); containers = PNContainerService.Of(session); bagKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid);
        yield return Wait("bag", () => Get(bagKey) != null && ui.Bag.Available, 30);
        var goods = new[] { ("test_pickaxe", 1), ("test_table", 20), ("test_soil_block", 50), ("test_hammer", 1), ("practice_blade", 1), ("health_potion", 5), ("test_throw_torch", 20), ("test_one_shot", 1), ("test_crow_staff", 1) };
        foreach (var o in Enumerable.Range(0, Get(bagKey).Count).Where(i => Get(bagKey)[i] != null).ToList()) containers.World.Apply(new PNItemTransaction(new PNItemRemove(bagKey, o, Get(bagKey)[o].Count)));
        var given = containers.World.Apply(new PNItemTransaction(goods.Select((x, i) => (PNItemOp)new PNItemAdd(bagKey, PNItems.Create(session.Registry, Id(x.Item1), x.Item2), i)).ToArray())); Verdict("nine things are in the bag", given.Ok, given.Refusal);
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude)) foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement.Q(name)?.RemoveFromHierarchy();
        yield return Seconds(2.5f); home = body.transform.position; Touchable(true); yield return Tidy(true); yield return Seconds(.6f);
        if (Play) { yield return Ground(session); yield break; }

        yield return Empty(); yield return Placing(); yield return MindChanged(); yield return Laying(); yield return Shaping(); yield return Fighting(session); yield return Working(); yield return Drinking(); yield return Aiming(); yield return Carrying(); yield return Switched();
    }

    // Things for a real hand: trees, ore and a table to work on, two dummies to strike, one of them behind the others' reach. They come back when they are gone.
    private IEnumerator Ground(EveSessionContext session)
    {
        int cx = Cx, cz = Cz; var things = new[] { ("placeable_test_tree", 6, 5), ("placeable_test_tree", -7, 4), ("placeable_test_ore", 8, -1), ("placeable_test_ore", -6, -3), ("placeable_test_table", 3, 6), ("placeable_test_berry_bush", -3, 6) };
        var dummies = new EveEntityLoader[2]; Exception failed = null; var places = new[] { new Vector3(3.2f, 0, .4f), new Vector3(-3.4f, 0, 1.2f) };
        for (int i = 0; i < dummies.Length; i++)
        {
            int n = i; PNEntityHosts.For(session).TrySpawn(new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy", World = grid, WorldIncarnation = grid.Incarnation, ContentSlot = "main", SceneKey = "sandbox:touch" + n, EntityKey = "", Position = home + places[n] }, null, loader => dummies[n] = loader, error => failed = error);
            yield return Wait("dummy " + n, () => dummies[n] != null || failed != null, 20);
        }
        Verdict("two dummies stand there", dummies.All(x => x != null), failed?.Message); Debug.Log("HandTouch PLAY READY"); File.WriteAllText(Path.Combine(folder, "ready.txt"), string.Join("\n", log));
        while (this != null && controller != null)
        {
            foreach (var (name, x, z) in things) if (!controller.Placements.All.Any(o => o.Definition.Id == Id(name) && Off(o, cx + x, cz + z) < 1.5f)) controller.Placements.TryPlace(Def(name), cx + x, cz + z, 0, null, out _, out _);
            foreach (var (item, least, index) in new[] { ("test_table", 5, 1), ("test_soil_block", 10, 2), ("health_potion", 2, 5), ("test_throw_torch", 5, 6) }) if (Count(item) < least) containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(session.Registry, Id(item), 5), index, partial: true)));
            yield return new WaitForSecondsRealtime(6f);
        }
    }

    private IEnumerator Empty()
    {
        float wide = ui.HudRoot.Q("portrait-host").worldBound.width, star = ui.HudRoot.Q("toggle-pause").worldBound.width; var bar = ui.HudRoot.Q("player-hp").worldBound;
        Verdict("the top edge stands bigger than on a desktop", ui.TopScale > 1.2f && Mathf.Abs(wide - 56 * ui.TopScale) < 1 && Mathf.Abs(star - 64 * ui.TopScale) < 1.5f && bar.width > 280, wide.ToString("F0") + " " + star.ToString("F0") + " " + bar);
        yield return Hold(9); Verdict("empty hands: no button, the whole left half to walk, the scene takes no finger", Buttons == "" && FullZone && !Shown("mobile-scene") && skill.AimPoint == null, Buttons); yield return Shot("01_empty");
    }

    private IEnumerator Placing()
    {
        const string Table = "placeable_test_table"; yield return Hold(1);
        var big = ui.HudRoot.Q("mobile-hand-1"); var style = ui.HudRoot.Q("mobile-hand-4");
        var set = PNMobileStyleCatalog.ResolveIconSet(PNSettingsService.Current.MobileIconSet);
        PNMobileIconGeometry Picture(string name) => ui.HudRoot.Q("mobile-" + name).Q<PNMobileIconView>().Shown;
        Verdict("the buttons wear the pictures of the roguelite's buttons at the same places", new[] { ("hand-1", "attack"), ("hand-2", "skill"), ("hand-3", "dash"), ("hand-4", "ulti") }.All(x => Picture(x.Item1) != null && ReferenceEquals(Picture(x.Item1), Picture(x.Item2))), set.Id.ToString());
        Verdict("a table: the buttons it uses stand at their places", Buttons == "hand-1,hand-4" && Mathf.Abs(big.resolvedStyle.width - 128) < 1 && Mathf.Abs(style.resolvedStyle.width - 88) < 1 && Mathf.Abs(big.resolvedStyle.left - 301) < 1 && Mathf.Abs(big.resolvedStyle.top - 137) < 1, Buttons + " " + big.resolvedStyle.left + "," + big.resolvedStyle.top);
        Verdict("the move zone shrinks to its corner and the scene takes a finger", SmallZone && Shown("mobile-scene"), Zone.ToString()); yield return Shot("02_table");
        yield return Tap(On(big)); yield return Seconds(.3f); Verdict("a tap on the button puts one down in front", All(Table).Count == 1, All(Table).Count.ToString());

        yield return Tidy(); var start = PNHandPlacing.Front(skill); yield return PullFrom("mobile-hand-1", new Vector2(24, 0), .5f); float slow = (skill.AimPoint.Value - start).x; yield return Shot("03_pull");
        var knob = big.Q("mobile-knob"); var picture = big.Q(className: "mobile-button-icon"); var rim = big.Q<PNMobileKnobRim>("mobile-knob-rim");
        float little = knob.resolvedStyle.translate.x, bulge = rim.Bulge; bool slight = knob.resolvedStyle.display == DisplayStyle.Flex && little > 20 && Mathf.Abs(picture.resolvedStyle.translate.x - little) < .1f && bulge > 3 && Mathf.Abs(rim.style.rotate.value.angle.value) < 5;
        // The full pull goes the other way: the first one already brought the spot near the end of the reach.
        Touch(7, On(big) + new Vector2(-90, 0) * Unit, Phase.Moved); yield return Frames(2); float from = skill.AimPoint.Value.x; float t0 = Time.time; yield return Seconds(.25f); float fast = (from - skill.AimPoint.Value.x) / (Time.time - t0), full = -knob.resolvedStyle.translate.x, most = rim.Bulge; var kept = skill.AimPoint.Value; yield return Lift("mobile-hand-1", new Vector2(-90, 0)); yield return Seconds(.3f);
        Verdict("a pulled button looks like the move stick: its picture goes with the finger on a disc, the rim gives way around it", slight && full > 25 && full < 27 && most > bulge + 3 && picture.resolvedStyle.scale.value == Vector3.one, little.ToString("F1") + " " + full.ToString("F1") + ", bulge " + bulge.ToString("F1") + " " + most.ToString("F1"));
        Verdict("let go, it is the plain button again", knob.resolvedStyle.display == DisplayStyle.None && rim.resolvedStyle.display == DisplayStyle.None && picture.resolvedStyle.translate == Vector3.zero && big.Q(className: "mobile-outer-ring").resolvedStyle.display == DisplayStyle.Flex);
        Verdict("a slight pull moves the spot slowly, a full one fast", slow > .8f && slow < 2.2f && fast > 9f && fast < 13f, slow.ToString("F2") + " m in half a second, then " + fast.ToString("F1") + " m/s");
        Verdict("letting go of a pull places nothing and the spot stays", All(Table).Count == 0 && skill.AimPoint.HasValue && Mathf.Abs(skill.AimPoint.Value.x - kept.x) < .7f, All(Table).Count + " " + skill.AimPoint);
        kept = skill.AimPoint.Value; int styled = skill.Choice.Style; yield return Tap(On(style)); Verdict("the style button changes the picture and leaves the spot alone", skill.Choice.Style != styled && skill.AimPoint == kept, styled + "->" + skill.Choice.Style + " " + skill.AimPoint);
        // Pulled on and on, the spot stops where the hand still reaches.
        yield return PullFrom("mobile-hand-1", new Vector2(90, 0), 1.2f); float edge = Vector3.Distance(skill.AimPoint.Value, body.transform.position); yield return Seconds(.4f); float held = Vector3.Distance(skill.AimPoint.Value, body.transform.position); yield return Shot("03b_full"); yield return Lift("mobile-hand-1", new Vector2(90, 0)); yield return Seconds(.2f);
        var last = PNHandPlacing.Aim(skill); Verdict("a long pull stops at the end of the reach, where placing is still allowed", edge > 3.5f && Mathf.Abs(edge - held) < .05f && last != null && last.Allowed && skill.AimPoint.HasValue && Mathf.Abs(Vector3.Distance(skill.AimPoint.Value, body.transform.position) - held) < .05f, edge.ToString("F2") + " " + held.ToString("F2") + " " + skill.AimPoint + " " + last?.Reason);
        yield return Tidy(); yield return Hold(9); yield return Hold(1); yield return Tap(Cell(Cx + 3, Cz + 2)); yield return Seconds(.3f); var placed = All(Table).FirstOrDefault(); Verdict("a touch on the scene places there", placed != null && Off(placed, Cx + 3, Cz + 2) < .6f, placed == null ? "none" : Off(placed, Cx + 3, Cz + 2).ToString("F2"));

        yield return Tidy(); Vector2 a = Cell(Cx + 3, Cz + 3), b = Cell(Cx + 4, Cz - 2); Touch(7, a, Phase.Began); yield return Seconds(.4f); int during = All(Table).Count; var seen = ui.Bag.Hand.PreviewPoint; yield return Shot("04_finger_down"); yield return Slide(a, b, .4f); var seenNow = ui.Bag.Hand.PreviewPoint; int moved = All(Table).Count;
        Touch(7, b, Phase.Ended); yield return Seconds(.35f); placed = All(Table).FirstOrDefault();
        Verdict("a finger down only shows, sliding moves the picture, lifting places where it ended", during == 0 && moved == 0 && seen.HasValue && seenNow.HasValue && (seen.Value - seenNow.Value).magnitude > 1.5f && All(Table).Count == 1 && Off(placed, Cx + 4, Cz - 2) < .6f, during + " " + moved + " " + All(Table).Count);

        // two hands
        yield return Tidy(); var thumb = new Vector2(Zone.center.x, ui.HudRoot.resolvedStyle.height - Zone.center.y) * Unit; var was = Here; a = Cell(Cx + 2, Cz + 3);
        Touch(3, thumb, Phase.Began); yield return Frames(2); Touch(3, thumb + new Vector2(0, -60) * Unit, Phase.Moved); yield return Seconds(.15f); Touch(7, a, Phase.Began); yield return Seconds(.15f); Touch(8, Cell(Cx - 1, Cz + 4), Phase.Began); yield return Frames(4); Touch(8, Cell(Cx - 1, Cz + 4), Phase.Ended); yield return Frames(4); during = All(Table).Count; var walked = Here - was;
        Touch(7, a, Phase.Ended); yield return Seconds(.1f); Touch(3, thumb + new Vector2(0, -60) * Unit, Phase.Ended); yield return Seconds(.3f);
        Verdict("one thumb walks while a finger places, and a second finger on the scene is nobody's", walked.z < -.4f && during == 0 && All(Table).Count == 1, "walked " + walked + " placed " + All(Table).Count);

        // the spot stands in the world while one walks
        yield return Tidy(); yield return PullFrom("mobile-hand-1", new Vector2(0, 80), .15f); yield return Lift("mobile-hand-1", new Vector2(0, 80)); kept = skill.AimPoint ?? default; Touch(3, thumb, Phase.Began); yield return Frames(2); Touch(3, thumb + new Vector2(50, 0) * Unit, Phase.Moved); yield return Seconds(.3f); Touch(3, thumb + new Vector2(50, 0) * Unit, Phase.Ended); yield return Seconds(.2f);
        Verdict("a chosen spot stands still while one walks", skill.AimPoint.HasValue && (skill.AimPoint.Value - kept).magnitude < .02f, kept + " " + skill.AimPoint); yield return Tap(On(big)); yield return Seconds(.3f); placed = All(Table).FirstOrDefault(); float s = controller.Data.CellSize; var local = kept - controller.Host.transform.position;
        Verdict("and the button places on it", placed != null && Off(placed, Mathf.FloorToInt(local.x / s), Mathf.FloorToInt(local.z / s)) < .8f, placed == null ? ui.Bag.ReasonShown : "ok");
        // a quick tap in the corner that walks
        yield return Tidy(); was = Here; yield return Tap(thumb, .05f); yield return Seconds(.2f); Verdict("a quick tap in the move corner chooses the spot and places nothing", All(Table).Count == 0 && (Here - was).magnitude < .15f, skill.AimPoint + " " + (Here - was).magnitude.ToString("F2"));
    }

    private IEnumerator MindChanged()
    {
        const string Table = "placeable_test_table"; yield return Tidy(); Put(Table, Cx + 3, Cz + 3); yield return Frames(3); int refusals = skill.Choice.Refusals; Vector2 free = Cell(Cx + 3, Cz - 2), taken = Cell(Cx + 3, Cz + 3);
        Touch(7, free, Phase.Began); yield return Frames(4); yield return Slide(free, taken, .25f); bool red = !ui.Bag.Hand.AimedAllowed; yield return Shot("05_red"); Touch(7, taken, Phase.Ended); yield return Seconds(.35f);
        Verdict("lifting on a red spot places nothing and says why", red && All(Table).Count == 1 && skill.Choice.Refusals > refusals && !string.IsNullOrEmpty(ui.Bag.ReasonShown), red + " " + All(Table).Count + " " + ui.Bag.ReasonShown);
        Touch(7, free, Phase.Began); yield return Frames(5); yield return Tap(On("quick-0"), .06f, 5); yield return Seconds(.25f); Touch(7, free, Phase.Ended); yield return Seconds(.3f); Verdict("changing the item under the finger gives the touch up", All(Table).Count == 1 && ui.Bag.Selected == 0, All(Table).Count + " slot " + ui.Bag.Selected);
        yield return Hold(1); Touch(7, free, Phase.Began); yield return Frames(5); ui.Bag.Toggle(); yield return Seconds(.2f); Touch(7, free, Phase.Ended); yield return Frames(4); ui.Bag.Toggle(); yield return Seconds(.3f); Verdict("opening the bag gives the touch up", All(Table).Count == 1 && !ui.Bag.IsOpen, All(Table).Count.ToString());
        Touch(7, free, Phase.Began); yield return Frames(5); Touch(7, free, Phase.Canceled); yield return Seconds(.3f); Verdict("a touch the system takes away does nothing", All(Table).Count == 1, All(Table).Count.ToString());
        yield return PullFrom("mobile-hand-1", new Vector2(40, 0), .1f); Touch(7, On("mobile-hand-1") + new Vector2(2, 0) * Unit, Phase.Moved); yield return Frames(3); yield return Lift("mobile-hand-1", new Vector2(2, 0)); yield return Seconds(.25f); Verdict("a pull brought back to the button places nothing", All(Table).Count == 1, All(Table).Count.ToString());
        // too far away: red, and never somewhere else instead
        yield return Tidy(); yield return Tap(Cell(Cx + 12, Cz)); yield return Seconds(.35f); Verdict("a touch out of reach places nothing anywhere", All(Table).Count == 0, All(Table).Count.ToString());
    }

    private IEnumerator Laying()
    {
        yield return Tidy(true); yield return Hold(2); var data = controller.Data; int f = data.GroundFactor, gx = Cx / f, gz = Cz / f + 1; int Laid() { int n = 0; for (int z = gz - 3; z <= gz + 2; z++) for (int x = gx - 3; x <= gx + 3; x++) if (data.LayerCount(x, z) > 1) n++; return n; }
        float side = f * data.CellSize; Vector2 Middle(int x) => At(new Vector3((x + .5f) * side, 0, (gz + .5f) * side)); Verdict("a block of soil: one button", Buttons == "hand-1" && Laid() == 0, Buttons + " " + Laid());
        Vector2 a = Middle(gx - 1), b = Middle(gx + 2); Touch(7, a, Phase.Began); yield return Seconds(.25f); int at = Laid(); yield return Slide(a, b, 1.6f); yield return Seconds(.3f); int laid = Laid(); yield return Shot("06_paint"); Touch(7, b, Phase.Ended); yield return Seconds(.4f); int after = Laid();
        Verdict("a finger lays ground wherever it goes", at == 1 && laid == 4 && after == 4, at + " " + laid + " " + after); int left = Count("test_soil_block"); Verdict("each cell cost one block", left == 46, left.ToString());
        yield return Tidy(true); yield return Tap(On("mobile-hand-1"), .5f); yield return Seconds(.3f); Verdict("the button lays one cell a tap, however long it is held", Laid() == 1, Laid().ToString());
    }

    private IEnumerator Shaping()
    {
        yield return Tidy(true); var data = controller.Data; int f = data.GroundFactor, gx = Cx / f + 1, gz = Cz / f; controller.Editor.Submit(new PNGridEditBatch().Add(PNGridEdit.GroundStack(gx * f, gz * f, new[] { "grass", "test_soil" }.Select(x => PNGroundLayer.Square((ushort)data.Palette.ToList().IndexOf("project_n:" + x)))))); yield return Seconds(.5f);
        yield return Hold(3); float side = f * data.CellSize; var middle = At(new Vector3((gx + .5f) * side, 0, (gz + .5f) * side)); string Shape() { var l = data.Layer(gx, gz, 1); return data.Shapes[l.Shape].Id + "|" + l.Variant + "|" + l.Held; } var before = Shape();
        Verdict("the hammer: two buttons", Buttons == "hand-1,hand-2", Buttons); yield return Tap(middle); yield return Seconds(.4f); var once = Shape(); Verdict("a touch gives the ground its next shape", once != before, before + " -> " + once);
        var from = On("mobile-hand-2"); Touch(7, from, Phase.Began); yield return Seconds(.25f); bool open = ui.Bag.Ring.Shown; Touch(7, from + new Vector2(-70, 40) * Unit, Phase.Moved); yield return Seconds(.2f); int picked = skill.Choice.Picked; int now = skill.Choice.RingCurrent; yield return Shot("07_ring"); Touch(7, from + new Vector2(-70, 40) * Unit, Phase.Ended); yield return Seconds(.45f); var chosen = Shape();
        Verdict("the other button opens the ring, the pull picks from it, lifting gives that shape", open && picked >= 0 && !ui.Bag.Ring.Shown && (picked == now || chosen != once), "picked " + picked + " now " + now + ": " + once + " -> " + chosen);
        Verdict("the ring's pull does not move the spot away", skill.AimPoint.HasValue && ui.Bag.Hand.Spot != null && ui.Bag.Hand.Spot.Region.X0 / f == gx && ui.Bag.Hand.Spot.Region.Z0 / f == gz);
    }

    private IEnumerator Fighting(EveSessionContext session)
    {
        yield return Tidy(true); yield return Hold(4); Verdict("a sword: one button, the scene strikes", Buttons == "hand-1" && SmallZone, Buttons);
        var where = body.transform.position + new Vector3(1.4f, 0, -.2f); EveEntityLoader monster = null; Exception failed = null;
        PNEntityHosts.For(session).TrySpawn(new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starweaver", World = grid, WorldIncarnation = grid.Incarnation, ContentSlot = "main", SceneKey = "sandbox:touch", EntityKey = "", Position = where }, null, loader => monster = loader, error => failed = error);
        yield return Wait("monster", () => monster != null || failed != null, 20); Verdict("a monster stands beside the player", monster != null, failed?.Message); if (monster == null) yield break;
        var foe = monster.GetComponent<PNStat>(); double Life() => foe.GetCurrent(PNContentIds.Health); double before = Life(); int strikes = PNHeldStrikeBehavior.Strikes, all = strikes, slashes = PNHeldSlashLook.Drawn;
        yield return Tap(On("mobile-hand-1")); yield return Shot("08a_slash"); yield return Seconds(.6f); Verdict("a tap on the button strikes the nearest monster", Life() < before && PNHeldStrikeBehavior.Strikes == strikes + 1, before + " -> " + Life() + ", " + (PNHeldStrikeBehavior.Strikes - strikes) + " strikes");
        before = Life(); strikes = PNHeldStrikeBehavior.Strikes; yield return Tap(At(monster.transform.position - controller.Host.transform.position)); yield return Seconds(.6f); Verdict("touching the monster strikes it", Life() < before && PNHeldStrikeBehavior.Strikes == strikes + 1, before + " -> " + Life()); Verdict("a sword keeps no spot", skill.AimPoint == null, skill.AimPoint + "");
        before = Life(); strikes = PNHeldStrikeBehavior.Strikes; yield return PullFrom("mobile-hand-1", new Vector2(-70, 10), 1.3f); var aim = skill.AimPoint; yield return Shot("08_strike_away"); yield return Lift("mobile-hand-1", new Vector2(-70, 10)); yield return Seconds(.6f); int away = PNHeldStrikeBehavior.Strikes - strikes;
        Verdict("pulled away from it, the held button strikes on and misses", away >= 2 && Life() == before && aim.HasValue && aim.Value.x < body.transform.position.x - 1f, away + " strikes, " + before + " -> " + Life());
        strikes = PNHeldStrikeBehavior.Strikes; var finger = At(monster.transform.position - controller.Host.transform.position); Touch(7, finger, Phase.Began); yield return Seconds(1.3f); int during = PNHeldStrikeBehavior.Strikes - strikes; Touch(7, finger, Phase.Ended); yield return Seconds(.7f); int end = PNHeldStrikeBehavior.Strikes; yield return Seconds(.7f);
        Verdict("a finger held on it strikes on and stops when it lifts", during >= 2 && Life() < before && PNHeldStrikeBehavior.Strikes == end, during + " strikes, " + before + " -> " + Life()); Verdict("every strike of the sword was drawn as one slash", PNHeldSlashLook.Drawn - slashes == PNHeldStrikeBehavior.Strikes - all && all < PNHeldStrikeBehavior.Strikes, (PNHeldSlashLook.Drawn - slashes) + " of " + (PNHeldStrikeBehavior.Strikes - all)); PNEntityHosts.For(session).Retire(monster); yield return Frames(5);
    }

    private IEnumerator Working()
    {
        yield return Tidy(true); yield return Hold(0); var tree = Put("placeable_test_tree", Cx + 3, Cz + 2); var table = Put("placeable_test_table", Cx + 3, Cz - 2); yield return Seconds(.4f); float s = controller.Data.CellSize; Vector2 Middle(PNPlacedObject o, float up) { var a = o.Area(s); return At(new Vector3(a.X, up, a.Z)); }
        int left = table.WorkLeft, swings = PNHeldToolBehavior.Swings; Verdict("a pickaxe: one button", Buttons == "hand-1", Buttons); yield return Tap(Middle(table, 0)); yield return Seconds(.6f); Verdict("a touch on the table is one swing at it", table.WorkLeft == left - 10 && PNHeldToolBehavior.Swings == swings + 1, left + " -> " + table.WorkLeft + ", " + (PNHeldToolBehavior.Swings - swings) + " swings");
        left = table.WorkLeft; Verdict("the tool keeps the spot the finger chose", skill.AimPoint.HasValue && ui.Bag.ToolAim.Target.Id == table.Id, ui.Bag.ToolAim.Target.ToString()); yield return Tap(On("mobile-hand-1")); yield return Seconds(.6f); Verdict("and the button swings at it", controller.Placements.Get(table.Id) == null || table.WorkLeft == left - 10, table.WorkLeft.ToString());
        Touch(7, Middle(tree, PNToolTargeting.TallOf(tree) * .7f), Phase.Began); yield return Frames(5); bool crown = ui.Bag.ToolAim.Target.Id == tree.Id; yield return Shot("09_tree"); Touch(7, Middle(tree, PNToolTargeting.TallOf(tree) * .7f), Phase.Ended); yield return Seconds(.6f); Verdict("a finger on a tree's crown takes the tree", crown, ui.Bag.ToolAim.Target.ToString());
        yield return Tidy(true); table = Put("placeable_test_table", Cx - 3, Cz); yield return Seconds(.4f); yield return PullFrom("mobile-hand-1", new Vector2(-25, 0), 1.6f); var pulledTo = ui.Bag.ToolAim.Target; yield return Lift("mobile-hand-1", new Vector2(-25, 0)); yield return Seconds(.4f); Verdict("a pull toward a table works it until it is gone", controller.Placements.Get(table.Id) == null && skill.AimPoint == null, "left " + table.WorkLeft + " " + skill.AimPoint + " " + pulledTo);
    }

    private IEnumerator Drinking()
    {
        yield return Tidy(); yield return Hold(5); int had = Count("health_potion"); Verdict("a potion: one button, the scene takes no finger, the whole half to walk", Buttons == "hand-1" && !Shown("mobile-scene") && FullZone, Buttons);
        yield return Tap(Cell(Cx + 3, Cz + 1)); yield return Seconds(.5f); Verdict("touching the scene does not drink", Count("health_potion") == had, Count("health_potion").ToString());
        yield return Tap(On("mobile-hand-1")); yield return Wait("the drink", () => Count("health_potion") < had, 4); yield return Seconds(.6f); Verdict("the button drinks one", Count("health_potion") == had - 1, Count("health_potion").ToString());
    }

    private IEnumerator Aiming()
    {
        yield return Tidy(); yield return Hold(6); Verdict("a torch that is also thrown: three buttons", Buttons == "hand-1,hand-2,hand-3", Buttons);
        yield return PullFrom("mobile-hand-1", new Vector2(60, 0), .1f); yield return Lift("mobile-hand-1", new Vector2(60, 0)); var kept = skill.AimPoint; int before = PNTestThrowTorchBehavior.Thrown; yield return PullFrom("mobile-hand-2", new Vector2(-60, 0), .3f); var aim = skill.AimPoint; int thrown = PNTestThrowTorchBehavior.Thrown - before; yield return Lift("mobile-hand-2", new Vector2(-60, 0));
        Verdict("the pulled button aims its own skill, and the other's spot is back afterwards", thrown > 0 && aim.HasValue && aim.Value.x < body.transform.position.x - .5f && skill.AimPoint == kept && kept.HasValue, thrown + " thrown, " + aim + ", " + kept + " " + skill.AimPoint);
        int turned = skill.Choice.Turn; yield return Tap(On("mobile-hand-3")); Verdict("the turn button turns and leaves the spot alone", skill.Choice.Turn != turned && skill.AimPoint == kept, turned + "->" + skill.Choice.Turn); yield return Seconds(1f);

        // a skill of one press goes off when the finger lifts
        yield return Hold(7); int shots = PNTestOneShotBehavior.Shots; yield return PullFrom("mobile-hand-1", new Vector2(0, 70), .3f); int held = PNTestOneShotBehavior.Shots - shots; Touch(7, On("mobile-hand-1") + new Vector2(1, 0) * Unit, Phase.Moved); yield return Frames(3); yield return Lift("mobile-hand-1", new Vector2(1, 0)); yield return Seconds(.4f); int back = PNTestOneShotBehavior.Shots - shots;
        yield return PullFrom("mobile-hand-1", new Vector2(0, 70), .2f); yield return Lift("mobile-hand-1", new Vector2(0, 70)); yield return Seconds(.4f); int gone = PNTestOneShotBehavior.Shots - shots; Verdict("a single shot waits for the finger to lift; pulled back it is kept", held == 0 && back == 0 && gone == 1, held + " " + back + " " + gone);

        yield return Hold(8); Verdict("the staff: all four buttons at their places", Buttons == "hand-1,hand-2,hand-3,hand-4", Buttons); long serial = skill.ActivationSerial; yield return Tap(On("mobile-hand-3")); yield return Seconds(.4f); long calm = skill.ActivationSerial; yield return Tap(On("mobile-hand-2")); yield return Seconds(.5f); long turnedCrow = skill.ActivationSerial; yield return Tap(On("mobile-hand-3")); yield return Seconds(.6f); long third = skill.ActivationSerial; yield return Tap(On("mobile-hand-4")); yield return Seconds(.6f); Verdict("the third and fourth do nothing until the second has turned the player into a crow", calm == serial && turnedCrow == calm + 1 && third == turnedCrow + 1 && skill.ActivationSerial == third + 1, serial + " " + calm + " " + turnedCrow + " " + third + " " + skill.ActivationSerial); yield return Shot("10_four"); yield return Hold(9); yield return Seconds(.6f);
    }

    private IEnumerator Carrying()
    {
        yield return Tidy(); yield return Hold(1); int cx = Cx + 2, cz = Cz + 2; var gear = Put("placeable_gear", cx, cz); yield return Seconds(.4f); PNCarryService.Of(EveRegistrySession.Context).PickUp(grid, 0, gear.EffectiveKey); yield return Wait("carrying", () => !skill.IsSlotOpen(Id("hand_1")), 5); yield return Seconds(.6f);
        Verdict("carrying: only the put-down button, the scene takes no finger, the whole half to walk", Buttons == "hand-1" && !Shown("mobile-scene") && FullZone, Buttons); yield return Shot("11_carry"); int tables = All("placeable_test_table").Count;
        yield return Tap(Cell(Cx + 3, Cz - 1)); yield return Seconds(.4f); bool still = !skill.IsSlotOpen(Id("hand_1")); yield return Tap(On("mobile-hand-1")); yield return Wait("put down", () => skill.IsSlotOpen(Id("hand_1")), 5); yield return Seconds(.4f);
        Verdict("touching the scene keeps it, the button puts it down, the table's buttons are back", still && skill.IsSlotOpen(Id("hand_1")) && All("placeable_test_table").Count == tables && Buttons == "hand-1,hand-4" && SmallZone, still + " " + Buttons);
    }

    private IEnumerator Switched()
    {
        yield return Tidy(); Touchable(false); yield return Seconds(.3f); Verdict("switched off: the whole half to walk", FullZone && Shown("mobile-scene"), Zone.ToString()); int cx = Cx + 3, cz = Cz + 2; yield return Tap(Cell(cx, cz)); yield return Seconds(.4f); int none = All("placeable_test_table").Count; bool chosen = skill.AimPoint.HasValue;
        yield return Tap(On("mobile-hand-1")); yield return Seconds(.4f); var placed = All("placeable_test_table").FirstOrDefault(); Verdict("switched off, a touch only chooses and the button places there", none == 0 && chosen && placed != null && Off(placed, cx, cz) < .6f, none + " " + chosen + " " + (placed == null ? "none" : Off(placed, cx, cz).ToString("F2")));
        yield return Tidy(); yield return Hold(0); var table = Put("placeable_test_table", Cx + 3, Cz); yield return Seconds(.3f); int swings = PNHeldToolBehavior.Swings; var a = table.Area(controller.Data.CellSize); yield return Tap(At(new Vector3(a.X, 0, a.Z)), .4f); yield return Seconds(.5f); Verdict("and a touch swings nothing", PNHeldToolBehavior.Swings == swings && table.WorkLeft > 0, (PNHeldToolBehavior.Swings - swings).ToString()); Touchable(true); yield return Tidy(true);
    }
}
