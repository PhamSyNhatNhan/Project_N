using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: The item foundation (Docs/ItemFoundationPlan.md IT1; contract in PNItemREADME.md). An item is a thin definition: stack size, classification tags, an icon and a list of parts.
//     Behaviour comes from parts, never from a subclass or a tag. Items have their own registry `items`: it answers "what can be kept in a container", while `instances` answers
//     "what is spawned into a world"; a part points at what the item creates.
// VI: Nền vật phẩm. Vật phẩm là định nghĩa mỏng: số chồng, thẻ phân loại, biểu tượng, danh sách bộ phận. Hành vi đến từ bộ phận, không từ lớp con hay thẻ.
public static class PNItemLimits
{
    public const int MaxStack = 9999, MaxTags = 16, MaxParts = 16, MaxIconLength = 128;
    // Per-item state (PNItemState).
    public const int MaxCompartments = 4, MaxFields = 16, MaxFieldName = 32, MaxTextLength = 64, MaxStateBytes = 256;
    // What an item holds inside itself (sockets and the like), and the whole stack as written.
    public const int MaxInnerContainers = 4, MaxInnerSlots = 16, MaxDepth = 2, MaxStackBytes = 4096;
}

// The things a player does with an item. At most one part of an item may claim each. A mod's mechanism may claim an id of its own.
public static class PNItemActions
{
    public static readonly EveId Use = EveId.Parse("project_n:item_use");
    public static readonly EveId Place = EveId.Parse("project_n:item_place");
    public static readonly EveId Hold = EveId.Parse("project_n:item_hold");
}

public static class PNItemTagIds
{
    public static readonly EveId Material = EveId.Parse("project_n:material");
    public static readonly EveId Block = EveId.Parse("project_n:block");
    public static readonly EveId Consumable = EveId.Parse("project_n:consumable");
    public static readonly EveId Furniture = EveId.Parse("project_n:furniture");
    public static readonly EveId Equipment = EveId.Parse("project_n:equipment");
    public static readonly EveId Weapon = EveId.Parse("project_n:weapon");
    public static readonly EveId Accessory = EveId.Parse("project_n:accessory");
    public static readonly EveId ArmorHead = EveId.Parse("project_n:armor_head");
    public static readonly EveId ArmorBody = EveId.Parse("project_n:armor_body");
    public static readonly EveId ArmorLegs = EveId.Parse("project_n:armor_legs");
}

// A classification: used to filter, sort and as a recipe input. It never decides behaviour.
public sealed class PNItemTagDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Description { get; }
    public PNItemTagDefinition(EveId id, string description = "") { Id = id; Description = description ?? ""; }
}

// The parsed, immutable form of one part's data. It is shared by every stack of the item and holds no state.
public interface IPNItemPart { }

// A part type: code. It parses its own data and says which actions it takes.
public sealed class PNItemPartFactoryDefinition : EveIIdentified
{
    private readonly Func<JObject, IPNItemPart> create;
    private readonly Action<JToken, EveRegistryHub> validate;
    private readonly Action<JToken, PNContentReferenceContext> validateReferences;
    public EveId Id { get; }
    [JsonIgnore] public Type ImplementationType { get; }
    public string Implementation => ImplementationType.FullName;
    public IReadOnlyList<EveId> Claims { get; }
    // True when one item may carry this part more than once (for example two sources each adding a socket).
    public bool Repeatable { get; }
    public string Description { get; }
    public PNItemPartFactoryDefinition(EveId id, Type implementation, Func<JObject, IPNItemPart> create, IEnumerable<EveId> claims = null, bool repeatable = false,
        Action<JToken, EveRegistryHub> validate = null, Action<JToken, PNContentReferenceContext> validateReferences = null, string description = "")
    {
        Id = id; ImplementationType = implementation ?? throw new ArgumentNullException(nameof(implementation));
        this.create = create ?? throw new ArgumentNullException(nameof(create));
        if (!typeof(IPNItemPart).IsAssignableFrom(implementation)) throw new ArgumentException("An item part implements IPNItemPart: " + id);
        Claims = (claims ?? Enumerable.Empty<EveId>()).Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        Repeatable = repeatable; this.validate = validate; this.validateReferences = validateReferences; Description = description ?? "";
    }
    public IPNItemPart Create(JObject data)
    {
        var part = create((JObject)(data ?? new JObject()).DeepClone());
        if (part == null || !ImplementationType.IsInstanceOfType(part)) throw new FormatException("Item part factory " + Id + " did not create a " + ImplementationType.Name + ".");
        return part;
    }
    public void ValidatePayload(JToken data, EveRegistryHub hub) => validate?.Invoke(data?.DeepClone() ?? new JObject(), hub);
    public void ValidateReferences(JToken data, PNContentReferenceContext context) => validateReferences?.Invoke(data?.DeepClone() ?? new JObject(), context);
}

// What an item or an attachment declares: a part type and its data.
public sealed class PNItemPartData
{
    private readonly JObject data;
    public EveId Part { get; }
    public JObject Data => (JObject)data.DeepClone();
    public PNItemPartData(EveId part, JObject data = null)
    {
        if (!part.IsValid) throw new ArgumentException("A part names its part type.");
        Part = part; this.data = (JObject)(data ?? new JObject()).DeepClone();
    }
}

