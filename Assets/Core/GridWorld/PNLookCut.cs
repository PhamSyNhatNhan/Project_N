using System;
using System.IO;
using System.IO.Compression;

// EN: A large source picture cut beforehand into blocks that can be read one by one (Docs/PlaceablePagesPlan.md 4.8, PP3): a tile of a 16 m building needs a few of them, not 64 MB of pixels. Pure C#.
//     The file holds the picture and its halved copies (level 1 is half as large, and so on; colours are averaged by alpha in linear light, as PNInkBake.Halved does), each cut into blocks of Block
//     pixels from the top left, each block compressed alone. It is the art as it was drawn, never the inked picture: another ink or sharpness does not make it old. Nothing is lost, clear pixels keep
//     their hidden colour. A coarse map says where anything can be seen at all.
//     Write works from a PNPng row by row, so cutting never holds more than a band of blocks in memory.
// VI: Ảnh gốc to cắt sẵn thành khối 128 px, nén riêng từng khối, kèm các bản thu nhỏ. Đọc một mảnh chỉ phải mở vài khối. Chỉ chứa ảnh gốc, không chứa ảnh đã nướng mực.
public sealed class PNLookCut : IDisposable
{
    public const int Block = 128, Cell = 16, Version = 1, MaxLevels = 15;
    private const int Magic = 0x434C4E50, HeadBytes = 28;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Levels { get; private set; }
    private readonly Stream file; private readonly object gate = new object();
    private int[] offsets, lengths, firstOf; private byte[] seen; private bool disposed;

    public static int WidthAt(int width, int level) => Math.Max(1, width >> level);
    private static int Blocks(int side) => (side + Block - 1) / Block;
    private static int LevelsOf(int width, int height) { int n = 1; while (n < MaxLevels && (width >> n - 1 > 1 || height >> n - 1 > 1)) n++; return n; }

