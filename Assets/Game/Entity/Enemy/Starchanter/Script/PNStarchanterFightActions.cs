#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The Starchanter's blows with the fork (`starchanter_strike` has one, `starchanter_combo` three, `starchanter_leap` one). Each blow falls at its registered moment over an area on the floor: a sector in front of the body,
// or a circle around a point in front of it. `lockBefore` seconds before a blow its place and direction are chosen toward the target and stay, so stepping out of the shown area is always enough; once the cast has begun the
// blows come to the end, whoever ran away. A blow with a `step` carries the body toward the target in the last `motion.duration` seconds before it (`stop` short of the target, never into a wall, on the spot when the
// floor does not allow it): the shared trajectory motion, which leaves the body vulnerable and stunnable all the way, and a stun ends the cast and the blows to come.
// Presented for the picture: `aim` [index, x, y, z, direction x, direction z, locked]. The first blow is presented once, when it locks (before that a view uses the cast's direction and position), the others also when
// their warning begins. Damage and scale are captured when the cast begins; the hitbox service decides by mode whether anything is dealt. This Action draws nothing.
public sealed class PNStarchanterStrikesAction : PNAgentTrajectoryAction
{
    private sealed class Blow
    {
        public float At, LockAt, StepAt, Radius, Height, Angle, Forward, Stop, Reach; public bool Hop; public JToken Motion; public PNSkillMeleeHitbox Box;
        public bool Warned, Locked, Stepping, Arrived; public Vector3 Point, Direction;
    }
    private const float Early = 1e-5f;
    private PNSkillActionContext cast; private Blow[] blows = Array.Empty<Blow>(); private int next, steps; private float age, endAt; private bool ended; private Vector3 heading;
    protected override bool MovesAtStart => false;
    protected override int Legs(PNSkillActionContext value) => steps;
    protected override JToken MotionPayload(PNSkillActionContext value) => blows[next].Motion;
    protected override float MotionDistance(float configured, Vector3 origin, Vector3 anchor) { var d = anchor - origin; d.y = 0; return Mathf.Min(configured, d.magnitude); }
    public override void Start(PNSkillActionContext c)
    {
        if (ended || cast != null) throw new InvalidOperationException("Fresh cast required");
        PNStarchanterCombatContent.ValidateStrikes(c.Data.Action, c.Registry);
        if (!c.Direction.HasValue) throw new InvalidOperationException("Direction required");
        base.Start(c);                                           // stands still: every motion is a blow's step
        cast = c; var caster = c.Skill.GetComponent<PNStat>(); var p = c.Data.Action.Perform; var list = (JArray)p["blows"];
        heading = PNEnemyCast.Planar(c.Direction.Value); if (heading == Vector3.zero) heading = Vector3.forward; PNEnemyCast.Face(c, null, heading);
        blows = new Blow[list.Count]; float at = 0f;
        for (int i = 0; i < blows.Length; i++)
        {
            var data = (JObject)list[i]; float Number(string key) => data[key].Value<float>(); at += Number("after");
            var box = new PNSkillMeleeHitbox(c, caster, PNSkillValues.Parse(data["value"]), PNDamage.ParseIFrameDuration(data), data["canCrit"].Value<bool>(), i, PNSkillEffect.Ids(data["tags"]));
            var blow = blows[i] = new Blow { At = at, LockAt = at - Number("lockBefore"), Angle = Number("angle"), Forward = Number("forward"), Box = box, Radius = box.ScaleLength(Number("radius")), Height = box.ScaleLength(Number("height")), Arrived = true };
            if (!(data["step"] is JObject step)) continue;
            steps++; blow.Arrived = false; blow.Motion = step["motion"]; blow.Stop = step["stop"].Value<float>(); blow.Reach = blow.Motion["distance"].Value<float>(); blow.StepAt = at - blow.Motion["duration"].Value<float>();
            blow.Hop = blow.Motion["kind"].Value<string>() == nameof(PNTrajectoryKind.Hop);
        }
        endAt = at + p["recovery"].Value<float>();
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        while (next < blows.Length)
        {
            var blow = blows[next];
            if (!blow.Warned) { blow.Warned = true; if (next > 0 && age < blow.LockAt - Early) { Aim(blow); Tell(blow, false); } }
            if (!blow.Locked) { if (age < blow.LockAt - Early) return false; Lock(blow); if (ended) return true; }
            if (!Step(blow, dt)) return ended;                       // the blow waits for the body
            if (age < blow.At - Early) return false;
            next++; Hit(blow); if (ended) return true;               // the hit ended the cast
        }
        return age >= endAt;
    }
    // Where the blow falls as things stand now: toward the target, a step closer when it has one.
    private void Aim(Blow blow)
    {
        var from = cast.Skill.transform.position; var target = PNEnemyCast.Target(cast); var delta = target != null ? target.transform.position - from : Vector3.zero; delta.y = 0; float distance = delta.magnitude;
        if (distance > .05f) heading = delta / distance;
        float length = blow.Motion != null && target != null ? PNEnemyCast.JumpLength(cast.Skill, heading, Mathf.Max(0f, distance - blow.Stop), blow.Reach) : 0f;
        blow.Direction = heading; blow.Point = from + heading * length;
    }
    private void Lock(Blow blow)
    {
        blow.Locked = true; Aim(blow); var from = cast.Skill.transform.position;
        if (blow.Motion != null)
        {
            bool stays = (blow.Point - from).sqrMagnitude < .0004f; blow.Arrived = stays && !blow.Hop || !StartNextLeg(heading, blow.Point);
            if (blow.Arrived) { blow.Point = from; if (blow.Hop) blow.Arrived = !StartNextLeg(heading, from); }      // no floor on the way: it hops where it stands, or only strikes
        }
        PNEnemyCast.Face(cast, null, heading); Tell(blow, true);
    }
    private void Tell(Blow blow, bool locked) => cast.Present(PNStarchanterStrikesView.AimFact, Array.IndexOf(blows, blow), blow.Point.x, blow.Point.y, blow.Point.z, blow.Direction.x, blow.Direction.z, locked ? 1d : 0d);
    // False while the body is still on its way at the moment of the blow, or when the motion ended the cast.
    private bool Step(Blow blow, float dt)
    {
        if (blow.Arrived || age < blow.StepAt - Early) return true;
        float forward = blow.Stepping ? dt : Mathf.Clamp(age - blow.StepAt, 0f, dt); blow.Stepping = true;
        if (!base.AdvanceAuxiliary(forward)) return age < blow.At - Early;
        blow.Arrived = true; if (!ended) ReleaseMotion(); return !ended;
    }
    private void Hit(Blow blow)
    {
        var owner = cast.Skill; var center = blow.Point + blow.Direction * blow.Forward + Vector3.up * .3f; bool round = blow.Angle >= 360f;
        blow.Box.Open(round ? EveHitboxShape.Cylinder(blow.Radius, blow.Height) : EveHitboxShape.Sector(blow.Radius, blow.Height, blow.Angle), center, blow.Radius, 0, null, target => target.IsReady && !target.IsDead && PNWorldGameplay.CanTarget(owner, target));
        blow.Box.Sample(EveHitboxPose.Planar(center, blow.Direction), age);
    }
    public override void Dispose()
    {
        if (!ended) { ended = true; foreach (var blow in blows) blow?.Box?.Dispose(); cast = null; }
        base.Dispose();
    }
}

