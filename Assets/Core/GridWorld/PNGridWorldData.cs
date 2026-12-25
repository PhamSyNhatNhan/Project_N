using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Cell data of a grid world (Docs/SandboxPlan.md, step G1). Pure C# on purpose: no Unity, no registry, so the smoke suite checks it. The cells are the single truth of the ground:
//     what is solid, how high the floor is and which ground type lies where. What can be walked on, how much room a cell has and what the mesh looks like are derived from them, never stored twice.
//     A world is `Width x Depth` cells of `CellSize` metres (multiples of one chunk of 32 cells). The GROUND is kept on a coarser cell (2 m, so 4x4 navigation cells at 0.5 m) as a stack of layers, each a material
//     with a shape (Docs/GroundSurfacePlan.md GS1); which material a navigation cell has is derived from the layers at its centre.
// VI: Dữ liệu ô của world lưới (SandboxPlan G1). Thuần C#: ô là sự thật duy nhất của nền (đặc, độ cao, loại đất); đi được, khoảng thoáng và mesh đều là dẫn xuất.
public static class PNGridWorldLimits
{
    public const int ChunkCells = 32, MinCells = 32, MaxCells = 10240, ClearanceCap = 8, MaxPalette = 65534, MaxMapIdLength = 128;
    public const float MinCellSize = .25f, MaxCellSize = 1f, GroundMeters = 2f, HeightStep = .25f, WallHeight = 2f;
}

// The one place that says which grid worlds a phone plays (Docs/WorldNavigationPlan.md 6.4), for opening one (PNGridWorldProvider) and for joining one (PNNetworkManager.AcceptGridOffer) alike: up to 2048 cells a side, 1 km of
// half metre cells, the largest a player may choose. The text for players (RefusedKey) names it too.
public static class PNGridPhoneLimits
{
    public const int MaxCells = 2048;
    public const string RefusedKey = "project_n:error.map_too_large_mobile";
    public static bool Fits(PNGridWorldDescriptor world) => world.Width <= MaxCells && world.Depth <= MaxCells;
    public static string Refusal(PNGridWorldDescriptor world) => "Map too large for a mobile device (" + world.Width + " x " + world.Depth + " cells, at most " + MaxCells + " x " + MaxCells + ").";
#if UNITY_5_3_OR_NEWER
    // A check on a PC may stand in for a phone.
    public static bool? Simulated;
    public static bool Refuses(PNGridWorldDescriptor world) => (Simulated ?? UnityEngine.Application.isMobilePlatform) && !Fits(world);
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => Simulated = null;
#endif
}

// An inclusive rectangle of cells.
public readonly struct PNGridRegion
{
    public readonly int X0, Z0, X1, Z1;
    public PNGridRegion(int x0, int z0, int x1, int z1) { X0 = x0; Z0 = z0; X1 = x1; Z1 = z1; }
    public bool IsValid => X1 >= X0 && Z1 >= Z0;
    public int Width => X1 - X0 + 1;
    public int Depth => Z1 - Z0 + 1;
    public static PNGridRegion Cell(int x, int z) => new PNGridRegion(x, z, x, z);
    public PNGridRegion Expand(int cells) => new PNGridRegion(X0 - cells, Z0 - cells, X1 + cells, Z1 + cells);
    public PNGridRegion Clip(int width, int depth) => new PNGridRegion(Math.Max(X0, 0), Math.Max(Z0, 0), Math.Min(X1, width - 1), Math.Min(Z1, depth - 1));
    public bool Contains(int x, int z) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1;
    public override string ToString() => "[" + X0 + "," + Z0 + " .. " + X1 + "," + Z1 + "]";
}

// What a world is made of before it has any content: size, cell size, which map fills it and a seed. Strict JSON, bounded, no unknown fields (it is what a portable provider keeps in a save).
public sealed class PNGridWorldDescriptor
{
    public int Width { get; }
    public int Depth { get; }
    public float CellSize { get; }
    public string Map { get; }
    public long Seed { get; }
    // Optional, never saved: the token of a decoded save waiting in PNGridRestoreStaging. A world created with it is filled from that save instead of by its map (Docs/SandboxPlan.md G7).
    public string Restore { get; }
    // PL9 (Docs/PlaceablePlan.md 3.11): density factors of the map's scatter steps by group (`scatter`: {"group": factor 0-10}); a group not named has factor 1. Optional; absent from the JSON when empty.
    public IReadOnlyDictionary<string, double> ScatterScale { get; }
    public const int MaxScatterGroups = 32;
    public const double MaxScatterScale = 10;
    public double ScaleOf(string group) => group != null && ScatterScale.TryGetValue(group, out var v) ? v : 1;
    public PNGridWorldDescriptor WithRestore(string token) => new PNGridWorldDescriptor(Width, Depth, CellSize, Map, Seed, token, ScatterScale);
    public PNGridWorldDescriptor WithoutRestore() => Restore == null ? this : new PNGridWorldDescriptor(Width, Depth, CellSize, Map, Seed, null, ScatterScale);
    // PL9: the same world with another seed (a run's room: the seed comes from the run).
    public PNGridWorldDescriptor WithSeed(long seed) => new PNGridWorldDescriptor(Width, Depth, CellSize, Map, seed, Restore, ScatterScale);

    public PNGridWorldDescriptor(int width, int depth, float cellSize, string map, long seed, string restore = null, IReadOnlyDictionary<string, double> scatterScale = null)
    {
        if (width < PNGridWorldLimits.MinCells || width > PNGridWorldLimits.MaxCells || width % PNGridWorldLimits.ChunkCells != 0 ||
            depth < PNGridWorldLimits.MinCells || depth > PNGridWorldLimits.MaxCells || depth % PNGridWorldLimits.ChunkCells != 0)
            throw new ArgumentException("A grid world is " + PNGridWorldLimits.MinCells + " to " + PNGridWorldLimits.MaxCells + " cells on a side, in whole chunks of " + PNGridWorldLimits.ChunkCells + ".");
        if (float.IsNaN(cellSize) || float.IsInfinity(cellSize) || cellSize < PNGridWorldLimits.MinCellSize || cellSize > PNGridWorldLimits.MaxCellSize)
            throw new ArgumentException("A cell is " + PNGridWorldLimits.MinCellSize + " to " + PNGridWorldLimits.MaxCellSize + " metres.");
        float factor = PNGridWorldLimits.GroundMeters / cellSize;
        if (Math.Abs(factor - Math.Round(factor)) > 1e-4f || PNGridWorldLimits.ChunkCells % (int)Math.Round(factor) != 0) throw new ArgumentException("The cell size must divide the ground cell (" + PNGridWorldLimits.GroundMeters + " m) evenly, and a chunk hold whole ground cells (.25, .5 or 1 m).");
        if (string.IsNullOrEmpty(map) || map.Length > PNGridWorldLimits.MaxMapIdLength || !EveId.TryParse(map, out _)) throw new ArgumentException("A map id of the form namespace:name is required.");
        if (restore != null && (restore.Length == 0 || restore.Length > 64 || restore.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))) throw new ArgumentException("A restore token is 1 to 64 lowercase hexadecimal characters.");
        var scale = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (scatterScale != null)
        {
            if (scatterScale.Count > MaxScatterGroups) throw new ArgumentException("A world scales at most " + MaxScatterGroups + " scatter groups.");
            foreach (var pair in scatterScale)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Key.Length > 64) throw new ArgumentException("A scatter group is named (1 to 64 characters).");
                if (double.IsNaN(pair.Value) || pair.Value < 0 || pair.Value > MaxScatterScale) throw new ArgumentException("A scatter group factor is 0 to " + MaxScatterScale + ".");
                scale[pair.Key] = pair.Value;
            }
        }
        Width = width; Depth = depth; CellSize = cellSize; Map = map; Seed = seed; Restore = restore; ScatterScale = scale;
    }

    public JObject ToJson()
    {
        var json = new JObject { ["width"] = Width, ["depth"] = Depth, ["cell"] = CellSize, ["map"] = Map, ["seed"] = Seed };
        if (Restore != null) json["restore"] = Restore;
        if (ScatterScale.Count > 0) { var o = new JObject(); foreach (var pair in ScatterScale) o[pair.Key] = pair.Value; json["scatter"] = o; }
        return json;
    }

    public static PNGridWorldDescriptor Parse(JToken token)
    {
        if (!(token is JObject obj)) throw new FormatException("A grid world descriptor is a JSON object.");
        foreach (var property in obj.Properties())
            if (property.Name != "width" && property.Name != "depth" && property.Name != "cell" && property.Name != "map" && property.Name != "seed" && property.Name != "restore" && property.Name != "scatter")
                throw new FormatException("Unknown grid world descriptor field: " + property.Name);
        foreach (var required in new[] { "width", "depth", "cell", "map", "seed" })
            if (obj[required] == null || obj[required].Type == JTokenType.Null) throw new FormatException("Grid world descriptor field missing: " + required);
        if (obj["width"].Type != JTokenType.Integer || obj["depth"].Type != JTokenType.Integer || obj["seed"].Type != JTokenType.Integer ||
            (obj["cell"].Type != JTokenType.Float && obj["cell"].Type != JTokenType.Integer) || obj["map"].Type != JTokenType.String)
            throw new FormatException("Grid world descriptor field has the wrong type.");
        if (obj["restore"] != null && obj["restore"].Type != JTokenType.String) throw new FormatException("Grid world descriptor field has the wrong type.");
        Dictionary<string, double> scale = null;
        if (obj["scatter"] != null)
        {
            if (!(obj["scatter"] is JObject groups)) throw new FormatException("Grid world descriptor field scatter is an object of group factors.");
            scale = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var g in groups.Properties())
            {
                if (g.Value.Type != JTokenType.Integer && g.Value.Type != JTokenType.Float) throw new FormatException("A scatter group factor is a number.");
                scale[g.Name] = (double)g.Value;
            }
        }
        try { return new PNGridWorldDescriptor((int)obj["width"], (int)obj["depth"], (float)obj["cell"], (string)obj["map"], (long)obj["seed"], (string)obj["restore"], scale); }
        catch (ArgumentException error) { throw new FormatException(error.Message); }
        catch (OverflowException error) { throw new FormatException(error.Message); }
    }
}

