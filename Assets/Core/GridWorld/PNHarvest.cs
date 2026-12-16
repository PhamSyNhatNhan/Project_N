using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Taking things of a grid world apart (Docs/ToolWorkPlan.md TW1): what a placed thing or a ground material gives back (`loot`), what it turns into (`becomes`), what a bare hand takes (`pickup`),
//     and the checks over all content that need every registry. The work a thing or material takes is `PNWorkDemand` (PNWork.cs), the tool that does it `PNToolItemPart` (Core/Item/PNTool.cs).
//     Data only: PNGridPlacements (Break, PickUp) puts what a thing becomes in its place, the game's services swing, dig and pick up.
// VI: Tháo dỡ thứ trong world lưới: `loot` là thứ trả lại, `becomes` là thứ nó hóa thành, `pickup` là nhặt tay, và các phép kiểm cần đủ mọi sổ. Ở đây chỉ có dữ liệu; phần chạy nằm ở `PNGridPlacements`, `PNGroundWork` và `PNToolWorkService`.
public enum PNThingLootKind { Table, Self, Item }

// `loot`: "namespace:id" of a loot table, "self" (the item that puts this thing or material down), or {"item": "namespace:id", "count": n | [min, max]}. Absent = nothing.
public sealed class PNThingLoot
{
    public const string SelfText = "self";
    public PNThingLootKind Kind { get; }
    // The loot table or the item; default for `self`.
    public EveId Id { get; }
    public int Min { get; }
    public int Max { get; }
    private PNThingLoot(PNThingLootKind kind, EveId id, int min, int max) { Kind = kind; Id = id; Min = min; Max = max; }

    public static PNThingLoot Parse(JToken token, string what)
    {
        string shape = what + " loot is a loot table id, \"self\" or {\"item\", \"count\"}.";
        if (token?.Type == JTokenType.String)
        {
            var text = (string)token;
            if (text == SelfText) return new PNThingLoot(PNThingLootKind.Self, default, 1, 1);
            return EveId.TryParse(text, out var table) ? new PNThingLoot(PNThingLootKind.Table, table, 1, 1) : throw new FormatException(shape);
        }
        if (!(token is JObject obj)) throw new FormatException(shape);
        foreach (var property in obj.Properties()) if (property.Name != "item" && property.Name != "count") throw new FormatException("Unknown " + what + " loot field: " + property.Name);
        if (obj["item"]?.Type != JTokenType.String || !EveId.TryParse((string)obj["item"], out var item)) throw new FormatException(shape);
        long min = 1, max = 1; var count = obj["count"];
        if (count is JArray pair && pair.Count == 2 && pair.All(x => x.Type == JTokenType.Integer)) { min = (long)pair[0]; max = (long)pair[1]; }
        else if (count != null) min = max = count.Type == JTokenType.Integer ? (long)count : throw new FormatException(what + " loot count is a whole number or [min, max].");
        if (min < 1 || max < min || max > PNItemLimits.MaxStack) throw new FormatException(what + " loot count is 1 <= min <= max <= " + PNItemLimits.MaxStack + ".");
        return new PNThingLoot(PNThingLootKind.Item, item, (int)min, (int)max);
    }
    public JToken ToJson()
        => Kind == PNThingLootKind.Self ? SelfText : Kind == PNThingLootKind.Table ? (JToken)Id.ToString() : new JObject { ["item"] = Id.ToString(), ["count"] = new JArray(Min, Max) };
    // The table or item exists and belongs to the pack or a dependency. `self` is found when all content is loaded (PNHarvest.Validate).
    public void ValidateReferences(PNContentReferenceContext context, string path)
    {
        if (Kind == PNThingLootKind.Table) context.Require<PNLootTableDefinition>(Id, path);
        else if (Kind == PNThingLootKind.Item) context.Require<PNItemDefinition>(Id, path);
    }
}

