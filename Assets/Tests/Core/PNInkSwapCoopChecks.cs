#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using Newtonsoft.Json.Linq;
using ProjectN.Coop;
using UnityEngine;

// EN: A temporary ink between real Player processes (Docs/InkPlan.md IK4). Active only with `--pn-inkswap-coop=<folder> --pn-inkswap-role=<host|c1|late> --pn-auto-start=hall --pn-content-test` in a Development
//     build (runner `.utmp/Items/RunInkSwapCoop.ps1`). Every player is Gura. The host puts the Buff `test_charmed` on c1: every machine changes c1's ink and nobody else's, the late machine gets the world while
//     the Buff is on, a pose frozen in that ink outlives it, the second time is instant; then c1's own skill asks for the look of the same id.
// VI: Kiểm mực tạm giữa các bản game thật: máy chủ đặt Buff lên máy khách, mọi máy (cả người vào sau) đổi mực đúng người, hết thì trở về.
public sealed class PNInkSwapCoopChecks : MonoBehaviour
{
    private const float Soon = 6f;
    private static readonly EveId Swap = EveId.Parse("project_n:test_charmed_ink"), Ink = EveId.Parse("project_n:ink.test_charmed"), Buff = EveId.Parse("project_n:test_charmed");
    private static PNVisualActor Puppet(EveEntityLoader body) => body == null ? null : body.GetComponent<PNVisualBody>()?.Actor;
    private static bool Wears(EveEntityLoader body, EveId ink) => Puppet(body)?.Page != null && Puppet(body).Page.Ink.Id == ink;
    private PNVisualPage.Lease frozen; private Texture frozenPicture;

    // What every machine looks for, in step with the host's marks.
    private IEnumerator Watch(EveWorldContext world, long charmed, bool late)
    {
        yield return Wait("the bodies here", () => Puppet(Body(world, charmed)) != null && Puppet(Body(world, 0)) != null, 60);
        var body = Body(world, charmed); var host = Body(world, 0); if (Puppet(body) == null || Puppet(host) == null) { Verdict("both puppets are here", false); yield break; }
        if (!late) { Verdict("everyone starts in their own ink", Wears(body, PNInkIds.Puppet) && Wears(host, PNInkIds.Puppet) && PNVisualRuntime.InkPagesReady == 0); Mark(role + "-watching"); yield return Wait("the Buff", () => Has("charmed"), 60); }
        int frames = 0; float worst = 0, from = Time.realtimeSinceStartup; bool waited = false;
        while (!Wears(body, Ink) && Time.realtimeSinceStartup - from < Soon) { waited |= PNVisualRuntime.InkPagesPending > 0; if (waited) { frames++; worst = Mathf.Max(worst, Time.unscaledDeltaTime); } yield return null; }
        Verdict(late ? "the late machine sees the ink that was put on before it came" : "the ink changes here", Wears(body, Ink), frames + " frames from the first picture, longest frame " + (worst * 1000).ToString("F0") + " ms, " + (Time.realtimeSinceStartup - from).ToString("F2") + " s");
        Verdict("only on the one who has the Buff", Wears(host, PNInkIds.Puppet)); yield return Seconds(.5f); yield return Shot("charmed");
        if (Puppet(body).Page != null) { frozen = Puppet(body).Page.Hold(); frozenPicture = frozen.Page.Texture; }
        Mark(role + "-charmed"); yield return Wait("the end of the Buff", () => Has("ended"), 120); yield return Wait("its own ink", () => Wears(body, PNInkIds.Puppet), Soon);
        Verdict("its own ink comes back", Wears(body, PNInkIds.Puppet)); Verdict("a pose frozen in the other ink keeps its picture", frozenPicture is RenderTexture kept && kept != null && kept.IsCreated()); frozen?.Dispose(); yield return Shot("back");
        Mark(role + "-back"); yield return Wait("the second time", () => Has("again"), 60); bool made = false; from = Time.realtimeSinceStartup;
        while (!Wears(body, Ink) && Time.realtimeSinceStartup - from < Soon) { made |= PNVisualRuntime.InkPagesPending > 0; yield return null; }
        Verdict("the second time nothing is made", Wears(body, Ink) && !made); Mark(role + "-again"); yield return Wait("the end", () => Has("ended2"), 60); yield return Wait("its own ink", () => Wears(body, PNInkIds.Puppet), Soon);
        Verdict("and back", Wears(body, PNInkIds.Puppet)); Mark(role + "-back2");
        yield return Wait("the look", () => Has("look"), 60); if (role == "c1") body.GetComponent<PNPlayerSkill>().SetLook(Swap, true);      // skill logic runs on its owner's machine as well
        yield return Wait("the look's ink", () => Wears(body, Ink), Soon); Verdict("a look asked for by the skill changes the ink too", Wears(body, Ink)); Mark(role + "-look");
        yield return Wait("the look is over", () => Has("look-over"), 60); if (role == "c1") body.GetComponent<PNPlayerSkill>().SetLook(Swap, false);
        yield return Wait("its own ink", () => Wears(body, PNInkIds.Puppet), Soon); Verdict("and gives it back", Wears(body, PNInkIds.Puppet)); Mark(role + "-finished");
    }
    private string folder, role; private int passes, fails; private Guid gridId;
    private readonly List<string> log = new List<string>(); private static readonly List<string> errors = new List<string>();
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private bool Has(string name) => File.Exists(Path.Combine(folder, name));
    private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
    private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
    private static PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static EveId Id(string path) => EveId.Parse("project_n:" + path);
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
    private void Say(string text) { log.Add(text); Debug.Log("InkSwapCoop " + role + " " + text); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-inkswap-coop=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-inkswap-coop=") == null) return;
        var go = new GameObject("PNInkSwapCoopChecks"); DontDestroyOnLoad(go); go.AddComponent<PNInkSwapCoopChecks>();
    }

