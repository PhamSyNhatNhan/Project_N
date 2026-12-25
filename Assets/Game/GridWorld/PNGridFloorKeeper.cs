#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: Builds a large grid world only around those who need it (Docs/WorldNavigationPlan.md, section 5, step WN4), on the root of its host. Every frame it asks PNFloorHolds for
//       - the floor (colliders) around every player this machine moves or answers for: on the host and offline all of them, on a client its own; 7 x 7 chunks, 48 m at the least,
//       - the floor of 3 x 3 chunks around every other body that moves by physics here (a monster that may not be removed and walks home, a summon left behind),
//       - floor and picture of 7 x 7 chunks around the place the camera looks at,
//     builds what is missing within a time budget, nearest and ahead first, and lets go of what nobody has asked for lately.
//     Nobody may ever stand on a chunk without a floor. Four things see to that: the wide square around a player; `Around` before a body is put somewhere (PNMove, the entity factory); `Along` before a body or a
//     projectile sweeps a way (the shared sweep PNBodyMotion.Clip, the wall check of projectiles, the landing check of jumps); and the net: right before every physics step the chunk under each body and under the place
//     it is about to reach is built if it is not there. `Caught` counts what the net had to build under a body that was already on its way: 0 unless something moves bodies without saying so.
//     The network decides nothing here: a client builds what it was sent (PNGridChunkReceiver); a chunk it has no cells of yet gets an empty floor and is built again when they arrive.
// VI: Chỉ dựng world lưới lớn quanh chỗ cần: sàn 7x7 mảnh quanh mỗi người chơi máy này lo (host: mọi người), 3x3 quanh thân khác chạy bằng vật lý, sàn và hình 7x7 quanh chỗ máy quay nhìn; phần thiếu dựng dần
//     trong ngân sách thời gian. Không ai được đứng trên mảnh chưa có sàn: xin trước khi đặt thân, xin trước khi quét đường đi, và lưới an toàn ngay trước mỗi bước vật lý.
[DefaultExecutionOrder(110)]   // after the camera (CinemachineBrain: 100) has moved this frame, so a cut to another place is seen in the same frame
public sealed class PNGridFloorKeeper : MonoBehaviour, IPNWorldFloor
{
    public static double BudgetMilliseconds = 1.5, HurryMilliseconds = 4, JumpMilliseconds = 12;   // a frame; the second while something close by is missing, the third after the camera jumped, until nothing is missing (two or three frames)
    public const float FootRadius = 1, Jump = 8;                             // around a body on its way; a body that is further off than Jump metres a step later was put there
    public const double LetGoSeconds = 1;                                    // so long nobody asked for a chunk before it goes
    private const int LetGoPerFrame = 2, ReadyPieces = 100;

    private sealed class Body
    {
        public PNMove Move; public Rigidbody Physics; public long Generation; public int Round; public bool Player, Holds, Moves; public Vector3 At, Velocity; public float Far;
    }
    private EveWorldContext world;
    private PNFloorHolds holds;
    private readonly Dictionary<EveEntityLoader, Body> bodies = new Dictionary<EveEntityLoader, Body>();
    private readonly List<Body> distant = new List<Body>();
    private readonly List<EveEntityLoader> gone = new List<EveEntityLoader>();
    private readonly List<int> way = new List<int>();
    private readonly Dictionary<int, double> asked = new Dictionary<int, double>(), drawn = new Dictionary<int, double>();   // when a chunk was asked for last, and its picture
    private UnityEngine.SceneManagement.Scene scene;
    private int round;
    private Vector3 look, lookSpeed;
    private bool warned, jumped;

    public PNGridWorldHost Host { get; private set; }
    public PNFloorHolds Holds => holds;
    // Where the camera looks, as far as this world knows (it keeps the last place while another world is viewed).
    public Vector3 Look => look;
    public int Caught { get; private set; }        // chunks the net built under a body on its way (nobody had asked)
    public int Placed { get; private set; }        // chunks built under a body that was put somewhere or is new
    public int AtOnce { get; private set; }        // chunks built because Along or Around asked for them
    public int LetGo { get; private set; }
    public int Frozen { get; private set; }        // bodies that stand still because too many are far from every player
    public string LastCaught { get; private set; }
    public double LastMilliseconds { get; private set; }

