using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The map tool's list of generator steps (Docs/PlaceablePlan.md 3.12 part 2 / decision 30 part 4), in place of the JSON box. Pure: the Editor builds its fields from the steps' declarations
//     (PNMapStepField). An entry is the step's object plus an on/off switch that only the tool keeps (a step switched off is left out of the chain it runs and saves). Two lists use it: the
//     steps run when the map is made (the generator) and the steps the map runs after it is built in every world (saved in the map block, previewed only).
// VI: Danh sách bước sinh map thay ô JSON: thêm, xoá, đổi thứ tự, tắt tạm; ô nhập dựng từ khai báo trường. Hai danh sách: bước khi dựng và bước mỗi thế giới (lưu trong khối map, chỉ xem trước).
public sealed class PNMapStepEntry
{
    public JObject Fields;   // includes "step"
    public bool Enabled = true;
    public string Step => (string)Fields["step"];
    public PNMapStepEntry(JObject fields, bool enabled = true) { Fields = fields ?? throw new ArgumentNullException(nameof(fields)); Enabled = enabled; }
}

public sealed class PNMapStepList
{
    public readonly List<PNMapStepEntry> Entries = new List<PNMapStepEntry>();

    public static PNMapStepList From(JArray chain)
    {
        var list = new PNMapStepList();
        if (chain != null) foreach (var s in chain) list.Entries.Add(new PNMapStepEntry((JObject)(s as JObject ?? throw new FormatException("A generator step is an object.")).DeepClone(), true));   // a copy: editing the list never touches the source (the map block changes only through its undo step)
        return list;
    }

    // The map tool keeps its generator chain as text with the switched-off steps in it, marked "enabled": false (that key is the tool's own; Chain() never carries it).
    public static PNMapStepList FromTool(JArray chain)
    {
        var list = From(chain);
        foreach (var e in list.Entries) { var on = e.Fields["enabled"]; if (on != null) { e.Enabled = on.Type != JTokenType.Boolean || (bool)on; e.Fields.Remove("enabled"); } }
        return list;
    }
    public JArray ToolJson() => new JArray(Entries.Select(e => { var o = (JObject)e.Fields.DeepClone(); if (!e.Enabled) o["enabled"] = false; return o; }));

    // The chain that runs (and is saved): the entries switched on, in order.
    public JArray Chain() => new JArray(Entries.Where(e => e.Enabled).Select(e => e.Fields.DeepClone()));

    // A new step with its required fields set to their defaults (a required field without a default is left out, and Problem says so).
    public PNMapStepEntry Add(PNMapStepDefinition definition, int at = -1)
    {
        var o = new JObject { ["step"] = definition.Id.ToString() };
        foreach (var f in definition.Fields) if (f.Required && f.Default != null) o[f.Name] = f.Default.DeepClone();
        var entry = new PNMapStepEntry(o);
        if (at < 0 || at > Entries.Count) Entries.Add(entry); else Entries.Insert(at, entry);
        return entry;
    }
    public void Remove(int index) { if (index >= 0 && index < Entries.Count) Entries.RemoveAt(index); }
    public bool Move(int from, int to)
    {
        if (from < 0 || from >= Entries.Count || to < 0 || to >= Entries.Count || from == to) return false;
        var e = Entries[from]; Entries.RemoveAt(from); Entries.Insert(to, e); return true;
    }

    // What is wrong with one entry against the session's steps (null when it is fine).
    public static string Problem(PNMapStepEntry entry, Func<string, PNMapStepDefinition> steps)
    {
        try { PNGridMapGen.Validate(new JArray(entry.Fields.DeepClone()), steps); return null; }
        catch (Exception error) when (error is FormatException || error is ArgumentException || error is InvalidOperationException) { return error.Message; }
    }

    // Sets one field from the text the tool's box holds (parsed by the field's type); empty text takes the field away (its default applies).
    public static void SetField(PNMapStepEntry entry, PNMapStepField field, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { entry.Fields.Remove(field.Name); return; }
        entry.Fields[field.Name] = Parse(field, text.Trim());
    }
    public static void SetField(PNMapStepEntry entry, PNMapStepField field, JToken value) { if (value == null) entry.Fields.Remove(field.Name); else entry.Fields[field.Name] = value; }

