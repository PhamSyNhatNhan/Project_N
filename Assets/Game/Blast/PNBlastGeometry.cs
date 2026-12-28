using System;

// Pure planar geometry of the blast shapes (no Unity types), so the standalone smoke suite can check it.
public static class PNBlastGeometry
{
    // A filled circle (centre, radius) against an axis-aligned footprint on XZ, boundary included.
    public static bool CircleIntersectsBox(float cx, float cz, float radius, float minX, float minZ, float maxX, float maxZ)
    {
        if (!(radius > 0f) || float.IsInfinity(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        double dx = cx < minX ? minX - cx : cx > maxX ? cx - maxX : 0d, dz = cz < minZ ? minZ - cz : cz > maxZ ? cz - maxZ : 0d;
        return dx * dx + dz * dz <= (double)radius * radius + 1e-9;
    }
    // A filled regular polygon (`sides` 3..16, circumradius `radius`, first vertex at +z turned by `degrees`) against an axis-aligned footprint on XZ, boundary included (SAT).
    public static bool PolygonIntersectsBox(float cx, float cz, float radius, int sides, float degrees, float minX, float minZ, float maxX, float maxZ)
    {
        if (!(radius > 0f) || float.IsInfinity(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (sides < 3 || sides > 16) throw new ArgumentOutOfRangeException(nameof(sides));
        var vx = new double[sides]; var vz = new double[sides]; double turn = degrees * Math.PI / 180d;
        for (int i = 0; i < sides; i++)
        {
            double a = turn + i * 2d * Math.PI / sides;           // 0 is +z, like the triangle of the Starweaver
            vx[i] = cx + radius * Math.Sin(a); vz[i] = cz + radius * Math.Cos(a);
        }
        if (!Axis(1, 0, vx, vz, minX, minZ, maxX, maxZ) || !Axis(0, 1, vx, vz, minX, minZ, maxX, maxZ)) return false;
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            if (!Axis(-(vz[j] - vz[i]), vx[j] - vx[i], vx, vz, minX, minZ, maxX, maxZ)) return false;
        }
        return true;
    }
    // A band along a segment of `length` through (cx, cz), `radius` to each side and round at both ends, turned by `degrees` (0 = along +z, clockwise from above like the polygon) against an axis-aligned footprint on XZ,
    // boundary included: the distance from the segment to the box.
    public static bool StripIntersectsBox(float cx, float cz, float length, float radius, float degrees, float minX, float minZ, float maxX, float maxZ)
    {
        if (!(radius > 0f) || float.IsInfinity(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!(length > 0f) || float.IsInfinity(length)) throw new ArgumentOutOfRangeException(nameof(length));
        double turn = degrees * Math.PI / 180d, dx = Math.Sin(turn) * length, dz = Math.Cos(turn) * length, ax = cx - dx * .5, az = cz - dz * .5;
        // The part of the segment inside the box (Liang-Barsky): any at all and they meet.
        double from = 0d, to = 1d;
        if (Clip(-dx, ax - minX, ref from, ref to) && Clip(dx, maxX - ax, ref from, ref to) && Clip(-dz, az - minZ, ref from, ref to) && Clip(dz, maxZ - az, ref from, ref to)) return true;
        // Apart, an end of the segment or a corner of the box is one of the two nearest points.
        double best = Math.Min(ToBox(ax, az), ToBox(ax + dx, az + dz));
        foreach (var (x, z) in new[] { ((double)minX, (double)minZ), (minX, maxZ), (maxX, minZ), (maxX, maxZ) })
        { double u = Math.Max(0d, Math.Min(1d, ((x - ax) * dx + (z - az) * dz) / ((double)length * length))), ex = ax + dx * u - x, ez = az + dz * u - z; best = Math.Min(best, ex * ex + ez * ez); }
        return best <= (double)radius * radius + 1e-9;
        double ToBox(double x, double z) { double ox = x < minX ? minX - x : x > maxX ? x - maxX : 0d, oz = z < minZ ? minZ - z : z > maxZ ? z - maxZ : 0d; return ox * ox + oz * oz; }
    }
    private static bool Clip(double p, double q, ref double from, ref double to)
    {
        if (p == 0d) return q >= 0d;
        double r = q / p; if (p < 0d) { if (r > to) return false; if (r > from) from = r; } else { if (r < from) return false; if (r < to) to = r; }
        return true;
    }
    private static bool Axis(double x, double z, double[] vx, double[] vz, float minX, float minZ, float maxX, float maxZ)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        for (int i = 0; i < vx.Length; i++) { double d = x * vx[i] + z * vz[i]; if (d < lo) lo = d; if (d > hi) hi = d; }
        double mid = x * (minX + maxX) * .5 + z * (minZ + maxZ) * .5, extent = Math.Abs(x) * (maxX - minX) * .5 + Math.Abs(z) * (maxZ - minZ) * .5;
        return hi + 1e-6 >= mid - extent && lo - 1e-6 <= mid + extent;
    }
}
