using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The saved form of a running grid world (Docs/SandboxPlan.md, step G7). Pure C#: the smoke suite checks it. A save keeps what a player made and nothing that the game rebuilds by itself: the ground (types,
//     floor heights, solid cells), the placed things, and where each player stood. Ordinary enemies are NOT kept (the world decides, see the plan) and neither are the players' bodies. The cells are cut into the
//     same chunks of 32 x 32 cells as the world, and every chunk is one small deflated blob, so a save only encodes the chunks that changed since the last one. It travels inside the existing portable world
//     envelope (`PNWorldSaveEnvelope`), in the one `world` entry of its single state record, so the file store, the format checks and the compatibility check are the ones the rest of the project uses.
// VI: Dạng lưu của world lưới đang chạy (G7). Thuần C#. Lưu thứ người chơi tạo (nền: loại đất, độ cao, ô đặc; vật đặt; chỗ đứng của từng người chơi); KHÔNG lưu quái thường và thân người chơi. Ô cắt theo mảnh
//     32 x 32 như world, mỗi mảnh là một blob deflate nhỏ nên mỗi lần lưu chỉ mã hóa mảnh đã đổi. Đi trong phong bì world portable có sẵn.
public static class PNGridSaveIds
{
    // The world feature that gives a grid world its save service.
    public static readonly EveId Feature = EveId.Parse("project_n:world_save");
    public const string Kind = "project_n:grid_world";
}

public static class PNGridSaveLimits
{
    // Save formats: 1 = format 1 chunks, 2 = format 2 chunks, 3 = format 3 chunks (held bits and decor; PL6/PL7), all three with one blob per chunk and read only; 4 = format 3 chunks, each different blob once and which chunk
    // has which (Docs/WorldNavigationPlan.md 6.3: a large world is mostly the same few chunks). Each save holds chunks of one format only.
    public const int Format = 4, ListFormat = 3, StackFormat = 2, LegacyFormat = 1, MaxPlayers = 64, MaxKeyLength = 64, MaxChunkBlobBytes = 1 << 16, MaxDataSections = 16;
}

// A thing placed in the world, as the save keeps it.
public sealed class PNGridSavedPlacement
{
    public int Id, X, Z, Direction, Health;
    public string Definition;
    // The authored world object key of a thing with an interactable (G9c); null = the generated one.
    public string Key;
    // PL2: a small thing's centre in fine ticks (`px`, `pz`; PNPlacementFine); null for a thing on cells. X and Z are then the cells its bounds start at (informative).
    public (int X, int Z)? Fine;
    // PL4: which picture of its look (`style`, 0..15; absent = 0).
    public int Style;
}

// Where a player stood, by the player's key (`owner:<id>` for the owner id of its identity).
public sealed class PNGridSavedPlayer
{
    public string Key;
    public float X, Y, Z;
}

// An immutable-by-convention copy of one chunk, taken on the main thread and encoded on a worker (or decoded from a blob).
public sealed class PNGridChunkCopy
{
    // The chunk blob formats: 1 = one ground value per ground cell (read only), 2 = the layer stacks (Docs/GroundSurfacePlan.md GS2; read only), 3 = the layer stacks with the held bit (PL6) and the
    // chunk's decor (PL7, Docs/PlaceablePlan.md decision 40).
    public const byte Format = 3, StackFormat = 2, LegacyFormat = 1;
    // Bytes of one packed layer in the raw form (its 38 bits, little-endian).
    public const int LayerBytes = 5;
    public int Cx { get; }
    public int Cz { get; }
    public int Index { get; }
    // The chunk version at the moment of the copy.
    public int Version { get; }
    // Per ground cell (z then x) its layer count; `Layers` holds the packed layers one after the other (bottom first), `LayerCount` of them.
    public byte[] Counts { get; private set; }
    public ulong[] Layers { get; private set; }
    public int LayerCount { get; private set; }
    public short[] Height { get; private set; }
    public byte[] Solid { get; private set; }
    // A copy decoded from a format 1 blob: its single layers are one ground value each (the void included), turned into empty cells on import.
    public bool Legacy { get; private set; }
    // PL7: the chunk's decor, its position in ticks from the CHUNK's corner (the blob does not know where the chunk is); empty for a format 1 or 2 copy.
    public PNGridDecor[] Decor { get; private set; } = Array.Empty<PNGridDecor>();

    private PNGridChunkCopy(int cx, int cz, int index, int version, byte[] counts, ulong[] layers, int layerCount, short[] height, byte[] solid, bool legacy, PNGridDecor[] decor = null)
    { Cx = cx; Cz = cz; Index = index; Version = version; Counts = counts; Layers = layers; LayerCount = layerCount; Height = height; Solid = solid; Legacy = legacy; Decor = decor ?? Array.Empty<PNGridDecor>(); }

    // A DECODED copy that is one plain square layer in every cell (or nothing anywhere), flat, open and without decor: it goes into a world without looking at its cells again (PNGridWorldData.ImportPlainChunk).
    public bool IsPlain { get; private set; }
    private bool LooksPlain()
    {
        if (Decor.Length > 0 || LayerCount != 0 && LayerCount != Counts.Length) return false;
        for (int i = 0; i < Counts.Length; i++) if (Counts[i] != (LayerCount == 0 ? 0 : 1)) return false;
        for (int i = 1; i < LayerCount; i++) if (Layers[i] != Layers[0]) return false;
        if (LayerCount > 0) { var layer = PNGridWorldData.Unpacked(Layers[0]); if (layer.Shape != 0 || layer.InCluster) return false; }
        for (int i = 0; i < Height.Length; i++) if (Height[i] != 0 || Solid[i] != 0) return false;
        return true;
    }

