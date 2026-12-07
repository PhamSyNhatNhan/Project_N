using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: Loot tables (Docs/ItemFoundationPlan.md 3.7, IT3). A table rolls `Rolls` times; each roll picks one entry by weight, then the entry's `Chance` decides whether it gives anything. An entry is an item
//     (a count between min and max) or another table (rolled count times). Tables nest at most MaxDepth deep and never in a cycle (checked after sealing). The numbers come from the caller's random
//     stream (the host's world stream), never UnityEngine.Random, so a seed gives the same drops everywhere.
//     `Share`: Shared = one heap for everybody; Each = every player present gets a roll of their own, which only they see and pick up. `OwnerSeconds`: for that long only the player who caused the
//     drop may pick it up (0 = anybody at once).
// VI: Bảng rơi: lăn `Rolls` lần, mỗi lần chọn một mục theo trọng số rồi xét tỉ lệ. Mục là vật phẩm hoặc bảng khác (lồng tối đa MaxDepth, không vòng). Số ngẫu nhiên lấy từ dòng của máy chủ.
public enum PNLootShare { Shared, Each }

public static class PNLootLimits
{
    public const int MaxRolls = 16;
    public const int MaxEntries = 32;
    public const int MaxWeight = 1000;
    public const int MaxDepth = 4;
    public const int MaxOwnerSeconds = 60;
    // A single roll of a table never makes more than this many stacks (the rest is not made).
    public const int MaxStacks = 64;
}

public sealed class PNLootEntry
{
    public EveId? Item { get; }
    public EveId? Table { get; }
    public int Weight { get; }
    public int Min { get; }
    public int Max { get; }
    public double Chance { get; }
    public PNLootEntry(EveId? item, EveId? table, int weight = 1, int min = 1, int max = 1, double chance = 1)
    {
        if (item.HasValue == table.HasValue) throw new ArgumentException("A loot entry is an item or a table.");
        if ((item.HasValue && !item.Value.IsValid) || (table.HasValue && !table.Value.IsValid)) throw new ArgumentException("A loot entry names a valid id.");
        if (weight < 1 || weight > PNLootLimits.MaxWeight) throw new ArgumentException("A loot weight is 1 to " + PNLootLimits.MaxWeight + ".");
        int most = table.HasValue ? PNLootLimits.MaxRolls : PNItemLimits.MaxStack;
        if (min < 1 || max < min || max > most) throw new ArgumentException("A loot count is 1 <= min <= max <= " + most + ".");
        if (double.IsNaN(chance) || chance <= 0 || chance > 1) throw new ArgumentException("A loot chance is above 0 and at most 1.");
        Item = item; Table = table; Weight = weight; Min = min; Max = max; Chance = chance;
    }
}

public sealed class PNLootTableDefinition : EveIIdentified
{
    public EveId Id { get; }
    public int RollsMin { get; }
    public int RollsMax { get; }
    public IReadOnlyList<PNLootEntry> Entries { get; }
    public PNLootShare Share { get; }
    public int OwnerSeconds { get; }
    public string Description { get; }
    public PNLootTableDefinition(EveId id, int rollsMin, int rollsMax, IEnumerable<PNLootEntry> entries, PNLootShare share = PNLootShare.Shared, int ownerSeconds = 0, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original loot table ID required.");
        if (rollsMin < 0 || rollsMax < rollsMin || rollsMax > PNLootLimits.MaxRolls) throw new ArgumentException("Loot table " + id + ": 0 <= rolls min <= max <= " + PNLootLimits.MaxRolls + ".");
        var list = (entries ?? Enumerable.Empty<PNLootEntry>()).ToList();
        if (list.Count < 1 || list.Count > PNLootLimits.MaxEntries || list.Any(x => x == null)) throw new ArgumentException("Loot table " + id + " has 1 to " + PNLootLimits.MaxEntries + " entries.");
        if (!Enum.IsDefined(typeof(PNLootShare), share)) throw new ArgumentException("Loot table " + id + ": unknown share.");
        if (ownerSeconds < 0 || ownerSeconds > PNLootLimits.MaxOwnerSeconds) throw new ArgumentException("Loot table " + id + ": ownerSeconds is 0 to " + PNLootLimits.MaxOwnerSeconds + ".");
        if (list.Any(x => x.Table.HasValue && x.Table.Value == id)) throw new ArgumentException("Loot table " + id + " names itself.");
        Id = id; RollsMin = rollsMin; RollsMax = rollsMax; Entries = list.AsReadOnly(); Share = share; OwnerSeconds = ownerSeconds; Description = description ?? "";
    }
}

