using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The inks of a pack as they are written in its JSON files (`extensions.project_n.inks`), for tools that edit them (Docs/InkPlan.md 3.6). `Rewrite` changes only the values that differ inside the one
//     entry: every other character of the file stays, and a number at its default that the entry does not mention is not added. The result is read back and compared before it is handed out.
//     Plain C#, no Unity: the smoke suite checks it.
// VI: Bộ mực của một gói đúng như trong tệp JSON, cho công cụ chỉnh. Ghi lại chỉ đổi giá trị khác đi trong đúng một mục, mọi ký tự khác của tệp giữ nguyên.
public static class PNInkFile
{
    public const int Decimals = 4;
    public sealed class Entry { public string Path; public string Id; public JObject Json; }

    // Every ink entry of the pack's files, in file and entry order. A file that is not JSON is skipped: the content loader is who reports it.
    public static List<Entry> Find(string packDirectory) => Find(packDirectory, "inks");
    public static List<Entry> FindPatterns(string packDirectory) => Find(packDirectory, "inkPatterns");
    private static List<Entry> Find(string packDirectory, string field)
    {
        var found = new List<Entry>();
        foreach (var path in Directory.EnumerateFiles(packDirectory, "*.json", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            var text = File.ReadAllText(path); if (text.IndexOf("\"" + field + "\"", StringComparison.Ordinal) < 0) continue;
            JObject root; try { root = JObject.Parse(text); } catch (Exception) { continue; }
            if (!(((root["extensions"] as JObject)?["project_n"] as JObject)?[field] is JArray list)) continue;
            foreach (var item in list.OfType<JObject>()) if (item["id"]?.Type == JTokenType.String) found.Add(new Entry { Path = path, Id = (string)item["id"], Json = item });
        }
        return found;
    }

    // A number as it is kept: a tool rounds to this before it shows anything, so what is seen is what is written.
    public static double Round(double value) => Math.Round(value, Decimals, MidpointRounding.AwayFromZero);

    // The text of the file with the ink `id` holding these numbers (PNInkDefinition.Numbers order), this colour and this pattern (null = as it is).
    public static string Rewrite(string text, string id, IReadOnlyList<double> numbers, string color, string pattern = null)
    {
        if (numbers == null || numbers.Count != PNInkDefinition.Numbers.Length) throw new ArgumentException("An ink has " + PNInkDefinition.Numbers.Length + " numbers.", nameof(numbers));
        var eid = EveId.Parse(id); return Rewrite(text, "inks", id, "ink", PNInkDefinition.Numbers, numbers, color, json => { var ink = new PNInkDefinition(eid, json); return (ink.Values, Colour(ink), ink.Pattern.ToString()); }, pattern);
    }
    // The same for an ink pattern: its numbers (PNInkPatternDefinition.Numbers order) and its colour (no alpha).
    public static string RewritePattern(string text, string id, IReadOnlyList<double> numbers, string color)
    {
        var eid = EveId.Parse(id); string[] names = null;
        (IReadOnlyList<double>, string, string) Read(JObject json) { var p = new PNInkPatternDefinition(eid, json); names = p.Numbers.ToArray(); return (p.Values, Colour(p), null); }
        Read(Entries(text, "inkPatterns").FirstOrDefault(x => (string)x["id"] == id) ?? throw new FormatException("The file has no ink pattern " + id + "."));
        if (numbers == null || numbers.Count != names.Length) throw new ArgumentException("This pattern has " + names.Length + " numbers.", nameof(numbers));
        return Rewrite(text, "inkPatterns", id, "ink pattern", names, numbers, color, Read, null);
    }
    private static IEnumerable<JObject> Entries(string text, string list) => ((((JObject.Parse(text)["extensions"] as JObject)?["project_n"] as JObject)?[list] as JArray) ?? new JArray()).OfType<JObject>();
    private static string Rewrite(string text, string list, string id, string what, string[] names, IReadOnlyList<double> numbers, string color, Func<JObject, (IReadOnlyList<double> Values, string Colour, string Pattern)> read, string pattern)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        JObject.Parse(text);                                            // the walk below trusts the text to be JSON
        var entries = Items(text, Value(text, Value(text, Value(text, Skip(text, 0), "extensions"), "project_n"), list, '['));
        int start = -1;
        foreach (var at in entries) if (text[at] == '{' && Members(text, at).Any(m => m.Key == "id" && JToken.Parse(text.Substring(m.From, m.To - m.From)).ToString() == id)) { start = at; break; }
        if (start < 0) throw new FormatException("The file has no " + what + " " + id + ".");
        int end = End(text, start); var now = read(JObject.Parse(text.Substring(start, end - start))); var members = Members(text, start); color = color?.ToLowerInvariant();
        var changes = new List<(int From, int To, string Text)>(); var added = new List<(string Key, string Text)>();
        void Set(string key, string value) { int i = members.FindIndex(m => m.Key == key); if (i >= 0) changes.Add((members[i].From, members[i].To, value)); else added.Add((key, value)); }
        if (color != null && now.Colour != color) Set("color", "\"" + color + "\"");
        if (pattern != null && now.Pattern != pattern) Set("pattern", "\"" + pattern + "\"");
        string Number(double v) => Round(v).ToString("0.####", CultureInfo.InvariantCulture); bool crossed = false;
        for (int i = 0; i < numbers.Count; i++)
        {
            double v = Round(numbers[i]); if (v == now.Values[i] || v == Round(now.Values[i])) continue;
            if (names[i] == "cross" || names[i] == "crossAngle") crossed = true; else Set(names[i], Number(v));
        }
        int below = Array.IndexOf(names, "cross"), lean = Array.IndexOf(names, "crossAngle"); bool single = below >= 0 && Round(numbers[below]) <= 0;      // single: one layer of lines, whose crossAngle means nothing
        if (crossed && !(single && now.Values[below] <= 0)) Set("cross", single ? "null" : "{ \"angle\": " + Number(numbers[lean]) + ", \"below\": " + Number(numbers[below]) + " }");
        if (changes.Count == 0 && added.Count == 0) return text;
        if (added.Count > 0)
        {
            // written as the entry already is: the space between two of its own members
            var last = members[members.Count - 1]; string between = members.Count > 1 ? text.Substring(members[members.Count - 2].To, last.KeyFrom - members[members.Count - 2].To) : ", ";
            string colon = text.Substring(last.KeyTo, last.From - last.KeyTo); var more = new StringBuilder();
            foreach (var (key, value) in added) more.Append(between).Append('"').Append(key).Append('"').Append(colon).Append(value);
            changes.Add((last.To, last.To, more.ToString()));
        }
        var result = new StringBuilder(text);
        foreach (var change in changes.OrderByDescending(c => c.From).ThenByDescending(c => c.To)) { result.Remove(change.From, change.To - change.From); result.Insert(change.From, change.Text); }
        var written = result.ToString(); var back = read(Entries(written, list).First(x => (string)x["id"] == id));
        for (int i = 0; i < numbers.Count; i++) if (!(single && i == lean) && Round(back.Values[i]) != Round(numbers[i])) throw new InvalidOperationException("The ink file would not read back " + names[i] + ".");
        if (color != null && back.Colour != color) throw new InvalidOperationException("The ink file would not read back the colour.");
        if (pattern != null && back.Pattern != pattern) throw new InvalidOperationException("The ink file would not read back the pattern.");
        return written;
    }
    // The text of the file with one more ink pattern, at the end of its `inkPatterns` (made when the file has none).
    public static string AddPattern(string text, string id, JObject json)
    {
        new PNInkPatternDefinition(EveId.Parse(id), json); if (Entries(text, "inkPatterns").Any(x => (string)x["id"] == id)) throw new FormatException("The file already has ink pattern " + id + ".");
        var entry = new JObject { ["id"] = id }; foreach (var p in json.Properties()) if (p.Name != "id") entry[p.Name] = p.Value;
        string line = "{ " + string.Join(", ", entry.Properties().Select(p => "\"" + p.Name + "\": " + p.Value.ToString(Newtonsoft.Json.Formatting.None))) + " }", written;
        string Before(int at) { int from = at; while (from > 0 && char.IsWhiteSpace(text[from - 1])) from--; return text.Substring(from, at - from); }
        int pack = Value(text, Value(text, Skip(text, 0), "extensions"), "project_n"); var members = Members(text, pack); int field = members.FindIndex(m => m.Key == "inkPatterns");
        if (field < 0)
        {
            string space = members.Count > 0 ? Before(members[0].KeyFrom) : " "; written = text.Insert(pack + 1, space + "\"inkPatterns\": [" + (space.IndexOf('\n') >= 0 ? space + "  " : "") + line + (space.IndexOf('\n') >= 0 ? space : "") + "]" + (members.Count > 0 ? "," : " "));
        }
        else { var items = Items(text, members[field].From); if (items.Count == 0) written = text.Insert(members[field].From + 1, line); else { int last = items[items.Count - 1]; written = text.Insert(End(text, last), "," + Before(last) + line); } }
        if (Entries(written, "inkPatterns").Count(x => (string)x["id"] == id) != 1) throw new InvalidOperationException("The ink file would not read back the pattern."); return written;
    }
    public static string Colour(PNInkDefinition ink) => PNGroundColor.Format(ink.InkRed, ink.InkGreen, ink.InkBlue, ink.InkAlpha);
    public static string Colour(PNInkPatternDefinition pattern) => PNGroundColor.Format(pattern.Red, pattern.Green, pattern.Blue, 255);

