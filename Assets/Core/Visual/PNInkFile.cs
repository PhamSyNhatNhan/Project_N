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
    public static List<Entry> Find(string packDirectory)
    {
        var found = new List<Entry>();
        foreach (var path in Directory.EnumerateFiles(packDirectory, "*.json", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            var text = File.ReadAllText(path); if (text.IndexOf("\"inks\"", StringComparison.Ordinal) < 0) continue;
            JObject root; try { root = JObject.Parse(text); } catch (Exception) { continue; }
            if (!(((root["extensions"] as JObject)?["project_n"] as JObject)?["inks"] is JArray list)) continue;
            foreach (var item in list.OfType<JObject>()) if (item["id"]?.Type == JTokenType.String) found.Add(new Entry { Path = path, Id = (string)item["id"], Json = item });
        }
        return found;
    }

    // A number as it is kept: a tool rounds to this before it shows anything, so what is seen is what is written.
    public static double Round(double value) => Math.Round(value, Decimals, MidpointRounding.AwayFromZero);

    // The text of the file with the entry `id` holding these numbers (PNInkDefinition.Numbers order) and this colour.
    public static string Rewrite(string text, string id, IReadOnlyList<double> numbers, string color)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        if (numbers == null || numbers.Count != PNInkDefinition.Numbers.Length) throw new ArgumentException("An ink has " + PNInkDefinition.Numbers.Length + " numbers.", nameof(numbers));
        JObject.Parse(text);                                            // the walk below trusts the text to be JSON
        var root = Members(text, Skip(text, 0));
        var inks = Items(text, Value(text, Value(text, Value(text, root, "extensions"), "project_n"), "inks", '['));
        int start = -1;
        foreach (var at in inks) if (text[at] == '{' && Members(text, at).Any(m => m.Key == "id" && JToken.Parse(text.Substring(m.From, m.To - m.From)).ToString() == id)) { start = at; break; }
        if (start < 0) throw new FormatException("The file has no ink " + id + ".");
        int end = End(text, start); var eid = EveId.Parse(id); var json = JObject.Parse(text.Substring(start, end - start));
        var now = new PNInkDefinition(eid, json); var members = Members(text, start);
        var changes = new List<(int From, int To, string Text)>(); var added = new List<(string Key, string Text)>();
        void Set(string key, string value) { int i = members.FindIndex(m => m.Key == key); if (i >= 0) changes.Add((members[i].From, members[i].To, value)); else added.Add((key, value)); }
        if (color != null && Colour(now) != color.ToLowerInvariant()) Set("color", "\"" + color.ToLowerInvariant() + "\"");
        for (int i = 0; i < numbers.Count; i++) { double v = Round(numbers[i]); if (v != now.Values[i]) Set(PNInkDefinition.Numbers[i], v.ToString("0.####", CultureInfo.InvariantCulture)); }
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
        var written = result.ToString();
        var back = ((JArray)JObject.Parse(written)["extensions"]["project_n"]["inks"]).OfType<JObject>().First(x => (string)x["id"] == id); var read = new PNInkDefinition(eid, back);
        for (int i = 0; i < numbers.Count; i++) if (read.Values[i] != Round(numbers[i])) throw new InvalidOperationException("The ink file would not read back " + PNInkDefinition.Numbers[i] + ".");
        if (color != null && Colour(read) != color.ToLowerInvariant()) throw new InvalidOperationException("The ink file would not read back the colour.");
        return written;
    }
    public static string Colour(PNInkDefinition ink) => PNGroundColor.Format(ink.InkRed, ink.InkGreen, ink.InkBlue, ink.InkAlpha);

    // Writes the entry into its file, keeping the byte order mark. `expected`: the text the caller read; a file changed since is refused. Returns false when nothing differs.
    public static bool Save(string path, string id, IReadOnlyList<double> numbers, string color, string expected = null)
    {
        var bytes = File.ReadAllBytes(path); bool mark = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false, true).GetString(bytes, mark ? 3 : 0, bytes.Length - (mark ? 3 : 0));
        if (expected != null && text != expected) throw new IOException("The file changed on disk since it was read: " + path);
        var written = Rewrite(text, id, numbers, color); if (written == text) return false;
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
