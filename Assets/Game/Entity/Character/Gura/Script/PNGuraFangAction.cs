using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
#if UNITY_5_3_OR_NEWER
using UnityEngine;
#endif

// EN: `project_n:gura_fang_action` (Docs/GuraCharacter.md 4.4, the Ultimate inside Burst): she leaps back and hangs there, her Fangs stand in a ring around her, and one leaves the ring as a projectile per shot, spread over the
//     enemies around her (one per `Press`), holds her breath, then throws the water shark (a blast) whose damage grows with every Fang.
//     Payload {fangCounterId, aimRadius, jump, hoverUp, hoverBack (where she hangs: up, and back against the aim, short of a wall), ringRadius, ringRaise (the ring of Fangs: its radius, and how high over
//     the hanging body its middle is; a shot leaves from its Fang's place in the ring, the one lying most toward its target first), firstShot, minGap, holdInterval, autoAfter, intervalFrom, intervalTo, settle, pause, flight, recovery, perFang, lockMovement (optional), holdAbilities (optional, a `hold_ability` payload),
//     projectile (a `create_projectile` payload, count 1, aimContextTarget), blast (a `create_blast` payload; `perFang` is added to its input value amount per Fang)}.
//     Timeline: no shot before `firstShot`; each press fires one, at least `minGap` apart (a press up to PressLead early, or during the gap, waits; at most PressBuffer wait). While the button is held (`Hold`, renewed by its repeats; `LetGo` on release, or HoldGrace without a repeat) one leaves every `holdInterval` (never under `minGap`). With no press or hold for `autoAfter`
//     seconds the rest leave by themselves, the gaps going from `intervalFrom` to `intervalTo`. After the last shot she takes `settle` to turn from shooting to gathering, then gathers for `pause`: the throw is `settle + pause` after the last shot, the blast `flight` after the throw, the Action ends `recovery`
//     after the blast. `jump` is for the view. The ring stands upright facing the fixed view yaw, so every machine places it alike. Shots go round the enemies within `aimRadius`, the least shot at first, then the nearest to the primary target; a dead one is simply not chosen.
//     The Fang count is read from the caster's Ability counter when the Action starts (the behavior spends them right after). At least one projectile is fired. The blast is the authority's
//     (create_blast admits only it). Facts: `gura_ring` [fangs] during the leap, `gura_gather` [shots] when the last shot has left, `gura_shark` [x, y, z] at the throw. The Action has no network code.
// VI: Ulti trong Burst: nhay lui lo lung, moi Rang mot vien rai cho cac quai quanh do, nin mot nhip roi nem ca map (blast) co sat thuong tang theo so Rang.
public sealed class PNGuraFangAction : PNSkillAction
{
    public const string RingFact = "gura_ring", GatherFact = "gura_gather", SharkFact = "gura_shark";
    public const int MaxFangs = 32, PressBuffer = 2;
    public const float PressLead = .25f;
    // A held button not heard from for this long is taken as let go (its repeats come far more often).
    public const float HoldGrace = .15f;
    private static readonly string[] Numbers = { "aimRadius", "jump", "hoverUp", "hoverBack", "ringRadius", "ringRaise", "firstShot", "minGap", "holdInterval", "autoAfter", "intervalFrom", "intervalTo", "settle", "pause", "flight", "recovery", "perFang" };

    public static void Validate(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform);
        PNBuffContentBatch.Fields(p, "fangCounterId", "aimRadius", "jump", "hoverUp", "hoverBack", "ringRadius", "ringRaise", "firstShot", "minGap", "holdInterval", "autoAfter", "intervalFrom", "intervalTo", "settle", "pause", "flight", "recovery", "perFang", "lockMovement", "holdAbilities", "projectile", "blast");
        EveId.Parse(PNBuffContentBatch.String(p, "fangCounterId"));
        foreach (var key in Numbers) { double n = PNBuffContentBatch.Number(p, key); if (!(n >= 0d && n <= 100d) || key == "aimRadius" && n <= 0d) throw new FormatException("Invalid fang number: " + key); }
        if (p["lockMovement"] != null) PNBuffContentBatch.Bool(p, "lockMovement");
        if (p["holdAbilities"] != null) PNHoldAbilityOperation.Parse(p["holdAbilities"]);
        PNCreateProjectileOperation.Validate(p["projectile"], hub); PNCreateBlastOperation.Validate(p["blast"], hub);
        if (!(PNBuffContentBatch.Object(p["blast"])["input"] is JObject input) || !(input["value"] is JObject value) || value["amount"] == null) throw new FormatException("Fang blast needs an input value with an amount.");
    }

    // The gap before shot `index` (from 1) of `count` when she fires by herself: even steps from `from` (the first gap) to `to` (the last).
    public static float AutoGap(float from, float to, int index, int count)
        => count <= 2 ? from : from + (to - from) * (Math.Min(count - 2, Math.Max(0, index - 1)) / (float)(count - 2));

