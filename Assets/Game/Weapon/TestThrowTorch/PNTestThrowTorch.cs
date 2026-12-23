using EveEngine;
using UnityEngine;

// EN: Checks only (stage `test`): a torch that is put down with one button and thrown with another (Docs/SandboxControlsPlan.md, SC2b). It shows what a thing with several uses costs: the first button is the shared
//     placing profile, only the throw is its own code. The throw is a cast like any other: the projectile is an effect of its skill, and the Action takes one torch from the stack.
// VI: Chỉ để kiểm: một cây đuốc đặt bằng nút này, ném bằng nút kia. Nút đặt dùng chung, chỉ cú ném có mã riêng: đạn là hiệu ứng của chiêu, Action lấy một cây khỏi chồng.
public sealed class PNTestThrowTorchBehavior : PNHeldActionBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:test_throw_torch");
    // Seconds from one throw to the next; a check's number, so not in the data.
    private const float Pause = .4f;
    private readonly EveId actionId;
    // Evidence for checks: the throws the authority made.
    public static int Thrown;

    public PNTestThrowTorchBehavior(PNSkillBehaviorContext context) : base(context) => actionId = EveId.Parse(PNBuffContentBatch.String(PNBuffContentBatch.Object(context.Profile.Data), "actionDataId"));
    public static void Register(EveRegistryHub hub)
        => hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(Id, Id, c => new PNTestThrowTorchBehavior(c), PNHandUseBase.Validate, PNHeldStrikeBehavior.ValidateReferences));

    public override void Input(PNSkillInputEvent input)
    {
#if UNITY_5_3_OR_NEWER
        bool press = input.Phase == PNSkillInputPhase.Started && input.Interaction == PNSkillInteraction.Tap, held = input.Phase == PNSkillInputPhase.Performed && input.Interaction == PNSkillInteraction.Repeat;
        if (input.Borrowed || !press && !held || !(context.Skill is PNPlayerSkill body) || !PNHandPlacing.InHand(body, out _, out int slot)) return;
        Cast(context.TryBegin, () =>
        {
            int yaw = context.Skill.CurrentInvocation.Choose<int>(PNHeldStrikeBehavior.DecisionPoint, () => PNHeldStrikeBehavior.Aim(context.Skill, 8f), value => value >= 0 && value < 360);
            var cast = StartAction(actionId, PNHeldStrikeBehavior.Direction(yaw), true, action => ((IPNHandItemAction)action).Use(new PNHandUse(new PNPlaceRequest(slot), 0f, Pause, spend: 1)));
            if (cast.Mode == PNSkillMode.Authority) Thrown++;
        });
#endif
    }
}