    // The arrays of a copy are reused: a save that copies hundreds of chunks on the main thread would otherwise allocate several KB per chunk, and a garbage collection in the middle of a capture frame is the one hitch
    // the time budget cannot prevent. `Release` (called by whoever is done with the copy, normally the worker after `Encode`) hands the arrays back; the copy must not be used afterwards.
    private static readonly Stack<byte[]> countsPool = new Stack<byte[]>();
    private static readonly Stack<ulong[]> layersPool = new Stack<ulong[]>();
    private static readonly Stack<short[]> heightPool = new Stack<short[]>();
    private static readonly Stack<byte[]> solidPool = new Stack<byte[]>();
    private static readonly object poolLock = new object();
    private const int PoolLimit = 2048;
    public static int PooledCount { get { lock (poolLock) return solidPool.Count; } }
    public static void ClearPool() { lock (poolLock) { countsPool.Clear(); layersPool.Clear(); heightPool.Clear(); solidPool.Clear(); } }

    public void Release()
    {
        var counts = Counts; var layers = Layers; var height = Height; var solid = Solid;
        if (counts == null) return;
        Counts = null; Layers = null; Height = null; Solid = null;
        lock (poolLock)
        {
            if (solidPool.Count >= PoolLimit) return;
            countsPool.Push(counts); layersPool.Push(layers); heightPool.Push(height); solidPool.Push(solid);
        }
    }

