#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The three forms of the Sidus Starreaper's scythe skill (PNStarreaperScytheContent has the numbers and which form is what). They can be hit and stunned all the way; a stun ends the cast.
//
// The moon cut: it dissolves for `dissolve` seconds, stands `stand` metres from its target on its own side of him (nearer where that has no room, or where it is), raises the scythe for `windup` and cuts the air every `interval`
// seconds. Each cut aims again and sends one blade: `sides` metres beside the line to him, one after the other, and the last one upright, straight at him. A blade that has left flies on whatever happens to its owner.
// Presented for the picture: `appear` [x, y, z, direction x, z] and `cut` [index, direction x, z].
public sealed class PNStarreaperMoonCutAction : PNSkillAction
{
    private const float Early = 1e-5f; private static readonly float[] Sides = { 0f, 30f, -30f, 60f, -60f, 90f, -90f }, Nearer = { 1f, .8f, .6f };
    private readonly List<PNSkillOperation> made = new List<PNSkillOperation>(); private PNSkillActionContext context; private PNSkillOperation movementLock; private PNStarreaperCutTimes times; private float[] sides;
    private float age; private int next; private bool there, ended; private Vector3 heading;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarreaperScytheContent.ValidateMoonCut(c.Data.Action, c.Registry); if (!c.Direction.HasValue) throw new InvalidOperationException("Direction required");
        context = c; var p = (JObject)c.Data.Action.Perform; times = PNStarreaperScytheContent.CutTimes(p); sides = PNStarreaperScytheContent.CutSides(p);
        heading = PNEnemyCast.Aim(c, PNEnemyCast.Target(c)); if (heading == Vector3.zero) heading = Vector3.forward;
        c.BeginAction(); movementLock = CreateOperation(c, EveId.Parse("base:lock_movement")); movementLock.Execute(c, null); PNEnemyCast.Face(c, null, heading);
    }
    public override void Perform(PNSkillActionContext c) { }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true; age += dt;
        if (!there) { if (age < times.Appear - Early) return false; there = true; Appear(); if (ended) return true; }
        while (next < times.Count && age >= times.Cut(next) - Early) { Send(next++); if (ended) return true; }
        return age >= times.End;
    }
    private void Appear()
    {
        var c = context; var at = c.Skill.transform.position; var target = PNEnemyCast.Target(c); var move = c.Skill.GetComponent<PNMove>(); float stand = c.Data.Action.Perform["stand"].Value<float>();
        if (target != null)
        {
            var center = target.transform.position; center.y = at.y; var way = PNEnemyCast.Planar(at - center); if (way == Vector3.zero) way = -heading;
            if (move != null) foreach (float part in Nearer)
            {
                if (!PNEnemyCast.Beside(c, center, way, stand * part, Sides, true, out var spot)) continue;
                try { move.RelocateToPoint(new Vector2(spot.x, spot.z)); at = spot; } catch (InvalidOperationException error) { Debug.LogException(error, c.Skill); }
                break;
            }
            if (ended) return; var toward = PNEnemyCast.Planar(center - at); if (toward != Vector3.zero) heading = toward;
        }
        PNEnemyCast.Face(c, null, heading); c.Present(PNStarreaperMoonCutView.AppearFact, at.x, at.y, at.z, heading.x, heading.z);
    }
    private void Send(int index)
    {
        var c = context; var p = c.Data.Action.Perform; var target = PNEnemyCast.Target(c); if (target != null) heading = PNEnemyCast.Aim(c, target); bool last = index >= sides.Length;
        PNEnemyCast.Face(c, null, heading); c.Present(PNStarreaperMoonCutView.CutFact, index, heading.x, heading.z);
        var shot = (JObject)p[last ? "last" : "wide"].DeepClone(); if (!last) { var input = shot["input"] as JObject ?? new JObject(); input["aside"] = sides[index]; shot["input"] = input; }
        var from = c.Skill.transform.position + heading * PNStarreaperCutWay.Ahead + Vector3.Cross(Vector3.up, heading) * (last ? 0f : sides[index]) + Vector3.up * PNStarreaperCutWay.Lift;
        var muzzle = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, from);
        var launch = CreateOperation(muzzle, PNProjectileGameplayContent.CreateProjectile); made.Add(launch); launch.Execute(muzzle, shot);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose()
    { if (ended) return; ended = true; foreach (var operation in made) operation?.Dispose(); made.Clear(); movementLock?.Dispose(); movementLock = null; context = null; }
}

