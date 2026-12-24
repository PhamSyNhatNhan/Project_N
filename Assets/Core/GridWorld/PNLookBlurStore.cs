using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

// EN: The finished blurry copies of the placeable pictures on disk (Docs/PlaceablePagesPlan.md, before PP4): a blurry copy is baked from the whole picture with its ink, a hundred steps for a building of 16 m, and
//     every kind that stands in a world needs one before the world opens. So each is baked once and read back from then on. Pure C#.
//     One file per picture: which of its sharp tiles have nothing to show, and every blurry tile as it lies in its slot, all levels, squeezed. A file is named after the CONTENT of the picture (PNPng.Fingerprint) and the
//     RECIPE it was baked by (the owner's words: ink, size, sharpness, build of the game): when any of it changes, another file is meant and the old one is never read again.
//     It is only a cache: a missing or damaged file is baked anew, a folder that cannot be written to keeps nothing. It never holds more than `most` bytes: what was used longest ago goes first.
//     Every call may come from any thread.
// VI: Bản mờ đã nướng xong lưu trên đĩa, mỗi ảnh một tệp, đặt tên theo nội dung ảnh và cách nướng. Mất hay hỏng thì nướng lại.
public sealed class PNLookBlurs
{
    public sealed class Tile
    {
        public int Width { get; } public int Height { get; } public byte[][] Levels { get; }   // level i: Width >> i by Height >> i pixels, RGBA, as the card gave them
        public Tile(int width, int height, byte[][] levels) { Width = width; Height = height; Levels = levels; }
    }
    public bool[] Empty { get; }        // per sharp tile: nothing to show
    public Tile[] Tiles { get; }        // per blurry tile; null: nothing to show
    public PNLookBlurs(bool[] empty, Tile[] tiles) { Empty = empty ?? throw new ArgumentNullException(nameof(empty)); Tiles = tiles ?? throw new ArgumentNullException(nameof(tiles)); }

    private const int Magic = 0x424C4E50, Version = 1;

    public void Write(Stream to)
    {
        using (var head = new BinaryWriter(to, System.Text.Encoding.ASCII, true)) { head.Write(Magic); head.Write(Version); head.Write(Empty.Length); head.Write(Tiles.Length); }
        using (var body = new BinaryWriter(new DeflateStream(to, CompressionLevel.Fastest, true)))
        {
            uint sum = 1; void Put(byte[] bytes) { body.Write(bytes); sum = Sum(sum, bytes); }
            var bits = new byte[(Empty.Length + 7) / 8]; for (int i = 0; i < Empty.Length; i++) if (Empty[i]) bits[i >> 3] |= (byte)(1 << (i & 7)); Put(bits);
            foreach (var tile in Tiles)
            {
                body.Write((ushort)(tile?.Width ?? 0)); body.Write((ushort)(tile?.Height ?? 0)); if (tile == null) continue;
                if (tile.Levels.Length != PNLookTiling.Levels) throw new ArgumentException("a tile has " + PNLookTiling.Levels + " levels.");
                for (int i = 0; i < tile.Levels.Length; i++) { if (tile.Levels[i].Length != (tile.Width >> i) * (tile.Height >> i) * 4) throw new ArgumentException("level " + i + " is not the size of its tile."); Put(tile.Levels[i]); }
            }
            body.Write(sum);
        }
    }
    // Throws InvalidDataException when it is not whole, or not of a picture cut like `tiling`.
    public static PNLookBlurs Read(Stream from, PNLookTiling tiling)
    {
        try
        {
            using (var head = new BinaryReader(from, System.Text.Encoding.ASCII, true))
                if (head.ReadInt32() != Magic || head.ReadInt32() != Version || head.ReadInt32() != tiling.Count || head.ReadInt32() != tiling.BlurCount) throw new InvalidDataException("not the blurry copy of this picture");
            using (var body = new BinaryReader(new DeflateStream(from, CompressionMode.Decompress, true)))
            {
                uint sum = 1; byte[] Take(int length) { var bytes = body.ReadBytes(length); if (bytes.Length != length) throw new EndOfStreamException(); sum = Sum(sum, bytes); return bytes; }
                var bits = Take((tiling.Count + 7) / 8); var empty = new bool[tiling.Count]; for (int i = 0; i < empty.Length; i++) empty[i] = (bits[i >> 3] & 1 << (i & 7)) != 0;
                var tiles = new Tile[tiling.BlurCount];
                for (int t = 0; t < tiles.Length; t++)
                {
                    int width = body.ReadUInt16(), height = body.ReadUInt16(); if (width == 0 && height == 0) continue;
                    var part = tiling.BlurTile(t); int kind = PNLookTileSlots.KindOf(part.Width, part.Height); if (width != PNLookTileSlots.WidthOf(kind) || height != PNLookTileSlots.HeightOf(kind)) throw new InvalidDataException("a blurry tile of another size");
                    var levels = new byte[PNLookTiling.Levels][]; for (int i = 0; i < levels.Length; i++) levels[i] = Take((width >> i) * (height >> i) * 4); tiles[t] = new Tile(width, height, levels);
                }
                if (body.ReadUInt32() != sum) throw new InvalidDataException("a damaged blurry copy");
                return new PNLookBlurs(empty, tiles);
            }
        }
        catch (EndOfStreamException) { throw new InvalidDataException("a damaged blurry copy"); }
    }
    private static uint Sum(uint sum, byte[] bytes) { uint a = sum & 0xFFFF, b = sum >> 16; for (int i = 0; i < bytes.Length;) { int stop = Math.Min(bytes.Length, i + 3800); for (; i < stop; i++) { a += bytes[i]; b += a; } a %= 65521; b %= 65521; } return b << 16 | a; }
}

