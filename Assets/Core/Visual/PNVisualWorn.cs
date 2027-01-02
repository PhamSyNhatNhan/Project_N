using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: A solid thing a puppet wears (a clock behind the head, a halo), declared in content: `extensions.project_n.visualWorn`, named by an appearance's `worn` list (at most MaxPerPuppet). It is real 3D made of flat rings and plates, drawn
//     behind the puppet with the same ink and paper, and turns round with the wearer. Presentation only, every machine draws its own; no hitbox, nothing sent.
//       { "id", "description", "socket": the place on the rig it hangs at, "offset": [back, up, behind] metres from it ("back" = towards the wearer's back, "behind" = away from the camera),
//         "tilt": [pitch, yaw, roll] degrees for a wearer facing right (yaw and roll are mirrored facing left), "size": metres of one unit, "ink": metres of the outline (.0017), "sway": 0..2 how much it lags and leans (1),
//         "groups": [ { "angle": degrees clockwise (0), "turn": degrees clockwise a second (0), "parts": [ ... ] } ] }
//     A part, in units, seen from the front, y up; `front` < `back` are its two faces along the view (0 = the middle of the thing):
//       { "shape": "ring", "inner", "outer", "front", "back", "color", "steps" (64) }            inner 0 = a full disc
//       { "shape": "bar",  "from", "to", "width", "across" (0), "angle" (0), ... }               a straight bar from one distance to another, moved sideways by `across` (clockwise side positive)
//       { "shape": "dart", "from", "waist", "to", "width", "angle" (0), ... }                    a long diamond, widest at `waist`
// VI: Món đồ 3D con rối đeo (đồng hồ sau đầu, vòng sáng), khai bằng JSON, appearance gọi tên trong `worn`. Chỉ là hình, mỗi máy tự vẽ.
public enum PNVisualWornShape { Ring, Bar, Dart }

public sealed class PNVisualWornPart
{
    public PNVisualWornShape Shape { get; } public float Inner { get; } public float Outer { get; } public float Waist { get; } public float Width { get; } public float Across { get; } public float Angle { get; }
    public float Front { get; } public float Back { get; } public PNVisualColor Color { get; } public int Steps { get; }
    // ring: inner and outer radius; bar and dart: from and to
    public PNVisualWornPart(PNVisualWornShape shape, float inner, float outer, float front, float back, PNVisualColor color, int steps = 64, float width = 0, float across = 0, float angle = 0, float waist = 0)
    {
        const float M = PNVisualWornDefinition.MaxUnits; bool ring = shape == PNVisualWornShape.Ring; string a = ring ? "inner" : "from", b = ring ? "outer" : "to";
        Shape = shape; Inner = PNVisualLimits.InRange(inner, ring ? 0 : -M, M, "worn part " + a); Outer = PNVisualLimits.InRange(outer, ring ? 0 : -M, M, "worn part " + b); if (!(Outer > Inner)) throw new FormatException("a worn part's " + b + " is above its " + a + ".");
        Front = PNVisualLimits.InRange(front, -M, M, "worn part front"); Back = PNVisualLimits.InRange(back, -M, M, "worn part back"); if (!(Back > Front)) throw new FormatException("a worn part's back is above its front.");
        Color = color; if (color.A < 1f) throw new FormatException("a worn part's colour is solid (#RRGGBB).");
        if (steps < 8 || steps > PNVisualWornDefinition.MaxSteps) throw new FormatException("a worn ring's steps are 8 to " + PNVisualWornDefinition.MaxSteps + "."); Steps = steps; Angle = PNVisualLimits.InRange(angle, -360, 360, "worn part angle");
        if (ring) return;
        Width = PNVisualLimits.InRange(width, .001f, M, "worn part width"); Across = PNVisualLimits.InRange(across, -M, M, "worn part across"); Waist = waist;
        if (shape == PNVisualWornShape.Dart && !(waist > inner && waist < outer)) throw new FormatException("a worn dart's waist lies between its from and to.");
    }
}

public sealed class PNVisualWornGroup
{
    public float Angle { get; } public float Turn { get; } public IReadOnlyList<PNVisualWornPart> Parts { get; }
    public PNVisualWornGroup(float angle, float turn, IEnumerable<PNVisualWornPart> parts)
    {
        Angle = PNVisualLimits.InRange(angle, -360, 360, "worn group angle"); Turn = PNVisualLimits.InRange(turn, -720, 720, "worn group turn"); Parts = (parts ?? Enumerable.Empty<PNVisualWornPart>()).ToArray();
        if (Parts.Count == 0) throw new FormatException("a worn group needs parts.");
    }
    // Clockwise degrees at a moment, kept small so a long session stays smooth.
    public float DegreesAt(double seconds) => (float)Math.IEEERemainder(Angle + Math.IEEERemainder(seconds * Turn, 360), 360);
}

