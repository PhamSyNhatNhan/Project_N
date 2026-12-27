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
    private PNTrajectoryLeg leg;
    private int legIndex;
    private PNSkillOperation movementLock;
    private Action cancelOwner;
    private float elapsed;
    private bool performed, disposed;
    // G8c: on a machine that only shows the Action (Mode Observed) the body's place comes from Move: no motor, no movement lock, no contact; the duration still runs.
    private bool timelineOnly;
    // V4c: the contact sphere is the shared melee hitbox service (the one a swing uses), one per motion: every damage is captured at Perform, and a player whose own machine decides his hits is handed a door
    // and tickets instead. They live until the Action ends, not until their motion ends: a guest's claim may come later.
    private PNSkillMeleeHitbox[] hitboxes;
    private PNStat caster;
    protected virtual bool Contact => false;
    // Subclass seams (default: exactly the old behaviour). MotionPayload names the part of the registered Perform payload that holds the trajectory schema (asked again for every motion, so a later one may have a schema of its own);
    // MotionDistance may shorten the configured distance once the start and the optional position anchor are known (a lunge toward a marked point);
    // Legs is the most motions one cast makes: the first starts with the Action, the others when the subclass asks (StartNextLeg).
    protected virtual JToken MotionPayload(PNSkillActionContext value) => value.Data.Action.Perform;
    protected virtual float MotionDistance(float configured, Vector3 origin, Vector3 anchor) => configured;
    protected virtual int Legs(PNSkillActionContext value) => 1;
    // False: the cast begins standing still and asks for its first motion, too, with StartNextLeg (or makes none). Not for a contact motion, whose hitboxes are captured from the first motion's schema.
    protected virtual bool MovesAtStart => true;
    // How the motion that runs now (or the last one that ran) ended.
    public PNMotionOutcome Outcome { get; private set; }
    public bool CleanupPending => leg != null && leg.Scanning;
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
        if (!MovesAtStart)
        {
            if (Contact) throw new InvalidOperationException("A contact motion starts with its Action.");
            context = value; timelineOnly = shown; legIndex = -1; context.BeginAction(); Outcome = PNMotionOutcome.Completed; if (shown) return;
            caster = value.Skill.GetComponent<PNStat>(); movementLock = CreateOperation(context, EveId.Parse("base:lock_movement")); movementLock.Execute(context, null);
            return;
        }
        settings = PNAgentTrajectorySettings.Parse(MotionPayload(value), value.Registry, Contact);
        if (shown) { context = value; timelineOnly = true; context.BeginAction(); return; }
        if (!value.Skill.Controls.IsAllowed(settings.Permission)) throw new InvalidOperationException("Motion permission denied.");
        var first = new PNTrajectoryLeg(value, settings, value.Direction.Value, value.Position, MotionDistance);
        context = value; context.BeginAction(); caster = value.Skill.GetComponent<PNStat>();
        movementLock = CreateOperation(context, EveId.Parse("base:lock_movement")); movementLock.Execute(context, null);
        leg = first; leg.Take(cancelOwner); Outcome = leg.Outcome;
    }
    public override void Perform(PNSkillActionContext value)
    {
        if (!ReferenceEquals(context, value) || performed || disposed) throw new InvalidOperationException("Invalid trajectory Perform.");
        performed = true;
        if (timelineOnly || !Contact) return;
        // Captured once at Perform: melee_damage joins the tags, and a Buff gained during the cast changes no motion of it. Each motion names its hits after those of the one before.
        hitboxes = new PNSkillMeleeHitbox[Math.Max(1, Legs(value))];
        int hits = PNMeleeDoor.ContactHits(settings.ActiveStart * settings.Duration, settings.ActiveEnd * settings.Duration, settings.RepeatInterval);
        for (int i = 0; i < hitboxes.Length; i++) hitboxes[i] = new PNSkillMeleeHitbox(value, caster, settings.Values, null, settings.CanCrit, Math.Min(i * hits, PNHurtClaimLimits.MaxHit));
        leg.Arm(hitboxes[0], caster.Targets);
    }
    // EN: Starts the next motion of the same registered schema, from where the body stands now toward `direction` (and `anchor`, as at Start), once the one before has ended. It holds the body from here on and
    //     moves with the next AdvanceAuxiliary, so a subclass may wait first (a second windup). False when that motion cannot be made (no floor along it, the body or the permission is not given): nothing
    //     changed then and the subclass goes on without it.
    // VI: Bắt đầu chặng kế, từ chỗ thân đang đứng, khi chặng trước đã xong. Trả về false khi không đi được (không có sàn, không được quyền): Action con cứ làm tiếp phần còn lại.
    protected bool StartNextLeg(Vector3 direction, Vector3? anchor)
    {
        if (context == null || disposed || !performed || Outcome == PNMotionOutcome.Running || CleanupPending || legIndex + 1 >= Legs(context)) throw new InvalidOperationException("No further motion can start now.");
        var next = PNAgentTrajectorySettings.Parse(MotionPayload(context), context.Registry, Contact);
        if (!timelineOnly)
        {
            if (!context.Skill.Controls.IsAllowed(next.Permission)) return false;
            var value = new PNTrajectoryLeg(context, next, direction, anchor, MotionDistance);
            leg?.Dispose();                                      // gives the body back before the next motion takes it
            try { value.Take(cancelOwner); }
            catch (InvalidOperationException) { value.Dispose(); return false; }
            if (value.Outcome != PNMotionOutcome.Running) { value.Dispose(); return false; }
            leg = value;
            if (Contact) leg.Arm(hitboxes[legIndex + 1], caster.Targets);
        }
        legIndex++; settings = next; elapsed = 0; Outcome = PNMotionOutcome.Running;
        return true;
    }
    // Gives the body back once a motion is over, before the Action itself ends: a hop that a wall stopped then falls to the floor instead of hanging there through the rest of the run. The movement lock stays.
    protected void ReleaseMotion() { if (Outcome != PNMotionOutcome.Running && !CleanupPending) leg?.Dispose(); }
    public override bool AdvanceAuxiliary(float delta)
    {
        PNAgentGeometry.Nonnegative(delta, nameof(delta));
        if (CleanupPending) throw new InvalidOperationException("Trajectory timeline cannot reenter.");
        if (timelineOnly)
        {
            if (disposed || Outcome != PNMotionOutcome.Running) return true;
            if (!performed || delta == 0) return false;
            elapsed = Math.Min(settings.Duration, elapsed + delta);
            if (elapsed >= settings.Duration) Outcome = PNMotionOutcome.Completed;
            return Outcome != PNMotionOutcome.Running;
        }
        if (Outcome != PNMotionOutcome.Running || disposed) return true;
        if (!performed || delta == 0 || !PNWorldGameplay.CanExecute(context.Skill) || !leg.CanWrite) return false;
        var running = leg;
        // A hit may end the cast in the middle of this step (Dispose): the lock then goes back once the step is over.
        try { running.Advance(delta); }
        finally { if (disposed) Cleanup(); else Outcome = running.Outcome; }
        return Outcome != PNMotionOutcome.Running || disposed;
    }
    public override void Exit(PNSkillActionContext value) { value.CompleteAction(); Dispose(); }
    public override void Cancel(PNSkillActionContext value) { try { value.CancelEffects(); if (Outcome == PNMotionOutcome.Running) Outcome = PNMotionOutcome.Cancelled; } finally { Dispose(); } }
    // The hitboxes go at once (also while a scan runs: they stop handing out hits); the motor and the lock wait for the scan to end.
    public override void Dispose()
    {
        disposed = true;
        if (hitboxes != null) { foreach (var box in hitboxes) box?.Dispose(); hitboxes = null; }
        leg?.Dispose();
        if (!CleanupPending) Cleanup();
    }
    private void Cleanup() { leg?.Dispose(); leg = null; movementLock?.Dispose(); movementLock = null; }
}
public class PNAgentContactMotionAction : PNAgentTrajectoryAction { protected override bool Contact => true; }
#endif