    public static PNGridChunkCopy Capture(PNGridWorldData data, int cx, int cz)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        byte[] counts = null; ulong[] layers = null; short[] height = null; byte[] solid = null;
        lock (poolLock)
        {
            if (solidPool.Count > 0 && countsPool.Peek().Length == data.GroundCellsPerChunk) { counts = countsPool.Pop(); layers = layersPool.Pop(); height = heightPool.Pop(); solid = solidPool.Pop(); }
        }
        if (counts == null) { counts = new byte[data.GroundCellsPerChunk]; layers = new ulong[data.MaxLayersPerChunk]; height = new short[PNGridWorldData.CellsPerChunk]; solid = new byte[PNGridWorldData.CellsPerChunk]; }
        int version = data.ChunkVersion(cx, cz);
        int n = data.ExportChunk(cx, cz, counts, layers, height, solid);
        var own = data.DecorOf(data.ChunkIndex(cx, cz)); var decor = own.Count == 0 ? Array.Empty<PNGridDecor>() : new PNGridDecor[own.Count];
        int ox = data.ChunkOriginTicks(cx), oz = data.ChunkOriginTicks(cz);
        for (int i = 0; i < decor.Length; i++) { var d = own[i]; decor[i] = new PNGridDecor(d.Definition, d.Px - ox, d.Pz - oz, d.Style, d.Direction, d.Lift); }
        return new PNGridChunkCopy(cx, cz, data.ChunkIndex(cx, cz), version, counts, layers, n, height, solid, false, decor);
    }

    // The largest raw form of a chunk of `groundCells` ground cells: every cell full.
    public static int MaxRawBytes(int groundCells) => groundCells + groundCells * PNGroundLimits.MaxLayers * LayerBytes + PNGridWorldData.CellsPerChunk * 3 + PNGridDecorLimits.MaxSectionBytes;

    // The raw form (format 3): the counts, the layers (5 bytes each), the heights (2 bytes each), the solid flags, then the decor section: its count (2 bytes); when there is any, the kinds (a count byte,
    // then each id as a length byte and ASCII) and the records (kind 1, x 2, z 2, style | direction << 4 1, lift 2; ticks from the chunk's corner). Little-endian. The blob deflates it and the checksum sums it.
    private byte[] Raw()
    {
        var kinds = new List<string>();
        foreach (var d in Decor) if (!kinds.Contains(d.Definition)) kinds.Add(d.Definition);
        int section = 2 + (Decor.Length == 0 ? 0 : 1 + kinds.Sum(k => 1 + k.Length) + Decor.Length * PNGridDecorLimits.RecordBytes);
        var raw = new byte[Counts.Length + LayerCount * LayerBytes + Height.Length * 2 + Solid.Length + section]; int at = 0;
        Buffer.BlockCopy(Counts, 0, raw, 0, Counts.Length); at += Counts.Length;
        for (int i = 0; i < LayerCount; i++) { ulong v = Layers[i]; for (int b = 0; b < LayerBytes; b++) raw[at++] = (byte)(v >> (8 * b)); }
        foreach (var value in Height) { raw[at++] = (byte)value; raw[at++] = (byte)(value >> 8); }
        Buffer.BlockCopy(Solid, 0, raw, at, Solid.Length); at += Solid.Length;
        raw[at++] = (byte)Decor.Length; raw[at++] = (byte)(Decor.Length >> 8);
        if (Decor.Length == 0) return raw;
        raw[at++] = (byte)kinds.Count;
        foreach (var k in kinds) { raw[at++] = (byte)k.Length; foreach (char ch in k) raw[at++] = (byte)ch; }
        foreach (var d in Decor)
        {
            raw[at++] = (byte)kinds.IndexOf(d.Definition);
            raw[at++] = (byte)d.Px; raw[at++] = (byte)(d.Px >> 8); raw[at++] = (byte)d.Pz; raw[at++] = (byte)(d.Pz >> 8);
            raw[at++] = (byte)(d.Style | d.Direction << 4); raw[at++] = (byte)d.Lift; raw[at++] = (byte)(d.Lift >> 8);
        }
        return raw;
    }

    // The blob: the format byte, the deflated raw form, and the Adler-32 sum of the raw bytes (four bytes, little-endian). The sum also pins the end of the blob: bytes added or cut off change it.
    public byte[] Encode()
    {
        var raw = Raw();
        using (var output = new MemoryStream())
        {
            output.WriteByte(Format);
            using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, true)) deflate.Write(raw, 0, raw.Length);
            uint sum = Adler(raw);
            output.WriteByte((byte)sum); output.WriteByte((byte)(sum >> 8)); output.WriteByte((byte)(sum >> 16)); output.WriteByte((byte)(sum >> 24));
            return output.ToArray();
        }
    }

    // Adler-32 of the chunk's raw form as it is now (the same bytes the blob checksums). A client compares it with the host's after it applied a delta.
    public static uint Checksum(PNGridWorldData data, int index)
    {
        var copy = Capture(data, index % data.ChunksX, index / data.ChunksX);
        try { return Adler(copy.Raw()); }
        finally { copy.Release(); }
    }

    private static uint Adler(byte[] data)
    {
        uint a = 1, b = 0;
        for (int i = 0; i < data.Length; i++) { a = (a + data[i]) % 65521; b = (b + a) % 65521; }
        return b << 16 | a;
    }

    // Reads a blob back (format 3, format 2 (no decor, no held bits), or format 1 as single layers marked Legacy). The inflated size is bounded by the largest chunk and must match what the counts say exactly (no decompression bomb, no
    // truncated file). Cell values are checked against the world when the copy is imported.
    public static PNGridChunkCopy Decode(byte[] blob, int groundPerChunk, int index = 0)
    {
        if (blob == null || blob.Length < 6 || blob.Length > PNGridSaveLimits.MaxChunkBlobBytes) throw new FormatException("A saved chunk is 6 to " + PNGridSaveLimits.MaxChunkBlobBytes + " bytes.");
        if (blob[0] != Format && blob[0] != StackFormat && blob[0] != LegacyFormat) throw new FormatException("Unknown saved chunk format " + blob[0] + ".");
        if (groundPerChunk < 1 || groundPerChunk > PNGridWorldLimits.ChunkCells) throw new ArgumentOutOfRangeException(nameof(groundPerChunk));
        int groundCount = groundPerChunk * groundPerChunk, cells = PNGridWorldData.CellsPerChunk;
        int max = blob[0] == LegacyFormat ? groundCount * 2 + cells * 3 : MaxRawBytes(groundCount);
        var buffer = new byte[max + 1]; int read = 0;
        try
        {
            using (var input = new MemoryStream(blob, 1, blob.Length - 5))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            {
                while (true) { int n = deflate.Read(buffer, read, buffer.Length - read); if (n == 0) break; read += n; if (read > max) throw new FormatException("A saved chunk is longer than its size."); }
            }
        }
        catch (InvalidDataException error) { throw new FormatException("A saved chunk is damaged: " + error.Message); }
        uint stored = (uint)(blob[blob.Length - 4] | blob[blob.Length - 3] << 8 | blob[blob.Length - 2] << 16 | blob[blob.Length - 1] << 24);
        var raw = new byte[read]; Buffer.BlockCopy(buffer, 0, raw, 0, read);
        if (stored != Adler(raw)) throw new FormatException("A saved chunk fails its checksum.");
        var counts = new byte[groundCount]; var height = new short[cells]; var solid = new byte[cells]; ulong[] layers; int layerCount, at = 0;
        if (blob[0] == LegacyFormat)
        {
            if (read != max) throw new FormatException("A saved chunk is " + (read < max ? "shorter" : "longer") + " than its size.");
            layers = new ulong[groundCount]; layerCount = groundCount;
            for (int i = 0; i < groundCount; i++, at += 2)
            {
                int value = raw[at] | raw[at + 1] << 8;
                if (value >= 0xFFFE) throw new FormatException("A saved chunk names ground " + value + ".");
                counts[i] = 1; layers[i] = PNGroundLayer.Square((ushort)value).Pack();
            }
        }
        else
        {
            if (read < groundCount) throw new FormatException("A saved chunk is shorter than its size.");
            layerCount = 0;
            for (int i = 0; i < groundCount; i++) { counts[i] = raw[i]; if (raw[i] > PNGroundLimits.MaxLayers) throw new FormatException("A ground cell holds at most " + PNGroundLimits.MaxLayers + " layers."); layerCount += raw[i]; }
            int expected = groundCount + layerCount * LayerBytes + cells * 3;
            if (blob[0] == StackFormat ? read != expected : read < expected + 2) throw new FormatException("A saved chunk is " + (read < expected ? "shorter" : "longer") + " than its size.");
            at = groundCount; layers = new ulong[layerCount];
            for (int i = 0; i < layerCount; i++)
            {
                ulong v = 0; for (int b = 0; b < LayerBytes; b++) v |= (ulong)raw[at++] << (8 * b);
                if (blob[0] == StackFormat && (v >> 37) != 0) throw new FormatException("A format 2 ground layer uses 37 bits.");
                layers[i] = v; PNGridWorldData.Unpacked(v);
            }
        }
        for (int i = 0; i < cells; i++, at += 2) height[i] = (short)(raw[at] | raw[at + 1] << 8);
        Buffer.BlockCopy(raw, at, solid, 0, cells); at += cells;
        var decor = blob[0] == Format ? ReadDecor(raw, at, groundPerChunk * PNGroundLimits.Lattice) : null;
        var copy = new PNGridChunkCopy(0, 0, index, 0, counts, layers, layerCount, height, solid, blob[0] == LegacyFormat, decor); copy.IsPlain = copy.LooksPlain(); return copy;
    }

    // The decor section of a format 3 raw form, from `at` to the end exactly. `span`: the chunk's side in ticks.
    private static PNGridDecor[] ReadDecor(byte[] raw, int at, int span)
    {
        int Byte() { if (at >= raw.Length) throw new FormatException("A saved chunk's decor is cut short."); return raw[at++]; }
        int count = Byte() | Byte() << 8;
        if (count > PNGridDecorLimits.MaxPerChunk) throw new FormatException("A chunk holds at most " + PNGridDecorLimits.MaxPerChunk + " decor.");
        if (count == 0) { if (at != raw.Length) throw new FormatException("A saved chunk is longer than its size."); return Array.Empty<PNGridDecor>(); }
        int kindCount = Byte();
        if (kindCount < 1 || kindCount > PNGridDecorLimits.MaxKindsPerChunk) throw new FormatException("A chunk's decor names 1 to " + PNGridDecorLimits.MaxKindsPerChunk + " kinds.");
        var kinds = new string[kindCount];
        for (int k = 0; k < kindCount; k++)
        {
            int length = Byte(); var chars = new char[length];
            for (int c = 0; c < length; c++) { int ch = Byte(); if (ch < 0x21 || ch > 0x7e) throw new FormatException("A decor id is printable ASCII."); chars[c] = (char)ch; }
            kinds[k] = new string(chars);
            if (!PNGridDecor.ValidId(kinds[k])) throw new FormatException("A chunk's decor names an invalid id.");
        }
        var result = new PNGridDecor[count];
        for (int i = 0; i < count; i++)
        {
            int kind = Byte(), x = Byte() | Byte() << 8, z = Byte() | Byte() << 8, sd = Byte(); short lift = (short)(Byte() | Byte() << 8);
            if (kind >= kindCount || x >= span || z >= span || (sd >> 4) > 3) throw new FormatException("A saved decor is out of range.");
            try { result[i] = new PNGridDecor(kinds[kind], x, z, sd & 15, sd >> 4, lift); }
            catch (ArgumentException error) { throw new FormatException("A saved decor is invalid: " + error.Message); }
        }
        if (at != raw.Length) throw new FormatException("A saved chunk is longer than its size.");
        return result;
    }

    // Puts a decoded copy into chunk `index` of a world, with the palette maps of its source (null = the world's own palette).
    public void ImportInto(PNGridWorldData data, int index, int[] materialMap = null, int[] shapeMap = null)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (Counts == null) throw new InvalidOperationException("The copy was released.");
        if (Counts.Length != data.GroundCellsPerChunk) throw new FormatException("A saved chunk is of another ground cell size.");
        int cx = index % data.ChunksX, cz = index / data.ChunksX;
        if (IsPlain) { data.ImportPlainChunk(cx, cz, LayerCount == 0 ? (ulong?)null : Layers[0], materialMap, shapeMap, Legacy); return; }
        PNGridDecor[] decor = null;
        if (Decor.Length > 0)
        {
            int ox = data.ChunkOriginTicks(cx), oz = data.ChunkOriginTicks(cz); decor = new PNGridDecor[Decor.Length];
            for (int i = 0; i < decor.Length; i++) { var d = Decor[i]; decor[i] = new PNGridDecor(d.Definition, d.Px + ox, d.Pz + oz, d.Style, d.Direction, d.Lift); }
        }
        data.ImportChunk(cx, cz, Counts, Layers, LayerCount, Height, Solid, materialMap, shapeMap, Legacy, decor);
    }
}

