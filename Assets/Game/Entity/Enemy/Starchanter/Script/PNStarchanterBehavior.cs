#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The Starchanter's decisions (Docs/StarchanterSkillsPlan.md). Every 0.25 s it looks at the living entities of its world. With an ally in sight (the registered boost `seek`) it supports:
//   1. the heal, when it is ready and someone (an ally or the Starchanter itself) is hurt: the one with the lowest absolute health; the cast teleports next to that ally;
//   2. the boost, when it is ready: it walks to the nearest ally (stopping inside the registered `radius`), at most `timeout` seconds, then casts. The boost cooldown is spent when the approach begins.
// With no ally left in sight it fights, close up: the heal on itself when hurt, then the strike when a hostile is within its registered `range` and it is ready, then the boost on itself, then it walks up
// to the nearest hostile it can see. Otherwise it stands still. Which entities are allies is PNStarchanterSupport (the same layer).
// While it is Sidus (Docs/StarSidusSkillsPlan.md 4.3) it goes after the nearest hostile whether it has allies or not and asks in this order: the throw that follows a boost, the heal for somebody below the registered
// `hurtBelow`, the boost (it still walks to a near ally first, and boosts itself when it cannot get there), the leap that follows a heal, the combo. Its forms pay the ordinary skills' cooldowns; the leap comes after its
// heal in any case and starts the strike's cooldown again. The throw's own cooldown is how long the hand is empty: until it is over there is no blow, it only runs up.
// Nothing here keeps a combat number of its own: damage, cooldowns, ranges, times and percentages are registered data; only the scan interval and how long a follow-up waits for its chance are tuned here.
public sealed class PNStarchanterBehavior : PNEnemyBehavior
{
    public override IEnumerable<EveId> SkillIds => new[] { PNStarchanterCombatContent.Heal, PNStarchanterCombatContent.Boost, PNStarchanterCombatContent.Strike, PNStarchanterCombatContent.HealSidus,
        PNStarchanterCombatContent.BoostSidus, PNStarchanterCombatContent.Combo, PNStarchanterCombatContent.Leap, PNStarchanterCombatContent.Throw };
    [SerializeField, Min(.1f)] private float throwWait = 1.5f, leapWait = 4f;       // how long the throw after a boost and the leap after a heal wait for somebody within reach
    private PNEnemyNavigationRequest walk; private float scan, approach, throwLeft, leapLeft; private PNStat ally; private bool approaching;
    private readonly RaycastHit[] hits = new RaycastHit[8];
    private PNEnemyTargeting targeting;
    private readonly List<PNStat> everyone = new List<PNStat>();
    // The shared targeting supplies the sight (cells in a grid world, the `Wall` ray elsewhere); the range here is the registered boost `seek`, asked per scan, so the object's own range is never used.
    public override void Enter() { walk = null; scan = 0; approach = 0; throwLeft = 0; leapLeft = 0; ally = null; approaching = false; targeting = new PNEnemyTargeting(Context, 8f); }
    // Every entity of the world from the world's chunk index (the heal picks among all allies of the world, so the list is not cut by range).
    private List<PNStat> Entities()
    {
        var world = Context.Owner.GetComponent<EveEntityIdentity>().World;
        everyone.Clear(); PNWorldEntityIndex.For(world).All(everyone);
        return everyone;
    }
    private JToken Perform(EveId id) => Context.Perform(id);
    public override void Tick(float dt)
    {
        scan -= dt;
        if (Context.Owner.IsExecutingEnemyAction) { CancelWalk(); return; }
        throwLeft -= dt; leapLeft -= dt;
        var self = Context.Stat; if (self == null || !self.IsReady || self.IsDead) { CancelWalk(); return; }
        var heal = Context.Ready(PNStarchanterCombatContent.Heal);
        var boost = Context.Ready(PNStarchanterCombatContent.Boost);
        var strike = Context.Ready(PNStarchanterCombatContent.Strike);
        if (approaching) { ContinueApproach(dt); return; }
        if (scan > 0) return;
        scan = .25f;
        var all = Entities();
        if (Context.IsSidus) { Blessed(self, all, heal, boost, strike); return; }
        if (heal.CanConsume())
        {
            var target = PNStarchanterSupport.PickHealTarget(self, all);
            if (target != null) { CastHeal(PNStarchanterCombatContent.Heal, target, heal); return; }
        }
        float seek = Perform(PNStarchanterCombatContent.Boost)["seek"].Value<float>(), radius = Radius();
        var near = PNStarchanterSupport.NearestAlly(self, all, seek);
        if (near != null)                                                  // support
        {
            if (!boost.CanConsume()) return;
            Boost(self, near, boost, radius);
            return;
        }
        // no ally in sight: fight
        var hostile = PNStarchanterSupport.NearestHostile(self, all, seek, s => PNWorldGameplay.CanTarget(Context.Owner, s) && Sight(s));
        float range = Perform(PNStarchanterCombatContent.Strike)["range"].Value<float>();
        if (hostile != null && strike.CanConsume() && Reaches(hostile, range) && Attack(PNStarchanterCombatContent.Strike, hostile, () => strike.TryConsume())) return;
        if (boost.CanConsume()) { CastBoost(boost, null); return; }
        Chase(hostile, range);
    }
    private void Blessed(PNStat self, List<PNStat> all, PNAbilityCooldown heal, PNAbilityCooldown boost, PNAbilityCooldown strike)
    {
        float Range(EveId id) => Perform(id)["range"].Value<float>();
        float seek = Perform(PNStarchanterCombatContent.BoostSidus)["seek"].Value<float>(); var fork = Context.Ready(PNStarchanterCombatContent.Throw);
        var hostile = PNStarchanterSupport.NearestHostile(self, all, seek, s => PNWorldGameplay.CanTarget(Context.Owner, s) && Sight(s));
        if (throwLeft > 0 && hostile != null && fork.CanConsume() && Reaches(hostile, Range(PNStarchanterCombatContent.Throw)) && Attack(PNStarchanterCombatContent.Throw, hostile, () => fork.TryConsume())) { throwLeft = 0; return; }
        if (heal.CanConsume())
        {
            var target = PNStarchanterSupport.PickHealTarget(self, all, Perform(PNStarchanterCombatContent.HealSidus)["hurtBelow"].Value<double>());
            if (target != null) { if (CastHeal(PNStarchanterCombatContent.HealSidus, target, heal)) leapLeft = leapWait; return; }
        }
        if (boost.CanConsume() && (hostile != null || PNStarchanterSupport.NearestAlly(self, all, seek) != null))
        {
            var near = PNStarchanterSupport.NearestAlly(self, all, seek);
            if (near != null) Boost(self, near, boost, Radius()); else CastBoost(boost, null);
            return;
        }
        if (hostile != null && fork.CanConsume())
        {
            if (leapLeft > 0 && Reaches(hostile, Range(PNStarchanterCombatContent.Leap)) && Attack(PNStarchanterCombatContent.Leap, hostile, () => { if (!strike.TryConsume()) strike.RestartRecovery(); return true; })) { leapLeft = 0; return; }
            if (strike.CanConsume() && Reaches(hostile, Range(PNStarchanterCombatContent.Combo)) && Attack(PNStarchanterCombatContent.Combo, hostile, () => strike.TryConsume())) return;
        }
        Chase(hostile, Range(PNStarchanterCombatContent.Strike));
    }
    private bool Reaches(PNStat target, float range) => PNStarchanterSupport.Flat(target.transform.position, Context.Stat.transform.position) <= range;
    // The boost beside `near`: cast at once within the radius, else it walks there first and the cooldown is spent now, the approach being part of the skill.
    private void Boost(PNStat self, PNStat near, PNAbilityCooldown boost, float radius)
    {
        if (PNStarchanterSupport.Flat(near.transform.position, self.transform.position) <= radius) { CastBoost(boost, near); return; }
        if (!boost.TryConsume()) return;
        ally = near; approach = Perform(Context.IsSidus ? PNStarchanterCombatContent.BoostSidus : PNStarchanterCombatContent.Boost)["timeout"].Value<float>(); approaching = true;
        walk = Context.GoTo(near.transform.position, radius * .8f);
    }
    private void Chase(PNStat hostile, float range)
    {
        if (hostile == null) { CancelWalk(); return; }
        if (!Reaches(hostile, range * .8f))
        { if (walk == null || walk.IsTerminal) walk = Context.GoTo(hostile.transform.position, range * .7f); else Context.UpdateGoal(walk, hostile.transform.position); }
        else CancelWalk();
    }
    // Every blow and the throw: toward the target, whose place goes along so the picture knows where the first one is meant before it locks.
    private bool Attack(EveId id, PNStat target, System.Func<bool> pay)
    {
        CancelWalk(); var delta = target.transform.position - Context.Stat.transform.position; delta.y = 0; Face(delta);
        return Context.TryCast(id, delta.sqrMagnitude > 1e-6f ? delta : Vector3.forward, PNEnemyActionExecution.AuxiliaryTimeline, out _, new[] { target }, pay, target.transform.position) == PNEnemyCastAdmission.Started;
    }
    private float Radius() => Perform(PNStarchanterCombatContent.Boost)["radius"].Value<float>();
    private bool Sight(PNStat s) => targeting.Sight(s);
    private void ContinueApproach(float dt)
    {
        approach -= dt;
        var self = Context.Stat;
        if (!PNStarchanterSupport.IsAlly(self, ally) || approach <= 0) { StopApproach(); if (Context.IsSidus) CastBoost(null, null); return; }       // the ally died or the time ran out: the cooldown stays spent
        if (PNStarchanterSupport.Flat(ally.transform.position, self.transform.position) <= Radius()) { var a = ally; StopApproach(); CastBoost(null, a); return; }
        if (walk == null || walk.IsTerminal) walk = Context.GoTo(ally.transform.position, Radius() * .8f); else Context.UpdateGoal(walk, ally.transform.position);
    }
    private void StopApproach() { CancelWalk(); approaching = false; ally = null; }
    private void Face(Vector3 delta)
    {
        Context.Move.TryFaceSkill(new Vector2(delta.x, delta.z));
        var actor = Context.Owner.GetComponent<PNVisualBody>()?.Actor;
        if (actor != null) { var camera = PNViewCamera.Current; actor.SetFacingLeft(Vector3.Dot(delta, camera != null ? camera.transform.right : Vector3.right) < 0); }
    }
    private bool CastHeal(EveId id, PNStat target, PNAbilityCooldown cooldown)
    {
        CancelWalk(); var self = Context.Stat; var delta = target.transform.position - self.transform.position; delta.y = 0; Face(delta);
        var landing = ReferenceEquals(target, self) ? self.transform.position : Landing(id, target);
        return Context.TryCast(id, delta.sqrMagnitude > 1e-6f ? delta : Vector3.forward, PNEnemyActionExecution.AuxiliaryTimeline, out var receipt, new[] { target }, () => cooldown.TryConsume(), landing) == PNEnemyCastAdmission.Started;
    }
    private void CastBoost(PNAbilityCooldown cooldown, PNStat near)
    {
        CancelWalk(); var self = Context.Stat; var delta = near != null ? near.transform.position - self.transform.position : Vector3.forward; delta.y = 0; if (near != null) Face(delta);
        bool blessed = Context.IsSidus;
        if (Context.TryCast(blessed ? PNStarchanterCombatContent.BoostSidus : PNStarchanterCombatContent.Boost, delta.sqrMagnitude > 1e-6f ? delta : Vector3.forward, PNEnemyActionExecution.AuxiliaryTimeline, out var receipt, near != null ? new[] { near } : new PNStat[0],
            () => cooldown == null || cooldown.TryConsume()) == PNEnemyCastAdmission.Started && blessed) throwLeft = throwWait;
        approaching = false; ally = null;
    }
    // Next to the ally on the side the Starchanter comes from; a wall in between shortens the landing so it never ends up inside it.
    private Vector3 Landing(EveId id, PNStat target)
    {
        float distance = Perform(id)["landingDistance"].Value<float>();
        var from = Context.Stat.transform.position; var origin = target.transform.position; var point = PNStarchanterSupport.Landing(origin, from, distance);
        var ray = point - origin; float length = ray.magnitude; if (length < 1e-4f) return origin;
        int n = Context.Owner.gameObject.scene.GetPhysicsScene().Raycast(origin + Vector3.up * .2f, ray / length, hits, length, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore);
        if (n == 0) return point;
        float nearest = length; for (int i = 0; i < n; i++) nearest = Mathf.Min(nearest, hits[i].distance);
        return origin + ray / length * Mathf.Max(0f, nearest - .1f);
    }
    private void CancelWalk() { if (walk != null && !walk.IsTerminal) Context.CancelNavigation(walk); walk = null; }
    public override void Exit(PNEnemyBehaviorExit reason) { CancelWalk(); approaching = false; ally = null; throwLeft = 0; leapLeft = 0; }
}
#endif
