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

// EN: The sandbox body and its hand buttons between real Player processes (Docs/SandboxControlsPlan.md, SC2a). Active only with `--pn-hand-coop=<folder> --pn-hand-role=<host|c1|late> --pn-auto-start=hall
//     --pn-content-test` in a Development build (runner `.utmp/Items/RunHandCoop.ps1`; add `--pn-sim-latency=120` for a slow line). Every press is a simulated mouse or keyboard on the machine of c1. The hall's
//     body goes into the flat sandbox world and comes back; in between: five buttons, swapping while a strike runs (finished and cut), a button held through a swap, an item that is gone, digging at 100 and 200%
//     attack speed, a machine that comes late, death.
// VI: Kiểm thân sandbox và các nút tay cầm giữa các bản game thật: vào sandbox rồi về, năm nút, đổi món giữa nhát chém, giữ nút khi đổi, hết món, tốc độ đào, người vào muộn, chết.
public sealed class PNHandControlsCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-hand-coop=";
    protected override string RoleArg => "--pn-hand-role=";
    protected override IEnumerator Script(string role) => role == "host" ? Host() : role == "late" ? Late() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-hand-coop=") != null) Listen(); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-hand-coop=") != null) Make<PNHandControlsCoopChecks>(); }

    // ------------------------------------------------------------------------------------------------ host
    private IEnumerator Host()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120);
        Mark("host-lobby"); yield return Wait("the others in the lobby", () => Has("c1-lobby") && Has("late-lobby"), 180); if (!Has("c1-lobby") || !Has("late-lobby")) { Verdict("both others joined", false); yield break; }
        var home = Manager.Worlds.DefaultWorld; var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60); Mark("grid", gridId.ToString());
        var peers = NetworkServer.connections.Values.Where(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)).OrderBy(c => ((PNPeer)c.authenticationData).Owner).ToList();
        if (peers.Count != 2) { Verdict("both others are connected", false, peers.Count.ToString()); yield break; } var late = peers[1]; long c1 = ((PNPeer)peers[0].authenticationData).Owner, lateOwner = ((PNPeer)late.authenticationData).Owner;
        var before = Body(home, c1); RememberAbilities(before); Verdict("in the lobby the joined player has a roguelite body", before != null && before.GetComponent<PNPlayerSkill>() is PNRogueliteSkill, before?.GetComponent<PNPlayerSkill>()?.GetType().Name); var character = before.LoadContext.Identity.CharacterId;
        Manager.SubscribeWorld(peers[0], grid); yield return Wait("c1's copy", () => Has("c1-ready"), 120);
        PNWorldTransferReceipt receipt = null; yield return Bring(grid, c1, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r);
        var body = Body(grid, c1); var hand = body == null ? null : body.GetComponent<PNSandboxSkill>();
        Verdict("in the sandbox it has the sandbox body, still the same character", hand != null && body.GetComponent<PNFactoryEntity>().Entity == PNHeldItemIds.PlayerRole.ToString() && body.LoadContext.Identity.CharacterId == character && hand.Slots.Count == 5 && Working(hand) == "", receipt?.State + " " + receipt?.Error + " " + body?.GetComponent<PNFactoryEntity>().Entity + " " + body?.LoadContext.Identity.CharacterId + " " + State(hand)); if (hand == null) yield break;
        Verdict("the character's Abilities did not come along into the sandbox", OwnAbilities(body).StartsWith("0 of ") && OwnAbilities(body) != "0 of 0", OwnAbilities(body));

        var session = EveRegistrySession.Context; var controller = PNGridWorldController.Find(grid); var containers = PNContainerService.Of(session); var bagKey = PNContainerService.BagOf(Read("c1-lobby"), grid);
        PNItemStack Make(string item) => PNItems.Create(session.Registry, Id(item), 1); yield return Wait("bag", () => containers.World.TryGet(bagKey, out _), 60);
        var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, Make("practice_blade"), 0), new PNItemAdd(bagKey, Make("test_five_blade"), 1), new PNItemAdd(bagKey, Make("test_pickaxe"), 2))); Verdict("the items are in the bag", given.Ok, given.Refusal);
        // deep ground to dig, in front of the player
        int factor = controller.Data.GroundFactor; var at = body.transform.position - controller.Host.transform.position; int gx = Mathf.FloorToInt(at.x / controller.Data.CellSize) / factor, gz = Mathf.FloorToInt(at.z / controller.Data.CellSize) / factor - 1;
        ushort Ink(string name) => (ushort)controller.Data.Palette.ToList().IndexOf("project_n:" + name); var stack = new[] { PNGroundLayer.Square(Ink("grass")) }.Concat(Enumerable.Repeat(PNGroundLayer.Square(Ink("test_soil")), 3)).ToArray();
        bool Lay() => controller.Editor.Submit(new PNGridEditBatch().Add(PNGridEdit.GroundStack(gx * factor, gz * factor, stack))).Accepted; Lay();
        yield return Wait("the blade", () => hand.Hold?.Item == Id("practice_blade"), 10); Verdict("the first thing in the bag is in the hand", hand.Entered == 1 && hand.Exited == 0 && Working(hand) == "hand_1", State(hand)); Mark("given", gx + " " + gz);

        // 1. strikes of c1
        int strikes = PNHeldStrikeBehavior.Strikes, slashes = PNHeldSlashLook.Drawn; yield return Wait("c1 struck", () => Has("c1-struck"), 60); yield return Seconds(.6f); Verdict("the host draws the three slashes of the joined player", PNHeldSlashLook.Drawn == slashes + 3, (PNHeldSlashLook.Drawn - slashes).ToString()); Verdict("three presses of the joined player are three strikes", PNHeldStrikeBehavior.Strikes == strikes + 3, (PNHeldStrikeBehavior.Strikes - strikes).ToString());
        // 2. swapping while the strike runs
        int entered = hand.Entered, exited = hand.Exited; var stat = body.GetComponent<PNStat>(); double power = stat.Evaluate(PNContentModule.AttackPower); bool mixed = false, waited = false; strikes = PNHeldStrikeBehavior.Strikes; Mark("swap-1");
        yield return Wait("the five blade", () => { if (hand.CurrentInvocation != null && hand.Hold?.Item == Id("practice_blade")) { waited |= hand.SwapPending; mixed |= stat.Evaluate(PNContentModule.AttackPower) != power; } return hand.Hold?.Item == Id("test_five_blade"); }, 20);
        Verdict("the strike that ran was finished with its own numbers, then the other item was in the hand", PNHeldStrikeBehavior.Strikes == strikes + 1 && waited && !mixed && hand.Entered == entered + 1 && hand.Exited == exited + 1 && hand.LastExit == PNHeldExit.Switched && stat.Evaluate(PNContentModule.AttackPower) > power, "waited " + waited + " mixed " + mixed + " " + State(hand));
        Verdict("it gives all five buttons work", Working(hand) == "hand_1,hand_2,hand_3,hand_4,test_hand_5", Working(hand));
        // 3. five buttons
        strikes = PNHeldStrikeBehavior.Strikes; Mark("five"); yield return Wait("c1 pressed five", () => Has("c1-five"), 60); yield return Seconds(1.5f); Verdict("each of the five buttons strikes once", PNHeldStrikeBehavior.Strikes == strikes + 5, (PNHeldStrikeBehavior.Strikes - strikes).ToString());
        // 4. a slow strike that is cut by the swap
        entered = hand.Entered; exited = hand.Exited; strikes = PNHeldStrikeBehavior.Strikes; float began = 0, ended = 0; Mark("swap-2");
        yield return Wait("back to the blade", () => { if (began == 0 && PNHeldStrikeBehavior.Strikes > strikes) began = Time.time; return hand.Hold?.Item == Id("practice_blade"); }, 20); ended = Time.time;
        Verdict("a moveset that cuts is left before its strike of 1.2 s is over", began > 0 && ended - began < 1f && hand.CurrentInvocation == null && hand.Entered == entered + 1 && hand.Exited == exited + 1, (ended - began).ToString("F2") + " s " + State(hand));
        // 5. the button held through a swap
        Mark("hold"); yield return Wait("c1 swapped while holding", () => Has("c1-held"), 60); yield return Seconds(1f); strikes = PNHeldStrikeBehavior.Strikes; yield return Seconds(1.2f); int after = PNHeldStrikeBehavior.Strikes;
        Verdict("the button still down after a swap starts nothing with the new item", after == strikes && hand.Hold?.Item == Id("test_five_blade"), (after - strikes) + " " + State(hand)); Mark("let-go"); yield return Wait("c1 pressed again", () => Has("c1-again"), 30); yield return Seconds(.5f); Verdict("a new press does", PNHeldStrikeBehavior.Strikes == after + 1, (PNHeldStrikeBehavior.Strikes - after).ToString());
        yield return Seconds(1.2f);
        // 6. the item is gone from the hand
        exited = hand.Exited; containers.World.Apply(new PNItemTransaction(new PNItemRemove(bagKey, 1, 1, Id("test_five_blade")))); yield return Wait("empty", () => hand.Hold == null, 5); Verdict("an item taken out of the bag leaves the hand", hand.Hold == null && hand.Exited == exited + 1 && hand.LastExit == PNHeldExit.Gone && Working(hand) == "", State(hand)); Mark("gone");
        // 7. digging at two speeds
        yield return Wait("c1 has the pickaxe", () => hand.Hold?.Item == Id("test_pickaxe"), 30); Verdict("the pickaxe is in the hand", Working(hand) == "hand_1", State(hand)); var source = EveId.Parse("test:dig_speed"); double normal = stat.Evaluate(PNContentIds.AttackSpeed); var tools = PNToolWorkService.Of(session);
        foreach (int percent in new[] { 100, 200 })
        {
            stat.SetSource(source, new[] { new EveStatModifier(PNContentIds.AttackSpeed, percent - normal, 0) }); Lay(); yield return Seconds(.8f); int swings = PNHeldToolBehavior.Swings, dug = tools.Dug, worked = tools.Worked, refused = tools.Refused, blind = 0, seen = swings; Mark("dig-" + percent); yield return Wait("the first swing", () => PNHeldToolBehavior.Swings > swings, 20); float from = Time.time; int first = PNHeldToolBehavior.Swings;
            yield return Wait("three layers", () => { if (PNHeldToolBehavior.Swings != seen) { seen = PNHeldToolBehavior.Swings; if (PNHeldToolBehavior.LastTarget.Kind == PNToolTargetKind.None) blind++; } return tools.Dug >= dug + 3; }, 15); float took = Time.time - from; yield return Wait("c1 let go", () => Has("c1-dug-" + percent), 20); yield return Seconds(.6f);
            Verdict("digging at " + percent + "% attack speed: every swing counts", tools.Dug == dug + 3 && tools.Worked == worked + 6 && blind == 0, "three layers in " + took.ToString("F2") + " s, " + (PNHeldToolBehavior.Swings - swings) + " swings, " + (Math.Max(0, PNHeldToolBehavior.Swings - first) / Math.Max(.01f, took)).ToString("F1") + " swings a second; worked " + (tools.Worked - worked) + ", refused " + (tools.Refused - refused) + ", without a target " + blind);
        }
        stat.RemoveSource(source);
        // 8. a machine that comes late, with something in the hand of c1
        Manager.SubscribeWorld(late, grid); yield return Wait("the late machine", () => Has("late-seen"), 90);
        yield return Bring(grid, lateOwner, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); var third = Body(grid, lateOwner); Verdict("the late player gets a sandbox body too", third != null && third.GetComponent<PNSandboxSkill>() != null, receipt?.State + " " + receipt?.Error); Mark("late-in"); yield return Wait("late's own body", () => Has("late-own"), 60);
        // 9. back to the lobby
        exited = hand.Exited; PNHeldExit reason = default; int outs = 0; hand.HoldChanged += () => { reason = hand.LastExit; outs = hand.Exited; };
        yield return Bring(home, c1, "main", "player", r => receipt = r); var again = Body(home, c1); var rogue = again == null ? null : again.GetComponent<PNPlayerSkill>();
        Verdict("leaving the world puts the item away once and says so", outs == exited + 1 && reason == PNHeldExit.LeftWorld, outs + " of " + (exited + 1) + " " + reason); Verdict("back in the lobby it is a roguelite body with its five skills", receipt?.State == PNWorldTransferState.Completed && rogue is PNRogueliteSkill && again.LoadContext.Identity.CharacterId == character && rogue.Slots.SequenceEqual(PNSkillSlots.Player), receipt?.State + " " + receipt?.Error + " " + rogue?.GetType().Name + " " + again?.GetComponent<PNFactoryEntity>().Entity); Mark("home");
        Verdict("its buttons do the character's own work again", rogue?.Bindings != null && rogue.Bindings.TryGet(PNSkillSlots.Attack, out var own) && own != PNHandButtonIds.EmptyProfile && rogue.Bindings.TryGet(PNSkillSlots.Dash, out _) && !rogue.Bindings.Snapshot().Keys.Any(x => x.Path.Contains("hand_")), rogue?.Bindings == null ? "none" : string.Join(",", rogue.Bindings.Snapshot().Values.Select(x => x.Path)));
        Verdict("and all of the character's Abilities are there again", AllOwn(OwnAbilities(rogue == null ? null : rogue.GetComponent<EveEntityLoader>())), OwnAbilities(rogue == null ? null : rogue.GetComponent<EveEntityLoader>())); yield return Seconds(1f);
        // 10. in once more, then death
        yield return Bring(grid, c1, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); body = Body(grid, c1); hand = body == null ? null : body.GetComponent<PNSandboxSkill>(); yield return Wait("the blade again", () => hand != null && hand.Hold != null, 20); Verdict("in the sandbox again it holds what was selected, a new hold", hand?.Hold != null && hand.Entered == 1, receipt?.State + " " + receipt?.Error + " " + State(hand)); if (hand == null) yield break;
        PNHeldExit died = default; int dead = 0; hand.HoldChanged += () => { died = hand.LastExit; dead = hand.Exited; }; stat = body.GetComponent<PNStat>(); stat.ReceiveDamage(stat.CreateDamage(1000000, false, PNContentIds.True)); yield return Wait("dead", () => stat.IsDead && dead > 0, 10); yield return Seconds(1f);
        Verdict("death puts it away once", stat.IsDead && dead == 1 && died == PNHeldExit.Died, "dead " + stat.IsDead + " " + dead + " " + died + " " + (hand != null ? State(hand) : "")); Mark("dead");
        yield return Wait("the others finish", () => Has("c1-finished") && Has("late-finished"), 60); Mark("host-done"); yield return Seconds(1f);
    }

    // ------------------------------------------------------------------------------------------------ the others
    private IEnumerator Client()
    {
        yield return Join(); long owner = EveRegistrySession.Context.LocalOwnerId ?? -1; EveEntityLoader body = null; PNSandboxSkill hand = null;
        yield return Wait("own body", () => (body = Body(Copy(), owner)) != null && (hand = body.GetComponent<PNSandboxSkill>()) != null, 90); Verdict("its own body here is the sandbox body", hand != null && hand.Slots.Count == 5, State(hand)); if (hand == null) yield break;
        Verdict("it shows none of the character's Abilities", OwnAbilities(body).StartsWith("0 of ") && OwnAbilities(body) != "0 of 0", OwnAbilities(body));
        yield return Wait("given", () => Has("given"), 60); var cell = Read("given").Split(' ').Select(int.Parse).ToArray(); yield return Seconds(2.5f); Hands(); pointer = new Vector2(Screen.width * .7f, Screen.height * .5f); Rat(); yield return Frames(5);
        yield return Wait("the blade", () => hand.Hold?.Item == Id("practice_blade"), 10); Verdict("this machine knows what it holds and which button works", hand.Hold?.Item == Id("practice_blade") && Working(hand) == "hand_1", State(hand));
        // 1. three strikes, drawn here at once
        var remote = body.GetComponent<PNSkillRemoteInput>(); int drawn = 0, slashes = PNHeldSlashLook.Drawn; for (int i = 0; i < 3; i++) { int v = remote.PredictedCount; yield return Press(1); if (remote.PredictedCount == v + 1) drawn++; yield return Seconds(.7f); } Verdict("each press runs here at once", drawn == 3, drawn.ToString()); Verdict("and each is one slash here, not two", PNHeldSlashLook.Drawn == slashes + 3, (PNHeldSlashLook.Drawn - slashes).ToString()); Mark("c1-struck");
        long serial = remote.LastSentKey; yield return Press(2); yield return Press(3); yield return Press(4); yield return Seconds(.3f); Verdict("buttons without work send nothing", remote.LastSentKey == serial, serial + " -> " + remote.LastSentKey);
        // 2. swap in the middle
        yield return Wait("swap", () => Has("swap-1"), 30); yield return Press(1); yield return Seconds(.08f); yield return Slot(2); yield return Wait("the five blade", () => hand.Hold?.Item == Id("test_five_blade"), 5); Verdict("after the swap this machine holds the other item with five buttons", hand.Hold?.Item == Id("test_five_blade") && Working(hand).Split(',').Length == 5, State(hand));
        // 3. all five
        yield return Wait("five", () => Has("five"), 30); yield return Seconds(.3f); int ran = 0; for (int i = 1; i <= 5; i++) { int s = remote.PredictedCount; yield return Press(i); if (remote.PredictedCount == s + 1) ran++; yield return Seconds(1.7f); } Verdict("all five buttons run here at once", ran == 5, ran.ToString()); Mark("c1-five");
        // 4. cut
        yield return Wait("swap back", () => Has("swap-2"), 30); yield return Press(1); yield return Seconds(.25f); yield return Slot(1); yield return Wait("the blade", () => hand.Hold?.Item == Id("practice_blade"), 5); yield return Seconds(.4f); Verdict("the cut strike is gone here too", hand.CurrentInvocation == null && hand.Hold?.Item == Id("practice_blade"), State(hand));
        // 5. held through a swap
        yield return Wait("hold", () => Has("hold"), 30); left = true; Rat(); yield return Seconds(1f); yield return Slot(2); yield return Wait("the five blade", () => hand.Hold?.Item == Id("test_five_blade"), 5); Mark("c1-held"); yield return Wait("let go", () => Has("let-go"), 30); left = false; Rat(); yield return Seconds(.3f); yield return Press(1); Mark("c1-again");
        // 6. gone
        yield return Wait("gone", () => Has("gone"), 30); yield return Wait("empty", () => hand.Hold == null, 5); serial = remote.LastSentKey; yield return Press(1); yield return Seconds(.3f); Verdict("with the item gone nothing is held and no button works here", hand.Hold == null && Working(hand) == "" && remote.LastSentKey == serial, State(hand));
        // 7. digging: the button is held on the ground
        yield return Slot(3); yield return Wait("the pickaxe", () => hand.Hold?.Item == Id("test_pickaxe"), 5); var controller = PNGridWorldController.Find(Copy()); float side = controller.Data.GroundFactor * controller.Data.CellSize; var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
        foreach (int percent in new[] { 100, 200 })
        {
            yield return Wait("dig " + percent, () => Has("dig-" + percent), 40); yield return Wait("the ground", () => controller.Data.LayerCount(cell[0], cell[1]) == 4, 10); pointer = camera.WorldToScreenPoint(controller.Host.transform.position + new Vector3((cell[0] + .5f) * side, 0, (cell[1] + .5f) * side)); Rat(); yield return Seconds(.2f);
            left = true; Rat(); yield return Wait("three layers", () => controller.Data.LayerCount(cell[0], cell[1]) == 1, 15); left = false; Rat(); Verdict("three layers are gone here at " + percent + "%, and this machine knows the speed", controller.Data.LayerCount(cell[0], cell[1]) == 1 && Math.Abs(hand.AttackSpeed - percent) < .01, controller.Data.LayerCount(cell[0], cell[1]) + ", attack speed " + hand.AttackSpeed + ", guessed " + remote.PredictedCount + ", taken back " + remote.RolledBackCount + ", frame " + (Time.smoothDeltaTime * 1000).ToString("F0") + " ms"); Mark("c1-dug-" + percent);
        }
        // 8, 9. strikes while the late machine watches, then home
        yield return Wait("the late machine", () => Has("late-watching"), 90); yield return Press(1); yield return Wait("its swing seen", () => Has("late-swing"), 30); yield return Slot(1); yield return Wait("the blade", () => hand.Hold?.Item == Id("practice_blade"), 5); yield return Seconds(.3f); yield return Press(1); yield return Seconds(1f); yield return Slot(3); yield return Wait("home", () => Has("home"), 120); EveEntityLoader back = null; yield return Wait("own body in the lobby", () => (back = Body(null, owner)) != null && back.GetComponent<PNPlayerSkill>() is PNRogueliteSkill, 30);
        Verdict("in the lobby its own body here has its five skills again", back != null && back.GetComponent<PNPlayerSkill>() is PNRogueliteSkill, back?.GetComponent<PNPlayerSkill>()?.GetType().Name + " " + OwnAbilities(back)); Verdict("and its character's Abilities", AllOwn(OwnAbilities(back))); yield return Seconds(1f);
        yield return Wait("dead", () => Has("dead"), 120); yield return Seconds(1f); Mark("c1-finished"); yield return Wait("host done", () => Has("host-done"), 60);
    }
    private IEnumerator Late()
    {
        yield return Join(); PNPlayerSkill other = null; yield return Wait("the other player here", () => (other = EveRegistrySession.Context.Entities.Snapshot(Copy()).Where(x => x.IsReady && PNEntityRoles.IsPlayer(x)).Select(x => x.GetComponent<PNPlayerSkill>()).FirstOrDefault()) != null, 30);
        Verdict("the late machine sees a sandbox body, and is not told what it holds", other is PNSandboxSkill seen && seen.Hold == null, other?.GetType().Name + " " + State(other as PNSandboxSkill)); int views = PNToolSwingView.Shown; Mark("late-watching");
        yield return Wait("a swing", () => PNToolSwingView.Shown > views, 20); Verdict("the other player's swing reaches this machine", PNToolSwingView.Shown > views && PNToolSwingView.LastItem == "project_n:test_pickaxe", views + " -> " + PNToolSwingView.Shown + " " + PNToolSwingView.LastItem); int slashes = PNHeldSlashLook.Drawn; Mark("late-swing");
        yield return Wait("a slash", () => PNHeldSlashLook.Drawn > slashes, 20); yield return Seconds(1f); Verdict("and so does the slash of its sword, once and at the size of the hit", PNHeldSlashLook.Drawn == slashes + 1 && Mathf.Abs(PNHeldSlashLook.LastReach - 1.7f) < .001f, (PNHeldSlashLook.Drawn - slashes) + " " + PNHeldSlashLook.LastReach); Mark("late-seen");
        yield return Wait("in", () => Has("late-in"), 90); long owner = EveRegistrySession.Context.LocalOwnerId ?? -1; EveEntityLoader body = null; yield return Wait("own body", () => (body = Body(Copy(), owner)) != null, 60); var hand = body == null ? null : body.GetComponent<PNSandboxSkill>(); Verdict("its own body is a sandbox body with empty hands", hand != null && hand.Slots.Count == 5 && Working(hand) == "", State(hand)); Mark("late-own");
        yield return Wait("dead", () => Has("dead"), 180); Mark("late-finished"); yield return Wait("host done", () => Has("host-done"), 60);
    }
}
#endif
