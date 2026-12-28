#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// What the shadows of one ring were told when they were summoned: where each of them stands, when its arrow leaves (seconds of the cast) and at whom. Kept by the Starreaper's skill; a shadow takes its place when it starts.
public sealed class PNStarreaperRing
{
    private sealed class Place { public Vector3 At; public float Shot; public bool Taken; }
    private readonly List<Place> places = new List<Place>();
    public PNStat Target;
    public Vector3 From, Centre;                            // where the Starreaper stood, and the middle of the ring
    public float Age;                                       // of the cast: a shadow that took a moment to spawn still shoots in its turn
    public int Count => places.Count;
    public Vector3 At(int index) => places[index].At;
    public void Add(Vector3 at, float shot) => places.Add(new Place { At = at, Shot = shot });
    // Seconds from now until the arrow of the shadow that stands at `position`; false when no free place is there.
    public bool TryTake(Vector3 position, out float seconds)
    {
        Place best = null; float nearest = .25f;
        foreach (var place in places) { if (place.Taken) continue; var d = place.At - position; d.y = 0; if (d.sqrMagnitude < nearest) { nearest = d.sqrMagnitude; best = place; } }
        seconds = 0f; if (best == null) return false;
        best.Taken = true; seconds = Mathf.Max(.05f, best.Shot - Age); return true;
    }
}

// The ring (Sidus): the Starreaper steps back from its target (when a wall or the floor gives no room it stays) while `summon.limit` shadows appear around him, evenly with itself. `aim` seconds after the start the first of them
// shoots at where he stands then, every `interval` seconds the next one, clockwise, and the Starreaper itself last, the ordinary heavy arrow. The shadows are summons that do not depend on it: a stun takes only its own arrow.
// Presented for the picture: `aim` [direction x, z] when its aim has turned, `finish` [1, direction x, z] when its arrow leaves. This Action draws nothing.
public sealed class PNStarreaperRingAction : PNAgentTrajectoryAction
{
    private static readonly float[] Sides = { 0f, 15f, -15f, 30f, -30f }; private static readonly float[] Nearer = { 1f, .75f, .5f };
    private PNSkillActionContext cast; private PNSkillOperation launch; private PNStarreaperRing ring; private PNStat target; private float age, shotAt, recovery; private bool stepping, stepped, shot, ended; private Vector3 shown; private int aims;
    protected override bool MovesAtStart => false;
    protected override JToken MotionPayload(PNSkillActionContext value) => value.Data.Action.Perform["motion"];
    public override void Start(PNSkillActionContext c)
    {
        if (ended || cast != null) throw new InvalidOperationException("Fresh cast required");
        PNStarreaperCombatContent.ValidateRing(c.Data.Action, c.Registry);
        base.Start(c); cast = c; var p = c.Data.Action.Perform;
        recovery = p["recovery"].Value<float>(); shotAt = p["aim"].Value<float>() + p["summon"]["limit"].Value<int>() * p["interval"].Value<float>();
        target = PNEnemyCast.Target(c); shown = PNEnemyCast.Planar(c.Direction ?? Vector3.forward); PNEnemyCast.Face(c, null, PNEnemyCast.Aim(c, target));
    }
    public override void Perform(PNSkillActionContext c) { base.Perform(c); Surround(c); }
    private void Surround(PNSkillActionContext c)
    {
        var p = c.Data.Action.Perform; float distance = p["distance"].Value<float>(), aim = p["aim"].Value<float>(), interval = p["interval"].Value<float>(); var self = c.Skill.transform.position;
        var toward = PNEnemyCast.Aim(c, target); var center = target != null ? target.transform.position : self + toward * distance; center.y = self.y;
        ring = new PNStarreaperRing { Target = target, From = self, Centre = center }; int index = 0;
        foreach (float turn in PNStarreaperPlanner.RingTurns(p["summon"]["limit"].Value<int>()))
        {
            // The body stands at the bearing `-toward`; beside a wall a shadow comes a little nearer or stands a little to the side.
            var way = Quaternion.AngleAxis(turn, Vector3.up) * -toward; var at = center + way * (distance * Nearer[Nearer.Length - 1]);
            foreach (float share in Nearer) if (PNEnemyCast.Beside(c, center, way, distance * share, Sides, false, out var free)) { at = free; break; }
            ring.Add(at, aim + index++ * interval);
        }
        c.Skill.GetComponent<PNStarreaperSkill>()?.BeginRing(ring);
        for (int i = 0; i < ring.Count; i++)
        {
            var summon = (JObject)p["summon"].DeepClone(); var offset = ring.At(i) - self; summon["offset"] = new JArray(Math.Round(offset.x, 4), Math.Round(offset.y, 4), Math.Round(offset.z, 4));
            using (var make = CreateOperation(c, PNStarreaperCast.CreateSummon)) make.Execute(c, summon);
        }
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt; if (ring != null) ring.Age = age;
        if (target != null && (!target.IsReady || target.IsDead)) target = null;
        var aim = PNEnemyCast.Aim(cast, target); if (aim == Vector3.zero) aim = shown;
        if (!stepped) { stepped = true; stepping = StartNextLeg(-aim, null); }
        if (stepping) { if (base.AdvanceAuxiliary(dt)) { stepping = false; if (!ended) ReleaseMotion(); } if (ended) return true; }
        if (shot) return age >= shotAt + recovery;
        PNEnemyCast.Face(cast, null, aim); PNStarreaperCast.PresentAim(cast, aim, ref shown, ref aims);
        if (age < shotAt - 1e-5f) return false;
        shot = true; cast.Present(PNStarreaperRingView.FinishFact, 1d, aim.x, aim.z);
        var muzzle = new PNSkillActionContext(cast.Skill, cast.SkillId, cast.Data, cast.Registry, cast.Targets, aim, cast.Invocation, false, cast.Skill.transform.position + Vector3.up * .2f);
        launch = CreateOperation(muzzle, PNStarreaperCast.CreateProjectile); launch.Execute(muzzle, cast.Data.Action.Perform["shot"]);
        return ended;
    }
    public override void Dispose()
    {
        if (!ended) { ended = true; launch?.Dispose(); launch = null; target = null; cast = null; ring = null; }
        base.Dispose();
    }
}

