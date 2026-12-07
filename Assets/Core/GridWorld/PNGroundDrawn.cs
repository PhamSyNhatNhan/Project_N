using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: Look mode `drawn` of a ground material (Docs/GroundSurfacePlan.md 5.4, GS6): hand-drawn art instead of the generated mask, edge and surfaces. Two kinds:
//     - `frames` (Terraria/DST style): one picture per (shape, exposed sides, shape variant[, pinned surface]) cut from an atlas; the engine draws the frame over the shape's footprint (plus `margin`).
//       "Exposed" sides are the footprint sides the shape touches where the neighbour on the same layer index is not this material. Several frames with the same key: one is picked per cell by its seed.
//       A cell without a frame for its key is drawn `baked` (the material still has `surfaces`): base content must have every frame (smoke), a mod's material falls back and is logged once.
//     - `strokes`: the inside is filled from the surfaces like `baked` but with a hard edge on the polygons; hand-drawn edge strips (straight, convex corner, concave corner) are laid along the outline
//       of the region (the polygon edges that border another material on the same layer index, joined across cells). Works for every shape, a mod's included.
//     The ink of `look.ink` applies to both (null keeps the drawn line). Pictures are read from the pack that owns the material, like the surfaces. Presentation only: nothing here reaches the wire.
// VI: Chế độ vẽ tay của vật liệu nền: `frames` (frame theo hình + cạnh hở + biến thể) hoặc `strokes` (ruột từ bề mặt, dải mép vẽ tay trải dọc đường viền). Ô thiếu frame rơi về `baked`.
public static class PNGroundSides
{
    public const int N = 1, E = 2, S = 4, W = 8, All = 15;
    private static readonly string[] Names = { "n", "e", "s", "w" };

    // "n,e" / "" / "none" -> mask.
    public static int Parse(string text, string what)
    {
        if (string.IsNullOrEmpty(text) || text == "none") return 0;
        int mask = 0;
        foreach (var part in text.Split(','))
        {
            int i = Array.IndexOf(Names, part.Trim());
            if (i < 0) throw new FormatException(what + ": exposed lists sides n, e, s, w separated by commas (got " + text + ").");
            if ((mask & (1 << i)) != 0) throw new FormatException(what + ": exposed lists side " + part.Trim() + " twice.");
            mask |= 1 << i;
        }
        return mask;
    }
    public static string Format(int mask) => string.Join(",", Enumerable.Range(0, 4).Where(i => (mask & (1 << i)) != 0).Select(i => Names[i]));
}

public sealed class PNGroundFrame
{
    public string Shape { get; }
    public int Exposed { get; }
    public int Variant { get; }
    // 0 = any cell; 1-8 = only cells pinned to that surface (layer.Surface), preferred over 0 there.
    public int Surface { get; }
    // Pixel rectangle in the atlas, origin top-left (as image editors show it).
    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public PNGroundFrame(string shape, int exposed, int variant, int surface, int x, int y, int width, int height)
    { Shape = shape; Exposed = exposed; Variant = variant; Surface = surface; X = x; Y = y; Width = width; Height = height; }
    public (string shape, int exposed, int variant) Key => (Shape, Exposed, Variant);
}

public sealed class PNGroundDrawn
{
    public const string Frames = "frames", Strokes = "strokes";
    public const int MaxFrames = 2048, MaxPixels = 16384;
    public const double MaxMargin = 1, MinWidth = .05, MaxWidth = 2;
    public static readonly string[] Fields = { "kind", "atlas", "margin", "frames", "fill", "strokes" };
    public static readonly string[] FrameFields = { "shape", "exposed", "variant", "surface", "rect" };
    public static readonly string[] StrokeFields = { "straight", "convex", "concave", "width" };

    public string Kind { get; }
    // frames
    public string Atlas { get; }
    public double Margin { get; }
    public IReadOnlyList<PNGroundFrame> FrameList { get; }
    // strokes
    public string Fill { get; }
    public string Straight { get; }
    public string Convex { get; }
    public string Concave { get; }
    public double Width { get; }

