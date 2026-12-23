using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

public static class PNSkillBindingContent
{
    public static void RegisterRegistries(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNSkillBehaviorDefinition>();hub.NameRegistry<PNSkillBehaviorDefinition>("skill_behaviors");
        hub.GetOrCreate<PNSkillBindingProfile>();hub.NameRegistry<PNSkillBindingProfile>("skill_binding_profiles");
        hub.GetOrCreate<PNSkillBaseBindings>();hub.NameRegistry<PNSkillBaseBindings>("skill_base_bindings");
    }
    public static void Validate(EveRegistryHub hub)
    {
        foreach(var profile in hub.Get<PNSkillBindingProfile>().Snapshot().Values)profile.Validate(hub);
        foreach(var mapping in hub.Get<PNSkillBaseBindings>().Snapshot().Values)
        {hub.Characters.Get(mapping.Id);foreach(var profile in mapping.Slots.Values)hub.Get<PNSkillBindingProfile>().Get(profile);}
        ValidateSharedAbilities(hub);
    }
    // EN: An Ability id names one state of the entity, and any profile may meet any other on a player's body (an item can be held by every character). So all the profiles in use, and the characters with
    //     slots of their own, declare the same id in the same way; a difference is a load error that names both places instead of a refusal when the item is taken in hand.
    // VI: Một mã Ability là một trạng thái của thân, mà món nào cũng có thể tới tay nhân vật nào. Hai nơi khai khác nhau thì báo ngay lúc nạp và nêu cả hai.
    private static void ValidateSharedAbilities(EveRegistryHub hub)
    {
        var profiles=hub.Get<PNSkillBindingProfile>();
        var seen=new Dictionary<EveId,(string Place,string Schema,bool? Reset)>();
        void Meet(PNAbilityDefinition ability,string place,bool? reset)
        {
            string schema=PNSkillBindingProfile.AbilitySchema(ability);
            if(!seen.TryGetValue(ability.Id,out var first)){seen.Add(ability.Id,(place,schema,reset));return;}
            if(first.Schema!=schema)throw new FormatException("Ability "+ability.Id+" is declared differently by "+first.Place+" and "+place+".");
            if(!first.Reset.HasValue)seen[ability.Id]=(first.Place,schema,reset);
            else if(reset.HasValue&&first.Reset!=reset)throw new FormatException("Ability "+ability.Id+" is reset on death by only one of "+first.Place+" and "+place+" (resetAbilitiesOnDeath).");
        }
        foreach(var profile in profiles.Snapshot().Keys.Where(id=>!profiles.IsUnusedReplacement(id)).OrderBy(id=>id).Select(profiles.GetEffective).Distinct())
            foreach(var ability in profile.Abilities)Meet(ability,"binding profile "+profile.Id,profile.ResetAbilitiesOnDeath);
        // What a held moveset declares for itself: no death rule of its own (dying puts the item away, which ends its States).
        foreach(var moveset in hub.HeldMovesets().Snapshot().Values.OrderBy(x=>x.Id))
            foreach(var ability in PNHeldMovesets.OwnOf(hub,moveset).Abilities)Meet(ability,"held moveset "+moveset.Id,null);
        // A character against the profiles only: two characters never share a body.
        foreach(var mapping in hub.Get<PNSkillBaseBindings>().Snapshot().Values.OrderBy(x=>x.Id))
            foreach(var skill in hub.Characters.Get(mapping.Id).SkillIds.Select(hub.Skills.ResolveIdentity).Distinct())
                if(((hub.Skills.GetEffective(skill).Data as JObject)?["skill"] as JObject)?["abilities"] is JArray own)
                    foreach(var ability in PNAbilityDefinition.Parse(own.ToString()))
                        if(seen.TryGetValue(ability.Id,out var shared)&&shared.Schema!=PNSkillBindingProfile.AbilitySchema(ability))
                            throw new FormatException("Ability "+ability.Id+" is declared differently by "+shared.Place+" and character "+mapping.Id+" (skill "+skill+").");
    }
}