    // ---- reading ----
    public PNLookCut(string path) : this(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 12)) { }
    // Takes the stream over: it is closed with this.
    public PNLookCut(Stream stream)
    {
        file = stream ?? throw new ArgumentNullException(nameof(stream));
        try
        {
            using (var reader = new BinaryReader(file, System.Text.Encoding.ASCII, true))
            {
                file.Position = 0; if (file.Length < HeadBytes || reader.ReadInt32() != Magic || reader.ReadInt32() != Version) throw new InvalidDataException("not a cut picture of this version");
                long length = reader.ReadInt64(); Width = reader.ReadInt32(); Height = reader.ReadInt32(); Levels = reader.ReadInt32();
                if (length != file.Length || Width < 1 || Height < 1 || Width > PNPng.MaxSide || Height > PNPng.MaxSide || Levels != LevelsOf(Width, Height)) throw new InvalidDataException("a damaged cut picture");
                Lay(); for (int i = 0; i < offsets.Length; i++) { offsets[i] = reader.ReadInt32(); lengths[i] = reader.ReadInt32(); if (lengths[i] < 0 || offsets[i] < 0 || (long)offsets[i] + lengths[i] > length) throw new InvalidDataException("a damaged cut picture"); }
                seen = reader.ReadBytes(seen.Length);
            }
        }
        catch (EndOfStreamException) { file.Dispose(); throw new InvalidDataException("a damaged cut picture"); }
        catch { file.Dispose(); throw; }
    }
    private PNLookCut(int width, int height) { Width = width; Height = height; Levels = LevelsOf(width, height); Lay(); }
    private void Lay()
    {
        firstOf = new int[Levels + 1]; for (int i = 0; i < Levels; i++) firstOf[i + 1] = firstOf[i] + Blocks(WidthAt(Width, i)) * Blocks(WidthAt(Height, i));
        offsets = new int[firstOf[Levels]]; lengths = new int[firstOf[Levels]]; seen = new byte[(Cells(Width) * Cells(Height) + 7) / 8];
    }
    private static int Cells(int side) => (side + Cell - 1) / Cell;

    // What one thread reads with, kept between calls.
    [ThreadStatic] private static byte[] block, squeezed;

    // Safe from several threads at once. The pixels of a rectangle of one level, rows from the BOTTOM as Unity counts them, tight in `into`. It may reach outside the picture: those are 0.
    public void Read(int level, int x, int y, int width, int height, byte[] into)
    {
        if (level < 0 || level >= Levels) throw new ArgumentOutOfRangeException(nameof(level));
        if (into == null || into.Length < width * height * 4) throw new ArgumentException("the buffer is smaller than the rectangle.", nameof(into));
        Array.Clear(into, 0, width * height * 4);
        int w = WidthAt(Width, level), h = WidthAt(Height, level), left = Math.Max(0, x), right = Math.Min(w, x + width), top = Math.Max(0, h - y - height), bottom = Math.Min(h, h - y), columns = Blocks(w); if (left >= right || top >= bottom) return;
        var pixels = block ?? (block = new byte[Block * Block * 4]);
        for (int by = top / Block; by * Block < bottom; by++) for (int bx = left / Block; bx * Block < right; bx++)
        {
            int of = firstOf[level] + by * columns + bx, length = lengths[of]; if (length == 0) continue;
            int bw = Math.Min(Block, w - bx * Block), bh = Math.Min(Block, h - by * Block);
            if (squeezed == null || squeezed.Length < length) squeezed = new byte[Math.Max(length, 1 << 16)];
            var packed = squeezed;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(PNLookCut));
                file.Position = offsets[of]; for (int at = 0; at < length;) { int n = file.Read(packed, at, length - at); if (n <= 0) throw new InvalidDataException("a damaged cut picture"); at += n; }
            }
            using (var inflate = new DeflateStream(new MemoryStream(packed, 0, length), CompressionMode.Decompress))
            {
                int want = bw * bh * 4; for (int at = 0; at < want;) { int n = inflate.Read(pixels, at, want - at); if (n <= 0) throw new InvalidDataException("a damaged cut picture"); at += n; }
            }
            int x0 = Math.Max(left, bx * Block), x1 = Math.Min(right, bx * Block + bw), y0 = Math.Max(top, by * Block), y1 = Math.Min(bottom, by * Block + bh);
            for (int row = y0; row < y1; row++) Buffer.BlockCopy(pixels, ((row - by * Block) * bw + x0 - bx * Block) * 4, into, ((h - 1 - row - y) * width + x0 - x) * 4, (x1 - x0) * 4);
        }
    }

    // Whether anything of a rectangle of the picture (level 0, rows from the bottom) can be seen, to Cell pixels: never false where something is.
    public bool Visible(int x, int y, int width, int height)
    {
        int left = Math.Max(0, x) / Cell, right = (Math.Min(Width, x + width) - 1) / Cell, top = Math.Max(0, Height - y - height) / Cell, bottom = (Math.Min(Height, Height - y) - 1) / Cell, columns = Cells(Width);
        for (int cy = top; cy <= bottom; cy++) for (int cx = left; cx <= right; cx++) { int i = cy * columns + cx; if ((seen[i >> 3] & 1 << (i & 7)) != 0) return true; }
        return false;
    }

    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; file?.Dispose(); } }

    // ---- cutting ----
    private sealed class Level { public int Width, Height, Row, Paired; public byte[] Band, Half; public bool Waits; }

    // Cuts a picture into `to` (it must allow seeking). `stop`: asked now and then; true gives up with an OperationCanceledException.
    public static void Write(PNPng png, Stream to, Func<bool> stop = null)
    {
        var cut = new PNLookCut(png.Width, png.Height); var levels = new Level[cut.Levels];
        for (int i = 0; i < levels.Length; i++) { int w = WidthAt(png.Width, i), h = WidthAt(png.Height, i); levels[i] = new Level { Width = w, Height = h, Band = new byte[Math.Min(Block, h) * w * 4], Half = new byte[w * 4] }; }
        long begin = HeadBytes + cut.offsets.Length * 8L + cut.seen.Length; to.SetLength(0); to.Position = begin;
        var pixels = new byte[Block * Block * 4]; var packed = new MemoryStream(1 << 16); var line = new byte[png.Width * 4]; int cells = Cells(png.Width);
        for (int y = 0; y < png.Height; y++)
        {
            if ((y & 63) == 0 && stop != null && stop()) throw new OperationCanceledException();
            png.ReadRow(line, 0); for (int x = 0; x < png.Width; x++) if (line[x * 4 + 3] != 0) { int i = y / Cell * cells + x / Cell; cut.seen[i >> 3] |= (byte)(1 << (i & 7)); }
            Take(0, line);
        }
        using (var writer = new BinaryWriter(to, System.Text.Encoding.ASCII, true))
        {
            long length = to.Position; to.Position = 0; writer.Write(Magic); writer.Write(Version); writer.Write(length); writer.Write(cut.Width); writer.Write(cut.Height); writer.Write(cut.Levels);
            for (int i = 0; i < cut.offsets.Length; i++) { writer.Write(cut.offsets[i]); writer.Write(cut.lengths[i]); }
            writer.Write(cut.seen);
        }

        // A row of a level arrives: it goes into the band, and with its partner into the next level. An odd height leaves the TOP row out, so the pairs lie as they do when rows count from the bottom.
        void Take(int index, byte[] row)
        {
            var l = levels[index]; int inBand = l.Row % Block; Buffer.BlockCopy(row, 0, l.Band, inBand * l.Width * 4, l.Width * 4); l.Row++;
            if (inBand == Block - 1 || l.Row == l.Height) Flush(index, (l.Row - 1) / Block, inBand + 1);
            if (index + 1 == levels.Length) return;
            if (l.Height == 1) { Halve(row, row, l.Width, levels[index + 1].Width, l.Half); Take(index + 1, l.Half); return; }
            if (l.Row == 1 && (l.Height & 1) == 1) return;
            if (!l.Waits) { Buffer.BlockCopy(row, 0, l.Half, 0, l.Width * 4); l.Waits = true; return; }
            l.Waits = false; Halve(l.Half, row, l.Width, levels[index + 1].Width, l.Half); Take(index + 1, l.Half);
        }
        void Flush(int index, int blockRow, int rows)
        {
            var l = levels[index]; int columns = Blocks(l.Width);
            for (int column = 0; column < columns; column++)
            {
                int w = Math.Min(Block, l.Width - column * Block), of = cut.firstOf[index] + blockRow * columns + column; bool anything = false;
                for (int row = 0; row < rows; row++) Buffer.BlockCopy(l.Band, (row * l.Width + column * Block) * 4, pixels, row * w * 4, w * 4);
                for (int i = 0; i < w * rows * 4 && !anything; i++) anything = pixels[i] != 0;
                if (!anything) continue;
                packed.SetLength(0); using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, true)) deflate.Write(pixels, 0, w * rows * 4);
                if (to.Position + packed.Length > int.MaxValue) throw new InvalidDataException("the picture is too large to be cut");
                cut.offsets[of] = (int)to.Position; cut.lengths[of] = (int)packed.Length; to.Write(packed.GetBuffer(), 0, (int)packed.Length);
            }
        }
    }

    private static readonly float[] linear = Linear(); private static readonly byte[] back = Back();
    private static float[] Linear() { var t = new float[256]; for (int i = 0; i < 256; i++) { double c = i / 255.0; t[i] = (float)(c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4)); } return t; }
    private static byte[] Back() { var t = new byte[8193]; for (int i = 0; i < t.Length; i++) { double c = i / 8192.0; t[i] = (byte)Math.Round(255 * (c <= .0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - .055)); } return t; }
    // `into` may be one of the rows: pixel x is written after the pixels it is made of were read.
    private static void Halve(byte[] a, byte[] b, int width, int half, byte[] into)
    {
        for (int x = 0; x < half; x++)
        {
            int p = Math.Min(x * 2, width - 1) * 4, q = Math.Min(x * 2 + 1, width - 1) * 4, a0 = a[p + 3], a1 = a[q + 3], a2 = b[p + 3], a3 = b[q + 3], sum = a0 + a1 + a2 + a3; byte r, g, u;
            if (sum == 0) { r = Mean(0); g = Mean(1); u = Mean(2); } else { r = Weigh(0); g = Weigh(1); u = Weigh(2); }
            into[x * 4] = r; into[x * 4 + 1] = g; into[x * 4 + 2] = u; into[x * 4 + 3] = (byte)((sum + 2) / 4);
            byte Mean(int k) => (byte)((a[p + k] + a[q + k] + b[p + k] + b[q + k] + 2) / 4);
            byte Weigh(int k) => back[(int)((linear[a[p + k]] * a0 + linear[a[q + k]] * a1 + linear[b[p + k]] * a2 + linear[b[q + k]] * a3) / sum * 8192 + .5f)];
        }
    }
}