public sealed class PNVisualWornDefinition : EveIIdentified
{
    public const int MaxRegistry = 256, MaxPerPuppet = 4, MaxGroups = 8, MaxParts = 64, MaxSteps = 128;
    public const float MaxUnits = 16, MaxSize = 4, MaxOffset = 4;
    public EveId Id { get; } public string Description { get; } public string Socket { get; }
    public float OffsetBack { get; } public float OffsetUp { get; } public float OffsetBehind { get; } public float Pitch { get; } public float Yaw { get; } public float Roll { get; }
    public float Size { get; } public float Ink { get; } public float Sway { get; } public IReadOnlyList<PNVisualWornGroup> Groups { get; }
    public PNVisualWornDefinition(EveId id, string description, string socket, float[] offset, float[] tilt, float size, float ink, float sway, IEnumerable<PNVisualWornGroup> groups)
    {
        if (!id.IsValid) throw new FormatException("a worn thing needs an id.");
        float[] Three(float[] v, float limit, string what) { if (v == null) return new float[3]; if (v.Length != 3) throw new FormatException("worn " + id + " " + what + " is three numbers."); foreach (float x in v) PNVisualLimits.InRange(x, -limit, limit, "worn " + what); return v; }
        Id = id; Description = description ?? ""; Socket = PNVisualLimits.Name(socket, "worn socket"); var o = Three(offset, MaxOffset, "offset"); OffsetBack = o[0]; OffsetUp = o[1]; OffsetBehind = o[2]; var t = Three(tilt, 180, "tilt"); Pitch = t[0]; Yaw = t[1]; Roll = t[2];
        Size = PNVisualLimits.InRange(size, .005f, MaxSize, "worn size"); Ink = PNVisualLimits.InRange(ink, 0, .05f, "worn ink"); Sway = PNVisualLimits.InRange(sway, 0, 2, "worn sway"); Groups = (groups ?? Enumerable.Empty<PNVisualWornGroup>()).ToArray();
        if (Groups.Count == 0 || Groups.Count > MaxGroups) throw new FormatException("worn " + id + " has 1 to " + MaxGroups + " groups."); if (Groups.Sum(x => x.Parts.Count) > MaxParts) throw new FormatException("worn " + id + " has more than " + MaxParts + " parts.");
    }
}

// JSON of the worn things; the rules are those of the other Visual JSON (unknown fields refused, limits refused, never clamped).
public sealed partial class PNBuffContentBatch
{
    private readonly Dictionary<EveId, PNVisualWornDefinition> visualWorn = new Dictionary<EveId, PNVisualWornDefinition>();
    private IEnumerable<EveIIdentified> VisualWornDefinitions => visualWorn.Values;
    private void CommitVisualWorn() { foreach (var d in visualWorn.Values) hub.GetOrCreate<PNVisualWornDefinition>().Register(d); }
    private void ParseVisualWorn(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["visualWorn"]))
        {
            var registry = hub.GetOrCreate<PNVisualWornDefinition>(); AddVisual(visualWorn, ParseWorn(Object(token), document), registry);
            if (visualWorn.Count + registry.Snapshot().Count > PNVisualWornDefinition.MaxRegistry) throw new FormatException("Too many worn things (" + PNVisualWornDefinition.MaxRegistry + ").");
        }
    }
    private static PNVisualWornDefinition ParseWorn(JObject obj, EveContentExtensionDocument document)
    {
        Fields(obj, "id", "description", "socket", "offset", "tilt", "size", "ink", "sway", "groups");
        float[] Numbers(string field) => obj[field] == null ? null : Array(obj[field]).Select(x => Num(x, "worn " + field)).ToArray();
        return new PNVisualWornDefinition(Owned(String(obj, "id"), document), obj["description"] == null ? "" : String(obj, "description"), String(obj, "socket"), Numbers("offset"), Numbers("tilt"), Float(obj, "size"), Float(obj, "ink", .0017f), Float(obj, "sway", 1f),
            Array(obj["groups"]).Select(t => { var g = Object(t); Fields(g, "angle", "turn", "parts"); return new PNVisualWornGroup(Float(g, "angle", 0), Float(g, "turn", 0), Array(g["parts"]).Select(x => ParseWornPart(Object(x)))); }));
    }
    private static PNVisualWornPart ParseWornPart(JObject p)
    {
        if (p["shape"] == null) throw new FormatException("a worn part needs a shape."); var shape = EnumOf(p, "shape", PNVisualWornShape.Ring); var color = PNVisualColor.Parse(String(p, "color"));
        if (shape == PNVisualWornShape.Ring) { Fields(p, "shape", "inner", "outer", "front", "back", "color", "steps"); return new PNVisualWornPart(shape, Float(p, "inner"), Float(p, "outer"), Float(p, "front"), Float(p, "back"), color, Integer(p, "steps", 64)); }
        bool dart = shape == PNVisualWornShape.Dart; if (dart) Fields(p, "shape", "from", "waist", "to", "width", "angle", "front", "back", "color"); else Fields(p, "shape", "from", "to", "width", "across", "angle", "front", "back", "color");
        return new PNVisualWornPart(shape, Float(p, "from"), Float(p, "to"), Float(p, "front"), Float(p, "back"), color, 64, Float(p, "width"), dart ? 0 : Float(p, "across", 0), Float(p, "angle", 0), dart ? Float(p, "waist") : 0);
    }
}
