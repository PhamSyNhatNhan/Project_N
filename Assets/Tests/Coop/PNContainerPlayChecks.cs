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
    // EN: Two real Player processes for the container channel (Docs/ItemFoundationPlan.md IT2b). Active only with `--pn-item-coop=<folder> --pn-item-role=<host|c1> --pn-auto-start=hall`
    //     (plus `--pn-content-test`, in a Development build, so the test commands run). The host opens a roguelite lobby and the client joins. Each gives itself items through the test command; the client must see
    //     only its own bag, move inside it, be refused a stale move and a move from the host's bag, open a chest (seen only by it), put items in, close it, and send items to its storage file. Then it leaves,
    //     the host sends more items to its storage while it is away (they wait in the outbox), and when it comes back they arrive and its bag is sent again as it is. The processes talk through small files.
    // VI: Hai Player thật cho kênh nơi chứa (IT2b). Chỉ chạy với `--pn-item-coop=<thư mục> --pn-item-role=<host|c1> --pn-auto-start=hall`.
    public sealed class PNContainerPlayChecks : MonoBehaviour
    {
        private string folder, role;
        private int passes, fails;
        private readonly List<string> log = new List<string>();
        private static readonly List<string> errors = new List<string>();
        private static readonly EveId Wood = EveId.Parse("project_n:wood"), Potion = EveId.Parse("project_n:health_potion");
        private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
        private bool Has(string name) => File.Exists(Path.Combine(folder, name));
        private string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        private void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
        private PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
        private static PNContainerService Service => EveRegistrySession.IsReady ? PNContainerService.Of(EveRegistrySession.Context) : null;
        private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
        private void Say(string text) { log.Add(text); Debug.Log("ItemCoop " + role + " " + text); }
        private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Early()
        {
            if (Arg("--pn-item-coop=") == null) return;
            Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Arg("--pn-item-coop=") == null) return;
            var go = new GameObject("PNContainerPlayChecks"); DontDestroyOnLoad(go); go.AddComponent<PNContainerPlayChecks>();
        }

        private IEnumerator Start()
        {
            folder = Arg("--pn-item-coop="); role = Arg("--pn-item-role=") ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
            Mark(role + "-started");
            // Each process keeps its own profile (and so its storage file) in the test folder; nothing of the real one is written.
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
        private static int SlotOf(PNContainer c, EveId item, int atLeast = 1)
        {
            for (int i = 0; i < c.Count; i++) { var s = c[i]; if (s != null && s.Item.ToString() == item.ToString() && s.Count >= atLeast) return i; }
            return -1;
        }
        private static int EmptySlot(PNContainer c, int skip = -1) { for (int i = 0; i < c.Count; i++) if (c[i] == null && i != skip) return i; return -1; }
        private static string Describe(PNContainer c) => c == null ? "none" : string.Join(",", Enumerable.Range(0, c.Count).Where(i => c[i] != null).Select(i => i + ":" + c[i].Item + "x" + c[i].Count)) + " v" + c.Version;
        private static PNContainer BagIn(IEnumerable<PNContainer> all, string playerId) => all.FirstOrDefault(c => c.Key.Type == PNContainerService.SandboxBag && c.Key.Owner.StartsWith(playerId + "@", StringComparison.Ordinal));
        private static void Test(JObject payload) => Game.Sync.Send(PNSyncTarget.Session, PNContainerService.TestCommand, payload);
        private static void Give(EveId item, int count) => Test(new JObject { ["op"] = "give", ["item"] = item.ToString(), ["count"] = count });

        // ------------------------------------------------------------------------------------------------ host
        private IEnumerator Host()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            PNGameFlow.StartRoguelite(PNFlowMode.Host);
            bool lobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying && Service != null, 120, v => lobby = v);
            Verdict("the host opens the lobby", lobby); if (!lobby) yield break;
            string me = PNPlayerProfileService.PlayerId;
            var svc = Service;
            Verdict("the host keeps the world containers (no replica)", svc.World != null && svc.Replica == null && Manager.ContainerEndpoint == svc);
            Mark("host-lobby", me);
            yield return Wait("client in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) yield break;
            string c1 = Read("c1-lobby").Trim();
            long c1Owner = -1; yield return Wait("client's owner", () => { var o = PNPlayerDirectories.Current.OwnerOf(c1); if (o.HasValue) c1Owner = o.Value; return o.HasValue; }, 30);

            Give(Wood, 7);
            yield return Wait("host bag", () => CountOf(BagIn(svc.World.All, me), Wood) == 7, 20);
            var hostBag = BagIn(svc.World.All, me);
            Verdict("the host's own test command fills its bag", CountOf(hostBag, Wood) == 7, Describe(hostBag));
            Mark("host-gave", hostBag == null ? "" : hostBag.Key.Owner);

            yield return Wait("c1 gave", () => Has("c1-gave"), 120);
            PNContainer c1Bag = null;
            yield return Wait("c1 bag on the host", () => { c1Bag = BagIn(svc.World.All, c1); return CountOf(c1Bag, Wood) == 30 && CountOf(c1Bag, Potion) == 3; }, 20);
            Verdict("the client's commands fill its bag on the host", CountOf(c1Bag, Wood) == 30 && CountOf(c1Bag, Potion) == 3, Describe(c1Bag));
            if (c1Bag == null || hostBag == null) yield break;
            var seen = new List<PNContainerKey>();
            svc.VisibleTo(c1Owner, c1, seen);
            Verdict("the client may see its bag and not the host's", seen.Contains(c1Bag.Key) && !seen.Contains(hostBag.Key), string.Join(" ", seen));
            svc.VisibleTo(0, me, seen);
            Verdict("the host may see its bag and not the client's", seen.Contains(hostBag.Key) && !seen.Contains(c1Bag.Key), string.Join(" ", seen));

            yield return Wait("c1 illegal move sent", () => Has("c1-illegal-sent"), 120);
            yield return new WaitForSeconds(2f);
            Verdict("a move out of the host's bag by the client was refused", CountOf(hostBag, Wood) == 7, Describe(hostBag));

            yield return Wait("c1 chest", () => Has("c1-chest"), 120);
            svc.World.TryGet(new PNContainerKey(PNContainerService.Chest, "box@" + c1Bag.Key.Owner.Substring(c1.Length + 1)), out var chest);
            Verdict("the chest is on the host with the potions", CountOf(chest, Potion) == 3, Describe(chest));
            if (chest != null)
            {
                svc.VisibleTo(c1Owner, c1, seen); bool c1Sees = seen.Contains(chest.Key);
                svc.VisibleTo(0, me, seen); bool hostSees = seen.Contains(chest.Key);
                Verdict("only the one who opened the chest sees it", c1Sees && !hostSees, "client " + c1Sees + " host " + hostSees);
            }
            Mark("host-chest-ok");

            yield return Wait("c1 sent", () => Has("c1-sent"), 120);
            bool drained = false; yield return Wait("outbox empty", () => drained = svc.World.Outbox.Count == 0, 20);
            Verdict("the handoff to the client's storage was answered and confirmed", drained && CountOf(c1Bag, Wood) == 25, "outbox " + svc.World.Outbox.Count + " " + Describe(c1Bag));
            Mark("host-ok-1");

            // The client leaves; items sent to its storage now wait in the outbox until it comes back.
            yield return Wait("c1 left", () => Has("c1-left"), 120);
            yield return Wait("client gone", () => PNPlayerDirectories.Current.OwnerOf(c1) == null, 30);
            c1Bag = BagIn(svc.World.All, c1);
            int slot = c1Bag == null ? -1 : SlotOf(c1Bag, Wood, 4);
            var sent = slot < 0 ? PNItemResult.Refuse("no wood") : svc.SendToStorage(c1, c1Bag.Key, slot, 4);
            yield return new WaitForSeconds(2.5f);
            Verdict("items for an absent person wait in the outbox", sent.Ok && svc.World.Outbox.Count == 1 && CountOf(c1Bag, Wood) == 21, (sent.Ok ? "sent" : sent.Refusal) + " outbox " + svc.World.Outbox.Count);
            Mark("host-queued");

            yield return Wait("c1 back", () => Has("c1-lobby-2"), 180);
            drained = false; yield return Wait("outbox empty after return", () => drained = svc.World.Outbox.Count == 0, 30);
            Verdict("the waiting handoff is delivered when the person comes back", drained, "outbox " + svc.World.Outbox.Count);
            Mark("host-delivered");

            yield return Wait("c1 finished", () => Has("c1-finished"), 120);
            Say("channel: " + Manager.ContainerPacketsSent + " packets, " + Manager.ContainerBytesSent + " bytes, largest " + Manager.ContainerLargestPacket + ", handoffs sent " + Manager.ContainerHandoffsSent);
            Mark("host-done");
            yield return new WaitForSeconds(1f);
        }

        // ------------------------------------------------------------------------------------------------ client
        private IEnumerator Client()
        {
            yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
            yield return Wait("host lobby", () => Has("host-lobby"), 180);
            string host = Read("host-lobby").Trim(), me = PNPlayerProfileService.PlayerId;
            yield return JoinLobby("c1-lobby");
            var svc = Service;
            Verdict("c1: the client keeps a replica (no world store)", svc != null && svc.World == null && svc.Replica != null);
            if (svc == null || svc.Replica == null) yield break;
            int storedBefore = CountOf(svc.Find(svc.StorageKey), Wood);

            yield return Wait("host gave", () => Has("host-gave"), 60);
            string hostBagOwner = Read("host-gave").Trim();
            Give(Wood, 30); Give(Potion, 3);
            Mark("c1-gave");
            PNContainer bag = null;
            yield return Wait("own bag copy", () => { bag = BagIn(svc.Replica.All, me); return CountOf(bag, Wood) == 30 && CountOf(bag, Potion) == 3; }, 20);
            Verdict("c1: its bag arrives with what it was given", CountOf(bag, Wood) == 30 && CountOf(bag, Potion) == 3, Describe(bag));
            if (bag == null) yield break;
            Verdict("c1: it holds no copy of anything but its own", svc.Replica.All.All(c => PNContainerService.Owns(me, c.Key)), string.Join(" ", svc.Replica.All.Select(c => c.Key)));
            string def = bag.Key.Owner.Substring(me.Length + 1);

            // a move inside its bag, with the version it saw
            int from = SlotOf(bag, Wood), to = EmptySlot(bag); ulong before = bag.Version;
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand, PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(bag.Key, from, bag.Key, to, 10) }, k => svc.Find(k)?.Version ?? 0));
            bool moved = false; yield return Wait("move applied", () => { bag = BagIn(svc.Replica.All, me); return moved = bag != null && bag[to] != null && bag[to].Count == 10; }, 20);
            Verdict("c1: a move inside its bag comes back applied", moved, Describe(bag));

            // the same kind of move with the old version is refused; a move out of the host's bag is refused
            ulong now = bag.Version; int other = EmptySlot(bag, to);
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand, PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(bag.Key, to, bag.Key, other, 5) }, k => before));
            var hostBag = new PNContainerKey(PNContainerService.SandboxBag, hostBagOwner);
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand, PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(hostBag, 0, bag.Key, other, 1) }, k => k == hostBag ? 1UL : now));
            Mark("c1-illegal-sent");
            yield return new WaitForSeconds(2f);
            bag = BagIn(svc.Replica.All, me);
            Verdict("c1: a stale move and a move out of the host's bag change nothing", bag.Version == now && bag[to].Count == 10 && bag[other] == null && !svc.Replica.TryGet(hostBag, out _), Describe(bag));

            // a chest: seen once opened, gone from the copy once closed
            Test(new JObject { ["op"] = "chest", ["name"] = "box" });
            var chestKey = new PNContainerKey(PNContainerService.Chest, "box@" + def);
            PNContainer chest = null; yield return Wait("chest copy", () => svc.Replica.TryGet(chestKey, out chest), 20);
            Verdict("c1: the chest it opened arrives", chest != null && chest.Count == 20, Describe(chest));
            if (chest == null) yield break;
            int potions = SlotOf(bag, Potion);
            Game.Sync.Send(PNSyncTarget.Session, PNContainerService.MoveCommand, PNContainerCommand.Payload(new PNItemOp[] { new PNItemMove(bag.Key, potions, chestKey, 0, 3) }, k => svc.Find(k)?.Version ?? 0));
            bool inChest = false; yield return Wait("potions in the chest", () => svc.Replica.TryGet(chestKey, out chest) && (inChest = CountOf(chest, Potion) == 3) && CountOf(BagIn(svc.Replica.All, me), Potion) == 0, 20);
            Verdict("c1: a move from its bag into the chest comes back on both", inChest, Describe(chest) + " / " + Describe(BagIn(svc.Replica.All, me)));
            Mark("c1-chest");
            yield return Wait("host checked the chest", () => Has("host-chest-ok"), 60);
            Test(new JObject { ["op"] = "close", ["name"] = "box" });
            bool closed = false; yield return Wait("chest copy gone", () => closed = !svc.Replica.TryGet(chestKey, out _), 20);
            Verdict("c1: once closed the chest leaves its copy", closed);

            // send five wood to its storage file
            bag = BagIn(svc.Replica.All, me);
            Test(new JObject { ["op"] = "send", ["slot"] = SlotOf(bag, Wood, 5), ["count"] = 5 });
            bool stored = false; yield return Wait("storage got the wood", () => stored = CountOf(svc.Find(svc.StorageKey), Wood) == storedBefore + 5, 20);
            int inFile = FileWood();
            Verdict("c1: the handoff reaches its storage and its file", stored && inFile == storedBefore + 5, "storage " + CountOf(svc.Find(svc.StorageKey), Wood) + " file " + inFile);
            bool less = false; yield return Wait("bag lost the wood", () => less = CountOf(BagIn(svc.Replica.All, me), Wood) == 25, 20);
            Verdict("c1: its bag copy lost what was sent", less, Describe(BagIn(svc.Replica.All, me)));
            Mark("c1-sent");
            yield return Wait("host ok", () => Has("host-ok-1"), 60);

            // leave, let the host send while away, come back
            PNGameFlow.ReturnToHall();
            yield return Wait("Hall again", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 90);
            Mark("c1-left");
            yield return Wait("host queued", () => Has("host-queued"), 60);
            yield return JoinLobby("c1-lobby-2");
            svc = Service;
            bool back = false; yield return Wait("bag again", () => { var b = BagIn(svc.Replica.All, me); return back = CountOf(b, Wood) == 21 && CountOf(b, Potion) == 0; }, 30);
            Verdict("c1: after rejoining its bag arrives as it is now", back, Describe(BagIn(svc.Replica.All, me)));
            bool arrived = false; yield return Wait("waiting wood arrived", () => arrived = CountOf(svc.Find(svc.StorageKey), Wood) == storedBefore + 9, 30);
            Verdict("c1: the items sent while it was away reach its storage and file", arrived && FileWood() == storedBefore + 9, "storage " + CountOf(svc.Find(svc.StorageKey), Wood) + " file " + FileWood());
            yield return Wait("host delivered", () => Has("host-delivered"), 60);
            Say("replica: " + svc.Replica.All.Count() + " containers");
            Mark("c1-finished");
            yield return Wait("host done", () => Has("host-done"), 60);
        }

        // The wood in the storage as written to this process's file (read into a fresh store).
        private int FileWood()
        {
            var store = new PNContainerStore(EveRegistrySession.Context.Registry);
            new PNContainerFile(Path.Combine(folder, "profile_" + role)).Load(store);
            var key = new PNContainerKey(PNContainerService.Storage, PNPlayerProfileService.PlayerId);
            return store.TryGet(key, out var c) ? CountOf(c, Wood) : 0;
        }

        private IEnumerator JoinLobby(string mark)
        {
            PNGameFlow.StartRoguelite(PNFlowMode.Join, "127.0.0.1");
            bool inLobby = false; yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady && Service != null, 120, v => inLobby = v);
            Verdict(role + " joins the lobby (" + mark + ")", inLobby); if (!inLobby) yield break;
            Mark(mark, PNPlayerProfileService.PlayerId);
        }
    }
}
