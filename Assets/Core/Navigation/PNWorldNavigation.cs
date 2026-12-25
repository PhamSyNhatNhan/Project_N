#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Pathfinding;
using UnityEngine;

// The navigation of a play: one lease per world, the shared budget of path starts, and who waits. The search itself is PNGridPathSearch on a worker (Docs/WorldNavigationPlan.md, step WN1); the bought package's search is still here
// behind `UsePackage`, only for the checks that compare the two, and goes with step WN3. Callers own world leases and receive copied positions only.
public sealed class PNWorldNavigation : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNWorldNavigation> sessions = new Dictionary<EveSessionContext, PNWorldNavigation>();
    private readonly Dictionary<EveWorldContext, PNWorldNavigationLease> worlds = new Dictionary<EveWorldContext, PNWorldNavigationLease>();
    private readonly EveSessionContext session;
    private GameObject root;
    private readonly PNGridPathWorker worker = new PNGridPathWorker();
    // Which search the worlds loaded from now on use.
    public static bool UsePackage { get; set; } = false;
    // What navigation costs the main thread: asking, handing over the answers. (The search itself is on a worker.)
    internal static readonly Unity.Profiling.ProfilerMarker Cost = new Unity.Profiling.ProfilerMarker(Unity.Profiling.ProfilerCategory.Scripts, "Project N Navigation");
    internal AstarPath Astar { get; private set; }
    private bool disposed;
    private int startsFrame = -1, starts;
    private List<EveEntityLoadContext> probeWaiters;
    private List<PNEnemyNavigationRequest> movementWaiters;
    private Dictionary<EveEntityLoadContext, int> probeLastSeen;
    // Worlds that have their cells ready for path searches.
    public int GraphCount => worlds.Values.Count(x => x.HasCells);
    public int PendingRequests => worlds.Values.Sum(x => x.Pending);
    public int PathStartsPerFrame { get; set; } = 4;
    private PNWorldNavigation(EveSessionContext owner)
    {
        session = owner;
        root = new GameObject("Project N Navigation"); root.AddComponent<PNRoomResource>();
        try
        {
            root.AddComponent<PNNavigationPump>().Owner = this; UnityEngine.Object.DontDestroyOnLoad(root);
            session.RegisterCleanup(Dispose, afterEntities: true);
        }
        catch { UnityEngine.Object.DestroyImmediate(root); throw; }
    }
    private void NeedPackage()
    {
        if (Astar != null) return;
        if (AstarPath.Version.ToString() != "5.3.3") throw new InvalidOperationException("Navigation requires the installed A*5.3.3 backend.");
        if (AstarPath.active != null) throw new InvalidOperationException("Another AstarPath already owns this process.");
        var host = new GameObject("Package"); host.SetActive(false); host.transform.SetParent(root.transform, false);
        Astar = host.AddComponent<AstarPath>(); Astar.scanOnStartup = false;
        Astar.threadCount = ThreadCount.One; Astar.logPathResults = PathLog.None; host.SetActive(true);
    }
    // Hands over the answers that are ready. Once per frame; a check may call it to have them now.
    internal void Pump()
    {
        using var cost = Cost.Auto();
        while (!disposed && worker.TryCollect(out var job))
        {
            if (!(job is PNNavigationTicket ticket) || ticket.Dropped) continue;
            try { ticket.Lease.Deliver(ticket); } catch (Exception e) { Debug.LogException(e); }
        }
    }
    internal void Search(PNGridPathJob job) => worker.Submit(job);
    // Changes of cells are in the next search at once; only the package has work waiting. For checks.
    public void FlushChanges() { if (Astar != null) Astar.FlushWorkItems(); }
    public static PNWorldNavigation ForSession(EveSessionContext owner)
    {
        if (owner == null || !owner.IsActive || !owner.HasAuthority) throw new InvalidOperationException("Navigation requires an active authoritative play.");
        if (!sessions.TryGetValue(owner, out var value)) { value = new PNWorldNavigation(owner); sessions.Add(owner, value); }
        return value;
    }
    public static PNWorldNavigationLease Find(EveWorldContext world)
        => world != null && sessions.TryGetValue(world.Session, out var owner) && owner.worlds.TryGetValue(world, out var lease) && lease.IsCurrent ? lease : null;
    // A world built from cell data declares its navigation in the build context (Docs/SandboxPlan.md G2); a world without a declaration has none. (G14: the baked Recast cache declared in a scene is gone.)
    public static void Prepare(PNWorldBuildContext build)
    {
        if (build.Navigation == null) return;
        if (build.World.Session.HasAuthority) ForSession(build.World.Session).LoadGrid(build.World, build.Navigation);
    }
    // Loads the navigation of a world from the cells of its navigation source, never from a physics scan. First release limit: a flat floor.
    public PNWorldNavigationLease LoadGrid(EveWorldContext world, IPNNavigationSource source)
    {
        if (disposed || !session.IsActive || !ReferenceEquals(world?.Session, session) || world.State != EveWorldState.Loading || worlds.ContainsKey(world))
            throw new InvalidOperationException("Load navigation once during world preparation.");
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (!source.IsFlat) throw new NotSupportedException("Grid navigation supports a flat floor only; heights are not wired yet.");
        if (source.Width < 1 || source.Depth < 1 || source.CellSize <= 0) throw new ArgumentException("A grid navigation source needs a size.", nameof(source));
        if (UsePackage && GraphCount >= 32) throw new InvalidOperationException("A*5.3.3 GraphMask capacity exceeded (32 graphs).");
        var lease = new PNWorldNavigationLease(this, world, source);
        worlds.Add(world, lease); world.RegisterCleanup(lease.Dispose);
        try
        {
            if (!UsePackage) { lease.ReadCells(); lease.Publish(); return lease; }
            NeedPackage();
            var graph = (GridGraph)Astar.data.AddGraph(typeof(GridGraph)); lease.Graphs.Add(graph);
            if (graph.graphIndex >= 32) throw new InvalidOperationException("Grid graph index is not representable in a mask.");
            graph.collision.collisionCheck = false; graph.collision.heightCheck = false;
            graph.SetDimensions(source.Width, source.Depth, source.CellSize);
            graph.center = new Vector3(source.OriginX + source.Width * source.CellSize * .5f, 0, source.OriginZ + source.Depth * source.CellSize * .5f);
            graph.neighbours = NumNeighbours.Eight; graph.cutCorners = false;
            Astar.Scan(graph);
            if (graph.width != source.Width || graph.depth != source.Depth) throw new InvalidOperationException("The grid graph came out " + graph.width + "x" + graph.depth + " for a " + source.Width + "x" + source.Depth + " source (size limit?).");
            Astar.AddWorkItem(ctx =>
            {
                for (int z = 0; z < source.Depth; z++) for (int x = 0; x < source.Width; x++) { var node = graph.GetNode(x, z); node.Tag = (uint)source.Tag(x, z); if (source.BlocksFor(x, z, uint.MaxValue)) node.Walkable = false; }
                graph.RecalculateAllConnections();
            });
            Astar.FlushWorkItems();
            // One cell looked at again, with nothing changed: the first real change of a cell then takes no longer than the next ones (it took 14 ms of a frame; Docs/PlaceablePagesPlan.md 17).
            Astar.AddWorkItem(ctx => PNWorldNavigationLease.Refresh(graph, source, PNGridRegion.Cell(0, 0))); Astar.FlushWorkItems();
            lease.Publish(); return lease;
        }
        catch { lease.Retire(); throw; }
    }
    private static bool IsWaiting(PNEnemyNavigationRequest request)
        => request != null && !request.IsTerminal && request.NeedsPath && request.Queued && request.Owner != null &&
            ReferenceEquals(request.Owner.NavigationRequest, request) && request.Owner.isActiveAndEnabled && request.Owner.IsReady &&
            request.Owner.CanMove && request.Owner.CanWriteMotion && !request.Owner.HasActiveMotion && request.Owner.NavigationSuspensions == 0 &&
            request.Owner.MovementTimeScale > 0 && PNWorldGameplay.CanExecute(request.Owner) &&
            (request.OwnerIsCurrent == null || request.OwnerIsCurrent());
    internal bool MayStart(PNEnemyNavigationRequest request) => !disposed && session.IsActive && IsWaiting(request);
    internal bool TakeStartBudget(PNEnemyNavigationRequest request)
    {
        if (!MayStart(request)) return false;
        if (PathStartsPerFrame <= 0) throw new InvalidOperationException("Path start budget must be positive.");
        if (startsFrame != Time.frameCount) { startsFrame = Time.frameCount; starts = 0; }
        movementWaiters ??= new List<PNEnemyNavigationRequest>();
        for (int i = movementWaiters.Count - 1; i >= 0; i--) if (!IsWaiting(movementWaiters[i])) movementWaiters.RemoveAt(i);
        if (!movementWaiters.Contains(request)) movementWaiters.Add(request);
        PruneProbeWaiters();
        if (probeWaiters?.Count > 0 && starts >= PathStartsPerFrame - 1) return false;
        if (starts >= PathStartsPerFrame || !ReferenceEquals(movementWaiters[0], request)) return false;
        movementWaiters.RemoveAt(0); starts++; return true;
    }
    private void PruneProbeWaiters()
    {
        if (probeWaiters == null) return;
        for (int i = probeWaiters.Count - 1; i >= 0; i--)
        { var actor = probeWaiters[i]; if (!actor.CanUse || Time.frameCount - probeLastSeen[actor] > 2) { probeWaiters.RemoveAt(i); probeLastSeen.Remove(actor); } }
    }
    internal bool TakeProbeBudget(EveEntityLoadContext actor)
    {
        if (disposed || !session.IsActive || !actor.CanExecute || !ReferenceEquals(actor.Session, session)) return false;
        if (PathStartsPerFrame <= 0) throw new InvalidOperationException("Path start budget must be positive.");
        if (startsFrame != Time.frameCount) { startsFrame = Time.frameCount; starts = 0; }
        probeWaiters ??= new List<EveEntityLoadContext>(); probeLastSeen ??= new Dictionary<EveEntityLoadContext, int>();
        PruneProbeWaiters();
        if (!probeLastSeen.ContainsKey(actor)) probeWaiters.Add(actor);
        probeLastSeen[actor] = Time.frameCount;
        if (!ReferenceEquals(probeWaiters[0], actor) || starts >= PathStartsPerFrame) return false;
        probeWaiters.RemoveAt(0); probeLastSeen.Remove(actor); starts++; return true;
    }
    internal void Removed(PNWorldNavigationLease lease)
    {
        worlds.Remove(lease.World);
        movementWaiters?.RemoveAll(request => !IsWaiting(request));
        PruneProbeWaiters();
    }
    public void Dispose()
    {
        if (disposed) return;
        var failures = new List<Exception>();
        foreach (var lease in worlds.Values.ToArray()) try { lease.Dispose(); } catch (Exception e) { failures.Add(e); }
        if (failures.Count > 0) throw new AggregateException("Navigation cleanup remains owned.", failures);
        worker.Stop(); if (root != null) UnityEngine.Object.DestroyImmediate(root);
        disposed = true; sessions.Remove(session); root = null; Astar = null;
        movementWaiters?.Clear(); probeWaiters?.Clear(); probeLastSeen?.Clear();
    }
}