public sealed class PNLookBlurStore
{
    private readonly string folder; private readonly long most; private readonly object room = new object(); private long used = -1; private int loaded, saved;
    public int Loaded => loaded;
    public int Saved => saved;
    public PNLookBlurStore(string folder, long most)
    {
        this.folder = !string.IsNullOrEmpty(folder) ? folder : throw new ArgumentException("a folder is needed.", nameof(folder)); this.most = most > 0 ? most : throw new ArgumentOutOfRangeException(nameof(most));
    }
    private string PathOf(string png, string recipe)
    {
        ulong a = 14695981039346656037UL; foreach (char c in recipe) { a = (a ^ (byte)c) * 1099511628211UL; a = (a ^ (byte)(c >> 8)) * 1099511628211UL; }
        return Path.Combine(folder, PNPng.Fingerprint(png) + "-" + a.ToString("x16") + ".blur");
    }

    // Null when there is none (or a damaged one, which is thrown away).
    public PNLookBlurs Load(string png, string recipe, PNLookTiling tiling)
    {
        string path = PathOf(png, recipe); if (!File.Exists(path)) return null;
        try
        {
            PNLookBlurs found; using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16)) found = PNLookBlurs.Read(from, tiling);
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(12)) try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            System.Threading.Interlocked.Increment(ref loaded); return found;
        }
        catch (InvalidDataException) { Delete(path); return null; }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return null; }
    }
    // False when it could not be kept.
    public bool Save(string png, string recipe, PNLookBlurs blurs)
    {
        string path = PathOf(png, recipe), draft = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
        try
        {
            Directory.CreateDirectory(folder); long length; using (var to = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16)) { blurs.Write(to); length = to.Length; }
            lock (room)
            {
                if (File.Exists(path)) Delete(path); File.Move(draft, path); if (used < 0) used = Files().Sum(f => f.Length); else used += length;
                if (used > most) { used = Files().Sum(f => f.Length); foreach (var file in Files().OrderBy(f => f.LastWriteTimeUtc)) { if (used <= most * 9 / 10) break; if (string.Equals(file.FullName, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) continue; used -= file.Length; Delete(file.FullName); } }
            }
            System.Threading.Interlocked.Increment(ref saved); return true;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { Delete(draft); return false; }
    }
    private List<FileInfo> Files()
    {
        var found = new DirectoryInfo(folder); foreach (var draft in found.GetFiles("*.tmp")) if (DateTime.UtcNow - draft.LastWriteTimeUtc > TimeSpan.FromHours(1)) Delete(draft.FullName);   // left by a game that was closed
        return found.GetFiles("*.blur").ToList();
    }
    private static void Delete(string path) { try { File.Delete(path); } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { } }
}
