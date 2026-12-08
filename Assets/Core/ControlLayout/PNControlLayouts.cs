using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Control layouts (Docs/ItemFoundationPlan.md 3.9, IT6): the controls a player has while a mechanism holds them (carrying a part, later a turret or a vehicle). A layout is registered data: when it
//     applies (a registered condition on the player's state), which of the five skill slots stay, which slots become a button that sends a sync command, and whether the bag stays. WHICH layout is shown is
//     derived from the player's state every frame; nothing "switches" it, so death, a lost state, a world change and a rejoin are right by themselves. Of several that apply, the highest priority wins
//     (then the smaller id). Movement is never taken away by a layout (a control lock does that).
// VI: Bộ điều khiển theo trạng thái: khai bằng dữ liệu (khi nào áp dụng, giữ ô nào, ô nào thành nút gửi lệnh, có giữ túi không). Bộ đang dùng được SUY RA từ trạng thái người chơi, không ai "đổi" nó.
public static class PNControlLayoutIds
{
    public static readonly EveId Holding = EveId.Parse("project_n:holding");
    // The world the player is in declares a feature ({feature}).
    public static readonly EveId WorldFeature = EveId.Parse("project_n:world_feature");
    // What the player holds gives the skill bound to a slot now ({slot}): the selected quick slot's item names a profile for that slot, and the slot is bound to it.
    public static readonly EveId HeldGrants = EveId.Parse("project_n:held_grants");
    // Every listed condition holds ({conditions: [{condition, data}]}, 1 to MaxAll).
    public static readonly EveId All = EveId.Parse("project_n:all");
}

public static class PNControlLayoutLimits
{
    public const int MaxPayloadBytes = 256, MaxPriority = 1000000, MaxKeyChars = 64, MaxAll = 4;
}

// What a condition may look at: the player's own state, as this machine knows it.
public interface IPNControlSubject
{
    // Null in a check without a live entity.
    PNStat Stat { get; }
    // Whether the player's container of this type, in the world they are in, has anything in it.
    bool Holds(EveId containerType);
    // Whether the world the player is in declares this feature.
    bool WorldHas(EveId feature);
    // Whether what the player holds gives the skill bound to this slot now.
    bool Grants(EveId slot);
}

public delegate bool PNControlTest(IPNControlSubject subject);

// A kind of condition. `compile` reads its data once and returns the test (it throws FormatException for bad data); `validate` checks what the data names, after sealing. A mod registers more.
public sealed class PNControlConditionDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Description { get; }
    private readonly Func<JObject, PNControlTest> compile;
    private readonly Action<JObject, EveRegistryHub> validate;
    public PNControlConditionDefinition(EveId id, Func<JObject, PNControlTest> compile, Action<JObject, EveRegistryHub> validate = null, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original control condition ID required.");
        Id = id; this.compile = compile ?? throw new ArgumentNullException(nameof(compile)); this.validate = validate; Description = description ?? "";
    }
    public PNControlTest Compile(JObject data) => compile((JObject)(data ?? new JObject()).DeepClone()) ?? throw new FormatException("Condition " + Id + " returned no test.");
    public void Validate(JObject data, EveRegistryHub hub) => validate?.Invoke(data ?? new JObject(), hub);
}

// A slot that, in this layout, sends a sync command (to the session) instead of casting. `Key` (optional) replaces the slot's keyboard and mouse bindings; its pad bindings (and so the touch button) stay.
public sealed class PNControlButton
{
    public EveId Slot { get; }
    public EveId Command { get; }
    private readonly JObject payload;
    public string Key { get; }
    public PNControlButton(EveId slot, EveId command, JObject payload = null, string key = null)
    {
        if (!PNSkillSlots.Player.Contains(slot)) throw new ArgumentException("A button stands on one of the five player slots, not " + slot + ".");
        if (!command.IsValid) throw new ArgumentException("A button names the command it sends.");
        if (payload != null && System.Text.Encoding.UTF8.GetByteCount(payload.ToString(Newtonsoft.Json.Formatting.None)) > PNControlLayoutLimits.MaxPayloadBytes)
            throw new ArgumentException("A button's payload is at most " + PNControlLayoutLimits.MaxPayloadBytes + " bytes.");
        if (!string.IsNullOrEmpty(key) && !IsKeyPath(key))
            throw new ArgumentException("A button key is an input binding path such as <Keyboard>/g.");
        Slot = slot; Command = command; this.payload = payload == null ? null : (JObject)payload.DeepClone(); Key = string.IsNullOrEmpty(key) ? null : key;
    }
    public static bool IsKeyPath(string key) => !string.IsNullOrEmpty(key) && key.Length <= PNControlLayoutLimits.MaxKeyChars && key.StartsWith("<", StringComparison.Ordinal);
    // A fresh copy, or null.
    public JObject Payload => payload == null ? null : (JObject)payload.DeepClone();
}

