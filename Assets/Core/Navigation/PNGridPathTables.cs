using System;
using System.Collections.Generic;

// EN: What the path search reads instead of the world's own cells (Docs/WorldNavigationPlan.md 3.1): one table of 1 KB per chunk of 32 x 32 cells, one byte per cell (blocked or not, and the terrain tag). A table is made when a
//     search needs its chunk and NEVER changed once it was handed out: a changed cell drops the table and the next search makes a new one, while a search already running keeps the old one. That is the whole reason the
//     worker thread can read without a lock. Chunks of one kind share one table. Made and asked on the main thread only.
// VI: Bảng ô cho việc tìm đường: mỗi khu 32 x 32 ô một bảng 1 KB, lập khi cần và không bao giờ sửa sau khi phát ra (ô đổi thì bỏ bảng, lượt sau lập bảng mới), nên luồng phụ đọc mà không cần khóa.
public sealed class PNGridPathTables
{
    public const int Shift = 5, Size = 1 << Shift, CellsPerTable = Size * Size;
    // A cell's byte: solid (nothing passes, whatever its locomotion) and the terrain tag (0 to 31). How wide a body is is the question's business (`Stands`).
    public const byte Solid = 0x80, TagBits = 0x1F;
    // More tables than this are not kept: everything is dropped and made again as it is needed (a search under way holds its own).
    public const int MaximumKept = 4096;
    private static readonly byte[][] uniform = new byte[256][];

    private readonly IPNNavigationSource source;
    private readonly Dictionary<int, byte[]> tables = new Dictionary<int, byte[]>();
    private readonly int across, down;
    public int Width { get; }
    public int Depth { get; }
    public int Kept => tables.Count;
    public int Made { get; private set; }
    public IPNNavigationSource Source => source;

