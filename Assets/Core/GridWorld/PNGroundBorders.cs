using System;
using System.Collections.Generic;

// EN: Where one terrain meets another, by the ground's polygons (Docs/GroundSurfacePlan.md 6, GS3). The visible ground of a point is the highest layer whose canonical polygon covers it, so every border lies on a
//     ground cell edge or on an edge of some layer's polygon. Each such edge is cut into short pieces; the ground is sampled a little to each side of a piece's middle (integer lattice, PNGridWorldData.GroundAtPoint)
//     and a piece whose two sides are of different terrains is a border. Pieces on one straight line with the same two terrains are joined. A chunk owns the pieces whose middle lies inside it (half-open), so
//     neighbouring chunks never build the same border twice. The world's edge is no border. Pure: the same cells give the same borders on every machine.
// VI: Biên giữa các terrain theo đa giác nền: cạnh ô nền và cạnh đa giác của các lớp được cắt thành đoạn ngắn, lấy mẫu hai bên; hai bên khác terrain là biên. Đoạn thẳng hàng cùng cặp terrain được nối.
public readonly struct PNGroundBorder
{
    // Metres from the world's corner. `Left` is the terrain class on the left of the direction from (X0, Z0) to (X1, Z1) (the side of the normal (-dz, dx)), `Right` the one on the other side.
    public readonly double X0, Z0, X1, Z1;
    public readonly int Left, Right;
    public PNGroundBorder(double x0, double z0, double x1, double z1, int left, int right) { X0 = x0; Z0 = z0; X1 = x1; Z1 = z1; Left = left; Right = right; }
    public double Length => Math.Sqrt((X1 - X0) * (X1 - X0) + (Z1 - Z0) * (Z1 - Z0));
    public override string ToString() => "(" + X0.ToString("F3") + "," + Z0.ToString("F3") + ")-(" + X1.ToString("F3") + "," + Z1.ToString("F3") + ") " + Left + "|" + Right;
}

public static class PNGroundBorders
{
    // A polygon edge is cut where other edges cross it and sampled every PieceLength lattice units (6.25 cm); the two samples sit SideOffset lattice units (0.5 mm) off the edge and are tested in doubles, so
    // even the thin tips of a concave arc (where the arc meets the frame edge tangentially) keep their border. A cell edge piece is dropped when a polygon piece closer than NearlySame units already draws it.
    public const int PieceLength = 8;
    public const double SideOffset = 1.0 / 16, NearlySame = 3;

    private struct Piece { public long Dx, Dz, C; public double T0, T1; public int Left, Right; }

    // The borders a chunk owns. `terrainOf(material)` gives the terrain class of a palette index, or of the empty ground (PNGridWorldData.EmptyGround, which may be NoGround); two materials of one class make no border.
    public static List<PNGroundBorder> ForChunk(PNGridWorldData data, int cx, int cz, Func<ushort, int> terrainOf)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (terrainOf == null) throw new ArgumentNullException(nameof(terrainOf));
        int lattice = PNGroundLimits.Lattice, side = PNGridWorldLimits.ChunkCells / data.GroundFactor;
        int gx0 = cx * side, gz0 = cz * side, gx1 = Math.Min(gx0 + side, data.GroundColumns) - 1, gz1 = Math.Min(gz0 + side, data.GroundRows) - 1;
        if (gx0 > gx1 || gz0 > gz1) return new List<PNGroundBorder>();
        var area = (x0: (long)gx0 * lattice, z0: (long)gz0 * lattice, x1: (long)(gx1 + 1) * lattice, z1: (long)(gz1 + 1) * lattice);
        long worldX = (long)data.GroundColumns * lattice, worldZ = (long)data.GroundRows * lattice;
        var pieces = new List<Piece>(); var seen = new HashSet<(long, long, long, long, long)>();
        var classes = new Dictionary<ushort, int>();
        int ClassAt(double x, double z) { ushort g = GroundAtFine(data, x, z); if (!classes.TryGetValue(g, out int c)) classes[g] = c = terrainOf(g); return c; }

