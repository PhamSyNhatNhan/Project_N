using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // EN: Two real Player processes for losing support (Docs/PlaceablePlan.md PL3). Active only with `--pn-placeable-coop=<folder> --pn-placeable-role=<host|c1> --pn-auto-start=hall`, on a Player whose
    //     BaseContent holds the test file pl3_test.json (a table that gives a top, a small cup that needs one; written into the built copy only, never into the project). The host opens a lobby, the client
    //     joins; the host makes the sandbox test world, places a table with a cup BEFORE the client subscribes (late join), moves the client's player in, then places a second table and cup, breaks that
    //     table (the cup falls on the host, both go on the client, the table's loot is rolled), and takes the first table away (its cup goes too). The client checks its copy never dislodges by itself.
    // VI: Hai Player that cho mat thu do (PL3). Chi chay voi `--pn-placeable-coop=<thu muc> --pn-placeable-role=<host|c1> --pn-auto-start=hall`.
    public sealed class PNPlaceablePlayChecks : MonoBehaviour
    {
        private string folder, role;
        private int passes, fails;
        private Guid gridId;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static readonly EveId Wood = EveId.Parse("project_n:wood"), Potion = EveId.Parse("project_n:health_potion"), Stone = EveId.Parse("project_n:stone_block"), Torch = EveId.Parse("project_n:torch");
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private bool Has(string name) => File.Exists(Path.Combine(folder, name));
        private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
        private PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
        private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
        private static PNDropService Drops => EveRegistrySession.IsReady ? PNDropService.Of(EveRegistrySession.Context) : null;
        private static PNContainerService Containers => EveRegistrySession.IsReady ? PNContainerService.Of(EveRegistrySession.Context) : null;
        private void Say(string text) { log.Add(text); Debug.Log("PlaceCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-placeable-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-placeable-coop=") == null) return;
            var go = new GameObject("PNPlaceablePlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNPlaceablePlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-placeable-coop="); role = Arg("--pn-placeable-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
            Mark(role + "-started");
            PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile_" + role)));
            var run = role == "host" ? Host() : Client();
            while (true)
            {
                bool more; try { more = run.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
                if (!more) break; yield return run.Current;
            }
            lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 240 ? e.Substring(0, 240) : e)));
            Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
            File.WriteAllText(Path.Combine(folder, role + ".txt"), (fails == 0 ? "PASS " : "FAIL ") + passes + "\n" + string.Join("\n", log));
            Application.Quit(fails == 0 ? 0 : 1);
        }

        private IEnumerator Wait(string what, Func<bool> condition, float seconds, Action<bool> result = null)
        {
            float until = Time.realtimeSinceStartup + seconds; bool ok = false;
            while (Time.realtimeSinceStartup < until) { bool now = false; try { now = condition(); } catch (Exception error) { Say("wait " + what + " threw " + error.Message); } if (now) { ok = true; break; } yield return null; }
            if (!ok) Say("TIMEOUT waiting for " + what + (Manager != null ? " (" + Manager.LastFailure + ")" : ""));
            result?.Invoke(ok);
        }

        private static int CountOf(PNContainer c, EveId item)
        {
            if (c == null) return -1; int n = 0;
            for (int i = 0; i < c.Count; i++) { var s = c[i]; if (s != null && s.Item.ToString() == item.ToString()) n += s.Count; }
            return n;
        }
        private static int SlotOf(PNContainer c, EveId item) { for (int i = 0; i < c.Count; i++) if (c[i] != null && c[i].Item.ToString() == item.ToString()) return i; return -1; }
        private static string Describe(PNContainer c) => c == null ? "none" : string.Join(",", Enumerable.Range(0, c.Count).Where(i => c[i] != null).Select(i => i + ":" + c[i].Item + "x" + c[i].Count));
        private static string Describe(IEnumerable<PNDrop> drops) => string.Join(",", drops.Select(d => d.Id + ":" + d.Stack.Item + "x" + d.Stack.Count + (d.Owner != null ? "@" + d.Owner.Substring(0, 6) + (d.Private ? "p" : "") : "")));
        private static string Describe(PNDropReplica r) => r == null ? "none" : string.Join(",", r.All.Select(d => d.Id + ":" + d.Stack.Item + "x" + d.Stack.Count));
        private static string V(Vector3 p) => p.x.ToString("0.###", Inv) + " " + p.y.ToString("0.###", Inv) + " " + p.z.ToString("0.###", Inv);
        private static Vector3 P(string text) { var s = text.Trim().Split(' '); return new Vector3(float.Parse(s[0], Inv), float.Parse(s[1], Inv), float.Parse(s[2], Inv)); }

        private static readonly EveId Table = EveId.Parse("project_n:pl3_test_table"), Cup = EveId.Parse("project_n:pl3_test_cup");
        private static PNPlaceableDefinition DefOf(EveId id) => EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(id);
        private static PNGridWorldController Grid(EveWorldContext world) => world == null ? null : PNGridWorldController.Find(world);

        // Places a table and a cup 30 ticks right of its first cell's centre, at the first free spot from (cx, cz). Returns "tableId cupId px pz" or null.
        private string PlaceSet(PNGridWorldController controller, int cx, int cz)
        {
            var table = DefOf(Table); var cup = DefOf(Cup); var p = controller.Placements;
            int gf = Mathf.RoundToInt(2f / controller.Data.CellSize);
            for (int dz = 0; dz < 10; dz++) for (int dx = 0; dx < 10; dx++)
            {
                if (!p.CanPlace(table, cx + dx, cz + dz, 0, out _)) continue;
                int px = PNPlacementFine.CellCentre(cx + dx, gf) + 30, pz = PNPlacementFine.CellCentre(cz + dz, gf);
                if (!p.TryPlace(table, cx + dx, cz + dz, 0, out var t, out _)) continue;
                if (!p.TryPlaceSmall(cup, px, pz, 0, out var c, out var why)) { Say("cup refused " + why); p.Remove(t.Id); continue; }
                return t.Id + " " + c.Id + " " + px + " " + pz;
            }
            return null;
        }

        // ------------------------------------------------------------------------------------------------ host
        private IEnumerator Host()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            Verdict("the test table and cup are registered (pl3_test.json in the built BaseContent)", DefOf(Table) != null && DefOf(Cup) != null && DefOf(Cup).Settings.Small != null);
            if (DefOf(Table) == null || DefOf(Cup) == null) yield break;
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            Mark("host-lobby", PNPlayerProfileService.PlayerId);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;

            EveWorldContext grid = null;
            try { grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; }
            catch (Exception error) { Verdict("the host creates the sandbox test world", false, error.Message); yield break; }
            yield return Wait("grid world ready", () => grid.State == EveWorldState.Ready, 60);
            var controller = Grid(grid);
            Verdict("the host's world dislodges", controller != null && controller.Placements.Dislodges); if (controller == null) yield break;
            var fell = new List<string>(); controller.Placements.Dislodged += o => fell.Add(o.Id + ":" + o.Definition.Id);
            Mark("grid-world", gridId.ToString());

            var conn = NetworkServer.connections.Values.FirstOrDefault(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient));
            if (conn == null) { Verdict("a client is connected", false); yield break; }
            long ownerId = ((PNPeer)conn.authenticationData).Owner;
            float cell = controller.Data.CellSize; var home = controller.Host.transform.position;
            // L: a table and a cup before the client has any copy of the world
            string late = PlaceSet(controller, Mathf.FloorToInt((home.x + 3) / cell), Mathf.FloorToInt((home.z + 3) / cell));
            Verdict("L: a table with a cup is placed before the client subscribes", late != null, late);
            if (late == null) yield break;
            Mark("L", late);
            Manager.SubscribeWorld(conn, grid);
            yield return Wait("c1 grid ready", () => Has("c1-grid-ready"), 120); if (!Has("c1-grid-ready")) yield break;

            // the client's player goes into the world (the entry names the lobby character, as a mode would)
            EveEntityLoader body = null;
            yield return Wait("c1's player exists", () => (body = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == ownerId)) != null, 60);
            if (body == null) { Verdict("the host has c1's player", false); yield break; }
            var build = Manager.Worlds.Get(grid);
            var entry = build.Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
            entry.Character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString(); entry.Prefab = body.GetComponent<PNFactoryEntity>()?.Prototype;
            PNWorldTransferReceipt receipt = null;
            // The sandbox test worlds give bodies skill sync (plan 0.21), so bodies from the lobby are replaced there.
            foreach (var template in new[] { null, PNRunDirector.PlayerRole })
            {
                try { receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template)); }
                catch (Exception error) { Verdict("c1's player is transferred into the world", false, error.Message); yield break; }
                yield return Wait("transfer finished", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
                if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
            }
            Verdict("c1's player is transferred into the world", receipt.State == PNWorldTransferState.Completed, receipt.State + " " + receipt.Error);
            if (receipt.State != PNWorldTransferState.Completed) yield break;
            body = EveRegistrySession.Context.Entities.Snapshot(grid).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == ownerId);
            if (body == null) { Verdict("c1's body is in the world", false); yield break; }
            Mark("in-grid");
            yield return Wait("c1 in grid", () => Has("c1-in-grid"), 120); if (!Has("c1-in-grid")) yield break;
            yield return Wait("c1 L", () => Has("c1-L"), 60);
            var at = body.transform.position;

            // A: a second set near the client's player
            string second = PlaceSet(controller, Mathf.FloorToInt((at.x - 4) / cell), Mathf.FloorToInt(at.z / cell));
            Verdict("A: a second table with a cup is placed near the client", second != null, second);
            if (second == null) yield break;
            Mark("A", second);
            yield return Wait("c1 A", () => Has("c1-A"), 60);

            // B: the second table is broken: the cup falls (broken after it), the table's loot is rolled
            var s = second.Split(' ').Select(int.Parse).ToArray();
            var drops = EveRegistrySession.IsReady ? PNDropService.Of(EveRegistrySession.Context) : null; int rolled = drops?.Rolled ?? 0;
            bool broke = controller.Placements.Break(s[0]);
            Verdict("B: breaking the table on the host takes the cup on it", broke && controller.Placements.Get(s[0]) == null && controller.Placements.Get(s[1]) == null && fell.Contains(s[1] + ":" + Cup), string.Join(",", fell));
            Verdict("B: the broken table's loot is rolled once (the cup has none)", drops == null || drops.Rolled == rolled + 1, drops == null ? "no drops" : (drops.Rolled - rolled).ToString());
            Mark("B");
            yield return Wait("c1 B", () => Has("c1-B"), 60);

            // C: the first table is taken away (not broken): its cup goes too
            var l = late.Split(' ').Select(int.Parse).ToArray();
            bool removed = controller.Placements.Remove(l[0]);
            Verdict("C: taking the first table away takes its cup", removed && controller.Placements.Get(l[1]) == null && fell.Contains(l[1] + ":" + Cup), string.Join(",", fell));
            Mark("C");
            yield return Wait("c1 C", () => Has("c1-C"), 60);
            yield return Wait("c1 finished", () => Has("c1-finished"), 120);
            Mark("host-done");
            yield return new WaitForSeconds(1f);
        }

        // ------------------------------------------------------------------------------------------------ client
        private EveWorldContext Replica() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
        private PNGridPlacements Copy => Grid(Replica())?.Placements;
        private bool Holds(string set, out string detail)
        {
            var s = set.Split(' ').Select(int.Parse).ToArray(); var p = Copy;
            var t = p?.Get(s[0]); var c = p?.Get(s[1]);
            detail = t == null ? "no table" : c == null ? "no cup" : "cup " + c.Definition.Id + " fine " + c.Fine + " small " + c.IsSmall;
            return t != null && c != null && t.Definition.Id.ToString() == Table.ToString() && c.Definition.Id.ToString() == Cup.ToString() && c.IsSmall && c.Fine.HasValue && c.Fine.Value.X == s[2] && c.Fine.Value.Z == s[3];
        }
        private bool Gone(string set) { var s = set.Split(' ').Select(int.Parse).ToArray(); var p = Copy; return p != null && p.Get(s[0]) == null && p.Get(s[1]) == null; }

        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady, 120, v => inLobby = v);
            Verdict("c1 joins the lobby", inLobby); if (!inLobby) yield break;
            Mark("c1-lobby", PNPlayerProfileService.PlayerId);
            yield return Wait("grid world offered", () => Has("grid-world"), 120);
            gridId = Guid.Parse(Read("grid-world"));
            bool ready = false; yield return Wait("grid replica ready", () => Manager.ClientWorldReady(gridId), 120, v => ready = v);
            Verdict("c1: the world copy becomes ready", ready); if (!ready) yield break;
            {
                long owner = EveRegistrySession.Context.LocalOwnerId ?? -1;
                var lobbyPlayer = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);
                var spawnEntry = Manager.Worlds.Get(Replica()).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).FirstOrDefault(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
                var proto = lobbyPlayer == null ? null : lobbyPlayer.GetComponent<PNFactoryEntity>()?.Prototype;
                if (spawnEntry != null && proto != null) { spawnEntry.Character = lobbyPlayer.LoadContext.Identity.CharacterId.IsValid ? lobbyPlayer.LoadContext.Identity.CharacterId.ToString() : lobbyPlayer.GetComponent<PNStat>().CharacterId.ToString(); spawnEntry.Prefab = proto; }
            }
            Mark("c1-grid-ready");
            yield return Wait("in-grid", () => Has("in-grid"), 300);
            EveEntityLoader mine = null;
            yield return Wait("own body in the copy", () => { long o = EveRegistrySession.Context.LocalOwnerId ?? -1; mine = EveRegistrySession.Context.Entities.Snapshot(Replica()).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == o); return mine != null; }, 120);
            Verdict("c1: its own body is in the world copy", mine != null); if (mine == null) yield break;
            Mark("c1-in-grid");
            Verdict("c1: its copy of the world never dislodges by itself", Copy != null && !Copy.Dislodges);
            yield return Wait("L", () => Has("L"), 60);
            string late = Read("L"), detail = null;
            bool seen = false; yield return Wait("L seen", () => seen = Holds(late, out detail), 30);
            Verdict("c1: L: the table and cup placed before it joined are in its copy, the cup small at the same fine position", seen, detail);
            Mark("c1-L");

            yield return Wait("A", () => Has("A"), 120);
            string second = Read("A");
            seen = false; yield return Wait("A seen", () => seen = Holds(second, out detail), 30);
            Verdict("c1: A: the second table and cup arrive with the cup's fine position", seen, detail);
            Mark("c1-A");

            yield return Wait("B", () => Has("B"), 120);
            bool gone = false; yield return Wait("B gone", () => gone = Gone(second), 30);
            Verdict("c1: B: the broken table and the fallen cup both leave its copy", gone);
            Verdict("c1: B: the first set is untouched", Holds(late, out detail), detail);
            Mark("c1-B");

            yield return Wait("C", () => Has("C"), 120);
            gone = false; yield return Wait("C gone", () => gone = Gone(late), 30);
            Verdict("c1: C: the table taken away and its cup both leave its copy", gone);
            Mark("c1-C");
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 60);
        }
    }
}
