using System;
using System.Collections.Generic;

// One question to the path search. Immutable once handed over: the worker thread reads it.
public sealed class PNGridPathQuery
{
    public PNGridPathWindow Window;
    public float StartX, StartZ, GoalX, GoalZ;
    // The terrains the body may stand on (bit = terrain tag).
    public uint Mask = 1u;
    // How far (metres) the first and the last point may be moved to stand in a free cell.
    public float Tolerance = .5f;
    // The body's radius (every stretch of the route is clear for it) and how far from a wall the route's corners are put where there is room.
    public float Radius = .2f, Margin = .34f;
    // Only "can it get there": no route is made.
    public bool OnlyReach;
    // The goal is farther away than any window: the route leads part of the way towards it (`PNGridPathPlan`).
    public bool Stage;
    // A goal the body cannot get to: a route to the nearest place it can (`PNGridPathResult.Short`) instead of none.
    public bool Nearest;
}

public sealed class PNGridPathResult
{
    public bool Found;
    // The route ends on the way, not at the goal (a goal beyond the window).
    public bool Staged;
    // Not found: the route leads to the place nearest to the goal that the body can get to (a long way round has to be worth it: PNGridPathPlan.DetourWorth).
    public bool Short;
    // Not found, but the search ran into the edge of its window: a wider one may know a way.
    public bool Cut;
    public PNGridPoint[] Points;
    public int Visited;
}

// EN: Which part of the world a question looks at (Docs/WorldNavigationPlan.md 3.2). A side of up to 160 cells (80 m) is taken whole, so every room of the roguelite, the hall and the arena are searched whole. A longer side gets
//     160 cells around the body and its goal, and 320 when the goal is farther or the first look was cut off. A goal beyond that is walked to in stages.
// VI: Chọn phần world cho một lượt tìm: cạnh tới 160 ô thì lấy cả; dài hơn thì 160 ô quanh thân và đích, 320 ô khi đích xa hơn hay lần đầu bị cụt; xa nữa thì đi từng chặng.
public static class PNGridPathPlan
{
    public const int Near = 160, Wide = 320, Border = 8;
    // How far a stage leads, in cells: well inside the near window, whose middle is the body.
    public const int StageCells = Near / 2 - 2 * Border;
    // The widest body, in cells across (2 m of radius on cells of half a metre).
    public const int WidestBody = 8;
    // How much nearer to a goal it cannot reach a place has to be for every metre a body walks to it (a tenth): it does not go round a whole lake to stand half a metre nearer.
    public const float DetourWorth = .1f;
    // How many cells across the block is that a body of this radius (metres) stands on. A hair over the cells is no reason for a whole cell more.
    public static int BodyCells(float radius, float cellSize) => Math.Max(1, (int)Math.Ceiling(2 * radius / cellSize - .01f));
    // How far (metres) a body may stand from its block: a round body that was pushed in between two corners fits where its block does not, the wider the farther. (A wall is never that thin beside it: the middle is a radius away.)
    public static float StartTolerance(float tolerance, int body, float cellSize) => body == 1 ? tolerance : tolerance + (.4f + .22f * (body - 1)) * cellSize;

    public static PNGridRegion Window(int width, int depth, int startX, int startZ, int goalX, int goalZ, bool wide, out bool stage, out bool isWide)
    {
        stage = false; isWide = wide;
        if (!wide && !(Fits(width, Near, startX, goalX) && Fits(depth, Near, startZ, goalZ))) isWide = true;
        if (isWide && !(Fits(width, Wide, startX, goalX) && Fits(depth, Wide, startZ, goalZ)))
        { stage = true; isWide = false; goalX = startX; goalZ = startZ; }
        int size = isWide ? Wide : Near;
        Side(width, size, startX, goalX, out int x0, out int x1); Side(depth, size, startZ, goalZ, out int z0, out int z1);
        return new PNGridRegion(x0, z0, x1, z1);
    }
    private static bool Fits(int count, int size, int a, int b) => count <= size || Math.Abs(a - b) <= size - 2 * Border;
    private static void Side(int count, int size, int a, int b, out int first, out int last)
    {
        if (count <= size) { first = 0; last = count - 1; return; }
        first = Math.Max(0, Math.Min(count - size, (a + b) / 2 - size / 2)); last = first + size - 1;
    }
}

