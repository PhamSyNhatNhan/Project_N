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
    //     ToolWorkPlan: also a dug cell, a half dug one, a picked flower, a picked bush and a felled tree. PlaceablePlan: every way of placing (Furnish).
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

        // ---- digging, picking by hand and what a thing becomes (ToolWorkPlan) ----
        private static EveId Id(string path) => EveId.Parse("project_n:" + path);
        private static PNWorkPacket Tool(string type, int amount) => new PNWorkPacket(new[] { new PNWorkEntry(Id(type), 100) }, amount);
        private static string StackOf(PNGridWorldData data, int gx, int gz) => string.Join(",", data.Stack(gx, gz).Select(l => data.Palette[l.Material] + "/" + l.Shape + "/" + l.Variant + "/" + l.Pinned + "/" + l.Surface + "/" + l.Cluster + "/" + l.Held));
        // Every layer of every ground cell, and every standing thing, as one text: what the second run has must be the same.
        private static string GroundText(PNGridWorldData data)
        {
            var text = new System.Text.StringBuilder();
            for (int gz = 0; gz < data.GroundRows; gz++) for (int gx = 0; gx < data.GroundColumns; gx++) text.Append(StackOf(data, gx, gz)).Append('|');
            using (var sha = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text.ToString())));
        }
        private static string Thing(PNPlacedObject p) => p.Definition.Id + "@" + p.X + "," + p.Z + "/" + p.Direction + "/" + p.Style + "/" + p.Health + (p.Fine is (int, int) f ? "/" + f.Item1 + "," + f.Item2 : "");
        private static string Decor(PNGridWorldController c) => string.Join(";", c.Data.AllDecor.Select(d => d.Definition + "@" + d.Px + "," + d.Pz + "/" + d.Style + "/" + d.Direction + "/" + d.Lift).OrderBy(x => x, StringComparer.Ordinal));
        private static string Things(PNGridWorldController c) => string.Join(";", c.Placements.All.Select(Thing).OrderBy(x => x, StringComparer.Ordinal));
        private static int Standing(PNGridWorldController c, string thing) => c.Placements.All.Count(p => p.Definition.Id == Id(thing));

        private IEnumerator Nature(EveWorldContext grid, PNGridWorldController controller, EveEntityLoader body, PNContainerKey bagKey, HashSet<(int, int)> taken, Action<JObject> done)
        {
            var data = controller.Data; var placements = controller.Placements; var tools = PNToolWorkService.Of(EveRegistrySession.Context); int f = data.GroundFactor; float cell = data.CellSize;
            var here = body.transform.position - controller.Host.transform.position; Vector3 World(float x, float z) => controller.Host.transform.position + new Vector3(x, 0, z);
            PNPlaceableDefinition Def(string thing) => EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id(thing));
            Verdict("tools and digging are on in this world", tools != null && tools.IsEnabled(grid) && controller.Ground != null);
            if (tools == null || controller.Ground == null) yield break;

            // Two cells of soil in a row, away from the player and from everything placed: one is dug away, one stays half worked.
            int gx = Mathf.FloorToInt((here.x - 7f) / (cell * f)), gz = Mathf.FloorToInt((here.z - 6f) / (cell * f));
            int Ink(string name) { for (int i = 0; i < data.Palette.Count; i++) if (data.Palette[i].ToString() == "project_n:" + name) return i; return -1; }
            int grass = Ink("grass"), top = Ink("test_soil"); Verdict("the world has grass and test soil", grass >= 0 && top >= 0); if (grass < 0 || top < 0) yield break;
            var batch = new PNGridEditBatch(); foreach (int x in new[] { gx, gx + 2, gx + 4 }) batch.Add(PNGridEdit.GroundStack(x * f, gz * f, new[] { PNGroundLayer.Square((ushort)grass), PNGroundLayer.Square((ushort)top) }));
            Verdict("three cells of soil are laid", controller.Editor.Submit(batch).Accepted);
            yield return Wait("soil applied", () => controller.Editor.QueuedCells == 0 && new[] { gx, gx + 2, gx + 4 }.All(x => data.LayerCount(x, gz) == 2), 10);
            string first = controller.Ground.Unfit(gx * f, gz * f, Tool("pickaxe", 1000));
            Verdict("one cell is dug away", controller.Ground.Work(gx * f, gz * f, Tool("pickaxe", 1000)) == PNWorkOutcome.Broken, first);
            yield return Wait("dug", () => data.LayerCount(gx, gz) == 1, 10);

            // Bare hands: one flower of two, and the berries of a bush. A felled tree leaves a stump.
            PNPlacedObject Small(string thing, float x, float z) => placements.TryPlaceSmall(Def(thing), PNPlacementFine.Ticks(x), PNPlacementFine.Ticks(z), 0, out var small, out _) ? small : null;
            var picked = Small("placeable_test_flower", here.x + .3f, here.z + .2f); var stays = Small("placeable_test_flower", here.x - 6f, here.z + 6f);
            var bush = PlaceNear(controller, body.transform.position, "project_n:placeable_test_berry_bush", 2, 2, taken);
            var tree = PlaceNear(controller, World(here.x - 8f, here.z + 3f), "project_n:placeable_test_tree", 1, 1, taken);
            var half = PlaceNear(controller, World(here.x - 8f, here.z - 3f), "project_n:placeable_test_tree", 1, 1, taken);
            Verdict("two flowers, a bush and two trees stand", picked != null && stays != null && bush != null && tree != null && half != null);
            if (picked == null || stays == null || bush == null || tree == null || half == null) yield break;
            int bx = bush.X, bz = bush.Z, tx = tree.X, tz = tree.Z;
            Verdict("the flower is picked by hand into the bag", tools.PickUp(grid, 0, picked.Id) && CountOf(Get(bagKey), Id("test_flower")) == 1, "refused " + tools.LastRefusal);
            Verdict("the berries are picked, a bare bush is left", tools.PickUp(grid, 0, bush.Id) && CountOf(Get(bagKey), Id("test_berry")) >= 2 && placements.At(bx, bz)?.Definition.Id == Id("placeable_test_bare_bush"), placements.At(bx, bz)?.Definition.Id.ToString());
            Verdict("the felled tree leaves a stump", placements.Work(tree.Id, Tool("axe", 1000)) == PNWorkOutcome.Broken && placements.At(tx, tz)?.Definition.Id == Id("placeable_test_stump"), placements.At(tx, tz)?.Definition.Id.ToString());
            done(new JObject { ["gx"] = gx, ["gz"] = gz, ["factor"] = f, ["half"] = half.Id, ["bushX"] = bx, ["bushZ"] = bz, ["treeX"] = tx, ["treeZ"] = tz });
        }

        // ---- every way of placing (PlaceablePlan): on cells with a direction and a style, small things on a table, a thing on a wall's face, a rug under them, decor of the map and of a player, a hammered cell ----
        private IEnumerator Furnish(PNGridWorldController controller, EveEntityLoader body, JObject nature, Action<JObject> done)
        {
            var data = controller.Data; var placements = controller.Placements; int f = data.GroundFactor; float s = data.CellSize; var hub = EveRegistrySession.Context.Registry;
            var here = body.transform.position - controller.Host.transform.position; int px = Mathf.FloorToInt(here.x / s) + 8, pz = Mathf.FloorToInt(here.z / s) + 8; string why = null;
            PNPlaceableDefinition Def(string thing) => hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(Id(thing));
            PNPlacedObject Put(string thing, int x, int z, int dir, int style) { if (placements.TryPlace(Def(thing), x, z, dir, null, style, out var o, out var no)) return o; why += thing + ": " + no + "; "; return null; }
            PNPlacedObject Small(string thing, float x, float z, int dir, int style) { if (placements.TryPlaceSmall(Def(thing), PNPlacementFine.Ticks(x), PNPlacementFine.Ticks(z), dir, null, style, out var o, out var no)) return o; why += thing + ": " + no + "; "; return null; }
            var rug = Put("placeable_test_rug", px, pz, 1, 0); var table = Put("placeable_test_table", px, pz, 1, 1);   // on its side (1 x 2 cells), the dark picture, over the rug
            var cup = Small("placeable_test_cup", (px + .5f) * s, (pz + .4f) * s, 2, 0); var candle = Small("placeable_test_candle", (px + .4f) * s, (pz + 1.5f) * s, 0, 0);
            var chair = Put("placeable_test_chair", px + 2, pz, 3, 0); var wall = Put("placeable_test_wall", px + 4, pz, 0, 0); var front = Put("placeable_test_frame", px + 4, pz, 0, 0); var side = Put("placeable_test_frame", px + 4, pz, 2, 0);
            var pebble = Small("placeable_test_pebble", (px + 6.3f) * s, (pz + .7f) * s, 3, 1);
            Verdict("a rug, a table over it, a cup and a candle on it, a turned chair, a wall with two pictures and a pebble are placed", why == null, why);
            if (why != null) yield break;
            bool decor = data.AddDecor(new PNGridDecor(Id("placeable_test_pebble").ToString(), PNPlacementFine.Ticks((px + 7.6f) * s), PNPlacementFine.Ticks((pz + 2.2f) * s), 1, 2, 35), out why);
            Verdict("a decor of the map lies there, lifted", decor, why);
            // the third cell of soil gets a shape of the hammer
            int hx = ((int)nature["gx"] + 4) * f, hz = (int)nature["gz"] * f, top = data.LayerCount(hx / f, hz / f) - 1; var shape = PNItemPlacing.HammerChoices(hub, controller.Ground.Top(hx, hz)).FirstOrDefault(x => x.Shape != PNItemPlacing.AutomaticShape && x.Shape != data.Shapes[0].Id);
            bool hit = shape.Shape != null && PNItemPlacing.HammerShape(hub, data, controller.Editor, hx, hz, shape.Shape, shape.Variant, out why);
            yield return Wait("hammered", () => controller.Editor.QueuedCells == 0 && data.Layer(hx / f, hz / f, top).Held, 10);
            Verdict("a cell of soil is shaped with the hammer and held", hit && data.Layer(hx / f, hz / f, top).Held && data.Layer(hx / f, hz / f, top).Shape != 0, shape.Shape + " " + shape.Variant + " " + why);
            done(new JObject { ["x"] = px, ["z"] = pz, ["hammered"] = StackOf(data, hx / f, hz / f), ["decor"] = Decor(controller) });
        }
        private IEnumerator ReadFurnished(PNGridWorldController controller, JObject nature, JObject n)
        {
            var data = controller.Data; var placements = controller.Placements; int x = (int)n["x"], z = (int)n["z"], gx = (int)nature["gx"] + 4, gz = (int)nature["gz"];
            var table = placements.AtTier(x, z, PNPlaceTier.Stand); var chair = placements.At(x + 2, z); var wall = placements.At(x + 4, z);
            Verdict("the table lies on its side with its dark picture, the rug under it", table != null && table.Definition.Id == Id("placeable_test_table") && table.Direction == 1 && table.Style == 1 && table.CellsZ == 2 && placements.AtTier(x, z, PNPlaceTier.Floor)?.Definition.Id == Id("placeable_test_rug"));
            Verdict("the chair is turned as it was", chair != null && chair.Direction == 3);
            Verdict("the pictures hang on their two faces", placements.HangAt(x + 4, z, 0) != null && placements.HangAt(x + 4, z, 2) != null && placements.HangAt(x + 4, z, 1) == null);
            Verdict("the decor of the map is there, with its picture, turn and lift", Decor(controller) == (string)n["decor"] && data.DecorCount >= 1, data.DecorCount + " decor");
            Verdict("the hammered cell keeps its shape and is still held", StackOf(data, gx, gz) == (string)n["hammered"] && data.Layer(gx, gz, data.LayerCount(gx, gz) - 1).Held, StackOf(data, gx, gz));
            // What holds what is worked out again from the list: taking the table and the wall away brings down what they held, and nothing else.
            if (table == null || wall == null) yield break;
            int count = placements.Count;
            Verdict("the table is taken down with a tool", placements.Work(table.Id, Tool("axe", 1000)) == PNWorkOutcome.Broken && placements.Work(wall.Id, Tool("pickaxe", 1000)) == PNWorkOutcome.Broken);
            yield return new WaitForSeconds(1f);
            Verdict("the cup, the candle and both pictures came down with what held them, the rug and the chair stay", Standing(controller, "placeable_test_cup") == 0 && Standing(controller, "placeable_test_candle") == 0 && Standing(controller, "placeable_test_frame") == 0
                && Standing(controller, "placeable_test_rug") == 1 && Standing(controller, "placeable_test_chair") == 1 && placements.Count == count - 6, count + " -> " + placements.Count);
        }

        private void ReadNature(PNGridWorldController controller, JObject n)
        {
            var data = controller.Data; var placements = controller.Placements; int gx = (int)n["gx"], gz = (int)n["gz"], f = data.GroundFactor;
            Verdict("the hole is still a hole, the soil beside it still lies", data.LayerCount(gx, gz) == 1 && data.LayerCount(gx + 2, gz) == 2 && data.LayerCount(gx + 4, gz) == 2, StackOf(data, gx, gz) + " | " + StackOf(data, gx + 2, gz));
            Verdict("every layer of the whole ground is as it was saved", GroundText(data) == (string)n["ground"]);
            string things = Things(controller); Verdict("every standing thing is as it was saved", things == (string)n["things"], things);
            Verdict("the picked flower did not grow back, the other stands", Standing(controller, "placeable_test_flower") == 1, Standing(controller, "placeable_test_flower") + " flowers");
            Verdict("the picked bush is bare", placements.At((int)n["bushX"], (int)n["bushZ"])?.Definition.Id == Id("placeable_test_bare_bush") && Standing(controller, "placeable_test_berry_bush") == 0);
            Verdict("the felled tree is a stump", placements.At((int)n["treeX"], (int)n["treeZ"])?.Definition.Id == Id("placeable_test_stump"));
            // Half work is not saved (by design): what was begun asks for its whole work again.
            int cell = controller.Ground.CellOf((gx + 2) * f, gz * f); var half = placements.Get((int)n["half"]);
            Verdict("the half dug cell asks for its whole work again", controller.Ground.ShareOf(cell) == 255 && controller.Ground.LeftAt((gx + 2) * f, gz * f) == controller.Ground.Top((gx + 2) * f, gz * f).Work.Left, "left " + controller.Ground.LeftAt((gx + 2) * f, gz * f));
            Verdict("the half cut tree asks for its whole work again", half != null && half.WorkLeft == half.Definition.Settings.Work.Left, half?.WorkLeft + " left");
        }
        private IEnumerator WorkOn(PNGridWorldController controller, JObject n)
        {
            var data = controller.Data; int gx = (int)n["gx"] + 2, gz = (int)n["gz"], f = data.GroundFactor;
            bool broke = controller.Ground.Work(gx * f, gz * f, Tool("pickaxe", 1000)) == PNWorkOutcome.Broken; yield return Wait("dug again", () => data.LayerCount(gx, gz) == 1, 10);
            int tx = (int)n["treeX"], tz = (int)n["treeZ"]; var stump = controller.Placements.At(tx, tz);
            Verdict("digging goes on in the opened world", broke && data.LayerCount(gx, gz) == 1);
            Verdict("the stump can be cut away", stump != null && controller.Placements.Work(stump.Id, Tool("axe", 1000)) == PNWorkOutcome.Broken && controller.Placements.At(tx, tz) == null);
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

            JObject nature = null; yield return Nature(grid, controller, body, bagKey, taken, n => nature = n);
            if (nature == null) yield break;
            JObject furnished = null; yield return Furnish(controller, body, nature, n => furnished = n);
            if (furnished == null) yield break;

            // Save in the middle of a piece of work, after at least one ingot came out.
            yield return Wait("furnace half way", () => { var w = Work(grid, furnace.EffectiveKey); return w != null && CountOf(Get(furnaceKey), Ingot) >= 1 && (double)w["done"] > 1.2 && (double)w["done"] < 1.8; }, 40);
            int hx = ((int)nature["gx"] + 2) * controller.Data.GroundFactor, hz = (int)nature["gz"] * controller.Data.GroundFactor, whole = controller.Ground.LeftAt(hx, hz); var halfTree = controller.Placements.Get((int)nature["half"]);
            Verdict("a cell of soil and a tree are half worked when the world is saved", controller.Ground.Work(hx, hz, Tool("pickaxe", 5)) == PNWorkOutcome.Worked && controller.Ground.LeftAt(hx, hz) == whole - 5
                && controller.Placements.Work(halfTree.Id, Tool("axe", 5)) == PNWorkOutcome.Worked && halfTree.WorkLeft == halfTree.Definition.Settings.Work.Left - 5, "cell " + controller.Ground.LeftAt(hx, hz) + " of " + whole + ", tree " + halfTree.WorkLeft);
            nature["ground"] = GroundText(controller.Data); nature["things"] = Things(controller);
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
                ["nature"] = nature, ["furnished"] = furnished, ["station"] = station.EffectiveKey, ["furnace"] = furnace.EffectiveKey, ["chest"] = chest.EffectiveKey,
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
            ReadNature(controller, (JObject)expected["nature"]);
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
            // The blade was put back into the bag this very frame: the host takes it up on its next one.
            var hand = body.GetComponent<PNSandboxSkill>(); yield return Wait("the blade in the hand", () => hand != null && hand.Hold?.Item == Blade, 5);
            Verdict("the held blade's strike is on hand_1 again", holding.Granted >= 1 && hand != null && hand.Hold?.Item == Blade && hand.HasWork(EveId.Parse("project_n:hand_1")), "granted " + holding.Granted + " held " + hand?.Hold?.Item);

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

            yield return WorkOn(controller, (JObject)expected["nature"]);
            yield return ReadFurnished(controller, (JObject)expected["nature"], (JObject)expected["furnished"]);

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
