using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What the hatching marks of an ink look like (Docs/InkPlan.md 3.2, IK3b): registry `inkPatterns` (JSON field of the same name). An ink names one in `pattern`; without the field PNInkPatternIds.Hatch.
//     The pattern is only the SHAPE of the marks. Where they are strong or weak stays with the numbers of the ink (`hatch`, `hatchCoverage`) and the paint under them.
//       { "id", "description", "kind": "lines", "spacing": art px between two lines (30), "angle": degrees of the lines, counterclockwise from level (-53.13: the ordinary hatching),
//         "width": half the line as a share of the spacing (.018), "waver": how far a line wanders, in spacings (.12), "light": on bright paint one line in this many is kept (3), + wear, color }
//       { "id", "description", "kind": "image", "image": a square PNG that repeats (black = ink, white or clear = paper; "path.png" in the own pack or "pack:path.png"),
//         "lightImage": the same for bright paint (none = the image, fainter), "size": metres one picture covers on a puppet (.12), "angle": degrees (0), + wear, color }
//       wear: 0 whole marks, 1 broken at random as a pen does (1); color: what the marks turn the paint towards (#000000; it multiplies, so a mark never gets lighter than the paint).
//     1630 art px are a metre on a puppet. On a ground and a placed thing the marks grow with the strokes of the ink, as the contour does.
//     Only drawing: nothing is sent or saved.
// VI: Họa tiết của bộ mực: hình của vệt mực (nét gạch tính bằng số, hoặc ảnh lặp liền). Chỗ đậm nhạt vẫn do các số của bộ mực. Chỉ là hình, không gửi qua mạng.
public sealed class PNInkPatternDefinition : EveIIdentified
{
    public const float ArtPixelsPerMetre = 1630f;
    public const int MaxImages = 32, MaxPicture = 512, MinPicture = 16;
    public static readonly string[] LineNumbers = { "spacing", "angle", "width", "waver", "light", "wear", "cross", "crossAngle" }, ImageNumbers = { "size", "angle", "wear" };
    // The ordinary hatching: lines across the direction (.8, .6).
    private const double HatchAngle = -53.130102354155979;
    public static (double Default, double Min, double Max) Range(string number, bool lines)
    {
        switch (number)
        {
            case "spacing": return (30, 4, 1000);
            case "angle": return (lines ? HatchAngle : 0, -360, 360);
            case "width": return (.018, .001, .5);
            case "waver": return (.12, 0, 2);
            case "light": return (3, 1, 16);
            case "size": return (.12, .01, 4);
            case "wear": return (1, 0, 1);
            // A second layer of lines, JSON `"cross": { "angle": 70, "below": 0.12 }` (no field or null = none). `cross` = its `below`: paint darker than this (linear brightness) gets it, 0 = none;
            // `crossAngle` = its `angle`: degrees from the first lines.
            case "cross": return (0, 0, 1);
            case "crossAngle": return (70, -180, 180);
            default: throw new ArgumentException("Unknown pattern number " + number);
        }
    }

    public EveId Id { get; }
    public string Description { get; }
    public bool IsLines { get; }
    public PNLookPicture Image { get; }
    public PNLookPicture? LightImage { get; }        // null = the image itself, fainter
    public byte Red { get; }
    public byte Green { get; }
    public byte Blue { get; }
    private readonly Dictionary<string, double> values = new Dictionary<string, double>(StringComparer.Ordinal);
    public IReadOnlyList<string> Numbers => IsLines ? LineNumbers : ImageNumbers;
    public IReadOnlyList<double> Values => Numbers.Select(x => values[x]).ToArray();
    public double Value(string number) => values.TryGetValue(number, out double v) ? v : throw new ArgumentException("A pattern of this kind has no " + number);

    public const double DefaultBelow = .12;
    // A number put into the JSON of a pattern, for tools: `cross` and `crossAngle` are one object there. Put the numbers of a pattern in their order.
    public static void Put(JObject json, string number, double value)
    {
        if (number == "cross") json["cross"] = value > 0 ? new JObject { ["angle"] = Range("crossAngle", true).Default, ["below"] = value } : null;
        else if (number != "crossAngle") json[number] = value;
        else if (json["cross"] is JObject cross) cross["angle"] = value;
    }

