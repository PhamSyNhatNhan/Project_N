using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Per-item state and the stack (Docs/ItemFoundationPlan.md IT1). These are saved and sent, so their shape is fixed from the start.
//     State is split into compartments, one per mechanism. The foundation stores, compares and bounds it and NEVER interprets it.
//     Parsing here is structural only: an item or a compartment this game does not know is kept exactly (a removed mod loses nothing); PNItems.Check says what is understood.
// VI: Trạng thái từng món và chồng. Nằm trong định dạng lưu và mạng nên cố định từ đầu. Nền chỉ lưu, so, chặn kích thước; không diễn giải. Mã lạ được giữ nguyên.
public enum PNItemFieldKind { Integer, Number, Flag, Text, Id }

public sealed class PNItemStateField
{
    public string Name { get; }
    public PNItemFieldKind Kind { get; }
    // Integer / Number: inclusive bounds. Text: the longest text.
    public double Min { get; }
    public double Max { get; }
    public int Length { get; }
    public const double Unbounded = 1e15;
    public PNItemStateField(string name, PNItemFieldKind kind, double min = -Unbounded, double max = Unbounded, int length = PNItemLimits.MaxTextLength)
    {
        if (!PNItemState.ValidName(name)) throw new ArgumentException("A state field name is 1 to " + PNItemLimits.MaxFieldName + " characters of a-z, 0-9 and _.");
        if (!Enum.IsDefined(typeof(PNItemFieldKind), kind)) throw new ArgumentException("Unknown state field kind.");
        if (double.IsNaN(min) || double.IsNaN(max) || min < -Unbounded || max > Unbounded || min > max) throw new ArgumentException("State field " + name + ": min and max are ordered and within " + Unbounded + ".");
        if (length < 1 || length > PNItemLimits.MaxTextLength) throw new ArgumentException("State field " + name + ": length is 1 to " + PNItemLimits.MaxTextLength + ".");
        Name = name; Kind = kind; Min = min; Max = max; Length = length;
    }
    // The most bytes this field's value can take in the canonical state text. A state text has no control character, so a character is at most 3 bytes; an id is plain ASCII.
    public int WorstValueBytes
    {
        get
        {
            switch (Kind)
            {
                case PNItemFieldKind.Integer:
                    long low = (long)Math.Ceiling(Min), high = (long)Math.Floor(Max);
                    return Math.Max(low.ToString(System.Globalization.CultureInfo.InvariantCulture).Length, high.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
                case PNItemFieldKind.Number: return 24;
                case PNItemFieldKind.Flag: return 5;
                case PNItemFieldKind.Text: return 2 + 3 * Length;
                default: return 2 + PNItemLimits.MaxTextLength;
            }
        }
    }
    public bool Accepts(JToken value)
    {
        if (value == null) return false;
        if (Kind == PNItemFieldKind.Integer && Math.Ceiling(Min) > Math.Floor(Max)) return false;
        switch (Kind)
        {
            case PNItemFieldKind.Integer: return value.Type == JTokenType.Integer && value.Value<double>() >= Min && value.Value<double>() <= Max;
            case PNItemFieldKind.Number: return (value.Type == JTokenType.Integer || value.Type == JTokenType.Float) && value.Value<double>() >= Min && value.Value<double>() <= Max;
            case PNItemFieldKind.Flag: return value.Type == JTokenType.Boolean;
            case PNItemFieldKind.Text: return value.Type == JTokenType.String && value.Value<string>().Length <= Length;
            default: return value.Type == JTokenType.String && EveId.TryParse(value.Value<string>(), out _);
        }
    }
}

// The fields one mechanism may write into a stack's compartment of this id.
public sealed class PNItemStateDefinition : EveIIdentified
{
    public EveId Id { get; }
    public IReadOnlyList<PNItemStateField> Fields { get; }
    public PNItemStateDefinition(EveId id, IEnumerable<PNItemStateField> fields)
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original item state ID required.");
        var list = (fields ?? throw new ArgumentNullException(nameof(fields))).ToList();
        if (list.Count < 1 || list.Count > PNItemLimits.MaxFields || list.Any(x => x == null) || list.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != list.Count)
            throw new ArgumentException("Item state " + id + ": 1 to " + PNItemLimits.MaxFields + " fields with distinct names.");
        Id = id; Fields = list.OrderBy(x => x.Name, StringComparer.Ordinal).ToList().AsReadOnly();
        // Every declared field at its longest must fit a stack's state on its own, or the mechanism could declare a state it can never write.
        if (WorstBytes > PNItemLimits.MaxStateBytes)
            throw new ArgumentException("Item state " + id + ": with every field at its longest it takes " + WorstBytes + " bytes, over the " + PNItemLimits.MaxStateBytes + " a stack holds. Lower text lengths or number bounds, or use fewer fields.");
    }
    // The canonical text {"<id>":{"<name>":<value>,...}} with every value at its longest.
    public int WorstBytes => 2 + Id.ToString().Length + 3 + Fields.Sum(x => 3 + x.Name.Length + x.WorstValueBytes) + (Fields.Count - 1) + 2;
    public PNItemStateField Field(string name) => Fields.FirstOrDefault(x => x.Name == name);
}

