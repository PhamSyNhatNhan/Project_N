using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EveEngine;

// EN: Recipes and crafting stations (Docs/ItemFoundationPlan.md 3.10, decision 0.22, IT7). Both are registered definitions (`stations`, `recipes`); an item never points at a recipe.
//     - A station is a kind of place to craft at. A placeable says which station it is (`station` in its data). Instant: standing within `range` metres of one lets its recipes be made at once
//       from the bag (the workbench). Process: the placed thing has a container of its own (slot 0 in, slot 1 out) and works one item at a time while slot 0 holds what a recipe takes; the stack in
//       slot 0 is the queue (the furnace).
//     - A recipe takes inputs (an item, or any item with a tag, with a count) and makes outputs (an item and a count). Without a station it is made by hand.
//     - One craft is one transaction through the container gate (PNCraft.Plan): the inputs leave the sources (the bag first, then chests near by), the outputs go into the bag; it applies whole or not at
//       all, so a full bag refuses the craft and nothing is lost. Only the machine that decides about those containers runs it.
//     Recipe kinds of their own, conditions and costs that are not items (plan 3.10) are not built yet.
// VI: Công thức và trạm chế tạo. Trạm tức thì: đứng gần là làm được ngay. Trạm xử lý: có nơi chứa riêng (ô vào, ô ra), làm từng món một, chồng ở ô vào là hàng chờ. Một lần chế tạo là một giao dịch
//     nguyên khối qua cổng nơi chứa: túi đầy thì bị từ chối, không mất gì.
public static class PNCraftIds
{
    public static readonly EveId CraftCommand = EveId.Parse("project_n:craft");
    public static readonly EveId OpenStationInteraction = EveId.Parse("project_n:open_station");
    // What process stations are working on, per world (start and length on the host's clock).
    public static readonly EveId StationState = EveId.Parse("project_n:station_work");
    // Which containers each person has open (a client shows its own; it cannot tell an opened chest from one that is only near).
    public static readonly EveId OpenedState = EveId.Parse("project_n:opened_containers");
    public static readonly EveId Workbench = EveId.Parse("project_n:workbench");
    public static readonly EveId Furnace = EveId.Parse("project_n:furnace");
    public const string OpenStationLabel = "project_n:interact.open_furnace";
}

public static class PNRecipeLimits
{
    public const int MaxInputs = 8, MaxOutputs = 4, MaxCount = 999;
    public const double MaxTime = 3600, MinRange = 0.5, MaxRange = 16, DefaultRange = 3;
    // The most crafts one command asks for (holding the button sends several at once).
    public const int MaxBatch = 99;
    public const int MaxDescription = 256;
}

// Hold (IT8, the socket station): the placed thing has a container of its own whose slot 0 holds what is worked on by hand through its interaction; it makes nothing by itself and has no recipes.
public enum PNStationMode { Instant, Process, Hold }

public sealed class PNStationDefinition : EveIIdentified
{
    public EveId Id { get; }
    public PNStationMode Mode { get; }
    // How near a player stands to use it (metres from the edge of the placed thing). Chests within the same distance lend their items.
    public double Range { get; }
    // Process and Hold: the container type of each placed station (process: slot 0 in, slot 1 out; hold: slot 0 is what is worked on).
    public EveId? Container { get; }
    public string Description { get; }
    public PNStationDefinition(EveId id, PNStationMode mode, double range = PNRecipeLimits.DefaultRange, EveId? container = null, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original station ID required.");
        if (!Enum.IsDefined(typeof(PNStationMode), mode)) throw new ArgumentException("Station " + id + ": unknown mode.");
        if (double.IsNaN(range) || range < PNRecipeLimits.MinRange || range > PNRecipeLimits.MaxRange) throw new ArgumentException("Station " + id + ": range is " + PNRecipeLimits.MinRange + " to " + PNRecipeLimits.MaxRange + " metres.");
        if (mode != PNStationMode.Instant != container.HasValue) throw new ArgumentException("Station " + id + ": a process or hold station names its container type, an instant one does not.");
        Id = id; Mode = mode; Range = range; Container = container; Description = description ?? "";
    }
}

