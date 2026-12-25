#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;

// EN: Which grid worlds a phone joins (Docs/WorldNavigationPlan.md 6.4, step WN5), between two real Player processes: `--pn-phone-map=<folder> --pn-phone-role=<host|c1> --pn-auto-start=hall` in a Development build (runner
//     `.utmp/WN5/RunPhoneMap.ps1`). c1 says it is a phone (PNGridPhoneLimits.Simulated); the host offers it worlds of 512 m, 768 m, 1 km and 5 km: the first three arrive, the last is refused with the text for players and
//     the connection stays. Then c1 is a PC again and gets that world of 5 km, the largest there is, and an edit in it. The flag also registers those worlds.
// VI: Điện thoại giả lập vào thế giới 512 m, 768 m, 1 km; từ chối 5 km với lý do rõ; sau đó là PC và nhận thế giới 5 km.
public sealed class PNPhoneMapCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-phone-map=";
    protected override string RoleArg => "--pn-phone-role=";
    protected override IEnumerator Script(string role) => role == "host" ? Host() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-phone-map=") != null) Listen(); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-phone-map=") != null) Make<PNPhoneMapCoopChecks>(); }

    private static readonly (string Id, int Cells, bool Phone, bool Refused)[] Offers = { ("check_large_grid", 1024, true, false), ("check_large_grid_768", 1536, true, false), ("check_large_grid_1km", 2048, true, false), ("check_large_grid_5km", PNGridWorldLimits.MaxCells, true, true), ("check_large_grid_5km", PNGridWorldLimits.MaxCells, false, false) };

    private IEnumerator Host()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120);
        Mark("host-lobby"); yield return Wait("c1 in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) { Verdict("c1 joined", false); yield break; }
        var peer = NetworkServer.connections.Values.FirstOrDefault(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)); if (peer == null) { Verdict("c1 is connected", false); yield break; }
        for (int i = 0; i < Offers.Length; i++)
        {
            var offer = Offers[i]; double began = Time.realtimeSinceStartupAsDouble; var grid = Manager.Worlds.Create(Id(offer.Id)); yield return Wait("the world of " + offer.Cells + " cells", () => grid.State == EveWorldState.Ready || grid.State == EveWorldState.Failed, 120);
            if (grid.State != EveWorldState.Ready) { Verdict("the world of " + offer.Cells + " cells is made", false, (grid.Failure ?? grid.FirstFailure)?.ToString()); yield break; }
            Say("a world of " + offer.Cells + " cells a side was made in " + ((Time.realtimeSinceStartupAsDouble - began) * 1000).ToString("0") + " ms"); Manager.SubscribeWorld(peer, grid); Mark("grid-" + i, grid.InstanceId.ToString());
            yield return Wait("c1's answer", () => Has("c1-answer-" + i), 120); string answer = Has("c1-answer-" + i) ? Read("c1-answer-" + i) : "nothing";
            Verdict("c1 " + (offer.Refused ? "refuses" : "gets") + " " + offer.Cells + " cells as a " + (offer.Phone ? "phone" : "PC"), answer.StartsWith(offer.Refused ? "refused " + PNGridPhoneLimits.RefusedKey : "ready " + offer.Cells), answer);
            Verdict("c1 is still connected", NetworkServer.connections.Values.Contains(peer) && peer.isReady); if (offer.Refused) continue;
            int middle = offer.Cells / 2; PNGridWorldController.Find(grid).Editor.Submit(new PNGridEditBatch().AddSolid(middle + 3, middle + 2, true)); Mark("edited-" + i); yield return Wait("c1 sees the wall", () => Has("c1-wall-" + i), 30); Verdict("c1 sees a wall laid in it", Has("c1-wall-" + i) && Read("c1-wall-" + i) == "yes");
        }
        Mark("end"); yield return Wait("c1 is done", () => Has("c1.txt"), 30);
    }

    private IEnumerator Client()
    {
        PNGridPhoneLimits.Simulated = true;
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); yield return Wait("the host's lobby", () => Has("host-lobby"), 240); PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
        bool In() => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady; yield return Wait("lobby", In, 120); Verdict("in the lobby", In()); Mark("c1-lobby");
        for (int i = 0; i < Offers.Length; i++)
        {
            var offer = Offers[i]; PNGridPhoneLimits.Simulated = offer.Phone; int at = i; yield return Wait("offer " + i, () => Has("grid-" + at), 200); if (!Has("grid-" + i)) yield break; gridId = Guid.Parse(Read("grid-" + i)); double began = Time.realtimeSinceStartupAsDouble;
            yield return Wait("the copy or a refusal", () => Manager.ClientWorldReady(gridId) || offer.Phone && Manager.FailureKey == PNGridPhoneLimits.RefusedKey && Manager.LastFailure.Contains(offer.Cells + " x " + offer.Cells), 60);   // the reason of an earlier refusal stays on the manager
            if (Manager.ClientWorldReady(gridId))
            {
                var copy = PNGridWorldController.Find(Copy()).Data; Say("the copy of " + copy.Width + " cells came in " + ((Time.realtimeSinceStartupAsDouble - began) * 1000).ToString("0") + " ms, " + copy.OwnedChunks + " of " + copy.ChunkCount + " chunks have cells of their own"); Verdict("the copy of " + offer.Cells + " cells is there", copy.Width == offer.Cells && !offer.Refused);
                int middle = offer.Cells / 2; bool Wall() => copy.IsSolid(middle + 3, middle + 2) && !copy.IsSolid(middle + 4, middle + 2); Mark("c1-answer-" + i, "ready " + copy.Width); yield return Wait("the wall", () => Has("edited-" + at) && Wall(), 25); Mark("c1-wall-" + i, Wall() ? "yes" : "no");
            }
            else
            {
                string text = PNLocalization.Text(PNGridPhoneLimits.RefusedKey); Say("refused: " + Manager.LastFailure + " / " + text); yield return Seconds(2);
                Verdict("the world of " + offer.Cells + " cells is refused, and the player is told why", offer.Refused && Copy() == null && text.Contains("1 km") && Manager.LastFailure.Contains(offer.Cells + " x " + offer.Cells), text); Mark("c1-answer-" + i, "refused " + (Manager.FailureKey ?? "nothing"));
            }
        }
        PNGridPhoneLimits.Simulated = null; yield return Wait("the end", () => Has("end"), 60);
    }
}
#endif
