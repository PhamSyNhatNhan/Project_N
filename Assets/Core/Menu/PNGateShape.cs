using System;
using System.Collections.Generic;

// EN: The "gate" outline of a mode card (Docs/Mockups/ModeMenuDemo.html): an elongated hexagon with rounded corners in an 80 x 229 box
//     (ratio 2.86). The path is sampled once into a closed polyline, and a convex strip decomposition (horizontal bands) is provided so the
//     card art can be drawn as a textured mesh with a vertical tint. Pure maths, no Unity types.
// VI: Hình cổng của thẻ chế độ (hộp 80 x 229); đường viền lấy mẫu thành đa giác kín, kèm dải ngang để vẽ ảnh bằng mesh.
public static class PNGateShape
{
    public const float Width = 80f, Height = 229f, Ratio = Height / Width;
    // The demo path: M31.6 11.6 Q40 3 48.4 11.6 L68.6 32.4 Q77 41 77 53 L77 176 Q77 188 68.6 196.6 L48.4 217.4 Q40 226 31.6 217.4 L11.4 196.6 Q3 188 3 176 L3 53 Q3 41 11.4 32.4 Z
    private static readonly float[] Corners =
    {
        // start, control, end of each rounded corner (the straight sides join consecutive corners)
        31.6f, 11.6f, 40f, 3f, 48.4f, 11.6f,
        68.6f, 32.4f, 77f, 41f, 77f, 53f,
        77f, 176f, 77f, 188f, 68.6f, 196.6f,
        48.4f, 217.4f, 40f, 226f, 31.6f, 217.4f,
        11.4f, 196.6f, 3f, 188f, 3f, 176f,
        3f, 53f, 3f, 41f, 11.4f, 32.4f,
    };

    // The upright rhombus of the map ring in an 84 x 200 box: four corners, the tips (top and bottom) softened more than the sides, so the glow and the outline do not turn sharp.
    public const float DiamondWidth = 84f, DiamondHeight = 200f, DiamondRatio = DiamondHeight / DiamondWidth;
    private static readonly float[] DiamondVertices = { 42f, 3f, 81f, 100f, 42f, 197f, 3f, 100f };
    private static readonly float[] DiamondRound = { .13f, .09f, .13f, .09f };   // how far from each vertex the rounding starts, as a fraction of the edge
    public static float[] DiamondOutline(int perCurve = 8)
    {
        if (perCurve < 2 || perCurve > 64) throw new ArgumentOutOfRangeException(nameof(perCurve));
        var points = new List<float>();
        for (int c = 0; c < 4; c++)
        {
            float vx = DiamondVertices[c * 2], vy = DiamondVertices[c * 2 + 1];
            int p = (c + 3) % 4, n = (c + 1) % 4; float r = DiamondRound[c];
            float x0 = vx + (DiamondVertices[p * 2] - vx) * r, y0 = vy + (DiamondVertices[p * 2 + 1] - vy) * r, x1 = vx + (DiamondVertices[n * 2] - vx) * r, y1 = vy + (DiamondVertices[n * 2 + 1] - vy) * r;
            for (int i = 0; i <= perCurve; i++)
            {
                float t = i / (float)perCurve, u = 1 - t;
                points.Add(u * u * x0 + 2 * u * t * vx + t * t * x1);
                points.Add(u * u * y0 + 2 * u * t * vy + t * t * y1);
            }
        }
        return points.ToArray();
    }

    // Closed outline as x0,y0,x1,y1,... (the first point is not repeated). `perCurve` points are taken on each rounded corner.
    public static float[] Outline(int perCurve = 8)
    {
        if (perCurve < 2 || perCurve > 64) throw new ArgumentOutOfRangeException(nameof(perCurve));
        var points = new List<float>();
        for (int c = 0; c < 6; c++)
        {
            float x0 = Corners[c * 6], y0 = Corners[c * 6 + 1], cx = Corners[c * 6 + 2], cy = Corners[c * 6 + 3], x1 = Corners[c * 6 + 4], y1 = Corners[c * 6 + 5];
            for (int i = 0; i <= perCurve; i++)
            {
                float t = i / (float)perCurve, u = 1 - t;
                points.Add(u * u * x0 + 2 * u * t * cx + t * t * x1);
                points.Add(u * u * y0 + 2 * u * t * cy + t * t * y1);
            }
        }
        return points.ToArray();
    }

