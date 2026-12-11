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
    // EN: Two real Player processes for upgrading and socketing (Docs/ItemFoundationPlan.md IT8, plan 0.23). Active only with `--pn-forge-coop=<folder> --pn-forge-role=<host|c1> --pn-auto-start=hall`.
    //     Both players are moved into the sandbox test world. The host places a socket station, an anvil and a chest (copper ingots inside) beside the client and fills its bag (practice blade in the
    //     selected quick slot, ingots, red gems). The client, through its own bag screen: sees the upgrade button and price, upgrades the blade to +2 (the second level paid partly from the chest), is
    //     refused +3; opens the socket station through its interaction list, puts the blade in, sockets a gem by putting it on a socket, takes it out, sockets it again, is refused taking it out into a
    //     full bag, takes the blade back. The host checks the held attack (+2 levels, +1 gem), the refusals, a forced socket command with no station open and the spill of a broken station.
    // VI: Hai Player thật cho nâng cấp và khảm (IT8).
    public sealed class PNForgePlayChecks : MonoBehaviour
    {
        private string folder, role;
        private int passes, fails;
        private Guid gridId;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static readonly EveId Blade = EveId.Parse("project_n:practice_blade"), Ingot = EveId.Parse("project_n:copper_ingot"), Gem = EveId.Parse("project_n:red_gem"),
            Stone = EveId.Parse("project_n:stone_block"), Attack = EveId.Parse("project_n:attack_power"), Sockets = EveId.Parse("project_n:gem_sockets");
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private bool Has(string name) => File.Exists(Path.Combine(folder, name));
        private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
        private PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
        private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
        private static PNContainerService Containers => EveRegistrySession.IsReady ? PNContainerService.Of(EveRegistrySession.Context) : null;
        private static PNCraftService Craft => EveRegistrySession.IsReady ? PNCraftService.Of(EveRegistrySession.Context) : null;
        private static PNForgeService Forge => EveRegistrySession.IsReady ? PNForgeService.Of(EveRegistrySession.Context) : null;
        private void Say(string text) { log.Add(text); Debug.Log("ForgeCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-forge-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-forge-coop=") == null) return;
            var go = new GameObject("PNForgePlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNForgePlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-forge-coop="); role = Arg("--pn-forge-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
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
        private static string Describe(PNContainer c) => c == null ? "none" : string.Join(",", Enumerable.Range(0, c.Count).Where(i => c[i] != null).Select(i => i + ":" + c[i].Item + "x" + c[i].Count + (c[i].State.IsEmpty ? "" : c[i].State.ToString()) + (c[i].Contents.Count > 0 ? "+" + c[i].Contents.Sum(x => x.Slots.Count) + "gems" : "")));
        private static EveEntityLoader BodyIn(EveWorldContext world, long owner)
            => EveRegistrySession.Context.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);

        private static PNPlacedObject PlaceNear(PNGridWorldController controller, Vector3 at, string id, int width, int depth, HashSet<(int, int)> avoid)
        {
            var definition = EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse(id));
            var local = at - controller.Host.transform.position; float cell = controller.Data.CellSize;
            int px = Mathf.FloorToInt(local.x / cell), pz = Mathf.FloorToInt(local.z / cell);
            var offsets = new List<(int, int)>();
            for (int dx = -3; dx <= 3; dx++) for (int dz = -3; dz <= 3; dz++) offsets.Add((dx, dz));
            foreach (var (dx, dz) in offsets.OrderBy(o => o.Item1 * o.Item1 + o.Item2 * o.Item2))
            {
                int x = px + dx, z = pz + dz; bool covers = false;
                for (int i = 0; i < width && !covers; i++) for (int j = 0; j < depth && !covers; j++) if (x + i == px && z + j == pz || avoid.Contains((x + i, z + j))) covers = true;
                if (covers || !controller.Placements.CanPlace(definition, x, z, 0, out _)) continue;
                if (controller.Placements.TryPlace(definition, x, z, 0, out var placed, out _)) return placed;
            }
            return null;
        }

        // ------------------------------------------------------------------------------------------------ host
        private IEnumerator Host()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && Forge != null, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            Mark("host-lobby", me);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;
            string c1 = Read("c1-lobby").Trim();
            var containers = Containers; var craft = Craft; var forge = Forge; var registry = EveRegistrySession.Context.Registry;

            EveWorldContext grid = null;
            try { grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; }
            catch (Exception error) { Verdict("the host creates the sandbox test world", false, error.Message); yield break; }
            yield return Wait("grid world ready", () => grid.State == EveWorldState.Ready, 60);
            var controller = PNGridWorldController.Find(grid);
            Verdict("the sandbox test world is ready", grid.State == EveWorldState.Ready && controller != null && craft.IsEnabled(grid));
            if (controller == null) yield break;
            Mark("grid-world", gridId.ToString());

            var conn = NetworkServer.connections.Values.FirstOrDefault(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient));
            if (conn == null) { Verdict("a client is connected", false); yield break; }
            long ownerId = ((PNPeer)conn.authenticationData).Owner;
            Manager.SubscribeWorld(conn, grid);
            yield return Wait("c1 grid ready", () => Has("c1-grid-ready"), 120); if (!Has("c1-grid-ready")) yield break;

            EveEntityLoader body = null, own = null;
            yield return Wait("both players exist", () => (body = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == ownerId)) != null
                && (own = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0)) != null, 60);
            if (body == null || own == null) { Verdict("the host has both players", false); yield break; }
            var build = Manager.Worlds.Get(grid);
            var entry = build.Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
            entry.Character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString(); entry.Prefab = body.GetComponent<PNFactoryEntity>()?.Prototype;
            PNWorldTransferReceipt receipt = null;
            foreach (var template in new[] { null, PNRunDirector.PlayerRole })
            {
                try { receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body, own }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template)); }
                catch (Exception error) { Verdict("both players are transferred into the world", false, error.Message); yield break; }
                yield return Wait("transfer finished", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
                if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
            }
            Verdict("both players are transferred into the world", receipt.State == PNWorldTransferState.Completed, receipt.State + " " + receipt.Error);
            if (receipt.State != PNWorldTransferState.Completed) yield break;
            body = BodyIn(grid, ownerId); own = BodyIn(grid, 0);
            if (body == null || own == null) { Verdict("both bodies are in the world", false); yield break; }
            var bagKey = PNContainerService.BagOf(c1, grid);
            PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var b) ? b : null;
            bool bags = false; yield return Wait("bags", () => bags = Get(bagKey) != null, 20);
            Verdict("the client gets a bag", bags); if (!bags) yield break;
            yield return new WaitForSeconds(1f);
            var stat = body.GetComponent<PNStat>();
            double bare = stat.Evaluate(Attack);

            // The socket station nearest (its interaction reaches 1.6 m), then the anvil and the chest (within 3 m).
            var at = body.transform.position; var taken = new HashSet<(int, int)>();
            void Take(PNPlacedObject p) { if (p != null) for (int i = 0; i < p.CellsX; i++) for (int j = 0; j < p.CellsZ; j++) taken.Add((p.X + i, p.Z + j)); }
            var socketStation = PlaceNear(controller, at, "project_n:placeable_socket_station", 2, 1, taken); Take(socketStation);
            var anvil = PlaceNear(controller, at, "project_n:placeable_anvil", 1, 1, taken); Take(anvil);
            var chest = PlaceNear(controller, at, PNItemUseIds.ChestPlaceable.ToString(), 2, 1, taken); Take(chest);
            Verdict("a socket station, an anvil and a chest stand beside the client", socketStation != null && anvil != null && chest != null);
            if (socketStation == null || anvil == null || chest == null) yield break;
            var chestKey = PNItemUseService.ChestKeyOf(chest, grid);
            containers.OpenIn(chestKey, grid);
            var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(chestKey, PNItems.Create(registry, Ingot, 4), 0),
                new PNItemAdd(bagKey, PNItems.Create(registry, Blade, 1), 0), new PNItemAdd(bagKey, PNItems.Create(registry, Ingot, 3), 1), new PNItemAdd(bagKey, PNItems.Create(registry, Gem, 3), 2)));
            Verdict("the chest and the bag are filled", given.Ok, given.Refusal);
            Verdict("the host sees the anvil near the client", craft.StationsNear(grid, body.transform.position).Contains(PNForgeIds.Anvil), string.Join(",", craft.StationsNear(grid, body.transform.position)));
            double plain = 0; bool holding = false;
            yield return Wait("blade held", () => holding = Math.Abs((plain = stat.Evaluate(Attack)) - bare - 10) < .01, 20);
            Verdict("the plain blade in the selected slot adds its 10 attack", holding, "bare " + bare.ToString(Inv) + " held " + plain.ToString(Inv));
            Mark("in-grid", chest.EffectiveKey);
            yield return Wait("c1 in grid", () => Has("c1-in-grid"), 120); if (!Has("c1-in-grid")) yield break;

            // A: upgrading
            yield return Wait("c1 A", () => Has("c1-A"), 120);
            yield return new WaitForSeconds(.5f);
            var blade = Get(bagKey)[0];
            Verdict("A: the host upgraded the blade twice and refused the third", forge.Upgraded == 2 && PNUpgrades.Level(blade) == 2 && forge.LastRefusal == PNRefusalCodes.MissingIngredients && CountOf(Get(bagKey), Ingot) == 0 && CountOf(Get(chestKey), Ingot) == 1,
                "upgraded " + forge.Upgraded + " last=" + forge.LastRefusal + " bag " + Describe(Get(bagKey)) + " chest " + Describe(Get(chestKey)));
            double raised = 0; bool more = false; yield return Wait("+2 attack", () => more = Math.Abs((raised = stat.Evaluate(Attack)) - bare - 12) < .01, 10);
            Verdict("A: the +2 blade held adds 12 attack", more, raised.ToString(Inv));
            Mark("A");

            // B: socketing
            var station = registry.Stations().GetEffective(PNForgeIds.SocketStation);
            var stationKey = PNCraftService.StationKeyOf(socketStation, station, grid);
            yield return Wait("c1 B1", () => Has("c1-B1"), 120);
            Verdict("B: the gem went in, out and in again through the socket command", forge.Socketed == 2 && forge.Unsocketed == 1 && PNSockets.At(Get(stationKey)?[0], Sockets, 0)?.Item == Gem && CountOf(Get(bagKey), Gem) == 2,
                "socketed " + forge.Socketed + " unsocketed " + forge.Unsocketed + " station " + Describe(Get(stationKey)) + " bag " + Describe(Get(bagKey)));
            Verdict("B: nothing is held while the blade lies in the station", Math.Abs(stat.Evaluate(Attack) - bare) < .01, stat.Evaluate(Attack).ToString(Inv));
            // Fill every empty slot of the client's bag.
            var fillers = new List<int>(); var bag = Get(bagKey);
            for (int i = 0; i < bag.Count; i++) if (bag[i] == null) { containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(registry, Stone, 1), i))); fillers.Add(i); }
            // The gem stack still has room for a returning gem: fill it to its limit too, restored below.
            int gemSlot = SlotOf(Get(bagKey), Gem); var gems = Get(bagKey)[gemSlot];
            containers.World.Apply(new PNItemTransaction(new PNItemReplace(bagKey, gemSlot, gems, gems.WithCount(99))));
            Verdict("B: the client's bag is full", Enumerable.Range(0, bag.Count).All(i => Get(bagKey)[i] != null));
            Mark("full");
            yield return Wait("c1 B2", () => Has("c1-B2"), 60);
            yield return new WaitForSeconds(.5f);
            Verdict("B: taking a gem out into a full bag is refused and the gem stays", forge.Unsocketed == 1 && forge.LastRefusal != null && PNSockets.At(Get(stationKey)?[0], Sockets, 0) != null, "last=" + forge.LastRefusal);
            foreach (var i in fillers) containers.World.Apply(new PNItemTransaction(new PNItemRemove(bagKey, i, 1, Stone)));
            containers.World.Apply(new PNItemTransaction(new PNItemReplace(bagKey, gemSlot, Get(bagKey)[gemSlot], gems)));
            Mark("emptied");
            yield return Wait("c1 B3", () => Has("c1-B3"), 60);
            double socketed = 0; bool gemmed = false; yield return Wait("gem attack", () => gemmed = Math.Abs((socketed = stat.Evaluate(Attack)) - bare - 17) < .01, 10);
            Verdict("B: back in the hand, the +2 blade with a red gem adds 17 attack", gemmed, socketed.ToString(Inv) + " bag " + Describe(Get(bagKey)));
            yield return Wait("c1 B4", () => Has("c1-B4"), 60);
            yield return new WaitForSeconds(1f);
            Verdict("B: a socket command with no station open is refused", forge.LastRefusal == PNRefusalCodes.NoStationOpen && forge.Socketed == 2, "last=" + forge.LastRefusal);

            // C: a broken socket station spills the item in its slot, gems and level inside it.
            var spare = PNSockets.Insert(PNUpgrades.WithLevel(PNItems.Create(registry, Blade), 1), Sockets, 1, PNItems.Create(registry, Gem));
            var put = containers.World.Apply(new PNItemTransaction(new PNItemAdd(stationKey, spare, 0)));
            var drops = PNDropService.Of(EveRegistrySession.Context);
            controller.Placements.Break(socketStation.Id);
            yield return new WaitForSeconds(2f);
            // The spilled blade may lie on the ground or already be picked up by a player standing beside it.
            bool Spare(PNItemStack s) => s != null && s.Item.ToString() == Blade.ToString() && PNUpgrades.Level(s) == 1 && PNSockets.At(s, Sockets, 1)?.Item.ToString() == Gem.ToString();
            bool InBag(PNContainerKey key) { var c = Get(key); if (c == null) return false; for (int i = 0; i < c.Count; i++) if (Spare(c[i])) return true; return false; }
            bool found = drops.ListOf(grid).All.Any(x => Spare(x.Stack)) || InBag(bagKey) || InBag(PNContainerService.BagOf(me, grid));
            Verdict("C: a broken socket station spills the item it held, level and gem inside, and its container goes",
                put.Ok && found && !containers.World.TryGet(stationKey, out _), "put " + put.Ok + " " + put.Refusal + " found " + found + " container " + containers.World.TryGet(stationKey, out _) + " bag " + Describe(Get(bagKey)));
            Mark("C");
            yield return Wait("c1 finished", () => Has("c1-finished"), 120);
            Say("upgraded " + forge.Upgraded + ", socketed " + forge.Socketed + ", unsocketed " + forge.Unsocketed);
            Mark("host-done");
            yield return new WaitForSeconds(1f);
        }

        // ------------------------------------------------------------------------------------------------ client
        private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        private static object BagView()
        {
            var ui = FindAnyObjectByType<PNUiRuntime>();
            return ui == null ? null : typeof(PNUiRuntime).GetProperty("Bag", Any)?.GetValue(ui);
        }
        private static T ViewGet<T>(string property, T otherwise)
        {
            var view = BagView();
            return view != null && view.GetType().GetProperty(property, Any)?.GetValue(view) is T value ? value : otherwise;
        }
        private static object ViewCall(string method, params object[] args)
        {
            var view = BagView();
            var found = view?.GetType().GetMethods(Any).FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
            return found?.Invoke(view, args);
        }
        private EveWorldContext Replica() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;

        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady && Forge != null, 120, v => inLobby = v);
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
            yield return Wait("in-grid", () => Has("in-grid"), 300); if (!Has("in-grid")) yield break;
            EveEntityLoader mine = null;
            yield return Wait("own body in the copy", () => { mine = BodyIn(Replica(), EveRegistrySession.Context.LocalOwnerId ?? -1); return mine != null; }, 120);
            Verdict("c1: its own body is in the world copy", mine != null); if (mine == null) yield break;
            var containers = Containers; var world = Replica(); long ownerSelf = EveRegistrySession.Context.LocalOwnerId ?? -1;
            var bagKey = PNContainerService.BagOf(me, world);
            var chestKey = PNContainerService.ChestOf(Read("in-grid").Trim(), world);
            PNContainer Get(PNContainerKey key) => containers.Replica != null && containers.Replica.TryGet(key, out var b) ? b : null;
            bool got = false; yield return Wait("bag copy", () => got = CountOf(Get(bagKey), Blade) == 1 && CountOf(Get(bagKey), Gem) == 3, 30);
            Verdict("c1: its bag arrives", got, Describe(Get(bagKey))); if (!got) yield break;
            ViewCall("Open");
            ViewCall("Look", "bag", 0);
            bool button = false; yield return Wait("upgrade button", () => button = ViewGet("UpgradeShown", false) && ViewGet("DetailText", "").Contains("+1"), 20);
            Verdict("c1: A: near the anvil the blade's details show the upgrade button and the price of +1", button, ViewGet("DetailText", ""));
            Mark("c1-in-grid");

            // A
            ViewCall("Upgrade", 0);
            bool one = false; yield return Wait("+1", () => one = PNUpgrades.Level(Get(bagKey)[0]) == 1 && CountOf(Get(bagKey), Ingot) == 1, 20);
            Verdict("c1: A: +1 takes 2 ingots from its bag", one, Describe(Get(bagKey)));
            ViewCall("Upgrade", 0);
            bool two = false; yield return Wait("+2", () => two = PNUpgrades.Level(Get(bagKey)[0]) == 2 && CountOf(Get(bagKey), Ingot) == 0 && CountOf(Get(chestKey), Ingot) == 1, 20);
            Verdict("c1: A: +2 takes its last ingot and three from the chest", two, Describe(Get(bagKey)) + " chest " + Describe(Get(chestKey)));
            yield return new WaitForSeconds(.3f);
            Verdict("c1: A: the slot shows +2 in its corner and the name its level", ViewGet("DetailName", "").EndsWith("+2") && (ViewCall("MarkOf", 0) as string) == "+2", ViewGet("DetailName", "") + " / " + ViewCall("MarkOf", 0));
            ViewCall("Upgrade", 0);
            yield return new WaitForSeconds(1f);
            Verdict("c1: A: +3 without 6 ingots changes nothing", PNUpgrades.Level(Get(bagKey)[0]) == 2, Describe(Get(bagKey)));
            Mark("c1-A");
            yield return Wait("A", () => Has("A"), 60);

            // B: the socket station, through the interaction list
            var scanner = new PNInteractionScanner();
            bool offered = false;
            yield return Wait("socket station in the list", () =>
            {
                scanner.Refresh(Game, mine);
                for (int i = 0; i < scanner.Entries.Count; i++) if (scanner.Entries[i].LabelKey.EndsWith("open_socket_station", StringComparison.Ordinal)) { scanner.Select(i); return offered = scanner.Entries[i].Usable; }
                return false;
            }, 20);
            Verdict("c1: B: the socket station is in its interaction list", offered, "entries " + string.Join(",", scanner.Entries.Select(x => x.LabelKey)));
            if (offered) scanner.UseSelected(Game);
            PNContainer station = null; bool opened = false; yield return Wait("station open", () => opened = (station = containers.Opened(ownerSelf).FirstOrDefault()) != null && station.Count == 1, 20);
            Verdict("c1: B: opening it sends its one slot", opened, opened ? station.Key.ToString() : "none");
            if (!opened) { Mark("c1-B1"); Mark("c1-B2"); Mark("c1-B3"); Mark("c1-B4"); Mark("c1-finished"); yield break; }
            var stationKey = station.Key;
            bool onScreen = false; yield return Wait("station screen", () => onScreen = ViewGet("IsOpen", false) && ViewGet("HasChest", false), 10);
            Verdict("c1: B: the bag screen shows the station's slot, and with nothing in it no sockets", onScreen && ViewGet("SocketsShown", 0) == -1);
            ViewCall("Click", "bag", 0, 0, false, false); ViewCall("Click", "chest", 0, 0, false, false);
            bool inside = false; yield return Wait("blade in the station", () => inside = Get(stationKey)?[0]?.Item == Blade && ViewGet("SocketsShown", 0) == 2, 20);
            Verdict("c1: B: the blade goes in and its two sockets show beside it", inside, Describe(Get(stationKey)) + " sockets " + ViewGet("SocketsShown", 0));
            int gemSlot = SlotOf(Get(bagKey), Gem);
            ViewCall("Click", "bag", gemSlot, 0, false, false); ViewCall("Click", "socket", 0, 0, false, false);
            bool set = false; yield return Wait("gem in", () => set = (ViewCall("SocketGem", 0) as string) == Gem.ToString() && CountOf(Get(bagKey), Gem) == 2, 20);
            Verdict("c1: B: putting a gem on a socket sockets it", set, Describe(Get(stationKey)) + " bag " + Describe(Get(bagKey)));
            ViewCall("Click", "socket", 0, 0, false, false);
            bool outAgain = false; yield return Wait("gem out", () => outAgain = ViewCall("SocketGem", 0) == null && CountOf(Get(bagKey), Gem) == 3, 20);
            Verdict("c1: B: pressing a socket takes the gem back into the bag", outAgain, Describe(Get(stationKey)) + " bag " + Describe(Get(bagKey)));
            ViewCall("Click", "bag", SlotOf(Get(bagKey), Gem), 0, true, false);
            bool shifted = false; yield return Wait("gem in by shift", () => shifted = (ViewCall("SocketGem", 0) as string) == Gem.ToString() && CountOf(Get(bagKey), Gem) == 2, 20);
            Verdict("c1: B: Shift + click on a gem sockets it into the first empty socket", shifted, Describe(Get(stationKey)));
            Mark("c1-B1");
            yield return Wait("full", () => Has("full"), 60);
            yield return Wait("bag full copy", () => Enumerable.Range(0, Get(bagKey).Count).All(i => Get(bagKey)[i] != null), 20);
            ViewCall("Click", "socket", 0, 0, false, false);
            yield return new WaitForSeconds(1f);
            Verdict("c1: B: with a full bag the gem stays in its socket", (ViewCall("SocketGem", 0) as string) == Gem.ToString(), Describe(Get(stationKey)));
            Mark("c1-B2");
            yield return Wait("emptied", () => Has("emptied"), 60);
            yield return Wait("bag emptied copy", () => Get(bagKey)[0] == null, 20);
            ViewCall("Click", "chest", 0, 0, false, false); ViewCall("Click", "bag", 0, 0, false, false);
            bool back = false; yield return Wait("blade back", () => back = Get(bagKey)[0]?.Item == Blade && Get(stationKey)[0] == null && ViewGet("SocketsShown", 0) == -1, 20);
            Verdict("c1: B: the blade comes back to the selected slot with its level and gem", back && PNUpgrades.Level(Get(bagKey)[0]) == 2 && PNSockets.At(Get(bagKey)[0], Sockets, 0)?.Item == Gem, Describe(Get(bagKey)));
            ViewCall("Look", "bag", 0);
            yield return new WaitForSeconds(.3f);
            Verdict("c1: B: its details list the gem", ViewGet("DetailText", "").Contains(PNLocalization.Text("project_n:item.red_gem.name")), ViewGet("DetailText", ""));
            Mark("c1-B3");
            ViewCall("Close");
            yield return Wait("closed", () => !containers.Opened(ownerSelf).Any(), 10);
            Game.Sync.Send(PNSyncTarget.Session, PNForgeIds.SocketCommand, new JObject { ["socket"] = 1, ["gem"] = SlotOf(Get(bagKey), Gem) });
            yield return new WaitForSeconds(1f);
            Verdict("c1: B: a socket command with the station closed changes nothing", CountOf(Get(bagKey), Gem) == 2 && PNSockets.Of(Get(bagKey)[0], Sockets).Slots.Count == 1, Describe(Get(bagKey)));
            Mark("c1-B4");
            yield return Wait("C", () => Has("C"), 60);
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 120);
        }
    }
}