    public PNGridPathTables(IPNNavigationSource source)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        Width = source.Width; Depth = source.Depth;
        if (Width < 1 || Depth < 1 || !(source.CellSize > 0)) throw new ArgumentException("A grid navigation source needs a size.", nameof(source));
        across = (Width + Size - 1) >> Shift; down = (Depth + Size - 1) >> Shift;
    }

    public byte Cell(int x, int z)
        => x < 0 || z < 0 || x >= Width || z >= Depth ? Solid : Table(x >> Shift, z >> Shift)[((z & Size - 1) << Shift) + (x & Size - 1)];

    // Can a body with this terrain mask stand on the cell?
    public static bool Free(byte cell, uint mask) => (cell & Solid) == 0 && (mask >> (cell & TagBits) & 1u) != 0;

    // Can a body that needs `body` x `body` cells stand with its lowest corner on this cell (`PNGridPathPlan.BodyCells`)?
    public bool Stands(int x, int z, int body, uint mask)
    {
        for (int j = z; j < z + body; j++) for (int i = x; i < x + body; i++) if (!Free(Cell(i, j), mask)) return false;
        return true;
    }

    internal byte[] Table(int cx, int cz)
    {
        int key = cz * across + cx;
        if (tables.TryGetValue(key, out var table)) return table;
        if (tables.Count >= MaximumKept) tables.Clear();
        table = Make(cx, cz); tables.Add(key, table); return table;
    }

    private byte[] Make(int cx, int cz)
    {
        Made++;
        var table = new byte[CellsPerTable]; bool same = true;
        int x0 = cx << Shift, z0 = cz << Shift, at = 0;
        for (int z = z0; z < z0 + Size; z++) for (int x = x0; x < x0 + Size; x++, at++)
        {
            byte value;
            if (x >= Width || z >= Depth || source.BlocksFor(x, z, uint.MaxValue)) value = Solid;
            else value = (byte)(source.Tag(x, z) & TagBits);
            table[at] = value; same &= value == table[0];
        }
        if (!same) return table;
        return uniform[table[0]] ?? (uniform[table[0]] = table);
    }

    // Cells changed: the tables they are in are not given out any more.
    public void Forget(PNGridRegion region)
    {
        var inside = region.Clip(Width, Depth); if (!inside.IsValid) return;
        for (int cz = inside.Z0 >> Shift; cz <= inside.Z1 >> Shift; cz++) for (int cx = inside.X0 >> Shift; cx <= inside.X1 >> Shift; cx++) tables.Remove(cz * across + cx);
    }

    // Everything the search of one question may look at, taken on the main thread.
    public PNGridPathWindow Take(PNGridRegion region)
    {
        var inside = region.Clip(Width, Depth); if (!inside.IsValid) throw new ArgumentException("The window is outside the world.", nameof(region));
        int cx0 = inside.X0 >> Shift, cz0 = inside.Z0 >> Shift, cx1 = inside.X1 >> Shift, cz1 = inside.Z1 >> Shift;
        var taken = new byte[(cx1 - cx0 + 1) * (cz1 - cz0 + 1)][]; int at = 0;
        for (int cz = cz0; cz <= cz1; cz++) for (int cx = cx0; cx <= cx1; cx++) taken[at++] = Table(cx, cz);
        return new PNGridPathWindow(inside, taken, cx0, cz0, cx1 - cx0 + 1, Width, Depth, source.CellSize, source.OriginX, source.OriginZ);
    }

    // The free cell whose middle is nearest to a point (metres), as long as its nearest edge is within `tolerance`; `inside` is the point moved into that cell. A body of more than one cell is named by the lowest cell of its
    // block and its middle is the middle of the block: moved by half of what it is wider than a cell (`shift`), every question about it is the question about one cell.
    public bool Nearest(float px, float pz, float tolerance, uint mask, out int cellX, out int cellZ, out PNGridPoint inside, int body = 1)
    {
        float size = source.CellSize, shift = (body - 1) * .5f, fx = (px - source.OriginX) / size - shift, fz = (pz - source.OriginZ) / size - shift;
        int own = Clamp((int)Math.Floor(fx), Width), ownZ = Clamp((int)Math.Floor(fz), Depth);
        cellX = cellZ = -1; inside = default; float best = float.MaxValue;
        if (Stands(own, ownZ, body, mask)) { cellX = own; cellZ = ownZ; best = Middle(own, ownZ, fx, fz); }
        int reach = (int)Math.Min(Math.Max(Width, Depth), Math.Ceiling(tolerance / size) + 1);
        // the middle of the point's own cell is never more than .71 of a cell away, so nothing beats it by more than the ring around it
        if (cellX >= 0) reach = Math.Min(reach, 1);
        for (int z = Math.Max(0, ownZ - reach); z <= Math.Min(Depth - 1, ownZ + reach); z++) for (int x = Math.Max(0, own - reach); x <= Math.Min(Width - 1, own + reach); x++)
        {
            float d = Middle(x, z, fx, fz);
            if (d < best && Stands(x, z, body, mask)) { best = d; cellX = x; cellZ = z; }
        }
        if (cellX < 0) return false;
        float nx = Into(cellX, fx), nz = Into(cellZ, fz);
        inside = new PNGridPoint(source.OriginX + (nx + shift) * size, source.OriginZ + (nz + shift) * size);
        return ((nx - fx) * (nx - fx) + (nz - fz) * (nz - fz)) * size * size <= tolerance * tolerance;
    }
    // A coordinate (in cells) moved into a cell; never onto its far edge, which already belongs to the next one.
    internal static float Into(int cell, float value) => Math.Max(cell, Math.Min(cell + 1 - 1f / 512, value));
    private static float Middle(int x, int z, float fx, float fz) => (x + .5f - fx) * (x + .5f - fx) + (z + .5f - fz) * (z + .5f - fz);
    private static int Clamp(int value, int count) => value < 0 ? 0 : value >= count ? count - 1 : value;
}

// The part of the world one search looks at: references to the tables, nothing else. Safe to read on any thread, because the tables never change.
public sealed class PNGridPathWindow
{
    public readonly PNGridRegion Cells;
    public readonly int WorldWidth, WorldDepth;
    public readonly float CellSize, OriginX, OriginZ;
    private readonly byte[][] tables; private readonly int cx0, cz0, across;
    internal PNGridPathWindow(PNGridRegion cells, byte[][] tables, int cx0, int cz0, int across, int worldWidth, int worldDepth, float cellSize, float originX, float originZ)
    {
        Cells = cells; this.tables = tables; this.cx0 = cx0; this.cz0 = cz0; this.across = across;
        WorldWidth = worldWidth; WorldDepth = worldDepth; CellSize = cellSize; OriginX = originX; OriginZ = originZ;
    }
    public bool WholeWorld => Cells.X0 == 0 && Cells.Z0 == 0 && Cells.X1 == WorldWidth - 1 && Cells.Z1 == WorldDepth - 1;

    // One row of the window, each byte put through `meaning`, into `target` from `at` on.
    internal void Row(int z, byte[] meaning, byte[] target, int at)
    {
        const int size = PNGridPathTables.Size, shift = PNGridPathTables.Shift;
        int line = (z & size - 1) << shift, row = ((z >> shift) - cz0) * across;
        for (int x = Cells.X0; x <= Cells.X1;)
        {
            var table = tables[row + (x >> shift) - cx0]; int end = Math.Min(Cells.X1 + 1, (x | size - 1) + 1);
            for (int i = line + (x & size - 1); x < end; x++) target[at++] = meaning[table[i++]];
        }
    }
}
