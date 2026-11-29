#if UNITY_EDITOR
using System;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The registered `project_n:hold_ability` Operation on a live character (Docs/AbilityHoldPlan.md H3). Run in Play Mode on an offline (authority) session with a loaded entity that has a timed State:
// `RunOn(skill, stateId, skillId)` (`skillId`: one of its skills, whose data the Action context carries). The clock is advanced by hand inside the call, so no frame passes; the State is left as found (ended if it was not on).
public static class PNAbilityHoldEditorChecks
{
    public static string RunOn(PNSkill skill, EveId stateId, EveId skillId)
    {
        if (skill == null || !EveRegistrySession.IsReady) throw new InvalidOperationException("A ready session and a loaded skill are required.");
        var hub = EveRegistrySession.Context.Registry; var abilities = skill.Abilities; int checks = 0;
        void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("Ability hold check failed: " + what); checks++; }
        var state = abilities.Find(stateId).OfType<PNAbilityState>().First(); bool wasOn = state.IsActive;
        if (!wasOn) Check(state.TryActivate(), "the State can be turned on for the check");
        var data = PNSkillData.Parse(hub.Skills.GetEffective(skillId).Data);
        PNSkillActionContext Context() => new PNSkillActionContext(skill, skillId, data, hub, null, Vector3.right, null, true, skill.transform.position);
        PNSkillOperation Create() => hub.Operations().Get(EveId.Parse("base:hold_ability")).Create();
        try
        {
            Check(hub.Operations().Get(EveId.Parse("base:hold_ability")).ImplementationType == typeof(PNHoldAbilityOperation), "base:hold_ability resolves to the registered implementation");
            var ids = JObject.Parse("{'target':'Ids','ids':['" + stateId + "'],'parts':['Duration']}");
            using (var op = Create())
            {
                op.Execute(Context(), ids);
                double before = state.DurationRemaining.Value; abilities.Advance(.5);
                Check(((PNHoldAbilityOperation)op).IsHolding && Math.Abs(state.DurationRemaining.Value - before) < 1e-9 && state.HeldParts == PNAbilityHoldParts.Duration, "an Ids hold stands the State's duration still");
                bool twice = false; try { op.Execute(Context(), ids); } catch (InvalidOperationException) { twice = true; }
                Check(twice, "the Operation runs once");
                op.Cancel();
                before = state.DurationRemaining.Value; abilities.Advance(.25);
                Check(!((PNHoldAbilityOperation)op).IsHolding && Math.Abs(before - state.DurationRemaining.Value - .25) < 1e-9, "Cancel lets the clock run again");
            }
            var clock = state.Definition.Clock.ToString();
            using (var op = Create())
            {
                op.Execute(Context(), JObject.Parse("{'target':'Clocks','clocks':['" + clock + "'],'parts':['Duration']}"));
                Check(state.HeldParts == PNAbilityHoldParts.Duration, "a Clocks hold covers a State on that clock");
            }
            Check(state.HeldParts == PNAbilityHoldParts.None && abilities.Holds.Count == 0, "Dispose releases (using block)");
            using (var op = Create())
            {
                op.Execute(Context(), JObject.Parse("{'target':'All','parts':['Duration','Cooldown']}"));
                Check(state.HeldParts == (PNAbilityHoldParts.Duration | PNAbilityHoldParts.Cooldown), "an All hold covers both parts of a State");
            }
            foreach (var bad in new[] { "{'target':'Ids','parts':['Duration']}", "{'target':'All','ids':['" + stateId + "'],'parts':['Duration']}", "{'target':'Clocks','clocks':['Wall'],'parts':['Duration']}",
                "{'target':'All','parts':[]}", "{'target':'All','parts':['duration']}", "{'target':'Some','parts':['Duration']}", "{'target':'All','parts':['Duration'],'extra':1}" })
            {
                bool refused = false; try { PNHoldAbilityOperation.Parse(JObject.Parse(bad)); } catch (FormatException) { refused = true; } catch (ArgumentException) { refused = true; }
                Check(refused, "payload refused: " + bad);
            }
        }
        finally { if (!wasOn && state.IsAttached && state.IsActive) state.End(); }
        return "PASS " + checks + " hold_ability checks (registry, Ids / Clocks / All, runs once, Cancel and Dispose release, payload validation)";
    }
}
#endif