// `pickup`: {"loot": as above (absent = the thing's own loot), "becomes": placeable id or null (absent or null = it is gone)}. A thing with it is taken by hand, without a tool.
public sealed class PNThingPickup
{
    // Metres from a player to the thing's edge, and what the host allows on top for a little lag.
    public const float Range = 1.5f, RangeSlack = .5f;
    // Null = the loot of the thing itself.
    public PNThingLoot Loot { get; }
    public EveId? Becomes { get; }
    public PNThingPickup(JToken token)
    {
        var obj = token as JObject ?? throw new FormatException("placeable pickup is an object {\"loot\", \"becomes\"}.");
        foreach (var property in obj.Properties()) if (property.Name != "loot" && property.Name != "becomes") throw new FormatException("Unknown placeable pickup field: " + property.Name);
        if (obj["loot"] != null) Loot = PNThingLoot.Parse(obj["loot"], "placeable pickup");
        if (obj["becomes"] != null && obj["becomes"].Type != JTokenType.Null) Becomes = ReadBecomes(obj["becomes"], "placeable pickup");
    }
    public static EveId ReadBecomes(JToken token, string what)
        => token.Type == JTokenType.String && EveId.TryParse((string)token, out var id) ? id : throw new FormatException(what + " becomes must be a registered placeable id.");
}

// An item part that puts something into a grid world says what, so `loot: self` finds the item again. Default = it does not put down that kind. A mod's own placing part implements it too.
public interface IPNPlacingItemPart : IPNItemPart
{
    EveId PlacedThing { get; }
    EveId PlacedGround { get; }
}

public static class PNHarvest
{
    // How many times a thing may turn into another one, one after the other.
    public const int MaxBecomes = 8;

    private sealed class Index
    {
        public readonly Dictionary<EveId, List<EveId>> Things = new Dictionary<EveId, List<EveId>>(), Grounds = new Dictionary<EveId, List<EveId>>();
        public Index(EveRegistryHub hub)
        {
            foreach (var entry in PNItemCatalog.Of(hub).All.OrderBy(x => x.Identity.ToString(), StringComparer.Ordinal))
                foreach (var part in entry.PartsOf<IPNPlacingItemPart>())
                {
                    if (part.PlacedThing.IsValid) Add(Things, hub.Instances(), part.PlacedThing, entry.Identity);
                    if (part.PlacedGround.IsValid) Add(Grounds, hub.Grounds(), part.PlacedGround, entry.Identity);
                }
        }
        // Under the id the item names and under the definition that replaces it: the replacement is what stands in the world.
        private static void Add<T>(Dictionary<EveId, List<EveId>> map, EveRegistry<T> registry, EveId placed, EveId item) where T : class, EveIIdentified
        {
            foreach (var id in new[] { registry.ResolveIdentity(placed), registry.GetEffective(placed).Id }.Distinct())
            {
                if (!map.TryGetValue(id, out var list)) map.Add(id, list = new List<EveId>());
                if (!list.Contains(item)) list.Add(item);
            }
        }
    }
    private static readonly ConditionalWeakTable<EveRegistryHub, Index> indexes = new ConditionalWeakTable<EveRegistryHub, Index>();
    private static Index Of(EveRegistryHub hub) => indexes.GetValue(hub, h => new Index(h));

    // The item `self` means. Items of the thing's own pack come first, so another mod's item that also puts it down changes nothing; then exactly one must be left.
    public static bool TrySelfItem(EveRegistryHub hub, EveId placed, bool ground, out EveId item, out string problem)
    {
        item = default; problem = null;
        var index = Of(hub); if (!(ground ? index.Grounds : index.Things).TryGetValue(placed, out var found)) found = new List<EveId>();
        var own = found.Where(x => x.Namespace == placed.Namespace).ToList();
        var list = own.Count > 0 ? own : found;
        if (list.Count == 1) { item = list[0]; return true; }
        problem = list.Count == 0 ? "no item puts it down" : "more than one item puts it down (" + string.Join(", ", list) + ")";
        return false;
    }
    public static bool IsPlacedByItem(EveRegistryHub hub, EveId placed, bool ground) => (ground ? Of(hub).Grounds : Of(hub).Things).ContainsKey(placed);