// EN: The path search of a grid world, from cell tables alone: nearest free cells for both ends, A-star over the eight neighbours (no diagonal past a blocked corner), then the cell chain pulled straight as far as the
//     whole width of the body has a clear way, and the corners moved off the walls beside them. A chain of cell middles is always clear for a body that fits a cell, so a route never needs repairing afterwards (the package's
//     routes hug the wall corners and go through PNGridPathRefiner; in dense fields that gave up half way). A body wider than a cell is searched on blocks of cells, so it takes every door it fits. Pure and deterministic: the same tables and the same question give the same route. One instance is used by one thread at a time and keeps its buffers.
// VI: Bộ tìm đường của world lưới, chỉ đọc bảng ô: tìm ô trống gần nhất cho hai đầu, tìm theo tám hướng (không cắt góc tường), rồi kéo thẳng ở những đoạn cả bề rộng thân đi lọt và đẩy góc ra xa tường. Thân to hơn một ô thì tìm trên khối nhiều ô. Cùng bảng, cùng câu hỏi thì cùng đường.
public sealed class PNGridPathSearch
{
    private const int Straight = 1000, Slanted = 1414;
    // What a cell means to one question: the body can stand there; it is a wall (or a terrain the body does not cross) to keep a radius away from; it is outside the window (neither: the body asks again long before it gets there).
    private const byte Free = 1, Blocking = 2, Unknown = 4;
    private readonly byte[] meaning = new byte[256];
    private byte[] cells = Array.Empty<byte>();
    // The same for the body's block, named by its lowest cell (`Grow`); a small body's block is the cell. Everything the search itself asks is asked here, with the body's middle moved by `shift` (as PNGridPathTables.Nearest).
    private byte[] places = Array.Empty<byte>(), grown = Array.Empty<byte>(); private int[] freeUp = Array.Empty<int>(), openUp = Array.Empty<int>();
    private int body = 1; private float shift;
    private int[] cost = Array.Empty<int>(), from = Array.Empty<int>(), seen = Array.Empty<int>();
    private long[] heapKeys = new long[1024]; private int[] heapCells = new int[1024]; private int heapCount;
    private int run, stride, rows;
    private PNGridPathWindow window;
    private readonly List<PNGridPoint> chain = new List<PNGridPoint>(), pulled = new List<PNGridPoint>();