// One path question of a lease, from the asking to the answer (it may be searched again: with a wider window, or because cells changed meanwhile).
internal sealed class PNNavigationTicket : PNGridPathJob
{
    public PNWorldNavigationLease Lease;
    public Vector3 Start, Goal;
    public float Tolerance, Radius, Margin;
    public uint Mask;
    public bool OnlyReach, Nearest, StayNear, Wide;
    public int Serial, Again;
    public Action<PNNavigationAnswer> Done;
}

// What came of a path question.
internal struct PNNavigationAnswer
{
    // Why there is no answer at all (null: there is one).
    public string Error;
    // Null when only asked whether the goal can be reached.
    public Vector3[] Route;
    // The route only leads part of the way (a goal beyond every window): the body asks again near its end.
    public bool Staged;
    // The goal cannot be reached: the route leads to the place nearest to it that can. `GoalStands`: a body could stand at the goal, there is only no way. `Final`: no wider look is left to take.
    public bool Short, GoalStands, Final;
    // The world's change number the answer belongs to.
    public int Serial;
}

public sealed class PNWorldNavigationLease : IDisposable
{
    private readonly PNWorldNavigation owner;
    private bool published, retiring, disposed;
    internal readonly List<NavGraph> Graphs = new List<NavGraph>();
    internal int Pending;
    private PNGridPathTables tables;
    private readonly List<PNNavigationTicket> tickets = new List<PNNavigationTicket>();
    internal bool HasCells => !disposed && (tables != null || Graphs.Count > 0);
    private HashSet<EveEntityLoadContext> probeActors;
    public EveWorldContext World { get; }
    public Guid Generation { get; } = Guid.NewGuid();
    public bool IsCurrent => published && !retiring && !disposed && World.Session.IsActive &&
        (World.State == EveWorldState.Loading || World.State == EveWorldState.Ready || World.State == EveWorldState.Paused);
    // A lease over a grid built from a navigation source; its paths are refined (corner margin) before the enemy follows them.
    internal PNWorldNavigationLease(PNWorldNavigation owner, EveWorldContext world, IPNNavigationSource source)
    { this.owner = owner; World = world; Source = source; }
    public IPNNavigationSource Source { get; }