// The blob of a chunk that shares its form with every chunk like it (PNGridWorldData.PlainForm): made once per form and world. Who saves or sends such a chunk copies and encodes nothing. Main thread.
public sealed class PNGridPlainBlobs
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PNGridWorldData, PNGridPlainBlobs> tables = new System.Runtime.CompilerServices.ConditionalWeakTable<PNGridWorldData, PNGridPlainBlobs>();
    private readonly Dictionary<object, byte[]> blobs = new Dictionary<object, byte[]>();
    // Null for a chunk that has cells of its own.
    public static byte[] Of(PNGridWorldData data, int index)
    {
        var form = data.PlainForm(index); if (form == null) return null;
        var table = tables.GetOrCreateValue(data); if (table.blobs.TryGetValue(form, out var blob)) return blob;
        var copy = PNGridChunkCopy.Capture(data, index % data.ChunksX, index / data.ChunksX);
        try { blob = copy.Encode(); } finally { copy.Release(); }
        table.blobs.Add(form, blob); return blob;
    }
}

public sealed class PNGridWorldSnapshot
{
    public PNGridWorldDescriptor Descriptor { get; }
    public IReadOnlyList<string> Palette { get; }
    // The shape ids its layers name, by index (index 0 is always the full square; a format 1 save has only that).
    public IReadOnlyList<string> Shapes { get; }
    // One blob per chunk, in chunk index order; chunks that are alike may hold the same array.
    public IReadOnlyList<byte[]> Blobs { get; }
    public IReadOnlyList<PNGridSavedPlacement> Placed { get; }
    public IReadOnlyList<PNGridSavedPlayer> Players { get; }
    // The map block (spawn points, gates, zones, groups; Docs/SandboxPlan.md G9). Null in an ordinary save of a running world.
    public PNGridMapMeta Meta { get; }
    // What other systems keep with the world (Docs/ItemFoundationPlan.md IT2b: the containers of the world), by a section name of theirs ("<namespace>:<name>"). The grid does not read it.
    public IReadOnlyDictionary<string, JObject> Data { get; }
    public int ChunkCount { get; }

