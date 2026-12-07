using System;
using System.Collections.Generic;

// EN: The placeholder surface pictures of the base ground materials (Docs/GroundSurfacePlan.md 4.5, GS4): tiling noise pictures made offline, never at run time, so they load like hand-drawn art and a mod's PNG.
//     A low-contrast watercolour mottle (periodic fBm, so the picture tiles) plus a sparse mark of the material (short grass strokes, flowers, grains, pebbles, cracks, ripples). No ink outline: the bake adds ink by
//     material. Fixed seeds: running it again gives the same bytes. Recipes are written in design units (Design = 512 across the picture); the picture is rendered at any size, by default
//     Size = 1024 px = 16 m at 64 px/m, one chunk (user 2026-12-07: 64 px/m on PC). Pure (no Unity): RGBA bytes, rows bottom first like Texture2D.
// VI: Ảnh tạm của bộ vật liệu gốc, sinh offline bằng nhiễu lát được + dấu đặc trưng thưa, độ tương phản thấp, không có mực.
public static class PNGroundPlaceholderArt
{
    public const int Size = 1024, Design = 512;

    public enum Mark { None, Grass, Flowers, DryGrass, Specks, Gravel, Grains, Ripples, Streaks, Cracks, Moss, Wavelets }
    public sealed class Recipe
    {
        public string Image;            // path inside the pack, e.g. world/ground/grass.png
        public int Seed;
        public byte[] Base, Second;     // RGB of the mottle's two ends
        public float Contrast;          // how far the mottle goes from Base to Second (0..1)
        public float Grain;             // fine brightness noise (0..0.1)
        public Mark Mark, Extra;
        public byte[] MarkColor, MarkColor2;
        public int MarkCount;
        public Recipe(string image, int seed, string baseColor, string second, float contrast, float grain, Mark mark = Mark.None, string markColor = null, string markColor2 = null, int count = 0, Mark extra = Mark.None)
        {
            Image = image; Seed = seed; Base = Rgb(baseColor); Second = Rgb(second); Contrast = contrast; Grain = grain; Mark = mark; Extra = extra;
            MarkColor = markColor == null ? Base : Rgb(markColor); MarkColor2 = markColor2 == null ? MarkColor : Rgb(markColor2); MarkCount = count;
        }
    }

    // The surfaces of the base materials (4.5); colours near the old placeholder colours so existing maps keep their tone.
    public static readonly Recipe[] Base =
    {
        new Recipe("world/ground/bedrock.png", 11, "#4a4650", "#3a3640", .8f, .05f, Mark.Specks, "#2c2a32", "#5e5a66", 2600),
        new Recipe("world/ground/soil.png", 21, "#8a6a4c", "#765a40", .7f, .04f, Mark.Specks, "#5e4632", "#a08262", 3000),
        new Recipe("world/ground/soil_gravel.png", 22, "#86684c", "#74583e", .7f, .04f, Mark.Gravel, "#a89a8a", "#6e6458", 420),
        new Recipe("world/ground/grass.png", 31, "#74a462", "#62935a", .75f, .03f, Mark.Grass, "#5a8a4c", "#8cbc74", 2200),
        new Recipe("world/ground/grass_flowers.png", 32, "#74a462", "#66985a", .7f, .03f, Mark.Grass, "#5a8a4c", "#8cbc74", 1600, Mark.Flowers),
        new Recipe("world/ground/grass_dry.png", 33, "#9aa462", "#8c9254", .75f, .03f, Mark.DryGrass, "#7c8046", "#b8b478", 2000),
        new Recipe("world/ground/sand.png", 41, "#d8c68c", "#ccb87c", .6f, .03f, Mark.Grains, "#b8a470", "#ece0b4", 5000),
        new Recipe("world/ground/sand_ripples.png", 42, "#d6c48a", "#c8b47a", .5f, .03f, Mark.Ripples, "#b8a470", null, 0, Mark.Grains),
        new Recipe("world/ground/path.png", 51, "#ae9070", "#a0845e", .55f, .035f, Mark.Streaks, "#8e745a", "#c2a888", 260, Mark.Gravel),
        new Recipe("world/ground/stone.png", 61, "#7c7c84", "#6c6c76", .8f, .05f, Mark.Cracks, "#56565e", "#9a9aa2", 70, Mark.Specks),
        new Recipe("world/ground/stone_moss.png", 62, "#7a7e80", "#6a7070", .8f, .05f, Mark.Moss, "#6e8a58", "#56565e", 60, Mark.Cracks),
        new Recipe("world/ground/water.png", 71, "#6c9cb4", "#5c8ca8", .7f, .02f, Mark.Wavelets, "#9cc4d4", "#5482a0", 340),
        new Recipe("world/ground/water_dark.png", 72, "#4e7a98", "#44708c", .7f, .02f, Mark.Wavelets, "#7aa4bc", "#3c6480", 220),
        new Recipe("world/ground/room_floor.png", 81, "#5e4e82", "#544676", .6f, .03f, Mark.Specks, "#4a3e6a", "#6e5e94", 900),
    };

