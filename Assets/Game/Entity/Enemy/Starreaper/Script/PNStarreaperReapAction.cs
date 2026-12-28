#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The reap (Sidus; `starreaper_reap` sweeps three times, `starreaper_grand_reap` once): it dissolves for `dissolve` seconds, stands `behind` metres beyond its target as seen from where it was (the target's own facing does not
// count: a puppet only looks left or right), warns, and sweeps half a circle toward him: from `inner` to `radius`, so whoever runs close to it is safe. The place and the direction stay from the moment it appears. When nothing
// fits beyond the target (a wall, no floor) it tries further round, and where nothing fits at all it sweeps from where it stands. It can be hit and stunned all the way, also while it dissolves; a stun ends the cast.
// Presented for the picture: `appear` [sweep, x, y, z, direction x, direction z] each time it appears. The damage is captured when the cast begins; the hitbox service decides by mode whether anything is dealt.
public sealed class PNStarreaperReapAction : PNSkillAction
{
    private const float Early = 1e-5f;
    private static readonly float[] Sides = { 0f, 45f, -45f, 90f, -90f };
    private PNSkillActionContext context; private PNSkillOperation movementLock; private PNStarreaperReapTimes times; private PNSkillMeleeHitbox[] boxes = Array.Empty<PNSkillMeleeHitbox>();
    private float age, behind, inner, radius, angle, height; private int next; private bool there, ended; private Vector3 at, heading;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarreaperCombatContent.ValidateReap(c.Data.Action, c.Registry);
        if (!c.Direction.HasValue) throw new InvalidOperationException("Direction required");
        context = c; var p = (JObject)c.Data.Action.Perform; float Number(string key) => p[key].Value<float>();
        times = PNStarreaperCombatContent.ReapTimes(p); behind = Number("behind"); angle = Number("angle"); var caster = c.Skill.GetComponent<PNStat>();
        c.BeginAction(); boxes = new PNSkillMeleeHitbox[times.Count];
        for (int i = 0; i < boxes.Length; i++) boxes[i] = new PNSkillMeleeHitbox(c, caster, PNSkillValues.Parse(p["value"]), null, p["canCrit"].Value<bool>(), i, PNSkillEffect.Ids(p["tags"]));
        inner = boxes[0].ScaleLength(Number("inner")); radius = boxes[0].ScaleLength(Number("radius")); height = boxes[0].ScaleLength(Number("height"));
        heading = PNEnemyCast.Aim(c, PNEnemyCast.Target(c)); if (heading == Vector3.zero) heading = Vector3.forward; at = c.Skill.transform.position;
        movementLock = CreateOperation(c, EveId.Parse("base:lock_movement")); movementLock.Execute(c, null);
        PNEnemyCast.Face(c, null, heading);
    }
    public override void Perform(PNSkillActionContext c) { }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        while (next < times.Count)
        {
            if (!there) { if (age < times.Appear(next) - Early) return false; there = true; Appear(); if (ended) return true; }
            if (age < times.Hit(next) - Early) return false;
            there = false; Sweep(boxes[next++]); if (ended) return true;               // the hit ended the cast
        }
        return age >= times.End;
    }
    private void Appear()
    {
        var c = context; at = c.Skill.transform.position; var target = PNEnemyCast.Target(c); var move = c.Skill.GetComponent<PNMove>();
        if (target != null)
        {
            var center = target.transform.position; center.y = at.y; var way = PNEnemyCast.Planar(center - at); if (way == Vector3.zero) way = heading;
            if (move != null && PNEnemyCast.Beside(c, center, way, behind, Sides, true, out var spot))
            {
                try { move.RelocateToPoint(new Vector2(spot.x, spot.z)); at = spot; }
                catch (InvalidOperationException error) { Debug.LogException(error, c.Skill); }
                if (ended) return;
            }
            var toward = PNEnemyCast.Planar(center - at); if (toward != Vector3.zero) heading = toward;
        }
        PNEnemyCast.Face(c, null, heading); c.Present(PNStarreaperReapView.AppearFact, next, at.x, at.y, at.z, heading.x, heading.z);
    }
    private void Sweep(PNSkillMeleeHitbox box)
    {
        var owner = context.Skill; var center = at + Vector3.up * .3f;
        box.Open(EveHitboxShape.Sector(radius, height, angle, inner), center, radius, 0, null, target => target.IsReady && !target.IsDead && PNWorldGameplay.CanTarget(owner, target));
        box.Sample(EveHitboxPose.Planar(center, heading), age);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose()
    {
        if (ended) return; ended = true;
        foreach (var box in boxes) box?.Dispose(); movementLock?.Dispose(); movementLock = null; context = null;
    }
}
#else
// Standalone validates registered schemas; Unity-only physics and rendering execute in native checks.
public sealed class PNStarreaperReapAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarreaperCombatContent.ValidateReap(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
#endif