#if UNITY_5_3_OR_NEWER
    private PNSkillActionContext context; private JObject payload;
    private float age, aimRadius, firstShot, minGap, holdInterval, heldUntil, autoAfter, intervalFrom, intervalTo, settle, pause, flight, recovery, perFang;
    private float lastShot, lastPress, nextAuto, gatherAt = -1f, throwAt, blastAt, endAt;
    private int fangs, fired, waiting; private bool auto, thrown, blasted, ended;
    private PNStat caster, primary;
    private Vector3 primaryPoint, sharkPoint, aim, ringCentre;
    private float ringRadius, jump; private bool ringTold; private bool[] gone;
    private PNSkillOperation movementLock, abilityHold;
    private readonly List<PNSkillOperation> operations = new List<PNSkillOperation>();
    private readonly Dictionary<long, int> shotsAt = new Dictionary<long, int>();
    private readonly List<PNStat> near = new List<PNStat>();
    public int Fangs => fangs;
    public int Fired => fired;
    public bool Automatic => auto;

    // The held trident: its length, and the floor point ahead it points at while she hangs.
    public const float TridentLength = .86f, PointAhead = 2f;

    // Where she hangs, as an offset from her body: up, and back against the aim, stopping short of a wall.
    public static Vector3 Hover(Transform body, Vector3 aim, float up, float back)
    {
        var from = body.position + Vector3.up * .5f;
        if (back > 0f && body.gameObject.scene.GetPhysicsScene().Raycast(from, -aim, out var hit, back + .4f, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore))
            back = Mathf.Max(0f, hit.distance - .4f);
        return Vector3.up * up - aim * back;
    }
    public static Vector3 Hand(Vector3 body, Vector3 lift, Vector3 aim) => body + lift - Vector3.up * .08f + aim * .2f;
    public static Vector3 Pointing(Vector3 body, Vector3 aim) => body + aim * PointAhead + Vector3.up * .1f;
    // The crown of Fangs, close behind her as the view sees it. The view draws it from the same numbers, so a shot leaves its Fang.
    public static Vector3 RingCentre(Vector3 body, Vector3 hover, float raise) => body + hover + Vector3.up * raise + Vector3.forward * .12f;
    public static Vector3 RingOffset(int index, int count, float radius)
    {
        // An arc over her from one side to the other, left to right; past 16 they stand in two rows, one inside the other.
        int total = Mathf.Max(1, count), rows = total > 16 ? 2 : 1, row = index % rows, inRow = (total - row + rows - 1) / rows;
        float a = (200f - (index / rows + .5f) * 220f / inRow) * Mathf.Deg2Rad;
        return new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f) * (radius * (row == 0 ? 1f : .68f));
    }

    // One shot asked for. It waits for the gap (and for `firstShot`); false when none is owed (too early, all asked for, or the buffer is full).
    public bool Press()
    {
        if (ended || context == null || fired >= fangs || age < firstShot - PressLead) return false;
        lastPress = age;
        if (waiting >= PressBuffer || fired + waiting >= fangs) return false;
        waiting++;
        return true;
    }
    // The button is still down (called for each of its repeats): shots keep leaving at `holdInterval` until LetGo, or until the repeats stop.
    public void Hold()
    {
        if (ended || context == null || fired >= fangs) return;
        lastPress = age; heldUntil = age + HoldGrace;
    }
    public void LetGo() => heldUntil = 0f;
    public override bool HasAuxiliaryTimeline => true;

    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        Validate(c.Data.Action, c.Registry);
        if (!c.Direction.HasValue) throw new InvalidOperationException("Fang direction required");
        payload = (JObject)c.Data.Action.Perform;
        float Read(string key) => payload[key].Value<float>();
        aimRadius = Read("aimRadius"); firstShot = Read("firstShot"); minGap = Read("minGap"); holdInterval = Read("holdInterval"); autoAfter = Read("autoAfter"); intervalFrom = Read("intervalFrom"); intervalTo = Read("intervalTo");
        settle = Read("settle"); pause = Read("pause"); flight = Read("flight"); recovery = Read("recovery"); perFang = Read("perFang");
        var counter = c.Skill.Abilities.GetCounter(EveId.Parse(payload["fangCounterId"].Value<string>())); fangs = Math.Min(MaxFangs, Math.Max(1, counter.Current));
        lastShot = float.NegativeInfinity; lastPress = firstShot;
        jump = Read("jump"); ringRadius = Read("ringRadius"); gone = new bool[fangs];
        caster = c.Skill.GetComponent<PNStat>();
        aim = c.Direction.Value; aim.y = 0f; aim = aim.sqrMagnitude > 1e-6f ? aim.normalized : Vector3.right;
        primary = c.Targets.Count > 0 ? c.Targets[0] : null;
        primaryPoint = primary != null ? primary.transform.position : c.Skill.transform.position + aim * 4f;
        ringCentre = RingCentre(c.Skill.transform.position, Hover(c.Skill.transform, aim, Read("hoverUp"), Read("hoverBack")), Read("ringRaise"));
        context = c;
        try
        {
            c.BeginAction();
            if (payload["lockMovement"]?.Value<bool>() == true)
            {
                movementLock = CreateOperation(c, EveId.Parse("base:lock_movement"));
                movementLock.Execute(c, null);
            }
            if (payload["holdAbilities"] != null)
            {
                abilityHold = CreateOperation(c, EveId.Parse("base:hold_ability"));
                abilityHold.Execute(c, payload["holdAbilities"]);
            }
        }
        catch { Dispose(); throw; }
    }
    public override void Perform(PNSkillActionContext c) { }

    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended || context == null) return true;
        age += dt;
        if (Alive(primary)) primaryPoint = primary.transform.position;
        // Told in the middle of the leap, so a machine that only watches has its view placed by then and does not drop it.
        if (!ringTold && age >= jump * .5f) { ringTold = true; if (context.CanPresent) context.Present(RingFact, fangs); }
        if (fired < fangs && age >= firstShot) Volley();
        if (fired >= fangs && gatherAt < 0f)
        {
            gatherAt = age; waiting = 0; throwAt = gatherAt + settle + pause; blastAt = throwAt + flight; endAt = blastAt + recovery;
            if (context.CanPresent) context.Present(GatherFact, fired);
        }
        if (gatherAt >= 0f && !thrown && age >= throwAt) Throw();
        if (thrown && !blasted && age >= blastAt) Blast();
        return blasted && age >= endAt;
    }

    // At most one shot a step: a pressed one when the gap has passed, else a held one, else her own once she has waited long enough.
    private void Volley()
    {
        if (!auto && waiting == 0 && age - lastPress >= autoAfter) { auto = true; nextAuto = age; }
        if (waiting > 0 && age - lastShot >= minGap) { waiting--; Shoot(); }
        else if (age < heldUntil && age - lastShot >= Math.Max(holdInterval, minGap)) Shoot();
        else if (auto && age >= nextAuto && age - lastShot >= minGap) Shoot();
    }
    private void Shoot()
    {
        Fire(); lastShot = age;
        if (auto) nextAuto = age + AutoGap(intervalFrom, intervalTo, fired, fangs);
    }

    private static bool Alive(PNStat stat) => stat != null && stat.isActiveAndEnabled && stat.IsReady && !stat.IsDead;
    private static float Flat(Vector3 value) => value.x * value.x + value.z * value.z;

    // The enemies she can reach now, in `near`.
    private void Look()
    {
        near.Clear();
        var origin = context.Skill.transform.position;
        PNWorldEntityIndex.For(context.World).Near(origin, aimRadius, near);
        int mask = caster != null ? caster.TargetLayers.Mask : 0;
        for (int i = near.Count - 1; i >= 0; i--)
        {
            var stat = near[i];
            if (stat == caster || !Alive(stat) || !stat.HasHealth || ((mask >> stat.gameObject.layer) & 1) == 0 || Flat(stat.transform.position - origin) > aimRadius * aimRadius) near.RemoveAt(i);
        }
    }

    // The least shot at, then the nearest to the primary target.
    private PNStat Next()
    {
        Look();
        PNStat best = null; int bestShots = int.MaxValue; float bestDistance = float.MaxValue;
        foreach (var stat in near)
        {
            shotsAt.TryGetValue(stat.EntityId.Value, out int shots);
            float distance = Flat(stat.transform.position - primaryPoint);
            if (shots < bestShots || shots == bestShots && distance < bestDistance) { best = stat; bestShots = shots; bestDistance = distance; }
        }
        if (best != null) shotsAt[best.EntityId.Value] = bestShots + 1;
        return best;
    }

    private PNSkillActionContext At(PNStat target, Vector3 direction, Vector3? position)
        => new PNSkillActionContext(context.Skill, context.SkillId, context.Data, context.Registry, target != null ? new[] { target } : null, direction, context.Invocation, false, position);

    private void Fire()
    {
        var target = Next();
        var toward = target != null ? target.transform.position - ringCentre : aim; toward.y = 0f;
        toward = toward.sqrMagnitude > 1e-6f ? toward.normalized : aim;
        var from = Leave(toward);
        if (target != null) { var flat = target.transform.position - from; flat.y = 0f; if (flat.sqrMagnitude > 1e-6f) toward = flat.normalized; }
        var shot = At(target, toward, from);
        var launch = CreateOperation(shot, PNProjectileGameplayContent.CreateProjectile); operations.Add(launch);
        launch.Execute(shot, payload["projectile"]);
        fired++;
    }

    // The Fang that leaves: of those still in the ring, the one lying most toward the target (a target up or down the screen takes the top or the bottom of the ring); pulled in short of a wall.
    private Vector3 Leave(Vector3 toward)
    {
        int best = -1; float bestScore = float.NegativeInfinity;
        for (int i = 0; i < gone.Length; i++)
        {
            if (gone[i]) continue;
            var offset = RingOffset(i, gone.Length, 1f);
            float score = offset.x * toward.x + offset.y * toward.z * .5f;
            if (score > bestScore + 1e-4f) { best = i; bestScore = score; }
        }
        if (best < 0) return ringCentre;
        gone[best] = true;
        var out_ = RingOffset(best, gone.Length, ringRadius);
        float length = out_.magnitude;
        if (length > 1e-4f && context.Skill.gameObject.scene.GetPhysicsScene().Raycast(ringCentre, out_ / length, out var hit, length + .25f, LayerMask.GetMask("Wall"), QueryTriggerInteraction.Ignore))
            out_ *= Mathf.Max(0f, hit.distance - .25f) / length;
        return ringCentre + out_;
    }

    // Where the shark goes is settled as it leaves her hand: the primary target, else the enemy nearest to where that one last stood, else that place.
    private void Throw()
    {
        thrown = true;
        sharkPoint = primaryPoint;
        if (!Alive(primary))
        {
            Look();
            float best = float.MaxValue;
            foreach (var stat in near)
            {
                float distance = Flat(stat.transform.position - primaryPoint);
                if (distance < best) { best = distance; sharkPoint = stat.transform.position; }
            }
        }
        if (context.CanPresent) context.Present(SharkFact, sharkPoint.x, sharkPoint.y, sharkPoint.z);
    }

    private void Blast()
    {
        blasted = true;
        var blast = (JObject)payload["blast"].DeepClone(); var value = (JObject)blast["input"]["value"]; value["amount"] = value["amount"].Value<double>() + perFang * fangs;
        var place = At(null, aim, sharkPoint);
        using (var create = CreateOperation(place, PNBlastGameplayContent.CreateBlast)) create.Execute(place, blast);
    }

    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose()
    {
        if (ended) return; ended = true;
        movementLock?.Dispose(); movementLock = null;
        abilityHold?.Dispose(); abilityHold = null;
        foreach (var operation in operations) operation.Dispose();
        operations.Clear(); shotsAt.Clear(); near.Clear(); context = null;
    }
#else
    public override void Start(PNSkillActionContext c) { Validate(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
#endif
}
