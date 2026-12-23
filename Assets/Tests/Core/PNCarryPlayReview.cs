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

// EN: A real Player review of the carrying controls (Docs/ItemFoundationPlan.md IT6). Active only with `--pn-carry-review=<folder> --pn-auto-start=hall`; windowed, not batch mode.
//     The host goes into the sandbox test world and plays with queued keyboard and mouse states (plan 0.21): no skill or dash with empty hands, the practice sword's slash on the left button,
//     pick up, the keys the carrying layout takes (all, the dash too), the put-down on the left button, the button held while the controls change, installing, and the touch buttons of a simulated
//     phone screen. Saves screenshots.
// VI: Kiểm bộ điều khiển lúc cầm đồ trong Player thật bằng phím và nút chạm giả lập, và chụp ảnh.
public sealed class PNCarryPlayReview : MonoBehaviour
{
    private string folder;
    private int passes, fails;
    private readonly List<string> log = new List<string>();
    private static readonly List<string> errors = new List<string>();
    private Keyboard keyboard;
    private Mouse mouse;
    private PNUiRuntime ui;
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Say(string text) { log.Add(text); Debug.Log("CarryReview " + text); }
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-carry-review=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-carry-review=") == null) return;
        var go = new GameObject("PNCarryPlayReview"); DontDestroyOnLoad(go); go.AddComponent<PNCarryPlayReview>();
    }

    private IEnumerator Start()
    {
        folder = Arg("--pn-carry-review="); Directory.CreateDirectory(folder); Application.runInBackground = true;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; PNBagView.IgnoreFocus = true;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
        PNPlayerProfileService.SetLastCharacter("project_n:gura");
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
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
    private void Keys_(params Key[] keys) => InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
    private IEnumerator Press(params Key[] keys)
    {
        Keys_(keys); yield return Frames();
        Keys_(); yield return Frames();
    }
    private void MouseAt(Vector2 screen, bool down) => InputSystem.QueueStateEvent(mouse, down ? new MouseState { position = screen }.WithButton(MouseButton.Left) : new MouseState { position = screen });
    private IEnumerator LeftClick(Vector2 screen) { MouseAt(screen, false); yield return Frames(); MouseAt(screen, true); yield return Frames(); MouseAt(screen, false); yield return Frames(); }
    // A point in the world away from the HUD.
    private static Vector2 World => new Vector2(Screen.width * .62f, Screen.height * .55f);
    private IEnumerator Click(Vector2 screen)
    {
        InputSystem.QueueStateEvent(mouse, new MouseState { position = screen }); yield return Frames();
        InputSystem.QueueStateEvent(mouse, new MouseState { position = screen }.WithButton(MouseButton.Left)); yield return Frames();
        InputSystem.QueueStateEvent(mouse, new MouseState { position = screen }); yield return Frames();
    }
    private static VisualElement Element(string name)
        => FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).Select(d => d.rootVisualElement?.Q(name)).FirstOrDefault(x => x != null);
    private static bool Shown(string name)
    {
        var element = Element(name); if (element == null) return false;
        for (var e = element; e != null; e = e.parent) if (e.resolvedStyle.display == DisplayStyle.None) return false;
        return true;
    }
    private static Vector2 At(string name)
    {
        var element = Element(name) ?? throw new InvalidOperationException("no element " + name);
        var c = element.worldBound.center; var size = element.panel.visualTree.worldBound.size;
        return new Vector2(c.x / size.x * Screen.width, Screen.height - c.y / size.y * Screen.height);
    }
    private static string Buttons(string prefix) => string.Join(",", new[] { "attack", "skill", "ulti", "dash", "burst", "hand-1", "hand-2", "hand-3", "hand-4", "test-hand-5" }.Where(x => Shown(prefix + x)));

    private IEnumerator Run()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        PNGameFlow.StartRoguelite(PNFlowMode.Host);
        var manager = (PNNetworkManager)null;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && (manager = NetworkManager.singleton as PNNetworkManager) != null && manager.IsPlaying, 120);
        ui = FindAnyObjectByType<PNUiRuntime>();
        if (ui == null || manager == null) { Verdict("the host and its interface are up", false); yield break; }
        keyboard = InputSystem.AddDevice<Keyboard>(); mouse = InputSystem.AddDevice<Mouse>(); keyboard.MakeCurrent(); mouse.MakeCurrent();

        var grid = manager.Worlds.Create(PNGridIds.SandboxTestFlat);
        yield return Wait("grid ready", () => grid.State == EveWorldState.Ready, 60);
        var session = EveRegistrySession.Context;
        EveEntityLoader body = null;
        yield return Wait("lobby body", () => (body = session.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0)) != null, 60);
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
        EveEntityLoader Body() => session.Entities.Snapshot(grid).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0);
        yield return Wait("body", () => Body() != null, 30);
        body = Body();
        Verdict("the player is in the sandbox test world", body != null, receipt.State + " " + receipt.Error + " " + entry.Character);
        if (body == null) yield break;

        var containers = PNContainerService.Of(session); var carry = PNCarryService.Of(session);
        var controller = PNGridWorldController.Find(grid);
        var skill = body.GetComponent<PNSandboxSkill>();
        string me = PNPlayerProfileService.PlayerId;
        var hands = PNCarryService.HandsOf(me, grid);
        bool Holding() => containers.World.TryGet(hands, out var c) && c[0] != null;
        yield return Wait("hands and quick bar", () => containers.World.TryGet(hands, out _) && ui.Bag.Available, 20);
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude))
            foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement?.Q(name)?.RemoveFromHierarchy();
        yield return new WaitForSeconds(3f);

        IEnumerable<PNPlacedObject> Of(string thing) => controller.Placements.All.Where(p => p.Definition.Id.ToString() == "project_n:" + thing);
        PNPlacedObject Stand(string thing, params (int, int)[] offsets)
        {
            var definition = session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id(thing));
            var local = body.transform.position - controller.Host.transform.position;
            int px = Mathf.FloorToInt(local.x / controller.Data.CellSize), pz = Mathf.FloorToInt(local.z / controller.Data.CellSize);
            var known = new HashSet<string>(controller.Placements.All.Select(p => p.EffectiveKey));
            foreach (var (dx, dz) in offsets)
                if (controller.Placements.TryPlace(definition, px + dx, pz + dz, 0, out _, out _)) return controller.Placements.All.First(p => !known.Contains(p.EffectiveKey));
            throw new InvalidOperationException("no room for " + thing);
        }
        void Clear() { foreach (var thing in Of("placeable_gear").Concat(Of("placeable_machine")).ToList()) controller.Placements.Remove(thing.Id); }
        (int, int)[] gearSpots = { (2, 0), (-2, 0), (0, 2), (0, -2), (2, 1), (-2, 1) };
        IEnumerator Idle() { yield return Wait("idle", () => skill.CurrentInvocation == null, 6); yield return new WaitForSeconds(.3f); }
        IEnumerator Take()
        {
            var gear = Stand("placeable_gear", gearSpots);
            yield return null;
            carry.PickUp(grid, 0, gear.EffectiveKey);
            yield return Wait("carrying", () => !skill.IsSlotOpen(Id("hand_1")), 5);
            yield return new WaitForSeconds(.4f);
        }

        // ---- the sandbox controls, without and with the practice sword (plan 0.21) ----
        var bag = PNContainerService.BagOf(me, grid);
        long serial = skill.ActivationSerial;
        Verdict("sandbox, nothing held: no skill or dash button, the quick bar stays", Buttons("pc-") == "" && ui.Bag.Available, Buttons("pc-") + " bar " + ui.Bag.Available);
        Verdict("no Ability of the character over its head", body.GetComponent<PNAbilityManager>().Abilities.Instances.All(x => x.Id == Id("potion_wait") && !x.IsActive), string.Join(",", body.GetComponent<PNAbilityManager>().Abilities.Instances.Select(x => x.Id)));
        yield return Shot("pc_00_sandbox");
        yield return Press(Key.J); yield return Press(Key.K); yield return Press(Key.U); yield return Press(Key.I); yield return Press(Key.O);
        yield return LeftClick(World);
        yield return new WaitForSeconds(.5f);
        Verdict("J K U I O and the left button do nothing with empty hands", skill.ActivationSerial == serial, serial + " -> " + skill.ActivationSerial);
        containers.World.Apply(new PNItemTransaction(new PNItemAdd(bag, PNItems.Create(session.Registry, Id("practice_blade"), 1), 0)));
        yield return Wait("armed", () => Buttons("pc-") == "hand-1", 5);
        Verdict("the practice sword in quick slot 0 brings only the first hand button", Buttons("pc-") == "hand-1", Buttons("pc-"));
        yield return Shot("pc_01_sword");
        serial = skill.ActivationSerial;
        yield return Press(Key.J);
        yield return new WaitForSeconds(.4f);
        Verdict("J does not slash (the attack sits on the left button)", skill.ActivationSerial == serial, serial + " -> " + skill.ActivationSerial);
        yield return LeftClick(World);
        yield return new WaitForSeconds(.2f);
        Verdict("the left button slashes", skill.ActivationSerial > serial, serial + " -> " + skill.ActivationSerial);
        yield return Idle();

        // ---- pick up with the interaction key ----
        Stand("placeable_gear", gearSpots);
        yield return new WaitForSeconds(1f);
        yield return Press(Key.F);
        yield return Wait("held", Holding, 5);
        yield return new WaitForSeconds(.5f);
        Verdict("F picks the gear up", Holding() && !Of("placeable_gear").Any());
        Verdict("carrying: only the put-down button, no dash, no quick bar", Buttons("pc-") == "hand-1" && !ui.Bag.Available, Buttons("pc-") + " bar " + ui.Bag.Available);
        yield return Shot("pc_02_carrying");

        // ---- what the layout takes ----
        yield return Press(Key.B);
        Verdict("B does not open the bag while carrying", !ui.Bag.IsOpen);
        serial = skill.ActivationSerial;
        yield return Press(Key.J); yield return Press(Key.K); yield return Press(Key.U); yield return Press(Key.I); yield return Press(Key.O);
        yield return new WaitForSeconds(.5f);
        Verdict("J K U I O do nothing while carrying, the dash included", skill.ActivationSerial == serial && Holding(), serial + " -> " + skill.ActivationSerial);

        // ---- a click on the interface is the interface's ----
        var over = At("toggle-pause"); bool covered = ui.OverUi(over); bool before = ui.MenuOpen;
        yield return LeftClick(over); yield return new WaitForSecondsRealtime(.6f); bool menu = ui.MenuOpen;
        Verdict("a click on the pause button opens the menu and keeps the gear in the hands", covered && !before && menu && Holding(), "covered " + covered + " menu " + menu + " holding " + Holding());
        ui.Pause.Close(); yield return Wait("menu closed", () => !ui.MenuOpen, 6); yield return new WaitForSecondsRealtime(1f);
        Verdict("and still with the menu closed again", Holding() && !ui.OverUi(World));

        // ---- the put-down button stands on the left button ----
        yield return LeftClick(World);
        yield return Wait("down", () => !Holding(), 5);
        yield return new WaitForSeconds(1f);
        Verdict("the left button puts the gear down", !Holding() && Of("placeable_gear").Count() == 1);
        Verdict("and that press does not slash", skill.ActivationSerial == serial && skill.CurrentInvocation == null, serial + " -> " + skill.ActivationSerial);
        yield return LeftClick(World);
        yield return new WaitForSeconds(.3f);
        Verdict("the next left click slashes again", skill.ActivationSerial > serial, serial + " -> " + skill.ActivationSerial);
        yield return Idle(); Clear();

        // ---- the button held while the controls change ----
        serial = skill.ActivationSerial;
        MouseAt(World, true); yield return Frames(5);
        bool swung = skill.ActivationSerial > serial;
        yield return Take();
        yield return new WaitForSeconds(.6f);
        serial = skill.ActivationSerial;
        yield return new WaitForSeconds(1f);
        Verdict("left button held while the gear is taken: one slash, then nothing", swung && skill.ActivationSerial == serial && skill.CurrentInvocation == null, "swung " + swung + " " + serial + " -> " + skill.ActivationSerial);
        Verdict("and the button still down does not put it down", Holding());
        MouseAt(World, false); yield return Frames(5);
        Verdict("letting go does not put it down either", Holding());
        serial = skill.ActivationSerial;
        MouseAt(World, true);
        yield return Wait("down while held", () => !Holding(), 5);
        yield return new WaitForSeconds(1f);
        Verdict("pressed and kept down: put down, and the button still down does not slash", !Holding() && skill.ActivationSerial == serial && skill.CurrentInvocation == null, serial + " -> " + skill.ActivationSerial);
        MouseAt(World, false); yield return new WaitForSeconds(.5f);
        Verdict("letting go does not slash either", skill.ActivationSerial == serial, serial + " -> " + skill.ActivationSerial);
        Clear();

        // ---- install ----
        Stand("placeable_machine", (-1, 1), (-1, -3), (1, -1), (-3, -1), (0, 1), (-2, -3));
        yield return new WaitForSeconds(.5f);
        yield return Take();
        yield return new WaitForSeconds(.8f);
        yield return Shot("pc_03_install_offer");
        yield return Press(Key.F);
        yield return Wait("installed", () => !Holding(), 5);
        yield return new WaitForSeconds(.8f);
        var machine = Of("placeable_machine").First();
        var slot = PNCarryService.SlotOf(machine.EffectiveKey, grid);
        Verdict("F installs the gear and the sword's controls come back", containers.World.TryGet(slot, out var inside) && inside[0] != null && Buttons("pc-") == "hand-1" && ui.Bag.Available, Buttons("pc-"));
        yield return Shot("pc_04_installed");
        Clear();

        // ---- phone layout, simulated ----
        ui.ShowMobileControls = true;
        yield return new WaitForSeconds(1f);
        Verdict("phone: only the attack touch button with the sword", Buttons("mobile-") == "attack", Buttons("mobile-"));
        yield return Take();
        yield return new WaitForSeconds(.6f);
        Verdict("phone: carrying shows only the put-down button", Buttons("mobile-") == "attack" && !ui.Bag.Available, Buttons("mobile-"));
        yield return Shot("phone_01_carrying");
        serial = skill.ActivationSerial;
        yield return Click(At("mobile-attack"));
        yield return Wait("phone down", () => !Holding(), 5);
        yield return new WaitForSeconds(1f);
        Verdict("phone: the button on the attack's place puts down without slashing", !Holding() && skill.ActivationSerial == serial, "holding " + Holding() + " " + serial + " -> " + skill.ActivationSerial);
        Verdict("phone: the attack touch button is back", Buttons("mobile-") == "attack", Buttons("mobile-"));
        yield return Shot("phone_02_after");
        Clear();
        ui.ShowMobileControls = false;
        InputSystem.RemoveDevice(keyboard); InputSystem.RemoveDevice(mouse);
    }
}
