using System;

// EN: The straight way of a body with a width over cells (Docs/WorldNavigationPlan.md 3.2): every cell the middle line touches is one it can stand on, and no wall comes nearer to the line than its radius. The path search pulls
//     its routes straight with it, and the follower asks it whether the body may already turn towards the next corner. Everything in cells; `T` is where the cells are read from.
// VI: Lối thẳng của một thân có bề rộng trên các ô: đường giữa chỉ chạm ô đứng được và không tường nào gần hơn bán kính. Bộ tìm đường dùng để kéo thẳng, phần bám đường dùng để biết đã được rẽ chưa.
internal static class PNGridWay
{
    internal interface ICells
    {
        bool Stands(int x, int z);
        // A wall or a terrain the body does not cross.
        bool Blocks(int x, int z);
    }

    // A wall that is nearest to an END of the way does not count: that is where the body stands, or its goal.
    internal static bool Clear<T>(in T cells, PNGridPoint a, PNGridPoint b, float radius) where T : struct, ICells
    {
        if (!Line(cells, a, b)) return false;
        if (radius <= 0) return true;
        float dx = b.X - a.X, dz = b.Z - a.Z, low = Math.Min(a.Z, b.Z), high = Math.Max(a.Z, b.Z);
        for (int z = (int)Math.Floor(low - radius); z <= (int)Math.Floor(high + radius); z++)
        {
            // the stretch of the line that comes within the radius of this row of cells
            float t0 = 0, t1 = 1;
            if (Math.Abs(dz) > 1e-6f) { float p = (z - radius - a.Z) / dz, q = (z + 1 + radius - a.Z) / dz; t0 = Math.Max(0, Math.Min(p, q)); t1 = Math.Min(1, Math.Max(p, q)); if (t0 > t1) continue; }
            float xa = a.X + dx * t0, xb = a.X + dx * t1; int first = (int)Math.Floor(Math.Min(xa, xb) - radius), last = (int)Math.Floor(Math.Max(xa, xb) + radius);
            for (int x = first; x <= last; x++)
            {
                if (!cells.Blocks(x, z)) continue;
                float d = PNGridPathRefiner.SegmentRect(a, b, new PNGridPathRefiner.Rect { X0 = x, Z0 = z, X1 = x + 1, Z1 = z + 1 }, out _, out _, out float t);
                if (d < radius - 1e-3f && t > 1e-4f && t < 1 - 1e-4f) return false;
            }
        }
        return true;
    }

    // Does a wall come nearer than its radius to a body that stands here?
    internal static bool Touches<T>(in T cells, PNGridPoint at, float radius) where T : struct, ICells
    {
        for (int z = (int)Math.Floor(at.Z - radius); z <= (int)Math.Floor(at.Z + radius); z++) for (int x = (int)Math.Floor(at.X - radius); x <= (int)Math.Floor(at.X + radius); x++)
        {
            float dx = at.X - Math.Max(x, Math.Min(x + 1, at.X)), dz = at.Z - Math.Max(z, Math.Min(z + 1, at.Z));
            if (dx * dx + dz * dz < (radius - 1e-3f) * (radius - 1e-3f) && cells.Blocks(x, z)) return true;
        }
        return false;
    }
    // Where a body really comes to stand that wants to go to `at`, in the block of `body` x `body` free cells from (x, z) on: there, or as near to it as the walls outside the block leave room.
    internal static PNGridPoint Settle<T>(in T cells, PNGridPoint at, int x, int z, int body, float radius) where T : struct, ICells
    {
        if (radius <= 0 || !Touches(cells, at, radius)) return at;
        float room = Math.Min(radius, body * .5f), nx = Math.Max(x + room, Math.Min(x + body - room, at.X)), nz = Math.Max(z + room, Math.Min(z + body - room, at.Z));
        var across = new PNGridPoint(nx, at.Z); var along = new PNGridPoint(at.X, nz); bool first = Math.Abs(nx - at.X) <= Math.Abs(nz - at.Z);
        if (!Touches(cells, first ? across : along, radius)) return first ? across : along;
        if (!Touches(cells, first ? along : across, radius)) return first ? along : across;
        return new PNGridPoint(nx, nz);
    }

    // Every cell the segment touches is free (a segment through a corner touches the cells on both sides of it).
    private static bool Line<T>(in T cells, PNGridPoint a, PNGridPoint b) where T : struct, ICells
    {
        int x = (int)Math.Floor(a.X), z = (int)Math.Floor(a.Z), endX = (int)Math.Floor(b.X), endZ = (int)Math.Floor(b.Z);
        float dx = b.X - a.X, dz = b.Z - a.Z; int stepX = dx > 0 ? 1 : -1, stepZ = dz > 0 ? 1 : -1;
        float perX = dx == 0 ? float.MaxValue : 1 / Math.Abs(dx), perZ = dz == 0 ? float.MaxValue : 1 / Math.Abs(dz);
        float nextX = dx == 0 ? float.MaxValue : (dx > 0 ? x + 1 - a.X : a.X - x) * perX, nextZ = dz == 0 ? float.MaxValue : (dz > 0 ? z + 1 - a.Z : a.Z - z) * perZ;
        if (!cells.Stands(x, z)) return false;
        for (int guard = Math.Abs(endX - x) + Math.Abs(endZ - z) + 4; (x != endX || z != endZ) && guard > 0; guard--)
        {
            if (Math.Abs(nextX - nextZ) < 1e-5f)
            {
                if (!cells.Stands(x + stepX, z) || !cells.Stands(x, z + stepZ)) return false;
                x += stepX; z += stepZ; nextX += perX; nextZ += perZ;
            }
            else if (nextX < nextZ) { if (nextX > 1 + 1e-4f) break; x += stepX; nextX += perX; }
            else { if (nextZ > 1 + 1e-4f) break; z += stepZ; nextZ += perZ; }
            if (!cells.Stands(x, z)) return false;
        }
        return true;
    }

