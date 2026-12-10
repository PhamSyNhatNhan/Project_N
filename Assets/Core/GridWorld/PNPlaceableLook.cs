using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The 2D picture of a placeable (Docs/PlaceablePlan.md 3.6, PL4): the `look` block of the payload. Pure data and math (no Unity), so the smoke suite checks parsing and where each picture stands.
//     {"pictures": [style, ...], "rotate": "none" | "flip" (default) | "four", "size": [w, h], "pivot": [x, z], "lift": m, "top": m, "bob": {"amplitude": m, "period": s}, "flat": bool}
//     - pictures: one entry per style (the style number a placed thing carries picks one, modulo the count); with rotate "four" an entry is a list of four pictures, one per direction 0..3.
//       A picture is a PNG path inside a pack: "things/table.png" reads the pack of the definition's id namespace, "project_n:things/table.png" names the pack (a mod reusing a base picture).
//     - rotate: none (direction never changes the picture), flip (odd directions mirror it), four (a picture per direction).
//     - size: the picture's width and height in metres (it stands up toward the camera like a puppet); pivot: where its bottom centre stands, metres from the default point (the middle of the
//       footprint's edge nearest the camera), turned with the thing; lift: raised by so much; top: the height of this thing's top surface in its picture (what stands on its top is lifted by it);
//       bob: a slow up-and-down in the shader, its phase from the thing's id; flat: lies on the ground instead of standing (a rug), drawn see-through before the puppets.
// VI: Hình 2D của vật đặt (PL4): khối `look`. Dữ liệu và toán thuần, kiểm bằng smoke.
public enum PNLookRotate : byte { None = 0, Flip = 1, Four = 2 }

public readonly struct PNLookPicture
{
    public string Pack { get; }
    public string Path { get; }
    public PNLookPicture(string pack, string path) { Pack = pack; Path = path; }
    public override string ToString() => Pack + ":" + Path;
}

public static class PNLookLimits
{
    public const int MaxStyles = 16;
    public const double MaxSize = 16, MaxPivot = 8, MaxLift = 16, MaxBob = 2, MinPeriod = .2, MaxPeriod = 60, MaxTop = 8;
}

public sealed class PNPlaceableLook
{
    // [style][direction or 0]
    public IReadOnlyList<IReadOnlyList<PNLookPicture>> Styles { get; }
    public PNLookRotate Rotate { get; }
    public double Width { get; }
    public double Height { get; }
    public double PivotX { get; }
    public double PivotZ { get; }
    public double Lift { get; }
    public double Top { get; }
    public double BobAmplitude { get; }
    public double BobPeriod { get; }
    public bool Flat { get; }

    private static readonly string[] Fields = { "pictures", "rotate", "size", "pivot", "lift", "top", "bob", "flat" };

