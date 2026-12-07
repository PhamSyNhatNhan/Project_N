using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Container definitions (Docs/ItemFoundationPlan.md IT2, section 3.4). A container is an ordered row of slots. Its TYPE (data) says how many slots, which items fit, how it is shown,
//     how long it lives and who may see it; its SCOPE (code) says what owns it, which machine decides about it and where it is kept. Scopes are open: a mod registers more.
// VI: Định nghĩa nơi chứa. LOẠI (dữ liệu): số ô, lọc, cách hiện, vòng đời, ai thấy. PHẠM VI (mã): chủ, máy quyết định, nơi lưu. Mod đăng ký thêm phạm vi.
public static class PNContainerLimits
{
    public const int MaxSlots = 1000, MaxQuickSlots = 20, MaxSlotRules = 16, MaxOwnerChars = 128, MaxFilterIds = 32;
    // What a store keeps of handoffs: items in flight, and ids already received (so a retried handoff is not taken twice).
    public const int MaxOutbox = 256, MaxReceivedIds = 512, MaxHandoffIdChars = 64;
}

// Which machine decides about a container of this scope.
public enum PNContainerAuthority
{
    // The machine of the person it belongs to (a profile storage): it never goes through the world host.
    Local,
    // The host of the world it lives in (a chest, a player's bag in a world, a run bag).
    Host,
    // The owner's machine outside a world, the world host while the owner is inside one (a bag that follows a character between worlds).
    Carried,
    // The container lives inside an item: whoever decides about the item decides about it.
    Inherit,
}

public enum PNContainerView { Grid, Grouped }
public enum PNContainerLifetime { Forever, Scope }
public enum PNContainerExpiry { Discard, Move, Drop }
public enum PNContainerVisibility { Owner, Everyone, Openers }

public static class PNContainerScopeIds
{
    public static readonly EveId Profile = EveId.Parse("project_n:scope_profile");
    public static readonly EveId Player = EveId.Parse("project_n:scope_player");
    public static readonly EveId Character = EveId.Parse("project_n:scope_character");
    public static readonly EveId Entity = EveId.Parse("project_n:scope_entity");
    public static readonly EveId Item = EveId.Parse("project_n:scope_item");
    public static readonly EveId Placed = EveId.Parse("project_n:scope_placed");
    public static readonly EveId World = EveId.Parse("project_n:scope_world");
    public static readonly EveId Run = EveId.Parse("project_n:scope_run");
}

// What owns a container. The storage of a scope is the game service that keeps it (none, profile file, run save, world save, character file): registered at run time by that service.
public sealed class PNContainerScopeDefinition : EveIIdentified
{
    public EveId Id { get; }
    public PNContainerAuthority Authority { get; }
    // False when nothing keeps containers of this scope beyond the scope itself (an entity's).
    public bool Persistent { get; }
    public string Description { get; }
    public PNContainerScopeDefinition(EveId id, PNContainerAuthority authority, bool persistent, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original container scope ID required.");
        if (!Enum.IsDefined(typeof(PNContainerAuthority), authority)) throw new ArgumentException("Unknown container authority.");
        Id = id; Authority = authority; Persistent = persistent; Description = description ?? "";
    }
}

