using System;
using System.IO;
using System.IO.Compression;

// EN: Reads a PNG row by row without Unity, so a picture can be decoded on another thread (Docs/PlaceablePagesPlan.md 4.8, PP3; Unity's own decoder runs on the main thread and holds it up: 23 ms for
//     1024 pixels a side, 357 ms for 4096). Every colour kind and depth of the format is read into 8-bit RGBA (16 bits keep their upper half); an interlaced file is put together whole first. Colour
//     profiles and gamma are left alone, as Unity does. The checksums of the file are verified, so a damaged file is an error and never a wrong picture.
//     `Fingerprint` tells two files apart by the checksums a PNG carries, without reading the pictures themselves.
// VI: Đọc PNG từng hàng không cần Unity, để giải mã ở luồng phụ. Tệp hỏng thì báo lỗi, không bao giờ ra hình sai.
public sealed class PNPng : IDisposable
{
    public const int MaxSide = 16384;

    public int Width { get; private set; }
    public int Height { get; private set; }

    private readonly Stream file;
    private int depth, colour, channels, step, next; private bool interlaced;
    private byte[] palette, line, above, whole; private int clearR = -1, clearG, clearB;
    private Body body; private DeflateStream inflate;

    public PNPng(Stream stream)
    {
        file = stream ?? throw new ArgumentNullException(nameof(stream));
        try { Begin(); } catch { file.Dispose(); throw; }
    }
    public PNPng(string path) : this(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan)) { }

    // The next row, the TOP one first: Width * 4 bytes from `at`.
    public void ReadRow(byte[] rgba, int at)
    {
        if (next >= Height) throw new InvalidOperationException("the picture has no more rows.");
        if (interlaced)
        {
            if (whole == null) Weave();
            Buffer.BlockCopy(whole, next * Width * 4, rgba, at, Width * 4);
        }
        else { Line(Width); for (int x = 0; x < Width; x++) Pixel(x, rgba, at + x * 4); }
        if (++next == Height) body.Finish();
    }

    // The whole picture, the BOTTOM row first (how Unity keeps a texture).
    public void ReadAll(byte[] rgba)
    {
        if (rgba == null || rgba.LongLength < (long)Width * Height * 4) throw new ArgumentException("the buffer is smaller than the picture.", nameof(rgba));
        for (int y = Height - 1; y >= 0; y--) ReadRow(rgba, y * Width * 4);
    }

    // Two files with the same text hold the same picture: made of the size, the length and the checksum of every part of the file. The pixels are not read.
    public static string Fingerprint(string path)
    {
        ulong a = 14695981039346656037UL, b = 1099511628211UL; void Mix(uint v) { a = (a ^ v) * 1099511628211UL; b = (b ^ (v * 2654435769U)) * 14029467366897019727UL; b ^= b >> 29; }
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 256))
        {
            var head = new byte[8]; Full(stream, head, 8); Signature(head); Mix((uint)stream.Length);
            while (stream.Position < stream.Length)
            {
                Full(stream, head, 8); uint length = Number(head, 0), kind = Number(head, 4); Mix(length); Mix(kind);
                stream.Seek(length, SeekOrigin.Current); Full(stream, head, 4); Mix(Number(head, 0));
                if (kind == End) break;
            }
        }
        return a.ToString("x16") + b.ToString("x16");
    }

    // ---- the file ----
    private const uint Head = 0x49484452, Palette = 0x504C5445, Clear = 0x74524E53, Data = 0x49444154, End = 0x49454E44;
    private static void Signature(byte[] head) { if (Number(head, 0) != 0x89504E47 || Number(head, 4) != 0x0D0A1A0A) throw new InvalidDataException("not a PNG"); }
    private static uint Number(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);
    private static void Full(Stream s, byte[] into, int count)
    {
        for (int at = 0; at < count;) { int n = s.Read(into, at, count - at); if (n <= 0) throw new InvalidDataException("the file ends too early"); at += n; }
    }

    private void Begin()
    {
        var head = new byte[8]; Full(file, head, 8); Signature(head); bool first = true;
        while (true)
        {
            Full(file, head, 8); uint length = Number(head, 0), kind = Number(head, 4);
            if (first != (kind == Head)) throw new InvalidDataException("damaged: its first part is not the header");
            if (kind == End) throw new InvalidDataException("it holds no picture");
            if (kind == Data) { if (colour == 3 && palette == null) throw new InvalidDataException("damaged: it has no palette"); body = new Body(file, length); break; }
            if (length > 1 << 24 && (kind == Head || kind == Palette || kind == Clear)) throw new InvalidDataException("damaged: a part has a wrong length");
            if (kind != Head && kind != Palette && kind != Clear) { Skip(length + 4L); continue; }
            var part = new byte[length]; Full(file, part, part.Length); var check = new byte[4]; Full(file, check, 4);
            if (Number(check, 0) != ~Sum(Sum(0xFFFFFFFF, head, 4, 4), part, 0, part.Length)) throw new InvalidDataException("damaged: a checksum is wrong");
            if (kind == Head) { Header(part); first = false; } else if (kind == Palette) Colours(part); else Transparency(part);
        }
        int one = body.ReadByte(), two = body.ReadByte(); if (one < 0 || two < 0 || (one & 15) != 8 || (one * 256 + two) % 31 != 0 || (two & 32) != 0) throw new InvalidDataException("damaged: its data does not begin as it should");
        inflate = new DeflateStream(body, CompressionMode.Decompress, true);
        step = Math.Max(1, channels * depth / 8); line = new byte[Bytes(Width)]; above = new byte[line.Length];
    }
    private void Skip(long count)
    {
        if (file.CanSeek) { file.Seek(count, SeekOrigin.Current); return; }
        var waste = new byte[4096]; while (count > 0) { int n = file.Read(waste, 0, (int)Math.Min(waste.Length, count)); if (n <= 0) throw new InvalidDataException("the file ends too early"); count -= n; }
    }
    private void Header(byte[] h)
    {
        if (h.Length != 13) throw new InvalidDataException("damaged: a wrong header");
        uint w = Number(h, 0), t = Number(h, 4); depth = h[8]; colour = h[9];
        if (w == 0 || t == 0 || w > MaxSide || t > MaxSide) throw new InvalidDataException("a picture is 1 to " + MaxSide + " pixels a side, not " + w + " x " + t);
        channels = colour == 0 || colour == 3 ? 1 : colour == 2 ? 3 : colour == 4 ? 2 : colour == 6 ? 4 : 0;
        bool known = channels > 0 && (depth == 8 || depth == 16 && colour != 3 || (depth == 1 || depth == 2 || depth == 4) && (colour == 0 || colour == 3));
        if (!known || h[10] != 0 || h[11] != 0 || h[12] > 1) throw new InvalidDataException("damaged: an unknown kind of picture");
        Width = (int)w; Height = (int)t; interlaced = h[12] == 1;
    }
    private void Colours(byte[] p)
    {
        if (p.Length == 0 || p.Length % 3 != 0 || p.Length > 768) throw new InvalidDataException("damaged: a wrong palette");
        palette = new byte[1024]; for (int i = 0; i < 256; i++) { palette[i * 4 + 3] = 255; for (int k = 0; k < 3 && i * 3 + k < p.Length; k++) palette[i * 4 + k] = p[i * 3 + k]; }
    }
    private void Transparency(byte[] p)
    {
        if (colour == 3) { if (palette == null || p.Length > 256) throw new InvalidDataException("damaged: a wrong list of clear colours"); for (int i = 0; i < p.Length; i++) palette[i * 4 + 3] = p[i]; }
        else if (colour == 0 && p.Length == 2) clearR = p[0] << 8 | p[1];
        else if (colour == 2 && p.Length == 6) { clearR = p[0] << 8 | p[1]; clearG = p[2] << 8 | p[3]; clearB = p[4] << 8 | p[5]; }
    }

    // ---- rows ----
    private int Bytes(int width) => (int)(((long)width * channels * depth + 7) / 8);

    // One filtered row of `width` pixels into `line`.
    private void Line(int width)
    {
        var swap = above; above = line; line = swap; int count = Bytes(width);
        int filter = inflate.ReadByte(); if (filter < 0) throw new InvalidDataException("damaged: rows are missing");
        for (int at = 0; at < count;) { int n = inflate.Read(line, at, count - at); if (n <= 0) throw new InvalidDataException("damaged: rows are missing"); at += n; }
        var now = line; var up = above; int s = step;
        switch (filter)
        {
            case 0: break;
            case 1: for (int i = s; i < count; i++) now[i] = (byte)(now[i] + now[i - s]); break;
            case 2: for (int i = 0; i < count; i++) now[i] = (byte)(now[i] + up[i]); break;
            case 3: for (int i = 0; i < count; i++) now[i] = (byte)(now[i] + ((i >= s ? now[i - s] : 0) + up[i] >> 1)); break;
            case 4:
                for (int i = 0; i < Math.Min(s, count); i++) now[i] = (byte)(now[i] + up[i]);
                for (int i = s; i < count; i++)
                {
                    int a = now[i - s], b = up[i], c = up[i - s], pa = b - c, pb = a - c, pc = pa + pb; if (pa < 0) pa = -pa; if (pb < 0) pb = -pb; if (pc < 0) pc = -pc;
                    now[i] = (byte)(now[i] + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
                }
                break;
            default: throw new InvalidDataException("damaged: an unknown filter");
        }
    }

    private int Sample(int index)
    {
        if (depth == 8) return line[index]; if (depth == 16) return line[index * 2] << 8 | line[index * 2 + 1];
        return line[index * depth >> 3] >> 8 - depth - (index * depth & 7) & (1 << depth) - 1;
    }
    private void Pixel(int x, byte[] into, int at)
    {
        if (depth == 8 && colour == 6) { int i = x * 4; into[at] = line[i]; into[at + 1] = line[i + 1]; into[at + 2] = line[i + 2]; into[at + 3] = line[i + 3]; return; }
        if (colour == 3) { int i = Sample(x) * 4; into[at] = palette[i]; into[at + 1] = palette[i + 1]; into[at + 2] = palette[i + 2]; into[at + 3] = palette[i + 3]; return; }
        int first = x * channels, r = Sample(first), g = r, b = r, a = -1;
        if (colour == 2 || colour == 6) { g = Sample(first + 1); b = Sample(first + 2); }
        if (colour == 6) a = Sample(first + 3); else if (colour == 4) a = Sample(first + 1);
        bool clear = a < 0 && clearR >= 0 && r == clearR && (colour == 0 || g == clearG && b == clearB);
        into[at] = Eight(r); into[at + 1] = Eight(g); into[at + 2] = Eight(b); into[at + 3] = a >= 0 ? Eight(a) : clear ? (byte)0 : (byte)255;
    }
    private byte Eight(int sample) => (byte)(depth == 8 ? sample : depth == 16 ? sample >> 8 : sample * 255 / ((1 << depth) - 1));

    // An interlaced file: seven coarser pictures put into each other.
    private void Weave()
    {
        whole = new byte[(long)Width * Height * 4];
        int[] x0 = { 0, 4, 0, 2, 0, 1, 0 }, y0 = { 0, 0, 4, 0, 2, 0, 1 }, dx = { 8, 8, 4, 4, 2, 2, 1 }, dy = { 8, 8, 8, 4, 4, 2, 2 };
        for (int pass = 0; pass < 7; pass++)
        {
            int width = (Width - x0[pass] + dx[pass] - 1) / dx[pass]; if (width <= 0) continue;
            Array.Clear(line, 0, line.Length); Array.Clear(above, 0, above.Length);
            for (int y = y0[pass]; y < Height; y += dy[pass]) { Line(width); for (int x = 0; x < width; x++) Pixel(x, whole, (y * Width + x0[pass] + x * dx[pass]) * 4); }
        }
    }

    // The picture data as one stream, though the file holds it in many parts; each part's checksum is verified when its end is reached.
    private sealed class Body : Stream
    {
        private readonly Stream file; private readonly byte[] small = new byte[8], one = new byte[1]; private long left; private uint sum; private bool ended;
        public Body(Stream file, uint length) { this.file = file; Open(length); }
        private void Open(uint length) { left = length; small[4] = (byte)'I'; small[5] = (byte)'D'; small[6] = (byte)'A'; small[7] = (byte)'T'; sum = Sum(0xFFFFFFFF, small, 4, 4); }
        public override int Read(byte[] into, int offset, int count)
        {
            while (left == 0 && !ended)
            {
                Full(file, small, 4); if (Number(small, 0) != ~sum) throw new InvalidDataException("damaged: a checksum is wrong");
                Full(file, small, 8); uint length = Number(small, 0); if (Number(small, 4) != Data) { ended = true; break; }
                Open(length);
            }
            if (ended || count == 0) return 0;
            int n = file.Read(into, offset, (int)Math.Min(count, left)); if (n <= 0) throw new InvalidDataException("the file ends too early");
            sum = Sum(sum, into, offset, n); left -= n; return n;
        }
        public override int ReadByte() => Read(one, 0, 1) == 1 ? one[0] : -1;
        // Reads on to the end of the data, so its last checksum is seen too.
        public void Finish() { var waste = new byte[1024]; while (Read(waste, 0, waste.Length) > 0) { } }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static readonly uint[] table = Table();
    private static uint[] Table() { var t = new uint[256]; for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; t[i] = c; } return t; }
    private static uint Sum(uint sum, byte[] bytes, int at, int count) { for (int end = at + count; at < end; at++) sum = table[(sum ^ bytes[at]) & 255] ^ sum >> 8; return sum; }

    public void Dispose() { inflate?.Dispose(); file.Dispose(); }
}
