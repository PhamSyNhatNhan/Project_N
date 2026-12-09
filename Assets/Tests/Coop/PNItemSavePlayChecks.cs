using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // EN: A real save to a file and a real reload of a sandbox world with items (Docs/ItemFoundationPlan.md IT9), in TWO Player runs of one build. Active only with
    //     `--pn-item-save=<folder> --pn-item-save-phase=<write|read> --pn-auto-start=hall` (same `-pn-player-id` both times).
    //     write: the host puts a working furnace, a socket station holding an upgraded gemmed blade, a chest, a dropped stack and a filled bag into the sandbox test world, saves it to
    //     <folder>/store and quits. read: a fresh process reads that file, builds the world from it and checks every one of those, that the furnace goes on from where it was, that the bag and the
    //     held stats come back and that the socket station still works.
    // VI: Lưu thật ra tệp rồi mở lại ở một tiến trình khác: lò đang nung, trạm khảm có kiếm, rương, đồ rơi, túi.
    public sealed class PNItemSavePlayChecks : MonoBehaviour
    {
        private string folder, phase;
        private int passes, fails;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static readonly EveId Blade = EveId.Parse("project_n:practice_blade"), Ingot = EveId.Parse("project_n:copper_ingot"), Ore = EveId.Parse("project_n:copper_ore"),
            Gem = EveId.Parse("project_n:red_gem"), Wood = EveId.Parse("project_n:wood"), Attack = EveId.Parse("project_n:attack_power"), Sockets = EveId.Parse("project_n:gem_sockets");
        private const string Key = "item-save";
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private PNNetworkManager Manager => Mirror.NetworkManager.singleton as PNNetworkManager;
        private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
        private static PNContainerService Containers => PNContainerService.Of(EveRegistrySession.Context);
        private static PNCraftService Craft => PNCraftService.Of(EveRegistrySession.Context);
        private static PNForgeService Forge => PNForgeService.Of(EveRegistrySession.Context);
        private void Say(string text) { log.Add(text); Debug.Log("ItemSave " + phase + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-item-save=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-item-save=") == null) return;
            var go = new GameObject("PNItemSavePlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNItemSavePlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-item-save="); phase = Arg("--pn-item-save-phase=") ?? "write"; Directory.CreateDirectory(folder); Application.runInBackground = true;
            PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
            var run = phase == "write" ? WritePhase() : ReadPhase();
            // Nested waits are yielded as their own coroutines by Unity; only this outer iterator is guarded.
            while (true)
            {
                bool more; try { more = run.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
                if (!more) break; yield return run.Current;
            }
            lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 240 ? e.Substring(0, 240) : e)));
            Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
            File.WriteAllText(Path.Combine(folder, phase + ".txt"), (fails == 0 ? "PASS " : "FAIL ") + passes + "\n" + string.Join("\n", log));
            Application.Quit(fails == 0 ? 0 : 1);
        }

        private IEnumerator Wait(string what, Func<bool> condition, float seconds, Action<bool> result = null)
        {
            float until = Time.realtimeSinceStartup + seconds; bool ok = false;
            while (Time.realtimeSinceStartup < until) { bool now = false; try { now = condition(); } catch (Exception error) { Say("wait " + what + " threw " + error.Message); } if (now) { ok = true; break; } yield return null; }
            if (!ok) Say("TIMEOUT waiting for " + what);
            result?.Invoke(ok);
        }

        private static PNContainer Get(PNContainerKey key) => Containers.World.TryGet(key, out var c) ? c : null;
        private static int CountOf(PNContainer c, EveId item)
        {
            if (c == null) return -1; int n = 0;
            for (int i = 0; i < c.Count; i++) { var s = c[i]; if (s != null && s.Item.ToString() == item.ToString()) n += s.Count; }
            return n;
        }
        private static string Describe(PNContainer c) => c == null ? "none" : string.Join(";", Enumerable.Range(0, c.Count).Where(i => c[i] != null).Select(i => i + ":" + c[i].ToJson().ToString(Newtonsoft.Json.Formatting.None)));
        private static EveEntityLoader BodyIn(EveWorldContext world)
            => EveRegistrySession.Context.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0);
        private static JObject Work(EveWorldContext world, string key) => ((IPNGridSaveSection)Craft).Write(world)?["works"]?[key] as JObject;

        private static PNPlacedObject PlaceNear(PNGridWorldController controller, Vector3 at, string id, int width, int depth, HashSet<(int, int)> taken)
        {
            var definition = EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse(id));
            var local = at - controller.Host.transform.position; float cell = controller.Data.CellSize;
            int px = Mathf.FloorToInt(local.x / cell), pz = Mathf.FloorToInt(local.z / cell);
            var offsets = new List<(int, int)>();
            for (int dx = -4; dx <= 4; dx++) for (int dz = -4; dz <= 4; dz++) offsets.Add((dx, dz));
            foreach (var (dx, dz) in offsets.OrderBy(o => o.Item1 * o.Item1 + o.Item2 * o.Item2))
            {
                int x = px + dx, z = pz + dz; bool covers = false;
                for (int i = 0; i < width && !covers; i++) for (int j = 0; j < depth && !covers; j++) if (x + i == px && z + j == pz || taken.Contains((x + i, z + j))) covers = true;
                if (covers || !controller.Placements.CanPlace(definition, x, z, 0, out _)) continue;
                if (controller.Placements.TryPlace(definition, x, z, 0, out var placed, out _))
                {
                    for (int i = 0; i < placed.CellsX; i++) for (int j = 0; j < placed.CellsZ; j++) taken.Add((placed.X + i, placed.Z + j));
                    return placed;
                }
            }
            return null;
        }

        private IEnumerator OpenLobby()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && Forge != null, 120);
        }

        private IEnumerator Enter(EveWorldContext grid, Action<EveEntityLoader> done)
        {
            EveEntityLoader own = null;
            yield return Wait("own player", () => (own = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0)) != null, 60);
            var build = Manager.Worlds.Get(grid);
            var entry = build.Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
            entry.Character = own.LoadContext.Identity.CharacterId.IsValid ? own.LoadContext.Identity.CharacterId.ToString() : own.GetComponent<PNStat>().CharacterId.ToString(); entry.Prefab = own.GetComponent<PNFactoryEntity>()?.Prototype;
            PNWorldTransferReceipt receipt = null;
            foreach (var template in new[] { null, PNRunDirector.PlayerRole })
            {
                receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { own }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
                yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
                if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
            }
            Verdict("the player enters the world", receipt.State == PNWorldTransferState.Completed, receipt.State + " " + receipt.Error);
            done(BodyIn(grid));
        }

        // ------------------------------------------------------------------------------------------------ first run
        private IEnumerator WritePhase()
        {
            yield return OpenLobby();
            var registry = EveRegistrySession.Context.Registry; var containers = Containers;
            var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat);
            yield return Wait("grid ready", () => grid.State == EveWorldState.Ready, 60);
            var controller = PNGridWorldController.Find(grid);
            Verdict("the sandbox test world is ready", controller != null && Craft.IsEnabled(grid));
            EveEntityLoader body = null; yield return Enter(grid, b => body = b);
            if (body == null) yield break;
            var bagKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid);
            yield return Wait("bag", () => Get(bagKey) != null, 20);
            yield return new WaitForSeconds(1f);

            var at = body.transform.position; var taken = new HashSet<(int, int)>();
            var station = PlaceNear(controller, at, "project_n:placeable_socket_station", 2, 1, taken);
            var furnace = PlaceNear(controller, at, "project_n:placeable_furnace", 2, 2, taken);
            var chest = PlaceNear(controller, at, PNItemUseIds.ChestPlaceable.ToString(), 2, 1, taken);
            Verdict("a socket station, a furnace and a chest are placed", station != null && furnace != null && chest != null);
            if (station == null || furnace == null || chest == null) yield break;
            var stationKey = PNCraftService.StationKeyOf(station, registry.Stations().GetEffective(PNForgeIds.SocketStation), grid);
            var furnaceKey = PNCraftService.StationKeyOf(furnace, registry.Stations().GetEffective(EveId.Parse("project_n:furnace")), grid);
            var chestKey = PNItemUseService.ChestKeyOf(chest, grid);
            containers.OpenIn(stationKey, grid); containers.OpenIn(furnaceKey, grid); containers.OpenIn(chestKey, grid);
            var kept = PNSockets.Insert(PNUpgrades.WithLevel(PNItems.Create(registry, Blade), 3), Sockets, 1, PNItems.Create(registry, Gem));
            var held = PNSockets.Insert(PNUpgrades.WithLevel(PNItems.Create(registry, Blade), 2), Sockets, 0, PNItems.Create(registry, Gem));
            var given = containers.World.Apply(new PNItemTransaction(new PNItemAdd(stationKey, kept, 0), new PNItemAdd(furnaceKey, PNItems.Create(registry, Ore, 60), 0),
                new PNItemAdd(chestKey, PNItems.Create(registry, Wood, 7), 3), new PNItemAdd(bagKey, held, 0), new PNItemAdd(bagKey, PNItems.Create(registry, Ingot, 5), 4)));
            Verdict("the station, the furnace, the chest and the bag are filled", given.Ok, given.Refusal);
            var drops = PNDropService.Of(EveRegistrySession.Context);
            Verdict("a stack lies on the ground far from the player", drops.Spawn(grid, PNItems.Create(registry, Wood, 11), at + new Vector3(12, 0, 0)));

            // A machine with an installed gear, and a second gear in the player's hands (IT6 carrying, saved with the world).
            var carry = PNCarryService.Of(EveRegistrySession.Context);
            var machine = PlaceNear(controller, at, "project_n:placeable_machine", 2, 2, taken);
            var gearA = PlaceNear(controller, at, "project_n:placeable_gear", 1, 1, taken);
            var gearB = PlaceNear(controller, at, "project_n:placeable_gear", 1, 1, taken);
            Verdict("a machine and two gears are placed in a carrying world", carry != null && carry.IsEnabled(grid) && machine != null && gearA != null && gearB != null);
            if (carry == null || machine == null || gearA == null || gearB == null) yield break;
            var handsKey = PNCarryService.HandsOf(PNPlayerProfileService.PlayerId, grid); var slotKey = PNCarryService.SlotOf(machine.EffectiveKey, grid);
            Verdict("the first gear is picked up and installed in the machine", carry.PickUp(grid, 0, gearA.EffectiveKey) && carry.UseMachine(grid, 0, machine.EffectiveKey) && Get(slotKey)?[0] != null && Get(handsKey)?[0] == null,
                "slot " + Describe(Get(slotKey)) + " hands " + Describe(Get(handsKey)));
            Verdict("the second gear is picked up and carried", carry.PickUp(grid, 0, gearB.EffectiveKey) && Get(handsKey)?[0] != null, Describe(Get(handsKey)));

            // Save in the middle of a piece of work, after at least one ingot came out.
            yield return Wait("furnace half way", () => { var w = Work(grid, furnace.EffectiveKey); return w != null && CountOf(Get(furnaceKey), Ingot) >= 1 && (double)w["done"] > 1.2 && (double)w["done"] < 1.8; }, 40);
            var service = PNGridWorldSaveService.Find(grid);
            var store = new PNWorldFileStore(Path.Combine(folder, "store"));
            service.Configure(store, Key); service.FlushOnDispose = false;
            Verdict("the save starts", service.SaveNow());
            yield return Wait("saved", () => !service.Busy, 60);
            Verdict("the world is written to a file", service.LastError == null && service.Saves == 1 && Directory.GetFiles(Path.Combine(folder, "store", Key), "*.record").Length == 1, service.LastError + " bytes " + service.LastBytes);

            // What the file itself says is what the second run must find.
            Task<PNGridSaveRead> read = PNGridWorldSaves.ReadAsync(store, Key, EveRegistrySession.Context.Compatibility);
            yield return Wait("read back", () => read.IsCompleted, 30);
            var works = read.Result.Snapshot.Data.TryGetValue("project_n:stations", out var section) ? section["works"]?[furnace.EffectiveKey] as JObject : null;
            Verdict("the file holds the furnace's progress", works != null && (double)works["done"] > 1, works?.ToString(Newtonsoft.Json.Formatting.None));
            if (works == null) yield break;
            File.WriteAllText(Path.Combine(folder, "expected.json"), new JObject
            {
                ["station"] = station.EffectiveKey, ["furnace"] = furnace.EffectiveKey, ["chest"] = chest.EffectiveKey,
                ["stationSlots"] = Describe(Get(stationKey)), ["chestSlots"] = Describe(Get(chestKey)), ["bag"] = Describe(Get(bagKey)),
                ["ore"] = CountOf(Get(furnaceKey), Ore), ["ingot"] = CountOf(Get(furnaceKey), Ingot), ["done"] = (double)works["done"],
                ["placed"] = controller.Placements.Count, ["drops"] = drops.ListOf(grid).Count,
                ["machine"] = machine.EffectiveKey, ["machineSlot"] = Describe(Get(slotKey)), ["hands"] = Describe(Get(handsKey)), ["gearsStanding"] = controller.Placements.All.Count(p => p.Definition.Id.ToString() == "project_n:placeable_gear")
            }.ToString());
        }

        // ------------------------------------------------------------------------------------------------ second run
        private IEnumerator ReadPhase()
        {
            var expected = JObject.Parse(File.ReadAllText(Path.Combine(folder, "expected.json")));
            yield return OpenLobby();
            var registry = EveRegistrySession.Context.Registry; var containers = Containers;
            var store = new PNWorldFileStore(Path.Combine(folder, "store"));
            Task<PNGridSaveRead> read = PNGridWorldSaves.ReadAsync(store, Key, EveRegistrySession.Context.Compatibility);
            yield return Wait("read", () => read.IsCompleted, 30);
            Verdict("a new process reads the file", !read.IsFaulted && !read.Result.Recovered, read.IsFaulted ? read.Exception.GetBaseException().Message : "revision " + read.Result.Revision);
            if (read.IsFaulted) yield break;
            var grid = PNGridWorldSaves.Restore(Game.Worlds, EveRegistrySession.Context, read.Result);
            yield return Wait("restored ready", () => grid.State == EveWorldState.Ready || grid.State == EveWorldState.Failed, 90);
            Verdict("the world is built from the save", grid.State == EveWorldState.Ready, grid.State + " " + (grid.Failure ?? grid.FirstFailure));
            if (grid.State != EveWorldState.Ready) yield break;
            Game.Worlds.PublishStaged(grid);
            var controller = PNGridWorldController.Find(grid);
            var station = controller.Placements.ByKey((string)expected["station"]); var furnace = controller.Placements.ByKey((string)expected["furnace"]); var chest = controller.Placements.ByKey((string)expected["chest"]);
            Verdict("the placed things stand again", station != null && furnace != null && chest != null && controller.Placements.Count == (int)expected["placed"], controller.Placements.Count + " of " + expected["placed"]);
            if (station == null || furnace == null || chest == null) yield break;
            var stationKey = PNCraftService.StationKeyOf(station, registry.Stations().GetEffective(PNForgeIds.SocketStation), grid);
            var furnaceKey = PNCraftService.StationKeyOf(furnace, registry.Stations().GetEffective(EveId.Parse("project_n:furnace")), grid);
            var chestKey = PNItemUseService.ChestKeyOf(chest, grid);
            var bagKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid);
            Verdict("the socket station holds the same blade, level and gem", Describe(Get(stationKey)) == (string)expected["stationSlots"], Describe(Get(stationKey)));
            Verdict("the chest holds the same things", Describe(Get(chestKey)) == (string)expected["chestSlots"], Describe(Get(chestKey)));
            var drops = PNDropService.Of(EveRegistrySession.Context);
            Verdict("the dropped stack lies there again", drops.ListOf(grid) != null && drops.ListOf(grid).Count == (int)expected["drops"] && drops.ListOf(grid).All.Any(x => x.Stack.Item.ToString() == Wood.ToString() && x.Stack.Count == 11), (drops.ListOf(grid)?.Count ?? -1) + " of " + expected["drops"]);

            // The furnace: the same ore and ingots, and the piece in the work goes on from where it was.
            double saved = (double)expected["done"]; int ore = CountOf(Get(furnaceKey), Ore), ingot = CountOf(Get(furnaceKey), Ingot);
            Verdict("the furnace holds its ore and ingots", ore + 3 * ingot == (int)expected["ore"] + 3 * (int)expected["ingot"] && ingot >= (int)expected["ingot"] - 0, "ore " + ore + " ingot " + ingot + ", saved " + expected["ore"] + " / " + expected["ingot"]);
            JObject work = null; yield return Wait("work taken up", () => (work = Work(grid, furnace.EffectiveKey)) != null, 10);
            double now = work == null ? -1 : (double)work["done"];
            Verdict("the furnace goes on from where it was, not from the start", now >= saved - .01 && now < 3, "saved " + saved.ToString(Inv) + " now " + now.ToString(Inv));
            int before = CountOf(Get(furnaceKey), Ingot); float from = Time.realtimeSinceStartup;
            yield return Wait("next ingot", () => CountOf(Get(furnaceKey), Ingot) > before, 10);
            Verdict("the next ingot comes out", CountOf(Get(furnaceKey), Ingot) == before + 1, "after " + (Time.realtimeSinceStartup - from).ToString("F1", Inv) + " s");

            EveEntityLoader body = null; yield return Enter(grid, b => body = b);
            if (body == null) yield break;
            yield return Wait("bag", () => Get(bagKey) != null && Get(bagKey)[0] != null, 20);
            Verdict("the bag comes back as it was", Describe(Get(bagKey)) == (string)expected["bag"], Describe(Get(bagKey)));
            var stat = body.GetComponent<PNStat>(); double bare = 0, held = 0; bool stats = false;
            // The +2 blade with a red gem adds 17; an empty selected slot gives the bare value.
            var blade = Get(bagKey)[0];
            yield return Wait("held attack", () => stats = (held = stat.Evaluate(Attack)) > 0, 5);
            yield return new WaitForSeconds(1f); held = stat.Evaluate(Attack);
            containers.World.Apply(new PNItemTransaction(new PNItemRemove(bagKey, 0, 1, Blade)));
            yield return new WaitForSeconds(1f); bare = stat.Evaluate(Attack);
            containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, blade, 0)));
            Verdict("the held blade gives its level and gem again", Math.Abs(held - bare - 17) < .01, "held " + held.ToString(Inv) + " bare " + bare.ToString(Inv));

            var holding = PNHeldItemService.Of(EveRegistrySession.Context);
            Verdict("the held blade's attack is bound again", holding.Granted >= 1, "granted " + holding.Granted);

            // Carrying: the installed gear and the carried gear come back, the machine works, the controls follow the hands, and putting down stands the gear again.
            var carry = PNCarryService.Of(EveRegistrySession.Context); var layouts = PNControlLayoutService.Of(EveRegistrySession.Context);
            var machine = controller.Placements.ByKey((string)expected["machine"]);
            Verdict("the machine stands again", machine != null && carry != null && carry.IsEnabled(grid));
            if (machine == null || carry == null) yield break;
            var slotKey = PNCarryService.SlotOf(machine.EffectiveKey, grid); var handsKey = PNCarryService.HandsOf(PNPlayerProfileService.PlayerId, grid);
            Verdict("the machine still holds its installed gear", Describe(Get(slotKey)) == (string)expected["machineSlot"], Describe(Get(slotKey)));
            Verdict("the gear in the player's hands is still there", Describe(Get(handsKey)) == (string)expected["hands"], Describe(Get(handsKey)));
            bool carrying = false; yield return Wait("carrying layout", () => carrying = layouts.Applied(body)?.Id.ToString() == "project_n:layout_carrying", 15);
            Verdict("the carrying controls apply again by themselves", carrying, layouts.Applied(body)?.Id.ToString());
            int produced = carry.Produced; bool worked = false;
            yield return Wait("machine works", () => worked = carry.Produced > produced, 15);
            Verdict("the installed gear works again after the reload", worked, "produced " + carry.Produced);
            int standing = controller.Placements.All.Count(p => p.Definition.Id.ToString() == "project_n:placeable_gear");
            Verdict("no gear was duplicated or lost by the reload", standing == (int)expected["gearsStanding"], standing + " standing, saved " + expected["gearsStanding"]);
            Verdict("the carried gear is put down", carry.PutDown(0), "");
            yield return new WaitForSeconds(.5f);
            Verdict("it stands again and the hands are empty", controller.Placements.All.Count(p => p.Definition.Id.ToString() == "project_n:placeable_gear") == standing + 1 && Get(handsKey)?[0] == null, Describe(Get(handsKey)));

            // The station still works: open it and take the gem out into the bag.
            body.transform.position = controller.Host.transform.position + new Vector3((station.X + station.CellsX * .5f) * controller.Data.CellSize, body.transform.position.y - controller.Host.transform.position.y, (station.Z - .6f) * controller.Data.CellSize);
            yield return new WaitForSeconds(.5f);
            bool opened = Craft.OpenStation(grid, 0, station.EffectiveKey);
            Verdict("the socket station opens", opened);
            var said = Forge.Socket(0, 1, null);
            Verdict("its gem is taken out into the bag", said == null && PNSockets.At(Get(stationKey)[0], Sockets, 1) == null && CountOf(Get(bagKey), Gem) == 1, said + " " + Describe(Get(stationKey)));
        }
    }
}
