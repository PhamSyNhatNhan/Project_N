#if UNITY_EDITOR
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
using MouseButton = UnityEngine.InputSystem.LowLevel.MouseButton;

// EN: Working placed things with a held tool on the real path (Docs/ToolWorkPlan.md TW2), in Play Mode of the main Editor: a host goes from the Hall to the flat sandbox world, holds the sample tools in its
//     bag and clicks with a simulated mouse, so the aim, the skill, the host's checks, the guard, the loot and the reasons on screen all run as they do for a person. Start: scene PNTitle in Play Mode with the
//     trigger file `.utmp/ToolWorkTrigger.txt` (line 1 = output directory); read `result.txt` and the PNG files. Saves nothing (its profile lies in the output directory).
// VI: Kiểm việc vung công cụ trên đường chạy thật trong Play Mode: chủ phòng vào sandbox phẳng, cầm công cụ mẫu và bấm chuột giả lập.
public sealed class PNToolWorkPlayReview : MonoBehaviour
{
    public static string Result { get; private set; } = "";
    private string folder;
    private int passes, fails;
    private readonly List<string> log = new List<string>(), errors = new List<string>();
    private Keyboard keyboard; private Mouse mouse; private Gamepad pad; private Touchscreen screen; private Vector2 pointer;
    private InputSettings.BackgroundBehavior background; private InputSettings.EditorInputBehaviorInPlayMode editorInput;
    private PNUiRuntime ui;
    private EveWorldContext grid; private PNGridWorldController controller; private EveEntityLoader body; private PNContainerService containers; private PNContainerKey bagKey;
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; var text = (ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : ""); log.Add(text); Debug.Log("ToolWork " + text); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        var trigger = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "ToolWorkTrigger.txt");
        if (!File.Exists(trigger)) return;
        var output = File.ReadAllText(trigger).Trim(); File.Delete(trigger); Result = "";
        var go = new GameObject("PNToolWorkPlayReview"); DontDestroyOnLoad(go); go.AddComponent<PNToolWorkPlayReview>().folder = output;
    }

    private IEnumerator Start()
    {
        Directory.CreateDirectory(folder); Application.runInBackground = true;
        background = InputSystem.settings.backgroundBehavior; editorInput = InputSystem.settings.editorInputBehaviorInPlayMode;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        PNBagView.IgnoreFocus = true; Application.logMessageReceived += Logged;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Verdict("exception", false, error.ToString()); break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        Verdict("no Error or Exception in the log", errors.Count == 0, errors.Count + " " + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Result = (fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed"; log.Add(Result);
        File.WriteAllText(Path.Combine(folder, "result.txt"), string.Join("\n", log)); Debug.Log("ToolWork " + Result);
        Restore();
    }
    private void Logged(string message, string stack, LogType type) { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors.Add(type + ": " + message); }
    private void Restore()
    {
        if (keyboard == null && mouse == null && !PNBagView.IgnoreFocus) return;
        Application.logMessageReceived -= Logged; PNBagView.IgnoreFocus = false;
        InputSystem.settings.backgroundBehavior = background; InputSystem.settings.editorInputBehaviorInPlayMode = editorInput;
        if (ui != null) ui.ShowMobileControls = false; if (pad != null) InputSystem.RemoveDevice(pad); if (screen != null) InputSystem.RemoveDevice(screen); pad = null; screen = null;
        if (keyboard != null) InputSystem.RemoveDevice(keyboard); if (mouse != null) InputSystem.RemoveDevice(mouse); keyboard = null; mouse = null;
        PNReviewInput.Restore();
    }
    private void OnDestroy() => Restore();

    private IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        log.Add("TIMEOUT waiting for " + what);
    }
    private IEnumerator Frames(int n = 3) { for (int i = 0; i < n; i++) yield return null; }
    private IEnumerator Seconds(float s) { float until = Time.time + s; while (Time.time < until) yield return null; }
    private IEnumerator Shot(string name) { yield return Frames(2); ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png")); yield return Frames(4); }
    private void Mouse(bool down) { var state = new MouseState { position = pointer }; InputSystem.QueueStateEvent(mouse, down ? state.WithButton(MouseButton.Left) : state); }
    private IEnumerator Point(Vector3 local, bool down = false)
    {
        var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
        pointer = camera.WorldToScreenPoint(controller.Host.transform.position + local); Mouse(down); yield return Frames(4);
    }
    // One short press; the swing has landed and ended when this returns.
    private IEnumerator Click() { Mouse(true); yield return Frames(2); Mouse(false); yield return Seconds(.55f); }
    private IEnumerator Key(Key key) { InputSystem.QueueStateEvent(keyboard, new KeyboardState(key)); yield return Frames(); InputSystem.QueueStateEvent(keyboard, new KeyboardState()); yield return Frames(6); }

    private PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var c) ? c : null;
    private int Count(string item) { var bag = Get(bagKey); return Enumerable.Range(0, bag.Count).Where(i => bag[i] != null && bag[i].Item == Id(item)).Sum(i => bag[i].Count); }
    private int Dropped(string item) => PNDropService.Of(EveRegistrySession.Context).ListOf(grid).All.Where(x => x.Stack.Item == Id(item)).Sum(x => x.Stack.Count);
    private PNPlaceableDefinition Def(string name) => EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id(name));
    private PNPlacedObject Put(string name, int x, int z) { if (!controller.Placements.TryPlace(Def(name), x, z, 0, null, out var placed, out var why)) throw new InvalidOperationException(name + " at " + x + "," + z + ": " + why); return placed; }
    private Vector3 Middle(PNPlacedObject o, float height = 0) { var a = o.Area(controller.Data.CellSize); return new Vector3(a.X, height, a.Z); }
    private PNToolTarget Aimed() => PNToolWorkService.Aim(body.GetComponent<PNPlayerSkill>(), PNToolWorkService.ToolOf(body));

    private IEnumerator Run()
    {
        // From the title the Hall has to be asked for: until something boots, the flow calls the title "Hall" too.
        bool Title() => UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "PNTitle";
        if (Application.isEditor && Title()) { yield return new WaitForSecondsRealtime(1f); PNGameFlow.StartBoot(PNBootTarget.Hall); }
        yield return Wait("hall", () => !Title() && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        PNGameFlow.StartRoguelite(PNFlowMode.Host);
        PNNetworkManager manager = null;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && (manager = NetworkManager.singleton as PNNetworkManager) != null && manager.IsPlaying, 120);
        ui = FindAnyObjectByType<PNUiRuntime>();
        if (ui == null || manager == null) { Verdict("the host is up", false); yield break; }
        PNReviewInput.Silence();
        keyboard = InputSystem.AddDevice<Keyboard>(); mouse = InputSystem.AddDevice<Mouse>(); keyboard.MakeCurrent(); mouse.MakeCurrent();

        grid = manager.Worlds.Create(PNGridIds.SandboxTestFlat);
        yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60);
        var session = EveRegistrySession.Context;
        EveEntityLoader Own(EveWorldContext world) => session.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0 && (world == null || ReferenceEquals(x.LoadContext.Identity.World, world)));
        yield return Wait("lobby body", () => Own(null) != null, 60);
        var first = Own(null); if (first == null) { Verdict("the host has a body", false); yield break; }
        var entry = manager.Worlds.Get(grid).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
        entry.Character = first.LoadContext.Identity.CharacterId.ToString(); entry.Prefab = first.GetComponent<PNFactoryEntity>()?.Prototype;
        PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { first }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
            yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        yield return Wait("body", () => Own(grid) != null, 30);
        body = Own(grid); Verdict("the player is in the sandbox test world", body != null, receipt.State + " " + receipt.Error); if (body == null) yield break;

        controller = PNGridWorldController.Find(grid); containers = PNContainerService.Of(session); bagKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid);
        var tools = PNToolWorkService.Of(session); PNItemStack Make(string item, int n = 1) => PNItems.Create(session.Registry, Id(item), n);
        yield return Wait("bag", () => Get(bagKey) != null && ui.Bag.Available, 30);
        Verdict("tools are on in the sandbox and its indestructible ground is protected", tools.IsEnabled(grid) && controller.Editor.ProtectIndestructible);
        var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("test_pickaxe"), 0), new PNItemAdd(bagKey, Make("test_axe"), 1), new PNItemAdd(bagKey, Make("test_pickaxe_hard"), 2), new PNItemAdd(bagKey, Make("wood", 5), 3)));
        Verdict("three tools are in the bag", given.Ok, given.Refusal);
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude)) foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement.Q(name)?.RemoveFromHierarchy();
        yield return Seconds(3f);

        var at = body.transform.position - controller.Host.transform.position; float s = controller.Data.CellSize; int px = Mathf.FloorToInt(at.x / s), pz = Mathf.FloorToInt(at.z / s);
        var table = Put("placeable_test_table", px + 3, pz); var tableAt = table.Area(s);
        int ticks = PNPlacementFine.Ticks(tableAt.X - s * .5f), tickZ = PNPlacementFine.Ticks(tableAt.Z);
        Verdict("a cup stands on the table", controller.Placements.TryPlaceSmall(Def("placeable_test_cup"), ticks, tickZ, 0, out var cup, out var cupWhy), cupWhy);
        var chair = Put("placeable_test_chair", px, pz + 3); var chest = Put("placeable_chest", px - 5, pz); var ore = Put("placeable_test_ore", px - 5, pz + 3); var tree = Put("placeable_test_tree", px + 4, pz + 4);
        yield return Seconds(.5f);

        // ---- one click, one swing ----
        yield return Key(UnityEngine.InputSystem.Key.Digit1);
        Verdict("the pickaxe is in the hand", PNToolWorkService.ToolOf(body)?.Types[0].Type == PNWorkIds.Pickaxe);
        yield return Point(new Vector3(tableAt.X + s * .5f, 0, tableAt.Z)); Verdict("the pointer takes the table", Aimed().Id == table.Id, Aimed().ToString());
        // TW3: what it points at is outlined, the swing has a picture, the table shakes and cracks.
        var looks = controller.Looks; Verdict("the table is outlined, and white", looks.Outlined == table.Id && ui.Bag.ToolAim.Unfit == null && !ui.Bag.ToolAim.Framed, looks.Outlined + " " + ui.Bag.ToolAim.Unfit);
        yield return Shot("01_table");
        int swings = PNHeldToolBehavior.Swings, drawn = PNToolSwingView.Shown, sprang = PNToolSwingView.Bounced; Mouse(true); yield return Frames(2); Mouse(false);
        yield return Wait("the hit", () => table.WorkLeft == 10, 2); Verdict("the table shakes and shows the second step of its cracks", looks.IsLoose(table.Id) && looks.CrackOf(table.Id) == 2 && table.WorkHits == 1, looks.IsLoose(table.Id) + " " + looks.CrackOf(table.Id));
        yield return Shot("01b_table_hit"); yield return Seconds(.55f);
        Verdict("the swing was drawn with the pickaxe and did not spring back", PNToolSwingView.Shown == drawn + 1 && PNToolSwingView.Bounced == sprang && PNToolSwingView.LastItem == "project_n:test_pickaxe" && GameObject.Find("PN tool swing") == null, PNToolSwingView.LastItem);
        Verdict("one click is one swing and ten work", PNHeldToolBehavior.Swings == swings + 1 && table.WorkLeft == 10, (PNHeldToolBehavior.Swings - swings) + " swings, left " + table.WorkLeft);

        // ---- the bag takes the mouse ----
        yield return Key(UnityEngine.InputSystem.Key.B); swings = PNHeldToolBehavior.Swings; bool opened = ui.Bag.IsOpen; yield return Click(); yield return Key(UnityEngine.InputSystem.Key.B);
        Verdict("a click while the bag is open swings nothing", opened && !ui.Bag.IsOpen && PNHeldToolBehavior.Swings == swings, (PNHeldToolBehavior.Swings - swings).ToString());

        // ---- hold until it breaks; the press does not go on to the ground under it ----
        string Ground() { int f = controller.Data.GroundFactor, gx = table.X / f, gz = table.Z / f; return string.Join(",", Enumerable.Range(0, controller.Data.LayerCount(gx, gz)).Select(i => controller.Data.Layer(gx, gz, i).Material)); }
        var under = Ground(); swings = PNHeldToolBehavior.Swings; int worked = tools.Worked;
        Mouse(true); yield return Seconds(1.8f);
        Verdict("the table is gone and the cup with it", controller.Placements.Get(table.Id) == null && controller.Placements.Get(cup.Id) == null);
        Verdict("the held button keeps swinging at nothing: only the last hit on the table worked, the ground is as it was", PNHeldToolBehavior.Swings >= swings + 3 && tools.Worked == worked + 1 && Ground() == under && PNHeldToolBehavior.LastTarget.Kind == PNToolTargetKind.None,
            (PNHeldToolBehavior.Swings - swings) + " swings, " + (tools.Worked - worked) + " worked, last " + PNHeldToolBehavior.LastTarget);
        Mouse(false); yield return Seconds(.5f);
        Verdict("the table and the cup come back as items", Dropped("test_table") + Count("test_table") == 1 && Dropped("test_cup") + Count("test_cup") == 1, "table " + (Dropped("test_table") + Count("test_table")) + ", cup " + (Dropped("test_cup") + Count("test_cup")));
        yield return Shot("02_table_gone");

        // ---- a press that began on the ground does not take a thing ----
        yield return Point(new Vector3((px + 2.5f) * s, 0, (pz + 3.5f) * s)); Verdict("bare ground is the target there", Aimed().Kind == PNToolTargetKind.Ground, Aimed().ToString());
        Mouse(true); yield return Seconds(.3f); yield return Point(Middle(chair), true); yield return Seconds(1f);
        Verdict("a press that began on the ground leaves the chair alone", chair.WorkLeft == 20 && Aimed().Id == chair.Id, chair.WorkLeft.ToString()); Mouse(false); yield return Seconds(.5f);

        // ---- a full chest ----
        yield return Point(Middle(chest)); var key = PNItemUseService.ChestKeyOf(chest, grid); containers.OpenIn(key, grid);
        Verdict("wood is in the chest", containers.World.Apply(new PNItemTransaction(new PNItemAdd(key, Make("wood", 2), 0))).Ok);
        int said = tools.Reported; sprang = PNToolSwingView.Bounced; Mouse(true); yield return Seconds(1.2f); string shown = ui.Bag.ReasonShown; yield return Shot("03_full_chest"); Mouse(false); yield return Seconds(.4f);
        Verdict("a full chest is refused, once for a held button, with its reason at the pointer", chest.WorkLeft == 20 && tools.LastRefusal == PNRefusalCodes.HoldsItems && tools.Reported == said + 1 && shown == PNRefusalCodes.HoldsItems, chest.WorkLeft + " " + tools.LastRefusal + " reported " + (tools.Reported - said) + " shown " + shown);

        Verdict("the pickaxe springs back off the full chest", PNToolSwingView.Bounced > sprang);

        // ---- the wrong tool, a weak one ----
        yield return Key(UnityEngine.InputSystem.Key.Digit2); Verdict("the chest is framed red for the axe", ui.Bag.ToolAim.Framed && ui.Bag.ToolAim.Unfit == PNRefusalCodes.NeedsTool, ui.Bag.ToolAim.Unfit); Mouse(true); yield return Frames(2); Mouse(false); yield return Seconds(.25f); yield return Shot("03b_wrong_tool"); yield return Seconds(.5f);
        var words = UnityEngine.Object.FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).SelectMany(d => d.rootVisualElement.Query<Label>().ToList()).Select(l => l.text).ToList(); string named = PNLocalization.ContentText("project_n:pickaxe", "work_type", "name", "?");
        Verdict("the reason names the tool it wants", named != "?" && words.Any(t => t != null && t.Contains(named)), named);
        Verdict("the axe does nothing to the chest", chest.WorkLeft == 20 && tools.LastRefusal == PNRefusalCodes.NeedsTool, tools.LastRefusal);
        yield return Point(Middle(tree)); Verdict("the tree is in reach", Aimed().Id == tree.Id, Aimed().ToString()); yield return Click(); Verdict("the axe chops the tree", tree.WorkLeft == 20, tree.WorkLeft.ToString());
        yield return Key(UnityEngine.InputSystem.Key.Digit1); yield return Point(Middle(ore)); yield return Click();
        Verdict("the plain pickaxe is too weak for the ore", ore.WorkLeft == 40 && tools.LastRefusal == PNRefusalCodes.ToolWeak, ore.WorkLeft + " " + tools.LastRefusal);
        yield return Key(UnityEngine.InputSystem.Key.Digit3); yield return Click(); Verdict("the hard one works it", ore.WorkLeft == 20, ore.WorkLeft.ToString());
        Verdict("a thing without a picture shows its cracks on a card", controller.Looks.CrackOf(ore.Id) == 2 && controller.Looks.CardCount == 2, controller.Looks.CardCount.ToString()); yield return Shot("03c_ore");

        // ---- an emptied chest ----
        var taken = containers.World.Apply(new PNItemTransaction(new PNItemMove(key, 0, bagKey, 3, 2))); Verdict("the chest is emptied", taken.Ok && !Get(key).Filled().Any(), taken.Refusal);
        yield return Point(Middle(chest)); yield return Click(); Verdict("the empty chest comes down", controller.Placements.Get(chest.Id) == null && Dropped("wooden_crate") + Count("wooden_crate") == 1);

        // ---- another item is taken while a swing runs: a tool's moveset says FinishCurrent, so the stroke lands with the tool it began with, and no other follows ----
        yield return Point(Middle(chair)); swings = PNHeldToolBehavior.Swings; Mouse(true); yield return null; yield return null;
        bool began = PNHeldToolBehavior.Swings == swings + 1 && chair.WorkLeft == 20;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(UnityEngine.InputSystem.Key.Digit4)); Mouse(false); yield return Frames(2); InputSystem.QueueStateEvent(keyboard, new KeyboardState()); yield return Seconds(.6f);
        Verdict("taking another item mid-swing: that swing still lands, once", began && chair.WorkLeft == 0 && PNHeldToolBehavior.Swings == swings + 1, "began " + began + ", left " + chair.WorkLeft + ", swings " + (PNHeldToolBehavior.Swings - swings));

        // ---- the picture of a tall thing ----
        yield return Key(UnityEngine.InputSystem.Key.Digit1); var wall = Put("placeable_test_wall", px + 4, pz - 1); yield return Seconds(.5f);
        yield return Point(Middle(wall, 1.5f)); Verdict("pointing at the upper part of a wall takes the wall", Aimed().Id == wall.Id, Aimed() + " wanted " + wall.Id); yield return Shot("04_wall");

        // ---- a tool hurts a monster in front of it ----
        var where = body.transform.position + new Vector3(-1f, 0, -.3f); EveEntityLoader monster = null; Exception failed = null;
        PNEntityHosts.For(session).TrySpawn(new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starweaver", World = grid, WorldIncarnation = grid.Incarnation, ContentSlot = "main", SceneKey = "sandbox:enemy", EntityKey = "", Position = where },
            null, loader => monster = loader, error => failed = error);
        yield return Wait("monster", () => monster != null || failed != null, 20); Verdict("a monster stands beside the player", monster != null, failed?.Message);
        if (monster != null)
        {
            var foe = monster.GetComponent<PNStat>(); double before = foe.GetCurrent(PNContentIds.Health); yield return Point(monster.transform.position - controller.Host.transform.position); yield return Click();
            Verdict("the pickaxe hurts it", foe.GetCurrent(PNContentIds.Health) < before, before + " -> " + foe.GetCurrent(PNContentIds.Health)); PNEntityHosts.For(session).Retire(monster); yield return Frames(5);
        }

        // ---- the work that comes back ----
        yield return Point(Middle(tree)); Verdict("the tree is still half done", tree.WorkLeft == 20); yield return Seconds(PNWorkLimits.RecoverSeconds); Verdict("left alone, the tree and the ore have all their work again", tree.WorkLeft == 30 && ore.WorkLeft == 40, tree.WorkLeft + " " + ore.WorkLeft);
        yield return Frames(3); Verdict("and their cracks are gone", controller.Looks.CrackOf(tree.Id) == 0 && controller.Looks.CrackOf(ore.Id) == 0 && controller.Looks.CardCount == 0);
        yield return Key(UnityEngine.InputSystem.Key.Digit4); yield return Frames(3); Verdict("nothing is outlined without a tool in the hand", controller.Looks.Outlined == 0 && !ui.Bag.ToolAim.Framed);
        yield return Digging(tools);
        yield return Picking(tools);
        yield return Devices(tools);
    }

    // ---- TW5: things a bare hand takes, and what things turn into ----
    private List<string> Lines() => FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).SelectMany(d => d.rootVisualElement.Query<Label>(className: "pn-interact-label").ToList()).Where(l => l.parent != null && l.resolvedStyle.display != DisplayStyle.None).Select(l => l.text).ToList();
    private IEnumerator Picking(PNToolWorkService tools)
    {
        var data = controller.Data; var placements = controller.Placements; var drops = PNDropService.Of(EveRegistrySession.Context); int f = data.GroundFactor; float side = f * data.CellSize;
        foreach (var o in placements.All.ToList()) placements.Remove(o.Id);
        var at = body.transform.position - controller.Host.transform.position; int gx = Mathf.FloorToInt(at.x / side), gz = Mathf.FloorToInt(at.z / side); int grass = data.Palette.ToList().IndexOf("project_n:grass");
        for (int z = gz - 3; z <= gz + 3; z++) for (int x = gx - 3; x <= gx + 3; x++) controller.Editor.Submit(new PNGridEditBatch().Add(PNGridEdit.GroundStack(x * f, z * f, new[] { PNGroundLayer.Square((ushort)grass) })));
        yield return Seconds(1f); at = body.transform.position - controller.Host.transform.position; float s = data.CellSize;
        PNPlacedObject Small(string name, float dx, float dz) { if (!placements.TryPlaceSmall(Def(name), PNPlacementFine.Ticks(at.x + dx), PNPlacementFine.Ticks(at.z + dz), 0, out var o, out var why)) throw new InvalidOperationException(name + ": " + why); return o; }
        int F(string item) => Count(item) + Dropped(item);

        var flower = Small("placeable_test_flower", .6f, 0); var second = Small("placeable_test_flower", 1.2f, .2f); var pebble = Small("placeable_test_pebble_pick", -.9f, .1f); Small("placeable_test_flower", 3.5f, 0); yield return Frames(5);
        string flowerLine = PNThingPickups.Text(grid.Session.Registry, flower.Definition), pebbleLine = PNThingPickups.Text(grid.Session.Registry, pebble.Definition), pick = PNLocalization.Text(PNThingPickups.LabelKey);
        Verdict("the list offers the flower and the stone by name, one line for two flowers", Lines().SequenceEqual(new[] { flowerLine, pebbleLine }) && flowerLine != pick && pebbleLine != pick && !flowerLine.Contains("["), string.Join(" | ", Lines())); yield return Shot("20_pick_list");
        int had = Count("test_flower"), rolled = drops.Rolled; yield return Key(UnityEngine.InputSystem.Key.F);
        Verdict("F puts the nearest flower straight into the bag", placements.Get(flower.Id) == null && placements.Get(second.Id) != null && Count("test_flower") == had + 1 && Dropped("test_flower") == 0 && drops.Rolled == rolled + 1, Count("test_flower") + " in the bag, " + Dropped("test_flower") + " on the ground");
        yield return Key(UnityEngine.InputSystem.Key.F); Verdict("again, the next nearest: the stone gives its chips", placements.Get(pebble.Id) == null && placements.Get(second.Id) != null && Count("test_stone_chip") >= 1 && Lines().SequenceEqual(new[] { flowerLine }), string.Join(" | ", Lines()));
        yield return Key(UnityEngine.InputSystem.Key.F); Verdict("then the second flower; the one out of reach stays", placements.Get(second.Id) == null && Count("test_flower") == had + 2 && Lines().Count == 0 && placements.Count == 1, Count("test_stone_chip") + " chips, " + placements.Count + " things left");

        // the host's own checks
        var far = placements.All.Single(); int picked = tools.PickedUp; Verdict("the host refuses what is out of reach, or not for hands", !tools.PickUp(grid, 0, far.Id) && !tools.PickUp(grid, 0, 987654) && !tools.PickUp(grid, 77, far.Id) && tools.PickedUp == picked && placements.Get(far.Id) != null);
        var target = controller.Host.GetComponent<PNWorldObject>().Target; foreach (var bad in new[] { "{}", "{\"id\":\"1\"}", "{\"id\":-1}", "{\"id\":1.5}", "{\"id\":" + far.Id + ",\"x\":1}" }) Game.Sync.Send(target, PNThingPickups.Command, Newtonsoft.Json.Linq.JObject.Parse(bad));
        yield return Frames(3); Verdict("a malformed command does nothing", placements.Get(far.Id) != null && tools.PickedUp == picked); placements.Remove(far.Id);

        // a bush: berries by hand, then bare; the axe takes it down
        int px = Mathf.FloorToInt(at.x / s), pz = Mathf.FloorToInt(at.z / s); var bush = Put("placeable_test_berry_bush", px + 2, pz); yield return Seconds(.5f); yield return Shot("21_bush");
        yield return Key(UnityEngine.InputSystem.Key.F); yield return Seconds(.3f); var bare = placements.At(px + 2, pz);
        Verdict("the berries are picked and the bush stands there bare, still in the way", F("test_berry") >= 2 && Dropped("test_berry") == 0 && bare != null && bare.Definition.Id == Id("placeable_test_bare_bush") && bare.X == bush.X && bare.Z == bush.Z && data.IsSolid(px + 2, pz) && data.IsSolid(px + 3, pz + 1) && Lines().Count == 0, F("test_berry") + " berries, " + bare?.Definition.Id); yield return Shot("22_bare");
        yield return Key(UnityEngine.InputSystem.Key.Digit2); yield return Point(Middle(bare)); yield return Click(); yield return Seconds(.3f); Verdict("the axe takes the bare bush away", placements.At(px + 2, pz) == null && !data.IsSolid(px + 2, pz) && F("test_twig") == 2, F("test_twig").ToString());

        // a tree becomes a stump, which is chopped like anything else
        var tree = Put("placeable_test_tree", px + 3, pz); yield return Seconds(.3f); yield return Point(Middle(tree)); int wood = F("wood"); Mouse(true); yield return Wait("the tree falls", () => placements.Get(tree.Id) == null, 5); Mouse(false); yield return Seconds(.6f); var stump = placements.At(px + 3, pz);
        Verdict("the tree becomes a stump where it stood, its wood falls once", stump != null && stump.Definition.Id == Id("placeable_test_stump") && data.IsSolid(px + 3, pz) && F("wood") - wood >= 2 && F("wood") - wood <= 4, stump?.Definition.Id + " wood +" + (F("wood") - wood)); yield return Shot("23_stump");
        yield return Point(Middle(stump)); yield return Click(); yield return Click(); yield return Click(); Verdict("the stump goes for good", placements.At(px + 3, pz) == null);

        // a full bag: it falls to the ground and comes in later
        yield return Seconds(.5f); var full = Get(bagKey); var fillers = new List<int>(); var fill = new List<PNItemOp>(); for (int i = 0; i < full.Count; i++) if (full[i] == null) { fillers.Add(i); fill.Add(new PNItemAdd(bagKey, PNItems.Create(grid.Session.Registry, Id("test_axe"), 1), i)); }
        while (Enumerable.Range(0, full.Count).Any(i => full[i] != null && full[i].Item == Id("test_berry"))) { int i = Enumerable.Range(0, full.Count).First(n => full[n] != null && full[n].Item == Id("test_berry")); containers.World.Apply(new PNItemTransaction(new PNItemRemove(bagKey, i, full[i].Count))); fillers.Add(i); fill.Add(new PNItemAdd(bagKey, PNItems.Create(grid.Session.Registry, Id("test_axe"), 1), i)); }
        var packed = containers.World.Apply(new PNItemTransaction(fill.ToArray())); bush = Put("placeable_test_berry_bush", px + 2, pz); yield return Seconds(.4f); yield return Key(UnityEngine.InputSystem.Key.F); yield return Frames(3);
        Verdict("with a full bag the berries lie on the ground, none is lost", packed.Ok && Count("test_berry") == 0 && Dropped("test_berry") >= 2 && Dropped("test_berry") <= 3, packed.Refusal + " on the ground " + Dropped("test_berry")); yield return Shot("24_full_bag");
        foreach (int i in fillers) containers.World.Apply(new PNItemTransaction(new PNItemRemove(bagKey, i, 1))); placements.Remove(placements.At(px + 2, pz).Id); yield return Seconds(.5f);

        // a first pickaxe from what hands pick up
        var recipe = grid.Session.Registry.Recipes().TryGet(Id("recipe.test_pickaxe"), out var made) ? made : null; Verdict("a pickaxe can be made by hand from twigs and chips", recipe != null);

        // what a pass of the list costs: nothing to take in the world, then 2000
        var scan = new PNInteractionScanner(); double Cost() { var watch = new System.Diagnostics.Stopwatch(); for (int i = 0; i < 200; i++) scan.Refresh(Game, body); watch.Start(); for (int i = 0; i < 2000; i++) scan.Refresh(Game, body); return watch.Elapsed.TotalMilliseconds / 2000 * 1000; }
        int rests = placements.Count; double none = Cost(); int laid = 0; for (int i = 0; i < 2000; i++) { float x = .4f + i % 50 * (data.Width * s - .8f) / 50f, z = .4f + i / 50 * (data.Depth * s - .8f) / 40f; if (placements.TryPlaceSmall(Def("placeable_test_flower"), PNPlacementFine.Ticks(x), PNPlacementFine.Ticks(z), 0, out _, out _)) laid++; }
        yield return Seconds(1f); double many = Cost(); int objects = Game.Sync.ObjectsOf(grid.InstanceId, grid.Incarnation).Count;
        var every = new System.Diagnostics.Stopwatch(); every.Start(); int seen = 0; for (int n = 0; n < 200; n++) foreach (var o in placements.All) if (placements.EdgeDistance(o, at.x, at.z) <= PNThingPickup.Range) seen++; every.Stop();
        Verdict("2000 things to pick up: a pass of the list costs about the same as with none", laid == 2000 && scan.Entries.Count >= 1 && many < none + 50, rests + " things " + none.ToString("F1") + " us, " + laid + " more " + many.ToString("F1") + " us; asking every one " + (every.Elapsed.TotalMilliseconds / 200 * 1000).ToString("F0") + " us; " + objects + " sync objects in the world"); yield return Shot("25_meadow");
        // a tool pointed at a flower says it is for hands
        foreach (var o in placements.All.ToList()) placements.Remove(o.Id); yield return Seconds(.5f); flower = Small("placeable_test_flower", 1.5f, -.6f); yield return Key(UnityEngine.InputSystem.Key.Digit1); yield return Point(Middle(flower)); yield return Click();
        Verdict("a pickaxe on a flower does nothing and says it is for hands", placements.Get(flower.Id) != null && ui.Bag.ToolAim.Unfit == PNRefusalCodes.TakenByHand && tools.LastRefusal == PNRefusalCodes.TakenByHand, ui.Bag.ToolAim.Unfit + " " + tools.LastRefusal); yield return Shot("26_by_hand"); placements.Remove(flower.Id);
    }

    // ---- TW6: a pad and a phone, no pointer ----
    // The first hand button is the right trigger, which a state holds as a pull and not as a button.
    private void Pad(Vector2 stick, params GamepadButton[] buttons) => InputSystem.QueueStateEvent(pad, new GamepadState(buttons.Where(x => x != GamepadButton.RightTrigger).ToArray()) { leftStick = stick, rightTrigger = buttons.Contains(GamepadButton.RightTrigger) ? 1 : 0 });
    private IEnumerator Press(GamepadButton button, float held = .1f) { Pad(Vector2.zero, button); yield return Seconds(held); Pad(Vector2.zero); yield return Frames(4); }
    private void Touch(int finger, Vector2 at, UnityEngine.InputSystem.TouchPhase phase) => InputSystem.QueueStateEvent(screen, new TouchState { touchId = finger, phase = phase, position = at });
    private Vector2 ScreenOf(VisualElement element) { var p = element.worldBound.center; float scale = Screen.width / ui.HudRoot.resolvedStyle.width; return new Vector2(p.x * scale, Screen.height - p.y * scale); }
    private IEnumerator Tap(VisualElement element, float held = .1f)
    { var at = ScreenOf(element); Touch(7, at, UnityEngine.InputSystem.TouchPhase.Began); yield return Seconds(held); Touch(7, at, UnityEngine.InputSystem.TouchPhase.Ended); yield return Frames(6); }
    private bool ReasonDrawn(out Vector2 from)
    {
        var label = ui.HudRoot.Q("place-reason"); var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main; from = default;
        if (label == null || label.resolvedStyle.display == DisplayStyle.None || !ui.Bag.ToolAim.Point.HasValue) return false;
        var p = camera.WorldToScreenPoint(ui.Bag.ToolAim.Point.Value); float scale = ui.HudRoot.resolvedStyle.width / Screen.width; from = label.worldBound.position - new Vector2(p.x * scale, (Screen.height - p.y) * scale); return from.magnitude < 60;
    }
    private IEnumerator Devices(PNToolWorkService tools)
    {
        var placements = controller.Placements; var data = controller.Data; float s = data.CellSize; int f = data.GroundFactor; var skill = body.GetComponent<PNPlayerSkill>(); var bag = ui.Bag;
        var home = body.transform.position; Vector3 Here() => body.transform.position - controller.Host.transform.position; int Cx() => Mathf.FloorToInt(Here().x / s); int Cz() => Mathf.FloorToInt(Here().z / s);
        void Clear() { foreach (var o in placements.All.ToList()) placements.Remove(o.Id); }
        void Fresh() { int gx = Cx() / f, gz = Cz() / f; var batch = new PNGridEditBatch(); PNGroundLayer L(string name) => PNGroundLayer.Square((ushort)data.Palette.ToList().IndexOf("project_n:" + name)); for (int z = gz - 2; z <= gz + 2; z++) for (int x = gx - 2; x <= gx + 2; x++) batch.Add(PNGridEdit.GroundStack(x * f, z * f, new[] { L("grass"), L("soil"), L("soil") })); controller.Editor.Submit(batch); }
        IEnumerator Tidy() { Clear(); body.transform.position = home; var rigid = body.GetComponent<Rigidbody>(); if (rigid != null) { rigid.position = home; rigid.linearVelocity = Vector3.zero; } yield return Seconds(.4f); }
        yield return Tidy(); Fresh(); yield return Seconds(1f);

        pad = InputSystem.AddDevice<Gamepad>("PNToolReviewPad"); yield return Frames();
        IEnumerator Turn(Vector2 way) { Pad(way); yield return Seconds(.12f); Pad(Vector2.zero); yield return Seconds(.25f); }
        yield return Turn(Vector2.right); yield return Press(GamepadButton.LeftShoulder); yield return Press(GamepadButton.RightShoulder); while (bag.Selected != 0) yield return Press(GamepadButton.RightShoulder);
        Verdict("pad: no pointer, the shoulder buttons bring the pickaxe into the hand", skill.AimPoint == null && PNToolWorkService.ToolOf(body)?.Types[0].Type == PNWorkIds.Pickaxe, skill.AimPoint + " slot " + bag.Selected);
        Verdict("pad: with nothing around the ground in front is framed white", bag.ToolAim.Target.Kind == PNToolTargetKind.Ground && bag.ToolAim.Framed && bag.ToolAim.Unfit == null, bag.ToolAim.Target + " " + bag.ToolAim.Unfit);
        yield return Shot("30_pad_ground");

        var table = Put("placeable_test_table", Cx() + 4, Cz() + 1); yield return Frames(3);
        Verdict("pad: a table ahead, a little to the side, is taken and outlined before any press", bag.ToolAim.Target.Id == table.Id && controller.Looks.Outlined == table.Id && bag.ToolAim.Unfit == null, bag.ToolAim.Target + " outlined " + controller.Looks.Outlined);
        yield return Shot("31_pad_table"); int swings = PNHeldToolBehavior.Swings; int before = table.WorkLeft; yield return Press(GamepadButton.RightTrigger); yield return Seconds(.6f);
        Verdict("pad: one pull of the right trigger is one swing at it", PNHeldToolBehavior.Swings == swings + 1 && table.WorkLeft == before - 10, (PNHeldToolBehavior.Swings - swings) + " swings, left " + table.WorkLeft);
        int dug = tools.Dug; int Left() { var t = PNToolTargeting.Ahead(data, placements, Here().x, Here().z, 1, 0, 4, PNToolWorkService.ToolOf(body).CreatePacket()); return t.Kind == PNToolTargetKind.Ground ? controller.Ground.LeftAt(t.X, t.Z) : -1; }
        Pad(Vector2.zero, GamepadButton.RightTrigger); yield return Seconds(2f); swings = PNHeldToolBehavior.Swings; bool gone = placements.Get(table.Id) == null; int whole = Left(); var held = bag.ToolAim.Target; yield return Seconds(.8f); int after = Left(); Pad(Vector2.zero); yield return Seconds(.6f);
        Verdict("pad: holding on takes the table away and does not go on to the ground", gone && tools.Dug == dug && whole == after && held.Kind == PNToolTargetKind.None, "gone " + gone + " dug " + (tools.Dug - dug) + " " + whole + "->" + after + " aimed " + held);

        yield return Tidy(); yield return Turn(Vector2.down); var cell = bag.ToolAim.Target; int full = controller.Ground.LeftAt(cell.X, cell.Z); yield return Press(GamepadButton.RightTrigger); yield return Seconds(.6f);
        Verdict("pad: turned away, a press works the ground there", cell.Kind == PNToolTargetKind.Ground && cell.Z < Cz() && controller.Ground.LeftAt(cell.X, cell.Z) == full - 10, cell + " " + full + "->" + controller.Ground.LeftAt(cell.X, cell.Z));

        yield return Tidy(); yield return Turn(Vector2.right); yield return Press(GamepadButton.RightShoulder); var stone = Put("placeable_test_ore", Cx() + 2, Cz()); yield return Frames(3);
        bool red = bag.ToolAim.Target.Id == stone.Id && bag.ToolAim.Unfit == PNRefusalCodes.NeedsTool; yield return Press(GamepadButton.RightTrigger); yield return Seconds(.35f); bool words = ReasonDrawn(out var off);
        Verdict("pad: an axe at ore is red, and the reason stands beside the ore", red && words && bag.ReasonShown == PNRefusalCodes.NeedsTool, red + " " + bag.ReasonShown + " off " + off); yield return Shot("32_pad_reason");
        var tree = Put("placeable_test_tree", Cx() + 3, Cz() + 3); yield return Frames(3); bool aimed = bag.ToolAim.Target.Id == tree.Id; before = tree.WorkLeft; int? facing = PNToolWorkService.Facing(skill, bag.ToolAim.Target); yield return Press(GamepadButton.RightTrigger); yield return Seconds(.6f);
        Verdict("pad: the axe passes over the ore to the tree beside it and turns toward it", aimed && tree.WorkLeft < before && facing > 15 && facing < 75, aimed + " left " + tree.WorkLeft + " of " + before + " facing " + facing);

        yield return Tidy(); var flower = placements.TryPlaceSmall(Def("placeable_test_flower"), PNPlacementFine.Ticks(Here().x + .6f), PNPlacementFine.Ticks(Here().z), 0, out var bloom, out _) ? bloom : null; yield return Seconds(.4f); int flowers = Count("test_flower");
        yield return Press(GamepadButton.RightStick); yield return Seconds(.3f); Verdict("pad: the pressed right stick picks the flower", flower != null && Count("test_flower") == flowers + 1 && placements.Get(flower.Id) == null);
        while (bag.Selected != 0) yield return Press(GamepadButton.LeftShoulder);
        InputSystem.RemoveDevice(pad); pad = null;

        // ---- the phone's screen ----
        ui.ShowMobileControls = true; screen = InputSystem.AddDevice<Touchscreen>("PNToolReviewTouch"); yield return Tidy(); yield return Seconds(.6f);
        string[] all = { "attack", "skill", "ulti", "dash", "burst", "hand-1", "hand-2", "hand-3", "hand-4" }; var attack = ui.HudRoot.Q("mobile-hand-1"); var shown = string.Join(",", all.Where(x => ui.HudRoot.Q("mobile-" + x)?.resolvedStyle.display == DisplayStyle.Flex));
        Verdict("phone: with a tool only the first hand button is shown", shown == "hand-1" && skill.AimPoint == null, shown);
        var zone = ui.HudRoot.Q("mobile-move-zone"); var thumb = ScreenOf(zone); Touch(3, thumb, UnityEngine.InputSystem.TouchPhase.Began); yield return Frames(3); Touch(3, thumb + new Vector2(90, 0), UnityEngine.InputSystem.TouchPhase.Moved); yield return Seconds(.15f); Touch(3, thumb + new Vector2(90, 0), UnityEngine.InputSystem.TouchPhase.Ended); yield return Seconds(.3f);
        table = Put("placeable_test_table", Cx() + 3, Cz()); yield return Frames(4); before = table.WorkLeft; aimed = bag.ToolAim.Target.Id == table.Id && controller.Looks.Outlined == table.Id; yield return Shot("33_phone_table"); swings = PNHeldToolBehavior.Swings;
        yield return Tap(attack); yield return Seconds(.6f); Verdict("phone: the stick turns, the table is outlined, a tap swings once at it", aimed && PNHeldToolBehavior.Swings == swings + 1 && table.WorkLeft == before - 10, aimed + " " + (PNHeldToolBehavior.Swings - swings) + " swings, left " + table.WorkLeft);
        dug = tools.Dug; yield return Tap(attack, 2.6f); yield return Seconds(.6f); Verdict("phone: a held finger takes it away and leaves the ground alone", placements.Get(table.Id) == null && tools.Dug == dug && controller.Ground.HalfDone <= 1, "half dug " + controller.Ground.HalfDone);
        yield return Tap(ui.HudRoot.Q("quick-1")); Verdict("phone: a tap on the second slot takes the axe", bag.Selected == 1 && PNToolWorkService.ToolOf(body)?.Types[0].Type == PNWorkIds.Axe, "slot " + bag.Selected);
        stone = Put("placeable_test_ore", Cx() + 2, Cz()); yield return Frames(3); yield return Tap(attack); yield return Seconds(.3f); words = ReasonDrawn(out off); Verdict("phone: the reason stands beside the ore", words && bag.ReasonShown == PNRefusalCodes.NeedsTool, bag.ReasonShown + " off " + off); yield return Shot("34_phone_reason");
        yield return Tidy(); flower = placements.TryPlaceSmall(Def("placeable_test_flower"), PNPlacementFine.Ticks(Here().x + .6f), PNPlacementFine.Ticks(Here().z), 0, out bloom, out _) ? bloom : null; yield return Seconds(.5f); flowers = Count("test_flower"); yield return Shot("35_phone_flower");
        var row = ui.HudRoot.Query<VisualElement>(className: "pn-interact-row").ToList().FirstOrDefault(x => x.resolvedStyle.display == DisplayStyle.Flex && x.worldBound.width > 0); if (row != null) yield return Tap(row); yield return Seconds(.3f);
        Verdict("phone: a tap on the list's line picks the flower", row != null && Count("test_flower") == flowers + 1 && placements.Get(flower.Id) == null, "row " + (row != null));
        bool clear = row == null || !row.worldBound.Overlaps(attack.worldBound); Verdict("phone: the line does not lie on the button", clear);

        // what choosing costs in a frame: nothing around, then a crowded room
        var packet = PNToolWorkService.ToolOf(body).CreatePacket(); double Cost() { var here = Here(); for (int i = 0; i < 200; i++) PNToolTargeting.Ahead(data, placements, here.x, here.z, 1, 0, 4, packet); var watch = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 2000; i++) PNToolTargeting.Ahead(data, placements, here.x, here.z, 1, 0, 4, packet); return watch.Elapsed.TotalMilliseconds / 2; }
        double empty = Cost(); int many = 0; for (int z = -8; z <= 8; z++) for (int x = -8; x <= 8; x++) if (placements.TryPlaceSmall(Def("placeable_test_flower"), PNPlacementFine.Ticks(Here().x + x * .45f), PNPlacementFine.Ticks(Here().z + z * .45f), 0, out _, out _)) many++;
        double crowded = Cost(); Verdict("choosing what is in front costs little", empty < 100 && crowded < 400, empty.ToString("F1") + " us with nothing, " + crowded.ToString("F1") + " us among " + many + " flowers");
        Clear(); ui.ShowMobileControls = false; InputSystem.RemoveDevice(screen); screen = null; yield return Frames(4);
    }

    // ---- TW4: digging ground ----
    private IEnumerator Digging(PNToolWorkService tools)
    {
        var data = controller.Data; int f = data.GroundFactor; float side = f * data.CellSize; foreach (var o in controller.Placements.All.ToList()) controller.Placements.Remove(o.Id); yield return Seconds(.5f);
        var at = body.transform.position - controller.Host.transform.position; int gx = Mathf.FloorToInt(at.x / side), gz = Mathf.FloorToInt(at.z / side);
        PNGroundLayer L(string name) { int i = data.Palette.ToList().IndexOf("project_n:" + name); if (i < 0) throw new InvalidOperationException("no ground " + name); return PNGroundLayer.Square((ushort)i); }
        void Lay(int x, int z, params string[] layers) { if (!controller.Editor.Submit(new PNGridEditBatch().Add(PNGridEdit.GroundStack(x * f, z * f, layers.Select(L)))).Accepted) throw new InvalidOperationException("the stack was not taken"); }
        string Cell(int x, int z) => string.Join(",", data.Stack(x, z).Select(l => data.Palette[l.Material].Substring(10)));
        Vector3 Centre(int x, int z) => new Vector3((x + .5f) * side, 0, (z + .5f) * side);
        Lay(gx, gz - 1, "grass", "test_soil", "stone"); Lay(gx - 1, gz - 1, "bedrock", "soil"); Lay(gx + 1, gz - 1, "water", "sand"); Lay(gx, gz, "water", "sand"); Lay(gx - 1, gz, "room_floor"); yield return Seconds(1f);
        var ground = controller.Ground; var cracks = controller.GroundCracks; int cell = ground.CellOf(gx * f, (gz - 1) * f);

        yield return Key(UnityEngine.InputSystem.Key.Digit1); yield return Point(Centre(gx, gz - 1));
        Verdict("the ground cell is framed white", Aimed().Kind == PNToolTargetKind.Ground && ui.Bag.ToolAim.Framed && ui.Bag.ToolAim.Unfit == null, Aimed() + " " + ui.Bag.ToolAim.Framed + " " + ui.Bag.ToolAim.Unfit); yield return Shot("10_ground_aim");
        int swings = PNHeldToolBehavior.Swings, struck = cracks.Struck; yield return Click(); yield return Click();
        Verdict("two hits on stone: ten work left, its cracks show, it shook twice", ground.LeftAt(gx * f, (gz - 1) * f) == 10 && cracks.Drawn == 1 && cracks.Struck == struck + 2 && Cell(gx, gz - 1) == "grass,test_soil,stone", ground.LeftAt(gx * f, (gz - 1) * f) + " drawn " + cracks.Drawn + " struck " + (cracks.Struck - struck)); yield return Shot("11_ground_cracks");
        int stones = Dropped("stone_block") + Count("stone_block"); yield return Click(); yield return Seconds(.3f);
        Verdict("the third takes the stone away, and it comes back as a block", Cell(gx, gz - 1) == "grass,test_soil" && Dropped("stone_block") + Count("stone_block") == stones + 1 && ground.HalfDone == 0 && cracks.Drawn == 0, Cell(gx, gz - 1) + " stones " + (Dropped("stone_block") + Count("stone_block") - stones)); yield return Shot("12_stone_gone");
        int soils = Dropped("test_soil_block") + Count("test_soil_block"), said = tools.Reported; Mouse(true); yield return Seconds(2.2f); string shown = ui.Bag.ReasonShown; yield return Shot("13_last_layer"); Mouse(false); yield return Seconds(.5f);
        Verdict("a held button digs the soil and stops at the last layer, saying so once", Cell(gx, gz - 1) == "grass" && Dropped("test_soil_block") + Count("test_soil_block") == soils + 1 && tools.LastRefusal == PNRefusalCodes.GroundLast && tools.Reported == said + 1 && shown == PNRefusalCodes.GroundLast, Cell(gx, gz - 1) + " " + tools.LastRefusal + " reported " + (tools.Reported - said) + " shown " + shown);
        Verdict("the last layer is framed red", ui.Bag.ToolAim.Framed && ui.Bag.ToolAim.Unfit == PNRefusalCodes.GroundLast, ui.Bag.ToolAim.Unfit);

        yield return Point(Centre(gx - 1, gz - 1)); for (int i = 0; i < 4; i++) yield return Click();
        Verdict("bedrock is never laid bare", Cell(gx - 1, gz - 1) == "bedrock,soil" && tools.LastRefusal == PNRefusalCodes.GroundLast && ui.Bag.ToolAim.Unfit == PNRefusalCodes.GroundLast, Cell(gx - 1, gz - 1) + " " + tools.LastRefusal);
        yield return Point(Centre(gx - 1, gz)); yield return Click(); Verdict("a floor without work cannot be dug", tools.LastRefusal == PNRefusalCodes.GroundFixed && Cell(gx - 1, gz) == "room_floor", tools.LastRefusal);

        // sand over water: not under somebody's feet, and where nobody stands monsters can no longer walk there
        var mine = new Vector3(at.x, 0, at.z); yield return Point(mine); yield return Click(); yield return Click(); yield return Click();
        Verdict("the sand under the player's own feet stays", Cell(gx, gz) == "water,sand" && tools.LastRefusal == PNRefusalCodes.SomeoneThere, Cell(gx, gz) + " " + tools.LastRefusal);
        var nav = PNWorldNavigation.Find(grid); var origin = controller.Host.transform.position; bool before = nav.TryProject(origin + Centre(gx + 1, gz - 1), .3f, out _); int updates = nav.GridUpdates;
        yield return Point(Centre(gx + 1, gz - 1)); yield return Click(); yield return Click(); yield return Seconds(.5f);
        Verdict("beside the player it goes, and nothing walks there any more", before && Cell(gx + 1, gz - 1) == "water" && nav.GridUpdates > updates && !nav.TryProject(origin + Centre(gx + 1, gz - 1), .3f, out _), before + " " + Cell(gx + 1, gz - 1) + " updates " + (nav.GridUpdates - updates)); yield return Shot("14_water");

        // what is left around is rounded again
        for (int z = gz - 1; z <= gz; z++) for (int x = gx - 1; x <= gx + 1; x++) Lay(x, z, "grass", "soil"); yield return Seconds(.5f); string Shapes() => string.Join(" ", new[] { (gx - 1, gz - 1), (gx + 1, gz - 1), (gx - 1, gz), (gx, gz), (gx + 1, gz) }.Select(c => data.LayerCount(c.Item1, c.Item2) < 2 ? "-" : data.Layer(c.Item1, c.Item2, 1).Shape + "/" + data.Layer(c.Item1, c.Item2, 1).Variant));
        var square = Shapes(); yield return Point(Centre(gx, gz - 1)); yield return Click(); yield return Click(); yield return Seconds(1f);
        Verdict("the soil around the hole is rounded again", Cell(gx, gz - 1) == "grass" && Shapes() != square, square + " -> " + Shapes()); yield return Shot("15_rounded");

        // saved and read back
        var description = new PNGridWorldDescriptor(data.Width, data.Depth, data.CellSize, PNGridIds.FlatMap.ToString(), 1); var save = PNGridWorldSnapshot.Parse(Newtonsoft.Json.Linq.JToken.Parse(PNGridWorldSnapshot.Build(data, description, null, null).ToJson().ToString()), description);
        var again = new PNGridWorldData(description, data.Palette.ToArray()); foreach (var shape in data.Shapes.Where(x => x.Id != PNGridIds.SquareShape.ToString())) again.AddShape(shape); save.CheckAgainst(again); for (int next = 0; next < save.ChunkCount;) next = save.ApplyChunks(again, next, 32); save.Finish(again);
        Verdict("saved and read back the ground is the same", Enumerable.Range(0, data.ChunkCount).All(i => PNGridChunkCopy.Checksum(data, i) == PNGridChunkCopy.Checksum(again, i)));

        // a long dig: many cells in a row, what a frame costs
        int dug = tools.Dug, wide = 12; for (int z = 0; z < wide; z++) for (int x = 0; x < wide; x++) Lay(x, z, "grass", "soil", "soil"); yield return Seconds(2f);
        var missed = new List<string>(); var times = new List<double>(); double longest = 0; var watch = new System.Diagnostics.Stopwatch(); var packet = PNToolWorkService.ToolOf(body).CreatePacket(); int through = 0;
        for (int n = 0; n < wide * wide; n++) { var refused = ground.Unfit(n % wide * f, n / wide * f, packet); int left = ground.LeftAt(n % wide * f, n / wide * f), was = through; watch.Restart(); for (int i = 0; i < 2; i++) if (ground.Work(n % wide * f, n / wide * f, packet) == PNWorkOutcome.Broken) through++; controller.Pump(); times.Add(watch.Elapsed.TotalMilliseconds); if (through == was) missed.Add(n % wide + "," + n / wide + " " + refused + " left " + left + " " + Cell(n % wide, n / wide)); yield return null; }
        times.Sort(); longest = times[times.Count - 1]; yield return Seconds(1f); Verdict("143 cells dug one after another, one a frame; the one on bedrock stays", through == wide * wide - 1 && Cell(gx - 1, gz - 1) == "bedrock,soil" && Enumerable.Range(0, wide * wide).All(n => data.LayerCount(n % wide, n / wide) == 2), through + " dug, longest dig frame " + longest.ToString("F1") + " ms, next " + times[times.Count - 2].ToString("F1") + ", middle " + times[times.Count / 2].ToString("F2") + "; missed " + string.Join(" | ", missed));
        yield return Key(UnityEngine.InputSystem.Key.Digit4); yield return Frames(3); Verdict("no ground is framed without a tool", !ui.Bag.ToolAim.Framed);
    }
}
#endif
