using System;

// EN: How one placeable picture is cut into tiles (Docs/PlaceablePagesPlan.md 4.1 and 4.5, PP1). Pure numbers, no Unity: the smoke suite checks them, PP2 bakes and draws by them.
//     A picture is baked at LowestDensity..HighestDensity pixels per metre whatever size its file has: a thinner one is doubled until it is there (only with ink, whose strokes need the room; a
//     picture without ink stays as thin as it is), a sharper one is halved. So a thing of one metre never takes more than four tiles, and memory follows what things measure in the world, not how
//     large someone drew them. The Low ground sharpness halves both limits.
//     The baked picture (with its ink border) is cut into tiles of at most Content pixels a side, the last column and row being what is left. A tile's slot in the page also holds Gutter pixels of
//     its neighbours on every side, so filtering at its edge meets the right colours down to the smallest of Levels mip levels.
//     The blurry copy is the same picture BlurDivisor times smaller, cut the same way: one blurry tile covers exactly BlurDivisor x BlurDivisor sharp ones, so a sharp tile that is not loaded can
//     be drawn from a part of a blurry one without touching the mesh.
//     Rows count from the bottom, like texture rows.
// VI: Cách cắt một ảnh vật đặt thành mảnh: mật độ nướng luôn trong khoảng cho phép, mảnh tối đa 320 điểm, một mảnh mờ phủ trọn nhiều mảnh nét. Toán thuần, kiểm bằng smoke.
public readonly struct PNLookTile
{
    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public PNLookTile(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }
    public override string ToString() => X + "," + Y + " " + Width + "x" + Height;
}

public sealed class PNLookTiling
{
    public const int Content = 320, Gutter = 8, Levels = 4;
    public const int Reach = 16;                                     // how much further than its slot a tile is baked, so an ink mark that starts outside it is drawn the same in both neighbours
    public const int InkBorder = 8;                                  // baked pixels around an inked picture for the marks that leave the silhouette
    public const double LowestDensity = 192, HighestDensity = 384;   // pixels per metre (half of both at the Low ground sharpness)
    public const double LowestBlurDensity = 24;
    public const int MaxBlurDivisor = 8;
    public const int MaxSide = (int)(PNLookLimits.MaxSize * HighestDensity);   // no side of a baked picture is longer (only a picture far out of its look's proportions would be)

    public int SourceWidth { get; }
    public int SourceHeight { get; }
    // Times the source is doubled (above 0) or halved (below 0) before it is baked.
    public int Doublings { get; }
    public int Border { get; }
    public double Density { get; }
    // The baked picture with its border, in baked pixels.
    public int Width { get; }
    public int Height { get; }
    public int Columns { get; }
    public int Rows { get; }
    public int Count => Columns * Rows;
    public int BlurDivisor { get; }
    public int BlurWidth { get; }
    public int BlurHeight { get; }
    public int BlurColumns { get; }
    public int BlurRows { get; }
    public int BlurCount => BlurColumns * BlurRows;

    // `width`: how wide the look draws the picture, in metres.
    public PNLookTiling(int sourceWidth, int sourceHeight, double width, bool inked, bool low)
    {
        if (sourceWidth < 1 || sourceHeight < 1) throw new ArgumentOutOfRangeException(nameof(sourceWidth), "a picture is at least one pixel a side.");
        if (!(width > 0) || double.IsInfinity(width)) throw new ArgumentOutOfRangeException(nameof(width), "a picture is drawn wider than 0 metres.");
        SourceWidth = sourceWidth; SourceHeight = sourceHeight; Border = inked ? InkBorder : 0;
        double lowest = low ? LowestDensity / 2 : LowestDensity, highest = low ? HighestDensity / 2 : HighestDensity, density = sourceWidth / width;
        long most = low ? MaxSide / 2 : MaxSide, longest = Math.Max(sourceWidth, sourceHeight); int doublings = 0;
        if (inked) while (density < lowest && longest * 2 <= most) { density *= 2; longest *= 2; doublings++; }
        while (longest > 1 && (density > highest || longest > most)) { density /= 2; longest /= 2; doublings--; }
        Doublings = doublings; Density = density;
        Width = Baked(sourceWidth) + 2 * Border; Height = Baked(sourceHeight) + 2 * Border;
        Columns = Parts(Width, Content); Rows = Parts(Height, Content);
        int divisor = MaxBlurDivisor; while (divisor > 1 && density / divisor < LowestBlurDensity) divisor /= 2;
        BlurDivisor = divisor; BlurWidth = Parts(Width, divisor); BlurHeight = Parts(Height, divisor);
        BlurColumns = Parts(BlurWidth, Content); BlurRows = Parts(BlurHeight, Content);
    }

