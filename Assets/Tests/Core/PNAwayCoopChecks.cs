#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Threading;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;

// EN: The host leaves the game for another app and comes back (user decision 2026-12-24): with no guest in the room the room stays however long that takes, with a guest the 15 s of the mode still end it.
//     Active only with `--pn-away=<folder> --pn-away-role=<solo|offline|host|c1> --pn-auto-start=hall` in a Development build. An absence is what a phone does: the pause message, then a main thread that stands still
//     while the real clocks run on, then the message of the return. `solo`: the lobby, a wave that is just being built, a room change (longer than the 60 s deadlines); `offline` the same
//     run without a room (playing alone from the menu). `host` + `c1`: a guest joins after an
//     absence, a short absence with the guest, a sandbox world with things on it, a long absence with the guest. `phone` + `guest`: the real thing on a device. The phone opens a room, stands in a sandbox world
//     and writes a line a second into state.txt; the app switches come from outside (`.utmp/AW/phone.sh`), the guest is a PC that joins by `--pn-away-address=<ip>`.
// VI: Chủ phòng rời game sang ứng dụng khác rồi quay lại: phòng không có khách thì giữ mãi, có khách thì vẫn hết hạn sau 15 giây. Lúc rời đi luồng chính đứng yên trong khi đồng hồ thật vẫn chạy, đúng như điện thoại.
public sealed class PNAwayCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-away=";
    protected override string RoleArg => "--pn-away-role=";
    protected override IEnumerator Script(string role) => role == "solo" || role == "offline" ? Solo() : role == "host" ? Host() : role == "phone" || role == "phone-offline" ? Phone() : role == "guest" ? Guest() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-away=") != null) Listen(); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-away=") != null) Make<PNAwayCoopChecks>(); }

    private static readonly bool Offline = (Arg("--pn-away-role=") ?? "").EndsWith("offline", StringComparison.Ordinal);
    private static void Leave(float seconds) { if (!Offline) Manager.NotifyApplicationPause(true); Thread.Sleep((int)(seconds * 1000)); if (!Offline) Manager.NotifyApplicationPause(false); }
    private static bool InRoom => Offline ? EveRegistrySession.IsReady && PNGameFlow.Phase != PNFlowPhase.Hall : Manager != null && !Manager.HasEnded && Manager.IsPlaying && EveRegistrySession.IsReady;
    private static bool Plays(EveEntityLoader body) => body != null && body.GetComponent<PNNetworkInputGate>()?.Blocked != true && body.GetComponent<PNPlayerMove>()?.MovementHeld != true;
    private static EveEntityLoader Mine => Body(null, 0);
    // Standing in the Hall: while a session is still closing the flow already says Hall.
    private static bool InHall() => EveRegistrySession.IsReady && EveRegistrySession.Context.Role == EveSessionRole.Offline && PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && !PNGameFlow.InRoom;
    private static string Where => "phase " + PNGameFlow.Phase + ", session " + EveRegistrySession.State + ", said " + (RoomEnd ?? "nothing");
    // Gone for `seconds`; afterwards the room is still there and the host's own body takes orders again.
    private IEnumerator Away(string what, float seconds)
    {
        double game = Mine != null ? Mine.LoadContext.Identity.World.GameplayTime : 0; Leave(seconds); yield return Seconds(1.5f);
        double ran = Mine != null ? Mine.LoadContext.Identity.World.GameplayTime - game : 0;
        Verdict(what + ", away " + seconds.ToString(CultureInfo.InvariantCulture) + " s: the room is kept", InRoom, Where);
        Verdict("  the host's body takes orders again", Plays(Mine)); Verdict("  the world did not run on meanwhile", ran < 3.5, ran.ToString("F2", CultureInfo.InvariantCulture) + " s of play in " + (seconds + 1.5f).ToString("F1", CultureInfo.InvariantCulture));
    }
    private IEnumerator OpenRoom()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(Offline ? PNFlowMode.Offline : PNFlowMode.Host);
        if (Offline) yield break;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && InRoom, 120); yield return Wait("own body", () => Plays(Mine), 60);
    }

    // ---- alone: a run ----
    private static PNRunDirector Runs => Game.Runs;
    private static PNInteractable Item(PNRoomDirector room, string key)
        => Game.Sync.ObjectsOf(room.World.InstanceId, room.World.Incarnation).Select(x => (x.Value as PNWorldObject)?.GetComponent<PNInteractable>()).First(x => x != null && x.Key == key);
    private static IEnumerator Use(PNInteractable item)
    {
        var body = Mine.GetComponent<Rigidbody>(); var target = item.AnchorPosition + new Vector3(0, 0, -1f); target.y = Mine.transform.position.y; Mine.transform.position = target; body.position = target; body.linearVelocity = Vector3.zero;
        yield return Seconds(.5f); Game.Sync.Send(item.Target, PNInteractable.Command);
    }
    private static void Kill(PNRoomDirector room)
    {
        var source = PNCombatSource.Capture(Mine.GetComponent<PNStat>());
        foreach (var enemy in room.Enemies.ToArray()) { var stat = enemy.GetComponent<PNStat>(); if (stat != null && !stat.IsDead) stat.ReceiveDamage(source.Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True)); }
    }
    private IEnumerator Solo()
    {
        yield return OpenRoom(); if (!Offline) { yield return Away("alone in the lobby", 20); PNGameFlow.StartRun(); }
        yield return Wait("the first room", () => EveRegistrySession.IsReady && Game != null && Game.Runs != null && Runs.Phase == PNRunPhase.Playing && Runs.Room != null && !PNGameFlow.Busy, 120); if (Runs.Room == null) { Verdict("the run began", false, Where); yield break; }
        yield return Seconds(1f); var room = Runs.Room; yield return Use(Item(room, "start_switch"));
        // The very frame in which the wave's enemies are being built: longer away than the 30 s an actor may take.
        int held = Game.Scheduler.ResidentCount, waiting = 0, building = 0;
        yield return Wait("a wave being built", () => { waiting = Game.Scheduler.PendingCount; building = Game.Scheduler.ResidentCount - held; return waiting + building > 0 && room.Enemies.Count < 2; }, 20);
        Verdict("the wave is caught while it is being built", waiting + building > 0 && room.Enemies.Count < 2, waiting + " waiting, " + building + " taken, " + room.Enemies.Count + " in the room, room " + room.Flow.Phase);
        yield return Away("alone while a wave is being built", 35);
        yield return Wait("the wave", () => room.Flow.Phase == PNRoomPhase.Combat && room.Enemies.Count == 2, 15); Verdict("  the whole wave arrives", room.Enemies.Count == 2, room.Enemies.Count + " enemies, room " + room.Flow.Phase);
        yield return Seconds(4f); yield return Away("alone in a fight", 20);
        float end = Time.realtimeSinceStartup + 60; while (room.Flow.Phase != PNRoomPhase.Cleared && Time.realtimeSinceStartup < end) { Kill(room); yield return null; }
        Verdict("  the room can still be cleared", room.Flow.Phase == PNRoomPhase.Cleared, room.Flow.Phase.ToString()); if (room.Flow.Phase != PNRoomPhase.Cleared) yield break;
        yield return Seconds(.5f); if (Runs.Rogue != null && Runs.Rogue.HasPendingOffer) { PickOffer(); yield return Wait("the offer", () => !Runs.Rogue.HasPendingOffer, 5); yield return Seconds(.3f); }
        yield return Use(Item(room, "gate_a")); yield return Wait("the room change", () => Runs.Phase != PNRunPhase.Playing, 10); Say("NOTE leaving in the room change: " + Runs.Phase);
        Leave(65); yield return Wait("the next room", () => !InRoom || Runs.Phase == PNRunPhase.Playing && Runs.Room != null && Runs.Room.World != room.World, 60); yield return Seconds(2f);
        Verdict("alone in a room change, away 65 s: the run goes on in the next room", InRoom && Runs.Phase == PNRunPhase.Playing && Runs.Room.World != room.World && Plays(Mine), InRoom ? Where + ", run " + Runs.Phase : Where);
    }
    private static void PickOffer() => Game.Sync.Send(PNSyncTarget.Session, PNRogueCommandHandler.Command, new Newtonsoft.Json.Linq.JObject { ["op"] = "pick", ["index"] = 0 });

    // ---- with a guest ----
    private IEnumerator Host()
    {
        yield return OpenRoom(); yield return Away("the lobby before anybody joined", 20);
        Mark("host-lobby"); yield return Wait("the guest in the lobby", () => Has("c1-lobby"), 180); Verdict("a guest can join after the absence", Has("c1-lobby")); if (!Has("c1-lobby")) yield break;
        var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60); Mark("grid", gridId.ToString());
        var peer = NetworkServer.connections.Values.Single(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)); Manager.SubscribeWorld(peer, grid); yield return Wait("the guest's copy", () => Has("c1-ready"), 120);
        PNWorldTransferReceipt receipt = null; yield return Bring(grid, 0, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); Verdict("the host is in the sandbox", Body(grid, 0) != null, receipt?.State + " " + receipt?.Error); yield return Seconds(1f);
        yield return Away("with a guest, a short absence", 5); yield return Wait("the guest plays on", () => Has("c1-back"), 20); Verdict("  the guest plays on", Has("c1-back"));
        Mark("host-long"); yield return Seconds(.5f); Leave(17); yield return Wait("the hall", InHall, 60);
        Verdict("with a guest, away 17 s: the room is closed", InHall() && (PNGameFlow.Message ?? "").Contains(PNLocalization.Text(PNNetworkManager.HostAwayKey)) && !PNGameFlow.Message.Contains("project_n:"), Where + ", notice: " + PNGameFlow.Message);
    }

    // ---- on a device ----
    private float leftAt = -1; private int guests;
    private void Note(string text) { if (folder != null) System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "state.txt"), text + "\n"); }
    private void OnApplicationPause(bool away)
    {
        if (role == null || !role.StartsWith("phone", StringComparison.Ordinal)) return; float now = Time.realtimeSinceStartup;
        if (away) { leftAt = now; Note("LEFT at " + now.ToString("F1", CultureInfo.InvariantCulture)); } else if (leftAt >= 0) Note("BACK after " + (now - leftAt).ToString("F1", CultureInfo.InvariantCulture) + " s");
    }
    private string Line()
        => Time.realtimeSinceStartup.ToString("F0", CultureInfo.InvariantCulture) + " s room " + InRoom + ", orders " + Plays(Mine) + ", in the sandbox " + (InRoom && gridId != Guid.Empty && Body(Copy(), 0) != null) + ", guests " + guests + ", phase " + PNGameFlow.Phase + ", said " + (RoomEnd ?? "nothing");
    private IEnumerator Phone()
    {
        yield return OpenRoom();
        if (Offline) { yield return Wait("the run", () => EveRegistrySession.IsReady && Game != null && Game.Runs != null && Runs.Phase == PNRunPhase.Playing && Runs.Room != null && !PNGameFlow.Busy, 120); Verdict("the phone stands in a run", Mine != null); }
        else
        {
            var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60);
            yield return Bring(grid, 0, "main", PNGridWorldProvider.PlayerSpawnEntry, _ => { }); Verdict("the phone stands in the sandbox", Body(grid, 0) != null);
        }
        Mark("phone-ready");
        float end = Time.realtimeSinceStartup + 900;
        while (Time.realtimeSinceStartup < end && !Has("phone-stop")) { guests = InRoom && !Offline ? NetworkServer.connections.Values.Count(c => c.authenticationData is PNPeer p && p.Owner > 0) : 0; Note(Line()); yield return Seconds(1f); }
    }
    private IEnumerator Guest()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Join, Arg("--pn-away-address=") ?? "127.0.0.1");
        bool In() => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && InRoom && Manager.ClientInputReady;
        yield return Wait("lobby", In, 60); Verdict("the guest is in the room", In(), Where); if (!In()) yield break; Mark("guest-in");
        yield return Wait("the end of the room", InHall, 300); Say("the room ended: " + Where + ", notice: " + PNGameFlow.Message);
    }
    private IEnumerator Client()
    {
        yield return Join(); bool stopped = false; yield return Wait("the host away", () => stopped |= !Manager.ClientInputReady, 60); Verdict("the guest waits while the host is away", stopped);
        yield return Wait("the host back", () => Manager != null && Manager.ClientInputReady, 20); Verdict("the guest plays on when the host is back", InRoom && Manager.ClientInputReady, Where); yield return Seconds(1f); if (InRoom) Mark("c1-back");
        yield return Wait("the long absence", () => Has("host-long"), 30); float from = Time.realtimeSinceStartup; yield return Wait("the hall", InHall, 60); float took = Time.realtimeSinceStartup - from;
        Verdict("the guest is let go after the 15 s", InHall() && took > 12 && took < 45, took.ToString("F1", CultureInfo.InvariantCulture) + " s, " + Where + ", notice: " + PNGameFlow.Message);
    }
}
#endif
