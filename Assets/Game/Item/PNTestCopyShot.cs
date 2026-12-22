using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Test content (Docs/AbilitySourcePlan.md AB2): a binding profile whose shot is counted per item copy (`scope: Source`), for the checks with real Players. No item uses it; the lease that takes it in hand
//     names the copy. The behavior is the shape of a weapon's own button: it asks and spends an Ability and knows nothing about copies.
// VI: Nội dung thử: bộ kỹ năng có phát bắn tính riêng theo từng món, dùng cho bài kiểm chơi chung. Chưa món nào dùng.
public sealed class PNTestCopyShotBehavior : PNSkillBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:test_copy_shot"), Profile = EveId.Parse("project_n:test_binding_copy_shot"), Ready = EveId.Parse("project_n:test_copy_ready");
    public const double Cooldown = 12d; public const float CastSeconds = .4f;
    private readonly PNSkillBehaviorContext context; private float left; private bool casting;
    // Shots begun in this process (guessed ones too).
    public static int Shots;

    public PNTestCopyShotBehavior(PNSkillBehaviorContext context) { this.context = context; }

    public static void Register(EveRegistryHub hub)
    {
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(Id, Id, c => new PNTestCopyShotBehavior(c)));
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(Id, JObject.Parse("{'categoryIds':['base:attack'],'affectedByAttackSpeed':false,'skill':{}}")));
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(Profile, Id, Id, input: new PlayerSkillInputConfig { PressImmediately = true }, resetAbilitiesOnDeath: false,
            abilities: new[] { new PNAbilitySettings { Id = Ready.ToString(), Kind = PNAbilityKind.Cooldown, Maximum = 1, InitialAmount = 1, Cooldown = Cooldown, ShowInUI = true, Scope = PNBuffInstanceScope.Source }.Create() }));
    }

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Phase != PNSkillInputPhase.Started || input.Borrowed || casting) return;
        var ready = context.Abilities.GetCooldown(Ready);
        if (!ready.CanConsume() || !context.TryBegin()) return;
        casting = true; left = CastSeconds; ready.TryConsume(); context.Commit(); Shots++;
    }
    public override void Advance(float delta) { if (casting && (left -= delta) <= 0f) { casting = false; context.Complete(); } }
    public override void Cancel() { if (!casting) return; casting = false; context.Complete(true); }
    public override void Dispose() => casting = false;
}
