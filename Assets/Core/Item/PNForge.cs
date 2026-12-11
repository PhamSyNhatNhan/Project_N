using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Upgrading and socketing (Docs/ItemFoundationPlan.md decision 0.23, IT8). Both are written outside the item foundation: an upgrade is one state compartment of the stack, a gem is a stack inside
//     the stack (the item's own inner container); the container gate checks both like anything else.
//     - Upgrade rules are data (`upgrades`): which items (by id or tag), at which instant station (the anvil), how many levels, how much each level adds (a share of the item's own modifiers) and the
//       price of the next level (its inputs times that level). One upgrade is one transaction: the stack in the bag slot is replaced by the same stack one level higher and the price leaves the
//       bag and the chests near, or nothing happens.
//     - Sockets are a part (`project_n:sockets`, game side) naming the inner container type and the hold station where they are filled (the socket station). Socketing replaces the item lying in the
//       station's slot by the same item with the gem inside and takes the gem from the bag; taking it out puts it back into the bag (a full bag refuses).
// VI: Nâng cấp và khảm. Cấp là một ngăn trạng thái của chồng, ngọc là chồng nằm trong chồng. Luật nâng cấp là dữ liệu; một lần nâng cấp / khảm / tháo là một giao dịch nguyên khối.
public static class PNForgeIds
{
    public static readonly EveId UpgradeState = EveId.Parse("project_n:upgrade");
    public const string LevelField = "level";
    public static readonly EveId GemTag = EveId.Parse("project_n:gem");
    public static readonly EveId Anvil = EveId.Parse("project_n:anvil");
    public static readonly EveId SocketStation = EveId.Parse("project_n:socket_station");
    public static readonly EveId SocketsPart = EveId.Parse("project_n:sockets");
    public static readonly EveId GemPart = EveId.Parse("project_n:gem");
    public static readonly EveId UpgradeCommand = EveId.Parse("project_n:upgrade_item");
    public static readonly EveId SocketCommand = EveId.Parse("project_n:socket_gem");
    public static readonly EveId OpenSocketStationInteraction = EveId.Parse("project_n:open_socket_station");
    public const string OpenSocketStationLabel = "project_n:interact.open_socket_station";
}

public static class PNForgeLimits
{
    // The highest level any upgrade rule may allow (the bound of the state field), and the largest share of the item's modifiers one level adds.
    public const int MaxLevel = 20;
    public const double MaxBonus = 10;
}

public sealed class PNUpgradeDefinition : EveIIdentified
{
    public EveId Id { get; }
    public IReadOnlyList<EveId> Items { get; }
    public IReadOnlyList<EveId> Tags { get; }
    // The instant station within whose range the upgrade is made.
    public EveId Station { get; }
    public int MaxLevel { get; }
    // What each level adds, as a share of the item's own stat modifiers (0.1 = +10% per level).
    public double Bonus { get; }
    // The price of going up to level L is every input times L.
    public IReadOnlyList<PNRecipeInput> Inputs { get; }
    public string Description { get; }
    public PNUpgradeDefinition(EveId id, IEnumerable<EveId> items, IEnumerable<EveId> tags, EveId station, int maxLevel, double bonus, IEnumerable<PNRecipeInput> inputs, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original upgrade ID required.");
        Items = (items ?? Enumerable.Empty<EveId>()).Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        Tags = (tags ?? Enumerable.Empty<EveId>()).Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        if (Items.Count == 0 && Tags.Count == 0 || Items.Concat(Tags).Any(x => !x.IsValid)) throw new ArgumentException("Upgrade " + id + " names at least one item or tag.");
        if (!station.IsValid) throw new ArgumentException("Upgrade " + id + " names its station.");
        if (maxLevel < 1 || maxLevel > PNForgeLimits.MaxLevel) throw new ArgumentException("Upgrade " + id + ": maxLevel is 1 to " + PNForgeLimits.MaxLevel + ".");
        if (double.IsNaN(bonus) || bonus <= 0 || bonus > PNForgeLimits.MaxBonus) throw new ArgumentException("Upgrade " + id + ": bonus is above 0 and at most " + PNForgeLimits.MaxBonus + ".");
        var list = (inputs ?? Enumerable.Empty<PNRecipeInput>()).ToList();
        if (list.Count < 1 || list.Count > PNRecipeLimits.MaxInputs || list.Any(x => x == null)) throw new ArgumentException("Upgrade " + id + " costs 1 to " + PNRecipeLimits.MaxInputs + " inputs.");
        if (list.Any(x => (long)x.Count * maxLevel > PNRecipeLimits.MaxCount)) throw new ArgumentException("Upgrade " + id + ": an input times the highest level is at most " + PNRecipeLimits.MaxCount + ".");
        if ((description ?? "").Length > PNRecipeLimits.MaxDescription) throw new ArgumentException("Upgrade " + id + ": the description is at most " + PNRecipeLimits.MaxDescription + " characters.");
        Id = id; Station = station; MaxLevel = maxLevel; Bonus = bonus; Inputs = list.AsReadOnly(); Description = description ?? "";
    }
}

