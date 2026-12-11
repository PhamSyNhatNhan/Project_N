using System;

// EN: One layer of a ground cell (Docs/GroundSurfacePlan.md 3.1, GS1). A 2 m ground cell holds a stack of 0 to PNGroundLimits.MaxLayers layers, bottom first; an empty stack is nothing (terrain void).
//     Every layer is a material (an index into the world's ground palette), a shape (an index into the world's shape palette, 0 = the full square), a shape variant (4 bits) with a pin bit, a pinned surface
//     (0 = automatic, 1..8) and a cluster offset (0 = not a member of a multi-cell shape; otherwise dx + 4 dz to the anchor cell, which holds the shape). Packed into 37 bits of a ulong.
//     PL6 (Docs/PlaceablePlan.md 3.8): bit 37 HOLDS the shape: a hammer chose it, so auto-shaping (the map tool, the `auto_shape` step, a player's placement) leaves the layer alone. 38 bits; a format 2 copy has
//     no such bit and reads as not held.
// VI: Một lớp của ô nền 2 m: vật liệu, hình, biến thể (ghim được), bề mặt ghim, độ lệch cụm. Ô nền là chồng 0-8 lớp, lớp dưới trước; chồng rỗng là hư không.
public static class PNGroundLimits
{
    // Layers per ground cell; lattice units per ground cell side (7.8 mm); largest multi-cell shape side; vertices per polygon; polygons per shape; variants per shape; surfaces per material; shapes in a world palette.
    public const int MaxLayers = 8, Lattice = 256, MaxShapeCells = 4, MaxVertices = 64, MaxPolygons = 4, MaxVariants = 16, MaxSurfaces = 8, MaxShapePalette = 255;
    // Depth of an `extends` chain of materials.
    public const int MaxExtendsDepth = 4;
}

public readonly struct PNGroundLayer : IEquatable<PNGroundLayer>
{
    public readonly ushort Material;
    public readonly byte Shape;
    // Meaningful only when Pinned; an unpinned layer stores 0 and takes its variant from the cell seed (PNGroundSeed.Variant).
    public readonly byte Variant;
    public readonly bool Pinned;
    // 0 = automatic; 1..PNGroundLimits.MaxSurfaces pins one surface of the material.
    public readonly byte Surface;
    // 0 = not in a cluster; otherwise dx + 4 * dz (dx, dz in 0..3, not both 0) back to the anchor cell at the same layer index.
    public readonly byte Cluster;
    // PL6: the shape was chosen by hand (a hammer); auto-shaping skips the layer.
    public readonly bool Held;

    public PNGroundLayer(ushort material, byte shape = 0, byte variant = 0, bool pinned = false, byte surface = 0, byte cluster = 0, bool held = false)
    {
        if (variant >= PNGroundLimits.MaxVariants) throw new ArgumentOutOfRangeException(nameof(variant), "A shape variant is 0 to " + (PNGroundLimits.MaxVariants - 1) + ".");
        if (surface > PNGroundLimits.MaxSurfaces) throw new ArgumentOutOfRangeException(nameof(surface), "A pinned surface is 0 (automatic) to " + PNGroundLimits.MaxSurfaces + ".");
        if (cluster > 15) throw new ArgumentOutOfRangeException(nameof(cluster), "A cluster offset is 0 to 15.");
        if (material >= PNGridWorldData.NoGround - 1) throw new ArgumentOutOfRangeException(nameof(material), "Material index " + material + " is reserved.");
        Material = material; Shape = shape; Variant = pinned ? variant : (byte)0; Pinned = pinned; Surface = surface; Cluster = cluster; Held = held;
    }

    public static PNGroundLayer Square(ushort material) => new PNGroundLayer(material);
    public bool InCluster => Cluster != 0;
    public int ClusterDx => Cluster & 3;
    public int ClusterDz => Cluster >> 2;
    public static byte ClusterOffset(int dx, int dz)
    {
        if (dx < 0 || dz < 0 || dx >= PNGroundLimits.MaxShapeCells || dz >= PNGroundLimits.MaxShapeCells) throw new ArgumentOutOfRangeException(nameof(dx), "A cluster offset is 0..3 on each side.");
        return (byte)(dx + 4 * dz);
    }
    public PNGroundLayer WithMaterial(ushort material) => new PNGroundLayer(material, Shape, Variant, Pinned, Surface, Cluster, Held);
    public PNGroundLayer WithShape(byte shape, byte variant, bool pinned) => new PNGroundLayer(Material, shape, variant, pinned, Surface, 0, Held);
    public PNGroundLayer WithSurface(byte surface) => new PNGroundLayer(Material, Shape, Variant, Pinned, surface, Cluster, Held);
    public PNGroundLayer WithHeld(bool held) => new PNGroundLayer(Material, Shape, Variant, Pinned, Surface, Cluster, held);
    public PNGroundLayer AsMember(byte cluster) => new PNGroundLayer(Material, 0, 0, false, Surface, cluster);
    public PNGroundLayer Detached() => new PNGroundLayer(Material, 0, 0, false, Surface, 0);

    // material 16 | shape 8 | variant 4 | pin 1 | surface 4 | cluster 4 | held 1
    public const int Bits = 38;
    public ulong Pack() => Material | (ulong)Shape << 16 | (ulong)Variant << 24 | (Pinned ? 1UL : 0UL) << 28 | (ulong)Surface << 29 | (ulong)Cluster << 33 | (Held ? 1UL : 0UL) << 37;
    public static PNGroundLayer Unpack(ulong bits)
    {
        if (bits >> Bits != 0) throw new FormatException("A packed ground layer uses " + Bits + " bits.");
        return new PNGroundLayer((ushort)bits, (byte)(bits >> 16), (byte)(bits >> 24 & 15), (bits >> 28 & 1) != 0, (byte)(bits >> 29 & 15), (byte)(bits >> 33 & 15), (bits >> 37 & 1) != 0);
    }

    public bool Equals(PNGroundLayer other) => Pack() == other.Pack();
    public override bool Equals(object obj) => obj is PNGroundLayer other && Equals(other);
    public override int GetHashCode() => Pack().GetHashCode();
    public static bool operator ==(PNGroundLayer a, PNGroundLayer b) => a.Equals(b);
    public static bool operator !=(PNGroundLayer a, PNGroundLayer b) => !a.Equals(b);
    public override string ToString() => "m" + Material + " s" + Shape + (Pinned ? " v" + Variant : "") + (Surface != 0 ? " sf" + Surface : "") + (Cluster != 0 ? " c" + ClusterDx + "," + ClusterDz : "") + (Held ? " held" : "");
}

// Integer hashes of a cell (Docs/GroundSurfacePlan.md 3.1, 4.3): the same on every machine, so an unpinned variant and anything chosen by seed agree everywhere.
public static class PNGroundSeed
{
    public static uint Hash(long seed, int gx, int gz, int layer)
    {
        unchecked
        {
            ulong h = (ulong)seed * 0x9E3779B97F4A7C15UL ^ (uint)gx * 0x85EBCA6BUL ^ (ulong)(uint)gz * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(uint)layer * 0x165667B19E3779F9UL;
            h ^= h >> 33; h *= 0xFF51AFD7ED558CCDUL; h ^= h >> 33; h *= 0xC4CEB9FE1A85EC53UL; h ^= h >> 33;
            return (uint)h;
        }
    }
    public static int Variant(long seed, int gx, int gz, int layer, int variants) => variants <= 1 ? 0 : (int)(Hash(seed, gx, gz, layer) % (uint)variants);
}