    public PNGridPathResult Run(PNGridPathQuery query)
    {
        if (query?.Window == null) throw new ArgumentNullException(nameof(query));
        var result = new PNGridPathResult(); window = query.Window;
        try
        {
            body = PNGridPathPlan.BodyCells(query.Radius, window.CellSize); shift = (body - 1) * .5f;
            if (body > PNGridPathPlan.WidestBody) throw new ArgumentOutOfRangeException(nameof(query), "The body is too wide for the path search (" + body + " cells).");
            Read(query.Mask); Grow();
            float size = window.CellSize, sx = (query.StartX - window.OriginX) / size, sz = (query.StartZ - window.OriginZ) / size, gx = (query.GoalX - window.OriginX) / size, gz = (query.GoalZ - window.OriginZ) / size;
            float tolerance = query.Tolerance / size;
            int start = Nearest(sx, sz, PNGridPathPlan.StartTolerance(tolerance, body, 1), false, out float startX, out float startZ);
            if (start < 0) return result;
            int goal; float goalX, goalZ; detour = query.Nearest && !query.Stage ? PNGridPathPlan.DetourWorth / Straight : 0;
            if (query.Stage)
            {
                // a place on the way, straight towards the goal; the way there may still bend
                float dx = gx - sx, dz = gz - sz, length = (float)Math.Sqrt(dx * dx + dz * dz), part = length < 1e-3f ? 0 : Math.Min(1, PNGridPathPlan.StageCells / length);
                float wayX = sx + dx * part, wayZ = sz + dz * part;
                goal = Nearest(wayX, wayZ, 2 * PNGridPathPlan.Border, false, out goalX, out goalZ);
                if (!Search(start, goal, wayX, wayZ, gx, gz, out _, result))
                {
                    // not that place: the reached cell nearest to the goal
                    goal = closest; goalX = CellX(goal) + .5f + shift; goalZ = CellZ(goal) + .5f + shift;
                }
                // no nearer than now: walking there would only turn around at the same wall for ever
                float before = length, after = (float)Math.Sqrt((gx - goalX) * (gx - goalX) + (gz - goalZ) * (gz - goalZ));
                if (after <= before - 2) result.Found = result.Staged = true;
                else if (query.Nearest) goal = Short(gx, gz, result, out goalX, out goalZ);
                else return result;
            }
            else
            {
                goal = Nearest(gx, gz, tolerance, false, out goalX, out goalZ);
                if (goal < 0 && !query.Nearest) return result;
                if (!Search(start, goal, gx, gz, gx, gz, out bool cut, result))
                {
                    // The nearest free cell cannot be reached. Another one within the tolerance is as good (a goal against the far side of a wall).
                    goal = Nearest(gx, gz, tolerance, true, out goalX, out goalZ);
                    if (goal < 0) { result.Cut = cut; if (!query.Nearest) return result; goal = Short(gx, gz, result, out goalX, out goalZ); }
                }
                result.Found = !result.Short;
            }
            if (query.OnlyReach) return result;
            float radius = query.Radius / size, margin = query.Margin / size;
            if (!result.Staged) { var end = PNGridWay.Settle(new WindowCells(this), new PNGridPoint(goalX, goalZ), CellX(goal), CellZ(goal), body, radius); goalX = end.X; goalZ = end.Z; }
            bool aside = startX != sx || startZ != sz;
            // A wide body stands beside its blocks more often (it turned early, or was pushed), and it need not go back to them: whatever it can walk straight to from where it is comes first.
            bool loose = aside && body > 1 && !PNGridWay.Touches(new WindowCells(this), new PNGridPoint(sx, sz), radius); if (loose) { startX = sx; startZ = sz; aside = false; }
            Pull(goal, startX, startZ, goalX, goalZ, radius, aside, loose);
            for (int i = 1; i < pulled.Count - 1; i++) pulled[i] = Away(pulled[i - 1], pulled[i], pulled[i + 1], radius, margin);
            result.Points = new PNGridPoint[pulled.Count];
            for (int i = 0; i < pulled.Count; i++) result.Points[i] = new PNGridPoint(window.OriginX + pulled[i].X * size, window.OriginZ + pulled[i].Z * size);
            return result;
        }
        finally { window = null; }
    }

    // The window's cells with one row and column more on every side, so no neighbour has to be checked against the edge.
    private void Read(uint terrains)
    {
        if (run >= int.MaxValue / 2 - 4) { run = 0; Array.Clear(seen, 0, seen.Length); }
        run++; heapCount = 0; closest = -1;
        for (int i = 0; i < 256; i++)
        {
            bool solid = (i & PNGridPathTables.Solid) != 0, crossable = (terrains >> (i & PNGridPathTables.TagBits) & 1u) != 0;
            meaning[i] = (byte)((PNGridPathTables.Free((byte)i, terrains) ? Free : 0) | (solid || !crossable ? Blocking : 0));
        }
        var region = window.Cells; stride = region.Width + 2; rows = region.Depth + 2; int count = stride * rows;
        if (cells.Length < count) { cells = new byte[count]; cost = new int[count]; from = new int[count]; seen = new int[count]; run = 1; }
        byte left = region.X0 == 0 ? Blocking : Unknown, right = region.X1 == window.WorldWidth - 1 ? Blocking : Unknown, below = region.Z0 == 0 ? Blocking : Unknown, above = region.Z1 == window.WorldDepth - 1 ? Blocking : Unknown;
        for (int i = 0; i < stride; i++) { cells[i] = below; cells[count - 1 - i] = above; }
        for (int row = 1; row < rows - 1; row++)
        {
            int at = row * stride; cells[at] = left; cells[at + stride - 1] = right;
            window.Row(region.Z0 + row - 1, meaning, cells, at + 1);
        }
    }

    // The place in the reached cell nearest to the goal.
    private int Short(float gx, float gz, PNGridPathResult result, out float x, out float z)
    { result.Short = true; x = PNGridPathTables.Into(CellX(closest), gx - shift) + shift; z = PNGridPathTables.Into(CellZ(closest), gz - shift) + shift; return closest; }

