#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: One motion of a trajectory Action (PNAgentTrajectoryAction owns them, one at a time): the path from where the body stands when it starts, the floor check along it, the body's motor, and, for a motion
//     that hurts, the sphere swept along what the body really travelled. The hitbox is lent by the Action, which owns it: a claim of a guest may arrive after this motion is over.
//     Disposing in the middle of a scan (a hit that kills or cancels the caster) stops handing out hits at once; the motor waits for the scan to end (`Scanning`).
// VI: Một chặng di chuyển của Action quỹ đạo: đường đi từ chỗ thân đang đứng, kiểm sàn dọc đường, dời thân, và quét vùng trúng theo quãng thật sự đã đi. Vùng trúng là của Action cho mượn, vì báo trúng của khách có thể tới sau khi chặng này xong.
internal sealed class PNTrajectoryLeg : IDisposable
{
    private readonly PNSkillActionContext context;
    private readonly PNAgentTrajectorySettings settings;
    private readonly PNMove move;
    private readonly Vector3 origin, direction, side, anchor;
    private PNBodyMotion motor;
    private PNSkillMeleeHitbox hitbox;
    private float elapsed, hitRadius;
    private bool disposed, scanning, doorTried;
    private RaycastHit[] sweptHits = new RaycastHit[32];
    private static readonly IComparer<RaycastHit> SweepOrder = Comparer<RaycastHit>.Create((x, y) => x.distance.CompareTo(y.distance));
    public PNMotionOutcome Outcome { get; private set; }
    public bool Scanning => scanning;
    public bool CanWrite => motor != null && motor.CanWrite;

    // Only the geometry (throws when the direction, the body or the anchor does not fit); nothing is taken yet. `distance` may shorten the configured distance (PNAgentTrajectoryAction.MotionDistance).
    public PNTrajectoryLeg(PNSkillActionContext context, PNAgentTrajectorySettings settings, Vector3 direction, Vector3? anchor, Func<float, Vector3, Vector3, float> distance)
    {
        this.context = context; this.settings = settings;
        direction.y = 0;
        if (direction.sqrMagnitude < .000001f) throw new ArgumentException("Planar direction required."); direction.Normalize();
        this.direction = direction; side = new Vector3(-direction.z, 0, direction.x);
        move = context.Skill.GetComponent<PNMove>(); if (move == null) throw new InvalidOperationException("Motion body required.");
        origin = move.Body.position; this.anchor = anchor ?? origin;
        if (settings.Kind != PNTrajectoryKind.OrbitSegment) settings.OverrideDistance(distance(settings.Distance, origin, this.anchor));
        if (settings.Kind == PNTrajectoryKind.OrbitSegment && (anchor == null || Mathf.Abs(PNAgentGeometry.CenterDistance(origin, this.anchor) - settings.Radius) > .1f)) throw new ArgumentException("Orbit requires a snapshot anchor at the configured radius.");
    }

    // Takes the body for this motion and checks the floor (and, for a jump, the navigation) along the path: `Outcome` is InvalidLanding when the path cannot be travelled.
    public void Take(Action cancelOwner)
    {
        motor = new PNBodyMotion(move, settings.Permission, settings.ActorCollision, settings.Kind == PNTrajectoryKind.Hop, cancelOwner);
        var scene = context.Skill.gameObject.scene;
        for (int i = 0; i <= 16; i++)
        {
            var point = Sample(i / 16f); point.y = origin.y; PNWorldFloor.Along(scene, point, point, 1);
            if (!scene.GetPhysicsScene().Raycast(point + Vector3.up * .3f, Vector3.down, out RaycastHit ground, .5f, 1 << 13, QueryTriggerInteraction.Ignore))
            { Outcome = PNMotionOutcome.InvalidLanding; break; }
        }
        if (settings.Kind == PNTrajectoryKind.Hop && Outcome == PNMotionOutcome.Running)
        {
            var lease = PNWorldNavigation.Find(context.World);
            for (int i = 0; i <= 16; i++)
            {
                var point = Vector3.Lerp(origin, origin + direction * settings.Distance, i / 16f);
                if (lease == null || !lease.TryProject(point, .25f, out var projected) || Mathf.Abs(projected.y - origin.y) > .15f)
                { Outcome = PNMotionOutcome.InvalidLanding; break; }
            }
        }
    }

