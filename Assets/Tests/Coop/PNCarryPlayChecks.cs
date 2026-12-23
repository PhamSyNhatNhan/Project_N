using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // EN: Two real Player processes for control layouts and carrying (Docs/ItemFoundationPlan.md IT6). Active only with `--pn-carry-coop=<folder> --pn-carry-role=<host|c1> --pn-auto-start=hall`; `--pn-carry-character=<id>` picks both characters
    //     (the attack items need one whose attack runs with nothing to hit, such as project_n:gura; they are SKIP otherwise).
    //     Both players are moved into the sandbox test world. Every way a carried gear can leave the hands is checked on both machines, and that the controls follow: put down, install and take out, a broken
    //     machine, removal by code, a use, a running strike and repeated strikes cut by picking up, a world change, death, and the carrier leaving the game.
    //     In the sandbox worlds a player has a body with the hand buttons (PNSandboxSkill, SandboxControlsPlan SC2a); both players hold the practice sword (quick slot 0), which gives hand_1 its slash; carrying closes
    //     every button.
    //     The client's own presses need `project_n:skill_sync` (the sandbox test worlds have it); they are reported as SKIP without it.
    // VI: Hai Player thật cho bộ điều khiển theo trạng thái và việc cầm đồ (IT6): mọi đường kết thúc, ở cả hai máy.
    public sealed class PNCarryPlayChecks : MonoBehaviour
    {
        private string folder, role;
        private int passes, fails;
        private Guid gridId;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static readonly EveId Gear = EveId.Parse("project_n:machine_gear"), Wood = EveId.Parse("project_n:wood"), Potion = EveId.Parse("project_n:health_potion"),
            GearThing = EveId.Parse("project_n:placeable_gear"), MachineThing = EveId.Parse("project_n:placeable_machine"), Layout = EveId.Parse("project_n:layout_carrying"),
            Blade = EveId.Parse("project_n:practice_blade"), Hand1 = EveId.Parse("project_n:hand_1");
        private const int PotionSlot = 2;
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private bool Has(string name) => File.Exists(Path.Combine(folder, name));
        private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
        private PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
        private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
        private static PNContainerService Containers => EveRegistrySession.IsReady ? PNContainerService.Of(EveRegistrySession.Context) : null;
        private static PNCarryService Carry => EveRegistrySession.IsReady ? PNCarryService.Of(EveRegistrySession.Context) : null;
        private static PNControlLayoutService Layouts => EveRegistrySession.IsReady ? PNControlLayoutService.Of(EveRegistrySession.Context) : null;
        private void Say(string text) { log.Add(text); Debug.Log("CarryCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-carry-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-carry-coop=") == null) return;
            var go = new GameObject("PNCarryPlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNCarryPlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-carry-coop="); role = Arg("--pn-carry-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
            Mark(role + "-started");
            PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile_" + role)));
            if (Arg("--pn-carry-character=") is string character) PNPlayerProfileService.SetLastCharacter(character);
            var run = role == "host" ? Host() : Client();
            while (true)
            {
                bool more; try { more = run.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
                if (!more) break; yield return run.Current;
            }
            Finish();
            if (role != "host") yield break;   // the client already quit
            Application.Quit(fails == 0 ? 0 : 1);
        }

        private bool finished;
        private void Finish()
        {
            if (finished) return; finished = true;
            lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 240 ? e.Substring(0, 240) : e)));
            Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
            File.WriteAllText(Path.Combine(folder, role + ".txt"), (fails == 0 ? "PASS " : "FAIL ") + passes + "\n" + string.Join("\n", log));
        }

        private IEnumerator Wait(string what, Func<bool> condition, float seconds, Action<bool> result = null)
        {
            float until = Time.realtimeSinceStartup + seconds; bool ok = false;
            while (Time.realtimeSinceStartup < until) { bool now = false; try { now = condition(); } catch (Exception error) { Say("wait " + what + " threw " + error.Message); } if (now) { ok = true; break; } yield return null; }
            if (!ok) Say("TIMEOUT waiting for " + what + (Manager != null ? " (" + Manager.LastFailure + ")" : ""));
            result?.Invoke(ok);
        }

        // ------------------------------------------------------------------------------------------------ both
        private static EveEntityLoader BodyIn(EveWorldContext world, long owner)
            => EveRegistrySession.Context.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner);
        private static PNPlayerSkill SkillOf(EveEntityLoader body) => body.GetComponent<PNPlayerSkill>();
        private static bool Holds(PNContainer c, EveId item) => c != null && c[0] != null && c[0].Item.ToString() == item.ToString();
        private static bool Empty(PNContainer c) => c != null && c[0] == null;
        private static bool Carrying(EveEntityLoader body) => Layouts.Applied(body)?.Id == Layout;
        // The controls as this machine applies them (plan 0.21): carrying closes every slot, the dash included (the left button puts down).
        private static bool CarryingControls(EveEntityLoader body) => Carrying(body) && SkillOf(body) is PNSandboxSkill && !SkillOf(body).Slots.Any(SkillOf(body).IsSlotOpen);
        // Free hands in a sandbox world: the hand buttons, all open, no layout; which of them has work is what is held.
        private static bool OwnControls(EveEntityLoader body) => SkillOf(body) is PNSandboxSkill hand && Layouts.Applied(body) == null && hand.Slots.Count >= 4 && hand.Slots.All(hand.IsSlotOpen);
        private static bool EmptyHanded(EveEntityLoader body) => OwnControls(body) && SkillOf(body) is PNSandboxSkill hand && !hand.Slots.Any(hand.HasWork);
        private static bool Armed(EveEntityLoader body) => OwnControls(body) && SkillOf(body) is PNSandboxSkill hand && hand.Slots.All(s => hand.HasWork(s) == (s == Hand1));
        private static string Controls(EveEntityLoader body) => "layout " + (Layouts.Applied(body)?.Id.ToString() ?? "none") + " open " + string.Join(",", SkillOf(body).Slots.Where(SkillOf(body).IsSlotOpen).Select(x => x.Path)) + " with work " + (SkillOf(body) is PNSandboxSkill hand ? string.Join(",", hand.Slots.Where(hand.HasWork).Select(x => x.Path)) : "not a sandbox body");
        private static int Things(PNGridWorldController controller, EveId thing) => controller.Placements.All.Count(p => p.Definition.Id.ToString() == thing.ToString());
        private static void Tap(PNPlayerSkill skill, EveId slot, PNSkillInteraction interaction, params PNSkillInputPhase[] phases)
        { foreach (var phase in phases) skill.RequestSlot(slot, new PNSkillInputEvent(phase, interaction)); }
        // Uses the entry whose label ends with `label`; says whether it was there and usable.
        private IEnumerator Interact(EveEntityLoader body, string label, bool use, Action<bool, bool> result)
        {
            var scanner = new PNInteractionScanner(); bool offered = false, usable = false;
            yield return Wait(label + " in the list", () =>
            {
                scanner.Refresh(Game, body);
                for (int i = 0; i < scanner.Entries.Count; i++)
                    if (scanner.Entries[i].LabelKey.EndsWith(label, StringComparison.Ordinal)) { scanner.Select(i); offered = true; usable = scanner.Entries[i].Usable; return !use || usable; }
                return false;
            }, 10);
            if (use && usable) scanner.UseSelected(Game);
            result(offered, usable);
        }
        private bool Place(PNGridWorldController controller, EveEntityLoader body, EveId thing, params (int, int)[] offsets)
        {
            var definition = EveRegistrySession.Context.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing);
            var local = body.transform.position - controller.Host.transform.position;
            int px = Mathf.FloorToInt(local.x / controller.Data.CellSize), pz = Mathf.FloorToInt(local.z / controller.Data.CellSize);
            foreach (var (dx, dz) in offsets) if (controller.Placements.TryPlace(definition, px + dx, pz + dz, 0, out _, out _)) return true;
            Say("no room for " + thing); return false;
        }
        private static readonly (int, int)[] GearSpots = { (2, 0), (-2, 0), (0, 2), (0, -2), (2, 1), (-2, 1), (1, -2), (-1, -2) };
        private static readonly (int, int)[] MachineSpots = { (-1, 1), (-1, -3), (1, -1), (-3, -1), (0, 1), (-2, -3) };

        // A destination that gives bodies other entity modules (one with skill sync) takes new bodies; the same bodies are moved otherwise.
        private IEnumerator Transfer(EveEntityLoader[] actors, EveWorldContext destination, Action<PNWorldTransferReceipt> result)
        {
            PNWorldTransferReceipt receipt = null;
            foreach (var template in new[] { null, PNRunDirector.PlayerRole })
            {
                try { receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), actors, destination, "main", PNGridWorldProvider.PlayerSpawnEntry, template)); }
                catch (Exception error) { Say("transfer refused " + error.Message); receipt = null; break; }
                yield return Wait("transfer finished", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
                if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
                Say("the destination needs new bodies");
            }
            result(receipt);
        }

        // ------------------------------------------------------------------------------------------------ host
        private IEnumerator Host()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && Carry != null, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            Mark("host-lobby", me);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;
            string c1 = Read("c1-lobby").Trim();
            var containers = Containers; var carry = Carry; var registry = EveRegistrySession.Context.Registry;
            Verdict("a lobby carries nothing", !carry.IsEnabled(PNLocalWorldContext.Current?.World));

            EveWorldContext grid = null;
            try { grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; }
            catch (Exception error) { Verdict("the host creates the sandbox test world", false, error.Message); yield break; }
            yield return Wait("grid world ready", () => grid.State == EveWorldState.Ready, 60);
            var controller = PNGridWorldController.Find(grid);
            Verdict("the sandbox test world carries", grid.State == EveWorldState.Ready && controller != null && carry.IsEnabled(grid));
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
            string character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString();
            var prototype = body.GetComponent<PNFactoryEntity>()?.Prototype;
            void Entry(EveWorldContext world)
            {
                var entry = Manager.Worlds.Get(world).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
                entry.Character = character; entry.Prefab = prototype;
            }
            Entry(grid);
            PNWorldTransferReceipt receipt = null;
            var moving = Transfer(new[] { body, own }, grid, r => receipt = r);
            while (moving.MoveNext()) yield return moving.Current;
            Verdict("both players are transferred into the world", receipt?.State == PNWorldTransferState.Completed, receipt?.State + " " + receipt?.Error);
            if (receipt?.State != PNWorldTransferState.Completed) yield break;
            body = BodyIn(grid, ownerId); own = BodyIn(grid, 0);
            if (body == null || own == null) { Verdict("both bodies are in the world", false); yield break; }
            var handsKey = PNCarryService.HandsOf(c1, grid); var bagKey = PNContainerService.BagOf(c1, grid);
            bool skills = body.GetComponent<PNSkillRemoteInput>() != null;
            PNContainer Get(PNContainerKey key) => containers.World.TryGet(key, out var b) ? b : null;
            bool ready = false; yield return Wait("hands", () => ready = Get(handsKey) != null && Get(bagKey) != null, 20);
            Verdict("every player there gets empty hands and a sandbox body (hand buttons, no skill, no dash) by itself", ready && Empty(Get(handsKey)) && EmptyHanded(body) && EmptyHanded(own), Controls(body) + " / " + Controls(own));
            if (!ready) yield break;
            var ownBag = PNContainerService.BagOf(me, grid);
            yield return Wait("own bag", () => Get(ownBag) != null, 10);
            containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(registry, Blade, 1), 0), new PNItemAdd(bagKey, PNItems.Create(registry, EveId.Parse("project_n:wooden_crate"), 1), 1),
                new PNItemAdd(bagKey, PNItems.Create(registry, Potion, 3), PotionSlot), new PNItemAdd(ownBag, PNItems.Create(registry, Blade, 1), 0)));
            bool armed = false; yield return Wait("armed", () => armed = Armed(body) && Armed(own), 20);
            Verdict("the practice sword in the selected quick slot gives work to hand_1 alone, for both players", armed, Controls(body) + " / " + Controls(own));
            Mark("in-grid");
            yield return Wait("c1 in grid", () => Has("c1-in-grid"), 120); if (!Has("c1-in-grid")) yield break;
            yield return new WaitForSeconds(1f);

            // A: pick up, every slot (the dash too) is refused here and nothing the client presses runs, put down.
            bool stood = Place(controller, body, GearThing, GearSpots);
            Verdict("A: a gear stands beside the client", stood); if (!stood) yield break;
            int gears = Things(controller, GearThing);
            Mark("A");
            bool held = false; yield return Wait("A held", () => held = Holds(Get(handsKey), Gear) && CarryingControls(body), 20);
            Verdict("A: the client picked it up: it left the floor and the host closes the client's slots", held && Things(controller, GearThing) == gears - 1, Controls(body));
            Verdict("A: a press of a closed slot is refused here as well", !SkillOf(body).RequestSlot(Hand1, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)));
            long serial = SkillOf(body).ActivationSerial;
            Mark("A-held");
            yield return Wait("c1 A pressed", () => Has("c1-A-pressed"), 60);
            if (!skills) Say("SKIP A: the client's presses on the host (no skill sync in this world)");
            else
            {
                yield return new WaitForSeconds(1f);
                Verdict("A: nothing the client pressed runs on the host while carrying (no dash)", SkillOf(body).ActivationSerial == serial && SkillOf(body).CurrentInvocation == null, "activations " + serial + " -> " + SkillOf(body).ActivationSerial);
            }
            Mark("A-dashed");
            bool down = false; yield return Wait("A down", () => down = Empty(Get(handsKey)) && Things(controller, GearThing) == gears && OwnControls(body), 20);
            Verdict("A: put down: it stands again, the hands are empty, the controls are back", down, Controls(body) + " gears " + Things(controller, GearThing));
            yield return Wait("c1 A", () => Has("c1-A"), 60);

            // B: a use and a held attack are cut by picking up.
            yield return new WaitForSeconds(1f);
            var stat = body.GetComponent<PNStat>(); stat.ReceiveDamage(stat.CreateDamage(90, false, PNContentIds.Physical));
            yield return new WaitForSeconds(.5f);
            var gear = controller.Placements.All.First(p => p.Definition.Id.ToString() == GearThing.ToString());
            Game.ItemUse.Use(ownerId, PotionSlot);
            yield return null;
            bool using0 = SkillOf(body).IsUsingItem;
            bool grabbed = carry.PickUp(grid, ownerId, gear.EffectiveKey);
            yield return new WaitForSeconds(1.2f);
            Verdict("B: picking up cuts a drink and keeps the potion", using0 && grabbed && !SkillOf(body).IsUsingItem && Get(bagKey)[PotionSlot].Count == 3, "using " + using0 + " grabbed " + grabbed + " potions " + Get(bagKey)[PotionSlot]?.Count);
            Verdict("B: no item is used while carrying", Game.ItemUse.Use(ownerId, PotionSlot) == PNRefusalCodes.HandsBusy, Game.ItemUse.LastRefusal);
            Verdict("B: a chest stands beside the client", Place(controller, body, PNItemUseIds.ChestPlaceable, GearSpots));
            Mark("B-held");
            yield return Wait("c1 B", () => Has("c1-B"), 60);
            foreach (var chest in controller.Placements.All.Where(p => p.Definition.Id.ToString() == PNItemUseIds.ChestPlaceable.ToString()).ToList()) controller.Placements.Remove(chest.Id);
            carry.PutDown(ownerId);
            yield return Wait("B down", () => OwnControls(body), 10);
            // The host's own player: a running slash of the sword is cut by picking up (this needs no skill sync).
            {
                var ownSkill = SkillOf(own);
                var known = new HashSet<string>(controller.Placements.All.Select(p => p.EffectiveKey));
                bool placedOwn = Place(controller, own, GearThing, GearSpots);
                var near0 = placedOwn ? controller.Placements.All.First(p => !known.Contains(p.EffectiveKey)) : null;
                long start = ownSkill.ActivationSerial;
                Tap(ownSkill, Hand1, PNSkillInteraction.Tap, PNSkillInputPhase.Started, PNSkillInputPhase.Performed, PNSkillInputPhase.Canceled);
                bool casting = ownSkill.CurrentInvocation != null;
                if (!casting) { yield return Wait("own attack", () => casting = ownSkill.CurrentInvocation != null, 3); }
                bool took = placedOwn && carry.PickUp(grid, 0, near0.EffectiveKey);
                yield return null; yield return null;
                Verdict("B: the sword slashes at nothing, and picking up cuts the slash", casting && took && ownSkill.CurrentInvocation == null && CarryingControls(own), "casting " + casting + " took " + took + " activations " + start + " -> " + ownSkill.ActivationSerial + " " + Controls(own));
                long stopped = ownSkill.ActivationSerial;
                bool refused = !ownSkill.RequestSlot(Hand1, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                yield return new WaitForSeconds(1f);
                Verdict("B: and its next press does nothing", refused && ownSkill.ActivationSerial == stopped && ownSkill.CurrentInvocation == null, "refused " + refused);
                carry.PutDown(0);
                yield return Wait("own down", () => OwnControls(own), 10);
                foreach (var added in controller.Placements.All.Where(p => !known.Contains(p.EffectiveKey)).ToList()) controller.Placements.Remove(added.Id);
            }
            if (!skills) Say("SKIP B: the client's slashes (no skill sync in this world)");
            else
            {
                long beforeHold = SkillOf(body).ActivationSerial;
                Mark("B-hold");
                bool swung = false; yield return Wait("B swinging", () => swung = SkillOf(body).ActivationSerial >= beforeHold + 2, 10);
                Verdict("B: the client's sword slashes run on the host", swung, "activations " + beforeHold + " -> " + SkillOf(body).ActivationSerial);
                gear = controller.Placements.All.First(p => p.Definition.Id.ToString() == GearThing.ToString());
                carry.PickUp(grid, ownerId, gear.EffectiveKey);
                bool letGo = false; yield return Wait("B closed", () => letGo = CarryingControls(body) && SkillOf(body).CurrentInvocation == null, 10);
                Verdict("B: picking up closes the client's attack on the host and cuts a running slash", letGo, Controls(body));
                yield return new WaitForSeconds(1f);
                long stopped = SkillOf(body).ActivationSerial;
                yield return new WaitForSeconds(2f);
                Verdict("B: and its slashes stop: no cast runs and its next presses do nothing", SkillOf(body).ActivationSerial == stopped && SkillOf(body).CurrentInvocation == null, "activations " + beforeHold + " -> " + stopped + " -> " + SkillOf(body).ActivationSerial);
                Mark("B-let-go");
                yield return Wait("c1 B3", () => Has("c1-B3"), 60);
                carry.PutDown(ownerId);
                yield return Wait("B down again", () => OwnControls(body), 10);
            }

            // C: install, the machine works, take out, install, break the machine.
            yield return new WaitForSeconds(1f);
            foreach (var old in controller.Placements.All.Where(p => p.Definition.Id.ToString() == GearThing.ToString()).ToList()) controller.Placements.Remove(old.Id);
            bool both = Place(controller, body, MachineThing, MachineSpots) && Place(controller, body, GearThing, GearSpots);
            Verdict("C: a machine and a gear stand beside the client", both); if (!both) yield break;
            var machine = controller.Placements.All.First(p => p.Definition.Id.ToString() == MachineThing.ToString());
            var slotKey = PNCarryService.SlotOf(machine.EffectiveKey, grid);
            Mark("C");
            bool installed = false; yield return Wait("C installed", () => installed = Holds(Get(slotKey), Gear) && Empty(Get(handsKey)) && OwnControls(body), 30);
            Verdict("C: the client installed the gear: the machine holds it and the controls are back", installed, Controls(body) + " last carried " + carry.Installed);
            int produced = carry.Produced;
            bool worked = false; yield return Wait("C produced", () => worked = carry.Produced > produced, 12);
            Verdict("C: the installed gear works (wood falls beside the machine)", worked, "produced " + carry.Produced);
            Mark("C-installed");
            bool taken = false; yield return Wait("C taken", () => taken = Empty(Get(slotKey)) && Holds(Get(handsKey), Gear) && CarryingControls(body), 30);
            Verdict("C: the client took it out: carrying again", taken, Controls(body));
            produced = carry.Produced; yield return new WaitForSeconds(6f);
            Verdict("C: an empty machine makes nothing", carry.Produced == produced, "produced " + produced + " -> " + carry.Produced);
            Mark("C-taken");
            yield return Wait("C installed again", () => Holds(Get(slotKey), Gear), 30);
            yield return Wait("c1 C", () => Has("c1-C"), 60);
            var drops = PNDropService.Of(EveRegistrySession.Context);
            // Drops are picked up by whoever stands near, so both bags count.
            int InBag(PNContainerKey key, EveId item) => Get(key) == null ? 0 : Enumerable.Range(0, Get(key).Count).Where(i => Get(key)[i] != null && Get(key)[i].Item.ToString() == item.ToString()).Sum(i => Get(key)[i].Count);
            int Anywhere(EveId item) => drops.ListOf(grid).All.Where(x => x.Stack.Item.ToString() == item.ToString()).Sum(x => x.Stack.Count) + InBag(bagKey, item) + InBag(PNContainerService.BagOf(me, grid), item);
            int had = Anywhere(Gear);
            controller.Placements.Break(machine.Id);
            yield return new WaitForSeconds(2f);
            Verdict("C: a broken machine drops what was installed", Anywhere(Gear) == had + 1 && !containers.World.TryGet(slotKey, out _), "gears " + had + " -> " + Anywhere(Gear) + " slot kept " + containers.World.TryGet(slotKey, out _));

            // D: the state is removed by code.
            Place(controller, body, GearThing, GearSpots);
            gear = controller.Placements.All.First(p => p.Definition.Id.ToString() == GearThing.ToString());
            carry.PickUp(grid, ownerId, gear.EffectiveKey);
            yield return Wait("D held", () => CarryingControls(body), 10);
            Mark("D-held");
            yield return Wait("c1 D held", () => Has("c1-D-held"), 60);
            containers.World.Apply(new PNItemTransaction(new PNItemRemove(handsKey, 0, 1)));
            bool cleared = false; yield return Wait("D cleared", () => cleared = OwnControls(body), 10);
            Verdict("D: what is removed by code gives the controls back by itself", cleared, Controls(body));
            yield return Wait("c1 D", () => Has("c1-D"), 60);

            // E: the host's own player carries into another world.
            var ownHands = PNCarryService.HandsOf(me, grid);
            Place(controller, own, GearThing, GearSpots);
            bool offered = false, usable = false;
            var step = Interact(own, "pick_up_part", true, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            bool ownHeld = false; yield return Wait("E held", () => ownHeld = Holds(Get(ownHands), Gear) && CarryingControls(own), 10);
            Verdict("E: the host's player picks up from its own list", usable && ownHeld, Controls(own));
            int inFlat = Things(controller, GearThing);
            EveWorldContext maze = null;
            try { maze = Manager.Worlds.Create(PNGridIds.SandboxTestMaze); }
            catch (Exception error) { Verdict("E: a second world", false, error.Message); yield break; }
            yield return Wait("maze ready", () => maze.State == EveWorldState.Ready, 60);
            Entry(maze);
            moving = Transfer(new[] { own }, maze, r => receipt = r);
            while (moving.MoveNext()) yield return moving.Current;
            own = BodyIn(maze, 0);
            Verdict("E: the host's player is transferred", receipt?.State == PNWorldTransferState.Completed && own != null, receipt?.State + " " + receipt?.Error);
            if (own == null) yield break;
            bool left = false; yield return Wait("E put down behind", () => left = Empty(Get(ownHands)) && Things(controller, GearThing) == inFlat + 1, 10);
            Verdict("E: what was carried is put down in the world that was left", left, "gears " + inFlat + " -> " + Things(controller, GearThing));
            Verdict("E: the controls in the new world are the player's own", OwnControls(own), Controls(own));

            // F: death.
            var mazeController = PNGridWorldController.Find(maze); var mazeHands = PNCarryService.HandsOf(me, maze);
            yield return Wait("maze hands", () => Get(mazeHands) != null, 10);
            bool near = Place(mazeController, own, GearThing, GearSpots);
            var mine = near ? mazeController.Placements.All.First(p => p.Definition.Id.ToString() == GearThing.ToString()) : null;
            bool tookIt = near && carry.PickUp(maze, 0, mine.EffectiveKey);
            yield return Wait("F held", () => CarryingControls(own), 10);
            int inMaze = Things(mazeController, GearThing);
            var ownStat = own.GetComponent<PNStat>(); ownStat.ReceiveDamage(ownStat.CreateDamage(1000000, false, PNContentIds.Physical));
            bool fell = false; yield return Wait("F down", () => fell = ownStat.IsDead && Empty(Get(mazeHands)) && Things(mazeController, GearThing) == inMaze + 1, 10);
            Verdict("F: a carrier who dies puts it down where they fell", tookIt && fell, "dead " + ownStat.IsDead + " gears " + inMaze + " -> " + Things(mazeController, GearThing));
            yield return null;
            Verdict("F: and carries the carrying layout no more", Layouts.Applied(own)?.Id != Layout, Controls(own));

            // G: the carrier leaves the game.
            foreach (var old in controller.Placements.All.Where(p => p.Definition.Id.ToString() == GearThing.ToString()).ToList()) controller.Placements.Remove(old.Id);
            Place(controller, body, GearThing, GearSpots);
            gear = controller.Placements.All.First(p => p.Definition.Id.ToString() == GearThing.ToString());
            carry.PickUp(grid, ownerId, gear.EffectiveKey);
            yield return Wait("G held", () => CarryingControls(body) && Things(controller, GearThing) == 0, 10);
            Mark("G-held");
            yield return Wait("c1 gone", () => !NetworkServer.connections.ContainsKey(conn.connectionId) && BodyIn(grid, ownerId) == null, 90);
            bool dropped = false; yield return Wait("G down", () => dropped = Things(controller, GearThing) == 1 && Empty(Get(handsKey)), 20);
            Verdict("G: a carrier who leaves the game puts it down where they stood", dropped, "gears " + Things(controller, GearThing) + " hands " + (Get(handsKey)?[0]?.Item.ToString() ?? "empty") + " body " + (BodyIn(grid, ownerId) != null));
            Say("picked up " + carry.PickedUp + ", put down " + carry.PutDownCount + ", installed " + carry.Installed + ", removed " + carry.Removed + ", produced " + carry.Produced);
        }

        // ------------------------------------------------------------------------------------------------ client
        private EveWorldContext Replica() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
        private static object UiProperty(string name)
        {
            var ui = FindAnyObjectByType<PNUiRuntime>();
            return ui == null ? null : typeof(PNUiRuntime).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(ui);
        }
        private static bool BagAvailable()
        {
            var view = UiProperty("Bag");
            return view != null && view.GetType().GetProperty("Available", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(view) is bool value && value;
        }
        private static EveId? ScreenLayout()
        {
            var buttons = UiProperty("Controls");
            var layout = buttons?.GetType().GetProperty("Layout")?.GetValue(buttons) as PNControlLayoutDefinition;
            return layout?.Id;
        }

        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady && Layouts != null, 120, v => inLobby = v);
            Verdict("c1 joins the lobby", inLobby); if (!inLobby) { Quit(); yield break; }
            string me = PNPlayerProfileService.PlayerId;
            Mark("c1-lobby", me);
            yield return Wait("grid world offered", () => Has("grid-world"), 120);
            gridId = Guid.Parse(Read("grid-world"));
            bool ready = false; yield return Wait("grid replica ready", () => Manager.ClientWorldReady(gridId), 120, v => ready = v);
            Verdict("c1: the world copy becomes ready", ready); if (!ready) { Quit(); yield break; }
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
            Verdict("c1: its own body is in the world copy", mine != null); if (mine == null) { Quit(); yield break; }
            var containers = Containers; var world = Replica();
            var handsKey = PNCarryService.HandsOf(me, world); var bagKey = PNContainerService.BagOf(me, world);
            PNContainer Get(PNContainerKey key) => containers.Replica != null && containers.Replica.TryGet(key, out var b) ? b : null;
            bool got = false; yield return Wait("hands copy", () => got = Empty(Get(handsKey)) && Get(bagKey) != null, 30);
            Verdict("c1: its empty hands arrive", got); if (!got) { Quit(); yield break; }
            bool skills = SkillOf(mine).InputForwarder != null;
            bool bar = false; yield return Wait("quick bar", () => bar = BagAvailable(), 20);
            bool armed = false; yield return Wait("armed", () => armed = Armed(mine), 20);
            Verdict("c1: with empty hands and the sword selected it has the quick bar and work on hand_1 alone", bar && armed && ScreenLayout() == null, Controls(mine) + " screen " + ScreenLayout());
            Mark("c1-in-grid");
            var controller = PNGridWorldController.Find(world);
            bool offered = false, usable = false;
            IEnumerator step;

            // A
            yield return Wait("A", () => Has("A"), 90);
            step = Interact(mine, "pick_up_part", true, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            Verdict("c1: A: the gear is offered in its interaction list", offered && usable);
            bool carrying = false; yield return Wait("A held", () => carrying = Holds(Get(handsKey), Gear) && CarryingControls(mine), 20);
            Verdict("c1: A: its own controls change from what it was sent", carrying, Controls(mine));
            yield return new WaitForSeconds(.3f);
            Verdict("c1: A: its screen shows the carrying set and no bag", ScreenLayout() == Layout && !BagAvailable(), "screen " + ScreenLayout());
            yield return Wait("A-held", () => Has("A-held"), 60);
            if (!skills) Say("SKIP A: attack and dash presses refused (no skill sync in this world)");
            else
            {
                Verdict("c1: A: an attack press is refused before it is sent", !SkillOf(mine).RequestSlot(Hand1, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)));
                Verdict("c1: A: a press of a slot of a roguelite body is refused too", !SkillOf(mine).RequestSlot(PNSkillSlots.Dash, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap)));
                var key = Layouts.Applied(mine)?.ButtonFor(Hand1);
                Verdict("c1: A: the left mouse button on hand_1 puts down", key != null && key.Command == PNCarryIds.PutDownCommand && key.Key == "<Mouse>/leftButton", key == null ? "no button" : key.Command + " " + key.Key);
            }
            Mark("c1-A-pressed");
            yield return Wait("A-dashed", () => Has("A-dashed"), 60);
            yield return new WaitForSeconds(1f);
            Game.Sync.Send(PNSyncTarget.Session, PNCarryIds.PutDownCommand);
            bool free = false; yield return Wait("A down", () => free = Empty(Get(handsKey)) && OwnControls(mine) && BagAvailable(), 20);
            Verdict("c1: A: after putting down its controls and bag are back", free && ScreenLayout() != Layout, Controls(mine));
            Mark("c1-A");

            // B
            yield return Wait("B-held", () => Has("B-held"), 90);
            bool again = false; yield return Wait("B copy", () => again = CarryingControls(mine), 20);
            step = Interact(mine, "open_chest", false, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            Verdict("c1: B: the host's pick up changes its controls too", again, Controls(mine));
            Verdict("c1: B: while carrying a chest is listed but cannot be opened", offered && !usable, "offered " + offered + " usable " + usable);
            Mark("c1-B");
            if (!skills) Say("SKIP B: slashes stopped here (no skill sync in this world)");
            else
            {
                yield return Wait("B-hold", () => Has("B-hold"), 60);
                yield return Wait("B own again", () => Armed(mine), 20);
                yield return new WaitForSeconds(.5f);
                // A press every half second; they stop being accepted once carrying closes the slot.
                int accepted = 0, refusedLater = 0; float next = Time.realtimeSinceStartup;
                while (!Has("B-let-go"))
                {
                    if (Time.realtimeSinceStartup >= next)
                    {
                        next = Time.realtimeSinceStartup + .5f;
                        bool ok = SkillOf(mine).RequestSlot(Hand1, new PNSkillInputEvent(PNSkillInputPhase.Started, PNSkillInteraction.Tap));
                        if (ok) { accepted++; Tap(SkillOf(mine), Hand1, PNSkillInteraction.Tap, PNSkillInputPhase.Performed, PNSkillInputPhase.Canceled); }
                        else if (CarryingControls(mine)) refusedLater++;
                    }
                    yield return null;
                }
                bool released = false; yield return Wait("B released", () => released = CarryingControls(mine) && SkillOf(mine).CurrentInvocation == null, 10);
                Verdict("c1: B: its slashes were sent, then refused here once carrying", accepted >= 2 && refusedLater > 0 && released, "accepted " + accepted + " refused " + refusedLater + " released " + released);
                Mark("c1-B3");
            }

            // C
            yield return Wait("C", () => Has("C"), 90);
            yield return Wait("C own", () => OwnControls(mine), 20);
            step = Interact(mine, "install_part", false, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            Verdict("c1: C: empty hands see the machine but cannot install", offered && !usable);
            step = Interact(mine, "pick_up_part", true, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            yield return Wait("C held", () => CarryingControls(mine), 20);
            step = Interact(mine, "install_part", true, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            Verdict("c1: C: carrying, the machine offers install", offered && usable);
            bool put = false; yield return Wait("C installed", () => put = Empty(Get(handsKey)) && OwnControls(mine), 20);
            Verdict("c1: C: installing gives its controls back", put, Controls(mine));
            yield return Wait("C-installed", () => Has("C-installed"), 60);
            step = Interact(mine, "remove_part", true, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            bool out0 = false; yield return Wait("C taken", () => out0 = Holds(Get(handsKey), Gear) && CarryingControls(mine), 20);
            Verdict("c1: C: taking the gear out is offered and puts it in its hands", offered && usable && out0, Controls(mine));
            yield return Wait("C-taken", () => Has("C-taken"), 60);
            step = Interact(mine, "install_part", true, (a, b) => { offered = a; usable = b; });
            while (step.MoveNext()) yield return step.Current;
            yield return Wait("C installed 2", () => OwnControls(mine), 20);
            Mark("c1-C");

            // D
            yield return Wait("D-held", () => Has("D-held"), 90);
            yield return Wait("D copy", () => CarryingControls(mine), 20);
            Mark("c1-D-held");
            bool back = false; yield return Wait("D cleared", () => back = Empty(Get(handsKey)) && OwnControls(mine) && BagAvailable(), 20);
            Verdict("c1: D: removed by the host's code, its controls are back", back, Controls(mine));
            Mark("c1-D");

            // G: leave the game while carrying.
            yield return Wait("G-held", () => Has("G-held"), 240);
            bool last = false; yield return Wait("G copy", () => last = CarryingControls(mine), 20);
            Verdict("c1: G: carrying before it leaves", last, Controls(mine));
            Quit();
        }
        private void Quit() { Finish(); Application.Quit(fails == 0 ? 0 : 1); }
    }
}
