#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Tạo sao: the owner stands still for `cast` seconds, then makes one star (a dependent summon, see PNStarforgerStarSummon) in the first free slot around it. A stun cancels the cast before the star exists;
// a star that already exists is not touched. With every slot taken nothing is made (the behavior does not cast then).
// The pictures of both Actions are views placed by the run's age (PNStarforgerViews.cs); these Actions draw nothing and keep only the physical result (Slam presents `land`).
public sealed class PNStarforgerStarAction : PNSkillAction
{
    private PNSkillActionContext context; private float age, cast, recovery; private bool made, ended;
    private PNStat target;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarforgerCombatContent.ValidateStar(c.Data.Action, c.Registry);
        context = c; var p = c.Data.Action.Perform; cast = p["cast"].Value<float>(); recovery = p["recovery"].Value<float>();
        c.BeginAction();
        target = PNEnemyCast.Target(c); PNEnemyCast.Face(c, null, PNEnemyCast.Aim(c, target));
    }
    public override void Perform(PNSkillActionContext c) { }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        if (!made && age >= cast) { made = true; Make(); }
        return age >= cast + recovery;
    }
    private void Make()
    {
        var c = context; var p = c.Data.Action.Perform; var caster = c.Skill.GetComponent<PNStat>(); var skill = c.Skill.GetComponent<PNStarforgerSkill>();
        int max = p["maxStars"].Value<int>(); int slot = PNStarforgerPlanner.FirstFreeSlot(skill != null ? skill.UsedSlots(max) : new bool[max], max);
        if (slot < 0) return;                                      // all slots taken meanwhile: nothing is made
        var offset = PNStarforgerPlanner.SlotOffset(slot, p["orbit"].Value<float>(), p["slotDegrees"].Value<float>());
        var origin = caster.transform.position; var delta = new Vector3(offset.X, 0, offset.Z); float length = delta.magnitude;
        // a wall between the owner and the slot shortens the offset so the star never hangs inside it
        var hits = new RaycastHit[8]; int n = caster.gameObject.scene.GetPhysicsScene().Raycast(origin + Vector3.up * .2f, delta / length, hits, length, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++) length = Mathf.Min(length, Mathf.Max(0f, hits[i].distance - .15f));
        var spot = origin + delta.normalized * length;
        // The star is a summon of the caster in this slot's group (one per slot; a second one for a taken slot is refused), hung at the spot as an offset from the caster.
        var summon = (JObject)p["summon"].DeepClone(); summon["group"] = PNStarforgerCombatContent.SlotGroup(slot); summon["limit"] = 1; summon["whenFull"] = "reject";
        var shift = spot - origin; summon["offset"] = new JArray(shift.x, shift.y, shift.z);
        using (var create = CreateOperation(c, PNStarforgerCombatContent.CreateSummon)) create.Execute(c, summon);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }      // a star already made belongs to the manager and stays
    public override void Dispose()
    {
        if (ended) return; ended = true;
        target = null; context = null;
    }
}

