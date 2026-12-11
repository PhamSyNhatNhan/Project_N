using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: A stamp (Docs/SandboxPlan.md, step G9): a piece of map that can be put down again, in the same cell form as the world (ground layer stacks with materials and shapes by NAME, floor heights, solid flags)
//     plus the placed things inside it. Corner and size are multiples of the 2 m ground cell, at most 128 x 128 cells. A map file and a stamp use the same kinds of data, so the generator and the tool share it. Pure C#.
//     Format 2 (Docs/GroundSurfacePlan.md GS2) holds each ground cell's layer stack and a shape palette; a format 1 stamp (one ground type per ground cell) is still read: the void becomes an empty cell, any
//     other type one full square.
// VI: Mẩu map: một mảnh map đặt lại được, cùng dạng ô như world (chồng lớp đất, vật liệu và hình theo TÊN, độ cao, ô đặc) cùng các vật đặt bên trong. Format 2 giữ chồng lớp; format 1 vẫn đọc được.
// PL2: Fine is a small thing's centre in ticks from the stamp's corner (`px`, `pz`); null for a thing on cells.
// PL7: a decor (a placeable with `decor: true`) is a thing with Fine set and its Lift (centimetres); pasting puts it back into the decor list.
public sealed class PNStampThing { public string Definition; public int X, Z, Direction; public (int X, int Z)? Fine; public int Style; public int Lift; }

public sealed class PNGridStamp
{
    public const int MaxSide = 128, Format = 2, LegacyFormat = 1, MaxThings = 4096;
    public int Width { get; }
    public int Depth { get; }
    public int GroundFactor { get; }
    public IReadOnlyList<string> Palette { get; }
    // Shape ids; index 0 is always the full square.
    public IReadOnlyList<string> Shapes { get; }
    public IReadOnlyList<PNStampThing> Things { get; }
    private readonly PNGroundLayer[][] stacks;   // ground cells (Width / GroundFactor x Depth / GroundFactor), bottom first; materials and shapes index this stamp's palettes
    private readonly short[] height;
    private readonly byte[] solid;

    // Format 1 form: one ground type per ground cell (the void's index, when the palette has the void, is an empty cell).
    public PNGridStamp(int width, int depth, int groundFactor, IReadOnlyList<string> palette, ushort[] ground, short[] height, byte[] solid, IReadOnlyList<PNStampThing> things)
        : this(width, depth, groundFactor, palette, new[] { PNGroundShape.SquareId }, Legacy(palette, ground), height, solid, things) { }

    public PNGridStamp(int width, int depth, int groundFactor, IReadOnlyList<string> palette, IReadOnlyList<string> shapes, PNGroundLayer[][] stacks, short[] height, byte[] solid, IReadOnlyList<PNStampThing> things)
    {
        if (groundFactor < 1 || width < groundFactor || depth < groundFactor || width > MaxSide || depth > MaxSide || width % groundFactor != 0 || depth % groundFactor != 0) throw new FormatException("A stamp is a whole number of ground cells, at most " + MaxSide + " cells on a side.");
        if (palette == null || palette.Count == 0 || palette.Count > PNGridWorldLimits.MaxPalette || palette.Any(string.IsNullOrEmpty) || palette.Distinct(StringComparer.Ordinal).Count() != palette.Count) throw new FormatException("A stamp needs distinct ground names.");
        if (shapes == null || shapes.Count == 0 || shapes.Count > PNGroundLimits.MaxShapePalette || shapes[0] != PNGroundShape.SquareId || shapes.Any(string.IsNullOrEmpty) || shapes.Distinct(StringComparer.Ordinal).Count() != shapes.Count) throw new FormatException("A stamp needs distinct shape names, the square first.");
        int gw = width / groundFactor, gd = depth / groundFactor, gc = gw * gd;
        if (stacks == null || height == null || solid == null || stacks.Length != gc || height.Length != width * depth || solid.Length != width * depth) throw new FormatException("A stamp's arrays do not match its size.");
        var copy = new PNGroundLayer[gc][];
        for (int i = 0; i < gc; i++)
        {
            var stack = stacks[i] ?? throw new FormatException("A stamp's ground cell has no stack.");
            if (stack.Length > PNGroundLimits.MaxLayers) throw new FormatException("A ground cell holds at most " + PNGroundLimits.MaxLayers + " layers.");
            for (int k = 0; k < stack.Length; k++)
            {
                var l = stack[k];
                if (l.Material >= palette.Count) throw new FormatException("A stamp's ground type is not in its palette.");
                if (l.Shape >= shapes.Count) throw new FormatException("A stamp's shape is not in its shape palette.");
                if (k == 0 && (l.Shape != 0 || l.InCluster)) throw new FormatException("The bottom layer of a ground cell is a full square.");
                if (l.InCluster && (l.Shape != 0 || i % gw - l.ClusterDx < 0 || i / gw - l.ClusterDz < 0)) throw new FormatException("A stamp's cluster member points outside the stamp.");
            }
            copy[i] = (PNGroundLayer[])stack.Clone();
        }
        if (solid.Any(x => x > 1)) throw new FormatException("A solid flag is 0 or 1.");
        things = things ?? Array.Empty<PNStampThing>();
        if (things.Count > MaxThings) throw new FormatException("A stamp holds at most " + MaxThings + " things.");
        foreach (var t in things)
            if (t == null || string.IsNullOrEmpty(t.Definition) || t.Definition.Length > PNPlaceableLimits.MaxText || t.X < 0 || t.Z < 0 || t.X >= width || t.Z >= depth || t.Direction < 0 || t.Direction > 3 || Math.Abs(t.Lift) > PNGridDecorLimits.MaxLiftCentimetres || t.Lift != 0 && t.Fine == null ||
                t.Fine != null && (t.Fine.Value.X < 0 || t.Fine.Value.Z < 0 || t.Fine.Value.X > (long)width * PNPlacementFine.Lattice / groundFactor || t.Fine.Value.Z > (long)depth * PNPlacementFine.Lattice / groundFactor) || !PNGridPlacements.StyleOk(t.Style)) throw new FormatException("A stamp's thing is invalid.");
        Width = width; Depth = depth; GroundFactor = groundFactor; Palette = Array.AsReadOnly(palette.ToArray()); Shapes = Array.AsReadOnly(shapes.ToArray());
        this.stacks = copy; this.height = (short[])height.Clone(); this.solid = (byte[])solid.Clone(); Things = Array.AsReadOnly(things.ToArray());
    }