public sealed class PNGridWorldData
{
    // The derived ground of a navigation cell when no layer covers its centre and the palette has no `project_n:void` to name it (only in worlds built without it, as in pure tests).
    public const ushort NoGround = 0xFFFF;
    private const ushort Mixed = 0xFFFE;
    public int Width { get; }
    public int Depth { get; }
    public float CellSize { get; }
    public long Seed { get; }
    public int ChunksX { get; }
    public int ChunksZ { get; }
    // Navigation cells along one side of a ground cell.
    public int GroundFactor { get; }
    public int GroundColumns { get; }
    public int GroundRows { get; }
    // The ground materials this world uses (Docs/GroundSurfacePlan.md 3.4): append-only while the world lives, at most PNGridWorldLimits.MaxPalette.
    public IReadOnlyList<string> Palette { get; }
    // The palette index of `project_n:void` (how format 1 writes an empty cell), or -1.
    public int VoidIndex { get; private set; }
    // The shapes this world uses: index 0 is always the full square; at most PNGroundLimits.MaxShapePalette.
    public IReadOnlyList<PNGroundShape> Shapes { get; }
    public int SolidCount { get; private set; }

    private readonly List<string> palette;
    private readonly Dictionary<string, int> paletteIndex = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly List<PNGroundShape> shapes = new List<PNGroundShape>();
    // How the cells are kept (Docs/WorldNavigationPlan.md 6.1): everything per chunk. A chunk whose cells are all alike points at arrays every chunk like it SHARES (they are never written); the first change gives it a
    // copy of its own of just the array that changes (`Own*`, noted in `owned`). A world of 5 km that is mostly one ground takes a few MB instead of half a GB, and writing into a shared array would change every such
    // chunk at once: nothing outside the Own* helpers and ImportChunk may write into these arrays.
    [Flags] private enum Owned : byte { Nothing = 0, Starts = 1, Layers = 2, Top = 4, Height = 8, Solid = 16 }
    private const int Shift = 5, Mask = PNGridWorldLimits.ChunkCells - 1;
    private readonly int groundShift;   // GroundFactor is 2, 4 or 8
    private readonly Owned[] owned;
    // Layer stacks: `starts[chunk]` has one entry per ground cell of the chunk plus one; `layers[chunk]` holds the packed layers of its cells one after the other (bottom first).
    private readonly ushort[][] starts;
    private readonly ulong[][] layers;
    // The derived top material per ground cell (Mixed when its navigation cells differ; those are in `mixedTop`, by ground cell of the world).
    private readonly ushort[][] top;
    private readonly Dictionary<int, ushort[]> mixedTop = new Dictionary<int, ushort[]>();
    private readonly short[][] height;
    private readonly byte[][] solid;
    // The shared forms: a floor at 0, no solid cell, one layer (or none) in every ground cell, and per packed layer / per material the arrays of a chunk that has it everywhere.
    private static readonly short[] level = new short[CellsPerChunk];
    private static readonly byte[] open = new byte[CellsPerChunk];
    private static readonly ulong[] noLayers = new ulong[0];
    private readonly ushort[] oneEach, noneEach;
    private readonly Dictionary<ulong, ulong[]> sameLayers = new Dictionary<ulong, ulong[]>();
    private readonly Dictionary<ushort, ushort[]> sameTop = new Dictionary<ushort, ushort[]>();
    // Cells whose floor is not at height 0.
    private int raised;
    private readonly int[] chunkVersion;
    // Content revision per chunk (step G8b): moves by one for every change of a cell OF that chunk (ground, height, solid) and not for the neighbour touch that only makes a mesh rebuild; the chunk channel compares it.
    private readonly int[] chunkRevision;
    private readonly int[] journalFloor;
    private PNGridChunkJournal[] journals;
    // PL7 (Docs/PlaceablePlan.md 3.9): the decor of each chunk (null = none), in the order it was put down.
    private readonly List<PNGridDecor>[] decor;

    public PNGridWorldData(PNGridWorldDescriptor descriptor, IReadOnlyList<string> palette)
    {
        if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
        if (palette == null || palette.Count == 0 || palette.Count > PNGridWorldLimits.MaxPalette) throw new ArgumentException("A world uses 1 to " + PNGridWorldLimits.MaxPalette + " ground types.");
        this.palette = new List<string>(palette.Count);
        foreach (var id in palette)
        {
            if (string.IsNullOrEmpty(id) || paletteIndex.ContainsKey(id)) throw new ArgumentException("The ground palette needs distinct, non-empty ids.");
            paletteIndex[id] = this.palette.Count; this.palette.Add(id);
        }
        Palette = this.palette.AsReadOnly();
        VoidIndex = paletteIndex.TryGetValue(PNGridIds.Void.ToString(), out int v) ? v : -1;
        shapes.Add(PNGroundShape.Square); Shapes = shapes.AsReadOnly();
        Width = descriptor.Width; Depth = descriptor.Depth; CellSize = descriptor.CellSize; Seed = descriptor.Seed;
        ChunksX = Width / PNGridWorldLimits.ChunkCells; ChunksZ = Depth / PNGridWorldLimits.ChunkCells;
        GroundFactor = (int)Math.Round(PNGridWorldLimits.GroundMeters / CellSize);
        while (1 << groundShift < GroundFactor) groundShift++;
        GroundColumns = Width / GroundFactor; GroundRows = Depth / GroundFactor;
        int n = ChunksX * ChunksZ;
        chunkVersion = new int[n]; chunkRevision = new int[n]; journalFloor = new int[n]; loggedAt = new long[n];
        decor = new List<PNGridDecor>[n];
        owned = new Owned[n]; starts = new ushort[n][]; layers = new ulong[n][]; top = new ushort[n][]; height = new short[n][]; solid = new byte[n][];
        noneEach = new ushort[GroundCellsPerChunk + 1]; oneEach = new ushort[GroundCellsPerChunk + 1]; for (int k = 0; k < oneEach.Length; k++) oneEach[k] = (ushort)k;
        // A new world is the first palette entry everywhere (one full square each), or empty when that entry is the void.
        for (int i = 0; i < n; i++) { ShareGround(i, VoidIndex == 0 ? (ulong?)null : PNGroundLayer.Square(0).Pack()); height[i] = level; solid[i] = open; }
    }

    // ---- shared and own arrays ----
    private ushort[] OwnStarts(int c) { if ((owned[c] & Owned.Starts) == 0) { starts[c] = (ushort[])starts[c].Clone(); owned[c] |= Owned.Starts; } return starts[c]; }
    private ulong[] OwnLayers(int c) { if ((owned[c] & Owned.Layers) == 0) { layers[c] = (ulong[])layers[c].Clone(); owned[c] |= Owned.Layers; } return layers[c]; }
    private ushort[] OwnTop(int c) { if ((owned[c] & Owned.Top) == 0) { top[c] = (ushort[])top[c].Clone(); owned[c] |= Owned.Top; } return top[c]; }
    private short[] OwnHeight(int c) { if ((owned[c] & Owned.Height) == 0) { height[c] = (short[])height[c].Clone(); owned[c] |= Owned.Height; } return height[c]; }
    private byte[] OwnSolid(int c) { if ((owned[c] & Owned.Solid) == 0) { solid[c] = (byte[])solid[c].Clone(); owned[c] |= Owned.Solid; } return solid[c]; }
    // The ground of a whole chunk becomes the shared form of one plain square layer in every cell (`packed`), or of nothing.
    private void ShareGround(int c, ulong? packed)
    {
        ushort above = EmptyGround;
        if (packed.HasValue)
        {
            above = PNGroundLayer.Unpack(packed.Value).Material; starts[c] = oneEach;
            if (!sameLayers.TryGetValue(packed.Value, out var all)) { all = new ulong[GroundCellsPerChunk]; for (int k = 0; k < all.Length; k++) all[k] = packed.Value; sameLayers.Add(packed.Value, all); }
            layers[c] = all;
        }
        else { starts[c] = noneEach; layers[c] = noLayers; }
        if (!sameTop.TryGetValue(above, out var tops)) { tops = new ushort[GroundCellsPerChunk]; for (int k = 0; k < tops.Length; k++) tops[k] = above; sameTop.Add(above, tops); }
        if (mixedTop.Count > 0 && (owned[c] & Owned.Top) != 0) for (int k = 0; k < top[c].Length; k++) if (top[c][k] == Mixed) mixedTop.Remove(GroundIndex(c, k));
        top[c] = tops; owned[c] &= ~(Owned.Starts | Owned.Layers | Owned.Top);
    }
    private int GroundIndex(int c, int local) { int g = GroundPerChunk; return (c / ChunksX * g + local / g) * GroundColumns + c % ChunksX * g + local % g; }
    // A chunk may share its ground when every cell has the same single layer and that layer is a plain square of no cluster (such a cell depends on no other cell).
    private static bool IsPlain(ulong packed) { var layer = PNGroundLayer.Unpack(packed); return layer.Shape == 0 && !layer.InCluster; }
    // Two chunks with the same (not null) form hold the same cells: one ground everywhere, a floor at 0, no solid cell, no decor. For whoever keeps something per chunk (a save's blobs): once per form is enough.
    public object PlainForm(int index) => owned[index] == Owned.Nothing && decor[index] == null ? layers[index] : null;
    // The same for the ground alone, whatever stands on it.
    public object PlainGround(int index) => (owned[index] & (Owned.Starts | Owned.Layers | Owned.Top)) == 0 ? layers[index] : null;
    // Chunks that hold arrays of their own (diagnostics).
    public int OwnedChunks { get { int n = 0; foreach (var o in owned) if (o != Owned.Nothing) n++; return n; } }

