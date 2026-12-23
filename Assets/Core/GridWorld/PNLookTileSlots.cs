using System;
using System.Collections.Generic;

// EN: The rooms tiles are kept in (Docs/PlaceablePagesPlan.md 4.2, PP1): a stack of square pages, each a grid of CELLS of CellSize pixels. A cell in use holds slots of ONE kind, a kind being a width and a
//     height out of Sizes, so a cell gives one 336 x 336 slot, or three of 336 x 112, or sixteen of 80 x 80. An empty cell takes any kind again. Nothing is ever packed or shifted: a slot that is
//     given back is a slot of the same size to give out.
//     Why cells and not whole pages per size, and why oblong slots: a phone's page has only nine cells, so a page per size stood mostly empty, and the last column of a picture is a narrow strip as
//     tall as a whole tile. Measured on made-up sets of 40 to 400 things, a phone needs about a quarter less memory this way (plan 13).
//     Every size divides by 8 = 2^(levels - 1), so a slot begins and ends on whole texels in every mip level. The class only counts; who may be thrown out is PNLookTileCache's business.
// VI: Chỗ chứa mảnh: chồng tấm chia thành ô lớn 336, mỗi ô lớn chia đều cho một cỡ mảnh (ngang và dọc riêng), hết mảnh thì đổi được sang cỡ khác. Chỉ đếm chỗ, không quyết định bỏ mảnh nào.
public readonly struct PNLookSlot
{
    public int Page { get; }
    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public PNLookSlot(int page, int x, int y, int width, int height) { Page = page; X = x; Y = y; Width = width; Height = height; }
    public override string ToString() => "page " + Page + " " + X + "," + Y + " " + Width + "x" + Height;
}

public sealed class PNLookTileSlots
{
    public const int CellSize = PNLookTiling.Content + 2 * PNLookTiling.Gutter;   // 336
    public const int None = -1;
    private static readonly int[] sizes = { CellSize, CellSize / 2, CellSize / 3, 80 };
    public static IReadOnlyList<int> Sizes => sizes;
    public static int Kinds => sizes.Length * sizes.Length;
    public const int MostPerCell = (CellSize / 80) * (CellSize / 80);

    private sealed class Cell { public int Kind = None, Used; public int[] Tiles; }
    private readonly List<Cell> cells = new List<Cell>();
    private readonly int across;
    public int PageSize { get; }
    public int CellsPerPage => across * across;
    public int Pages { get; private set; }
    public int CellCount => cells.Count;
    public int UsedCells { get; private set; }

    public PNLookTileSlots(int pageSize)
    {
        if (pageSize < CellSize) throw new ArgumentOutOfRangeException(nameof(pageSize), "a page holds at least one cell of " + CellSize + " pixels.");
        PageSize = pageSize; across = pageSize / CellSize;
    }

    // The kind of slot a tile of this many shown pixels needs (its gutter is added here).
    public static int KindOf(int width, int height) => Size(width) * sizes.Length + Size(height);
    private static int Size(int pixels)
    {
        int needed = pixels + 2 * PNLookTiling.Gutter;
        if (pixels < 1 || needed > CellSize) throw new ArgumentOutOfRangeException(nameof(pixels), "a tile shows 1 to " + PNLookTiling.Content + " pixels a side.");
        int i = sizes.Length - 1; while (sizes[i] < needed) i--;
        return i;
    }
    public static int WidthOf(int kind) => sizes[kind / sizes.Length];
    public static int HeightOf(int kind) => sizes[kind % sizes.Length];
    public static int PerCell(int kind) => (CellSize / WidthOf(kind)) * (CellSize / HeightOf(kind));
    public static int CellsFor(int kind, int count) => (count + PerCell(kind) - 1) / PerCell(kind);

    // More pages at the end; what is kept stays where it is.
    public void Grow(int pages)
    {
        if (pages < Pages) throw new ArgumentOutOfRangeException(nameof(pages), "pages are only added.");
        while (cells.Count < pages * CellsPerPage) cells.Add(new Cell());
        Pages = pages;
    }

    // A slot for `tile`: in a cell of its kind that has room, else in an empty cell. None when there is neither.
    public int Take(int kind, int tile)
    {
        int empty = None, per = PerCell(kind);
        for (int c = 0; c < cells.Count; c++)
        {
            var cell = cells[c];
            if (cell.Kind == None) { if (empty == None) empty = c; continue; }
            if (cell.Kind == kind && cell.Used < per) return Put(c, tile);
        }
        if (empty == None) return None;
        cells[empty].Kind = kind; cells[empty].Tiles = new int[per]; Array.Fill(cells[empty].Tiles, None); UsedCells++;
        return Put(empty, tile);
    }
    private int Put(int c, int tile)
    {
        var cell = cells[c]; int i = Array.IndexOf(cell.Tiles, None);
        cell.Tiles[i] = tile; cell.Used++;
        return c * MostPerCell + i;
    }

    // Whether a cell of this kind has a free slot.
    public bool HasRoom(int kind)
    {
        foreach (var cell in cells) if (cell.Kind == kind && cell.Used < PerCell(kind)) return true;
        return false;
    }

    public void Free(int slot)
    {
        var cell = cells[slot / MostPerCell]; int i = slot % MostPerCell;
        if (cell.Kind == None || cell.Tiles[i] == None) throw new InvalidOperationException("slot " + slot + " is already free.");
        cell.Tiles[i] = None;
        if (--cell.Used == 0) { cell.Kind = None; cell.Tiles = null; UsedCells--; }
    }
    public void Clear()
    {
        foreach (var cell in cells) { cell.Kind = None; cell.Used = 0; cell.Tiles = null; }
        UsedCells = 0;
    }

    // Where a slot lies, in pixels of its page (with the gutter).
    public PNLookSlot Slot(int slot)
    {
        int c = slot / MostPerCell, i = slot % MostPerCell, local = c % CellsPerPage; var cell = cells[c];
        if (cell.Kind == None) throw new InvalidOperationException("slot " + slot + " is free.");
        int width = WidthOf(cell.Kind), height = HeightOf(cell.Kind), perRow = CellSize / width;
        return new PNLookSlot(c / CellsPerPage, local % across * CellSize + i % perRow * width, local / across * CellSize + i / perRow * height, width, height);
    }

    // For whoever decides what goes: the kind of a cell (None when empty) and the tiles in it (None where nothing is).
    public int KindOfCell(int cell) => cells[cell].Kind;
    public IReadOnlyList<int> TilesOf(int cell) => cells[cell].Tiles ?? Array.Empty<int>();
}
