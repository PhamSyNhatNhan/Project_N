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
using UnityEngine.UIElements;

// EN: The two test weapons between real Player processes (Docs/SandboxControlsPlan.md, SC2c). Active only with `--pn-weapon-coop=<folder> --pn-weapon-role=<host|c1|late> --pn-auto-start=hall --pn-content-test` in a
//     Development build (runner `.utmp/Items/RunWeaponCoop.ps1`; `--pn-sim-latency=120` for a slow line). c1 plays with a simulated mouse and keyboard: calls crows, turns into one, strikes with all four buttons,
//     lets the time run out, puts the staff away in the middle, fires five copies of the one-shot weapon in a row; a third machine comes while c1 is a crow; c1 dies as a crow.
// VI: Kiểm hai vũ khí thử giữa các bản game thật: gọi quạ, hóa quạ, bốn chiêu, hết giờ, cất gậy giữa chừng, năm cây bắn một phát, người vào muộn, chết giữa chừng.
public sealed class PNHeldWeaponCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-weapon-coop=";
    protected override string RoleArg => "--pn-weapon-role=";
    protected override IEnumerator Script(string role) => role == "host" ? Host() : role == "late" ? Late() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-weapon-coop=") != null) Listen(); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-weapon-coop=") != null) Make<PNHeldWeaponCoopChecks>(); }

    private static readonly EveId Glow = EveId.Parse("project_n:test_crow_glow");
    private const string PuppetPlayer = "project_n:gura";
    private static readonly string[] Claws = { "test_crow_claw", "test_crow_feather", "test_crow_flock", "test_crow_burst" };
    private static bool Slow => Arg("--pn-sim-latency=") != null;
    private static int Crows(EveWorldContext world) => EveRegistrySession.Context.Entities.Snapshot(world).Count(x => x.IsReady && x.LoadContext.Identity.CharacterId == PNTestCrowStaff.Crow);
    private static int Struck(string skill) => PNTestCrowButton.Strikes.TryGetValue(Id(skill), out int n) ? n : 0;

    // ------------------------------------------------------------------------------------------------ host
    private IEnumerator Host()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120);
        Mark("host-lobby"); yield return Wait("the others in the lobby", () => Has("c1-lobby") && Has("late-lobby"), 180); if (!Has("c1-lobby") || !Has("late-lobby")) { Verdict("both others joined", false); yield break; }
        var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60); Mark("grid", gridId.ToString());
        var peers = NetworkServer.connections.Values.Where(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)).OrderBy(c => ((PNPeer)c.authenticationData).Owner).ToList();
        if (peers.Count != 2) { Verdict("both others are connected", false, peers.Count.ToString()); yield break; } long c1 = ((PNPeer)peers[0].authenticationData).Owner;
        Manager.SubscribeWorld(peers[0], grid); yield return Wait("c1's copy", () => Has("c1-ready"), 120);
        yield return Wait("c1 is Gura", () => Body(null, c1)?.LoadContext.Identity.CharacterId.ToString() == PuppetPlayer, 60);
        PNWorldTransferReceipt receipt = null; yield return Bring(grid, c1, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r);
        var body = Body(grid, c1); var hand = body == null ? null : body.GetComponent<PNSandboxSkill>(); Verdict("c1 is in the sandbox", hand != null, receipt?.State + " " + receipt?.Error); if (hand == null) yield break;
        var session = EveRegistrySession.Context; var containers = PNContainerService.Of(session); var bag = PNContainerService.BagOf(Read("c1-lobby"), grid); yield return Wait("bag", () => containers.World.TryGet(bag, out _), 60);
        PNItemStack Make(string item) => PNItems.Create(session.Registry, Id(item), 1);
        var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:dummy", World = grid, WorldIncarnation = grid.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "weapontest:dummy", EntityKey = "", Position = body.transform.position + new Vector3(1f, 0, 0) };
        PNEntityHosts.For(session).TrySpawn(request, null, null, error => Debug.LogException(error)); PNStat dummy = null;
        yield return Wait("the dummy", () => (dummy = session.Entities.Snapshot(grid).Where(x => x.IsReady && x.LoadContext.Identity.CharacterId == Id("dummy")).Select(x => x.GetComponent<PNStat>()).FirstOrDefault()) != null, 30); yield return Seconds(1.5f);
        double Health() => dummy == null ? 0 : dummy.GetCurrent(PNContentIds.Health); var abilities = body.GetComponent<PNAbilityManager>().Abilities; var stat = body.GetComponent<PNStat>(); bool Form() => abilities.IsActive(PNTestCrowStaff.Form);
        var given = containers.World.Apply(new PNItemTransaction(Enumerable.Range(1, 5).Select(i => (PNItemOp)new PNItemAdd(bag, Make("test_one_shot"), i)).Prepend(new PNItemAdd(bag, Make("test_crow_staff"), 0)).ToArray()));
        yield return Wait("the staff", () => hand.Hold?.Item == PNTestCrowStaff.Item, 10); Verdict("the staff is in c1's hand", given.Ok && dummy != null && hand.Hold?.Item == PNTestCrowStaff.Item, State(hand) + " " + given.Refusal); double calm = stat.Evaluate(PNContentModule.AttackPower);
        PNSummon[] Mine() => PNSummons.Of(body.LoadContext.Identity.Id).Where(x => x.IsActive && !x.IsRetiring).ToArray();

        // 1. crows
        Mark("call"); yield return Wait("one crow", () => Has("c1-called-1") && Mine().Length == 1, 20); Verdict("one press is one crow", Mine().Length == 1, Mine().Length.ToString()); var first = Mine().FirstOrDefault(); string Ids() => string.Join(",", Mine().Select(x => x.GetComponent<EveEntityIdentity>().Id.ToString())); string firstId = Ids(); StartCoroutine(Trace(() => string.Join(",", Mine().Select(x => x.GetComponent<EveEntityIdentity>().Id.ToString())), 12)); Mark("call-more");
        yield return Wait("called", () => Has("c1-called-4"), 30); yield return Seconds(1.5f); Verdict("the fourth crow takes the place of the first; three live", Mine().Length == 3 && firstId.Length > 0 && !Ids().Split(',').Contains(firstId), "first " + firstId + ", now " + Ids() + (first != null && Mine().Contains(first) ? ", its object used again" : ""));   // by entity id: the retired crow's object comes back from the pool as the new one
        double health = Health(); yield return Seconds(4f); Verdict("the crows hurt the dummy by themselves", Health() < health, (health - Health()).ToString("0")); Mark("three");
        yield return Wait("c1 tried 3 and 4", () => Has("c1-calm"), 20); yield return Seconds(.6f); Verdict("buttons 3 and 4 do nothing out of the form", PNTestCrowButton.Strikes.Values.Sum() == 0 && hand.CurrentInvocation == null);
        // 2. the form and its four strikes
        Mark("turn"); yield return Wait("the form", Form, 20); float turned = Time.time; Verdict("c1 is a crow: ten more attack power, the charge is spent, the crows stay", Form() && Math.Abs(stat.Evaluate(PNContentModule.AttackPower) - calm - 10) < .01 && abilities.GetCooldown(PNTestCrowStaff.FormReady).Current == 0 && Mine().Length == 3, stat.Evaluate(PNContentModule.AttackPower) + " " + Mine().Length);
        foreach (var crow in Mine()) crow.Retire();   // so that what the dummy loses now is c1's doing
        yield return Seconds(1f); var loads = new List<string>(); var scale = new List<float>();
        for (int i = 0; i < 4; i++)
        {
            health = Health(); float slowest = 1f; Mark("strike-" + (i + 1)); int at = i; float until = Time.time + 1.2f;
            yield return Wait("strike " + (i + 1), () => Struck(Claws[at]) == 1 && Has("c1-struck-" + (at + 1)), 10); while (Time.time < until) { slowest = Mathf.Min(slowest, dummy.GetComponent<EveTimeScale>() is EveTimeScale t ? t.Scale : 1f); yield return null; }
            loads.Add((health - Health()).ToString("0")); scale.Add(slowest); if (at != 2) Verdict("as a crow button " + (at + 1) + " is one strike and it hurts", Struck(Claws[at]) == 1 && Health() < health, Struck(Claws[at]) + " " + loads[at]);
            else Verdict("button 3 lays its slow area over the dummy", Struck(Claws[at]) == 1 && slowest < .75f, Struck(Claws[at]) + " " + slowest.ToString("0.00"));
        }
        // 3. the time runs out
        yield return Wait("the form ends", () => !Form(), 12); float lasted = Time.time - turned; Mark("over"); Verdict("the form lasts its eight seconds and takes its numbers along", Math.Abs(lasted - 8f) < .5f && Math.Abs(stat.Evaluate(PNContentModule.AttackPower) - calm) < .01, lasted.ToString("0.00")); int all = PNTestCrowButton.Strikes.Values.Sum();
        yield return Wait("c1 tried again", () => Has("c1-over"), 20); yield return Seconds(.6f); Verdict("then the buttons are calm ones again", PNTestCrowButton.Strikes.Values.Sum() == all && !Form());
        // 4. a machine that comes while c1 is a crow with crows
        abilities.GetCooldown(PNTestCrowStaff.FormReady).ResetToFull(); Mark("again"); yield return Wait("three crows and the form", () => Form() && Mine().Length == 3, 20);
        Manager.SubscribeWorld(peers[1], grid); yield return Wait("the late machine", () => { if (!Form()) abilities.GrantState(PNTestCrowStaff.Form); return Has("late-seen"); }, 90); Verdict("a machine came while c1 was a crow", Has("late-seen") && Form() && Mine().Length == 3, Mine().Length.ToString());
        // 5. the staff is put away in the middle
        PNHeldExit why = default; int outs = hand.Exited; Mark("away"); yield return Wait("the one-shot", () => hand.Hold?.Item == PNTestOneShotBehavior.Item, 20); why = hand.LastExit; yield return Seconds(.5f);
        Verdict("putting the staff away ends the form and takes the crows along", !Form() && Mine().Length == 0 && hand.Exited == outs + 1 && why == PNHeldExit.Switched && Math.Abs(stat.Evaluate(PNContentModule.AttackPower) - calm - 10) < .01, Form() + " " + Mine().Length + " " + why + " " + stat.Evaluate(PNContentModule.AttackPower));
        // 6. five copies in a row
        PNTestOneShotBehavior.Shots = 0; Mark("five"); yield return Wait("five shots", () => Has("c1-five"), 40); yield return Seconds(1f); var copies = Enumerable.Range(1, 5).Select(i => containers.World.TryGet(bag, out var c) ? PNItemCopies.MarkOf(c[i]) : null).ToArray();
        Verdict("five copies are five shots, one each", PNTestOneShotBehavior.Shots == 5 && copies.All(x => x != null) && copies.Distinct().Count() == 5, PNTestOneShotBehavior.Shots + " " + string.Join(",", copies.Select(x => x ?? "-")));
        double Left(string mark) { var there = abilities.PutAwayCopies.Concat(abilities.Instances).OfType<PNAbilityCooldown>().FirstOrDefault(x => x.Id == PNTestOneShotBehavior.Ready && x.Source == mark); return there == null || there.Current > 0 ? 0 : there.CooldownRemaining; }
        Mark("times", string.Join(" ", copies.Select(x => Left(x).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)))); yield return Wait("c1 compared", () => Has("c1-times") && Has("c1-early"), 40); yield return Seconds(.5f); Verdict("none of them fires again before its time", PNTestOneShotBehavior.Shots == 5, PNTestOneShotBehavior.Shots.ToString());
        yield return Wait("all five are back", () => copies.All(x => Left(x) <= 0), 40); Mark("back"); yield return Wait("five more", () => Has("c1-five-more"), 40); yield return Seconds(1f); Verdict("30 seconds later every copy fires again", PNTestOneShotBehavior.Shots == 10, PNTestOneShotBehavior.Shots.ToString());
        // 7. the button held from one copy to the next
        foreach (var ability in abilities.PutAwayCopies.Concat(abilities.Instances).OfType<PNAbilityCooldown>().Where(x => x.Id == PNTestOneShotBehavior.Ready).ToArray()) ability.ResetToFull(); yield return Seconds(1f); PNTestOneShotBehavior.Shots = 0; Mark("hold");
        yield return Wait("held over", () => Has("c1-held"), 20); yield return Seconds(1f); Verdict("a button held over to the next copy fires only the first", PNTestOneShotBehavior.Shots == 1, PNTestOneShotBehavior.Shots.ToString()); Mark("let-go"); yield return Wait("pressed again", () => Has("c1-pressed"), 20); yield return Seconds(1f); Verdict("pressed again the next copy fires", PNTestOneShotBehavior.Shots == 2, PNTestOneShotBehavior.Shots.ToString());
        // 8. death as a crow
        abilities.GetCooldown(PNTestCrowStaff.FormReady).ResetToFull(); Mark("last"); yield return Wait("a crow with a crow", () => Form() && Mine().Length >= 1, 20); PNHeldExit died = default; hand.HoldChanged += () => died = hand.LastExit; stat.ReceiveDamage(stat.CreateDamage(1000000, false, PNContentIds.Physical)); yield return Seconds(.5f);
        Verdict("death ends the form and takes the crows", stat.IsDead && !Form() && Mine().Length == 0 && died == PNHeldExit.Died, stat.IsDead + " " + Form() + " " + Mine().Length + " " + died); Mark("dead");
        yield return Wait("the others finish", () => Has("c1-finished") && Has("late-finished"), 60); Mark("host-done"); yield return Seconds(1f);
    }

    // ------------------------------------------------------------------------------------------------ the others
    private static int Shown(int slot)
    {
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude)) { var label = document.rootVisualElement?.Q("quick-" + slot)?.Q<Label>(null, "pn-slot-wait"); if (label != null) return int.TryParse(label.text, out int seconds) ? seconds : 0; }
        return -1;
    }
    // Says every change of a text for a while.
    private IEnumerator Trace(Func<string> read, float seconds)
    {
        string last = null;
        for (float until = Time.time + seconds; Time.time < until;) { string now = read(); if (now != last) Say("trace " + Time.time.ToString("0.00") + " [" + (last = now) + "]"); yield return null; }
    }
    private void Picture(string name) => ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png"));
    private IEnumerator Client()
    {
        // Only a puppet can glow, so c1 plays Gura (the lobby sends the last character that was picked).
        yield return Wait("the hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && EveRegistrySession.IsReady, 120); PNPlayerProfileService.SetLastCharacter(PuppetPlayer);
        yield return Join(); long owner = EveRegistrySession.Context.LocalOwnerId ?? -1; EveEntityLoader body = null; PNSandboxSkill hand = null;
        yield return Wait("own body", () => (body = Body(Copy(), owner)) != null && (hand = body.GetComponent<PNSandboxSkill>()) != null, 90); if (hand == null) { Verdict("own body", false); yield break; }
        yield return Wait("the dummy", () => EveRegistrySession.Context.Entities.Snapshot(Copy()).Any(x => x.IsReady && x.LoadContext.Identity.CharacterId == Id("dummy")), 60); yield return Seconds(2f); Hands(); var target = EveRegistrySession.Context.Entities.Snapshot(Copy()).First(x => x.IsReady && x.LoadContext.Identity.CharacterId == Id("dummy"));
        var camera = Camera.main; void Point() { pointer = camera.WorldToScreenPoint(target.transform.position); Rat(); } Point();
        yield return Wait("the staff", () => hand.Hold?.Item == PNTestCrowStaff.Item, 30); var abilities = body.GetComponent<PNAbilityManager>().Abilities; var remote = body.GetComponent<PNSkillRemoteInput>(); bool Form() => abilities.Defines(PNTestCrowStaff.Form) && abilities.IsActive(PNTestCrowStaff.Form);
        // 1
        yield return Wait("call", () => Has("call"), 30); yield return Press(1); Mark("c1-called-1"); yield return Wait("one crow here", () => Crows(Copy()) == 1, 10); yield return Wait("more", () => Has("call-more"), 20); for (int i = 0; i < 3; i++) { yield return Seconds(.9f); int before = remote.PredictedCount; long key = remote.LastSentKey; string work = State(hand); yield return Press(1); Say("call " + (i + 2) + ": began here " + (remote.PredictedCount - before) + ", sent " + (remote.LastSentKey - key) + ", refused so far " + remote.Refusals.Count + ", rolled back " + remote.RolledBackCount + ", before: " + work + ", at " + Time.time.ToString("0.00")); } Mark("c1-called-4");
        yield return Wait("three", () => Has("three"), 30); Verdict("three crows are here too", Crows(Copy()) == 3, Crows(Copy()).ToString()); Picture("crows"); yield return Press(3); yield return Press(4); Mark("c1-calm");
        // 2: a guess, so the form is here before the host answers
        yield return Wait("turn", () => Has("turn"), 30); Point(); yield return Press(2); Verdict("the form is on here at once" + (Slow ? ", before the host answered" : ""), Form() && (!Slow || remote.PendingPredictions > 0), Form() + " " + remote.PendingPredictions); yield return Seconds(.7f); Verdict("and it glows", hand.HasLook(Glow)); Picture("crow_form"); int denied = remote.Refusals.Count, taken = remote.RolledBackCount;
        for (int i = 1; i <= 4; i++) { int at = i; yield return Wait("strike " + i, () => Has("strike-" + at), 10); Point(); int drawn = remote.PredictedCount; yield return Press(i); if (remote.PredictedCount != drawn + 1) Verdict("strike " + i + " begins here at once", false, (remote.PredictedCount - drawn).ToString()); Mark("c1-struck-" + i); yield return Seconds(.25f); Picture("crow_strike_" + i); }
        Verdict("the host refused none of the strikes", remote.Refusals.Count == denied && remote.RolledBackCount == taken, (remote.Refusals.Count - denied) + " " + (remote.RolledBackCount - taken));
        // 3
        yield return Wait("over", () => Has("over"), 20); float since = Time.time; yield return Wait("over here", () => !Form(), 3); Verdict("the form is over here as well, and its glow", !Form() && Time.time - since < 1f && !hand.HasLook(Glow), (Time.time - since).ToString("0.00")); int sent = remote.PredictedCount; yield return Press(3); yield return Press(4); Verdict("and nothing is guessed for buttons 3 and 4", remote.PredictedCount == sent); Mark("c1-over");
        // 4
        yield return Wait("again", () => Has("again"), 20); yield return Seconds(.6f); for (int i = 0; i < 3; i++) { yield return Press(1); yield return Seconds(.9f); } yield return Press(2); yield return Wait("the late machine", () => Has("late-seen"), 90);
        // 5: the swap in the middle
        yield return Wait("away", () => Has("away"), 20); yield return Slot(2); yield return Wait("the one-shot", () => hand.Hold?.Item == PNTestOneShotBehavior.Item, 5); bool dark = !hand.HasLook(Glow); float swapped = Time.time; yield return Wait("the form is over here", () => !Form(), 3); Verdict("the staff is out of the hand, its glow goes at once and the form with the host's answer", hand.Hold?.Item == PNTestOneShotBehavior.Item && dark && !Form() && !hand.HasLook(Glow) && Time.time - swapped < 1f, State(hand) + " " + dark + " " + (Time.time - swapped).ToString("0.00")); yield return Wait("no crow here", () => Crows(Copy()) == 0, 5); Verdict("and the crows are gone here", Crows(Copy()) == 0, Crows(Copy()).ToString());
        // 6: five shots, each swapped away right behind the press
        yield return Wait("five", () => Has("five"), 20); yield return Seconds(1f); Point(); taken = remote.RolledBackCount; denied = remote.Refusals.Count; for (int slot = 2; slot <= 6; slot++) { yield return Slot(slot); yield return Press(1); } Mark("c1-five"); yield return Wait("times", () => Has("times"), 20);
        var there = Read("times").Split(' ').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); yield return null; var here = Enumerable.Range(1, 5).Select(Shown).ToArray(); Picture("quick_bar");
        Verdict("the quick bar counts what the host counts, also for the copies put away right after the shot", there.Zip(here, (a, b) => a > 20 && Math.Abs(a - b) <= 1.5).All(x => x), string.Join(",", there.Select(x => x.ToString("0.0"))) + " / " + string.Join(",", here)); Verdict("no shot was refused", remote.RolledBackCount == taken && remote.Refusals.Count == denied, (remote.RolledBackCount - taken) + " " + (remote.Refusals.Count - denied)); Mark("c1-times");
        for (int slot = 2; slot <= 6; slot++) { yield return Slot(slot); yield return Seconds(.4f); yield return Press(1); } Mark("c1-early"); yield return Wait("back", () => Has("back"), 60); yield return Seconds(1f); Verdict("the quick bar is clear when they are back", Enumerable.Range(1, 5).All(i => Shown(i) == 0), string.Join(",", Enumerable.Range(1, 5).Select(Shown)));
        for (int slot = 2; slot <= 6; slot++) { yield return Slot(slot); yield return Press(1); yield return Seconds(.1f); } Mark("c1-five-more");
        // 7
        yield return Wait("hold", () => Has("hold"), 20); yield return Slot(2); yield return Seconds(.6f); left = true; Rat(); yield return Seconds(.5f); yield return Slot(3); yield return Seconds(1.2f); Mark("c1-held"); yield return Wait("let go", () => Has("let-go"), 20); left = false; Rat(); yield return Seconds(.4f); yield return Press(1); Mark("c1-pressed");
        // 8
        yield return Wait("last", () => Has("last"), 20); yield return Slot(1); yield return Seconds(1f); yield return Press(1); yield return Seconds(.9f); yield return Press(2); yield return Wait("dead", () => Has("dead"), 30); yield return Seconds(1f); Verdict("after death there is no form and no crow here", !Form() && Crows(Copy()) == 0 && !hand.HasLook(Glow), Form() + " " + Crows(Copy())); Mark("c1-finished"); yield return Wait("host done", () => Has("host-done"), 60);
    }
    private IEnumerator Late()
    {
        yield return Join(); PNSkill other = null; yield return Wait("the crow player here", () => (other = EveRegistrySession.Context.Entities.Snapshot(Copy()).Where(x => x.IsReady && PNEntityRoles.IsPlayer(x)).Select(x => x.GetComponent<PNSkill>()).FirstOrDefault()) != null && Crows(Copy()) == 3 && other.HasLook(Glow), 30);
        Verdict("the late machine sees three crows and the glow of the form", other != null && Crows(Copy()) == 3 && other.HasLook(Glow), Crows(Copy()) + " " + (other != null && other.HasLook(Glow)) + (other == null ? " no body" : " " + other.GetComponent<EveEntityIdentity>().CharacterId + " ready " + other.IsReady + " picture " + string.Join(",", other.Presentation.Values.Select(x => x.Key + "=" + x.Value)) + " waiting " + other.PendingLookCount + " glow ready " + other.GetComponent<IPNGlowSurface>()?.GlowReady + " enabled " + other.isActiveAndEnabled)); Verdict("and is not told what is held", other is PNSandboxSkill seen && seen.Hold == null); yield return Seconds(.5f); Picture("late"); Mark("late-seen");
        yield return Wait("away", () => Has("five"), 60); yield return Seconds(1f); Verdict("it sees both go", Crows(Copy()) == 0 && !other.HasLook(Glow), Crows(Copy()) + " " + other.HasLook(Glow)); yield return Wait("dead", () => Has("dead"), 240); Mark("late-finished"); yield return Wait("host done", () => Has("host-done"), 60);
    }
}
#endif