    // The same line for a body of more than one cell: every block it stands on along the way is free. Without it a wide body would be led through a gap between two corners that its block does not fit, and find no way on when it
    // asks again in the middle of it. `a`, `b`: middles of the body, in cells.
    internal static bool Blocks<T>(in T blocks, PNGridPoint a, PNGridPoint b, int body) where T : struct, ICells
    { float shift = (body - 1) * .5f; return Line(blocks, new PNGridPoint(a.X - shift, a.Z - shift), new PNGridPoint(b.X - shift, b.Z - shift)); }

    private readonly struct TableBlocks : ICells
    {
        private readonly PNGridPathTables tables; private readonly uint mask; private readonly int body;
        public TableBlocks(PNGridPathTables tables, uint mask, int body) { this.tables = tables; this.mask = mask; this.body = body; }
        public bool Stands(int x, int z) => tables.Stands(x, z, body, mask);
        public bool Blocks(int x, int z) => !tables.Stands(x, z, body, mask);
    }
    private readonly struct TableCells : ICells
    {
        private readonly PNGridPathTables tables; private readonly uint mask;
        public TableCells(PNGridPathTables tables, uint mask) { this.tables = tables; this.mask = mask; }
        public bool Stands(int x, int z) => PNGridPathTables.Free(tables.Cell(x, z), mask);
        public bool Blocks(int x, int z) { byte cell = tables.Cell(x, z); return (cell & PNGridPathTables.Solid) != 0 || (mask >> (cell & PNGridPathTables.TagBits) & 1u) == 0; }
    }

    // Is the way from the body to its goal one straight line, clear for its whole width (metres; Docs/WorldNavigationPlan.md 4.1)? The search answers the same question with the same two points, only later.
    internal static bool Straight(PNGridPathTables tables, PNGridPoint from, PNGridPoint to, float radius, int body, uint mask)
    {
        var source = tables.Source; float size = source.CellSize, shift = (body - 1) * .5f; var cells = new TableCells(tables, mask);
        var a = new PNGridPoint((from.X - source.OriginX) / size, (from.Z - source.OriginZ) / size); var b = new PNGridPoint((to.X - source.OriginX) / size, (to.Z - source.OriginZ) / size);
        if (Math.Abs(a.X - b.X) > PNGridPathPlan.Near || Math.Abs(a.Z - b.Z) > PNGridPathPlan.Near) return false;
        return tables.Stands((int)Math.Floor(a.X - shift), (int)Math.Floor(a.Z - shift), body, mask) && tables.Stands((int)Math.Floor(b.X - shift), (int)Math.Floor(b.Z - shift), body, mask) &&
            !Touches(cells, b, radius / size) && Clear(cells, a, b, radius / size) && (body == 1 || Blocks(new TableBlocks(tables, mask, body), a, b, body));
    }
    // Is there no wall between two points (metres), whatever the ground is?
    internal static bool Open(PNGridPathTables tables, PNGridPoint from, PNGridPoint to)
    {
        var source = tables.Source; float size = source.CellSize;
        return Line(new TableCells(tables, uint.MaxValue), new PNGridPoint((from.X - source.OriginX) / size, (from.Z - source.OriginZ) / size), new PNGridPoint((to.X - source.OriginX) / size, (to.Z - source.OriginZ) / size));
    }

    // How near a body goes to a corner before it turns in any case: what is left of its width beside a way that is exactly clear (its look ahead for walls is a twentieth narrower than the body).
    internal const float Turn = .01f;
    // May a body that is near `corner` already turn towards `next` (metres)? Where there is room it turns a little early and walks smoothly; in a narrow gap it goes up to the corner first, or it would brush the wall beside it.
    internal static bool Turns(PNGridPathTables tables, PNGridPoint body, PNGridPoint corner, PNGridPoint next, float radius, uint mask)
    {
        float x = body.X - corner.X, z = body.Z - corner.Z; if (x * x + z * z <= Turn * Turn) return true;
        var source = tables.Source; float size = source.CellSize;
        return Clear(new TableCells(tables, mask), new PNGridPoint((body.X - source.OriginX) / size, (body.Z - source.OriginZ) / size), new PNGridPoint((next.X - source.OriginX) / size, (next.Z - source.OriginZ) / size), radius / size);
    }
}
