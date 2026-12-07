using System;
using System.Collections.Generic;
using System.Linq;

// EN: The canonical geometry of a ground shape (Docs/GroundSurfacePlan.md 4.3, GS1). Whatever implementation made a shape (the built-in polygon one or a mod's code), the engine keeps only this: per variant, 1 to
//     PNGroundLimits.MaxPolygons simple polygons with disjoint insides on the integer lattice (PNGroundLimits.Lattice units per ground cell), at most PNGroundLimits.MaxVertices vertices each, inside the shape's frame,
//     counter-clockwise, starting at their lowest vertex. Everything that plays by a shape (which layer covers a navigation cell, the barriers, the falling rule) reads this form with integer arithmetic, so every
//     machine derives the same; implementation code is never called again after content loading.
// VI: Hình học chuẩn của hình nền: mỗi biến thể là 1-4 đa giác đơn trên lưới nguyên, trong khung hình, ngược chiều kim đồng hồ. Luật chơi chỉ đọc dạng này bằng toán nguyên.
public sealed class PNGroundPolygon
{
    private readonly int[] xs, zs;
    public int Count => xs.Length;
    public int X(int i) => xs[i];
    public int Z(int i) => zs[i];
    // Twice the signed area (positive: counter-clockwise).
    public long TwiceArea { get; }

    internal PNGroundPolygon(int[] xs, int[] zs)
    {
        this.xs = xs; this.zs = zs;
        long a = 0; for (int i = 0, j = xs.Length - 1; i < xs.Length; j = i++) a += (long)xs[j] * zs[i] - (long)xs[i] * zs[j];
        TwiceArea = a;
    }

    // Crossing test with integer arithmetic and a half-open rule, so a point on a shared edge belongs to exactly one side and every machine answers alike.
    public bool Contains(int px, int pz)
    {
        bool inside = false;
        for (int i = 0, j = xs.Length - 1; i < xs.Length; j = i++)
        {
            int zi = zs[i], zj = zs[j];
            if (zi > pz == zj > pz) continue;
            long dz = zj - zi, lhs = (long)(px - xs[i]) * dz, rhs = (long)(pz - zi) * (xs[j] - xs[i]);
            if (dz > 0 ? lhs < rhs : lhs > rhs) inside = !inside;
        }
        return inside;
    }

    // The part of the rectangle [x0,x1] x [z0,z1] (lattice units) inside the polygon, as an area in lattice units squared.
    public double AreaInside(double x0, double z0, double x1, double z1)
    {
        var points = new List<(double x, double z)>(xs.Length + 4);
        for (int i = 0; i < xs.Length; i++) points.Add((xs[i], zs[i]));
        points = Clip(points, p => p.x >= x0, (a, b) => Cross(a, b, x0, true));
        points = Clip(points, p => p.x <= x1, (a, b) => Cross(a, b, x1, true));
        points = Clip(points, p => p.z >= z0, (a, b) => Cross(a, b, z0, false));
        points = Clip(points, p => p.z <= z1, (a, b) => Cross(a, b, z1, false));
        double area = 0;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++) area += points[j].x * points[i].z - points[i].x * points[j].z;
        return Math.Abs(area) / 2;
    }
    private static (double x, double z) Cross((double x, double z) a, (double x, double z) b, double at, bool vertical)
    {
        if (vertical) { double t = (at - a.x) / (b.x - a.x); return (at, a.z + t * (b.z - a.z)); }
        double s = (at - a.z) / (b.z - a.z); return (a.x + s * (b.x - a.x), at);
    }
    private static List<(double x, double z)> Clip(List<(double x, double z)> input, Func<(double x, double z), bool> inside, Func<(double x, double z), (double x, double z), (double x, double z)> cross)
    {
        var output = new List<(double x, double z)>(input.Count + 2);
        for (int i = 0; i < input.Count; i++)
        {
            var current = input[i]; var previous = input[(i + input.Count - 1) % input.Count];
            bool ci = inside(current), pi = inside(previous);
            if (ci) { if (!pi) output.Add(cross(previous, current)); output.Add(current); }
            else if (pi) output.Add(cross(previous, current));
        }
        return output;
    }

    public override string ToString() => string.Join(" ", Enumerable.Range(0, xs.Length).Select(i => "(" + xs[i] + "," + zs[i] + ")"));
}

