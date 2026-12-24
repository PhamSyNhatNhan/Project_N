using System;
using System.Collections.Generic;

// EN: Which tiles of the placeable pictures are kept, and where (Docs/PlaceablePagesPlan.md 4.2 to 4.6, PP1). Pure bookkeeping, no Unity: the owner says what it needs, bakes the tiles it is given and
//     copies the rows into the table the shader reads.
//     Numbers: Add gives a picture a run of tile numbers, its sharp tiles first, then its blurry ones; they stay the same for the session, so a chunk's mesh names tiles by number and is never rebuilt
//     because a tile came or went.
//     A look round: Begin, Need for every tile (any number of times, the smallest order counts), Plan. `order` is the owner's: smaller is more important (the distance to the camera, the margin
//     outside the screen after everything on it, blurry copies before the sharp tiles they stand in for). `urge`, when given, is the turn to be baked: what
//     has the first claim to a room is not always what should be drawn first.
//     Plan takes the needed tiles by order as long as they fit the most pages allowed. From the first SHARP tile that does not fit on, every later sharp one is refused: what is far away is blurry, what
//     is near stays sharp, and nothing is scaled down. It adds pages (at least double) only when what is taken does not fit the pages there are; otherwise what is no longer needed makes room.
//     Next hands out the missing tiles, most important first (Give: one the owner has ready before the others; Upcoming tells what will be asked for), each with the slot it must be drawn into NOW. Room comes from a free slot, else from what was not needed for longest (sharp tiles before
//     blurry ones). A tile that is taken is thrown out in one case only: the last empty cell is needed and a kind lies spread over more cells than it fills; then one of those cells is emptied and its
//     tiles are baked again into the others (they always fit: Plan counted cells the same way).
//     Row says how the shader finds a sharp tile: its own slot, else its part of the blurry copy, else nothing.
// VI: Giữ mảnh nào và ở đâu. Mỗi lượt nhìn: Begin, Need từng mảnh kèm độ ưu tiên, Plan. Không đủ chỗ thì mảnh nét xa nhất bị từ chối và hiện bản mờ; mảnh đang cần không bị bỏ, trừ khi phải dồn ô.
//     Next trả từng mảnh cần nướng kèm chỗ của nó. Toán thuần, chủ sở hữu tự nướng và tự ghi bảng tra.
public readonly struct PNLookTileRow
{
    public const int Missing = -1, Empty = -2;   // a page below 0: nothing is drawn (Missing: not loaded; Empty: the tile is wholly see-through)
    // Where the tile's bottom left pixel lies in the page and how far one of its BAKED pixels goes, both as a share of the page: a point p pixels into the tile is read at (X, Y) + p * Scale.
    public float X { get; }
    public float Y { get; }
    public float Scale { get; }
    public int Page { get; }
    public PNLookTileRow(float x, float y, float scale, int page) { X = x; Y = y; Scale = scale; Page = page; }
}

public readonly struct PNLookTileJob
{
    public int Number { get; }
    public int Picture { get; }
    public bool Blurry { get; }
    // The tile's index among the picture's sharp (or blurry) ones.
    public int Index { get; }
    public PNLookSlot Slot { get; }
    public PNLookTileJob(int number, int picture, bool blurry, int index, PNLookSlot slot) { Number = number; Picture = picture; Blurry = blurry; Index = index; Slot = slot; }
}

public sealed class PNLookTileCache
{
    private sealed class Picture { public PNLookTiling Tiling; public int First; }
    private sealed class Tile { public int Picture, Index, Kind, Slot = PNLookTileSlots.None, NeededRound = -1; public bool Blurry, Empty, Taken, Changed; public float Order, Urge; }

    private readonly List<Picture> pictures = new List<Picture>();
    private readonly List<Tile> tiles = new List<Tile>();
    private readonly List<int> needed = new List<int>(), missing = new List<int>(), changed = new List<int>();
    private readonly int[] counts = new int[PNLookTileSlots.Kinds];
    private readonly PNLookTileSlots slots;
    private int round;

