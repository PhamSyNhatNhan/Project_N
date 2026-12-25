using System;

public readonly struct PNGridPoint
{
    public readonly float X, Z;
    public PNGridPoint(float x, float z) { X = x; Z = z; }
    public override string ToString() => "(" + X.ToString("0.###") + "," + Z.ToString("0.###") + ")";
}

// EN: Distances on the cells of a grid world: how far a point or a straight stretch is from the nearest blocked cell. Pure; the straight way of a body (PNGridWay) and the checks of routes measure with it.
// VI: Khoảng cách trên các ô của world lưới: một điểm hay một đoạn thẳng cách ô chặn gần nhất bao xa. Lối thẳng của thân (PNGridWay) và các bài kiểm đường đo bằng nó.
public static class PNGridGeometry
{
    // Distance from `point` to the nearest blocked cell; `reach` when there is none within it.
    public static float Clearance(PNGridPoint point, IPNNavigationSource source, float reach)
    {
        float best = reach;
        Window(point.X - reach, point.Z - reach, point.X + reach, point.Z + reach, source, (cx, cz, rect) =>
        { float d = PointRect(point.X, point.Z, rect, out _, out _); if (d < best) best = d; });
        return best;
    }

    public static float SegmentClearance(PNGridPoint a, PNGridPoint b, IPNNavigationSource source, float reach)
    {
        float best = reach;
        Window(Math.Min(a.X, b.X) - reach, Math.Min(a.Z, b.Z) - reach, Math.Max(a.X, b.X) + reach, Math.Max(a.Z, b.Z) + reach, source, (cx, cz, rect) =>
        { float d = SegmentRect(a, b, rect, out _, out _, out _); if (d < best) best = d; });
        return best;
    }

    internal struct Rect { public float X0, Z0, X1, Z1; }

    private static void Window(float x0, float z0, float x1, float z1, IPNNavigationSource source, Action<int, int, Rect> visit)
    {
        float c = source.CellSize;
        int i0 = (int)Math.Floor((x0 - source.OriginX) / c), i1 = (int)Math.Floor((x1 - source.OriginX) / c);
        int j0 = (int)Math.Floor((z0 - source.OriginZ) / c), j1 = (int)Math.Floor((z1 - source.OriginZ) / c);
        for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++)
        {
            if (!source.Blocks(i, j)) continue;
            // the world's edge is a wall too, but a body is never asked to avoid the whole outside: only cells beside the grid count
            if (i < -1 || j < -1 || i > source.Width || j > source.Depth) continue;
            visit(i, j, new Rect { X0 = source.OriginX + i * c, Z0 = source.OriginZ + j * c, X1 = source.OriginX + (i + 1) * c, Z1 = source.OriginZ + (j + 1) * c });
        }
    }

    private static float PointRect(float px, float pz, Rect r, out float nearestX, out float nearestZ)
    {
        nearestX = Math.Max(r.X0, Math.Min(px, r.X1)); nearestZ = Math.Max(r.Z0, Math.Min(pz, r.Z1));
        float dx = px - nearestX, dz = pz - nearestZ; return (float)Math.Sqrt(dx * dx + dz * dz);
    }

    private static float PointSegment(float px, float pz, PNGridPoint a, PNGridPoint b, out float t)
    {
        float dx = b.X - a.X, dz = b.Z - a.Z, len2 = dx * dx + dz * dz;
        t = len2 < 1e-12f ? 0 : Math.Max(0, Math.Min(1, ((px - a.X) * dx + (pz - a.Z) * dz) / len2));
        float qx = a.X + dx * t - px, qz = a.Z + dz * t - pz; return (float)Math.Sqrt(qx * qx + qz * qz);
    }

    // Distance between a segment and a rectangle. `corner` is the rectangle's nearest point, `onSegment` the parameter of the segment's nearest point (0 or 1 = an end point).
    internal static float SegmentRect(PNGridPoint a, PNGridPoint b, Rect r, out PNGridPoint corner, out PNGridPoint segmentPoint, out float onSegment)
    {
        // a segment that crosses the rectangle is at distance 0
        float t0 = 0, t1 = 1, dx = b.X - a.X, dz = b.Z - a.Z;
        bool crosses = Clip(-dx, a.X - r.X0, ref t0, ref t1) && Clip(dx, r.X1 - a.X, ref t0, ref t1) && Clip(-dz, a.Z - r.Z0, ref t0, ref t1) && Clip(dz, r.Z1 - a.Z, ref t0, ref t1);
        if (crosses)
        {
            float tm = (t0 + t1) * .5f; segmentPoint = new PNGridPoint(a.X + dx * tm, a.Z + dz * tm); corner = segmentPoint; onSegment = tm; return 0;
        }
        float best = float.MaxValue; corner = default; segmentPoint = default; onSegment = 0;
        float d = PointRect(a.X, a.Z, r, out float nx, out float nz);
        if (d < best) { best = d; corner = new PNGridPoint(nx, nz); segmentPoint = a; onSegment = 0; }
        d = PointRect(b.X, b.Z, r, out nx, out nz);
        if (d < best) { best = d; corner = new PNGridPoint(nx, nz); segmentPoint = b; onSegment = 1; }
        for (int k = 0; k < 4; k++)
        {
            float cx = (k & 1) == 0 ? r.X0 : r.X1, cz = (k & 2) == 0 ? r.Z0 : r.Z1;
            d = PointSegment(cx, cz, a, b, out float t);
            if (d < best) { best = d; corner = new PNGridPoint(cx, cz); segmentPoint = new PNGridPoint(a.X + dx * t, a.Z + dz * t); onSegment = t; }
        }
        return best;
    }

    // Liang-Barsky step.
    private static bool Clip(float p, float q, ref float t0, ref float t1)
    {
        if (Math.Abs(p) < 1e-9f) return q >= 0;
        float r = q / p;
        if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
        else { if (r < t0) return false; if (r < t1) t1 = r; }
        return true;
    }
}