    // ---- the game's own search (Docs/WorldNavigationPlan.md 3) ----
    // The cells of a world that is searched whole are read now, under the cover; of a bigger one the first chunk, so the first search of the play is not also the first run of the code.
    internal void ReadCells()
    {
        tables = new PNGridPathTables(Source);
        bool whole = Source.Width <= PNGridPathPlan.Near && Source.Depth <= PNGridPathPlan.Near;
        var window = tables.Take(whole ? new PNGridRegion(0, 0, Source.Width - 1, Source.Depth - 1) : new PNGridRegion(0, 0, PNGridPathTables.Size - 1, PNGridPathTables.Size - 1));
        float x = Source.OriginX, z = Source.OriginZ, far = Source.CellSize * (PNGridPathTables.Size - 2);
        PNGridWay.Turns(tables, new PNGridPoint(x, z), new PNGridPoint(x + Source.CellSize, z), new PNGridPoint(x + far, z + far), .2f, Source.GroundMask);
        PNGridWay.Straight(tables, new PNGridPoint(x + .5f * Source.CellSize, z + .5f * Source.CellSize), new PNGridPoint(x + far, z + far), .2f, 1, Source.GroundMask);
        owner.Search(new PNGridPathJob { Query = new PNGridPathQuery { Window = window, StartX = x, StartZ = z, GoalX = x + far, GoalZ = z + far, Tolerance = far, Mask = uint.MaxValue } });
    }
    private int CellX(float x) => Mathf.Clamp(Mathf.FloorToInt((x - Source.OriginX) / Source.CellSize), 0, Source.Width - 1);
    private int CellZ(float z) => Mathf.Clamp(Mathf.FloorToInt((z - Source.OriginZ) / Source.CellSize), 0, Source.Depth - 1);
    private void Ask(PNNavigationTicket ticket)
    {
        ticket.Lease = this; tickets.Add(ticket); Pending++;
        try { Send(ticket); } catch { tickets.Remove(ticket); Pending--; throw; }
    }
    private void Send(PNNavigationTicket ticket)
    {
        var region = PNGridPathPlan.Window(Source.Width, Source.Depth, CellX(ticket.Start.x), CellZ(ticket.Start.z), CellX(ticket.Goal.x), CellZ(ticket.Goal.z), ticket.Wide, out bool stage, out ticket.Wide);
        ticket.Serial = ChangeSerial; ticket.Result = null; ticket.Error = null; if (!ticket.OnlyReach) SearchedRoutes++;
        ticket.Query = new PNGridPathQuery
        {
            Window = tables.Take(region), StartX = ticket.Start.x, StartZ = ticket.Start.z, GoalX = ticket.Goal.x, GoalZ = ticket.Goal.z, Mask = ticket.Mask, Tolerance = ticket.Tolerance,
            Radius = ticket.Radius, Margin = ticket.Margin, OnlyReach = ticket.OnlyReach, Nearest = ticket.Nearest, Stage = stage
        };
        owner.Search(ticket);
    }
    internal void Deliver(PNNavigationTicket ticket)
    {
        if (!IsCurrent) { Finish(ticket, "World navigation retired."); return; }
        if (ticket.Error != null) { Debug.LogException(ticket.Error); Finish(ticket, "The path search failed: " + ticket.Error.Message); return; }
        var result = ticket.Result; Vector3[] route = null;
        if (result.Points != null) { route = new Vector3[result.Points.Length]; for (int i = 0; i < route.Length; i++) route[i] = new Vector3(result.Points[i].X, 0, result.Points[i].Z); }
        // Cells changed while it was searched: an answer they concern is asked again, but not for ever (a world that is being dug all the time still gets routes; the body looks again anyway).
        int serial = ticket.Serial;
        if (serial != ChangeSerial && ticket.Again < 3 && (route == null || ChangedNear(ref serial, ticket.Start, route, 0, ticket.Radius + ticket.Margin, 0))) { ticket.Again++; Send(ticket); return; }
        bool wider = !result.Found && result.Cut && !ticket.Wide;
        if (wider && !ticket.StayNear) { ticket.Wide = true; Send(ticket); return; }
        if (!result.Found && !result.Short) { Finish(ticket, "No complete path reaching the requested endpoints in this world."); return; }
        Finish(ticket, null, new PNNavigationAnswer { Route = route, Staged = result.Staged, Short = result.Short, Final = !wider, Serial = ticket.Serial,
            GoalStands = result.Short && TryProject(ticket.Goal, ticket.Tolerance, out _, ticket.Mask, ticket.Radius) });
    }
    private void Finish(PNNavigationTicket ticket, string error, PNNavigationAnswer answer = default)
    { tickets.Remove(ticket); ticket.Dropped = true; answer.Error = error; try { ticket.Done(answer); } finally { Pending--; } }