// Immutable. Kept in one canonical form (keys sorted, whole numbers written as integers), so two equal states compare equal.
public sealed class PNItemState : IEquatable<PNItemState>
{
    public static readonly PNItemState Empty = new PNItemState(new JObject());
    private readonly JObject root;
    private readonly string text;
    private PNItemState(JObject canonical) { root = canonical; text = canonical.ToString(Formatting.None); }
    public bool IsEmpty => !root.HasValues;
    public IEnumerable<EveId> Compartments => root.Properties().Select(x => EveId.Parse(x.Name));
    public int Bytes => IsEmpty ? 0 : Encoding.UTF8.GetByteCount(text);

    public static bool ValidName(string name)
        => !string.IsNullOrEmpty(name) && name.Length <= PNItemLimits.MaxFieldName && name.All(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_');

    public static PNItemState Parse(JToken token)
    {
        if (token == null || token.Type == JTokenType.Null) return Empty;
        if (!(token is JObject source)) throw new FormatException("Item state is an object.");
        var result = new JObject();
        foreach (var compartment in source.Properties().OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            if (!EveId.TryParse(compartment.Name, out var id) || id.Namespace == "base") throw new FormatException("A state compartment is named by an original id: " + compartment.Name);
            if (!(compartment.Value is JObject fields)) throw new FormatException("State compartment " + compartment.Name + " is an object.");
            if (!fields.HasValues) continue;
            if (fields.Count > PNItemLimits.MaxFields) throw new FormatException("State compartment " + compartment.Name + " holds at most " + PNItemLimits.MaxFields + " fields.");
            var values = new JObject();
            foreach (var field in fields.Properties().OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                if (!ValidName(field.Name)) throw new FormatException("Invalid state field name: " + field.Name);
                values.Add(field.Name, Canonical(field.Value, field.Name));
            }
            result.Add(compartment.Name, values);
        }
        if (!result.HasValues) return Empty;
        if (result.Count > PNItemLimits.MaxCompartments) throw new FormatException("A stack holds at most " + PNItemLimits.MaxCompartments + " state compartments.");
        var state = new PNItemState(result);
        if (state.Bytes > PNItemLimits.MaxStateBytes) throw new FormatException("Item state is at most " + PNItemLimits.MaxStateBytes + " bytes.");
        return state;
    }

    private static JValue Canonical(JToken value, string name)
    {
        switch (value.Type)
        {
            case JTokenType.Boolean: return new JValue(value.Value<bool>());
            case JTokenType.Integer: return new JValue(Whole(value, name));
            case JTokenType.Float:
                double number = value.Value<double>();
                if (double.IsNaN(number) || double.IsInfinity(number)) throw new FormatException("State field " + name + " is finite.");
                return number == Math.Floor(number) && Math.Abs(number) <= PNItemStateField.Unbounded ? new JValue((long)number) : new JValue(number);
            case JTokenType.String:
                var s = value.Value<string>();
                if (s.Length > PNItemLimits.MaxTextLength) throw new FormatException("State field " + name + " is at most " + PNItemLimits.MaxTextLength + " characters.");
                // JSON would write these as six-character escapes; refusing them keeps every character at most 3 bytes (WorstValueBytes).
                if (s.Any(c => c < ' ' || c == '\u007f' || c == '\u0085' || c == '\u2028' || c == '\u2029')) throw new FormatException("State field " + name + " has a control character.");
                return new JValue(s);
            default: throw new FormatException("State field " + name + " is a flag, a number or a text.");
        }
    }

    // A whole number that fits a long; a larger one (read as a big integer) is refused as bad data, not a cast error.
    internal static long Whole(JToken value, string name)
    {
        if (value == null || value.Type != JTokenType.Integer) throw new FormatException(name + " is a whole number.");
        try { return value.Value<long>(); }
        catch (Exception error) when (error is InvalidCastException || error is OverflowException) { throw new FormatException(name + " is too large.", error); }
    }

    public bool TryGet(EveId compartment, string field, out JToken value)
    {
        value = (root[compartment.ToString()] as JObject)?[field]?.DeepClone();
        return value != null;
    }

    // A new state with one field written, or removed when `value` is null. A mechanism removes a field that is back at its default, so such stacks merge again.
    public PNItemState With(EveId compartment, string field, JToken value)
    {
        var next = (JObject)root.DeepClone();
        var key = compartment.ToString();
        var values = next[key] as JObject;
        if (value == null) values?.Remove(field);
        else
        {
            if (values == null) next[key] = values = new JObject();
            values[field] = value.DeepClone();
        }
        return Parse(next);
    }

    public JObject ToJson() => (JObject)root.DeepClone();
    public bool Equals(PNItemState other) => other != null && string.Equals(text, other.text, StringComparison.Ordinal);
    public override bool Equals(object obj) => Equals(obj as PNItemState);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(text);
    public override string ToString() => text;
}

// What a stack holds inside itself: the slots of one container type owned by this item (a gem socket). It travels with the item as one piece.
public sealed class PNItemContents
{
    public EveId Container { get; }
    // Slot index to stack, in index order; empty slots are not written.
    public IReadOnlyList<KeyValuePair<int, PNItemStack>> Slots { get; }
    public PNItemContents(EveId container, IEnumerable<KeyValuePair<int, PNItemStack>> slots)
    {
        if (!container.IsValid || container.Namespace == "base") throw new ArgumentException("An inner container is named by an original id.");
        var list = (slots ?? throw new ArgumentNullException(nameof(slots))).OrderBy(x => x.Key).ToList();
        if (list.Any(x => x.Value == null || x.Key < 0 || x.Key >= PNItemLimits.MaxInnerSlots) || list.Select(x => x.Key).Distinct().Count() != list.Count)
            throw new ArgumentException("Inner slots are distinct, 0 to " + (PNItemLimits.MaxInnerSlots - 1) + ".");
        Container = container; Slots = list.AsReadOnly();
    }
}

// Immutable: an item id, a count, its state and what it holds. Changing a stack makes a new one.
public sealed class PNItemStack : IEquatable<PNItemStack>
{
    public EveId Item { get; }
    public int Count { get; }
    public PNItemState State { get; }
    public IReadOnlyList<PNItemContents> Contents { get; }
    // 0 for an item holding nothing; a sword with a gem is 1.
    public int Depth { get; }
    private readonly string text;