        // Middles and unit directions of the polygon pieces kept so far: a ground cell edge piece that one of them already draws (closer than the side offset and nearly parallel) is not a second border. This happens
        // where a polygon edge runs into a frame corner less than one lattice unit from the cell edge (the end of an arc).
        var drawn = new List<(double mx, double mz, double ux, double uz, int left, int right)>();
        bool Drawn(double mx, double mz, double ux, double uz, int left, int right)
        {
            foreach (var d in drawn)
            {
                double dot = d.ux * ux + d.uz * uz; if (Math.Abs(dot) < .85) continue;
                int l = dot > 0 ? d.left : d.right, r = dot > 0 ? d.right : d.left; if (l != left || r != right) continue;
                double rx = d.mx - mx, rz = d.mz - mz;
                if (Math.Abs(rx * -uz + rz * ux) <= NearlySame && Math.Abs(rx * ux + rz * uz) <= PieceLength) return true;
            }
            return false;
        }
        // Every polygon edge that may matter to the chunk (world lattice), gathered first: an edge is cut where any other edge crosses it, so a piece never straddles a crossing and its two sides are one terrain each
        // over its whole length (a piece across a crossing would read a terrain from the wrong part and make a stray stub).
        var polygonEdges = new List<(long x0, long z0, long x1, long z1)>();
        int reach = PNGroundLimits.MaxShapeCells;   // one more than a frame reaches: a shape just outside may draw a cell edge of this chunk
        for (int az = Math.Max(0, gz0 - reach); az <= gz1; az++) for (int ax = Math.Max(0, gx0 - reach); ax <= gx1; ax++)
        {
            int n = data.LayerCount(ax, az);
            for (int i = 0; i < n; i++)
            {
                var layer = data.Layer(ax, az, i);
                if (layer.InCluster || layer.Shape == 0) continue;
                var shape = data.Shapes[layer.Shape];
                if (ax + shape.SizeX < gx0 || az + shape.SizeZ < gz0) continue;
                int fx = shape.SizeX * lattice, fz = shape.SizeZ * lattice;
                // Edges on the frame are ground cell edges, done with those.
                foreach (var polygon in shape.Polygons(data.EffectiveVariant(ax, az, i)))
                    for (int a = 0, b = polygon.Count - 1; a < polygon.Count; b = a++)
                    {
                        int x0 = polygon.X(b), z0 = polygon.Z(b), x1 = polygon.X(a), z1 = polygon.Z(a);
                        if ((x0 == x1 && (x0 == 0 || x0 == fx)) || (z0 == z1 && (z0 == 0 || z0 == fz))) continue;
                        polygonEdges.Add(((long)ax * lattice + x0, (long)az * lattice + z0, (long)ax * lattice + x1, (long)az * lattice + z1));
                    }
            }
        }
        var cuts = new List<double>();
        // Where the edge a crosses or touches the polygon edges, the ground cell lines (for a polygon edge) and returns the parameters in (0, 1), sorted, with 0 and 1.
        List<double> Cuts(long x0, long z0, long x1, long z1, bool gridLines)
        {
            cuts.Clear(); cuts.Add(0); cuts.Add(1);
            double ax = x1 - x0, az = z1 - z0;
            long minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1), minZ = Math.Min(z0, z1), maxZ = Math.Max(z0, z1);
            foreach (var e in polygonEdges)
            {
                if (Math.Max(e.x0, e.x1) < minX || Math.Min(e.x0, e.x1) > maxX || Math.Max(e.z0, e.z1) < minZ || Math.Min(e.z0, e.z1) > maxZ) continue;
                double bx = e.x1 - e.x0, bz = e.z1 - e.z0, denom = ax * bz - az * bx;
                if (Math.Abs(denom) < 1e-9) continue;   // parallel: shares no single crossing point
                double ox = e.x0 - x0, oz = e.z0 - z0, t = (ox * bz - oz * bx) / denom, u = (ox * az - oz * ax) / denom;
                if (t > 1e-9 && t < 1 - 1e-9 && u >= -1e-9 && u <= 1 + 1e-9) cuts.Add(t);
            }
            if (gridLines)
            {
                for (long k = minX / lattice + 1; k * lattice < maxX; k++) if (x1 != x0) cuts.Add((k * lattice - x0) / (double)(x1 - x0));
                for (long k = minZ / lattice + 1; k * lattice < maxZ; k++) if (z1 != z0) cuts.Add((k * lattice - z0) / (double)(z1 - z0));
            }
            cuts.Sort(); return cuts;
        }

        void Add(long x0, long z0, long x1, long z1, bool uniform, bool cellEdge)
        {
            long dx = x1 - x0, dz = z1 - z0; if (dx == 0 && dz == 0) return;
            long g = Gcd(Math.Abs(dx), Math.Abs(dz)); dx /= g; dz /= g;
            if (dx < 0 || (dx == 0 && dz < 0)) { dx = -dx; dz = -dz; var tx = x0; x0 = x1; x1 = tx; var tz = z0; z0 = z1; z1 = tz; }
            double length = Math.Sqrt((double)(x1 - x0) * (x1 - x0) + (double)(z1 - z0) * (z1 - z0));
            double nx = -dz, nz = dx, norm = Math.Sqrt(nx * nx + nz * nz); nx = nx / norm * SideOffset; nz = nz / norm * SideOffset;
            double ux = dx / norm, uz = dz / norm;
            long c = dz * x0 - dx * z0;
            var spans = uniform ? new List<double> { 0, 1 } : new List<double>(Cuts(x0, z0, x1, z1, !cellEdge));
            for (int s = 0; s + 1 < spans.Count; s++)
            {
                double from = spans[s], to = spans[s + 1]; if (to - from <= 1e-9) continue;
                int count = uniform ? 1 : Math.Max(1, (int)Math.Ceiling(length * (to - from) / PieceLength));
                for (int k = 0; k < count; k++)
                {
                    double a = from + (to - from) * k / count, b = from + (to - from) * (k + 1) / count;
                    double px0 = x0 + (x1 - x0) * a, pz0 = z0 + (z1 - z0) * a, px1 = x0 + (x1 - x0) * b, pz1 = z0 + (z1 - z0) * b;
                    double mx = (px0 + px1) * .5, mz = (pz0 + pz1) * .5;
                    bool mine = mx >= area.x0 && mx < area.x1 && mz >= area.z0 && mz < area.z1;
                    if (!mine && cellEdge) continue;   // a polygon piece outside the chunk is still looked at: it may draw a cell edge piece of this chunk
                    double lx = mx + nx, lz = mz + nz, rx = mx - nx, rz = mz - nz;
                    if (lx < 0 || lz < 0 || rx < 0 || rz < 0 || lx >= worldX || lz >= worldZ || rx >= worldX || rz >= worldZ) continue;   // the world's edge is no border
                    int left = ClassAt(lx, lz), right = ClassAt(rx, rz);
                    if (left == right) continue;
                    if (cellEdge) { if (!uniform && Drawn(mx, mz, ux, uz, left, right)) continue; }
                    else drawn.Add((mx, mz, ux, uz, left, right));
                    if (!mine) continue;
                    double t0 = px0 * dx + pz0 * dz, t1 = px1 * dx + pz1 * dz;
                    if (!seen.Add((dx, dz, c, (long)Math.Round(t0 * 1024), (long)Math.Round(t1 * 1024)))) continue;   // the same edge of two layers
                    pieces.Add(new Piece { Dx = dx, Dz = dz, C = c, T0 = t0, T1 = t1, Left = left, Right = right });
                }
            }
        }

        foreach (var e in polygonEdges.ToArray()) Add(e.x0, e.z0, e.x1, e.z1, false, false);
        // Ground cell edges: each cell owns its left and bottom edge. Between two cells that are one material edge to edge, one sample tells.
        for (int gz = gz0; gz <= gz1; gz++) for (int gx = gx0; gx <= gx1; gx++)
        {
            bool plain = data.IsPlainGround(gx, gz);
            if (gx > 0) Add((long)gx * lattice, (long)gz * lattice, (long)gx * lattice, (long)(gz + 1) * lattice, plain && data.IsPlainGround(gx - 1, gz), true);
            if (gz > 0) Add((long)gx * lattice, (long)gz * lattice, (long)(gx + 1) * lattice, (long)gz * lattice, plain && data.IsPlainGround(gx, gz - 1), true);
        }
        return Join(pieces, PNGridWorldLimits.GroundMeters / lattice);
    }

    // Joins touching pieces of one line with the same two terrains, then turns them into metres.
    private static List<PNGroundBorder> Join(List<Piece> pieces, double metres)
    {
        pieces.Sort((p, q) =>
        {
            int r = p.Dx.CompareTo(q.Dx); if (r != 0) return r; r = p.Dz.CompareTo(q.Dz); if (r != 0) return r; r = p.C.CompareTo(q.C); if (r != 0) return r;
            r = p.Left.CompareTo(q.Left); if (r != 0) return r; r = p.Right.CompareTo(q.Right); if (r != 0) return r; return p.T0.CompareTo(q.T0);
        });
        var result = new List<PNGroundBorder>();
        for (int i = 0; i < pieces.Count;)
        {
            var p = pieces[i]; double t0 = p.T0, t1 = p.T1; int j = i + 1;
            while (j < pieces.Count && pieces[j].Dx == p.Dx && pieces[j].Dz == p.Dz && pieces[j].C == p.C && pieces[j].Left == p.Left && pieces[j].Right == p.Right && pieces[j].T0 <= t1 + 1e-6)
            { t1 = Math.Max(t1, pieces[j].T1); j++; }
            double d2 = p.Dx * p.Dx + p.Dz * p.Dz;
            // The point of a line (dz*x - dx*z = c) at t = x*dx + z*dz.
            double X(double t) => (t * p.Dx + p.C * p.Dz) / d2 * metres;
            double Z(double t) => (t * p.Dz - p.C * p.Dx) / d2 * metres;
            result.Add(new PNGroundBorder(X(t0), Z(t0), X(t1), Z(t1), p.Left, p.Right));
            i = j;
        }
        return result;
    }

    // The ground at a point given in lattice units as doubles: the highest layer whose polygon holds the point (a plain crossing test in doubles; points exactly on an edge are never asked).
    public static ushort GroundAtFine(PNGridWorldData data, double x, double z)
    {
        int lattice = PNGroundLimits.Lattice;
        int gx = (int)Math.Floor(x / lattice), gz = (int)Math.Floor(z / lattice);
        if (gx < 0 || gz < 0 || gx >= data.GroundColumns || gz >= data.GroundRows) return data.EmptyGround;
        double px = x - (double)gx * lattice, pz = z - (double)gz * lattice;
        for (int i = data.LayerCount(gx, gz) - 1; i >= 0; i--)
        {
            var layer = data.Layer(gx, gz, i);
            if (layer.InCluster)
            {
                if (!data.TryClusterOf(gx, gz, i, out int ax, out int az, out var cluster)) return layer.Material;
                if (Inside(cluster, data.EffectiveVariant(ax, az, i), layer.ClusterDx * lattice + px, layer.ClusterDz * lattice + pz)) return layer.Material;
                continue;
            }
            if (layer.Shape == 0 || Inside(data.Shapes[layer.Shape], data.EffectiveVariant(gx, gz, i), px, pz)) return layer.Material;
        }
        return data.EmptyGround;
    }
    private static bool Inside(PNGroundShape shape, int variant, double x, double z)
    {
        foreach (var p in shape.Polygons(variant))
        {
            bool inside = false;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            {
                double xi = p.X(i), zi = p.Z(i), xj = p.X(j), zj = p.Z(j);
                if ((zi > z) != (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi) inside = !inside;
            }
            if (inside) return true;
        }
        return false;
    }

    private static long Gcd(long a, long b) { while (b != 0) { var t = a % b; a = b; b = t; } return a == 0 ? 1 : a; }
}
