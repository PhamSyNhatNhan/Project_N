using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Skill binding behavior of a held tool (Docs/ToolWorkPlan.md 4, TW2): ONE behavior, profile and Action for every tool; the numbers come from the item part `project_n:tool` of what is held. A press swings
//     once, holding the button swings again as soon as the last swing is over. Each swing makes two decisions on the owner's machine: `tool_target` (PNToolTarget: the thing or ground under the pointer)
//     and `tool_yaw` (where it faces). The host takes them or, when the target did not come or is no target, swings at nothing: it never picks another one. The target is checked again where the work is
//     done (PNToolWorkService). A press that began on a thing only hits things while it is held, one that began on ground only ground. Profile data {actionDataId, reach (metres an enemy is faced from)}.
// VI: Hành vi vung công cụ, dùng chung cho mọi công cụ; số liệu ở phần `tool` của món đang cầm. Giữ chuột thì vung tiếp. Mỗi nhát hỏi đích và hướng ở máy người chơi; máy chủ không tự chọn đích thay.
public sealed class PNHeldToolBehavior : PNHeldActionBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:held_tool");
    public const string TargetPoint = "tool_target", YawPoint = "tool_yaw";
    private readonly EveId actionId;
    private readonly float reach;
    // What the press that is being held began on; only this machine's own choice of a target reads it.
    private PNToolTargetKind began;
    // Evidence for checks: the swings the authority began, and what the last one was aimed at.
    public static int Swings { get; private set; }
    public static PNToolTarget LastTarget { get; private set; }

    public PNHeldToolBehavior(PNSkillBehaviorContext context) : base(context)
    {
        var data = PNBuffContentBatch.Object(context.Profile.Data);
        actionId = EveId.Parse(PNBuffContentBatch.String(data, "actionDataId"));
        reach = data["reach"] == null ? (float)PNHeldStrikeBehavior.DefaultReach : (float)PNBuffContentBatch.Number(data, "reach");
    }

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Borrowed) return;
        bool held = input.Interaction == PNSkillInteraction.Repeat && input.Phase == PNSkillInputPhase.Performed;
        bool press = input.Interaction == PNSkillInteraction.Tap && input.Phase == PNSkillInputPhase.Started;
        if (press) began = PNToolTargetKind.None;
        if (press || held) Swing();
    }

    private void Swing()
    {
#if UNITY_5_3_OR_NEWER
        if (Casting) return;
        var tool = PNToolWorkService.ToolOf(context.Skill); if (tool == null) return;
        Cast(context.TryBegin, () =>
        {
            var cast = context.Skill.CurrentInvocation;
            var text = cast.Choose<string>(TargetPoint, () => PNToolWorkService.Aim(context.Skill, tool, began).Encode(), value => PNToolTarget.TryParse(value, out _), otherwise: () => PNToolTarget.None.Encode());
            PNToolTarget.TryParse(text, out var target);
            if (began == PNToolTargetKind.None) began = target.Kind;
            int yaw = cast.Choose<int>(YawPoint, () => PNToolWorkService.Facing(context.Skill, target) ?? PNHeldStrikeBehavior.Aim(context.Skill, reach), value => value >= 0 && value < 360);
            var started = StartAction(actionId, PNHeldStrikeBehavior.Direction(yaw), true,
                action => (action as IPNToolSwingAction ?? throw new InvalidOperationException("The tool's Action does not take a tool swing (IPNToolSwingAction).")).Swing(new PNToolSwing(tool, target)));
            if (started.Mode == PNSkillMode.Authority) { Swings++; LastTarget = target; }
        });
#endif
    }
}