    // The provider makes it before the root is registered; `first` is where somebody will look first. Work() then builds what is around it.
    public static PNGridFloorKeeper Create(EveWorldContext world, PNGridWorldHost host, Vector3 first)
    {
        if (host == null) throw new ArgumentNullException(nameof(host));
        var data = host.Data; var keeper = host.gameObject.AddComponent<PNGridFloorKeeper>();
        keeper.world = world; keeper.Host = host; keeper.holds = new PNFloorHolds(data.ChunksX, data.ChunksZ, PNGridWorldLimits.ChunkCells * data.CellSize); keeper.look = first;
        host.StartStreaming(Math.Min(ReadyPieces, data.ChunkCount)); return keeper;
    }
    public static PNGridFloorKeeper Of(PNGridWorldHost host) => host != null ? host.GetComponent<PNGridFloorKeeper>() : null;

    // Where somebody will look and stand first (a client learns it from the chunks it was sent).
    public void LookAt(Vector3 point) { look = point; lookSpeed = Vector3.zero; }

    // One frame's worth, `budgetMs` long; true when nothing is missing. The provider calls it under the loading cover.
    public bool Work(double budgetMs)
    {
        double now = Time.realtimeSinceStartupAsDouble; Choose(now); return Build(now, budgetMs);
    }

    private void OnEnable() { scene = gameObject.scene; PNWorldFloor.Register(scene, this); }
    private void OnDisable() => PNWorldFloor.Unregister(scene, this);