// Which items may go somewhere. An empty list does not restrict; a non-empty one lets in items matching ANY of its entries. All three lists must pass.
public sealed class PNItemFilter
{
    public static readonly PNItemFilter Any = new PNItemFilter(null, null, null);
    public IReadOnlyList<EveId> Items { get; }
    public IReadOnlyList<EveId> Tags { get; }
    public IReadOnlyList<EveId> Parts { get; }
    public bool IsAny => Items.Count == 0 && Tags.Count == 0 && Parts.Count == 0;
    public PNItemFilter(IEnumerable<EveId> items, IEnumerable<EveId> tags, IEnumerable<EveId> parts)
    {
        Items = Sorted(items, "items"); Tags = Sorted(tags, "tags"); Parts = Sorted(parts, "parts");
    }
    private static IReadOnlyList<EveId> Sorted(IEnumerable<EveId> ids, string what)
    {
        var list = (ids ?? Enumerable.Empty<EveId>()).ToList();
        if (list.Count > PNContainerLimits.MaxFilterIds || list.Any(x => !x.IsValid) || list.Distinct().Count() != list.Count) throw new ArgumentException("A filter lists at most " + PNContainerLimits.MaxFilterIds + " distinct " + what + ".");
        return list.OrderBy(x => x.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
    }
    public bool Accepts(PNItemEntry entry)
    {
        if (entry == null) return false;
        if (Items.Count > 0 && !Items.Contains(entry.Identity)) return false;
        if (Tags.Count > 0 && !Tags.Any(entry.HasTag)) return false;
        if (Parts.Count > 0 && !entry.Parts.Any(p => Parts.Contains(p.Factory.Id))) return false;
        return true;
    }
    public JObject ToJson()
    {
        var json = new JObject();
        if (Items.Count > 0) json["items"] = new JArray(Items.Select(x => x.ToString()));
        if (Tags.Count > 0) json["tags"] = new JArray(Tags.Select(x => x.ToString()));
        if (Parts.Count > 0) json["parts"] = new JArray(Parts.Select(x => x.ToString()));
        return json;
    }
}

// A filter on a range of slots (equipment slots, a socket that takes gems only), with an optional smaller stack size.
public sealed class PNContainerSlotRule
{
    public int From { get; }
    public int To { get; }
    public PNItemFilter Filter { get; }
    // 0 = the item's own stack size.
    public int MaxStack { get; }
    public PNContainerSlotRule(int from, int to, PNItemFilter filter, int maxStack = 0)
    {
        if (from < 0 || to < from || to >= PNContainerLimits.MaxSlots) throw new ArgumentException("A slot rule covers slots from <= to, inside the largest container.");
        if (maxStack < 0 || maxStack > PNItemLimits.MaxStack) throw new ArgumentException("A slot rule's maxStack is 0 (the item's) to " + PNItemLimits.MaxStack + ".");
        From = from; To = to; Filter = filter ?? PNItemFilter.Any; MaxStack = maxStack;
    }
}

public sealed class PNContainerTypeDefinition : EveIIdentified
{
    public EveId Id { get; }
    public EveId Scope { get; }
    // Slots a new container starts with, and the most it may grow to (a storage that expands). The slot count of a live container is kept with it.
    public int Slots { get; }
    public int MaxSlots { get; }
    // The first QuickSlots slots are the quick bar (a bag carried by a player). 0 = none.
    public int QuickSlots { get; }
    public PNContainerView View { get; }
    public PNContainerLifetime Lifetime { get; }
    public PNContainerExpiry OnExpire { get; }
    // OnExpire Move: the container type the leftovers go to (of the same owner where that makes sense; the game decides the owner).
    public EveId? MoveTo { get; }
    public PNContainerVisibility Visibility { get; }
    public PNItemFilter Filter { get; }
    public IReadOnlyList<PNContainerSlotRule> SlotRules { get; }
    public string Description { get; }

