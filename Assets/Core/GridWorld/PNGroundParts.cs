using System;
using System.Collections.Generic;

// EN: The picture of a ground chunk is drawn in square parts, a few in a frame, and only the parts that look different are drawn again after an edit (Docs/PlaceablePagesPlan.md 16). Pure, checked without Unity.
//     PNGroundParts: how a chunk is divided. PNGroundWatch: which ground cells look different than when they were last read.
// VI: Ảnh nền của một khu được vẽ theo từng mảnh vuông, mỗi khung vài mảnh; sửa ô thì chỉ vẽ lại các mảnh đổi hình.
public readonly struct PNGroundParts
{
    public const int Wanted = 256, MostPerSide = 8;    // pixels on a side of a part, as near as the chunk divides; parts on a side of a chunk
    public readonly int ChunkPixels, PerSide, Pixels;
    public PNGroundParts(int chunkPixels)
    {
        if (chunkPixels < 1) throw new ArgumentOutOfRangeException(nameof(chunkPixels)); int n = 1;
        while (chunkPixels / n > Wanted && n < MostPerSide && chunkPixels % (2 * n) == 0) n *= 2;
        ChunkPixels = chunkPixels; PerSide = n; Pixels = chunkPixels / n;
    }
    public int Count => PerSide * PerSide;
    public ulong All => Count == 64 ? ulong.MaxValue : (1UL << Count) - 1;
    // What part `i` of a side shows, in pixels from the chunk's corner: the parts at the edge also show the `rim` pixels beyond it.
    public (int From, int To) Shown(int i, int rim) => (i * Pixels - (i == 0 ? rim : 0), (i + 1) * Pixels + (i == PerSide - 1 ? rim : 0));
    // The parts that show anything of [x0, x1) x [z0, z1) (pixels from the chunk's corner, which may lie outside it).
    public ulong Touching(int x0, int z0, int x1, int z1, int rim)
    {
        ulong parts = 0;
        for (int z = 0; z < PerSide; z++)
        {
            var (fromZ, toZ) = Shown(z, rim); if (z1 <= fromZ || z0 >= toZ) continue;
            for (int x = 0; x < PerSide; x++) { var (fromX, toX) = Shown(x, rim); if (x1 > fromX && x0 < toX) parts |= 1UL << (z * PerSide + x); }
        }
        return parts;
    }
}

public readonly struct PNGroundCellChange
{
    public readonly int X, Z;
    // Pinned: a surface is or was pinned, which also colours the cells beside it. Drawn: a hand-drawn material is or was there, whose edges run on for many cells. Wide: a shape of several cells is or was anchored there.
    public readonly bool Pinned, Drawn, Wide;
    public PNGroundCellChange(int x, int z, bool pinned, bool drawn, bool wide) { X = x; Z = z; Pinned = pinned; Drawn = drawn; Wide = wide; }
}

public sealed class PNGroundWatch
{
    private const ulong PinnedBit = 1, DrawnBit = 2, WideBit = 4, Bits = 7;
    private sealed class Known { public int Version; public ulong[] Cells; }
    private readonly PNGridWorldData data;
    private readonly Func<ushort, bool> drawn;
    private readonly Dictionary<int, Known> known = new Dictionary<int, Known>();
    private readonly List<int> gone = new List<int>();

    // `drawn`: whether the look of a material (palette index) is drawn by hand (frames or strokes).
    public PNGroundWatch(PNGridWorldData data, Func<ushort, bool> drawn) { this.data = data ?? throw new ArgumentNullException(nameof(data)); this.drawn = drawn ?? throw new ArgumentNullException(nameof(drawn)); }

    public int Count => known.Count;
    // True when nothing in the chunk was written since it was read.
    public bool IsCurrent(int chunk) => known.TryGetValue(chunk, out var k) && k.Version == data.ChunkVersionAt(chunk);
    // Reads a chunk for the first time (nothing to compare with).
    public void Learn(int chunk) { if (!known.ContainsKey(chunk)) known[chunk] = new Known { Version = data.ChunkVersionAt(chunk), Cells = Read(chunk) }; }
    // The cells of a chunk that look different than when it was last read; from now on it is compared with what is there now. A chunk never read has no changes.
    public void Changes(int chunk, List<PNGroundCellChange> into)
    {
        if (!known.TryGetValue(chunk, out var k)) { Learn(chunk); return; }
        int version = data.ChunkVersionAt(chunk); if (k.Version == version) return;
        var now = Read(chunk); int side = data.GroundPerChunk, x0 = chunk % data.ChunksX * side, z0 = chunk / data.ChunksX * side;
        for (int i = 0; i < now.Length; i++)
        {
            if (now[i] == k.Cells[i]) continue; ulong either = now[i] | k.Cells[i];
            into.Add(new PNGroundCellChange(x0 + i % side, z0 + i / side, (either & PinnedBit) != 0, (either & DrawnBit) != 0, (either & WideBit) != 0));
        }
        k.Version = version; k.Cells = now;
    }
    // Forgets every chunk not in `chunks`.
    public void Keep(HashSet<int> chunks) { gone.Clear(); foreach (int chunk in known.Keys) if (!chunks.Contains(chunk)) gone.Add(chunk); foreach (int chunk in gone) known.Remove(chunk); }
    public void Clear() => known.Clear();

    private ulong[] Read(int chunk)
    {
        int side = data.GroundPerChunk, x0 = chunk % data.ChunksX * side, z0 = chunk / data.ChunksX * side; var cells = new ulong[side * side];
        for (int i = 0; i < cells.Length; i++) { int x = x0 + i % side, z = z0 + i / side; cells[i] = x < data.GroundColumns && z < data.GroundRows ? LookOf(x, z) : 0; }
        return cells;
    }
    // A number that differs whenever the cell may look different, its lowest bits what kind of cell it is.
    private ulong LookOf(int gx, int gz)
    {
        ulong look = 14695981039346656037UL, bits = 0; int count = data.LayerCount(gx, gz);
        for (int i = 0; i < count; i++)
        {
            var layer = data.Layer(gx, gz, i); look = Mix(look, layer.WithHeld(false).Pack() + 1); if (layer.Surface != 0) bits |= PinnedBit; if (drawn(layer.Material)) bits |= DrawnBit;
            if (!layer.InCluster) { if (data.Shapes[layer.Shape].IsMultiCell) bits |= WideBit; continue; }
            look = data.TryClusterOf(gx, gz, i, out int ax, out int az, out _) ? Mix(look, data.Layer(ax, az, i).WithHeld(false).Pack() + 1) : Mix(look, 0);   // its shape is the anchor's
        }
        return look & ~Bits | bits;
    }
    private static ulong Mix(ulong a, ulong b) { unchecked { a = (a ^ b) * 1099511628211UL; a ^= a >> 29; a *= 0xBF58476D1CE4E5B9UL; return a ^ a >> 32; } }
}
