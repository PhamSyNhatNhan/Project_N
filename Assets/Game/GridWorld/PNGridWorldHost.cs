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
//     change), and rebuilding a chunk only swaps its mesh, never adds or removes children of the registered root. The ground is drawn with PN/GroundSurface: the baked chunk picture (PNGroundView, GS5) or, until a chunk is baked, the
//     placeholder colour of each cell's material (vertex colours).
// VI: Phía Unity của world lưới: một root, mỗi mảnh 32x32 một con (mesh nền + collider layer 13; mảnh có ô đặc thì thêm con tường layer 9). Ô là sự thật; lớp này giữ mesh/collider khớp phiên bản của mảnh.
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
    public int PendingChunks { get { int n = 0; for (int i = 0; i < built.Length; i++) if (built[i] != Data.ChunkVersionAt(i)) n++; return n; } }
    public int ChunkObjectCount { get { int n = 0; foreach (var go in chunkObjects) if (go != null) n++; return n; } }
    public int WallObjectCount { get { int n = 0; foreach (var go in wallObjects) if (go != null) n++; return n; } }
    private Color32[] groundColors;
    // The terrain of every palette entry and the barrier layer each terrain besides land has (Docs/SandboxPlan.md G12). Where two cells of different terrain meet, a thin barrier is built inside the cell of each terrain
    // that has a layer, on that layer: a body is stopped by the barrier of every terrain its locomotion cannot stand on (it lists the layers it ignores). The edge of the world is not a border between terrains: BuildEdge closes it.
    private EveId[] paletteTerrain;
    private IReadOnlyDictionary<EveId, int> barrierLayers;
    private readonly Dictionary<(int chunk, int layer), GameObject> barrierObjects = new Dictionary<(int, int), GameObject>();
    public const float BarrierDepth = .5f;   // the barrier fills this part of the cell it stands in (0.25 m for a 0.5 m cell)
    public IReadOnlyDictionary<EveId, int> BarrierLayers => barrierLayers;
    public int BarrierObjectCount => barrierObjects.Count;
    public EveId TerrainOfPalette(int index) => paletteTerrain[index];
    // The terrain of a cell (the terrain of its ground); an invalid id outside the world.
    // The terrain of a cell: the terrain of its derived ground (Docs/GroundSurfacePlan.md 3.2, the top layer at the cell's centre); void where nothing covers it.
    public EveId TerrainAt(int x, int z) { if (!Data.InBounds(x, z)) return default; int g = Data.GroundAt(x, z); return g < paletteTerrain.Length ? paletteTerrain[g] : PNTerrainIds.Void; }
    private GameObject[] chunkObjects, wallObjects;
    private Mesh[] groundMeshes, wallMeshes;
    private int[] built;
    private Material material;
    // The ground's own material (Docs/GroundSurfacePlan.md GS5, shader PN/GroundSurface): the baked chunk picture where PNGroundView gave one (per renderer), the placeholder colour elsewhere. Walls keep `material`.
    private Material groundMaterial;
    public Material GroundMaterial => groundMaterial != null ? groundMaterial : material;
    // The ground renderer of a chunk (null until the chunk is built); PNGroundView sets its baked picture.
    public MeshRenderer ChunkRenderer(int index) => chunkObjects[index] != null ? chunkObjects[index].GetComponent<MeshRenderer>() : null;
    private bool disposed;
    // Solid cells are invisible walls in the game: their colliders stay, their mesh is not drawn (a thing that should look like a wall is a placeable with a picture). The map tool turns the picture on.
    private bool showWalls;
    public bool ShowWalls
    {
        get => showWalls;
        set { showWalls = value; foreach (var go in wallObjects) { var r = go != null ? go.GetComponent<MeshRenderer>() : null; if (r != null) r.enabled = value; } }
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
        host.chunkObjects = new GameObject[n]; host.wallObjects = new GameObject[n]; host.groundMeshes = new Mesh[n]; host.wallMeshes = new Mesh[n]; host.built = new int[n];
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
        int count = 0;
        for (int cz = 0; cz < Data.ChunksZ; cz++) for (int cx = 0; cx < Data.ChunksX; cx++)
        {
            BuildChunk(cx, cz);
            if (++count % chunksPerStep == 0) yield return null;
        }
    }

    // Rebuilds up to `budget` chunks whose data changed since they were built; returns how many.
    public int RebuildDirty(int budget)
    {
        if (disposed || Data == null) return 0;
        int done = 0;
        for (int i = 0; i < built.Length && done < budget; i++)
        {
            if (built[i] == Data.ChunkVersionAt(i)) continue;
            BuildChunk(i % Data.ChunksX, i / Data.ChunksX); done++;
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

    public void BuildChunk(int cx, int cz)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNGridWorldHost));
        int index = Data.ChunkIndex(cx, cz); var region = Data.ChunkRegion(cx, cz); float cell = Data.CellSize;
        int version = Data.ChunkVersionAt(index);
        // ---- ground ----
        Begin();
        bool flat = true; short level = Data.HeightRaw(region.X0, region.Z0);
        for (int z = region.Z0; z <= region.Z1; z++) for (int x = region.X0; x <= region.X1; x++)
        {
            if (Data.HeightRaw(x, z) != level) flat = false;
            if (Data.IsSolid(x, z) && (HideWall == null || !HideWall(x, z))) continue;   // a solid cell under a pictured thing (PL4) keeps its ground: the picture stands on it
            float y = Data.Height(x, z); int g = Data.GroundAt(x, z); var color = g < groundColors.Length ? groundColors[g] : new Color32(0, 0, 0, 0);
            // A ground that is nothing (`project_n:void`) has no picture but keeps a floor collider: its vertex colour is clear, so the quad is there for the collider only. Standing over a hole is the fall rule's business
            // (PNTraversal), not physics: the world never drops anyone through the floor.
            AddQuad(new Vector3(x * cell, y, z * cell), new Vector3(x * cell, y, (z + 1) * cell), new Vector3((x + 1) * cell, y, (z + 1) * cell), new Vector3((x + 1) * cell, y, z * cell), Vector3.up, color);
        }
        // UV 0..1 across the chunk (the baked picture covers exactly the chunk).
        float chunkMetres = PNGridWorldLimits.ChunkCells * cell, u0 = region.X0 * cell, v0 = region.Z0 * cell;
        foreach (var v in vertices) uvs.Add(new Vector2((v.x - u0) / chunkMetres, (v.z - v0) / chunkMetres));
        var chunk = chunkObjects[index];
        if (chunk == null)
        {
            chunk = new GameObject("chunk " + cx + "_" + cz) { layer = GroundLayer };
            chunk.transform.SetParent(transform, false);
            chunk.AddComponent<MeshFilter>(); var renderer = chunk.AddComponent<MeshRenderer>(); renderer.sharedMaterial = GroundMaterial; renderer.sortingOrder = GroundSortingOrder;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            chunkObjects[index] = chunk;
        }
        groundMeshes[index] = Fill(groundMeshes[index], "ground " + cx + "_" + cz);
        chunk.GetComponent<MeshFilter>().sharedMesh = groundMeshes[index];
        foreach (var old in chunk.GetComponents<Collider>()) DestroyImmediate(old);
        if (flat)
        {
            var box = chunk.AddComponent<BoxCollider>(); float size = PNGridWorldLimits.ChunkCells * cell;
            box.center = new Vector3((region.X0 * cell) + size * .5f, level * PNGridWorldLimits.HeightStep - .05f, (region.Z0 * cell) + size * .5f); box.size = new Vector3(size, .1f, size);
        }
        else chunk.AddComponent<MeshCollider>().sharedMesh = groundMeshes[index];
        BuildBarriers(chunk, index, region);
        // ---- walls ----
        Begin();
        bool anySolid = false;
        for (int z = region.Z0; z <= region.Z1; z++) for (int x = region.X0; x <= region.X1; x++)
        {
            if (!Data.IsSolid(x, z)) continue;
            anySolid = true;
            if (HideWall != null && HideWall(x, z)) continue;
            float y0 = Data.Height(x, z), y1 = y0 + PNGridWorldLimits.WallHeight; float x0 = x * cell, x1 = (x + 1) * cell, z0 = z * cell, z1 = (z + 1) * cell;
            var gray = new Color32(104, 104, 112, 255); var side = new Color32(84, 84, 92, 255);
            AddQuad(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), Vector3.up, gray);
            if (Open(x - 1, z)) AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), Vector3.left, side);
            if (Open(x + 1, z)) AddQuad(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.right, side);
            if (Open(x, z - 1)) AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), Vector3.back, side);
            if (Open(x, z + 1)) AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.forward, side);
        }
        var walls = wallObjects[index];
        if (!anySolid)
        {
            if (walls != null) { Kill(walls); wallObjects[index] = null; }
            if (wallMeshes[index] != null) { Kill(wallMeshes[index]); wallMeshes[index] = null; }
        }
        else
        {
            if (walls == null)
            {
                walls = new GameObject("walls " + cx + "_" + cz) { layer = WallLayer };
                walls.transform.SetParent(chunk.transform, false);
                walls.AddComponent<MeshFilter>(); var renderer = walls.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material; renderer.sortingOrder = GroundSortingOrder; renderer.enabled = showWalls;
                wallObjects[index] = walls;
            }
            wallMeshes[index] = Fill(wallMeshes[index], "walls " + cx + "_" + cz);
            walls.GetComponent<MeshFilter>().sharedMesh = wallMeshes[index];
            foreach (var old in walls.GetComponents<Collider>()) DestroyImmediate(old);
            AddWallBoxes(walls, region);
        }
        if (built[index] < 0) ChunksBuilt++; else Rebuilds++;
        built[index] = version;
    }

    // ---- barriers between terrains (G12; along the ground's polygons since GS3, Docs/GroundSurfacePlan.md 6) ----
    // The borders a chunk owns (PNGroundBorders: ground cell edges and polygon edges, joined into straight runs) get, on the side of every terrain that has a layer, a thin box from the border line into that terrain,
    // on the terrain's layer. A border along x or z is a BoxCollider; a slanted one (diagonals, arcs) goes into one MeshCollider per (chunk, layer) made of closed thin prisms. The child object of a (chunk, layer)
    // pair is kept between rebuilds; only its colliders (and its prism mesh) are replaced.
    public const float BarrierOverlap = .01f;   // each box reaches this far past the ends of its border, so the boxes of a bend leave no seam
    private readonly Dictionary<(int chunk, int layer), Mesh> barrierMeshes = new Dictionary<(int, int), Mesh>();
    // Barriers are invisible walls without friction: a body pressed into a slanted bank at an angle slides along it instead of sticking (the default friction stopped it; GS3 Play review).
    private PhysicsMaterial barrierSurface;
    private PhysicsMaterial BarrierSurface => barrierSurface != null ? barrierSurface : barrierSurface = new PhysicsMaterial("barrier") { dynamicFriction = 0, staticFriction = 0, frictionCombine = PhysicsMaterialCombine.Minimum, bounciness = 0, bounceCombine = PhysicsMaterialCombine.Minimum };
    private EveId[] terrainClasses;
    private int[] paletteClass;
    private int voidClass;
    // Counters of the last build of all chunks (for checks and the GS3 measurements).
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
    private void BuildBarriers(GameObject chunk, int index, PNGridRegion region)
    {
        PrepareClasses();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        int cx = index % Data.ChunksX, cz = index / Data.ChunksX;
        var borders = barrierLayers.Count == 0 ? new List<PNGroundBorder>() : PNGroundBorders.ForChunk(Data, cx, cz, ClassOf);
        float cell = Data.CellSize, depth = cell * BarrierDepth;
        foreach (var pair in barrierLayers)
        {
            var key = (index, pair.Value); barrierObjects.TryGetValue(key, out var holder);
            if (holder != null) foreach (var old in holder.GetComponents<Collider>()) DestroyImmediate(old);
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
                if (holder == null)
                {
                    holder = new GameObject("barrier " + pair.Key.Path) { layer = pair.Value };
                    holder.transform.SetParent(chunk.transform, false); barrierObjects[key] = holder;
                }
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
            barrierMeshes.TryGetValue(key, out var mesh);
            if (prisms > 0)
            {
                if (mesh == null) { mesh = new Mesh { name = "barrier " + index + "_" + pair.Value }; mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; barrierMeshes[key] = mesh; }
                else mesh.Clear();
                mesh.SetVertices(prismVertices); mesh.SetTriangles(prismTriangles, 0); mesh.RecalculateBounds();
                var collider = holder.AddComponent<MeshCollider>(); collider.sharedMesh = mesh; collider.sharedMaterial = BarrierSurface;
            }
            else if (mesh != null) { barrierMeshes.Remove(key); Kill(mesh); }
            if (boxes + prisms == 0 && holder != null) { barrierObjects.Remove(key); Kill(holder); }
            boxCounts[key] = boxes; prismCounts[key] = prisms;
        }
        BarrierBoxCount = boxCounts.Values.Sum(); BarrierPrismCount = prismCounts.Values.Sum();
        BarrierMilliseconds += (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }
    private readonly Dictionary<(int, int), int> boxCounts = new Dictionary<(int, int), int>(), prismCounts = new Dictionary<(int, int), int>();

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

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var mesh in groundMeshes ?? Array.Empty<Mesh>()) if (mesh != null) DestroyImmediate(mesh);
        foreach (var mesh in wallMeshes ?? Array.Empty<Mesh>()) if (mesh != null) DestroyImmediate(mesh);
        foreach (var mesh in barrierMeshes.Values) if (mesh != null) DestroyImmediate(mesh);
        barrierMeshes.Clear();
        if (barrierSurface != null) DestroyImmediate(barrierSurface);
        if (material != null) DestroyImmediate(material);
        if (groundMaterial != null) DestroyImmediate(groundMaterial);
        if (gameObject != null) DestroyImmediate(gameObject);
    }

    private void OnDestroy()
    {
        if (disposed) return; disposed = true;
        foreach (var mesh in groundMeshes ?? Array.Empty<Mesh>()) if (mesh != null) Kill(mesh);
        foreach (var mesh in wallMeshes ?? Array.Empty<Mesh>()) if (mesh != null) Kill(mesh);
        foreach (var mesh in barrierMeshes.Values) if (mesh != null) Kill(mesh);
        barrierMeshes.Clear();
        if (barrierSurface != null) Kill(barrierSurface);
        if (material != null) Kill(material);
        if (groundMaterial != null) Kill(groundMaterial);
    }
}
#endif
