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
    // EN: Two real Player processes for using items (Docs/ItemFoundationPlan.md IT4). Active only with `--pn-use-coop=<folder> --pn-use-role=<host|c1> --pn-auto-start=hall`.
    //     Both players are moved into the sandbox test world. The client asks the host with `project_n:item_use_slot`: drinks a potion (cooldown), wears a charm (the practice sword is held, not worn: plan 0.21), takes the charm off,
    //     places a stone layer and a torch (and is refused out of reach or on the same cell, keeping the item). The host does the same for its own player, and cuts one use.
    // VI: Hai Player thật cho việc dùng vật phẩm (IT4).
    public sealed class PNItemUsePlayChecks : MonoBehaviour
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
        private void Say(string text) { log.Add(text); Debug.Log("UseCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
        private static readonly EveId StoneGround = EveId.Parse("project_n:stone");
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-use-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-use-coop=") == null) return;
            var go = new GameObject("PNItemUsePlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNItemUsePlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-use-coop="); role = Arg("--pn-use-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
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

        // ------------------------------------------------------------------------------------------------ both
        private static PNItemUseService ItemUse => EveRegistrySession.IsReady ? PNItemUseService.Of(EveRegistrySession.Context) : null;
        private static readonly EveId Blade = EveId.Parse("project_n:practice_blade"), Charm = EveId.Parse("project_n:practice_charm");
        // Equipment (plan 0.21): 0 head, 1 body, 2 legs, 3-8 accessories; a charm goes to the first free accessory slot.
        private const int AccessorySlot = 3;
        // From the bag screen: drink or put on what stands in the slot. What is in the hand goes through its button (PNHandTestUse).
        private static void Use(int slot) => Game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.UseCommand, new JObject { ["slot"] = slot });
        private static EveEntityLoader BodyIn(EveWorldContext world, long owner)
            => EveRegistrySession.Context.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);
        private static double Health(EveEntityLoader body) => PNVitals.TryRead(body.GetComponent<PNStat>(), PNContentIds.Health, out var current, out _, out _) ? current : -1;
        private static double MaxHealth(EveEntityLoader body) => PNVitals.TryRead(body.GetComponent<PNStat>(), PNContentIds.Health, out _, out var max, out _) ? max : -1;
        private static double Attack(EveEntityLoader body) => body.GetComponent<PNStat>().Evaluate(PNContentModule.AttackPower);
        private static string N(double v) => v.ToString("0.##", Inv);
        // A free ground cell about `dx` cells to the side of the body whose top is not stone yet.
        private static bool FindCell(PNGridWorldController controller, Vector3 at, int dx, EveId ground, out int x, out int z)
        {
            var data = controller.Data; var local = at - controller.Host.transform.position;
            x = Mathf.FloorToInt(local.x / data.CellSize) + dx; z = Mathf.FloorToInt(local.z / data.CellSize);
            for (int dz = 0; dz < 6; dz++)
                if (controller.Placements.At(x, z + dz) == null && PNItemPlacing.CanPlaceGround(EveRegistrySession.Context.Registry, data, ground, x, z + dz, out _, out _)) { z += dz; return true; }
            return false;
        }
        private static bool TopIsStone(PNGridWorldController controller, int x, int z)
        {
            var data = controller.Data; int f = data.GroundFactor, n = data.LayerCount(x / f, z / f);
            return n > 0 && data.Layer(x / f, z / f, n - 1) == PNGroundLayer.Square((ushort)data.GroundIndexOf("project_n:stone"));
        }

        // ------------------------------------------------------------------------------------------------ host
        private IEnumerator Host()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && ItemUse != null, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            Mark("host-lobby", me);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;
            string c1 = Read("c1-lobby").Trim();
            var containers = Containers; var use = ItemUse; var registry = EveRegistrySession.Context.Registry;
            Verdict("a lobby gives no items (roguelite rooms have no item use)", !use.IsEnabled(PNLocalWorldContext.Current?.World));

            EveWorldContext grid = null;
            try { grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; }
            catch (Exception error) { Verdict("the host creates the sandbox test world", false, error.Message); yield break; }
            yield return Wait("grid world ready", () => grid.State == EveWorldState.Ready, 60);
            var controller = PNGridWorldController.Find(grid);
            Verdict("the sandbox test world allows items and building", grid.State == EveWorldState.Ready && controller != null && use.IsEnabled(grid) && use.AllowsBuilding(grid));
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
            // The sandbox test worlds give bodies skill sync (plan 0.21), so bodies from the lobby are replaced there.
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
            var bagKey = PNContainerService.BagOf(c1, grid); var wornKey = PNItemUseService.EquipmentOf(c1, grid);
            var ownBagKey = PNContainerService.BagOf(me, grid); var ownWornKey = PNItemUseService.EquipmentOf(me, grid);
            PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var b) ? b : null;
            bool bags = false; yield return Wait("bags", () => bags = Get(bagKey) != null && Get(wornKey) != null && Get(ownBagKey) != null && Get(ownWornKey) != null, 20);
            Verdict("every player there gets a bag and equipment by itself", bags);
            if (!bags) yield break;
            void Give(PNContainerKey key)
            {
                var r = containers.World.Apply(new PNItemTransaction(new PNItemAdd(key, PNItems.Create(registry, Potion, 3), 0), new PNItemAdd(key, PNItems.Create(registry, Stone, 5), 1),
                    new PNItemAdd(key, PNItems.Create(registry, Torch, 3), 2), new PNItemAdd(key, PNItems.Create(registry, Blade, 1), 3), new PNItemAdd(key, PNItems.Create(registry, Charm, 1), 4)));
                if (!r.Ok) Say("give refused " + r.Refusal);
            }
            Give(bagKey); Give(ownBagKey);
            Mark("in-grid");
            yield return Wait("c1 in grid", () => Has("c1-in-grid"), 120); if (!Has("c1-in-grid")) yield break;
            yield return new WaitForSeconds(1f);

            // The client's steps, watched from the host.
            void Hurt(EveEntityLoader who) { var stat = who.GetComponent<PNStat>(); stat.ReceiveDamage(stat.CreateDamage(90, false, PNContentIds.Physical)); }
            Hurt(body);
            yield return new WaitForSeconds(1f);
            double before = Health(body);
            Mark("A", N(before));
            bool drank = false; yield return Wait("A drank", () => drank = CountOf(Get(bagKey), Potion) == 2, 20);
            Verdict("A: the client's potion takes effect on the host and one potion leaves its bag", drank && Health(body) > before, N(before) + " -> " + N(Health(body)) + " " + Describe(Get(bagKey)) + " last=" + use.LastRefusal);
            yield return Wait("c1 A", () => Has("c1-A"), 60);
            yield return new WaitForSeconds(1f);
            Verdict("A: a second use inside the cooldown is refused and keeps the potion", CountOf(Get(bagKey), Potion) == 2 && use.LastRefusal == PNRefusalCodes.NotReady, Describe(Get(bagKey)) + " last=" + use.LastRefusal);

            double attack = Attack(body), max = MaxHealth(body);
            Mark("B", N(attack) + " " + N(max));
            bool wore = false; yield return Wait("B worn", () => wore = Get(wornKey)[AccessorySlot] != null && Math.Abs(MaxHealth(body) - max - 50) < .01, 20);
            Verdict("B: the charm the client wears (first accessory slot) raises its health on the host", wore, N(max) + " -> " + N(MaxHealth(body)) + " " + Describe(Get(wornKey)));
            Verdict("B: the sword is not worn: it stays in the bag and adds no attack (plan 0.21: no weapon slot)", Get(bagKey)[3] != null && Math.Abs(Attack(body) - attack) < .01 && Enumerable.Range(0, Get(wornKey).Count).All(i => i == AccessorySlot || Get(wornKey)[i] == null), N(attack) + " -> " + N(Attack(body)) + " " + Describe(Get(wornKey)));
            yield return Wait("c1 B", () => Has("c1-B"), 60);
            bool off = false; yield return Wait("C off", () => off = Get(wornKey)[AccessorySlot] == null && Math.Abs(MaxHealth(body) - max) < .01, 20);
            Verdict("C: taking the charm off removes its modifier", off, N(MaxHealth(body)) + " " + Describe(Get(wornKey)));

            // D / E: placing
            var at = body.transform.position;
            bool cells = FindCell(controller, at, 4, StoneGround, out int sx, out int sz) & FindCell(controller, at, -4, StoneGround, out int tx, out int tz);
            Verdict("D: free cells are found beside the client", cells); if (!cells) yield break;
            Mark("D", sx + " " + sz);
            bool laid = false; yield return Wait("D laid", () => laid = TopIsStone(controller, sx, sz) && CountOf(Get(bagKey), Stone) == 4, 20);
            Verdict("D: the client's stone block becomes the top layer of the cell on the host", laid, "top=" + TopIsStone(controller, sx, sz) + " " + Describe(Get(bagKey)) + " last=" + use.LastRefusal);
            yield return Wait("c1 D", () => Has("c1-D"), 90);
            yield return new WaitForSeconds(1f);
            Verdict("D: the same cell again and a cell out of reach cost nothing", CountOf(Get(bagKey), Stone) == 4, Describe(Get(bagKey)) + " last=" + use.LastRefusal);
            var hostLog = PNRefusals.Of(body);
            Verdict("D: the host reports the refusals to the client's body (PL5)", (use.LastRefusal == PNRefusalCodes.TooFar || use.LastRefusal == PNPlacementReasons.Outside) && hostLog != null && hostLog.Sequence >= 2 && hostLog.Latest?.Code == use.LastRefusal,
                "last=" + use.LastRefusal + " seq=" + hostLog?.Sequence + " reported=" + PNRefusals.Reported + " dropped=" + PNRefusals.Dropped);
            Mark("E", tx + " " + tz);
            bool lit = false; yield return Wait("E placed", () => lit = controller.Placements.At(tx, tz) != null && CountOf(Get(bagKey), Torch) == 2, 20);
            Verdict("E: the client's torch stands on the cell on the host", lit, Describe(Get(bagKey)) + " last=" + use.LastRefusal);
            Verdict("E: it stands turned the way the player chose and the style out of range was refused first (PL5)", lit && controller.Placements.At(tx, tz).Direction == 1 && hostLog.Entries.Any(r => r.Code == PNRefusalCodes.Style),
                "dir=" + controller.Placements.At(tx, tz)?.Direction + " log=" + string.Join(",", hostLog.Entries.Select(r => r.Code)));
            yield return Wait("c1 E", () => Has("c1-E"), 90);
            var placed = controller.Placements.At(tx, tz);
            var drops = PNDropService.Of(EveRegistrySession.Context);
            if (placed != null)
            {
                int rolled = drops.Rolled; controller.Placements.Break(placed.Id);
                Verdict("E: a broken torch drops a torch", drops.Rolled == rolled + 1 && drops.ListOf(grid).All.Any(d => d.Stack.Item.ToString() == Torch.ToString()), Describe(drops.ListOf(grid).All));
            }

            // F: the host's own player
            Hurt(own);
            yield return new WaitForSeconds(.5f);
            var skill = own.GetComponent<PNPlayerSkill>();
            double ownBefore = Health(own);
            Use(0);
            yield return new WaitForSeconds(.2f);
            Verdict("F: the host's drink runs as a cast", skill.IsUsingItem, "last=" + use.LastRefusal);
            skill.CancelItemUse();
            yield return new WaitForSeconds(1f);
            Verdict("F: a cut drink keeps the potion and heals nothing", !skill.IsUsingItem && CountOf(Get(ownBagKey), Potion) == 3 && Health(own) <= ownBefore + .01, Describe(Get(ownBagKey)));
            Use(0);
            bool ownDrank = false; yield return Wait("F drank", () => ownDrank = CountOf(Get(ownBagKey), Potion) == 2, 10);
            Verdict("F: the host's potion takes effect", ownDrank && Health(own) > ownBefore, N(ownBefore) + " -> " + N(Health(own)) + " last=" + use.LastRefusal);
            double ownMax = MaxHealth(own);
            Use(4);
            bool ownWore = false; yield return Wait("F wore", () => ownWore = Get(ownWornKey)[AccessorySlot] != null && Math.Abs(MaxHealth(own) - ownMax - 50) < .01, 10);
            Verdict("F: the host's charm raises its health", ownWore, N(ownMax) + " -> " + N(MaxHealth(own)));
            bool ownCell = FindCell(controller, own.transform.position, 5, StoneGround, out int hx, out int hz);
            if (ownCell)
            {
                yield return PNHandTestUse.Place(own, 1, hx, hz);
                bool ownLaid = false; yield return Wait("F laid", () => ownLaid = TopIsStone(controller, hx, hz) && CountOf(Get(ownBagKey), Stone) == 4, 10);
                Verdict("F: the host's stone block is laid", ownLaid, "last=" + use.LastRefusal);
                Mark("F", hx + " " + hz);
            }
            else { Verdict("F: a free cell beside the host", false); Mark("F", "none"); }
            bool torchCell = FindCell(controller, own.transform.position, -5, StoneGround, out int ix, out int iz);
            if (torchCell)
            {
                yield return PNHandTestUse.Place(own, 2, ix, iz);
                bool ownLit = false; yield return Wait("F torch", () => ownLit = controller.Placements.At(ix, iz) != null && CountOf(Get(ownBagKey), Torch) == 2, 10);
                Verdict("F: the host's torch is placed", ownLit, "last=" + use.LastRefusal);
            }
            // G: a chest, opened and filled by the client
            {
                var crate = EveId.Parse("project_n:wooden_crate");
                containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(registry, crate, 1), 5), new PNItemAdd(bagKey, PNItems.Create(registry, Wood, 7), 25)));
                var definition = registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(PNItemUseIds.ChestPlaceable);
                var local = body.transform.position - controller.Host.transform.position;
                int px = Mathf.FloorToInt(local.x / controller.Data.CellSize), pz = Mathf.FloorToInt(local.z / controller.Data.CellSize), cx = -1, cz = -1;
                foreach (var (dx, dz) in new[] { (0, 2), (0, -2), (-1, 2), (-1, -2), (1, 1), (-2, 1), (1, -1), (-2, -1) })
                    if (controller.Placements.CanPlace(definition, px + dx, pz + dz, 0, out _)) { cx = px + dx; cz = pz + dz; break; }
                Verdict("G: room for a chest beside the client", cx >= 0);
                Mark("G", cx + " " + cz);
                yield return Wait("c1 opened", () => Has("c1-G-open"), 60);
                var chests = containers.Opened(ownerId).ToList();
                Verdict("G: the host has the chest open for the client only", chests.Count == 1 && !containers.Opened(0).Any(), "open " + chests.Count);
                yield return Wait("c1 closed", () => Has("c1-G"), 90);
                bool closed = false; yield return Wait("G closed", () => closed = !containers.Opened(ownerId).Any(), 10);
                var held = chests.Count == 1 ? chests[0] : null;
                Verdict("G: what the client put in stays in the closed chest", closed && held != null && CountOf(held, Potion) == 2 && CountOf(Get(bagKey), Potion) == 0, Describe(held));
                var thing = cx >= 0 ? controller.Placements.At(cx, cz) : null;
                if (thing != null && held != null)
                {
                    // The chest stands beside the client, so what falls out may be picked up at once: count the floor and both bags together.
                    int Anywhere(EveId item) => drops.ListOf(grid).All.Where(x => x.Stack.Item.ToString() == item.ToString()).Sum(x => x.Stack.Count) + Math.Max(0, CountOf(Get(bagKey), item)) + Math.Max(0, CountOf(Get(ownBagKey), item));
                    int potions = Anywhere(Potion), crates = Anywhere(crate), rolled = drops.Rolled;
                    var chestKey = held.Key;
                    controller.Placements.Break(thing.Id);
                    yield return new WaitForSeconds(2f);
                    Verdict("G: a broken chest spills what it held and gives itself back", Anywhere(Potion) == potions + 2 && Anywhere(crate) == crates + 1 && !containers.World.TryGet(chestKey, out _),
                        "potions " + potions + " -> " + Anywhere(Potion) + ", crates " + crates + " -> " + Anywhere(crate) + ", rolled " + (drops.Rolled - rolled) + " floor " + Describe(drops.ListOf(grid).All) + " bag " + Describe(Get(bagKey)));
                }
                else Verdict("G: the chest stands", false);
            }
            yield return Wait("c1 finished", () => Has("c1-finished"), 120);
            Say("used " + use.Used + ", placed " + use.Placed);
            Mark("host-done");
            yield return new WaitForSeconds(1f);
        }

        // ------------------------------------------------------------------------------------------------ client
        // The bag screen of this machine (internal to the game assembly, read by reflection): a property, or a call without arguments.
        private static object BagView()
        {
            var ui = FindAnyObjectByType<PNUiRuntime>();
            return ui == null ? null : typeof(PNUiRuntime).GetProperty("Bag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(ui);
        }
        private static bool ViewIs(string property)
        {
            var view = BagView();
            return view != null && view.GetType().GetProperty(property, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(view) is bool value && value;
        }
        private EveWorldContext Replica() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady && ItemUse != null, 120, v => inLobby = v);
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
            yield return Wait("own body in the copy", () => { mine = BodyIn(Replica(), EveRegistrySession.Context.LocalOwnerId ?? -1); return mine != null; }, 120);
            Verdict("c1: its own body is in the world copy", mine != null); if (mine == null) yield break;
            var containers = Containers; var world = Replica();
            var bagKey = PNContainerService.BagOf(me, world); var wornKey = PNItemUseService.EquipmentOf(me, world);
            PNContainer Get(PNContainerKey key) => containers.Replica != null && containers.Replica.TryGet(key, out var b) ? b : null;
            bool got = false; yield return Wait("bag copy", () => got = CountOf(Get(bagKey), Potion) == 3 && Get(wornKey) != null, 30);
            Verdict("c1: its bag and equipment arrive", got, Describe(Get(bagKey))); if (!got) yield break;
            bool shows = false; yield return Wait("its quick bar", () => shows = ViewIs("Available"), 20);
            Verdict("c1: its screen shows the quick bar", shows);
            Mark("c1-in-grid");

            yield return Wait("A", () => Has("A"), 60);
            double before = double.Parse(Read("A").Trim(), Inv);
            yield return PNHandTestUse.Use(mine, 0);
            bool drank = false; yield return Wait("A drank", () => drank = CountOf(Get(bagKey), Potion) == 2 && Health(mine) > before + 1, 20);
            Verdict("c1: A: it sees one potion gone and its health up", drank, N(before) + " -> " + N(Health(mine)) + " " + Describe(Get(bagKey)));
            // The hand and the bag wait for the same Ability: the button finds it here, the bag's command is refused by the host.
            var myHand = mine.GetComponent<PNPlayerSkill>(); bool waits = false; yield return Wait("A waits", () => waits = myHand.Abilities.IsActive(EveId.Parse("project_n:potion_wait")), 3);
            yield return PNHandTestUse.Use(mine, 0);
            Verdict("c1: A: its own button already knows it has to wait", waits && myHand.Choice.Refused == PNRefusalCodes.NotReady, "waits " + waits + " said " + myHand.Choice.Refused);
            Use(0);
            Mark("c1-A");

            yield return Wait("B", () => Has("B"), 60);
            var b = Read("B").Trim().Split(' '); double attack = double.Parse(b[0], Inv), max = double.Parse(b[1], Inv);
            Use(3); yield return new WaitForSeconds(.5f); Use(4);
            bool wore = false; yield return Wait("B worn", () => wore = Get(wornKey)[AccessorySlot] != null && Get(bagKey)[4] == null && Math.Abs(MaxHealth(mine) - max - 50) < .01, 20);
            Verdict("c1: B: it sees the charm it wears and its larger health", wore, N(max) + " -> " + N(MaxHealth(mine)) + " " + Describe(Get(wornKey)));
            Verdict("c1: B: using the sword wears nothing: it stays in the bag", Get(bagKey)[3] != null, Describe(Get(bagKey)));
            yield return new WaitForSeconds(1.5f);
            Mark("c1-B");
            // C: off with a plain container move
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand,
                PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(wornKey, AccessorySlot, bagKey, 4, 1) }, k => Get(k).Version));
            yield return Wait("C off", () => Get(wornKey)[AccessorySlot] == null && Get(bagKey)[4] != null, 20);
            Verdict("c1: C: the charm is back in its bag", Get(bagKey)[4] != null, Describe(Get(bagKey)));

            var controller = PNGridWorldController.Find(world);
            yield return Wait("D", () => Has("D"), 60);
            var d = Read("D").Trim().Split(' '); int sx = int.Parse(d[0]), sz = int.Parse(d[1]);
            yield return PNHandTestUse.Place(mine, 1, sx, sz);
            bool laid = false; yield return Wait("D laid", () => laid = TopIsStone(controller, sx, sz) && CountOf(Get(bagKey), Stone) == 4, 20);
            Verdict("c1: D: the stone layer shows in its copy of the world", laid, "top=" + TopIsStone(controller, sx, sz) + " " + Describe(Get(bagKey)));
            // This machine would not ask for these two itself; the host has to say no on its own.
            FindCell(controller, mine.transform.position, 4, StoneGround, out int ox, out int oz);
            // The first use runs its time out here, or the press comes while the hand is still busy. The far cell is in the world: a number that is no cell at all is no choice, and begins nothing.
            yield return new WaitForSeconds(.5f); int far = sx > controller.Data.Width / 2 ? 0 : controller.Data.Width - 1;
            yield return PNHandTestUse.Place(mine, 1, ox, oz, forged: new PNPlaceRequest(1, sx, sz)); yield return new WaitForSeconds(.5f);
            yield return PNHandTestUse.Place(mine, 1, ox, oz, forged: new PNPlaceRequest(1, far, sz));
            bool told = false; yield return Wait("D refusals", () => { var log = PNRefusals.Of(mine); return told = log != null && log.Sequence >= 2 && (log.Latest?.Code == PNRefusalCodes.TooFar || log.Latest?.Code == PNPlacementReasons.Outside); }, 20);
            Verdict("c1: D: its own refusals arrive with their codes (project_n:refusals, PL5)", told, "seq=" + PNRefusals.Of(mine)?.Sequence + " latest=" + PNRefusals.Of(mine)?.Latest?.Code);
            Verdict("c1: D: the reason has words in the language tables", PNLocalization.Text(PNRefusalCodes.TooFar, null, "") != "");
            Mark("c1-D");
            yield return Wait("E", () => Has("E"), 60);
            var e = Read("E").Trim().Split(' '); int tx = int.Parse(e[0]), tz = int.Parse(e[1]);
            yield return PNHandTestUse.Place(mine, 2, tx, tz, 1, forged: new PNPlaceRequest(2, tx, tz, 1, PNPlaceRequest.MaxStyle)); yield return new WaitForSeconds(.5f);
            yield return PNHandTestUse.Place(mine, 2, tx, tz, 1);
            bool lit = false; yield return Wait("E placed", () => lit = controller.Placements.At(tx, tz) != null && CountOf(Get(bagKey), Torch) == 2, 20);
            Verdict("c1: E: the torch shows in its copy of the world", lit, Describe(Get(bagKey)));
            Mark("c1-E");
            yield return Wait("F", () => Has("F"), 90);
            if (Read("F").Trim() != "none")
            {
                var f = Read("F").Trim().Split(' '); int hx = int.Parse(f[0]), hz = int.Parse(f[1]);
                bool seen = false; yield return Wait("F seen", () => seen = TopIsStone(controller, hx, hz), 20);
                Verdict("c1: F: the host's stone layer shows too", seen);
            }
            yield return Wait("G", () => Has("G"), 120);
            if (Has("G"))
            {
                var g = Read("G").Trim().Split(' '); int cx = int.Parse(g[0]), cz = int.Parse(g[1]);
                long owner = EveRegistrySession.Context.LocalOwnerId ?? -1;
                yield return Wait("crate", () => Get(bagKey)[5] != null && Get(bagKey)[25] != null, 20);
                yield return PNHandTestUse.Place(mine, 5, cx, cz);
                bool stands = false; yield return Wait("G placed", () => stands = controller.Placements.At(cx, cz) != null, 20);
                Verdict("c1: G: its chest shows in its copy of the world", stands);
                var scanner = new PNInteractionScanner();
                bool offered = false;
                yield return Wait("chest in the list", () =>
                {
                    scanner.Refresh(Game, mine);
                    for (int i = 0; i < scanner.Entries.Count; i++) if (scanner.Entries[i].LabelKey.EndsWith("open_chest", StringComparison.Ordinal)) { scanner.Select(i); return offered = scanner.Entries[i].Usable; }
                    return false;
                }, 20);
                Verdict("c1: G: the chest is offered in its interaction list", offered, "entries " + scanner.Entries.Count);
                if (offered) scanner.UseSelected(Game);
                PNContainer chest = null; bool opened = false; yield return Wait("G open", () => opened = (chest = containers.Opened(owner).FirstOrDefault()) != null, 20);
                Verdict("c1: G: opening it sends it the chest", opened);
                bool onScreen = false; yield return Wait("G screen", () => onScreen = ViewIs("IsOpen") && ViewIs("HasChest"), 10);
                Verdict("c1: G: its bag screen opens with the chest by itself", onScreen);
                yield return new WaitForSeconds(.5f);
                Mark("c1-G-open");
                if (opened)
                {
                    var chestKey = chest.Key;
                    Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand,
                        PNContainerCommand.Payload(new PNItemOp[] { new PNItemQuickMove(bagKey, 0, chestKey) }, k => containers.Replica.TryGet(k, out var c) ? c.Version : 0));
                    bool moved = false; yield return Wait("G moved", () => moved = containers.Replica.TryGet(chestKey, out var c) && CountOf(c, Potion) == 2 && Get(bagKey)[0] == null, 20);
                    Verdict("c1: G: a stack goes from its bag into the chest", moved, Describe(Get(bagKey)));
                    Game.Sync.Send(PNSyncTarget.Session, PNItemUseIds.SortCommand, new JObject { ["type"] = bagKey.Type.ToString(), ["owner"] = bagKey.Owner, ["from"] = 10 });
                    bool sorted = false; yield return Wait("G sorted", () => sorted = Get(bagKey)[25] == null && Get(bagKey)[10] != null, 20);
                    Verdict("c1: G: its sort tidies the rest of the bag", sorted, Describe(Get(bagKey)));
                    var view = BagView();
                    view?.GetType().GetMethod("Close", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(view, null);
                    bool gone = false; yield return Wait("G closed", () => gone = !containers.Opened(owner).Any(), 20);
                    Verdict("c1: G: closing its screen takes the chest away from it", gone && !ViewIs("IsOpen"), "still " + containers.Opened(owner).Count());
                }
                Mark("c1-G");
            }
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 120);
        }
    }
}