public sealed class PNGroundShape
{
    public const string SquareId = "project_n:shape.square";
    public string Id { get; }
    // The frame in ground cells (1..PNGroundLimits.MaxShapeCells on each side); the anchor is the lower-left cell.
    public int SizeX { get; }
    public int SizeZ { get; }
    public int Variants => variants.Length;
    public bool IsMultiCell => SizeX > 1 || SizeZ > 1;
    private readonly PNGroundPolygon[][] variants;
    public IReadOnlyList<PNGroundPolygon> Polygons(int variant) => variants[variant];

    private PNGroundShape(string id, int sizeX, int sizeZ, PNGroundPolygon[][] variants) { Id = id; SizeX = sizeX; SizeZ = sizeZ; this.variants = variants; }

    // The full square of one ground cell: shape index 0 of every world, the only shape a bottom layer may have.
    public static readonly PNGroundShape Square = Create(SquareId, 1, 1, new[] { new[] { new[] { (0, 0), (PNGroundLimits.Lattice, 0), (PNGroundLimits.Lattice, PNGroundLimits.Lattice), (0, PNGroundLimits.Lattice) } } });

    // True when the variant covers its whole frame (one rectangle equal to the frame).
    public bool IsFull(int variant) => variants[variant].Sum(p => p.TwiceArea) == 2L * SizeX * SizeZ * PNGroundLimits.Lattice * PNGroundLimits.Lattice;

    // Point in frame coordinates (lattice units from the anchor's lower-left corner).
    public bool Contains(int variant, int px, int pz)
    {
        var polygons = variants[variant];
        for (int i = 0; i < polygons.Length; i++) if (polygons[i].Contains(px, pz)) return true;
        return false;
    }

    // Fraction (0..1) of the rectangle (frame coordinates) the variant covers.
    public double Coverage(int variant, double x0, double z0, double x1, double z1)
    {
        double total = 0; foreach (var polygon in variants[variant]) total += polygon.AreaInside(x0, z0, x1, z1);
        double area = (x1 - x0) * (z1 - z0);
        return area <= 0 ? 0 : Math.Min(1, total / area);
    }

    // Checks and canonicalises the output of a shape implementation; throws FormatException naming what is wrong. `perVariant[v]` is the list of polygons of variant v, each a list of lattice points.
    public static PNGroundShape Create(string id, int sizeX, int sizeZ, IReadOnlyList<IReadOnlyList<IReadOnlyList<(int x, int z)>>> perVariant)
    {
        if (string.IsNullOrEmpty(id)) throw new FormatException("A ground shape needs an id.");
        if (sizeX < 1 || sizeZ < 1 || sizeX > PNGroundLimits.MaxShapeCells || sizeZ > PNGroundLimits.MaxShapeCells) throw new FormatException("Shape " + id + ": a shape is 1 to " + PNGroundLimits.MaxShapeCells + " ground cells on a side.");
        if (perVariant == null || perVariant.Count < 1 || perVariant.Count > PNGroundLimits.MaxVariants) throw new FormatException("Shape " + id + " has 1 to " + PNGroundLimits.MaxVariants + " variants.");
        int width = sizeX * PNGroundLimits.Lattice, depth = sizeZ * PNGroundLimits.Lattice;
        var result = new PNGroundPolygon[perVariant.Count][];
        for (int v = 0; v < perVariant.Count; v++)
        {
            string what = "Shape " + id + " variant " + v;
            var polygons = perVariant[v];
            if (polygons == null || polygons.Count < 1 || polygons.Count > PNGroundLimits.MaxPolygons) throw new FormatException(what + " has 1 to " + PNGroundLimits.MaxPolygons + " polygons.");
            var list = new PNGroundPolygon[polygons.Count];
            for (int p = 0; p < polygons.Count; p++) list[p] = Canonical(polygons[p], width, depth, what + " polygon " + p);
            for (int a = 0; a < list.Length; a++) for (int b = a + 1; b < list.Length; b++) Disjoint(list[a], list[b], what + " polygons " + a + " and " + b);
            result[v] = list.OrderBy(x => x.Z(0)).ThenBy(x => x.X(0)).ToArray();
        }
        return new PNGroundShape(id, sizeX, sizeZ, result);
    }

