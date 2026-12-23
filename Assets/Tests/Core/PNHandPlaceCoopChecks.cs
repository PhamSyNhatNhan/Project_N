#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: Placing with the hand between real Player processes (Docs/SandboxControlsPlan.md, SC2b). Active only with `--pn-place-hand=<folder> --pn-place-hand-role=<host|c1> --pn-auto-start=hall --pn-content-test`
//     in a Development build (runner `.utmp/Items/RunPlaceHandCoop.ps1`; add `--pn-sim-latency=120` for a slow line). Every press is a simulated mouse on the machine that plays.
//     With `--pn-hand-finger` on the joined player it plays on a simulated phone: the same script by touching the scene and the buttons.
//     Laying speed: the joined player holds the button and sweeps the pointer over ground cells at several speeds; the host counts the cells that got their layer. The same sweep ran on the build that still
//     placed by the use command, so the numbers compare.
// VI: Đặt đồ bằng tay giữa các bản game thật. Tốc độ lát nền: người vào chơi giữ nút và quét chuột qua các ô ở vài tốc độ, máy chủ đếm số ô đã lát; bản đặt bằng lệnh cũ cũng chạy đúng bài này để so.
public sealed class PNHandPlaceCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-place-hand=";
    protected override string RoleArg => "--pn-place-hand-role=";
    protected override IEnumerator Script(string role) => role == "host" ? Host() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-place-hand=") != null) Listen(); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-place-hand=") != null) Make<PNHandPlaceCoopChecks>(); }

    // Cells a second the pointer goes over, and how long it sweeps.
    private static readonly int[] Rates = { 4, 8, 16 };
    private const float SweepSeconds = 3f;
    private static CultureInfo Inv => CultureInfo.InvariantCulture;

    // The ground cells in easy reach, and what makes them grass again (true when they are).
    private readonly List<(int X, int Z)> path = new List<(int X, int Z)>();
    private Func<bool> bare;
    private IEnumerator Bare() { bare(); yield return Wait("bare", bare, 10); yield return Seconds(1f); }

    private IEnumerator Host()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120);
        Mark("host-lobby"); yield return Wait("the other in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) { Verdict("the other joined", false); yield break; }
        var grid = Manager.Worlds.Create(PNGridIds.SandboxTestFlat); gridId = grid.InstanceId; yield return Wait("grid", () => grid.State == EveWorldState.Ready, 60); Mark("grid", gridId.ToString());
        var peer = NetworkServer.connections.Values.Single(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)); long c1 = ((PNPeer)peer.authenticationData).Owner;
        Manager.SubscribeWorld(peer, grid); yield return Wait("c1's copy", () => Has("c1-ready"), 120);
        PNWorldTransferReceipt receipt = null; yield return Bring(grid, c1, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r);
        var body = Body(grid, c1); Verdict("the joined player is in the sandbox", body != null, receipt?.State + " " + receipt?.Error); if (body == null) yield break;
        var session = EveRegistrySession.Context; var controller = PNGridWorldController.Find(grid); var data = controller.Data; var containers = PNContainerService.Of(session); var bagKey = PNContainerService.BagOf(Read("c1-lobby"), grid);
        yield return Wait("bag", () => containers.World.TryGet(bagKey, out _), 60);
        Verdict("999 blocks are in the bag", containers.World.Apply(new PNItemTransaction(new PNItemAdd(bagKey, PNItems.Create(session.Registry, Id("stone_block"), 999), 0))).Ok);

        // the ground cells in easy reach, row by row there and back
        int f = data.GroundFactor; var at = body.transform.position - controller.Host.transform.position; int gx = Mathf.FloorToInt(at.x / data.CellSize) / f, gz = Mathf.FloorToInt(at.z / data.CellSize) / f; path.Clear();
        for (int dz = -3; dz <= 3; dz++) for (int i = -3; i <= 3; i++) { int x = gx + (dz % 2 == 0 ? i : -i), z = gz + dz; if (x >= 0 && z >= 0 && data.InBounds(x * f, z * f) && PNItemPlacing.InReach(data.CellSize, at.x, at.z, PNItemPlacing.GroundCell(data, x * f, z * f), PNItemUseLimits.DefaultReach - 1f)) path.Add((x, z)); }
        var grass = new[] { PNGroundLayer.Square((ushort)data.Palette.ToList().IndexOf("project_n:grass")) }; ushort stone = (ushort)data.GroundIndexOf("project_n:stone");
        bool Laid((int X, int Z) cell) { int n = data.LayerCount(cell.X, cell.Z); return n > 0 && data.Layer(cell.X, cell.Z, n - 1).Material == stone; }
        bare = () => { var batch = new PNGridEditBatch(); foreach (var c in path) batch.Add(PNGridEdit.GroundStack(c.X * f, c.Z * f, grass)); controller.Editor.Submit(batch); return !path.Any(Laid); };
        Mark("path", string.Join(" ", path.Select(c => c.X + " " + c.Z)));
        foreach (int rate in Rates)
        {
            yield return Bare(); Mark("lay-" + rate); int laid = 0; float first = 0, last = 0;
            yield return Wait("the sweep", () => { int n = path.Count(Laid); if (n != laid) { if (laid == 0) first = Time.realtimeSinceStartup; last = Time.realtimeSinceStartup; laid = n; } return Has("c1-laid-" + rate) && Time.realtimeSinceStartup - last > 1.5f; }, 30);
            Verdict("laying while the pointer goes over " + rate + " cells a second", laid > 0, laid + " of " + path.Count + " cells in " + (last - first).ToString("F2", Inv) + " s, " + ((laid - 1) / Math.Max(.01f, last - first)).ToString("F2", Inv) + " a second; last refusal " + PNItemUseService.Of(session).LastRefusal);
        }
        yield return Things(grid, body, containers, bagKey, controller, c1);
        Mark("host-done"); yield return Wait("the other finishes", () => Has("c1-finished"), 30); yield return Seconds(1f);
    }

    // ---- everything else that is put down: the host says where, the joined player does it with the mouse and the keys, both look at the result
    private int asked;
    private string said;
    private static string F(double value) => value.ToString("0.###", Inv);
    private IEnumerator Ask(string what)
    { asked++; Mark("ask-" + asked, what); yield return Wait("answer to " + what, () => Has("said-" + asked), 40); said = Has("said-" + asked) ? Read("said-" + asked) : "no answer"; }
    private IEnumerator Things(EveWorldContext grid, EveEntityLoader body, PNContainerService containers, PNContainerKey bagKey, PNGridWorldController controller, long owner)
    {
        var hub = EveRegistrySession.Context.Registry; var data = controller.Data; var things = controller.Placements; var use = PNItemUseService.Of(EveRegistrySession.Context); var hand = body.GetComponent<PNSandboxSkill>();
        int Count(string item) { int n = 0; if (containers.World.TryGet(bagKey, out var c)) for (int i = 0; i < c.Count; i++) if (c[i] != null && c[i].Item == Id(item)) n += c[i].Count; return n; }
        void Fill(params (string Item, int Count)[] items)
        {
            containers.World.TryGet(bagKey, out var c); var ops = new List<PNItemOp>();
            for (int i = 0; i < c.Count; i++) if (c[i] != null) ops.Add(new PNItemRemove(bagKey, i, c[i].Count));
            if (ops.Count > 0) containers.World.Apply(new PNItemTransaction(ops.ToArray())); ops.Clear();
            for (int i = 0; i < items.Length; i++) if (items[i].Item != null) ops.Add(new PNItemAdd(bagKey, PNItems.Create(hub, Id(items[i].Item), items[i].Count), i));
            var r = containers.World.Apply(new PNItemTransaction(ops.ToArray())); if (!r.Ok) Verdict("the bag is filled", false, r.Refusal);
        }
        PNPlaceableDefinition Def(string item) => hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(PNItemCatalog.Of(hub).Get(Id(item)).PartsOf<PNPlaceObjectItemPart>().Single().Placeable);
        // A point (metres, in the world's frame) where the thing may go, nearest to `near` first, and what the aim makes of it.
        bool Find(string item, int turn, Vector2 near, out Vector2 point, out PNAimedThing aim, bool free = false)
        {
            var definition = Def(item); var me = body.transform.position - controller.Host.transform.position; float step = data.CellSize * .25f; aim = default; point = default; float best = float.MaxValue;
            for (int i = -18; i <= 18; i++) for (int j = -10; j <= 18; j++)
            {
                // On the world's own steps, not the body's: a small thing snaps to them, and halfway between two of them no point is steady.
                var p = new Vector2((Mathf.Round(me.x / step) + i) * step, (Mathf.Round(me.z / step) + j) * step); if (new Vector2(i * step, j * step).magnitude < 1f || (p - near).sqrMagnitude >= best) continue;
                var a = PNPlaceAim.Thing(data, things, definition, p.x, p.y, turn, 0, free); if (a.Kind == PNAimKind.None || !a.Check.Ok || !PNItemPlacing.InReach(data.CellSize, me.x, me.z, a.Region, 3f) || !Steady(definition, p, turn, free, a)) continue;
                best = (p - near).sqrMagnitude; point = p; aim = a;
            }
            return best < float.MaxValue;
        }
        // The joined player's pointer goes through its screen, a few centimetres off: a point on the line between two answers is no test.
        bool Steady(PNPlaceableDefinition definition, Vector2 p, int turn, bool free, PNAimedThing a)
            => new[] { new Vector2(.05f, .05f), new Vector2(-.05f, .05f), new Vector2(.05f, -.05f), new Vector2(-.05f, -.05f) }.Select(o => PNPlaceAim.Thing(data, things, definition, p.x + o.x, p.y + o.y, turn, 0, free))
                .All(b => b.Kind == a.Kind && b.X == a.X && b.Z == a.Z && b.Direction == a.Direction && b.Fine == a.Fine);
        Vector2 Side(float x, float z) { var me = body.transform.position - controller.Host.transform.position; return new Vector2(me.x + x, me.z + z); }

        // 1. one of each: standing (turned, another picture), on the floor, small on a table and snapped on the floor, hanging on a wall
        Fill(("test_table", 3), ("test_chair", 3), ("test_rug", 3), ("test_cup", 3), ("test_wall", 3), ("test_frame", 3), ("test_flower", 3), ("practice_blade", 1), ("torch", 30), ("test_throw_torch", 5)); yield return Seconds(1f);
        // Nothing stands on stone (terrain rock): without this the room there is depends on which cells the last sweep missed.
        yield return Bare();
        var tableAt = Vector2.zero; var wallAt = Vector2.zero;
        foreach (var (slot, item, turns, label) in new[] { (0, "test_table", 0, "a table"), (1, "test_chair", 1, "a chair turned once"), (2, "test_rug", 0, "a rug on the floor"), (3, "test_cup", 0, "a cup on the table"), (4, "test_wall", 0, "a wall"), (5, "test_frame", 0, "a frame on the wall"), (6, "test_flower", 0, "a flower") })
        {
            var near = item == "test_cup" ? tableAt : item == "test_frame" ? wallAt : item == "test_table" ? Side(2f, 1.5f) : item == "test_chair" ? Side(-2f, 0f) : item == "test_rug" ? Side(-1f, 2.5f) : item == "test_wall" ? Side(2f, -1f) : Side(-2f, -1.5f);
            int direction = PNPlaceTurns.Next(Def(item).Settings, 0); direction = turns == 0 ? 0 : direction;
            if (!Find(item, direction, near, out var point, out var aim)) { Verdict("room for " + label, false); continue; }
            if (item == "test_table") tableAt = point; if (item == "test_wall") wallAt = point;
            int had = Count(item), before = things.All.Count(); yield return Ask("click " + slot + " " + F(point.x) + " " + F(point.y) + " " + turns);
            PNPlacedObject stands = null; yield return Wait(label, () => (stands = things.All.FirstOrDefault(p => p.Definition.Id == Def(item).Id && (aim.Fine.HasValue ? p.Fine == aim.Fine : p.X == aim.X && p.Z == aim.Z))) != null, 6);
            Verdict("the joined player puts down " + label, stands != null && stands.Direction == aim.Direction && things.All.Count() == before + 1 && Count(item) == had - 1 && said.StartsWith("seen"),
                "wanted " + aim.Kind + " " + aim.X + "," + aim.Z + " d" + aim.Direction + ", got " + (stands == null ? "nothing" : "d" + stands.Direction + " s" + stands.Style) + ", " + had + " -> " + Count(item) + ", there: " + said + ", refusal " + use.LastRefusal);
        }
        // 2. turning and changing the picture are only the player's own choice: no cast, nothing taken back, the body stays where it is
        long begun = PNHandUseBase.Begun; long serial = hand.ActivationSerial; var stood = body.transform.position; yield return Ask("turn 1 8"); Verdict("eight presses that turn a chair make no cast and move nobody", said.StartsWith("ok") && PNHandUseBase.Begun == begun && hand.ActivationSerial == serial && (body.transform.position - stood).magnitude < .01f, said + ", casts " + (PNHandUseBase.Begun - begun));
        yield return Ask("style 0 8"); Verdict("so do eight that change the table's picture", said.StartsWith("ok") && PNHandUseBase.Begun == begun && hand.ActivationSerial == serial, said);
        // 3. fast single clicks, each on another spot
        {
            foreach (var p in things.All.ToList()) things.Remove(p.Id); yield return Seconds(1f);
            var spots = new List<Vector2>(); var taken = new HashSet<(int, int)>(); var me = Side(0, 0); float cell = data.CellSize;
            for (int j = 6; j >= -4 && spots.Count < 12; j--) for (int i = -6; i <= 6 && spots.Count < 12; i++) { var p = new Vector2((Mathf.Floor(me.x / cell) + i + .5f) * cell, (Mathf.Floor(me.y / cell) + j + .5f) * cell); var a = PNPlaceAim.Thing(data, things, Def("torch"), p.x, p.y, 0, 0, false); if (Mathf.Abs(i) + Mathf.Abs(j) > 3 && a.Check.Ok && PNItemPlacing.InReach(cell, me.x, me.y, a.Region, 3f) && taken.Add((a.X, a.Z))) spots.Add(p); }
            int had = Count("torch"); yield return Ask("burst 8 4 " + string.Join(" ", spots.Select(p => F(p.x) + " " + F(p.y)))); yield return Seconds(1f); int stand = things.All.Count(p => p.Definition.Id == Def("torch").Id);
            Verdict("four clicks a second on " + spots.Count + " spots are as many torches", stand == spots.Count && had - Count("torch") == stand, stand + " stand, " + (had - Count("torch")) + " spent, there: " + said + ", refusal " + use.LastRefusal);
        }
        // 4. from the sword to a torch, the button pressed right behind the key
        {
            foreach (var p in things.All.ToList()) things.Remove(p.Id); yield return Seconds(1f); Find("torch", 0, Side(-2f, 1f), out var point, out _); int strikes = PNHeldStrikeBehavior.Strikes; int had = Count("torch");
            yield return Ask("swap 7 8 " + F(point.x) + " " + F(point.y)); yield return Seconds(1f);
            Verdict("a click right after the key that takes a torch puts it down and strikes nothing", had - Count("torch") == 1 && PNHeldStrikeBehavior.Strikes == strikes && said.Contains("hand changed 1,") && said.Contains("unanswered True True True"), "torches " + (had - Count("torch")) + ", strikes " + (PNHeldStrikeBehavior.Strikes - strikes) + ", there: " + said);
        }
        // 4b. the same in the middle of a strike: the strike is finished, then the torch is there on both machines
        {
            Find("torch", 0, Side(-2f, -1f), out var point, out _); int strikes = PNHeldStrikeBehavior.Strikes; int had = Count("torch");
            yield return Ask("swap 7 8 " + F(point.x) + " " + F(point.y) + " strike"); yield return Seconds(1f);
            Verdict("the key pressed during a strike: one strike, then the click puts the torch down", had - Count("torch") == 1 && PNHeldStrikeBehavior.Strikes == strikes + 1 && said.Contains("hand changed 1,"), "torches " + (had - Count("torch")) + ", strikes " + (PNHeldStrikeBehavior.Strikes - strikes) + ", there: " + said);
        }
        // 5. the same torch on two buttons: put down with one, thrown with the other
        {
            int had = Count("test_throw_torch"), thrown = PNTestThrowTorchBehavior.Thrown; Find("test_throw_torch", 0, Side(2f, 1f), out var point, out _); yield return Ask("click 9 " + F(point.x) + " " + F(point.y) + " 0"); int put = had - Count("test_throw_torch");
            yield return Ask("throw 9 " + F(point.x) + " " + F(point.y) + " 3"); yield return Seconds(1f);
            Verdict("one is put down, three are thrown, each takes one from the stack", put == 1 && PNTestThrowTorchBehavior.Thrown == thrown + 3 && Count("test_throw_torch") == had - 4, "put " + put + " thrown " + (PNTestThrowTorchBehavior.Thrown - thrown) + " left " + Count("test_throw_torch") + " of " + had + ", there: " + said);
        }
        // 6. the stack ends while the button is held: what was there is laid, then nothing, and the hand is empty
        {
            foreach (var p in things.All.ToList()) things.Remove(p.Id); Fill((null, 0), ("test_soil_block", 4)); yield return Bare(); int soil = data.GroundIndexOf("project_n:soil"); if (soil < 0) soil = data.GroundIndexOf(PNItemCatalog.Of(hub).Get(Id("test_soil_block")).PartsOf<PNPlaceGroundItemPart>().Single().Ground.ToString());
            yield return Ask("sweep 1 8 2"); yield return Seconds(.7f); int laid = path.Count(c => { int n = data.LayerCount(c.X, c.Z); return n > 0 && data.Layer(c.X, c.Z, n - 1).Material == data.GroundIndexOf(PNItemCatalog.Of(hub).Get(Id("test_soil_block")).PartsOf<PNPlaceGroundItemPart>().Single().Ground.ToString()); });
            Verdict("four blocks are four cells, then the hand is empty and nothing hangs", laid == 4 && Count("test_soil_block") == 0 && hand.Hold == null && hand.CurrentInvocation == null, laid + " laid, " + Count("test_soil_block") + " left, " + State(hand) + ", there: " + said);
        }
        // 7. two players, one cell, the same moment
        {
            PNWorldTransferReceipt receipt = null; yield return Bring(grid, 0, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); var own = Body(grid, 0); Verdict("the host's own player is there too", own != null, receipt?.State + " " + receipt?.Error); if (own == null) yield break;
            var ownKey = PNContainerService.BagOf(PNPlayerProfileService.PlayerId, grid); yield return Wait("the host's bag", () => containers.World.TryGet(ownKey, out _), 20); Fill(("test_table", 9)); containers.World.Apply(new PNItemTransaction(new PNItemAdd(ownKey, PNItems.Create(hub, Id("test_table"), 9), 0))); yield return Seconds(1.5f);
            int Own() { containers.World.TryGet(ownKey, out var c); return c[0]?.Count ?? 0; }
            yield return ProjectN.Coop.Tests.PNHandTestUse.Hold(own, 0);
            for (int round = 0; round < 3; round++)
            {
                Find("test_table", 0, Side(-2f + 2f * round, 2f), out var point, out var aim); int mine = Own(), theirs = Count("test_table"), before = things.All.Count(); var at = DateTime.UtcNow.AddSeconds(1.5 + round * .02); asked++; Mark("ask-" + asked, "race 0 " + F(point.x) + " " + F(point.y) + " " + at.Ticks);
                while (DateTime.UtcNow < at) yield return null;
                yield return ProjectN.Coop.Tests.PNHandTestUse.Place(own, 0, aim.X, aim.Z); yield return Wait("the other's answer", () => Has("said-" + asked), 20); yield return Seconds(1f);
                Verdict("both at one spot, round " + (round + 1) + ": one table stands, one is spent", things.All.Count() == before + 1 && mine - Own() + theirs - Count("test_table") == 1, "host spent " + (mine - Own()) + ", joined " + (theirs - Count("test_table")) + ", refusal " + use.LastRefusal + ", there: " + Read("said-" + asked));
            }
        }
        yield return Ask("end");
    }

    private IEnumerator Client()
    {
        yield return Join(); long owner = EveRegistrySession.Context.LocalOwnerId ?? -1; EveEntityLoader body = null; yield return Wait("own body", () => (body = Body(Copy(), owner)) != null, 90); Verdict("its own body is here", body != null); if (body == null) yield break;
        yield return Wait("the path", () => Has("path"), 60); yield return Seconds(2.5f); Hands(); var controller = PNGridWorldController.Find(Copy()); float side = controller.Data.GroundFactor * controller.Data.CellSize;
        var numbers = Read("path").Split(' ').Select(int.Parse).ToArray(); var path = Enumerable.Range(0, numbers.Length / 2).Select(i => (X: numbers[i * 2], Z: numbers[i * 2 + 1])).ToList(); var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main;
        int start = 0; void Point(int i) { var c = path[(i + start) % path.Count]; pointer = camera.WorldToScreenPoint(controller.Host.transform.position + new Vector3((c.X + .5f) * side, body.transform.position.y - controller.Host.transform.position.y, (c.Z + .5f) * side)); Rat(); }
        yield return Slot(1);
        foreach (int rate in Rates)
        {
            yield return Wait("lay " + rate, () => Has("lay-" + rate), 60); yield return Seconds(1f); start = 0; start = SweepStart(path.Count, Point); Point(0); yield return Seconds(.3f); left = true; Point(0); float from = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - from < SweepSeconds) { Point(Mathf.FloorToInt((Time.realtimeSinceStartup - from) * rate)); yield return null; }
            left = false; Rat(); yield return Frames(3); Mark("c1-laid-" + rate);
        }
        for (int n = 1; ; n++)
        {
            yield return Wait("what to do next", () => Has("ask-" + n), 60); if (!Has("ask-" + n)) break; var a = Read("ask-" + n).Split(' '); if (a[0] == "end") { Mark("said-" + n); break; }
            string answer = "?"; yield return Do(a, body, controller, x => answer = x); Mark("said-" + n, answer);
        }
        yield return Wait("host done", () => Has("host-done"), 60); Mark("c1-finished");
    }

    private IEnumerator Do(string[] a, EveEntityLoader body, PNGridWorldController controller, Action<string> answer)
    {
        var hand = body.GetComponent<PNSandboxSkill>(); var remote = body.GetComponent<PNSkillRemoteInput>(); var camera = PNViewCamera.Current != null ? PNViewCamera.Current : Camera.main; var things = controller.Placements; float N(int i) => float.Parse(a[i], Inv);
        void At(float x, float z) { pointer = camera.WorldToScreenPoint(new Vector3(controller.Host.transform.position.x + x, body.transform.position.y, controller.Host.transform.position.z + z)); Rat(); }
        IEnumerator Take(int slot) { yield return Slot(slot + 1); yield return Wait("slot " + slot, () => PNHandPlacing.InHand(hand, out var entry, out int held) && held == slot && hand.Hold?.Item == entry.Identity, 5); }
        int slot0 = a[0] == "swap" ? int.Parse(a[1]) : a[0] == "sweep" || a.Length > 1 ? int.Parse(a[1]) : 0; yield return Take(slot0); int before = things.All.Count(), rolled = remote.RolledBackCount, drawn = remote.PredictedCount;
        string Refused() => PNRefusals.Of(body)?.Latest?.Code;
        if (a[0] == "click")
        {
            At(N(2), N(3)); yield return Seconds(.2f); for (int i = 0; i < int.Parse(a[4]); i++) yield return Press(3); yield return Frames(2);
            var spot = PNHandPlacing.Aim(hand); int turn = hand.Choice.Turn; yield return Press(1); yield return Wait("it here", () => things.All.Count() > before, 5);
            answer((things.All.Count() == before + 1 ? "seen" : "not seen") + ", aimed " + (spot == null ? "nowhere" : spot.Request.X + "," + spot.Request.Z + " " + (spot.Reason ?? "ok")) + ", turned " + turn + ", guessed " + (remote.PredictedCount - drawn) + ", refused " + hand.Choice.Refused);
        }
        else if (a[0] == "turn" || a[0] == "style")
        {
            var from = body.transform.position; float far = 0; var seen = new HashSet<int>(); bool turns = a[0] == "turn"; int presses = int.Parse(a[2]);
            for (int i = 0; i < presses; i++) { yield return Press(turns ? 3 : 4); seen.Add(turns ? hand.Choice.Turn : hand.Choice.Style); for (int f = 0; f < 6; f++) { far = Mathf.Max(far, (body.transform.position - from).magnitude); yield return null; } }
            int now = turns ? hand.Choice.Turn : hand.Choice.Style; yield return Seconds(.6f); bool kept = now == (turns ? hand.Choice.Turn : hand.Choice.Style);
            answer((seen.Count > 1 && kept && far < .01f && remote.RolledBackCount == rolled ? "ok" : "wrong") + ", " + seen.Count + " different, kept " + kept + ", moved " + far.ToString("F3", Inv) + ", taken back " + (remote.RolledBackCount - rolled));
        }
        else if (a[0] == "burst")
        {
            float gap = 1f / N(2); for (int i = 3; i + 1 < a.Length; i += 2) { float next = Time.realtimeSinceStartup + gap; At(N(i), N(i + 1)); yield return Frames(2); yield return Press(1); while (Time.realtimeSinceStartup < next) yield return null; }
            yield return Seconds(1f); answer(things.All.Count() - before + " seen, guessed " + (remote.PredictedCount - drawn) + ", taken back " + (remote.RolledBackCount - rolled) + ", refused " + hand.Choice.Refused + " / " + Refused());
        }
        else if (a[0] == "swap")
        {
            bool strike = a.Length > 5; int changes = 0; Action count = () => changes++; var view = body.GetComponent<PNSkillOwnerView>();
            At(N(3), N(4)); yield return Seconds(.6f); if (strike) { yield return Press(1, .05f); yield return Seconds(.05f); }
            hand.HoldChanged += count; float from = Time.realtimeSinceStartup; if (Finger) yield return Slot(int.Parse(a[2]) + 1); else { Keys(Key.Digit1 + int.Parse(a[2])); yield return null; yield return null; } if (strike) yield return Wait("the torch in the hand", () => changes > 0, 2);
            float pressed = Time.realtimeSinceStartup; yield return Press(1, .08f); Keys();
            yield return Wait("the torch", () => things.All.Count() > before, 3); float shown = Time.realtimeSinceStartup; yield return Seconds(.8f); hand.HoldChanged -= count; string more = "";
            // A change of the hand that the host never answers is taken back after two seconds.
            if (!strike) { bool went = view.ExpectHold(int.MaxValue, Id("practice_blade"), null, EveRegistrySession.Context.Registry.HeldMovesets().Get(Id("practice_blade_moveset"))), was = hand.Hold?.Item.Path == "practice_blade" && view.IsAhead; yield return Seconds(2.3f); more = ", unanswered " + went + " " + was + " " + (hand.Hold?.Item.Path == "torch" && !view.IsAhead); }
            answer("hand changed " + changes + ", " + "pressed " + ((pressed - from) * 1000).ToString("F0") + " ms after the key, the torch stood after " + ((shown - from) * 1000).ToString("F0") + " ms, guessed " + (remote.PredictedCount - drawn) + ", taken back " + (remote.RolledBackCount - rolled) + more);
        }
        else if (a[0] == "throw")
        {
            At(N(2), N(3)); yield return Seconds(.6f); for (int i = 0; i < int.Parse(a[4]); i++) { yield return Press(2); yield return Seconds(.6f); }
            answer("guessed " + (remote.PredictedCount - drawn) + ", taken back " + (remote.RolledBackCount - rolled) + ", placed " + (things.All.Count() - before));
        }
        else if (a[0] == "sweep")
        {
            var numbers = Read("path").Split(' ').Select(int.Parse).ToArray(); float side = controller.Data.GroundFactor * controller.Data.CellSize; int start = 0; void Over(int i) { i = (i + start) % (numbers.Length / 2); At((numbers[i * 2] + .5f) * side, (numbers[i * 2 + 1] + .5f) * side); }
            start = SweepStart(numbers.Length / 2, Over); Over(0); yield return Seconds(.4f); left = true; float from = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup - from < N(3)) { Over(Mathf.FloorToInt((Time.realtimeSinceStartup - from) * N(2))); yield return null; }
            left = false; Rat(); yield return Seconds(.3f); answer("guessed " + (remote.PredictedCount - drawn) + ", taken back " + (remote.RolledBackCount - rolled) + ", " + State(hand));
        }
        else if (a[0] == "race")
        {
            At(N(2), N(3)); var at = new DateTime(long.Parse(a[4]), DateTimeKind.Utc); while (DateTime.UtcNow < at) yield return null;
            yield return Press(1); yield return Seconds(1f); answer("guessed " + (remote.PredictedCount - drawn) + ", refused " + (Refused() ?? "none") + ", things " + (things.All.Count() - before));
        }
    }
}
#endif
