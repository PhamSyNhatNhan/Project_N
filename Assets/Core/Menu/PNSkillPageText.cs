using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;

// EN: Turns a loaded skill page into what the Skills tab draws (Docs/CharacterScreenPlan.md C2): blocks (one per form) of styled runs. No UI Toolkit here,
//     so smoke checks read it. Text tags in the localized strings:
//       {num:x}   a number of value x with its unit (drawn orange);
//       {dmg:x}   "<type> damage equal to <x>% <stat>" in the damage type's panel colour, then the elements it carries in theirs;
//       {dmgn:x}  only "<x>% <stat>" in the damage type's colour (a bonus that adds to a damage, `perFang`);
//       {kw:id}   a keyword (page keyword first, then the shared registry): link ink, tappable;
//       {buff:id} {area:id} {trait:id}   a Buff, an area, an area trait (Docs/SkillGlossaryPlan.md G3): their name, tappable, same look;
//       {mod:x}   a stat change read from a modifier's `value`: "+30% Attack", then "(tier 1)" for a group above 0 (section 10; group 0 adds straight, no tier).
//     A skill kind (Attack, Skill, Ultimate, Dash, Burst) is a fixed term without a tip: a Term run, bold, never a link (user, 2026-12-04).
//     A tip (`Tip`) shows a link's name and text; an area's tip also has its hit kind and its traits. Text shared by every page (a Buff, an area, a
//     trait, a shared keyword) reads numbers only from its own display definition (PNDisplayDefinition), a page's text from the page's values.
//     The condition line of a block: its state ("In Burst"), its skill kinds (gathered from the kind tags of its {dmg}/{dmgn} values) and its input.
// VI: Biến trang skill đã nạp thành khối và đoạn chữ có kiểu; không phụ thuộc UI Toolkit để kiểm được trong smoke.
public enum PNSkillPageRunKind { Text, Number, Damage, Element, Keyword, Term }

public sealed class PNSkillPageRun
{
    public PNSkillPageRunKind Kind { get; }
    public string Text { get; }
    public PNDisplayColor? Color { get; }   // damage type / element panel colour; null for the others (the screen styles them)
    public EveId Keyword { get; }           // Keyword runs: the ID of what the link opens
    public PNDisplayKind Link { get; }      // Keyword runs: which kind of thing it opens
    internal PNSkillPageRun(PNSkillPageRunKind kind, string text, PNDisplayColor? color = null, EveId keyword = default, PNDisplayKind link = PNDisplayKind.Keyword)
    { Kind = kind; Text = text; Color = color; Keyword = keyword; Link = link; }
    public override string ToString() => Text;
}

public sealed class PNSkillPagePartView
{
    public string Label { get; }            // "" = none
    public IReadOnlyList<PNSkillPageRun> Runs { get; }
    internal PNSkillPagePartView(string label, PNSkillPageRun[] runs) { Label = label; Runs = Array.AsReadOnly(runs); }
    public string Plain => string.Concat(Runs.Select(r => r.Text));
}

public sealed class PNSkillPageBlock
{
    public string Title { get; }
    public bool StateForm { get; }          // drawn with the ✦ mark
    public IReadOnlyList<PNSkillPageRun> Condition { get; }  // empty = no condition line
    public IReadOnlyList<EveId> Kinds { get; }               // the kind keywords on the condition line
    public IReadOnlyList<PNSkillPagePartView> Parts { get; }
    internal PNSkillPageBlock(string title, bool state, PNSkillPageRun[] condition, EveId[] kinds, PNSkillPagePartView[] parts)
    { Title = title; StateForm = state; Condition = Array.AsReadOnly(condition); Kinds = Array.AsReadOnly(kinds); Parts = Array.AsReadOnly(parts); }
}

public sealed class PNSkillPageKeywordView
{
    public EveId Id { get; }
    public string Name { get; }
    // The explanation; it may hold tags itself ({num} of the page values...), so it comes as runs like a part.
    public IReadOnlyList<PNSkillPageRun> Runs { get; }
    public string Text => string.Concat(Runs.Select(r => r.Text));
    internal PNSkillPageKeywordView(EveId id, string name, PNSkillPageRun[] runs) { Id = id; Name = name; Runs = Array.AsReadOnly(runs); }
}