    // `pack`: the namespace of the definition's id, where a picture without a pack is read.
    public PNPlaceableLook(JToken token, string pack)
    {
        if (!(token is JObject obj)) throw new FormatException("placeable look is an object.");
        foreach (var property in obj.Properties()) if (!Fields.Contains(property.Name)) throw new FormatException("Unknown look field: " + property.Name);
        var rotateText = obj["rotate"] == null ? "flip" : obj["rotate"].Type == JTokenType.String ? (string)obj["rotate"] : null;
        Rotate = rotateText == "none" ? PNLookRotate.None : rotateText == "flip" ? PNLookRotate.Flip : rotateText == "four" ? PNLookRotate.Four : throw new FormatException("look rotate is none, flip or four.");
        if (!(obj["pictures"] is JArray pictures) || pictures.Count == 0 || pictures.Count > PNLookLimits.MaxStyles) throw new FormatException("look pictures is a list of 1 to " + PNLookLimits.MaxStyles + " styles.");
        var styles = new List<IReadOnlyList<PNLookPicture>>();
        foreach (var entry in pictures)
        {
            if (Rotate == PNLookRotate.Four)
            {
                if (!(entry is JArray four) || four.Count != 4) throw new FormatException("with rotate four each look style is a list of four pictures (directions 0 to 3).");
                styles.Add(four.Select(p => Picture(p, pack)).ToList().AsReadOnly());
            }
            else styles.Add(new[] { Picture(entry, pack) });
        }
        Styles = styles.AsReadOnly();
        var size = Pair(obj["size"], "look size is [width, height] in metres.");
        if (size == null || !(size.Value.A > 0) || !(size.Value.B > 0) || size.Value.A > PNLookLimits.MaxSize || size.Value.B > PNLookLimits.MaxSize) throw new FormatException("look size is [width, height], each above 0 and at most " + PNLookLimits.MaxSize + " metres.");
        Width = size.Value.A; Height = size.Value.B;
        var pivot = Pair(obj["pivot"], "look pivot is [x, z] in metres.");
        if (pivot != null && (Math.Abs(pivot.Value.A) > PNLookLimits.MaxPivot || Math.Abs(pivot.Value.B) > PNLookLimits.MaxPivot)) throw new FormatException("look pivot is within " + PNLookLimits.MaxPivot + " metres.");
        PivotX = pivot?.A ?? 0; PivotZ = pivot?.B ?? 0;
        Lift = Number(obj["lift"], 0, -PNLookLimits.MaxLift, PNLookLimits.MaxLift, "look lift");
        Top = Number(obj["top"], 0, 0, PNLookLimits.MaxTop, "look top");
        if (obj["bob"] != null)
        {
            if (!(obj["bob"] is JObject bob) || bob.Properties().Any(p => p.Name != "amplitude" && p.Name != "period")) throw new FormatException("look bob is {\"amplitude\", \"period\"}.");
            BobAmplitude = Number(bob["amplitude"], double.NaN, 0, PNLookLimits.MaxBob, "look bob amplitude");
            BobPeriod = Number(bob["period"], double.NaN, PNLookLimits.MinPeriod, PNLookLimits.MaxPeriod, "look bob period");
        }
        if (obj["flat"] != null && obj["flat"].Type != JTokenType.Boolean) throw new FormatException("look flat is true or false.");
        Flat = obj["flat"] != null && (bool)obj["flat"];
    }

    private static PNLookPicture Picture(JToken token, string pack)
    {
        if (token?.Type != JTokenType.String) throw new FormatException("a look picture is a PNG path.");
        var text = (string)token;
        int colon = text.IndexOf(':');
        string owner = pack, path = text;
        if (colon >= 0) { owner = text.Substring(0, colon); path = text.Substring(colon + 1); if (!EveId.TryParse(owner + ":x", out _)) throw new FormatException("a look picture's pack is a namespace: " + text); }
        if (path.Length == 0 || path.Length > 256 || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/") || path.StartsWith("\\") || path.Split('/', '\\').Any(part => part == ".." || part.Length == 0))
            throw new FormatException("a look picture is a relative .png path inside its pack: " + text);
        return new PNLookPicture(owner, path.Replace('\\', '/'));
    }
    private static (double A, double B)? Pair(JToken token, string message)
    {
        if (token == null) return null;
        if (!(token is JArray list) || list.Count != 2 || list.Any(t => t.Type != JTokenType.Integer && t.Type != JTokenType.Float)) throw new FormatException(message);
        double a = list[0].Value<double>(), b = list[1].Value<double>();
        if (double.IsNaN(a) || double.IsNaN(b) || double.IsInfinity(a) || double.IsInfinity(b)) throw new FormatException(message);
        return (a, b);
    }
    private static double Number(JToken token, double fallback, double min, double max, string what)
    {
        if (token == null) { if (double.IsNaN(fallback)) throw new FormatException(what + " is required."); return fallback; }
        if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException(what + " is a number.");
        double v = token.Value<double>();
        if (double.IsNaN(v) || v < min || v > max) throw new FormatException(what + " is " + min + " to " + max + ".");
        return v;
    }

    // Every picture the look names (for the atlas).
    public IEnumerable<PNLookPicture> AllPictures() => Styles.SelectMany(s => s);

    // The picture of a style and direction, and whether it is mirrored.
    public (PNLookPicture Picture, bool Mirror) PictureOf(int style, int direction)
    {
        var entry = Styles[((style % Styles.Count) + Styles.Count) % Styles.Count];
        direction &= 3;
        if (Rotate == PNLookRotate.Four) return (entry[direction], false);
        return (entry[0], Rotate == PNLookRotate.Flip && (direction & 1) == 1);
    }
}

// Where one placed thing's picture stands, in the world's local metres (x right, y up, z away from the camera). The shader stands the picture up toward the camera around (X, Y, Z).
public readonly struct PNLookQuad
{
    public float X { get; }
    public float Y { get; }
    public float Z { get; }
    public float Width { get; }
    public float Height { get; }
    public bool Mirror { get; }
    public PNLookPicture Picture { get; }
    public float BobAmplitude { get; }
    public float BobPeriod { get; }
    public float Phase { get; }
    // The depth (z) of the picture of what this thing stands on (its support's anchor): a top thing is drawn as if at that depth, so the depth buffer puts it in front of its own support's picture.
    // Equal to Z for anything else.
    public float SupportZ { get; }
    public bool Flat { get; }
    public PNLookQuad(float x, float y, float z, float width, float height, bool mirror, PNLookPicture picture, float bobAmplitude, float bobPeriod, float phase, float supportZ, bool flat)
    {
        X = x; Y = y; Z = z; Width = width; Height = height; Mirror = mirror; Picture = picture; BobAmplitude = bobAmplitude; BobPeriod = bobPeriod; Phase = phase; SupportZ = supportZ; Flat = flat;
    }
}

public static class PNLookPlacement
{
    // The bob phase of a thing, 0..1, from its id (every machine draws the same thing in the same phase).
    public static float Phase(int id)
    {
        unchecked { uint h = (uint)id * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; return (h & 0xFFFF) / 65536f; }
    }

