using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: Pictures for look mode `drawn` (Docs/GroundSurfacePlan.md 5.4, GS6), pure (no Unity): RGBA bytes, rows bottom first like Texture2D.
//     - The frame SHEET of a `frames` material (5.4 "tờ mẫu"): every key it must draw (PNGroundDrawnGeometry.RequiredKeys) laid out in a grid at the ground density, each cell showing the shape's
//       silhouette, its exposed sides in red and its touched but joined sides in green, with an index number above it; plus the `frames` JSON whose rects are those cells. An artist paints over the
//       cells and ships the picture with that JSON.
//     - Placeholder art for the GS6 draft (made offline, like the GS4 surfaces): a flagstone frame atlas painted into a sheet's cells (slabs, edges cut with a dark rim where a side is exposed or the
//       shape is cut, flush where a neighbour of the same material joins) and an edge-strip set (straight strip, convex and concave corner) of an inked, tufted grass edge.
// VI: Ảnh cho chế độ `drawn`: tờ mẫu frame (lưới mọi khóa cần vẽ, cạnh hở đỏ, cạnh nối xanh, số thứ tự) + JSON frames; ảnh tạm cho nháp GS6 (atlas đá lát, bộ dải mép cỏ).
public static class PNGroundDrawnArt
{
    private const int L = PNGroundLimits.Lattice;
    public const int Columns = 8, Padding = 6, LabelHeight = 14;

    public sealed class Cell
    {
        public string Shape; public int Exposed, Variant, Copy; public PNGroundShape Geometry;
        public int X, Y, Width, Height;   // rect in the sheet, origin top-left
    }
    public sealed class Sheet
    {
        public int Width, Height, PixelsPerMetre; public double Margin;
        public readonly List<Cell> Cells = new List<Cell>();
        // The `frames` array for the material's drawn block.
        public JArray Frames() => new JArray(Cells.Select(c => new JObject { ["shape"] = c.Shape, ["exposed"] = PNGroundSides.Format(c.Exposed), ["variant"] = c.Variant, ["rect"] = new JArray(c.X, c.Y, c.Width, c.Height) }));
        public string Legend() => string.Join("\n", Cells.Select((c, i) => i + "\t" + c.Shape + "\t[" + PNGroundSides.Format(c.Exposed) + "]\tv" + c.Variant + (c.Copy > 0 ? "\tcopy " + c.Copy : "") + "\trect " + c.X + "," + c.Y + "," + c.Width + "," + c.Height));
    }

    // Lays the keys out in rows of Columns cells; each cell is the footprint (2 m per ground cell) plus `margin` on every side at `pixelsPerMetre`. `copies` adds extra frames of a key (picked per cell by seed).
    public static Sheet Layout(IReadOnlyList<(string shape, int exposed, int variant)> keys, Func<string, PNGroundShape> shapeOf, int pixelsPerMetre, double margin, Func<(string, int, int), int> copies = null)
    {
        var sheet = new Sheet { PixelsPerMetre = pixelsPerMetre, Margin = margin };
        var items = new List<Cell>();
        foreach (var key in keys)
        {
            var shape = shapeOf(key.shape) ?? throw new ArgumentException("Unknown shape " + key.shape);
            int extra = copies?.Invoke(key) ?? 0;
            for (int c = 0; c <= extra; c++)
                items.Add(new Cell { Shape = key.shape, Exposed = key.exposed, Variant = key.variant, Copy = c, Geometry = shape,
                    Width = (int)Math.Round((shape.SizeX * PNGridWorldLimits.GroundMeters + 2 * margin) * pixelsPerMetre), Height = (int)Math.Round((shape.SizeZ * PNGridWorldLimits.GroundMeters + 2 * margin) * pixelsPerMetre) });
        }
        int columnWidth = items.Count == 0 ? 1 : items.Max(c => c.Width) + Padding, y = Padding;
        for (int row = 0; row * Columns < items.Count; row++)
        {
            var line = items.Skip(row * Columns).Take(Columns).ToList();
            int height = line.Max(c => c.Height);
            for (int i = 0; i < line.Count; i++) { line[i].X = Padding + i * columnWidth; line[i].Y = y + LabelHeight; }
            y += LabelHeight + height + Padding;
        }
        sheet.Cells.AddRange(items);
        sheet.Width = Padding + Math.Min(Columns, Math.Max(1, items.Count)) * columnWidth; sheet.Height = Math.Max(y, 1);
        return sheet;
    }