// What a tapped link opens (Docs/SkillGlossaryPlan.md G4-G5): its name, an optional line under it (an area's hit kind), its text, and an area's traits.
public sealed class PNSkillPageTipView
{
    public PNDisplayKind Kind { get; }
    public EveId Id { get; }
    public string Name { get; }
    public IReadOnlyList<PNSkillPageRun> Meta { get; }       // empty = no line under the name
    public IReadOnlyList<PNSkillPageRun> Runs { get; }
    public IReadOnlyList<PNSkillPageRun> Traits { get; }     // "Traits: a, b" (empty = none)
    public string Text => string.Concat(Runs.Select(r => r.Text));
    internal PNSkillPageTipView(PNDisplayKind kind, EveId id, string name, PNSkillPageRun[] meta, PNSkillPageRun[] runs, PNSkillPageRun[] traits)
    { Kind = kind; Id = id; Name = name; Meta = Array.AsReadOnly(meta); Runs = Array.AsReadOnly(runs); Traits = Array.AsReadOnly(traits); }
    public IEnumerable<PNSkillPageRun> Links => Meta.Concat(Runs).Concat(Traits).Where(r => r.Kind == PNSkillPageRunKind.Keyword);
}

public sealed class PNSkillPageText
{
    public const string Separator = " · ";
    private readonly PNSkillPage page;
    private readonly EveRegistryHub hub;
    private readonly EveCharacterDefinition character;
    private readonly Func<string, string> text;

    // `localize` returns the string of a localization key in the current language; it throws or returns null for a missing key.
    public PNSkillPageText(PNSkillPage page, EveRegistryHub hub, EveCharacterDefinition character, Func<string, string> localize)
    {
        this.page = page ?? throw new ArgumentNullException(nameof(page)); this.hub = hub ?? throw new ArgumentNullException(nameof(hub));
        this.character = character ?? throw new ArgumentNullException(nameof(character)); text = localize ?? throw new ArgumentNullException(nameof(localize));
    }

    public IReadOnlyList<PNSkillPageBlock> Blocks(string slot)
    {
        var s = page.Slot(slot);
        return s == null ? Array.Empty<PNSkillPageBlock>() : s.Forms.Select(Block).ToArray();
    }

    public PNSkillPageKeywordView Keyword(EveId id) => Keyword(id, true);
    // Text runs only for the tip itself: a keyword named inside text needs its name alone.
    private PNSkillPageKeywordView Keyword(EveId id, bool withText)
    {
        string nameKey, textKey; Func<string, PNSkillPageNumber> numbers;
        var own = page.Keyword(id);
        if (own != null) { nameKey = own.NameKey; textKey = own.TextKey; numbers = Number; }
        else
        {
            if (!hub.Keywords().TryGet(id, out _)) throw new FormatException("Unknown keyword " + id + ".");
            var shared = hub.Keywords().GetEffective(id); nameKey = shared.NameKey; textKey = shared.TextKey; numbers = Shared(shared.Id);
        }
        return new PNSkillPageKeywordView(id, L(nameKey), withText ? Runs(L(textKey), null, numbers) : Array.Empty<PNSkillPageRun>());
    }