    // Horizontal bands of the (convex) outline: for each of bands + 1 scanlines, y with the left and right edge x.
    public static void Strips(float[] outline, int bands, out float[] y, out float[] left, out float[] right)
    {
        if (outline == null || outline.Length < 6 || outline.Length % 2 != 0) throw new ArgumentException("Outline needs at least three points.");
        if (bands < 1 || bands > 256) throw new ArgumentOutOfRangeException(nameof(bands));
        y = new float[bands + 1]; left = new float[bands + 1]; right = new float[bands + 1];
        float top = float.MaxValue, bottom = float.MinValue;
        for (int i = 1; i < outline.Length; i += 2) { top = Math.Min(top, outline[i]); bottom = Math.Max(bottom, outline[i]); }
        int n = outline.Length / 2;
        for (int k = 0; k <= bands; k++)
        {
            float yy = top + (bottom - top) * k / bands;
            // The extreme scanlines sit on the flat-ish tips; nudge inward so an edge crossing exists.
            float probe = k == 0 ? yy + 1e-3f : k == bands ? yy - 1e-3f : yy;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                float ax = outline[i * 2], ay = outline[i * 2 + 1], bx = outline[((i + 1) % n) * 2], by = outline[((i + 1) % n) * 2 + 1];
                if ((ay <= probe && by > probe) || (by <= probe && ay > probe))
                {
                    float x = ax + (probe - ay) / (by - ay) * (bx - ax);
                    lo = Math.Min(lo, x); hi = Math.Max(hi, x);
                }
            }
            y[k] = yy; left[k] = lo; right[k] = hi;
        }
    }
}

// EN: A gate shape with everything a card needs to draw it: the box, the closed outline, its horizontal bands, where the name sits and how big it is. `Gate` is the elongated hexagon of the mode ring;
//     `Diamond` is the upright rhombus with softened tips of the map ring (so the two screens read differently at a glance). Pure maths, no Unity types.
// VI: Một hình cổng kèm mọi thứ thẻ cần để vẽ: hộp, viền kín, dải ngang, chỗ đặt tên. `Gate` là lục giác dài của vòng chế độ; `Diamond` là thoi dọc đầu bo của vòng map.
public sealed class PNGateGeometry
{
    public float Width { get; }
    public float Height { get; }
    public float Ratio => Height / Width;
    public float CentreX => Width * .5f;
    public float CentreY => Height * .5f;
    public float[] Outline { get; }
    public float[] StripY { get; }
    public float[] StripLeft { get; }
    public float[] StripRight { get; }
    // The name: top and height as fractions of the box height, inset from each side as a fraction of the width, font size as a fraction of the width, and whether it may wrap onto two lines.
    public float LabelTop { get; }
    public float LabelHeight { get; }
    public float LabelInset { get; }
    public float FontFactor { get; }
    public bool WrapLabel { get; }
    // The thin outer outline is the card outline scaled about the centre.
    public float OuterScaleX { get; }
    public float OuterScaleY { get; }
    // How much wider than the mode ring's card the ring draws this gate (the rhombus is narrow at its tips, so its card is a little wider).
    public float CardScale { get; }

    private PNGateGeometry(float width, float height, float[] outline, float labelTop, float labelHeight, float labelInset, float font, bool wrap, float outerX, float outerY, float cardScale)
    {
        Width = width; Height = height; Outline = outline; LabelTop = labelTop; LabelHeight = labelHeight; LabelInset = labelInset; FontFactor = font; WrapLabel = wrap; OuterScaleX = outerX; OuterScaleY = outerY; CardScale = cardScale;
        PNGateShape.Strips(outline, 24, out var y, out var left, out var right); StripY = y; StripLeft = left; StripRight = right;
    }

    public static readonly PNGateGeometry Gate = new PNGateGeometry(PNGateShape.Width, PNGateShape.Height, PNGateShape.Outline(8), .66f, .1f, 0f, .16f, false, 1.068f, 1.035f, 1f);
    public static readonly PNGateGeometry Diamond = new PNGateGeometry(PNGateShape.DiamondWidth, PNGateShape.DiamondHeight, PNGateShape.DiamondOutline(8), .4f, .2f, .16f, .115f, true, 1.07f, 1.035f, 1.18f);
}
