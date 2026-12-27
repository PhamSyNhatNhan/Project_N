#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Diem sao: a thrown gold spear marks the clamped destination; the Starkeeper stands still while it blinks (windup), then lunges along the line to the star
// (the shared contact-motion trajectory: stops at a wall, one hit per target along the swept path), then stands for the recovery. The lunge schema is the "motion" part of the
// registered payload; the distance is clamped to the marked point by MotionDistance. Nothing here keeps a number of its own. The picture is `PNStarkeeperPointView` (placed by the run's age on every
// machine); this Action presents what the picture cannot know, `finish` (and `again`), and draws nothing.
// With `again` in the payload (the Sidus form) a second star is thrown the moment the first lunge ends, whether it arrived or hit a wall: at the first live target's place then, clamped like the first one.
// The Starkeeper charges for `again.windup` and lunges again; one movement lock holds through both. No live target, or no floor on the way, means no second lunge: it goes straight to the recovery.
public sealed class PNStarkeeperStarPointAction : PNAgentContactMotionAction
{
    private float age, windup, recovery, recoverAge, againWindup, againDistance, maxRange, charge; private bool lunging, motionDone, second, disposed;
    private PNSkillActionContext context; private Vector3 heading;
    protected override JToken MotionPayload(PNSkillActionContext value) => value.Data.Action.Perform["motion"];
    protected override float MotionDistance(float configured, Vector3 origin, Vector3 anchor) { var d = anchor - origin; d.y = 0; return Mathf.Min(configured, d.magnitude); }
    protected override int Legs(PNSkillActionContext value) => value.Data.Action.Perform["again"] != null ? 2 : 1;
    public override void Start(PNSkillActionContext c)
    {
        if (disposed) throw new InvalidOperationException("Fresh cast required");
        PNStarkeeperCombatContent.ValidateStarPoint(c.Data.Action, c.Registry);
        if (!c.Position.HasValue || !c.Direction.HasValue) throw new InvalidOperationException("Star point and direction required");
        var p = c.Data.Action.Perform;
        windup = p["windup"].Value<float>(); recovery = p["recovery"].Value<float>(); maxRange = p["maxRange"].Value<float>();
        if (p["again"] is JObject again) { againWindup = again["windup"].Value<float>(); againDistance = again["minDistance"].Value<float>(); }
        heading = c.Direction.Value; heading.y = 0; heading = heading.sqrMagnitude > 1e-6f ? heading.normalized : Vector3.forward;
        context = c;
        try { base.Start(c); }                                   // reads the motion schema, clamps the distance to the star, locks movement, checks the floor along the path
        catch { Dispose(); throw; }
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (disposed) return true;
        if (Outcome != PNMotionOutcome.Running && !lunging) return true;          // the floor check failed at Start: no lunge, end the cast
        age += dt;
        if (age < windup) return false;
        if (!lunging) lunging = true;
        if (!motionDone)
        {
            if (second && (charge += dt) < againWindup) return false;
            motionDone = base.AdvanceAuxiliary(dt);
            if (disposed) return true;                                            // the hit ended the cast (a reflected death, a stun)
            if (motionDone)
            {
                Finished();
                if (againWindup > 0f && !second && Again()) { second = true; motionDone = false; }
            }
            return false;
        }
        recoverAge += dt;
        return recoverAge >= recovery;
    }
    private void Finished()
    {
        double arrived = Outcome == PNMotionOutcome.Completed ? 1d : 0d;
        if (second) context.Present(PNStarkeeperPointView.FinishFact, arrived, 1d); else context.Present(PNStarkeeperPointView.FinishFact, arrived);
    }
    // Throws the second star: where the target is now, no further than maxRange and no nearer than minDistance (then along the way to it, or on the way of the first lunge when it stands right here).
    private bool Again()
    {
        PNStat target = null;
        foreach (var candidate in context.Targets ?? Array.Empty<PNStat>()) if (candidate != null && candidate.IsReady && !candidate.IsDead) { target = candidate; break; }
        if (target == null) return false;
        var origin = context.Skill.transform.position; var way = target.transform.position - origin; way.y = 0; float distance = way.magnitude;
        if (distance > .05f) heading = way / distance;
        var mark = origin + heading * Mathf.Clamp(distance, againDistance, maxRange);
        if (!StartNextLeg(heading, mark)) return false;
        context.Present(PNStarkeeperPointView.AgainFact, mark.x, mark.y, mark.z);
        return true;
    }
    public override void Dispose()
    {
        if (!disposed) { disposed = true; context = null; }
        base.Dispose();
    }
}
#endif