// Nhảy và nện: the owner crouches `crouch` seconds on the spot (the landing ring is shown from the first moment, the stun still cancels this part), then jumps along the registered Hop to the landing
// the behavior chose, invulnerable and immune to control for exactly the flight (the hit hook blocks every damage, a lease refuses every control Buff), every star shoots one bolt toward the landing at
// take-off, and on landing the registered slam Operation hits everything of the owner's target layers in the radius. Then it rests `recovery`. Every way out releases the invulnerability and the lease.
// With `hammers` in the payload (the Sidus form) it hammers the spot of the landing again, each time `after` seconds later and in its own circle, through the same Operation (hit index 1, 2...); it stands there
// and can be stunned, which ends the cast and the hammers to come. `recovery` counts from the last one. A jump that never landed has none.
// The last hammer may have a `step`: `lockBefore` seconds before its blow the place is chosen (toward the target, `stop` short of it, at most the hop's distance, never into a wall; the spot itself when it cannot go)
// and presented (`step`), and in the hop's own seconds the body goes there. It is not the jump that opens the skill: it can be hurt and stunned through it, and the stars do not shoot.
public sealed class PNStarforgerSlamAction : PNAgentTrajectoryAction
{
    private PNSkillActionContext cast; private PNStat caster; private PNStarforgerSkill skill;
    private PNSkillOperation hitOperation;
    private PNSkillMeleeHitbox hitbox; private float hitRadius, hitHeight;
    private float crouch, recovery, hopSeconds, age, recoverAge; private bool flying, landed, slammed, ended; private Vector3 landing;
    private PNSkillMeleeHitbox[] hammers = Array.Empty<PNSkillMeleeHitbox>(); private float[] hammerAt, hammerRadius, hammerHeight; private int nextHammer; private readonly List<PNSkillOperation> hammered = new List<PNSkillOperation>();
    private JObject step; private float stepLock, stepSeconds, stepStop, stepReach; private bool stepAimed, stepping, stepDone; private Vector3 stepTo, heading;
    private Action<PNDamageGate> block; private PNBuffImmunityLease lease;
    private static JObject StepOf(PNSkillActionContext c) => (c.Data.Action.Perform["hammers"] as JArray)?.Last?["step"] as JObject;
    protected override JToken MotionPayload(PNSkillActionContext value) => stepAimed ? StepOf(value)["hop"] : value.Data.Action.Perform["hop"];
    protected override int Legs(PNSkillActionContext value) => StepOf(value) != null ? 2 : 1;
    protected override float MotionDistance(float configured, Vector3 origin, Vector3 anchor) { var d = anchor - origin; d.y = 0; return Mathf.Min(configured, d.magnitude); }
    public override void Start(PNSkillActionContext c)
    {
        if (ended) throw new InvalidOperationException("Fresh cast required");
        PNStarforgerCombatContent.ValidateSlam(c.Data.Action, c.Registry);
        if (!c.Position.HasValue || !c.Direction.HasValue) throw new InvalidOperationException("Landing and direction required");
        base.Start(c);                                           // reads the hop schema, locks movement, checks the floor and the navigation along the jump
        cast = c; landing = c.Position.Value; var p = c.Data.Action.Perform;
        crouch = p["crouch"].Value<float>(); recovery = p["recovery"].Value<float>(); hopSeconds = p["hop"]["duration"].Value<float>();
        caster = c.Skill.GetComponent<PNStat>(); skill = c.Skill.GetComponent<PNStarforgerSkill>();
        heading = PNEnemyCast.Planar(c.Direction.Value); PNEnemyCast.Face(c, null, heading);
        // The warning ring is the view's (sized by melee_scale like this hit). The hitbox is the first committed shape: scale and damage are captured now (melee_scale), and the hit at the landing uses the same numbers.
        // The damage service decides by mode whether real damage exists; this Action never checks authority.
        var hit = p["hit"];
        hitbox = new PNSkillMeleeHitbox(c, caster, PNSkillValues.Parse(hit["value"]), 0d, hit["canCrit"].Value<bool>(), 0, PNSkillEffect.Ids(hit["tags"]));
        hitRadius = hitbox.ScaleLength(hit["radius"].Value<float>()); hitHeight = hitbox.ScaleLength(hit["height"].Value<float>());
        if (!(p["hammers"] is JArray more)) return;
        step = StepOf(c); if (step != null) { stepLock = step["lockBefore"].Value<float>(); stepStop = step["stop"].Value<float>(); stepSeconds = step["hop"]["duration"].Value<float>(); stepReach = step["hop"]["distance"].Value<float>(); }
        // Each hammer takes its own capture now, like the landing's.
        hammers = new PNSkillMeleeHitbox[more.Count]; hammerAt = new float[more.Count]; hammerRadius = new float[more.Count]; hammerHeight = new float[more.Count];
        for (int i = 0; i < more.Count; i++)
        {
            var hammer = (JObject)more[i];
            hammers[i] = new PNSkillMeleeHitbox(c, caster, PNSkillValues.Parse(hammer["value"]), PNDamage.ParseIFrameDuration(hammer), hammer["canCrit"].Value<bool>(), i + 1, PNSkillEffect.Ids(hammer["tags"]));
            hammerAt[i] = (i > 0 ? hammerAt[i - 1] : 0f) + hammer["after"].Value<float>();
            hammerRadius[i] = hammers[i].ScaleLength(hammer["radius"].Value<float>()); hammerHeight[i] = hammers[i].ScaleLength(hammer["height"].Value<float>());
        }
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        if (!landed)
        {
            if (Outcome != PNMotionOutcome.Running && !flying) return true;          // the floor check failed at Start: no jump, the cast ends
            age += dt;
            if (age < crouch) return false;
            if (!flying) BeginFlight();
            if (!base.AdvanceAuxiliary(dt)) return false;
            Land();
            return ended || Resting(0f);
        }
        return Resting(dt);
    }
    // After the landing: the hammers at their moments, then the rest.
    private bool Resting(float dt)
    {
        recoverAge += dt;
        if (!slammed || hammers.Length == 0) return recoverAge >= recovery;
        while (nextHammer < hammers.Length)
        {
            bool steps = step != null && nextHammer == hammers.Length - 1; if (steps && !Stepped(dt)) return ended;
            if (recoverAge < hammerAt[nextHammer] - 1e-5f) break;
            int i = nextHammer++; var operation = CreateOperation(cast, PNStarforgerCombatContent.SlamHit); hammered.Add(operation);
            if (operation is PNStarforgerSlamHitOperation hit) hit.Bind(hammers[i], steps ? stepTo : landing, hammerRadius[i], hammerHeight[i]);
            var data = (JObject)cast.Data.Action.Perform["hammers"][i].DeepClone(); data.Remove("after"); data.Remove("iframeDuration"); data.Remove("step"); operation.Execute(cast, data);
            if (ended) return true;                                   // the hit ended the cast
        }
        return recoverAge >= hammerAt[hammerAt.Length - 1] + recovery;
    }
    // The step before the last hammer. False while the body is on its way: the blow waits for it.
    private bool Stepped(float dt)
    {
        float blow = hammerAt[hammerAt.Length - 1]; if (recoverAge < blow - stepLock - 1e-5f) return true;
        if (!stepAimed)
        {
            stepAimed = true; var from = cast.Skill.transform.position; var target = PNEnemyCast.Target(cast); var delta = target != null ? target.transform.position - from : Vector3.zero; delta.y = 0; float distance = delta.magnitude;
            if (distance > .05f) heading = delta / distance;
            float length = PNEnemyCast.JumpLength(cast.Skill, heading, Mathf.Max(0f, distance - stepStop), stepReach); stepTo = new Vector3(from.x, landing.y, from.z) + heading * length;
            if (!StartNextLeg(heading, stepTo)) { stepTo = new Vector3(from.x, landing.y, from.z); stepDone = !StartNextLeg(heading, stepTo); }      // no floor on the way: it hops where it stands, or only hammers
            PNEnemyCast.Face(cast, null, heading); cast.Present(PNStarforgerSlamView.StepFact, stepTo.x, stepTo.y, stepTo.z);
        }
        float start = blow - stepSeconds; if (stepDone || recoverAge < start - 1e-5f) return true;
        float forward = stepping ? dt : Mathf.Clamp(recoverAge - start, 0f, dt); stepping = true;
        if (!base.AdvanceAuxiliary(forward)) return false;
        stepDone = true; if (!ended) ReleaseMotion(); return !ended;
    }
    private void BeginFlight()
    {
        flying = true;
        block = gate => gate.Block(); if (caster != null) caster.BeforeDamage += block;
        { var ids = PNEnemyCast.ControlBuffIds(cast.Registry); if (ids.Length > 0) lease = cast.GrantImmunity(ids); }
        skill?.FireStarsToward(landing);
    }
    private void EndFlight()
    {
        if (block != null) { if (caster != null) caster.BeforeDamage -= block; block = null; }
        if (lease != null) { lease.Dispose(); lease = null; }
    }
    private void Land()
    {
        landed = true; EndFlight();
        slammed = Outcome == PNMotionOutcome.Completed || Outcome == PNMotionOutcome.Blocked;
        cast.Present(PNStarforgerSlamView.LandFact, slammed ? 1d : 0d);
        if (slammed)
        {
            hitOperation = CreateOperation(cast, PNStarforgerCombatContent.SlamHit); if (hitOperation is PNStarforgerSlamHitOperation slam) slam.Bind(hitbox, landing, hitRadius, hitHeight); hitOperation.Execute(cast, cast.Data.Action.Perform["hit"]);
        }
    }
    public override void Dispose()
    {
        if (!ended)
        {
            ended = true; EndFlight();
            hitOperation?.Dispose(); hitOperation = null; hitbox?.Dispose(); hitbox = null;
            foreach (var operation in hammered) operation.Dispose(); hammered.Clear(); foreach (var hammer in hammers) hammer?.Dispose(); cast = null; caster = null; skill = null;
        }
        base.Dispose();
    }
}