    // `json` null = the ordinary hatching.
    public PNInkPatternDefinition(EveId id, JObject json)
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new FormatException("An ink pattern needs a valid id.");
        Id = id; json = json ?? new JObject { ["kind"] = "lines" };
        string Text(string name, string fallback) => json[name] == null ? fallback : json[name].Type == JTokenType.String ? (string)json[name] : throw new FormatException("An ink pattern's " + name + " is a string.");
        string kind = Text("kind", ""); if (kind != "lines" && kind != "image") throw new FormatException("An ink pattern's kind is \"lines\" or \"image\"."); IsLines = kind == "lines";
        foreach (var p in json.Properties())
        {
            if (p.Name == "id" || p.Name == "description" || p.Name == "kind" || p.Name == "color" || !IsLines && (p.Name == "image" || p.Name == "lightImage")) continue;
            if (!Numbers.Contains(p.Name) || p.Name == "crossAngle") throw new FormatException("Unknown field " + p.Name + " of an ink pattern of kind " + kind + ".");
        }
        JObject cross = null;
        if (IsLines && json["cross"] != null && json["cross"].Type != JTokenType.Null)
        {
            cross = json["cross"] as JObject ?? throw new FormatException("An ink pattern's cross is { \"angle\", \"below\" }.");
            foreach (var p in cross.Properties()) if (p.Name != "angle" && p.Name != "below") throw new FormatException("Unknown field " + p.Name + " of an ink pattern's cross.");
        }
        foreach (var name in Numbers)
        {
            var (fallback, min, max) = Range(name, IsLines); var token = json[name]; double v = fallback;
            if (name == "cross") { token = cross?["below"]; if (cross != null) { fallback = v = DefaultBelow; min = .001; } }
            if (name == "crossAngle") token = cross?["angle"];
            if (token != null)
            {
                if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException("Ink pattern " + name + " is a number.");
                v = (double)token; if (double.IsNaN(v) || v < min || v > max) throw new FormatException("Ink pattern " + name + " is " + min + " to " + max + ".");
                if (name == "light" && v != Math.Floor(v)) throw new FormatException("Ink pattern light is a whole number.");
            }
            values[name] = v;
        }
        Description = Text("description", ""); if (Description.Length > PNGroundDefinition.MaxDescription) throw new FormatException("An ink pattern description is at most " + PNGroundDefinition.MaxDescription + " characters.");
        var rgba = PNGroundColor.Parse(Text("color", "#000000"), "ink pattern color"); if (rgba[3] != 255) throw new FormatException("An ink pattern color has no alpha."); Red = rgba[0]; Green = rgba[1]; Blue = rgba[2];
        if (IsLines) return;
        if (json["image"] == null) throw new FormatException("An ink pattern of kind image needs its image.");
        Image = PNPlaceableLook.ParsePicture(json["image"], id.Namespace); if (json["lightImage"] != null) LightImage = PNPlaceableLook.ParsePicture(json["lightImage"], id.Namespace);
    }

    // How a picture of `size` x `size` darkness values joins itself: the mean step over its border against the strongest line of steps inside it (a shape whose edge lies on the border is no seam), the worse of
    // the two directions. Up to about 1 = it repeats without a visible line. It warns, it does not prove: a cut that crosses no mark is not seen.
    public static double Seam(byte[] dark, int size)
    {
        if (dark == null || size < 2 || dark.Length != size * size) throw new ArgumentException("A square picture was expected.");
        double worst = 0;
        foreach (var (along, across) in new[] { (1, size), (size, 1) })
        {
            double Step(int a, int b) { double sum = 0; for (int i = 0; i < size; i++) sum += Math.Abs(dark[a * along + i * across] - dark[b * along + i * across]); return sum / size; }
            double inside = 0; for (int k = 0; k < size - 1; k++) inside = Math.Max(inside, Step(k, k + 1)); worst = Math.Max(worst, (Step(0, size - 1) + 2) / (inside + 2));
        }
        return worst;
    }
    public const double VisibleSeam = 1.5;
    // Why a picture cannot be a pattern, or null.
    public static string Refusal(int width, int height)
        => width != height ? "a pattern picture is square (this one is " + width + " x " + height + ")" : width < MinPicture || width > MaxPicture ? "a pattern picture is " + MinPicture + " to " + MaxPicture + " pixels a side (this one is " + width + ")" : null;
}