    // The tip of a link: a keyword (page or shared), a Buff, an area (with its hit kind and traits) or an area trait.
    public PNSkillPageTipView Tip(PNDisplayKind kind, EveId id)
    {
        if (kind == PNDisplayKind.Keyword) { var k = Keyword(id, true); return new PNSkillPageTipView(kind, id, k.Name, Array.Empty<PNSkillPageRun>(), k.Runs.ToArray(), Array.Empty<PNSkillPageRun>()); }
        var effective = Effective(kind, id);
        var runs = Runs(L(PNDisplayDefinition.TextKey(kind, effective)), null, Shared(effective));
        var meta = Array.Empty<PNSkillPageRun>(); var traits = Array.Empty<PNSkillPageRun>();
        if (kind == PNDisplayKind.Area)
        {
            var area = (PNAreaDefinition)hub.Instances().GetEffective(effective);
            var hit = PNContentIds.HitArea;
            meta = new[] { new PNSkillPageRun(PNSkillPageRunKind.Keyword, Keyword(hit, false).Name, keyword: hit) };
            if (area.Traits.Count > 0)
            {
                var list = new List<PNSkillPageRun> { new PNSkillPageRun(PNSkillPageRunKind.Text, L("project_n:skill_page.traits")) };
                for (int i = 0; i < area.Traits.Count; i++)
                {
                    if (i > 0) list.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, L("project_n:skill_page.list_comma")));
                    list.Add(Link(PNDisplayKind.AreaTrait, area.Traits[i].Id));
                }
                traits = list.ToArray();
            }
        }
        return new PNSkillPageTipView(kind, effective, LinkName(kind, effective), meta, runs, traits);
    }

    // The registered thing a link names, resolved (a `base:` alias leads to the selected definition).
    private EveId Effective(PNDisplayKind kind, EveId id)
    {
        if (!PNDisplayDefinition.Exists(hub, kind, id, out var effective)) throw new FormatException("Unknown " + kind + " " + id + ".");
        return effective;
    }
    private string LinkName(PNDisplayKind kind, EveId effective) => kind == PNDisplayKind.Keyword ? Keyword(effective, false).Name : L(PNDisplayDefinition.NameKey(kind, effective));
    private PNSkillPageRun Link(PNDisplayKind kind, EveId id)
    {
        if (kind == PNDisplayKind.Keyword)
        {
            var view = Keyword(id, false);
            // A skill kind is named, not explained: no tip.
            bool term = page.Keyword(id) == null && hub.Keywords().GetEffective(id).IsKind;
            return new PNSkillPageRun(term ? PNSkillPageRunKind.Term : PNSkillPageRunKind.Keyword, view.Name, keyword: view.Id);
        }
        var effective = Effective(kind, id);
        return new PNSkillPageRun(PNSkillPageRunKind.Keyword, LinkName(kind, effective), keyword: effective, link: kind);
    }
    // Numbers of a shared text: only the thing's own display values.
    private Func<string, PNSkillPageNumber> Shared(EveId id)
    {
        var display = hub.Display(id);
        return name =>
        {
            if (display == null) throw new FormatException(id + " has no display values, so its text cannot hold {num:" + name + "}.");
            return PNSkillPage.Resolve(hub, null, display.Values, name);
        };
    }

    private PNSkillPageBlock Block(PNSkillPageForm form)
    {
        var kinds = new List<EveId>();
        var parts = form.Parts.Select(p => new PNSkillPagePartView(p.LabelKey.Length == 0 ? "" : L(p.LabelKey), Runs(L(p.TextKey), kinds))).ToArray();
        // The kinds in the order the shared registry lists them.
        var kindKeywords = hub.Keywords().Snapshot().Values.Where(k => k.IsKind).OrderBy(k => k.Id).Where(k => kinds.Contains(k.Id)).Select(k => k.Id).ToArray();
        var condition = new List<PNSkillPageRun>();
        void Sep() { if (condition.Count > 0) condition.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, Separator)); }
        if (form.State.IsValid)
        {
            var state = Keyword(form.State, false);
            string pattern = L("project_n:skill_page.in_state");
            // A state name that opens the line starts with a capital ("trạng thái Burst" -> "Trạng thái Burst · Đánh thường").
            string stateName = pattern.StartsWith("{state}", StringComparison.Ordinal) && state.Name.Length > 0 ? char.ToUpperInvariant(state.Name[0]) + state.Name.Substring(1) : state.Name;
            Pattern(pattern, "{state}", condition, () => new PNSkillPageRun(PNSkillPageRunKind.Keyword, stateName, keyword: state.Id));
        }
        foreach (var kind in kindKeywords) { Sep(); condition.Add(new PNSkillPageRun(PNSkillPageRunKind.Term, Keyword(kind, false).Name, keyword: kind)); }
        if (form.Input.Count > 0) { Sep(); condition.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, string.Join(Separator, form.Input.Select(i => L("project_n:skill_page.input." + i))))); }
        return new PNSkillPageBlock(L(form.NameKey), form.State.IsValid, condition.ToArray(), kindKeywords, parts);
    }

    // Splits a localized string at its tags.
    public PNSkillPageRun[] Runs(string source, List<EveId> kinds = null) => Runs(source, kinds, Number);

    private PNSkillPageRun[] Runs(string source, List<EveId> kinds, Func<string, PNSkillPageNumber> numbers)
    {
        var runs = new List<PNSkillPageRun>(); var plain = new StringBuilder();
        void Flush() { if (plain.Length > 0) { runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, plain.ToString())); plain.Clear(); } }
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (c == '}') throw new FormatException("Stray '}' in skill text: " + source);
            if (c != '{') { plain.Append(c); continue; }
            int end = source.IndexOf('}', i + 1);
            if (end < 0) throw new FormatException("Unclosed '{' in skill text: " + source);
            string tag = source.Substring(i + 1, end - i - 1); i = end;
            int colon = tag.IndexOf(':');
            if (colon <= 0) throw new FormatException("Skill text tag '{" + tag + "}' needs kind:argument.");
            string kind = tag.Substring(0, colon), arg = tag.Substring(colon + 1);
            Flush();
            switch (kind)
            {
                case "num":
                    runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Number, numbers(arg).Format()));
                    break;
                case "dmg":
                case "dmgn":
                {
                    var number = numbers(arg);
                    if (!number.DamageType.IsValid) throw new FormatException("{" + tag + "}: value " + arg + " is not a damage value.");
                    Kinds(number, kinds);
                    var type = hub.DamageTypes().GetEffective(number.DamageType);
                    string amount = Amount(number);
                    if (kind == "dmgn") { runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Damage, amount, type.PanelColor)); break; }
                    string phrase = L("project_n:skill_page.damage").Replace("{type}", L(NameKey(number.DamageType, "damage_type"))).Replace("{amount}", amount);
                    runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Damage, phrase, type.PanelColor));
                    if (number.Elements.Count > 0)
                    {
                        var elementRuns = number.Elements.Select(e => new PNSkillPageRun(PNSkillPageRunKind.Element, L(NameKey(e, "element")), hub.Elements().GetEffective(e).PanelColor)).ToArray();
                        Pattern(L("project_n:skill_page.damage_elements"), "{elements}", runs, null, elementRuns);
                    }
                    break;
                }
                case "mod":
                {
                    var number = numbers(arg);
                    if (!number.ModifierStat.IsValid) throw new FormatException("{" + tag + "}: value " + arg + " is not a stat modifier's value.");
                    string amount = (number.Value >= 0 ? "+" : "") + number.Format();
                    // One sentence per calculation (Scale: "+30% Tấn công", Mitigation: "... phải nhận", Penetration: "Xuyên ..."). A stat with a shared
                    // keyword of the same ID (crowd control) is a link to it; any other stat is plain text.
                    var sentence = L(number.Calculation.Namespace + ":skill_page.modifier." + number.Calculation.Path);
                    int valueAt = sentence.IndexOf("{value}", StringComparison.Ordinal), statAt = sentence.IndexOf("{stat}", StringComparison.Ordinal);
                    if (valueAt < 0 || statAt < 0) throw new FormatException("Modifier sentence '" + sentence + "' needs {value} and {stat}.");
                    var statRun = hub.Keywords().TryGet(number.ModifierStat, out var statKeyword) && !statKeyword.IsKind
                        ? Link(PNDisplayKind.Keyword, number.ModifierStat) : new PNSkillPageRun(PNSkillPageRunKind.Text, L(StatKey(number.ModifierStat)));
                    var valueRun = new PNSkillPageRun(PNSkillPageRunKind.Number, amount);
                    bool valueFirst = valueAt < statAt; int firstAt = Math.Min(valueAt, statAt), secondAt = Math.Max(valueAt, statAt);
                    int firstEnd = firstAt + (valueFirst ? "{value}" : "{stat}").Length, secondEnd = secondAt + (valueFirst ? "{stat}" : "{value}").Length;
                    if (firstAt > 0) runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, sentence.Substring(0, firstAt)));
                    runs.Add(valueFirst ? valueRun : statRun);
                    if (secondAt > firstEnd) runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, sentence.Substring(firstEnd, secondAt - firstEnd)));
                    runs.Add(valueFirst ? statRun : valueRun);
                    if (secondEnd < sentence.Length) runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, sentence.Substring(secondEnd)));
                    // The tail: a tier for group 1+, "base" for a group 0 added before the tiers multiply, nothing for a plain flat.
                    if (number.Group > 0)
                        Pattern(L("project_n:skill_page.tier").Replace("{group}", number.Group.ToString(System.Globalization.CultureInfo.InvariantCulture)), "{tier}", runs,
                            () => Link(PNDisplayKind.Keyword, PNContentIds.StatTier));
                    else if (number.Before) runs.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, L("project_n:skill_page.before")));
                    break;
                }
                case "kw": runs.Add(Link(PNDisplayKind.Keyword, EveId.Parse(arg))); break;
                case "buff": runs.Add(Link(PNDisplayKind.Buff, EveId.Parse(arg))); break;
                case "area": runs.Add(Link(PNDisplayKind.Area, EveId.Parse(arg))); break;
                case "trait": runs.Add(Link(PNDisplayKind.AreaTrait, EveId.Parse(arg))); break;
                default: throw new FormatException("Unknown skill text tag '{" + tag + "}'.");
            }
        }
        Flush();
        return runs.ToArray();
    }

    // "<x>% <stat>" when the amount is a percent of a stat, else the plain number.
    private string Amount(PNSkillPageNumber number)
        => number.Stat.IsValid ? L("project_n:skill_page.stat_amount").Replace("{value}", PNSkillPageNumber.Format(number.Value)).Replace("{stat}", L(StatKey(number.Stat)))
            : number.Format();

    private void Kinds(PNSkillPageNumber number, List<EveId> kinds)
    {
        if (kinds == null) return;
        var tags = hub.Tags();
        foreach (var keyword in hub.Keywords().Snapshot().Values.Where(k => k.IsKind))
            if (number.Tags.Contains(tags.ResolveIdentity(keyword.KindTag)) && !kinds.Contains(keyword.Id)) kinds.Add(keyword.Id);
    }

    private PNSkillPageNumber Number(string name) => page.Resolve(hub, character, name);

    // Writes a pattern with one placeholder: plain text around it, the placeholder as the given run(s); a list of runs is joined with ", " and " and ".
    private void Pattern(string pattern, string placeholder, List<PNSkillPageRun> into, Func<PNSkillPageRun> single, PNSkillPageRun[] list = null)
    {
        int at = pattern.IndexOf(placeholder, StringComparison.Ordinal);
        if (at < 0) throw new FormatException("Pattern '" + pattern + "' lacks " + placeholder + ".");
        if (at > 0) into.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, pattern.Substring(0, at)));
        if (single != null) into.Add(single());
        else
            for (int i = 0; i < list.Length; i++)
            {
                if (i > 0) into.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, L(i == list.Length - 1 ? "project_n:skill_page.list_and" : "project_n:skill_page.list_comma")));
                into.Add(list[i]);
            }
        string rest = pattern.Substring(at + placeholder.Length);
        if (rest.Length > 0) into.Add(new PNSkillPageRun(PNSkillPageRunKind.Text, rest));
    }

    // Display names follow the existing key scheme: `<ns>:stat.<path>.name`, `<ns>:damage_type.<path>.name`, `<ns>:element.<path>.name`.
    // The engine's built-in stats (eve:move_speed) have no table of their own: the base game names them, like the stats tab (PNPlayableCatalog).
    public static string StatKey(EveId stat) => (stat.Namespace == "eve" ? "project_n" : stat.Namespace) + ":stat." + stat.Path + ".name";
    public static string NameKey(EveId id, string kind) => id.Namespace + ":" + kind + "." + id.Path + ".name";

    private string L(string key)
    {
        string value = text(key);
        if (value == null) throw new FormatException("Missing localization key " + key + ".");
        return value;
    }
}