// One ingredient: a named item, or any item with a tag.
public sealed class PNRecipeInput
{
    public EveId? Item { get; }
    public EveId? Tag { get; }
    public int Count { get; }
    public PNRecipeInput(EveId? item, EveId? tag, int count)
    {
        if (item.HasValue == tag.HasValue) throw new ArgumentException("A recipe input names an item or a tag.");
        if (item.HasValue && !item.Value.IsValid || tag.HasValue && !tag.Value.IsValid) throw new ArgumentException("A recipe input names a valid id.");
        if (count < 1 || count > PNRecipeLimits.MaxCount) throw new ArgumentException("A recipe count is 1 to " + PNRecipeLimits.MaxCount + ".");
        Item = item; Tag = tag; Count = count;
    }
}

public sealed class PNRecipeOutput
{
    public EveId Item { get; }
    public int Count { get; }
    public PNRecipeOutput(EveId item, int count)
    {
        if (!item.IsValid) throw new ArgumentException("A recipe output names a valid item.");
        if (count < 1 || count > PNRecipeLimits.MaxCount) throw new ArgumentException("A recipe count is 1 to " + PNRecipeLimits.MaxCount + ".");
        Item = item; Count = count;
    }
}

public sealed class PNRecipeDefinition : EveIIdentified
{
    public EveId Id { get; }
    // Null: made by hand.
    public EveId? Station { get; }
    public IReadOnlyList<PNRecipeInput> Inputs { get; }
    public IReadOnlyList<PNRecipeOutput> Outputs { get; }
    // Seconds one item takes in a process station; 0 for every other recipe.
    public double Time { get; }
    public string Description { get; }
    public PNRecipeDefinition(EveId id, EveId? station, IEnumerable<PNRecipeInput> inputs, IEnumerable<PNRecipeOutput> outputs, double time = 0, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original recipe ID required.");
        var ins = (inputs ?? Enumerable.Empty<PNRecipeInput>()).ToList(); var outs = (outputs ?? Enumerable.Empty<PNRecipeOutput>()).ToList();
        if (ins.Count < 1 || ins.Count > PNRecipeLimits.MaxInputs || ins.Any(x => x == null)) throw new ArgumentException("Recipe " + id + " takes 1 to " + PNRecipeLimits.MaxInputs + " inputs.");
        if (outs.Count < 1 || outs.Count > PNRecipeLimits.MaxOutputs || outs.Any(x => x == null)) throw new ArgumentException("Recipe " + id + " makes 1 to " + PNRecipeLimits.MaxOutputs + " outputs.");
        if (ins.Where(x => x.Item.HasValue).GroupBy(x => x.Item.Value).Any(g => g.Count() > 1) || ins.Where(x => x.Tag.HasValue).GroupBy(x => x.Tag.Value).Any(g => g.Count() > 1)) throw new ArgumentException("Recipe " + id + " names an input twice.");
        if (outs.GroupBy(x => x.Item).Any(g => g.Count() > 1)) throw new ArgumentException("Recipe " + id + " names an output twice.");
        if (double.IsNaN(time) || time < 0 || time > PNRecipeLimits.MaxTime) throw new ArgumentException("Recipe " + id + ": time is 0 to " + PNRecipeLimits.MaxTime + " seconds.");
        if (station.HasValue && !station.Value.IsValid) throw new ArgumentException("Recipe " + id + " names a valid station.");
        if ((description ?? "").Length > PNRecipeLimits.MaxDescription) throw new ArgumentException("Recipe " + id + ": the description is at most " + PNRecipeLimits.MaxDescription + " characters.");
        Id = id; Station = station; Inputs = ins.AsReadOnly(); Outputs = outs.AsReadOnly(); Time = time; Description = description ?? "";
    }
}

