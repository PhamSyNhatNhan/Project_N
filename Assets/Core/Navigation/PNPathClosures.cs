using System;
using System.Collections.Generic;

// EN: Cells no way leads through although no wall stands in them: the round bodies of placed things (`round`), which physics stops but the grid does not know (Docs/Entity3DPlan.md 5.8). Only the path finding reads it; the cells
//     of the world, its collision and its picture stay what they are. Counted per cell, so two things over one cell may come and go in any order. Main thread only, like the tables that are made from it.
// VI: Ô không lối đi nào xuyên qua dù không có tường: thân tròn của vật đặt. Chỉ phần tìm đường đọc.
public sealed class PNPathClosures
{
    private readonly Dictionary<long, int> cells = new Dictionary<long, int>();
    public int Count => cells.Count;
    private static long Key(int x, int z) => (long)x << 32 | (uint)z;
    public bool Closed(int x, int z) => cells.Count > 0 && cells.ContainsKey(Key(x, z));
    // Closes (or opens again) every cell a disc reaches into, in metres from the origin of the grid; the region that changed comes back. What stands in the middle of an open cell beside it is then clear of the disc.
    public PNGridRegion Disc(double x, double z, double radius, double cell, bool close)
    {
        if (!(radius > 0) || !(cell > 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        int x0 = (int)Math.Floor((x - radius) / cell), x1 = (int)Math.Floor((x + radius) / cell), z0 = (int)Math.Floor((z - radius) / cell), z1 = (int)Math.Floor((z + radius) / cell);
        for (int cz = z0; cz <= z1; cz++)
            for (int cx = x0; cx <= x1; cx++)
            {
                double dx = Math.Max(Math.Max(cx * cell - x, 0), x - (cx + 1) * cell), dz = Math.Max(Math.Max(cz * cell - z, 0), z - (cz + 1) * cell);
                if (dx * dx + dz * dz >= radius * radius - 1e-9) continue;
                long key = Key(cx, cz); cells.TryGetValue(key, out int n); n += close ? 1 : -1;
                if (n > 0) cells[key] = n; else cells.Remove(key);
            }
        return new PNGridRegion(x0, z0, x1, z1);
    }
}