    // The blocks a body of more than one cell can stand on: all of their cells free. One that reaches over the window's edge is not known. From the top right on, with how many cells in a row are free (or at least not blocked).
    private void Grow()
    {
        if (body == 1) { places = cells; return; }
        if (grown.Length < cells.Length) grown = new byte[cells.Length];
        if (freeUp.Length < stride) { freeUp = new int[stride]; openUp = new int[stride]; }
        for (int i = 0; i < stride; i++) { freeUp[i] = 0; openUp[i] = (cells[(rows - 1) * stride + i] & Blocking) == 0 ? body : 0; }
        for (int row = rows - 1; row >= 0; row--)
        {
            int line = row * stride, free = 0, open = (cells[line + stride - 1] & Blocking) == 0 ? body : 0;
            for (int i = stride - 1; i >= 0; i--)
            {
                byte cell = cells[line + i];
                free = (cell & Free) != 0 ? free + 1 : 0; open = (cell & Blocking) == 0 ? open + 1 : 0;
                freeUp[i] = free >= body ? freeUp[i] + 1 : 0; openUp[i] = open >= body ? openUp[i] + 1 : 0;
                grown[line + i] = freeUp[i] >= body ? Free : openUp[i] >= body ? Unknown : Blocking;
            }
        }
        places = grown;
    }

    private int CellX(int index) => window.Cells.X0 + index % stride - 1;
    private int CellZ(int index) => window.Cells.Z0 + index / stride - 1;
    private int IndexOf(int x, int z) => (z - window.Cells.Z0 + 1) * stride + x - window.Cells.X0 + 1;
    private bool Inside(int x, int z) => window.Cells.Contains(x, z);

    // As PNGridPathTables.Nearest, in cells. `reached`: only cells the last search came to.
    private int Nearest(float fx, float fz, float tolerance, bool reached, out float nx, out float nz)
    {
        nx = nz = 0; fx -= shift; fz -= shift; var region = window.Cells;
        int ownX = Math.Max(region.X0, Math.Min(region.X1, (int)Math.Floor(fx))), ownZ = Math.Max(region.Z0, Math.Min(region.Z1, (int)Math.Floor(fz)));
        int best = -1; float distance = float.MaxValue; int reach = (int)Math.Min(PNGridPathPlan.Wide, Math.Ceiling(tolerance) + 1);
        int own = IndexOf(ownX, ownZ);
        if ((places[own] & Free) != 0 && (!reached || seen[own] == run * 2 + 1)) { best = own; distance = Middle(ownX, ownZ, fx, fz); reach = Math.Min(reach, 1); }
        for (int z = Math.Max(region.Z0, ownZ - reach); z <= Math.Min(region.Z1, ownZ + reach); z++) for (int x = Math.Max(region.X0, ownX - reach); x <= Math.Min(region.X1, ownX + reach); x++)
        {
            float d = Middle(x, z, fx, fz); if (d >= distance) continue;
            int index = IndexOf(x, z); if ((places[index] & Free) == 0 || reached && seen[index] != run * 2 + 1) continue;
            distance = d; best = index;
        }
        if (best < 0) return -1;
        int cx = CellX(best), cz = CellZ(best);
        nx = PNGridPathTables.Into(cx, fx); nz = PNGridPathTables.Into(cz, fz);
        bool near = (nx - fx) * (nx - fx) + (nz - fz) * (nz - fz) <= tolerance * tolerance; nx += shift; nz += shift; return near ? best : -1;
    }
    private static float Middle(int x, int z, float fx, float fz) => (x + .5f - fx) * (x + .5f - fx) + (z + .5f - fz) * (z + .5f - fz);