    public PNContainerTypeDefinition(EveId id, EveId scope, int slots, int maxSlots = 0, int quickSlots = 0, PNContainerView view = PNContainerView.Grid,
        PNContainerLifetime lifetime = PNContainerLifetime.Forever, PNContainerExpiry onExpire = PNContainerExpiry.Discard, EveId? moveTo = null,
        PNContainerVisibility visibility = PNContainerVisibility.Owner, PNItemFilter filter = null, IEnumerable<PNContainerSlotRule> slotRules = null, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original container type ID required.");
        if (!scope.IsValid) throw new ArgumentException("Container type " + id + " names its scope.");
        if (maxSlots == 0) maxSlots = slots;
        if (slots < 1 || maxSlots < slots || maxSlots > PNContainerLimits.MaxSlots) throw new ArgumentException("Container type " + id + ": 1 <= slots <= maxSlots <= " + PNContainerLimits.MaxSlots + ".");
        if (quickSlots < 0 || quickSlots > PNContainerLimits.MaxQuickSlots || quickSlots > slots) throw new ArgumentException("Container type " + id + ": quickSlots is 0 to " + PNContainerLimits.MaxQuickSlots + " and within the slots.");
        if (!Enum.IsDefined(typeof(PNContainerView), view) || !Enum.IsDefined(typeof(PNContainerLifetime), lifetime) || !Enum.IsDefined(typeof(PNContainerExpiry), onExpire) || !Enum.IsDefined(typeof(PNContainerVisibility), visibility))
            throw new ArgumentException("Container type " + id + ": unknown view, lifetime, expiry or visibility.");
        if (lifetime == PNContainerLifetime.Forever && onExpire != PNContainerExpiry.Discard) throw new ArgumentException("Container type " + id + ": onExpire is for a container that ends with its scope.");
        if ((onExpire == PNContainerExpiry.Move) != moveTo.HasValue) throw new ArgumentException("Container type " + id + ": moveTo is given exactly when onExpire is move.");
        if (moveTo.HasValue && moveTo.Value == id) throw new ArgumentException("Container type " + id + " cannot move its leftovers into itself.");
        var rules = (slotRules ?? Enumerable.Empty<PNContainerSlotRule>()).ToList();
        if (rules.Count > PNContainerLimits.MaxSlotRules || rules.Any(x => x == null || x.To >= maxSlots)) throw new ArgumentException("Container type " + id + ": at most " + PNContainerLimits.MaxSlotRules + " slot rules, inside maxSlots.");
        for (int i = 0; i < rules.Count; i++) for (int j = i + 1; j < rules.Count; j++)
            if (rules[i].From <= rules[j].To && rules[j].From <= rules[i].To) throw new ArgumentException("Container type " + id + ": slot rules overlap.");
        Id = id; Scope = scope; Slots = slots; MaxSlots = maxSlots; QuickSlots = quickSlots; View = view; Lifetime = lifetime; OnExpire = onExpire; MoveTo = moveTo;
        Visibility = visibility; Filter = filter ?? PNItemFilter.Any; SlotRules = rules.OrderBy(x => x.From).ToList().AsReadOnly(); Description = description ?? "";
    }

