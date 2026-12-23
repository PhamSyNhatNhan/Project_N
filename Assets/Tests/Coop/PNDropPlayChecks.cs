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
    // EN: Two real Player processes for drops (Docs/ItemFoundationPlan.md IT3). Active only with `--pn-drop-coop=<folder> --pn-drop-role=<host|c1> --pn-auto-start=hall`.
    //     The host opens a roguelite lobby, the client joins; the host creates the sandbox test world (it keeps drops), subscribes the client and moves the client's player into it. Then, on the host:
    //     a stack beyond reach (the client sees it, its view draws it, a pickup request from too far is refused), a stack within reach (the request takes it into the client's bag), a stack at its feet
    //     (taken by itself), a stack reserved for the host (never taken, never offered as taken), a private stack of the host (never sent), a share-each table (one private share for the client),
    //     a loot crate broken (its table drops), a Starkeeper killed (its `body.loot` drops), and the client throwing items out of its bag. The processes talk through small files.
    // VI: Hai Player thật cho đồ rơi (IT3). Chỉ chạy với `--pn-drop-coop=<thư mục> --pn-drop-role=<host|c1> --pn-auto-start=hall`.
    public sealed class PNDropPlayChecks : MonoBehaviour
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
        private void Say(string text) { log.Add(text); Debug.Log("DropCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-drop-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-drop-coop=") == null) return;
            var go = new GameObject("PNDropPlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNDropPlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-drop-coop="); role = Arg("--pn-drop-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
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

        // ------------------------------------------------------------------------------------------------ host
        private IEnumerator Host()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && Drops != null, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            Mark("host-lobby", me);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;
            string c1 = Read("c1-lobby").Trim();
            var drops = Drops; var containers = Containers;
            Verdict("the host's drop endpoint is the session's service", Manager.DropEndpoint == drops);

            EveWorldContext grid = null;
            try { grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; }
            catch (Exception error) { Verdict("the host creates the sandbox test world", false, error.Message); yield break; }
            yield return Wait("grid world ready", () => grid.State == EveWorldState.Ready, 60);
            var list = drops.ListOf(grid); var controller = PNGridWorldController.Find(grid);
            Verdict("the sandbox test world keeps a drop list on the host", grid.State == EveWorldState.Ready && list != null && controller != null);
            if (list == null || controller == null) yield break;
            Verdict("a lobby world keeps no drops (roguelite rooms drop nothing)", PNLocalWorldContext.Current?.World != null && drops.ListOf(PNLocalWorldContext.Current.World) == null);
            Mark("grid-world", gridId.ToString());

            var conn = NetworkServer.connections.Values.FirstOrDefault(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient));
            if (conn == null) { Verdict("a client is connected", false); yield break; }
            long ownerId = ((PNPeer)conn.authenticationData).Owner;
            // L: two stacks already lie in the world before the client has any copy of it (a late joiner); they must come with the first image.
            var lateAt = controller.Host.transform.position + new Vector3(3f, 0f, 3f);
            bool lateMade = drops.Spawn(grid, Stack(Wood, 3), lateAt) & drops.Spawn(grid, Stack(Torch, 2), lateAt + new Vector3(1f, 0f, 0f));
            Verdict("L: two stacks lie in the world before the client subscribes", lateMade && list.Count >= 2, list.Count + " " + Describe(list.All));
            Mark("L", string.Join(",", list.All.Select(d => d.Id)));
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
            yield return new WaitForSeconds(1f);
            var at = body.transform.position;
            var bagKey = PNContainerService.BagOf(c1, grid);
            PNContainer Bag() => containers.World != null && containers.World.TryGet(bagKey, out var b) ? b : null;
            PNItemStack Stack(EveId item, int count) => PNItems.Create(EveRegistrySession.Context.Registry, item, count);

            // A: beyond reach (6 m): seen and drawn by the client; a pickup request from there is refused
            var far = list.Add(Stack(Wood, 5), at.x + 6, at.y, at.z, drops.Now);
            Mark("A", far.Id.ToString());
            yield return Wait("c1 A", () => Has("c1-A"), 60);
            yield return new WaitForSeconds(1f);
            Verdict("A: a pickup asked from 6 m away is refused (the drop stays, the bag is empty)", list.Get(far.Id) != null && CountOf(Bag(), Wood) <= 0, Describe(list.All) + " / " + Describe(Bag()));

            // B: within reach (2 m, outside the automatic radius): the request takes it
            var near = list.Add(Stack(Wood, 3), at.x + 2, at.y, at.z, drops.Now);
            Mark("B", near.Id.ToString());
            bool taken = false; yield return Wait("B taken", () => taken = list.Get(near.Id) == null && CountOf(Bag(), Wood) == 3, 20);
            Verdict("B: a pickup asked within reach puts the stack into the client's bag", taken, Describe(list.All) + " / " + Describe(Bag()));
            Mark("B-done");

            // C: at its feet, through the service (spread a little): taken by itself after the pickup delay
            drops.Spawn(grid, Stack(Potion, 2), at);
            bool auto = false; yield return Wait("C auto", () => auto = CountOf(Bag(), Potion) == 2 && !list.All.Any(d => d.Stack.Item.ToString() == Potion.ToString()), 20);
            Verdict("C: a stack at the client's feet is taken into its bag by itself", auto, Describe(list.All) + " / " + Describe(Bag()));
            Mark("C");

            // D: reserved for the host for 30 s, at the client's feet: the client may not take it; E: a private stack of the host: never sent to the client
            var mine = list.Add(Stack(Torch, 1), at.x, at.y, at.z + .3f, drops.Now, me, 30);
            var hidden = list.Add(Stack(Stone, 4), at.x + 3, at.y, at.z, drops.Now, me, 0, true);
            yield return new WaitForSeconds(3f);
            Verdict("D: a stack reserved for another person stays at the client's feet", list.Get(mine.Id) != null && CountOf(Bag(), Torch) <= 0, Describe(list.All));
            Mark("DE", mine.Id + " " + hidden.Id);
            yield return Wait("c1 DE", () => Has("c1-DE"), 60);
            list.Remove(mine.Id); list.Remove(hidden.Id);

            // F: a share-each table rolls one private share for each person in the world (only the client here)
            int before = list.Count;
            // Far from the crate of G, which counts what lies within 1.5 m of it.
            int rolled = drops.Roll(grid, EveId.Parse("project_n:loot.test_each"), at + new Vector3(0, 0, 6), null);
            var shares = list.All.Where(d => d.Private).ToList();
            Verdict("F: a share-each table gives a private share to the person in the world", rolled == 1 && shares.Count == 1 && shares[0].Owner == c1, rolled + " " + Describe(list.All));
            Mark("F");
            yield return Wait("c1 F", () => Has("c1-F"), 60);

            // G: a loot crate placed and broken drops its table where it stood
            var data = controller.Data; float cell = data.CellSize; int cx = Mathf.FloorToInt((at.x - 8) / cell), cz = Mathf.FloorToInt(at.z / cell);
            PNPlacedObject crate = null; string reason = null;
            EveRegistrySession.Context.Registry.Instances().TryGet(PNPlaceableIds.LootCrate, out var crateDefinition);
            for (int dz = 0; dz < 8 && crate == null; dz++) if (crateDefinition is PNPlaceableDefinition d && !data.IsSolid(cx, cz + dz)) controller.Placements.TryPlace(d, cx, cz + dz, 0, out crate, out reason);
            Verdict("G: the loot crate is registered and placed", crate != null, reason);
            if (crate != null)
            {
                int beforeCrate = list.Count, rolledCrate = drops.Rolled;
                bool broke = controller.Placements.Break(crate.Id);
                var spot = new Vector2((crate.X + .5f) * cell, (crate.Z + .5f) * cell);
                int made = list.All.Count(d => (new Vector2(d.X, d.Z) - spot).magnitude < 1.5f);
                // The table may roll nothing (an entry's chance); what it made must lie where the crate stood.
                Verdict("G: breaking the crate rolls its table where it stood", broke && drops.Rolled == rolledCrate + 1 && list.Count - beforeCrate == made, "made " + made + " " + Describe(list.All));
                Mark("G", spot.x.ToString(Inv) + " " + at.y.ToString(Inv) + " " + spot.y.ToString(Inv) + " " + made);
            }
            else Mark("G", "none");
            yield return Wait("c1 G", () => Has("c1-G"), 60);

            // H: a Starkeeper in the world (it carries PNLootSource there) dies: its body.loot table drops where it fell
            var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starkeeper", World = grid, WorldIncarnation = grid.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "dropcoop:enemy", EntityKey = "", Position = at + new Vector3(0, 0, 10f) };
            EveEntityLoader enemy = null;
            try { PNEntityHosts.For(EveRegistrySession.Context).TrySpawn(request, null, null, error => Debug.LogException(error)); } catch (Exception error) { Say("spawn threw " + error.Message); }
            yield return Wait("enemy", () => (enemy = EveRegistrySession.Context.Entities.Snapshot(grid).FirstOrDefault(x => x.IsReady && x.GetComponent<PNStat>()?.CharacterDefinitionId == "project_n:starkeeper")) != null, 30);
            Verdict("H: the Starkeeper in a loot world carries the loot source", enemy != null && enemy.GetComponent<PNLootSource>() != null);
            if (enemy != null)
            {
                var stat = enemy.GetComponent<PNStat>(); var fell = enemy.transform.position; int beforeKill = list.Count; int rolledBefore = drops.Rolled;
                for (int i = 0; i < 20 && !stat.IsDead; i++) stat.ReceiveDamage(stat.CreateDamage(1e6, false, PNContentIds.Physical));
                yield return new WaitForSeconds(.5f);
                Verdict("H: the Starkeeper dies and its table is rolled where it fell", stat == null || stat.IsDead, "dead=" + (stat == null || stat.IsDead));
                int made = list.All.Count(d => (new Vector2(d.X, d.Z) - new Vector2(fell.x, fell.z)).magnitude < 1.5f);
                Verdict("H: its table is rolled once and what it made lies where it fell", drops.Rolled == rolledBefore + 1 && list.Count - beforeKill == made, "rolled " + (drops.Rolled - rolledBefore) + " made " + made + " " + Describe(list.All));
                Mark("H", V(fell) + " " + made);
                yield return Wait("c1 H", () => Has("c1-H"), 60);
            }
            else Mark("H", "none");

            // I: the client throws two wood from its bag; they lie in front of it
            int thrownBefore = drops.Thrown;
            Mark("I");
            bool thrown = false; yield return Wait("I thrown", () => thrown = drops.Thrown == thrownBefore + 2 && CountOf(Bag(), Wood) == 1, 20);
            Verdict("I: the client's throw takes two wood out of its bag onto the ground", thrown, Describe(Bag()) + " / " + Describe(list.All));
            yield return Wait("c1 I", () => Has("c1-I"), 60);

            yield return Wait("c1 finished", () => Has("c1-finished"), 120);
            Say("channel: " + Manager.DropPacketsSent + " packets, " + Manager.DropBytesSent + " bytes, largest " + Manager.DropLargestPacket + "; list " + list.Count + "; picked up " + drops.PickedUp);
            Mark("host-done");
            yield return new WaitForSeconds(1f);
        }

        // ------------------------------------------------------------------------------------------------ client
        private EveWorldContext Replica() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
        private PNDropReplica Copies => Drops?.ReplicaIfAny(gridId);
        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady && Drops != null, 120, v => inLobby = v);
            Verdict("c1 joins the lobby", inLobby); if (!inLobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            Mark("c1-lobby", me);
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
            var containers = Containers; var world = Replica();
            var bagKey = PNContainerService.BagOf(me, world);
            PNContainer Bag() => containers.Replica != null && containers.Replica.TryGet(bagKey, out var b) ? b : null;
            PNDropView View() => UnityEngine.Object.FindObjectsByType<PNDropView>(FindObjectsSortMode.None).FirstOrDefault();
            void Pick(int id) => Game.Sync.Send(PNSyncTarget.Session, PNDropIds.PickupCommand, new JObject { ["id"] = id });

            // L: the stacks that lay there before this client joined
            yield return Wait("L", () => Has("L"), 60);
            var lateIds = Read("L").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
            bool lateSeen = false; yield return Wait("L seen", () => lateSeen = lateIds.Count >= 2 && Copies != null && lateIds.All(id => Copies.Get(id) != null), 20);
            Verdict("c1: L: the stacks that lay there before it joined are in its copy with the right items and counts", lateSeen && lateIds.Select(id => Copies.Get(id)).Any(d => d.Stack.Item.ToString() == Wood.ToString() && d.Stack.Count == 3) && lateIds.Select(id => Copies.Get(id)).Any(d => d.Stack.Item.ToString() == Torch.ToString() && d.Stack.Count == 2), Describe(Copies));

            // A
            yield return Wait("A", () => Has("A"), 120);
            int far = int.Parse(Read("A").Trim());
            bool seen = false; yield return Wait("A seen", () => seen = Copies?.Get(far) != null, 20);
            Verdict("c1: A: the drop beyond reach arrives in its copy as 5 wood", seen && Copies.Get(far).Stack.Count == 5 && Copies.Get(far).Stack.Item.ToString() == Wood.ToString(), Describe(Copies));
            bool drawn = false; yield return Wait("A drawn", () => drawn = View() != null && View().ShownCount >= 1, 10);
            Verdict("c1: A: its view draws the drop", drawn, View() == null ? "no view" : View().ShownCount + " shown");
            // past the pickup delay, so only the distance refuses it
            yield return new WaitForSeconds((float)PNDropLimits.PickupDelaySeconds + .4f);
            Pick(far);
            Mark("c1-A");

            // B
            yield return Wait("B", () => Has("B"), 60);
            int near = int.Parse(Read("B").Trim());
            yield return Wait("B seen", () => Copies?.Get(near) != null, 20);
            // a request before the pickup delay is refused like any other; this one waits it out
            yield return new WaitForSeconds((float)PNDropLimits.PickupDelaySeconds + .4f);
            Pick(near);
            bool gotB = false; yield return Wait("B in bag", () => gotB = CountOf(Bag(), Wood) == 3 && Copies.Get(near) == null, 20);
            Verdict("c1: B: its pickup request brings 3 wood into its bag copy and the drop leaves its copy", gotB, Describe(Bag()) + " / " + Describe(Copies));
            yield return Wait("B done", () => Has("B-done"), 60);

            // C
            yield return Wait("C", () => Has("C"), 60);
            bool gotC = false; yield return Wait("C in bag", () => gotC = CountOf(Bag(), Potion) == 2 && !Copies.All.Any(d => d.Stack.Item.ToString() == Potion.ToString()), 20);
            Verdict("c1: C: the potions at its feet come into its bag by themselves", gotC, Describe(Bag()) + " / " + Describe(Copies));

            // D / E
            yield return Wait("DE", () => Has("DE"), 60);
            var de = Read("DE").Trim().Split(' '); int reserved = int.Parse(de[0]), hidden = int.Parse(de[1]);
            yield return new WaitForSeconds(1f);
            Verdict("c1: D: the stack reserved for the host is seen but not taken", Copies.Get(reserved) != null && CountOf(Bag(), Torch) <= 0, Describe(Copies));
            Verdict("c1: E: the host's private stack is never sent", Copies.Get(hidden) == null, Describe(Copies));
            Mark("c1-DE");

            // F
            yield return Wait("F", () => Has("F"), 60);
            bool share = false; yield return Wait("F seen", () => share = Copies.All.Count(d => d.Stack.Item.ToString() == Stone.ToString() && d.Stack.Count == 3) == 1, 20);
            Verdict("c1: F: its own share of the share-each table arrives", share, Describe(Copies));
            Mark("c1-F");

            // G
            yield return Wait("G", () => Has("G"), 60);
            if (Read("G").Trim() != "none")
            {
                var c = P(Read("G")); int made = int.Parse(Read("G").Trim().Split(' ')[3]);
                bool crate = false; yield return Wait("G seen", () => crate = Copies.All.Count(d => (new Vector2(d.X, d.Z) - new Vector2(c.x, c.z)).magnitude < 1.5f) == made, 20);
                Verdict("c1: G: the broken crate's drops (" + made + ") arrive where it stood", crate, Describe(Copies));
            }
            Mark("c1-G");

            // H
            yield return Wait("H", () => Has("H"), 90);
            if (Read("H").Trim() != "none")
            {
                var f = P(Read("H")); int made = int.Parse(Read("H").Trim().Split(' ')[3]);
                bool loot = false; yield return Wait("H seen", () => loot = Copies.All.Count(d => (new Vector2(d.X, d.Z) - new Vector2(f.x, f.z)).magnitude < 1.5f) == made, 20);
                Verdict("c1: H: the Starkeeper's drops (" + made + ") arrive where it fell", loot, Describe(Copies));
            }
            Mark("c1-H");

            // I: throw two wood
            yield return Wait("I", () => Has("I"), 60);
            var bag = Bag(); int slot = bag == null ? -1 : SlotOf(bag, Wood);
            int knownBefore = Copies.Count;
            Game.Sync.Send(PNSyncTarget.Session, PNDropIds.ThrowCommand, new JObject { ["slot"] = slot, ["count"] = 2 });
            bool threw = false; yield return Wait("thrown", () => threw = CountOf(Bag(), Wood) == 1 && Copies.All.Any(d => d.Stack.Item.ToString() == Wood.ToString() && d.Stack.Count == 2 && (new Vector2(d.X, d.Z) - new Vector2(mine.transform.position.x, mine.transform.position.z)).magnitude < 2.5f), 20);
            Verdict("c1: I: two wood leave its bag and lie in front of it", threw, Describe(Bag()) + " / " + Describe(Copies));
            Mark("c1-I");
            Say("copies: " + Copies.Count + ", packets received " + Copies.PacketsReceived + ", view shows " + (View()?.ShownCount ?? -1));
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 120);
        }
    }
}
