using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EveEngine;

// EN: What the game knows about items once content is sealed: the selected definition of each item with its own and attached parts, and the stack operations that need it.
// VI: Điều game biết về vật phẩm khi nội dung đã khóa: định nghĩa được chọn cùng bộ phận của nó và bộ phận gắn thêm, và các phép trên chồng cần tới định nghĩa.
public sealed class PNItemPartEntry
{
    public PNItemPartFactoryDefinition Factory { get; }
    public IPNItemPart Value { get; }
    // The item or the attachment that declared it.
    public EveId Source { get; }
    internal PNItemPartEntry(PNItemPartFactoryDefinition factory, IPNItemPart value, EveId source) { Factory = factory; Value = value; Source = source; }
}

public sealed class PNItemEntry
{
    public EveId Identity { get; }
    public PNItemDefinition Definition { get; }
    public IReadOnlyList<PNItemPartEntry> Parts { get; }
    internal PNItemEntry(EveId identity, PNItemDefinition definition, IReadOnlyList<PNItemPartEntry> parts) { Identity = identity; Definition = definition; Parts = parts; }
    public int MaxStack => Definition.MaxStack;
    public bool HasTag(EveId tag) => Definition.Tags.Contains(tag);
    // The one part that takes the action, or null.
    public PNItemPartEntry Claiming(EveId action) => Parts.FirstOrDefault(x => x.Factory.Claims.Contains(action));
    public IEnumerable<T> PartsOf<T>() where T : class, IPNItemPart => Parts.Select(x => x.Value).OfType<T>();
}

public sealed class PNItemCatalog
{
    private static readonly ConditionalWeakTable<EveRegistryHub, PNItemCatalog> catalogs = new ConditionalWeakTable<EveRegistryHub, PNItemCatalog>();
    private readonly EveRegistryHub hub;
    private readonly Dictionary<EveId, PNItemEntry> entries = new Dictionary<EveId, PNItemEntry>();

    public static PNItemCatalog Of(EveRegistryHub hub)
    {
        if (hub == null) throw new ArgumentNullException(nameof(hub));
        if (!hub.Items().IsSealed) throw new InvalidOperationException("The item catalog needs sealed content.");
        return catalogs.GetValue(hub, h => new PNItemCatalog(h));
    }

    // Building it is also the validation of the whole item content (PNContentModule.ValidateContent).
    private PNItemCatalog(EveRegistryHub hub)
    {
        this.hub = hub;
        var items = hub.Items(); var tags = hub.ItemTags(); var factories = hub.ItemPartFactories();
        var attachments = hub.ItemAttachments().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
        foreach (var attachment in attachments)
        {
            foreach (var item in attachment.Items) if (!items.TryGet(item, out _)) throw new FormatException("Item attachment " + attachment.Id + " names unknown item " + item + ".");
            foreach (var tag in attachment.Tags) if (!tags.TryGet(tag, out _)) throw new FormatException("Item attachment " + attachment.Id + " names unknown tag " + tag + ".");
            Create(attachment.Part, attachment.Id);
        }
        foreach (var id in items.Snapshot().Keys.OrderBy(x => x.ToString(), StringComparer.Ordinal))
        {
            var definition = items.GetEffective(id);
            foreach (var tag in definition.Tags) if (!tags.TryGet(tag, out _)) throw new FormatException("Item " + definition.Id + " has unknown tag " + tag + ".");
            var parts = definition.Parts.Select(x => Create(x, definition.Id)).ToList();
            foreach (var attachment in attachments)
                if (attachment.Items.Any(x => items.ResolveIdentity(x) == id) || attachment.Tags.Any(definition.Tags.Contains)) parts.Add(Create(attachment.Part, attachment.Id));
            if (parts.Count > PNItemLimits.MaxParts) throw new FormatException("Item " + id + " ends up with more than " + PNItemLimits.MaxParts + " parts.");
            var claimed = new Dictionary<EveId, PNItemPartEntry>();
            var seen = new HashSet<EveId>();
            foreach (var part in parts)
            {
                if (!seen.Add(part.Factory.Id) && !part.Factory.Repeatable) throw new FormatException("Item " + id + " gets part " + part.Factory.Id + " twice (from " + part.Source + ").");
                foreach (var action in part.Factory.Claims)
                {
                    if (claimed.TryGetValue(action, out var first)) throw new FormatException("Item " + id + ": " + first.Factory.Id + " and " + part.Factory.Id + " both take " + action + ".");
                    claimed.Add(action, part);
                }
            }
            entries.Add(id, new PNItemEntry(id, definition, parts.AsReadOnly()));
        }
    }