    private int Baked(int pixels) => Doublings >= 0 ? pixels << Doublings : Math.Max(1, pixels >> -Doublings);
    private static int Parts(int whole, int part) => (whole + part - 1) / part;

    // The part of the baked picture a sharp tile shows, in baked pixels from the bottom left of the border.
    public PNLookTile Tile(int index) => Cut(index, Columns, Count, Width, Height);
    // The part of the blurry copy a blurry tile shows, in blurry pixels.
    public PNLookTile BlurTile(int index) => Cut(index, BlurColumns, BlurCount, BlurWidth, BlurHeight);
    private static PNLookTile Cut(int index, int columns, int count, int width, int height)
    {
        if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
        int x = index % columns * Content, y = index / columns * Content;
        return new PNLookTile(x, y, Math.Min(Content, width - x), Math.Min(Content, height - y));
    }

    // The blurry tile a sharp one lies in, and where inside it (blurry pixels; whole numbers, because Content divides by every BlurDivisor).
    public int BlurOf(int index, out int x, out int y)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        int column = index % Columns, row = index / Columns, step = Content / BlurDivisor;
        x = column % BlurDivisor * step; y = row % BlurDivisor * step;
        return row / BlurDivisor * BlurColumns + column / BlurDivisor;
    }

    // The part of the SOURCE a sharp tile is baked from: its slot, the reach around it and one pixel for the filter. Never empty, because the reach is wider than the border.
    public PNLookTile SourcePart(int index)
    {
        var tile = Tile(index); int around = Gutter + Reach;
        Along(tile.X - around - Border, tile.X + tile.Width + around - Border, SourceWidth, out int x, out int width);
        Along(tile.Y - around - Border, tile.Y + tile.Height + around - Border, SourceHeight, out int y, out int height);
        return new PNLookTile(x, y, width, height);
    }
    private void Along(int from, int to, int size, out int start, out int length)
    {
        double scale = Doublings >= 0 ? 1.0 / (1 << Doublings) : 1 << -Doublings;
        start = Math.Min(size - 1, Math.Max(0, (int)Math.Floor(from * scale) - 1));
        int end = Math.Min(size, Math.Max(start + 1, (int)Math.Ceiling(to * scale) + 1));
        length = end - start;
    }

    // Which sharp tiles have nothing to show: no pixel they are baked from is visible. `rgba`: the source, four bytes a pixel, bottom row first (how Unity keeps an RGBA32 texture).
    public bool[] EmptyTiles(byte[] rgba)
    {
        if (rgba == null) throw new ArgumentNullException(nameof(rgba));
        if (rgba.LongLength < (long)SourceWidth * SourceHeight * 4) throw new ArgumentException("the pixels are fewer than the picture has.", nameof(rgba));
        var empty = new bool[Count];
        for (int i = 0; i < empty.Length; i++) empty[i] = !Visible(rgba, SourcePart(i));
        return empty;
    }
    private bool Visible(byte[] rgba, PNLookTile part)
    {
        for (int y = part.Y; y < part.Y + part.Height; y++)
        {
            long at = ((long)y * SourceWidth + part.X) * 4 + 3;
            for (int x = 0; x < part.Width; x++, at += 4) if (rgba[at] != 0) return true;
        }
        return false;
    }
}
