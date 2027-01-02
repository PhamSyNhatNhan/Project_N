#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: How an NPC passes the time (Docs/Entity3DPlan.md 5.8), one behavior for all of them: it walks a little way, rests, and now and then does something small. Every number and activity is the character's `stroll` block
//     (PNStrollSettings); a character without one stands. Only the machine that decides runs it; the walk reaches the others as movement and an activity as a cast, like an enemy's. It looks round for players four times a second.
//     First things first: a moment (somebody bought something), then a greeting, then a nap, then walk and rest.
// VI: NPC giết thời gian thế nào, một hành vi cho mọi NPC: đi một đoạn, nghỉ, thỉnh thoảng làm việc nhỏ. Số liệu ở khối `stroll` của nhân vật. Chỉ máy quyết định chạy.
[DisallowMultipleComponent]
public sealed class PNStrollBehavior : PNEnemyBehavior
{
    private const float LookEvery = .25f, Reach = .15f, Apart = .7f, Longest = 30f, Remembers = 5f;
    private static readonly PNStrollWhen[] First = { PNStrollWhen.Moment, PNStrollWhen.Near, PNStrollWhen.Alone };
    private PNStrollSettings settings; private EveId[] skills = System.Array.Empty<EveId>();
    private sealed class State { public float Pause, Alone; public bool Inside; public int Heard; public float Waiting; }
    private State[] states = System.Array.Empty<State>();
    private readonly List<PNStat> near = new List<PNStat>(); private System.Random random;
    private PNEnemyNavigationRequest walk; private float look, rest, walked; private int doing = -1; private PNLocomotionOptions options;
    private static readonly List<PNStrollBehavior> about = new List<PNStrollBehavior>();     // those who stroll on this machine, to leave each other room
    public Vector3 Home { get; private set; }
    public int Walks { get; private set; }
    public int Blocked { get; private set; }     // walks that did not arrive
    public PNEnemyNavigationRequest Walk => walk;
    public string Doing => doing < 0 ? null : settings.Activities[doing].Skill.ToString();
    public override IEnumerable<EveId> SkillIds => skills;

    public override void Enter()
    {
        var identity = Context.Owner.GetComponent<EveEntityIdentity>(); var world = identity.World;
        settings = PNStrollSettings.Parse(world.Session.Registry.Characters.GetEffective(Context.Stat.CharacterId).Data);
        skills = settings == null ? System.Array.Empty<EveId>() : settings.Activities.Select(a => a.Skill).Distinct().ToArray();
        states = settings == null ? System.Array.Empty<State>() : settings.Activities.Select(a => new State { Heard = PNWorldMoments.Times(world, a.Moment) }).ToArray();
        Home = transform.position; random = new System.Random(unchecked((int)Context.Stat.EntityId.Value * 7919)); walk = null; doing = -1; look = 0; Walks = Blocked = 0; if (!about.Contains(this)) about.Add(this);
        if (settings == null) return;
        options = new PNLocomotionOptions(Reach, slowDistance: .4f, speedFraction: settings.Pace, turnLimitEnabled: false, unreachable: PNUnreachableGoal.GoNearest);
        rest = Between(settings.RestLeast, settings.RestMost);
    }
    private float Between(float least, float most) => least + (float)random.NextDouble() * (most - least);

    public override void Tick(float dt)
    {
        if (settings == null) return;
        foreach (var s in states) { s.Pause -= dt; s.Waiting -= dt; s.Alone += dt; }
        bool looked = (look -= dt) <= 0; PNStat seen = null; if (looked) { look = LookEvery; seen = Look(); }
        if (Context.Owner.IsExecutingEnemyAction)
        {
            // A nap ends when somebody comes, or when there is something to be glad about.
            if (looked && doing >= 0 && settings.Activities[doing].When == PNStrollWhen.Alone && (states[doing].Alone < LookEvery || Wanted(PNStrollWhen.Moment) >= 0)) Context.Owner.TryInterrupt(EveId.Parse("project_n:disturbed"));
            return;
        }
        if (doing >= 0 && settings.Activities[doing].When == PNStrollWhen.Alone) states[doing].Alone = 0;     // slept out: up and about again, not straight back to sleep
        doing = -1;
        if (looked && React(seen)) return;
        if (walk != null)
        {
            walked += dt;
            if (!walk.IsTerminal && walk.Status != PNEnemyNavigationStatus.Waiting && walked < Longest) return;
            if (walk.Status != PNEnemyNavigationStatus.Arrived) Blocked++;
            StopWalk(); rest = Between(settings.RestLeast, settings.RestMost);
            double pick = random.NextDouble();
            for (int i = 0; i < states.Length; i++)
                if (settings.Activities[i].When == PNStrollWhen.Rest && (pick -= settings.Activities[i].Chance) < 0) { Do(i, Vector3.zero); return; }
            return;
        }
        if ((rest -= dt) > 0) return;
        if (Somewhere(out var goal)) { walk = Context.GoTo(goal, options); walked = 0; Walks++; } else rest = 1f;
    }