    public PNContainerSlotRule RuleFor(int slot) => SlotRules.FirstOrDefault(x => slot >= x.From && slot <= x.To);
    // Whether an item may be put into this slot, and how many of it fit in one slot there.
    public bool Accepts(int slot, PNItemEntry entry) => entry != null && Filter.Accepts(entry) && (RuleFor(slot)?.Filter.Accepts(entry) ?? true);
    public int StackLimit(int slot, PNItemEntry entry)
    {
        var rule = RuleFor(slot);
        return rule == null || rule.MaxStack == 0 ? entry.MaxStack : Math.Min(rule.MaxStack, entry.MaxStack);
    }
}

public static class PNContainerRegistries
{
    public static EveRegistry<PNContainerScopeDefinition> ContainerScopes(this EveRegistryHub hub) => hub.Get<PNContainerScopeDefinition>();
    public static EveRegistry<PNContainerTypeDefinition> ContainerTypes(this EveRegistryHub hub) => hub.Get<PNContainerTypeDefinition>();
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNContainerScopeDefinition>(); hub.NameRegistry<PNContainerScopeDefinition>("containerScopes");
        hub.GetOrCreate<PNContainerTypeDefinition>(); hub.NameRegistry<PNContainerTypeDefinition>("containerTypes");
        var scopes = hub.ContainerScopes();
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Profile, PNContainerAuthority.Local, true, "The person's own storage, kept in a file on their machine."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Player, PNContainerAuthority.Host, true, "A player inside one world, kept with that world."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Character, PNContainerAuthority.Carried, true, "Follows a character between worlds, kept in the character's file."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Entity, PNContainerAuthority.Host, false, "One entity; gone with it."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Item, PNContainerAuthority.Inherit, true, "Inside an item (a socket); travels with the item."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Placed, PNContainerAuthority.Host, true, "A placed thing (a chest), kept with its world."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.World, PNContainerAuthority.Host, true, "A world as a whole, kept with it."));
        scopes.Register(new PNContainerScopeDefinition(PNContainerScopeIds.Run, PNContainerAuthority.Host, true, "One roguelite run, kept in the run save."));
    }

    // After sealing: every type names a registered scope, a moveTo type and registered filter ids.
    public static void Validate(EveRegistryHub hub)
    {
        var types = hub.ContainerTypes();
        foreach (var type in types.Snapshot().Values)
        {
            if (!hub.ContainerScopes().TryGet(type.Scope, out var scope)) throw new FormatException("Container type " + type.Id + " names unknown scope " + type.Scope + ".");
            if (type.MoveTo.HasValue && !types.TryGet(type.MoveTo.Value, out _)) throw new FormatException("Container type " + type.Id + " moves its leftovers into unknown type " + type.MoveTo + ".");
            if (scope.Authority == PNContainerAuthority.Inherit && type.MaxSlots > PNItemLimits.MaxInnerSlots) throw new FormatException("Container type " + type.Id + " lives inside an item: at most " + PNItemLimits.MaxInnerSlots + " slots.");
            foreach (var filter in new[] { type.Filter }.Concat(type.SlotRules.Select(x => x.Filter)))
            {
                foreach (var item in filter.Items) if (!hub.Items().TryGet(item, out _)) throw new FormatException("Container type " + type.Id + " filters on unknown item " + item + ".");
                foreach (var tag in filter.Tags) if (!hub.ItemTags().TryGet(tag, out _)) throw new FormatException("Container type " + type.Id + " filters on unknown tag " + tag + ".");
                foreach (var part in filter.Parts) if (!hub.ItemPartFactories().TryGet(part, out _)) throw new FormatException("Container type " + type.Id + " filters on unknown part " + part + ".");
            }
        }
    }
}

// Which container: its type and its owner within the type's scope (a player id, "placed_12@<world>", a run id). Equal keys are the same container.
public readonly struct PNContainerKey : IEquatable<PNContainerKey>
{
    public EveId Type { get; }
    public string Owner { get; }
    public PNContainerKey(EveId type, string owner)
    {
        if (!type.IsValid || type.Namespace == "base") throw new ArgumentException("A container key names an original container type.");
        if (!ValidOwner(owner)) throw new ArgumentException("A container owner is 1 to " + PNContainerLimits.MaxOwnerChars + " characters of a-z, 0-9 and _ . : / @ -.");
        Type = type; Owner = owner;
    }
    public static bool ValidOwner(string owner)
        => !string.IsNullOrEmpty(owner) && owner.Length <= PNContainerLimits.MaxOwnerChars && owner.All(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '.' || c == ':' || c == '/' || c == '@' || c == '-');
    public bool IsValid => Owner != null;
    public JObject ToJson() => new JObject { ["type"] = Type.ToString(), ["owner"] = Owner };
    public static PNContainerKey Parse(JToken token)
    {
        if (!(token is JObject json) || json.Count != 2 || json["type"]?.Type != JTokenType.String || json["owner"]?.Type != JTokenType.String || !EveId.TryParse((string)json["type"], out var type))
            throw new FormatException("A container key is { type, owner }.");
        try { return new PNContainerKey(type, (string)json["owner"]); }
        catch (ArgumentException error) { throw new FormatException(error.Message, error); }
    }
    public bool Equals(PNContainerKey other) => Type == other.Type && string.Equals(Owner, other.Owner, StringComparison.Ordinal);
    public override bool Equals(object obj) => obj is PNContainerKey other && Equals(other);
    public override int GetHashCode() => Type.GetHashCode() * 397 ^ (Owner == null ? 0 : StringComparer.Ordinal.GetHashCode(Owner));
    public override string ToString() => Type + "|" + Owner;
    public static bool operator ==(PNContainerKey a, PNContainerKey b) => a.Equals(b);
    public static bool operator !=(PNContainerKey a, PNContainerKey b) => !a.Equals(b);
}