    private PNGroundDrawn(string kind, string atlas, double margin, PNGroundFrame[] frames, string fill, string straight, string convex, string concave, double width)
    { Kind = kind; Atlas = atlas; Margin = margin; FrameList = frames ?? Array.Empty<PNGroundFrame>(); Fill = fill; Straight = straight; Convex = convex; Concave = concave; Width = width; }

    // The pictures this block reads from the pack.
    public IEnumerable<string> Images => Kind == Frames ? new[] { Atlas } : new[] { Straight, Convex, Concave };

    public static PNGroundDrawn Parse(JObject json, string what)
    {
        what += " drawn";
        foreach (var p in json.Properties()) if (!Fields.Contains(p.Name)) throw new FormatException(what + ": unknown field " + p.Name + ".");
        string Text(JObject obj, string field, bool required)
        {
            var token = obj[field];
            if (token == null || token.Type == JTokenType.Null) { if (required) throw new FormatException(what + " needs " + field + "."); return null; }
            return token.Type == JTokenType.String ? (string)token : throw new FormatException(what + ": " + field + " is a string.");
        }
        string kind = Text(json, "kind", true);
        if (kind == Frames)
        {
            if (json["fill"] != null || json["strokes"] != null) throw new FormatException(what + ": kind frames has atlas, margin and frames only.");
            string atlas = Text(json, "atlas", true); PNGroundLook.CheckImage(atlas, what);
            double margin = json["margin"] == null ? 0 : Number(json["margin"], what + " margin");
            if (margin < 0 || margin > MaxMargin) throw new FormatException(what + ": margin is 0 to " + MaxMargin + " m.");
            var list = json["frames"] as JArray ?? throw new FormatException(what + " needs frames (1 to " + MaxFrames + ").");
            if (list.Count < 1 || list.Count > MaxFrames) throw new FormatException(what + " has 1 to " + MaxFrames + " frames.");
            var frames = new List<PNGroundFrame>();
            foreach (var token in list)
            {
                var obj = token as JObject ?? throw new FormatException(what + ": a frame is an object.");
                foreach (var p in obj.Properties()) if (!FrameFields.Contains(p.Name)) throw new FormatException(what + ": unknown frame field " + p.Name + ".");
                string shape = Text(obj, "shape", true);
                if (shape.Length > PNGroundDefinition.MaxText || !EveEngine.EveId.TryParse(shape, out _)) throw new FormatException(what + ": frame shape " + shape + " is not an id.");
                int exposed = PNGroundSides.Parse(Text(obj, "exposed", false), what);
                int variant = obj["variant"] == null ? 0 : Integer(obj["variant"], what + " frame variant", 0, PNGroundLimits.MaxVariants - 1);
                int surface = obj["surface"] == null ? 0 : Integer(obj["surface"], what + " frame surface", 0, PNGroundLimits.MaxSurfaces);
                var rect = obj["rect"] as JArray;
                if (rect == null || rect.Count != 4) throw new FormatException(what + ": a frame needs rect [x, y, width, height] in atlas pixels.");
                int x = Integer(rect[0], what + " rect x", 0, MaxPixels), y = Integer(rect[1], what + " rect y", 0, MaxPixels);
                int w = Integer(rect[2], what + " rect width", 1, MaxPixels), h = Integer(rect[3], what + " rect height", 1, MaxPixels);
                frames.Add(new PNGroundFrame(shape, exposed, variant, surface, x, y, w, h));
            }
            return new PNGroundDrawn(kind, atlas, margin, frames.ToArray(), null, null, null, null, 0);
        }
        if (kind == Strokes)
        {
            if (json["atlas"] != null || json["frames"] != null || json["margin"] != null) throw new FormatException(what + ": kind strokes has fill and strokes only.");
            string fill = Text(json, "fill", false) ?? "surfaces";
            if (fill != "surfaces") throw new FormatException(what + ": fill is surfaces (the inside comes from the material's surfaces).");
            var strokes = json["strokes"] as JObject ?? throw new FormatException(what + " needs strokes { straight, convex, concave, width }.");
            foreach (var p in strokes.Properties()) if (!StrokeFields.Contains(p.Name)) throw new FormatException(what + ": unknown strokes field " + p.Name + ".");
            string straight = Text(strokes, "straight", true), convex = Text(strokes, "convex", true), concave = Text(strokes, "concave", true);
            PNGroundLook.CheckImage(straight, what); PNGroundLook.CheckImage(convex, what); PNGroundLook.CheckImage(concave, what);
            double width = Number(strokes["width"] ?? throw new FormatException(what + ": strokes need width (m)."), what + " strokes width");
            if (width < MinWidth || width > MaxWidth) throw new FormatException(what + ": strokes width is " + MinWidth + " to " + MaxWidth + " m.");
            return new PNGroundDrawn(kind, null, 0, null, fill, straight, convex, concave, width);
        }
        throw new FormatException(what + ": kind is frames or strokes.");
    }

