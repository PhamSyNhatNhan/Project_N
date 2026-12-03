using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What the screen shows for a registered thing that has a name (Docs/SkillGlossaryPlan.md G1): a Buff, an area trait, an area, or a shared keyword.
//     The name and the text are localization keys found by convention from the target's ID, the same scheme as stats and damage types:
//       buff        <ns>:buff.<path>.name / .text
//       area_trait  <ns>:area_trait.<path>.name / .text
//       area        <ns>:area.<path>.name / .text
//       keyword     the keyword's own NameKey / TextKey
//     A display definition is optional: it is registered (registry "displays", same ID as its target; in code or in JSON `extensions.project_n.displays`,
//     PNDisplayContent.cs) only when the text needs numbers, which it
//     reads from registered data through `values` (the skill page's value format, without ability values: there is no character here).
//     A text shared by every page reads only its own values, never a page's. Presentation only: no gameplay state.
// VI: Thông tin hiển thị của Buff, trait, area hay thuật ngữ chung: tên và mô tả theo khóa quy ước từ ID; định nghĩa này chỉ cần khi mô tả có số.
public enum PNDisplayKind { Keyword, Buff, AreaTrait, Area }

public sealed class PNDisplayDefinition : EveIIdentified
{
    public EveId Id { get; }
    public PNDisplayKind Kind { get; }
    public IReadOnlyDictionary<string, PNSkillPageValue> Values { get; }

    // `values` uses the skill page's value format (skill / profile / buff sources).
    public PNDisplayDefinition(EveId id, PNDisplayKind kind, JObject values)
    {
        if (!id.IsValid) throw new ArgumentException("Display definition needs the ID of the thing it describes.", nameof(id));
        if (!Enum.IsDefined(typeof(PNDisplayKind), kind)) throw new ArgumentException("Unknown display kind.", nameof(kind));
        Id = id; Kind = kind;
        Values = PNSkillPage.ParseValues(values ?? new JObject(), "display " + id, false);
    }

    // The key prefix of a kind (a keyword has its own keys and no prefix).
    public static string Prefix(PNDisplayKind kind)
    {
        switch (kind)
        {
            case PNDisplayKind.Buff: return "buff";
            case PNDisplayKind.AreaTrait: return "area_trait";
            case PNDisplayKind.Area: return "area";
            default: throw new ArgumentException("A keyword names its own keys.", nameof(kind));
        }
    }
    public static string NameKey(PNDisplayKind kind, EveId id) => id.Namespace + ":" + Prefix(kind) + "." + id.Path + ".name";
    public static string TextKey(PNDisplayKind kind, EveId id) => id.Namespace + ":" + Prefix(kind) + "." + id.Path + ".text";

    // Whether `id` is registered as a thing of this kind; `effective` is the selected definition's ID (a `base:` alias leads to its owner).
    public static bool Exists(EveRegistryHub hub, PNDisplayKind kind, EveId id, out EveId effective)
    {
        effective = default;
        switch (kind)
        {
            case PNDisplayKind.Keyword:
                if (!hub.Keywords().TryGet(id, out _)) return false;
                effective = hub.Keywords().GetEffective(id).Id; return true;
            case PNDisplayKind.Buff:
                if (!hub.Buffs().TryGet(id, out _)) return false;
                effective = hub.Buffs().GetEffective(id).Id; return true;
            case PNDisplayKind.AreaTrait:
                if (!hub.AreaTraits().TryGet(id, out _)) return false;
                effective = hub.AreaTraits().GetEffective(id).Id; return true;
            case PNDisplayKind.Area:
                if (!hub.Instances().TryGet(id, out _) || !(hub.Instances().GetEffective(id) is PNAreaDefinition area)) return false;
                effective = area.Id; return true;
            default: return false;
        }
    }

    // Load-time check (PNContentModule.ValidateContent): the target exists as this kind and every value resolves now.
    public void Validate(EveRegistryHub hub)
    {
        if (!Exists(hub, Kind, Id, out _)) throw new FormatException("Display " + Id + ": no " + Kind + " with this ID is registered.");
        foreach (var name in Values.Keys)
        {
            try { PNSkillPage.Resolve(hub, null, Values, name); }
            catch (FormatException e) { throw new FormatException("Display " + Id + ": value " + name + ": " + e.Message, e); }
        }
    }
}

namespace EveEngine
{
    public static class PNDisplayRegistry
    {
        public static EveRegistry<PNDisplayDefinition> Displays(this EveRegistryHub hub) => hub.Get<PNDisplayDefinition>();
        // The display definition of a thing, or null when it has none (a text with no numbers needs none).
        public static PNDisplayDefinition Display(this EveRegistryHub hub, EveId id)
        {
            if (!hub.Snapshot().ContainsKey(typeof(PNDisplayDefinition))) return null;
            var registry = hub.Displays();
            return registry.TryGet(id, out _) ? registry.GetEffective(id) : null;
        }
    }
}