    private PNItemPartEntry Create(PNItemPartData data, EveId source)
    {
        if (!hub.ItemPartFactories().TryGet(data.Part, out var factory)) throw new FormatException(source + " uses unknown item part " + data.Part + ".");
        try
        {
            factory.ValidatePayload(data.Data, hub);
            return new PNItemPartEntry(factory, factory.Create(data.Data), source);
        }
        catch (Exception error) when (!(error is OutOfMemoryException)) { throw new FormatException(source + ", part " + data.Part + ": " + error.Message, error); }
    }

    public IEnumerable<PNItemEntry> All => entries.Values;
    // A public `base:` id or an original id.
    public bool TryGet(EveId id, out PNItemEntry entry) => entries.TryGetValue(hub.Items().ResolveIdentity(id), out entry);
    public PNItemEntry Get(EveId id) => TryGet(id, out var entry) ? entry : throw new KeyNotFoundException("Unknown item " + id + ".");
    public IEnumerable<PNItemEntry> WithTag(EveId tag) => entries.Values.Where(x => x.HasTag(tag));
}

// UnknownContainer: an inner container names no registered container type that lives inside an item. InvalidContents: an inner slot is beyond that type's slots, or holds an item
// the type (or its slot rule) does not take, or more than the slot takes.
public enum PNItemStatus { Ok, UnknownItem, UnknownState, InvalidState, OverStack, UnknownContainer, InvalidContents }

public static class PNItems
{
    // A new stack made by game or mod code: the item is known, the count fits and every state field is declared and in bounds.
    public static PNItemStack Create(EveRegistryHub hub, EveId item, int count = 1, PNItemState state = null, IEnumerable<PNItemContents> contents = null)
    {
        var entry = PNItemCatalog.Of(hub).Get(item);
        var stack = new PNItemStack(entry.Identity, count, state, contents);
        var status = Check(hub, stack);
        if (status != PNItemStatus.Ok) throw new ArgumentException("Cannot make " + item + " x" + count + ": " + status + ".");
        return stack;
    }

    // What the game understands of a stack that was read. A stack that is not Ok is still kept as it is; it is only not usable.
    public static PNItemStatus Check(EveRegistryHub hub, PNItemStack stack)
    {
        if (stack == null) throw new ArgumentNullException(nameof(stack));
        if (!PNItemCatalog.Of(hub).TryGet(stack.Item, out var entry)) return PNItemStatus.UnknownItem;
        foreach (var compartment in stack.State.Compartments)
        {
            if (!hub.ItemStates().TryGet(compartment, out var definition)) return PNItemStatus.UnknownState;
            foreach (var field in (Newtonsoft.Json.Linq.JObject)stack.State.ToJson()[compartment.ToString()])
            {
                var declared = definition.Field(field.Key);
                if (declared == null || !declared.Accepts(field.Value)) return PNItemStatus.InvalidState;
            }
        }
        if (stack.Count > entry.MaxStack) return PNItemStatus.OverStack;
        foreach (var inner in stack.Contents)
        {
            if (!hub.ContainerTypes().TryGet(inner.Container, out var type) || !hub.ContainerScopes().TryGet(type.Scope, out var scope) || scope.Authority != PNContainerAuthority.Inherit)
                return PNItemStatus.UnknownContainer;
            foreach (var slot in inner.Slots)
            {
                var status = Check(hub, slot.Value);
                if (status != PNItemStatus.Ok) return status;
                var held = PNItemCatalog.Of(hub).Get(slot.Value.Item);
                if (slot.Key >= type.MaxSlots || !type.Accepts(slot.Key, held) || slot.Value.Count > type.StackLimit(slot.Key, held)) return PNItemStatus.InvalidContents;
            }
        }
        return PNItemStatus.Ok;
    }

    // Moves as many of `from` onto `into` as the item's stack size allows. False when nothing can move. `rest` is null when all moved. An unknown item never merges.
    public static bool TryMerge(EveRegistryHub hub, PNItemStack into, PNItemStack from, out PNItemStack merged, out PNItemStack rest)
    {
        if (into == null) throw new ArgumentNullException(nameof(into));
        if (from == null) throw new ArgumentNullException(nameof(from));
        merged = into; rest = from;
        if (!into.CanStackWith(from) || !PNItemCatalog.Of(hub).TryGet(into.Item, out var entry)) return false;
        int moved = Math.Min(entry.MaxStack - into.Count, from.Count);
        if (moved <= 0) return false;
        merged = into.WithCount(into.Count + moved);
        rest = moved == from.Count ? null : from.WithCount(from.Count - moved);
        return true;
    }

    // Takes `take` items off a stack; `rest` is null when the whole stack is taken.
    public static void Split(PNItemStack stack, int take, out PNItemStack taken, out PNItemStack rest)
    {
        if (stack == null) throw new ArgumentNullException(nameof(stack));
        if (take < 1 || take > stack.Count) throw new ArgumentOutOfRangeException(nameof(take));
        taken = take == stack.Count ? stack : stack.WithCount(take);
        rest = take == stack.Count ? null : stack.WithCount(stack.Count - take);
    }
}
