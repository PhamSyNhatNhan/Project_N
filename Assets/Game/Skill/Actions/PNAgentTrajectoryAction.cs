#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

public enum PNTrajectoryKind { CurveXZ, Hop, OrbitSegment }
public sealed class PNAgentTrajectorySettings
{
    public PNTrajectoryKind Kind { get; private set; }
    public float Duration { get; private set; }
    public float Distance { get; private set; }
    public float LateralOffset { get; private set; }
    public float Height { get; private set; }
    public float Radius { get; private set; }
    public float SweepDegrees { get; private set; }
    public float MaximumSegment { get; private set; }
    public float ChordError { get; private set; }
    public int MaximumSubsteps { get; private set; }
    public EveId Permission { get; private set; }
    public PNMotionActorCollision ActorCollision { get; private set; }
    public float HitRadius { get; private set; }
    public float ActiveStart { get; private set; }
    public float ActiveEnd { get; private set; }
    public float RepeatInterval { get; private set; }
    public bool CanCrit { get; private set; }
    public PNSkillValues Values { get; private set; }
    private PNAgentTrajectorySettings() { }
    internal void OverrideDistance(float distance) { if (Kind == PNTrajectoryKind.OrbitSegment || float.IsNaN(distance) || float.IsInfinity(distance) || distance < 0 || distance > 100) throw new ArgumentOutOfRangeException(nameof(distance)); Distance = distance; }
    public static PNAgentTrajectorySettings Parse(JToken data, EveRegistryHub registry, bool contact)
    {
        if (!(data is JObject obj)) throw new FormatException("Trajectory payload required.");
        var allowed = new HashSet<string>(new[] { "kind", "duration", "distance", "lateralOffset", "height", "radius", "sweepDegrees", "permissionId", "actorCollision", "maxSegmentLength", "maxChordError", "maxSubsteps", "tags" });
        if (contact) allowed.UnionWith(new[] { "hitRadius", "activeStart", "activeEnd", "repeatInterval", "canCrit", "value" });
        foreach (var p in obj.Properties()) if (!allowed.Contains(p.Name)) throw new FormatException("Unknown trajectory field: " + p.Name);
        float Number(string name, float minimum, float maximum)
        {
            var token = obj[name];
            if (token == null || token.Type != JTokenType.Float && token.Type != JTokenType.Integer) throw new FormatException("Missing trajectory number: " + name);
            float value = token.Value<float>(); if (float.IsNaN(value) || float.IsInfinity(value) || value < minimum || value > maximum) throw new FormatException("Invalid trajectory number: " + name); return value;
        }
        if (obj["kind"]?.Type != JTokenType.String || !Enum.TryParse(obj["kind"].Value<string>(), false, out PNTrajectoryKind kind) || !Enum.IsDefined(typeof(PNTrajectoryKind), kind)) throw new FormatException("Unknown trajectory kind.");
        if (obj["actorCollision"]?.Type != JTokenType.String || !Enum.TryParse(obj["actorCollision"].Value<string>(), false, out PNMotionActorCollision collision) || !Enum.IsDefined(typeof(PNMotionActorCollision), collision)) throw new FormatException("Explicit actor collision policy required.");
        if (obj["kind"].Value<string>() != kind.ToString() || obj["actorCollision"].Value<string>() != collision.ToString()) throw new FormatException("Named trajectory/collision enums required.");
        foreach (var field in new[] { "distance", "lateralOffset", "height", "radius", "sweepDegrees" })
            if (obj[field] != null && !((field == "distance" && kind != PNTrajectoryKind.OrbitSegment) ||
                (field == "lateralOffset" && kind == PNTrajectoryKind.CurveXZ) || (field == "height" && kind == PNTrajectoryKind.Hop) ||
                ((field == "radius" || field == "sweepDegrees") && kind == PNTrajectoryKind.OrbitSegment))) throw new FormatException("Field does not apply to this trajectory kind: " + field);
        if (obj["permissionId"]?.Type != JTokenType.String) throw new FormatException("Motion permission required.");
        var result = new PNAgentTrajectorySettings { Kind = kind, Duration = Number("duration", .01f, 60), ActorCollision = collision,
            Permission = EveId.Parse(obj["permissionId"].Value<string>()), MaximumSegment = Number("maxSegmentLength", .005f, 1),
            ChordError = Number("maxChordError", .0001f, .1f) };
        float steps = Number("maxSubsteps", 1, 128); if (steps != (int)steps) throw new FormatException("Substeps must be integer."); result.MaximumSubsteps = (int)steps;
        registry.ControlPermissions().Get(result.Permission);
        if (kind == PNTrajectoryKind.OrbitSegment)
        { result.Radius = Number("radius", .05f, 100); result.SweepDegrees = Number("sweepDegrees", -180, 180); if (result.SweepDegrees == 0) throw new FormatException("Orbit sweep cannot be zero."); }
        else result.Distance = Number("distance", 0, 100);
        if (kind == PNTrajectoryKind.CurveXZ) result.LateralOffset = Number("lateralOffset", -50, 50);
        if (kind == PNTrajectoryKind.Hop) result.Height = Number("height", .01f, 5);
        if (contact)
        {
            result.HitRadius = Number("hitRadius", .02f, 5); result.ActiveStart = Number("activeStart", 0, 1); result.ActiveEnd = Number("activeEnd", 0, 1);
            if (result.ActiveEnd < result.ActiveStart) throw new FormatException("Hit window reversed.");
            result.RepeatInterval = Number("repeatInterval", 0, 60);
            if (obj["canCrit"]?.Type != JTokenType.Boolean) throw new FormatException("canCrit required.");
            result.CanCrit = obj["canCrit"].Value<bool>(); result.Values = PNSkillValues.Parse(obj["value"]); result.Values.ValidateStats(registry);
        }
        return result;
    }
}

