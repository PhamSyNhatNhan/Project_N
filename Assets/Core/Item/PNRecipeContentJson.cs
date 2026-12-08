using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of crafting inside `extensions.project_n` (Docs/ItemFoundationPlan.md 3.10, IT7):
//     "stations": [ { "id", "mode": "instant" | "process", "range" (metres, default 3), "container" (process: its container type), "description" } ]
//     "recipes":  [ { "id", "station" (none = by hand), "inputs": [ { "item" | "tag", "count" } ], "outputs": [ { "item", "count" } ], "time" (process only), "description" } ]
//     The rules across registries (a process recipe takes one item and time) are checked after sealing by PNRecipeRegistries.Validate.
// VI: JSON chế tạo: trạm và công thức. Luật chéo (công thức của trạm xử lý) kiểm sau khi niêm phong.
public sealed partial class PNBuffContentBatch
{
    private readonly Dictionary<EveId, PNStationDefinition> stations = new Dictionary<EveId, PNStationDefinition>();
    private readonly Dictionary<EveId, PNRecipeDefinition> recipes = new Dictionary<EveId, PNRecipeDefinition>();

    private void CommitRecipes()
    {
        foreach (var x in stations.Values) hub.Stations().Register(x);
        foreach (var x in recipes.Values) hub.Recipes().Register(x);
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
            var inputs = new List<PNRecipeInput>();
            foreach (var value in Array(obj["inputs"]))
            {
                var e = Object(value); Fields(e, "item", "tag", "count");
                EveId? item = e["item"] == null ? (EveId?)null : EveId.Parse(String(e, "item"));
                EveId? tag = e["tag"] == null ? (EveId?)null : EveId.Parse(String(e, "tag"));
                inputs.Add(ItemChecked(id, () => new PNRecipeInput(item, tag, e["count"] == null ? 1 : Integer(e, "count"))));
            }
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
                foreach (var input in inputs)
                {
                    if (input.Item.HasValue) { Reference(input.Item.Value, document, hub.Items()); if (!items.ContainsKey(input.Item.Value) && !hub.Items().TryGet(input.Item.Value, out _)) throw new FormatException("Recipe " + id + " takes unknown item " + input.Item); }
                    if (input.Tag.HasValue) ItemTagReference(id, input.Tag.Value, document);
                }
                foreach (var output in outputs)
                {
                    Reference(output.Item, document, hub.Items());
                    if (!items.ContainsKey(output.Item) && !hub.Items().TryGet(output.Item, out _)) throw new FormatException("Recipe " + id + " makes unknown item " + output.Item);
                }
            });
        }
    }
}