public static class PNRecipeRegistries
{
    public static EveRegistry<PNStationDefinition> Stations(this EveRegistryHub hub) => hub.Get<PNStationDefinition>();
    public static EveRegistry<PNRecipeDefinition> Recipes(this EveRegistryHub hub) => hub.Get<PNRecipeDefinition>();
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNStationDefinition>(); hub.NameRegistry<PNStationDefinition>("stations");
        hub.GetOrCreate<PNRecipeDefinition>(); hub.NameRegistry<PNRecipeDefinition>("recipes");
    }

    // After sealing: everything named exists; a process station's container has an in and an out slot; its recipes take one item and make one, and take time; other recipes take none.
    public static void Validate(EveRegistryHub hub)
    {
        var catalog = PNItemCatalog.Of(hub);
        foreach (var station in hub.Stations().Snapshot().Values)
        {
            if (!station.Container.HasValue) continue;
            if (!hub.ContainerTypes().TryGet(station.Container.Value, out var type)) throw new FormatException("Station " + station.Id + " names unknown container type " + station.Container + ".");
            if (station.Mode == PNStationMode.Process && type.Slots < 2) throw new FormatException("Station " + station.Id + ": container type " + type.Id + " needs an in and an out slot.");
            if (type.Scope != PNContainerScopeIds.Placed) throw new FormatException("Station " + station.Id + ": container type " + type.Id + " belongs to a placed thing (scope " + PNContainerScopeIds.Placed + ").");
        }
        foreach (var recipe in hub.Recipes().Snapshot().Values)
        {
            foreach (var input in recipe.Inputs)
            {
                if (input.Item.HasValue && !catalog.TryGet(input.Item.Value, out _)) throw new FormatException("Recipe " + recipe.Id + " takes unknown item " + input.Item + ".");
                if (input.Tag.HasValue && !hub.ItemTags().TryGet(input.Tag.Value, out _)) throw new FormatException("Recipe " + recipe.Id + " takes unknown tag " + input.Tag + ".");
            }
            foreach (var output in recipe.Outputs)
            {
                if (!catalog.TryGet(output.Item, out var entry)) throw new FormatException("Recipe " + recipe.Id + " makes unknown item " + output.Item + ".");
                if (output.Count > entry.MaxStack * 4) throw new FormatException("Recipe " + recipe.Id + " makes more " + output.Item + " than four stacks.");
            }
            PNStationDefinition station = null;
            if (recipe.Station.HasValue && !hub.Stations().TryGet(recipe.Station.Value, out station)) throw new FormatException("Recipe " + recipe.Id + " names unknown station " + recipe.Station + ".");
            if (station != null && station.Mode == PNStationMode.Hold) throw new FormatException("Recipe " + recipe.Id + ": station " + station.Id + " holds what is worked on by hand and has no recipes.");
            bool process = station != null && station.Mode == PNStationMode.Process;
            if (process && (recipe.Inputs.Count != 1 || !recipe.Inputs[0].Item.HasValue || recipe.Outputs.Count != 1 || recipe.Time <= 0))
                throw new FormatException("Recipe " + recipe.Id + ": a process station's recipe takes one named item, makes one item and takes some time.");
            if (!process && recipe.Time > 0) throw new FormatException("Recipe " + recipe.Id + ": only a process station's recipe takes time.");
        }
        PNRecipeBook.Of(hub);
    }
}

// The recipes of sealed content, looked up both ways ("made from what", "used to make what"). Built once per hub.
public sealed class PNRecipeBook
{
    private static readonly ConditionalWeakTable<EveRegistryHub, PNRecipeBook> books = new ConditionalWeakTable<EveRegistryHub, PNRecipeBook>();
    private readonly EveRegistryHub hub;
    private readonly PNItemCatalog catalog;
    // Every recipe: what can be made. `Offered` is what a screen shows (`project_n:list.recipes`).
    public IReadOnlyList<PNRecipeDefinition> All { get; }
    public IEnumerable<PNRecipeDefinition> Offered => hub.List<PNRecipeDefinition>(PNContentLists.Recipes).Select(x => x.Definition);
    public static PNRecipeBook Of(EveRegistryHub hub)
    {
        if (hub == null) throw new ArgumentNullException(nameof(hub));
        if (!hub.Recipes().IsSealed) throw new InvalidOperationException("The recipe book needs sealed content.");
        return books.GetValue(hub, h => new PNRecipeBook(h));
    }
    private PNRecipeBook(EveRegistryHub hub)
    {
        this.hub = hub; catalog = PNItemCatalog.Of(hub);
        All = hub.Recipes().Snapshot().Keys.OrderBy(x => x.ToString(), StringComparer.Ordinal).Select(x => hub.Recipes().GetEffective(x)).ToList().AsReadOnly();
    }
    public bool TryGet(EveId id, out PNRecipeDefinition recipe)
    {
        recipe = null;
        if (!hub.Recipes().TryGet(id, out _)) return false;
        recipe = hub.Recipes().GetEffective(hub.Recipes().ResolveIdentity(id)); return true;
    }
    public PNStationDefinition StationOf(PNRecipeDefinition recipe)
        => recipe.Station.HasValue && hub.Stations().TryGet(recipe.Station.Value, out _) ? hub.Stations().GetEffective(hub.Stations().ResolveIdentity(recipe.Station.Value)) : null;
    public bool SameStation(EveId a, EveId b) => hub.Stations().ResolveIdentity(a) == hub.Stations().ResolveIdentity(b);
    // Recipes that make this item.
    public IEnumerable<PNRecipeDefinition> Making(EveId item) { var id = hub.Items().ResolveIdentity(item); return All.Where(r => r.Outputs.Any(o => hub.Items().ResolveIdentity(o.Item) == id)); }
    // Recipes that take this item (by name or by one of its tags).
    public IEnumerable<PNRecipeDefinition> Using(EveId item) => catalog.TryGet(item, out var entry) ? All.Where(r => r.Inputs.Any(i => Matches(i, entry))) : Enumerable.Empty<PNRecipeDefinition>();
    // The recipe a process station runs for what lies in its in slot.
    public PNRecipeDefinition ProcessFor(EveId station, EveId item)
    {
        if (!catalog.TryGet(item, out var entry)) return null;
        return All.FirstOrDefault(r => r.Station.HasValue && SameStation(r.Station.Value, station) && Matches(r.Inputs[0], entry));
    }
    public bool Matches(PNRecipeInput input, PNItemEntry entry)
        => input.Item.HasValue ? hub.Items().ResolveIdentity(input.Item.Value) == entry.Identity : entry.HasTag(input.Tag.Value);
}

