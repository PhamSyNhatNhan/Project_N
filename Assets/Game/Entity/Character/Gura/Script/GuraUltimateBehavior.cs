using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Gura's Ultimate slot outside Burst (Docs/GuraCharacter.md 4.3). One cast is a short chain of registered Actions run one after the other over several frames (`Advance`):
//                      tap  -> [shark]                    (the water shark lunges up to 1.5 m, 1.5 m blast); gives BurstStack, cooldown 25 s
//                      hold -> [dive, shark]              (the dive: up to 4 s, untouchable and still able to move; releasing or the time running out calls the shark)
//     In Burst the slot is bound to `GuraBurstUltimateBehavior`; this one does not cast there. The profile borrows the Attack slot only so that a press during a cast reaches nothing else.
//     The dive's immunity is a Buff the dive skill's own `effects` apply and take back (no code here). One decision per cast (`ultimate_target`: the nearest enemy in reach).
//     Profile data {cooldownAbilityId, reach, shark, dive, gain{burst,wave,cut}}. It has no network code.
// VI: O Ultimate cua Gura ngoai Burst: tap = ca map; giu = lan (bat tu, van di chuyen), tha/het gio thi ca map. Trong Burst o nay doi sang GuraBurstUltimateBehavior.
public sealed class GuraUltimateBehavior : PNSkillBehavior
{
    public const string DecisionPoint = "ultimate_target";
    private readonly PNSkillBehaviorContext context;
    private readonly EveId cooldownId, sharkId, diveId;
    private readonly float reach; private readonly int gainBurst, gainWave; private readonly double gainCut;
    private readonly Queue<EveId> phases = new Queue<EveId>();
    private PNSkillAction action; private PNSkillActionContext actionContext; private EveId current; private bool casting, released, diving;
    private PNStat target; private Vector3 direction; private PNStat stat;
    public static int Casts, Dives, Cancels;
    public bool IsCasting => casting;
    public bool IsDiving => casting && diving;