    public JObject ToJson()
    {
        if (Kind == Frames)
            return new JObject
            {
                ["kind"] = Kind, ["atlas"] = Atlas, ["margin"] = Margin,
                ["frames"] = new JArray(FrameList.Select(f =>
                {
                    var o = new JObject { ["shape"] = f.Shape, ["exposed"] = PNGroundSides.Format(f.Exposed), ["variant"] = f.Variant };
                    if (f.Surface != 0) o["surface"] = f.Surface;
                    o["rect"] = new JArray(f.X, f.Y, f.Width, f.Height);
                    return o;
                }))
            };
        return new JObject { ["kind"] = Kind, ["fill"] = Fill, ["strokes"] = new JObject { ["straight"] = Straight, ["convex"] = Convex, ["concave"] = Concave, ["width"] = Width } };
    }

    private static double Number(JToken token, string what)
    {
        if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException(what + " is a number.");
        double v = (double)token; if (double.IsNaN(v) || double.IsInfinity(v)) throw new FormatException(what + " is a finite number."); return v;
    }
    private static int Integer(JToken token, string what, int min, int max)
    {
        if (token == null || token.Type != JTokenType.Integer) throw new FormatException(what + " is an integer.");
        long v = (long)token; if (v < min || v > max) throw new FormatException(what + " is " + min + " to " + max + "."); return (int)v;
    }
}

// The geometry `drawn` needs, pure and in lattice units (PNGroundLimits.Lattice per ground cell), so every machine and the smoke tests get the same answers.
public static class PNGroundDrawnGeometry
{
    private const int L = PNGroundLimits.Lattice;
    // Edges are tested in pieces of at most this many lattice units (an eighth of a ground cell), each by a point this far outside.
    public const int Piece = 32, Probe = 2;
    // A turn sharper than this (degrees) is a corner: a corner stroke is drawn there and the strips meet under it.
    public const double CornerDegrees = 30;

    // The footprint sides a shape variant touches: an edge of positive length lying on the side (N = +z).
    public static int TouchedSides(PNGroundShape shape, int variant)
    {
        int wx = shape.SizeX * L, wz = shape.SizeZ * L, mask = 0;
        foreach (var p in shape.Polygons(variant))
            for (int i = 0; i < p.Count; i++)
            {
                int ax = p.X(i), az = p.Z(i), bx = p.X((i + 1) % p.Count), bz = p.Z((i + 1) % p.Count);
                if (az == bz && ax != bx) { if (az == 0) mask |= PNGroundSides.S; if (az == wz) mask |= PNGroundSides.N; }
                if (ax == bx && az != bz) { if (ax == 0) mask |= PNGroundSides.W; if (ax == wx) mask |= PNGroundSides.E; }
            }
        return mask;
    }

    // Every (shape, exposed, variant) a `frames` material can meet: each registered shape it allows, each variant, each subset of the sides that variant touches.
    public static List<(string shape, int exposed, int variant)> RequiredKeys(PNGroundDefinition material, IEnumerable<(string id, PNGroundShape shape)> registered)
    {
        var keys = new List<(string, int, int)>();
        foreach (var (id, shape) in registered.OrderBy(x => x.id, StringComparer.Ordinal))
        {
            if (!material.AllowsShape(id)) continue;
            for (int v = 0; v < shape.Variants; v++)
            {
                int touched = TouchedSides(shape, v);
                for (int s = 0; s <= PNGroundSides.All; s++) if ((s & ~touched) == 0) keys.Add((id, s, v));
            }
        }
        return keys;
    }

