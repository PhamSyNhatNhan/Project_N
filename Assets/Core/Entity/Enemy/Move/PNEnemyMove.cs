using EveEngine;
using UnityEngine;
#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine.SceneManagement;
#endif

// EN: Extension point for this game's 3D enemy movement; AI behavior belongs to each enemy.
// VI: Điểm kế thừa cho di chuyển 3D của kẻ địch; AI do từng loại địch triển khai.
[DisallowMultipleComponent]
public class PNEnemyMove : PNMove
{
#if UNITY_5_3_OR_NEWER
    [SerializeField] private PNNavigationSettings navigation = new PNNavigationSettings();
    private Pathfinding.Seeker seeker;
    private IPNLocomotionSource locomotion;
    private int seenLocomotion;
    private Guid generation;
    private long nextRequest;
    private PNEnemyNavigationRequest current;
    private PNWorldNavigationLease navigationWorld;
    private int seenChange;
    // Metres around the body inside which a changed cell makes the route worth recomputing.
    private const float ChangeReach = 16f;
    // How far before the end of a route that ends on the way the next one is asked for.
    private const float StageLead = 4f;
    private bool workerPending;
    // EN: What the last search said about a goal there is no way to (Docs/WorldNavigationPlan.md 4.2). Kept by the body, not by the request: a behavior that drops its walk for an attack and asks for the same goal again
    //     must not start the search anew. Forgotten when the body, its locomotion or its world is another.
    // VI: Lần tìm gần nhất nói gì về một đích không có lối tới. Con quái giữ, không phải yêu cầu: bỏ đi để đánh rồi hỏi lại cùng đích thì không tìm lại từ đầu.
    private sealed class ClosedGoal
    {
        public Vector3 Goal, Place;
        // A body could stand at the goal, there is only no way to it (behind walls); if not (on the water), it is asked at once when it can.
        public bool GoalStands;
        // Something changed near the body or its route: worth asking now. Somewhere else: after the pause.
        public bool ChangedHere, ChangedElsewhere;
        // When it was asked, and when it was asked in the widest window (Time.fixedTime).
        public float Asked, AskedWide, BodyRadius;
    }
    private ClosedGoal closed;
    // Seconds until a goal without a way is looked for in the widest window again (about ten times the work of the near one).
    private const float WidePause = 10f;
    // A new walk to a goal farther than this from the one it remembers is about something else (another target): asked at once.
    private const float OtherGoal = 4f;
    // Another body stands where this one wants to wait: this near to the place it waits where it is.
    private const float CrowdReach = 2f;
    // The width of a body that has no capsule.
    private const float DefaultRadius = .2f;
    private readonly HashSet<Guid> suspensions = new HashSet<Guid>();
    private RaycastHit[] obstacles = new RaycastHit[32];
    private List<PNEnemyLookIntent> looks;
    private long nextLook;
    public Vector2 LookDirection { get; private set; } = Vector2.right;
    public PNEnemyNavigationRequest NavigationRequest => current;
    // The distance at which this body counts a waypoint as reached; a grid path keeps its corners at least this much beyond the body radius away from walls.
    internal float CornerToleranceValue => navigation.CornerTolerance;
    public int NavigationSuspensions => suspensions.Count;
    public bool HasPendingNavigationPath => workerPending;
    public bool NavigationReady => PNWorldNavigation.Find(GetComponent<EveEntityIdentity>()?.World) != null;
    public void ConfigureNavigation(PNNavigationSettings value)
    {
        if (loadContext != null) throw new InvalidOperationException("Configure navigation before loading.");
        value?.Validate(); navigation = value?.Copy() ?? throw new ArgumentNullException(nameof(value));
    }
    public override void Load(EveEntityLoadContext context)
    {
        navigation.Validate(); generation = Guid.NewGuid(); base.Load(context); base.CanJump = false;
        locomotion = GetComponent<IPNLocomotionSource>(); seenLocomotion = locomotion != null ? locomotion.LocomotionRevision : 0;
        PoseRelocated += Teleported;
    }
    // The two components the package's search needs on the body; only a world that uses it asks for them (goes with the package, WN3).
    internal Pathfinding.Seeker PackageSeeker()
    {
        if (seeker != null) return seeker;
        seeker = GetComponent<Pathfinding.Seeker>(); if (seeker == null) seeker = gameObject.AddComponent<Pathfinding.Seeker>();
        if (GetComponent<Pathfinding.FunnelModifier>() == null) gameObject.AddComponent<Pathfinding.FunnelModifier>();
        return seeker;
    }
    public PNEnemyNavigationRequest GoTo(Vector3 goal, float stopDistance, Func<bool> ownerIsCurrent = null)
        => GoToCore(goal, stopDistance, null, ownerIsCurrent);
    public PNEnemyNavigationRequest GoTo(Vector3 goal, PNLocomotionOptions options, Func<bool> ownerIsCurrent = null)
    { if (options == null) throw new ArgumentNullException(nameof(options)); return GoToCore(goal, options.StopDistance, options, ownerIsCurrent); }
    private PNEnemyNavigationRequest GoToCore(Vector3 goal, float stopDistance, PNLocomotionOptions options, Func<bool> ownerIsCurrent)
    {
        PNNavigationSettings.Position(goal);
        PNAgentGeometry.Nonnegative(stopDistance, nameof(stopDistance));
        if (!IsReady || !isActiveAndEnabled || !loadContext.CanExecute || !loadContext.Session.HasAuthority || NetworkRole != PNMoveNetworkRole.Local)
            throw new InvalidOperationException("Navigation requires a Ready authoritative enemy.");
        var world = PNWorldNavigation.Find(GetComponent<EveEntityIdentity>()?.World);
        if (world == null) throw new InvalidOperationException("This world has no navigation.");
        float width = BodyRadius();
        if (PNGridPathPlan.BodyCells(width, world.Source.CellSize) > PNGridPathPlan.WidestBody)
            throw new InvalidOperationException("The enemy's body is wider than the navigation supports (" + PNGridPathPlan.WidestBody * .5f * world.Source.CellSize + " m of radius).");
        if (ownerIsCurrent != null && !ownerIsCurrent()) throw new InvalidOperationException("Stale navigation owner.");
        var previous = current;
        var request = new PNEnemyNavigationRequest(this, checked(++nextRequest), generation, goal, stopDistance, options, ownerIsCurrent, width);
        request.FollowHeading = LastMoveDirection;
        current = request; if (!ReferenceEquals(navigationWorld, world)) { seenChange = world.ChangeSerial; closed = null; } navigationWorld = world; if (closed != null && (closed.BodyRadius != width || PlanarDistance(goal, closed.Goal) > OtherGoal)) closed = null; request.PreviousBody = Body.position; request.RepathElapsed = navigation.RepathInterval;
        previous?.Finish(PNEnemyNavigationStatus.Cancelled, PNEnemyNavigationEndReason.Replaced); return request;
    }
    // Half the width of the body as it is now.
    private float BodyRadius()
    {
        var capsule = GetComponent<CapsuleCollider>(); if (capsule == null) return DefaultRadius;
        return capsule.direction == 1 ? PNAgentGeometry.FootprintRadius(capsule) : Mathf.Max(capsule.bounds.extents.x, capsule.bounds.extents.z);
    }
    public bool UpdateGoal(PNEnemyNavigationRequest request, Vector3 goal)
    {
        PNNavigationSettings.Position(goal); if (!Owns(request)) return false;
        // Compare to the path's sampled goal, not last frame's goal: small continuous
        // target updates must accumulate until they cross the repath threshold.
        if (Moved(goal, request.SubmittedGoal)) request.NeedsPath = true;
        request.Goal = goal; return true;
    }
    public bool CancelNavigation(PNEnemyNavigationRequest request, PNEnemyNavigationEndReason reason = PNEnemyNavigationEndReason.OwnerCancelled)
    {
        if (request == null || !ReferenceEquals(request, current) || request.LoadGeneration != generation || request.IsTerminal) return false;
        current = null; SetMoveDirection(Vector2.zero); request.Finish(PNEnemyNavigationStatus.Cancelled, reason); return true;
    }
    public IDisposable SuspendNavigation()
    {
        var token = Guid.NewGuid(); suspensions.Add(token); SetMoveDirection(Vector2.zero);
        if (CanWriteMotion && !HasActiveMotion && Mode == EveMoveMode.None) base.ApplyVelocity(Vector2.zero);
        return new NavigationSuspension(this, token, generation);
    }
    private sealed class NavigationSuspension : IDisposable
    {
        private PNEnemyMove owner; private readonly Guid token, generation;
        public NavigationSuspension(PNEnemyMove owner, Guid token, Guid generation) { this.owner = owner; this.token = token; this.generation = generation; }
        public void Dispose()
        {
            var value = owner; owner = null;
            if (value == null || value.generation != generation || !value.suspensions.Remove(token)) return;
            if (value.suspensions.Count == 0) value.Relocated();
        }
    }
    private bool Owns(PNEnemyNavigationRequest request) => request != null && ReferenceEquals(request, current) &&
        request.LoadGeneration == generation && !request.IsTerminal && (request.OwnerIsCurrent == null || request.OwnerIsCurrent());
    public override bool TryJump() => false;
    public override bool TryFaceSkill(Vector2 direction)
    { bool applied = base.TryFaceSkill(direction); if (applied && direction.sqrMagnitude > 0) LookDirection = direction.normalized; return applied; }
    public override void FaceDirection(Vector2 direction)
    { base.FaceDirection(direction); if (CanFlip && direction.sqrMagnitude > 0) LookDirection = direction.normalized; }
    public PNEnemyLookIntent LookAt(Vector3 point, PNEnemyLookPriority priority = PNEnemyLookPriority.Task, Func<bool> ownerIsCurrent = null)
    {
        PNNavigationSettings.Position(point);
        if (!Enum.IsDefined(typeof(PNEnemyLookPriority), priority)) throw new ArgumentOutOfRangeException(nameof(priority));
        if (loadContext == null || !loadContext.CanExecute || !loadContext.Session.HasAuthority || !isActiveAndEnabled ||
            !IsReady || (ownerIsCurrent != null && !ownerIsCurrent())) throw new InvalidOperationException("Look requires an active authoritative owner.");
        var intent = new PNEnemyLookIntent(this, generation, checked(++nextLook), point, priority, ownerIsCurrent);
        (looks ??= new List<PNEnemyLookIntent>()).Add(intent); return intent;
    }
    internal bool UpdateLook(PNEnemyLookIntent intent, Vector3 point)
    {
        if (intent.Generation != generation || looks == null || !looks.Contains(intent) ||
            (intent.IsCurrent != null && !intent.IsCurrent()) || loadContext?.CanExecute != true) return false;
        intent.Point = point; return true;
    }
    internal void ReleaseLook(PNEnemyLookIntent intent) { looks?.Remove(intent); }
    private void ApplyLook()
    {
        if (loadContext?.CanExecute != true || !CanWriteMotion) return;
        if (looks == null || looks.Count == 0) { if (MoveDirection.sqrMagnitude > 0) LookDirection = MoveDirection.normalized; return; }
        PNEnemyLookIntent best = null;
        for (int i = looks.Count - 1; i >= 0; i--)
        {
            var item = looks[i];
            if (item.Generation != generation || (item.IsCurrent != null && !item.IsCurrent())) { looks.RemoveAt(i); continue; }
            if (best == null || item.Priority > best.Priority || item.Priority == best.Priority && item.Sequence > best.Sequence) best = item;
        }
        if (best == null) { if (MoveDirection.sqrMagnitude > 0) LookDirection = MoveDirection.normalized; return; }
        var direction = PNAgentGeometry.Planar(best.Point - Body.position);
        if (direction.sqrMagnitude < .000001f) return;
        if (best.Priority == PNEnemyLookPriority.Skill)
        { if (TryFaceSkill(direction)) LookDirection = direction.normalized; }
        else if (CanFlip) { FaceDirection(direction); LookDirection = direction.normalized; }
    }
    private void Teleported() { closed = null; Relocated(); }
    private void Relocated()
    {
        if (current == null || current.IsTerminal) return;
        current.Route = null; current.NeedsPath = true; current.RouteGeneration = Guid.NewGuid();
        current.FollowSpeed = current.ExpectedProgress = 0; current.FollowHeading = LastMoveDirection;
        current.ProgressElapsed = current.ProgressDistance = 0; current.PreviousBody = Body != null ? Body.position : transform.position;
    }
    protected override void FixedUpdate() { FollowPath(); base.FixedUpdate(); ApplyLook(); }
    private void FollowPath()
    {
        var request = current; if (request == null || request.IsTerminal) return;
        var world = GetComponent<EveEntityIdentity>()?.World;
        if (!Owns(request) || navigationWorld == null || !navigationWorld.IsCurrent || !ReferenceEquals(world, navigationWorld.World))
        { CancelCurrent(PNEnemyNavigationEndReason.WorldChanged); return; }
        if (loadContext == null || !loadContext.CanUse || !loadContext.Session.HasAuthority || !isActiveAndEnabled) { CancelCurrent(PNEnemyNavigationEndReason.Unloaded); return; }
        var stat = GetComponent<PNStat>();
        if (stat != null && stat.IsDead) { CancelCurrent(PNEnemyNavigationEndReason.Died); return; }
        if (!IsReady || !CanMove || !CanWriteMotion || HasActiveMotion || suspensions.Count != 0 || Mode != EveMoveMode.None || CurrentMoveSpeed <= 0)
        {
            SetMoveDirection(Vector2.zero); request.Status = PNEnemyNavigationStatus.Suspended;
            request.FollowSpeed = request.ExpectedProgress = 0;
            request.PreviousBody = Body.position; request.ProgressElapsed = request.ProgressDistance = 0; return;
        }
        if (request.Status == PNEnemyNavigationStatus.Suspended) Relocated();
        float delta = Time.fixedDeltaTime * MovementTimeScale; request.RepathElapsed += Time.fixedDeltaTime;
        // A grid world whose cells changed (something placed or broken): look again when the change is on the route or near the body (a removed wall can give a shorter way).
        int seen = seenChange;
        if (navigationWorld.ChangedNear(ref seenChange, Body.position, request.Route, request.Corner, request.BodyRadius + navigation.CornerTolerance + .5f, ChangeReach))
        { request.NeedsPath = true; if (closed != null) closed.ChangedHere = true; }
        // Anywhere else it matters only to a body that found no way.
        else if (closed != null && seen != seenChange) { closed.ChangedElsewhere = true; if (request.Short) request.NeedsPath = true; }
        // G12b: the body now moves another way (a pushed locomotion began or ended): the route it follows was found for the old one.
        if (locomotion != null && locomotion.LocomotionRevision != seenLocomotion) { seenLocomotion = locomotion.LocomotionRevision; request.NeedsPath = true; closed = null; }
        if (request.NeedsPath && !workerPending && request.RepathElapsed >= navigation.RepathInterval)
        {
            if (WorthAsking(request, out bool toPlace)) Ask(request, toPlace);
            else { request.Queued = false; request.RepathElapsed = 0; }   // looked at again in a moment
        }
        if (request.IsTerminal) return;
        var position = Body.position; var planarGoal = new Vector2(request.Goal.x - position.x, request.Goal.z - position.z);
        bool close = planarGoal.magnitude <= request.StopDistance + navigation.ArrivalEpsilon;
        if (request.Route != null && request.Corner == request.Route.Length - 1)
        {
            float left = PlanarDistance(position, request.Route[request.Corner]);
            if (request.Short)
            {
                // Near enough to a goal it cannot stand at, with nothing between (a player in shallow water): that is what was asked for.
                if (close && navigationWorld.Open(position, request.Goal)) { SetMoveDirection(Vector2.zero); request.Finish(PNEnemyNavigationStatus.Arrived); return; }
                // As near as it gets: it stands and waits, and does not mind being pushed a little.
                if (close || left <= (request.Status == PNEnemyNavigationStatus.Waiting ? navigation.GoalThreshold : navigation.ArrivalEpsilon))
                {
                    SetMoveDirection(Vector2.zero); request.Status = PNEnemyNavigationStatus.Waiting; request.FollowSpeed = 0;
                    request.PreviousBody = position; request.ProgressElapsed = request.ProgressDistance = request.ExpectedProgress = 0; return;
                }
                request.Status = PNEnemyNavigationStatus.Following;
            }
            // The end of a whole route is an arrival too when the goal itself is no place for this body (a point in a wall, within the tolerance): it would push against the wall for ever.
            else if (!request.NeedsPath && (close || !request.Staged && left <= navigation.ArrivalEpsilon && PlanarDistance(request.Route[request.Corner], request.SubmittedGoal) > navigation.ArrivalEpsilon))
            { SetMoveDirection(Vector2.zero); request.Finish(PNEnemyNavigationStatus.Arrived); return; }
        }
        if (request.Route == null) { SetMoveDirection(Vector2.zero); request.Status = PNEnemyNavigationStatus.PendingPath; return; }
        while (request.Corner < request.Route.Length - 1 && PlanarDistance(position, request.Route[request.Corner]) <= navigation.CornerTolerance &&
            navigationWorld.Turns(position, request.Route[request.Corner], request.Route[request.Corner + 1], request.BodyRadius, this)) request.Corner++;
        var corner = request.Route[request.Corner]; var direction = new Vector2(corner.x - position.x, corner.z - position.z);
        float distance = direction.magnitude;
        // The route only led part of the way (the goal is far away in a big world): look for the next part before this one ends.
        if (request.Staged && request.Corner == request.Route.Length - 1 && distance <= StageLead) request.NeedsPath = true;
        float travel = request.Corner == request.Route.Length - 1 ? Mathf.Min(distance, Mathf.Max(0, planarGoal.magnitude - request.StopDistance)) : distance;
        var unit = distance > .0001f ? direction / distance : Vector2.zero; float step = CurrentMoveSpeed * delta;
        float speed = CurrentMoveSpeed; bool turning = false;
        if (request.Options != null && !request.Options.IsImmediate)
        {
            var options = request.Options;
            float remaining = distance;
            for (int i = request.Corner + 1; i < request.Route.Length; i++) remaining += PlanarDistance(request.Route[i - 1], request.Route[i]);
            if (request.Staged) remaining += PlanarDistance(request.Route[request.Route.Length - 1], request.Goal);
            // a route that ends short of its goal is walked to its end
            if (!request.Short) remaining = Mathf.Max(0, remaining - request.StopDistance);
            float maximum = CurrentMoveSpeed * options.SpeedFraction; float desired = maximum;
            if (options.MaximumSpeedEnabled) desired = maximum = Mathf.Min(maximum, options.MaximumSpeed);
            if (options.SlowDistance > 0) desired *= Mathf.Clamp01(remaining / options.SlowDistance);
            if (options.BrakingEnabled) desired = Mathf.Min(desired, Mathf.Sqrt(2 * options.Braking * remaining));
            if (options.TurnLimitEnabled && request.FollowHeading.sqrMagnitude > 0 && unit.sqrMagnitude > 0)
            {
                float angle = Vector2.SignedAngle(request.FollowHeading, unit);
                float turn = Mathf.Clamp(angle, -options.TurnRate * delta, options.TurnRate * delta) * Mathf.Deg2Rad;
                var old = request.FollowHeading;
                unit = new Vector2(old.x * Mathf.Cos(turn) - old.y * Mathf.Sin(turn), old.x * Mathf.Sin(turn) + old.y * Mathf.Cos(turn)).normalized;
                turning = Vector2.Angle(unit, direction) > 75;
                if (turning) desired = 0;
                else
                {
                    // A turn-limited agent must reduce its turning radius near a corner/goal.
                    // Otherwise constant-speed steering can circle a nearby destination forever.
                    float alignment = Mathf.Max(0, Vector2.Dot(unit, direction.normalized));
                    desired = Mathf.Min(desired * alignment, distance * options.TurnRate * Mathf.Deg2Rad * .8f);
                }
            }
            request.FollowHeading = unit;
            request.FollowSpeed = Mathf.Min(request.FollowSpeed, maximum);
            bool rising = desired > request.FollowSpeed;
            bool limited = rising ? options.AccelerationEnabled : options.BrakingEnabled;
            speed = limited ? Mathf.MoveTowards(request.FollowSpeed, desired, (rising ? options.Acceleration : options.Braking) * delta) : desired;
            if (turning) speed = 0;
            request.FollowSpeed = speed; step = speed * delta;
        }
        if (Blocked(unit, Mathf.Min(step, travel) + navigation.CollisionSkin))
        { SetMoveDirection(Vector2.zero); request.FollowSpeed = 0; request.NeedsPath = request.Held = true; }
        else SetMoveDirection(unit * (CurrentMoveSpeed * delta > 0 ? Mathf.Min(step, travel) / (CurrentMoveSpeed * delta) : 0));
        request.ExpectedProgress += Mathf.Min(step, travel);
        if (turning || request.Options?.SpeedFraction == 0) request.ProgressElapsed = request.ProgressDistance = request.ExpectedProgress = 0;
        request.ProgressDistance += PlanarDistance(position, request.PreviousBody); request.ProgressElapsed += delta; request.PreviousBody = position;
        if (request.ProgressElapsed >= navigation.StuckWindow)
        {
            if (request.ProgressDistance < Mathf.Min(navigation.MinimumProgress, request.ExpectedProgress * .25f))
            {
                if (request.Short && request.Corner == request.Route.Length - 1 && distance <= CrowdReach + 2 * request.BodyRadius)
                { SetMoveDirection(Vector2.zero); request.Route = new[] { position, position }; request.Corner = 1; request.Status = PNEnemyNavigationStatus.Waiting; request.NeedsPath = request.Held = false; request.Retries = 0; request.PreviousBody = position; }
                else
                if (request.Retries++ >= navigation.StuckRetries) { SetMoveDirection(Vector2.zero); request.Finish(PNEnemyNavigationStatus.Stuck); }
                else Relocated();
            }
            request.ProgressElapsed = request.ProgressDistance = request.ExpectedProgress = 0;
        }
    }
    private bool Moved(Vector3 a, Vector3 b) => (a - b).sqrMagnitude >= navigation.GoalThreshold * navigation.GoalThreshold;
    // Is there something to ask now? A goal known to have no way is searched for again when something changed near the body, else after a pause and only if it moved or cells changed at all. Until then the body goes to the place
    // it knows (`toPlace`), or there is nothing to ask: it is on that way, or there.
    private bool WorthAsking(PNEnemyNavigationRequest request, out bool toPlace)
    {
        toPlace = false; if (closed == null || !request.GoesNearest) return true;
        bool moved = Moved(request.Goal, closed.Goal);
        if (closed.ChangedHere || (moved || closed.ChangedElsewhere) && Time.fixedTime - closed.Asked >= navigation.UnreachablePause) return true;
        if (moved && navigationWorld.Opened(Body.position, request.Goal, navigation.EndpointTolerance, closed.GoalStands, request.BodyRadius, navigationWorld.MaskOf(this))) return true;
        toPlace = true; return request.Route == null || !request.Short || request.Held;
    }
    private void Ask(PNEnemyNavigationRequest request, bool toPlace)
    {
        workerPending = request.Pending = request.Queued = true; request.RouteGeneration = Guid.NewGuid(); request.SubmittedGoal = toPlace ? closed.Goal : request.Goal;
        var routeGeneration = request.RouteGeneration; var lease = navigationWorld; var known = closed; float asked = Time.fixedTime; bool nearest = request.GoesNearest && !toPlace;
        bool started = lease.Start(request, Body.position, toPlace ? closed.Place : request.Goal, navigation.EndpointTolerance, answer =>
        {
            workerPending = request.Pending = false;
            if (!Owns(request) || !ReferenceEquals(navigationWorld, lease) || !lease.IsCurrent || request.RouteGeneration != routeGeneration) return;
            // The place it knew is out of reach by now (it was carried elsewhere): the goal itself has to be asked for.
            if (answer.Error != null && toPlace) { closed = null; request.NeedsPath = true; return; }
            if (answer.Error != null) { SetMoveDirection(Vector2.zero); request.Finish(PNEnemyNavigationStatus.NoPath, diagnostic: answer.Error); return; }
            if (answer.Short)
            {
                int serial = answer.Serial; bool here = lease.ChangedNear(ref serial, Body.position, answer.Route, 0, request.BodyRadius, ChangeReach);
                closed = new ClosedGoal { Goal = request.SubmittedGoal, Place = answer.Route[answer.Route.Length - 1], GoalStands = answer.GoalStands, BodyRadius = request.BodyRadius, Asked = asked,
                    AskedWide = answer.Final || known == null ? asked : known.AskedWide, ChangedHere = here, ChangedElsewhere = answer.Serial != lease.ChangeSerial };
            }
            else if (!toPlace) closed = null;
            request.Route = answer.Route; request.Staged = answer.Staged; request.Short = toPlace || answer.Short; request.Corner = 1; request.Held = false;
            request.NeedsPath = Moved(request.Goal, request.SubmittedGoal) || answer.Short && (closed.ChangedHere || closed.ChangedElsewhere);
            request.Status = PNEnemyNavigationStatus.Following;
        }, lease.MaskOf(this), nearest, nearest && known != null && asked - known.AskedWide < WidePause);
        if (!started) { workerPending = request.Pending = false; return; }
        request.PathAttempts++; request.RepathElapsed = 0; request.Queued = false;
        // Answered at once (a straight way, or no place to stand): what the answer said stays. Otherwise nothing more to ask until it comes.
        if (workerPending) request.NeedsPath = false;
    }
    private bool Blocked(Vector2 direction, float distance)
    {
        var capsule = GetComponent<CapsuleCollider>(); if (capsule == null || distance <= 0 || direction == Vector2.zero) return false;
        var bounds = capsule.bounds; float radius = Mathf.Min(bounds.extents.x, bounds.extents.z) * .95f;
        float half = Mathf.Max(0, bounds.extents.y - radius - navigation.CollisionSkin);
        int count = PNAgentPhysicsQuery.CapsuleCast(gameObject.scene.GetPhysicsScene(), bounds.center + Vector3.up * half, bounds.center - Vector3.up * half,
            radius, new Vector3(direction.x, 0, direction.y), ref obstacles, distance, ~((1 << 13) | Body.excludeLayers.value));   // G12b: the terrain barriers this body's locomotion stands on are not obstacles to it
        if (count == obstacles.Length) return true;
        for (int i = 0; i < count; i++)
            if (obstacles[i].collider != null && !obstacles[i].collider.transform.IsChildOf(transform) && obstacles[i].collider.GetComponentInParent<PNStat>() == null &&
                Vector3.Dot(new Vector3(direction.x, 0, direction.y), obstacles[i].normal) < -.001f) return true;
        return false;
    }
    private static float PlanarDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    private void CancelCurrent(PNEnemyNavigationEndReason reason)
    { var request = current; current = null; SetMoveDirection(Vector2.zero); request?.Finish(PNEnemyNavigationStatus.Cancelled, reason); }
    protected override void OnDisable()
    { CancelCurrent(PNEnemyNavigationEndReason.Disabled); suspensions.Clear(); looks?.Clear(); base.OnDisable(); }
    public override void Unload()
    {
        CancelCurrent(PNEnemyNavigationEndReason.Unloaded); suspensions.Clear(); PoseRelocated -= Teleported; closed = null;
        generation = Guid.NewGuid(); navigationWorld = null; base.Unload();
        looks = null; LookDirection = Vector2.right;
    }
#endif
}