    public int MaxPages { get; }
    public int Pages => slots.Pages;
    public int PageSize => slots.PageSize;
    public int PictureCount => pictures.Count;
    // How many tile numbers are given out (the table needs a row for each).
    public int Numbers => tiles.Count;
    public int Kept { get; private set; }
    // Needed tiles that found no room in the last Plan (sharp ones are drawn blurry; a blurry one that is refused is not drawn at all).
    public int RefusedSharp { get; private set; }
    public int RefusedBlurry { get; private set; }
    public int Waiting => missing.Count;
    // The tiles that wait, most important first, at most `most` of them: what an owner that reads its files on other threads asks for ahead.
    // `blocked`: tiles that cannot be baked yet; they are left out, so that they do not hold up the others.
    public void Upcoming(List<int> into, int most = int.MaxValue, Func<int, bool> blocked = null)
    {
        for (int i = 0; i < missing.Count && into.Count < most; i++) if (blocked == null || !blocked(missing[i])) into.Add(missing[i]);
    }
    public bool IsWaiting(int number) => tiles[number].Taken && tiles[number].Slot == PNLookTileSlots.None;
    // What a number stands for.
    public int PictureOf(int number) => tiles[number].Picture;
    public int IndexOf(int number) => tiles[number].Index;
    public bool IsBlurry(int number) => tiles[number].Blurry;
    public int KindOf(int number) => tiles[number].Kind;
    public long Evicted { get; private set; }
    public long Repacked { get; private set; }
    // Copies what lies in one slot to another of the same size, at once; false when the card cannot. With it a tile that must make room is moved and never missing; without it, it is baked again.
    public Func<PNLookSlot, PNLookSlot, bool> Copy;
    public PNLookTileSlots Slots => slots;
    // What the pages take on the card with their mip levels.
    public long Bytes => BytesOf(PageSize, Pages);
    public static long BytesOf(int pageSize, int pages)
    {
        long bytes = 0; for (int level = 0; level < PNLookTiling.Levels; level++) bytes += (long)(pageSize >> level) * (pageSize >> level) * 4;
        return bytes * pages;
    }

    public PNLookTileCache(int pageSize, int maxPages, int pages = 1)
    {
        if (maxPages < 1) throw new ArgumentOutOfRangeException(nameof(maxPages));
        if (pages < 1 || pages > maxPages) throw new ArgumentOutOfRangeException(nameof(pages));
        slots = new PNLookTileSlots(pageSize); MaxPages = maxPages; slots.Grow(pages);
    }

    // ---- pictures ----
    // Registers a picture; returns its index. Nothing is loaded for it until a tile is needed.
    public int Add(PNLookTiling tiling)
    {
        if (tiling == null) throw new ArgumentNullException(nameof(tiling));
        int index = pictures.Count; pictures.Add(new Picture { Tiling = tiling, First = tiles.Count });
        for (int i = 0; i < tiling.Count + tiling.BlurCount; i++)
        {
            bool blurry = i >= tiling.Count; int local = blurry ? i - tiling.Count : i; var part = blurry ? tiling.BlurTile(local) : tiling.Tile(local);
            tiles.Add(new Tile { Picture = index, Index = local, Blurry = blurry, Kind = PNLookTileSlots.KindOf(part.Width, part.Height) });
            Change(tiles.Count - 1);
        }
        return index;
    }
    public PNLookTiling Tiling(int picture) => pictures[picture].Tiling;
    public int SharpNumber(int picture, int index) => Number(picture, index, pictures[picture].Tiling.Count, 0);
    public int BlurNumber(int picture, int index) => Number(picture, index, pictures[picture].Tiling.BlurCount, pictures[picture].Tiling.Count);
    private int Number(int picture, int index, int count, int offset) => index >= 0 && index < count ? pictures[picture].First + offset + index : throw new ArgumentOutOfRangeException(nameof(index));
    // The blurry tile a sharp one lies in (a blurry one: itself).
    public int BlurOf(int number)
    {
        var tile = tiles[number]; if (tile.Blurry) return number;
        var picture = pictures[tile.Picture]; return picture.First + picture.Tiling.Count + picture.Tiling.BlurOf(tile.Index, out _, out _);
    }

    // Tells which sharp tiles of a picture have nothing to show (PNLookTiling.EmptyTiles, known once its file was read): they take no room from now on.
    public void MarkEmpty(int picture, bool[] empty)
    {
        var p = pictures[picture]; if (empty == null || empty.Length != p.Tiling.Count) throw new ArgumentException("one entry per sharp tile.", nameof(empty));
        var blurs = new bool[p.Tiling.BlurCount]; for (int i = 0; i < blurs.Length; i++) blurs[i] = true;
        for (int i = 0; i < empty.Length; i++) { if (!empty[i]) blurs[p.Tiling.BlurOf(i, out _, out _)] = false; Mark(p.First + i, empty[i]); }
        for (int i = 0; i < blurs.Length; i++) Mark(p.First + p.Tiling.Count + i, blurs[i]);
    }
    private void Mark(int number, bool empty)
    {
        var tile = tiles[number]; if (tile.Empty == empty) return;
        if (empty) { if (tile.Taken && tile.Slot == PNLookTileSlots.None) missing.Remove(number); if (tile.Slot != PNLookTileSlots.None) Drop(number); tile.Taken = false; }
        tile.Empty = empty; Change(number);
    }

