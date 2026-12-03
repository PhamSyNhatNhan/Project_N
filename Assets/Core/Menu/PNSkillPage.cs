using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: `data.skillPage` of a playable character (Docs/CharacterScreenPlan.md C2): what the character screen's Skills tab shows.
//     {
//       "keywords": [ { "id", "name", "text", "state"? } ],             character-only keywords; `state` = a State Ability, so the keyword names a state form
//       "values":   { "<name>": { "skill"|"ability"|"profile"|"buff": id, "path"|"field": ..., "scale"?, "unit"?, "count"?, "sum"?, "damage"?, "statFrom"? } },
//       "slots":    [ { "slot": "<slot binding id>" | "playstyle", "forms": [ { "name", "state"?, "input"?: [...], "parts": [ { "label"?, "text" } ] } ] } ]
//     }
//     Every number of the page is read from registered content through `values` (never written by hand); texts are localization keys whose strings use
//     {num:x} {dmg:x} {dmgn:x} {kw:id} (PNSkillPageText). Everything named is checked when content loads (Validate). Presentation only: no gameplay state.
// VI: Trang skill của nhân vật: từ khóa riêng, tham chiếu số vào dữ liệu đã đăng ký, các ô và dạng. Kiểm toàn bộ lúc nạp nội dung.
public enum PNSkillPageSource { Skill, Ability, Profile, Buff }

public sealed class PNSkillPageKeyword
{
    public EveId Id { get; }
    public string NameKey { get; }
    public string TextKey { get; }
    // A State Ability of the character (default = none): the keyword then names a state, and a form may use it as its `state`.
    public EveId State { get; }
    internal PNSkillPageKeyword(EveId id, string nameKey, string textKey, EveId state) { Id = id; NameKey = nameKey; TextKey = textKey; State = state; }
}

public sealed class PNSkillPageValue
{
    public static readonly IReadOnlyList<string> Units = Array.AsReadOnly(new[] { "", "m", "s", "%", "°" });
    public string Name { get; }
    public PNSkillPageSource Source { get; }
    public EveId Target { get; }
    // Skill / profile / buff: a JSON path into the registered data. Ability: the field of the Ability (cooldown, maximum, duration...).
    public string Path { get; }
    public double Scale { get; }
    public string Unit { get; }
    // Count: the number of items of the array at Path. Sum: the sum of this sub-path over the items of that array.
    public bool Count { get; }
    public string Sum { get; }
    // A damage value: {dmg}/{dmgn} may use it; it must find exactly one damage type in the tags around it.
    public bool Damage { get; }
    // A bonus number that adds to another damage value: it takes that value's stat and damage type (`perFang` -> the Fangs blast).
    public string StatFrom { get; }
    internal PNSkillPageValue(string name, PNSkillPageSource source, EveId target, string path, double scale, string unit, bool count, string sum, bool damage, string statFrom)
    { Name = name; Source = source; Target = target; Path = path; Scale = scale; Unit = unit; Count = count; Sum = sum; Damage = damage; StatFrom = statFrom; }
}

public sealed class PNSkillPagePart
{
    public string LabelKey { get; }   // "" = no label
    public string TextKey { get; }
    internal PNSkillPagePart(string label, string text) { LabelKey = label; TextKey = text; }
}

public sealed class PNSkillPageForm
{
    public static readonly IReadOnlyList<string> Inputs = Array.AsReadOnly(new[] { "tap", "hold", "tap_attack", "hold_attack" });
    public string NameKey { get; }
    public EveId State { get; }        // a page keyword with a State Ability; default = always
    public IReadOnlyList<string> Input { get; }
    public IReadOnlyList<PNSkillPagePart> Parts { get; }
    internal PNSkillPageForm(string name, EveId state, string[] input, PNSkillPagePart[] parts) { NameKey = name; State = state; Input = Array.AsReadOnly(input); Parts = Array.AsReadOnly(parts); }
}

public sealed class PNSkillPageSlot
{
    public const string Playstyle = "playstyle";
    // A player slot binding ID (PNSkillSlots.Player) or "playstyle" for the P icon.
    public string Slot { get; }
    public IReadOnlyList<PNSkillPageForm> Forms { get; }
    internal PNSkillPageSlot(string slot, PNSkillPageForm[] forms) { Slot = slot; Forms = Array.AsReadOnly(forms); }
}