// The eclipse: a registered blast, a disc over its target whose middle lies `aside` metres from him, so that one edge is near. That edge is on a side where there is floor to stand on and no wall between, one of eight, rolled.
// It dissolves while the disc spreads, comes out `hover.height` metres above the disc's middle (nearer to its target, or over its own place, where there is no floor to come down on), hangs there, and cuts the whole disc after
// `warning` seconds; `hang` later it falls to the floor, `fall` seconds long, and rests `recovery`. It can be hit and stunned all the way: then the disc goes with the cast and it drops.
// Presented for the picture: `hover` [x, y, z of the floor under it, height, the lit way x, z].
public sealed class PNStarreaperEclipseAction : PNSkillAction, IPNSkillMotionAction
{
    private const float Beyond = .3f, Early = 1e-5f; private static readonly float[] Straight = { 0f }, Near = { 1f, .5f };
    private PNSkillActionContext context; private PNSkillOperation movementLock; private PNCreateBlastOperation blast; private Action cancelOwner; private PNBodyMotion motor;
    private float age, strike, dissolve, height, hang, fall, end, ground; private Vector3 mark, away; private bool there, down, ended;
    public override bool HasAuxiliaryTimeline => true;
    public void BindMovementOwner(Action cancel) { if (context != null || ended) throw new InvalidOperationException("Bind before Start."); cancelOwner = cancel ?? throw new ArgumentNullException(nameof(cancel)); }
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarreaperScytheContent.ValidateEclipse(c.Data.Action, c.Registry); if (!c.Direction.HasValue) throw new InvalidOperationException("Direction required");
        context = c; var p = c.Data.Action.Perform; var hover = p["hover"]; strike = p["warning"].Value<float>(); dissolve = hover["dissolve"].Value<float>(); height = hover["height"].Value<float>(); hang = hover["hang"].Value<float>(); fall = hover["fall"].Value<float>(); end = strike + hang + fall + p["recovery"].Value<float>();
        c.BeginAction(); movementLock = CreateOperation(c, EveId.Parse("base:lock_movement")); movementLock.Execute(c, null); PNEnemyCast.Face(c, null, PNEnemyCast.Aim(c, PNEnemyCast.Target(c)));
    }
    public override void Perform(PNSkillActionContext c)
    {
        var p = (JObject)c.Data.Action.Perform; var target = PNEnemyCast.Target(c); var self = c.Skill.transform.position; mark = target != null ? target.transform.position : self + PNEnemyCast.Aim(c, null) * 2f; mark.y = self.y;
        float aside = p["aside"].Value<float>(), near = p["blast"]["radius"].Value<float>() - aside; var turns = PNStarreaperPlanner.LitTurns(c.Invocation?.Random ?? new PNSkillRandom(0)); float lit = turns[0]; var one = new float[1]; int best = 0;
        // Best is a side whose way out is open and whose middle has a floor to come down on.
        foreach (float turn in turns)
        {
            one[0] = turn; if (!PNEnemyCast.Beside(c, mark, Vector3.forward, near + Beyond, one, true, out _)) continue; bool floorUnder = PNEnemyCast.Beside(c, mark, Quaternion.AngleAxis(turn, Vector3.up) * Vector3.back, aside, Straight, true, out _);
            if (floorUnder || best == 0) { lit = turn; best = floorUnder ? 2 : 1; } if (best == 2) break;
        }
        away = Quaternion.AngleAxis(lit, Vector3.up) * Vector3.back;
        var floor = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, c.Direction, c.Invocation, false, mark + away * aside);
        var operation = CreateOperation(floor, PNBlastGameplayContent.CreateBlast); blast = operation as PNCreateBlastOperation;
        operation.Execute(floor, new JObject { ["blastId"] = PNStarreaperScytheContent.EclipseBlast.ToString(), ["dependency"] = nameof(PNBlastDependency.Action), ["input"] = PNStarreaperScytheContent.EclipseInput(p, lit) });
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true; age += dt; if (age < dissolve - Early) return false;
        if (!there) { there = true; Rise(); if (ended) return true; }
        if (!down)
        {
            float t = Mathf.Clamp01((age - strike - hang) / fall); Lift(height * (1f - t * t)); if (ended) return true;
            if (t >= 1f) { down = true; motor?.Dispose(); motor = null; }
        }
        return age >= end - Early;
    }
    private void Rise()
    {
        var c = context; var move = c.Skill.GetComponent<PNMove>(); var at = c.Skill.transform.position; float aside = c.Data.Action.Perform["aside"].Value<float>(); var hover = c.Data.Action.Perform["hover"]; float up = 0f;
        if (move != null && !PNBodyMotion.ShowsOnly(move, c.Mode))
        {
            foreach (float part in Near)
            {
                if (!PNEnemyCast.Beside(c, mark, away, aside * part, Straight, true, out var spot)) continue;
                try { move.RelocateToPoint(new Vector2(spot.x, spot.z)); at = new Vector3(spot.x, at.y, spot.z); } catch (InvalidOperationException error) { Debug.LogException(error, c.Skill); }
                break;
            }
            if (ended) return; var permission = EveId.Parse(hover["permissionId"].Value<string>());
            if (cancelOwner != null && c.Skill.Controls.IsAllowed(permission))
            {
                try { ground = move.Body.position.y; motor = new PNBodyMotion(move, permission, (PNMotionActorCollision)Enum.Parse(typeof(PNMotionActorCollision), hover["actorCollision"].Value<string>()), true, cancelOwner); up = height; }
                catch (InvalidOperationException) { motor?.Dispose(); motor = null; }                    // it cuts from the floor then
            }
        }
        else up = height;
        PNEnemyCast.Face(c, null, PNEnemyCast.Aim(c, PNEnemyCast.Target(c))); c.Present(PNStarreaperEclipseView.HoverFact, at.x, at.y, at.z, up, -away.x, -away.z); Lift(height);
    }
    // Brings the body to `wanted` metres above the floor it came out over; a write the body does not take now is made up for by the next one.
    private void Lift(float wanted) { if (motor == null || !motor.CanWrite) return; float missing = ground + wanted - motor.Position.y; if (Mathf.Abs(missing) > 1e-4f) motor.Step(Vector3.up * missing); }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); if (blast?.Result?.Handle is PNBlastHandle handle && handle.IsAlive) handle.End(); } finally { Dispose(); } }
    public override void Dispose() { if (ended) return; ended = true; motor?.Dispose(); motor = null; blast?.Dispose(); blast = null; movementLock?.Dispose(); movementLock = null; context = null; }
}