    // The stacks of one `loot` (a table's `share` and owner window are the drop service's). `next(n)` returns 0..n-1 from the caller's stream.
    public static List<PNItemStack> Roll(EveRegistryHub hub, PNThingLoot loot, EveId placed, bool ground, Func<int, int> next)
    {
        if (loot == null) return new List<PNItemStack>();
        if (loot.Kind == PNThingLootKind.Table) return PNLoot.Roll(hub, loot.Id, next);
        var item = loot.Id;
        if (loot.Kind == PNThingLootKind.Self && !TrySelfItem(hub, placed, ground, out item, out var problem)) throw new InvalidOperationException(placed + " loot self: " + problem + ".");
        var entry = PNItemCatalog.Of(hub).Get(item); var stacks = new List<PNItemStack>();
        for (int left = loot.Min == loot.Max ? loot.Min : loot.Min + next(loot.Max - loot.Min + 1); left > 0 && stacks.Count < PNLootLimits.MaxStacks; left -= Math.Min(left, entry.MaxStack))
            stacks.Add(PNItems.Create(hub, entry.Identity, Math.Min(left, entry.MaxStack)));
        return stacks;
    }

    // After sealing (PNGameplayContentModule.ValidateContent), so code and JSON definitions are checked alike.
    public static void Validate(EveRegistryHub hub)
    {
        var things = Things(hub);
        foreach (var thing in things)
        {
            string what = "Placeable " + thing.Id; var settings = thing.Settings;
            CheckWork(hub, settings.Work, what);
            CheckLoot(hub, settings.Loot, thing.Id, false, what); CheckLoot(hub, settings.Pickup?.Loot, thing.Id, false, what + " pickup");
            foreach (var next in Next(settings)) CheckBecomes(hub, thing, next, what);
        }
        var depth = new Dictionary<EveId, int>(); var path = new List<EveId>();
        foreach (var thing in things) Depth(hub, thing, depth, path);
        foreach (var ground in Grounds(hub))
        {
            CheckWork(hub, ground.Work, "Ground " + ground.Id);
            // What cannot be dug never drops, so a material that only inherits `self` is not asked for an item.
            if (ground.Diggable || ground.Loot?.Kind != PNThingLootKind.Self) CheckLoot(hub, ground.Loot, ground.Id, true, "Ground " + ground.Id);
        }
        foreach (var item in PNItemCatalog.Of(hub).All)
            if (item.PartsOf<PNToolItemPart>().Any() && item.Parts.All(x => x.Factory.Id != PNHeldItemIds.Part))
                throw new FormatException("Item " + item.Identity + ": the part " + PNToolIds.Part + " needs the part " + PNHeldItemIds.Part + " (what swings it).");
    }
    private static List<PNPlaceableDefinition> Things(EveRegistryHub hub) => hub.Instances().Snapshot().Values.OfType<PNPlaceableDefinition>().OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
    private static List<PNGroundDefinition> Grounds(EveRegistryHub hub) => hub.Grounds().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
    private static void CheckWork(EveRegistryHub hub, PNWorkDemand work, string what)
    {
        if (work == null) return;
        foreach (var type in work.Types) if (!hub.WorkTypes().TryGet(type, out _)) throw new FormatException(what + " work names unregistered work type " + type + ".");
    }
    private static void CheckLoot(EveRegistryHub hub, PNThingLoot loot, EveId placed, bool ground, string what)
    {
        if (loot == null) return;
        if (loot.Kind == PNThingLootKind.Table && !hub.LootTables().TryGet(loot.Id, out _)) throw new FormatException(what + " names unknown loot table " + loot.Id + ".");
        if (loot.Kind == PNThingLootKind.Item && !PNItemCatalog.Of(hub).TryGet(loot.Id, out _)) throw new FormatException(what + " loot names unknown item " + loot.Id + ".");
        if (loot.Kind == PNThingLootKind.Self && !TrySelfItem(hub, placed, ground, out _, out var problem))
            throw new FormatException(what + " loot is \"self\" but " + problem + "; name a table or {\"item\", \"count\"}, or leave loot out.");
    }
    private static IEnumerable<EveId> Next(PNPlaceableSettings settings)
    {
        if (settings.Becomes.HasValue) yield return settings.Becomes.Value;
        if (settings.Pickup?.Becomes != null) yield return settings.Pickup.Becomes.Value;
    }
    private static PNPlaceableDefinition Thing(EveRegistryHub hub, EveId id, string what)
    {
        if (!hub.Instances().TryGet(id, out var found) || !(found is PNPlaceableDefinition)) throw new FormatException(what + " becomes unknown placeable " + id + ".");
        return hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(id);
    }
    // It takes the same place: both on cells with the same footprint, or both small and of the same size.
    private static void CheckBecomes(EveRegistryHub hub, PNPlaceableDefinition from, EveId id, string what)
    {
        var a = from.Settings; var b = Thing(hub, id, what).Settings;
        bool same = a.Small == null ? b.Small == null && a.Width == b.Width && a.Depth == b.Depth
            : b.Small != null && a.Small.Circle == b.Small.Circle && a.Small.Width == b.Small.Width && a.Small.Depth == b.Small.Depth;
        if (!same) throw new FormatException(what + " becomes " + id + ", which does not take the same place (footprint, or small size).");
    }
    private static int Depth(EveRegistryHub hub, PNPlaceableDefinition thing, Dictionary<EveId, int> known, List<EveId> path)
    {
        if (known.TryGetValue(thing.Id, out int done)) return done;
        if (path.Contains(thing.Id)) throw new FormatException("Placeables become each other in a circle: " + string.Join(" -> ", path.Append(thing.Id)) + ".");
        path.Add(thing.Id); int depth = 0;
        foreach (var id in Next(thing.Settings)) depth = Math.Max(depth, 1 + Depth(hub, Thing(hub, id, "Placeable " + thing.Id), known, path));
        path.RemoveAt(path.Count - 1);
        if (depth > MaxBecomes) throw new FormatException("Placeable " + thing.Id + " becomes another one more than " + MaxBecomes + " times in a row.");
        known[thing.Id] = depth; return depth;
    }

