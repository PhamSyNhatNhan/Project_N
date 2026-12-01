using System;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The Ultimate slot while Gura is in Burst (Docs/GuraCharacter.md 4.4): its own profile, bound to the slot by the Burst state (`stateEffects.binding`). It runs one registered Action (`fangs`).
//     The profile borrows the Attack slot (`borrowSlots`): while the cast runs, each tap of a borrowed slot fires one shot and holding it keeps them leaving. A Fang is spent as its shot leaves; the rest are spent and the Burst ends
//     when the cast does, however it ends. Profile data {reach, fangs, fangId, burstStateId}. It has no network code.
// VI: O Ultimate khi dang Burst: profile rieng, gan vao o theo trang thai Burst. Muon nut Attack de ban tung vien; ban vien nao tru Rang vien do; xong hoac bi cat thi tat Burst.
public sealed class GuraBurstUltimateBehavior : PNSkillBehavior
{
    private readonly PNSkillBehaviorContext context;
    private readonly EveId fangsId, fangCounterId, burstStateId;
    private readonly float reach;
    private PNSkillAction action; private PNSkillActionContext actionContext;
    private bool casting; private int total;
    public static int Casts, Cancels;
    public bool IsCasting => casting;

    public GuraBurstUltimateBehavior(PNSkillBehaviorContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        var data = PNBuffContentBatch.Object(context.Profile.Data);
        reach = (float)PNBuffContentBatch.Number(data, "reach"); fangsId = EveId.Parse(PNBuffContentBatch.String(data, "fangs"));
        fangCounterId = EveId.Parse(PNBuffContentBatch.String(data, "fangId")); burstStateId = EveId.Parse(PNBuffContentBatch.String(data, "burstStateId"));
    }
    public static void Validate(JToken data, EveRegistryHub hub)
    {
        var obj = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(obj, "reach", "fangs", "fangId", "burstStateId");
        foreach (var key in new[] { "fangs", "fangId", "burstStateId" }) EveId.Parse(PNBuffContentBatch.String(obj, key));
        double far = PNBuffContentBatch.Number(obj, "reach"); if (!(far > 0d && far <= 50d)) throw new FormatException("gura_burst_ultimate reach must be in (0, 50].");
    }
    public static void ValidateReferences(PNContentReferenceContext context, JToken data)
    {
        context.Require<EveSkillDefinition>(PNBuffContentBatch.Object(data)["fangs"], "fangs");
    }

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Borrowed)
        {
#if UNITY_5_3_OR_NEWER
            if (casting && action is PNGuraFangAction volley)
            {
                if (input.Interaction == PNSkillInteraction.Tap && input.Phase == PNSkillInputPhase.Started) volley.Press();
                else if (input.Interaction == PNSkillInteraction.Repeat && input.Phase == PNSkillInputPhase.Performed) volley.Hold();
                else if (input.Interaction == PNSkillInteraction.Repeat && input.Phase == PNSkillInputPhase.Canceled) volley.LetGo();
            }
#endif
            return;
        }
        if (input.Phase != PNSkillInputPhase.Performed || casting) return;
        if (input.Interaction == PNSkillInteraction.Tap || input.Interaction == PNSkillInteraction.Hold) Cast();
    }

    // Public so a fixture can cast without input.
    public bool Cast()
    {
        if (casting) return false;
        var fangs = context.Abilities.GetCounter(fangCounterId);
        if (fangs.Current < 1) return false;
        if (!context.TryBegin()) return false;
        casting = true; total = fangs.Current; bool failed = true;
        try
        {
            var stat = context.Skill.GetComponent<PNStat>();
            var target = context.Skill.CurrentInvocation.Choose<PNStat>(GuraUltimateBehavior.DecisionPoint, () => GuraUltimateBehavior.Nearest(stat, reach), null, reach);
            var direction = GuraUltimateBehavior.AimAt(context.Skill, target);
            action = context.CreateAction(fangsId, out actionContext, target != null && target.IsReady ? new[] { target } : Array.Empty<PNStat>(), direction);
            context.Skill.GetComponent<PNPlayerMove>()?.FaceSkillDirection(new Vector2(direction.x, direction.z));
            action.Start(actionContext); action.Perform(actionContext);
            context.Commit(target != null ? new[] { target } : null, direction);
            if (actionContext.Mode == PNSkillMode.Authority) Casts++;
            failed = false; return true;
        }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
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
            SpendFired();
        }
        catch { try { action.Cancel(actionContext); } catch { } Finish(true); throw; }
        if (!done) return;
        try { action.Exit(actionContext); } finally { DisposeAction(); }
        Finish(false);
    }

    // The Fang counter shows what is left to fire (set, not subtracted: a replay of the same step writes the same value).
    private void SpendFired()
    {
#if UNITY_5_3_OR_NEWER
        if (!(action is PNGuraFangAction volley)) return;
        var counter = context.Abilities.GetCounter(fangCounterId); int left = Math.Max(0, total - volley.Fired);
        if (counter.Current != left) counter.SetAmount(left);
#endif
    }

    public override void Cancel()
    {
        if (!casting) return;
        Cancels++;
        try { action?.Cancel(actionContext); } finally { DisposeAction(); casting = false; EndBurst(); }
    }
    private void EndBurst()
    {
        var abilities = context.Abilities;
        abilities.GetCounter(fangCounterId).SetAmount(0);
        GuraResources.End(abilities, burstStateId); GuraResources.End(abilities, PNGuraContent.ChainState); GuraResources.End(abilities, PNGuraContent.Chain6); GuraResources.End(abilities, PNGuraContent.Chain12);
    }
    // The Burst ends while the cast is still the running one, so the binding it brought goes back without cutting anything.
    private void Finish(bool cancelled)
    {
        var owner = casting; DisposeAction(); casting = false;
        if (!owner) return;
        try { EndBurst(); } finally { context.Complete(cancelled); }
    }
    private void DisposeAction() { try { action?.Dispose(); } finally { action = null; actionContext = null; } }
    public override void Dispose() { DisposeAction(); casting = false; }
}