    // A body within its tolerance of `corner`: may it turn towards `next` now, or does it have to go nearer first (a narrow gap)?
    internal bool Turns(Vector3 body, Vector3 corner, Vector3 next, float radius, Component mover)
    {
        if (tables == null) return true;
        using (PNWorldNavigation.Cost.Auto())
            return PNGridWay.Turns(tables, new PNGridPoint(body.x, body.z), new PNGridPoint(corner.x, corner.z), new PNGridPoint(next.x, next.z), radius, MaskOf(mover) ?? Source.GroundMask);
    }
    // Can a body here go straight to a place that is not near a wall? Then nothing has to be searched.
    private bool Straight(Vector3 start, Vector3 goal, float radius, uint mask)
        => PNGridWay.Straight(tables, new PNGridPoint(start.x, start.z), new PNGridPoint(goal.x, goal.z), radius, PNGridPathPlan.BodyCells(radius, Source.CellSize), mask);
    // A goal that could not be reached moved: is it plain to see that it can be now? (It lies in the open, or it left the water.) Cheap; anything else has to be searched.
    internal bool Opened(Vector3 body, Vector3 goal, float tolerance, bool stood, float radius, uint? mask)
    {
        if (tables == null) return false; uint on = mask ?? Source.GroundMask;
        using (PNWorldNavigation.Cost.Auto()) return !stood && TryProject(goal, tolerance, out _, on, radius) || Straight(body, goal, radius, on);
    }
    // Is there no wall between two places (water is none)?
    internal bool Open(Vector3 a, Vector3 b) => tables != null && PNGridWay.Open(tables, new PNGridPoint(a.x, a.z), new PNGridPoint(b.x, b.z));
    // Routes that needed no search, and routes that were searched for (a wider second look counts again): for checks.
    internal int StraightRoutes { get; private set; }
    internal int SearchedRoutes { get; private set; }

