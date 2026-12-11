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
    // EN: Two real Player processes for crafting (Docs/ItemFoundationPlan.md IT7, plan 0.22). Active only with `--pn-craft-coop=<folder> --pn-craft-role=<host|c1> --pn-auto-start=hall`.
    //     Both players are moved into the sandbox test world. The host places a chest holding wood, a workbench and a furnace beside the client and fills the client's bag. The client, through its own bag screen:
    //     sees the hand and workbench recipes (not the furnace's), counts the chest's wood, crafts one torch, a batch of crates and a workbench by hand, opens the furnace through its interaction list, puts ore in,
    //     watches the bar and the ingots come out, takes them and crafts the helmet; a craft it cannot pay is refused. The host checks the counts, the chest, the save section of the furnace and the spill of a broken one.
    // VI: Hai Player thật cho chế tạo (IT7).
    public sealed class PNCraftPlayChecks : MonoBehaviour
    {
        private string folder, role;
        private int passes, fails;
        private Guid gridId;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static readonly EveId Wood = EveId.Parse("project_n:wood"), Stone = EveId.Parse("project_n:stone_block"), Torch = EveId.Parse("project_n:torch"), Crate = EveId.Parse("project_n:wooden_crate"),
            Ore = EveId.Parse("project_n:copper_ore"), Ingot = EveId.Parse("project_n:copper_ingot"), Helmet = EveId.Parse("project_n:copper_helmet"), Bench = EveId.Parse("project_n:workbench");
        private const string RTorch = "project_n:recipe.torch", RCrate = "project_n:recipe.wooden_crate", RBench = "project_n:recipe.workbench", RHelmet = "project_n:recipe.copper_helmet", RFurnace = "project_n:recipe.furnace", RIngot = "project_n:recipe.copper_ingot";
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private bool Has(string name) => File.Exists(Path.Combine(folder, name));
        private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
        private PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
        private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
        private static PNContainerService Containers => EveRegistrySession.IsReady ? PNContainerService.Of(EveRegistrySession.Context) : null;
        private static PNCraftService Craft => EveRegistrySession.IsReady ? PNCraftService.Of(EveRegistrySession.Context) : null;
        private static PNItemUseService ItemUse => EveRegistrySession.IsReady ? PNItemUseService.Of(EveRegistrySession.Context) : null;
        private void Say(string text) { log.Add(text); Debug.Log("CraftCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-craft-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-craft-coop=") == null) return;
            var go = new GameObject("PNCraftPlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNCraftPlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-craft-coop="); role = Arg("--pn-craft-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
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
        private static int FreeSlot(PNContainer c) { for (int i = 0; i < c.Count; i++) if (c[i] == null) return i; return -1; }
        private static string Describe(PNContainer c) => c == null ? "none" : string.Join(",", Enumerable.Range(0, c.Count).Where(i => c[i] != null).Select(i => i + ":" + c[i].Item + "x" + c[i].Count));
        private static EveEntityLoader BodyIn(EveWorldContext world, long owner)
            => EveRegistrySession.Context.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);

        // A cell near the body where the thing fits (not the body's own cell), nearest first.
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
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && Craft != null, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            Mark("host-lobby", me);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;
            string c1 = Read("c1-lobby").Trim();
            var containers = Containers; var craft = Craft; var registry = EveRegistrySession.Context.Registry;
            Verdict("a lobby crafts nothing", !craft.IsEnabled(PNLocalWorldContext.Current?.World));

            EveWorldContext grid = null;
            try { grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; }
            catch (Exception error) { Verdict("the host creates the sandbox test world", false, error.Message); yield break; }
            yield return Wait("grid world ready", () => grid.State == EveWorldState.Ready, 60);
            var controller = PNGridWorldController.Find(grid);
            Verdict("the sandbox test world crafts", grid.State == EveWorldState.Ready && controller != null && craft.IsEnabled(grid));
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

            // The chest (wood inside), the workbench and the furnace beside the client.
            var at = body.transform.position; var taken = new HashSet<(int, int)>();
            void Take(PNPlacedObject p) { if (p != null) for (int i = 0; i < p.CellsX; i++) for (int j = 0; j < p.CellsZ; j++) taken.Add((p.X + i, p.Z + j)); }
            // The furnace nearest: its interaction reaches 1.6 m; the chest and the workbench count within 3 m.
            var furnace = PlaceNear(controller, at, "project_n:placeable_furnace", 2, 2, taken); Take(furnace);
            var chest = PlaceNear(controller, at, PNItemUseIds.ChestPlaceable.ToString(), 2, 1, taken); Take(chest);
            var bench = PlaceNear(controller, at, "project_n:placeable_workbench", 2, 1, taken); Take(bench);
            Verdict("a chest, a workbench and a furnace stand beside the client", chest != null && bench != null && furnace != null);
            if (chest == null || bench == null || furnace == null) yield break;
            var chestKey = PNItemUseService.ChestKeyOf(chest, grid);
            containers.OpenIn(chestKey, grid);
            var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(chestKey, PNItems.Create(registry, Wood, 20), 0),
                new PNItemAdd(bagKey, PNItems.Create(registry, Wood, 40), 0), new PNItemAdd(bagKey, PNItems.Create(registry, Ore, 15), 1), new PNItemAdd(bagKey, PNItems.Create(registry, Stone, 20), 2)));
            Verdict("the chest and the bag are filled", given.Ok, given.Refusal);
            Verdict("the host sees the workbench and the chest near the client", craft.StationsNear(grid, body.transform.position).Contains(Bench) && craft.ChestsNear(grid, body.transform.position).Contains(chestKey),
                string.Join(",", craft.StationsNear(grid, body.transform.position)) + " / " + string.Join(",", craft.ChestsNear(grid, body.transform.position)));
            Mark("in-grid", chest.EffectiveKey);
            yield return Wait("c1 in grid", () => Has("c1-in-grid"), 120); if (!Has("c1-in-grid")) yield break;

            // A: one torch, a batch of crates, a workbench by hand (the client's steps; the host watches).
            yield return Wait("c1 A", () => Has("c1-A"), 120);
            Verdict("A: the host crafted 1 torch, 5 crates and a workbench, wood from the bag first then the chest",
                craft.Crafted == 7 && CountOf(Get(bagKey), Torch) == 2 && CountOf(Get(bagKey), Crate) == 5 && CountOf(Get(bagKey), Bench) == 1 && CountOf(Get(bagKey), Wood) == 0 && CountOf(Get(chestKey), Wood) == 9,
                "crafted " + craft.Crafted + " bag " + Describe(Get(bagKey)) + " chest " + Describe(Get(chestKey)) + " last=" + craft.LastRefusal);

            // B: the furnace
            var station = registry.Stations().GetEffective(EveId.Parse("project_n:furnace"));
            var furnaceKey = PNCraftService.StationKeyOf(furnace, station, grid);
            yield return Wait("c1 B", () => Has("c1-B"), 120);
            Verdict("B: the host smelted 5 ingots and the client crafted the helmet from them", craft.Smelted == 5 && craft.Crafted == 8 && CountOf(Get(bagKey), Helmet) == 1 && CountOf(Get(bagKey), Ingot) == 0,
                "smelted " + craft.Smelted + " crafted " + craft.Crafted + " bag " + Describe(Get(bagKey)) + " furnace " + Describe(Get(furnaceKey)));
            yield return Wait("c1 C", () => Has("c1-C"), 60);
            yield return new WaitForSeconds(1f);
            Verdict("C: a craft that cannot be paid is refused and takes nothing", craft.Crafted == 8 && craft.LastRefusal == PNRefusalCodes.MissingIngredients, "last=" + craft.LastRefusal);

            // D: the save section keeps a furnace's progress; a restored progress is taken up when the same recipe starts again.
            var section = (IPNGridSaveSection)craft;
            containers.World.Apply(new PNItemTransaction(new PNItemAdd(furnaceKey, PNItems.Create(registry, Ore, 6), 0)));
            yield return new WaitForSeconds(1.6f);
            var saved = section.Write(grid);
            double savedDone = saved?["works"]?[furnace.EffectiveKey]?["done"]?.Value<double>() ?? -1;
            Verdict("D: the save section writes the furnace's work", saved != null && savedDone > 1 && savedDone < 3 && (string)saved["works"][furnace.EffectiveKey]["recipe"] == RIngot, saved?.ToString(Newtonsoft.Json.Formatting.None));
            var oreBack = Get(furnaceKey)[0]; containers.World.Apply(new PNItemTransaction(new PNItemRemove(furnaceKey, 0, oreBack.Count, Ore)));
            yield return new WaitForSeconds(.5f);
            Verdict("D: taking the ore out stops the work", craft.Progress(grid, furnace.EffectiveKey) == null);
            section.Read(grid, saved);
            containers.World.Apply(new PNItemTransaction(new PNItemAdd(furnaceKey, PNItems.Create(registry, Ore, 6), 0)));
            yield return new WaitForSeconds(.3f);
            float resumed = craft.Progress(grid, furnace.EffectiveKey) ?? -1;
            Verdict("D: a read save puts the progress back when the ore returns", resumed >= savedDone / 3 - .01, "saved " + savedDone.ToString("0.##", Inv) + " resumed " + resumed.ToString("0.##", Inv));

            // E: a broken furnace spills what it held.
            var drops = PNDropService.Of(EveRegistrySession.Context);
            int Anywhere(EveId item) => drops.ListOf(grid).All.Where(x => x.Stack.Item.ToString() == item.ToString()).Sum(x => x.Stack.Count) + Math.Max(0, CountOf(Get(bagKey), item)) + Math.Max(0, CountOf(Get(PNContainerService.BagOf(me, grid)), item));
            int ores = Anywhere(Ore), ingots = Anywhere(Ingot), heldOre = CountOf(Get(furnaceKey), Ore), heldIngot = CountOf(Get(furnaceKey), Ingot);
            controller.Placements.Break(furnace.Id);
            yield return new WaitForSeconds(2f);
            Verdict("E: a broken furnace spills its slots and its container goes", Anywhere(Ore) == ores + heldOre && Anywhere(Ingot) == ingots + heldIngot && !containers.World.TryGet(furnaceKey, out _) && heldOre > 0,
                "ore " + ores + "+" + heldOre + " -> " + Anywhere(Ore) + ", ingot " + ingots + "+" + heldIngot + " -> " + Anywhere(Ingot));
            Mark("E");
            yield return Wait("c1 finished", () => Has("c1-finished"), 120);
            Say("crafted " + craft.Crafted + ", smelted " + craft.Smelted);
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
            return view?.GetType().GetMethod(method, Any)?.Invoke(view, args);
        }
        private static int Possible(string recipe) => ViewCall("RecipePossible", recipe) is int n ? n : -2;
        private static bool CraftNow(string recipe, int times) => ViewCall("CraftRecipe", recipe, times) is bool ok && ok;
        private static List<string> Shown() => (ViewGet<IEnumerable<string>>("RecipesShown", null) ?? Enumerable.Empty<string>()).ToList();
        private EveWorldContext Replica() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;

        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady && Craft != null, 120, v => inLobby = v);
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
            bool got = false; yield return Wait("bag copy", () => got = CountOf(Get(bagKey), Wood) == 40 && CountOf(Get(bagKey), Ore) == 15, 30);
            Verdict("c1: its bag arrives", got, Describe(Get(bagKey))); if (!got) yield break;
            bool near = false; yield return Wait("near chest", () => near = CountOf(Get(chestKey), Wood) == 20, 20);
            Verdict("c1: the chest beside it is sent to it without being opened, and is not counted as open", near && !containers.Opened(ownerSelf).Any(), Describe(Get(chestKey)));

            ViewCall("Open");
            bool listed = false; yield return Wait("recipes", () => { var s = Shown(); return listed = s.Contains(RBench) && s.Contains(RTorch) && s.Contains(RCrate) && s.Contains(RHelmet) && s.Contains(RFurnace); }, 20);
            Verdict("c1: its bag screen lists the hand recipe and the workbench's recipes", listed, string.Join(",", Shown()));
            Verdict("c1: the furnace's recipe is not listed in the bag", !Shown().Contains(RIngot));
            yield return new WaitForSeconds(.5f);
            Verdict("c1: the counts include the chest's wood (60 wood: 7 crates) and dim what cannot be made", Possible(RCrate) == 7 && Possible(RFurnace) == 1 && Possible(RHelmet) == 0,
                "crate " + Possible(RCrate) + " furnace " + Possible(RFurnace) + " helmet " + Possible(RHelmet));
            Mark("c1-in-grid");

            // A
            bool sent = CraftNow(RTorch, 1);
            Verdict("c1: A: the torch craft is sent and holds its wood back at once", sent && ViewGet("ReservedAny", false));
            bool lit = false; yield return Wait("torch", () => lit = CountOf(Get(bagKey), Torch) == 2 && CountOf(Get(bagKey), Wood) == 39, 20);
            Verdict("c1: A: one press makes one torch (two pieces) from one wood", lit, Describe(Get(bagKey)));
            CraftNow(RCrate, 5);
            bool crates = false; yield return Wait("crates", () => crates = CountOf(Get(bagKey), Crate) == 5 && CountOf(Get(bagKey), Wood) == 0 && CountOf(Get(chestKey), Wood) == 19, 20);
            Verdict("c1: A: a batch of five crates takes the bag's wood, then the chest's", crates, Describe(Get(bagKey)) + " chest " + Describe(Get(chestKey)));
            CraftNow(RBench, 1);
            bool benched = false; yield return Wait("bench", () => benched = CountOf(Get(bagKey), Bench) == 1 && CountOf(Get(chestKey), Wood) == 9, 20);
            Verdict("c1: A: a workbench by hand, from the chest's wood alone", benched, Describe(Get(bagKey)) + " chest " + Describe(Get(chestKey)));
            Mark("c1-A");

            // B: the furnace, through the interaction list
            var scanner = new PNInteractionScanner();
            bool offered = false, chestOffered = false, benchOffered = false;
            yield return Wait("furnace in the list", () =>
            {
                scanner.Refresh(Game, mine);
                for (int i = 0; i < scanner.Entries.Count; i++) { var label = scanner.Entries[i].LabelKey; if (label.EndsWith("open_chest", StringComparison.Ordinal)) chestOffered = true; if (label.Contains("workbench")) benchOffered = true; }
                for (int i = 0; i < scanner.Entries.Count; i++) if (scanner.Entries[i].LabelKey.EndsWith("open_furnace", StringComparison.Ordinal)) { scanner.Select(i); return offered = scanner.Entries[i].Usable; }
                return false;
            }, 20);
            Verdict("c1: B: the furnace is in its interaction list; the workbench is not", offered && !benchOffered, "entries " + string.Join(",", scanner.Entries.Select(x => x.LabelKey)) + " chest " + chestOffered);
            if (offered) scanner.UseSelected(Game);
            PNContainer furnace = null; bool opened = false; yield return Wait("furnace open", () => opened = (furnace = containers.Opened(ownerSelf).FirstOrDefault()) != null && furnace.Count == 2, 20);
            Verdict("c1: B: opening it sends its two slots, and only it counts as open", opened && containers.Opened(ownerSelf).Count() == 1, opened ? furnace.Key.ToString() : "none");
            bool onScreen = false; yield return Wait("furnace screen", () => onScreen = ViewGet("IsOpen", false) && ViewGet("HasChest", false), 10);
            Verdict("c1: B: the bag screen shows the furnace", onScreen);
            if (!opened) { Mark("c1-B"); Mark("c1-C"); Mark("c1-finished"); yield break; }
            var furnaceKey = furnace.Key;
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand,
                PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(bagKey, SlotOf(Get(bagKey), Ore), furnaceKey, 0, 15) }, k => containers.Replica.TryGet(k, out var c) ? c.Version : 0));
            bool moving = false; float seen = -1; yield return Wait("bar", () => { seen = ViewGet("ProgressShown", -1f); return moving = seen > 0.05f && seen < 1f; }, 10);
            Verdict("c1: B: with ore in the in slot its screen shows a moving bar", moving, "bar " + seen.ToString("0.##", Inv));
            bool smelted = false; yield return Wait("ingots", () => smelted = CountOf(Get(furnaceKey), Ingot) == 5 && CountOf(Get(furnaceKey), Ore) == 0, 40);
            Verdict("c1: B: one at a time, 15 ore become 5 ingots in the out slot", smelted, Describe(Get(furnaceKey)));
            yield return new WaitForSeconds(.5f);
            Verdict("c1: B: an idle furnace shows an empty bar", Math.Abs(ViewGet("ProgressShown", -1f)) < .001f,ViewGet("ProgressShown", 0f).ToString(Inv));
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand,
                PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(furnaceKey, 1, bagKey, FreeSlot(Get(bagKey)), 5) }, k => containers.Replica.TryGet(k, out var c) ? c.Version : 0));
            bool taken = false; yield return Wait("ingots taken", () => taken = CountOf(Get(bagKey), Ingot) == 5, 20);
            Verdict("c1: B: the ingots go into its bag", taken, Describe(Get(bagKey)));
            bool can = false; yield return Wait("helmet possible", () => can = Possible(RHelmet) == 1, 10);
            Verdict("c1: B: the helmet can now be made once", can, Possible(RHelmet).ToString());
            CraftNow(RHelmet, 1);
            bool helmet = false; yield return Wait("helmet", () => helmet = CountOf(Get(bagKey), Helmet) == 1 && CountOf(Get(bagKey), Ingot) == 0, 20);
            Verdict("c1: B: the helmet is made from five ingots", helmet, Describe(Get(bagKey)));
            Mark("c1-B");

            // C: a craft it cannot pay: the screen refuses to send it, and a forced command is refused by the host.
            Verdict("c1: C: the screen does not send what cannot be made", !CraftNow(RHelmet, 1));
            Game.Sync.Send(PNSyncTarget.Session, PNCraftIds.CraftCommand, new JObject { ["recipe"] = RHelmet, ["count"] = 1 });
            yield return new WaitForSeconds(1f);
            Verdict("c1: C: nothing changes in its bag", CountOf(Get(bagKey), Helmet) == 1, Describe(Get(bagKey)));
            Mark("c1-C");

            yield return Wait("E", () => Has("E"), 60);
            bool gone = false; yield return Wait("furnace gone", () => gone = !containers.Opened(ownerSelf).Any() && Get(furnaceKey) == null, 20);
            Verdict("c1: E: the broken furnace is closed and gone for it too", gone);
            ViewCall("Close");
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 120);
        }
    }
}
