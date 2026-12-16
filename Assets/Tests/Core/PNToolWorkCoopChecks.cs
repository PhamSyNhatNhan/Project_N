#if UNITY_EDITOR || DEVELOPMENT_BUILD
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

// EN: Tools between real Player processes (Docs/ToolWorkPlan.md TW3). Active only with `--pn-toolwork-coop=<folder> --pn-toolwork-role=<host|c1|late> --pn-auto-start=hall --pn-content-test` in a Development
//     build (runner `.utmp/Items/RunToolWorkCoop.ps1`; add `--pn-sim-latency=120` for a slow line). Every swing is a click of a simulated mouse on the machine of the player who swings. The host and c1 stand in
//     the flat sandbox world. c1 swings: the work, cracks, shake and swing picture on c1, the host and the late joiner; the wrong tool and a full chest; a machine that gets the world after the hits; then both
//     players hit one table at the same moment, several times, and its loot comes once each time.
// VI: Kiểm công cụ giữa các bản game thật: máy khách vung, vết nứt và rung hiện ở mọi máy, người vào sau thấy đúng, hai người cùng đập một vật thì đồ chỉ rơi một lần.
public sealed class PNToolWorkCoopChecks : MonoBehaviour
{
    private const int Rounds = 6, GroundRounds = 3, PickRounds = 8;
    // TW5: the interaction list as the screen asks it (the screen itself hides it in a window without focus).
    private readonly PNInteractionScanner scan = new PNInteractionScanner();
    private PNPlacedObject Offered(EveEntityLoader body, int id) { scan.Refresh(Game, body); for (int i = 0; i < scan.Entries.Count; i++) if (scan.Entries[i].Thing?.Id == id) { scan.Select(i); return scan.Entries[i].Thing; } return null; }
    private static int Flowers(PNContainer bag) => bag == null ? 0 : Enumerable.Range(0, bag.Count).Where(i => bag[i] != null && bag[i].Item == Id("test_flower")).Sum(i => bag[i].Count);
    // TW4: the ground cell (2 m) that is dug, named by the host; its layers, and a hand on it.
    private int soilX, soilZ;
    private void Soil(string text) { var p = text.Split(' ').Select(int.Parse).ToArray(); soilX = p[3]; soilZ = p[4]; }
    private int Layers(PNGridWorldController c) => c.Data.LayerCount(soilX, soilZ);
    private byte Half(PNGridWorldController c) => c.Ground.ShareOf(soilZ * c.Data.GroundColumns + soilX);
    private IEnumerator PointGround(PNGridWorldController c)
    {
        float side = c.Data.GroundFactor * c.Data.CellSize; var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
        pointer = camera.WorldToScreenPoint(c.Host.transform.position + new Vector3((soilX + .5f) * side, 0, (soilZ + .5f) * side)); Button(false); yield return Frames(5);
    }
    private string folder, role; private int passes, fails; private Guid gridId;
    private readonly List<string> log = new List<string>(); private static readonly List<string> errors = new List<string>();
    private Keyboard keyboard; private Mouse mouse; private Vector2 pointer;
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private bool Has(string name) => File.Exists(Path.Combine(folder, name));
    private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
    private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
    private static PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
    private void Say(string text) { log.Add(text); Debug.Log("ToolCoop " + role + " " + text); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-toolwork-coop=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-toolwork-coop=") == null) return;
        var go = new GameObject("PNToolWorkCoopChecks"); DontDestroyOnLoad(go); go.AddComponent<PNToolWorkCoopChecks>();
    }

