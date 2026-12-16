using System;
using EveEngine;
using Newtonsoft.Json.Linq;
#if UNITY_5_3_OR_NEWER
using UnityEngine;
#endif

// What one swing is made with and aimed at: given to the Action before it starts. The tool's part is the one source of amount, interval, reach and damage.
public sealed class PNToolSwing
{
    public PNToolItemPart Tool { get; }
    public PNToolTarget Target { get; }
    public PNToolSwing(PNToolItemPart tool, PNToolTarget target) { Tool = tool ?? throw new ArgumentNullException(nameof(tool)); Target = target; }
}
public interface IPNToolSwingAction { void Swing(PNToolSwing swing); }

// EN: `project_n:tool_swing_action` (Docs/ToolWorkPlan.md 3.3, TW2): one swing of whatever tool is held. It lasts the tool's `interval`; at `hitAt` (a part of that time, 0 to 1) the work goes to the one target
//     (PNToolWorkService, which only acts on the authority) and, when the tool has `damage`, the sector in front is swept for enemies. A swing that is cut before `hitAt` does neither. Attack speed does not
//     change it. The registered `perform` payload holds only what every tool shares: {hitAt, radius, angle, thickness, height (0.3), damageStatId, canCrit, tags}.
// VI: Một nhát vung của món đang cầm: dài bằng `interval` của công cụ, tới `hitAt` thì gửi công vào đúng một đích và quét quái trước mặt nếu có `damage`. Bị cắt trước đó thì không có gì xảy ra.
public sealed class PNToolSwingAction : PNSkillAction, IPNToolSwingAction
{
    private static readonly string[] Fields = { "hitAt", "radius", "angle", "thickness", "height", "damageStatId", "canCrit", "tags" };
    public static void Validate(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, Fields);
        double at = PNBuffContentBatch.Number(p, "hitAt"); if (!(at >= 0d && at <= 1d)) throw new FormatException("tool swing hitAt is a part of the swing, 0 to 1.");
        Range(p, "radius", 20); Range(p, "angle", 360); Range(p, "thickness", 10);
        if (p["height"] != null) { double h = PNBuffContentBatch.Number(p, "height"); if (!(h >= 0d && h <= 5d)) throw new FormatException("tool swing height is 0 to 5."); }
        if (p["canCrit"]?.Type != JTokenType.Boolean) throw new FormatException("tool swing canCrit required.");
        Values(p, 1f).ValidateStats(hub);
        new PNStatSet(hub).ResolveDamageType(data.PerformTags);
    }
    private static void Range(JObject p, string key, double most) { double n = PNBuffContentBatch.Number(p, key); if (!(n > 0d && n <= most)) throw new FormatException("tool swing " + key + " is above 0 and at most " + most + "."); }
    private static PNSkillValues Values(JObject p, float percent) => PNSkillValues.Parse(new JObject { ["amount"] = percent, ["statId"] = PNBuffContentBatch.String(p, "damageStatId") });

    private PNToolSwing swing;
    public void Swing(PNToolSwing value) { if (swing != null) throw new InvalidOperationException("A swing is given once."); swing = value ?? throw new ArgumentNullException(nameof(value)); }

#if UNITY_5_3_OR_NEWER
    private PNSkillActionContext context;
    private PNSkillMeleeHitbox box;
    private JObject payload;
    private float age, hitAt;
    private bool hit, ended;
    public override bool HasAuxiliaryTimeline => true;

    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        if (swing == null) throw new InvalidOperationException("A tool swing needs its tool (IPNToolSwingAction.Swing) before it starts.");
        if (!c.Direction.HasValue) throw new InvalidOperationException("A tool swing needs a direction.");
        Validate(c.Data.Action, c.Registry);
        payload = (JObject)c.Data.Action.Perform; hitAt = payload["hitAt"].Value<float>() * swing.Tool.Interval;
        context = c;
        try
        {
            c.BeginAction();
            // for the picture (PNToolSwingView): which tool is swung, and how long
            c.Present(PNToolSwingView.ToolFact, PNToolWorkService.IndexOf(c.Registry, swing.Tool), swing.Tool.Interval);
            if (swing.Tool.Damage > 0f) box = new PNSkillMeleeHitbox(c, c.Skill.GetComponent<PNStat>(), Values(payload, swing.Tool.Damage), null, payload["canCrit"].Value<bool>());
        }
        catch { Dispose(); throw; }
    }
    public override void Perform(PNSkillActionContext c) { }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        if (!hit && age >= hitAt) { hit = true; Hit(); }
        return age >= swing.Tool.Interval;
    }
    private void Hit()
    {
        if (PNToolWorkService.Hit(context, swing) == PNWorkOutcome.Refused) context.Present(PNToolSwingView.BounceFact);
        if (box == null) return;
        var flat = new Vector3(context.Direction.Value.x, 0f, context.Direction.Value.z); flat = flat.sqrMagnitude < 1e-6f ? Vector3.right : flat.normalized;
        var origin = context.Skill.transform.position + Vector3.up * (payload["height"]?.Value<float>() ?? .3f);
        float radius = box.ScaleLength(payload["radius"].Value<float>());
        box.Open(EveHitboxShape.Sector(radius, box.ScaleLength(payload["thickness"].Value<float>()), payload["angle"].Value<float>(), 0f), origin, radius, 0, (point, outcome) => { },
            target => !target.IsDead && PNWorldGameplay.CanTarget(context.Skill, target));
        box.ReportTime = age;
        box.Sample(EveHitboxPose.Planar(origin, flat), age);
    }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose() { if (ended) return; ended = true; box?.Dispose(); box = null; context = null; payload = null; }
#else
    // Standalone validates the registered payload; the swing itself runs in the native checks.
    public override void Start(PNSkillActionContext c) { Validate(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
#endif
}
