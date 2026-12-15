using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The 2D picture of a placeable (Docs/PlaceablePlan.md 3.6, PL4): the `look` block of the payload. Pure data and math (no Unity), so the smoke suite checks parsing and where each picture stands.
//     {"pictures": [style, ...], "rotate": "none" | "flip" (default) | "four", "size": [w, h], "pivot": [x, z], "lift": m, "top": m, "bob": {"amplitude": m, "period": s}, "flat": bool, "ink": id | null, "hatch": bool}; a model look also "perspective": bool
//     - pictures: one entry per style (the style number a placed thing carries picks one, modulo the count); with rotate "four" an entry is a list of four pictures, one per direction 0..3.
//       A picture is a PNG path inside a pack: "things/table.png" reads the pack of the definition's id namespace, "project_n:things/table.png" names the pack (a mod reusing a base picture).
//     - rotate: none (direction never changes the picture), flip (odd directions mirror it), four (a picture per direction).
//     - size: the picture's width and height in metres (it stands up toward the camera like a puppet); pivot: where its bottom centre stands, metres from the default point (the middle of the
//       footprint's edge nearest the camera), turned with the thing; lift: raised by so much; top: the height of this thing's top surface in its picture (what stands on its top is lifted by it);
//       bob: a slow up-and-down in the shader, its phase from the thing's id; flat: lies on the ground instead of standing (a rug), drawn see-through before the puppets.
//     - ink (PL4b, plan 3.15): the registered placeable ink the pictures are baked with when the atlas is built (always baked, like the ground); without the field DefaultInk, null = no ink.
//     - hatch (plan 10.28): true = the ink's hatching lines are drawn on this thing (as strong as the ink's `hatch` number); absent or false = none, the other marks stay. Refused as true with "ink": null.
//     - models (PL4c, plan 3.16), instead of pictures: one 3D model per style, really turned (rotate none or four, default four; flip is refused; a style is ONE model, not four). A model is
//       "models/crate.glb" (glTF .glb or .gltf inside a pack, "ns:path" names the pack) or {"bundle": key or "ns:key", "asset": name} (a Unity asset bundle of the pack's asset catalogue, PC only).
//       Its forward (+Z in glTF and in Unity) is turned toward the camera at direction 0. size [w, h]: the model is scaled uniformly to fit w (its wider ground extent) and h (its height);
//       pivot: where its bottom centre stands, metres from the MIDDLE of the footprint (a hanging one: the middle of the face it hangs on), turned with the thing. lift, top, bob, ink, hatch as
//       for pictures; flat is refused.
//     - perspective (models only, plan 10.31): a model is drawn without the perspective INSIDE it, so its parallel edges stay parallel like a drawing's. true = it keeps its own perspective: for
//       things joined end to end (a conveyor, rails), whose joints would otherwise open away from the middle of the screen. Absent or false = none inside it.
// VI: Hình 2D của vật đặt (PL4): khối `look`. Dữ liệu và toán thuần, kiểm bằng smoke.
public enum PNLookRotate : byte { None = 0, Flip = 1, Four = 2 }

public readonly struct PNLookPicture
{
    public string Pack { get; }
    public string Path { get; }
    public PNLookPicture(string pack, string path) { Pack = pack; Path = path; }
    public override string ToString() => Pack + ":" + Path;
}

// PL4c: where a model is read: a glTF file in a pack (Pack + Path) or an asset of a Unity bundle (Bundle id + Asset).
public readonly struct PNLookModel
{
    public string Pack { get; }
    public string Path { get; }
    public string Bundle { get; }
    public string Asset { get; }
    public bool IsBundle => Bundle != null;
    private PNLookModel(string pack, string path, string bundle, string asset) { Pack = pack; Path = path; Bundle = bundle; Asset = asset; }
    public override string ToString() => IsBundle ? "bundle " + Bundle + "/" + Asset : Pack + ":" + Path;

    public static PNLookModel Parse(JToken token, string pack)
    {
        if (token?.Type == JTokenType.String)
        {
            var text = (string)token; int colon = text.IndexOf(':');
            string owner = pack, path = text;
            if (colon >= 0) { owner = text.Substring(0, colon); path = text.Substring(colon + 1); if (!EveId.TryParse(owner + ":x", out _)) throw new FormatException("a look model's pack is a namespace: " + text); }
            if (path.Length == 0 || path.Length > 256 || !(path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase)) || path.StartsWith("/") || path.StartsWith("\\") || path.Split('/', '\\').Any(part => part == ".." || part.Length == 0))
                throw new FormatException("a look model is a relative .glb or .gltf path inside its pack: " + text);
            return new PNLookModel(owner, path.Replace('\\', '/'), null, null);
        }
        if (token is JObject obj)
        {
            if (obj.Properties().Any(p => p.Name != "bundle" && p.Name != "asset")) throw new FormatException("a bundle look model is {\"bundle\", \"asset\"}.");
            if (obj["bundle"]?.Type != JTokenType.String || obj["asset"]?.Type != JTokenType.String) throw new FormatException("a bundle look model names its bundle and asset.");
            var key = (string)obj["bundle"]; var asset = (string)obj["asset"];
            if (!EveId.TryParse(key.Contains(":") ? key : pack + ":" + key, out var id) || !id.IsValid) throw new FormatException("a look model's bundle is a key or an id: " + key);
            if (asset.Length == 0 || asset.Length > 256) throw new FormatException("a look model's asset is a name of 1 to 256 characters.");
            return new PNLookModel(id.Namespace, null, id.ToString(), asset);
        }
        throw new FormatException("a look model is a glTF path or {\"bundle\", \"asset\"}.");
    }
}

