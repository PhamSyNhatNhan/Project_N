using System;
using EveEngine;
using Newtonsoft.Json.Linq;

public enum PNBackdropPieceKind { Flat, Facing, Ring, Wall }
public enum PNBackdropLayer { Under, Floor, Stand }

// EN: One picture of a map's backdrop (PNMapBackdrop `pieces`, Docs/FirstMapRoomPlan.md): scenery nobody can touch, drawn by every machine from its own clock. Positions are world metres; pieces of one layer are drawn in the
//     order they are listed, after the sky. Fields of every piece:
//       `kind`   "flat" = lies level, north up; "facing" = stands facing the camera; "ring" = a strip laid in a circle, left edge at the north, running clockwise, top of the picture outward.
//       `image`  "pack:path.png".   `at` [x, y, z], the middle.   `layer` "under" (default: behind the map's ground) or "floor" (over it, under everything that stands on it).
//       `tint`   "#RRGGBB" or "#RRGGBBAA", default white.   `light` true = adds its light instead of covering.   `beyond` 0 to 1, default 1: its brightness outside the backdrop's `about.clear` circle (for what lies under a glass floor).
//     Flat and facing: `size` [width, height].   Ring: `radius` (of the strip's middle line), `width`, `repeats` (pictures round the circle), `tilt` (metres the north end is raised and the south end lowered), `facing` (the strip faces the camera).
//     Wall: an upright strip bent round `at` (its foot): `radius`, `height`, `arc` [from, to] in degrees clockwise from the north, `foot` the radius of its lower edge (default: the same); the picture runs once along it, from `from` to `to`.
//     `layer` "stand": among the things and characters, drawn before the characters; with `solid` true it also hides what is behind it (its own depth where the picture covers more than half).
//     `pearl` true = a light of its own that drifts in colour round the middle; `veil` true (walls) = threads of falling light instead of the picture. Facing: `pivot` [x, y] the point of the picture (0 to 1 from its lower left) that is at `at`, default its middle.
//     Any but a ring may float: `bob` { "metres", "seconds", "phase" (degrees) }. Facing: `swing` { "degrees", "seconds", "phase" } about its pivot; `rise` { "metres", "seconds", "phase" } = climbs again and again, fading in and out.
//     A placeable's `pieces` are the same pictures, `at` counted from the middle of the thing (Docs/PlaceablePlan.md).
//     Flat pieces and level rings may turn: `turn` { "degrees" (clockwise each time), "seconds" (default 1), "phase" (degrees at the start), "steps" (true = jumps like the hand of a clock) }.
// VI: Một hình của cảnh ngoài sàn: nằm phẳng, đứng quay về máy quay, hoặc dải ảnh uốn thành vòng; có thể quay đều hay nhích từng nhịp. Chỉ là hình, mỗi máy tự vẽ.
public sealed class PNMapBackdropPiece
{
    public const double MaxSize = 64, MaxHeight = 64, MaxDegrees = 360, MinSeconds = .1, MaxSeconds = 3600;
    public const int MaxRepeats = 256;
    private static readonly string[] Common = { "kind", "image", "at", "layer", "tint", "light", "beyond", "solid", "pearl" }, Plane = { "size", "pivot" }, Round = { "radius", "width", "repeats", "tilt", "facing" }, Upright = { "radius", "height", "arc", "foot", "veil" }, Waves = { "bob", "swing", "rise" }, TurnFields = { "degrees", "seconds", "phase", "steps" };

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
    public bool Solid { get; }
    public bool Pearl { get; }
    public bool Veil { get; }
    public double PivotX { get; } = .5;
    public double PivotY { get; } = .5;
    public double Foot { get; }       // wall: the radius of the lower edge
    public double ArcFrom { get; }
    public double ArcTo { get; }
    public Wave Bob { get; }
    public Wave Swing { get; }
    public Wave Rise { get; }
    public bool Moves => Bob.On || Swing.On || Rise.On;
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
            case "wall": Kind = PNBackdropPieceKind.Wall; break;
            default: throw new FormatException("A backdrop's piece is flat, facing, ring or wall.");
        }
        bool ring = Kind == PNBackdropPieceKind.Ring; bool wall = Kind == PNBackdropPieceKind.Wall; var own = ring ? Round : wall ? Upright : Plane;
        foreach (var p in o.Properties()) if (p.Name != "turn" && Array.IndexOf(Waves, p.Name) < 0 && Array.IndexOf(Common, p.Name) < 0 && Array.IndexOf(own, p.Name) < 0) throw new FormatException("A " + o["kind"] + " piece of a backdrop has no field " + p.Name + ".");
        Image = PNMapBackdrop.Picture(o["image"], "piece.image");
        var at = Numbers(o["at"], 3, "piece.at", PNMapBackdrop.MaxMetres); X = at[0]; Y = at[1]; Z = at[2]; if (Math.Abs(Y) > MaxHeight) throw new FormatException("A backdrop's piece lies within " + MaxHeight + " m of the floor.");
        if (o["layer"] != null) { string layer = PNMapBackdrop.Text(o["layer"], "piece.layer"); Layer = layer == "under" ? PNBackdropLayer.Under : layer == "floor" ? PNBackdropLayer.Floor : layer == "stand" ? PNBackdropLayer.Stand : throw new FormatException("A backdrop's piece.layer is under, floor or stand."); }
        Solid = Flag(o, "solid"); Pearl = Flag(o, "pearl"); Veil = Flag(o, "veil"); if (Solid && Layer != PNBackdropLayer.Stand) throw new FormatException("Only a piece of the layer stand is solid.");
        Bob = WaveOf(o, "bob", "metres", MaxHeight); Swing = WaveOf(o, "swing", "degrees", 180); Rise = WaveOf(o, "rise", "metres", MaxHeight);
        if (ring && Moves || (Swing.On || Rise.On) && Kind != PNBackdropPieceKind.Facing) throw new FormatException("A ring does not float, and only a facing piece swings or rises.");
        Light = Flag(o, "light"); if (o["beyond"] != null) Beyond = Between(o["beyond"], "piece.beyond", 0, 1);
        if (o["tint"] != null) Tint = Colour(PNMapBackdrop.Text(o["tint"], "piece.tint"));
        if (ring)
        {
            Radius = Between(o["radius"], "piece.radius", .05, MaxSize); Width = Between(o["width"], "piece.width", .005, 2 * Radius); Tilt = o["tilt"] == null ? 0 : Between(o["tilt"], "piece.tilt", -MaxHeight, MaxHeight); FacesCamera = Flag(o, "facing");
            if (o["repeats"]?.Type != JTokenType.Integer || (long)o["repeats"] < 1 || (long)o["repeats"] > MaxRepeats) throw new FormatException("A backdrop's piece.repeats is a whole number from 1 to " + MaxRepeats + "."); Repeats = (int)o["repeats"];
        }
        else if (wall)
        {
            Radius = Between(o["radius"], "piece.radius", .05, MaxSize); Height = Between(o["height"], "piece.height", .005, MaxHeight); Foot = o["foot"] == null ? Radius : Between(o["foot"], "piece.foot", .05, MaxSize);
            var arc = Numbers(o["arc"], 2, "piece.arc", 360); ArcFrom = arc[0]; ArcTo = arc[1]; if (!(ArcTo > ArcFrom) || ArcTo - ArcFrom > 360) throw new FormatException("A backdrop's piece.arc goes clockwise, at most once round.");
        }
        else { if (o["pivot"] != null) { if (Kind != PNBackdropPieceKind.Facing) throw new FormatException("Only a facing piece of a backdrop has a pivot."); var p = Numbers(o["pivot"], 2, "piece.pivot", 2); PivotX = p[0]; PivotY = p[1]; } var size = Numbers(o["size"], 2, "piece.size", MaxSize); if (!(size[0] > 0) || !(size[1] > 0)) throw new FormatException("A backdrop's piece.size is above 0."); Width = size[0]; Height = size[1]; }
        if (o["turn"] == null) return;
        if (Kind == PNBackdropPieceKind.Facing || wall || FacesCamera || Tilt != 0) throw new FormatException("Only a level piece of a backdrop turns.");
        var turn = o["turn"] as JObject ?? throw new FormatException("A backdrop's piece.turn is an object.");
        foreach (var p in turn.Properties()) if (Array.IndexOf(TurnFields, p.Name) < 0) throw new FormatException("A backdrop's piece.turn has no field " + p.Name + ".");
        Turns = true; TurnDegrees = Between(turn["degrees"], "piece.turn.degrees", -MaxDegrees, MaxDegrees); if (turn["seconds"] != null) TurnSeconds = Between(turn["seconds"], "piece.turn.seconds", MinSeconds, MaxSeconds);
        if (turn["phase"] != null) TurnPhase = Between(turn["phase"], "piece.turn.phase", -MaxDegrees, MaxDegrees); TurnSteps = Flag(turn, "steps");
    }

    // A slow coming and going: how far, how long one round takes, where in the round it starts (degrees).
    public readonly struct Wave
    {
        public readonly double Size, Seconds, Phase; public bool On => Size != 0;
        public Wave(double size, double seconds, double phase) { Size = size; Seconds = seconds; Phase = phase; }
        public double Share(double time) { double u = time / Seconds + Phase / 360; return u - Math.Floor(u); }
        public double At(double time) => On ? Size * Math.Sin(2 * Math.PI * Share(time)) : 0;
    }
    private static Wave WaveOf(JObject piece, string field, string size, double limit)
    {
        if (piece[field] == null) return default; var o = piece[field] as JObject ?? throw new FormatException("A backdrop's piece." + field + " is an object.");
        foreach (var p in o.Properties()) if (p.Name != size && p.Name != "seconds" && p.Name != "phase") throw new FormatException("A backdrop's piece." + field + " has no field " + p.Name + ".");
        return new Wave(Between(o[size], "piece." + field + "." + size, -limit, limit), Between(o["seconds"], "piece." + field + ".seconds", MinSeconds, MaxSeconds), o["phase"] == null ? 0 : Between(o["phase"], "piece." + field + ".phase", -MaxDegrees, MaxDegrees));
    }
    private static JObject Json(Wave wave, string size) { var o = new JObject { [size] = wave.Size, ["seconds"] = wave.Seconds }; if (wave.Phase != 0) o["phase"] = wave.Phase; return o; }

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
        if (Layer != PNBackdropLayer.Under) o["layer"] = Layer == PNBackdropLayer.Floor ? "floor" : "stand"; if (Solid) o["solid"] = true; if (Pearl) o["pearl"] = true; if (Tint != 0xFFFFFFFF) o["tint"] = "#" + Tint.ToString("X8"); if (Light) o["light"] = true; if (Beyond != 1) o["beyond"] = Beyond;
        if (ring) { o["radius"] = Radius; o["width"] = Width; o["repeats"] = Repeats; if (Tilt != 0) o["tilt"] = Tilt; if (FacesCamera) o["facing"] = true; }
        else if (Kind == PNBackdropPieceKind.Wall) { o["radius"] = Radius; o["height"] = Height; o["arc"] = new JArray(ArcFrom, ArcTo); if (Foot != Radius) o["foot"] = Foot; if (Veil) o["veil"] = true; }
        else { o["size"] = new JArray(Width, Height); if (PivotX != .5 || PivotY != .5) o["pivot"] = new JArray(PivotX, PivotY); }
        if (Bob.On) o["bob"] = Json(Bob, "metres"); if (Swing.On) o["swing"] = Json(Swing, "degrees"); if (Rise.On) o["rise"] = Json(Rise, "metres");
        if (Turns) { var t = new JObject { ["degrees"] = TurnDegrees }; if (TurnSeconds != 1) t["seconds"] = TurnSeconds; if (TurnPhase != 0) t["phase"] = TurnPhase; if (TurnSteps) t["steps"] = true; o["turn"] = t; }
        return o;
    }
}