// Planning one or more crafts of a recipe from containers this machine can read. Pure: the caller applies the transaction (the host) or only counts (a screen).
public static class PNCraft
{
    // Only a plain stack is an ingredient: one carrying state or other items inside is never used up by a recipe.
    private static bool Plain(PNItemStack stack) => stack != null && stack.State.IsEmpty && stack.Contents.Count == 0;

    private sealed class Pool
    {
        public readonly List<(int Source, int Slot, PNItemEntry Entry, int Left)> Stacks = new List<(int, int, PNItemEntry, int)>();
    }
    private static Pool Gather(PNRecipeBook book, PNItemCatalog catalog, IReadOnlyList<PNContainer> sources)
    {
        var pool = new Pool();
        for (int s = 0; s < sources.Count; s++)
        {
            var c = sources[s]; if (c == null) continue;
            for (int i = 0; i < c.Count; i++) if (Plain(c[i]) && catalog.TryGet(c[i].Item, out var entry)) pool.Stacks.Add((s, i, entry, c[i].Count));
        }
        return pool;
    }

    // Takes `times` crafts' worth of every input from the pool: named items first, then tags, each in source and slot order. Null when something is short.
    private static List<(int Source, int Slot, EveId Item, int Take)> Take(PNRecipeBook book, IReadOnlyList<PNRecipeInput> inputs, Pool pool, long times, Func<EveId, int> reserved)
    {
        var left = pool.Stacks.Select(x => x.Left).ToArray();
        // What the screen already asked for and has not heard back about is not there any more.
        if (reserved != null)
            foreach (var group in pool.Stacks.Select((x, i) => (x, i)).GroupBy(p => p.x.Entry.Identity))
            {
                int owed = reserved(group.Key);
                foreach (var p in group) { if (owed <= 0) break; int t = Math.Min(owed, left[p.i]); left[p.i] -= t; owed -= t; }
            }
        var taken = new List<(int, int, EveId, int)>();
        foreach (var input in inputs.OrderBy(x => x.Item.HasValue ? 0 : 1))
        {
            long need = input.Count * times;
            for (int i = 0; i < pool.Stacks.Count && need > 0; i++)
            {
                if (left[i] <= 0 || !book.Matches(input, pool.Stacks[i].Entry)) continue;
                int t = (int)Math.Min(need, left[i]);
                left[i] -= t; need -= t;
                taken.Add((pool.Stacks[i].Source, pool.Stacks[i].Slot, pool.Stacks[i].Entry.Identity, t));
            }
            if (need > 0) return null;
        }
        return taken;
    }