    // Turns a footprint-local offset (unturned x along the width, z along the depth) by the thing's direction, the same way as a top area: (x, z) -> (z, -x) per quarter turn.
    public static (double X, double Z) Turn(double x, double z, int direction)
    {
        for (int i = 0; i < (direction & 3); i++) { var t = x; x = z; z = -t; }
        return (x, z);
    }

    // The default point of a thing: the middle of its footprint's edge nearest the camera (a hanging thing: the middle of the face it hangs on, a small thing: the near edge of its bounds).
    public static (float X, float Z) DefaultPoint(PNPlacedObject placed, float cellSize)
    {
        var area = placed.Area(cellSize);
        if (placed.Definition.Settings.Tier == PNPlaceTier.Hang)
        {
            switch (placed.Direction & 3)
            {
                case 0: return (area.X, area.Z + area.SizeZ * .5f);
                case 1: return (area.X + area.SizeX * .5f, area.Z);
                case 2: return (area.X, area.Z - area.SizeZ * .5f);
                default: return (area.X - area.SizeX * .5f, area.Z);
            }
        }
        return (area.X, area.Z - area.SizeZ * .5f);
    }

    // The quad of a placed thing with a look. `support`: what a top thing stands on (null for anything else, or a top thing whose support is gone in a copy that has not been told yet).
    public static PNLookQuad Quad(PNPlacedObject placed, float cellSize, PNPlacedObject support)
    {
        var look = placed.Definition.Settings.Look ?? throw new InvalidOperationException(placed.Definition.Id + " has no look.");
        var (picture, mirror) = look.PictureOf(placed.Style, placed.Direction);
        var point = DefaultPoint(placed, cellSize);
        double px = mirror ? -look.PivotX : look.PivotX;
        var turned = look.Rotate == PNLookRotate.Four ? Turn(px, look.PivotZ, placed.Direction) : (px, look.PivotZ);
        float x = point.X + (float)turned.Item1, z = point.Z + (float)turned.Item2;
        float y = (float)look.Lift, supportZ = z;
        if (support != null && support.Definition.Settings.Look != null)
        {
            var under = support.Definition.Settings.Look;
            y += (float)under.Top;
            supportZ = DefaultPoint(support, cellSize).Z + (float)under.PivotZ;
        }
        return new PNLookQuad(x, y, z, (float)look.Width, (float)look.Height, mirror, picture, (float)look.BobAmplitude, (float)look.BobPeriod, Phase(placed.Id), Math.Min(supportZ, z), look.Flat);
    }
}
