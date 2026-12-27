#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Quet sao: two sweeps of one sector in front of the Starkeeper, the second a beat late and re-aimed at the target's current place (within maxReaimDegrees of the first)
// so a player who dodged early is caught. Every number is the registered payload; the Action only runs the timeline. The picture (sector, strokes, spear, body) is `PNStarkeeperSweepView`, placed by the run's
// age on every machine; this Action presents the re-aim (`aim` fact) and draws nothing.
// With `thrust` in the payload (the Sidus form) a straight thrust ends the combo: warned from the second sweep on, following the target until `lockBefore` seconds before the hit (`thrust` facts: the direction
// when the warning starts, then the locked one), made in place, hit index 2.
public sealed class PNStarkeeperSweepAction : PNSkillAction, IPNSkillMotionAction
{
    // each sweep carries the Starkeeper forward toward the target: during the `step.duration` seconds that END at the hit it moves up to `step.distance` (never closer than `stopDistance`)
    private Action cancelOwner; private PNBodyMotion motor; private float stepDistance, stepSeconds, stopDistance, stepAmount, stepDone; private EveId stepPermission; private PNMotionActorCollision stepCollision;
    private bool stepOpen; private Vector3 stepDirection; private readonly bool[] stepped = new bool[2];
    public void BindMovementOwner(Action cancel) { if (context != null || ended) throw new InvalidOperationException("Bind before Start."); cancelOwner = cancel ?? throw new ArgumentNullException(nameof(cancel)); }
    private PNSkillActionContext context; private float age, windup, gap, reaimAt, recovery, maxReaim, radius, angle, thickness;
    // One melee hitbox per hit (index 0 and 1 the sweeps, 2 the thrust): each takes its own damage capture when the Action starts, so Buffs gained during the windup change neither sweep.
    private readonly PNSkillMeleeHitbox[] boxes = new PNSkillMeleeHitbox[3];
    private bool hasThrust, warned, locked, thrusted; private float thrustWindup, lockBefore, thrustLength, thrustWidth; private Vector3 third;
    private PNStat caster; private bool canCrit, reaimed, ended; private readonly bool[] swept = new bool[2];
    private Vector3 first, second;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarkeeperCombatContent.ValidateSweep(c.Data.Action, c.Registry);
        if (!c.Direction.HasValue) throw new InvalidOperationException("Sweep direction required");
        var p = (JObject)c.Data.Action.Perform;
        windup = p["windup"].Value<float>(); gap = p["gap"].Value<float>(); reaimAt = p["reaimAt"].Value<float>(); recovery = p["recovery"].Value<float>(); maxReaim = p["maxReaimDegrees"].Value<float>();
        radius = p["radius"].Value<float>(); angle = p["angle"].Value<float>(); thickness = p["thickness"].Value<float>(); canCrit = p["canCrit"].Value<bool>();
        var step = p["step"]; stepDistance = step["distance"].Value<float>(); stepSeconds = step["duration"].Value<float>(); stopDistance = step["stopDistance"].Value<float>();
        stepPermission = EveId.Parse(step["permissionId"].Value<string>()); stepCollision = (PNMotionActorCollision)Enum.Parse(typeof(PNMotionActorCollision), step["actorCollision"].Value<string>());
        caster = c.Skill.GetComponent<PNStat>();
        first = Flat(c.Direction.Value, Vector3.forward); second = first;
        context = c;
        try
        {
            c.BeginAction();
            // Captured once when the telegraph first shows: melee_scale sizes the sector (the angle stays), melee_damage joins the tags; Buffs gained during the windup do not change this attack.
            // The damage service decides by mode whether real damage exists; this Action never checks authority.
            for (int i = 0; i < 2; i++)
                boxes[i] = new PNSkillMeleeHitbox(c, caster, PNSkillValues.Parse(p["hits"][i]["value"]), PNDamage.ParseIFrameDuration((JObject)p["hits"][i]), canCrit, i);
            if (p["thrust"] is JObject thrust)
            {
                hasThrust = true; thrustWindup = thrust["windup"].Value<float>(); lockBefore = thrust["lockBefore"].Value<float>();
                boxes[2] = new PNSkillMeleeHitbox(c, caster, PNSkillValues.Parse(thrust["value"]), PNDamage.ParseIFrameDuration(thrust), canCrit, 2);
                thrustLength = boxes[2].ScaleLength(thrust["length"].Value<float>()); thrustWidth = boxes[2].ScaleLength(thrust["width"].Value<float>());
            }
            radius = boxes[0].ScaleLength(radius); thickness = boxes[0].ScaleLength(thickness);
        }
        catch { Dispose(); throw; }
    }
    public override void Perform(PNSkillActionContext c) { }
    private static Vector3 Flat(Vector3 v, Vector3 fallback) { v.y = 0; return v.sqrMagnitude < 1e-6f ? fallback : v.normalized; }
    private void Sweep(int index, Vector3 direction)
    {
        swept[index] = true;
        var origin = context.Skill.transform.position + Vector3.up * .3f;
        // The hitbox service samples and applies in Authority, reports in Predicted and does nothing in Observed. The extra rule keeps the enemy's live target checks (same world, able to act).
        boxes[index].Open(EveHitboxShape.Sector(radius, thickness, angle), origin, radius, 0, (point, outcome) => { },
            target => !target.IsDead && PNWorldGameplay.CanTarget(context.Skill, target));
        boxes[index].Sample(EveHitboxPose.Planar(origin, direction), age);
    }
    // The strip starts at the body and runs `length` metres along the locked direction, `width` wide.
    private void Thrust()
    {
        thrusted = true;
        var origin = context.Skill.transform.position + Vector3.up * .3f + third * (thrustLength * .5f);
        boxes[2].Open(EveHitboxShape.Box(new Vector3(thrustLength, thickness, thrustWidth)), origin, .5f * new Vector2(thrustLength, thrustWidth).magnitude, 0, (point, outcome) => { },
            target => !target.IsDead && PNWorldGameplay.CanTarget(context.Skill, target));
        boxes[2].Sample(EveHitboxPose.Planar(origin, third), age);
    }
    private void AimThrust(bool final)
    {
        var target = FirstTarget();
        if (target != null) third = Flat(target.transform.position - context.Skill.transform.position, third);
        context.Present(PNStarkeeperSweepView.ThrustFact, third.x, third.z, final ? 1d : 0d);
    }
    private PNStat FirstTarget()
    {
        foreach (var target in context.Targets ?? Array.Empty<PNStat>()) if (target != null && target.IsReady && !target.IsDead) return target;
        return null;
    }
    // Drives the forward step of sweep `index` (hit at `hitTime`): opens it when the window starts, moves by the fraction of the window that has passed, closes it at the hit.
    private void Step(int index, float hitTime)
    {
        if (stepped[index] || cancelOwner == null) return;
        float from = hitTime - stepSeconds;
        if (age < from) return;
        if (!stepOpen)
        {
            var target = FirstTarget(); var self = context.Skill.transform.position;
            if (target == null || !context.Skill.Controls.IsAllowed(stepPermission)) { stepped[index] = true; return; }
            var toward = target.transform.position - self; toward.y = 0; float distance = toward.magnitude;
            stepAmount = Mathf.Min(stepDistance, Mathf.Max(0f, distance - stopDistance)); stepDone = 0f;
            if (stepAmount < .001f || distance < 1e-4f) { stepped[index] = true; return; }
            stepDirection = toward / distance;
            try { motor = new PNBodyMotion(context.Skill.GetComponent<PNMove>(), stepPermission, stepCollision, false, cancelOwner); }
            catch (InvalidOperationException) { motor = null; stepped[index] = true; return; }     // no local motion rights (a replica or a held body): the sweep still happens in place
            stepOpen = true;
        }
        float fraction = Mathf.Clamp01((age - from) / stepSeconds);
        if (motor != null && motor.CanWrite && fraction > stepDone) { motor.Step(stepDirection * (stepAmount * (fraction - stepDone))); stepDone = fraction; }
        if (motor != null && motor.Waiting) return;
        if (fraction >= 1f || motor == null || !motor.CanWrite) CloseStep(index);
    }
    private void CloseStep(int index) { stepped[index] = true; stepOpen = false; motor?.Dispose(); motor = null; }
    private Vector3 Reaim()
    {
        foreach (var target in context.Targets ?? Array.Empty<PNStat>())
        {
            if (target == null || !target.IsReady || target.IsDead) continue;
            var want = Flat(target.transform.position - context.Skill.transform.position, first);
            float turn = Mathf.Clamp(Vector3.SignedAngle(first, want, Vector3.up), -maxReaim, maxReaim);
            return Quaternion.AngleAxis(turn, Vector3.up) * first;
        }
        return first;
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        if (!swept[0]) Step(0, windup);
        if (!swept[0] && age >= windup) Sweep(0, first);
        if (!reaimed && age >= windup + reaimAt)
        {
            reaimed = true; second = Reaim(); context.Present(PNStarkeeperSweepView.AimFact, second.x, second.z);     // the one decision the picture needs
        }
        if (!swept[1] && reaimed) Step(1, windup + gap);
        if (!swept[1] && age >= windup + gap) Sweep(1, second);
        if (ended) return true;                                                    // a hit ended the cast
        if (hasThrust && swept[1])
        {
            float hitAt = windup + gap + thrustWindup;
            if (!warned) { warned = true; third = second; AimThrust(false); }
            if (!locked && age >= hitAt - lockBefore) { locked = true; AimThrust(true); }
            if (!thrusted && age >= hitAt) Thrust();
            return age >= hitAt + recovery;
        }
        return age >= windup + gap + recovery;
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose()
    {
        if (ended) return; ended = true;
        foreach (var box in boxes) box?.Dispose();
        motor?.Dispose(); motor = null;
        context = null;
    }
}
#else
// Standalone validates registered schemas; Unity-only rendering/physics execute in native checks.
public sealed class PNStarkeeperSweepAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarkeeperCombatContent.ValidateSweep(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarkeeperStarPointAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarkeeperCombatContent.ValidateStarPoint(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
#endif