    private static PNGroundLayer[][] Legacy(IReadOnlyList<string> palette, ushort[] ground)
    {
        if (ground == null || palette == null) throw new FormatException("A stamp's arrays do not match its size.");
        string voidId = PNGridIds.Void.ToString();
        var stacks = new PNGroundLayer[ground.Length][];
        for (int i = 0; i < ground.Length; i++)
        {
            if (ground[i] >= palette.Count) throw new FormatException("A stamp's ground type is not in its palette.");
            stacks[i] = palette[ground[i]] == voidId ? new PNGroundLayer[0] : new[] { PNGroundLayer.Square(ground[i]) };
        }
        return stacks;
    }

    private int GroundColumns => Width / GroundFactor;
    public IReadOnlyList<PNGroundLayer> StackAt(int gx, int gz) => stacks[gz * GroundColumns + gx];
    // The material on top of a ground cell, in this stamp's palette (the void's index, or PNGridWorldData.NoGround, when it is empty).
    public ushort GroundAt(int gx, int gz)
    {
        var stack = stacks[gz * GroundColumns + gx];
        if (stack.Length > 0) return stack[stack.Length - 1].Material;
        int v = Palette.ToList().IndexOf(PNGridIds.Void.ToString());
        return v >= 0 ? (ushort)v : PNGridWorldData.NoGround;
    }
    public short HeightAt(int x, int z) => height[z * Width + x];
    public bool SolidAt(int x, int z) => solid[z * Width + x] != 0;
    // True when a layer of the stamp is a multi-cell shape or a member of one (Paste places those on their anchors).
    public bool HasClusters(IReadOnlyList<PNGroundShape> worldShapes, int[] shapeMap) => stacks.Any(s => s.Any(l => l.InCluster || worldShapes[shapeMap[l.Shape]].IsMultiCell));

