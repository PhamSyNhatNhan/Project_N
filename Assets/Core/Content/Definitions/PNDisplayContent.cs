using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of display definitions inside `extensions.project_n.displays` (Docs/SkillGlossaryPlan.md G1): an array of
//     { "id", "kind": "keyword" | "buff" | "area_trait" | "area", "values": { <skill page value format, no ability values> } }.
//     A display lives next to the data its numbers read (the Gura tide reads the Burst slam in the Gura document). Parsed into a pending
//     dictionary, committed with the batch; the target and every value are checked against the whole hub in PNContentModule.ValidateContent.
// VI: JSON của định nghĩa hiển thị trong `extensions.project_n.displays`; đặt cạnh dữ liệu mà số của nó đọc, kiểm khi nạp xong nội dung.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] DisplayFields = { "displays" };
    private readonly Dictionary<EveId, PNDisplayDefinition> displays = new Dictionary<EveId, PNDisplayDefinition>();

    private IEnumerable<EveIIdentified> DisplayDefinitions => displays.Values;

    private void CommitDisplays() { foreach (var definition in displays.Values) hub.Displays().Register(definition); }

    private void ParseDisplays(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["displays"]))
        {
            var obj = Object(token); Fields(obj, "id", "kind", "values");
            var id = Owned(String(obj, "id"), document);
            if (displays.ContainsKey(id) || hub.Displays().TryGet(id, out _)) throw new FormatException("Duplicate display " + id);
            displays.Add(id, new PNDisplayDefinition(id, Kind(String(obj, "kind")), obj["values"] == null ? null : Object(obj["values"])));
        }
    }

    private static PNDisplayKind Kind(string text)
    {
        switch (text)
        {
            case "keyword": return PNDisplayKind.Keyword;
            case "buff": return PNDisplayKind.Buff;
            case "area_trait": return PNDisplayKind.AreaTrait;
            case "area": return PNDisplayKind.Area;
            default: throw new FormatException("Unknown display kind '" + text + "' (keyword, buff, area_trait, area).");
        }
    }
}
