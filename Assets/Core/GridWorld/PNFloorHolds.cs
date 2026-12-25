using System;
using System.Collections.Generic;

// EN: Which chunks of a large grid world have a floor just now (Docs/WorldNavigationPlan.md, step WN4). Pure numbers, no Unity: every frame whoever needs a floor asks for the square of chunks around it (`Hold`), and
//     the world keeps those and lets go of the others. A player (and the place the camera looks at) gets PlayerRadius chunks on every side, 48 m at the least with chunks of 16 m; anything else that moves by
//     physics gets BodyRadius. What is kept reaches KeepMore further than what is built, so walking to and fro over a chunk's edge builds nothing. A chunk that was needed once, at once (`Touch`: something flew or
//     was thrown there) stays TouchSeconds. A floor is colliders only; a `picture` is also drawn (its mesh costs over a hundred times as much), and only the camera asks for one.
//     A world of up to WholeWorldChunks chunks is built whole and never asks.
// VI: Mảnh nào của world lớn đang có sàn. Thuần số: mỗi khung ai cần sàn thì xin ô vuông mảnh quanh mình; người chơi và chỗ máy quay nhìn 7x7, thân khác 3x3; vùng giữ rộng hơn vùng dựng một mảnh.
public sealed class PNFloorHolds
{
    public const int PlayerRadius = 3, BodyRadius = 1, KeepMore = 1, WholeWorldChunks = 81;
    // The bodies far from every player that may hold a floor of their own at once; the farthest ones over it stand still (PNMove.WaitsForFloor).
    public const int MaxBodies = 64;
    public const float AheadSeconds = .5f;      // what lies where something is heading is built first
    public const double TouchSeconds = 3;

    public int ChunksX { get; }
    public int ChunksZ { get; }
    public float Side { get; }
    private readonly int[] floor, floorKept, picture, pictureKept;   // the round in which each was asked for last
    private readonly float[] rank;
    private readonly List<int> wanted = new List<int>();
    private readonly Dictionary<int, double> touched = new Dictionary<int, double>();
    private readonly List<int> expired = new List<int>();
    private int round;

    public PNFloorHolds(int chunksX, int chunksZ, float side)
    {
        if (chunksX <= 0 || chunksZ <= 0) throw new ArgumentOutOfRangeException(nameof(chunksX));
        if (!(side > 0) || float.IsInfinity(side)) throw new ArgumentOutOfRangeException(nameof(side));
        ChunksX = chunksX; ChunksZ = chunksZ; Side = side; int n = chunksX * chunksZ;
        floor = new int[n]; floorKept = new int[n]; picture = new int[n]; pictureKept = new int[n]; rank = new float[n];
    }

    // The chunks asked for since Begin, each once, in no order (Rank says which first).
    public IReadOnlyList<int> Wanted => wanted;
    public bool Wants(int index) => floor[index] == round && round > 0;
    public bool WantsPicture(int index) => picture[index] == round && round > 0;
    public bool Keeps(int index, double now) => floorKept[index] == round && round > 0 || touched.TryGetValue(index, out var until) && until >= now;
    public bool KeepsPicture(int index) => pictureKept[index] == round && round > 0;
    // How far a chunk lies from where whoever asked for it will be in AheadSeconds (squared metres); the smallest of several.
    public float Rank(int index) => rank[index];

    public void Begin() { round++; wanted.Clear(); }

    // Asks for the chunks around a point (metres from the world's corner); `vx`, `vz` is how it moves. A point outside the world asks for the chunks nearest to it.
    public void Hold(float x, float z, float vx, float vz, int radius, bool withPicture)
    {
        if (round == 0) throw new InvalidOperationException("Begin first.");
        if (!Finite(x) || !Finite(z)) return;
        int cx = Clamp(ChunkOf(x), ChunksX), cz = Clamp(ChunkOf(z), ChunksZ), reach = radius + KeepMore;
        float ax = Finite(vx) ? x + vx * AheadSeconds : x, az = Finite(vz) ? z + vz * AheadSeconds : z;
        for (int j = Math.Max(0, cz - reach); j <= Math.Min(ChunksZ - 1, cz + reach); j++)
            for (int i = Math.Max(0, cx - reach); i <= Math.Min(ChunksX - 1, cx + reach); i++)
            {
                int index = j * ChunksX + i; floorKept[index] = round; if (withPicture) pictureKept[index] = round;
                if (Math.Abs(i - cx) > radius || Math.Abs(j - cz) > radius) continue;
                float far = Distance(i, j, ax, az); if (withPicture) picture[index] = round;
                if (floor[index] != round) { floor[index] = round; rank[index] = far; wanted.Add(index); } else if (far < rank[index]) rank[index] = far;
            }
    }

    // A chunk that had to be there at once, whoever asked: it stays a while.
    public void Touch(int index, double now) => touched[index] = now + TouchSeconds;
    public void Expire(double now)
    {
        if (touched.Count == 0) return;
        expired.Clear(); foreach (var pair in touched) if (pair.Value < now) expired.Add(pair.Key);
        foreach (int index in expired) touched.Remove(index);
    }

    // The chunks a disc touches on its way from one point to another, each once, added to `into`. The way is taken in pieces of half a chunk, each with the square around it: never too few, now and then one too many.
    public void Along(float x0, float z0, float x1, float z1, float radius, List<int> into)
    {
        if (into == null) throw new ArgumentNullException(nameof(into));
        if (!Finite(x0) || !Finite(z0) || !Finite(x1) || !Finite(z1) || !(radius >= 0) || !Finite(radius)) return;
        double dx = x1 - x0, dz = z1 - z0; int parts = (int)Math.Min(4096, Math.Max(1, Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / (Side * .5))));
        for (int k = 0; k < parts; k++)
        {
            float ax = (float)(x0 + dx * k / parts), az = (float)(z0 + dz * k / parts), bx = (float)(x0 + dx * (k + 1) / parts), bz = (float)(z0 + dz * (k + 1) / parts);
            int left = Math.Max(0, ChunkOf(Math.Min(ax, bx) - radius)), right = Math.Min(ChunksX - 1, ChunkOf(Math.Max(ax, bx) + radius)), low = Math.Max(0, ChunkOf(Math.Min(az, bz) - radius)), high = Math.Min(ChunksZ - 1, ChunkOf(Math.Max(az, bz) + radius));
            for (int j = low; j <= high; j++) for (int i = left; i <= right; i++) { int index = j * ChunksX + i; if (!into.Contains(index)) into.Add(index); }
        }
    }

    // The chunk that holds a point; -1 outside the world.
    public int IndexAt(float x, float z)
    {
        if (!Finite(x) || !Finite(z)) return -1;
        int i = ChunkOf(x), j = ChunkOf(z); return i < 0 || j < 0 || i >= ChunksX || j >= ChunksZ ? -1 : j * ChunksX + i;
    }

    private int ChunkOf(float value) => (int)Math.Max(-1e6, Math.Min(1e6, Math.Floor(value / (double)Side)));
    private static int Clamp(int value, int count) => value < 0 ? 0 : value >= count ? count - 1 : value;
    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    private float Distance(int i, int j, float x, float z)
    {
        float left = i * Side, low = j * Side, dx = Math.Max(Math.Max(left - x, 0), x - left - Side), dz = Math.Max(Math.Max(low - z, 0), z - low - Side), mx = left + Side / 2 - x, mz = low + Side / 2 - z;
        return dx * dx + dz * dz + (mx * mx + mz * mz) * .001f;   // the middle decides between those that hold or touch the point
    }
}
