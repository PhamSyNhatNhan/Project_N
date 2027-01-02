using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The ink of everything that is drawn by hand (Docs/InkPlan.md 3.1): ONE registry `inks` (JSON field of the same name) for puppets, grounds and placed things. An ink is the numbers of the bake
//     (PNInkBake.Preset), a colour and `scale`, which adapts the stroke widths (grounds and placed things multiply it with their own texel density). Any of them may name any ink:
//     a ground in `look.ink` (no field = no ink), a placed thing in `look.ink` (no field = PNInkIds.Placeable, null = none), a puppet in `visualAppearances[].ink` (no field = PNInkIds.Puppet,
//     null = none). The shape of the hatching marks is a registry of its own, `inkPatterns` (PNInkPattern.cs), named by the ink's `pattern`.
//     The base inks are JSON (BaseContent/world/inks.json) and published as `base:ink.*`, so a pack can replace one; readers therefore ask PNInks.Find, never the registry directly.
//     Only drawing: nothing is sent or saved; every machine has the same content, so it draws the same marks.
// VI: Một sổ mực chung cho con rối, nền và vật đặt. Bộ mực gốc khai bằng JSON và công bố `base:ink.*` để gói mod thay được; nơi đọc phải hỏi PNInks.Find.
public sealed class PNInkDefinition : EveIIdentified
{
    public static readonly string[] Numbers = { "paper", "paperScale", "outline", "sketch", "drawn", "dryInk", "hatch", "hatchCoverage", "pigment", "wobble", "loose", "dryFiber", "scale", "pressure" };
    private static readonly double[] Defaults = { .025, 3, .55, .12, 1, .9, .8, 1, .30, .7, .32, .12, 1, 0 };
    // `scale` and `paperScale` multiply, so they are above 0; `pressure` is a share: how much the hand presses harder and lighter along the contour (0 = an even line).
    public static double Most(string number) => number == "scale" || number == "paperScale" ? 64 : number == "pressure" ? 1 : 4;
    public EveId Id { get; }
    public string Description { get; }
    private readonly double[] values;
    public double Value(string name) { int i = Array.IndexOf(Numbers, name); if (i < 0) throw new ArgumentException("Unknown ink number " + name); return values[i]; }
    public IReadOnlyList<double> Values => values;
    public byte InkRed { get; }
    public byte InkGreen { get; }
    public byte InkBlue { get; }
    public byte InkAlpha { get; }
    public EveId Pattern { get; }                   // the shape of the hatching marks (registry `inkPatterns`, PNInkPattern.cs)

    // `json` null or a field left out = the default of that number (the puppets' ink).
    public PNInkDefinition(EveId id, JObject json)
    {
        if (!id.IsValid || id.ToString().Length > PNGroundDefinition.MaxText) throw new FormatException("An ink needs a valid id.");
        Id = id; values = (double[])Defaults.Clone();
        json = json ?? new JObject();
        foreach (var p in json.Properties())
        {
            if (p.Name == "id" || p.Name == "description" || p.Name == "color" || p.Name == "pattern") continue;
            int i = Array.IndexOf(Numbers, p.Name);
            if (i < 0) throw new FormatException("Unknown ink field " + p.Name + ".");
            if (p.Value.Type != JTokenType.Integer && p.Value.Type != JTokenType.Float) throw new FormatException("Ink " + p.Name + " is a number.");
            double v = (double)p.Value;
            bool scaleLike = p.Name == "paperScale" || p.Name == "scale"; double most = Most(p.Name);
            if (double.IsNaN(v) || v > most || (scaleLike ? v <= 0 : v < 0)) throw new FormatException("Ink " + p.Name + " is " + (scaleLike ? "above 0 and at most " : "0 to ") + most + ".");
            values[i] = v;
        }
        Description = json["description"] == null ? "" : json["description"].Type == JTokenType.String ? (string)json["description"] : throw new FormatException("An ink description is a string.");
        if (Description.Length > PNGroundDefinition.MaxDescription) throw new FormatException("An ink description is at most " + PNGroundDefinition.MaxDescription + " characters.");
        var color = json["color"] == null ? "#291f33" : json["color"].Type == JTokenType.String ? (string)json["color"] : throw new FormatException("An ink color is a string.");
        var rgba = PNGroundColor.Parse(color, "ink color");
        if (json["pattern"] == null) Pattern = PNInkPatternIds.Hatch;
        else Pattern = json["pattern"].Type == JTokenType.String && EveId.TryParse((string)json["pattern"], out var pattern) ? pattern : throw new FormatException("An ink pattern is the id of an ink pattern.");
        InkRed = rgba[0]; InkGreen = rgba[1]; InkBlue = rgba[2]; InkAlpha = rgba[3];
    }
}