// The rush: a circle of `radius` metres is marked where its target stood when the cast began (nearer, where a wall or the end of the floor is in the way). After `windup` seconds the shared motion takes it there as darkness, hurting
// nobody on the way; `swing` seconds after it has arrived the blade goes once round it and hits everybody in the circle. The registered trail, a thin line, lies under the way it really went from the moment it arrives; it bursts
// by itself and outlives the cast, but not its owner.
// Presented for the picture: `line` [x, y, z, direction x, z, length], once, at the start; `finish` [1 it arrived, 0 it was stopped].
public sealed class PNStarreaperRushAction : PNAgentTrajectoryAction
{
    private const float Least = .3f, Margin = .15f, Early = 1e-5f;
    private PNSkillActionContext context; private PNSkillOperation trail; private PNSkillMeleeHitbox box; private float age, windup, swing, recovery, rested, radius, height; private bool over, struck, disposed; private Vector3 origin, heading; private float length;
    protected override JToken MotionPayload(PNSkillActionContext value) => value.Data.Action.Perform["motion"];
    // To the marked place, as far as there is floor, and up to the first wall.
    protected override float MotionDistance(float configured, Vector3 from, Vector3 anchor)
    {
        var scene = context.Skill.gameObject.scene; var room = scene.GetPhysicsScene(); var d = anchor - from; d.y = 0; float wanted = Mathf.Min(configured, d.magnitude);
        if (room.Raycast(from + Vector3.up * .2f, heading, out var wall, wanted + Margin, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore)) wanted = Mathf.Max(0f, wall.distance - Margin);
        const float Step = .2f; float free = 0f;
        while (free < wanted) { float to = Mathf.Min(wanted, free + Step); var point = from + heading * to; PNWorldFloor.Around(scene, point); if (!room.Raycast(point + Vector3.up * .3f, Vector3.down, out _, .5f, 1 << 13, QueryTriggerInteraction.Ignore)) break; free = to; }
        return length = free;
    }
    public override void Start(PNSkillActionContext c)
    {
        if (disposed) throw new InvalidOperationException("Fresh cast required");
        PNStarreaperScytheContent.ValidateRush(c.Data.Action, c.Registry); if (!c.Position.HasValue || !c.Direction.HasValue) throw new InvalidOperationException("Target position and direction required");
        var p = (JObject)c.Data.Action.Perform; windup = p["windup"].Value<float>(); swing = p["swing"].Value<float>(); recovery = p["recovery"].Value<float>(); context = c; origin = c.Skill.transform.position;
        heading = PNEnemyCast.Planar(c.Direction.Value); if (heading == Vector3.zero) heading = Vector3.forward;
        try
        {
            base.Start(c); box = new PNSkillMeleeHitbox(c, c.Skill.GetComponent<PNStat>(), PNSkillValues.Parse(p["value"]), null, p["canCrit"].Value<bool>(), 0, PNSkillEffect.Ids(p["tags"]));
            radius = box.ScaleLength(p["radius"].Value<float>()); height = box.ScaleLength(p["height"].Value<float>());
        }
        catch { Dispose(); throw; }
        PNEnemyCast.Face(c, null, heading); c.Present(PNStarreaperRushView.LineFact, origin.x, origin.y, origin.z, heading.x, heading.z, length);
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (disposed) return true; if (!over && Outcome != PNMotionOutcome.Running) { over = true; return true; }                     // no floor to go on: the cast is over
        age += dt; if (age < windup - Early) return false;
        if (!over) { over = base.AdvanceAuxiliary(dt); if (disposed) return true; if (over) Arrive(); return disposed; }
        rested += dt; if (!struck && rested >= swing - Early) { struck = true; Swing(); if (disposed) return true; }                       // the hit may have ended the cast
        return rested >= swing + recovery - Early;
    }
    private void Swing()
    {
        var owner = context.Skill; var center = owner.transform.position + Vector3.up * .3f; box.Open(EveHitboxShape.Cylinder(radius, height), center, radius, 0, null, target => target.IsReady && !target.IsDead && PNWorldGameplay.CanTarget(owner, target));
        box.Sample(EveHitboxPose.Planar(center, heading), age);
    }
    private void Arrive()
    {
        var c = context; c.Present(PNStarreaperRushView.FinishFact, Outcome == PNMotionOutcome.Completed ? 1d : 0d);
        var way = c.Skill.GetComponent<PNMove>().Body.position - origin; way.y = 0; float gone = way.magnitude; if (gone < Least) return;
        var floor = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, origin + way * .5f); trail = CreateOperation(floor, PNBlastGameplayContent.CreateBlast);
        trail.Execute(floor, new JObject { ["blastId"] = PNStarreaperScytheContent.Trail.ToString(), ["dependency"] = nameof(PNBlastDependency.Owner),
            ["input"] = PNStarreaperScytheContent.TrailInput((JObject)c.Data.Action.Perform["trail"], gone, Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg) });
    }
    public override void Dispose() { if (!disposed) { disposed = true; box?.Dispose(); box = null; trail?.Dispose(); trail = null; context = null; } base.Dispose(); }
}
#else
// Standalone validates registered schemas; Unity-only physics and rendering execute in native checks.
public sealed class PNStarreaperMoonCutAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarreaperScytheContent.ValidateMoonCut(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarreaperEclipseAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarreaperScytheContent.ValidateEclipse(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarreaperRushAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarreaperScytheContent.ValidateRush(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
#endif