    // The keys with no frame for any cell (surface 0). Empty for a material that is not `frames`.
    public static List<(string shape, int exposed, int variant)> MissingFrames(PNGroundDefinition material, IEnumerable<(string id, PNGroundShape shape)> registered)
    {
        var drawn = material.Look?.Drawn;
        if (drawn == null || drawn.Kind != PNGroundDrawn.Frames) return new List<(string, int, int)>();
        var have = new HashSet<(string, int, int)>(drawn.FrameList.Where(f => f.Surface == 0).Select(f => f.Key));
        return RequiredKeys(material, registered).Where(k => !have.Contains(k)).ToList();
    }

    // True when the layer at `index` of the cell holding lattice point (lx, lz) is `material` and its shape covers the point.
    public static bool Covers(PNGridWorldData data, int index, ushort material, long lx, long lz)
    {
        if (lx < 0 || lz < 0) return false;
        int gx = (int)(lx / L), gz = (int)(lz / L);
        if (gx >= data.GroundColumns || gz >= data.GroundRows || data.LayerCount(gx, gz) <= index) return false;
        var layer = data.Layer(gx, gz, index);
        if (layer.Material != material) return false;
        if (!Resolve(data, gx, gz, index, layer, out int ax, out int az, out var shape, out int variant)) return false;
        return shape.Contains(variant, (int)(lx - (long)ax * L), (int)(lz - (long)az * L));
    }

    // The anchor, shape and variant of a cell's layer (as the bake reads them). False when a cluster member has lost its anchor (drawn as a square by the bake; never true here).
    public static bool Resolve(PNGridWorldData data, int gx, int gz, int index, PNGroundLayer layer, out int ax, out int az, out PNGroundShape shape, out int variant)
    {
        ax = gx; az = gz;
        if (layer.InCluster) { if (!data.TryClusterOf(gx, gz, index, out ax, out az, out shape)) { ax = gx; az = gz; shape = PNGroundShape.Square; } }
        else shape = data.Shapes[layer.Shape];
        variant = shape == PNGroundShape.Square ? 0 : data.EffectiveVariant(ax, az, index);
        return true;
    }

    // The exposed sides of a shape anchored at (ax, az) on layer `index`: a touched side where any piece of the shape's edge on it has no `material` (same index) just outside.
    public static int Exposed(PNGridWorldData data, int index, ushort material, int ax, int az, PNGroundShape shape, int variant)
    {
        int wx = shape.SizeX * L, wz = shape.SizeZ * L, mask = 0;
        long ox = (long)ax * L, oz = (long)az * L;
        foreach (var p in shape.Polygons(variant))
            for (int i = 0; i < p.Count; i++)
            {
                int x0 = p.X(i), z0 = p.Z(i), x1 = p.X((i + 1) % p.Count), z1 = p.Z((i + 1) % p.Count);
                int side = 0, dx = 0, dz = 0;
                if (z0 == z1 && x0 != x1) { if (z0 == 0) { side = PNGroundSides.S; dz = -1; } else if (z0 == wz) { side = PNGroundSides.N; dz = 1; } }
                else if (x0 == x1 && z0 != z1) { if (x0 == 0) { side = PNGroundSides.W; dx = -1; } else if (x0 == wx) { side = PNGroundSides.E; dx = 1; } }
                if (side == 0 || (mask & side) != 0) continue;
                int length = Math.Abs(x1 - x0) + Math.Abs(z1 - z0), pieces = (length + Piece - 1) / Piece;
                for (int k = 0; k < pieces; k++)
                {
                    double t = (k + .5) / pieces;
                    long px = ox + (long)Math.Floor(x0 + (x1 - x0) * t) + dx * Probe, pz = oz + (long)Math.Floor(z0 + (z1 - z0) * t) + dz * Probe;
                    if (!Covers(data, index, material, px, pz)) { mask |= side; break; }
                }
            }
        return mask;
    }

