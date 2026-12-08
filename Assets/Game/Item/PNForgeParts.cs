using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The game side of upgrading and socketing (Docs/ItemFoundationPlan.md 0.23, IT8), Unity-free.
//     - Part `project_n:sockets {container, station}`: the item has gem sockets (its inner container of that type) filled at that hold station. A mechanism's file attaches it by tag.
//     - Part `project_n:gem {modifiers}`: what a gem adds while the item it sits in counts (held or worn).
//     - Registry `itemStatSources`: what a stack adds to its own stat modifiers beyond its parts. Held and worn items ask PNItemStats, which adds every source in id order (the upgrade, the gems).
//       A mod registers a source of its own by code.
// VI: Phần trò chơi của nâng cấp và khảm: bộ phận lỗ ngọc, bộ phận ngọc, và sổ "nguồn chỉ số thêm của một chồng" mà món cầm / món mặc hỏi tới.
public sealed class PNSocketsItemPart : IPNItemPart
{
    public EveId Container { get; }
    public EveId Station { get; }
    public PNSocketsItemPart(JObject data)
    {
        PNTimedItemPartFields.Check(data, "container", "station");
        if (data["container"]?.Type != JTokenType.String || data["station"]?.Type != JTokenType.String) throw new FormatException("sockets takes {container, station}.");
        Container = EveId.Parse((string)data["container"]); Station = EveId.Parse((string)data["station"]);
    }
}

public sealed class PNGemItemPart : IPNItemPart
{
    public IReadOnlyList<PNEquipItemPart.Modifier> Modifiers { get; }
    public PNGemItemPart(JObject data)
    {
        PNTimedItemPartFields.Check(data, "modifiers");
        Modifiers = new PNEquipItemPart(new JObject { ["modifiers"] = data["modifiers"] }).Modifiers;
    }
}

// A source adds modifiers for a stack, given the modifiers its own parts give (the part that counts: held or worn).
public sealed class PNItemStatSourceDefinition : EveIIdentified
{
    private readonly Func<EveRegistryHub, PNItemStack, IReadOnlyList<PNEquipItemPart.Modifier>, IEnumerable<PNEquipItemPart.Modifier>> add;
    public EveId Id { get; }
    public string Description { get; }
    public PNItemStatSourceDefinition(EveId id, Func<EveRegistryHub, PNItemStack, IReadOnlyList<PNEquipItemPart.Modifier>, IEnumerable<PNEquipItemPart.Modifier>> add, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original item stat source ID required.");
        Id = id; this.add = add ?? throw new ArgumentNullException(nameof(add)); Description = description ?? "";
    }
    public IEnumerable<PNEquipItemPart.Modifier> Add(EveRegistryHub hub, PNItemStack stack, IReadOnlyList<PNEquipItemPart.Modifier> own) => add(hub, stack, own) ?? Enumerable.Empty<PNEquipItemPart.Modifier>();
}

public static class PNItemStats
{
    public static readonly EveId UpgradeSource = EveId.Parse("project_n:upgrade");
    public static readonly EveId GemSource = EveId.Parse("project_n:gems");
    public static EveRegistry<PNItemStatSourceDefinition> ItemStatSources(this EveRegistryHub hub) => hub.Get<PNItemStatSourceDefinition>();