    private IEnumerator Start()
    {
        folder = Arg("--pn-inkswap-coop="); role = Arg("--pn-inkswap-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile_" + role))); PNPlayerProfileService.SetLastCharacter("project_n:gura");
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

    private IEnumerator All(string what, float seconds) { yield return Wait("every machine: " + what, () => Has("host-" + what) && Has("c1-" + what) && Has("late-" + what), seconds); }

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

        var buffs = other.GetComponent<PNBuffManager>().Buffs; var source = PNCombatSource.Capture(other.GetComponent<PNStat>());
        PNBuffReceipt Charm() => buffs.Apply(new PNBuffApplyRequest(Buff, source));
        yield return Seconds(1f); Mark("owner", c1Owner.ToString()); StartCoroutine(Pump(Watch(grid, c1Owner, false)));
        yield return Wait("the first two watch", () => Has("host-watching") && Has("c1-watching"), 60); var receipt = Charm(); Verdict("the Buff is on", receipt.Status == PNBuffStatus.Applied, receipt.Status + " " + receipt.Message); Mark("charmed");
        yield return Wait("the first two see it", () => Has("host-charmed") && Has("c1-charmed"), 60); Manager.SubscribeWorld(late, grid); yield return Wait("the late machine sees it", () => Has("late-charmed"), 60); Verdict("the Buff was still on", buffs.Snapshot().Any(x => x.Id.Equals(Buff)));
        buffs.Remove(receipt.Handle); Mark("ended"); yield return All("back", 60); receipt = Charm(); Mark("again"); yield return All("again", 60); buffs.Remove(receipt.Handle); Mark("ended2"); yield return All("back2", 60);
        var skill = other.GetComponent<PNPlayerSkill>(); bool on = skill.SetLook(Swap, true); Verdict("the skill shows the look", on); Mark("look"); yield return All("look", 60); skill.SetLook(Swap, false); Mark("look-over"); yield return All("finished", 60); yield return Seconds(1f);
    }
    // A routine beside the main one, with the same nesting.
    private IEnumerator Pump(IEnumerator routine)
    {
        var stack = new Stack<IEnumerator>(); stack.Push(routine);
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more; try { more = top.MoveNext(); } catch (Exception error) { Verdict("exception", false, error.ToString()); yield break; }
            if (!more) { stack.Pop(); continue; } if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
    }

    // ------------------------------------------------------------------------------------------------ the others
    private EveWorldContext Copy() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
    private IEnumerator Join()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        yield return Wait("the turn to join", () => Has(role == "late" ? "c1-lobby" : "host-lobby"), 240); PNGameFlow.StartRoguelite(PNFlowMode.Join, Arg("--pn-inkswap-address=") ?? "127.0.0.1");
        bool In() => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady;
        yield return Wait("lobby", In, 120); Verdict("in the lobby", In()); Mark(role + "-lobby", PNPlayerProfileService.PlayerId);
        yield return Wait("grid", () => Has("grid"), 120); gridId = Guid.Parse(Read("grid"));
        yield return Wait("the world's copy", () => Manager.ClientWorldReady(gridId), 240); Verdict("the world's copy is ready", Manager.ClientWorldReady(gridId));
        Entry(Copy(), Body(null, EveRegistrySession.Context.LocalOwnerId ?? -1)); Mark(role + "-ready");
    }

    private IEnumerator Client() { yield return Join(); yield return Wait("who is charmed", () => Has("owner"), 120); yield return Watch(Copy(), long.Parse(Read("owner")), false); yield return Wait("the host is done", () => Has("host-finished"), 30); }
    private IEnumerator Late() { yield return Join(); yield return Watch(Copy(), long.Parse(Read("owner")), true); yield return Wait("the host is done", () => Has("host-finished"), 30); }
}
#endif
