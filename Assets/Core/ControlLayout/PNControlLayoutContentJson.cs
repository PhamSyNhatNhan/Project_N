using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of control layouts inside `extensions.project_n` (Docs/ItemFoundationPlan.md 3.9, IT6):
//     "controlLayouts": [ { "id", "priority", "when": { "condition", "data" }, "keep": [slot ids], "buttons": [ { "slot", "command", "payload", "key" } ], "keys": { kept slot: binding path }, "items" (default false), "description" } ]
//     Conditions are registered in code.
// VI: JSON của bộ điều khiển theo trạng thái. Loại điều kiện đăng ký bằng mã.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] ControlFields = { "controlLayouts" };
    private readonly Dictionary<EveId, PNControlLayoutDefinition> controlLayouts = new Dictionary<EveId, PNControlLayoutDefinition>();
    private IEnumerable<EveIIdentified> ControlDefinitions => controlLayouts.Values;
    private void CommitControlLayouts() { foreach (var layout in controlLayouts.Values) hub.ControlLayouts().Register(layout); }

    private void ParseControlLayouts(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["controlLayouts"]))
        {
            var obj = Object(token); Fields(obj, "id", "priority", "when", "keep", "buttons", "keys", "items", "description");
            var id = Owned(String(obj, "id"), document);
            if (controlLayouts.ContainsKey(id) || hub.ControlLayouts().TryGet(id, out _)) throw new FormatException("Duplicate control layout " + id);
            var when = Object(obj["when"]); Fields(when, "condition", "data");
            var condition = EveId.Parse(String(when, "condition"));
            var data = when["data"] == null ? new JObject() : Object(when["data"]);
            var keep = ItemIds(obj["keep"], "keep");
            var buttons = new List<PNControlButton>();
            foreach (var value in Array(obj["buttons"]))
            {
                var b = Object(value); Fields(b, "slot", "command", "payload", "key");
                var payload = b["payload"] == null ? null : Object(b["payload"]);
                buttons.Add(ControlChecked(id, () => new PNControlButton(EveId.Parse(String(b, "slot")), EveId.Parse(String(b, "command")), payload, b["key"] == null ? null : String(b, "key"))));
            }
            var keys = new List<KeyValuePair<EveId, string>>();
            if (obj["keys"] != null) foreach (var p in Object(obj["keys"]).Properties())
                { if (p.Value.Type != JTokenType.String) throw new FormatException("Control layout " + id + ": a key is a binding path."); keys.Add(new KeyValuePair<EveId, string>(EveId.Parse(p.Name), (string)p.Value)); }
            controlLayouts.Add(id, ControlChecked(id, () => new PNControlLayoutDefinition(id, Integer(obj, "priority"), condition, data, keep, buttons,
                obj["items"] != null && Bool(obj, "items"), OptionalString(obj, "description"), keys)));
            checks.Add(() =>
            {
                Reference(condition, document, hub.ControlConditions());
                if (!hub.ControlConditions().TryGet(condition, out var found)) throw new FormatException("Control layout " + id + " names unknown condition " + condition);
                found.Compile(data);
            });
        }
    }
    private static T ControlChecked<T>(EveId id, Func<T> build)
    {
        try { return build(); }
        catch (ArgumentException error) { throw new FormatException("Control layout " + id + ": " + error.Message, error); }
    }
}
