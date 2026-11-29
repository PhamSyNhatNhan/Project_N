using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: `project_n:hold_ability` (Docs/AbilityHoldPlan.md 7): while it runs, chosen parts of the caster's Ability clocks stand still; Cancel/Dispose lets go. Payload
//     {target: "Ids" | "Clocks" | "All", ids: [Ability id] (target Ids, 1-32), clocks: ["Game" | "Entity" | "EntityWithoutMinimum"] (target Clocks), parts: ["Duration" | "Cooldown" | "Recovery" | "Expiry"]}.
//     The Ability service decides what a machine may hold: the authority holds for real, the owner's guess holds on its replica; a replay (Observed) holds nothing.
// VI: Giu dong ho Ability cua nguoi dung skill trong luc Operation chay; huy hoac giai phong thi nha. Dich vu Ability quyet dinh theo che do.
public sealed class PNHoldAbilityOperation : PNSkillOperation
{
    public static readonly EveId Id = EveId.Parse("project_n:hold_ability");
    private PNAbilityHold hold;
    private bool executed, disposed;

    public sealed class Settings
    {
        public PNAbilityHoldTarget Target; public EveId[] Ids; public PNAbilityClock[] Clocks; public PNAbilityHoldParts Parts;
    }
    public static Settings Parse(JToken data)
    {
        var o = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(o, "target", "ids", "clocks", "parts");
        string target = PNBuffContentBatch.String(o, "target");
        if (!(o["parts"] is JArray parts) || parts.Any(p => p.Type != JTokenType.String)) throw new FormatException("hold_ability parts must be a list of part names.");
        var settings = new Settings { Parts = PNAbilityHolds.Parse(parts.Select(p => (string)p)) };
        switch (target)
        {
            case "Ids":
                if (o["clocks"] != null) throw new FormatException("hold_ability target Ids takes no clocks.");
                if (!(o["ids"] is JArray ids) || ids.Count < 1 || ids.Count > PNAbilityHold.MaxIds || ids.Any(i => i.Type != JTokenType.String)) throw new FormatException("hold_ability ids must list 1 to " + PNAbilityHold.MaxIds + " Ability ids.");
                settings.Ids = ids.Select(i => EveId.Parse((string)i)).ToArray();
                if (settings.Ids.Distinct().Count() != settings.Ids.Length) throw new FormatException("hold_ability ids repeat.");
                settings.Target = PNAbilityHoldTarget.Ids; break;
            case "Clocks":
                if (o["ids"] != null) throw new FormatException("hold_ability target Clocks takes no ids.");
                if (!(o["clocks"] is JArray clocks) || clocks.Count < 1 || clocks.Any(c => c.Type != JTokenType.String)) throw new FormatException("hold_ability clocks must list clock names.");
                settings.Clocks = clocks.Select(c => Enum.TryParse((string)c, false, out PNAbilityClock clock) && Enum.IsDefined(typeof(PNAbilityClock), clock) ? clock : throw new FormatException("Unknown Ability clock: " + c)).ToArray();
                if (settings.Clocks.Distinct().Count() != settings.Clocks.Length) throw new FormatException("hold_ability clocks repeat.");
                settings.Target = PNAbilityHoldTarget.Clocks; break;
            case "All":
                if (o["ids"] != null || o["clocks"] != null) throw new FormatException("hold_ability target All takes no ids or clocks.");
                settings.Target = PNAbilityHoldTarget.All; break;
            default: throw new FormatException("hold_ability target must be Ids, Clocks or All.");
        }
        return settings;
    }

    public override void Execute(PNSkillActionContext context, JToken data)
    {
        if (executed || disposed) throw new InvalidOperationException("Ability hold cannot execute twice.");
        if (context == null) throw new ArgumentNullException(nameof(context));
        var settings = Parse(data);
        executed = true;
        // A replay draws a cast for its pictures: it has no Abilities of the caster to hold.
        if (context.Mode == PNSkillMode.Observed) return;
        var abilities = context.Skill.Abilities;
        if (abilities == null || abilities.IsDisposed) return;
        var source = context.SkillId.IsValid ? context.SkillId : Id;
        hold = settings.Target == PNAbilityHoldTarget.Ids ? abilities.Hold(settings.Ids, settings.Parts, source)
            : settings.Target == PNAbilityHoldTarget.Clocks ? abilities.Hold(settings.Clocks, settings.Parts, source)
            : abilities.HoldAll(settings.Parts, source);
    }
    public bool IsHolding => hold != null && hold.IsActive;
    public override void Cancel() => Dispose();
    public override void Dispose() { disposed = true; var previous = hold; hold = null; previous?.Dispose(); }
}