public sealed class PNControlLayoutDefinition : EveIIdentified
{
    public EveId Id { get; }
    public int Priority { get; }
    public EveId Condition { get; }
    private readonly JObject conditionData;
    // The slots that stay as they are. Every slot that is neither kept nor a button is gone while the layout applies.
    public IReadOnlyList<EveId> Keep { get; }
    public IReadOnlyList<PNControlButton> Buttons { get; }
    // Whether the bag, the quick bar, using items and opening chests stay.
    public bool Items { get; }
    // A kept slot's keyboard and mouse bindings replaced by one key while the layout applies (its pad bindings, and so the touch button, stay).
    public IReadOnlyDictionary<EveId, string> Keys { get; }
    public string Description { get; }

    public PNControlLayoutDefinition(EveId id, int priority, EveId condition, JObject conditionData, IEnumerable<EveId> keep, IEnumerable<PNControlButton> buttons, bool items = false, string description = "",
        IEnumerable<KeyValuePair<EveId, string>> keys = null)
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original control layout ID required.");
        if (priority < 0 || priority > PNControlLayoutLimits.MaxPriority) throw new ArgumentException("Control layout " + id + ": priority is 0 to " + PNControlLayoutLimits.MaxPriority + ".");
        if (!condition.IsValid) throw new ArgumentException("Control layout " + id + " names its condition.");
        var kept = (keep ?? Enumerable.Empty<EveId>()).ToList(); var own = (buttons ?? Enumerable.Empty<PNControlButton>()).ToList();
        if (kept.Distinct().Count() != kept.Count || kept.Any(x => !PNSkillSlots.Player.Contains(x))) throw new ArgumentException("Control layout " + id + ": keep lists distinct player slots.");
        if (own.Any(x => x == null) || own.Select(x => x.Slot).Distinct().Count() != own.Count || own.Any(x => kept.Contains(x.Slot))) throw new ArgumentException("Control layout " + id + ": a slot is either kept or one button.");
        Id = id; Priority = priority; Condition = condition; this.conditionData = (JObject)(conditionData ?? new JObject()).DeepClone();
        var keyed = new Dictionary<EveId, string>();
        foreach (var pair in keys ?? Enumerable.Empty<KeyValuePair<EveId, string>>())
        {
            if (!kept.Contains(pair.Key)) throw new ArgumentException("Control layout " + id + ": a key stands on a kept slot, not " + pair.Key + ".");
            if (keyed.ContainsKey(pair.Key)) throw new ArgumentException("Control layout " + id + ": one key per slot.");
            if (!PNControlButton.IsKeyPath(pair.Value)) throw new ArgumentException("Control layout " + id + ": a key is an input binding path such as <Mouse>/leftButton.");
            keyed.Add(pair.Key, pair.Value);
        }
        Keep = kept.AsReadOnly(); Buttons = own.AsReadOnly(); Items = items; Description = description ?? "";
        Keys = new System.Collections.ObjectModel.ReadOnlyDictionary<EveId, string>(keyed);
    }
    public JObject ConditionData => (JObject)conditionData.DeepClone();
    public bool Keeps(EveId slot) => Keep.Contains(slot);
    public PNControlButton ButtonFor(EveId slot) => Buttons.FirstOrDefault(x => x.Slot == slot);
    // The player slots whose skills may not be used while this layout applies.
    public IEnumerable<EveId> ClosedSlots => PNSkillSlots.Player.Where(x => !Keeps(x));
}

// The registered layouts with their tests, in the order they are asked. Built once from a sealed registry.
public sealed class PNControlLayoutSet
{
    private readonly List<(PNControlLayoutDefinition Layout, PNControlTest Test)> ordered;
    public int Count => ordered.Count;
    public PNControlLayoutSet(EveRegistryHub hub)
    {
        ordered = hub.ControlLayouts().Snapshot().Values
            .OrderByDescending(x => x.Priority).ThenBy(x => x.Id.ToString(), StringComparer.Ordinal)
            .Select(x => (x, hub.ControlConditions().Get(x.Condition).Compile(x.ConditionData))).ToList();
    }
    // The layout that applies to this state, or null for the player's own controls. A test that throws does not apply (the player keeps their controls).
    public PNControlLayoutDefinition Active(IPNControlSubject subject, Action<Exception> failed = null)
    {
        foreach (var entry in ordered)
        {
            try { if (entry.Test(subject)) return entry.Layout; }
            catch (Exception error) { failed?.Invoke(error); }
        }
        return null;
    }
}