    // Who is about: the nearest living player, and for every activity whether one is inside its range.
    private PNStat Look()
    {
        float widest = 0; foreach (var a in settings.Activities) if (a.When != PNStrollWhen.Rest && a.Range < 50f) widest = Mathf.Max(widest, a.Range);
        PNStat best = null; float distance = float.MaxValue; var world = Context.Owner.GetComponent<EveEntityIdentity>().World;
        if (widest > 0)
        {
            near.Clear(); PNWorldEntityIndex.For(world).Near(transform.position, widest * 1.25f, near);
            foreach (var s in near)
            {
                if (s == null || !s.IsReady || s.IsDead || !PNEntityRoles.IsPlayer(s)) continue;
                var d = s.transform.position - transform.position; d.y = 0; if (d.magnitude < distance) { distance = d.magnitude; best = s; }
            }
            near.Clear();
        }
        for (int i = 0; i < states.Length; i++)
        {
            var a = settings.Activities[i]; var s = states[i];
            if (a.When == PNStrollWhen.Alone) { if (distance <= a.Range) s.Alone = 0; }
            else if (a.When == PNStrollWhen.Near)
            {
                // Coming in is what counts, with a little room at the edge, and it may wait a moment for its turn.
                if (distance <= a.Range) { if (!s.Inside) { s.Inside = true; s.Waiting = Remembers; } } else if (distance > a.Range * 1.25f) { s.Inside = false; s.Waiting = 0; }
            }
            else if (a.When == PNStrollWhen.Moment)
            {
                int told = PNWorldMoments.Times(world, a.Moment); if (told != s.Heard) { s.Heard = told; if (distance <= a.Range || a.Range >= 50f) s.Waiting = Remembers; }
            }
        }
        return best;
    }
    private int Wanted(PNStrollWhen when)
    {
        for (int i = 0; i < states.Length; i++)
        {
            var a = settings.Activities[i]; var s = states[i]; if (a.When != when || s.Pause > 0) continue;
            if (when == PNStrollWhen.Alone ? s.Alone >= a.After : s.Waiting > 0) return i;
        }
        return -1;
    }
    private bool React(PNStat seen)
    {
        foreach (var when in First)
        {
            int i = Wanted(when); if (i < 0) continue;
            var way = (Vector3)default; if (seen != null && when != PNStrollWhen.Alone) { way = seen.transform.position - transform.position; way.y = 0; }
            if (!Do(i, way)) continue;
            states[i].Waiting = 0; states[i].Pause = settings.Activities[i].Pause; return true;
        }
        return false;
    }
    private bool Do(int activity, Vector3 way)
    {
        if (way.sqrMagnitude < 1e-4f) { var ahead = Context.Move.LookDirection; way = new Vector3(ahead.x, 0, ahead.y); }
        StopWalk();
        if (Context.TryCast(settings.Activities[activity].Skill, way.normalized, PNEnemyActionExecution.AuxiliaryTimeline, out _) != PNEnemyCastAdmission.Started) return false;
        doing = activity; rest = Mathf.Max(rest, Between(settings.RestLeast, settings.RestMost) * .5f); return true;
    }
    // A place within its radius, about as far off as one walk, where it can stand.
    private bool Somewhere(out Vector3 goal)
    {
        var lease = PNWorldNavigation.Find(Context.Owner.GetComponent<EveEntityIdentity>().World); goal = default; if (lease == null) return false;
        for (int i = 0; i < 12; i++)
        {
            float angle = (float)random.NextDouble() * Mathf.PI * 2, far = Between(settings.WalkLeast, settings.WalkMost); var to = transform.position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * far;
            var off = to - Home; off.y = 0; if (off.magnitude > settings.Radius) { off = off.normalized * settings.Radius * (.5f + .5f * (float)random.NextDouble()); to = Home + off; }
            // Only where there is floor already: a point brought in from outside lies on the very edge, where a body has no room.
            if (lease.TryProject(to, .25f, out var on) && new Vector2(on.x - to.x, on.z - to.z).sqrMagnitude < 1e-4f && (on - transform.position).sqrMagnitude > .04f && !Taken(on)) { goal = on; return true; }
        }
        return false;
    }
    // Another one stands there or is on its way there: nothing else keeps two of them from standing in each other (their layer does not meet itself).
    private bool Taken(Vector3 place)
    {
        var world = Context.Owner.GetComponent<EveEntityIdentity>().World;
        foreach (var other in about)
        {
            if (other == null || other == this || other.Context == null || !ReferenceEquals(other.Context.Owner.GetComponent<EveEntityIdentity>().World, world)) continue;
            var a = other.transform.position - place; a.y = 0; if (a.sqrMagnitude < Apart * Apart) return true;
            if (other.walk != null && !other.walk.IsTerminal) { a = other.walk.Goal - place; a.y = 0; if (a.sqrMagnitude < Apart * Apart) return true; }
        }
        return false;
    }
    private void StopWalk() { if (walk != null && !walk.IsTerminal) Context.CancelNavigation(walk); walk = null; }
    public override void Exit(PNEnemyBehaviorExit reason) { StopWalk(); doing = -1; about.Remove(this); }
    private void OnDestroy() => about.Remove(this);
}
#endif
