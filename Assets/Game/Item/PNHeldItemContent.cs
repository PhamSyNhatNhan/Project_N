using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What held items need that is not JSON (Docs/ItemFoundationPlan.md 0.21): the `project_n:held_strike` behavior and the practice sword's slash (its skill data and binding profile). The sword itself,
//     its `project_n:held` part and the sandbox control layouts are JSON (BaseContent/items). The slash is a registered `combo_strike_action` with no picture yet.
// VI: Phần không phải JSON của món cầm tay: hành vi `held_strike` và đòn chém của kiếm tập (dữ liệu kỹ năng và bộ kỹ năng). Đòn chém chưa có hình.
public static class PNHeldItemContent
{
    public static readonly EveId PracticeSlash = EveId.Parse("project_n:practice_slash");
    public static readonly EveId PracticeSlashProfile = EveId.Parse("project_n:binding_practice_slash");

    public static void Register(EveRegistryHub hub)
    {
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(PNHeldStrikeBehavior.Id, PNHeldStrikeBehavior.Id, c => new PNHeldStrikeBehavior(c), PNHeldStrikeBehavior.Validate, PNHeldStrikeBehavior.ValidateReferences));
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(PracticeSlash, JObject.Parse(@"{
          'categoryIds':['base:attack'],'affectedByAttackSpeed':true,'skill':{},
          'action':{'id':'project_n:combo_strike_action','start':{},'perform':{
            'tags':['base:physical','base:attack'],'duration':0.4,'radius':1.7,'angle':120,'thickness':0.7,'height':0.3,'canCrit':true,
            'hits':[{'at':0.12,'value':{'amount':100,'statId':'base:attack_power'}}]},'exit':{},'cancel':{}}}")));
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(PracticeSlashProfile, PracticeSlash, PNHeldStrikeBehavior.Id, new JObject { ["actionDataId"] = PracticeSlash.ToString(), ["reach"] = 3 },
            new PlayerSkillInputConfig { PressImmediately = true }, actionDataIds: new[] { PracticeSlash }));
    }
}