// What a shadow does (Tàn Ảnh's and the ring's, each its own registered skill): it stands, shoots `count` arrows from `delay` seconds on, `gap` apart, and dissolves. Each arrow goes where its target stands when the FIRST one
// leaves; the second is turned `sideAngle` degrees away from it, to the side that alternates between uses (PNStarreaperSkill). Whom it shoots at: the nearest one its target rule finds within `aimRadius`; with `ordered` whom the
// ring told it, and also when. With nobody to shoot at it only dissolves. Its picture is PNStarreaperShadowView, on every machine.
// Presented: `plan` [seconds until the first arrow, look x, look z; for one of a ring also x, z of where the Starreaper stood and x, z of the ring's middle] at the start, `shot` [index, direction x, z] per arrow, `gone` when it found nobody.
public sealed class PNStarreaperShadowAction : PNSkillAction
{
    private PNSkillActionContext context; private readonly List<PNSkillOperation> made = new List<PNSkillOperation>(); private PNStarreaperShadowSummon shadow; private PNStarreaperRing ring; private PNStat told;
    private float age, first, gap, sideAngle, aimRadius, dissolve, over; private int count, side = 1, shots; private bool gone, ended; private Vector3 aim;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarreaperCombatContent.ValidateShadowShots(c.Data.Action, c.Registry);
        context = c; var p = c.Data.Action.Perform; float Number(string key) => p[key].Value<float>();
        first = Number("delay"); gap = Number("gap"); sideAngle = Number("sideAngle"); aimRadius = Number("aimRadius"); dissolve = Number("dissolve"); count = p["count"].Value<int>();
        shadow = c.Skill.GetComponent<PNStarreaperShadowSummon>(); var maker = shadow != null ? shadow.Maker : null;
        if (p["ordered"].Value<bool>() && maker?.Ring != null && maker.Ring.TryTake(c.Skill.transform.position, out float seconds)) { first = seconds; told = maker.Ring.Target; ring = maker.Ring; }
        if (count > 1 && maker != null) side = maker.TakeShadowSide();
        var look = Toward(); if (look == Vector3.zero) look = PNEnemyCast.Planar(c.Direction ?? Vector3.forward);
        c.BeginAction(); if (ring == null) c.Present(PNStarreaperShadowView.PlanFact, first, look.x, look.z); else c.Present(PNStarreaperShadowView.PlanFact, first, look.x, look.z, ring.From.x, ring.From.z, ring.Centre.x, ring.Centre.z);
    }
    public override void Perform(PNSkillActionContext c) { }
    private Vector3 Toward()
    {
        var c = context; var from = c.Skill.transform.position; if (told != null && (!told.IsReady || told.IsDead)) told = null; var target = told;
        if (target == null)
        {
            var stat = c.Skill.GetComponent<PNStat>(); var world = c.Skill.GetComponent<EveEntityIdentity>()?.World;
            target = PNTargetSelector.Select(PNProjectileManager.Resolve(EveRegistrySession.Context, c.Skill.gameObject.scene).Targets.Acquire(world), new PNTargetQuery
            { Origin = from, Range = aimRadius, LayerMask = stat.TargetLayers.Mask, Rule = PNTargetRules.For(stat), Exclude = shadow != null ? shadow.OwnerId : default, Planar = true });
        }
        return target != null ? PNEnemyCast.Planar(target.transform.position - from) : Vector3.zero;
    }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        while (!gone && shots < count && age >= first + shots * gap - 1e-5f)
        {
            if (shots == 0)
            {
                aim = Toward(); shadow?.TellLocked();
                if (aim == Vector3.zero) { gone = true; over = age; context.Present(PNStarreaperShadowView.GoneFact); break; }
            }
            var turned = shots == 0 ? new PNStarreaperPlanner.Point(aim.x, aim.z) : PNStarreaperPlanner.Rotate(aim.x, aim.z, side * sideAngle); Fire(new Vector3(turned.X, 0f, turned.Z)); if (ended) return true;
        }
        bool done = gone || shots >= count; if (done) shadow?.TellDissolving();
        return done && age >= over + dissolve;
    }
    private void Fire(Vector3 heading)
    {
        var c = context; var muzzle = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, c.Skill.transform.position + Vector3.up * .2f);
        var launch = CreateOperation(muzzle, PNStarreaperCast.CreateProjectile); made.Add(launch); launch.Execute(muzzle, c.Data.Action.Perform["shot"]);
        c.Present(PNStarreaperShadowView.ShotFact, shots++, heading.x, heading.z); over = age; shadow?.TellShot(shots);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose()
    {
        if (ended) return; ended = true;
        foreach (var operation in made) operation?.Dispose(); made.Clear(); shadow = null; ring = null; told = null; context = null;
    }
}
#else
// Standalone validates registered schemas; Unity-only physics and rendering execute in native checks.
public sealed class PNStarreaperRingAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarreaperCombatContent.ValidateRing(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
public sealed class PNStarreaperShadowAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarreaperCombatContent.ValidateShadowShots(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
#endif