    public GuraUltimateBehavior(PNSkillBehaviorContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        var data = PNBuffContentBatch.Object(context.Profile.Data);
        cooldownId = EveId.Parse(PNBuffContentBatch.String(data, "cooldownAbilityId")); sharkId = EveId.Parse(PNBuffContentBatch.String(data, "shark")); diveId = EveId.Parse(PNBuffContentBatch.String(data, "dive"));
        reach = (float)PNBuffContentBatch.Number(data, "reach");
        var gain = (JObject)data["gain"]; gainBurst = PNBuffContentBatch.Integer(gain, "burst"); gainWave = PNBuffContentBatch.Integer(gain, "wave"); gainCut = PNBuffContentBatch.Number(gain, "cut");
    }
    public static void Validate(JToken data, EveRegistryHub hub)
    {
        var obj = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(obj, "cooldownAbilityId", "reach", "shark", "dive", "gain");
        EveId.Parse(PNBuffContentBatch.String(obj, "cooldownAbilityId")); EveId.Parse(PNBuffContentBatch.String(obj, "shark")); EveId.Parse(PNBuffContentBatch.String(obj, "dive"));
        double r = PNBuffContentBatch.Number(obj, "reach"); if (!(r > 0d && r <= 50d)) throw new FormatException("gura_ultimate reach must be in (0, 50].");
        var gain = PNBuffContentBatch.Object(obj["gain"]); PNBuffContentBatch.Fields(gain, "burst", "wave", "cut"); PNBuffContentBatch.Integer(gain, "burst"); PNBuffContentBatch.Integer(gain, "wave"); PNBuffContentBatch.Number(gain, "cut");
    }
    public static void ValidateReferences(PNContentReferenceContext context, JToken data)
    {
        var obj = PNBuffContentBatch.Object(data);
        context.Require<EveSkillDefinition>(obj["shark"], "shark"); context.Require<EveSkillDefinition>(obj["dive"], "dive");
    }

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Borrowed) return;
        // Releasing a held press ends the dive; a tap or a hold that has lasted long enough starts the cast.
        if (input.Interaction == PNSkillInteraction.Hold && input.Phase == PNSkillInputPhase.Canceled) { if (casting && diving) released = true; return; }
        if (input.Phase != PNSkillInputPhase.Performed || casting) return;
        if (input.Interaction == PNSkillInteraction.Tap) Cast(false);
        else if (input.Interaction == PNSkillInteraction.Hold) Cast(true);
    }

    // Public so a fixture can cast without input.
    public bool Cast(bool hold)
    {
        if (casting) return false;
        var abilities = context.Abilities;
        var cooldown = abilities.GetCooldown(cooldownId);
        // In Burst the slot has its own profile; a guess made before this machine heard of the change must not call the shark.
        if (GuraResources.InBurst(abilities) || !cooldown.CanConsume()) return false;
        if (!context.TryBegin()) return false;
        casting = true; released = false; diving = false; bool failed = true;
        try
        {
            stat = context.Skill.GetComponent<PNStat>();
            target = context.Skill.CurrentInvocation.Choose<PNStat>(DecisionPoint, () => Nearest(stat, reach), null, reach);
            direction = AimAt(context.Skill, target);
            phases.Clear();
            if (hold) phases.Enqueue(diveId); phases.Enqueue(sharkId);
            if (!cooldown.TryConsume()) throw new InvalidOperationException("Ultimate cooldown changed during the cast.");
            bool authority = StartNext(true);
            context.Commit(target != null ? new[] { target } : null, direction);
            if (authority) Casts++;
            failed = false; return true;
        }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
    }

    // Starts the next phase; true when this machine has the authority's view of the cast.
    private bool StartNext(bool first)
    {
        current = phases.Dequeue(); DisposeAction();
        action = context.CreateAction(current, out actionContext, target != null && target.IsReady ? new[] { target } : Array.Empty<PNStat>(), direction);
#if UNITY_5_3_OR_NEWER
        if (current.Equals(sharkId) && action is PNComboStrikeAction bite) bite.PresentFirstStepEnd = true;
#endif
        (action as IPNSkillMotionAction)?.BindMovementOwner(() => context.Skill.CancelBindingExecution());
        context.Skill.GetComponent<PNPlayerMove>()?.FaceSkillDirection(new Vector2(direction.x, direction.z));
        action.Start(actionContext); action.Perform(actionContext);
        diving = current.Equals(diveId); if (diving) Dives++;
        return actionContext.Mode == PNSkillMode.Authority;
    }

    internal static PNStat Nearest(PNStat stat, float within)
    {
#if UNITY_5_3_OR_NEWER
        return PNAutoTarget.For(stat).Resolve(within, stat.TargetLayers.Mask, PNTargetRule.Autotarget(PNTargetMode.Nearest));
#else
        return null;
#endif
    }
    internal static Vector3 AimAt(PNSkill skill, PNStat t)
    {
#if UNITY_5_3_OR_NEWER
        var self = skill.transform.position;
        if (t != null) { var toward = t.transform.position - self; toward.y = 0; if (toward.sqrMagnitude > 1e-6f) return toward.normalized; }
        var move = skill.GetComponent<PNMove>(); var last = move != null ? move.LastMoveDirection : Vector2.right;
        return last.sqrMagnitude < 1e-6f ? Vector3.right : new Vector3(last.x, 0f, last.y).normalized;
#else
        return Vector3.right;
#endif
    }

    public override void Advance(float delta)
    {
        if (!casting || action == null) return;
        bool done = false;
        try
        {
            using var frame = context.Skill.BeginActionExecutionFrame(delta);
            if (delta == 0f) { frame.Hold(actionContext); done = action.AdvanceAuxiliary(0f); }
            else frame.Advance(actionContext, delta, 1d, step => done = action.AdvanceAuxiliary(step));
        }
        catch { try { action.Cancel(actionContext); } catch { } Finish(true); throw; }
        // The dive ends when the player lets go: the dive is taken back (its immunity with it) and the shark follows.
        if (diving && released && !done)
        {
            try { action.Cancel(actionContext); } finally { DisposeAction(); }
            released = false; diving = false; StartNext(false); return;
        }
        if (!done) return;
        try { action.Exit(actionContext); } finally { DisposeAction(); }
        if (phases.Count > 0) { diving = false; StartNext(false); return; }
        Finish(false);
    }

    public override void Cancel()
    {
        if (!casting) return;
        Cancels++;
        try { action?.Cancel(actionContext); } finally { DisposeAction(); casting = false; phases.Clear(); }
    }
    private void Finish(bool cancelled) { var owner = casting; DisposeAction(); casting = false; diving = false; phases.Clear(); if (owner) context.Complete(cancelled); }
    private void DisposeAction() { try { action?.Dispose(); } finally { action = null; actionContext = null; } }
    public override void Dispose() { DisposeAction(); casting = false; phases.Clear(); }
}