    // ---- the template sheet ----
    public static byte[] Template(Sheet sheet)
    {
        var rgba = new byte[sheet.Width * sheet.Height * 4];
        for (int i = 0; i < rgba.Length; i += 4) { rgba[i] = 236; rgba[i + 1] = 236; rgba[i + 2] = 232; rgba[i + 3] = 255; }
        for (int index = 0; index < sheet.Cells.Count; index++)
        {
            var c = sheet.Cells[index];
            int touched = PNGroundDrawnGeometry.TouchedSides(c.Geometry, c.Variant);
            Paint(rgba, sheet, c, (mx, mz, inside, footprint) =>
            {
                if (!footprint) return ((mx * 4 + mz * 4) % 2 < 1 ? (byte)214 : (byte)204, (byte)204, (byte)208, (byte)255);   // margin: hatched grey
                if (!inside) return ((byte)250, (byte)250, (byte)250, (byte)255);
                return ((byte)150, (byte)166, (byte)190, (byte)255);
            });
            // Side bars: red where exposed, green where touched and joined.
            int bar = Math.Max(2, sheet.PixelsPerMetre / 16);
            for (int side = 0; side < 4; side++)
            {
                int mask = 1 << side; if ((touched & mask) == 0) continue;
                bool exposed = (c.Exposed & mask) != 0;
                byte r = exposed ? (byte)214 : (byte)70, g = exposed ? (byte)52 : (byte)170, b = exposed ? (byte)52 : (byte)84;
                int m = (int)Math.Round(sheet.Margin * sheet.PixelsPerMetre), fw = c.Width - 2 * m, fh = c.Height - 2 * m;
                for (int k = 0; k < (side % 2 == 0 ? fw : fh); k++)
                    for (int t = 0; t < bar; t++)
                    {
                        int px, py;   // top-left origin inside the footprint
                        if (mask == PNGroundSides.N) { px = k; py = t; } else if (mask == PNGroundSides.S) { px = k; py = fh - 1 - t; } else if (mask == PNGroundSides.E) { px = fw - 1 - t; py = k; } else { px = t; py = k; }
                        Set(rgba, sheet.Width, sheet.Height, c.X + m + px, c.Y + m + py, r, g, b, 255);
                    }
            }
            Digits(rgba, sheet.Width, sheet.Height, c.X, c.Y - LabelHeight + 2, index.ToString(), 2);
        }
        return rgba;
    }