    public bool InBounds(int x, int z) => x >= 0 && z >= 0 && x < Width && z < Depth;
    private int ChunkOf(int x, int z) => (z >> Shift) * ChunksX + (x >> Shift);
    private static int LocalOf(int x, int z) => ((z & Mask) << Shift) + (x & Mask);
    private void Require(int x, int z) { if (!InBounds(x, z)) throw new ArgumentOutOfRangeException("cell", "Cell (" + x + "," + z + ") is outside the world."); }

    // ---- palettes (Docs/GroundSurfacePlan.md 3.4) ----
    public int GroundIndexOf(string id) => id != null && paletteIndex.TryGetValue(id, out int i) ? i : -1;
    // Adds a material at the end of the palette (or returns its index). The palette only grows while the world lives.
    public int AddGround(string id)
    {
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("A ground id is required.", nameof(id));
        if (paletteIndex.TryGetValue(id, out int found)) return found;
        if (palette.Count >= PNGridWorldLimits.MaxPalette) throw new InvalidOperationException("A world uses at most " + PNGridWorldLimits.MaxPalette + " ground materials.");
        paletteIndex[id] = palette.Count; palette.Add(id);
        if (id == PNGridIds.Void.ToString()) VoidIndex = palette.Count - 1;
        return palette.Count - 1;
    }
    public int ShapeIndexOf(string id) { for (int i = 0; i < shapes.Count; i++) if (shapes[i].Id == id) return i; return -1; }
    // Adds a shape to the world's shape palette (or returns the index of the one with its id, which must be the same geometry object).
    public int AddShape(PNGroundShape shape)
    {
        if (shape == null) throw new ArgumentNullException(nameof(shape));
        int found = ShapeIndexOf(shape.Id);
        if (found >= 0) { if (!ReferenceEquals(shapes[found], shape) && found != 0) throw new InvalidOperationException("The world already has another shape " + shape.Id + "."); return found; }
        if (shapes.Count >= PNGroundLimits.MaxShapePalette) throw new InvalidOperationException("A world uses at most " + PNGroundLimits.MaxShapePalette + " shapes.");
        shapes.Add(shape); return shapes.Count - 1;
    }

    // ---- ground layers (coarse cells; Docs/GroundSurfacePlan.md 3.1) ----
    // What an empty ground cell reads as: the void material when the palette has it, NoGround otherwise.
    public ushort EmptyGround => VoidIndex >= 0 ? (ushort)VoidIndex : NoGround;
    private void RequireGround(int gx, int gz) { if (gx < 0 || gz < 0 || gx >= GroundColumns || gz >= GroundRows) throw new ArgumentOutOfRangeException("ground cell", "Ground cell (" + gx + "," + gz + ") is outside the world."); }
    private void Locate(int gx, int gz, out int chunk, out int local) { int s = Shift - groundShift, m = (1 << s) - 1; chunk = (gz >> s) * ChunksX + (gx >> s); local = ((gz & m) << s) + (gx & m); }