public static class PNUpgrades
{
    public static EveRegistry<PNUpgradeDefinition> Upgrades(this EveRegistryHub hub) => hub.Get<PNUpgradeDefinition>();

    // Called by the content module after the item registries: the registry, the level compartment and the gem tag.
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNUpgradeDefinition>(); hub.NameRegistry<PNUpgradeDefinition>("upgrades");
        hub.ItemStates().Register(new PNItemStateDefinition(PNForgeIds.UpgradeState, new[] { new PNItemStateField(PNForgeIds.LevelField, PNItemFieldKind.Integer, 1, PNForgeLimits.MaxLevel) }));
        hub.ItemTags().Register(new PNItemTagDefinition(PNForgeIds.GemTag, "Goes into a socket."));
    }

    // After sealing: the items, tags and inputs exist; the station is an instant one; no item gets two rules.
    public static void Validate(EveRegistryHub hub)
    {
        var catalog = PNItemCatalog.Of(hub);
        foreach (var rule in hub.Upgrades().Snapshot().Values)
        {
            foreach (var item in rule.Items) if (!catalog.TryGet(item, out _)) throw new FormatException("Upgrade " + rule.Id + " names unknown item " + item + ".");
            foreach (var tag in rule.Tags) if (!hub.ItemTags().TryGet(tag, out _)) throw new FormatException("Upgrade " + rule.Id + " names unknown tag " + tag + ".");
            if (!hub.Stations().TryGet(rule.Station, out var station)) throw new FormatException("Upgrade " + rule.Id + " names unknown station " + rule.Station + ".");
            if (station.Mode != PNStationMode.Instant) throw new FormatException("Upgrade " + rule.Id + ": station " + rule.Station + " is not an instant station.");
            foreach (var input in rule.Inputs)
            {
                if (input.Item.HasValue && !catalog.TryGet(input.Item.Value, out _)) throw new FormatException("Upgrade " + rule.Id + " costs unknown item " + input.Item + ".");
                if (input.Tag.HasValue && !hub.ItemTags().TryGet(input.Tag.Value, out _)) throw new FormatException("Upgrade " + rule.Id + " costs unknown tag " + input.Tag + ".");
            }
        }
        // A rule naming the item wins over rules by tag (a pack's own item tagged as a weapon may have its own rule); two at the same rank are a conflict.
        foreach (var entry in catalog.All)
        {
            var named = Rules(hub).Where(r => Names(hub, r, entry)).ToList();
            var rules = named.Count > 0 ? named : Rules(hub).Where(r => r.Tags.Any(entry.HasTag)).ToList();
            if (rules.Count > 1) throw new FormatException("Item " + entry.Identity + " is upgraded by both " + rules[0].Id + " and " + rules[1].Id + ".");
        }
    }

    private static IEnumerable<PNUpgradeDefinition> Rules(EveRegistryHub hub)
        => hub.Upgrades().Snapshot().Keys.OrderBy(x => x.ToString(), StringComparer.Ordinal).Select(x => hub.Upgrades().GetEffective(x));
    private static bool Names(EveRegistryHub hub, PNUpgradeDefinition rule, PNItemEntry entry) => rule.Items.Any(x => hub.Items().ResolveIdentity(x) == entry.Identity);
    // The rule that upgrades this item, or null: one naming it, else one by its tags.
    public static PNUpgradeDefinition RuleFor(EveRegistryHub hub, PNItemEntry entry)
        => entry == null ? null : Rules(hub).FirstOrDefault(r => Names(hub, r, entry)) ?? Rules(hub).FirstOrDefault(r => r.Tags.Any(entry.HasTag));

    public static int Level(PNItemStack stack)
        => stack != null && stack.State.TryGet(PNForgeIds.UpgradeState, PNForgeIds.LevelField, out var value) && value.Type == JTokenType.Integer ? (int)Math.Max(0, Math.Min(PNForgeLimits.MaxLevel, value.Value<long>())) : 0;
    // Level 0 removes the field, so a stack back at 0 stacks with plain ones again.
    public static PNItemStack WithLevel(PNItemStack stack, int level)
        => stack.WithState(stack.State.With(PNForgeIds.UpgradeState, PNForgeIds.LevelField, level <= 0 ? null : new JValue(level)));
    // The price of going up to `level`.
    public static IReadOnlyList<PNRecipeInput> Price(PNUpgradeDefinition rule, int level)
        => rule.Inputs.Select(x => new PNRecipeInput(x.Item, x.Tag, x.Count * Math.Max(1, level))).ToList().AsReadOnly();

    // The transaction raising the stack in `slot` of `bag` (sources[0]) by one level, the price taken from the sources. Null and `why` when it cannot.
    public static PNItemTransaction Plan(EveRegistryHub hub, IReadOnlyList<PNContainer> sources, int slot, out string why)
    {
        why = null;
        var bag = sources.Count > 0 ? sources[0] : null;
        var stack = bag != null && slot >= 0 && slot < bag.Count ? bag[slot] : null;
        if (stack == null) { why = PNRefusalCodes.SlotEmpty; return null; }
        if (!PNItemCatalog.Of(hub).TryGet(stack.Item, out var entry)) { why = PNRefusalCodes.UnknownItem; return null; }
        var rule = RuleFor(hub, entry);
        if (rule == null) { why = PNRefusalCodes.NotUpgraded; return null; }
        if (stack.Count != 1) { why = PNRefusalCodes.Count; return null; }
        int next = Level(stack) + 1;
        if (next > rule.MaxLevel) { why = PNRefusalCodes.MaxLevel; return null; }
        var ops = new List<PNItemOp> { new PNItemReplace(bag.Key, slot, stack, WithLevel(stack, next)) };
        var pay = PNCraft.Withdraw(hub, Price(rule, next), 1, sources);
        if (pay == null) { why = PNRefusalCodes.MissingIngredients; return null; }
        // The item itself is never its own price (it carries state, so it is not a plain stack), but a plain +0 item could be: the gate refuses that through the replace.
        ops.AddRange(pay);
        if (ops.Count > PNItemTransaction.MaxOps) { why = PNRefusalCodes.TooManyStacks; return null; }
        var expect = new Dictionary<PNContainerKey, ulong>();
        foreach (var c in sources) if (c != null && !expect.ContainsKey(c.Key)) expect[c.Key] = c.Version;
        return new PNItemTransaction(ops, expect);
    }
}

