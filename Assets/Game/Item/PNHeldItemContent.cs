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
        // Tools (Docs/ToolWorkPlan.md 3.3, TW2): one behavior, skill and profile for every item with the part `project_n:tool`; a tool is an item in JSON and nothing else.
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(PNHeldToolBehavior.Id, PNHeldToolBehavior.Id, c => new PNHeldToolBehavior(c), PNHeldStrikeBehavior.Validate, PNHeldStrikeBehavior.ValidateReferences));
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(PNToolIds.Skill, JObject.Parse(@"{
          'categoryIds':[],'affectedByAttackSpeed':false,'skill':{},
          'action':{'id':'project_n:tool_swing_action','start':{},'perform':{
            'tags':['base:physical'],'hitAt':0.4,'radius':1.6,'angle':110,'thickness':0.7,'height':0.3,'damageStatId':'base:attack_power','canCrit':false},'exit':{},'cancel':{}}}")));
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(PNToolIds.Profile, PNToolIds.Skill, PNHeldToolBehavior.Id, new JObject { ["actionDataId"] = PNToolIds.Skill.ToString(), ["reach"] = 2.5 },
            new PlayerSkillInputConfig { TapDuration = .15f, HoldMode = PlayerSkillHoldMode.Repeat, RepeatDelay = .16f, RepeatInterval = .05f }, actionDataIds: new[] { PNToolIds.Skill }));
    }
}
