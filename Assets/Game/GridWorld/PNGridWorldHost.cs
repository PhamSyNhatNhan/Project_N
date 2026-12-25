#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: The Unity side of a grid world (Docs/SandboxPlan.md, step G1): one root object with one child per 32x32 chunk, a ground mesh + its collider (layer 13 `Ground`) and, where the chunk has solid cells, a wall child
//     (layer 9 `Wall`) with a mesh and merged box colliders. The cells (PNGridWorldData) are the truth; this keeps meshes and colliders equal to them by comparing each chunk's version with the one it built.
//     Chunk objects are made BEFORE the root is registered with the world presentation, because registration scans (and watches) every child once (measured: 4096 children cost 74 ms to scan once, 1.4 ms per later
//     change), and rebuilding a chunk only swaps its mesh, never adds or removes children of the registered root.
//     A world of up to PNFloorHolds.WholeWorldChunks chunks is built whole. A larger one is built only around those who need it (WN4, Docs/WorldNavigationPlan.md 5; PNGridFloorKeeper decides): a chunk has a FLOOR
//     (its colliders: about 1.5 KB for a flat one) near every player, and a PICTURE (its mesh, over 170 KB) only near the camera; the objects of a chunk that is let go are used for the next one. The ground is drawn with PN/GroundSurface: the baked chunk picture (PNGroundView, GS5) or, until a chunk is baked, the
//     placeholder colour of each cell's material (vertex colours).
// VI: Phía Unity của world lưới: một root, mỗi mảnh 32x32 một con (mesh nền + collider layer 13; mảnh có ô đặc thì thêm con tường layer 9). Ô là sự thật; lớp này giữ mesh/collider khớp phiên bản của mảnh.
//     World lớn (WN4): chỉ mảnh gần người cần mới có sàn (collider), chỉ mảnh gần máy quay mới có hình (mesh); đối tượng của mảnh bỏ đi được dùng lại.
public sealed class PNGridWorldHost : MonoBehaviour
{
    public const int GroundLayer = 13, WallLayer = 9;
    // Floor and wall meshes use the sprite shader (transparent queue, no depth write): sorted by distance they could be drawn over a character standing inside a big chunk, so they always draw first.
    public const int GroundSortingOrder = -100;
    private static readonly List<Vector3> vertices = new List<Vector3>();
    private static readonly List<Vector3> normals = new List<Vector3>();
    private static readonly List<Color32> colors = new List<Color32>();
    private static readonly List<Vector2> uvs = new List<Vector2>();
    private static readonly List<int> triangles = new List<int>();

    public PNGridWorldData Data { get; private set; }
    public int ChunksBuilt { get; private set; }
    public int Rebuilds { get; private set; }
    // Chunks whose colliders or meshes are not (yet) those of the cells: all of them in a world built whole, those somebody asked for in one that is not.
    public int PendingChunks
    {
        get
        {
            int n = 0; if (!Streams) { for (int i = 0; i < built.Length; i++) if (built[i] != Data.ChunkVersionAt(i)) n++; return n; }
            foreach (int i in held) if (built[i] != Data.ChunkVersionAt(i)) n++; return n + MissingChunks;
        }
    }
    public int ChunkObjectCount { get { int n = 0; foreach (var piece in pieces) if (piece != null) n++; return n; } }
    public int WallObjectCount { get { int n = 0; foreach (var piece in pieces) if (piece != null && piece.Solid) n++; return n; } }
    private Color32[] groundColors;
    // The terrain of every palette entry and the barrier layer each terrain besides land has (Docs/SandboxPlan.md G12). Where two cells of different terrain meet, a thin barrier is built inside the cell of each terrain
    // that has a layer, on that layer: a body is stopped by the barrier of every terrain its locomotion cannot stand on (it lists the layers it ignores). The edge of the world is not a border between terrains: BuildEdge closes it.
    private EveId[] paletteTerrain;
    private IReadOnlyDictionary<EveId, int> barrierLayers;
    public const float BarrierDepth = .5f;   // the barrier fills this part of the cell it stands in (0.25 m for a 0.5 m cell)
    public IReadOnlyDictionary<EveId, int> BarrierLayers => barrierLayers;
    public int BarrierObjectCount { get; private set; }
    public EveId TerrainOfPalette(int index) => paletteTerrain[index];
    // The terrain of a cell (the terrain of its ground); an invalid id outside the world.
    // The terrain of a cell: the terrain of its derived ground (Docs/GroundSurfacePlan.md 3.2, the top layer at the cell's centre); void where nothing covers it.
    public EveId TerrainAt(int x, int z) { if (!Data.InBounds(x, z)) return default; int g = Data.GroundAt(x, z); return g < paletteTerrain.Length ? paletteTerrain[g] : PNTerrainIds.Void; }
    // The objects of one chunk. Children and meshes stay with it when a chunk loses its walls or its barriers, and when it is used for another chunk.
    private sealed class Piece
    {
        public GameObject Go, Walls; public MeshFilter Filter; public MeshRenderer Renderer, WallRenderer; public Mesh Ground, WallMesh;
        public bool Shown, Solid, Collides;   // it is drawn; it has solid cells; its ground collider is the mesh (cells of different heights)
        public readonly Dictionary<int, Barrier> Barriers = new Dictionary<int, Barrier>();   // by layer
    }
    private sealed class Barrier { public GameObject Go; public Mesh Mesh; public int Boxes, Prisms; }
    private Piece[] pieces;
    private int[] built;
    private Material material;
    // The ground's own material (Docs/GroundSurfacePlan.md GS5, shader PN/GroundSurface): the baked chunk picture where PNGroundView gave one (per renderer), the placeholder colour elsewhere. Walls keep `material`.
    private Material groundMaterial;
    public Material GroundMaterial => groundMaterial != null ? groundMaterial : material;
    // The ground renderer of a chunk (null until the chunk is built and drawn); PNGroundView sets its baked picture.
    public MeshRenderer ChunkRenderer(int index) { var piece = pieces[index]; return piece != null && piece.Shown && piece.Renderer != null ? piece.Renderer : null; }
    private bool disposed;
    // Solid cells are invisible walls in the game: their colliders stay, their mesh is not drawn (a thing that should look like a wall is a placeable with a picture). The map tool turns the picture on.
    private bool showWalls;
    public bool ShowWalls
    {
        get => showWalls;
        set { if (showWalls == value) return; showWalls = value; for (int i = 0; i < pieces.Length; i++) if (pieces[i] != null && pieces[i].Shown) BuildWallPicture(pieces[i], Data.ChunkRegion(i % Data.ChunksX, i / Data.ChunksX)); }
    }