// The throw (Sidus): the arm goes back for `windup` seconds, the fork leaves toward the place where the target stood `lockBefore` seconds before that (at most `range` away, never past a wall), goes through whoever is on its
// way, stands in the floor there and rings `fuse` seconds after it arrived. The flight is the registered projectile with its launch `distance`, the ringing the registered blast, made at the same moment with a `delay` of the flight
// and the fuse, so nothing waits for the projectile. The blast belongs to the owner: a dead Starchanter's fork does not ring.
// Presented for the picture: `aim` [direction x, z] when the place is chosen, `thrown` [x, y, z, seconds of flight] when the fork leaves; the hand is empty until the fork has rung.
public sealed class PNStarchanterThrowAction : PNSkillAction
{
    private const float WallMargin = .25f;                         // the fork stands this far in front of a wall (its box is .4 m wide)
    private PNSkillActionContext context; private PNSkillOperation movementLock, launch, ring; private float age, windup, lockAt, recovery, range, reach, height, fuse; private bool locked, thrown, ended; private Vector3 heading, spot;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarchanterCombatContent.ValidateThrow(c.Data.Action, c.Registry);
        if (!c.Direction.HasValue) throw new InvalidOperationException("Direction required");
        context = c; var p = c.Data.Action.Perform; float Number(string key) => p[key].Value<float>();
        windup = Number("windup"); lockAt = windup - Number("lockBefore"); recovery = Number("recovery"); range = Number("range"); reach = Number("reach"); height = Number("height"); fuse = Number("fuse");
        c.BeginAction(); movementLock = CreateOperation(c, EveId.Parse("base:lock_movement")); movementLock.Execute(c, null);
        Aim();
    }
    public override void Perform(PNSkillActionContext c) { }
    private void Aim()
    {
        var from = context.Skill.transform.position; var target = PNEnemyCast.Target(context); heading = PNEnemyCast.Aim(context, target); if (heading == Vector3.zero) heading = Vector3.forward;
        float distance = range; if (target != null) { var delta = target.transform.position - from; delta.y = 0; distance = Mathf.Min(range, delta.magnitude); }
        spot = from + heading * distance; PNEnemyCast.Face(context, null, heading);
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        if (!locked && age >= lockAt - 1e-5f) { locked = true; Aim(); context.Present(PNStarchanterThrowView.AimFact, heading.x, heading.z); }
        if (!thrown && age >= windup - 1e-5f) { thrown = true; Throw(); }
        return ended || age >= windup + recovery;
    }
    private void Throw()
    {
        var c = context; var p = c.Data.Action.Perform; var caster = c.Skill.GetComponent<PNStat>(); var from = c.Skill.transform.position; var way = spot - from; way.y = 0; float whole = way.magnitude;
        if (c.Skill.gameObject.scene.GetPhysicsScene().Raycast(from + Vector3.up * height, heading, out var wall, whole + WallMargin, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore)) whole = Mathf.Min(whole, wall.distance - WallMargin);
        whole = Mathf.Max(.1f, whole); float start = Mathf.Min(reach, whole - .05f), flown = whole - start; var landing = from + heading * whole;
        var shot = (JObject)p["shot"].DeepClone(); shot["input"] = new JObject { ["distance"] = (double)flown };
        // The seconds of the flight, with the factor the launch below takes from the same stats.
        var definition = c.Registry.Instances().GetEffectiveKind<PNProjectileDefinition>(EveId.Parse(shot["projectileId"].Value<string>()));
        double speed = ((JObject)definition.Payload)["speed"].Value<double>() * PNProjectileLaunch.FromSource(definition.Id, shot["input"], PNCombatSource.Capture(caster), caster.TargetLayers).SpeedFactor, flight = flown / Math.Max(.01, speed);
        var muzzle = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, from + heading * start + Vector3.up * height);
        launch = CreateOperation(muzzle, PNProjectileGameplayContent.CreateProjectile); launch.Execute(muzzle, shot);
        var floor = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, landing);
        ring = CreateOperation(floor, PNBlastGameplayContent.CreateBlast);
        ring.Execute(floor, new JObject { ["blastId"] = PNStarchanterCombatContent.ForkBlast.ToString(), ["dependency"] = nameof(PNBlastDependency.Owner), ["input"] = PNStarchanterCombatContent.BlastInput((JObject)p["blast"], flight + fuse, fuse, Math.Round(Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg, 2)) });
        c.Present(PNStarchanterThrowView.ThrownFact, landing.x, landing.y, landing.z, flight);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }      // a fork already thrown flies on and rings
    public override void Dispose()
    {
        if (ended) return; ended = true;
        launch?.Dispose(); ring?.Dispose(); movementLock?.Dispose(); launch = ring = movementLock = null; context = null;
    }
}
#else
// Standalone validates registered schemas; Unity-only physics and rendering execute in native checks.
public sealed class PNStarchanterStrikesAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarchanterCombatContent.ValidateStrikes(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarchanterThrowAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarchanterCombatContent.ValidateThrow(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
#endif
