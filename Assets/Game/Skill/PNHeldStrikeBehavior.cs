using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Skill binding behavior of a held weapon's strike (Docs/ItemFoundationPlan.md 0.21, the practice sword): on a press it begins the cast, makes ONE decision (`strike_yaw`, whole degrees) and runs the
//     profile's strike Action that way; the cast ends with the Action. No target is needed: a strike at nothing just swings. The aim is where this machine's player points (`PNPlayerSkill.AimPoint`, the
//     mouse), else the nearest enemy within `reach`, else the way the body last moved; the host takes the owner's choice through the decision. A press while it swings does nothing.
//     Profile data {actionDataId, reach (metres, default 3)}. It has no network code.
// VI: Hành vi đòn chém của vũ khí đang cầm: một điểm quyết định (hướng chém), chạy Action của đòn theo hướng đó. Ngắm theo chuột của máy mình, không có thì quái gần nhất, không có nữa thì hướng đang đi.
public sealed class PNHeldStrikeBehavior : PNSkillBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:held_strike");
    public const string DecisionPoint = "strike_yaw";
    public const double DefaultReach = 3d;
    private readonly PNSkillBehaviorContext context;
    private readonly EveId actionId;
    private readonly float reach;
    private PNSkillAction action; private PNSkillActionContext actionContext; private bool casting;
    public static int Strikes;

    public PNHeldStrikeBehavior(PNSkillBehaviorContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        var data = PNBuffContentBatch.Object(context.Profile.Data);
        actionId = EveId.Parse(PNBuffContentBatch.String(data, "actionDataId"));
        reach = data["reach"] == null ? (float)DefaultReach : (float)PNBuffContentBatch.Number(data, "reach");
    }
    public static void Validate(JToken data, EveRegistryHub hub)
    {
        var obj = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(obj, "actionDataId", "reach");
        EveId.Parse(PNBuffContentBatch.String(obj, "actionDataId"));
        if (obj["reach"] != null) { double value = PNBuffContentBatch.Number(obj, "reach"); if (!(value > 0d && value <= 50d)) throw new FormatException("held_strike reach must be in (0, 50]."); }
    }
    public static void ValidateReferences(PNContentReferenceContext context, JToken data)
        => context.Require<EveSkillDefinition>(PNBuffContentBatch.Object(data)["actionDataId"], "actionDataId");

    public override void Input(PNSkillInputEvent input) { if (input.Phase == PNSkillInputPhase.Started && !input.Borrowed) Cast(); }

    public bool Cast()
    {
        if (casting || !context.TryBegin()) return false;
        casting = true; bool failed = true;
        try
        {
            int yaw = context.Skill.CurrentInvocation.Choose<int>(DecisionPoint, () => Aim(context.Skill, reach), value => value >= 0 && value < 360);
            var direction = Direction(yaw);
            action = context.CreateAction(actionId, out actionContext, Array.Empty<PNStat>(), direction);
            (action as IPNSkillMotionAction)?.BindMovementOwner(() => context.Skill.CancelBindingExecution());
            context.Skill.GetComponent<PNPlayerMove>()?.FaceSkillDirection(new Vector2(direction.x, direction.z));
            action.Start(actionContext); action.Perform(actionContext);
            context.Commit(null, direction);
            if (actionContext.Mode == PNSkillMode.Authority) Strikes++;
            failed = false; return true;
        }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
    }

    internal static Vector3 Direction(int yaw) { double radians = yaw * Math.PI / 180d; return new Vector3((float)Math.Cos(radians), 0f, (float)Math.Sin(radians)); }
    // Where a held thing is swung on this machine (shared with a tool): whole degrees on the ground, 0 = +x, counterclockwise toward +z.
    internal static int Aim(PNSkill skill, float reach)
    {
        var self = skill.transform.position;
        Vector3 toward = Vector3.zero;
        if (skill is PNPlayerSkill player && player.AimPoint.HasValue) toward = player.AimPoint.Value - self;
        if (new Vector2(toward.x, toward.z).sqrMagnitude < 1e-4f)
        {
#if UNITY_5_3_OR_NEWER
            var stat = skill.GetComponent<PNStat>();
            var target = stat == null ? null : PNAutoTarget.For(stat).Resolve(reach, stat.TargetLayers.Mask, PNTargetRule.Autotarget(PNTargetMode.Nearest));
            if (target != null) toward = target.transform.position - self;
#endif
        }
        if (new Vector2(toward.x, toward.z).sqrMagnitude < 1e-4f)
        {
            var move = skill.GetComponent<PNMove>(); var last = move != null ? move.LastMoveDirection : Vector2.right;
            toward = last.sqrMagnitude < 1e-6f ? Vector3.right : new Vector3(last.x, 0f, last.y);
        }
        int degrees = (int)Math.Round(Math.Atan2(toward.z, toward.x) * 180d / Math.PI);
        return ((degrees % 360) + 360) % 360;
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
        if (!done) return;
        bool failed = true;
        try { action.Exit(actionContext); failed = false; }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
        Finish(false);
    }

    public override void Cancel()
    {
        if (!casting) return;
        try { action?.Cancel(actionContext); } finally { DisposeAction(); casting = false; }
    }
    private void Finish(bool cancelled) { var owner = casting; DisposeAction(); casting = false; if (owner) context.Complete(cancelled); }
    private void DisposeAction() { try { action?.Dispose(); } finally { action = null; actionContext = null; } }
    public override void Dispose() { DisposeAction(); casting = false; }
}