public sealed class PNItemDefinition : EveIIdentified
{
    public EveId Id { get; }
    public int MaxStack { get; }
    public IReadOnlyList<EveId> Tags { get; }
    // A picture path inside the content pack; empty until the item has its own picture.
    public string Icon { get; }
    public IReadOnlyList<PNItemPartData> Parts { get; }
    // Localization keys follow the id, like Buffs: `<namespace>:item.<path>.name` and `.text`.
    [JsonIgnore] public string NameKey => Key(Id, "name");
    [JsonIgnore] public string TextKey => Key(Id, "text");
    public static string Key(EveId id, string field) => id.Namespace + ":item." + id.Path + "." + field;

    public PNItemDefinition(EveId id, int maxStack = 1, IEnumerable<EveId> tags = null, string icon = "", IEnumerable<PNItemPartData> parts = null)
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original item ID required.");
        if (maxStack < 1 || maxStack > PNItemLimits.MaxStack) throw new ArgumentException("Item " + id + ": maxStack is 1 to " + PNItemLimits.MaxStack + ".");
        var tagList = (tags ?? Enumerable.Empty<EveId>()).ToList();
        if (tagList.Count > PNItemLimits.MaxTags || tagList.Distinct().Count() != tagList.Count || tagList.Any(x => !x.IsValid)) throw new ArgumentException("Item " + id + ": at most " + PNItemLimits.MaxTags + " distinct tags.");
        var partList = (parts ?? Enumerable.Empty<PNItemPartData>()).ToList();
        if (partList.Count > PNItemLimits.MaxParts || partList.Any(x => x == null)) throw new ArgumentException("Item " + id + ": at most " + PNItemLimits.MaxParts + " parts.");
        if (!ValidIcon(icon ?? "")) throw new ArgumentException("Item " + id + ": icon is a relative path inside the pack.");
        Id = id; MaxStack = maxStack; Icon = icon ?? "";
        Tags = tagList.OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        Parts = partList.AsReadOnly();
    }
    private static bool ValidIcon(string icon)
        => icon.Length == 0 || icon.Length <= PNItemLimits.MaxIconLength && icon[0] != '/' && icon.IndexOf('\\') < 0 && icon.IndexOf(':') < 0 && !icon.Split('/').Any(x => x.Length == 0 || x == "." || x == "..");
}

// A mechanism's own file adding a part to items it names, by id or by tag ("every weapon has two sockets"). The item does not know; a mod can attach to base items.
public sealed class PNItemAttachmentDefinition : EveIIdentified
{
    public EveId Id { get; }
    public IReadOnlyList<EveId> Items { get; }
    public IReadOnlyList<EveId> Tags { get; }
    public PNItemPartData Part { get; }
    public PNItemAttachmentDefinition(EveId id, IEnumerable<EveId> items, IEnumerable<EveId> tags, PNItemPartData part)
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original attachment ID required.");
        Id = id; Part = part ?? throw new ArgumentNullException(nameof(part));
        Items = (items ?? Enumerable.Empty<EveId>()).Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        Tags = (tags ?? Enumerable.Empty<EveId>()).Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        if (Items.Count == 0 && Tags.Count == 0) throw new ArgumentException("Item attachment " + id + " names at least one item or tag.");
    }
}

public static class PNItemRegistries
{
    public static EveRegistry<PNItemDefinition> Items(this EveRegistryHub hub) => hub.Get<PNItemDefinition>();
    public static EveRegistry<PNItemTagDefinition> ItemTags(this EveRegistryHub hub) => hub.Get<PNItemTagDefinition>();
    public static EveRegistry<PNItemPartFactoryDefinition> ItemPartFactories(this EveRegistryHub hub) => hub.Get<PNItemPartFactoryDefinition>();
    public static EveRegistry<PNItemStateDefinition> ItemStates(this EveRegistryHub hub) => hub.Get<PNItemStateDefinition>();
    public static EveRegistry<PNItemAttachmentDefinition> ItemAttachments(this EveRegistryHub hub) => hub.Get<PNItemAttachmentDefinition>();
    // Called once by the content module, before any content registers.
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNItemTagDefinition>(); hub.NameRegistry<PNItemTagDefinition>("itemTags");
        hub.GetOrCreate<PNItemPartFactoryDefinition>(); hub.NameRegistry<PNItemPartFactoryDefinition>("itemPartFactories");
        hub.GetOrCreate<PNItemStateDefinition>(); hub.NameRegistry<PNItemStateDefinition>("itemStates");
        hub.GetOrCreate<PNItemDefinition>(); hub.NameRegistry<PNItemDefinition>("items");
        hub.GetOrCreate<PNItemAttachmentDefinition>(); hub.NameRegistry<PNItemAttachmentDefinition>("itemAttachments");
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Material, "Something recipes consume."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Block, "Placed as a ground layer."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Consumable, "Used up when used."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Furniture, "Placed as a thing in the world."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Equipment, "Worn for its effect (armor and accessories)."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Weapon, "A weapon: held in the hand, never worn."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.Accessory, "Worn in one of the accessory slots."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.ArmorHead, "Worn on the head."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.ArmorBody, "Worn on the body."));
        hub.ItemTags().Register(new PNItemTagDefinition(PNItemTagIds.ArmorLegs, "Worn on the legs."));
    }
}