public static class PNInkIds
{
    public static readonly EveId Puppet = EveId.Parse("project_n:ink.puppet"), Placeable = EveId.Parse("project_n:ink.placeable"), PlaceableLarge = EveId.Parse("project_n:ink.placeable_large"),
        GroundLight = EveId.Parse("project_n:ink.ground_light"), GroundMedium = EveId.Parse("project_n:ink.ground_medium"), GroundStrong = EveId.Parse("project_n:ink.ground_strong");
    // The inks of the base pack a mod may replace (`base:ink.*`). They are JSON, so the concept is published before the definition is read (PublishBases).
    public static readonly EveId[] Base = { Puppet, Placeable, PlaceableLarge, GroundLight, GroundMedium, GroundStrong };
}

public static class PNInks
{
    public static void PublishBases(EveRegistryHub hub)
    {
        foreach (var id in PNInkIds.Base) hub.Inks().RegisterBase(new EveId("base", id.Path), id, "project_n", compatible: (original, replacement) => true, fromContent: true);
    }
#if UNITY_EDITOR
    // The ink editor (Docs/InkPlan.md 3.6) asks the game's own loaders for a picture with numbers that are not saved yet: what it answers for an id is used instead of the registered ink (null = the
    // registered one). Set only around such a load, never left set, and not part of a build.
    public static Func<EveId, PNInkDefinition> TryOn;
#endif
    // The ink behind an id: the pack's replacement when a pack overrides it. False when no such ink is registered.
    public static bool TryFind(EveRegistryHub hub, EveId id, out PNInkDefinition ink)
    {
#if UNITY_EDITOR
        if (TryOn != null && id.IsValid && (ink = TryOn(id)) != null) return true;
#endif
        ink = null; var inks = hub.Inks();
        if (!id.IsValid || !inks.TryGet(id, out _)) return false;
        ink = inks.GetEffective(id); return true;
    }
    // What a puppet wears. Its own ink, else the ink of all puppets.
    public static PNInkDefinition Of(EveRegistryHub hub, PNVisualAppearanceDefinition appearance)
        => !appearance.Ink.IsValid ? None : appearance.Ink == PNInkIds.Puppet ? Puppet(hub) : TryFind(hub, appearance.Ink, out var ink) ? ink : throw new InvalidOperationException("Appearance " + appearance.Id + " wears unregistered ink " + appearance.Ink + ".");
    // `"ink": null` on a puppet: every mark at 0, so a page of it holds the plain pictures. Not registered.
    public static readonly PNInkDefinition None = new PNInkDefinition(EveId.Parse("project_n:ink.none"), new JObject(PNInkDefinition.Numbers.Where(x => x != "scale" && x != "paperScale").Select(x => new JProperty(x, 0))));
    // What puppets without an ink of their own are inked with. Content without the base inks (a check's own documents) gets the default numbers, which are the same.
    public static PNInkDefinition Puppet(EveRegistryHub hub) => TryFind(hub, PNInkIds.Puppet, out var ink) ? ink : new PNInkDefinition(PNInkIds.Puppet, null);
}

// EN: JSON `extensions.project_n.inks`: [ { "id", "description", "color", "pattern", the numbers of PNInkDefinition.Numbers } ] and `inkPatterns` (PNInkPattern.cs). Parsed into a pending dictionary, committed with the batch; ids belong to the pack.
// VI: JSON `inks`: parse vào từ điển chờ, commit cùng batch; mã thuộc gói.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] InkFields = { "inks", "inkPatterns" };
    private readonly Dictionary<EveId, PNInkDefinition> inks = new Dictionary<EveId, PNInkDefinition>();
    private readonly Dictionary<EveId, PNInkPatternDefinition> inkPatterns = new Dictionary<EveId, PNInkPatternDefinition>();
    private void ParseInks(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["inkPatterns"]))
        {
            var obj = Object(token); var id = Owned(String(obj, "id"), document);
            if (inkPatterns.ContainsKey(id) || hub.InkPatterns().TryGet(id, out _)) throw new FormatException("Duplicate ink pattern " + id);
            inkPatterns.Add(id, new PNInkPatternDefinition(id, obj));
        }
        foreach (var token in Array(root["inks"]))
        {
            var obj = Object(token); var id = Owned(String(obj, "id"), document);
            if (inks.ContainsKey(id) || hub.Inks().TryGet(id, out _)) throw new FormatException("Duplicate ink " + id);
            var ink = new PNInkDefinition(id, obj); if (obj["pattern"] != null) Reference(ink.Pattern, document, hub.InkPatterns()); inks.Add(id, ink);
        }
    }
    private void CommitInks() { foreach (var x in inkPatterns.Values) hub.InkPatterns().Register(x); foreach (var x in inks.Values) hub.Inks().Register(x); }
}