    // Gives this motion the hitbox whose damage was captured when the cast was performed: the sphere is `hitRadius` sized by melee_scale (the distance and the sweep angle are not).
    public void Arm(PNSkillMeleeHitbox value, Predicate<PNStat> targets)
    {
        hitbox = value; hitRadius = hitbox.ScaleLength(settings.HitRadius);
        double? repeat = settings.RepeatInterval > 0 ? settings.RepeatInterval : (double?)null;
        hitbox.Open(EveHitboxShape.Sphere(hitRadius), origin, hitRadius, 0, null, targets, repeat);
    }

    // The door of the contact (V4c): the dash's path bounds where the body can be, the window is the active part of the dash. Opened only when a player whose own machine decides his hits is within reach.
    private void OpenDoor()
    {
        var first = Sample(0); var last = Sample(1); var center = (first + last) * .5f; float reach = 0f;
        for (int i = 0; i <= 16; i++) reach = Mathf.Max(reach, Vector3.Distance(Sample(i / 16f), center));
        hitbox.OpenContactDoor(first, PNMeleeDoor.ContactCenter(center, hitRadius), reach + hitRadius, settings.RepeatInterval, settings.ActiveStart * settings.Duration, settings.ActiveEnd * settings.Duration);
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

    // Moves the body by `delta` seconds of the path. The Action has already checked that the motion runs, that the world lets the entity act and that the body takes a write.
    public void Advance(float delta)
    {
        // The door opens when the motion really starts (a subclass may wait after Perform, as the Starkeeper's star point does through its windup): its window counts from here.
        if (hitbox != null && !doorTried) { doorTried = true; OpenDoor(); }
        float next = Mathf.Min(settings.Duration, elapsed + delta); float from = elapsed / settings.Duration, to = next / settings.Duration;
        float maximumStep = hitbox != null ? Mathf.Min(settings.MaximumSegment, hitRadius * .5f) : settings.MaximumSegment;
        int steps = 1;
        while (true)
        {
            bool enough = true;
            for (int i = 0; i < steps; i++)
            { float x = Mathf.Lerp(from, to, (float)i / steps), y = Mathf.Lerp(from, to, (i + 1f) / steps); if (Vector3.Distance(Sample(x), Sample(y)) > maximumStep || Vector3.Distance(Sample((x + y) * .5f), Vector3.Lerp(Sample(x), Sample(y), .5f)) > settings.ChordError) { enough = false; break; } }
            if (enough) break; if (steps * 2 > settings.MaximumSubsteps) { Outcome = PNMotionOutcome.BudgetExceeded; return; } steps *= 2;
        }
        scanning = true;
        try
        {
            for (int i = 0; i < steps && !disposed; i++)
            {
                float x = Mathf.Lerp(from, to, (float)i / steps), y = Mathf.Lerp(from, to, (i + 1f) / steps);
                var displacement = Sample(y) - Sample(x); if (settings.Kind != PNTrajectoryKind.Hop) displacement.y = 0;
                var start = motor.Position; bool complete = motor.Step(displacement); var end = motor.Position;
                if (hitbox != null) ScanContact(start, end, x * settings.Duration, y * settings.Duration);
                if (!complete) { Outcome = motor.Outcome; break; }
                if (Outcome != PNMotionOutcome.Running) break;
            }
            elapsed = next;
            if (!disposed && Outcome == PNMotionOutcome.Running && elapsed >= settings.Duration) Outcome = PNMotionOutcome.Completed;
        }
        finally { scanning = false; if (disposed) Release(); }
    }
    private void ScanContact(Vector3 start, Vector3 end, double timeStart, double timeEnd)
    {
        double windowStart = settings.ActiveStart * settings.Duration, windowEnd = settings.ActiveEnd * settings.Duration;
        if (timeEnd < windowStart || timeStart > windowEnd || disposed) return;
        float a = timeEnd > timeStart ? (float)Math.Max(0, (windowStart - timeStart) / (timeEnd - timeStart)) : 0;
        float b = timeEnd > timeStart ? (float)Math.Min(1, (windowEnd - timeStart) / (timeEnd - timeStart)) : 1;
        var first = PNMeleeDoor.ContactCenter(Vector3.Lerp(start, end, a), hitRadius); var last = PNMeleeDoor.ContactCenter(Vector3.Lerp(start, end, b), hitRadius);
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
    private void Deliver(Vector3 position, double time) { if (!disposed) hitbox.Sample(EveHitboxPose.Planar(position, direction), time); }

    public void Dispose() { disposed = true; if (!scanning) Release(); }
    private void Release() { motor?.Dispose(); motor = null; }
}
#endif