    // ---- cell changes (step G3) ----
    // A grid lease follows its world's cells: after the edit gateway changed some, the world calls ApplyGridChanges with the regions that changed. The tables of those cells are
    // dropped, so the next search reads them again and one that is running keeps what it was given. The lease keeps the most recent
    // regions with a serial number: a body that follows a route asks `ChangedNear` whether something changed since the serial it last looked at (routes cross a changed region, or the body is
    // near enough that a removed wall could now give a shorter way).
    private const int ChangeHistory = 32;
    private readonly PNGridRegion[] changeRegions = new PNGridRegion[ChangeHistory];
    public int ChangeSerial { get; private set; }
    public event Action<PNGridRegion> Changed;
    public int GridUpdates { get; private set; }
    public void ApplyGridChanges(IReadOnlyList<PNGridRegion> regions)
    {
        if (Source == null) throw new InvalidOperationException("Only a grid lease follows cell changes.");
        if (regions == null) throw new ArgumentNullException(nameof(regions));
        if (!IsCurrent || regions.Count == 0) return;
        var source = Source; var copy = new List<PNGridRegion>(regions.Count);
        foreach (var region in regions)
        {
            var grown = region.Clip(source.Width, source.Depth);
            if (!grown.IsValid) continue;
            copy.Add(grown); changeRegions[++ChangeSerial % ChangeHistory] = grown;
        }
        if (copy.Count == 0) return;
        if (tables != null) foreach (var grown in copy) tables.Forget(grown);
        else
        {
            var graph = (GridGraph)Graphs[0];
            owner.Astar.AddWorkItem(ctx => { foreach (var grown in copy) Refresh(graph, source, grown); });
        }
        GridUpdates++;
        if (Changed != null) foreach (var grown in copy) Changed(grown);
    }
    // Inside an A* work item: the cells of a region read again, then their connections.
    internal static void Refresh(GridGraph graph, IPNNavigationSource source, PNGridRegion grown)
    {
        for (int z = grown.Z0; z <= grown.Z1; z++) for (int x = grown.X0; x <= grown.X1; x++)
        { var node = graph.GetNode(x, z); bool walkable = !source.BlocksFor(x, z, uint.MaxValue); node.Tag = (uint)source.Tag(x, z); node.WalkableErosion = walkable; node.Walkable = walkable; }
        graph.RecalculateConnectionsInRegion(new Pathfinding.IntRect(grown.X0, grown.Z0, grown.X1, grown.Z1).Expand(1));
    }
    // True when a region changed after `serial` that a body at `position` (metres) following `route` from `corner` on should care about: the route passes within `margin` metres of it, or the
    // body itself is within `reach` metres of it. If more changes happened than the lease remembers, the answer is yes. `serial` is updated to the current one.
    internal bool ChangedNear(ref int serial, Vector3 position, Vector3[] route, int corner, float margin, float reach)
    {
        if (Source == null || serial == ChangeSerial) return false;
        bool missed = ChangeSerial - serial > ChangeHistory, hit = missed;
        for (int s = serial + 1; s <= ChangeSerial && !hit; s++)
        {
            var region = changeRegions[s % ChangeHistory]; float cell = Source.CellSize;
            float x0 = Source.OriginX + region.X0 * cell, x1 = Source.OriginX + (region.X1 + 1) * cell, z0 = Source.OriginZ + region.Z0 * cell, z1 = Source.OriginZ + (region.Z1 + 1) * cell;
            if (DistanceToBox(position.x, position.z, x0, z0, x1, z1) <= reach) { hit = true; break; }
            if (route == null) continue;
            for (int i = Mathf.Max(0, corner - 1); i < route.Length - 1 && !hit; i++)
                if (SegmentNearBox(route[i], route[i + 1], x0 - margin, z0 - margin, x1 + margin, z1 + margin)) hit = true;
        }
        serial = ChangeSerial; return hit;
    }
    private static float DistanceToBox(float px, float pz, float x0, float z0, float x1, float z1)
    {
        float dx = Mathf.Max(Mathf.Max(x0 - px, 0), px - x1), dz = Mathf.Max(Mathf.Max(z0 - pz, 0), pz - z1);
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
    // Segment against a box in the plane (slab test).
    private static bool SegmentNearBox(Vector3 a, Vector3 b, float x0, float z0, float x1, float z1)
    {
        float t0 = 0, t1 = 1, dx = b.x - a.x, dz = b.z - a.z;
        return Clip(-dx, a.x - x0, ref t0, ref t1) && Clip(dx, x1 - a.x, ref t0, ref t1) && Clip(-dz, a.z - z0, ref t0, ref t1) && Clip(dz, z1 - a.z, ref t0, ref t1);
    }
    private static bool Clip(float p, float q, ref float t0, ref float t1)
    {
        if (Mathf.Abs(p) < 1e-9f) return q >= 0;
        float r = q / p;
        if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
        else { if (r < t0) return false; if (r < t1) t1 = r; }
        return true;
    }
    // Pull the raw funnel path off the cell corners: keep every inner waypoint, and every segment, at least a body radius plus the follower's corner tolerance away from blocked cells.
    private Vector3[] Refined(Path path, PNEnemyNavigationRequest movement, uint? mask)
    {
        var raw = path.vectorPath;
        if (Source == null || raw.Count < 2) return raw.ToArray();   // a repath from the body to a goal in sight has only two points, and its one segment can still graze a corner
        float tolerance = movement?.Owner != null ? movement.Owner.CornerToleranceValue : .12f;
        var points = new List<PNGridPoint>(raw.Count);
        foreach (var v in raw) points.Add(new PNGridPoint(v.x, v.z));
        var refined = PNGridPathRefiner.Refine(points, mask.HasValue ? new PNNavigationView(Source, mask.Value) : Source, movement.BodyRadius, movement.BodyRadius + tolerance + .02f);
        var result = new Vector3[refined.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = i == 0 ? raw[0] : i == result.Length - 1 ? raw[raw.Count - 1] : new Vector3(refined[i].X, raw[0].y, refined[i].Z);
        return result;
    }
    internal void Publish() => published = true;
    internal void Retire() { retiring = true; published = false; }
    // The tag mask of the locomotion a body moves with (its PNTraversal, G12b); null when the body has none or the lease is not a grid (a baked mesh has no tags), which means the default walker.
    public uint? MaskOf(Component body) => Source != null && body != null && body.GetComponent<IPNLocomotionSource>() is IPNLocomotionSource source && source.Locomotion != null ? Source.MaskOf(source.Locomotion) : (uint?)null;
    // The nearest place a body can stand at. `radius` (metres): how wide the body is; without it, a body that fits a cell.
    public bool TryProject(Vector3 point, float tolerance, out Vector3 projected, uint? mask = null, float radius = 0)
    {
        PNNavigationSettings.Position(point); PNAgentGeometry.Nonnegative(tolerance, nameof(tolerance)); projected = default;
        if (!IsCurrent || !World.CanExecute) return false;
        if (tables != null)
        {
            if (!tables.Nearest(point.x, point.z, tolerance, mask ?? Source.GroundMask, out _, out _, out var inside, PNGridPathPlan.BodyCells(radius, Source.CellSize))) return false;
            var found = new Vector3(inside.X, 0, inside.Z); if (Vector3.Distance(found, point) > tolerance) return false;
            projected = found; return true;
        }
        var constraint = NNConstraint.Walkable; constraint.graphMask = GraphMask.FromGraph(Graphs[0]);
        if (Source != null) constraint.tags = (int)(mask ?? Source.GroundMask);
        var nearest = owner.Astar.GetNearest(point, constraint);
        if (nearest.node == null || nearest.node.GraphIndex != Graphs[0].graphIndex || Vector3.Distance(nearest.position, point) > tolerance) return false;
        projected = nearest.position; return true;
    }
    // Can a body get from `start` to `goal`? Strictly: a place beside the goal is not an answer, and a goal beyond the widest window (about 150 m) counts as out of reach.
    internal bool StartProbe(EveEntityLoadContext actor, Vector3 start, Vector3 goal, float tolerance, Action<bool> completed, uint? mask = null, float radius = 0)
    {
        using var cost = PNWorldNavigation.Cost.Auto();
        if (!IsCurrent || !World.CanExecute || probeActors?.Contains(actor) == true || !owner.TakeProbeBudget(actor)) return false;
        if (!TryProject(start, StartTolerance(tolerance, radius), out _, mask, radius) || !TryProject(goal, tolerance, out _, mask, radius)) { completed(false); return true; }
        if (tables != null)
        {
            PNGridPathPlan.Window(Source.Width, Source.Depth, CellX(start.x), CellZ(start.z), CellX(goal.x), CellZ(goal.z), false, out bool beyond, out _);
            if (beyond) { completed(false); return true; }
            (probeActors ??= new HashSet<EveEntityLoadContext>()).Add(actor);
            try
            {
                Ask(new PNNavigationTicket { Start = start, Goal = goal, Tolerance = tolerance, Mask = mask ?? Source.GroundMask, Radius = radius, OnlyReach = true,
                    Done = answer => { try { completed(answer.Error == null); } finally { probeActors.Remove(actor); } } });
                return true;
            }
            catch { probeActors.Remove(actor); throw; }
        }
        (probeActors ??= new HashSet<EveEntityLoadContext>()).Add(actor);
        var request = ABPath.Construct(start, goal, path =>
        {
            try { completed(IsCurrent && !path.error && path.CompleteState == PathCompleteState.Complete && path.path != null &&
                path.path.All(n => n.GraphIndex == Graphs[0].graphIndex) && ReachesEndpoints(path, start, goal, tolerance)); }
            finally { Pending--; probeActors.Remove(actor); }
        });
        request.nnConstraint.graphMask = GraphMask.FromGraph(Graphs[0]); if (Source != null) request.enabledTags = (int)(mask ?? Source.GroundMask); Pending++;
        try { AstarPath.StartPath(request); return true; } catch { Pending--; probeActors.Remove(actor); throw; }
    }
    private float StartTolerance(float tolerance, float radius) => PNGridPathPlan.StartTolerance(tolerance, PNGridPathPlan.BodyCells(radius, Source.CellSize), Source.CellSize);
    // `nearest`: a goal that cannot be reached is answered with the way to the place nearest to it, not with an error. `stayNear`: without a second, wider look (a goal that was looked for there a moment ago).
    internal bool Start(PNEnemyNavigationRequest movement, Vector3 start, Vector3 goal, float tolerance, Action<PNNavigationAnswer> completed, uint? mask = null, bool nearest = false, bool stayNear = false)
    {
        using var cost = PNWorldNavigation.Cost.Auto();
        if (!IsCurrent || !World.CanExecute || !owner.MayStart(movement)) return false;
        float radius = movement.BodyRadius; uint on = mask ?? Source.GroundMask;
        // A clear straight way is answered here and now; it does not wait for one of the frame's searches.
        if (tables != null && Straight(start, goal, radius, on))
        { StraightRoutes++; completed(new PNNavigationAnswer { Route = new[] { new Vector3(start.x, 0, start.z), new Vector3(goal.x, 0, goal.z) }, Final = true, Serial = ChangeSerial }); return true; }
        if (!owner.TakeStartBudget(movement)) return false;
        if (tables != null)
        {
            if (!TryProject(start, StartTolerance(tolerance, radius), out _, mask, radius) || !nearest && !TryProject(goal, tolerance, out _, mask, radius))
            { completed(new PNNavigationAnswer { Error = "Start or goal is not a place this body can stand at." }); return true; }
            Ask(new PNNavigationTicket { Start = start, Goal = goal, Tolerance = tolerance, Mask = on, Radius = radius, Margin = radius + movement.Owner.CornerToleranceValue + .02f, Nearest = nearest, StayNear = stayNear, Done = completed });
            return true;
        }
        var seeker = movement.Owner.PackageSeeker(); var constraint = NNConstraint.Walkable; constraint.graphMask = GraphMask.FromGraph(Graphs[0]);
        if (Source != null) { constraint.tags = (int)(mask ?? Source.GroundMask); seeker.traversableTags = constraint.tags; }
        var a = owner.Astar.GetNearest(start, constraint); var b = owner.Astar.GetNearest(goal, constraint);
        if (a.node == null || b.node == null || Vector3.Distance(a.position, start) > tolerance || Vector3.Distance(b.position, goal) > tolerance)
        { completed(new PNNavigationAnswer { Error = "Start or goal is not a place this body can stand at." }); return true; }
        Pending++;
        var request = ABPath.Construct(start, goal, null);
        try
        {
            seeker.StartPath(request, null, GraphMask.FromGraph(Graphs[0]));
            // Direct Path callback also runs when Seeker drops a replaced/destroyed request.
            // Append AFTER Seeker's callback so its Funnel modifier has already run.
            request.callback += path =>
            {
                using var answered = PNWorldNavigation.Cost.Auto();
                try
                {
                    if (!IsCurrent) { completed(new PNNavigationAnswer { Error = "World navigation retired." }); return; }
                    if (path.error || path.CompleteState != PathCompleteState.Complete || path.path == null ||
                        path.path.Any(n => n.GraphIndex != Graphs[0].graphIndex) || path.vectorPath == null || path.vectorPath.Count < 2 ||
                        !ReachesEndpoints(path, start, goal, tolerance))
                    { completed(new PNNavigationAnswer { Error = string.IsNullOrEmpty(path.errorLog) ? "No complete path reaching the requested endpoints in this world." : path.errorLog }); return; }
                    // Copy before the Seeker releases its pooled Path, never retain vectorPath.
                    completed(new PNNavigationAnswer { Route = Refined(path, movement, mask), Final = true, Serial = ChangeSerial });
                }
                finally { Pending--; }
            };
            return true;
        }
        catch { Pending--; throw; }
    }
    // A* may clamp an end node to the start component and still report Complete.
    // A complete path in this contract must reach the requested endpoints as well.
    private static bool ReachesEndpoints(Path path, Vector3 start, Vector3 goal, float tolerance)
        // A raw probe's vectorPath contains triangle centres until Funnel runs.
        // ABPath keeps the actual closest points used for its endpoint nodes.
        => path is ABPath ab && Vector3.Distance(ab.startPoint, start) <= tolerance &&
            Vector3.Distance(ab.endPoint, goal) <= tolerance;
    public void Dispose()
    {
        if (disposed) return; Retire();
        // Nobody has to wait for the worker: it only reads its own tables. Whoever asked is told now that there is no answer.
        foreach (var ticket in tickets.ToArray()) try { Finish(ticket, "World navigation retired."); } catch (Exception e) { Debug.LogException(e); }
        if (Pending != 0) throw new EveWorldCleanupPendingException("Navigation is waiting for path callbacks.");
        foreach (var graph in Graphs.ToArray()) { if (owner.Astar != null) owner.Astar.data.RemoveGraph(graph); Graphs.Remove(graph); }
        disposed = true; tables = null; owner.Removed(this);
    }
}
#endif