    // The reached cell nearest to where the question really wants to go (the goal itself, also when it is outside the window); with `detour` the way to it counts too, that much of every cell walked.
    private int closest;
    private float detour;
    // `goal` -1: there is no such cell, so everything that can be reached is looked at, first of all towards (towardsX, towardsZ).
    private bool Search(int start, int goal, float towardsX, float towardsZ, float wantX, float wantZ, out bool cut, PNGridPathResult result)
    {
        cut = false; int open = run * 2, closed = open + 1; float nearest = float.MaxValue; towardsX -= shift; towardsZ -= shift; wantX -= shift; wantZ -= shift;
        int goalColumn = goal >= 0 ? goal % stride : (int)Math.Floor(towardsX) - window.Cells.X0 + 1, goalRow = goal >= 0 ? goal / stride : (int)Math.Floor(towardsZ) - window.Cells.Z0 + 1;
        cost[start] = 0; from[start] = -1; seen[start] = open; Push(Guess(start, goalColumn, goalRow), 0, start);
        while (heapCount > 0)
        {
            int at = Pop(); if (seen[at] == closed) continue;
            seen[at] = closed; result.Visited++;
            float mx = Middle(CellX(at), CellZ(at), wantX, wantZ);
            if (detour > 0) { float walk = cost[at] * detour; mx = walk < nearest ? walk + (float)Math.Sqrt(mx) : walk; }
            if (mx < nearest) { nearest = mx; closest = at; }
            if (at == goal) return true;
            byte e = places[at + 1], w = places[at - 1], n = places[at + stride], s = places[at - stride];
            cut |= ((e | w | n | s) & Unknown) != 0;
            int straight = cost[at] + Straight, slanted = cost[at] + Slanted;
            if ((e & Free) != 0) Offer(at + 1, at, straight, goalColumn, goalRow, open);
            if ((w & Free) != 0) Offer(at - 1, at, straight, goalColumn, goalRow, open);
            if ((n & Free) != 0)
            {
                Offer(at + stride, at, straight, goalColumn, goalRow, open);
                if ((e & places[at + stride + 1] & Free) != 0) Offer(at + stride + 1, at, slanted, goalColumn, goalRow, open);
                if ((w & places[at + stride - 1] & Free) != 0) Offer(at + stride - 1, at, slanted, goalColumn, goalRow, open);
            }
            if ((s & Free) != 0)
            {
                Offer(at - stride, at, straight, goalColumn, goalRow, open);
                if ((e & places[at - stride + 1] & Free) != 0) Offer(at - stride + 1, at, slanted, goalColumn, goalRow, open);
                if ((w & places[at - stride - 1] & Free) != 0) Offer(at - stride - 1, at, slanted, goalColumn, goalRow, open);
            }
        }
        return false;
    }
    private void Offer(int cell, int parent, int price, int goalColumn, int goalRow, int open)
    {
        int state = seen[cell]; if (state == open + 1 || state == open && cost[cell] <= price) return;
        seen[cell] = open; cost[cell] = price; from[cell] = parent; int guess = Guess(cell, goalColumn, goalRow); Push(guess, price, cell);
    }
    private int Guess(int cell, int goalColumn, int goalRow)
    {
        int a = Math.Abs(cell % stride - goalColumn), b = Math.Abs(cell / stride - goalRow);
        return a > b ? Straight * a + (Slanted - Straight) * b : Straight * b + (Slanted - Straight) * a;
    }

    // Lowest whole length first; of equals the one nearest to the goal.
    private void Push(int guess, int price, int cell)
    {
        if (heapCount == heapKeys.Length) { Array.Resize(ref heapKeys, heapCount * 2); Array.Resize(ref heapCells, heapCount * 2); }
        long key = (long)(guess + price) << 32 | (uint)guess; int i = heapCount++;
        while (i > 0) { int parent = (i - 1) >> 1; if (heapKeys[parent] <= key) break; heapKeys[i] = heapKeys[parent]; heapCells[i] = heapCells[parent]; i = parent; }
        heapKeys[i] = key; heapCells[i] = cell;
    }
    private int Pop()
    {
        int top = heapCells[0]; long key = heapKeys[--heapCount]; int cell = heapCells[heapCount], i = 0;
        while (true)
        {
            int child = i * 2 + 1; if (child >= heapCount) break;
            if (child + 1 < heapCount && heapKeys[child + 1] < heapKeys[child]) child++;
            if (heapKeys[child] >= key) break;
            heapKeys[i] = heapKeys[child]; heapCells[i] = heapCells[child]; i = child;
        }
        heapKeys[i] = key; heapCells[i] = cell; return top;
    }

