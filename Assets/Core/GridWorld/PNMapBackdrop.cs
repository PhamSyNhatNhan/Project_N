using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What a map shows where it has no floor (Docs/FirstMapRoomPlan.md 3.5): deep space under the floor, and the same space, nearer, through openings in the floor. Optional block `backdrop` of a map's meta:
//     { "sky": "pack:path.png", "stars": "pack:path.png", "drift": 1, "openings": { "image": "pack:path.png", "rect": [x0, z0, x1, z1] } }
//     `sky` is a wrapping colour picture; `stars` a wrapping picture with two layers of stars (red = far, green = near); `drift` scales how fast both slide by themselves (0 to 4, default 1).
//     `openings` is a picture laid flat over `rect` (world metres, north up): red = open, green = the bright rim, blue = faint light round it. A picture only: an opening does not change where anyone can walk.
//     `about` { "middle": [x, z], "clear": metres } names the circle the scene is laid round (a floor); with `turning` true the sky does not slide: it turns slowly round that middle with long star trails, kept faint inside the circle.
//     `pieces` (at most MaxPieces) are pictures hung in that space: see PNMapBackdropPiece.
//     Every machine draws it by itself; nothing is sent and nothing reads it in play. A picture names its pack, so a mod uses its own.
// VI: Cảnh ngoài sàn của map: trời sao trôi và các khe nứt nhìn xuyên xuống. Chỉ là hình, mỗi máy tự vẽ, không gửi qua mạng; ảnh ghi kèm tên gói.
public sealed class PNMapBackdrop
{
    public const double MaxDrift = 4, MaxMetres = 8192;
    public const int MaxPieces = 64;
    private static readonly string[] Fields = { "sky", "stars", "drift", "openings", "about", "turning", "pieces" }, AboutFields = { "middle", "clear" }, OpeningFields = { "image", "rect" };

    public PNLookPicture Sky { get; }
    public PNLookPicture Stars { get; }
    public double Drift { get; }
    public PNLookPicture? Openings { get; }
    public double X0 { get; }
    public double Z0 { get; }
    public double X1 { get; }
    public double Z1 { get; }
    public bool HasMiddle { get; }
    public double MiddleX { get; }
    public double MiddleZ { get; }
    public double Clear { get; }
    public bool Turning { get; }
    public IReadOnlyList<PNMapBackdropPiece> Pieces { get; } = Array.Empty<PNMapBackdropPiece>();

    public PNMapBackdrop(JToken token)
    {
        var obj = token as JObject ?? throw new FormatException("A map's backdrop is an object.");
        foreach (var p in obj.Properties()) if (Array.IndexOf(Fields, p.Name) < 0) throw new FormatException("A backdrop has no field " + p.Name + ".");
        Sky = Picture(obj["sky"], "sky"); Stars = Picture(obj["stars"], "stars");
        Drift = obj["drift"] == null ? 1 : Number(obj["drift"], "drift");
        if (Drift < 0 || Drift > MaxDrift) throw new FormatException("A backdrop's drift is 0 to " + MaxDrift + ".");
        if (obj["about"] != null)
        {
            var about = obj["about"] as JObject ?? throw new FormatException("A backdrop's about is an object.");
            foreach (var p in about.Properties()) if (Array.IndexOf(AboutFields, p.Name) < 0) throw new FormatException("A backdrop's about has no field " + p.Name + ".");
            var middle = about["middle"] as JArray; if (middle == null || middle.Count != 2) throw new FormatException("A backdrop's about.middle is [x, z] in metres.");
            MiddleX = Number(middle[0], "about.middle"); MiddleZ = Number(middle[1], "about.middle"); Clear = Number(about["clear"], "about.clear"); HasMiddle = true;
            if (Math.Abs(MiddleX) > MaxMetres || Math.Abs(MiddleZ) > MaxMetres || !(Clear > 0) || Clear > MaxMetres) throw new FormatException("A backdrop's about lies within " + MaxMetres + " m and its clear is above 0.");
        }
        if (obj["turning"] != null) Turning = obj["turning"].Type == JTokenType.Boolean ? (bool)obj["turning"] : throw new FormatException("A backdrop's turning is true or false.");
        if (Turning && !HasMiddle) throw new FormatException("A turning sky needs about: the middle it turns round.");
        if (obj["pieces"] != null)
        {
            var list = obj["pieces"] as JArray; if (list == null || list.Count > MaxPieces) throw new FormatException("A backdrop's pieces are a list of at most " + MaxPieces + ".");
            Pieces = list.Select(x => new PNMapBackdropPiece(x)).ToArray(); if (!HasMiddle && Pieces.Any(x => x.Beyond != 1)) throw new FormatException("A piece's beyond needs the backdrop's about.");
        }
        if (obj["openings"] == null) return;
        var open = obj["openings"] as JObject ?? throw new FormatException("A backdrop's openings are an object.");
        foreach (var p in open.Properties()) if (Array.IndexOf(OpeningFields, p.Name) < 0) throw new FormatException("A backdrop's openings have no field " + p.Name + ".");
        Openings = Picture(open["image"], "openings.image");
        var rect = open["rect"] as JArray;
        if (rect == null || rect.Count != 4) throw new FormatException("A backdrop's openings.rect is [x0, z0, x1, z1] in metres.");
        var r = rect.Select(x => Number(x, "openings.rect")).ToArray();
        if (r.Any(v => Math.Abs(v) > MaxMetres) || !(r[2] > r[0]) || !(r[3] > r[1])) throw new FormatException("A backdrop's openings.rect has x0 < x1 and z0 < z1 within " + MaxMetres + " m.");
        X0 = r[0]; Z0 = r[1]; X1 = r[2]; Z1 = r[3];
    }

    internal static double Number(JToken token, string field)
    {
        if (token == null || token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException("A backdrop's " + field + " is a number.");
        double v = (double)token; if (double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException("A backdrop's " + field + " is a number."); return v;
    }

    internal static string Text(JToken token, string field) => token?.Type == JTokenType.String ? (string)token : throw new FormatException("A backdrop's " + field + " is a text.");

    internal static PNLookPicture Picture(JToken token, string field)
    {
        string text = token?.Type == JTokenType.String ? (string)token : null; int colon = text == null ? -1 : text.IndexOf(':');
        if (colon <= 0 || text.Length > 256) throw new FormatException("A backdrop's " + field + " is a picture of a pack, written pack:path.png.");
        string pack = text.Substring(0, colon), path = text.Substring(colon + 1);
        if (!EveId.TryParse(pack + ":x", out _) || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/") || path.Contains("\\") || path.Contains(":") || path.Split('/').Any(x => x.Length == 0 || x == "." || x == ".."))
            throw new FormatException("A backdrop's " + field + " is a relative .png path inside its pack: " + text);
        return new PNLookPicture(pack, path);
    }

    public JObject ToJson()
    {
        var json = new JObject { ["sky"] = Sky.ToString(), ["stars"] = Stars.ToString() };
        if (Drift != 1) json["drift"] = Drift;
        if (HasMiddle) json["about"] = new JObject { ["middle"] = new JArray(MiddleX, MiddleZ), ["clear"] = Clear };
        if (Turning) json["turning"] = true;
        if (Pieces.Count > 0) json["pieces"] = new JArray(Pieces.Select(x => x.ToJson()));
        if (Openings.HasValue) json["openings"] = new JObject { ["image"] = Openings.Value.ToString(), ["rect"] = new JArray(X0, Z0, X1, Z1) };
        return json;
    }
}