    private static PNGroundPolygon Canonical(IReadOnlyList<(int x, int z)> input, int width, int depth, string what)
    {
        if (input == null) throw new FormatException(what + " is missing.");
        var points = new List<(int x, int z)>();
        foreach (var p in input)
        {
            if (p.x < 0 || p.z < 0 || p.x > width || p.z > depth) throw new FormatException(what + ": point (" + p.x + "," + p.z + ") is outside the frame 0.." + width + " x 0.." + depth + ".");
            if (points.Count == 0 || points[points.Count - 1] != p) points.Add(p);
        }
        while (points.Count > 1 && points[0] == points[points.Count - 1]) points.RemoveAt(points.Count - 1);
        // drop vertices on a straight line; a path that turns back on itself is refused
        bool changed = true;
        while (changed && points.Count >= 3)
        {
            changed = false;
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[(i + points.Count - 1) % points.Count]; var b = points[i]; var c = points[(i + 1) % points.Count];
                long cross = (long)(b.x - a.x) * (c.z - b.z) - (long)(b.z - a.z) * (c.x - b.x);
                if (cross != 0) continue;
                long dot = (long)(b.x - a.x) * (c.x - b.x) + (long)(b.z - a.z) * (c.z - b.z);
                if (dot < 0) throw new FormatException(what + " turns back on itself at (" + b.x + "," + b.z + ").");
                points.RemoveAt(i); changed = true; break;
            }
        }
        if (points.Count < 3) throw new FormatException(what + " has no area.");
        if (points.Count > PNGroundLimits.MaxVertices) throw new FormatException(what + " has " + points.Count + " vertices; at most " + PNGroundLimits.MaxVertices + ".");
        int n = points.Count;
        for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++)
        {
            if (j == i + 1 || i == 0 && j == n - 1) continue;   // neighbouring edges share a vertex
            if (Touch(points[i], points[(i + 1) % n], points[j], points[(j + 1) % n])) throw new FormatException(what + " crosses or touches itself (edges " + i + " and " + j + ").");
        }
        for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) if (points[i] == points[j]) throw new FormatException(what + " visits (" + points[i].x + "," + points[i].z + ") twice.");
        long area = 0; for (int i = 0, j = n - 1; i < n; j = i++) area += (long)points[j].x * points[i].z - (long)points[i].x * points[j].z;
        if (area == 0) throw new FormatException(what + " has no area.");
        if (area < 0) points.Reverse();
        int start = 0; for (int i = 1; i < n; i++) if (points[i].z < points[start].z || points[i].z == points[start].z && points[i].x < points[start].x) start = i;
        var xs = new int[n]; var zs = new int[n];
        for (int i = 0; i < n; i++) { var p = points[(start + i) % n]; xs[i] = p.x; zs[i] = p.z; }
        return new PNGroundPolygon(xs, zs);
    }

    private static void Disjoint(PNGroundPolygon a, PNGroundPolygon b, string what)
    {
        for (int i = 0; i < a.Count; i++) for (int j = 0; j < b.Count; j++)
            if (Crosses((a.X(i), a.Z(i)), (a.X((i + 1) % a.Count), a.Z((i + 1) % a.Count)), (b.X(j), b.Z(j)), (b.X((j + 1) % b.Count), b.Z((j + 1) % b.Count)))) throw new FormatException(what + " overlap.");
        // no vertex of one strictly inside the other (a shared edge or vertex is allowed)
        if (StrictlyInside(a, b) || StrictlyInside(b, a)) throw new FormatException(what + " overlap.");
    }
    private static bool StrictlyInside(PNGroundPolygon outer, PNGroundPolygon inner)
    {
        for (int i = 0; i < inner.Count; i++)
        {
            // test the midpoint of each edge and each vertex, doubled to stay on integers
            var p = (inner.X(i), inner.Z(i)); var q = (inner.X((i + 1) % inner.Count), inner.Z((i + 1) % inner.Count));
            if (InsideNotOnEdge(outer, 2 * p.Item1, 2 * p.Item2) || InsideNotOnEdge(outer, p.Item1 + q.Item1, p.Item2 + q.Item2)) return true;
        }
        return false;
    }
    // Point given at double scale.
    private static bool InsideNotOnEdge(PNGroundPolygon polygon, int px2, int pz2)
    {
        bool inside = false; int n = polygon.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            long xi = 2L * polygon.X(i), zi = 2L * polygon.Z(i), xj = 2L * polygon.X(j), zj = 2L * polygon.Z(j);
            if (OnSegment((xj, zj), (xi, zi), (px2, pz2))) return false;
            if (zi > pz2 == zj > pz2) continue;
            long dz = zj - zi, lhs = (px2 - xi) * dz, rhs = (pz2 - zi) * (xj - xi);
            if (dz > 0 ? lhs < rhs : lhs > rhs) inside = !inside;
        }
        return inside;
    }

    private static long Orient((long x, long z) a, (long x, long z) b, (long x, long z) c) => Math.Sign((b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x));
    private static bool OnSegment((long x, long z) a, (long x, long z) b, (long x, long z) p)
        => Orient(a, b, p) == 0 && Math.Min(a.x, b.x) <= p.x && p.x <= Math.Max(a.x, b.x) && Math.Min(a.z, b.z) <= p.z && p.z <= Math.Max(a.z, b.z);
    // Any common point (proper crossing, touching or overlapping).
    private static bool Touch((int x, int z) a, (int x, int z) b, (int x, int z) c, (int x, int z) d)
    {
        (long, long) A = (a.x, a.z), B = (b.x, b.z), C = (c.x, c.z), D = (d.x, d.z);
        long o1 = Orient(A, B, C), o2 = Orient(A, B, D), o3 = Orient(C, D, A), o4 = Orient(C, D, B);
        if (o1 != o2 && o3 != o4) return true;
        return OnSegment(A, B, C) || OnSegment(A, B, D) || OnSegment(C, D, A) || OnSegment(C, D, B);
    }
    // A proper crossing; touching and shared edges are allowed here (overlapping insides are caught by the inside test of the vertices and edge midpoints).
    private static bool Crosses((int x, int z) a, (int x, int z) b, (int x, int z) c, (int x, int z) d)
    {
        (long, long) A = (a.x, a.z), B = (b.x, b.z), C = (c.x, c.z), D = (d.x, d.z);
        return Orient(A, B, C) * Orient(A, B, D) < 0 && Orient(C, D, A) * Orient(C, D, B) < 0;
    }
}