    public PNGridWorldSnapshot(PNGridWorldDescriptor descriptor, IReadOnlyList<string> palette, IReadOnlyList<byte[]> blobs, IReadOnlyList<PNGridSavedPlacement> placed, IReadOnlyList<PNGridSavedPlayer> players, PNGridMapMeta meta = null, IReadOnlyList<string> shapes = null,
        IReadOnlyDictionary<string, JObject> data = null)
    {
        var sections = new SortedDictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var pair in data ?? new Dictionary<string, JObject>())
        {
            if (pair.Value == null || !EveId.TryParse(pair.Key, out var section) || section.ToString() != pair.Key) throw new FormatException("A saved data section is named <namespace>:<name> and holds an object.");
            sections[pair.Key] = (JObject)pair.Value.DeepClone();
        }
        if (sections.Count > PNGridSaveLimits.MaxDataSections) throw new FormatException("A save holds at most " + PNGridSaveLimits.MaxDataSections + " data sections.");
        Data = sections;
        shapes = shapes ?? new[] { PNGroundShape.SquareId };
        if (shapes.Count == 0 || shapes.Count > PNGroundLimits.MaxShapePalette || shapes[0] != PNGroundShape.SquareId || shapes.Any(x => string.IsNullOrEmpty(x) || x.Length > PNGridWorldLimits.MaxMapIdLength) || shapes.Distinct(StringComparer.Ordinal).Count() != shapes.Count)
            throw new FormatException("A save names 1 to " + PNGroundLimits.MaxShapePalette + " distinct shapes, the full square first.");
        Descriptor = (descriptor ?? throw new ArgumentNullException(nameof(descriptor))).WithoutRestore();
        if (palette == null || palette.Count == 0 || palette.Count > PNGridWorldLimits.MaxPalette || palette.Any(string.IsNullOrEmpty) || palette.Distinct(StringComparer.Ordinal).Count() != palette.Count) throw new FormatException("A save needs 1 to " + PNGridWorldLimits.MaxPalette + " distinct ground ids.");
        ChunkCount = (descriptor.Width / PNGridWorldLimits.ChunkCells) * (descriptor.Depth / PNGridWorldLimits.ChunkCells);
        if (blobs == null || blobs.Count != ChunkCount || blobs.Any(x => x == null || x.Length < 6 || x.Length > PNGridSaveLimits.MaxChunkBlobBytes)) throw new FormatException("A save holds exactly one blob (6 to " + PNGridSaveLimits.MaxChunkBlobBytes + " bytes) for each of the " + ChunkCount + " chunks.");
        placed = placed ?? Array.Empty<PNGridSavedPlacement>(); players = players ?? Array.Empty<PNGridSavedPlayer>();
        if (placed.Count > PNPlaceableLimits.MaxPlaced) throw new FormatException("A save holds at most " + PNPlaceableLimits.MaxPlaced + " placed things.");
        var ids = new HashSet<int>();
        foreach (var item in placed)
        {
            if (item == null || item.Id < 1 || !ids.Add(item.Id) || item.Direction < 0 || item.Direction > 3 || item.Health < 0 || item.X < 0 || item.Z < 0 || item.X >= descriptor.Width || item.Z >= descriptor.Depth ||
                string.IsNullOrEmpty(item.Definition) || item.Definition.Length > PNPlaceableLimits.MaxText || !EveId.TryParse(item.Definition, out _) ||
                item.Fine != null && (item.Fine.Value.X < 0 || item.Fine.Value.Z < 0 || item.Fine.Value.X > (long)descriptor.Width * PNPlacementFine.Lattice || item.Fine.Value.Z > (long)descriptor.Depth * PNPlacementFine.Lattice) ||
                !PNGridPlacements.StyleOk(item.Style))
                throw new FormatException("A saved placed thing is invalid.");
        }
        if (players.Count > PNGridSaveLimits.MaxPlayers) throw new FormatException("A save holds at most " + PNGridSaveLimits.MaxPlayers + " players.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in players)
        {
            if (player == null || string.IsNullOrEmpty(player.Key) || player.Key.Length > PNGridSaveLimits.MaxKeyLength || player.Key.Any(c => !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == ':' || c == '_' || c == '-')) || !keys.Add(player.Key) ||
                !IsFinite(player.X) || !IsFinite(player.Y) || !IsFinite(player.Z)) throw new FormatException("A saved player is invalid.");
        }
        if (meta != null && meta.IsEmpty) meta = null;
        meta?.CheckShape(descriptor.Width, descriptor.Depth);
        Meta = meta;
        Palette = Array.AsReadOnly(palette.ToArray()); Shapes = Array.AsReadOnly(shapes.ToArray()); Blobs = Array.AsReadOnly(blobs.ToArray()); Placed = Array.AsReadOnly(placed.ToArray()); Players = Array.AsReadOnly(players.ToArray());
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    // All chunks of a world, encoded (a first save, and the tests).
    public static PNGridWorldSnapshot Build(PNGridWorldData data, PNGridWorldDescriptor descriptor, IEnumerable<PNGridSavedPlacement> placed, IEnumerable<PNGridSavedPlayer> players, PNGridMapMeta meta = null)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        var blobs = new byte[data.ChunkCount][];
        for (int i = 0; i < blobs.Length; i++)
        {
            blobs[i] = PNGridPlainBlobs.Of(data, i); if (blobs[i] != null) continue;
            var copy = PNGridChunkCopy.Capture(data, i % data.ChunksX, i / data.ChunksX);
            try { blobs[i] = copy.Encode(); } finally { copy.Release(); }
        }
        return new PNGridWorldSnapshot(descriptor, data.Palette, blobs, placed?.ToList(), players?.ToList(), meta, data.Shapes.Select(x => x.Id).ToList());
    }

    public JObject ToJson()
    {
        var json = ToJsonCore();
        if (Meta != null) json["map"] = Meta.ToJson();
        if (Data.Count > 0) json["data"] = new JObject(Data.Select(x => new JProperty(x.Key, x.Value.DeepClone())));
        return json;
    }

    private static JObject PlacedJson(PNGridSavedPlacement x)
    {
        var json = new JObject { ["id"] = x.Id, ["def"] = x.Definition, ["x"] = x.X, ["z"] = x.Z, ["dir"] = x.Direction, ["hp"] = x.Health };
        if (x.Key != null) json["key"] = x.Key;
        if (x.Fine != null) { json["px"] = x.Fine.Value.X; json["pz"] = x.Fine.Value.Z; }
        if (x.Style != 0) json["style"] = x.Style;
        return json;
    }

    private sealed class SameBytes : IEqualityComparer<byte[]>
    {
        public bool Equals(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true; if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        // The last four bytes are the sum of the content.
        public int GetHashCode(byte[] a) { int n = a.Length; return (a[n - 1] | a[n - 2] << 8 | a[n - 3] << 16 | a[n - 4] << 24) ^ n; }
    }

    private JObject ToJsonCore()
    {
        // `blobs`: every different blob, in the order the chunks first use them. `chunks`: runs over the chunks in index order, two numbers each: which blob, and how many chunks in a row have it.
        var numbers = new Dictionary<byte[], int>(new SameBytes()); var blobs = new JArray(); var chunks = new JArray(); int last = -1, run = 0; byte[] before = null;
        void Close() { if (run > 0) { chunks.Add(last); chunks.Add(run); } }
        foreach (var blob in Blobs)
        {
            if (ReferenceEquals(blob, before)) { run++; continue; }
            before = blob; if (!numbers.TryGetValue(blob, out int number)) { number = numbers.Count; numbers.Add(blob, number); blobs.Add(Convert.ToBase64String(blob)); }
            if (number == last) { run++; continue; }
            Close(); last = number; run = 1;
        }
        Close();
        return new JObject
        {
            ["format"] = PNGridSaveLimits.Format,
            ["palette"] = new JArray(Palette),
            ["shapes"] = new JArray(Shapes),
            ["blobs"] = blobs,
            ["chunks"] = chunks,
            ["placed"] = new JArray(Placed.Select(PlacedJson)),
            ["players"] = new JArray(Players.Select(x => new JObject { ["key"] = x.Key, ["pos"] = new JArray(x.X, x.Y, x.Z) }))
        };
    }

    // The state array of the portable envelope: one record, no actors, the grid data as the one `world` entry.
    public JArray ToState(double time)
    {
        if (double.IsNaN(time) || double.IsInfinity(time) || time < 0) throw new ArgumentOutOfRangeException(nameof(time));
        return new JArray(new JObject { ["schema"] = 1, ["time"] = time, ["actors"] = new JArray(), ["world"] = new JArray(new JObject { ["kind"] = PNGridSaveIds.Kind, ["data"] = ToJson() }) });
    }

    public static PNGridWorldSnapshot FromState(JToken state, PNGridWorldDescriptor descriptor)
    {
        var record = (state as JArray)?.Count == 1 ? ((JArray)state)[0] as JObject : null;
        var world = record?["world"] as JArray;
        if (world == null || world.Count != 1 || !(world[0] is JObject entry) || (string)entry["kind"] != PNGridSaveIds.Kind) throw new FormatException("This save does not hold a grid world.");
        return Parse(entry["data"], descriptor);
    }

    public static PNGridWorldSnapshot Parse(JToken token, PNGridWorldDescriptor descriptor)
    {
        if (!(token is JObject obj)) throw new FormatException("A grid save is a JSON object.");
        foreach (var property in obj.Properties()) if (property.Name != "format" && property.Name != "palette" && property.Name != "shapes" && property.Name != "blobs" && property.Name != "chunks" && property.Name != "placed" && property.Name != "players" && property.Name != "map" && property.Name != "data") throw new FormatException("Unknown grid save field: " + property.Name);
        if (obj["format"]?.Type != JTokenType.Integer || (int)obj["format"] != PNGridSaveLimits.Format && (int)obj["format"] != PNGridSaveLimits.ListFormat && (int)obj["format"] != PNGridSaveLimits.StackFormat && (int)obj["format"] != PNGridSaveLimits.LegacyFormat) throw new FormatException("Unknown grid save format.");
        int format = (int)obj["format"];
        // Format 1 knows no shapes (every layer is a square); format 2 names them.
        if (format == PNGridSaveLimits.LegacyFormat && obj["shapes"] != null) throw new FormatException("A format 1 grid save has no shapes.");
        if (format != PNGridSaveLimits.LegacyFormat && !(obj["shapes"] is JArray)) throw new FormatException("A format " + format + " grid save names its shapes.");
        JArray Items(string name) => obj[name] as JArray ?? throw new FormatException("Grid save field " + name + " must be an array.");
        var palette = Items("palette").Select(x => x.Type == JTokenType.String ? (string)x : throw new FormatException("A palette entry is a string.")).ToList();
        var shapes = format == PNGridSaveLimits.LegacyFormat ? null : Items("shapes").Select(x => x.Type == JTokenType.String ? (string)x : throw new FormatException("A shape entry is a string.")).ToList();
        byte[] Blob(JToken text)
        {
            if (text.Type != JTokenType.String) throw new FormatException("A chunk is a base64 string.");
            try { return Convert.FromBase64String((string)text); } catch (FormatException) { throw new FormatException("A chunk is not valid base64."); }
        }
        var blobs = new List<byte[]>();
        if (format == PNGridSaveLimits.Format) ReadRuns(Items("blobs").Select(Blob).ToList(), Items("chunks"), descriptor.Width / PNGridWorldLimits.ChunkCells * (descriptor.Depth / PNGridWorldLimits.ChunkCells), blobs);
        else
        {
            if (obj["blobs"] != null) throw new FormatException("A format " + format + " grid save has one blob per chunk.");
            var same = new Dictionary<string, byte[]>(StringComparer.Ordinal);   // chunks that are alike hold the same array
            foreach (var chunk in Items("chunks"))
            {
                if (chunk.Type == JTokenType.String && same.TryGetValue((string)chunk, out var known)) { blobs.Add(known); continue; }
                var blob = Blob(chunk); same.Add((string)chunk, blob); blobs.Add(blob);
            }
        }
        int Int(JToken value, string what) => value?.Type == JTokenType.Integer ? checked((int)value) : throw new FormatException("A saved " + what + " must be an integer.");
        var placed = new List<PNGridSavedPlacement>();
        foreach (var item in Items("placed"))
        {
            if (!(item is JObject o)) throw new FormatException("A placed thing is an object.");
            foreach (var property in o.Properties()) if (property.Name != "id" && property.Name != "def" && property.Name != "x" && property.Name != "z" && property.Name != "dir" && property.Name != "hp" && property.Name != "key" && property.Name != "px" && property.Name != "pz" && property.Name != "style") throw new FormatException("Unknown placed field: " + property.Name);
            if ((o["px"] == null) != (o["pz"] == null)) throw new FormatException("A placed small thing has both px and pz.");
            if (o["def"]?.Type != JTokenType.String) throw new FormatException("A placed thing needs its definition id.");
            if (o["key"] != null && o["key"].Type != JTokenType.String) throw new FormatException("A placed thing's key is a string.");
            placed.Add(new PNGridSavedPlacement { Key = (string)o["key"], Id = Int(o["id"], "id"), Definition = (string)o["def"], X = Int(o["x"], "x"), Z = Int(o["z"], "z"), Direction = Int(o["dir"], "direction"), Health = Int(o["hp"], "health"),
                Fine = o["px"] == null ? ((int, int)?)null : (Int(o["px"], "px"), Int(o["pz"], "pz")), Style = o["style"] == null ? 0 : Int(o["style"], "style") });
        }
        var players = new List<PNGridSavedPlayer>();
        foreach (var item in Items("players"))
        {
            if (!(item is JObject o)) throw new FormatException("A player is an object.");
            foreach (var property in o.Properties()) if (property.Name != "key" && property.Name != "pos") throw new FormatException("Unknown player field: " + property.Name);
            var pos = o["pos"] as JArray;
            if (o["key"]?.Type != JTokenType.String || pos == null || pos.Count != 3 || pos.Any(x => x.Type != JTokenType.Float && x.Type != JTokenType.Integer)) throw new FormatException("A saved player needs a key and a position of three numbers.");
            players.Add(new PNGridSavedPlayer { Key = (string)o["key"], X = (float)pos[0], Y = (float)pos[1], Z = (float)pos[2] });
        }
        PNGridMapMeta meta = obj["map"] == null ? null : PNGridMapMeta.Parse(obj["map"], descriptor.Width, descriptor.Depth);
        Dictionary<string, JObject> data = null;
        if (obj["data"] != null)
        {
            if (!(obj["data"] is JObject sections)) throw new FormatException("Grid save field data must be an object.");
            data = sections.Properties().ToDictionary(p => p.Name, p => p.Value as JObject ?? throw new FormatException("A saved data section is an object."));
        }
        var snapshot = new PNGridWorldSnapshot(descriptor, palette, blobs, placed, players, meta, shapes, data);
        // A save holds chunks of one format only.
        byte chunkFormat = format == PNGridSaveLimits.LegacyFormat ? PNGridChunkCopy.LegacyFormat : format == PNGridSaveLimits.StackFormat ? PNGridChunkCopy.StackFormat : PNGridChunkCopy.Format;
        if (snapshot.Blobs.Any(x => x[0] != chunkFormat)) throw new FormatException("A format " + format + " grid save holds a chunk of another format.");
        return snapshot;
    }

    // The runs of format 4 into one blob per chunk: every number names a blob, the runs cover the chunks exactly (counted before anything is written) and no blob is left unused.
    private static void ReadRuns(List<byte[]> different, JArray runs, int chunkCount, List<byte[]> into)
    {
        if (runs.Count % 2 != 0) throw new FormatException("The chunks of a grid save are pairs: a blob number and how many chunks have it.");
        var used = new bool[different.Count];
        for (int i = 0; i < runs.Count; i += 2)
        {
            if (runs[i].Type != JTokenType.Integer || runs[i + 1].Type != JTokenType.Integer) throw new FormatException("A chunk run is two integers.");
            long number, run; try { number = (long)runs[i]; run = (long)runs[i + 1]; } catch (OverflowException) { throw new FormatException("A chunk run is out of range."); }
            if (number < 0 || number >= different.Count) throw new FormatException("A chunk run names blob " + number + ", which the save does not hold.");
            if (run < 1 || run > chunkCount - into.Count) throw new FormatException("The chunk runs do not cover the " + chunkCount + " chunks of the world exactly.");
            used[number] = true; for (long k = 0; k < run; k++) into.Add(different[(int)number]);
        }
        if (into.Count != chunkCount) throw new FormatException("The chunk runs do not cover the " + chunkCount + " chunks of the world exactly.");
        if (used.Contains(false)) throw new FormatException("A grid save holds a blob no chunk has.");
    }

    // The save must have been taken from a world of this shape, and every ground it names must be in the world's palette (Docs/GroundSurfacePlan.md 3.4: matched by id, so a game that registers more
    // grounds, or registers them in another order, still loads it). Returns the palette index in `data` of each entry of the save's palette.
    public int[] CheckAgainst(PNGridWorldData data)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (data.Width != Descriptor.Width || data.Depth != Descriptor.Depth || Math.Abs(data.CellSize - Descriptor.CellSize) > 1e-4f) throw new FormatException("The save is of a different world size.");
        var map = new int[Palette.Count];
        for (int i = 0; i < map.Length; i++)
        {
            map[i] = data.GroundIndexOf(Palette[i]);
            if (map[i] < 0) throw new FormatException("The save uses ground " + Palette[i] + ", which this game does not register.");
        }
        return map;
    }

    // The shape index in `data` of each entry of the save's shape palette, matched by id. A shape the world does not have yet is added through `resolve` (its registered geometry); without one, or when the
    // game does not register it, the save is refused naming the shape.
    public int[] ShapeMap(PNGridWorldData data, Func<string, PNGroundShape> resolve = null)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        var map = new int[Shapes.Count];
        for (int i = 0; i < map.Length; i++)
        {
            map[i] = data.ShapeIndexOf(Shapes[i]);
            if (map[i] >= 0) continue;
            var geometry = resolve?.Invoke(Shapes[i]);
            if (geometry == null || geometry.Id != Shapes[i]) throw new FormatException("The save uses ground shape " + Shapes[i] + ", which this game does not register.");
            map[i] = data.AddShape(geometry);
        }
        return map;
    }

    // Restores up to `count` chunks from chunk index `start` (or fewer when `deadline`, a Stopwatch tick count, passes) and returns the next index; the caller loops (over frames, if it likes) until it reaches ChunkCount and then
    // calls Finish. Cells are written straight into the world. A plain blob many chunks have is decoded once.
    public int ApplyChunks(PNGridWorldData data, int start, int count, Func<string, PNGroundShape> resolve = null, long deadline = 0)
    {
        var map = CheckAgainst(data); var shapes = ShapeMap(data, resolve);
        if (start < 0 || count < 0 || start > ChunkCount) throw new ArgumentOutOfRangeException(nameof(start));
        int end = (int)Math.Min(ChunkCount, (long)start + count);
        for (int i = start; i < end; i++)
        {
            if (!plain.TryGetValue(Blobs[i], out var copy) || copy.Counts.Length != data.GroundCellsPerChunk) { copy = PNGridChunkCopy.Decode(Blobs[i], data.GroundPerChunk, i); if (copy.IsPlain) plain[Blobs[i]] = copy; }
            copy.ImportInto(data, i, map, shapes);
            if (deadline != 0 && System.Diagnostics.Stopwatch.GetTimestamp() > deadline) return i + 1;
        }
        return end;
    }
    private readonly Dictionary<byte[], PNGridChunkCopy> plain = new Dictionary<byte[], PNGridChunkCopy>();   // by array, not by content

    // After the last chunk: every multi-cell shape must be whole (clusters may cross chunks, so this is checked once).
    public void Finish(PNGridWorldData data)
    {
        var broken = data.FindBrokenCluster();
        if (broken != null) throw new FormatException("The save holds a broken ground shape: " + broken);
    }

    public void ApplyAll(PNGridWorldData data, Func<string, PNGroundShape> resolve = null) { ApplyChunks(data, 0, ChunkCount, resolve); Finish(data); }
}
