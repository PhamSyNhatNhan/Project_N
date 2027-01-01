using System;
using EveEngine;
using Newtonsoft.Json.Linq;

public enum PNBackdropPieceKind { Flat, Facing, Ring }
public enum PNBackdropLayer { Under, Floor }

// EN: One picture of a map's backdrop (PNMapBackdrop `pieces`, Docs/FirstMapRoomPlan.md): scenery nobody can touch, drawn by every machine from its own clock. Positions are world metres; pieces of one layer are drawn in the
//     order they are listed, after the sky. Fields of every piece:
//       `kind`   "flat" = lies level, north up; "facing" = stands facing the camera; "ring" = a strip laid in a circle, left edge at the north, running clockwise, top of the picture outward.
//       `image`  "pack:path.png".   `at` [x, y, z], the middle.   `layer` "under" (default: behind the map's ground) or "floor" (over it, under everything that stands on it).
//       `tint`   "#RRGGBB" or "#RRGGBBAA", default white.   `light` true = adds its light instead of covering.   `beyond` 0 to 1, default 1: its brightness outside the backdrop's `about.clear` circle (for what lies under a glass floor).
//     Flat and facing: `size` [width, height].   Ring: `radius` (of the strip's middle line), `width`, `repeats` (pictures round the circle), `tilt` (metres the north end is raised and the south end lowered), `facing` (the strip faces the camera).
//     Flat pieces and level rings may turn: `turn` { "degrees" (clockwise each time), "seconds" (default 1), "phase" (degrees at the start), "steps" (true = jumps like the hand of a clock) }.
// VI: Một hình của cảnh ngoài sàn: nằm phẳng, đứng quay về máy quay, hoặc dải ảnh uốn thành vòng; có thể quay đều hay nhích từng nhịp. Chỉ là hình, mỗi máy tự vẽ.
public sealed class PNMapBackdropPiece
{
    public const double MaxSize = 64, MaxHeight = 64, MaxDegrees = 360, MinSeconds = .1, MaxSeconds = 3600;
    public const int MaxRepeats = 256;
    private static readonly string[] Common = { "kind", "image", "at", "layer", "tint", "light", "beyond" }, Plane = { "size" }, Round = { "radius", "width", "repeats", "tilt", "facing" }, TurnFields = { "degrees", "seconds", "phase", "steps" };

    public PNBackdropPieceKind Kind { get; }
    public PNBackdropLayer Layer { get; }
    public PNLookPicture Image { get; }
    public double X { get; }
    public double Y { get; }
    public double Z { get; }
    public double Width { get; }      // flat, facing: the picture's width; ring: the strip's
    public double Height { get; }     // flat, facing
    public double Radius { get; }
    public int Repeats { get; }
    public double Tilt { get; }
    public bool FacesCamera { get; }
    public bool Light { get; }
    public double Beyond { get; } = 1;
    public uint Tint { get; } = 0xFFFFFFFF;   // RRGGBBAA
    public bool Turns { get; }
    public double TurnDegrees { get; }
    public double TurnSeconds { get; } = 1;
    public double TurnPhase { get; }
    public bool TurnSteps { get; }