public static class PNLookLimits
{
    public const int MaxStyles = 16;
    public const double MaxSize = 16, MaxPivot = 8, MaxLift = 16, MaxBob = 2, MinPeriod = .2, MaxPeriod = 60, MaxTop = 8, MaxShadow = 2;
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
    // PL4c: the models of a 3D look ([style]); empty for a picture look (and Styles is empty for a model look).
    public IReadOnlyList<PNLookModel> Models { get; }
    public bool IsModel => Models.Count > 0;
    // The placeable ink its pictures are baked with; not valid (default) when the look has `"ink": null`.
    public EveId Ink { get; }
    // Whether the ink's hatching lines are drawn on it (default no: large plain things look busy with them).
    public bool Hatch { get; }
    // Whether a model keeps the perspective inside it (default no); true for things joined end to end.
    public bool Perspective { get; }
    // The drawn shadow (Docs/PlaceablePlan.md 10.13): multipliers of the global strength for the slanted shadow and the foot patch, 0 = none. `shadow` absent or true = 1 and 0
    // (only the slanted shadow, like a puppet: the user found two shadows odd, plan 10.29), false = 0 and 0, {"cast": 0..2 (default 1), "foot": 0..2 (default 0)}. A flat look has no shadow and refuses the field.
    public double ShadowCast { get; } = 1;
    public double ShadowFoot { get; }
    public static readonly EveId DefaultInk = EveId.Parse("project_n:ink.placeable");

    private static readonly string[] Fields = { "pictures", "rotate", "size", "pivot", "lift", "top", "bob", "flat", "ink", "hatch", "models", "shadow", "perspective" };

    // `pack`: the namespace of the definition's id, where a picture without a pack is read.
    public PNPlaceableLook(JToken token, string pack)
    {
        if (!(token is JObject obj)) throw new FormatException("placeable look is an object.");
        foreach (var property in obj.Properties()) if (!Fields.Contains(property.Name)) throw new FormatException("Unknown look field: " + property.Name);
        bool model = obj["models"] != null;
        if (model == (obj["pictures"] != null)) throw new FormatException("a look has pictures or models (one of them).");
        var rotateText = obj["rotate"] == null ? (model ? "four" : "flip") : obj["rotate"].Type == JTokenType.String ? (string)obj["rotate"] : null;
        Rotate = rotateText == "none" ? PNLookRotate.None : rotateText == "flip" ? PNLookRotate.Flip : rotateText == "four" ? PNLookRotate.Four : throw new FormatException("look rotate is none, flip or four.");
        var styles = new List<IReadOnlyList<PNLookPicture>>();
        var models = new List<PNLookModel>();
        if (model)
        {
            if (Rotate == PNLookRotate.Flip) throw new FormatException("a model look turns for real: rotate is none or four, not flip.");
            if (obj["flat"] != null) throw new FormatException("a model look cannot lie flat.");
            if (!(obj["models"] is JArray list) || list.Count == 0 || list.Count > PNLookLimits.MaxStyles) throw new FormatException("look models is a list of 1 to " + PNLookLimits.MaxStyles + " styles.");
            foreach (var entry in list) models.Add(PNLookModel.Parse(entry, pack));
        }
        var pictures = obj["pictures"] as JArray;
        if (!model && (pictures == null || pictures.Count == 0 || pictures.Count > PNLookLimits.MaxStyles)) throw new FormatException("look pictures is a list of 1 to " + PNLookLimits.MaxStyles + " styles.");
        foreach (var entry in pictures ?? new JArray())
        {
            if (Rotate == PNLookRotate.Four)
            {
                if (!(entry is JArray four) || four.Count != 4) throw new FormatException("with rotate four each look style is a list of four pictures (directions 0 to 3).");
                styles.Add(four.Select(p => Picture(p, pack)).ToList().AsReadOnly());
            }
            else styles.Add(new[] { Picture(entry, pack) });
        }
        Styles = styles.AsReadOnly();
        Models = models.AsReadOnly();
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
        var shadow = obj["shadow"];
        if (shadow != null)
        {
            if (Flat) throw new FormatException("a flat look has no shadow.");
            if (shadow.Type == JTokenType.Boolean) { if (!(bool)shadow) ShadowCast = ShadowFoot = 0; }
            else if (shadow is JObject parts && parts.Properties().All(p => p.Name == "cast" || p.Name == "foot"))
            {
                ShadowCast = Number(parts["cast"], 1, 0, PNLookLimits.MaxShadow, "look shadow cast");
                ShadowFoot = Number(parts["foot"], 0, 0, PNLookLimits.MaxShadow, "look shadow foot");
            }
            else throw new FormatException("look shadow is true, false or {\"cast\", \"foot\"} (0 to " + PNLookLimits.MaxShadow + " each).");
        }
        var ink = obj["ink"];
        if (ink == null) Ink = DefaultInk;
        else if (ink.Type == JTokenType.Null) Ink = default;
        else if (ink.Type != JTokenType.String || !EveId.TryParse((string)ink, out var inkId) || !inkId.IsValid) throw new FormatException("look ink is a placeable ink id or null.");
        else Ink = inkId;
        if (obj["hatch"] != null && obj["hatch"].Type != JTokenType.Boolean) throw new FormatException("look hatch is true or false.");
        Hatch = obj["hatch"] != null && (bool)obj["hatch"];
        if (obj["perspective"] != null && !model) throw new FormatException("only a model look has perspective; pictures have none inside them.");
        if (obj["perspective"] != null && obj["perspective"].Type != JTokenType.Boolean) throw new FormatException("look perspective is true or false.");
        Perspective = obj["perspective"] != null && (bool)obj["perspective"];
        if (Hatch && !Ink.IsValid) throw new FormatException("a look without ink has no hatching (hatch true with ink null).");
    }

