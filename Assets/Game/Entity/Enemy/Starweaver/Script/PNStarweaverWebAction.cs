#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The web (Sidus): after `windup` a needle leaves every `interval` seconds, `minCount`..`maxCount` of them, each from a place `near`..`far` metres around the target (never behind a wall, no more than `leash` from the
// Starweaver) toward where the target stands at that moment, every other one a little beside him (PNStarweaverPlanner). Each needle is the registered projectile, and at the same moment the registered strip blast is made
// along its whole path up to the first wall: the thread. All threads snap together, `glow` seconds after the last needle has flown.
// The Starweaver stands and holds them: when the cast is cancelled (a stun, its death) the threads are ended with it and nothing snaps; needles already on their way fly on.
// Presented for the picture: `web` [needles, seconds until the snap], once, at the start. This Action draws nothing.
public sealed class PNStarweaverWebAction : PNSkillAction
{
    private const float WallMargin = .3f, Least = .8f, Early = 1e-5f; private const int Tries = 6;      // a needle that has no room for `Least` metres before the target on any of `Tries` bearings leaves from the Starweaver itself
    private readonly List<PNSkillOperation> made = new List<PNSkillOperation>(); private readonly List<PNBlastHandle> threads = new List<PNBlastHandle>();
    private PNSkillActionContext context; private PNSkillOperation movementLock; private PNSkillRandom random; private float[] bearings; private Vector3 mark;
    private float age, windup, interval, recovery, near, far, leash, missMin, missMax, height, glow, reach, speed, snapAt; private int next; private bool ended;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        PNStarweaverCombatContent.ValidateWeb(c.Data.Action, c.Registry);
        if (!c.Direction.HasValue) throw new InvalidOperationException("Direction required");
        context = c; var p = c.Data.Action.Perform; float Number(string key) => p[key].Value<float>();
        windup = Number("windup"); interval = Number("interval"); recovery = Number("recovery"); near = Number("near"); far = Number("far"); leash = Number("leash"); missMin = Number("missMin"); missMax = Number("missMax"); height = Number("height"); glow = Number("glow");
        random = c.Invocation?.Random ?? new PNSkillRandom(0); bearings = PNStarweaverPlanner.Bearings(random.Range(p["minCount"].Value<int>(), p["maxCount"].Value<int>() + 1), random);
        // How far and how fast a needle flies, with the factor the launches below take from the same stats: the last one's flight sets the moment of the snap.
        var definition = c.Registry.Instances().GetEffectiveKind<PNProjectileDefinition>(EveId.Parse(p["shot"]["projectileId"].Value<string>())); var needle = (JObject)definition.Payload; var caster = c.Skill.GetComponent<PNStat>();
        reach = needle["life"]["value"].Value<float>(); speed = Mathf.Max(.1f, (float)(needle["speed"].Value<double>() * PNProjectileLaunch.FromSource(definition.Id, new JObject(), PNCombatSource.Capture(caster), caster.TargetLayers).SpeedFactor));
        snapAt = windup + (bearings.Length - 1) * interval + reach / speed + glow;
        var target = PNEnemyCast.Target(c); mark = target != null ? target.transform.position : c.Skill.transform.position + PNEnemyCast.Planar(c.Direction.Value) * near;
        c.BeginAction(); movementLock = CreateOperation(c, EveId.Parse("base:lock_movement")); movementLock.Execute(c, null);
        PNEnemyCast.Face(c, null, PNEnemyCast.Aim(c, target)); c.Present(PNStarweaverWebView.WebFact, bearings.Length, snapAt);
    }
    public override void Perform(PNSkillActionContext c) { }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        while (next < bearings.Length && age >= windup + next * interval - Early) { Send(next++); if (ended) return true; }
        return age >= snapAt + recovery;
    }
    private void Send(int index)
    {
        var c = context; var p = c.Data.Action.Perform; var self = c.Skill.transform.position; var target = PNEnemyCast.Target(c); if (target != null) mark = target.transform.position;
        var up = Vector3.up * height; var at = new Vector3(mark.x, self.y, mark.z); var room = c.Skill.gameObject.scene.GetPhysicsScene(); int walls = LayerMask.GetMask("Wall");
        float Free(Vector3 from, Vector3 way, float most) => room.Raycast(from, way, out var wall, most, walls, QueryTriggerInteraction.Ignore) ? wall.distance : float.PositiveInfinity;
        // The bearing the plan gives this needle; where a wall or the leash leaves no room it is turned until there is some.
        float wanted = random.Range(near, far), away = 0f, bearing = bearings[index];
        for (int i = 0; i < Tries && away < near - 1e-3f; i++)
        {
            float tried = bearings[index] + (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2) * 24f; var way = Quaternion.AngleAxis(tried, Vector3.up) * Vector3.forward;
            float distance = PNStarweaverPlanner.StartDistance(wanted, Free(at + up, way, wanted + WallMargin) - WallMargin, tried, self.x - at.x, self.z - at.z, leash); if (distance > away) { away = distance; bearing = tried; }
        }
        var start = away >= Least ? at + Quaternion.AngleAxis(bearing, Vector3.up) * Vector3.forward * away : self;
        var heading = PNEnemyCast.Planar(at - start); if (heading == Vector3.zero) heading = PNEnemyCast.Planar(c.Direction.Value); if (heading == Vector3.zero) heading = Vector3.forward;
        float miss = PNStarweaverPlanner.Miss(index, missMin, missMax, random); if (miss != 0f && (at - start).sqrMagnitude > 1e-4f) heading = PNEnemyCast.Planar(at + Vector3.Cross(Vector3.up, heading) * miss - start);
        var muzzle = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, start + up);
        var launch = CreateOperation(muzzle, PNProjectileGameplayContent.CreateProjectile); made.Add(launch); launch.Execute(muzzle, p["shot"]);
        // The thread along the way it will go, ended by the first wall as the needle is.
        float length = Mathf.Max(.1f, Mathf.Min(reach, Free(start + up, heading, reach))), delay = Mathf.Max(glow + .05f, snapAt - age), flight = Mathf.Min(length / speed, delay - glow);
        var floor = new PNSkillActionContext(c.Skill, c.SkillId, c.Data, c.Registry, c.Targets, heading, c.Invocation, false, start + heading * (length * .5f));
        var thread = CreateOperation(floor, PNBlastGameplayContent.CreateBlast); made.Add(thread);
        thread.Execute(floor, new JObject { ["blastId"] = PNStarweaverCombatContent.WebThread.ToString(), ["dependency"] = nameof(PNBlastDependency.Action),
            ["input"] = PNStarweaverCombatContent.ThreadInput((JObject)p["thread"], delay, length, Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg, flight, p["glow"].Value<double>(), p["height"].Value<double>()) });
        if (thread is PNCreateBlastOperation blast && blast.Result?.Handle is PNBlastHandle handle) threads.Add(handle);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); foreach (var thread in threads) if (thread.IsAlive) thread.End(); } finally { Dispose(); } }
    public override void Dispose()
    {
        if (ended) return; ended = true;
        foreach (var operation in made) operation?.Dispose(); made.Clear(); threads.Clear(); movementLock?.Dispose(); movementLock = null; context = null; random = null;
    }
}
#else
// Standalone validates registered schemas; Unity-only physics and rendering execute in native checks.
public sealed class PNStarweaverWebAction : PNSkillAction
{
    public override void Start(PNSkillActionContext c) { PNStarweaverCombatContent.ValidateWeb(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
}
#endif
