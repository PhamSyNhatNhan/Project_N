using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of items inside `extensions.project_n` (Docs/ItemFoundationPlan.md IT1):
//     "itemTags":        [ { "id", "description" } ]
//     "itemStates":      [ { "id", "fields": [ { "name", "kind": "integer" | "number" | "flag" | "text" | "id", "min", "max", "length" } ] } ]
//     "items":           [ { "id", "maxStack" (default 1), "tags", "icon", "parts": [ { "part", "data" } ] } ]
//     "itemAttachments": [ { "id", "items", "tags", "part", "data" } ]
//     Part types are registered in code. Parsed into pending dictionaries without touching the hub, checked with the batch, committed atomically; ids belong to the pack.
//     Part data and the rules across registries (one part per action, no part twice) are checked after sealing by PNItemCatalog.
// VI: JSON vật phẩm. Loại bộ phận đăng ký bằng mã. Parse vào từ điển chờ, kiểm cùng batch, commit nguyên tử.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] ItemFields = { "itemTags", "itemStates", "items", "itemAttachments" };
    private readonly Dictionary<EveId, PNItemTagDefinition> itemTags = new Dictionary<EveId, PNItemTagDefinition>();
    private readonly Dictionary<EveId, PNItemStateDefinition> itemStates = new Dictionary<EveId, PNItemStateDefinition>();
    private readonly Dictionary<EveId, PNItemDefinition> items = new Dictionary<EveId, PNItemDefinition>();
    private readonly Dictionary<EveId, PNItemAttachmentDefinition> itemAttachments = new Dictionary<EveId, PNItemAttachmentDefinition>();

    private IEnumerable<EveIIdentified> ItemDefinitions => itemTags.Values.Cast<EveIIdentified>().Concat(itemStates.Values).Concat(items.Values).Concat(itemAttachments.Values);

    private void CommitItems()
    {
        foreach (var x in itemTags.Values) hub.ItemTags().Register(x);
        foreach (var x in itemStates.Values) hub.ItemStates().Register(x);
        foreach (var x in items.Values) hub.Items().Register(x);
        foreach (var x in itemAttachments.Values) hub.ItemAttachments().Register(x);
    }

    private void ParseItems(JObject root, EveContentExtensionDocument document, IReadOnlyList<EveIIdentified> initial)
    {
        foreach (var token in Array(root["itemTags"]))
        {
            var obj = Object(token); Fields(obj, "id", "description");
            var id = Owned(String(obj, "id"), document);
            if (itemTags.ContainsKey(id) || hub.ItemTags().TryGet(id, out _)) throw new FormatException("Duplicate item tag " + id);
            itemTags.Add(id, new PNItemTagDefinition(id, OptionalString(obj, "description")));
        }
        foreach (var token in Array(root["itemStates"]))
        {
            var obj = Object(token); Fields(obj, "id", "fields");
            var id = Owned(String(obj, "id"), document);
            if (itemStates.ContainsKey(id) || hub.ItemStates().TryGet(id, out _)) throw new FormatException("Duplicate item state " + id);
            var fields = Array(obj["fields"]).Select(x => ItemStateField(Object(x))).ToArray();
            itemStates.Add(id, ItemChecked(id, () => new PNItemStateDefinition(id, fields)));
        }
        foreach (var token in Array(root["items"]))
        {
            var obj = Object(token); Fields(obj, "id", "maxStack", "tags", "icon", "parts");
            var id = Owned(String(obj, "id"), document);
            if (items.ContainsKey(id) || hub.Items().TryGet(id, out _)) throw new FormatException("Duplicate item " + id);
            var tags = ItemIds(obj["tags"], "tags");
            var parts = new List<PNItemPartData>();
            foreach (var value in Array(obj["parts"]))
            {
                var part = Object(value); Fields(part, "part", "data");
                parts.Add(ItemPart(part, document, initial));
            }
            int maxStack = obj["maxStack"] == null ? 1 : Integer(obj, "maxStack");
            items.Add(id, ItemChecked(id, () => new PNItemDefinition(id, maxStack, tags, OptionalString(obj, "icon"), parts)));
            checks.Add(() => { foreach (var tag in tags) ItemTagReference(id, tag, document); });
        }
        foreach (var token in Array(root["itemAttachments"]))
        {
            var obj = Object(token); Fields(obj, "id", "items", "tags", "part", "data");
            var id = Owned(String(obj, "id"), document);
            if (itemAttachments.ContainsKey(id) || hub.ItemAttachments().TryGet(id, out _)) throw new FormatException("Duplicate item attachment " + id);
            var targets = ItemIds(obj["items"], "items"); var tags = ItemIds(obj["tags"], "tags");
            var part = ItemPart(obj, document, initial);
            itemAttachments.Add(id, ItemChecked(id, () => new PNItemAttachmentDefinition(id, targets, tags, part)));
            checks.Add(() =>
            {
                foreach (var target in targets)
                {
                    Reference(target, document, hub.Items());
                    if (!items.ContainsKey(target) && !hub.Items().TryGet(target, out _)) throw new FormatException("Item attachment " + id + " names unknown item " + target);
                }
                foreach (var tag in tags) ItemTagReference(id, tag, document);
            });
        }
    }

    private PNItemPartData ItemPart(JObject obj, EveContentExtensionDocument document, IReadOnlyList<EveIIdentified> initial)
    {
        var partId = EveId.Parse(String(obj, "part"));
        Reference(partId, document, hub.ItemPartFactories());
        if (!hub.ItemPartFactories().TryGet(partId, out var factory)) throw new FormatException("Unknown item part " + partId);
        var data = obj["data"] == null ? new JObject() : Object(obj["data"]);
        checks.Add(() => factory.ValidateReferences(data, References(document, initial)));
        return new PNItemPartData(partId, data);
    }

    private void ItemTagReference(EveId owner, EveId tag, EveContentExtensionDocument document)
    {
        Reference(tag, document, hub.ItemTags());
        if (!itemTags.ContainsKey(tag) && !hub.ItemTags().TryGet(tag, out _)) throw new FormatException(owner + " names unknown item tag " + tag);
    }

    private static EveId[] ItemIds(JToken token, string field)
    {
        var list = Array(token).Select(x => x.Type == JTokenType.String ? EveId.Parse(x.Value<string>()) : throw new FormatException(field + " is a list of ids.")).ToArray();
        if (list.Distinct().Count() != list.Length) throw new FormatException(field + " lists an id twice.");
        return list;
    }

    private static PNItemStateField ItemStateField(JObject obj)
    {
        Fields(obj, "name", "kind", "min", "max", "length");
        var name = String(obj, "name");
        PNItemFieldKind kind;
        switch (String(obj, "kind"))
        {
            case "integer": kind = PNItemFieldKind.Integer; break;
            case "number": kind = PNItemFieldKind.Number; break;
            case "flag": kind = PNItemFieldKind.Flag; break;
            case "text": kind = PNItemFieldKind.Text; break;
            case "id": kind = PNItemFieldKind.Id; break;
            default: throw new FormatException("State field " + name + ": kind is integer, number, flag, text or id.");
        }
        bool numeric = kind == PNItemFieldKind.Integer || kind == PNItemFieldKind.Number;
        if (!numeric && (obj["min"] != null || obj["max"] != null)) throw new FormatException("State field " + name + ": min and max are for numbers.");
        if (kind != PNItemFieldKind.Text && obj["length"] != null) throw new FormatException("State field " + name + ": length is for text.");
        double min = obj["min"] == null ? -PNItemStateField.Unbounded : Number(obj, "min");
        double max = obj["max"] == null ? PNItemStateField.Unbounded : Number(obj, "max");
        int length = obj["length"] == null ? PNItemLimits.MaxTextLength : Integer(obj, "length");
        return ItemChecked(name, () => new PNItemStateField(name, kind, min, max, length));
    }

    // A refused value is a content error, reported like every other.
    private static T ItemChecked<T>(object owner, Func<T> create)
    {
        try { return create(); }
        catch (ArgumentException error) { throw new FormatException(owner + ": " + error.Message, error); }
    }
}
