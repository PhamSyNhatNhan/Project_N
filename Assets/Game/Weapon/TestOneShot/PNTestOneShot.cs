using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Checks only (stage `test`): a weapon of one shot that recovers for 30 seconds (Docs/SandboxControlsPlan.md, SC2c). Its charge is counted for every copy of the item (`scope: Source`), so five of them are
//     five shots. The behavior asks and spends the Ability like any other and knows nothing about copies; the shot is an effect of its skill.
//     Profile data {actionDataId, readyId}.
// VI: Chỉ để kiểm: vũ khí bắn một phát rồi hồi 30 giây, mỗi cây một lượt riêng. Mã vũ khí không biết gì về chuyện có nhiều cây.
public sealed class PNTestOneShotBehavior : PNHeldActionBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:test_one_shot"), Item = Id, Ready = EveId.Parse("project_n:test_one_shot_ready");
    private readonly EveId actionId, readyId;
    // Evidence for checks: the shots the authority made.
    public static int Shots;

    public PNTestOneShotBehavior(PNSkillBehaviorContext context) : base(context)
    {
        var data = PNBuffContentBatch.Object(context.Profile.Data);
        actionId = EveId.Parse(PNBuffContentBatch.String(data, "actionDataId")); readyId = EveId.Parse(PNBuffContentBatch.String(data, "readyId"));
    }
    public static void Register(EveRegistryHub hub)
        => hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(Id, Id, c => new PNTestOneShotBehavior(c), Validate, PNHeldStrikeBehavior.ValidateReferences));
    private static void Validate(JToken data, EveRegistryHub hub)
    {
        var obj = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(obj, "actionDataId", "readyId");
        EveId.Parse(PNBuffContentBatch.String(obj, "actionDataId")); EveId.Parse(PNBuffContentBatch.String(obj, "readyId"));
    }

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Borrowed || input.Phase != PNSkillInputPhase.Started) return;
        var ready = context.Abilities.GetCooldown(readyId);
        if (!ready.CanConsume()) return;
        Cast(context.TryBegin, () =>
        {
            int yaw = context.Skill.CurrentInvocation.Choose<int>(PNHeldStrikeBehavior.DecisionPoint, () => PNHeldStrikeBehavior.Aim(context.Skill, 8f), value => value >= 0 && value < 360);
            if (!ready.TryConsume()) throw new InvalidOperationException("The shot was spent during its own cast.");
            if (StartAction(actionId, PNHeldStrikeBehavior.Direction(yaw), true).Mode == PNSkillMode.Authority) Shots++;
        });
    }
}
