using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Skill binding behavior of a held weapon's strike (Docs/SandboxControlsPlan.md 5, the practice sword): on a press, and again and again while the button is held (a profile with HoldMode Repeat), it begins the cast, makes ONE decision (`strike_yaw`, whole degrees) and runs the
//     profile's strike Action that way; the cast ends with the Action. No target is needed: a strike at nothing just swings. The aim is where this machine's player points (`PNPlayerSkill.AimPoint`, the
//     mouse), else the nearest enemy within `reach`, else the way the body last moved; the host takes the owner's choice through the decision. A press while it swings does nothing.
//     Profile data {actionDataId, reach (metres, default 3)}. It has no network code.
// VI: Hành vi đòn chém của vũ khí đang cầm: một điểm quyết định (hướng chém), chạy Action của đòn theo hướng đó. Ngắm theo chuột của máy mình, không có thì quái gần nhất, không có nữa thì hướng đang đi.
public sealed class PNHeldStrikeBehavior : PNHeldActionBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:held_strike");
    public const string DecisionPoint = "strike_yaw";
    public const double DefaultReach = 3d;
    private readonly EveId actionId;
    private readonly float reach;
    public static int Strikes;

    public PNHeldStrikeBehavior(PNSkillBehaviorContext context) : base(context)
    {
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

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Borrowed) return;
        if (input.Phase == PNSkillInputPhase.Started && input.Interaction != PNSkillInteraction.Repeat || input.Phase == PNSkillInputPhase.Performed && input.Interaction == PNSkillInteraction.Repeat) Strike();
    }

    private void Strike() => Cast(context.TryBegin, () =>
    {
        int yaw = context.Skill.CurrentInvocation.Choose<int>(DecisionPoint, () => Aim(context.Skill, reach), value => value >= 0 && value < 360);
        if (StartAction(actionId, Direction(yaw), true).Mode == PNSkillMode.Authority) Strikes++;
    });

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
}