public static class PNInkPatternIds
{
    public static readonly EveId Hatch = EveId.Parse("project_n:pattern.hatch");
    // The patterns of the base pack a mod may replace (`base:pattern.*`); published before the JSON is read, as the inks are.
    public static readonly EveId[] Base = { Hatch };
}

public static class PNInkPatterns
{
    public static void PublishBases(EveRegistryHub hub)
    {
        foreach (var id in PNInkPatternIds.Base) hub.InkPatterns().RegisterBase(new EveId("base", id.Path), id, "project_n", compatible: (original, replacement) => true, fromContent: true);
    }
#if UNITY_EDITOR
    // As PNInks.TryOn: the ink editor's unsaved pattern of the ink being edited (null = the registered one).
    public static Func<PNInkDefinition, PNInkPatternDefinition> TryOn;
#endif
    // The pattern of an ink: the pack's replacement when a pack overrides it. Content without the base patterns (a check's own documents) gets the ordinary hatching.
    public static PNInkPatternDefinition Of(EveRegistryHub hub, PNInkDefinition ink)
    {
        if (hub == null) throw new ArgumentNullException(nameof(hub)); if (ink == null) throw new ArgumentNullException(nameof(ink));
#if UNITY_EDITOR
        if (TryOn != null) { var tried = TryOn(ink); if (tried != null) return tried; }
#endif
        var patterns = hub.InkPatterns(); if (patterns.TryGet(ink.Pattern, out _)) return patterns.GetEffective(ink.Pattern);
        if (ink.Pattern != PNInkPatternIds.Hatch) throw new InvalidOperationException("Ink " + ink.Id + " names unregistered pattern " + ink.Pattern + ".");
        return Ordinary(hub);
    }
    // The hatching of this content, for an ink whose own pattern cannot be drawn: never a picture, which could be missing as well.
    public static PNInkPatternDefinition Ordinary(EveRegistryHub hub)
    {
        var patterns = hub.InkPatterns(); if (patterns.TryGet(PNInkPatternIds.Hatch, out _)) { var hatch = patterns.GetEffective(PNInkPatternIds.Hatch); if (hatch.IsLines) return hatch; }
        return ordinary ?? (ordinary = new PNInkPatternDefinition(PNInkPatternIds.Hatch, null));
    }
    private static PNInkPatternDefinition ordinary;
    // The checks that need every registry, for code and JSON alike (PNContentModule.ValidateContent).
    public static void Validate(EveRegistryHub hub)
    {
        foreach (var ink in hub.Inks().Snapshot().Values) if (ink.Pattern != PNInkPatternIds.Hatch && !hub.InkPatterns().TryGet(ink.Pattern, out _)) throw new FormatException("Ink " + ink.Id + " names unregistered pattern " + ink.Pattern + ".");
        int images = hub.InkPatterns().Snapshot().Values.Count(x => !x.IsLines); if (images > PNInkPatternDefinition.MaxImages) throw new FormatException("At most " + PNInkPatternDefinition.MaxImages + " ink patterns can be pictures (" + images + " are registered).");
        foreach (var appearance in hub.Get<PNVisualAppearanceDefinition>().Snapshot().Values)
            if (appearance.Ink.IsValid && appearance.Ink != PNInkIds.Puppet && !hub.Inks().TryGet(appearance.Ink, out _)) throw new FormatException("Appearance " + appearance.Id + " wears unregistered ink " + appearance.Ink + ".");
    }
}