    // A picture path as a look, an ambience kind or another picture list names it: "path.png" in `pack`, or "pack:path.png".
    public static PNLookPicture ParsePicture(JToken token, string pack) => Picture(token, pack);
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

    // The model of a style (a model look).
    public PNLookModel ModelOf(int style) => Models[((style % Models.Count) + Models.Count) % Models.Count];

    // The picture of a style and direction, and whether it is mirrored.
    public (PNLookPicture Picture, bool Mirror) PictureOf(int style, int direction)
    {
        if (IsModel) throw new InvalidOperationException("a model look has no pictures.");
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

// PL4c: where one placed thing's model stands (the world's local metres; Y above the ground under it), its quarter turns (0..3, the same way as Turn) and model.
public readonly struct PNLookModelPose
{
    public float X { get; }
    public float Y { get; }
    public float Z { get; }
    public int Turns { get; }
    public PNLookModel Model { get; }
    public float BobAmplitude { get; }
    public float BobPeriod { get; }
    public float Phase { get; }
    public PNLookModelPose(float x, float y, float z, int turns, PNLookModel model, float bobAmplitude, float bobPeriod, float phase)
    { X = x; Y = y; Z = z; Turns = turns; Model = model; BobAmplitude = bobAmplitude; BobPeriod = bobPeriod; Phase = phase; }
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

    // PL4c: where a model stands: the middle of the footprint (a hanging thing: the middle of its face), plus the turned pivot; how far it is turned (quarter turns, direction with rotate four);
    // its bottom at the ground plus lift (plus its support's top for a thing on a top).
    public static PNLookModelPose ModelPose(PNPlacedObject placed, float cellSize, PNPlacedObject support)
    {
        var look = placed.Definition.Settings.Look ?? throw new InvalidOperationException(placed.Definition.Id + " has no look.");
        if (!look.IsModel) throw new InvalidOperationException(placed.Definition.Id + " has pictures, not models.");
        var area = placed.Area(cellSize);
        var point = placed.Definition.Settings.Tier == PNPlaceTier.Hang ? DefaultPoint(placed, cellSize) : (area.X, area.Z);
        int turns = look.Rotate == PNLookRotate.Four ? placed.Direction & 3 : 0;
        var turned = Turn(look.PivotX, look.PivotZ, turns);
        float y = (float)look.Lift;
        if (support != null && support.Definition.Settings.Look != null) y += (float)support.Definition.Settings.Look.Top;
        return new PNLookModelPose(point.X + (float)turned.X, y, point.Z + (float)turned.Z, turns, look.ModelOf(placed.Style), (float)look.BobAmplitude, (float)look.BobPeriod, Phase(placed.Id));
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