// Đập sao (Sidus): the owner forges `stars` stars in `forge` seconds, then hits them away one by one, one every `interval` seconds, at the target. The stars are pictures until they are hit; a hit star is the ordinary
// registered projectile. For each one the Action presents where it goes (`aim`: which star, direction, 1 once it is locked), first when the star comes forward and again when the direction locks, so the target has
// that last moment to step aside. A stun ends the cast and the stars not hit yet are gone; with nobody left to aim at it stops hitting and rests.
public sealed class PNStarforgerStrikeStarsAction : PNSkillAction
{
    private PNSkillActionContext context; private readonly List<PNSkillOperation> shots = new List<PNSkillOperation>();
    private float age, forge, interval, ready, lockBefore, reach, height, recovery, endAt; private int stars, next, step; private Vector3 aim; private bool ended;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarforgerCombatContent.ValidateStrikeStars(c.Data.Action, c.Registry);
        context = c; var p = c.Data.Action.Perform; float Number(string key) => p[key].Value<float>();
        forge = Number("forge"); interval = Number("interval"); ready = Number("ready"); lockBefore = Number("lockBefore"); reach = Number("reach"); height = Number("height"); recovery = Number("recovery"); stars = p["stars"].Value<int>();
        endAt = forge + interval * stars + recovery;
        c.BeginAction();
        aim = PNEnemyCast.Aim(c, PNEnemyCast.Target(c)); PNEnemyCast.Face(c, null, aim);
    }
    public override void Perform(PNSkillActionContext c) { }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        while (!ended && next < stars)
        {
            float at = forge + interval * (next + 1), due = step == 0 ? at - ready : step == 1 ? at - lockBefore : at;
            if (age < due - 1e-5f) break;
            if (step < 2) { if (!Aim(step == 1)) { next = stars; endAt = age + recovery; break; } step++; }
            else { step = 0; int star = next++; Strike(star); }
        }
        return ended || age >= endAt;
    }
    private bool Aim(bool locked)
    {
        var target = PNEnemyCast.Target(context); if (target == null) return false;
        aim = PNEnemyCast.Aim(context, target); PNEnemyCast.Face(context, null, aim);
        context.Present(PNStarforgerStrikeView.AimFact, next, aim.x, aim.z, locked ? 1d : 0d);
        return true;
    }
    // The star leaves from in front of the body; a target standing closer than that is not passed over, and a wall closer than that keeps it on this side.
    private void Strike(int star)
    {
        var from = context.Skill.transform.position + Vector3.up * height; float free = reach; var target = PNEnemyCast.Target(context);
        if (target != null) { var gap = target.transform.position - context.Skill.transform.position; gap.y = 0; free = Mathf.Min(free, gap.magnitude); }
        if (context.Skill.gameObject.scene.GetPhysicsScene().Raycast(from, aim, out var wall, reach + .2f, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore)) free = Mathf.Clamp(wall.distance - .2f, 0f, free);
        var shot = new PNSkillActionContext(context.Skill, context.SkillId, context.Data, context.Registry, context.Targets, aim, context.Invocation, false, from + aim * free);
        var launch = CreateOperation(shot, PNProjectileGameplayContent.CreateProjectile); shots.Add(launch); launch.Execute(shot, context.Data.Action.Perform["shot"]);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }      // a star already hit belongs to the projectile manager and flies on
    public override void Dispose()
    {
        if (ended) return; ended = true;
        foreach (var shot in shots) shot.Dispose(); shots.Clear(); context = null;
    }
}