    // Writes an ink into its file, keeping the byte order mark. `expected`: the text the caller read; a file changed since is refused. Returns false when nothing differs.
    public static bool Save(string path, string id, IReadOnlyList<double> numbers, string color, string expected = null, string pattern = null) => Change(path, text => Rewrite(text, id, numbers, color, pattern), expected);
    // Any other change of a file's text, written the same way.
    public static bool Change(string path, Func<string, string> change, string expected = null)
    {
        var bytes = File.ReadAllBytes(path); bool mark = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false, true).GetString(bytes, mark ? 3 : 0, bytes.Length - (mark ? 3 : 0));
        if (expected != null && text != expected) throw new IOException("The file changed on disk since it was read: " + path);
        var written = change(text); if (written == text) return false;
        var temporary = path + ".tmp"; File.WriteAllText(temporary, written, new UTF8Encoding(mark));
        try { File.Replace(temporary, path, null); } catch { if (File.Exists(temporary)) File.Delete(temporary); throw; }
        return true;
    }

    // ---- a walk over JSON text that keeps positions ----
    private struct Member { public string Key; public int KeyFrom, KeyTo, From, To; }      // the key with its quotes, then the value
    private static int Skip(string s, int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; return i; }
    private static int EndOfString(string s, int i) { for (i++; s[i] != '"'; i++) if (s[i] == '\\') i++; return i + 1; }
    private static int End(string s, int i)
    {
        if (s[i] == '"') return EndOfString(s, i);
        if (s[i] != '{' && s[i] != '[') { while (i < s.Length && ",]}".IndexOf(s[i]) < 0 && !char.IsWhiteSpace(s[i])) i++; return i; }
        int depth = 0;
        for (; ; i++) { char c = s[i]; if (c == '"') { i = EndOfString(s, i) - 1; continue; } if (c == '{' || c == '[') depth++; else if ((c == '}' || c == ']') && --depth == 0) return i + 1; }
    }
    private static List<Member> Members(string s, int at)
    {
        if (s[at] != '{') throw new FormatException("An object was expected at " + at + ".");
        var list = new List<Member>();
        for (int i = Skip(s, at + 1); s[i] != '}'; i = Skip(s, i))
        {
            if (s[i] == ',') { i++; continue; }
            var m = new Member { KeyFrom = i, KeyTo = EndOfString(s, i) }; m.Key = JToken.Parse(s.Substring(i, m.KeyTo - i)).ToString();
            m.From = Skip(s, Skip(s, m.KeyTo) + 1); m.To = End(s, m.From); list.Add(m); i = m.To;
        }
        return list;
    }
    private static List<int> Items(string s, int at)
    {
        var list = new List<int>();
        for (int i = Skip(s, at + 1); s[i] != ']'; i = Skip(s, i)) { if (s[i] == ',') { i++; continue; } list.Add(i); i = End(s, i); }
        return list;
    }
    private static int Value(string s, List<Member> members, string key, char opens = '{')
    {
        int i = members.FindIndex(m => m.Key == key); if (i < 0 || s[members[i].From] != opens) throw new FormatException("The file has no " + key + ".");
        return members[i].From;
    }
    private static int Value(string s, int at, string key, char opens = '{') => Value(s, Members(s, at), key, opens);
}