    // Index of each of this stamp's ground names in `palette` (the world's); a name the world does not have is refused.
    public int[] PaletteMap(IReadOnlyList<string> palette)
    {
        var map = new int[Palette.Count];
        for (int i = 0; i < map.Length; i++)
        {
            int at = -1; for (int j = 0; j < palette.Count; j++) if (palette[j] == Palette[i]) { at = j; break; }
            if (at < 0) throw new InvalidOperationException("The world has no ground type " + Palette[i] + ".");
            map[i] = at;
        }
        return map;
    }
    // Index of each of this stamp's shapes in the world's shape palette; a shape the world does not have is refused.
    public int[] ShapeMap(IReadOnlyList<PNGroundShape> shapes)
    {
        var map = new int[Shapes.Count];
        for (int i = 0; i < map.Length; i++)
        {
            int at = -1; for (int j = 0; j < shapes.Count; j++) if (shapes[j].Id == Shapes[i]) { at = j; break; }
            if (at < 0) throw new InvalidOperationException("The world has no ground shape " + Shapes[i] + ".");
            map[i] = at;
        }
        return map;
    }
    // A ground cell's stack in the world's numbering.
    public PNGroundLayer[] MappedStack(int gx, int gz, int[] paletteMap, int[] shapeMap)
    {
        var stack = stacks[gz * GroundColumns + gx]; var mapped = new PNGroundLayer[stack.Length];
        for (int k = 0; k < stack.Length; k++)
        {
            var l = stack[k];
            mapped[k] = new PNGroundLayer((ushort)paletteMap[l.Material], (byte)shapeMap[l.Shape], l.Variant, l.Pinned, l.Surface, l.Cluster, l.Held);
        }
        return mapped;
    }

    public static PNGridStamp Capture(PNGridWorldData data, PNGridPlacements placements, PNGridRegion region)
    {
        int f = data.GroundFactor;
        if (!region.IsValid || region.X0 % f != 0 || region.Z0 % f != 0 || region.Width % f != 0 || region.Depth % f != 0) throw new InvalidOperationException("A stamp is copied in whole ground cells (" + f + " cells).");
        if (region.Width > MaxSide || region.Depth > MaxSide) throw new InvalidOperationException("A stamp is at most " + MaxSide + " cells on a side.");
        int w = region.Width, d = region.Depth, gw = w / f, gd = d / f, gx0 = region.X0 / f, gz0 = region.Z0 / f;
        var stacks = new PNGroundLayer[gw * gd][]; var height = new short[w * d]; var solid = new byte[w * d];
        for (int gz = 0; gz < gd; gz++) for (int gx = 0; gx < gw; gx++)
        {
            var stack = data.Stack(gx0 + gx, gz0 + gz);
            // a multi-cell shape is copied whole or not at all
            foreach (var l in stack)
            {
                if (l.InCluster && (gx - l.ClusterDx < 0 || gz - l.ClusterDz < 0)) throw new InvalidOperationException("The region cuts through a multi-cell ground shape at ground cell (" + (gx0 + gx) + "," + (gz0 + gz) + ").");
                if (!l.InCluster && (gx + data.Shapes[l.Shape].SizeX > gw || gz + data.Shapes[l.Shape].SizeZ > gd)) throw new InvalidOperationException("The region cuts through the ground shape " + data.Shapes[l.Shape].Id + " at ground cell (" + (gx0 + gx) + "," + (gz0 + gz) + ").");
            }
            stacks[gz * gw + gx] = stack.ToArray();
        }
        // the stamp names only the shapes it uses (the square first), so it pastes into any world that has those
        var used = new List<int> { 0 }; var remap = new Dictionary<int, int> { [0] = 0 };
        foreach (var stack in stacks) foreach (var l in stack) if (!remap.ContainsKey(l.Shape)) { remap[l.Shape] = used.Count; used.Add(l.Shape); }
        foreach (var stack in stacks) for (int k = 0; k < stack.Length; k++) { var l = stack[k]; stack[k] = new PNGroundLayer(l.Material, (byte)remap[l.Shape], l.Variant, l.Pinned, l.Surface, l.Cluster, l.Held); }
        for (int z = 0; z < d; z++) for (int x = 0; x < w; x++)
        { height[z * w + x] = data.HeightRaw(region.X0 + x, region.Z0 + z); solid[z * w + x] = data.IsSolid(region.X0 + x, region.Z0 + z) ? (byte)1 : (byte)0; }
        var things = new List<PNStampThing>();
        foreach (var t in placements.InRegion(region).OrderBy(x => x.Id))
        {
            if (t.X < region.X0 || t.Z < region.Z0 || t.X + t.CellsX - 1 > region.X1 || t.Z + t.CellsZ - 1 > region.Z1) throw new InvalidOperationException("The region cuts through a " + t.Definition.Id + ".");
            things.Add(new PNStampThing { Definition = t.Definition.Id.ToString(), X = t.X - region.X0, Z = t.Z - region.Z0, Direction = t.Direction,
                Fine = t.Fine == null ? ((int, int)?)null : (t.Fine.Value.X - (int)((long)region.X0 * PNPlacementFine.Lattice / f), t.Fine.Value.Z - (int)((long)region.Z0 * PNPlacementFine.Lattice / f)), Style = t.Style });
        }
        // PL7: the map's decor whose centre lies in the region
        int ox = (int)((long)region.X0 * PNPlacementFine.Lattice / f), oz = (int)((long)region.Z0 * PNPlacementFine.Lattice / f);
        foreach (var decor in data.AllDecor)
        {
            var (cx, cz) = data.FineCell(decor.Px, decor.Pz);
            if (!region.Contains(cx, cz)) continue;
            things.Add(new PNStampThing { Definition = decor.Definition, X = cx - region.X0, Z = cz - region.Z0, Direction = decor.Direction, Fine = (decor.Px - ox, decor.Pz - oz), Style = decor.Style, Lift = decor.Lift });
        }
        return new PNGridStamp(w, d, f, data.Palette, used.Select(i => data.Shapes[i].Id).ToArray(), stacks, height, solid, things);
    }