    // ---- a look round ----
    public void Begin() { round++; needed.Clear(); }

    public void Need(int number, float order) => Need(number, order, order);
    // `urge`: its turn to be baked, when that is another than its claim to a room.
    public void Need(int number, float order, float urge)
    {
        var tile = tiles[number]; if (tile.Empty) return;
        if (tile.NeededRound == round) { if (order < tile.Order) tile.Order = order; if (urge < tile.Urge) tile.Urge = urge; return; }
        tile.NeededRound = round; tile.Order = order; tile.Urge = urge; needed.Add(number);
    }

    // Decides what is kept or loaded of what was needed since Begin. True when pages were added: the owner enlarges its texture before it draws anything.
    public bool Plan()
    {
        foreach (var tile in tiles) tile.Taken = false;
        missing.Clear(); Array.Clear(counts, 0, counts.Length); RefusedSharp = RefusedBlurry = 0;
        needed.Sort(ByOrder);
        int cells = 0, most = MaxPages * slots.CellsPerPage; bool full = false;
        foreach (var number in needed)
        {
            var tile = tiles[number];
            bool cell = counts[tile.Kind] % PNLookTileSlots.PerCell(tile.Kind) == 0;   // the first of a cell
            if (!tile.Blurry && full || cell && cells == most) { if (tile.Blurry) RefusedBlurry++; else { RefusedSharp++; full = true; } continue; }
            counts[tile.Kind]++; if (cell) cells++;
            tile.Taken = true; if (tile.Slot == PNLookTileSlots.None) missing.Add(number);
        }
        missing.Sort(ByUrge);
        int pages = (cells + slots.CellsPerPage - 1) / slots.CellsPerPage; if (pages <= Pages) return false;
        slots.Grow(Math.Min(MaxPages, Math.Max(pages, Pages * 2)));
        return true;
    }
    private int ByOrder(int a, int b) { int c = tiles[a].Order.CompareTo(tiles[b].Order); return c != 0 ? c : a.CompareTo(b); }
    private int ByUrge(int a, int b) { int c = tiles[a].Urge.CompareTo(tiles[b].Urge); return c != 0 ? c : a.CompareTo(b); }

    // Pages for every tile of every picture added so far, within the most allowed: for giving out the memory once, under the loading cover. True when pages were added.
    public bool Reserve()
    {
        var all = new int[PNLookTileSlots.Kinds]; int cells = 0;
        foreach (var tile in tiles) if (!tile.Empty) all[tile.Kind]++;
        for (int kind = 0; kind < all.Length; kind++) cells += PNLookTileSlots.CellsFor(kind, all[kind]);
        int pages = Math.Min(MaxPages, (cells + slots.CellsPerPage - 1) / slots.CellsPerPage); if (pages <= Pages) return false;
        slots.Grow(pages); return true;
    }

    // Pages for so many cells, within the most allowed. True when pages were added.
    public bool Reserve(int cells)
    {
        int pages = Math.Min(MaxPages, (cells + slots.CellsPerPage - 1) / slots.CellsPerPage); if (pages <= Pages) return false;
        slots.Grow(pages); return true;
    }
    // How many cells the tiles of these pictures fill when all are there: their blurry copies, and the sharp ones when asked.
    public int CellsOf(IEnumerable<int> which, bool sharp, bool blurry)
    {
        var all = new int[PNLookTileSlots.Kinds]; int cells = 0;
        foreach (int index in which)
        {
            var picture = pictures[index]; int first = picture.First + (sharp ? 0 : picture.Tiling.Count), last = picture.First + picture.Tiling.Count + (blurry ? picture.Tiling.BlurCount : 0);
            for (int i = first; i < last; i++) if (!tiles[i].Empty) all[tiles[i].Kind]++;
        }
        for (int kind = 0; kind < all.Length; kind++) cells += PNLookTileSlots.CellsFor(kind, all[kind]);
        return cells;
    }
    // The next tile to bake; its row already points at the slot, so it is drawn before the frame ends. `ready`: whether a picture's file is at hand (null = all are); the others keep their turn.
    public bool Next(Func<int, bool> ready, out PNLookTileJob job)
    {
        for (int i = 0; i < missing.Count; i++)
        {
            int number = missing[i]; var tile = tiles[number];
            if (ready != null && !ready(tile.Picture)) continue;
            job = Hand(i); return true;
        }
        job = default; return false;
    }
    // The same for one tile, whatever its turn. False when it does not wait.
    public bool Give(int number, out PNLookTileJob job)
    {
        int i = IsWaiting(number) ? missing.IndexOf(number) : -1; if (i < 0) { job = default; return false; }
        job = Hand(i); return true;
    }
    private PNLookTileJob Hand(int i)
    {
        int number = missing[i]; var tile = tiles[number]; missing.RemoveAt(i);
        int slot = slots.Take(tile.Kind, number);
        if (slot == PNLookTileSlots.None) { MakeRoom(tile.Kind); slot = slots.Take(tile.Kind, number); }
        if (slot == PNLookTileSlots.None) throw new InvalidOperationException("no room for a tile that was counted in.");
        tile.Slot = slot; Kept++; Change(number);
        return new PNLookTileJob(number, tile.Picture, tile.Blurry, tile.Index, slots.Slot(slot));
    }