    public int LayerCount(int gx, int gz) { RequireGround(gx, gz); Locate(gx, gz, out int c, out int l); return starts[c][l + 1] - starts[c][l]; }
    public PNGroundLayer Layer(int gx, int gz, int index)
    {
        RequireGround(gx, gz); Locate(gx, gz, out int c, out int l);
        int from = starts[c][l], count = starts[c][l + 1] - from;
        if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index), "Ground cell (" + gx + "," + gz + ") has " + count + " layers.");
        return PNGroundLayer.Unpack(layers[c][from + index]);
    }
    public PNGroundLayer[] Stack(int gx, int gz)
    {
        RequireGround(gx, gz); Locate(gx, gz, out int c, out int l);
        int from = starts[c][l], count = starts[c][l + 1] - from; var result = new PNGroundLayer[count];
        for (int i = 0; i < count; i++) result[i] = PNGroundLayer.Unpack(layers[c][from + i]);
        return result;
    }
    // The variant in force: the pinned one, or the one the world seed gives the cell.
    public int EffectiveVariant(int gx, int gz, int index)
    {
        var layer = Layer(gx, gz, index);
        if (layer.InCluster) throw new InvalidOperationException("A cluster member has no shape of its own; ask its anchor.");
        return layer.Pinned ? Math.Min(layer.Variant, shapes[layer.Shape].Variants - 1) : PNGroundSeed.Variant(Seed, gx, gz, index, shapes[layer.Shape].Variants);
    }

    // The top material of a ground cell as format 1 writes it: the material of its only full-square layer, the void index when it is empty. Throws when the cell holds more than format 1 can say
    // (several layers, a shape, a pinned variant or surface). Saves and the channel use format 2 (GS2); this stays for tools and tests that read the single-material view.
    public ushort GroundCell(int gx, int gz)
    {
        if (TryLegacyGround(gx, gz, out ushort value)) return value;
        throw new InvalidOperationException("Ground cell (" + gx + "," + gz + ") has layers or a shape that the format 1 ground cell cannot hold (GroundSurfacePlan GS2).");
    }
    public bool TryLegacyGround(int gx, int gz, out ushort value)
    {
        RequireGround(gx, gz); Locate(gx, gz, out int c, out int l);
        int from = starts[c][l], count = starts[c][l + 1] - from;
        value = EmptyGround;
        if (count == 0) return VoidIndex >= 0;
        if (count != 1) return false;
        var layer = PNGroundLayer.Unpack(layers[c][from]);
        if (layer != PNGroundLayer.Square(layer.Material)) return false;
        value = layer.Material; return true;
    }
    // The material on top of a ground cell, whatever covers how much of it (the void index or NoGround when empty).
    public ushort TopGround(int gx, int gz) { int n = LayerCount(gx, gz); return n == 0 ? EmptyGround : Layer(gx, gz, n - 1).Material; }

    // The DERIVED ground of a navigation cell (3.2): the material of the highest layer that covers the cell's centre, by the shapes' canonical polygons; EmptyGround when none does.
    // Every reader of "which ground / terrain is here" goes through this (terrain, navigation tags, placement, the map tool).
    public ushort GroundAt(int x, int z)
    {
        Require(x, z);
        ushort value = top[ChunkOf(x, z)][((z & Mask) >> groundShift << Shift - groundShift) + ((x & Mask) >> groundShift)];
        if (value != Mixed) return value;
        return mixedTop[(z / GroundFactor) * GroundColumns + x / GroundFactor][(z % GroundFactor) * GroundFactor + x % GroundFactor];
    }
    // TW4: the same if the top layer of its ground cell were gone (what a dig would lay bare).
    public ushort GroundUnderTop(int x, int z)
    {
        Require(x, z);
        int gx = x / GroundFactor, gz = z / GroundFactor, px = PNGroundLimits.Lattice * (2 * (x % GroundFactor) + 1) / (2 * GroundFactor), pz = PNGroundLimits.Lattice * (2 * (z % GroundFactor) + 1) / (2 * GroundFactor);
        for (int i = LayerCount(gx, gz) - 2; i >= 0; i--) if (Covers(gx, gz, i, px, pz)) return Layer(gx, gz, i).Material;
        return EmptyGround;
    }
    public string GroundId(int x, int z) { ushort g = GroundAt(x, z); return g == NoGround ? PNGridIds.Void.ToString() : Palette[g]; }

    // The ground at an exact POINT (GS3, Docs/GroundSurfacePlan.md 6): the material of the highest layer whose canonical polygon covers the point, in world lattice units (PNGroundLimits.Lattice per ground cell);
    // EmptyGround when none does or the point is outside the world. The fall rule and the terrain barriers read this; the navigation keeps the derived field of the cell centres.
    public ushort GroundAtPoint(long lx, long lz)
    {
        int lattice = PNGroundLimits.Lattice;
        if (lx < 0 || lz < 0) return EmptyGround;
        long gx = lx / lattice, gz = lz / lattice;
        if (gx >= GroundColumns || gz >= GroundRows) return EmptyGround;
        int x = (int)gx, z = (int)gz, px = (int)(lx - gx * lattice), pz = (int)(lz - gz * lattice);
        for (int i = LayerCount(x, z) - 1; i >= 0; i--) if (Covers(x, z, i, px, pz)) return Layer(x, z, i).Material;
        return EmptyGround;
    }
    // The same for a point in metres (floored onto the lattice).
    public ushort GroundAtPoint(double x, double z) => GroundAtPoint(ToLattice(x), ToLattice(z));
    public static long ToLattice(double metres) => (long)Math.Floor(metres / PNGridWorldLimits.GroundMeters * PNGroundLimits.Lattice);
    // True when every layer of the ground cell is a full square outside any cluster (its ground is one material from edge to edge).
    public bool IsPlainGround(int gx, int gz)
    {
        RequireGround(gx, gz); Locate(gx, gz, out int c, out int l);
        for (int i = starts[c][l]; i < starts[c][l + 1]; i++) { var layer = PNGroundLayer.Unpack(layers[c][i]); if (layer.Shape != 0 || layer.InCluster) return false; }
        return true;
    }

    // Legacy single-material write: the cell becomes one full square of `type`, or empty when `type` is the void (Docs/GroundSurfacePlan.md 7: the old Ground edit).
    public void SetGroundCell(int gx, int gz, ushort type)
    {
        RequireGround(gx, gz);
        if (type >= Palette.Count) throw new ArgumentOutOfRangeException(nameof(type), "Ground type is not in the palette.");
        SetStack(gx, gz, type == VoidIndex ? Array.Empty<PNGroundLayer>() : new[] { PNGroundLayer.Square(type) });
    }

    // Replaces the whole stack of a ground cell. The layers may not be cluster members or multi-cell shapes (SetShape places those); the bottom layer is a full square. Clusters the cell belonged to are split first.
    public void SetStack(int gx, int gz, IReadOnlyList<PNGroundLayer> stack)
    {
        RequireGround(gx, gz);
        if (stack == null) throw new ArgumentNullException(nameof(stack));
        CheckStack(stack, "Ground cell (" + gx + "," + gz + ")");
        var current = Stack(gx, gz);
        if (current.Length == stack.Count && current.SequenceEqual(stack)) return;
        var changed = new List<(int, int)>();
        for (int i = 0; i < current.Length; i++) SplitCluster(gx, gz, i, changed);
        Write(gx, gz, stack.ToArray()); changed.Add((gx, gz));
        Rederive(changed);
    }

    // Puts a layer at `index`: replaces the layer there, or adds one on top when `index` is the layer count. A single-cell shape only (SetShape places a multi-cell one).
    public void SetLayer(int gx, int gz, int index, PNGroundLayer layer)
    {
        var current = Stack(gx, gz);
        if (index < 0 || index > current.Length) throw new InvalidOperationException("Ground cell (" + gx + "," + gz + ") has " + current.Length + " layers; a layer goes at 0.." + current.Length + ".");
        if (index == current.Length && current.Length >= PNGroundLimits.MaxLayers) throw new InvalidOperationException("A ground cell holds at most " + PNGroundLimits.MaxLayers + " layers.");
        CheckLayer(layer, index, "Ground cell (" + gx + "," + gz + ")");
        if (index < current.Length && current[index] == layer) return;
        var changed = new List<(int, int)>();
        if (index < current.Length) SplitCluster(gx, gz, index, changed);
        var after = Stack(gx, gz).ToList(); if (index == after.Count) after.Add(layer); else after[index] = layer;
        Write(gx, gz, after.ToArray()); changed.Add((gx, gz));
        Rederive(changed);
    }

    // Removes the layer at `index`; the layers above move down one. The new bottom must be a full square.
    public void RemoveLayer(int gx, int gz, int index)
    {
        var current = Stack(gx, gz);
        if (index < 0 || index >= current.Length) throw new InvalidOperationException("Ground cell (" + gx + "," + gz + ") has no layer " + index + ".");
        if (index == 0 && current.Length > 1 && (current[1].Shape != 0 || current[1].InCluster)) throw new InvalidOperationException("Removing the bottom of ground cell (" + gx + "," + gz + ") would leave a shaped layer at the bottom.");
        var changed = new List<(int, int)>();
        for (int i = index; i < current.Length; i++) SplitCluster(gx, gz, i, changed);
        var after = Stack(gx, gz).ToList(); after.RemoveAt(index);
        if (after.Count > 0 && (after[0].Shape != 0 || after[0].InCluster)) throw new InvalidOperationException("Removing layer " + index + " of ground cell (" + gx + "," + gz + ") would leave a shaped layer at the bottom.");
        Write(gx, gz, after.ToArray()); changed.Add((gx, gz));
        Rederive(changed);
    }

    // Gives the layer at `index` a shape (an index into Shapes). A multi-cell shape makes this cell the anchor (lower-left) of a cluster: every cell of its frame must have a layer at the same index with the
    // same material; those layers become members. Any cluster the touched layers belonged to is split back to squares first. Not on the bottom layer, which stays a full square.
    // `hold` (PL6): 1 holds the shape (auto-shaping leaves it), 0 frees it, -1 keeps what the layer had.
    public void SetShape(int gx, int gz, int index, int shape, int variant, bool pinned, int hold = -1)
    {
        var layer = Layer(gx, gz, index);
        if (shape < 0 || shape >= shapes.Count) throw new ArgumentOutOfRangeException(nameof(shape), "Shape " + shape + " is not in the world's shape palette.");
        var geometry = shapes[shape];
        if (variant < 0 || variant >= geometry.Variants) throw new ArgumentOutOfRangeException(nameof(variant), "Shape " + geometry.Id + " has " + geometry.Variants + " variants.");
        if (index == 0 && shape != 0) throw new InvalidOperationException("The bottom layer of a ground cell is a full square.");
        int sx = geometry.SizeX, sz = geometry.SizeZ;
        if (gx + sx > GroundColumns || gz + sz > GroundRows) throw new InvalidOperationException("Shape " + geometry.Id + " at (" + gx + "," + gz + ") reaches past the world.");
        for (int dz = 0; dz < sz; dz++) for (int dx = 0; dx < sx; dx++)
        {
            if (dx == 0 && dz == 0) continue;
            if (LayerCount(gx + dx, gz + dz) <= index || Layer(gx + dx, gz + dz, index).Material != layer.Material)
                throw new InvalidOperationException("Shape " + geometry.Id + " at (" + gx + "," + gz + ") layer " + index + " needs the same material at layer " + index + " of ground cell (" + (gx + dx) + "," + (gz + dz) + ").");
        }
        bool held = hold < 0 ? layer.Held : hold > 0;
        if (!layer.InCluster && layer.Shape == shape && layer.Pinned == pinned && (!pinned || layer.Variant == variant) && !geometry.IsMultiCell)
        {
            if (layer.Held != held) { ReplaceLayer(gx, gz, index, layer.WithHeld(held)); Rederive(new List<(int, int)> { (gx, gz) }); }
            return;
        }
        var changed = new List<(int, int)>();
        for (int dz = 0; dz < sz; dz++) for (int dx = 0; dx < sx; dx++) SplitCluster(gx + dx, gz + dz, index, changed);
        ReplaceLayer(gx, gz, index, Layer(gx, gz, index).WithShape((byte)shape, (byte)(pinned ? variant : 0), pinned).WithHeld(held)); changed.Add((gx, gz));
        for (int dz = 0; dz < sz; dz++) for (int dx = 0; dx < sx; dx++)
        {
            if (dx == 0 && dz == 0) continue;
            ReplaceLayer(gx + dx, gz + dz, index, Layer(gx + dx, gz + dz, index).AsMember(PNGroundLayer.ClusterOffset(dx, dz))); changed.Add((gx + dx, gz + dz));
        }
        Rederive(changed);
    }

    // Pins a surface of the layer's material (0 = automatic).
    public void SetSurface(int gx, int gz, int index, int surface)
    {
        var layer = Layer(gx, gz, index);
        if (surface < 0 || surface > PNGroundLimits.MaxSurfaces) throw new ArgumentOutOfRangeException(nameof(surface));
        if (layer.Surface == surface) return;
        ReplaceLayer(gx, gz, index, layer.WithSurface((byte)surface));
        Rederive(new List<(int, int)> { (gx, gz) });
    }

    // Where the anchor of the cluster a layer belongs to is, and its shape; false for a layer outside any multi-cell shape.
    public bool TryClusterOf(int gx, int gz, int index, out int ax, out int az, out PNGroundShape shape)
    {
        var layer = Layer(gx, gz, index);
        ax = gx - layer.ClusterDx; az = gz - layer.ClusterDz;
        shape = null;
        if (ax < 0 || az < 0 || LayerCount(ax, az) <= index) return false;
        var anchor = Layer(ax, az, index);
        if (anchor.InCluster) return false;
        shape = shapes[anchor.Shape];
        return shape.IsMultiCell && layer.ClusterDx < shape.SizeX && layer.ClusterDz < shape.SizeZ;
    }

    // Splits the multi-cell shape the layer at `index` belongs to (if any) back to full squares, every cell of its frame.
    private void SplitCluster(int gx, int gz, int index, List<(int, int)> changed)
    {
        if (LayerCount(gx, gz) <= index) return;
        var layer = Layer(gx, gz, index);
        if (!layer.InCluster && !shapes[layer.Shape].IsMultiCell) return;
        if (!TryClusterOf(gx, gz, index, out int ax, out int az, out var shape)) { ReplaceLayer(gx, gz, index, layer.Detached()); changed.Add((gx, gz)); return; }
        for (int dz = 0; dz < shape.SizeZ; dz++) for (int dx = 0; dx < shape.SizeX; dx++)
        {
            int x = ax + dx, z = az + dz;
            if (x >= GroundColumns || z >= GroundRows || LayerCount(x, z) <= index) continue;
            var member = Layer(x, z, index);
            bool belongs = dx == 0 && dz == 0 ? !member.InCluster : member.InCluster && member.ClusterDx == dx && member.ClusterDz == dz;
            if (!belongs) continue;
            ReplaceLayer(x, z, index, member.Detached()); changed.Add((x, z));
        }
    }

    private void CheckStack(IReadOnlyList<PNGroundLayer> stack, string what)
    {
        if (stack.Count > PNGroundLimits.MaxLayers) throw new InvalidOperationException(what + ": a ground cell holds at most " + PNGroundLimits.MaxLayers + " layers.");
        for (int i = 0; i < stack.Count; i++) CheckLayer(stack[i], i, what);
    }
    private void CheckLayer(PNGroundLayer l, int i, string what)
    {
        if (l.Material >= Palette.Count) throw new ArgumentOutOfRangeException("layer", what + ": material " + l.Material + " is not in the palette.");
        if (l.Material == VoidIndex) throw new InvalidOperationException(what + ": " + PNGridIds.Void + " is no layer (an empty cell is nothing).");
        if (l.Shape >= shapes.Count) throw new ArgumentOutOfRangeException("layer", what + ": shape " + l.Shape + " is not in the world's shape palette.");
        if (l.InCluster) throw new InvalidOperationException(what + ": a cluster member is made by SetShape on its anchor.");
        if (shapes[l.Shape].IsMultiCell) throw new InvalidOperationException(what + ": a multi-cell shape is placed with SetShape.");
        if (l.Pinned && l.Variant >= shapes[l.Shape].Variants) throw new ArgumentOutOfRangeException("layer", what + ": shape " + shapes[l.Shape].Id + " has " + shapes[l.Shape].Variants + " variants.");
        if (i == 0 && l.Shape != 0) throw new InvalidOperationException(what + ": the bottom layer is a full square.");
    }

    private void ReplaceLayer(int gx, int gz, int index, PNGroundLayer layer)
    {
        Locate(gx, gz, out int c, out int l);
        ulong packed = layer.Pack(); int at = starts[c][l] + index;
        if (layers[c][at] == packed) return;
        OwnLayers(c)[at] = packed;
        Mutated(c, PNGridJournalKind.Ground, l); TouchGround(gx, gz);
    }

    private void Write(int gx, int gz, PNGroundLayer[] stack)
    {
        Locate(gx, gz, out int c, out int l);
        int from = starts[c][l], count = starts[c][l + 1] - from;
        if (count == stack.Length)
        {
            var own = OwnLayers(c); for (int i = 0; i < count; i++) own[from + i] = stack[i].Pack();
        }
        else
        {
            var s = OwnStarts(c); var old = layers[c]; var next = new ulong[old.Length - count + stack.Length];
            Array.Copy(old, 0, next, 0, from);
            for (int i = 0; i < stack.Length; i++) next[from + i] = stack[i].Pack();
            Array.Copy(old, from + count, next, from + stack.Length, old.Length - from - count);
            layers[c] = next; owned[c] |= Owned.Layers;
            int delta = stack.Length - count; for (int k = l + 1; k < s.Length; k++) s[k] = (ushort)(s[k] + delta);
        }
        Mutated(c, PNGridJournalKind.Ground, l); TouchGround(gx, gz);
    }

    private void TouchGround(int gx, int gz) => Touch(new PNGridRegion(gx * GroundFactor, gz * GroundFactor, (gx + 1) * GroundFactor - 1, (gz + 1) * GroundFactor - 1));

    private void Rederive(List<(int gx, int gz)> cells) { foreach (var (gx, gz) in cells.Distinct()) Derive(gx, gz); }

    // The derived field of one ground cell: per navigation cell, the material of the highest layer covering its centre.
    private void Derive(int gx, int gz)
    {
        int gi = gz * GroundColumns + gx, n = LayerCount(gx, gz), f = GroundFactor;
        if (mixedTop.Count > 0) mixedTop.Remove(gi);
        if (n == 0) { SetTop(gx, gz, EmptyGround); return; }
        var highest = Layer(gx, gz, n - 1);
        if (!highest.InCluster && highest.Shape == 0) { SetTop(gx, gz, highest.Material); return; }
        var cells = new ushort[f * f]; bool same = true;
        for (int lz = 0; lz < f; lz++) for (int lx = 0; lx < f; lx++)
        {
            int px = PNGroundLimits.Lattice * (2 * lx + 1) / (2 * f), pz = PNGroundLimits.Lattice * (2 * lz + 1) / (2 * f);
            ushort value = EmptyGround;
            for (int i = n - 1; i >= 0; i--) if (Covers(gx, gz, i, px, pz)) { value = Layer(gx, gz, i).Material; break; }
            cells[lz * f + lx] = value; if (value != cells[0]) same = false;
        }
        if (same) SetTop(gx, gz, cells[0]);
        else { SetTop(gx, gz, Mixed); mixedTop[gi] = cells; }
    }
    private void SetTop(int gx, int gz, ushort value) { Locate(gx, gz, out int c, out int l); if (top[c][l] != value) OwnTop(c)[l] = value; }

    // True when layer `index` of the ground cell covers the point (lattice units inside the cell).
    public bool Covers(int gx, int gz, int index, int px, int pz)
    {
        var layer = Layer(gx, gz, index);
        if (layer.InCluster)
        {
            if (!TryClusterOf(gx, gz, index, out int ax, out int az, out var shape)) return true;   // a broken cluster reads as a square (never written by this class)
            return shape.Contains(EffectiveVariant(ax, az, index), layer.ClusterDx * PNGroundLimits.Lattice + px, layer.ClusterDz * PNGroundLimits.Lattice + pz);
        }
        if (layer.Shape == 0) return true;
        return shapes[layer.Shape].Contains(EffectiveVariant(gx, gz, index), px, pz);
    }

    // ---- floor height (steps of PNGridWorldLimits.HeightStep) ----
    public short HeightRaw(int x, int z) { Require(x, z); return height[ChunkOf(x, z)][LocalOf(x, z)]; }
    public float Height(int x, int z) => HeightRaw(x, z) * PNGridWorldLimits.HeightStep;
    public void SetHeightRaw(int x, int z, short raw)
    {
        Require(x, z); int c = ChunkOf(x, z), l = LocalOf(x, z); short old = height[c][l]; if (old == raw) return;
        OwnHeight(c)[l] = raw; raised += (raw != 0 ? 1 : 0) - (old != 0 ? 1 : 0); Mutated(c, PNGridJournalKind.Height, l); Touch(PNGridRegion.Cell(x, z));
    }
    // True while every cell is at height 0 (the navigation of the first release only supports a flat floor).
    public bool IsFlat() => raised == 0;

    // ---- solid cells (a wall, a rock, the footprint of something that blocks) ----
    public bool IsSolid(int x, int z) => InBounds(x, z) ? solid[ChunkOf(x, z)][LocalOf(x, z)] != 0 : true;   // the edge of the world is a wall
    public void SetSolid(int x, int z, bool value) { Require(x, z); if (PutSolid(x, z, value)) Touch(PNGridRegion.Cell(x, z)); }
    private bool PutSolid(int x, int z, bool value)
    {
        int c = ChunkOf(x, z), l = LocalOf(x, z); if ((solid[c][l] != 0) == value) return false;
        OwnSolid(c)[l] = value ? (byte)1 : (byte)0; SolidCount += value ? 1 : -1; Mutated(c, PNGridJournalKind.Solid, l); return true;
    }
    public void FillSolid(PNGridRegion region, bool value)
    {
        var r = region.Clip(Width, Depth); if (!r.IsValid) return;
        bool any = false;
        for (int z = r.Z0; z <= r.Z1; z++) for (int x = r.X0; x <= r.X1; x++) any |= PutSolid(x, z, value);
        if (any) Touch(r);
    }

    // Distance in cells (Chebyshev) from this cell to the nearest solid cell or world edge: 0 on a solid cell, 1 beside a wall, and PNGridWorldLimits.ClearanceCap when there is nothing nearer than that.
    // Found when it is asked, ring by ring (there is no field to keep up to date): about a microsecond in the open, and next to nothing where no chunk in reach has a wall of its own.
    public int Clearance(int x, int z)
    {
        if (IsSolid(x, z)) return 0;
        int reach = Math.Min(PNGridWorldLimits.ClearanceCap, Math.Min(Math.Min(x, z), Math.Min(Width - 1 - x, Depth - 1 - z)) + 1);   // an outside cell is solid, so the border row is 1 away from one
        bool walls = false;
        for (int cz = (z - reach + 1) >> Shift; cz <= (z + reach - 1) >> Shift; cz++) for (int cx = (x - reach + 1) >> Shift; cx <= (x + reach - 1) >> Shift; cx++) walls |= (owned[cz * ChunksX + cx] & Owned.Solid) != 0;
        for (int r = 1; walls && r < reach; r++)
        {
            for (int i = -r; i <= r; i++) if (IsSolid(x + i, z - r) || IsSolid(x + i, z + r)) return r;
            for (int i = 1 - r; i < r; i++) if (IsSolid(x - r, z + i) || IsSolid(x + r, z + i)) return r;
        }
        return reach;
    }

    // ---- chunks ----
    public int ChunkIndex(int cx, int cz) { if (cx < 0 || cz < 0 || cx >= ChunksX || cz >= ChunksZ) throw new ArgumentOutOfRangeException("chunk"); return cz * ChunksX + cx; }
    public int ChunkCount => chunkVersion.Length;
    public PNGridRegion ChunkRegion(int cx, int cz)
    {
        ChunkIndex(cx, cz);
        return new PNGridRegion(cx * PNGridWorldLimits.ChunkCells, cz * PNGridWorldLimits.ChunkCells, (cx + 1) * PNGridWorldLimits.ChunkCells - 1, (cz + 1) * PNGridWorldLimits.ChunkCells - 1);
    }
    // ---- chunk copies for a save (Docs/SandboxPlan.md G7) ----
    // Ground cells along one side of a chunk.
    public int GroundPerChunk => PNGridWorldLimits.ChunkCells / GroundFactor;
    public int GroundCellsPerChunk => GroundPerChunk * GroundPerChunk;
    public const int CellsPerChunk = PNGridWorldLimits.ChunkCells * PNGridWorldLimits.ChunkCells;

    // ---- chunk copies (format 2, Docs/GroundSurfacePlan.md GS2) ----
    // The most packed layers one chunk can hold (every ground cell full).
    public int MaxLayersPerChunk => GroundCellsPerChunk * PNGroundLimits.MaxLayers;

    // Copies one chunk (row by row, z then x): the layer count of each ground cell, their packed layers one after the other (bottom first), the floor heights and the solid flags (0 or 1). Returns how many
    // layers were written into `layersOut` (which holds MaxLayersPerChunk). Nothing else is touched.
    public int ExportChunk(int cx, int cz, byte[] countsOut, ulong[] layersOut, short[] heightOut, byte[] solidOut)
    {
        int chunk = ChunkIndex(cx, cz), g = GroundPerChunk, c = PNGridWorldLimits.ChunkCells;
        if (countsOut == null || layersOut == null || heightOut == null || solidOut == null || countsOut.Length != g * g || layersOut.Length < MaxLayersPerChunk || heightOut.Length != c * c || solidOut.Length != c * c)
            throw new ArgumentException("A chunk copy needs arrays of " + g * g + ", at least " + MaxLayersPerChunk + ", " + c * c + " and " + c * c + " entries.");
        var s = starts[chunk];
        for (int i = 0; i < g * g; i++) countsOut[i] = (byte)(s[i + 1] - s[i]);
        int n = s[g * g]; Array.Copy(layers[chunk], 0, layersOut, 0, n);
        Array.Copy(height[chunk], heightOut, c * c); Array.Copy(solid[chunk], solidOut, c * c);
        return n;
    }

    // Replaces one chunk from a copy (a restored save or map, a chunk from the host). `materialMap` / `shapeMap` turn the copy's palette indices into this world's (null = the same palette). `legacy` is a format 1
    // copy: a cell whose only layer is the void becomes empty. Every layer is checked on its own (palettes, bottom square, the void is no layer, a multi-cell shape stays inside the world, at most 8 layers);
    // clusters may cross into chunks not imported yet, so whole clusters are checked by FindBrokenCluster after the last chunk. The chunk's version moves on, so the mesh and any other user rebuild.
    // What is the same all over goes back to the shared form.
    // PL7: the chunk's decor becomes `decorIn` (null = none; checked like AddDecor, each must lie in this chunk).
    public void ImportChunk(int cx, int cz, byte[] countsIn, ulong[] layersIn, int layerCount, short[] heightIn, byte[] solidIn, int[] materialMap = null, int[] shapeMap = null, bool legacy = false, IReadOnlyList<PNGridDecor> decorIn = null)
    {
        int chunk = ChunkIndex(cx, cz), g = GroundPerChunk, c = PNGridWorldLimits.ChunkCells;
        if (countsIn == null || layersIn == null || heightIn == null || solidIn == null || countsIn.Length != g * g || layerCount < 0 || layerCount > layersIn.Length || heightIn.Length != c * c || solidIn.Length != c * c)
            throw new ArgumentException("A chunk copy needs arrays of " + g * g + " counts, its layers, " + c * c + " heights and " + c * c + " solid flags.");
        for (int i = 0; i < solidIn.Length; i++) if (solidIn[i] > 1) throw new FormatException("A solid flag is 0 or 1.");
        var s = new ushort[g * g + 1]; var packed = new List<ulong>(layerCount); int read = 0;
        for (int i = 0; i < g * g; i++)
        {
            int count = countsIn[i];
            if (count > PNGroundLimits.MaxLayers) throw new FormatException("A ground cell holds at most " + PNGroundLimits.MaxLayers + " layers.");
            if (read + count > layerCount) throw new FormatException("A chunk copy has fewer layers than its counts say.");
            int gx = cx * g + i % g, gz = cz * g + i / g;
            var stack = new PNGroundLayer[count];
            for (int k = 0; k < count; k++) stack[k] = MapLayer(Unpacked(layersIn[read + k]), materialMap, shapeMap);
            read += count;
            if (legacy && count == 1 && stack[0].Material == VoidIndex) stack = Array.Empty<PNGroundLayer>();
            CheckImported(gx, gz, stack);
            s[i] = (ushort)packed.Count; foreach (var layer in stack) packed.Add(layer.Pack());
        }
        if (read != layerCount) throw new FormatException("A chunk copy has more layers than its counts say.");
        if (decorIn != null)
        {
            if (decorIn.Count > PNGridDecorLimits.MaxPerChunk) throw new FormatException("A chunk holds at most " + PNGridDecorLimits.MaxPerChunk + " decor.");
            foreach (var d in decorIn) { var why = DecorProblem(d); if (why != null) throw new FormatException(why); if (DecorChunk(d.Px, d.Pz) != chunk) throw new FormatException("A chunk's decor lies outside it."); }
            if (decorIn.Select(d => d.Definition).Distinct(StringComparer.Ordinal).Count() > PNGridDecorLimits.MaxKindsPerChunk) throw new FormatException("A chunk's decor names at most " + PNGridDecorLimits.MaxKindsPerChunk + " kinds.");
        }
        s[g * g] = (ushort)packed.Count;
        bool plain = packed.Count == 0 || packed.Count == g * g && IsPlain(packed[0]);
        for (int i = 0; i < g * g && plain && packed.Count > 0; i++) if (countsIn[i] != 1 || packed[i] != packed[0]) plain = false;
        if (plain) ShareGround(chunk, packed.Count == 0 ? (ulong?)null : packed[0]);
        else { starts[chunk] = s; layers[chunk] = packed.ToArray(); owned[chunk] |= Owned.Starts | Owned.Layers; }
        int solids = 0, raise = 0; for (int i = 0; i < c * c; i++) { solids += solidIn[i]; if (heightIn[i] != 0) raise++; }
        PutFlat(chunk, raise == 0, solids == 0);
        if (raise > 0) { Array.Copy(heightIn, OwnHeight(chunk), c * c); raised += raise; }
        if (solids > 0) { Array.Copy(solidIn, OwnSolid(chunk), c * c); SolidCount += solids; }
        Imported(cx, cz, chunk, decorIn);
    }

    // Takes the floor heights and solid flags of a chunk out of the counts, and gives it the shared arrays where asked.
    private void PutFlat(int chunk, bool shareHeight, bool shareSolid)
    {
        if ((owned[chunk] & Owned.Height) != 0) { foreach (var h in height[chunk]) if (h != 0) raised--; if (shareHeight) { height[chunk] = level; owned[chunk] &= ~Owned.Height; } }
        if ((owned[chunk] & Owned.Solid) != 0) { foreach (var f in solid[chunk]) SolidCount -= f; if (shareSolid) { solid[chunk] = open; owned[chunk] &= ~Owned.Solid; } }
    }
    private void Imported(int cx, int cz, int chunk, IReadOnlyList<PNGridDecor> decorIn)
    {
        int g = GroundPerChunk; bool hadDecor = decor[chunk] != null && decor[chunk].Count > 0;
        decor[chunk] = decorIn != null && decorIn.Count > 0 ? new List<PNGridDecor>(decorIn) : null;
        chunkRevision[chunk]++; journalFloor[chunk] = chunkRevision[chunk];
        Touch(ChunkRegion(cx, cz));
        RederiveAround(cx * g, cz * g, cx * g + g - 1, cz * g + g - 1);
        if (hadDecor || decor[chunk] != null) DecorChanged?.Invoke(chunk);
    }

    // The quick way for a copy that is known to be one plain square layer in every cell (`packed`, null = nothing there), flat, open and without decor (PNGridChunkCopy.IsPlain): the same as ImportChunk of that copy, without looking
    // at its cells. A large world is mostly made of such chunks.
    public void ImportPlainChunk(int cx, int cz, ulong? packed, int[] materialMap = null, int[] shapeMap = null, bool legacy = false)
    {
        int chunk = ChunkIndex(cx, cz);
        if (packed.HasValue)
        {
            var layer = MapLayer(Unpacked(packed.Value), materialMap, shapeMap);
            if (legacy && layer.Material == VoidIndex) packed = null;
            else { CheckImported(cx * GroundPerChunk, cz * GroundPerChunk, new[] { layer }); packed = layer.Pack(); if (!IsPlain(packed.Value)) throw new FormatException("A plain chunk is one square layer."); }
        }
        ShareGround(chunk, packed); PutFlat(chunk, true, true); Imported(cx, cz, chunk, null);
    }

    // ---- decor (PL7, Docs/PlaceablePlan.md 3.9) ----
    // Things only to look at that came with the map (the map tool, a scatter step): no id, no code, not in the placed list, never blocking. Each lies in the chunk of its centre and travels, is saved and
    // is checksummed with that chunk's cells (chunk format 3). Changing the decor of a chunk moves its revision and cuts its journal, so a client gets the whole chunk again. A player's decor is a placed
    // thing instead (it has an id, PNGridPlacements).
    public event Action<int> DecorChanged;
    public int DecorCount { get { int n = 0; foreach (var list in decor) if (list != null) n += list.Count; return n; } }
    public IReadOnlyList<PNGridDecor> DecorOf(int chunk) => (IReadOnlyList<PNGridDecor>)decor[chunk] ?? Array.Empty<PNGridDecor>();
    public IEnumerable<PNGridDecor> AllDecor { get { foreach (var list in decor) if (list != null) foreach (var d in list) yield return d; } }
    // The navigation cell of a fine point, and the chunk holding it (-1 outside the world).
    public (int X, int Z) FineCell(int px, int pz) => ((int)Math.Floor(px * (double)GroundFactor / PNGroundLimits.Lattice), (int)Math.Floor(pz * (double)GroundFactor / PNGroundLimits.Lattice));
    public int DecorChunk(int px, int pz)
    {
        var (x, z) = FineCell(px, pz);
        return InBounds(x, z) ? (z / PNGridWorldLimits.ChunkCells) * ChunksX + x / PNGridWorldLimits.ChunkCells : -1;
    }
    // The fine tick of a chunk's lower corner (exact: a chunk is a whole number of ground cells).
    public int ChunkOriginTicks(int chunkCoordinate) => chunkCoordinate * PNGridWorldLimits.ChunkCells * PNGroundLimits.Lattice / GroundFactor;
    public int ChunkSpanTicks => PNGridWorldLimits.ChunkCells * PNGroundLimits.Lattice / GroundFactor;
    private string DecorProblem(in PNGridDecor d)
    {
        if (!PNGridDecor.ValidId(d.Definition)) return "A decor names a placeable id of at most " + PNGridDecorLimits.IdChars + " characters.";
        if (d.Style > PNGridDecorLimits.MaxStyle || d.Direction > 3) return "A decor's style is 0 to " + PNGridDecorLimits.MaxStyle + " and its direction 0 to 3.";
        if (Math.Abs((int)d.Lift) > PNGridDecorLimits.MaxLiftCentimetres) return "A decor is lifted at most " + PNGridDecorLimits.MaxLiftCentimetres + " cm up or down.";
        if (DecorChunk(d.Px, d.Pz) < 0) return "A decor lies outside the world.";
        return null;
    }
    // Adds a decor to the chunk of its centre; false (with the reason) when it is malformed, outside the world, or the chunk is full.
    public bool AddDecor(PNGridDecor item, out string reason)
    {
        reason = DecorProblem(item); if (reason != null) return false;
        int chunk = DecorChunk(item.Px, item.Pz); var list = decor[chunk];
        if (list != null && list.Count >= PNGridDecorLimits.MaxPerChunk) { reason = "A chunk holds at most " + PNGridDecorLimits.MaxPerChunk + " decor."; return false; }
        if (list != null && list.Count(d => d.Definition == item.Definition) == 0 && list.Select(d => d.Definition).Distinct(StringComparer.Ordinal).Count() >= PNGridDecorLimits.MaxKindsPerChunk)
        { reason = "A chunk's decor names at most " + PNGridDecorLimits.MaxKindsPerChunk + " kinds."; return false; }
        (decor[chunk] ?? (decor[chunk] = new List<PNGridDecor>())).Add(item);
        DecorMutated(chunk); return true;
    }
    // Takes one decor away (the last one equal to `item`); false when there is none.
    public bool RemoveDecor(PNGridDecor item)
    {
        int chunk = DecorChunk(item.Px, item.Pz); if (chunk < 0) return false;
        var list = decor[chunk]; if (list == null) return false;
        int at = list.LastIndexOf(item); if (at < 0) return false;
        list.RemoveAt(at); if (list.Count == 0) decor[chunk] = null;
        DecorMutated(chunk); return true;
    }
    private void DecorMutated(int chunk)
    {
        chunkRevision[chunk]++; journalFloor[chunk] = chunkRevision[chunk]; Changed(chunk);
        DecorChanged?.Invoke(chunk);
    }

    // A format 1 copy (one ground value per ground cell, an index into the same palette): each becomes one full square, the void an empty cell.
    public void ImportChunk(int cx, int cz, ushort[] groundIn, short[] heightIn, byte[] solidIn)
    {
        int g = GroundPerChunk;
        if (groundIn == null || groundIn.Length != g * g) throw new ArgumentException("A format 1 chunk copy needs " + g * g + " ground values.");
        var counts = new byte[g * g]; var packed = new ulong[g * g];
        for (int i = 0; i < g * g; i++)
        {
            if (groundIn[i] >= Palette.Count) throw new FormatException("Ground type " + groundIn[i] + " is not in the palette.");
            counts[i] = 1; packed[i] = PNGroundLayer.Square(groundIn[i]).Pack();
        }
        ImportChunk(cx, cz, counts, packed, g * g, heightIn, solidIn, null, null, true);
    }

    // Writes the whole stack of one ground cell as a copy holds it (a chunk delta from the host): checked layer by layer like ImportChunk, clusters are taken as they come (no split). Journaled like any change.
    public void ReplicaStack(int gx, int gz, IReadOnlyList<PNGroundLayer> stack)
    {
        RequireGround(gx, gz);
        if (stack == null) throw new ArgumentNullException(nameof(stack));
        if (stack.Count > PNGroundLimits.MaxLayers) throw new FormatException("A ground cell holds at most " + PNGroundLimits.MaxLayers + " layers.");
        var copy = stack.ToArray(); CheckImported(gx, gz, copy);
        var current = Stack(gx, gz);
        if (current.Length == copy.Length && current.SequenceEqual(copy)) return;
        Write(gx, gz, copy);
        RederiveAround(gx, gz, gx, gz);
    }

    // A packed layer from a copy; bad bits are a format error, not an argument error.
    public static PNGroundLayer Unpacked(ulong bits)
    {
        try { return PNGroundLayer.Unpack(bits); }
        catch (ArgumentException error) { throw new FormatException("A packed ground layer is invalid: " + error.Message); }
    }

    private PNGroundLayer MapLayer(PNGroundLayer layer, int[] materialMap, int[] shapeMap)
    {
        int material = layer.Material, shape = layer.Shape;
        if (materialMap != null) { if (material >= materialMap.Length) throw new FormatException("A chunk copy names material " + material + ", which is not in its palette."); material = materialMap[material]; }
        if (shapeMap != null) { if (shape >= shapeMap.Length) throw new FormatException("A chunk copy names shape " + shape + ", which is not in its shape palette."); shape = shapeMap[shape]; }
        if (material < 0 || material >= Palette.Count) throw new FormatException("Material " + material + " is not in the palette.");
        if (shape < 0 || shape >= shapes.Count) throw new FormatException("Shape " + shape + " is not in the world's shape palette.");
        return new PNGroundLayer((ushort)material, (byte)shape, layer.Variant, layer.Pinned, layer.Surface, layer.Cluster, layer.Held);
    }

    // The checks a copied stack must pass on its own; the rest of a cluster may not be there yet.
    private void CheckImported(int gx, int gz, PNGroundLayer[] stack)
    {
        string what = "Ground cell (" + gx + "," + gz + ")";
        for (int i = 0; i < stack.Length; i++)
        {
            var l = stack[i];
            if (l.Material == VoidIndex) throw new FormatException(what + ": " + PNGridIds.Void + " is no layer.");
            if (i == 0 && (l.Shape != 0 || l.InCluster)) throw new FormatException(what + ": the bottom layer is a full square.");
            if (l.InCluster && l.Shape != 0) throw new FormatException(what + ": a cluster member has no shape of its own.");
            if (l.InCluster && (gx - l.ClusterDx < 0 || gz - l.ClusterDz < 0)) throw new FormatException(what + ": a cluster member points outside the world.");
            var shape = shapes[l.Shape];
            if (l.Pinned && l.Variant >= shape.Variants) throw new FormatException(what + ": shape " + shape.Id + " has " + shape.Variants + " variants.");
            if (shape.IsMultiCell && (gx + shape.SizeX > GroundColumns || gz + shape.SizeZ > GroundRows)) throw new FormatException(what + ": shape " + shape.Id + " reaches past the world.");
        }
    }

    // Derives the ground cells of a rectangle again, and the cells a cluster anchored inside it can reach (MaxShapeCells - 1 further along x and z).
    private void RederiveAround(int gx0, int gz0, int gx1, int gz1)
    {
        int reach = PNGroundLimits.MaxShapeCells - 1;
        int x1 = Math.Min(GroundColumns - 1, gx1 + reach), z1 = Math.Min(GroundRows - 1, gz1 + reach);
        int g = GroundPerChunk;
        for (int cz = gz0 / g; cz <= z1 / g; cz++) for (int cx = gx0 / g; cx <= x1 / g; cx++)
        {
            if ((owned[cz * ChunksX + cx] & (Owned.Starts | Owned.Layers | Owned.Top)) == 0) continue;   // plain squares: what is on top depends on nothing beside them and is right already
            for (int gz = Math.Max(gz0, cz * g); gz <= Math.Min(z1, cz * g + g - 1); gz++) for (int gx = Math.Max(gx0, cx * g); gx <= Math.Min(x1, cx * g + g - 1); gx++) Derive(gx, gz);
        }
        if (x1 > gx1 || z1 > gz1) Touch(new PNGridRegion(gx0 * GroundFactor, gz0 * GroundFactor, (x1 + 1) * GroundFactor - 1, (z1 + 1) * GroundFactor - 1));
    }

    // The first broken multi-cell shape of the world (a member without its anchor, an anchor missing a member), or null. A loaded save or map runs it after its last chunk.
    public string FindBrokenCluster()
    {
        int g = GroundPerChunk;
        for (int chunk = 0; chunk < layers.Length; chunk++)
        {
            // most chunks hold squares only: nothing to look at (a member has cluster bits, an anchor a shape that is not the square)
            if ((owned[chunk] & Owned.Layers) == 0) continue;
            bool any = false; var list = layers[chunk];
            for (int i = 0; i < list.Length && !any; i++) if ((list[i] >> 16 & 0xFF) != 0 || (list[i] >> 33) != 0) any = true;
            if (!any) continue;
            int cx = chunk % ChunksX, cz = chunk / ChunksX;
            for (int gz = cz * g; gz < cz * g + g; gz++) for (int gx = cx * g; gx < cx * g + g; gx++)
            {
                var why = BrokenAt(gx, gz);
                if (why != null) return why;
            }
        }
        return null;
    }

    private string BrokenAt(int gx, int gz)
    {
        {
            int n = LayerCount(gx, gz);
            for (int i = 0; i < n; i++)
            {
                var layer = Layer(gx, gz, i);
                if (layer.InCluster)
                {
                    if (!TryClusterOf(gx, gz, i, out int ax, out int az, out _) || Layer(ax, az, i).Material != layer.Material) return "Ground cell (" + gx + "," + gz + ") layer " + i + " belongs to no multi-cell shape.";
                    continue;
                }
                var shape = shapes[layer.Shape];
                if (!shape.IsMultiCell) continue;
                for (int dz = 0; dz < shape.SizeZ; dz++) for (int dx = 0; dx < shape.SizeX; dx++)
                {
                    if ((dx | dz) == 0) continue;
                    int x = gx + dx, z = gz + dz;
                    if (LayerCount(x, z) <= i) return "Shape " + shape.Id + " at (" + gx + "," + gz + ") misses ground cell (" + x + "," + z + ").";
                    var member = Layer(x, z, i);
                    if (!member.InCluster || member.ClusterDx != dx || member.ClusterDz != dz || member.Material != layer.Material) return "Shape " + shape.Id + " at (" + gx + "," + gz + ") misses ground cell (" + x + "," + z + ").";
                }
            }
        }
        return null;
    }

    // Every user of the data (the mesh, a save, the network) keeps the version it last used per chunk and compares it with this; nobody has to coordinate who clears a dirty flag.
    public int ChunkVersion(int cx, int cz) => chunkVersion[ChunkIndex(cx, cz)];
    public int ChunkVersionAt(int index) => chunkVersion[index];

    // ---- content revision and the journal of changed cells (G8b) ----
    // Revision of the CONTENT of a chunk (what `ExportChunk` returns). Two reads with the same revision see the same cells.
    public int ChunkRevisionAt(int index) => chunkRevision[index];
    // The oldest revision a delta may start from (a whole-chunk import cuts the journal).
    public int JournalFloorAt(int index) => journalFloor[index];
    // Starts recording which cells change (the host does it when the first client subscribes). Changes before this call are not in the journal, so a delta never reaches back past it.
    public void EnableJournal()
    {
        if (journals != null) return;
        journals = new PNGridChunkJournal[chunkVersion.Length];
        for (int i = 0; i < chunkRevision.Length; i++) journalFloor[i] = chunkRevision[i];
    }
    public bool JournalEnabled => journals != null;
    // True when the journal holds every change from revision `from` (exclusive) up to the current one.
    public bool JournalCovers(int index, int from) => journals != null && from >= journalFloor[index] && from <= chunkRevision[index] && chunkRevision[index] - from <= PNGridChunkJournal.Capacity;
    // The distinct changed cells after revision `from`, as (kind, local index) keys sorted; empty when the journal does not cover.
    public bool TryChangedCells(int index, int from, List<int> keys)
    {
        keys.Clear();
        if (!JournalCovers(index, from)) return false;
        var journal = journals[index];
        for (int r = from + 1; r <= chunkRevision[index]; r++) keys.Add(journal.At(r));
        keys.Sort();
        int w = 0;
        for (int i = 0; i < keys.Count; i++) if (i == 0 || keys[i] != keys[i - 1]) keys[w++] = keys[i];
        keys.RemoveRange(w, keys.Count - w);
        return true;
    }
    // ---- holding updates back while a batch of edits is being applied (G8b) ----
    private int settleDepth; private long settleSince;
    // The edit gateway calls these: updates to clients wait (for at most PNGridChunkLimits.SettleSeconds) while edits are queued or a group is open, so a blast reaches them in one piece.
    public void BeginSettle() { if (settleDepth++ == 0) settleSince = System.Diagnostics.Stopwatch.GetTimestamp(); }
    public void EndSettle() { if (settleDepth > 0) settleDepth--; }
    public bool Settling => settleDepth > 0;
    public bool HoldsUpdates(long now) => settleDepth > 0 && now - settleSince < (long)(PNGridChunkLimits.SettleSeconds * System.Diagnostics.Stopwatch.Frequency);

    private void Mutated(int chunk, PNGridJournalKind kind, int local)
    {
        int revision = ++chunkRevision[chunk];
        if (journals == null) return;
        (journals[chunk] ?? (journals[chunk] = new PNGridChunkJournal())).Set(revision, PNGridChunkJournal.Key(kind, local));
    }

    // A change to a cell also changes the chunks beside it (a wall mesh looks at its neighbours), so the region is grown by one cell.
    private void Touch(PNGridRegion region)
    {
        var r = region.Expand(1).Clip(Width, Depth); if (!r.IsValid) return;
        int c = PNGridWorldLimits.ChunkCells;
        for (int cz = r.Z0 / c; cz <= r.Z1 / c; cz++) for (int cx = r.X0 / c; cx <= r.X1 / c; cx++) Changed(cz * ChunksX + cx);
    }

    // ---- which chunks changed (Docs/WorldNavigationPlan.md 6.2) ----
    // A user that looks after every chunk (a save, the sender of a client) reads this log instead of comparing the version of a hundred thousand chunks each time. It holds the last LogSize entries; an entry is left out when
    // the same chunk is already in it and nobody has read that far yet, so a blast in one chunk is one entry.
    public const int LogSize = 8192;
    private readonly int[] log = new int[LogSize];
    private readonly long[] loggedAt;
    private long logged, readTo;
    private void Changed(int chunk)
    {
        chunkVersion[chunk]++; if (loggedAt[chunk] > readTo) return;
        log[(int)(logged % LogSize)] = chunk; loggedAt[chunk] = ++logged;
    }
    // Adds the chunks whose version moved since `cursor` (a chunk may come more than once) and moves the cursor to now. False when that is further back than the log reaches, or for a new cursor (-1): every chunk may have changed.
    public bool TakeChanges(ref long cursor, List<int> into)
    {
        long from = cursor; cursor = readTo = logged; if (from < 0 || logged - from > LogSize) return false;
        for (long n = from; n < logged; n++) into.Add(log[(int)(n % LogSize)]);
        return true;
    }
    public bool HasChanges(long cursor) => cursor < logged;
}

public enum PNGridJournalKind : byte { Solid = 0, Ground = 1, Height = 2 }

// The last cells that changed in one chunk, a ring of PNGridChunkJournal.Capacity entries indexed by revision. Each entry is a key (kind and local index); the value is read from the world when a delta is built.
public sealed class PNGridChunkJournal
{
    public const int Capacity = 256;
    private readonly int[] keys = new int[Capacity];
    public static int Key(PNGridJournalKind kind, int local) => (int)kind << 16 | local;
    public static PNGridJournalKind KindOf(int key) => (PNGridJournalKind)(key >> 16);
    public static int LocalOf(int key) => key & 0xffff;
    public void Set(int revision, int key) => keys[revision & (Capacity - 1)] = key;
    public int At(int revision) => keys[revision & (Capacity - 1)];
}