// The slam's damage: everything of the caster's TargetLayers whose body touches the cylinder (`radius` x melee_scale, within `height` of the landing) takes the damage prepared once from the caster's stats.
// The Action builds the melee hitbox (the damage capture and the scale) when the telegraph appears (D6); the Operation only fires it at the landing. The hitbox service decides by mode whether anything is dealt.
public sealed class PNStarforgerSlamHitOperation : PNSkillOperation
{
    private bool executed; private PNSkillMeleeHitbox hitbox; private Vector3 center; private float radius, height;
    internal void Bind(PNSkillMeleeHitbox hitbox, Vector3 center, float radius, float height) { this.hitbox = hitbox; this.center = center; this.radius = radius; this.height = height; }
    public override void Execute(PNSkillActionContext c, JToken data)
    {
        if (executed) throw new InvalidOperationException("Slam already spent"); executed = true;
        if (c.Mode != PNSkillMode.Authority) return; // the hitbox is the authority's
        if (hitbox == null) throw new InvalidOperationException("Slam needs the Action's hitbox.");
        hitbox.Open(EveHitboxShape.Cylinder(radius, height * 2f), center, radius, 0, null, target => target.IsReady && !target.IsDead && PNWorldGameplay.CanTarget(c.Skill, target));
        hitbox.Sample(EveHitboxPose.Planar(center, Vector3.forward), 0d);
    }
}
#else
// Standalone validates registered schemas; Unity-only rendering/physics execute in native checks.
public sealed class PNStarforgerSlamAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarforgerCombatContent.ValidateSlam(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarforgerStarAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarforgerCombatContent.ValidateStar(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarforgerStrikeStarsAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarforgerCombatContent.ValidateStrikeStars(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarforgerIngotProjectile { }
public sealed class PNStarforgerSlamHitOperation : PNSkillOperation
{ public override void Execute(PNSkillActionContext c, Newtonsoft.Json.Linq.JToken p) { PNStarforgerCombatContent.ValidateSlamHit(p, c.Registry); } }
public sealed class PNStarforgerBoltProjectile { }
#endif
