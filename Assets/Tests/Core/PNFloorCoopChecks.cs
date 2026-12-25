#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: A large grid world that is built only around its players, between two real Player processes (Docs/WorldNavigationPlan.md 5, step WN4). Active only with `--pn-floor-coop=<folder> --pn-floor-role=<host|c1>
//     --pn-auto-start=hall` in a Development build (runner `.utmp/WN4/RunFloorCoop.ps1`; `--pn-sim-latency=120` for a slow line); the flag also registers the world of 512 m (`project_n:check_large_grid`). Both players enter,
//     the host throws them 320 m apart (64 m at a time, over chunks nobody built), a monster stands and hunts beside c1 where the host's camera never looks, c1 runs, a wall is laid beside it, c1 is brought back at once.
//     On both machines nobody may fall and the net under the bodies may have nothing to do.
// VI: Kiểm world lớn chỉ dựng quanh người chơi giữa hai bản game thật: hai người bị hất xa nhau 320 m, quái đuổi c1 ở chỗ máy chủ phòng không nhìn, c1 chạy, dựng tường cạnh c1, gọi c1 về ngay.
public sealed class PNFloorCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-floor-coop=";
    protected override string RoleArg => "--pn-floor-role=";
    protected override IEnumerator Script(string role) => role == "host" ? Host() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-floor-coop=") != null) Listen(); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-floor-coop=") != null) Make<PNFloorCoopChecks>(); }

    private static readonly EveId Large = EveId.Parse("project_n:check_large_grid");
    // How low the bodies that move by physics here ever were, read after every physics step.
    private EveWorldContext watched; private PNGridWorldHost host; private PNGridFloorKeeper keeper; private float lowest; private string lowestWho = "nobody"; private double busiest; private int holes, onTheWay, frames; private readonly List<string> where = new List<string>(); private EveEntityLoader mine;
    private void Watch(EveWorldContext world) { watched = world; host = PNGridWorldController.Find(world).Host; keeper = PNGridFloorKeeper.Of(host); lowest = 0; StartCoroutine(Sample()); StartCoroutine(Look()); }
    private IEnumerator Sample()
    {
        var step = new WaitForFixedUpdate();
        while (watched != null && host != null)
        {
            yield return step; if (host == null) yield break;
            foreach (var loader in EveRegistrySession.Context.Entities.Snapshot(watched)) { var body = loader == null ? null : loader.GetComponent<Rigidbody>(); if (body == null || body.isKinematic) continue; float y = body.position.y - host.transform.position.y; if (y < lowest) { lowest = y; lowestWho = loader.name + " at " + (body.position - host.transform.position).ToString("0.0"); } }
            busiest = Math.Max(busiest, keeper.LastMilliseconds);
        }
    }
    // Points of the screen that show no chunk at all.
    private IEnumerator Look() { var end = new WaitForEndOfFrame(); while (watched != null && host != null) { yield return end; if (host != null) Seen(); } }
    private void Seen()
    {
        var eye = PNViewCamera.Current; if (eye == null || !ReferenceEquals(PNLocalWorldContext.Current?.World, watched)) return; frames++; var origin = host.transform.position; float side = 16; bool hole = false;
        for (int v = 0; v <= 4; v++) for (int u = 0; u <= 8; u++) { var ray = eye.ViewportPointToRay(new Vector3(u / 8f, v / 4f, 0)); if (ray.direction.y > -.01f) continue; var at = ray.origin - ray.direction * ((ray.origin.y - origin.y) / ray.direction.y) - origin; int x = Mathf.FloorToInt(at.x / side), z = Mathf.FloorToInt(at.z / side); if (x >= 0 && z >= 0 && x < host.Data.ChunksX && z < host.Data.ChunksZ && !host.HasPicture(host.Data.ChunkIndex(x, z))) hole = true; }
        if (!hole) return; var focus = PNGroundView.Focus(eye) - origin; var own = mine; float far = own != null ? new Vector2(focus.x - Of(own).x, focus.z - Of(own).z).magnitude : 0;
        if (far > 20 || host.MissingChunks == 0) onTheWay++; else holes++;   // after a jump the camera glides: it starts up to 80 m above (or below) its new place and sees more than the 7 x 7 chunks around what it looks at
        if (where.Count < 40) { where.Add(Time.frameCount + ": looks at " + focus.ToString("0") + (own != null ? ", player at " + Of(own).ToString("0") : "") + ", camera " + (eye.transform.position.y - origin.y).ToString("0.0") + " m up, " + Mathf.DeltaAngle(0, eye.transform.eulerAngles.x).ToString("0") + " degrees down, " + host.MissingChunks + " missing, " + host.ChunksBuilt + " built, " + keeper.LastMilliseconds.ToString("0.0") + " ms (barriers " + host.BarrierMilliseconds.ToString("0.0") + " so far), frame " + (Time.unscaledDeltaTime * 1000).ToString("0.0") + " ms"); }
    }
    // What one chunk costs on this machine while nothing else happens.
    private void Cost()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); double most = 0, before = 0; int n = 0; for (int i = 5; i < host.Data.ChunkCount && n < 40; i += 23) { if (host.HasFloor(i)) continue; host.HoldPicture(i); double now = clock.Elapsed.TotalMilliseconds; most = Math.Max(most, now - before); before = now; host.DropFloor(i); n++; before = clock.Elapsed.TotalMilliseconds; }
        Say("one chunk costs " + (clock.Elapsed.TotalMilliseconds / Math.Max(1, n)).ToString("0.00") + " ms, at most " + most.ToString("0.0"));
    }
    private Vector3 Of(EveEntityLoader body) => body.GetComponent<Rigidbody>().position - host.transform.position;
    private int Around(EveEntityLoader body, int radius) { int cx = (int)(Of(body).x / 16), cz = (int)(Of(body).z / 16), n = 0; for (int z = cz - radius; z <= cz + radius; z++) for (int x = cx - radius; x <= cx + radius; x++) if (x < 0 || z < 0 || x >= host.Data.ChunksX || z >= host.Data.ChunksZ || host.HasFloor(host.Data.ChunkIndex(x, z))) n++; return n; }
    private void Report(string what, int most) => Verdict(what + ": nobody fell, the net had nothing to do, no hole on the screen", lowest > -.25f && keeper.Caught == 0 && holes <= most, "lowest " + lowestWho + " " + lowest.ToString("0.000") + ", net " + keeper.Caught + " " + keeper.LastCaught + ", holes in " + holes + " of " + frames + " frames, " + host.HeldChunks.Count + " chunks held, " + host.HeldChunks.Count(host.HasPicture) + " drawn, " + keeper.AtOnce + " built at once, " + keeper.Placed + " placed, at most " + busiest.ToString("0.0") + " ms a frame");

    // The host puts a client's body somewhere else, the way any world rule does.
    private void Put(EveEntityLoader body, Vector2 spot) => body.GetComponent<PNMove>().RelocateToPoint(new Vector2(host.transform.position.x + spot.x, host.transform.position.z + spot.y));

    // ------------------------------------------------------------------------------------------------ host
    private IEnumerator Host()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120);
        Mark("host-lobby"); yield return Wait("c1 in the lobby", () => Has("c1-lobby"), 180); if (!Has("c1-lobby")) { Verdict("c1 joined", false); yield break; }
        float from = Time.realtimeSinceStartup; var grid = Manager.Worlds.Create(Large); gridId = grid.InstanceId; yield return Wait("the large world", () => grid.State == EveWorldState.Ready, 120); Say("the world was made in " + (Time.realtimeSinceStartup - from).ToString("0.0") + " s"); Mark("grid", gridId.ToString());
        var peer = NetworkServer.connections.Values.FirstOrDefault(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)); if (peer == null) { Verdict("c1 is connected", false); yield break; } long c1 = ((PNPeer)peer.authenticationData).Owner;
        Manager.SubscribeWorld(peer, grid); yield return Wait("c1's copy", () => Has("c1-ready"), 120); Watch(grid); Verdict("the world of 512 m is built around its entry only", host.Streams && host.HeldChunks.Count <= 81, host.HeldChunks.Count + " of " + host.Data.ChunkCount);
        PNWorldTransferReceipt receipt = null; yield return Bring(grid, c1, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); var guest = Body(grid, c1); Verdict("c1 is in the large world", guest != null, receipt?.State + " " + receipt?.Error); if (guest == null) yield break;
        yield return Bring(grid, 0, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); var own = Body(grid, 0); Verdict("the host's player is there too", own != null, receipt?.State + " " + receipt?.Error); if (own == null) yield break; Mark("both"); yield return Wait("c1 sees itself", () => Has("c1-in"), 60); yield return Seconds(1.5f); holes = frames = 0;

        // thrown apart, over chunks nobody built
        for (int i = 0; i < 3; i++) { var a = Of(guest); var push = PNForcedMotion.Of(guest.GetComponent<PNMove>()); int nets = 0; Action<Vector3> net = _ => nets++; push.Relocated += net; uint id = push.Issue(new Vector3(64, 0, 0), 1f, i == 1 ? 5 : 0); yield return Seconds(2.2f); push.Relocated -= net; Verdict("c1 is thrown 64 m by its own machine", id != 0 && nets == 0 && Math.Abs(Of(guest).x - a.x - 64) < 2.5f, a.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", command " + id + ", put there by the host " + nets + " times, dropped " + push.Dropped); }
        for (int i = 0; i < 2; i++) { var a = Of(own); PNForcedMotion.Of(own.GetComponent<PNMove>()).Issue(new Vector3(-64, 0, 0), 1f, 0); yield return Seconds(1.3f); Verdict("the host's player is thrown 64 m", Math.Abs(Of(own).x - a.x + 64) < 1.5f, a.ToString("0.0") + " to " + Of(own).ToString("0.0")); }
        yield return Wait("floors around both", () => Around(own, 3) == 49 && Around(guest, 3) == 49, 5); Verdict("320 m apart both have 7 x 7 chunks on the host", Around(own, 3) == 49 && Around(guest, 3) == 49 && (Of(guest) - Of(own)).magnitude > 300, (Of(guest) - Of(own)).magnitude.ToString("0") + " m, " + host.HeldChunks.Count + " chunks"); Mark("apart");

        // a push that never reaches c1: the safety net puts it where the push leads, on c1's own machine too; two pushes that cancel each other out are not a lost push
        { var layer = PNForcedMotion.Of(guest.GetComponent<PNMove>()); int caught = 0; Action<Vector3> net = _ => caught++; layer.Relocated += net; var stood = Of(guest); yield return Wait("c1 waits for it", () => Has("c1-deaf"), 20);
          typeof(PNForcedMotion).GetMethod("Begin", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(layer, new object[] { 900000u, new Vector3(6, 0, 0), .5f, 0f, 0f }); yield return Seconds(2.2f); Mark("lost"); yield return Wait("c1 says where it is", () => Has("c1-lost"), 20);
          var says = Read("c1-lost").Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); Verdict("a push c1 never got: the net puts it there once, on both machines", caught == 1 && Math.Abs(Of(guest).x - stood.x - 6) + Math.Abs(Of(guest).z - stood.z) < .3f && Math.Abs(says[0] - stood.x - 6) + Math.Abs(says[1] - stood.z) < .3f, stood.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", c1 says " + says[0] + " " + says[1] + ", net " + caught);
          caught = 0; stood = Of(guest); layer.Issue(new Vector3(5, 0, 0), .6f, 0); layer.Issue(new Vector3(-5, 0, 0), .6f, 0); yield return Seconds(2.2f); Verdict("two pushes that cancel each other out: c1 stays and the net does nothing", caught == 0 && (Of(guest) - stood).magnitude < .5f, stood.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", net " + caught);
          // ordinary pushes, run by c1 itself: a short one with a lift, two at once, and one while it runs the other way
          stood = Of(guest); layer.Issue(new Vector3(3, 0, 0), .4f, 1.5f); yield return Seconds(1.8f); Verdict("a short push with a lift ends where it leads, the net does nothing", caught == 0 && (Of(guest) - stood - new Vector3(3, 0, 0)).magnitude < .3f, stood.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", net " + caught);
          stood = Of(guest); layer.Issue(new Vector3(0, 0, 2), 1, 0); layer.Issue(new Vector3(-2, 0, 0), 1.2f, 0); yield return Seconds(2.6f); Verdict("two pushes at once add up, the net does nothing", caught == 0 && (Of(guest) - stood - new Vector3(-2, 0, 2)).magnitude < .3f, stood.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", net " + caught);
          Mark("against"); yield return Seconds(1); stood = Of(guest); layer.Issue(new Vector3(3, 0, 0), .3f, 0); yield return Seconds(1.7f); Mark("against-done"); yield return Seconds(.6f); layer.Relocated -= net; Verdict("c1 runs against a push: it goes on running, the net does nothing", caught == 0 && Of(guest).x < stood.x - 1, stood.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", net " + caught); }

        // a monster beside c1, where the host does not look
        var session = EveRegistrySession.Context; var at = guest.transform.position + new Vector3(-5, 0, 2); PNStat beast = null; var stat = guest.GetComponent<PNStat>(); double health = stat.GetCurrent(PNContentIds.Health);
        PNEntityHosts.For(session).TrySpawn(new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:starkeeper", World = grid, WorldIncarnation = grid.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "floorcoop:beast", EntityKey = "", Position = at }, null, l => beast = l.GetComponent<PNStat>(), error => Debug.LogException(error));
        yield return Wait("the monster", () => beast != null && beast.IsReady, 30); if (beast == null) { Verdict("the monster is there", false); yield break; } var began = beast.transform.position; Mark("beast"); yield return Seconds(6);
        Verdict("the monster stands beside c1 and goes for it", beast.transform.position.y > -.1f && ((beast.transform.position - began).magnitude > 1 || stat.GetCurrent(PNContentIds.Health) < health), "moved " + (beast.transform.position - began).magnitude.ToString("0.0") + " m, c1 lost " + (health - stat.GetCurrent(PNContentIds.Health)).ToString("0"));

        // c1 runs by itself
        var before = Of(guest); Mark("run"); yield return Wait("c1 ran", () => Has("c1-ran"), 40); yield return Seconds(.6f); var ran = Read("c1-ran").Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); Verdict("c1 runs and the host sees it where it is", (Of(guest) - before).magnitude > 6 && Math.Abs(Of(guest).x - ran[0]) + Math.Abs(Of(guest).z - ran[1]) < .5f, before.ToString("0.0") + " to " + Of(guest).ToString("0.0") + ", c1 says " + Read("c1-ran"));
        // a wall beside it
        int wx = (int)(Of(guest).x * 2) + 6, wz = (int)(Of(guest).z * 2); var controller = PNGridWorldController.Find(grid); foreach (var batch in PNGridEditBatch.SolidRegionBatches(new PNGridRegion(wx, wz - 2, wx + 1, wz + 2), true)) controller.Editor.Submit(batch); yield return Seconds(1.5f); Mark("wall", wx + " " + wz); yield return Wait("c1 felt the wall", () => Has("c1-wall"), 20); Verdict("the wall stands on c1's machine as well", Has("c1-wall") && Read("c1-wall") == "ok", Has("c1-wall") ? Read("c1-wall") : "missing");
        // put at the other end of the map by the host, as a respawn or a teleport does
        var far = new Vector2(40, 470); Mark("teleport"); Put(guest, far); yield return Seconds(2.5f); yield return Wait("c1 told where it is", () => Has("c1-far"), 20); Verdict("c1 is put at the other end of the map and stands there on both machines", Math.Abs(Of(guest).x - far.x) + Math.Abs(Of(guest).z - far.y) < 1 && Of(guest).y > -.1f && Around(guest, 3) == 49 && Has("c1-far") && Read("c1-far") == "ok", Of(guest).ToString("0.0") + ", c1: " + (Has("c1-far") ? Read("c1-far") : "missing"));
        Put(guest, new Vector2(before.x, before.z)); yield return Seconds(2);
        // and back to the entry at once
        var back = guest.GetComponent<PNMove>(); for (int i = 0; i < 3; i++) { PNForcedMotion.Of(back).Issue(new Vector3(-64, 0, 0), .5f, 0); yield return Seconds(1.3f); } Verdict("c1 is thrown back", Of(guest).x < before.x - 120, Of(guest).ToString("0.0")); yield return Seconds(3);
        Verdict("what lay around c1's old place is let go", host.HeldChunks.Count <= 200 && keeper.LetGo > 0, host.HeldChunks.Count + " held, " + keeper.LetGo + " let go"); Report("the host", 0); Mark("end"); yield return Wait("c1 is done", () => Has("c1-done"), 60);
    }

    // ------------------------------------------------------------------------------------------------ client
    private IEnumerator Client()
    {
        yield return Join(); var grid = Copy(); if (grid == null) yield break; Watch(grid); Verdict("c1's copy is built around the entry only", host.Streams && host.HeldChunks.Count >= 49 && host.HeldChunks.Count <= 81 && keeper.Look.x > 200 && keeper.Look.x < 312, host.HeldChunks.Count + " of " + host.Data.ChunkCount + ", looks at " + keeper.Look.ToString("0"));
        long me = EveRegistrySession.Context.LocalOwnerId ?? -1; yield return Wait("both", () => Has("both"), 120); EveEntityLoader body = null; yield return Wait("own body", () => (body = Body(grid, me)) != null, 60); if (body == null) { Verdict("c1 has its body", false); yield break; } mine = body; Hands(); Mark("c1-in"); yield return Seconds(1.5f); holes = frames = 0;
        yield return Wait("apart", () => Has("apart"), 60); yield return Wait("the floor around me", () => Around(body, 3) == 49, 5); Verdict("c1 has 7 x 7 chunks around itself, and none for the host's player", Around(body, 3) == 49 && host.HeldChunks.Count <= 130, Of(body).ToString("0.0") + ", " + host.HeldChunks.Count + " held"); int thrown = holes; Say("holes while thrown: " + thrown);
        Mark("c1-deaf"); yield return Wait("lost", () => Has("lost"), 60); Mark("c1-lost", Of(body).x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " " + Of(body).z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        yield return Wait("against", () => Has("against"), 60); Keys(Key.A); yield return Wait("against-done", () => Has("against-done"), 20); Keys();
        yield return Wait("run", () => Has("run"), 60); Keys(Key.D); yield return Seconds(2); Keys(Key.S); yield return Seconds(3); Keys(Key.A); yield return Seconds(1); Keys(); yield return Seconds(.4f); var c = System.Globalization.CultureInfo.InvariantCulture; Mark("c1-ran", Of(body).x.ToString("0.00", c) + " " + Of(body).z.ToString("0.00", c));
        yield return Wait("wall", () => Has("wall"), 60); var w = Read("wall").Split(' ').Select(int.Parse).ToArray(); bool Hit() => grid.PhysicsOwner.GetPhysicsScene().Raycast(host.transform.position + new Vector3(w[0] * .5f + .25f, 5, w[1] * .5f + .25f), Vector3.down, out var hit, 10) && hit.distance < 4; yield return Wait("the wall", Hit, 8); Mark("c1-wall", Hit() ? "ok" : "no wall at " + Read("wall"));
        yield return Wait("teleport", () => Has("teleport"), 60); yield return Wait("the other end", () => Of(body).x < 60 && Of(body).z > 450, 8); yield return Seconds(1); Mark("c1-far", Of(body).x < 60 && Of(body).z > 450 && Of(body).y > -.1f && Around(body, 3) == 49 ? "ok" : Of(body).ToString("0.0") + ", floors " + Around(body, 3)); Say("holes until after the teleport: " + holes + ", while the camera was on its way: " + onTheWay); foreach (var line in where) Say("  " + line); where.Clear(); int first = holes; holes = onTheWay = 0; Verdict("the screen is covered soon after the teleport", first <= 3, first + " frames with a hole, at most " + busiest.ToString("0.0") + " ms a frame");
        yield return Wait("the end", () => Has("end"), 60); foreach (var line in where) Say("  " + line); { var eye = PNViewCamera.Current; Say("the camera at rest: " + (eye.transform.position.y - host.transform.position.y).ToString("0.0") + " m up, " + Mathf.DeltaAngle(0, eye.transform.eulerAngles.x).ToString("0") + " degrees down"); } Cost(); Say("while the camera was on its way: " + onTheWay); Report("c1", 4); Mark("c1-done");   // put somewhere else twice: a few frames may show the way there
    }
}
#endif