public static class PNLoot
{
    public static EveRegistry<PNLootTableDefinition> LootTables(this EveRegistryHub hub) => hub.Get<PNLootTableDefinition>();
    public static void Create(EveRegistryHub hub) { hub.GetOrCreate<PNLootTableDefinition>(); hub.NameRegistry<PNLootTableDefinition>("lootTables"); }

    // After sealing: every item and table named exists, no cycle, at most MaxDepth deep.
    public static void Validate(EveRegistryHub hub)
    {
        var tables = hub.LootTables().Snapshot();
        var catalog = PNItemCatalog.Of(hub);
        foreach (var table in tables.Values)
            foreach (var entry in table.Entries)
            {
                if (entry.Item.HasValue && !catalog.TryGet(entry.Item.Value, out _)) throw new FormatException("Loot table " + table.Id + " names unknown item " + entry.Item + ".");
                if (entry.Table.HasValue && !hub.LootTables().TryGet(entry.Table.Value, out _)) throw new FormatException("Loot table " + table.Id + " names unknown table " + entry.Table + ".");
            }
        foreach (var table in tables.Values) Depth(hub, table, new List<EveId>());
    }
    private static void Depth(EveRegistryHub hub, PNLootTableDefinition table, List<EveId> path)
    {
        if (path.Contains(table.Id)) throw new FormatException("Loot tables form a cycle: " + string.Join(" -> ", path.Append(table.Id)) + ".");
        if (path.Count >= PNLootLimits.MaxDepth) throw new FormatException("Loot tables nest more than " + PNLootLimits.MaxDepth + " deep: " + string.Join(" -> ", path.Append(table.Id)) + ".");
        path.Add(table.Id);
        foreach (var entry in table.Entries) if (entry.Table.HasValue) Depth(hub, hub.LootTables().Get(entry.Table.Value), path);
        path.RemoveAt(path.Count - 1);
    }

    // Rolls a table into stacks (same items gathered, then split at their stack size; at most MaxStacks). `next(n)` returns 0..n-1 from the caller's stream.
    public static List<PNItemStack> Roll(EveRegistryHub hub, EveId table, Func<int, int> next)
    {
        if (next == null) throw new ArgumentNullException(nameof(next));
        if (!hub.LootTables().TryGet(table, out var definition)) throw new ArgumentException("Unknown loot table " + table + ".");
        var counts = new Dictionary<EveId, long>(); var order = new List<EveId>();
        Roll(hub, definition, next, counts, order, 0);
        var catalog = PNItemCatalog.Of(hub); var stacks = new List<PNItemStack>();
        foreach (var item in order)
        {
            var entry = catalog.Get(item);
            for (long left = counts[item]; left > 0 && stacks.Count < PNLootLimits.MaxStacks; left -= Math.Min(left, entry.MaxStack))
                stacks.Add(PNItems.Create(hub, entry.Identity, (int)Math.Min(left, entry.MaxStack)));
        }
        return stacks;
    }
    private static void Roll(EveRegistryHub hub, PNLootTableDefinition table, Func<int, int> next, Dictionary<EveId, long> counts, List<EveId> order, int depth)
    {
        if (depth >= PNLootLimits.MaxDepth) return;
        int rolls = Between(table.RollsMin, table.RollsMax, next);
        int total = table.Entries.Sum(x => x.Weight);
        for (int r = 0; r < rolls; r++)
        {
            int pick = next(total); PNLootEntry chosen = null;
            foreach (var entry in table.Entries) { if (pick < entry.Weight) { chosen = entry; break; } pick -= entry.Weight; }
            // Chance in millionths, so the decision is the same on every platform.
            if (chosen.Chance < 1 && next(1000000) >= (int)Math.Round(chosen.Chance * 1000000)) continue;
            int count = Between(chosen.Min, chosen.Max, next);
            if (chosen.Table.HasValue) { var inner = hub.LootTables().Get(chosen.Table.Value); for (int i = 0; i < count; i++) Roll(hub, inner, next, counts, order, depth + 1); continue; }
            var id = PNItemCatalog.Of(hub).Get(chosen.Item.Value).Identity;
            if (!counts.ContainsKey(id)) { counts[id] = 0; order.Add(id); }
            counts[id] = Math.Min(counts[id] + count, (long)PNItemLimits.MaxStack * PNLootLimits.MaxStacks);
        }
    }
    private static int Between(int min, int max, Func<int, int> next) => min == max ? min : min + next(max - min + 1);
}