    public static byte[] Rgb(string hex)
    {
        if (hex == null || hex.Length != 7 || hex[0] != '#') throw new FormatException("A colour is #rrggbb: " + hex);
        return new[] { Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16) };
    }

    // ---- periodic value noise (the picture tiles) ----
    private static uint Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)seed * 0x9E3779B1u ^ (uint)x * 0x85EBCA77u ^ (uint)y * 0xC2B2AE3Du;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15; return h;
        }
    }
    private static float Value(int x, int y, int period, int seed) => (Hash(((x % period) + period) % period, ((y % period) + period) % period, seed) & 0xFFFFFF) / (float)0x1000000;
    private static float Smooth(float t) => t * t * (3 - 2 * t);
    // Value noise of `period` cells across the picture, at a pixel.
    public static float Noise(float px, float py, int period, int seed)
    {
        float fx = px / Design * period, fy = py / Design * period; int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy); float tx = Smooth(fx - x0), ty = Smooth(fy - y0);
        float a = Value(x0, y0, period, seed), b = Value(x0 + 1, y0, period, seed), c = Value(x0, y0 + 1, period, seed), d = Value(x0 + 1, y0 + 1, period, seed);
        return a + (b - a) * tx + (c - a) * ty + (a - b - c + d) * tx * ty;
    }
    public static float Fbm(float px, float py, int period, int octaves, int seed)
    {
        float sum = 0, amp = .5f, norm = 0;
        for (int o = 0; o < octaves; o++) { sum += Noise(px, py, period << o, seed + o * 101) * amp; norm += amp; amp *= .5f; }
        return sum / norm;
    }

    // ---- drawing ----
    // Pixels of `N` across; Disc and Line take design units (0..Design) and draw at the canvas resolution.
    private sealed class Canvas
    {
        public readonly int N; public readonly float K;
        public readonly float[] R, G, B;
        public Canvas(int n) { N = n; K = n / (float)Design; R = new float[n * n]; G = new float[n * n]; B = new float[n * n]; }
        public void Blend(int x, int y, byte[] c, float a)
        {
            if (a <= 0) return; if (a > 1) a = 1;
            x = ((x % N) + N) % N; y = ((y % N) + N) % N; int i = y * N + x;
            R[i] += (c[0] / 255f - R[i]) * a; G[i] += (c[1] / 255f - G[i]) * a; B[i] += (c[2] / 255f - B[i]) * a;
        }
        // A soft disc (wraps across the picture's edges).
        public void Disc(float cx, float cy, float radius, byte[] c, float a)
        {
            cx *= K; cy *= K; radius *= K;
            int r = (int)Math.Ceiling(radius + 1);
            for (int y = -r; y <= r; y++) for (int x = -r; x <= r; x++)
            {
                float px = (float)Math.Floor(cx) + x + .5f - cx, py = (float)Math.Floor(cy) + y + .5f - cy;
                float d = (float)Math.Sqrt(px * px + py * py); float cover = Clamp01(radius + .5f - d);
                Blend((int)Math.Floor(cx) + x, (int)Math.Floor(cy) + y, c, cover * a);
            }
        }
        // A soft line of `width` px (wraps).
        public void Line(float x0, float y0, float x1, float y1, float width, byte[] c, float a)
        {
            x0 *= K; y0 *= K; x1 *= K; y1 *= K; width *= K;
            int minX = (int)Math.Floor(Math.Min(x0, x1) - width - 1), maxX = (int)Math.Ceiling(Math.Max(x0, x1) + width + 1), minY = (int)Math.Floor(Math.Min(y0, y1) - width - 1), maxY = (int)Math.Ceiling(Math.Max(y0, y1) + width + 1);
            float dx = x1 - x0, dy = y1 - y0, len2 = Math.Max(1e-6f, dx * dx + dy * dy);
            for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
            {
                float px = x + .5f, py = y + .5f; float t = Clamp01(((px - x0) * dx + (py - y0) * dy) / len2);
                float qx = x0 + dx * t - px, qy = y0 + dy * t - py; float d = (float)Math.Sqrt(qx * qx + qy * qy);
                Blend(x, y, c, Clamp01(width * .5f + .5f - d) * a);
            }
        }
    }
    private static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

    private sealed class Rng
    {
        private uint state;
        public Rng(int seed) { state = (uint)seed * 2654435761u + 1013904223u; }
        public float Next() { unchecked { state ^= state << 13; state ^= state >> 17; state ^= state << 5; } return (state & 0xFFFFFF) / (float)0x1000000; }
        public float Range(float a, float b) => a + (b - a) * Next();
    }

    // The picture of one recipe: size x size RGBA bytes (default Size), alpha 255, rows bottom first. The same recipe at another size is the same picture at another resolution.
    public static byte[] Render(Recipe recipe, int size = Size)
    {
        if (recipe == null) throw new ArgumentNullException(nameof(recipe));
        if (size < 64 || size > 4096) throw new ArgumentOutOfRangeException(nameof(size));
        var canvas = new Canvas(size);
        for (int py = 0; py < size; py++) for (int px = 0; px < size; px++)
        {
            float x = px / canvas.K, y = py / canvas.K;   // design units
            // Watercolour mottle: broad patches warped a little, a slow wash and a fine grain.
            float warp = (Fbm(x, y, 4, 3, recipe.Seed + 7) - .5f) * 40;
            float m = Fbm(x + warp, y - warp, 4, 4, recipe.Seed);
            float t = Clamp01((m - .5f) * 2.4f * recipe.Contrast + .5f);
            float wash = (Fbm(x, y, 2, 2, recipe.Seed + 3) - .5f) * .08f;
            float grain = (Noise(x, y, 128, recipe.Seed + 5) - .5f) * 2 * recipe.Grain + (Noise(x, y, 256, recipe.Seed + 9) - .5f) * recipe.Grain;
            float k = 1 + wash + grain;
            int i = py * size + px;
            canvas.R[i] = (recipe.Base[0] + (recipe.Second[0] - recipe.Base[0]) * t) / 255f * k;
            canvas.G[i] = (recipe.Base[1] + (recipe.Second[1] - recipe.Base[1]) * t) / 255f * k;
            canvas.B[i] = (recipe.Base[2] + (recipe.Second[2] - recipe.Base[2]) * t) / 255f * k;
        }
        DrawMark(canvas, recipe, recipe.Mark, recipe.MarkCount, recipe.Seed + 1000);
        if (recipe.Extra != Mark.None) DrawMark(canvas, recipe, recipe.Extra, ExtraCount(recipe.Extra), recipe.Seed + 2000);
        var bytes = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            bytes[i * 4] = ToByte(canvas.R[i]); bytes[i * 4 + 1] = ToByte(canvas.G[i]); bytes[i * 4 + 2] = ToByte(canvas.B[i]); bytes[i * 4 + 3] = 255;
        }
        return bytes;
    }
    private static int ExtraCount(Mark mark) => mark == Mark.Flowers ? 260 : mark == Mark.Grains ? 2400 : mark == Mark.Gravel ? 90 : mark == Mark.Specks ? 1400 : mark == Mark.Cracks ? 40 : 0;
    private static byte ToByte(float v) => (byte)Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));

    private static void DrawMark(Canvas canvas, Recipe recipe, Mark mark, int count, int seed)
    {
        var rng = new Rng(seed); var c1 = recipe.MarkColor; var c2 = recipe.MarkColor2;
        switch (mark)
        {
            case Mark.Grass: case Mark.DryGrass:
                for (int n = 0; n < count; n++)
                {
                    // Short blades in small tufts, leaning a little, more where the mottle says so.
                    float x = rng.Range(0, Design), y = rng.Range(0, Design);
                    if (Fbm(x, y, 8, 2, recipe.Seed + 41) < .38f && rng.Next() < .6f) continue;
                    int blades = 2 + (int)(rng.Next() * 3);
                    for (int b = 0; b < blades; b++)
                    {
                        float angle = rng.Range(-.5f, .5f) + (float)Math.PI / 2, length = rng.Range(5, 11);
                        float sx = x + rng.Range(-3, 3), sy = y + rng.Range(-2, 2);
                        canvas.Line(sx, sy, sx + (float)Math.Cos(angle) * length, sy + (float)Math.Sin(angle) * length, 1.4f, rng.Next() < .65f ? c1 : c2, mark == Mark.DryGrass ? .38f : .32f);
                    }
                }
                break;
            case Mark.Flowers:
                var white = Rgb("#f4f0e4"); var yellow = Rgb("#f0d860"); var pink = Rgb("#e8a0b4");
                for (int n = 0; n < count; n++)
                {
                    float x = rng.Range(0, Design), y = rng.Range(0, Design); var c = n % 3 == 0 ? yellow : n % 3 == 1 ? white : pink;
                    canvas.Disc(x, y, rng.Range(1.6f, 2.6f), c, .85f); canvas.Disc(x, y, .8f, Rgb("#d8a030"), .6f);
                }
                break;
            case Mark.Specks:
                for (int n = 0; n < count; n++) canvas.Disc(rng.Range(0, Design), rng.Range(0, Design), rng.Range(.5f, 1.4f), rng.Next() < .6f ? c1 : c2, rng.Range(.25f, .5f));
                break;
            case Mark.Grains:
                for (int n = 0; n < count; n++) canvas.Disc(rng.Range(0, Design), rng.Range(0, Design), rng.Range(.4f, .9f), rng.Next() < .5f ? c1 : c2, rng.Range(.2f, .45f));
                break;
            case Mark.Gravel:
                for (int n = 0; n < count; n++)
                {
                    float x = rng.Range(0, Design), y = rng.Range(0, Design), r = rng.Range(2.5f, 5.5f);
                    canvas.Disc(x + .8f, y - .8f, r, Rgb("#4a3e34"), .25f);       // a soft shadow
                    canvas.Disc(x, y, r, rng.Next() < .6f ? c1 : c2, .7f);
                    canvas.Disc(x - r * .3f, y + r * .3f, r * .35f, Rgb("#d8d0c4"), .25f);
                }
                break;
            case Mark.Ripples:
                for (int py = 0; py < canvas.N; py++) for (int px = 0; px < canvas.N; px++)
                {
                    float x = px / canvas.K, y = py / canvas.K;
                    float warp = (Fbm(x, y, 4, 2, recipe.Seed + 61) - .5f) * 60;
                    float phase = (y + warp) / Design * 24 * (float)Math.PI * 2 / 2;     // 12 ripples across the picture (periodic)
                    float band = (float)Math.Pow(Math.Max(0, Math.Sin(phase)), 6);
                    canvas.Blend(px, py, c1, band * .3f);
                }
                break;
            case Mark.Streaks:
                for (int n = 0; n < count; n++)
                {
                    float x = rng.Range(0, Design), y = rng.Range(0, Design), length = rng.Range(14, 40), angle = rng.Range(-.15f, .15f);
                    canvas.Line(x, y, x + (float)Math.Cos(angle) * length, y + (float)Math.Sin(angle) * length, rng.Range(1.2f, 2.4f), rng.Next() < .5f ? c1 : c2, .22f);
                }
                break;
            case Mark.Cracks:
                for (int n = 0; n < count; n++)
                {
                    float x = rng.Range(0, Design), y = rng.Range(0, Design), angle = rng.Range(0, (float)Math.PI * 2);
                    int segments = 3 + (int)(rng.Next() * 4);
                    for (int s = 0; s < segments; s++)
                    {
                        float length = rng.Range(5, 14); angle += rng.Range(-.7f, .7f);
                        float nx = x + (float)Math.Cos(angle) * length, ny = y + (float)Math.Sin(angle) * length;
                        canvas.Line(x, y, nx, ny, 1.2f, c1, .45f); canvas.Line(x + .8f, y + .8f, nx + .8f, ny + .8f, 1f, c2, .2f);
                        x = nx; y = ny;
                    }
                }
                break;
            case Mark.Moss:
                for (int py = 0; py < canvas.N; py++) for (int px = 0; px < canvas.N; px++)
                {
                    float m = Fbm(px / canvas.K, py / canvas.K, 8, 4, recipe.Seed + 71);
                    canvas.Blend(px, py, c1, Clamp01((m - .52f) * 6) * .75f);
                }
                for (int n = 0; n < count * 20; n++) { float x = rng.Range(0, Design), y = rng.Range(0, Design); if (Fbm(x, y, 8, 4, recipe.Seed + 71) > .5f) canvas.Disc(x, y, rng.Range(.6f, 1.4f), Rgb("#88a868"), .5f); }
                break;
            case Mark.Wavelets:
                for (int n = 0; n < count; n++)
                {
                    // Short shallow arcs, light on top and a darker trace under them.
                    float x = rng.Range(0, Design), y = rng.Range(0, Design), width = rng.Range(8, 22), bend = rng.Range(1.5f, 3.5f);
                    float px = x - width / 2, py = y;
                    for (int s = 1; s <= 6; s++)
                    {
                        float t = s / 6f, nx = x - width / 2 + width * t, ny = y + bend * (float)Math.Sin(t * Math.PI);
                        canvas.Line(px, py, nx, ny, 1.3f, c1, .4f); canvas.Line(px, py - 1.6f, nx, ny - 1.6f, 1f, c2, .18f);
                        px = nx; py = ny;
                    }
                }
                break;
        }
    }

    // Mean colour difference (0..255) across the wrap (last column to first, last row to first) and between two neighbouring columns and rows inside: a tiling picture has a wrap seam no larger than its inside steps.
    public static (double edge, double inside) Seams(byte[] rgba)
    {
        int n = (int)Math.Round(Math.Sqrt(rgba.Length / 4.0));
        if (n * n * 4 != rgba.Length) throw new ArgumentException("A square RGBA picture.");
        double edge = 0, inside = 0;
        int At(int x, int y, int c) => rgba[(y * n + x) * 4 + c];
        for (int i = 0; i < n; i++) for (int c = 0; c < 3; c++)
        {
            edge += Math.Abs(At(0, i, c) - At(n - 1, i, c)) + Math.Abs(At(i, 0, c) - At(i, n - 1, c));
            inside += Math.Abs(At(n / 2, i, c) - At(n / 2 - 1, i, c)) + Math.Abs(At(i, n / 2, c) - At(i, n / 2 - 1, c));
        }
        return (edge / (n * 6), inside / (n * 6));
    }
}