    // The root is created inactive and outside any world; the provider activates it after the world registered it.
    public static PNGridWorldHost Create(PNGridWorldData data, Color32[] groundColors, EveId[] terrains, IReadOnlyDictionary<EveId, int> barrierLayers)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (groundColors == null || groundColors.Length != data.Palette.Count) throw new ArgumentException("One colour per palette entry is required.", nameof(groundColors));
        if (terrains == null || terrains.Length != data.Palette.Count) throw new ArgumentException("One terrain per palette entry is required.", nameof(terrains));
        if (barrierLayers == null) throw new ArgumentNullException(nameof(barrierLayers));
        var root = new GameObject("PN Grid World"); root.SetActive(false);
        var host = root.AddComponent<PNGridWorldHost>();
        host.Data = data; host.groundColors = (Color32[])groundColors.Clone();
        host.paletteTerrain = (EveId[])terrains.Clone(); host.barrierLayers = barrierLayers;
        int n = data.ChunkCount;
        host.pieces = new Piece[n]; host.built = new int[n];
        for (int i = 0; i < n; i++) host.built[i] = -1;
        host.BuildEdge();
        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        if (shader != null) host.material = new Material(shader) { name = "PN Grid World (placeholder)" };
        var ground = Resources.Load<Shader>("PNGroundSurface"); if (ground == null) ground = Shader.Find("PN/GroundSurface");
        if (ground != null && ground.isSupported) host.groundMaterial = new Material(ground) { name = "PN Grid World ground" };
        return host;
    }

    // The trial edits (PNGridEditRehearsal) with the chunk built again after each one, on a host that is never shown and gone when this returns: the first real edit then takes no longer than the next ones.
    public static bool Rehearse(PNGridWorldData like, PNGroundRules rules, Color32[] groundColors, EveId[] terrains, IReadOnlyDictionary<EveId, int> barrierLayers)
    {
        PNGridWorldHost trial = null; var kinds = terrains.Distinct().ToList();
        try { return PNGridEditRehearsal.Once(like, rules, i => kinds.IndexOf(terrains[i]), data => { if (trial == null) trial = Create(data, groundColors, terrains, barrierLayers); trial.RebuildDirty(int.MaxValue); }); }
        finally { if (trial != null) trial.Dispose(); }
    }

    // ---- the edge of the world (Docs/ToolWorkPlan.md TW0) ----
    // Four invisible walls just outside the world, on the `Boundary` layer (PNLayers: it never lets a body pass): they stop walkers and flyers alike, dashes too (the motion sweep sees every layer), while a projectile
    // (its environment is `Wall`) flies on as before. They depend on the size of the world only, so an edit never rebuilds them and a client builds the same ones.
    public const float EdgeThickness = 4f, EdgeHeight = 60f, EdgeDepth = 20f;
    public const string EdgeName = "world edge";
    public GameObject Edge { get; private set; }
    private void BuildEdge()
    {
        Edge = new GameObject(EdgeName) { layer = PNLayers.Boundary }; Edge.transform.SetParent(transform, false);
        float width = Data.Width * Data.CellSize, depth = Data.Depth * Data.CellSize, t = EdgeThickness;
        void Side(float x, float z, float sizeX, float sizeZ)
        {
            var box = Edge.AddComponent<BoxCollider>(); box.sharedMaterial = BarrierSurface;
            box.center = new Vector3(x, (EdgeHeight - EdgeDepth) * .5f, z); box.size = new Vector3(sizeX, EdgeHeight + EdgeDepth, sizeZ);
        }
        Side(-t * .5f, depth * .5f, t, depth + 2 * t); Side(width + t * .5f, depth * .5f, t, depth + 2 * t);   // the corners belong to these two
        Side(width * .5f, -t * .5f, width, t); Side(width * .5f, depth + t * .5f, width, t);
    }

    // Builds every chunk, yielding every `chunksPerStep` chunks so a big world does not stall one frame.
    public IEnumerator BuildAll(int chunksPerStep = 16)
    {
        if (Streams) throw new InvalidOperationException("This world is built around its players (PNGridFloorKeeper), not whole.");
        int count = 0;
        for (int cz = 0; cz < Data.ChunksZ; cz++) for (int cx = 0; cx < Data.ChunksX; cx++)
        {
            BuildChunk(cx, cz);
            if (++count % chunksPerStep == 0) yield return null;
        }
    }

    // Rebuilds up to `budget` chunks whose data changed since they were built; returns how many. In a world built around its players only those that are there: the others are built from the cells when they are needed.
    public int RebuildDirty(int budget)
    {
        if (disposed || Data == null) return 0;
        int done = 0;
        for (int k = 0; k < (Streams ? held.Count : built.Length) && done < budget; k++)
        {
            int i = Streams ? held[k] : k; if (built[i] == Data.ChunkVersionAt(i)) continue;
            Build(i, !Streams || pieces[i].Shown); done++;
        }
        return done;
    }

    private void Update() { if (Data != null && !disposed && isActiveAndEnabled) RebuildDirty(2); }

    // PL4: solid cells whose wall block is not drawn because a placed thing draws its own picture there (a tree, a rock); its colliders stay. Null = every solid cell is drawn.
    public Func<int, int, bool> HideWall { get; set; }
    // Rebuilds the chunks of a region on the next updates (a picture came or went over solid cells).
    public void MarkChunks(PNGridRegion region)
    {
        if (disposed || Data == null) return;
        int c = PNGridWorldLimits.ChunkCells;
        for (int z = Math.Max(0, region.Z0) / c; z <= Math.Min(Data.Depth - 1, region.Z1) / c; z++) for (int x = Math.Max(0, region.X0) / c; x <= Math.Min(Data.Width - 1, region.X1) / c; x++) built[z * Data.ChunksX + x] = -1;
    }

    // ---- only around those who need it (WN4) ----
    public bool Streams { get; private set; }
    // What PNGridFloorKeeper still has to build of what it was asked for.
    public int MissingChunks { get; set; }
    private readonly List<int> held = new List<int>();
    private readonly Stack<Piece> spare = new Stack<Piece>();
    private readonly Stack<Mesh> spareMeshes = new Stack<Mesh>();
    private const int SpareMeshes = 16;
    public IReadOnlyList<int> HeldChunks => held;
    // The chunk has its colliders (they may be a frame or two behind an edit, as in any world).
    public bool HasFloor(int index) => pieces[index] != null;
    public bool HasPicture(int index) => pieces[index] != null && pieces[index].Shown;
    // A chunk is drawn from now on (PNGroundView gives it the picture it still has of it).
    public event Action<int> PictureShown;
    // From now on chunks are built one by one (HoldFloor, HoldPicture) and let go. `ready` sets of objects are made at once, children and all, so that the registered root does not get children while somebody walks.
    public void StartStreaming(int ready)
    {
        if (Streams) return; if (ChunkObjectCount != 0) throw new InvalidOperationException("This world is already built.");
        Streams = true; for (int i = 0; i < ready; i++) spare.Push(NewPiece());
    }
    public void HoldFloor(int index) { if (Streams && !disposed && pieces[index] == null) Build(index, false); }
    public void HoldPicture(int index)
    {
        if (!Streams || disposed || HasPicture(index)) return;
        var piece = pieces[index]; if (piece == null || built[index] != Data.ChunkVersionAt(index)) Build(index, true); else BuildPicture(index, piece, Data.ChunkRegion(index % Data.ChunksX, index / Data.ChunksX), piece.Collides);
    }
    public void DropPicture(int index)
    {
        var piece = pieces[index]; if (!Streams || piece == null || !piece.Shown) return;
        piece.Shown = false; piece.Renderer.enabled = false; piece.Renderer.SetPropertyBlock(null); if (piece.WallRenderer != null) piece.WallRenderer.enabled = false; if (!piece.Collides) DropMesh(piece);
    }
    public void DropFloor(int index)
    {
        var piece = pieces[index]; if (!Streams || disposed || piece == null) return;
        DropPicture(index); piece.Go.SetActive(false);
        RemoveColliders(piece.Go); if (piece.Collides) { piece.Collides = false; DropMesh(piece); }
        if (piece.Solid) { RemoveColliders(piece.Walls); piece.Solid = false; }
        foreach (var barrier in piece.Barriers.Values) ClearBarrier(barrier);
        pieces[index] = null; built[index] = -1; held.Remove(index); spare.Push(piece);
    }
    private void DropMesh(Piece piece)
    {
        if (piece.Ground == null) return; piece.Filter.sharedMesh = null;
        if (spareMeshes.Count < SpareMeshes) spareMeshes.Push(piece.Ground); else Kill(piece.Ground); piece.Ground = null;
    }

    public void BuildChunk(int cx, int cz) { if (disposed) throw new ObjectDisposedException(nameof(PNGridWorldHost)); int index = Data.ChunkIndex(cx, cz); Build(index, !Streams || pieces[index] == null || pieces[index].Shown); }

    private Piece NewPiece()
    {
        var piece = new Piece { Go = new GameObject("chunk") { layer = GroundLayer } }; if (Streams) piece.Go.SetActive(false);
        piece.Go.transform.SetParent(transform, false);
        piece.Filter = piece.Go.AddComponent<MeshFilter>(); piece.Renderer = piece.Go.AddComponent<MeshRenderer>(); piece.Renderer.sharedMaterial = GroundMaterial; piece.Renderer.sortingOrder = GroundSortingOrder;
        piece.Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (Streams) { piece.Renderer.enabled = false; WallsOf(piece); foreach (var pair in barrierLayers) BarrierOf(piece, pair.Key, pair.Value, true); }
        return piece;
    }
    private static GameObject WallsOf(Piece piece)
    {
        if (piece.Walls != null) return piece.Walls;
        piece.Walls = new GameObject("walls") { layer = WallLayer }; piece.Walls.transform.SetParent(piece.Go.transform, false); return piece.Walls;
    }
    private static Barrier BarrierOf(Piece piece, EveId terrain, int layer, bool make)
    {
        if (!piece.Barriers.TryGetValue(layer, out var barrier) && make) piece.Barriers.Add(layer, barrier = new Barrier());
        if (barrier != null && barrier.Go == null && make) { barrier.Go = new GameObject("barrier " + terrain.Path) { layer = layer }; barrier.Go.transform.SetParent(piece.Go.transform, false); }
        return barrier;
    }
    // At once: a ray in the same frame must not see what was taken away.
    private static void RemoveColliders(GameObject from) { foreach (var old in from.GetComponents<Collider>()) DestroyImmediate(old); }

    private void Build(int index, bool picture)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNGridWorldHost));
        int cx = index % Data.ChunksX, cz = index / Data.ChunksX; var region = Data.ChunkRegion(cx, cz); int version = Data.ChunkVersionAt(index);
        var piece = pieces[index]; bool fresh = piece == null;
        if (fresh) { piece = spare.Count > 0 ? spare.Pop() : NewPiece(); piece.Go.name = "chunk " + cx + "_" + cz; pieces[index] = piece; if (Streams) held.Add(index); }
        BuildFloor(index, piece, region, out bool filled);
        if (picture) BuildPicture(index, piece, region, filled); else if (!piece.Collides) DropMesh(piece);
        if (fresh && Streams) piece.Go.SetActive(true);
        if (built[index] < 0) ChunksBuilt++; else Rebuilds++;
        built[index] = version;
    }

    // The colliders: the ground (one box where every cell is as high, else its mesh), the barriers between terrains and the solid cells.
    private void BuildFloor(int index, Piece piece, PNGridRegion region, out bool filled)
    {
        float cell = Data.CellSize; filled = false;
        bool flat = true; short level = Data.HeightRaw(region.X0, region.Z0);
        for (int z = region.Z0; z <= region.Z1 && flat; z++) for (int x = region.X0; x <= region.X1; x++) if (Data.HeightRaw(x, z) != level) { flat = false; break; }
        RemoveColliders(piece.Go);
        if (flat)
        {
            var box = piece.Go.AddComponent<BoxCollider>(); float size = PNGridWorldLimits.ChunkCells * cell;
            box.center = new Vector3((region.X0 * cell) + size * .5f, level * PNGridWorldLimits.HeightStep - .05f, (region.Z0 * cell) + size * .5f); box.size = new Vector3(size, .1f, size);
        }
        else { FillGround(piece, region); filled = true; piece.Go.AddComponent<MeshCollider>().sharedMesh = piece.Ground; }
        piece.Collides = !flat;
        BuildBarriers(piece, index, region);
        bool solid = false; for (int z = region.Z0; z <= region.Z1 && !solid; z++) for (int x = region.X0; x <= region.X1; x++) if (Data.IsSolid(x, z)) { solid = true; break; }
        if (piece.Walls != null) RemoveColliders(piece.Walls);
        if (solid) AddWallBoxes(WallsOf(piece), region);
        piece.Solid = solid;
    }

    private void FillGround(Piece piece, PNGridRegion region)
    {
        float cell = Data.CellSize; Begin();
        for (int z = region.Z0; z <= region.Z1; z++) for (int x = region.X0; x <= region.X1; x++)
        {
            if (Data.IsSolid(x, z) && (HideWall == null || !HideWall(x, z))) continue;   // a solid cell under a pictured thing (PL4) keeps its ground: the picture stands on it
            float y = Data.Height(x, z); int g = Data.GroundAt(x, z); var color = g < groundColors.Length ? groundColors[g] : new Color32(0, 0, 0, 0);
            // A ground that is nothing (`project_n:void`) has no picture but keeps a floor collider: its vertex colour is clear, so the quad is there for the collider only. Standing over a hole is the fall rule's business
            // (PNTraversal), not physics: the world never drops anyone through the floor.
            AddQuad(new Vector3(x * cell, y, z * cell), new Vector3(x * cell, y, (z + 1) * cell), new Vector3((x + 1) * cell, y, (z + 1) * cell), new Vector3((x + 1) * cell, y, z * cell), Vector3.up, color);
        }
        // UV 0..1 across the chunk (the baked picture covers exactly the chunk).
        float chunkMetres = PNGridWorldLimits.ChunkCells * cell, u0 = region.X0 * cell, v0 = region.Z0 * cell;
        foreach (var v in vertices) uvs.Add(new Vector2((v.x - u0) / chunkMetres, (v.z - v0) / chunkMetres));
        if (piece.Ground == null && spareMeshes.Count > 0) piece.Ground = spareMeshes.Pop();
        piece.Ground = Fill(piece.Ground, "ground " + region.X0 / PNGridWorldLimits.ChunkCells + "_" + region.Z0 / PNGridWorldLimits.ChunkCells);
    }

    private void BuildPicture(int index, Piece piece, PNGridRegion region, bool filled)
    {
        if (!filled) FillGround(piece, region);
        piece.Filter.sharedMesh = piece.Ground; BuildWallPicture(piece, region);
        if (piece.Shown) return;
        piece.Shown = true; if (!Streams) return;
        piece.Renderer.SetPropertyBlock(null); piece.Renderer.enabled = true; PictureShown?.Invoke(index);
    }

    // The solid cells as grey blocks: only with ShowWalls.
    private void BuildWallPicture(Piece piece, PNGridRegion region)
    {
        if (!showWalls || !piece.Solid) { if (piece.WallRenderer != null) piece.WallRenderer.enabled = false; if (piece.WallMesh != null) { Kill(piece.WallMesh); piece.WallMesh = null; } return; }
        float cell = Data.CellSize; Begin();
        for (int z = region.Z0; z <= region.Z1; z++) for (int x = region.X0; x <= region.X1; x++)
        {
            if (!Data.IsSolid(x, z) || HideWall != null && HideWall(x, z)) continue;
            float y0 = Data.Height(x, z), y1 = y0 + PNGridWorldLimits.WallHeight; float x0 = x * cell, x1 = (x + 1) * cell, z0 = z * cell, z1 = (z + 1) * cell;
            var gray = new Color32(104, 104, 112, 255); var side = new Color32(84, 84, 92, 255);
            AddQuad(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), Vector3.up, gray);
            if (Open(x - 1, z)) AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), Vector3.left, side);
            if (Open(x + 1, z)) AddQuad(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.right, side);
            if (Open(x, z - 1)) AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), Vector3.back, side);
            if (Open(x, z + 1)) AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.forward, side);
        }
        if (piece.WallRenderer == null) { piece.Walls.AddComponent<MeshFilter>(); piece.WallRenderer = piece.Walls.AddComponent<MeshRenderer>(); piece.WallRenderer.sharedMaterial = material; piece.WallRenderer.sortingOrder = GroundSortingOrder; }
        piece.WallMesh = Fill(piece.WallMesh, "walls " + region.X0 / PNGridWorldLimits.ChunkCells + "_" + region.Z0 / PNGridWorldLimits.ChunkCells);
        piece.Walls.GetComponent<MeshFilter>().sharedMesh = piece.WallMesh; piece.WallRenderer.enabled = true;
    }

    // ---- barriers between terrains (G12; along the ground's polygons since GS3, Docs/GroundSurfacePlan.md 6) ----
    // The borders a chunk owns (PNGroundBorders: ground cell edges and polygon edges, joined into straight runs) get, on the side of every terrain that has a layer, a thin box from the border line into that terrain,
    // on the terrain's layer. A border along x or z is a BoxCollider; a slanted one (diagonals, arcs) goes into one MeshCollider per (chunk, layer) made of closed thin prisms. The child object of a (chunk, layer)
    // pair is kept once it was made; only its colliders (and its prism mesh) are replaced.
    public const float BarrierOverlap = .01f;   // each box reaches this far past the ends of its border, so the boxes of a bend leave no seam
    // Barriers are invisible walls without friction: a body pressed into a slanted bank at an angle slides along it instead of sticking (the default friction stopped it; GS3 Play review).
    private PhysicsMaterial barrierSurface;
    private PhysicsMaterial BarrierSurface => barrierSurface != null ? barrierSurface : barrierSurface = new PhysicsMaterial("barrier") { dynamicFriction = 0, staticFriction = 0, frictionCombine = PhysicsMaterialCombine.Minimum, bounciness = 0, bounceCombine = PhysicsMaterialCombine.Minimum };
    private EveId[] terrainClasses;
    private int[] paletteClass;
    private int voidClass;
    // The barriers there are now (for checks and the GS3 measurements).
    public int BarrierBoxCount { get; private set; }
    public int BarrierPrismCount { get; private set; }
    public double BarrierMilliseconds { get; private set; }
    public EveId TerrainOfClass(int terrainClass) => terrainClasses[terrainClass];
    // The terrain at an exact point (metres): the terrain of the highest layer whose polygon covers it; void outside the world or where nothing covers it. The fall rule reads this.
    public EveId TerrainAtPoint(float x, float z)
    {
        long lx = PNGridWorldData.ToLattice(x), lz = PNGridWorldData.ToLattice(z);
        if (lx < 0 || lz < 0 || lx >= (long)Data.GroundColumns * PNGroundLimits.Lattice || lz >= (long)Data.GroundRows * PNGroundLimits.Lattice) return default;
        int g = Data.GroundAtPoint(lx, lz); return g < paletteTerrain.Length ? paletteTerrain[g] : PNTerrainIds.Void;
    }
    private int ClassOf(ushort material) => material < paletteClass.Length ? paletteClass[material] : voidClass;
    private void PrepareClasses()
    {
        if (paletteClass != null) return;
        var list = paletteTerrain.Concat(new[] { PNTerrainIds.Void }).Distinct().ToList();
        terrainClasses = list.ToArray(); voidClass = list.IndexOf(PNTerrainIds.Void);
        paletteClass = paletteTerrain.Select(x => list.IndexOf(x)).ToArray();
    }

    private static readonly List<Vector3> prismVertices = new List<Vector3>();
    private static readonly List<int> prismTriangles = new List<int>();
    private void BuildBarriers(Piece piece, int index, PNGridRegion region)
    {
        PrepareClasses();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        int cx = index % Data.ChunksX, cz = index / Data.ChunksX;
        var borders = barrierLayers.Count == 0 ? new List<PNGroundBorder>() : PNGroundBorders.ForChunk(Data, cx, cz, ClassOf);
        float cell = Data.CellSize, depth = cell * BarrierDepth;
        foreach (var pair in barrierLayers)
        {
            var barrier = BarrierOf(piece, pair.Key, pair.Value, false); var holder = barrier?.Go;
            if (holder != null) RemoveColliders(holder);
            int boxes = 0, prisms = 0; prismVertices.Clear(); prismTriangles.Clear();
            foreach (var border in borders)
            {
                bool left = terrainClasses[border.Left] == pair.Key, right = terrainClasses[border.Right] == pair.Key;
                if (!left && !right) continue;
                var a = new Vector3((float)border.X0, 0, (float)border.Z0); var b = new Vector3((float)border.X1, 0, (float)border.Z1);
                var along = b - a; float length = along.magnitude; if (length < 1e-4f) continue;
                along /= length;
                var normal = new Vector3(-along.z, 0, along.x);   // towards the left side
                if (!left) normal = -normal;
                float h0 = Mathf.Min(HeightNear(a), HeightNear(b)), h1 = Mathf.Max(HeightNear(a), HeightNear(b));
                float bottom = h0 - .5f, top = h1 + PNGridWorldLimits.WallHeight;
                var p0 = a - along * BarrierOverlap; var p1 = b + along * BarrierOverlap;
                if (holder == null) { barrier = BarrierOf(piece, pair.Key, pair.Value, true); holder = barrier.Go; }
                if (Mathf.Abs(along.x) < 1e-5f || Mathf.Abs(along.z) < 1e-5f)
                {
                    var q0 = p0 + normal * depth; var q1 = p1 + normal * depth;
                    float x0 = Mathf.Min(Mathf.Min(p0.x, p1.x), Mathf.Min(q0.x, q1.x)), x1 = Mathf.Max(Mathf.Max(p0.x, p1.x), Mathf.Max(q0.x, q1.x));
                    float z0 = Mathf.Min(Mathf.Min(p0.z, p1.z), Mathf.Min(q0.z, q1.z)), z1 = Mathf.Max(Mathf.Max(p0.z, p1.z), Mathf.Max(q0.z, q1.z));
                    var box = holder.AddComponent<BoxCollider>(); box.sharedMaterial = BarrierSurface; boxes++;
                    box.center = new Vector3((x0 + x1) * .5f, (bottom + top) * .5f, (z0 + z1) * .5f); box.size = new Vector3(x1 - x0, top - bottom, z1 - z0);
                }
                else { AddPrism(p0, p1, normal * depth, bottom, top); prisms++; }
            }
            if (barrier == null) continue; var mesh = barrier.Mesh;
            if (prisms > 0)
            {
                if (mesh == null) { barrier.Mesh = mesh = new Mesh { name = "barrier " + index + "_" + pair.Value }; mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; }
                else mesh.Clear();
                mesh.SetVertices(prismVertices); mesh.SetTriangles(prismTriangles, 0); mesh.RecalculateBounds();
                var collider = holder.AddComponent<MeshCollider>(); collider.sharedMesh = mesh; collider.sharedMaterial = BarrierSurface;
            }
            else if (mesh != null) { barrier.Mesh = null; Kill(mesh); }
            Count(barrier, boxes, prisms);
        }
        BarrierMilliseconds += (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }
    private void Count(Barrier barrier, int boxes, int prisms)
    {
        BarrierObjectCount += (boxes + prisms > 0 ? 1 : 0) - (barrier.Boxes + barrier.Prisms > 0 ? 1 : 0); BarrierBoxCount += boxes - barrier.Boxes; BarrierPrismCount += prisms - barrier.Prisms;
        barrier.Boxes = boxes; barrier.Prisms = prisms;
    }
    private void ClearBarrier(Barrier barrier)
    {
        if (barrier.Boxes + barrier.Prisms > 0) RemoveColliders(barrier.Go); if (barrier.Mesh != null) { Kill(barrier.Mesh); barrier.Mesh = null; }
        Count(barrier, 0, 0);
    }

    // The floor height at a point (the navigation cell under it, clamped into the world).
    private float HeightNear(Vector3 point)
    {
        int x = Mathf.Clamp(Mathf.FloorToInt(point.x / Data.CellSize), 0, Data.Width - 1), z = Mathf.Clamp(Mathf.FloorToInt(point.z / Data.CellSize), 0, Data.Depth - 1);
        return Data.Height(x, z);
    }

    // A closed prism: the border p0-p1 and the same line moved by `offset` (into the terrain), from `bottom` to `top`, faces outward.
    private static void AddPrism(Vector3 p0, Vector3 p1, Vector3 offset, float bottom, float top)
    {
        int i = prismVertices.Count;
        var corners = new[] { p0, p1, p1 + offset, p0 + offset };
        foreach (var c in corners) prismVertices.Add(new Vector3(c.x, bottom, c.z));
        foreach (var c in corners) prismVertices.Add(new Vector3(c.x, top, c.z));
        var centre = (p0 + p1) * .5f + offset * .5f; centre.y = (bottom + top) * .5f;
        void Face(int a, int b, int c)
        {
            var va = prismVertices[i + a]; var vb = prismVertices[i + b]; var vc = prismVertices[i + c];
            // As AddQuad: keep the order when the cross product of the first two edges points outward, else flip it.
            if (Vector3.Dot(Vector3.Cross(vb - va, vc - va), (va + vb + vc) / 3f - centre) >= 0) { prismTriangles.Add(i + a); prismTriangles.Add(i + b); prismTriangles.Add(i + c); }
            else { prismTriangles.Add(i + a); prismTriangles.Add(i + c); prismTriangles.Add(i + b); }
        }
        Face(0, 1, 2); Face(0, 2, 3);           // bottom
        Face(4, 6, 5); Face(4, 7, 6);           // top
        for (int k = 0; k < 4; k++) { int n = (k + 1) % 4; Face(k, n, n + 4); Face(k, n + 4, k + 4); }
    }

    // A wall face is drawn only where the neighbour cell is inside the world and not solid.
    private bool Open(int x, int z) => Data.InBounds(x, z) && !Data.IsSolid(x, z);

    // Merged box colliders: runs of solid cells along x, joined with the run above when it has the same extent.
    private void AddWallBoxes(GameObject walls, PNGridRegion region)
    {
        float cell = Data.CellSize; var open = new Dictionary<(int, int), int>(); var finished = new List<(int x0, int x1, int z0, int z1)>();
        for (int z = region.Z0; z <= region.Z1 + 1; z++)
        {
            var runs = new List<(int, int)>();
            if (z <= region.Z1)
                for (int x = region.X0; x <= region.X1; x++)
                {
                    if (!Data.IsSolid(x, z)) continue;
                    int start = x; while (x + 1 <= region.X1 && Data.IsSolid(x + 1, z)) x++;
                    runs.Add((start, x));
                }
            foreach (var key in new List<(int, int)>(open.Keys))
                if (!runs.Contains(key)) { finished.Add((key.Item1, key.Item2, open[key], z - 1)); open.Remove(key); }
            foreach (var run in runs) if (!open.ContainsKey(run)) open[run] = z;
        }
        foreach (var f in finished)
        {
            var box = walls.AddComponent<BoxCollider>(); float y0 = Data.Height(f.x0, f.z0), h = PNGridWorldLimits.WallHeight;
            box.center = new Vector3((f.x0 + f.x1 + 1) * cell * .5f, y0 + h * .5f, (f.z0 + f.z1 + 1) * cell * .5f);
            box.size = new Vector3((f.x1 - f.x0 + 1) * cell, h, (f.z1 - f.z0 + 1) * cell);
        }
    }

    // Old colliders are removed at once (a ray in the same frame must not see a wall that was taken away); everything else goes through Kill. Edit Mode cannot Destroy, Play Mode should not DestroyImmediate.
    private static void Kill(UnityEngine.Object value) { if (Application.isPlaying) Destroy(value); else DestroyImmediate(value); }

    private static void Begin() { vertices.Clear(); normals.Clear(); colors.Clear(); uvs.Clear(); triangles.Clear(); }

    private static void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward, Color32 color)
    {
        // Unity's front face is clockwise: the cross product of the first two edges points at the viewer.
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0) { var t = b; b = d; d = t; }
        int i = vertices.Count;
        vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
        for (int k = 0; k < 4; k++) { normals.Add(outward); colors.Add(color); }
        triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2); triangles.Add(i); triangles.Add(i + 2); triangles.Add(i + 3);
    }

    private static Mesh Fill(Mesh mesh, string name)
    {
        if (mesh == null) { mesh = new Mesh { name = name }; mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; }
        else mesh.Clear();
        mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetColors(colors); if (uvs.Count == vertices.Count) mesh.SetUVs(0, uvs); mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // Every mesh this world made.
    private List<Mesh> Meshes()
    {
        var all = new List<Mesh>(spareMeshes); spareMeshes.Clear();
        foreach (var piece in (pieces ?? Array.Empty<Piece>()).Concat(spare)) if (piece != null) { all.Add(piece.Ground); all.Add(piece.WallMesh); foreach (var barrier in piece.Barriers.Values) all.Add(barrier.Mesh); }
        all.RemoveAll(x => x == null); return all;
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var mesh in Meshes()) DestroyImmediate(mesh);
        if (barrierSurface != null) DestroyImmediate(barrierSurface);
        if (material != null) DestroyImmediate(material);
        if (groundMaterial != null) DestroyImmediate(groundMaterial);
        if (gameObject != null) DestroyImmediate(gameObject);
    }

    private void OnDestroy()
    {
        if (disposed) return; disposed = true;
        foreach (var mesh in Meshes()) Kill(mesh);
        if (barrierSurface != null) Kill(barrierSurface);
        if (material != null) Kill(material);
        if (groundMaterial != null) Kill(groundMaterial);
    }
}
#endif
