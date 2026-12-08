using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of crafting inside `extensions.project_n` (Docs/ItemFoundationPlan.md 3.10, IT7):
//     "stations": [ { "id", "mode": "instant" | "process", "range" (metres, default 3), "container" (process: its container type), "description" } ]
//     "recipes":  [ { "id", "station" (none = by hand), "inputs": [ { "item" | "tag", "count" } ], "outputs": [ { "item", "count" } ], "time" (process only), "description" } ]
//     "upgrades": [ { "id", "items", "tags", "station", "maxLevel", "bonus", "inputs": [ { "item" | "tag", "count" } ], "description" } ]   (IT8: the price of level L is every input times L)
//     The rules across registries (a process recipe takes one item and time) are checked after sealing by PNRecipeRegistries.Validate.
// VI: JSON chế tạo: trạm và công thức. Luật chéo (công thức của trạm xử lý) kiểm sau khi niêm phong.
public sealed partial class PNBuffContentBatch
{
    private readonly Dictionary<EveId, PNStationDefinition> stations = new Dictionary<EveId, PNStationDefinition>();
    private readonly Dictionary<EveId, PNRecipeDefinition> recipes = new Dictionary<EveId, PNRecipeDefinition>();
    private readonly Dictionary<EveId, PNUpgradeDefinition> upgrades = new Dictionary<EveId, PNUpgradeDefinition>();

    private void CommitRecipes()
    {
        foreach (var x in stations.Values) hub.Stations().Register(x);
        foreach (var x in recipes.Values) hub.Recipes().Register(x);
        foreach (var x in upgrades.Values) hub.Upgrades().Register(x);
    }

    private void ParseRecipes(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["stations"]))
        {
            var obj = Object(token); Fields(obj, "id", "mode", "range", "container", "description");
            var id = Owned(String(obj, "id"), document);
            if (stations.ContainsKey(id) || hub.Stations().TryGet(id, out _)) throw new FormatException("Duplicate station " + id);
            EveId? container = obj["container"] == null ? (EveId?)null : EveId.Parse(String(obj, "container"));
            double range = obj["range"] == null ? PNRecipeLimits.DefaultRange : Number(obj, "range");
            stations.Add(id, ItemChecked(id, () => new PNStationDefinition(id, Choice(obj, "mode", PNStationMode.Instant), range, container, OptionalString(obj, "description"))));
            if (container.HasValue)
                checks.Add(() =>
                {
                    Reference(container.Value, document, hub.ContainerTypes());
                    if (!containerTypes.ContainsKey(container.Value) && !hub.ContainerTypes().TryGet(container.Value, out _)) throw new FormatException("Station " + id + " names unknown container type " + container);
                });
        }
        foreach (var token in Array(root["recipes"]))
        {
            var obj = Object(token); Fields(obj, "id", "station", "inputs", "outputs", "time", "description");
            var id = Owned(String(obj, "id"), document);
            if (recipes.ContainsKey(id) || hub.Recipes().TryGet(id, out _)) throw new FormatException("Duplicate recipe " + id);
            EveId? station = obj["station"] == null ? (EveId?)null : EveId.Parse(String(obj, "station"));
            var inputs = RecipeInputs(obj, id);
            var outputs = new List<PNRecipeOutput>();
            foreach (var value in Array(obj["outputs"]))
            {
                var e = Object(value); Fields(e, "item", "count");
                var item = EveId.Parse(String(e, "item"));
                outputs.Add(ItemChecked(id, () => new PNRecipeOutput(item, e["count"] == null ? 1 : Integer(e, "count"))));
            }
            double time = obj["time"] == null ? 0 : Number(obj, "time");
            recipes.Add(id, ItemChecked(id, () => new PNRecipeDefinition(id, station, inputs, outputs, time, OptionalString(obj, "description"))));
            checks.Add(() =>
            {
                if (station.HasValue)
                {
                    Reference(station.Value, document, hub.Stations());
                    if (!stations.ContainsKey(station.Value) && !hub.Stations().TryGet(station.Value, out _)) throw new FormatException("Recipe " + id + " names unknown station " + station);
                }
                InputReferences(id, inputs, document);
                foreach (var output in outputs)
                {
                    Reference(output.Item, document, hub.Items());
                    if (!items.ContainsKey(output.Item) && !hub.Items().TryGet(output.Item, out _)) throw new FormatException("Recipe " + id + " makes unknown item " + output.Item);
                }
            });
        }
        foreach (var token in Array(root["upgrades"]))
        {
            var obj = Object(token); Fields(obj, "id", "items", "tags", "station", "maxLevel", "bonus", "inputs", "description");
            var id = Owned(String(obj, "id"), document);
            if (upgrades.ContainsKey(id) || hub.Upgrades().TryGet(id, out _)) throw new FormatException("Duplicate upgrade " + id);
            var targets = ItemIds(obj["items"], "items");
            var tags = ItemIds(obj["tags"], "tags");
            var station = EveId.Parse(String(obj, "station"));
            var inputs = RecipeInputs(obj, id);
            upgrades.Add(id, ItemChecked(id, () => new PNUpgradeDefinition(id, targets, tags, station, Integer(obj, "maxLevel"), Number(obj, "bonus"), inputs, OptionalString(obj, "description"))));
            checks.Add(() =>
            {
                Reference(station, document, hub.Stations());
                if (!stations.ContainsKey(station) && !hub.Stations().TryGet(station, out _)) throw new FormatException("Upgrade " + id + " names unknown station " + station);
                foreach (var item in targets) { Reference(item, document, hub.Items()); if (!items.ContainsKey(item) && !hub.Items().TryGet(item, out _)) throw new FormatException("Upgrade " + id + " names unknown item " + item); }
                foreach (var tag in tags) ItemTagReference(id, tag, document);
                InputReferences(id, inputs, document);
            });
        }
    }

    private List<PNRecipeInput> RecipeInputs(JObject obj, EveId id)
    {
        var inputs = new List<PNRecipeInput>();
        foreach (var value in Array(obj["inputs"]))
        {
            var e = Object(value); Fields(e, "item", "tag", "count");
            EveId? item = e["item"] == null ? (EveId?)null : EveId.Parse(String(e, "item"));
            EveId? tag = e["tag"] == null ? (EveId?)null : EveId.Parse(String(e, "tag"));
            inputs.Add(ItemChecked(id, () => new PNRecipeInput(item, tag, e["count"] == null ? 1 : Integer(e, "count"))));
        }
        return inputs;
    }
    private void InputReferences(EveId id, IEnumerable<PNRecipeInput> inputs, EveContentExtensionDocument document)
    {
        foreach (var input in inputs)
        {
            if (input.Item.HasValue) { Reference(input.Item.Value, document, hub.Items()); if (!items.ContainsKey(input.Item.Value) && !hub.Items().TryGet(input.Item.Value, out _)) throw new FormatException(id + " takes unknown item " + input.Item); }
            if (input.Tag.HasValue) ItemTagReference(id, input.Tag.Value, document);
        }
    }
}