    // Every modifier a stack gives: its own (the held or worn part's), then what each source adds. A source that throws adds nothing (it must not take the item's own stats away).
    public static List<PNEquipItemPart.Modifier> Of(EveRegistryHub hub, PNItemStack stack, IReadOnlyList<PNEquipItemPart.Modifier> own)
    {
        var all = new List<PNEquipItemPart.Modifier>(own ?? Array.Empty<PNEquipItemPart.Modifier>());
        if (stack == null || hub == null) return all;
        var sources = hub.ItemStatSources();
        foreach (var id in sources.Snapshot().Keys.OrderBy(x => x.ToString(), StringComparer.Ordinal))
        {
            try { all.AddRange(sources.GetEffective(id).Add(hub, stack, own ?? Array.Empty<PNEquipItemPart.Modifier>()).Where(m => m != null && !double.IsNaN(m.Value) && !double.IsInfinity(m.Value))); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { PNForgeContent.Report?.Invoke(error); }
        }
        return all;
    }

    // The upgrade: each level adds `bonus` of every own modifier (same stat and group).
    private static IEnumerable<PNEquipItemPart.Modifier> Upgrade(EveRegistryHub hub, PNItemStack stack, IReadOnlyList<PNEquipItemPart.Modifier> own)
    {
        int level = PNUpgrades.Level(stack);
        if (level <= 0 || own.Count == 0 || !PNItemCatalog.Of(hub).TryGet(stack.Item, out var entry)) yield break;
        var rule = PNUpgrades.RuleFor(hub, entry); if (rule == null) yield break;
        level = Math.Min(level, rule.MaxLevel);
        foreach (var m in own) yield return new PNEquipItemPart.Modifier { Stat = m.Stat, Value = m.Value * rule.Bonus * level, Group = m.Group };
    }
    // The gems in the item's sockets.
    private static IEnumerable<PNEquipItemPart.Modifier> Gems(EveRegistryHub hub, PNItemStack stack, IReadOnlyList<PNEquipItemPart.Modifier> own)
    {
        var catalog = PNItemCatalog.Of(hub);
        if (!catalog.TryGet(stack.Item, out var entry)) yield break;
        foreach (var sockets in entry.PartsOf<PNSocketsItemPart>())
        {
            var inner = PNSockets.Of(stack, hub.ContainerTypes().ResolveIdentity(sockets.Container)); if (inner == null) continue;
            foreach (var slot in inner.Slots)
                if (catalog.TryGet(slot.Value.Item, out var gem))
                    foreach (var part in gem.PartsOf<PNGemItemPart>())
                        foreach (var m in part.Modifiers) yield return new PNEquipItemPart.Modifier { Stat = m.Stat, Value = m.Value * slot.Value.Count, Group = m.Group };
        }
    }
    internal static void RegisterBase(EveRegistryHub hub)
    {
        hub.ItemStatSources().Register(new PNItemStatSourceDefinition(UpgradeSource, Upgrade, "Each upgrade level adds a share of the item's own modifiers."));
        hub.ItemStatSources().Register(new PNItemStatSourceDefinition(GemSource, Gems, "The gems in the item's sockets."));
    }
}

public static class PNForgeContent
{
    // Where a failing stat source is told (the Unity side logs it).
    public static Action<Exception> Report;

    // Called by the gameplay content module.
    public static void Register(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNItemStatSourceDefinition>(); hub.NameRegistry<PNItemStatSourceDefinition>("itemStatSources");
        PNItemStats.RegisterBase(hub);
        var parts = hub.ItemPartFactories();
        parts.Register(new PNItemPartFactoryDefinition(PNForgeIds.SocketsPart, typeof(PNSocketsItemPart), data => new PNSocketsItemPart(data),
            validate: (data, content) =>
            {
                var part = new PNSocketsItemPart((JObject)data);
                var type = content.ContainerTypes().Get(part.Container);
                if (!content.ContainerScopes().TryGet(type.Scope, out var scope) || scope.Authority != PNContainerAuthority.Inherit) throw new FormatException("sockets names a container type that lives inside an item.");
                if (content.Stations().Get(part.Station).Mode != PNStationMode.Hold) throw new FormatException("sockets are filled at a hold station.");
            },
            validateReferences: (data, context) => { var part = new PNSocketsItemPart((JObject)data); context.Require<PNContainerTypeDefinition>(part.Container, "container"); context.Require<PNStationDefinition>(part.Station, "station"); },
            description: "Gem sockets: the item's inner container of this type, filled at this hold station."));
        parts.Register(new PNItemPartFactoryDefinition(PNForgeIds.GemPart, typeof(PNGemItemPart), data => new PNGemItemPart(data),
            validate: (data, content) => { foreach (var m in new PNGemItemPart((JObject)data).Modifiers) content.Stats.Get(m.Stat); },
            description: "A gem: its modifiers count while the item it sits in counts."));
    }
}