    // The field's value as the tool's box shows it (lists comma-separated), or "" when absent.
    public static string Show(PNMapStepEntry entry, PNMapStepField field)
    {
        var v = entry.Fields[field.Name];
        if (v == null) return "";
        if (v is JArray a) return string.Join(", ", a.Select(x => x.Type == JTokenType.String ? (string)x : ((double)x).ToString(CultureInfo.InvariantCulture)));
        if (v.Type == JTokenType.String) return (string)v;
        if (v.Type == JTokenType.Boolean) return (bool)v ? "true" : "false";
        return Convert.ToString(((JValue)v).Value, CultureInfo.InvariantCulture);
    }

    public static JToken Parse(PNMapStepField field, string text)
    {
        switch (field.Type)
        {
            case PNMapStepFieldType.Number: return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            case PNMapStepFieldType.Integer: return long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            case PNMapStepFieldType.Bool: return text == "true" || text == "1";
            case PNMapStepFieldType.IdList: return new JArray(text.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            case PNMapStepFieldType.NumberList: return new JArray(text.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => double.Parse(x, NumberStyles.Float, CultureInfo.InvariantCulture)));
            default: return text;
        }
    }
}

// EN: The decor brush (part 2): a stroke puts decor down around the pointer by a density and a weighted list, through the same rules as the scatter steps (inside the world, not over a wall or a
//     placed thing, apart from the decor already there by `spacing`); the eraser brush takes the decor within the circle away. Each dab is one undo step, the dabs of one drag together are one (`PNGridMapDoc.InStroke`); each piece is saved as its own decor.
// VI: Cọ rải đồ trang trí: quét theo mật độ và danh sách trọng số, cùng luật với bước rải; cọ xoá. Cả một nét kéo là một bước hoàn tác; lưu thành từng món.
public sealed class PNDecorBrush
{
    public readonly List<(string Id, double Weight)> Things = new List<(string, double)>();
    public double Radius = 1.5, Density = 20, Spacing = .3;   // metres; pieces per 100 m2; metres
    public bool Turn = true;
    public int LiftMin, LiftMax;   // centimetres
    private readonly Random random;
    public PNDecorBrush(int seed = 1) { random = new Random(seed); }

    // One dab at (x, z) metres: about Density x the disc's area / 100 pieces (at least one try).
    public List<PNGridDecor> Dab(PNGridMapDoc doc, double x, double z)
    {
        var chosen = Things.Where(t => t.Weight > 0).ToList();
        if (chosen.Count == 0) return new List<PNGridDecor>();
        double total = chosen.Sum(t => t.Weight);
        int tries = Math.Max(1, (int)Math.Round(Density * Math.PI * Radius * Radius / 100));
        var existing = doc.DecorWithin(x, z, Radius + Spacing).Select(d => (PNPlacementFine.Metres(d.Px), PNPlacementFine.Metres(d.Pz))).ToList();
        var batch = new List<PNGridDecor>(); var data = doc.Data;
        for (int i = 0; i < tries; i++)
        {
            double r = Radius * Math.Sqrt(random.NextDouble()), a = random.NextDouble() * 2 * Math.PI, px = x + r * Math.Cos(a), pz = z + r * Math.Sin(a);
            double pick = random.NextDouble() * total; var thing = chosen[chosen.Count - 1];
            foreach (var t in chosen) { if (pick < t.Weight) { thing = t; break; } pick -= t.Weight; }
            var definition = doc.Definition(thing.Id); if (definition == null || !definition.Settings.Decor) continue;
            int cx = (int)Math.Floor(px / data.CellSize), cz = (int)Math.Floor(pz / data.CellSize);
            if (!data.InBounds(cx, cz) || data.IsSolid(cx, cz) || doc.Placements.At(cx, cz) != null) continue;
            if (Spacing > 0 && existing.Any(p => (p.Item1 - px) * (p.Item1 - px) + (p.Item2 - pz) * (p.Item2 - pz) < Spacing * Spacing)) continue;
            int style = random.Next(PNPlaceTurns.Styles(definition.Settings)), dir = Turn ? random.Next(4) : 0, lift = LiftMax > LiftMin ? random.Next(LiftMin, LiftMax + 1) : LiftMin;
            batch.Add(new PNGridDecor(definition.Id.ToString(), PNPlacementFine.Ticks(px), PNPlacementFine.Ticks(pz), style, dir, lift));
            existing.Add((px, pz));
        }
        return doc.PlaceDecors(batch);
    }

    public int Erase(PNGridMapDoc doc, double x, double z) => doc.RemoveDecors(doc.DecorWithin(x, z, Radius));
}