    // The shapes of `material` on layer `index` anchored at or reaching into ground cells [gx0, gx1) x [gz0, gz1) (multi-cell shapes once, at their anchor), with the frame key of each.
    public struct Placement { public int Ax, Az, Variant, Exposed, Surface; public PNGroundShape Shape; }
    public static List<Placement> Placements(PNGridWorldData data, int index, ushort material, int gx0, int gz0, int gx1, int gz1)
    {
        var result = new List<Placement>(); var anchors = new HashSet<(int, int)>();
        for (int gz = Math.Max(0, gz0); gz < Math.Min(data.GroundRows, gz1); gz++)
            for (int gx = Math.Max(0, gx0); gx < Math.Min(data.GroundColumns, gx1); gx++)
            {
                if (data.LayerCount(gx, gz) <= index) continue;
                var layer = data.Layer(gx, gz, index);
                if (layer.Material != material) continue;
                Resolve(data, gx, gz, index, layer, out int ax, out int az, out var shape, out int variant);
                if (!anchors.Add((ax, az))) continue;
                var anchorLayer = data.Layer(ax, az, index);
                result.Add(new Placement { Ax = ax, Az = az, Shape = shape, Variant = variant, Exposed = Exposed(data, index, material, ax, az, shape, variant), Surface = anchorLayer.Surface });
            }
        return result;
    }

    // The outline of the region `material` covers on layer `index`, near ground cells [gx0, gx1) x [gz0, gz1): the polygon edges with no `material` (same index) on their outer side, joined into
    // chains (the region on the LEFT of the direction of travel) and merged where collinear. Lattice units. Pieces are kept when their middle lies inside the range, so a caller that needs whole strips
    // near its border asks for a wider range.
    public sealed class Outline
    {
        public readonly List<List<(double x, double z)>> Chains = new List<List<(double, double)>>();
        public readonly List<bool> Closed = new List<bool>();
        public readonly List<Corner> Corners = new List<Corner>();
        public int Pieces;
    }
    public struct Corner { public double X, Z, InX, InZ, OutX, OutZ, Degrees; public bool Convex; }