// The gems inside an item: its inner container of one type.
public static class PNSockets
{
    public static PNItemContents Of(PNItemStack stack, EveId container) => stack?.Contents.FirstOrDefault(x => x.Container == container);
    public static PNItemStack At(PNItemStack stack, EveId container, int socket)
    {
        var inner = Of(stack, container);
        return inner?.Slots.FirstOrDefault(x => x.Key == socket).Value;
    }
    // The same item with `gem` (one) in `socket`. The gate checks the socket takes it (PNItems.Check through the replace).
    public static PNItemStack Insert(PNItemStack stack, EveId container, int socket, PNItemStack gem)
    {
        if (stack == null) throw new ArgumentNullException(nameof(stack));
        if (gem == null || gem.Count != 1) throw new ArgumentException("One gem goes into a socket.");
        if (At(stack, container, socket) != null) throw new ArgumentException("The socket is taken.");
        var slots = (Of(stack, container)?.Slots ?? (IReadOnlyList<KeyValuePair<int, PNItemStack>>)Array.Empty<KeyValuePair<int, PNItemStack>>()).Concat(new[] { new KeyValuePair<int, PNItemStack>(socket, gem) });
        return Replace(stack, new PNItemContents(container, slots));
    }
    // The same item with `socket` empty; `gem` is what was there.
    public static PNItemStack Take(PNItemStack stack, EveId container, int socket, out PNItemStack gem)
    {
        gem = At(stack, container, socket);
        if (gem == null) throw new ArgumentException("The socket is empty.");
        return Replace(stack, new PNItemContents(container, Of(stack, container).Slots.Where(x => x.Key != socket)));
    }
    private static PNItemStack Replace(PNItemStack stack, PNItemContents inner)
        => stack.WithContents(stack.Contents.Where(x => x.Container != inner.Container).Concat(new[] { inner }));
}