    // ---- room ----
    private void MakeRoom(int kind)
    {
        if (FreeUnneeded(kind, false) || FreeUnneeded(kind, true)) return;
        Repack(kind);
    }

    // Throws out one tile of this kind, or every tile of a cell of another kind, whichever was not needed for longer. `blurry`: blurry tiles may go too.
    private bool FreeUnneeded(int kind, bool blurry)
    {
        int tileAt = PNLookTileSlots.None, tileRound = int.MaxValue, cellAt = PNLookTileSlots.None, cellRound = int.MaxValue;
        for (int c = 0; c < slots.CellCount; c++)
        {
            int its = slots.KindOfCell(c); if (its == PNLookTileSlots.None) continue;
            int newest = -1; bool whole = true;
            foreach (var number in slots.TilesOf(c))
            {
                if (number == PNLookTileSlots.None) continue;
                var tile = tiles[number];
                if (tile.Taken || tile.Blurry && !blurry) { whole = false; continue; }
                if (its == kind && tile.NeededRound < tileRound) { tileRound = tile.NeededRound; tileAt = number; }
                newest = Math.Max(newest, tile.NeededRound);
            }
            if (whole && its != kind && newest < cellRound) { cellRound = newest; cellAt = c; }
        }
        if (tileAt == PNLookTileSlots.None && cellAt == PNLookTileSlots.None) return false;
        if (cellAt == PNLookTileSlots.None || tileAt != PNLookTileSlots.None && tileRound <= cellRound) { Evict(tileAt); return true; }
        EmptyCell(cellAt);
        return true;
    }

    // Every cell holds something that is taken. Plan counted that all of it fits (`counts`), so another kind lies in more cells than its count needs: the cell of such a kind with the fewest taken
    // tiles is emptied, and they are moved into the others (`Copy`; else baked again there). That kind never needs a cell back this round, so this ends. A blurry tile weighs more, one on the screen (order 0) far more: while it is away its sharp ones may show nothing.
    private void Repack(int kind)
    {
        var cellsOf = new int[PNLookTileSlots.Kinds];
        for (int c = 0; c < slots.CellCount; c++) if (slots.KindOfCell(c) != PNLookTileSlots.None) cellsOf[slots.KindOfCell(c)]++;
        int best = PNLookTileSlots.None, cost = int.MaxValue;
        for (int c = 0; c < slots.CellCount; c++)
        {
            int its = slots.KindOfCell(c); if (its == PNLookTileSlots.None || its == kind || cellsOf[its] <= PNLookTileSlots.CellsFor(its, counts[its])) continue;
            int price = 0; foreach (var number in slots.TilesOf(c)) if (number != PNLookTileSlots.None && tiles[number].Taken) price += !tiles[number].Blurry ? 1 : tiles[number].Order <= 0 ? 64 : 4;
            if (price < cost) { cost = price; best = c; }
        }
        if (best == PNLookTileSlots.None) return;
        int of = slots.KindOfCell(best); moving.Clear();
        foreach (var number in slots.TilesOf(best)) if (number != PNLookTileSlots.None && tiles[number].Taken) moving.Add((number, slots.Slot(tiles[number].Slot)));
        EmptyCell(best);
        foreach (var (number, from) in moving) { Repacked++; if (Copy == null || !Move(number, of, from)) missing.Add(number); else Evicted--; }
        missing.Sort(ByUrge);
    }
    private readonly List<(int Number, PNLookSlot From)> moving = new List<(int, PNLookSlot)>();
    // Into another cell of its kind, in place of one that is not needed when all are full.
    private bool Move(int number, int kind, PNLookSlot from)
    {
        if (!slots.HasRoom(kind))
        {
            int oldest = PNLookTileSlots.None;
            for (int c = 0; c < slots.CellCount; c++) if (slots.KindOfCell(c) == kind) foreach (var other in slots.TilesOf(c))
                if (other != PNLookTileSlots.None && !tiles[other].Taken && (oldest == PNLookTileSlots.None || tiles[other].NeededRound < tiles[oldest].NeededRound)) oldest = other;
            if (oldest == PNLookTileSlots.None) return false;
            Evict(oldest);
        }
        int slot = slots.Take(kind, number); if (!Copy(from, slots.Slot(slot))) { slots.Free(slot); return false; }
        tiles[number].Slot = slot; Kept++; Change(number); return true;
    }