    private IEnumerator Start()
    {
        folder = Arg("--pn-toolwork-coop="); role = Arg("--pn-toolwork-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; PNBagView.IgnoreFocus = true;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile_" + role)));
        var stack = new Stack<IEnumerator>(); stack.Push(role == "host" ? Host() : role == "late" ? Late() : Client());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Verdict("exception", false, error.ToString()); break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        lock (errors) Verdict("no Error or Exception in the log", errors.Count == 0, errors.Count + " " + string.Join(" || ", errors.Take(3).Select(e => e.Length > 240 ? e.Substring(0, 240) : e)));
        Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
        File.WriteAllText(Path.Combine(folder, role + ".txt"), string.Join("\n", log));
        Application.Quit(fails == 0 ? 0 : 1);
    }

    private IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        Say("TIMEOUT waiting for " + what + (Manager != null ? " (" + Manager.LastFailure + ")" : ""));
    }
    private static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }
    private static IEnumerator Seconds(float s) { float until = Time.realtimeSinceStartup + s; while (Time.realtimeSinceStartup < until) yield return null; }
    private IEnumerator Shot(string name) { ScreenCapture.CaptureScreenshot(Path.Combine(folder, role + "_" + name + ".png")); yield return Frames(3); }

    // ---- the simulated hands of this machine's player ----
    private void Hands()
    {
        foreach (var device in InputSystem.devices.Where(x => x is Mouse || x is Keyboard || x is Gamepad).ToList()) if (device.enabled) InputSystem.DisableDevice(device);
        keyboard = InputSystem.AddDevice<Keyboard>(); mouse = InputSystem.AddDevice<Mouse>(); keyboard.MakeCurrent(); mouse.MakeCurrent();
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude)) foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement.Q(name)?.RemoveFromHierarchy();
    }
    private void Button(bool down) { var state = new MouseState { position = pointer }; InputSystem.QueueStateEvent(mouse, down ? state.WithButton(MouseButton.Left) : state); }
    private IEnumerator Point(PNGridWorldController c, PNPlacedObject thing)
    {
        var area = thing.Area(c.Data.CellSize); var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
        pointer = camera.WorldToScreenPoint(c.Host.transform.position + new Vector3(area.X, 0, area.Z)); Button(false); yield return Frames(5);
    }
    private IEnumerator Click() { Button(true); yield return Frames(2); Button(false); }
    private IEnumerator Take(Key key) { InputSystem.QueueStateEvent(keyboard, new KeyboardState(key)); yield return Frames(3); InputSystem.QueueStateEvent(keyboard, new KeyboardState()); yield return Seconds(.5f); }
    private static bool Holds(EveEntityLoader body, string item) => PNToolWorkService.ToolOf(body) is PNToolItemPart part && PNToolWorkService.ItemAt(EveRegistrySession.Context.Registry, PNToolWorkService.IndexOf(EveRegistrySession.Context.Registry, part))?.Identity.ToString() == "project_n:" + item;

    private static EveEntityLoader Body(EveWorldContext world, long owner) => EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner && (world == null || ReferenceEquals(x.LoadContext.Identity.World, world)));
    private static void Entry(EveWorldContext world, EveEntityLoader body)
    {
        var entry = Manager.Worlds.Get(world).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
        var prefab = body == null ? null : body.GetComponent<PNFactoryEntity>()?.Prototype; if (prefab == null) return;
        entry.Character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString(); entry.Prefab = prefab;
    }

    // ------------------------------------------------------------------------------------------------ host
    private IEnumerator Bring(EveWorldContext grid, long owner)
    {
        EveEntityLoader body = null; yield return Wait("the player of " + owner, () => (body = Body(null, owner)) != null, 60); if (body == null) yield break;
        Entry(grid, body); PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
            yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        yield return Wait("the body in the world", () => Body(grid, owner) != null, 30);
        Verdict("the player of owner " + owner + " is in the world", Body(grid, owner) != null, receipt.State + " " + receipt.Error);
    }

    private IEnumerator Host()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120);
        Mark("host-lobby"); yield return Wait("the others in the lobby", () => Has("c1-lobby") && Has("late-lobby"), 180); if (!Has("c1-lobby") || !Has("late-lobby")) { Verdict("both others joined", false); yield break; }
        var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60);
        Mark("grid", gridId.ToString());
        string c1Profile = Read("c1-lobby");
        // c1 joins first, so it has the lower owner number.
        var peers = NetworkServer.connections.Values.Where(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)).OrderBy(c => ((PNPeer)c.authenticationData).Owner).ToList();
        if (peers.Count != 2) { Verdict("both others are connected", false, peers.Count.ToString()); yield break; } var c1 = peers[0]; var late = peers[1];
        long c1Owner = ((PNPeer)c1.authenticationData).Owner;
        Manager.SubscribeWorld(c1, grid); yield return Wait("c1's copy", () => Has("c1-ready"), 120);
        yield return Bring(grid, c1Owner); yield return Bring(grid, 0);
        var body = Body(grid, 0); var other = Body(grid, c1Owner); if (body == null || other == null) yield break;

        var session = EveRegistrySession.Context; var controller = PNGridWorldController.Find(grid); var containers = PNContainerService.Of(session); var tools = PNToolWorkService.Of(session); var drops = PNDropService.Of(session);
        var mineKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid); var c1Key = PNContainerService.BagOf(c1Profile, grid);
        PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var c) ? c : null;
        PNItemStack Make(string item, int n = 1) => PNItems.Create(session.Registry, Id(item), n);
        yield return Wait("bags", () => Get(mineKey) != null && Get(c1Key) != null, 60);
        var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(c1Key, Make("test_pickaxe"), 0), new PNItemAdd(c1Key, Make("test_axe"), 1), new PNItemAdd(c1Key, Make("test_pickaxe_hard"), 2), new PNItemAdd(mineKey, Make("test_pickaxe"), 0)));
        Verdict("the tools are in both bags", given.Ok, given.Refusal); if (!given.Ok) yield break;

        PNPlaceableDefinition Def(string name) => session.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id(name));
        PNPlacedObject Put(string name, int x, int z) { if (!controller.Placements.TryPlace(Def(name), x, z, 0, null, out var placed, out var why)) throw new InvalidOperationException(name + " at " + x + "," + z + ": " + why); return placed; }
        yield return Seconds(1f);
        var at = other.transform.position - controller.Host.transform.position; float s = controller.Data.CellSize; int px = Mathf.FloorToInt(at.x / s), pz = Mathf.FloorToInt(at.z / s);
        var table = Put("placeable_test_table", px + 3, pz); var chest = Put("placeable_chest", px - 5, pz); var ore = Put("placeable_test_ore", px - 5, pz + 3);
        var chestKey = PNItemUseService.ChestKeyOf(chest, grid); containers.OpenIn(chestKey, grid); containers.World.Apply(new PNItemTransaction(new PNItemAdd(chestKey, Make("wood", 2), 0)));
        int f = controller.Data.GroundFactor; soilX = px / f; soilZ = pz / f - 1; ushort Ink(string name) => (ushort)controller.Data.Palette.ToList().IndexOf("project_n:" + name);
        bool Lay() => controller.Editor.Submit(new PNGridEditBatch().Add(PNGridEdit.GroundStack(soilX * f, soilZ * f, new[] { PNGroundLayer.Square(Ink("grass")), PNGroundLayer.Square(Ink("test_soil")) }))).Accepted;
        int Soils() => drops.ListOf(grid).All.Where(x => x.Stack.Item == Id("test_soil_block")).Sum(x => x.Stack.Count) + new[] { mineKey, c1Key }.Sum(k => { var bag = Get(k); return Enumerable.Range(0, bag.Count).Where(i => bag[i] != null && bag[i].Item == Id("test_soil_block")).Sum(i => bag[i].Count); });
        Verdict("soil is laid", Lay()); yield return Seconds(.5f);
        Mark("things", table.Id + " " + chest.Id + " " + ore.Id + " " + soilX + " " + soilZ);

        // 1. c1's click on the table
        int shown = PNToolSwingView.Shown; yield return Wait("c1's first hit", () => table.WorkLeft == 10, 60);
        Verdict("the click of the joined player works the table once on the host", table.WorkLeft == 10 && table.WorkHits == 1, table.WorkLeft + " " + table.WorkHits);
        yield return Frames(2); Verdict("the host sees it shake and crack", controller.Looks.IsLoose(table.Id) && controller.Looks.CrackOf(table.Id) == 2, controller.Looks.IsLoose(table.Id) + " " + controller.Looks.CrackOf(table.Id));
        Verdict("the host draws the joined player's swing", PNToolSwingView.Shown > shown, PNToolSwingView.LastItem); yield return Shot("1_table");
        // 2. c1's axe, and its pickaxe on the full chest
        yield return Wait("c1's axe on the chest", () => Has("c1-axe"), 60); Verdict("the joined player's axe does nothing to the chest", chest.WorkLeft == 20 && tools.LastRefusal == PNRefusalCodes.NeedsTool, tools.LastRefusal); Mark("axe-seen");
        int sprang = PNToolSwingView.Bounced; yield return Wait("c1's pickaxe on the chest", () => Has("c1-full"), 60);
        Verdict("nor its pickaxe while the chest is full, and the host sees it spring back", chest.WorkLeft == 20 && tools.LastRefusal == PNRefusalCodes.HoldsItems && PNToolSwingView.Bounced > sprang, tools.LastRefusal);
        // 3. c1 hits the ore; only then does the late machine get the world
        Mark("full-seen"); yield return Wait("c1 on the ore", () => ore.WorkLeft == 20, 60); yield return Wait("c1 on the soil", () => Half(controller) != 255, 30); yield return Frames(2); Verdict("the host sees the joined player crack the soil", Half(controller) < 255 && controller.GroundCracks.Drawn == 1 && controller.GroundCracks.Struck == 1, Half(controller) + " " + controller.GroundCracks.Drawn); float hit = Time.realtimeSinceStartup;
        Manager.SubscribeWorld(late, grid); yield return Wait("the late machine", () => Has("late-seen"), 60);
        Verdict("the late machine looked while the ore was still half worked", ore.WorkLeft == 20, ore.WorkLeft + " after " + (Time.realtimeSinceStartup - hit).ToString("F1") + " s");
        Mark("ore-again"); yield return Wait("the ore is gone", () => controller.Placements.Get(ore.Id) == null, 60); Verdict("the joined player breaks the ore", controller.Placements.Get(ore.Id) == null);
        yield return Wait("the late machine saw it", () => Has("late-watched"), 60);
        yield return Wait("c1 dug", () => Has("c1-dug") && Has("late-dug"), 60); Verdict("the joined player dug one layer, its soil came back once", Layers(controller) == 1 && Soils() == 1 && tools.Dug == 1 && tools.LastRefusal == PNRefusalCodes.GroundLast, Layers(controller) + " layers, soil " + Soils() + ", " + tools.LastRefusal);
        Mark("ground-host", string.Join(" ", Enumerable.Range(0, controller.Data.ChunkCount).Select(i => PNGridChunkCopy.Checksum(controller.Data, i))));

        // 4. both players hit one table at once, and the late player stands there too
        yield return Bring(grid, ((PNPeer)late.authenticationData).Owner); yield return Seconds(2f);
        Hands(); yield return Take(Key.Digit1); Verdict("the host's player holds the pickaxe", Holds(body, "test_pickaxe"));
        controller.Placements.Remove(table.Id); yield return Seconds(.5f);
        int Tables() => drops.ListOf(grid).All.Where(x => x.Stack.Item == Id("test_table")).Sum(x => x.Stack.Count) + new[] { mineKey, c1Key }.Sum(k => { var bag = Get(k); return Enumerable.Range(0, bag.Count).Where(i => bag[i] != null && bag[i].Item == Id("test_table")).Sum(i => bag[i].Count); });
        int both = 0;
        for (int round = 0; round < Rounds; round++)
        {
            var shared = Put("placeable_test_table", px + 3, pz); int before = Tables(), rolled = drops.Rolled; Mark("race" + round, shared.Id.ToString());
            yield return Point(controller, shared); yield return Wait("c1 aims", () => Has("c1-aims" + round), 30);
            int worked = tools.Worked; Mark("go" + round); Button(true); float first = 0;
            yield return Wait("the table breaks", () => { if (first == 0 && shared.WorkLeft == 10) first = Time.time; return controller.Placements.Get(shared.Id) == null; }, 10);
            // One player needs 0.35 s between two hits: a shorter gap is two players.
            float gap = first == 0 ? 0 : Time.time - first; if (gap < .3f) both++; yield return Seconds(.6f); Button(false); yield return Seconds(.5f);
            Verdict("round " + round + ": two players, one table, one loot", controller.Placements.Get(shared.Id) == null && Tables() == before + 1 && drops.Rolled == rolled + 1 && tools.Worked == worked + 2,
                "tables " + before + " -> " + Tables() + ", rolled " + (drops.Rolled - rolled) + ", hits that worked " + (tools.Worked - worked) + ", " + gap.ToString("F2") + " s between them");
            Mark("over" + round); yield return Wait("c1 done", () => Has("c1-done" + round), 30);
        }
        Verdict("in some rounds the two hits came from the two players", both > 0, both + " of " + Rounds);
        // 5. both dig one cell at once
        int shared2 = 0;
        for (int round = 0; round < GroundRounds; round++)
        {
            Lay(); yield return Seconds(.8f); int before = Soils(), worked = tools.Worked, dug = tools.Dug; yield return PointGround(controller); Mark("dig" + round); yield return Wait("c1 aims", () => Has("c1-dig-aims" + round), 30);
            Mark("dig-go" + round); Button(true); float first = 0; yield return Wait("the soil goes", () => { if (first == 0 && Half(controller) != 255) first = Time.time; return Layers(controller) == 1; }, 10); float gap = first == 0 ? 0 : Time.time - first; if (gap < .3f) shared2++;
            yield return Seconds(.8f); Button(false); yield return Seconds(.4f);
            Verdict("dig " + round + ": two players, one layer, one loot", Layers(controller) == 1 && Soils() == before + 1 && tools.Dug == dug + 1, "soil " + before + " -> " + Soils() + ", dug " + (tools.Dug - dug) + ", worked " + (tools.Worked - worked) + ", " + gap.ToString("F2") + " s between"); Mark("dig-over" + round); yield return Wait("c1 done", () => Has("c1-dig-done" + round), 30);
        }
        Verdict("in some digs the two hits came from the two players", shared2 > 0, shared2 + " of " + GroundRounds);
        // 6. TW5: one flower, two hands
        foreach (var o in controller.Placements.All.ToList()) controller.Placements.Remove(o.Id); yield return Seconds(1f);
        int mineWon = 0, theirs = 0, lost = 0;
        for (int round = 0; round < PickRounds; round++)
        {
            var between = (body.transform.position + other.transform.position) * .5f - controller.Host.transform.position; PNPlacedObject flower = null; string flowerWhy = null;
            if (!controller.Placements.TryPlaceSmall(Def("placeable_test_flower"), PNPlacementFine.Ticks(between.x), PNPlacementFine.Ticks(between.z), 0, out flower, out flowerWhy)) { Verdict("a flower", false, flowerWhy); yield break; }
            int hostHad = Flowers(Get(mineKey)), c1Had = Flowers(Get(c1Key)), rolled = drops.Rolled, picked = tools.PickedUp, ground = drops.ListOf(grid).All.Count(x => x.Stack.Item == Id("test_flower"));
            Mark("pick" + round, flower.Id.ToString()); yield return Wait("c1 sees the flower", () => Has("c1-sees" + round), 30); bool offered = Offered(body, flower.Id) != null;
            Mark("pick-go" + round); bool first = round % 2 == 0; if (!first) yield return Wait("the other hand", () => controller.Placements.Get(flower.Id) == null, 5);
            else yield return Seconds(.02f * round); bool asked = scan.UseSelected(Game); yield return Wait("c1 asked", () => Has("c1-asked" + round), 30); yield return Seconds(.8f);
            int h = Flowers(Get(mineKey)) - hostHad, c = Flowers(Get(c1Key)) - c1Had; if (h == 1) mineWon++; if (c == 1) theirs++;
            bool one = offered && h + c == 1 && drops.Rolled == rolled + 1 && tools.PickedUp == picked + 1 && controller.Placements.Get(flower.Id) == null && drops.ListOf(grid).All.Count(x => x.Stack.Item == Id("test_flower")) == ground; if (!one) lost++;
            Verdict("pick " + round + ": two hands, one flower, one person has it", one, "host +" + h + ", c1 +" + c + ", offered " + offered + ", asked " + asked); Mark("pick-over" + round); yield return Wait("c1 done", () => Has("c1-picked" + round), 30);
        }
        Verdict("sometimes one was quicker, sometimes the other", mineWon > 0 && theirs > 0, "host " + mineWon + ", c1 " + theirs);
        // the joined player picks a bush, every machine sees it bare
        at = other.transform.position - controller.Host.transform.position; px = Mathf.FloorToInt(at.x / s); pz = Mathf.FloorToInt(at.z / s); var bush = Put("placeable_test_berry_bush", px + 2, pz); yield return Seconds(.8f); Mark("bush", bush.Id + " " + (px + 2) + " " + pz);
        yield return Wait("the bush is picked", () => controller.Placements.Get(bush.Id) == null, 30); yield return Seconds(.5f); int berries = Enumerable.Range(0, Get(c1Key).Count).Where(i => Get(c1Key)[i] != null && Get(c1Key)[i].Item == Id("test_berry")).Sum(i => Get(c1Key)[i].Count);
        Verdict("the joined player picks the berries into its own bag, the bush is bare", berries >= 2 && berries <= 3 && controller.Placements.At(px + 2, pz)?.Definition.Id == Id("placeable_test_bare_bush"), berries + " berries, " + controller.Placements.At(px + 2, pz)?.Definition.Id);
        yield return Wait("the others finish", () => Has("c1-finished") && Has("late-finished"), 60); Mark("host-done"); yield return Seconds(1f);
    }

    // ------------------------------------------------------------------------------------------------ the others
    private EveWorldContext Copy() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
    private PNGridWorldController Grid() { var world = Copy(); return world == null ? null : PNGridWorldController.Find(world); }
    private string Views() => string.Join(", ", EveRegistrySession.Context.Entities.Snapshot(Copy()).Where(x => x.GetComponent<PNPlayerSkill>() != null).Select(x => { var k = x.GetComponent<PNPlayerSkill>(); return "owner " + x.LoadContext.Identity.OwnerId + " views " + k.ActionViewsStarted + " late " + k.ViewedLate + " dropped " + k.ActionViewFactsDropped + " watched " + k.CanUseObservedActionPresentation + " knows " + k.CanPresentObservedAction(PNToolIds.Skill.ToString(), "project_n:tool_swing_action"); }))
        + "; prepared " + Manager.ActionPreparedBindings + " applied " + Manager.ActionAppliedSequence;
    private int ViewsOf(long owner) => Body(Copy(), owner)?.GetComponent<PNPlayerSkill>().ActionViewsStarted ?? -1;
    private IEnumerator Join()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        yield return Wait("the turn to join", () => Has(role == "late" ? "c1-lobby" : "host-lobby"), 240); PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
        bool In() => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady;
        yield return Wait("lobby", In, 120); Verdict("in the lobby", In()); Mark(role + "-lobby", PNPlayerProfileService.PlayerId);
        yield return Wait("grid", () => Has("grid"), 120); gridId = Guid.Parse(Read("grid"));
        yield return Wait("the world's copy", () => Manager.ClientWorldReady(gridId), 240); Verdict("the world's copy is ready", Manager.ClientWorldReady(gridId));
        Entry(Copy(), Body(null, EveRegistrySession.Context.LocalOwnerId ?? -1)); Mark(role + "-ready");
    }

    private IEnumerator Client()
    {
        yield return Join(); long owner = EveRegistrySession.Context.LocalOwnerId ?? -1;
        yield return Wait("things", () => Has("things"), 120); var ids = Read("things").Split(' ').Select(int.Parse).ToArray(); Soil(Read("things"));
        yield return Wait("own body", () => Body(Copy(), owner) != null && Grid()?.Placements.Get(ids[2]) != null, 60); var controller = Grid(); var body = Body(Copy(), owner); var placements = controller.Placements;
        yield return Seconds(2.5f); Hands(); var ui = FindAnyObjectByType<PNUiRuntime>(); var looks = controller.Looks;

        // 1. the table
        yield return Take(Key.Digit1); yield return Wait("the pickaxe in the hand", () => Holds(body, "test_pickaxe"), 10); Verdict("the pickaxe is in the hand", Holds(body, "test_pickaxe"));
        var table = placements.Get(ids[0]); yield return Point(controller, table);
        Verdict("the table is outlined white", looks.Outlined == table.Id && ui.Bag.ToolAim.Unfit == null, looks.Outlined + " of " + table.Id + " " + ui.Bag.ToolAim.Unfit);
        int shown = PNToolSwingView.Shown; float pressed = Time.realtimeSinceStartup; yield return Click(); bool drawn = PNToolSwingView.Shown == shown + 1;
        yield return Wait("the hit", () => table.WorkHits == 1, 5); float seen = Time.realtimeSinceStartup - pressed;
        Verdict("its own swing is drawn at once; the table's crack and shake come with the host's word", drawn && looks.CrackOf(table.Id) == 2 && looks.IsLoose(table.Id), "drawn " + drawn + ", crack " + looks.CrackOf(table.Id) + ", loose " + looks.IsLoose(table.Id) + ", " + seen.ToString("F2") + " s after the press"); yield return Shot("1_table"); yield return Seconds(1f);
        Verdict("one click, one swing", PNToolSwingView.Shown == shown + 1 && table.WorkHits == 1, (PNToolSwingView.Shown - shown) + " " + table.WorkHits);

        // 2. the wrong tool, and a full chest
        var chest = placements.Get(ids[1]); yield return Take(Key.Digit2); yield return Point(controller, chest); Verdict("the chest is framed red for the axe", ui.Bag.ToolAim.Framed && ui.Bag.ToolAim.Unfit == PNRefusalCodes.NeedsTool, ui.Bag.ToolAim.Unfit);
        int sprang = PNToolSwingView.Bounced; yield return Click(); yield return Wait("the reason", () => ui.Bag.ReasonShown == PNRefusalCodes.NeedsTool, 3);
        string named = PNLocalization.ContentText("project_n:pickaxe", "work_type", "name", "?"); var words = FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude).SelectMany(d => d.rootVisualElement.Query<Label>().ToList()).Select(l => l.text).FirstOrDefault(t => t != null && t.Contains(named));
        Verdict("the axe springs back here and the reason names the tool", PNToolSwingView.Bounced == sprang + 1 && words != null, (PNToolSwingView.Bounced - sprang) + " " + words); yield return Shot("2_axe"); yield return Seconds(.8f); Mark("c1-axe"); yield return Wait("host", () => Has("axe-seen"), 30);
        yield return Take(Key.Digit1); yield return Click(); yield return Wait("the reason", () => ui.Bag.ReasonShown == PNRefusalCodes.HoldsItems, 3);
        Verdict("the full chest's reason reaches this machine", ui.Bag.ReasonShown == PNRefusalCodes.HoldsItems && chest.WorkHits == 0, ui.Bag.ReasonShown); yield return Seconds(.8f); Mark("c1-full"); yield return Wait("host", () => Has("full-seen"), 30);

        // 3. the ore, before and after the late machine comes
        var ore = placements.Get(ids[2]); yield return Take(Key.Digit3); yield return Point(controller, ore); yield return Click(); yield return Wait("the ore", () => ore.WorkHits == 1, 5); Verdict("the ore shows its cracks on a card", looks.CrackOf(ore.Id) == 2 && looks.CardCount == 1, looks.CrackOf(ore.Id) + " " + looks.CardCount);
        yield return Take(Key.Digit1); yield return PointGround(controller); Verdict("the soil is framed white here", ui.Bag.ToolAim.Framed && ui.Bag.ToolAim.Unfit == null, ui.Bag.ToolAim.Framed + " " + ui.Bag.ToolAim.Unfit); pressed = Time.realtimeSinceStartup; yield return Click(); yield return Wait("the soil", () => Half(controller) != 255, 5);
        yield return Frames(2); Verdict("its cracks and shake come with the host's word", Half(controller) == 127 && controller.GroundCracks.Drawn == 1 && controller.GroundCracks.Struck == 1, Half(controller) + " " + controller.GroundCracks.Drawn + ", " + (Time.realtimeSinceStartup - pressed).ToString("F2") + " s"); yield return Shot("3_soil"); yield return Take(Key.Digit3); yield return Point(controller, ore);
        yield return Wait("go on", () => Has("ore-again"), 60); yield return Click(); yield return Wait("the ore is gone", () => placements.Get(ids[2]) == null, 5); Verdict("the ore and its card are gone", placements.Get(ids[2]) == null && looks.CardCount == 0, looks.CardCount.ToString());

        yield return Take(Key.Digit1); yield return PointGround(controller); for (int i = 0; i < 3 && Layers(controller) == 2; i++) { yield return Click(); yield return Seconds(.9f); }
        Verdict("the soil is gone here, and its cracks", Layers(controller) == 1 && Half(controller) == 255 && controller.GroundCracks.Drawn == 0, Layers(controller) + " " + Half(controller));
        yield return Wait("red", () => ui.Bag.ToolAim.Unfit == PNRefusalCodes.GroundLast, 2); yield return Click(); yield return Wait("the reason", () => ui.Bag.ReasonShown == PNRefusalCodes.GroundLast, 3); Verdict("the last layer is red and says why", ui.Bag.ToolAim.Unfit == PNRefusalCodes.GroundLast && ui.Bag.ReasonShown == PNRefusalCodes.GroundLast, ui.Bag.ToolAim.Unfit + " " + ui.Bag.ReasonShown); yield return Shot("4_last"); yield return Seconds(.5f); Mark("c1-dug");
        yield return Wait("the host's ground", () => Has("ground-host"), 60); bool Same() => string.Join(" ", Enumerable.Range(0, controller.Data.ChunkCount).Select(i => PNGridChunkCopy.Checksum(controller.Data, i))) == Read("ground-host"); yield return Wait("the same ground", Same, 5); Verdict("the ground here is the host's, cell for cell", Same());

        // 4. both at one table
        for (int round = 0; round < Rounds; round++)
        {
            yield return Wait("race " + round, () => Has("race" + round), 60); int id = int.Parse(Read("race" + round)); yield return Wait("the table", () => placements.Get(id) != null, 10);
            yield return Point(controller, placements.Get(id)); Mark("c1-aims" + round); yield return Wait("go", () => Has("go" + round), 30);
            Button(true); yield return Wait("over", () => Has("over" + round), 30); Button(false); bool gone = placements.Get(id) == null; yield return Seconds(.4f); if (!gone) Verdict("round " + round + ": the table is gone here too", false); Mark("c1-done" + round);
        }
        for (int round = 0; round < GroundRounds; round++)
        {
            yield return Wait("dig " + round, () => Has("dig" + round), 60); yield return Wait("the soil", () => Layers(controller) == 2, 10); yield return PointGround(controller); Mark("c1-dig-aims" + round); yield return Wait("go", () => Has("dig-go" + round), 30);
            Button(true); yield return Wait("over", () => Has("dig-over" + round), 30); Button(false); yield return Wait("gone here", () => Layers(controller) == 1, 5); if (Layers(controller) != 1) Verdict("dig " + round + ": the soil is gone here too", false); Mark("c1-dig-done" + round);
        }
        var hand = PNContainerService.Of(EveRegistrySession.Context); var ownBag = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, Copy());
        for (int round = 0; round < PickRounds; round++)
        {
            yield return Wait("pick " + round, () => Has("pick" + round), 60); int id = int.Parse(Read("pick" + round)); yield return Wait("the flower is offered", () => Offered(body, id) != null, 10); bool offered = Offered(body, id) != null; Mark("c1-sees" + round); yield return Wait("go", () => Has("pick-go" + round), 30);
            bool asked = offered && scan.UseSelected(Game); if (asked) scan.UseSelected(Game); Mark("c1-asked" + round); yield return Wait("over", () => Has("pick-over" + round), 30); yield return Wait("gone here", () => placements.Get(id) == null, 5);
            if (!offered || !asked || placements.Get(id) != null || Offered(body, id) != null) Verdict("pick " + round + ": offered, asked for, gone here too", false, offered + " " + asked + " " + (placements.Get(id) != null)); Mark("c1-picked" + round);
        }
        yield return Wait("the bush", () => Has("bush"), 30); var bushAt = Read("bush").Split(' ').Select(int.Parse).ToArray(); yield return Wait("the bush is offered", () => Offered(body, bushAt[0]) != null, 10); float askedAt = Time.realtimeSinceStartup; bool took = scan.UseSelected(Game);
        yield return Wait("bare", () => placements.At(bushAt[1], bushAt[2])?.Definition.Id == Id("placeable_test_bare_bush"), 5); float bareAfter = Time.realtimeSinceStartup - askedAt; yield return Wait("berries", () => hand.Find(ownBag)?.Filled().Any() == true && Enumerable.Range(0, hand.Find(ownBag).Count).Any(i => hand.Find(ownBag)[i]?.Item == Id("test_berry")), 5);
        Verdict("the bush is bare here and the berries are in this player's bag", took && placements.At(bushAt[1], bushAt[2])?.Definition.Id == Id("placeable_test_bare_bush") && Enumerable.Range(0, hand.Find(ownBag).Count).Any(i => hand.Find(ownBag)[i]?.Item == Id("test_berry")) && Offered(body, bushAt[0]) == null, bareAfter.ToString("F2") + " s after asking, offered " + scan.Entries.Count); yield return Shot("6_bare_bush");
        yield return Seconds(1f); Verdict("the host's swings were drawn here", ViewsOf(0) >= Rounds, Views()); Mark("c1-finished"); yield return Wait("host done", () => Has("host-done"), 60);
    }

    // Gets the world only after the hits: the state is there, nothing shakes; then it watches the joined player break the ore.
    private IEnumerator Late()
    {
        yield return Join(); var ids = Read("things").Split(' ').Select(int.Parse).ToArray(); Soil(Read("things")); int oreId = ids[2];
        yield return Wait("the ore here", () => Grid()?.Placements.Get(oreId) != null, 30); var controller = Grid(); var ore = controller.Placements.Get(oreId); yield return Frames(2);
        Verdict("the late machine sees the ore's cracks and no shake", controller.Looks.CrackOf(oreId) == 2 && !controller.Looks.IsLoose(oreId) && ore.WorkHits == 1 && controller.Looks.CardCount == 1, controller.Looks.CrackOf(oreId) + " " + controller.Looks.IsLoose(oreId) + " " + ore.WorkHits);
        yield return Wait("the soil's cracks", () => controller.GroundCracks.Drawn == 1, 3); Verdict("and the half dug soil, also without a shake", Half(controller) == 127 && controller.GroundCracks.Drawn == 1 && controller.GroundCracks.Struck == 0, Half(controller) + " " + controller.GroundCracks.Drawn + " " + controller.GroundCracks.Struck);
        yield return Wait("the players here", () => EveRegistrySession.Context.Entities.Snapshot(Copy()).Count(x => x.IsReady && PNEntityRoles.IsPlayer(x)) >= 2, 10); Say("players in the copy " + EveRegistrySession.Context.Entities.Snapshot(Copy()).Count(x => x.IsReady && PNEntityRoles.IsPlayer(x)));
        int shown = PNToolSwingView.Shown; Mark("late-seen"); yield return Wait("the ore is gone", () => controller.Placements.Get(oreId) == null, 30);
        // A watched body is drawn a little behind the stream, so its swing may come after the word that the ore is gone.
        yield return Wait("the swing", () => PNToolSwingView.Shown > shown, 2);
        Verdict("it sees the ore go and the swing that did it, with the right tool", controller.Placements.Get(oreId) == null && PNToolSwingView.Shown > shown && PNToolSwingView.LastItem == "project_n:test_pickaxe_hard", PNToolSwingView.LastItem + "; " + Views()); Mark("late-watched");
        yield return Wait("the soil is gone", () => Layers(controller) == 1 && controller.GroundCracks.Drawn == 0, 40); Verdict("the soil goes here too", Layers(controller) == 1 && controller.GroundCracks.Drawn == 0, Layers(controller) + " " + controller.GroundCracks.Drawn); Mark("late-dug");
        // the races: a table worked by two players shakes here as well
        int races = 0, before = PNToolSwingView.Shown; for (int round = 0; round < Rounds; round++) { yield return Wait("race " + round, () => Has("race" + round), 90); int id = int.Parse(Read("race" + round)); yield return Wait("over " + round, () => Has("over" + round), 60); if (controller.Placements.Get(id) == null) races++; }
        yield return Seconds(1f); Verdict("every shared table is gone here", races == Rounds, races.ToString()); Verdict("both players' swings were drawn here in the races", PNToolSwingView.Shown - before >= Rounds * 2 && PNToolSwingView.LastItem == "project_n:test_pickaxe", (PNToolSwingView.Shown - before) + " " + PNToolSwingView.LastItem + "; " + Views());
        yield return Wait("the bush", () => Has("bush"), 120); var bushAt = Read("bush").Split(' ').Select(int.Parse).ToArray(); yield return Wait("bare", () => controller.Placements.At(bushAt[1], bushAt[2])?.Definition.Id == Id("placeable_test_bare_bush"), 30);
        Verdict("the picked bush is bare here, and no flower is left", controller.Placements.At(bushAt[1], bushAt[2])?.Definition.Id == Id("placeable_test_bare_bush") && controller.Placements.Count == 1, controller.Placements.Count + " things"); Mark("late-finished"); yield return Wait("host done", () => Has("host-done"), 60);
    }
}
#endif