// The resolved number of a value: what the text shows, and for damage its type, elements, stat and kind tags.
public sealed class PNSkillPageNumber
{
    public double Value { get; }
    public string Unit { get; }
    public EveId DamageType { get; }               // default when not a damage value
    public IReadOnlyList<EveId> Elements { get; }
    public EveId Stat { get; }                     // the stat the amount is a percent of; default = a plain amount
    public IReadOnlyList<EveId> Tags { get; }      // identities of the tags around the value (kinds come from these)
    // A value read from a stat modifier's `value` ({statId, value, group}): the stat it changes and its group (the tier the screen names; -1 = not a modifier).
    public EveId ModifierStat { get; }
    public int Group { get; }
    // The modifier's calculation identity (Scale when the modifier names none) and, for group 0, whether it adds before the tiers multiply.
    public EveId Calculation { get; }
    public bool Before { get; }
    internal PNSkillPageNumber(double value, string unit, EveId type, EveId[] elements, EveId stat, EveId[] tags, EveId modifierStat = default, int group = -1,
        EveId calculation = default, bool before = false)
    { Value = value; Unit = unit; DamageType = type; Elements = Array.AsReadOnly(elements); Stat = stat; Tags = Array.AsReadOnly(tags); ModifierStat = modifierStat; Group = group;
      Calculation = calculation; Before = before; }
    // Metres and seconds take a space ("1.5 m", "25 s"); percent and degrees do not ("20%", "270°"): Docs/SkillDescriptionWriting.md.
    public string Format() => Format(Value) + (Unit == "m" || Unit == "s" ? " " + Unit : Unit);
    public static string Format(double value)
    {
        double rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

public sealed class PNSkillPage
{
    public const int MaxKeywords = 64, MaxValues = 256, MaxForms = 8, MaxParts = 16;
    public IReadOnlyList<PNSkillPageKeyword> Keywords { get; }
    public IReadOnlyDictionary<string, PNSkillPageValue> Values { get; }
    public IReadOnlyList<PNSkillPageSlot> Slots { get; }

    private PNSkillPage(PNSkillPageKeyword[] keywords, Dictionary<string, PNSkillPageValue> values, PNSkillPageSlot[] slots)
    { Keywords = Array.AsReadOnly(keywords); Values = values; Slots = Array.AsReadOnly(slots); }

    public PNSkillPageSlot Slot(string slot) => Slots.FirstOrDefault(s => s.Slot == slot);
    public PNSkillPageKeyword Keyword(EveId id) => Keywords.FirstOrDefault(k => k.Id == id);

    // `data` is the character's game-owned data; null when it has no `skillPage` block.
    public static PNSkillPage Parse(object data)
    {
        if (data == null || data is JToken empty && empty.Type == JTokenType.Null) return null;
        if (!(data is JObject root)) throw new FormatException("Project_N character data must be an object.");
        var token = root["skillPage"];
        if (token == null) return null;
        var page = Obj(token, "skillPage");
        Fields(page, "skillPage", "keywords", "values", "slots");

        var keywords = new List<PNSkillPageKeyword>();
        foreach (var item in Arr(page["keywords"] ?? new JArray(), "skillPage.keywords", MaxKeywords))
        {
            var k = Obj(item, "keyword"); Fields(k, "keyword", "id", "name", "text", "state");
            var id = Id(k, "id", "keyword");
            if (keywords.Any(x => x.Id == id)) throw new FormatException("skillPage keyword " + id + " is declared twice.");
            keywords.Add(new PNSkillPageKeyword(id, Key(k, "name", "keyword " + id), Key(k, "text", "keyword " + id), k["state"] == null ? default : Id(k, "state", "keyword " + id)));
        }

        var values = ParseValues(page["values"] == null ? new JObject() : Obj(page["values"], "skillPage.values"), "skillPage", true);

        var slots = new List<PNSkillPageSlot>();
        foreach (var item in Arr(page["slots"] ?? throw new FormatException("skillPage needs slots."), "skillPage.slots", PNSkillSlots.Player.Count + 1))
        {
            var s = Obj(item, "slot"); Fields(s, "slot", "slot", "forms");
            string slot = Str(s, "slot", "slot");
            if (slot != PNSkillPageSlot.Playstyle && !PNSkillSlots.Player.Contains(EveId.Parse(slot)))
                throw new FormatException("skillPage slot " + slot + " is not a player slot binding or 'playstyle'.");
            if (slot != PNSkillPageSlot.Playstyle) slot = EveId.Parse(slot).ToString();
            if (slots.Any(x => x.Slot == slot)) throw new FormatException("skillPage slot " + slot + " is listed twice.");
            var forms = new List<PNSkillPageForm>();
            foreach (var formToken in Arr(s["forms"] ?? throw new FormatException("skillPage slot " + slot + " needs forms."), "slot " + slot, MaxForms))
            {
                var f = Obj(formToken, "form"); Fields(f, "form", "name", "state", "input", "parts");
                var input = Arr(f["input"] ?? new JArray(), "form input", PNSkillPageForm.Inputs.Count).Select(x => x.Type == JTokenType.String ? (string)x : throw new FormatException("form input must be strings.")).ToArray();
                foreach (var i in input) if (!PNSkillPageForm.Inputs.Contains(i)) throw new FormatException("form input '" + i + "' is not one of " + string.Join(", ", PNSkillPageForm.Inputs) + ".");
                if (input.Distinct().Count() != input.Length) throw new FormatException("form input repeats a value.");
                var parts = new List<PNSkillPagePart>();
                foreach (var partToken in Arr(f["parts"] ?? throw new FormatException("form needs parts."), "form parts", MaxParts))
                {
                    var p = Obj(partToken, "part"); Fields(p, "part", "label", "text");
                    parts.Add(new PNSkillPagePart(p["label"] == null ? "" : Key(p, "label", "part"), Key(p, "text", "part")));
                }
                forms.Add(new PNSkillPageForm(Key(f, "name", "form"), f["state"] == null ? default : Id(f, "state", "form"), input, parts.ToArray()));
            }
            slots.Add(new PNSkillPageSlot(slot, forms.ToArray()));
        }
        return new PNSkillPage(keywords.ToArray(), values, slots.ToArray());
    }

    // A `values` object (Docs/CharacterScreenPlan.md C2): the skill page's, or a display definition's (Docs/SkillGlossaryPlan.md G1, no ability values: no character).
    public static Dictionary<string, PNSkillPageValue> ParseValues(JObject valueObject, string owner, bool allowAbility)
    {
        var values = new Dictionary<string, PNSkillPageValue>(StringComparer.Ordinal);
        if (valueObject.Count > MaxValues) throw new FormatException(owner + " has more than " + MaxValues + " values.");
        foreach (var property in valueObject.Properties())
        {
            string name = property.Name;
            if (!ValidName(name)) throw new FormatException(owner + " value name '" + name + "' allows a-z, 0-9 and _ (1..32).");
            var v = Obj(property.Value, "value " + name);
            Fields(v, "value " + name, "skill", "ability", "profile", "buff", "path", "field", "scale", "unit", "count", "sum", "damage", "statFrom");
            var sources = new[] { ("skill", PNSkillPageSource.Skill), ("ability", PNSkillPageSource.Ability), ("profile", PNSkillPageSource.Profile), ("buff", PNSkillPageSource.Buff) }
                .Where(s => v[s.Item1] != null).ToArray();
            if (sources.Length != 1) throw new FormatException(owner + " value " + name + " needs exactly one of skill, ability, profile, buff.");
            var source = sources[0].Item2;
            if (source == PNSkillPageSource.Ability && !allowAbility) throw new FormatException(owner + " value " + name + ": an ability value needs a character (only a character's skill page may use one).");
            var target = Id(v, sources[0].Item1, "value " + name);
            string path;
            if (source == PNSkillPageSource.Ability)
            {
                if (v["path"] != null) throw new FormatException(owner + " value " + name + ": an ability value names a `field`, not a `path`.");
                path = Str(v, "field", "value " + name);
            }
            else
            {
                if (v["field"] != null) throw new FormatException(owner + " value " + name + ": `field` is only for ability values.");
                path = Str(v, "path", "value " + name);
            }
            double scale = v["scale"] == null ? 1d : Num(v, "scale", "value " + name);
            if (!(scale > 0d) || double.IsInfinity(scale)) throw new FormatException(owner + " value " + name + ": scale must be a positive finite number.");
            string unit = v["unit"] == null ? "" : Str(v, "unit", "value " + name, allowEmpty: true);
            if (!PNSkillPageValue.Units.Contains(unit)) throw new FormatException(owner + " value " + name + ": unit must be one of '', m, s, %, °.");
            bool count = Bool(v, "count"), damage = Bool(v, "damage");
            string sum = v["sum"] == null ? "" : Str(v, "sum", "value " + name);
            if (count && sum.Length > 0) throw new FormatException(owner + " value " + name + ": count and sum exclude each other.");
            if ((count || sum.Length > 0) && source == PNSkillPageSource.Ability) throw new FormatException(owner + " value " + name + ": count and sum need a path.");
            string statFrom = v["statFrom"] == null ? "" : Str(v, "statFrom", "value " + name);
            if (statFrom.Length > 0 && damage) throw new FormatException(owner + " value " + name + ": a statFrom value takes its damage from that value; drop `damage`.");
            values.Add(name, new PNSkillPageValue(name, source, target, path, scale, unit, count, sum, damage, statFrom));
        }
        foreach (var value in values.Values.Where(x => x.StatFrom.Length > 0))
            if (!values.TryGetValue(value.StatFrom, out var from) || !from.Damage) throw new FormatException(owner + " value " + value.Name + ": statFrom must name a damage value of the same values.");

        return values;
    }

    // Load-time references (PNContentModule.ValidateContent): keywords, states, slots and every value resolve against the sealed hub.
    public void Validate(EveRegistryHub hub, EveCharacterDefinition character)
    {
        string who = "Character " + character.Id + " skillPage";
        var shared = hub.Keywords();
        foreach (var keyword in Keywords)
        {
            if (shared.TryGet(keyword.Id, out _)) throw new FormatException(who + ": keyword " + keyword.Id + " is already a shared keyword.");
            if (!keyword.State.IsValid) continue;
            if (!Ability(hub, character, keyword.State, out var ability)) throw new FormatException(who + ": keyword " + keyword.Id + " state " + keyword.State + " is not an Ability of the character.");
            if (!string.Equals((string)ability["kind"], "State", StringComparison.Ordinal))
                throw new FormatException(who + ": keyword " + keyword.Id + " state " + keyword.State + " is not a State Ability.");
        }
        foreach (var slot in Slots)
            foreach (var form in slot.Forms)
                if (form.State.IsValid && Keyword(form.State)?.State.IsValid != true)
                    throw new FormatException(who + ": form state " + form.State + " must be a page keyword with a state.");
        foreach (var value in Values.Values)
        {
            try { Resolve(hub, character, value.Name); }
            catch (Exception e) when (!(e is FormatException)) { throw new FormatException(who + ": value " + value.Name + ": " + e.Message, e); }
            catch (FormatException e) { throw new FormatException(who + ": value " + value.Name + ": " + e.Message, e); }
        }
    }

    // The number of a value, read from the registered content now (so an edited payload changes the text).
    public PNSkillPageNumber Resolve(EveRegistryHub hub, EveCharacterDefinition character, string name) => Resolve(hub, character, Values, name);

    // The same for any set of values; `character` may be null when the values hold no ability value.
    public static PNSkillPageNumber Resolve(EveRegistryHub hub, EveCharacterDefinition character, IReadOnlyDictionary<string, PNSkillPageValue> values, string name)
    {
        if (!values.TryGetValue(name ?? "", out var value)) throw new FormatException("Unknown value '" + name + "'.");
        JToken root;
        switch (value.Source)
        {
            case PNSkillPageSource.Skill:
                if (!hub.Skills.TryGet(value.Target, out var skill)) throw new FormatException("skill " + value.Target + " is not registered.");
                root = skill.Data as JToken ?? throw new FormatException("skill " + value.Target + " has no JSON data.");
                break;
            case PNSkillPageSource.Profile:
                if (!hub.Get<PNSkillBindingProfile>().TryGet(value.Target, out var profile)) throw new FormatException("binding profile " + value.Target + " is not registered.");
                root = profile.Data ?? throw new FormatException("binding profile " + value.Target + " has no data.");
                break;
            case PNSkillPageSource.Buff:
                if (!hub.Buffs().TryGet(value.Target, out var buff)) throw new FormatException("Buff " + value.Target + " is not registered.");
                root = buff.Payload ?? throw new FormatException("Buff " + value.Target + " has no payload.");
                break;
            default:
                if (character == null) throw new FormatException("ability value " + value.Name + " needs a character.");
                if (!Ability(hub, character, value.Target, out var ability)) throw new FormatException("Ability " + value.Target + " is not declared by the character's skills.");
                var field = ability[value.Path] ?? throw new FormatException("Ability " + value.Target + " has no field " + value.Path + ".");
                return new PNSkillPageNumber(Finite(Plain(field, value.Path), value) * value.Scale, value.Unit, default, Array.Empty<EveId>(), default, Array.Empty<EveId>());
        }
        JToken token;
        try { token = root.SelectToken(value.Path, true); }
        catch (Exception e) { throw new FormatException("path " + value.Path + " does not exist: " + e.Message, e); }
        if (token == null) throw new FormatException("path " + value.Path + " does not exist.");

        double amount; EveId stat = default;
        if (value.Count)
        {
            amount = (token as JArray ?? throw new FormatException("count needs an array at " + value.Path + ".")).Count;
        }
        else if (value.Sum.Length > 0)
        {
            var array = token as JArray ?? throw new FormatException("sum needs an array at " + value.Path + ".");
            if (array.Count == 0) throw new FormatException("sum over an empty array at " + value.Path + ".");
            amount = 0d;
            for (int i = 0; i < array.Count; i++)
            {
                var part = array[i].SelectToken(value.Sum) ?? throw new FormatException("item of " + value.Path + " has no " + value.Sum + ".");
                var (n, s) = Amount(part, value.Sum);
                if (i > 0 && s != stat) throw new FormatException("sum mixes stats.");
                stat = s; amount += n;
            }
        }
        else (amount, stat) = Amount(token, value.Path);
        amount = Finite(amount, value) * value.Scale;

        var tagSource = token;
        if (value.StatFrom.Length > 0)
        {
            var from = Resolve(hub, character, values, value.StatFrom);
            return new PNSkillPageNumber(amount, value.Unit, from.DamageType, from.Elements.ToArray(), from.Stat, from.Tags.ToArray());
        }
        if (!value.Damage)
        {
            // The `value` of a stat modifier also carries the modifier's stat and group (`{mod:x}` in text).
            if (token.Parent is JProperty property && property.Name == "value" && property.Parent is JObject modifier
                && modifier["statId"]?.Type == JTokenType.String && modifier["group"]?.Type == JTokenType.Integer)
            {
                var modStat = EveId.Parse(modifier["statId"].Value<string>());
                // A modifier names a stat, or a tag read like one (melee_scale); the tag's name key follows the stat pattern.
                EveId target;
                if (hub.Stats.TryGet(modStat, out _)) target = hub.Stats.ResolveIdentity(modStat);
                else if (hub.Tags().TryGet(modStat, out _)) target = hub.Tags().ResolveIdentity(modStat);
                else throw new FormatException("modifier at " + value.Path + " names an unknown stat " + modStat + ".");
                // The calculation picks the sentence (`<ns>:skill_page.modifier.<path>`, Scale by default); group 0 may add before the tiers (`contributionId` before).
                var calculations = hub.Get<PNStatCalculationDefinition>();
                var calculationId = modifier["calculationId"]?.Type == JTokenType.String ? EveId.Parse(modifier["calculationId"].Value<string>()) : PNContentIds.Scale;
                if (!calculations.TryGet(calculationId, out _)) throw new FormatException("modifier at " + value.Path + " names an unknown calculation " + calculationId + ".");
                bool before = modifier["contributionId"]?.Type == JTokenType.String
                    && hub.Get<PNStatContributionDefinition>().ResolveIdentity(EveId.Parse(modifier["contributionId"].Value<string>())) == PNContentIds.Before;
                return new PNSkillPageNumber(amount, value.Unit, default, Array.Empty<EveId>(), stat, Array.Empty<EveId>(), target, modifier["group"].Value<int>(),
                    calculations.ResolveIdentity(calculationId), before);
            }
            return new PNSkillPageNumber(amount, value.Unit, default, Array.Empty<EveId>(), stat, Array.Empty<EveId>());
        }

        // The damage tags: the nearest object at or above the value that has `tags`.
        JArray tags = null;
        for (var node = tagSource; node != null && tags == null; node = node.Parent)
            if (node is JObject obj && obj["tags"] is JArray found) tags = found;
        if (tags == null) throw new FormatException("damage value at " + value.Path + " has no tags around it.");
        var tagRegistry = hub.Tags(); var types = hub.DamageTypes(); var elements = hub.Elements();
        var identities = tags.Select(t => t.Type == JTokenType.String ? tagRegistry.ResolveIdentity(EveId.Parse((string)t)) : throw new FormatException("tags must be IDs.")).Distinct().ToArray();
        var typeIds = identities.Where(t => types.TryGet(t, out _)).ToArray();
        if (typeIds.Length != 1) throw new FormatException("damage value at " + value.Path + " needs exactly one damage type tag, found " + typeIds.Length + ".");
        var elementIds = identities.Where(t => elements.TryGet(t, out _)).Select(t => elements.GetEffective(t).Id).Distinct().OrderBy(t => t).ToArray();
        if (stat.IsValid) stat = hub.Stats.ResolveIdentity(stat);
        return new PNSkillPageNumber(amount, value.Unit, types.GetEffective(typeIds[0]).Id, elementIds, stat, identities);
    }

    // The Ability declared in the character's skills (`skill.abilities[]` of any of its skill definitions).
    private static bool Ability(EveRegistryHub hub, EveCharacterDefinition character, EveId id, out JObject ability)
    {
        ability = null;
        foreach (var skillId in character.SkillIds)
        {
            if (!hub.Skills.TryGet(skillId, out var skill) || !(skill.Data is JObject data)) continue;
            if (data["skill"]?["abilities"] is JArray list)
                foreach (var entry in list.OfType<JObject>())
                    if (entry["id"]?.Type == JTokenType.String && EveId.Parse((string)entry["id"]) == id) { ability = entry; return true; }
        }
        return false;
    }

    // A plain number, or a skill value object {amount, statId?} (PNSkillValue).
    private static (double, EveId) Amount(JToken token, string path)
    {
        if (token is JObject obj && obj["amount"] != null)
        {
            var stat = obj["statId"]?.Type == JTokenType.String ? EveId.Parse((string)obj["statId"]) : default;
            return (Plain(obj["amount"], path), stat);
        }
        return (Plain(token, path), default);
    }
    private static double Plain(JToken token, string path)
        => token.Type == JTokenType.Integer || token.Type == JTokenType.Float ? token.Value<double>() : throw new FormatException(path + " is not a number.");
    private static double Finite(double v, PNSkillPageValue value)
        => double.IsNaN(v) || double.IsInfinity(v) ? throw new FormatException("value " + value.Name + " is not finite.") : v;

    private static bool ValidName(string name) => name.Length > 0 && name.Length <= 32 && name.All(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_');
    private static JObject Obj(JToken token, string what) => token as JObject ?? throw new FormatException(what + " must be an object.");
    private static IEnumerable<JToken> Arr(JToken token, string what, int max)
    {
        var array = token as JArray ?? throw new FormatException(what + " must be an array.");
        if (array.Count > max) throw new FormatException(what + " has more than " + max + " items.");
        return array;
    }
    private static void Fields(JObject obj, string what, params string[] allowed)
    { foreach (var p in obj.Properties()) if (!allowed.Contains(p.Name)) throw new FormatException(what + ": unknown field '" + p.Name + "'."); }
    private static string Str(JObject obj, string field, string what, bool allowEmpty = false)
    {
        var t = obj[field];
        if (t?.Type != JTokenType.String || !allowEmpty && string.IsNullOrEmpty((string)t)) throw new FormatException(what + ": '" + field + "' must be a string.");
        return (string)t;
    }
    private static double Num(JObject obj, string field, string what)
    {
        var t = obj[field];
        if (t == null || t.Type != JTokenType.Integer && t.Type != JTokenType.Float) throw new FormatException(what + ": '" + field + "' must be a number.");
        return t.Value<double>();
    }
    private static bool Bool(JObject obj, string field)
    {
        var t = obj[field];
        if (t == null) return false;
        if (t.Type != JTokenType.Boolean) throw new FormatException("'" + field + "' must be true or false.");
        return (bool)t;
    }
    private static EveId Id(JObject obj, string field, string what)
    {
        try { return EveId.Parse(Str(obj, field, what)); }
        catch (FormatException) { throw; }
        catch (Exception e) { throw new FormatException(what + ": '" + field + "' is not an ID.", e); }
    }
    private static string Key(JObject obj, string field, string what)
    {
        string key = Str(obj, field, what);
        try { return PNKeywordDefinition.Key(key, field); } catch (ArgumentException e) { throw new FormatException(what + ": " + e.Message, e); }
    }
}