    public static Outline OutlineOf(PNGridWorldData data, int index, ushort material, int gx0, int gz0, int gx1, int gz1)
    {
        var outline = new Outline();
        var pieces = new List<(double ax, double az, double bx, double bz)>();
        double minX = (double)gx0 * L, minZ = (double)gz0 * L, maxX = (double)gx1 * L, maxZ = (double)gz1 * L;
        foreach (var placement in Placements(data, index, material, gx0 - PNGroundLimits.MaxShapeCells, gz0 - PNGroundLimits.MaxShapeCells, gx1, gz1))
        {
            long ox = (long)placement.Ax * L, oz = (long)placement.Az * L;
            foreach (var p in placement.Shape.Polygons(placement.Variant))
                for (int i = 0; i < p.Count; i++)
                {
                    double x0 = ox + p.X(i), z0 = oz + p.Z(i), x1 = ox + p.X((i + 1) % p.Count), z1 = oz + p.Z((i + 1) % p.Count);
                    double ex = x1 - x0, ez = z1 - z0, length = Math.Sqrt(ex * ex + ez * ez);
                    if (length <= 0) continue;
                    double rx = ez / length, rz = -ex / length;    // right of travel = outside (polygons are counter-clockwise)
                    int n = Math.Max(1, (int)Math.Ceiling(length / Piece));
                    for (int k = 0; k < n; k++)
                    {
                        double ax = x0 + ex * k / n, az = z0 + ez * k / n, bx = x0 + ex * (k + 1) / n, bz = z0 + ez * (k + 1) / n;
                        double mx = (ax + bx) / 2, mz = (az + bz) / 2;
                        if (mx < minX || mx > maxX || mz < minZ || mz > maxZ) continue;   // inclusive: an edge lying on the range's far side (the world's north or east border) is kept
                        if (Covers(data, index, material, (long)Math.Floor(mx + rx * Probe), (long)Math.Floor(mz + rz * Probe))) continue;
                        if (!Covers(data, index, material, (long)Math.Floor(mx - rx * Probe), (long)Math.Floor(mz - rz * Probe))) continue;   // not really this material's edge (degenerate)
                        pieces.Add((ax, az, bx, bz));
                    }
                }
        }
        outline.Pieces = pieces.Count;
        // Join pieces end to start.
        (long, long) Key(double x, double z) => ((long)Math.Round(x * 1024), (long)Math.Round(z * 1024));
        var starts = new Dictionary<(long, long), List<int>>(); var ends = new HashSet<(long, long)>();
        for (int i = 0; i < pieces.Count; i++)
        {
            var k = Key(pieces[i].ax, pieces[i].az);
            if (!starts.TryGetValue(k, out var list)) starts[k] = list = new List<int>();
            list.Add(i); ends.Add(Key(pieces[i].bx, pieces[i].bz));
        }
        var used = new bool[pieces.Count];
        int Next(double x, double z) { if (!starts.TryGetValue(Key(x, z), out var list)) return -1; foreach (var i in list) if (!used[i]) return i; return -1; }
        // Open chains first (a start nobody ends at), then the loops.
        var order = Enumerable.Range(0, pieces.Count).OrderBy(i => ends.Contains(Key(pieces[i].ax, pieces[i].az)) ? 1 : 0).ThenBy(i => pieces[i].az).ThenBy(i => pieces[i].ax).ToList();
        foreach (int first in order)
        {
            if (used[first]) continue;
            var points = new List<(double x, double z)> { (pieces[first].ax, pieces[first].az) };
            int at = first; bool closed = false;
            while (at >= 0)
            {
                used[at] = true; points.Add((pieces[at].bx, pieces[at].bz));
                if (Key(pieces[at].bx, pieces[at].bz).Equals(Key(points[0].x, points[0].z))) { closed = true; break; }
                at = Next(pieces[at].bx, pieces[at].bz);
            }
            if (closed) points.RemoveAt(points.Count - 1);
            var simple = Simplify(points, closed);
            if (simple.Count < 2) continue;
            outline.Chains.Add(simple); outline.Closed.Add(closed);
            int count = simple.Count;
            for (int i = closed ? 0 : 1; i < (closed ? count : count - 1); i++)
            {
                var a = simple[(i - 1 + count) % count]; var b = simple[i]; var c = simple[(i + 1) % count];
                double ix = b.x - a.x, iz = b.z - a.z, jx = c.x - b.x, jz = c.z - b.z;
                double li = Math.Sqrt(ix * ix + iz * iz), lj = Math.Sqrt(jx * jx + jz * jz);
                ix /= li; iz /= li; jx /= lj; jz /= lj;
                double degrees = Math.Atan2(ix * jz - iz * jx, ix * jx + iz * jz) * 180 / Math.PI;   // positive = left turn = convex (the region is on the left)
                if (Math.Abs(degrees) > CornerDegrees) outline.Corners.Add(new Corner { X = b.x, Z = b.z, InX = ix, InZ = iz, OutX = jx, OutZ = jz, Degrees = degrees, Convex = degrees > 0 });
            }
        }
        return outline;
    }

    // Drops points between collinear neighbours (same direction). One pass: a run of collinear points all test against neighbours on the same line.
    private static List<(double x, double z)> Simplify(List<(double x, double z)> points, bool closed)
    {
        int n = points.Count;
        if (n < 3) return new List<(double x, double z)>(points);
        var result = new List<(double x, double z)>(n);
        for (int i = 0; i < n; i++)
        {
            if (!closed && (i == 0 || i == n - 1)) { result.Add(points[i]); continue; }
            var a = points[(i - 1 + n) % n]; var b = points[i]; var c = points[(i + 1) % n];
            double ix = b.x - a.x, iz = b.z - a.z, jx = c.x - b.x, jz = c.z - b.z;
            double cross = ix * jz - iz * jx, dot = ix * jx + iz * jz, scale = Math.Sqrt((ix * ix + iz * iz) * (jx * jx + jz * jz));
            if (scale <= 0 || (Math.Abs(cross) <= 1e-9 * scale && dot > 0)) continue;
            result.Add(b);
        }
        return result;
    }
}