    public PNMapBackdropPiece(JToken token)
    {
        var o = token as JObject ?? throw new FormatException("A backdrop's piece is an object.");
        switch (PNMapBackdrop.Text(o["kind"], "piece.kind"))
        {
            case "flat": Kind = PNBackdropPieceKind.Flat; break;
            case "facing": Kind = PNBackdropPieceKind.Facing; break;
            case "ring": Kind = PNBackdropPieceKind.Ring; break;
            default: throw new FormatException("A backdrop's piece is flat, facing or ring.");
        }
        bool ring = Kind == PNBackdropPieceKind.Ring; var own = ring ? Round : Plane;
        foreach (var p in o.Properties()) if (p.Name != "turn" && Array.IndexOf(Common, p.Name) < 0 && Array.IndexOf(own, p.Name) < 0) throw new FormatException("A " + o["kind"] + " piece of a backdrop has no field " + p.Name + ".");
        Image = PNMapBackdrop.Picture(o["image"], "piece.image");
        var at = Numbers(o["at"], 3, "piece.at", PNMapBackdrop.MaxMetres); X = at[0]; Y = at[1]; Z = at[2]; if (Math.Abs(Y) > MaxHeight) throw new FormatException("A backdrop's piece lies within " + MaxHeight + " m of the floor.");
        if (o["layer"] != null) { string layer = PNMapBackdrop.Text(o["layer"], "piece.layer"); Layer = layer == "under" ? PNBackdropLayer.Under : layer == "floor" ? PNBackdropLayer.Floor : throw new FormatException("A backdrop's piece.layer is under or floor."); }
        Light = Flag(o, "light"); if (o["beyond"] != null) Beyond = Between(o["beyond"], "piece.beyond", 0, 1);
        if (o["tint"] != null) Tint = Colour(PNMapBackdrop.Text(o["tint"], "piece.tint"));
        if (ring)
        {
            Radius = Between(o["radius"], "piece.radius", .05, MaxSize); Width = Between(o["width"], "piece.width", .005, 2 * Radius); Tilt = o["tilt"] == null ? 0 : Between(o["tilt"], "piece.tilt", -MaxHeight, MaxHeight); FacesCamera = Flag(o, "facing");
            if (o["repeats"]?.Type != JTokenType.Integer || (long)o["repeats"] < 1 || (long)o["repeats"] > MaxRepeats) throw new FormatException("A backdrop's piece.repeats is a whole number from 1 to " + MaxRepeats + "."); Repeats = (int)o["repeats"];
        }
        else { var size = Numbers(o["size"], 2, "piece.size", MaxSize); if (!(size[0] > 0) || !(size[1] > 0)) throw new FormatException("A backdrop's piece.size is above 0."); Width = size[0]; Height = size[1]; }
        if (o["turn"] == null) return;
        if (Kind == PNBackdropPieceKind.Facing || FacesCamera || Tilt != 0) throw new FormatException("Only a level piece of a backdrop turns.");
        var turn = o["turn"] as JObject ?? throw new FormatException("A backdrop's piece.turn is an object.");
        foreach (var p in turn.Properties()) if (Array.IndexOf(TurnFields, p.Name) < 0) throw new FormatException("A backdrop's piece.turn has no field " + p.Name + ".");
        Turns = true; TurnDegrees = Between(turn["degrees"], "piece.turn.degrees", -MaxDegrees, MaxDegrees); if (turn["seconds"] != null) TurnSeconds = Between(turn["seconds"], "piece.turn.seconds", MinSeconds, MaxSeconds);
        if (turn["phase"] != null) TurnPhase = Between(turn["phase"], "piece.turn.phase", -MaxDegrees, MaxDegrees); TurnSteps = Flag(turn, "steps");
    }

    // Degrees clockwise at a moment. A step takes about a fifth of a second and swings back a little, as a clock's hand does; the same in every piece, so wheels in mesh stay so.
    public double DegreesAt(double seconds)
    {
        if (!Turns) return 0; double beats = seconds / TurnSeconds;
        if (TurnSteps) { double whole = Math.Floor(beats), part = (beats - whole) * TurnSeconds; beats = whole + 1 - Math.Exp(-part * 15) * Math.Cos(part * 26); }
        return Math.IEEERemainder(TurnPhase + Math.IEEERemainder(beats * TurnDegrees, 360), 360);
    }

    private static bool Flag(JObject o, string field) => o[field] != null && (o[field].Type == JTokenType.Boolean ? (bool)o[field] : throw new FormatException("A backdrop's piece." + field + " is true or false."));
    private static double Between(JToken token, string field, double low, double high) { double v = PNMapBackdrop.Number(token, field); return v >= low && v <= high ? v : throw new FormatException("A backdrop's " + field + " is " + low + " to " + high + "."); }
    private static double[] Numbers(JToken token, int count, string field, double limit)
    {
        var a = token as JArray; if (a == null || a.Count != count) throw new FormatException("A backdrop's " + field + " is " + count + " numbers."); var r = new double[count];
        for (int i = 0; i < count; i++) r[i] = Between(a[i], field, -limit, limit); return r;
    }
    private static uint Colour(string text)
    {
        if (text.Length == 7 || text.Length == 9) if (text[0] == '#' && uint.TryParse(text.Substring(1), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out uint v)) return text.Length == 9 ? v : v << 8 | 0xFF;
        throw new FormatException("A backdrop's piece.tint is #RRGGBB or #RRGGBBAA.");
    }

    public JObject ToJson()
    {
        bool ring = Kind == PNBackdropPieceKind.Ring; var o = new JObject { ["kind"] = Kind.ToString().ToLowerInvariant(), ["image"] = Image.ToString(), ["at"] = new JArray(X, Y, Z) };
        if (Layer != PNBackdropLayer.Under) o["layer"] = "floor"; if (Tint != 0xFFFFFFFF) o["tint"] = "#" + Tint.ToString("X8"); if (Light) o["light"] = true; if (Beyond != 1) o["beyond"] = Beyond;
        if (ring) { o["radius"] = Radius; o["width"] = Width; o["repeats"] = Repeats; if (Tilt != 0) o["tilt"] = Tilt; if (FacesCamera) o["facing"] = true; } else o["size"] = new JArray(Width, Height);
        if (Turns) { var t = new JObject { ["degrees"] = TurnDegrees }; if (TurnSeconds != 1) t["seconds"] = TurnSeconds; if (TurnPhase != 0) t["phase"] = TurnPhase; if (TurnSteps) t["steps"] = true; o["turn"] = t; }
        return o;
    }
}
