using System;
using EveEngine;
using System.Linq;
using System.Collections.Generic;

// EN: What a world gives the navigation (Docs/SandboxPlan.md G2, Docs/WorldNavigationPlan.md 4.3): the shape of a regular grid, the terrain of every cell and what nothing passes. Pure data, no Unity, and nothing about bodies: how
//     wide a body is comes from the body itself when it asks for a way (`PNGridPathPlan.BodyCells`).
// VI: Thứ world đưa cho phần tìm đường: hình dạng lưới đều, địa hình từng ô và ô nào chặn hẳn. Không nói gì về thân: bề rộng lấy từ chính con quái lúc nó hỏi đường.
public interface IPNNavigationSource
{
    int Width { get; }
    int Depth { get; }
    float CellSize { get; }
    float OriginX { get; }
    float OriginZ { get; }
    // True while the floor is at height 0 everywhere (the first release of the grid navigation supports only that).
    bool IsFlat { get; }
    // G12b: the terrain of a cell (land 0). Which terrains a body may cross is a mask per request (`MaskOf` a locomotion, bit = tag); `Blocks` without a mask is the view of the default walker (land only).
    int Tag(int x, int z);
    uint GroundMask { get; }
    uint MaskOf(PNLocomotionDefinition locomotion);
    // Outside the world, a wall, or a terrain that is not in the mask. A wall blocks every mask.
    bool BlocksFor(int x, int z, uint mask);
    bool Blocks(int x, int z);
}

// The same source seen by a body that stands on the terrains of `mask`.
public sealed class PNNavigationView : IPNNavigationSource
{
    private readonly IPNNavigationSource source; private readonly uint mask;
    public PNNavigationView(IPNNavigationSource source, uint mask) { this.source = source ?? throw new ArgumentNullException(nameof(source)); this.mask = mask; }
    public int Width => source.Width;
    public int Depth => source.Depth;
    public float CellSize => source.CellSize;
    public float OriginX => source.OriginX;
    public float OriginZ => source.OriginZ;
    public bool IsFlat => source.IsFlat;
    public int Tag(int x, int z) => source.Tag(x, z);
    public uint GroundMask => mask;
    public uint MaskOf(PNLocomotionDefinition locomotion) => source.MaskOf(locomotion);
    public bool BlocksFor(int x, int z, uint other) => source.BlocksFor(x, z, other);
    public bool Blocks(int x, int z) => source.BlocksFor(x, z, mask);
}

// The navigation source of a grid world: cells from PNGridWorldData, the terrain tag of every ground type from the palette.
public sealed class PNGridNavigationSource : IPNNavigationSource
{
    private readonly PNGridWorldData data;
    private readonly byte[] groundTag;
    private readonly int voidTag;
    private readonly IReadOnlyDictionary<EveId, int> terrainTags;
    public int Width => data.Width;
    public int Depth => data.Depth;
    public float CellSize => data.CellSize;
    public float OriginX { get; }
    public float OriginZ { get; }
    public bool IsFlat => data.IsFlat();
    public PNGridWorldData Data => data;
    // Cells closed to every way by something that is no wall (the round bodies of placed things).
    public PNPathClosures Closures { get; } = new PNPathClosures();
    // The default walker stands on land only (tag 0).
    public uint GroundMask => 1u;

    // `groundWalkable[i]` says whether palette entry i can be walked on (land, tag 0, or not, tag 1). A world with terrains passes `groundTag[i]` (the tag of the terrain of palette entry i) and `terrainTags` (terrain id to
    // tag, `PNTerrainLayers.Tags`) instead, so a body of another locomotion can be given its mask.
    public PNGridNavigationSource(PNGridWorldData data, bool[] groundWalkable, float originX = 0, float originZ = 0, byte[] groundTag = null, IReadOnlyDictionary<EveId, int> terrainTags = null)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        if (groundWalkable == null || groundWalkable.Length != data.Palette.Count) throw new ArgumentException("One walkability flag per palette entry is required.", nameof(groundWalkable));
        if (groundTag != null && groundTag.Length != data.Palette.Count) throw new ArgumentException("One terrain tag per palette entry is required.", nameof(groundTag));
        if (groundTag != null) foreach (var tag in groundTag) if (tag > 31) throw new ArgumentException("A terrain tag is at most 31.", nameof(groundTag));
        this.groundTag = groundTag != null ? (byte[])groundTag.Clone() : groundWalkable.Select(x => x ? (byte)0 : (byte)1).ToArray();
        this.terrainTags = terrainTags ?? new Dictionary<EveId, int> { [PNTerrainIds.Land] = 0 };
        voidTag = this.terrainTags.TryGetValue(PNTerrainIds.Void, out int v) ? v : 1;
        OriginX = originX; OriginZ = originZ;
    }

    // The tag of a cell's derived ground (Docs/GroundSurfacePlan.md 3.2); a cell no layer covers and no palette entry names is the void.
    private int TagOf(int x, int z) { int g = data.GroundAt(x, z); return g < groundTag.Length ? groundTag[g] : voidTag; }
    public int Tag(int x, int z) => data.InBounds(x, z) ? TagOf(x, z) : 0;
    public uint MaskOf(PNLocomotionDefinition locomotion) => locomotion == null ? GroundMask : PNTerrainLayers.TagMask(locomotion, terrainTags);
    public bool BlocksFor(int x, int z, uint mask) => !data.InBounds(x, z) || data.IsSolid(x, z) || Closures.Closed(x, z) || (mask >> TagOf(x, z) & 1u) == 0;
    public bool Blocks(int x, int z) => BlocksFor(x, z, GroundMask);
}
