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

// EN: A real Player review of the bag screen and the quick bar (Docs/ItemFoundationPlan.md IT5). Active only with `--pn-bag-review=<folder> --pn-auto-start=hall`; windowed, not batch mode.
//     The host goes into the sandbox test world and drives its own screen with queued keyboard and mouse states (the same path a person's input takes), and saves screenshots.
//     With `--pn-bag-play` as well, it only sets the sandbox and a stocked bag up and then leaves the game to the person (to try the screen by hand).
// VI: Kiểm màn hình túi trong Player thật bằng trạng thái phím và chuột giả lập, và chụp ảnh.
public sealed class PNBagPlayReview : MonoBehaviour
{
    private string folder;
    private int passes, fails;
    private readonly List<string> log = new List<string>();
    private static readonly List<string> errors = new List<string>();
    private Keyboard keyboard;
    private Mouse mouse;
    private Vector2 pointer;
    private PNUiRuntime ui;
    private static bool Play => Environment.GetCommandLineArgs().Contains("--pn-bag-play");
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Say(string text) { log.Add(text); Debug.Log("BagReview " + text); }
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-bag-review=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-bag-review=") == null) return;
        var go = new GameObject("PNBagPlayReview"); DontDestroyOnLoad(go); go.AddComponent<PNBagPlayReview>();
    }

    private IEnumerator Start()
    {
        folder = Arg("--pn-bag-review="); Directory.CreateDirectory(folder); Application.runInBackground = true;
        if (!Play) { InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; PNBagView.IgnoreFocus = true; }
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        if (Play && fails == 0) yield break;
        lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
        File.WriteAllText(Path.Combine(folder, "result.txt"), string.Join("\n", log));
        Application.Quit(fails == 0 ? 0 : 1);
    }

    private IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        Say("TIMEOUT waiting for " + what);
    }
    private IEnumerator Shot(string name)
    {
        yield return new WaitForSeconds(.4f); yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png"));
        yield return new WaitForSeconds(.4f);
    }

    // ---- input ----
    private IEnumerator Frames(int n = 3) { for (int i = 0; i < n; i++) yield return null; }
    private IEnumerator Press(params Key[] keys)
    {
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys)); yield return Frames();
        InputSystem.QueueStateEvent(keyboard, new KeyboardState()); yield return Frames();
    }
    private IEnumerator Move(Vector2 screen)
    {
        pointer = screen; InputSystem.QueueStateEvent(mouse, new MouseState { position = pointer }); yield return Frames();
    }
    private IEnumerator Click(Vector2 screen, MouseButton button = MouseButton.Left, params Key[] with)
    {
        yield return Move(screen);
        if (with.Length > 0) { InputSystem.QueueStateEvent(keyboard, new KeyboardState(with)); yield return Frames(); }
        InputSystem.QueueStateEvent(mouse, new MouseState { position = pointer }.WithButton(button)); yield return Frames();
        InputSystem.QueueStateEvent(mouse, new MouseState { position = pointer }); yield return Frames();
        if (with.Length > 0) { InputSystem.QueueStateEvent(keyboard, new KeyboardState()); yield return Frames(); }
        yield return new WaitForSeconds(.15f);
    }
    private IEnumerator Scroll(float y, params Key[] with)
    {
        if (with.Length > 0) { InputSystem.QueueStateEvent(keyboard, new KeyboardState(with)); yield return Frames(); }
        InputSystem.QueueStateEvent(mouse, new MouseState { position = pointer, scroll = new Vector2(0, y) }); yield return null;
        InputSystem.QueueStateEvent(mouse, new MouseState { position = pointer }); yield return Frames();
        if (with.Length > 0) { InputSystem.QueueStateEvent(keyboard, new KeyboardState()); yield return Frames(); }
    }
    // The screen position of the middle of a named element.
    private Vector2 At(string name)
    {
        var root = ui.GetComponentInChildren<UIDocument>() != null ? ui.GetComponentInChildren<UIDocument>().rootVisualElement : FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).Select(d => d.rootVisualElement).First(r => r.Q("bag-root") != null);
        var element = root.Q(name) ?? throw new InvalidOperationException("no element " + name);
        var panel = element.panel; var c = element.worldBound.center;
        var size = panel.visualTree.worldBound.size;
        return new Vector2(c.x / size.x * Screen.width, Screen.height - c.y / size.y * Screen.height);
    }

    // No recipe lies over or under the portrait, the health bar or the Buffs of the same corner.
    private void CraftClear(string where)
    {
        var root = FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).Select(d => d.rootVisualElement).First(r => r != null && r.Q("bag-root") != null);
        var documents = FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).Select(d => d.rootVisualElement).Where(r => r != null).ToList();
        var recipes = root.Q("bag-craft").Children().Where(x => x.resolvedStyle.display != DisplayStyle.None).Select(x => x.worldBound).ToList();
        var hud = new[] { "portrait-host", "player-hp" }.Select(n => documents.Select(d => d.Q(n)).First(x => x != null)).Concat(documents.Select(d => d.Q("player-buffs")).First(x => x != null).Children()).Select(x => x.worldBound).ToList();
        Verdict(where + ": the recipes stand clear of the character HUD", recipes.Count > 0 && !recipes.Any(a => hud.Any(b => a.Overlaps(b))) && recipes.All(a => a.yMax < root.worldBound.yMax - 90), recipes.Count + " recipes from y " + recipes.Min(x => x.yMin).ToString("0") + " to " + recipes.Max(x => x.yMax).ToString("0") + ", HUD to y " + hud.Max(x => x.yMax).ToString("0"));
    }

    private static int CountOf(PNContainer c, string item)
    {
        if (c == null) return -1; int n = 0;
        for (int i = 0; i < c.Count; i++) if (c[i] != null && c[i].Item == Id(item)) n += c[i].Count;
        return n;
    }
    private static string Describe(PNContainer c) => c == null ? "none" : string.Join(",", Enumerable.Range(0, c.Count).Where(i => c[i] != null).Select(i => i + ":" + c[i].Item.Path + "x" + c[i].Count));

    private IEnumerator Run()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        PNGameFlow.StartRoguelite(PNFlowMode.Host);
        var manager = (PNNetworkManager)null;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && (manager = NetworkManager.singleton as PNNetworkManager) != null && manager.IsPlaying, 120);
        ui = FindAnyObjectByType<PNUiRuntime>();
        if (ui == null || manager == null) { Verdict("the host and its interface are up", false); yield break; }
        Verdict("no quick bar in the lobby (no item use there)", ui.Bag != null && !ui.Bag.Available);
        if (!Play) { keyboard = InputSystem.AddDevice<Keyboard>(); mouse = InputSystem.AddDevice<Mouse>(); keyboard.MakeCurrent(); mouse.MakeCurrent(); }

        var grid = manager.Worlds.Create(PNGridIds.SandboxTestFlat);
        yield return Wait("grid ready", () => grid.State == EveWorldState.Ready, 60);
        var session = EveRegistrySession.Context;
        EveEntityLoader Body(EveWorldContext world) => session.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0);
        EveEntityLoader body = null;
        yield return Wait("lobby body", () => (body = session.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0)) != null, 60);
        Say("step: lobby body " + (body != null) + ", grid " + grid.State + ", build " + (manager.Worlds.Get(grid) != null));
        if (body == null) { Verdict("the host has a body", false); yield break; }
        var entry = manager.Worlds.Get(grid).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
        entry.Character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString();
        entry.Prefab = body.GetComponent<PNFactoryEntity>()?.Prototype;
        // The sandbox test worlds give bodies skill sync (plan 0.21), so bodies from the lobby are replaced there.
        PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
            yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        yield return Wait("body", () => Body(grid) != null, 30);
        body = Body(grid);
        Verdict("the player is in the sandbox test world", body != null, receipt.State + " " + receipt.Error);
        if (body == null) yield break;

        var containers = PNContainerService.Of(session);
        string me = PNPlayerProfileService.PlayerId;
        var bagKey = PNContainerService.BagOf(me, grid); var wornKey = PNItemUseService.EquipmentOf(me, grid);
        PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var c) ? c : null;
        yield return Wait("bags", () => Get(bagKey) != null && Get(wornKey) != null, 20);
        var registry = session.Registry;
        PNItemStack Make(string item, int n) => PNItems.Create(registry, Id(item), n);
        var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("health_potion", 5), 0), new PNItemAdd(bagKey, Make("stone_block", 20), 1), new PNItemAdd(bagKey, Make("torch", 9), 2),
            new PNItemAdd(bagKey, Make("wooden_crate", 2), 3), new PNItemAdd(bagKey, Make("practice_blade", 1), 4), new PNItemAdd(bagKey, Make("practice_charm", 1), 5), new PNItemAdd(bagKey, Make("wood", 31), 6),
            new PNItemAdd(bagKey, Make("wood", 12), 23), new PNItemAdd(bagKey, Make("torch", 4), 37),
            new PNItemAdd(bagKey, Make("test_table", 3), 8), new PNItemAdd(bagKey, Make("test_chair", 3), 9)));
        Verdict("the bag is stocked", given.Ok, given.Refusal);
        // Trying by hand also gets the carrying sample (IT6): place the frame and the gear, pick the gear up, install it. The scripted review keeps its own bag layout.
        // the temporary placing samples with placeholder pictures (PL5), for trying by hand
        if (Play) containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("test_cup", 5), 11), new PNItemAdd(bagKey, Make("test_candle", 5), 12), new PNItemAdd(bagKey, Make("test_rug", 3), 13),
            new PNItemAdd(bagKey, Make("test_frame", 5), 14), new PNItemAdd(bagKey, Make("test_wall", 10), 15)));
        if (Play) Verdict("the carrying sample is in the bag", containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("machine_frame", 2), 7), new PNItemAdd(bagKey, Make("machine_gear", 1), 16))).Ok);
        yield return Wait("quick bar", () => ui.Bag.Available, 20);
        yield return new WaitForSeconds(3f);
        Verdict("the quick bar shows in the sandbox", ui.Bag.Available);
        // This review reaches the sandbox from a lobby, whose own controls would lie over the quick bar; the sandbox of a real game has none.
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude))
            foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement.Q(name)?.RemoveFromHierarchy();
        if (Play) yield break;
        yield return Shot("pc_01_bar");

        // keys
        yield return Press(Key.Digit3);
        Verdict("3 picks the third quick slot", ui.Bag.Selected == 2, ui.Bag.Selected.ToString());
        yield return Scroll(-120);
        Verdict("the wheel moves to the next slot", ui.Bag.Selected == 3, ui.Bag.Selected.ToString());
        yield return Scroll(120);
        yield return Scroll(120, Key.LeftCtrl);
        Verdict("Ctrl + wheel leaves the quick slot alone", ui.Bag.Selected == 2, ui.Bag.Selected.ToString());

        // aim and place a torch with the mouse
        var controller = PNGridWorldController.Find(grid);
        var Choice = body.GetComponent<PNPlayerSkill>().Choice;
        var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
        float size = controller.Data.CellSize; var origin = controller.Host.transform.position;
        Vector2 CellOnScreen(int x, int z) => camera.WorldToScreenPoint(origin + new Vector3((x + .5f) * size, 0, (z + .5f) * size));
        var local = body.transform.position - origin;
        int px = Mathf.FloorToInt(local.x / size), pz = Mathf.FloorToInt(local.z / size);
        yield return Move(CellOnScreen(px + 3, pz));
        Verdict("the outline follows the mouse to the cell under it", ui.Bag.Aimed == (px + 3, pz), ui.Bag.Aimed + " wanted " + (px + 3) + "," + pz);
        yield return Shot("pc_02_aim");
        yield return Click(CellOnScreen(px + 3, pz));
        yield return new WaitForSeconds(.5f);
        Verdict("a left click places the torch there", controller.Placements.At(px + 3, pz) != null && CountOf(Get(bagKey), "torch") == 12, Describe(Get(bagKey)));
        // PL5 (PlaceablePlan 3.5, 3.13): the taken cell answers with its reason beside the pointer; R turns; a host refusal shows its words for a while
        yield return Move(CellOnScreen(px + 3, pz)); yield return Frames(4);
        Verdict("over the taken cell the preview is refused with its reason shown", !ui.Bag.Hand.AimedAllowed && ui.Bag.ReasonShown == PNPlacementReasons.Taken, ui.Bag.ReasonShown);
        yield return Shot("pc_02b_refused");
        int turnedFrom = Choice.Turn;
        yield return Press(Key.R);
        Verdict("R turns what is placed while the bag is closed", Choice.Turn == (turnedFrom + 1) % 4 && !ui.Bag.IsOpen, turnedFrom + " -> " + Choice.Turn);
        yield return Move(CellOnScreen(px + 3, pz + 2)); yield return Frames(4);
        Verdict("on a free cell the preview is allowed and no reason shows", ui.Bag.Hand.AimedAllowed && ui.Bag.ReasonShown == null, ui.Bag.ReasonShown);
        Game.ItemUse.Refuse(0, PNRefusalCodes.TooFar); yield return Frames(4);
        Verdict("a refusal from the host shows its words beside the pointer", ui.Bag.ReasonShown == PNRefusalCodes.TooFar && PNBagView.ReasonText(PNRefusalCodes.TooFar) != PNBagView.ReasonText(PNRefusalCodes.Refused), ui.Bag.ReasonShown);
        yield return Shot("pc_02c_host_refused");
        yield return new WaitForSeconds(PNBagView.HostReasonSeconds + .3f);
        Verdict("the host's reason goes after a while", ui.Bag.ReasonShown == null, ui.Bag.ReasonShown);
        yield return Press(Key.R); yield return Press(Key.R); yield return Press(Key.R);
        // a thing with real (placeholder) pictures: the see-through picture, T for the other style, the placed table keeps the style shown; the chair turns four ways
        yield return Press(Key.Digit9);
        yield return Move(CellOnScreen(px + 3, pz + 3)); yield return Frames(4);
        Verdict("the table's preview shows its picture where it may stand", ui.Bag.Hand.GhostShown && ui.Bag.Hand.AimedAllowed, ui.Bag.Hand.GhostShown + " " + ui.Bag.ReasonShown);
        int styleBefore = Choice.Style;
        yield return Press(Key.T); yield return Frames(2);
        Verdict("T shows the table's other style", Choice.Style == (styleBefore + 1) % 2, styleBefore + " -> " + Choice.Style);
        yield return Shot("pc_02d_table_ghost");
        int shownStyle = Choice.Style; var tableAt = ui.Bag.Hand.Aimed.Value;
        yield return Click(CellOnScreen(px + 3, pz + 3)); yield return new WaitForSeconds(.6f);
        var placedTable = controller.Placements.AtTier(tableAt.X.Value, tableAt.Z.Value, PNPlaceTier.Stand);
        Verdict("the placed table has the style the preview showed", placedTable != null && placedTable.Style == shownStyle && CountOf(Get(bagKey), "test_table") == 2, placedTable?.Style + " wanted " + shownStyle);
        yield return Press(Key.Digit0);
        yield return Move(CellOnScreen(px + 1, pz + 3)); yield return Frames(4);
        int chairFrom = Choice.Turn;
        yield return Press(Key.R); yield return Frames(2);
        Verdict("R turns the chair's preview to its next side", Choice.Turn == (chairFrom + 1) % 4 && ui.Bag.Hand.GhostShown, chairFrom + " -> " + Choice.Turn);
        yield return Shot("pc_02e_chair_turned");
        yield return Click(CellOnScreen(px + 1, pz + 3)); yield return new WaitForSeconds(.6f);
        var placedChair = controller.Placements.AtTier(px + 1, pz + 3, PNPlaceTier.Stand);
        Verdict("the chair stands turned", placedChair != null && placedChair.Direction == (chairFrom + 1) % 4, placedChair?.Direction.ToString());
        yield return new WaitForSeconds(.5f); yield return Shot("pc_02f_placed");

        // PL6 (PlaceablePlan 3.8): the shape hammer. A lone soil layer (left square by its rules), the right button opens the ring around the pointer, releasing toward the second choice gives it, held;
        // a left click then gives the next one.
        {
            var data = controller.Data; int f = data.GroundFactor; int hx = px + 4, hz = pz - 2, gx = hx / f, gz = hz / f;
            Verdict("the hammer is in the bag", containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("test_hammer", 1), 7))).Ok);
            Verdict("a soil layer goes on the test cell", PNItemPlacing.PlaceGround(registry, data, controller.Editor, Id("soil"), hx, hz, out var soilWhy), soilWhy);
            yield return new WaitForSeconds(.4f);
            yield return Press(Key.Digit8);
            yield return Move(CellOnScreen(hx, hz)); yield return Frames(4);
            var choices = ui.Bag.Hand.Spot.Shapes.ToList();
            Verdict("the hammer aims at the top layer and knows its choices", ui.Bag.Hand.Spot?.Kind == PNHandPlaceKind.Hammer && ui.Bag.Hand.AimedAllowed && choices.Count > 3 && choices.Last().Shape == PNItemPlacing.AutomaticShape,
                ui.Bag.Hand.Spot?.Kind + " " + ui.Bag.ReasonShown + " " + choices.Count);
            var at = pointer;
            InputSystem.QueueStateEvent(mouse, new MouseState { position = at }.WithButton(MouseButton.Right)); yield return Frames();
            Verdict("holding the right button opens the shape ring", ui.Bag.Ring.Shown && ui.Bag.Ring.Count == choices.Count, ui.Bag.Ring.Count.ToString());
            float angle = 2 * Mathf.PI / choices.Count;
            var toward = at + new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * 110f;
            InputSystem.QueueStateEvent(mouse, new MouseState { position = toward }.WithButton(MouseButton.Right)); pointer = toward; yield return Frames(3);
            Verdict("the choice in the pointer's direction is lit", ui.Bag.Ring.Lit == 1, ui.Bag.Ring.Lit.ToString());
            yield return Shot("pc_02g_hammer_ring");
            InputSystem.QueueStateEvent(mouse, new MouseState { position = toward }); yield return Frames();
            yield return new WaitForSeconds(.6f);
            var top = data.Layer(gx, gz, data.LayerCount(gx, gz) - 1);
            Verdict("releasing gives the lit shape, held, and the ring closes", !ui.Bag.Ring.Shown && data.Shapes[top.Shape].Id == choices[1].Shape && top.Held, data.Shapes[top.Shape].Id + " held " + top.Held);
            yield return Click(CellOnScreen(hx, hz)); yield return new WaitForSeconds(.6f);
            top = data.Layer(gx, gz, data.LayerCount(gx, gz) - 1);
            Verdict("a left click gives the next shape", data.Shapes[top.Shape].Id == choices[2].Shape && top.Held, data.Shapes[top.Shape].Id);
            yield return Shot("pc_02h_hammered");
        }

        // drink with a click
        var stat = body.GetComponent<PNStat>();
        stat.ReceiveDamage(stat.CreateDamage(90, false, PNContentIds.Physical));
        yield return new WaitForSeconds(1f);
        yield return Press(Key.Digit1);
        yield return Click(new Vector2(Screen.width * .62f, Screen.height * .6f));
        yield return Wait("drink", () => CountOf(Get(bagKey), "health_potion") == 4, 6);
        Verdict("a left click drinks the picked potion", CountOf(Get(bagKey), "health_potion") == 4, Describe(Get(bagKey)));
        yield return Click(At("quick-1"));
        Verdict("a click on the quick bar picks a slot and uses nothing", ui.Bag.Selected == 1 && CountOf(Get(bagKey), "stone_block") == 20, ui.Bag.Selected + " " + Describe(Get(bagKey)));

        // the bag screen
        yield return Press(Key.B);
        Verdict("B opens the bag", ui.Bag.IsOpen);
        yield return Move(At("quick-4"));
        yield return Shot("pc_03_bag");
        yield return Click(At("quick-6")); yield return Click(At("bag-15"));
        Verdict("take and put moves a stack", Get(bagKey)[6] == null && Get(bagKey)[15] != null && Get(bagKey)[15].Count == 31, Describe(Get(bagKey)));
        yield return Click(At("bag-15"), MouseButton.Right); yield return Click(At("bag-16"));
        Verdict("a right click takes half", Get(bagKey)[15]?.Count == 15 && Get(bagKey)[16]?.Count == 16, Describe(Get(bagKey)));
        yield return Click(At("quick-6"), MouseButton.Left);
        yield return Press(Key.R);
        yield return new WaitForSeconds(.5f);
        Verdict("R sorts and merges the rest, not the quick bar", Get(bagKey)[10] != null && Get(bagKey)[16] == null && Get(bagKey)[0]?.Item == Id("health_potion") && CountOf(Get(bagKey), "wood") == 43, Describe(Get(bagKey)));
        int wood = CountOf(Get(bagKey), "wood");
        var drops = PNDropService.Of(session);
        yield return Click(At("bag-" + Enumerable.Range(10, 30).First(i => Get(bagKey)[i]?.Item == Id("wood"))));
        yield return Shot("pc_04_held");
        yield return Click(new Vector2(Screen.width * .12f, Screen.height * .5f), MouseButton.Right);
        yield return new WaitForSeconds(.5f);
        Verdict("a right click outside drops what is held", CountOf(Get(bagKey), "wood") < wood && drops.ListOf(grid).All.Any(d => d.Stack.Item == Id("wood")), Describe(Get(bagKey)));
        // Plan 0.21: equipment is 0 head, 1 body, 2 legs, 3-8 accessories; the practice sword (quick 4) is held, never worn.
        yield return Click(At("quick-5"), MouseButton.Left, Key.LeftShift);
        yield return new WaitForSeconds(.5f);
        Verdict("Shift + click wears the charm into the first accessory slot", Get(wornKey)[3] != null && Get(bagKey)[5] == null, Describe(Get(wornKey)));
        yield return Click(At("worn-3"), MouseButton.Left, Key.LeftShift);
        yield return new WaitForSeconds(.5f);
        int charmAt = Enumerable.Range(0, Get(bagKey).Count).FirstOrDefault(i => Get(bagKey)[i]?.Item == Id("practice_charm"));
        Verdict("Shift + click on the worn charm takes it off", Get(wornKey)[3] == null && Get(bagKey)[charmAt]?.Item == Id("practice_charm"), Describe(Get(wornKey)) + " " + Describe(Get(bagKey)));
        yield return Move(At((charmAt < 10 ? "quick-" : "bag-") + charmAt));
        yield return Click(At("bag-use"));
        yield return new WaitForSeconds(.5f);
        Verdict("the button under the details wears the charm", Get(wornKey)[3] != null && Get(bagKey)[charmAt] == null, Describe(Get(wornKey)) + " " + Describe(Get(bagKey)));
        Verdict("the sword stays in the bag: there is no weapon slot", Get(bagKey)[4]?.Item == Id("practice_blade") && Get(wornKey)[0] == null && Get(wornKey)[1] == null && Get(wornKey)[2] == null, Describe(Get(wornKey)));
        yield return Move(At("worn-3"));
        yield return Shot("pc_05_worn");
        yield return Press(Key.Escape);
        Verdict("Escape closes the bag and does not open the pause menu", !ui.Bag.IsOpen && !ui.MenuOpen);

        // the chest
        yield return Press(Key.Digit4);
        local = body.transform.position - origin; px = Mathf.FloorToInt(local.x / size); pz = Mathf.FloorToInt(local.z / size);
        (int X, int Z)? spot = null;
        foreach (var (dx, dz) in new[] { (-3, 0), (-3, 2), (-3, -2), (2, 2), (-1, 3), (1, -3) })
        {
            yield return Move(CellOnScreen(px + dx, pz + dz));
            yield return Click(CellOnScreen(px + dx, pz + dz));
            yield return new WaitForSeconds(.5f);
            if (controller.Placements.At(px + dx, pz + dz) != null) { spot = (px + dx, pz + dz); break; }
        }
        Verdict("a left click places the chest", spot.HasValue && CountOf(Get(bagKey), "wooden_crate") == 1, Describe(Get(bagKey)));
        yield return new WaitForSeconds(1.5f);
        yield return Shot("pc_06_chest_placed");
        yield return Press(Key.F);
        yield return Wait("chest screen", () => ui.Bag.IsOpen && ui.Bag.HasChest, 5);
        Verdict("F opens the chest beside the bag", ui.Bag.IsOpen && ui.Bag.HasChest);
        if (ui.Bag.HasChest)
        {
            var chest = containers.Opened(0).First();
            yield return Click(At("quick-1"), MouseButton.Left, Key.LeftShift);
            yield return Click(At("quick-2"), MouseButton.Left, Key.LeftShift);
            yield return new WaitForSeconds(.5f);
            Verdict("Shift + click moves stacks into the chest", CountOf(chest, "stone_block") == 20 && CountOf(chest, "torch") > 0 && Get(bagKey)[1] == null, Describe(chest));
            yield return Click(At("chest-0")); yield return Click(At("quick-1"));
            yield return new WaitForSeconds(.5f);
            Verdict("take from the chest and put in the bag", Get(bagKey)[1] != null && Get(bagKey)[1].Item == Id("stone_block") && CountOf(chest, "stone_block") == 0, Describe(Get(bagKey)));
            yield return Move(At("chest-1"));
            yield return Shot("pc_07_chest");
            yield return Press(Key.B);
            yield return new WaitForSeconds(.5f);
            Verdict("closing the bag closes the chest", !ui.Bag.IsOpen && !containers.Opened(0).Any());
        }

        // crafting, the furnace, upgrading and sockets (IT7, IT8), looked at on screen
        var craft = PNCraftService.Of(session);
        var taken = new HashSet<(int, int)>();
        PNPlacedObject Place(string id, int width, int depth)
        {
            var definition = registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse(id));
            var at = body.transform.position - origin; int cx = Mathf.FloorToInt(at.x / size), cz = Mathf.FloorToInt(at.z / size);
            var offsets = new List<(int, int)>(); for (int dx = -4; dx <= 4; dx++) for (int dz = -4; dz <= 4; dz++) offsets.Add((dx, dz));
            foreach (var (dx, dz) in offsets.OrderBy(o => o.Item1 * o.Item1 + o.Item2 * o.Item2))
            {
                int x = cx + dx, z = cz + dz; bool covers = false;
                for (int i = 0; i < width && !covers; i++) for (int j = 0; j < depth && !covers; j++) if (x + i == cx && z + j == cz || taken.Contains((x + i, z + j))) covers = true;
                if (covers || !controller.Placements.CanPlace(definition, x, z, 0, out _) || !controller.Placements.TryPlace(definition, x, z, 0, out var placed, out _)) continue;
                for (int i = 0; i < placed.CellsX; i++) for (int j = 0; j < placed.CellsZ; j++) taken.Add((placed.X + i, placed.Z + j));
                return placed;
            }
            return null;
        }
        var socketStation = Place("project_n:placeable_socket_station", 2, 1);
        var furnace = Place("project_n:placeable_furnace", 2, 2);
        var anvil = Place("project_n:placeable_anvil", 1, 1);
        var bench = Place("project_n:placeable_workbench", 2, 1);
        Verdict("a socket station, a furnace, an anvil and a workbench stand near", socketStation != null && furnace != null && anvil != null && bench != null);
        Verdict("materials are in the bag", containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("copper_ingot", 12), 30), new PNItemAdd(bagKey, Make("copper_ore", 30), 31), new PNItemAdd(bagKey, Make("red_gem", 3), 32))).Ok, Describe(Get(bagKey)));
        yield return new WaitForSeconds(2f);
        yield return Press(Key.B);
        yield return Move(At("quick-4"));
        yield return new WaitForSeconds(.5f);
        Verdict("near the anvil the sword's details have the upgrade button", ui.Bag.UpgradeShown);
        yield return Shot("pc_08_anvil");
        yield return Click(At("bag-upgrade"));
        yield return new WaitForSeconds(.6f);
        yield return Move(At("quick-4"));
        yield return Click(At("bag-upgrade"));
        yield return new WaitForSeconds(.6f);
        yield return Move(At("quick-4"));
        Verdict("two presses of the button raise the sword to +2", PNUpgrades.Level(Get(bagKey)[4]) == 2, PNUpgrades.Level(Get(bagKey)[4]).ToString());
        yield return Shot("pc_09_upgraded");
        yield return Move(At("recipe-recipe.anvil"));
        yield return Shot("pc_10_recipe");
        CraftClear("PC");
        // plan 3.13 (PL5): a craft the host refuses answers inside the panel, under the details, not beside the pointer
        craft.Craft(0, EveId.Parse("project_n:recipe.anvil"), PNRecipeLimits.MaxBatch + 1); yield return Frames(4);
        Verdict("a refused craft shows its reason in the panel", ui.Bag.PanelReasonShown == PNRefusalCodes.Count && ui.Bag.ReasonShown == null, ui.Bag.PanelReasonShown + " / " + ui.Bag.ReasonShown);
        yield return Shot("pc_10b_craft_refused");
        yield return Press(Key.B);

        Verdict("the socket station opens", socketStation != null && craft.OpenStation(grid, 0, socketStation.EffectiveKey));
        yield return Wait("socket screen", () => ui.Bag.IsOpen && ui.Bag.HasChest, 5);
        yield return Click(At("quick-4")); yield return Click(At("chest-0"));
        yield return new WaitForSeconds(.6f);
        Verdict("the sword in the station shows two sockets", ui.Bag.SocketsShown == 2, ui.Bag.SocketsShown.ToString());
        yield return Click(At("bag-32")); yield return Click(At("socket-0"));
        yield return new WaitForSeconds(.6f);
        Verdict("a click puts a gem into a socket", CountOf(Get(bagKey), "red_gem") == 2, Describe(Get(bagKey)));
        Verdict("the socket station has no progress bar", ui.Bag.ProgressShown < 0f, ui.Bag.ProgressShown.ToString());
        yield return Move(At("chest-0"));
        yield return Shot("pc_11_sockets");
        yield return Press(Key.B);
        yield return new WaitForSeconds(.5f);

        Verdict("the furnace opens", furnace != null && craft.OpenStation(grid, 0, furnace.EffectiveKey));
        yield return Wait("furnace screen", () => ui.Bag.IsOpen && ui.Bag.HasChest, 5);
        yield return Click(At("bag-31"), MouseButton.Left, Key.LeftShift);
        yield return new WaitForSeconds(4.5f);
        Verdict("the furnace smelts and shows its bar", ui.Bag.ProgressShown > 0f, ui.Bag.ProgressShown.ToString());
        yield return Move(At("chest-1"));
        yield return Shot("pc_12_furnace");
        yield return Press(Key.B);
        yield return new WaitForSeconds(.5f);

        // Docs/ContentStagePlan.md section 7: an item the loaded content does not know (as a save would bring it) is seen, named and kept; nothing done to it here loses it
        const string gone = "gone_mod:relic"; int oddSlot = Enumerable.Range(0, Get(bagKey).Count).First(i => Get(bagKey)[i] == null);
        var saved = PNContainerSave.ToJson(containers.World, k => k == bagKey.ToString(), _ => false, false);
        var savedBag = (Newtonsoft.Json.Linq.JObject)saved["containers"][0]; savedBag["version"] = (long)savedBag["version"] + 1;
        ((Newtonsoft.Json.Linq.JArray)savedBag["items"]).Add(Newtonsoft.Json.Linq.JObject.Parse("{\"slot\":" + oddSlot + ",\"stack\":{\"item\":\"" + gone + "\",\"count\":3}}"));
        PNContainerSave.Merge(containers.World, saved, out _);
        yield return Press(Key.B); yield return new WaitForSeconds(.4f);
        ui.Bag.Look("bag", oddSlot); yield return Frames(4);
        Verdict("an unknown item is named as such, with its id", ui.Bag.DetailName == PNLocalization.Text("project_n:refusal.unknown_item") && ui.Bag.DetailText == gone, ui.Bag.DetailName + " / " + ui.Bag.DetailText);
        yield return Shot("pc_13_unknown");
        ui.Bag.Click("bag", oddSlot); ui.Bag.ClickOutside(); yield return new WaitForSeconds(.6f);
        var thrown = PNDropService.Of(session).Throw(0, oddSlot, 3);
        Verdict("it cannot be thrown away and stays in its slot", !thrown.Ok && Get(bagKey)[oddSlot]?.Item.ToString() == gone && Get(bagKey)[oddSlot].Count == 3, thrown.Refusal + " " + Get(bagKey)[oddSlot]);
        yield return Press(Key.B); yield return new WaitForSeconds(.5f);

        // phone layout, simulated
        ui.ShowMobileControls = true; ui.Bag.Pick(0);
        yield return new WaitForSeconds(1f);
        yield return Shot("phone_01_bar");
        yield return Click(At("quick-page"));
        Verdict("phone: the page button shows the other five slots", ui.Bag.PageIndex == 1, ui.Bag.PageIndex.ToString());
        yield return Shot("phone_02_page");
        yield return Click(At("quick-page"));
        yield return Click(At("quick-bag"));
        Verdict("phone: the bag button opens", ui.Bag.IsOpen);
        yield return Click(At("quick-6"));
        yield return Click(At("quick-6"));
        yield return Click(At("quick-0"));
        yield return Shot("phone_03_bag");
        CraftClear("phone");
        yield return Click(At("bag-close"));
        Verdict("phone: the close button closes", !ui.Bag.IsOpen);
        ui.Bag.Pick(1);
        yield return new WaitForSeconds(.5f);
        yield return Shot("phone_04_aim");
        Verdict("phone: the socket station opens", craft.OpenStation(grid, 0, socketStation.EffectiveKey));
        yield return Wait("phone socket screen", () => ui.Bag.IsOpen && ui.Bag.HasChest, 5);
        yield return new WaitForSeconds(.5f);
        yield return Shot("phone_05_sockets");
        yield return Click(At("bag-close"));
        Verdict("phone: the furnace opens", craft.OpenStation(grid, 0, furnace.EffectiveKey));
        yield return Wait("phone furnace screen", () => ui.Bag.IsOpen && ui.Bag.HasChest, 5);
        yield return new WaitForSeconds(1f);
        yield return Shot("phone_06_furnace");
        // two rows of Buffs under the health bar push the recipes further down
        var buffs = body.GetComponent<PNBuffManager>().Buffs; int tried = 0;
        foreach (var id in registry.Buffs().Snapshot().Keys) { if (ui.HudBuffsHeight > 40) break; tried++; try { buffs.Apply(new PNBuffApplyRequest(id, PNCombatSource.Capture(body.GetComponent<PNStat>()))); } catch (Exception) { } yield return Frames(); }
        yield return new WaitForSeconds(.3f);
        Verdict("more than one row of Buffs is shown", ui.HudBuffsHeight > 40, ui.HudBuffsHeight + " after " + tried);
        CraftClear("phone, two rows of Buffs");
        yield return Shot("phone_07_buffs");
        yield return Click(At("bag-close"));
        ui.ShowMobileControls = false;
        // the loading cover waits for the pictures of what stands on the screen (Docs/PlaceablePagesPlan.md PP3)
        {
            var table = Place("project_n:placeable_test_table", 2, 1); var chair = Place("project_n:placeable_test_chair", 1, 1); yield return new WaitForSeconds(1f);
            PNPlaceableLooks.CountView(out int sharp, out int soft, out int blank); Verdict("a table and a chair with pictures stand on the screen", table != null && chair != null && sharp > 0 && soft == 0 && blank == 0, sharp + " sharp, " + soft + " blurry, " + blank + " missing");
            var cover = PNTransitionController.Current; int hidden = cover.HideCount; cover.BeginCycle(PNTransitionReason.Custom, "", "", false, default, default); yield return Wait("the cover is down", () => cover.Covers, 5);
            // the pages are emptied at the end of every frame, so what a frame baked is gone when the cover asks
            float until = Time.realtimeSinceStartup + 3; bool stayed = true; while (Time.realtimeSinceStartup < until) { yield return new WaitForEndOfFrame(); PNPlaceableLooks.Tiles.Clear(); stayed &= cover.Covers; }
            Verdict("the cover stays while the pictures on the screen are missing", stayed);
            int frames = 0; while (cover.Covers && frames < 600) { frames++; yield return null; }
            PNPlaceableLooks.CountView(out sharp, out soft, out blank); Verdict("it lifts once they are there, and every one is sharp", !cover.Covers && !cover.Machine.ForcedHide && sharp > 0 && soft == 0 && blank == 0, "after " + frames + " frames: " + sharp + " sharp, " + soft + " blurry, " + blank + " missing");
            yield return Wait("the cover is gone", () => cover.HideCount > hidden, 5); yield return Shot("cover_lifted");
        }
        InputSystem.RemoveDevice(keyboard); InputSystem.RemoveDevice(mouse);
    }
}