public static class PNControlLayoutRegistries
{
    public static EveRegistry<PNControlConditionDefinition> ControlConditions(this EveRegistryHub hub) => hub.Get<PNControlConditionDefinition>();
    public static EveRegistry<PNControlLayoutDefinition> ControlLayouts(this EveRegistryHub hub) => hub.Get<PNControlLayoutDefinition>();

    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNControlConditionDefinition>(); hub.NameRegistry<PNControlConditionDefinition>("controlConditions");
        hub.GetOrCreate<PNControlLayoutDefinition>(); hub.NameRegistry<PNControlLayoutDefinition>("controlLayouts");
        hub.ControlConditions().Register(new PNControlConditionDefinition(PNControlLayoutIds.Holding,
            data => { var type = HeldType(data); return subject => subject.Holds(type); },
            (data, content) => { var type = HeldType(data); if (!content.ContainerTypes().TryGet(type, out _)) throw new FormatException("Unknown container type " + type + "."); },
            "The player's container of type `container` has something in it."));
        hub.ControlConditions().Register(new PNControlConditionDefinition(PNControlLayoutIds.WorldFeature,
            data => { var feature = OneId(data, "feature"); return subject => subject.WorldHas(feature); },
            (data, content) => { var feature = OneId(data, "feature"); if (!content.WorldFeatures().TryGet(feature, out _)) throw new FormatException("Unknown world feature " + feature + "."); },
            "The world the player is in declares `feature`."));
        hub.ControlConditions().Register(new PNControlConditionDefinition(PNControlLayoutIds.HeldGrants,
            data => { var slot = OneId(data, "slot"); if (!PNSkillSlots.Player.Contains(slot)) throw new FormatException("held_grants names one of the five player slots."); return subject => subject.Grants(slot); },
            null, "What the player holds gives the skill bound to `slot` now."));
        hub.ControlConditions().Register(new PNControlConditionDefinition(PNControlLayoutIds.All,
            data =>
            {
                var tests = Parts(data, hub).Select(x => x.Definition.Compile(x.Data)).ToArray();
                return subject => { foreach (var test in tests) if (!test(subject)) return false; return true; };
            },
            (data, content) => { foreach (var part in Parts(data, content)) part.Definition.Validate(part.Data, content); },
            "Every condition in `conditions` holds."));
    }
    private static EveId OneId(JObject data, string name)
    {
        if (data.Properties().Any(x => x.Name != name) || data[name]?.Type != JTokenType.String) throw new FormatException("The condition takes {" + name + "}.");
        return EveId.Parse((string)data[name]);
    }
    private static List<(PNControlConditionDefinition Definition, JObject Data)> Parts(JObject data, EveRegistryHub hub)
    {
        if (data.Properties().Any(x => x.Name != "conditions") || !(data["conditions"] is JArray list) || list.Count < 1 || list.Count > PNControlLayoutLimits.MaxAll)
            throw new FormatException("The all condition takes {conditions: [1 to " + PNControlLayoutLimits.MaxAll + " {condition, data}]}.");
        var parts = new List<(PNControlConditionDefinition, JObject)>();
        foreach (var token in list)
        {
            if (!(token is JObject entry) || entry.Properties().Any(x => x.Name != "condition" && x.Name != "data") || entry["condition"]?.Type != JTokenType.String) throw new FormatException("A condition of all is {condition, data}.");
            var id = EveId.Parse((string)entry["condition"]);
            if (id == PNControlLayoutIds.All) throw new FormatException("all does not nest.");
            if (!hub.ControlConditions().TryGet(id, out var found)) throw new FormatException("Unknown control condition " + id + ".");
            var inner = entry["data"] == null ? new JObject() : entry["data"] as JObject ?? throw new FormatException("A condition's data is an object.");
            parts.Add((found, inner));
        }
        return parts;
    }
    private static EveId HeldType(JObject data)
    {
        if (data.Properties().Any(x => x.Name != "container") || data["container"]?.Type != JTokenType.String) throw new FormatException("The holding condition takes {container}.");
        return EveId.Parse((string)data["container"]);
    }

    // After sealing: every layout names a registered condition with data it accepts. Command ids are checked by the game, which registers the commands.
    public static void Validate(EveRegistryHub hub)
    {
        foreach (var layout in hub.ControlLayouts().Snapshot().Values)
        {
            if (!hub.ControlConditions().TryGet(layout.Condition, out var condition)) throw new FormatException("Control layout " + layout.Id + " names unknown condition " + layout.Condition + ".");
            try { condition.Compile(layout.ConditionData); condition.Validate(layout.ConditionData, hub); }
            catch (FormatException error) { throw new FormatException("Control layout " + layout.Id + ": " + error.Message, error); }
        }
    }
}