public class PNAgentTrajectoryAction : PNSkillAction, IPNSkillMotionAction, IPNSkillActionOutcome, IPNSkillDeferredCleanup
{
    private PNSkillActionContext context;
    private PNAgentTrajectorySettings settings;
    private PNBodyMotion motor;
    private PNSkillOperation movementLock;
    private Action cancelOwner;
    private Vector3 origin, direction, side, anchor;
    private float elapsed;
    private bool performed, disposed, scanning, doorTried;
    // G8c: on a machine that only shows the Action (Mode Observed) the body's place comes from Move: no motor, no movement lock, no contact; the duration still runs.
    private bool timelineOnly;
    // V4c: the contact sphere is the shared melee hitbox service (the one a swing uses): its damage is captured at Perform, and a player whose own machine decides his hits is handed a door and tickets instead.
    private PNSkillMeleeHitbox hitbox;
    private PNStat caster;
    private float hitRadius;
    private RaycastHit[] sweptHits = new RaycastHit[32];
    private static readonly IComparer<RaycastHit> SweepOrder = Comparer<RaycastHit>.Create((x, y) => x.distance.CompareTo(y.distance));
    protected virtual bool Contact => false;
    // Subclass seams (default: exactly the old behaviour). MotionPayload names the part of the registered Perform payload that holds the trajectory schema;
    // MotionDistance may shorten the configured distance once the start and the optional position anchor are known (a lunge toward a marked point).
    protected virtual JToken MotionPayload(PNSkillActionContext value) => value.Data.Action.Perform;
    protected virtual float MotionDistance(float configured, Vector3 origin, Vector3 anchor) => configured;
    public PNMotionOutcome Outcome { get; private set; }
    public bool CleanupPending => scanning;
    public override bool HasAuxiliaryTimeline => true;
    public void BindMovementOwner(Action cancel)
    { if (context != null || disposed) throw new InvalidOperationException("Bind before Start."); cancelOwner = cancel ?? throw new ArgumentNullException(nameof(cancel)); }
    public static void Validate(PNSkillActionData data, EveRegistryHub registry, bool contact)
    {
        var settings = PNAgentTrajectorySettings.Parse(data.Perform, registry, contact);
        if (contact) new PNStatSet(registry).ResolveDamageType(data.PerformTags);
    }
    public override void Start(PNSkillActionContext value)
    {
        // A body this machine does not write (a replay, the host's view of a client's player, an observer) only runs the clock (PNBodyMotion.ShowsOnly): the owner's machine writes the pose and sends it.
        bool shown = value != null && PNBodyMotion.ShowsOnly(value.Skill != null ? value.Skill.GetComponent<PNMove>() : null, value.Mode);
        if (context != null || disposed || value == null || !value.Direction.HasValue || cancelOwner == null && !shown) throw new InvalidOperationException("Invalid trajectory Start or missing motion owner.");
        settings = PNAgentTrajectorySettings.Parse(MotionPayload(value), value.Registry, Contact);
        if (shown) { context = value; timelineOnly = true; context.BeginAction(); return; }
        if (!value.Skill.Controls.IsAllowed(settings.Permission)) throw new InvalidOperationException("Motion permission denied.");
        direction = value.Direction.Value; direction.y = 0;
        if (direction.sqrMagnitude < .000001f) throw new ArgumentException("Planar direction required."); direction.Normalize(); side = new Vector3(-direction.z, 0, direction.x);
        var move = value.Skill.GetComponent<PNMove>(); if (move == null) throw new InvalidOperationException("Motion body required.");
        origin = move.Body.position; anchor = value.Position ?? origin;
        if (settings.Kind != PNTrajectoryKind.OrbitSegment) settings.OverrideDistance(MotionDistance(settings.Distance, origin, anchor));
        if (settings.Kind == PNTrajectoryKind.OrbitSegment && (value.Position == null || Mathf.Abs(PNAgentGeometry.CenterDistance(origin, anchor) - settings.Radius) > .1f)) throw new ArgumentException("Orbit requires a snapshot anchor at the configured radius.");
        context = value; context.BeginAction(); caster = value.Skill.GetComponent<PNStat>();
        movementLock = CreateOperation(context, EveId.Parse("base:lock_movement")); movementLock.Execute(context, null);
        motor = new PNBodyMotion(move, settings.Permission, settings.ActorCollision, settings.Kind == PNTrajectoryKind.Hop, cancelOwner);
        for (int i = 0; i <= 16; i++)
        {
            var point = Sample(i / 16f); point.y = origin.y; PNWorldFloor.Along(value.Skill.gameObject.scene, point, point, 1);
            if (!value.Skill.gameObject.scene.GetPhysicsScene().Raycast(point + Vector3.up * .3f, Vector3.down, out RaycastHit ground, .5f, 1 << 13, QueryTriggerInteraction.Ignore))
            { Outcome = PNMotionOutcome.InvalidLanding; break; }
        }
        if (settings.Kind == PNTrajectoryKind.Hop && Outcome == PNMotionOutcome.Running)
        {
            var lease = PNWorldNavigation.Find(value.World);
            for (int i = 0; i <= 16; i++)
            {
                var point = Vector3.Lerp(origin, origin + direction * settings.Distance, i / 16f);
                if (lease == null || !lease.TryProject(point, .25f, out var projected) || Mathf.Abs(projected.y - origin.y) > .15f)
                { Outcome = PNMotionOutcome.InvalidLanding; break; }
            }
        }
    }
    public override void Perform(PNSkillActionContext value)
    {
        if (!ReferenceEquals(context, value) || performed || disposed) throw new InvalidOperationException("Invalid trajectory Perform.");
        performed = true;
        if (timelineOnly) return;
        if (Contact)
        {
            // Captured once at Perform: melee_scale widens the contact radius (travel distance and sweep angle stay), melee_damage joins the tags.
            hitbox = new PNSkillMeleeHitbox(value, caster, settings.Values, null, settings.CanCrit);
            hitRadius = hitbox.ScaleLength(settings.HitRadius);
            double? repeat = settings.RepeatInterval > 0 ? settings.RepeatInterval : (double?)null;
            hitbox.Open(EveHitboxShape.Sphere(hitRadius), origin, hitRadius, 0, null, target => caster.Targets(target), repeat);
        }
    }
    // The door of the contact (V4c): the dash's path bounds where the body can be, the window is the active part of the dash. Opened only when a player whose own machine decides his hits is within reach.
    private void OpenDoor()
    {
        if (hitbox == null) return;
        var first = Sample(0); var last = Sample(1); var center = (first + last) * .5f; float reach = 0f;
        for (int i = 0; i <= 16; i++) reach = Mathf.Max(reach, Vector3.Distance(Sample(i / 16f), center));
        hitbox.OpenContactDoor(first, center + Vector3.up * .7f, reach + hitRadius, settings.RepeatInterval, settings.ActiveStart * settings.Duration, settings.ActiveEnd * settings.Duration);
    }
    private Vector3 Sample(float t)
    {
        if (settings.Kind == PNTrajectoryKind.OrbitSegment)
        {
            var offset = origin - anchor; float angle = settings.SweepDegrees * Mathf.Deg2Rad * t;
            return anchor + new Vector3(offset.x * Mathf.Cos(angle) - offset.z * Mathf.Sin(angle), offset.y, offset.x * Mathf.Sin(angle) + offset.z * Mathf.Cos(angle));
        }
        var point = origin + direction * (settings.Distance * t);
        return point + (settings.Kind == PNTrajectoryKind.Hop ? Vector3.up * (4 * settings.Height * t * (1 - t)) : side * (4 * settings.LateralOffset * t * (1 - t)));
    }
    public override bool AdvanceAuxiliary(float delta)
    {
        PNAgentGeometry.Nonnegative(delta, nameof(delta));
        if (scanning) throw new InvalidOperationException("Trajectory timeline cannot reenter.");
        if (timelineOnly)
        {
            if (disposed || Outcome != PNMotionOutcome.Running) return true;
            if (!performed || delta == 0) return false;
            elapsed = Math.Min(settings.Duration, elapsed + delta);
            if (elapsed >= settings.Duration) Outcome = PNMotionOutcome.Completed;
            return Outcome != PNMotionOutcome.Running;
        }
        if (Outcome != PNMotionOutcome.Running || disposed) return true;
        if (!performed || delta == 0 || !PNWorldGameplay.CanExecute(context.Skill) || !motor.CanWrite) return false;
        // The door opens when the motion really starts (a subclass may wait after Perform, as the Starkeeper's star point does through its windup): its window counts from here.
        if (Contact && !doorTried) { doorTried = true; OpenDoor(); }
        float next = Mathf.Min(settings.Duration, elapsed + delta); float from = elapsed / settings.Duration, to = next / settings.Duration;
        float maximumStep = Contact ? Mathf.Min(settings.MaximumSegment, hitRadius * .5f) : settings.MaximumSegment;
        int steps = 1;
        while (true)
        {
            bool enough = true;
            for (int i = 0; i < steps; i++)
            { float x = Mathf.Lerp(from, to, (float)i / steps), y = Mathf.Lerp(from, to, (i + 1f) / steps); if (Vector3.Distance(Sample(x), Sample(y)) > maximumStep || Vector3.Distance(Sample((x + y) * .5f), Vector3.Lerp(Sample(x), Sample(y), .5f)) > settings.ChordError) { enough = false; break; } }
            if (enough) break; if (steps * 2 > settings.MaximumSubsteps) { Outcome = PNMotionOutcome.BudgetExceeded; return true; } steps *= 2;
        }
        scanning = true;
        try
        {
            for (int i = 0; i < steps && !disposed; i++)
            {
                float x = Mathf.Lerp(from, to, (float)i / steps), y = Mathf.Lerp(from, to, (i + 1f) / steps);
                var displacement = Sample(y) - Sample(x); if (settings.Kind != PNTrajectoryKind.Hop) displacement.y = 0;
                var start = motor.Position; bool complete = motor.Step(displacement); var end = motor.Position;
                if (Contact) ScanContact(start, end, x * settings.Duration, y * settings.Duration);
                if (!complete) { Outcome = motor.Outcome; break; }
                if (Outcome != PNMotionOutcome.Running) break;
            }
            elapsed = next;
            if (!disposed && Outcome == PNMotionOutcome.Running && elapsed >= settings.Duration) Outcome = PNMotionOutcome.Completed;
        }
        finally { scanning = false; if (disposed) Cleanup(); }
        return Outcome != PNMotionOutcome.Running || disposed;
    }
    private void ScanContact(Vector3 start, Vector3 end, double timeStart, double timeEnd)
    {
        double windowStart = settings.ActiveStart * settings.Duration, windowEnd = settings.ActiveEnd * settings.Duration;
        if (timeEnd < windowStart || timeStart > windowEnd || disposed) return;
        float a = timeEnd > timeStart ? (float)Math.Max(0, (windowStart - timeStart) / (timeEnd - timeStart)) : 0;
        float b = timeEnd > timeStart ? (float)Math.Min(1, (windowEnd - timeStart) / (timeEnd - timeStart)) : 1;
        var first = Vector3.Lerp(start, end, a) + Vector3.up * .7f; var last = Vector3.Lerp(start, end, b) + Vector3.up * .7f;
        double t0 = timeStart + (timeEnd - timeStart) * a, t1 = timeStart + (timeEnd - timeStart) * b;
        Deliver(first, t0); if (disposed) return;
        var vector = last - first; float length = vector.magnitude;
        if (length > .00001f)
        {
            int count = PNAgentPhysicsQuery.SphereCast(context.Skill.gameObject.scene.GetPhysicsScene(), first, hitRadius, vector / length, ref sweptHits, length, ~0);
            if (count == sweptHits.Length) { Outcome = PNMotionOutcome.BudgetExceeded; return; }
            Array.Sort(sweptHits, 0, count, SweepOrder);
            for (int i = 0; i < count && !disposed; i++)
            {
                if (sweptHits[i].collider?.GetComponentInParent<PNStat>() == null) continue;
                float f = Mathf.Clamp01((sweptHits[i].distance + .001f) / length); Deliver(Vector3.Lerp(first, last, f), t0 + (t1 - t0) * f);
            }
        }
        if (!disposed) Deliver(last, t1);
    }
    private void Deliver(Vector3 position, double time)
    {
        if (!disposed) hitbox?.Sample(EveHitboxPose.Planar(position, direction), time);
    }
    public override void Exit(PNSkillActionContext value) { value.CompleteAction(); Dispose(); }
    public override void Cancel(PNSkillActionContext value) { try { value.CancelEffects(); if (Outcome == PNMotionOutcome.Running) Outcome = PNMotionOutcome.Cancelled; } finally { Dispose(); } }
    // The hitbox goes at once (also while a scan runs: it stops handing out hits); the motor and the lock wait for the scan to end.
    public override void Dispose() { disposed = true; hitbox?.Dispose(); hitbox = null; if (!scanning) Cleanup(); }
    private void Cleanup() { motor?.Dispose(); motor = null; movementLock?.Dispose(); movementLock = null; }
}
public class PNAgentContactMotionAction : PNAgentTrajectoryAction { protected override bool Contact => true; }
#endif
