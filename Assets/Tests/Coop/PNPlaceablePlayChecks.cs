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
        // PL6/PL7 (Docs/PlaceablePlan.md 3.8-3.9): a soil layer shaped by the hammer (held) and two map decor in the chunk lists, on the host. Returns "gx gz shape held|px,pz,style;px,pz,style" or null.
        private static readonly EveId Pebble = EveId.Parse("project_n:placeable_test_pebble"), Soil = EveId.Parse("project_n:soil"), Hammer = EveId.Parse("project_n:test_hammer"), PebbleItem = EveId.Parse("project_n:test_pebble");
        private string shaped;
        private IEnumerator ShapeAndDecor(PNGridWorldController controller, int x, int z)
        {
            shaped = null;
            var data = controller.Data; var hub = EveRegistrySession.Context.Registry; int f = data.GroundFactor, gx = x / f, gz = z / f;
            if (!PNItemPlacing.PlaceGround(hub, data, controller.Editor, Soil, x, z, out var why, plain: true)) { Say("soil refused " + why); yield break; }
            yield return new WaitForSeconds(.5f);
            var choices = PNItemPlacing.HammerChoices(hub, hub.Grounds().Get(Soil));
            var pick = choices[Math.Min(3, choices.Count - 2)];
            if (!PNItemPlacing.HammerShape(hub, data, controller.Editor, x, z, pick.Shape, pick.Variant, out why)) { Say("hammer refused " + why); yield break; }
            yield return new WaitForSeconds(.5f);
            var top = data.Layer(gx, gz, data.LayerCount(gx, gz) - 1);
            int px = (int)((x + .3f) * PNGroundLimits.Lattice / f), pz = (int)((z + .6f) * PNGroundLimits.Lattice / f);
            var decor = new[] { new PNGridDecor(Pebble.ToString(), px, pz, 0, 0, 0), new PNGridDecor(Pebble.ToString(), px + 90, pz + 20, 1, 0, 15) };
            foreach (var d in decor) if (!data.AddDecor(d, out why)) { Say("decor refused " + why); yield break; }
            shaped = gx + " " + gz + " " + data.Shapes[top.Shape].Id + " " + top.Held + "|" + string.Join(";", decor.Select(d => d.Px + "," + d.Pz + "," + d.Style + "," + d.Lift));
        }
        // The client's copy has the same shape (held) and the decor.
        private bool SeesShape(string desc, out string detail)
        {
            var parts = desc.Split('|'); var head = parts[0].Split(' ');
            int gx = int.Parse(head[0]), gz = int.Parse(head[1]);
            var data = Grid(Replica())?.Data; detail = "no copy";
            if (data == null || data.LayerCount(gx, gz) < 2) return false;
            var top = data.Layer(gx, gz, data.LayerCount(gx, gz) - 1);
            var all = data.AllDecor.Select(d => d.Px + "," + d.Pz + "," + d.Style + "," + d.Lift).ToList();
            detail = data.Shapes[top.Shape].Id + " " + top.Held + " decor " + string.Join(";", all);
            return data.Shapes[top.Shape].Id == head[2] && top.Held.ToString() == head[3] && parts[1].Split(';').All(all.Contains) && data.AllDecor.All(d => d.Definition == Pebble.ToString());
        }

        // How many test_star stones a world holds and a sum over their places (the same decor in the same places gives the same text).
        // U (ambience 'sync'): what a synced zone needs to look the same on every machine. The seed comes from the world's seed, the zone's place and its kind; the pieces are a pure function of seed and time;
        // the clock is the host's. The test_star petals are not a synced kind, but the field does not read that flag: the same zone is sampled with the synced seed at a fixed moment, and the clock the view
        // would use for a synced kind (PNAmbienceView.SyncedClock) is compared as an offset against this machine's wall clock (both processes share one wall clock, so the offsets must agree).
        private static string SyncedFieldSignature(PNGridWorldController controller, EveWorldContext world)
        {
            var zone = controller.Meta.Ambience[0];
            if (!world.Session.Registry.Ambience().TryGet(EveId.Parse(zone.Kind), out var kind)) return "no kind";
            var region = PNAmbienceRegion.Of(zone, controller.Data.Width * controller.Data.CellSize, controller.Data.Depth * controller.Data.CellSize);
            ulong seed = PNAmbienceField.SyncedSeed(controller.Data.Seed, 0, 0, zone.Kind);
            var field = new PNAmbienceField(kind, zone, seed); var pieces = new PNAmbiencePiece[32];
            int n = field.Sample(region, 1234.5, Math.Min(32, Math.Max(1, field.Wanted(region, 1))), pieces);
            long sum = 0; for (int i = 0; i < n; i++) sum = sum * 31 + (long)Math.Round(pieces[i].X * 1000) * 7 + (long)Math.Round(pieces[i].Z * 1000) * 13 + (long)Math.Round(pieces[i].Y * 1000) * 17 + pieces[i].Picture;
            return seed + "/" + n + "/" + sum;
        }
        private static double ClockOffset(PNGridWorldController controller)
        {
            double utc = (DateTime.UtcNow - new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            return controller.Ambience.SyncedClock - utc;
        }

        private static string StoneSignature(PNGridWorldData data)
        {
            long sum = 0; int n = 0;
            foreach (var d in data.AllDecor) { if (d.Definition != "project_n:placeable_test_star_stone") continue; n++; sum += (long)d.Px * 73856093L ^ (long)d.Pz * 19349663L ^ (d.Style * 83492791L + d.Direction * 2654435761L + d.Lift); }
            return n + " " + sum;
        }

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
            // S: before the client subscribes too, a hammered soil layer and two map decor (the late joiner gets them with the chunk)
            yield return ShapeAndDecor(controller, Mathf.FloorToInt((home.x + 5) / cell), Mathf.FloorToInt((home.z + 2) / cell));
            Verdict("S: a hammered soil layer and two decor are made before the client subscribes", shaped != null, shaped);
            if (shaped == null) yield break;
            Mark("S", shaped);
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

            // D: while the client watches, another hammered layer and decor near it
            yield return ShapeAndDecor(controller, Mathf.FloorToInt((at.x + 3) / cell), Mathf.FloorToInt((at.z - 3) / cell));
            Verdict("D: a hammered layer and decor are made while the client is in the world", shaped != null, shaped);
            if (shaped == null) yield break;
            Mark("D", shaped);
            yield return Wait("c1 D", () => Has("c1-D"), 60);

            // H and R: the client's own commands over the network. The host gives c1 the test hammer (slot 0) and test pebbles (slot 1) and lays a held soil square beside it;
            // c1 hammers that layer with `item_use_slot` {shape, variant}, puts a pebble down by fine position and breaks it with `grid_break` (its loot gives it back).
            var registry = EveRegistrySession.Context.Registry; string c1Id = Read("c1-lobby").Trim(); var bagKey = PNContainerService.BagOf(c1Id, grid);
            bool bag = false; yield return Wait("c1's bag", () => bag = Containers != null && Containers.World.TryGet(bagKey, out _), 20);
            var given = bag ? Containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(registry, Hammer, 1), 0), new PNItemAdd(bagKey, PNItems.Create(registry, PebbleItem, 3), 1))) : null;
            at = body.transform.position;
            int hx = Mathf.FloorToInt((at.x + 2.5f) / cell), hz = Mathf.FloorToInt(at.z / cell), gf = controller.Data.GroundFactor;
            bool laid = PNItemPlacing.PlaceGround(registry, controller.Data, controller.Editor, Soil, hx, hz, out var laidWhy, plain: true);
            yield return new WaitForSeconds(.5f);
            Verdict("H: c1 gets the hammer and pebbles, and a held soil square lies beside it", given != null && given.Ok && laid, given == null ? "no bag" : given.Ok ? laidWhy : given.Refusal);
            if (given == null || !given.Ok || !laid) yield break;
            Mark("H", hx + " " + hz);
            yield return Wait("c1 H sent", () => Has("c1-H"), 60); if (!Has("c1-H")) yield break;
            var sent = Read("c1-H").Split(' ');
            int sgx = hx / gf, sgz = hz / gf; string got = null;
            bool hammered = false; yield return Wait("hammered", () =>
            {
                var top = controller.Data.Layer(sgx, sgz, controller.Data.LayerCount(sgx, sgz) - 1);
                got = controller.Data.Shapes[top.Shape].Id + " " + top.Variant + " " + top.Held;
                return controller.Data.Shapes[top.Shape].Id == sent[0] && top.Held;
            }, 10, v => hammered = v);
            Verdict("H: the client's hammer command shapes the layer on the host (held)", hammered, got + " wanted " + sent[0]);
            Mark("H-done", got);
            yield return Wait("c1 H", () => Has("c1-H-seen"), 60);

            int rolledBefore = Drops?.Rolled ?? 0;
            Mark("R");
            yield return Wait("c1 R placed", () => Has("c1-R-placed"), 60);
            PNPlacedObject pebble = null; yield return Wait("pebble placed", () => (pebble = controller.Placements.All.FirstOrDefault(o => o.Definition.Id.ToString() == Pebble.ToString())) != null, 10);
            Verdict("R: the client's pebble is placed on the host (a decor in the placed list)", pebble != null && pebble.Definition.Settings.Decor, pebble?.Fine?.ToString());
            if (pebble == null) yield break;
            int pebbleId = pebble.Id;
            Mark("R-placed", pebbleId + " " + pebble.X + " " + pebble.Z);
            yield return Wait("c1 R broke", () => Has("c1-R-break"), 60);
            bool broken = false; yield return Wait("pebble broken", () => controller.Placements.Get(pebbleId) == null, 10, v => broken = v);
            Verdict("R: the client's break command breaks its own decor, and its loot is rolled once", broken && (Drops == null || Drops.Rolled == rolledBefore + 1), "rolled " + ((Drops?.Rolled ?? 0) - rolledBefore));
            Mark("R-done");

            // T (PL11): the test_star world's scattered stones (decor from the map's steps, seeded on the host) and its petal zone reach the client
            EveWorldContext star = null;
            try { star = Manager.Worlds.Create(EveId.Parse(PNRoomMaps.TestStarWorldId)); }
            catch (Exception error) { Verdict("T: the host creates the test_star world", false, error.Message); yield break; }
            yield return Wait("test_star world ready", () => star.State == EveWorldState.Ready, 60);
            var starController = Grid(star);
            // c1's player goes there too (a world is only copied to the machines that have a player in it)
            EveEntityLoader mover = null;
            yield return Wait("c1's body", () => (mover = EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == ownerId)) != null, 30);
            if (mover == null) { Verdict("T: the host has c1's body", false); yield break; }
            var starEntry = Manager.Worlds.Get(star).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
            starEntry.Character = mover.LoadContext.Identity.CharacterId.IsValid ? mover.LoadContext.Identity.CharacterId.ToString() : mover.GetComponent<PNStat>().CharacterId.ToString(); starEntry.Prefab = mover.GetComponent<PNFactoryEntity>()?.Prototype;
            PNWorldTransferReceipt starReceipt = null;
            foreach (var template in new[] { null, PNRunDirector.PlayerRole })
            {
                starReceipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { mover }, star, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
                yield return Wait("star transfer finished", () => starReceipt.IsTerminal && !starReceipt.CleanupPending, 120);
                if (starReceipt.State == PNWorldTransferState.Completed || starReceipt.Error == null || !starReceipt.Error.ToString().Contains("explicit replacement")) break;
            }
            Verdict("T: c1's player is transferred into the test_star world", starReceipt.State == PNWorldTransferState.Completed, starReceipt.State + " " + starReceipt.Error);
            yield return new WaitForSeconds(1.5f);   // the ambience view looks for its zones every quarter second
            string hostSig = starController == null ? null : StoneSignature(starController.Data);
            Verdict("T: the host's test_star world has its stones and one petal zone", starController != null && hostSig != null && !hostSig.StartsWith("0 ") && starController.Ambience != null && starController.Ambience.ZonesKnown == 1, hostSig + " zones " + starController?.Ambience?.ZonesKnown);
            if (starController == null) yield break;
            string hostField = SyncedFieldSignature(starController, star);
            Mark("U", hostField + "|" + ClockOffset(starController).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            Mark("T", star.InstanceId + "|" + hostSig);
            yield return Wait("c1 T", () => Has("c1-T-seen"), 90);
            Verdict("T: the client saw the same stones and the zone", Has("c1-T-seen") && Read("c1-T-seen") == "same", Has("c1-T-seen") ? Read("c1-T-seen") : "no answer");
            yield return Wait("c1 U", () => Has("c1-U-seen"), 60);
            Verdict("U: the client's synced seed and pieces, and its synced clock, match the host's", Has("c1-U-seen") && Read("c1-U-seen").StartsWith("same"), Has("c1-U-seen") ? Read("c1-U-seen") : "no answer");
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

            yield return Wait("S", () => Has("S"), 10);
            string sd = Read("S"); seen = false;
            yield return Wait("S seen", () => seen = SeesShape(sd, out detail), 30);
            Verdict("c1: S: the late joiner has the hammered shape (held) and the map decor", seen, detail);
            yield return Wait("D", () => Has("D"), 120);
            string dd = Read("D"); seen = false;
            yield return Wait("D seen", () => seen = SeesShape(dd, out detail), 30);
            Verdict("c1: D: a shape and decor made while it watches arrive too", seen, detail);
            Mark("c1-D");

            // H: hammer the held soil square the host laid, through the command the hand sends
            yield return Wait("H", () => Has("H"), 120);
            var h = Read("H").Split(' ').Select(int.Parse).ToArray();
            var hub = EveRegistrySession.Context.Registry; var choices = PNItemPlacing.HammerChoices(hub, hub.Grounds().Get(Soil));
            var pick = choices[Math.Min(2, choices.Count - 2)];
            yield return new WaitForSeconds(.5f);
            Game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.UseCommand, new PNPlaceRequest(0, h[0], h[1], shape: pick.Shape, variant: pick.Variant).ToJson());   // as the hand sends it
            Mark("c1-H", pick.Shape + " " + pick.Variant);
            yield return Wait("H done", () => Has("H-done"), 30);
            var rdata = Grid(Replica())?.Data; int f2 = rdata?.GroundFactor ?? 1; string mineShape = null;
            seen = false; yield return Wait("H seen", () =>
            {
                var top = rdata.Layer(h[0] / f2, h[1] / f2, rdata.LayerCount(h[0] / f2, h[1] / f2) - 1);
                mineShape = rdata.Shapes[top.Shape].Id + " " + top.Variant + " " + top.Held; return mineShape == Read("H-done");
            }, 30, v => seen = v);
            Verdict("c1: H: its own hammer command comes back as the same held shape", seen, mineShape + " host " + Read("H-done"));
            Mark("c1-H-seen");

            // R: put a pebble down beside its body by fine position, then break it
            yield return Wait("R", () => Has("R"), 60);
            var pos = mine.transform.position; float rc = rdata.CellSize;
            int nx = Mathf.FloorToInt((pos.x - 1.5f) / rc), nz = Mathf.FloorToInt(pos.z / rc), gf2 = Mathf.RoundToInt(2f / rc);
            int fpx = PNPlacementFine.CellCentre(nx, gf2), fpz = PNPlacementFine.CellCentre(nz, gf2);
            Game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.UseCommand, new PNPlaceRequest(1, nx, nz, 0, 0, fpx, fpz).ToJson());
            Mark("c1-R-placed");
            yield return Wait("R placed", () => Has("R-placed"), 30);
            var rp = Read("R-placed").Split(' ').Select(int.Parse).ToArray();
            seen = false; yield return Wait("R seen", () => Copy?.Get(rp[0]) != null, 30, v => seen = v);
            Verdict("c1: R: its pebble arrives in its copy", seen);
            var cmdTarget = PNSyncTarget.ForWorldObject(gridId, Replica().Incarnation, "main", PNGridCommands.ObjectKey);
            Game.Sync.Send(cmdTarget, PNGridCommands.Break, new JObject { ["x"] = rp[1], ["z"] = rp[2] });
            Mark("c1-R-break");
            yield return Wait("R done", () => Has("R-done"), 30);
            gone = false; yield return Wait("R gone", () => Copy?.Get(rp[0]) == null, 30, v => gone = v);
            Verdict("c1: R: the broken pebble leaves its copy", gone);
            yield return Wait("T", () => Has("T"), 60);
            var tParts = Read("T").Split('|'); var starId = Guid.Parse(tParts[0]);
            bool starReady = false; yield return Wait("test_star replica ready", () => Manager.ClientWorldReady(starId), 120, v => starReady = v);
            Verdict("c1: T: the test_star world copy becomes ready", starReady);
            EveWorldContext starCopy = null; PNGridWorldController starView = null;
            yield return Wait("test_star replica controller", () => (starCopy = EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == starId)) != null && (starView = Grid(starCopy)) != null, 30);
            yield return new WaitForSeconds(1.5f);   // the ambience view looks for its zones every quarter second
            string mineSig = starView == null ? "none" : StoneSignature(starView.Data);
            Verdict("c1: T: the scattered stones are the host's, the same decor in the same places", mineSig == tParts[1], mineSig + " host " + tParts[1]);
            Verdict("c1: T: the petal zone is known on the client too", starView != null && starView.Ambience != null && starView.Ambience.ZonesKnown == 1, starView?.Ambience?.ZonesKnown.ToString());
            Mark("c1-T-seen", mineSig == tParts[1] && starView != null && starView.Ambience != null && starView.Ambience.ZonesKnown == 1 ? "same" : "different");
            {
                yield return Wait("U", () => Has("U"), 30);
                var uParts = Read("U").Split('|');
                string mineField = starView == null || starView.Ambience == null ? "none" : SyncedFieldSignature(starView, starCopy);
                double myOffset = starView == null || starView.Ambience == null ? double.NaN : ClockOffset(starView), theirs = double.Parse(uParts[1], System.Globalization.CultureInfo.InvariantCulture);
                bool fieldSame = mineField == uParts[0], clockSame = !double.IsNaN(myOffset) && Math.Abs(myOffset - theirs) < .35;
                Verdict("c1: U: the synced seed and the pieces at one moment are the host's", fieldSame, mineField + " host " + uParts[0]);
                Verdict("c1: U: the synced clock agrees with the host's (offset to the wall clock)", clockSame, "mine " + myOffset.ToString("0.000") + " host " + theirs.ToString("0.000"));
                Mark("c1-U-seen", (fieldSame && clockSame ? "same " : "different ") + mineField + " " + myOffset.ToString("0.000") + " vs " + theirs.ToString("0.000"));
            }
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 60);
        }
    }
}