    // The chain of cells from the start to `end`, then as few of its points as line of sight allows (in cells). Every step of the chain is clear for the body: from one cell middle to the next, and from a point to the middle of
    // its own cell, which leads away from every wall beside it (a body that asks again while it stands against a corner would otherwise be sent along that corner, and stay there).
    // `aside`: the body does not stand on a free cell (it was pushed off one), so whatever comes first is the middle of the nearest.
    private void Pull(int end, float startX, float startZ, float goalX, float goalZ, float radius, bool aside, bool loose)
    {
        chain.Clear(); pulled.Clear();
        chain.Add(new PNGridPoint(goalX, goalZ));
        for (int c = end; c >= 0; c = from[c]) chain.Add(new PNGridPoint(CellX(c) + .5f + shift, CellZ(c) + .5f + shift));
        chain.Add(new PNGridPoint(startX, startZ));
        chain.Reverse();
        pulled.Add(chain[0]); int at = 0, last = chain.Count - 1;
        if (aside && last > 1) { at = 1; pulled.Add(chain[1]); }
        while (at < last)
        {
            // steps that double while the way is clear, then halve: a few looks instead of one per cell
            int far = at + 1, step = 1;
            while (far + step <= last && Clear(chain[at], chain[far + step], radius, loose)) { far += step; step *= 2; }
            for (; step > 0; step /= 2) if (far + step <= last && Clear(chain[at], chain[far + step], radius, loose)) far += step;
            pulled.Add(chain[far]); at = far; loose = false;
        }
    }

    // A corner put `margin` away from the walls beside it, as far as both stretches that meet there stay clear: the follower turns a little before the corner, so a corner right beside a wall would brush it.
    private PNGridPoint Away(PNGridPoint before, PNGridPoint corner, PNGridPoint after, float radius, float margin)
    {
        var moved = corner;
        for (int round = 0; round < 4; round++)
        {
            float pushX = 0, pushZ = 0, nearest = margin;
            for (int z = (int)Math.Floor(moved.Z - margin); z <= (int)Math.Floor(moved.Z + margin); z++) for (int x = (int)Math.Floor(moved.X - margin); x <= (int)Math.Floor(moved.X + margin); x++)
            {
                if (!Blocked(x, z)) continue;
                float dx = moved.X - Math.Max(x, Math.Min(x + 1, moved.X)), dz = moved.Z - Math.Max(z, Math.Min(z + 1, moved.Z)), d = (float)Math.Sqrt(dx * dx + dz * dz);
                if (d >= margin || d < 1e-5f) continue;
                nearest = Math.Min(nearest, d); pushX += dx / d * (margin - d); pushZ += dz / d * (margin - d);
            }
            float length = (float)Math.Sqrt(pushX * pushX + pushZ * pushZ); if (length < 1e-4f) break;
            float step = margin - nearest + 2e-3f; moved = new PNGridPoint(moved.X + pushX / length * step, moved.Z + pushZ / length * step);
        }
        for (int half = 0; half < 3; half++)
        {
            if (moved.X == corner.X && moved.Z == corner.Z) return corner;
            // (a clear way does not say so of its own ends: away from one wall may be up against the next)
            if (!PNGridWay.Touches(new WindowCells(this), moved, radius) && Clear(before, moved, radius) && Clear(moved, after, radius)) return moved;
            moved = new PNGridPoint((moved.X + corner.X) * .5f, (moved.Z + corner.Z) * .5f);
        }
        return corner;
    }

    private bool Blocked(int x, int z) => x < 0 || z < 0 || x >= window.WorldWidth || z >= window.WorldDepth || Inside(x, z) && (cells[IndexOf(x, z)] & Blocking) != 0;
    private readonly struct WindowCells : PNGridWay.ICells
    {
        private readonly PNGridPathSearch search;
        public WindowCells(PNGridPathSearch search) { this.search = search; }
        public bool Stands(int x, int z) => search.Inside(x, z) && (search.cells[search.IndexOf(x, z)] & Free) != 0;
        public bool Blocks(int x, int z) => search.Blocked(x, z);
    }
    private readonly struct WindowBlocks : PNGridWay.ICells
    {
        private readonly PNGridPathSearch search;
        public WindowBlocks(PNGridPathSearch search) { this.search = search; }
        public bool Stands(int x, int z) => search.Inside(x, z) && (search.places[search.IndexOf(x, z)] & Free) != 0;
        public bool Blocks(int x, int z) => !Stands(x, z);
    }
    // `loose`: the way begins beside the body's blocks.
    private bool Clear(PNGridPoint a, PNGridPoint b, float radius, bool loose = false)
        => PNGridWay.Clear(new WindowCells(this), a, b, radius) && (body == 1 || loose || PNGridWay.Blocks(new WindowBlocks(this), a, b, body));
}