    // ---- placeholder flagstone frames ----
    public static byte[] FlagstoneAtlas(Sheet sheet, int seed = 1)
    {
        var rgba = new byte[sheet.Width * sheet.Height * 4];
        foreach (var c in sheet.Cells)
        {
            int touched = PNGroundDrawnGeometry.TouchedSides(c.Geometry, c.Variant);
            // The edges a cut (with a rim) is drawn on: every polygon edge that is not on a joined side.
            var open = new List<(double ax, double az, double bx, double bz)>();
            int wx = c.Geometry.SizeX * L, wz = c.Geometry.SizeZ * L;
            foreach (var p in c.Geometry.Polygons(c.Variant))
                for (int i = 0; i < p.Count; i++)
                {
                    int x0 = p.X(i), z0 = p.Z(i), x1 = p.X((i + 1) % p.Count), z1 = p.Z((i + 1) % p.Count); int side = 0;
                    if (z0 == z1 && x0 != x1) side = z0 == 0 ? PNGroundSides.S : z0 == wz ? PNGroundSides.N : 0;
                    else if (x0 == x1 && z0 != z1) side = x0 == 0 ? PNGroundSides.W : x0 == wx ? PNGroundSides.E : 0;
                    if (side != 0 && (c.Exposed & side) == 0) continue;
                    double k = PNGridWorldLimits.GroundMeters / (double)L; open.Add((x0 * k, z0 * k, x1 * k, z1 * k));
                }
            int variation = c.Copy;
            Paint(rgba, sheet, c, (mx, mz, inside, footprint) =>
            {
                if (!inside) return (0, 0, 0, 0);
                double d = double.MaxValue;
                foreach (var e in open) d = Math.Min(d, Distance(mx, mz, e.ax, e.az, e.bx, e.bz));
                // A hand-cut edge: inset 3-8 cm, wobbling with position (periodic per 2 m so joined cells agree).
                double cut = .03 + .05 * PNGroundPlaceholderArt.Noise((float)(mx * 8), (float)(mz * 8), 16, seed + 3);
                if (d < cut) return (0, 0, 0, 0);
                double rim = .035;
                byte r0, g0, b0;
                // Slabs: 1 m in the plain copy, an offset row in copy 1, one big slab with a crack in copy 2.
                double sx = mx, sz = mz;
                if (variation == 1 && ((int)Math.Floor(sz) & 1) == 1) sx += .5;
                bool mortar;
                if (variation == 2) mortar = Math.Abs(sx - sz * .6 - .3) < .015 || Math.Abs(sx - sz * .6 - .3 - 1.2) < .015;
                else mortar = Frac(sx) < .03 || Frac(sx) > .97 || Frac(sz) < .03 || Frac(sz) > .97;
                int slab = variation == 2 ? 0 : (int)Math.Floor(sx) * 7 + (int)Math.Floor(sz) * 13;
                double tone = .92 + .1 * Hash01(slab, seed) + .06 * (PNGroundPlaceholderArt.Fbm((float)(mx * 16), (float)(mz * 16), 32, 3, seed + 11) - .5);
                if (mortar) { r0 = 104; g0 = 98; b0 = 90; }
                else { r0 = Clamp(154 * tone); g0 = Clamp(148 * tone); b0 = Clamp(138 * tone); }
                if (d < cut + rim) { double t = (d - cut) / rim; r0 = Clamp(70 + (r0 - 70) * t * t); g0 = Clamp(66 + (g0 - 66) * t * t); b0 = Clamp(60 + (b0 - 60) * t * t); }
                double edgeAlpha = Math.Min(1, (d - cut) * sheet.PixelsPerMetre);   // one pixel of antialias at the cut
                return (r0, g0, b0, Clamp(255 * edgeAlpha));
            });
        }
        return rgba;
    }