    public PNItemStack(EveId item, int count = 1, PNItemState state = null, IEnumerable<PNItemContents> contents = null)
    {
        if (!item.IsValid || item.Namespace == "base") throw new ArgumentException("A stack names an original item id.");
        if (count < 1 || count > PNItemLimits.MaxStack) throw new ArgumentException("A stack holds 1 to " + PNItemLimits.MaxStack + " items.");
        var held = (contents ?? Enumerable.Empty<PNItemContents>()).Where(x => x != null && x.Slots.Count > 0).OrderBy(x => x.Container.ToString(), StringComparer.Ordinal).ToList();
        if (held.Count > PNItemLimits.MaxInnerContainers || held.Select(x => x.Container).Distinct().Count() != held.Count)
            throw new ArgumentException("A stack holds at most " + PNItemLimits.MaxInnerContainers + " distinct inner containers.");
        if (held.Count > 0 && count != 1) throw new ArgumentException("An item holding something does not stack.");
        Item = item; Count = count; State = state ?? PNItemState.Empty; Contents = held.AsReadOnly();
        Depth = held.Count == 0 ? 0 : 1 + held.Max(x => x.Slots.Max(s => s.Value.Depth));
        if (Depth > PNItemLimits.MaxDepth) throw new ArgumentException("Items nest at most " + PNItemLimits.MaxDepth + " deep.");
        text = ToJson().ToString(Formatting.None);
        if (Encoding.UTF8.GetByteCount(text) > PNItemLimits.MaxStackBytes) throw new ArgumentException("A stack is at most " + PNItemLimits.MaxStackBytes + " bytes.");
    }