// Arcs on the lattice with integer arithmetic only (Docs/GroundSurfacePlan.md 4.1): a fixed sine table every 1.875 degrees scaled by 2^30, so PC and Android produce the same vertices.
public static class PNGroundArcs
{
    private static readonly long[] Sine =
    {
        0,35131848,70226075,105245103,140151432,174907683,209476638,243821281,277904834,311690799,345142998,378225609,410903207,443140799,474903865,506158392,536870912,567008537,596538995,625430665,653652607,
        681174602,707967178,734001645,759250125,783685581,807281846,830013654,851856663,872787482,892783698,911823899,929887697,946955747,963009773,978032585,992008094,1004921337,1016758484,1027506862,1037154959,
        1045692444,1053110176,1059400211,1064555814,1068571464,1071442860,1073166929,1073741824,
    };
    public const int AngleStep = 15, MaxRadius = PNGroundLimits.Lattice * PNGroundLimits.MaxShapeCells * 2;

    // Units of 1.875 degrees; 192 make a turn.
    private static long SinUnits(int u)
    {
        u = (u % 192 + 192) % 192;
        if (u <= 48) return Sine[u];
        if (u <= 96) return Sine[96 - u];
        if (u <= 144) return -Sine[u - 96];
        return -Sine[192 - u];
    }
    private static int Scale(long radius, long sine) { long v = radius * sine; long r = (Math.Abs(v) + (1L << 29)) >> 30; return (int)(v < 0 ? -r : r); }

    // Segments per quarter turn, fixed by the radius.
    public static int SegmentsPerQuarter(int radius) => radius <= 128 ? 6 : radius <= 512 ? 12 : 24;

    // Appends the points of the arc from `from` to `to` degrees (multiples of 15, from-to at most a full turn; to < from runs clockwise), both ends included.
    public static void Append(List<(int x, int z)> points, int cx, int cz, int radius, int from, int to)
    {
        if (radius < 1 || radius > MaxRadius) throw new FormatException("An arc radius is 1 to " + MaxRadius + " lattice units.");
        if (from % AngleStep != 0 || to % AngleStep != 0) throw new FormatException("Arc angles are multiples of " + AngleStep + " degrees.");
        if (from < -360 || from > 720 || to < -360 || to > 720 || from == to || Math.Abs(to - from) > 360) throw new FormatException("An arc turns by 15 to 360 degrees, with angles in -360..720.");
        int perQuarter = SegmentsPerQuarter(radius), unitsPerStep = 48 / perQuarter;
        int fromUnits = from * 8 / 15, toUnits = to * 8 / 15, steps = Math.Abs(toUnits - fromUnits) / unitsPerStep, dir = toUnits > fromUnits ? 1 : -1;
        for (int s = 0; s <= steps; s++)
        {
            int u = fromUnits + dir * s * unitsPerStep;
            points.Add((cx + Scale(radius, SinUnits(u + 48)), cz + Scale(radius, SinUnits(u))));
        }
    }
}