    // ---- placeholder edge strokes (an inked, tufted grass edge) ----
    // Straight strip: `tileMetres` along the edge by `widthMetres` across at `pixelsPerMetre`; v = 0 outside (bottom row), 1 inside. Tiles along u.
    public static byte[] StrokeStraight(int pixelsPerMetre, double widthMetres, double tileMetres, out int width, out int height, int seed = 5)
    {
        width = (int)Math.Round(tileMetres * pixelsPerMetre); height = (int)Math.Round(widthMetres * pixelsPerMetre);
        var rgba = new byte[width * height * 4]; int period = (int)Math.Round(tileMetres * 8);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double u = (x + .5) / pixelsPerMetre, v = (y + .5) / height;
                double d = (v - .5) * widthMetres - .025 * (PNGroundPlaceholderArt.Fbm((float)(u * 8), 0, period, 2, seed) - .5) * 2;
                Put(rgba, width, x, y, EdgeProfile(d, u * 37, seed));
            }
        return rgba;
    }
    // Corner: a square of the strokes width. Convex: the edge comes in from the left along the middle and turns up (the region is the upper-left quarter). Concave: it turns down (the region is all but
    // the lower-left quarter, the outside).
    public static byte[] StrokeCorner(int pixelsPerMetre, double widthMetres, bool convex, out int size, int seed = 5)
    {
        size = (int)Math.Round(widthMetres * pixelsPerMetre); var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double px = ((x + .5) / size - .5) * widthMetres, pz = ((y + .5) / size - .5) * widthMetres, d;
                if (convex) d = px <= 0 && pz >= 0 ? Math.Min(-px, pz) : -Math.Sqrt(Math.Max(px, 0) * Math.Max(px, 0) + Math.Max(-pz, 0) * Math.Max(-pz, 0));
                else d = px < 0 && pz < 0 ? -Math.Min(-px, -pz) : Math.Sqrt(Math.Max(px, 0) * Math.Max(px, 0) + Math.Max(pz, 0) * Math.Max(pz, 0));
                Put(rgba, size, x, y, EdgeProfile(d, (px + pz) * 37, seed));
            }
        return rgba;
    }

    // d: metres from the edge, positive inside. A dark ink line on the edge, grass tufts fading inward, a few tufts spilling out.
    private static (byte, byte, byte, byte) EdgeProfile(double d, double along, int seed)
    {
        double line = .016, ad = Math.Abs(d);
        double strand = PNGroundPlaceholderArt.Noise((float)along, (float)(d * 30), 64, seed + 7);
        if (ad < line + .006)
        {
            double a = Math.Min(1, (line + .006 - ad) / .006);
            return (52, 60, 38, Clamp(235 * a));
        }
        if (d > 0)
        {
            double fade = Math.Max(0, 1 - (d - line) / .2);
            double a = Math.Pow(fade, 1.4) * (.55 + .45 * strand);
            return (Clamp(96 + 30 * strand), Clamp(134 + 26 * strand), Clamp(70 + 10 * strand), Clamp(255 * a));
        }
        double outside = Math.Max(0, 1 - (-d - line) / .16);
        double tuft = strand > .62 ? (strand - .62) / .38 : 0;
        return (92, 128, 66, Clamp(220 * outside * tuft));
    }

    // ---- helpers ----
    // Calls `colour` for every pixel of a cell with its position in metres from the footprint's lower-left corner (z up), whether the shape covers it and whether it lies in the footprint.
    private static void Paint(byte[] rgba, Sheet sheet, Cell c, Func<double, double, bool, bool, (byte, byte, byte, byte)> colour)
    {
        double ppm = sheet.PixelsPerMetre, margin = sheet.Margin, k = L / (double)PNGridWorldLimits.GroundMeters;
        double fw = c.Geometry.SizeX * PNGridWorldLimits.GroundMeters, fh = c.Geometry.SizeZ * PNGridWorldLimits.GroundMeters;
        for (int py = 0; py < c.Height; py++)
            for (int px = 0; px < c.Width; px++)
            {
                double mx = (px + .5) / ppm - margin, mz = (c.Height - py - .5) / ppm - margin;
                bool footprint = mx >= 0 && mz >= 0 && mx < fw && mz < fh;
                bool inside = footprint && c.Geometry.Contains(c.Variant, (int)Math.Floor(mx * k), (int)Math.Floor(mz * k));
                var (r, g, b, a) = colour(mx, mz, inside, footprint);
                Set(rgba, sheet.Width, sheet.Height, c.X + px, c.Y + py, r, g, b, a);
            }
    }
    // Top-left origin pixel into bottom-first rows.
    private static void Set(byte[] rgba, int width, int height, int x, int yTop, byte r, byte g, byte b, byte a)
    {
        if (x < 0 || yTop < 0 || x >= width || yTop >= height) return;
        int i = ((height - 1 - yTop) * width + x) * 4; rgba[i] = r; rgba[i + 1] = g; rgba[i + 2] = b; rgba[i + 3] = a;
    }
    private static void Put(byte[] rgba, int width, int x, int y, (byte r, byte g, byte b, byte a) c) { int i = (y * width + x) * 4; rgba[i] = c.r; rgba[i + 1] = c.g; rgba[i + 2] = c.b; rgba[i + 3] = c.a; }
    private static double Distance(double px, double pz, double ax, double az, double bx, double bz)
    {
        double ex = bx - ax, ez = bz - az, t = ((px - ax) * ex + (pz - az) * ez) / Math.Max(ex * ex + ez * ez, 1e-12);
        t = Math.Max(0, Math.Min(1, t)); double dx = px - (ax + ex * t), dz = pz - (az + ez * t); return Math.Sqrt(dx * dx + dz * dz);
    }
    private static double Frac(double v) => v - Math.Floor(v);
    private static double Hash01(int n, int seed) { unchecked { uint h = (uint)(n * 374761393 + seed * 668265263); h = (h ^ (h >> 13)) * 1274126177; return (h & 0xFFFF) / 65535.0; } }
    private static byte Clamp(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v)));

    // A 3 x 5 digit font, `scale` px per dot, black, top-left origin.
    private static readonly string[] Font =
    {
        "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
        "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111"
    };
    private static void Digits(byte[] rgba, int width, int height, int x, int y, string text, int scale)
    {
        foreach (char ch in text)
        {
            var glyph = Font[ch - '0'];
            for (int row = 0; row < 5; row++) for (int col = 0; col < 3; col++)
                if (glyph[row * 3 + col] == '1') for (int sy = 0; sy < scale; sy++) for (int sx = 0; sx < scale; sx++) Set(rgba, width, height, x + col * scale + sx, y + row * scale + sy, 30, 30, 34, 255);
            x += 4 * scale;
        }
    }
}