    // Whether the two may share a slot. The stack size limit is the item's (PNItems.TryMerge).
    public bool CanStackWith(PNItemStack other)
        => other != null && Item == other.Item && Contents.Count == 0 && other.Contents.Count == 0 && State.Equals(other.State);
    public PNItemStack WithCount(int count) => new PNItemStack(Item, count, State, Contents);
    public PNItemStack WithState(PNItemState state) => new PNItemStack(Item, Count, state, Contents);
    public PNItemStack WithContents(IEnumerable<PNItemContents> contents) => new PNItemStack(Item, Count, State, contents);

    public JObject ToJson()
    {
        var json = new JObject { ["item"] = Item.ToString(), ["count"] = Count };
        if (!State.IsEmpty) json["state"] = State.ToJson();
        if (Contents.Count > 0)
        {
            var contents = new JObject();
            foreach (var inner in Contents)
                contents[inner.Container.ToString()] = new JArray(inner.Slots.Select(x => new JObject { ["slot"] = x.Key, ["stack"] = x.Value.ToJson() }));
            json["contents"] = contents;
        }
        return json;
    }

    // Structural reading of a saved or received stack: strict about shape and bounds, silent about whether this game knows the item.
    public static PNItemStack Parse(JToken token) => Parse(token, 0);
    private static PNItemStack Parse(JToken token, int depth)
    {
        if (depth > PNItemLimits.MaxDepth) throw new FormatException("Items nest at most " + PNItemLimits.MaxDepth + " deep.");
        var json = Known(token, "item", "count", "state", "contents");
        if (json["item"]?.Type != JTokenType.String || !EveId.TryParse(json["item"].Value<string>(), out var item)) throw new FormatException("A stack names its item.");
        long count = PNItemState.Whole(json["count"], "A stack's count");
        if (count < 1 || count > PNItemLimits.MaxStack) throw new FormatException("A stack holds 1 to " + PNItemLimits.MaxStack + " items.");
        var held = new List<PNItemContents>();
        try
        {
            if (json["contents"] != null)
            {
                if (!(json["contents"] is JObject containers) || containers.Count > PNItemLimits.MaxInnerContainers) throw new FormatException("contents is an object of at most " + PNItemLimits.MaxInnerContainers + " containers.");
                foreach (var property in containers.Properties())
                {
                    if (!EveId.TryParse(property.Name, out var container) || !(property.Value is JArray slots) || slots.Count > PNItemLimits.MaxInnerSlots) throw new FormatException("Invalid inner container " + property.Name);
                    var list = new List<KeyValuePair<int, PNItemStack>>();
                    foreach (var entry in slots)
                    {
                        var slot = Known(entry, "slot", "stack");
                        long index = PNItemState.Whole(slot["slot"], "An inner slot index");
                        if (index < 0 || index >= PNItemLimits.MaxInnerSlots) throw new FormatException("Inner slots are 0 to " + (PNItemLimits.MaxInnerSlots - 1) + ".");
                        list.Add(new KeyValuePair<int, PNItemStack>((int)index, Parse(slot["stack"], depth + 1)));
                    }
                    held.Add(new PNItemContents(container, list));
                }
            }
            return new PNItemStack(item, (int)count, PNItemState.Parse(json["state"]), held);
        }
        catch (Exception error) when (error is ArgumentException || error is OverflowException) { throw new FormatException(error.Message, error); }
    }
    private static JObject Known(JToken token, params string[] fields)
    {
        if (!(token is JObject json)) throw new FormatException("Object required.");
        foreach (var property in json.Properties()) if (!fields.Contains(property.Name)) throw new FormatException("Unknown stack field " + property.Name);
        return json;
    }

    public bool Equals(PNItemStack other) => other != null && string.Equals(text, other.text, StringComparison.Ordinal);
    public override bool Equals(object obj) => Equals(obj as PNItemStack);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(text);
    public override string ToString() => text;
}