    // Raw cells of format 2: the layer count of each ground cell (1 byte), the layers (5 bytes each, little-endian), the heights (2 bytes) and the solid flags (1 byte) of the cells.
    public JObject ToJson()
    {
        int layers = stacks.Sum(s => s.Length);
        var raw = new byte[stacks.Length + layers * PNGridChunkCopy.LayerBytes + height.Length * 2 + solid.Length]; int at = 0;
        foreach (var s in stacks) raw[at++] = (byte)s.Length;
        foreach (var s in stacks) foreach (var l in s) { ulong v = l.Pack(); for (int b = 0; b < PNGridChunkCopy.LayerBytes; b++) raw[at++] = (byte)(v >> (8 * b)); }
        foreach (var v in height) { raw[at++] = (byte)v; raw[at++] = (byte)(v >> 8); }
        Buffer.BlockCopy(solid, 0, raw, at, solid.Length);
        string packed;
        using (var output = new MemoryStream())
        {
            using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, true)) deflate.Write(raw, 0, raw.Length);
            packed = Convert.ToBase64String(output.ToArray());
        }
        return new JObject
        {
            ["format"] = Format, ["width"] = Width, ["depth"] = Depth, ["factor"] = GroundFactor, ["palette"] = new JArray(Palette), ["shapes"] = new JArray(Shapes), ["cells"] = packed,
            ["things"] = new JArray(Things.Select(ThingJson))
        };
    }

    public static PNGridStamp Parse(JToken token)
    {
        var obj = token as JObject ?? throw new FormatException("A stamp is a JSON object.");
        foreach (var p in obj.Properties()) if (p.Name != "format" && p.Name != "width" && p.Name != "depth" && p.Name != "factor" && p.Name != "palette" && p.Name != "shapes" && p.Name != "cells" && p.Name != "things") throw new FormatException("Unknown stamp field: " + p.Name);
        int Int(string name) => obj[name]?.Type == JTokenType.Integer ? checked((int)obj[name]) : throw new FormatException("Stamp field " + name + " must be an integer.");
        int format = Int("format");
        if (format != Format && format != LegacyFormat) throw new FormatException("Unknown stamp format.");
        int w = Int("width"), d = Int("depth"), f = Int("factor");
        if (f < 1 || w < f || d < f || w > MaxSide || d > MaxSide || w % f != 0 || d % f != 0) throw new FormatException("A stamp is a whole number of ground cells, at most " + MaxSide + " cells on a side.");
        if (!(obj["palette"] is JArray names) || names.Any(x => x.Type != JTokenType.String)) throw new FormatException("A stamp's palette is an array of names.");
        JArray shapeNames = null;
        if (format == Format) { if (!(obj["shapes"] is JArray s) || s.Any(x => x.Type != JTokenType.String)) throw new FormatException("A format 2 stamp's shapes are an array of names."); shapeNames = s; }
        else if (obj["shapes"] != null) throw new FormatException("A format 1 stamp has no shapes.");
        if (obj["cells"]?.Type != JTokenType.String) throw new FormatException("A stamp's cells are a base64 string.");
        int gc = (w / f) * (d / f), tail = w * d * 2 + w * d;
        byte[] raw;
        try
        {
            using (var input = new MemoryStream(Convert.FromBase64String((string)obj["cells"])))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            {
                int bound = format == Format ? gc + gc * PNGroundLimits.MaxLayers * PNGridChunkCopy.LayerBytes + tail : gc * 2 + tail;
                raw = new byte[bound + 1]; int read = 0;
                while (read < raw.Length) { int n = deflate.Read(raw, read, raw.Length - read); if (n == 0) break; read += n; }
                if (read > bound) throw new FormatException("A stamp's cells are longer than its size.");
                Array.Resize(ref raw, read);
            }
        }
        catch (InvalidDataException error) { throw new FormatException("A stamp's cells are damaged: " + error.Message); }
        catch (FormatException) { throw; }
        var height = new short[w * d]; var solid = new byte[w * d]; int at = 0;
        var things = ParseThings(obj);
        var palette = names.Select(x => (string)x).ToList();
        if (format == LegacyFormat)
        {
            if (raw.Length != gc * 2 + tail) throw new FormatException("A stamp's cells do not match its size.");
            var ground = new ushort[gc];
            for (int i = 0; i < gc; i++, at += 2) ground[i] = (ushort)(raw[at] | raw[at + 1] << 8);
            ReadTail(raw, at, height, solid);
            return new PNGridStamp(w, d, f, palette, ground, height, solid, things);
        }
        if (raw.Length < gc) throw new FormatException("A stamp's cells are shorter than its size.");
        int total = 0; for (int i = 0; i < gc; i++) { if (raw[i] > PNGroundLimits.MaxLayers) throw new FormatException("A ground cell holds at most " + PNGroundLimits.MaxLayers + " layers."); total += raw[i]; }
        if (raw.Length != gc + total * PNGridChunkCopy.LayerBytes + tail) throw new FormatException("A stamp's cells do not match its size.");
        var stacks = new PNGroundLayer[gc][]; at = gc;
        for (int i = 0; i < gc; i++)
        {
            stacks[i] = new PNGroundLayer[raw[i]];
            for (int k = 0; k < stacks[i].Length; k++)
            {
                ulong v = 0; for (int b = 0; b < PNGridChunkCopy.LayerBytes; b++) v |= (ulong)raw[at++] << (8 * b);
                stacks[i][k] = PNGridWorldData.Unpacked(v);
            }
        }
        ReadTail(raw, at, height, solid);
        return new PNGridStamp(w, d, f, palette, shapeNames.Select(x => (string)x).ToList(), stacks, height, solid, things);
    }

    private static void ReadTail(byte[] raw, int at, short[] height, byte[] solid)
    {
        for (int i = 0; i < height.Length; i++, at += 2) height[i] = (short)(raw[at] | raw[at + 1] << 8);
        Buffer.BlockCopy(raw, at, solid, 0, solid.Length);
    }

    private static JObject ThingJson(PNStampThing t)
    {
        var json = new JObject { ["def"] = t.Definition, ["x"] = t.X, ["z"] = t.Z, ["dir"] = t.Direction };
        if (t.Fine != null) { json["px"] = t.Fine.Value.X; json["pz"] = t.Fine.Value.Z; }
        if (t.Style != 0) json["style"] = t.Style;
        if (t.Lift != 0) json["lift"] = t.Lift;
        return json;
    }

    private static List<PNStampThing> ParseThings(JObject obj)
    {
        var things = new List<PNStampThing>();
        if (obj["things"] == null) return things;
        if (!(obj["things"] is JArray list)) throw new FormatException("A stamp's things are an array.");
        foreach (var item in list)
        {
            var o = item as JObject ?? throw new FormatException("A stamp's thing is an object.");
            foreach (var p in o.Properties()) if (p.Name != "def" && p.Name != "x" && p.Name != "z" && p.Name != "dir" && p.Name != "px" && p.Name != "pz" && p.Name != "style" && p.Name != "lift") throw new FormatException("Unknown stamp thing field: " + p.Name);
            if (o["lift"] != null && o["lift"].Type != JTokenType.Integer) throw new FormatException("A stamp's thing lift is an integer (centimetres).");
            if (o["style"] != null && o["style"].Type != JTokenType.Integer) throw new FormatException("A stamp's thing style is an integer.");
            if ((o["px"] == null) != (o["pz"] == null) || o["px"] != null && (o["px"].Type != JTokenType.Integer || o["pz"].Type != JTokenType.Integer)) throw new FormatException("A stamp's small thing has integer px and pz.");
            if (o["def"]?.Type != JTokenType.String || o["x"]?.Type != JTokenType.Integer || o["z"]?.Type != JTokenType.Integer || o["dir"]?.Type != JTokenType.Integer) throw new FormatException("A stamp's thing has the wrong field types.");
            things.Add(new PNStampThing { Definition = (string)o["def"], X = (int)o["x"], Z = (int)o["z"], Direction = (int)o["dir"], Fine = o["px"] == null ? ((int, int)?)null : ((int)o["px"], (int)o["pz"]), Style = o["style"] == null ? 0 : (int)o["style"], Lift = o["lift"] == null ? 0 : (int)o["lift"] });
        }
        return things;
    }
}