    // How many times the recipe can be made from these containers (at most `most`). `reserved` = items of each kind already promised to crafts not yet answered.
    public static int Possible(EveRegistryHub hub, PNRecipeDefinition recipe, IReadOnlyList<PNContainer> sources, int most = PNRecipeLimits.MaxCount, Func<EveId, int> reserved = null)
    {
        var book = PNRecipeBook.Of(hub); var pool = Gather(book, PNItemCatalog.Of(hub), sources);
        int low = 0, high = most;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (Take(book, recipe.Inputs, pool, mid, reserved) != null) low = mid; else high = mid - 1;
        }
        return low;
    }

    // How many of each input the sources hold (for the screen: "3 / 10").
    public static int Have(EveRegistryHub hub, PNRecipeInput input, IReadOnlyList<PNContainer> sources, Func<EveId, int> reserved = null)
    {
        var book = PNRecipeBook.Of(hub); int have = 0;
        foreach (var p in Gather(book, PNItemCatalog.Of(hub), sources).Stacks) if (book.Matches(input, p.Entry)) have += p.Left;
        if (reserved != null && input.Item.HasValue) have -= reserved(hub.Items().ResolveIdentity(input.Item.Value));
        return Math.Max(0, have);
    }

    // The transaction for `times` crafts: the inputs out of `sourceKeys` (same order as `sources`), the outputs into `into` (all of them must fit). Null when an input is short or it needs more operations
    // than one transaction takes.
    public static PNItemTransaction Plan(EveRegistryHub hub, PNRecipeDefinition recipe, int times, IReadOnlyList<PNContainer> sources, PNContainerKey into)
    {
        if (times < 1) return null;
        var book = PNRecipeBook.Of(hub); var catalog = PNItemCatalog.Of(hub);
        var taken = Take(book, recipe.Inputs, Gather(book, catalog, sources), times, null);
        if (taken == null) return null;
        var ops = new List<PNItemOp>();
        foreach (var t in taken) ops.Add(new PNItemRemove(sources[t.Source].Key, t.Slot, t.Take, t.Item));
        foreach (var output in recipe.Outputs)
        {
            var entry = catalog.Get(output.Item);
            for (long left = (long)output.Count * times; left > 0; left -= Math.Min(left, entry.MaxStack))
            {
                if (ops.Count >= PNItemTransaction.MaxOps) return null;
                ops.Add(new PNItemAdd(into, PNItems.Create(hub, entry.Identity, (int)Math.Min(left, entry.MaxStack))));
            }
        }
        if (ops.Count > PNItemTransaction.MaxOps) return null;
        var expect = new Dictionary<PNContainerKey, ulong>();
        foreach (var c in sources) if (c != null && !expect.ContainsKey(c.Key)) expect[c.Key] = c.Version;
        return new PNItemTransaction(ops, expect);
    }

    // A price paid in items that is not a recipe (an upgrade, IT8): whether `times` of these inputs are there, and the removes that take them (null when short). Same rules as a recipe: plain stacks,
    // named items before tags, the sources in order.
    public static bool Enough(EveRegistryHub hub, IReadOnlyList<PNRecipeInput> inputs, int times, IReadOnlyList<PNContainer> sources, Func<EveId, int> reserved = null)
    { var book = PNRecipeBook.Of(hub); return Take(book, inputs, Gather(book, PNItemCatalog.Of(hub), sources), times, reserved) != null; }
    public static List<PNItemOp> Withdraw(EveRegistryHub hub, IReadOnlyList<PNRecipeInput> inputs, int times, IReadOnlyList<PNContainer> sources)
    {
        var book = PNRecipeBook.Of(hub);
        return Take(book, inputs, Gather(book, PNItemCatalog.Of(hub), sources), times, null)?.Select(t => (PNItemOp)new PNItemRemove(sources[t.Source].Key, t.Slot, t.Take, t.Item)).ToList();
    }

    // Metres from a point to the edge of a placed thing's footprint (0 inside it). Positions are local to the grid world's root.
    public static double Distance(double cellSize, int x, int z, int cellsX, int cellsZ, double px, double pz)
    {
        double minX = x * cellSize, maxX = (x + cellsX) * cellSize, minZ = z * cellSize, maxZ = (z + cellsZ) * cellSize;
        double dx = Math.Max(0, Math.Max(minX - px, px - maxX)), dz = Math.Max(0, Math.Max(minZ - pz, pz - maxZ));
        return Math.Sqrt(dx * dx + dz * dz);
    }

    // Terraria's hold rhythm: the second craft after half a second, then the waits shorten; past the last wait every step makes one more than the step before (at most MaxBatch).
    public static readonly double[] HoldWaits = { 0.5, 25 / 60.0, 20 / 60.0, 15 / 60.0, 10 / 60.0, 5 / 60.0 };
    public const double FastStep = 5 / 60.0;
    // How many crafts the step after `step` makes while held (step 0 = the first press).
    public static int HoldBatch(int step) => step <= HoldWaits.Length ? 1 : Math.Min(PNRecipeLimits.MaxBatch, step - HoldWaits.Length + 1);
    public static double HoldWait(int step) => step < HoldWaits.Length ? HoldWaits[step] : FastStep;
}