    // What an author most likely did not mean; never an error: something an item puts down that a player cannot take back, work that no tool of this content does, and (plan decision 20) something an
    // item puts down that the weakest tool for it cannot take back.
    public static List<string> Warnings(EveRegistryHub hub)
    {
        var lines = new List<string>(); var power = new Dictionary<EveId, (int Least, int Most)>();
        foreach (var tool in PNItemCatalog.Of(hub).All.SelectMany(x => x.PartsOf<PNToolItemPart>()))
            foreach (var entry in tool.Types)
                power[entry.Type] = power.TryGetValue(entry.Type, out var range) ? (Math.Min(range.Least, entry.Power), Math.Max(range.Most, entry.Power)) : (entry.Power, entry.Power);
        void Look(string what, EveId id, bool ground, PNWorkDemand work, bool byHand)
        {
            bool placed = IsPlacedByItem(hub, id, ground);
            if (work == null)
            {
                if (placed && !byHand) lines.Add(what + " is put down by an item but takes no work" + (ground ? "" : " and no pickup") + ": a player cannot take it back.");
                return;
            }
            var tools = work.Types.Where(power.ContainsKey).Select(x => power[x]).ToList();
            if (tools.Count == 0 || tools.Max(x => x.Most) < work.MinPower) lines.Add(what + " takes work that no tool of this content does.");
            else if (placed && tools.Min(x => x.Least) < work.MinPower) lines.Add(what + " is put down by an item but the weakest tool for it cannot take it back.");
        }
        foreach (var thing in Things(hub)) Look("Placeable " + thing.Id, thing.Id, false, thing.Settings.Work, thing.Settings.Pickup != null);
        foreach (var ground in Grounds(hub)) if (!ground.Indestructible) Look("Ground " + ground.Id, ground.Id, true, ground.Work, false);
        return lines;
    }
}
