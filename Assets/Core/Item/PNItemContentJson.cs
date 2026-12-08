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
//     "containerTypes":  [ { "id", "scope", "slots", "maxSlots", "quickSlots", "view", "lifetime", "onExpire", "moveTo", "visibility", "filter", "slotRules", "description" } ]  (IT2; scopes are code)
//     "lootTables":      [ { "id", "rolls": n | [min,max], "entries": [ { "item" | "table", "weight", "count": n | [min,max], "chance" } ], "share": "shared" | "each", "ownerSeconds", "description" } ]  (IT3)
//     Part types are registered in code. Parsed into pending dictionaries without touching the hub, checked with the batch, committed atomically; ids belong to the pack.
//     Part data and the rules across registries (one part per action, no part twice) are checked after sealing by PNItemCatalog.
// VI: JSON vật phẩm. Loại bộ phận đăng ký bằng mã. Parse vào từ điển chờ, kiểm cùng batch, commit nguyên tử.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] ItemFields = { "itemTags", "itemStates", "items", "itemAttachments", "containerTypes", "lootTables", "stations", "recipes", "upgrades" };
    private readonly Dictionary<EveId, PNItemTagDefinition> itemTags = new Dictionary<EveId, PNItemTagDefinition>();
    private readonly Dictionary<EveId, PNItemStateDefinition> itemStates = new Dictionary<EveId, PNItemStateDefinition>();
    private readonly Dictionary<EveId, PNItemDefinition> items = new Dictionary<EveId, PNItemDefinition>();
    private readonly Dictionary<EveId, PNItemAttachmentDefinition> itemAttachments = new Dictionary<EveId, PNItemAttachmentDefinition>();
    private readonly Dictionary<EveId, PNContainerTypeDefinition> containerTypes = new Dictionary<EveId, PNContainerTypeDefinition>();
    private readonly Dictionary<EveId, PNLootTableDefinition> lootTables = new Dictionary<EveId, PNLootTableDefinition>();

    private IEnumerable<EveIIdentified> ItemDefinitions => itemTags.Values.Cast<EveIIdentified>().Concat(itemStates.Values).Concat(items.Values).Concat(itemAttachments.Values).Concat(containerTypes.Values).Concat(lootTables.Values).Concat(stations.Values).Concat(recipes.Values).Concat(upgrades.Values);

    private void CommitItems()
    {
        foreach (var x in itemTags.Values) hub.ItemTags().Register(x);
        foreach (var x in itemStates.Values) hub.ItemStates().Register(x);
        foreach (var x in items.Values) hub.Items().Register(x);
        foreach (var x in itemAttachments.Values) hub.ItemAttachments().Register(x);
        foreach (var x in containerTypes.Values) hub.ContainerTypes().Register(x);
        foreach (var x in lootTables.Values) hub.LootTables().Register(x);
        CommitRecipes();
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
        foreach (var token in Array(root["containerTypes"]))
        {
            var obj = Object(token); Fields(obj, "id", "scope", "slots", "maxSlots", "quickSlots", "view", "lifetime", "onExpire", "moveTo", "visibility", "filter", "slotRules", "description");
            var id = Owned(String(obj, "id"), document);
            if (containerTypes.ContainsKey(id) || hub.ContainerTypes().TryGet(id, out _)) throw new FormatException("Duplicate container type " + id);
            var scope = EveId.Parse(String(obj, "scope"));
            EveId? moveTo = obj["moveTo"] == null ? (EveId?)null : EveId.Parse(String(obj, "moveTo"));
            var filter = ItemFilter(obj["filter"], id);
            var rules = new List<PNContainerSlotRule>();
            foreach (var value in Array(obj["slotRules"]))
            {
                var rule = Object(value); Fields(rule, "from", "to", "filter", "maxStack");
                var ruleFilter = ItemFilter(rule["filter"], id);
                rules.Add(ItemChecked(id, () => new PNContainerSlotRule(Integer(rule, "from"), Integer(rule, "to"), ruleFilter, rule["maxStack"] == null ? 0 : Integer(rule, "maxStack"))));
            }
            var type = ItemChecked(id, () => new PNContainerTypeDefinition(id, scope, Integer(obj, "slots"), obj["maxSlots"] == null ? 0 : Integer(obj, "maxSlots"),
                obj["quickSlots"] == null ? 0 : Integer(obj, "quickSlots"), Choice(obj, "view", PNContainerView.Grid), Choice(obj, "lifetime", PNContainerLifetime.Forever),
                Choice(obj, "onExpire", PNContainerExpiry.Discard), moveTo, Choice(obj, "visibility", PNContainerVisibility.Owner), filter, rules, OptionalString(obj, "description")));
            containerTypes.Add(id, type);
            checks.Add(() =>
            {
                Reference(scope, document, hub.ContainerScopes());
                if (!hub.ContainerScopes().TryGet(scope, out _)) throw new FormatException("Container type " + id + " names unknown scope " + scope);
                if (moveTo.HasValue)
                {
                    Reference(moveTo.Value, document, hub.ContainerTypes());
                    if (!containerTypes.ContainsKey(moveTo.Value) && !hub.ContainerTypes().TryGet(moveTo.Value, out _)) throw new FormatException("Container type " + id + " moves into unknown type " + moveTo);
                }
                foreach (var f in new[] { filter }.Concat(rules.Select(r => r.Filter)))
                {
                    foreach (var item in f.Items) { Reference(item, document, hub.Items()); if (!items.ContainsKey(item) && !hub.Items().TryGet(item, out _)) throw new FormatException("Container type " + id + " filters on unknown item " + item); }
                    foreach (var tag in f.Tags) ItemTagReference(id, tag, document);
                    foreach (var part in f.Parts) { Reference(part, document, hub.ItemPartFactories()); if (!hub.ItemPartFactories().TryGet(part, out _)) throw new FormatException("Container type " + id + " filters on unknown part " + part); }
                }
            });
        }
        foreach (var token in Array(root["lootTables"]))
        {
            var obj = Object(token); Fields(obj, "id", "rolls", "entries", "share", "ownerSeconds", "description");
            var id = Owned(String(obj, "id"), document);
            if (lootTables.ContainsKey(id) || hub.LootTables().TryGet(id, out _)) throw new FormatException("Duplicate loot table " + id);
            var (rollsMin, rollsMax) = obj["rolls"] == null ? (1, 1) : Range(obj["rolls"], "rolls");
            var entries = new List<PNLootEntry>();
            foreach (var value in Array(obj["entries"]))
            {
                var e = Object(value); Fields(e, "item", "table", "weight", "count", "chance");
                EveId? item = e["item"] == null ? (EveId?)null : EveId.Parse(String(e, "item"));
                EveId? table = e["table"] == null ? (EveId?)null : EveId.Parse(String(e, "table"));
                var (min, max) = e["count"] == null ? (1, 1) : Range(e["count"], "count");
                double chance = e["chance"] == null ? 1 : Number(e, "chance");
                entries.Add(ItemChecked(id, () => new PNLootEntry(item, table, e["weight"] == null ? 1 : Integer(e, "weight"), min, max, chance)));
            }
            var share = Choice(obj, "share", PNLootShare.Shared);
            lootTables.Add(id, ItemChecked(id, () => new PNLootTableDefinition(id, rollsMin, rollsMax, entries, share, obj["ownerSeconds"] == null ? 0 : Integer(obj, "ownerSeconds"), OptionalString(obj, "description"))));
            checks.Add(() =>
            {
                foreach (var e in entries)
                {
                    if (e.Item.HasValue) { Reference(e.Item.Value, document, hub.Items()); if (!items.ContainsKey(e.Item.Value) && !hub.Items().TryGet(e.Item.Value, out _)) throw new FormatException("Loot table " + id + " names unknown item " + e.Item); }
                    if (e.Table.HasValue) { Reference(e.Table.Value, document, hub.LootTables()); if (!lootTables.ContainsKey(e.Table.Value) && !hub.LootTables().TryGet(e.Table.Value, out _)) throw new FormatException("Loot table " + id + " names unknown table " + e.Table); }
                }
            });
        }
        ParseRecipes(root, document);
    }

    // A whole number or [min, max].
    private static (int, int) Range(JToken token, string field)
    {
        if (token.Type == JTokenType.Integer) { int n = checked((int)token.Value<long>()); return (n, n); }
        if (token is JArray pair && pair.Count == 2 && pair[0].Type == JTokenType.Integer && pair[1].Type == JTokenType.Integer) return (checked((int)pair[0].Value<long>()), checked((int)pair[1].Value<long>()));
        throw new FormatException(field + " is a whole number or [min, max].");
    }

    private static PNItemFilter ItemFilter(JToken token, EveId owner)
    {
        if (token == null) return PNItemFilter.Any;
        var obj = Object(token); Fields(obj, "items", "tags", "parts");
        var items = ItemIds(obj["items"], "items"); var tags = ItemIds(obj["tags"], "tags"); var parts = ItemIds(obj["parts"], "parts");
        return ItemChecked(owner, () => new PNItemFilter(items, tags, parts));
    }

    // A lower-case enum name ("grid", "grouped", "forever", "scope", "discard", "move", "drop", "owner", "everyone", "openers").
    private static T Choice<T>(JObject obj, string field, T fallback) where T : struct
    {
        if (obj[field] == null) return fallback;
        var text = String(obj, field);
        foreach (T value in Enum.GetValues(typeof(T))) if (value.ToString().ToLowerInvariant() == text) return value;
        throw new FormatException(field + " is one of " + string.Join(", ", Enum.GetNames(typeof(T)).Select(x => x.ToLowerInvariant())) + ".");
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