    private void LateUpdate()
    {
        if (Host == null || holds == null) return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp(); double now = Time.realtimeSinceStartupAsDouble;
        See(); Choose(now); Build(now, BudgetMilliseconds); Release(now);
        LastMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    private void See()
    {
        var local = PNLocalWorldContext.Current; if (local != null && world != null && !ReferenceEquals(local.World, world)) return;
        var camera = PNGroundView.CameraOverride != null ? PNGroundView.CameraOverride : PNViewCamera.Current; if (camera == null) return;
        var focus = PNGroundView.Focus(camera) - transform.position; var step = focus - look; step.y = 0; look = focus; float dt = Time.unscaledDeltaTime;
        if (step.magnitude > Jump) { lookSpeed = Vector3.zero; jumped = true; } else if (dt > 0) lookSpeed = Vector3.Lerp(lookSpeed, step / dt, 1 - Mathf.Exp(-8 * dt));
    }

    private void Choose(double now)
    {
        holds.Begin(); holds.Expire(now);
        holds.Hold(look.x, look.z, lookSpeed.x, lookSpeed.z, PNFloorHolds.PlayerRadius, true);
        foreach (var body in bodies.Values) if (body.Holds && body.Player && body.Round == round) holds.Hold(body.At.x, body.At.z, body.Velocity.x, body.Velocity.z, PNFloorHolds.PlayerRadius, false);
        // The others: those on a chunk a player holds need nothing of their own but what sticks out; the rest are counted.
        distant.Clear();
        foreach (var body in bodies.Values)
        {
            if (!body.Holds || body.Player || body.Round != round) continue;
            int at = holds.IndexAt(body.At.x, body.At.z);
            if (at < 0 || holds.Wants(at)) { SetWaiting(body, false); holds.Hold(body.At.x, body.At.z, body.Velocity.x, body.Velocity.z, PNFloorHolds.BodyRadius, false); continue; }
            body.Far = Nearest(body.At); distant.Add(body);
        }
        if (distant.Count > PNFloorHolds.MaxBodies)
        {
            distant.Sort((a, b) => a.Far.CompareTo(b.Far));
            if (!warned) { warned = true; Debug.LogWarning("Grid world: " + distant.Count + " bodies are far from every player; the farthest " + (distant.Count - PNFloorHolds.MaxBodies) + " stand still until they are fewer or somebody comes near."); }
        }
        Frozen = Math.Max(0, distant.Count - PNFloorHolds.MaxBodies);
        for (int i = 0; i < distant.Count; i++)
        {
            var body = distant[i]; bool waits = i >= PNFloorHolds.MaxBodies && body.Move != null; SetWaiting(body, waits);
            if (!waits) holds.Hold(body.At.x, body.At.z, body.Velocity.x, body.Velocity.z, PNFloorHolds.BodyRadius, false);
        }
        foreach (int index in holds.Wanted) { asked[index] = now; if (holds.WantsPicture(index)) drawn[index] = now; }
    }
    private void SetWaiting(Body body, bool value)
    {
        if (body.Move == null || body.Move.WaitsForFloor == value) return; body.Move.WaitsForFloor = value;
        if (!value && body.Round == round) Placed += Ensure(body.At + transform.position, body.At + transform.position, holds.Side);   // it goes on: its floor may have gone meanwhile
    }
    private float Nearest(Vector3 at)
    {
        float best = float.MaxValue; foreach (var body in bodies.Values) if (body.Player && body.Holds && body.Round == round) best = Mathf.Min(best, (body.At - at).sqrMagnitude); return best;
    }

    private bool Missing(int index) => !Host.HasFloor(index) || holds.WantsPicture(index) && !Host.HasPicture(index);
    private bool Build(double now, double budgetMs)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp(); float close = 1.5f * holds.Side; int missing = 0; foreach (int index in holds.Wanted) if (Missing(index)) missing++;
        while (missing > 0)
        {
            int next = -1; float best = float.MaxValue; foreach (int index in holds.Wanted) if (holds.Rank(index) < best && Missing(index)) { best = holds.Rank(index); next = index; }
            if (next < 0) break;
            if (holds.WantsPicture(next)) Host.HoldPicture(next); else Host.HoldFloor(next);
            missing--; double limit = jumped ? Math.Max(budgetMs, JumpMilliseconds) : best < close * close ? Math.Max(budgetMs, HurryMilliseconds) : budgetMs;
            if ((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= limit) break;
        }
        if (missing == 0) jumped = false;
        Host.MissingChunks = missing; return missing == 0;
    }

    private void Release(double now)
    {
        int done = 0; var held = Host.HeldChunks;
        for (int k = held.Count - 1; k >= 0 && done < LetGoPerFrame; k--)
        {
            int index = held[k];
            if (!holds.Keeps(index, now) && !(asked.TryGetValue(index, out var last) && now - last < LetGoSeconds)) { Host.DropFloor(index); asked.Remove(index); drawn.Remove(index); LetGo++; done++; }
            else if (Host.HasPicture(index) && !holds.KeepsPicture(index) && !(drawn.TryGetValue(index, out var seen) && now - seen < LetGoSeconds)) { Host.DropPicture(index); drawn.Remove(index); done++; }
        }
    }

    // ---- whoever is about to be somewhere (IPNWorldFloor) ----
    public void Along(Vector3 from, Vector3 to, float radius) => AtOnce += Ensure(from, to, radius);
    public void Around(Vector3 point) => AtOnce += Ensure(point, point, holds.Side);
    private int Ensure(Vector3 from, Vector3 to, float radius)
    {
        if (Host == null || holds == null) return 0;
        var origin = transform.position; way.Clear(); holds.Along(from.x - origin.x, from.z - origin.z, to.x - origin.x, to.z - origin.z, radius, way); if (way.Count == 0) return 0;
        int made = 0; double now = Time.realtimeSinceStartupAsDouble;
        foreach (int index in way) { if (!Host.HasFloor(index)) { Host.HoldFloor(index); made++; } if (!holds.Wants(index)) holds.Touch(index, now); }
        return made;
    }

    // The net, and where everybody is: called right before the physics step of this world.
    public void BeforeStep(IReadOnlyList<EveEntityLoader> members, float delta)
    {
        if (Host == null || holds == null) return;
        round++; var origin = transform.position; bool authority = world == null || world.Session.HasAuthority; long? local = world?.Session.LocalOwnerId;
        for (int i = 0; i < members.Count; i++)
        {
            var loader = members[i]; if (loader == null) continue;
            long generation = loader.LoadContext != null ? loader.LoadContext.Generation : 0; bool fresh = !bodies.TryGetValue(loader, out var body) || body.Generation != generation;
            if (fresh)
            {
                body = new Body { Move = loader.GetComponent<PNMove>(), Physics = loader.GetComponent<Rigidbody>(), Generation = generation, Player = PNEntityRoles.IsPlayer(loader) }; bodies[loader] = body;
                if (body.Player && !authority) { var identity = loader.GetComponent<EveEntityIdentity>(); body.Player = identity != null && local.HasValue && identity.OwnerId == local.Value; }
            }
            body.Round = round; if (body.Physics == null) { body.Holds = false; continue; }
            body.Moves = !body.Physics.isKinematic; body.Holds = body.Player || body.Moves; if (!body.Holds) continue;
            var at = body.Physics.position; var flat = at - origin; bool put = fresh || (flat - body.At).sqrMagnitude > Jump * Jump; body.At = flat; body.Velocity = body.Moves ? body.Physics.linearVelocity : Vector3.zero;
            if (body.Move != null && body.Move.WaitsForFloor) continue;
            if (put) { Placed += Ensure(at, at, holds.Side); continue; }
            if (!body.Moves) continue;
            int made = Ensure(at, at + body.Velocity * delta, FootRadius); if (made == 0) continue;
            Caught += made; LastCaught = loader.name + " at " + flat.ToString("F1") + ", " + body.Velocity.magnitude.ToString("F1") + " m/s";
        }
        if (bodies.Count <= members.Count) return;
        gone.Clear(); foreach (var pair in bodies) if (pair.Value.Round != round) gone.Add(pair.Key); foreach (var loader in gone) { SetWaiting(bodies[loader], false); bodies.Remove(loader); }
    }
}
#endif