    private readonly List<int> thrown = new List<int>();
    private List<int> EmptyCell(int cell)
    {
        thrown.Clear(); foreach (var number in slots.TilesOf(cell)) if (number != PNLookTileSlots.None) thrown.Add(number);
        foreach (var number in thrown) Evict(number);
        return thrown;
    }
    private void Evict(int number) { Drop(number); Evicted++; }
    private void Drop(int number) { var tile = tiles[number]; slots.Free(tile.Slot); tile.Slot = PNLookTileSlots.None; Kept--; Change(number); }

    // The card lost the pages (or everything must be baked anew): nothing is kept any more and what was taken waits again. The pages stay as many.
    public void Clear()
    {
        slots.Clear(); Kept = 0; missing.Clear();
        for (int number = 0; number < tiles.Count; number++)
        {
            var tile = tiles[number]; if (tile.Slot != PNLookTileSlots.None) { tile.Slot = PNLookTileSlots.None; Change(number); }
            if (tile.Taken) missing.Add(number);
        }
        missing.Sort(ByUrge);
    }

    // ---- the table ----
    public bool IsKept(int number) => tiles[number].Slot != PNLookTileSlots.None;
    public bool IsTaken(int number) => tiles[number].Taken;
    // Known to have nothing to show (MarkEmpty): a mesh may leave it out.
    public bool IsEmpty(int number) => tiles[number].Empty;

    public PNLookTileRow Row(int number)
    {
        var tile = tiles[number]; if (tile.Empty) return new PNLookTileRow(0, 0, 0, PNLookTileRow.Empty);
        if (tile.Slot != PNLookTileSlots.None) return RowIn(tile.Slot, 0, 0, 1);
        if (tile.Blurry) return new PNLookTileRow(0, 0, 0, PNLookTileRow.Missing);
        var picture = pictures[tile.Picture]; var blur = tiles[picture.First + picture.Tiling.Count + picture.Tiling.BlurOf(tile.Index, out int x, out int y)];
        return blur.Slot != PNLookTileSlots.None ? RowIn(blur.Slot, x, y, picture.Tiling.BlurDivisor) : new PNLookTileRow(0, 0, 0, PNLookTileRow.Missing);
    }
    private PNLookTileRow RowIn(int slot, int x, int y, int divisor)
    {
        var at = slots.Slot(slot); float page = PageSize;
        return new PNLookTileRow((at.X + PNLookTiling.Gutter + x) / page, (at.Y + PNLookTiling.Gutter + y) / page, 1f / (page * divisor), at.Page);
    }

    // The tiles whose row changed since the last call (each once, in no order); the owner writes them into the table.
    public void TakeChanged(List<int> into)
    {
        into.AddRange(changed); foreach (var number in changed) tiles[number].Changed = false;
        changed.Clear();
    }
    private void Change(int number)
    {
        var tile = tiles[number]; if (!tile.Changed) { tile.Changed = true; changed.Add(number); }
        if (!tile.Blurry) return;
        // the sharp tiles that lie in it may be drawn from it
        var picture = pictures[tile.Picture]; var tiling = picture.Tiling; int d = tiling.BlurDivisor, column = tile.Index % tiling.BlurColumns * d, row = tile.Index / tiling.BlurColumns * d;
        for (int y = row; y < Math.Min(row + d, tiling.Rows); y++) for (int x = column; x < Math.Min(column + d, tiling.Columns); x++)
        {
            int of = picture.First + y * tiling.Columns + x; var sharp = tiles[of];
            if (sharp.Slot == PNLookTileSlots.None && !sharp.Empty && !sharp.Changed) { sharp.Changed = true; changed.Add(of); }
        }
    }
}
