using System;
using System.Collections.Generic;

// EN: Triangles of the ground's canonical polygons (Docs/GroundSurfacePlan.md 5.1, GS4): the bake draws a layer's mask by filling these. A canonical polygon is simple and counter-clockwise (PNGroundShape.Create
//     checks it), so ear clipping on the integer lattice is enough; collinear points are dropped first. Pure; the same polygon always gives the same triangles.
// VI: Chia tam giác đa giác chuẩn của hình nền (cắt tai trên lưới nguyên) để bước nướng tô mặt nạ.
public static class PNGroundTriangles
{
    // Appends the triangles of the polygon as index triples into `indices` (indices of the polygon's own vertices). Returns how many triangles were added.
    public static int Triangulate(PNGroundPolygon polygon, List<int> indices)
    {
        if (polygon == null) throw new ArgumentNullException(nameof(polygon));
        if (indices == null) throw new ArgumentNullException(nameof(indices));
        var ring = new List<int>(polygon.Count);
        for (int i = 0; i < polygon.Count; i++) ring.Add(i);
        // Drop points on a straight line between their neighbours.
        for (int k = 0; k < ring.Count && ring.Count > 3;)
        {
            int a = ring[(k + ring.Count - 1) % ring.Count], b = ring[k], c = ring[(k + 1) % ring.Count];
            if (Cross(polygon, a, b, c) == 0) ring.RemoveAt(k); else k++;
        }
        int added = 0, guard = 0;
        while (ring.Count > 3 && guard++ < 10000)
        {
            bool clipped = false;
            for (int k = 0; k < ring.Count; k++)
            {
                int a = ring[(k + ring.Count - 1) % ring.Count], b = ring[k], c = ring[(k + 1) % ring.Count];
                if (Cross(polygon, a, b, c) <= 0) continue;   // reflex (the polygon is counter-clockwise)
                bool empty = true;
                foreach (int p in ring) { if (p == a || p == b || p == c) continue; if (InTriangle(polygon, p, a, b, c)) { empty = false; break; } }
                if (!empty) continue;
                indices.Add(a); indices.Add(b); indices.Add(c); added++; ring.RemoveAt(k); clipped = true; break;
            }
            if (!clipped) throw new InvalidOperationException("The polygon " + polygon + " has no ear (not simple or not counter-clockwise).");
        }
        if (ring.Count == 3 && Cross(polygon, ring[0], ring[1], ring[2]) > 0) { indices.Add(ring[0]); indices.Add(ring[1]); indices.Add(ring[2]); added++; }
        return added;
    }

    private static long Cross(PNGroundPolygon p, int a, int b, int c) => (long)(p.X(b) - p.X(a)) * (p.Z(c) - p.Z(a)) - (long)(p.Z(b) - p.Z(a)) * (p.X(c) - p.X(a));
    // Inside or on the triangle a, b, c (counter-clockwise).
    private static bool InTriangle(PNGroundPolygon poly, int p, int a, int b, int c) => Cross(poly, a, b, p) >= 0 && Cross(poly, b, c, p) >= 0 && Cross(poly, c, a, p) >= 0;
}
