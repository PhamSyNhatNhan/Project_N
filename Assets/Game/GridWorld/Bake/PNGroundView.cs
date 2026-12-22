#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// EN: The baked ground of a grid world in the game (Docs/GroundSurfacePlan.md 5.1, GS5). Sits on the grid host's root and gives each chunk near the view a picture made by PNGroundBaker: the canvas (chunk +
//     BorderCells ground cells around it) is baked into a pooled temporary, the chunk part is copied into the chunk's own texture (with mips) and handed to the chunk's renderer (PN/GroundSurface,
//     MaterialPropertyBlock). A chunk without a picture draws the placeholder colours.
//     - Which chunks: the chunk under the view's focus (where the view camera's forward ray meets the floor) and the ring ViewRadius around it are wanted and baked nearest first; pictures are released least
//       recently wanted first once the textures pass the memory budget, never a wanted one. A world whose every chunk fits the budget keeps them all (rooms, the hall).
//     - Edits: a chunk's picture depends on its 3 x 3 neighbourhood (the border reaches BorderCells ground cells into the neighbours); the sum of their chunk versions is its signature, and a resident chunk whose
//       signature changed is baked again (the old picture stays until then). Several edits in one frame cost one bake.
//     - Budget: at most BakesPerFrame chunks per frame, and none once BakeBudgetMs of this frame's submit time is spent (the first bake of a frame always runs). Under the loading cover Prepare bakes the first ring.
//     - Density: the player's ground sharpness (Settings, machine-local: 64 / 32 / 16 px/m; until chosen PC 64, phone 16), lowered when the canvas would pass 4096 px (big cells). A changed choice rebakes
//       the loaded worlds (Suspend / Resume, driven by PNGroundDetailApply). The memory budget stays the device's.
//     Presentation only: every machine bakes its own cells (host or replica), nothing is sent. No camera (a headless run) = nothing is baked.
// VI: Nền nướng trong game: mỗi chunk gần tầm nhìn có ảnh riêng (có mip) gắn vào renderer của chunk; ngoài ngân sách bộ nhớ thì nhả theo LRU; sửa ô thì nướng lại chunk và hàng xóm; tối đa N chunk mỗi khung.
public sealed class PNGroundView : MonoBehaviour
{
    public static int ViewRadius = 1;                // chunks around the focus chunk that are wanted (3 x 3)
    public static Camera CameraOverride;             // checks: the camera whose focus is used instead of the view camera
    public const int MaxCanvasPixels = 4096;
    public const int PictureBorder = 8;              // without it filtering stops at the chunk edge and the join shows as a line at a low density (seen on a phone at 16 px/m); 8 keeps three mips whole
    public const int PoolSize = 2;                   // released pictures kept for reuse (outside the budget)
    public static int BakesPerFrame = 1;
    public static double BakeBudgetMs = 4;
    public static long PcMemoryBudget = 160L << 20, PhoneMemoryBudget = 32L << 20;   // bytes of chunk pictures (with mips)

    public PNGridWorldHost Host { get; private set; }
    public float PixelsPerMetre { get; private set; }
    public int ChunkPixels { get; private set; }       // the side of the chunk itself; its picture also holds PictureBorder pixels of the neighbours on every side
    public int PicturePixels => ChunkPixels + 2 * PictureBorder;
    public long MemoryBudget { get; set; }
    public long BytesPerChunk { get; private set; }
    public int Resident => resident.Count;
    public int Bakes { get; private set; }
    public double LastBakeMs { get; private set; }
    public double MaxBakeMs { get; private set; }
    public double TotalBakeMs { get; private set; }
    public int Released { get; private set; }
    public int PendingWanted { get { int n = 0; foreach (var i in wanted) if (NeedsBake(i)) n++; return n; } }
    public Vector2Int FocusChunk { get; private set; }

    private PNGroundBaker baker;
    private static readonly List<PNGroundView> live = new List<PNGroundView>();
    public static IReadOnlyList<PNGroundView> Live => live;
    public Vector3 LastFocus { get; private set; }
    public bool Suspended => !disposed && baker == null;
    private Func<string, PNGroundBaker.Look> lookByMaterial;
    private IReadOnlyDictionary<string, SortedDictionary<string, double>> weights;
    private RenderTexture canvas;
    private readonly Dictionary<int, RenderTexture> resident = new Dictionary<int, RenderTexture>();
    private readonly Dictionary<int, long> signatureOf = new Dictionary<int, long>();
    private readonly Dictionary<int, int> lastWanted = new Dictionary<int, int>();
    private readonly Stack<RenderTexture> pool = new Stack<RenderTexture>();
    private readonly List<int> wanted = new List<int>();
    private MaterialPropertyBlock block;
    private int frame;
    private bool disposed;
    private static readonly int BakedId = Shader.PropertyToID("_Baked"), BakedOnId = Shader.PropertyToID("_BakedOn"), BakedPartId = Shader.PropertyToID("_BakedPart");

    // The density in force on this machine: the Settings choice, or the device's own while nothing was chosen.
    public static float Density => PNSettingsService.GroundPixelsPerMetre;
    public static bool CanBake => SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;

    // Adds the view to the host's root. `looks` maps a material id to its look (null = placeholder colour).
    public static PNGroundView Create(PNGridWorldHost host, Func<string, PNGroundBaker.Look> looks, float pixelsPerMetre, IReadOnlyDictionary<string, SortedDictionary<string, double>> surfaceWeights = null)
    {
        if (host == null) throw new ArgumentNullException(nameof(host));
        if (looks == null) throw new ArgumentNullException(nameof(looks));
        var view = host.gameObject.AddComponent<PNGroundView>();
        view.Host = host; view.lookByMaterial = looks; view.weights = surfaceWeights;
        view.BuildBaker(pixelsPerMetre);
        view.MemoryBudget = Application.isMobilePlatform ? PhoneMemoryBudget : PcMemoryBudget;
        view.block = new MaterialPropertyBlock();
        live.Add(view);
        return view;
    }

    private void BuildBaker(float pixelsPerMetre)
    {
        var data = Host.Data;
        float canvasMetres = (data.GroundPerChunk + 2 * PNGroundBaker.BorderCells) * data.CellSize * data.GroundFactor;
        PixelsPerMetre = Mathf.Min(pixelsPerMetre, Mathf.Floor(MaxCanvasPixels / canvasMetres));
        var looks = lookByMaterial;
        baker = new PNGroundBaker(data, m => m < data.Palette.Count ? looks(data.Palette[m]) : null, PixelsPerMetre) { SurfaceWeights = weights };
        ChunkPixels = baker.ChunkPixels.width;
        BytesPerChunk = (long)PicturePixels * PicturePixels * 4 * 4 / 3;
    }

    // A changed density: every picture and the baker go (the chunks draw the placeholder colours meanwhile), so the shared looks may be rebuilt at the new size. Resume builds the baker again; the view
    // then bakes as usual (or Prepare bakes the ring at once).
    public void Suspend()
    {
        if (disposed || baker == null) return;
        foreach (var index in new List<int>(resident.Keys)) ReleaseChunk(index);
        DropTextures();
        baker.Dispose(); baker = null;
    }
    public void Resume(float pixelsPerMetre)
    {
        if (disposed || Host == null || Host.Data == null) return;
        Suspend(); BuildBaker(pixelsPerMetre);
    }

    private bool KeepsAll => (long)Host.Data.ChunkCount * BytesPerChunk <= MemoryBudget;

    // Under the loading cover: bakes the wanted ring around `focus` (or every chunk when the world fits the budget), up to `budgetMs` of submit time per frame. The world is ready when it ends.
    public IEnumerator Prepare(Vector3 focus, double budgetMs = 30)
    {
        if (baker == null) yield break;
        ChooseWanted(focus, all: KeepsAll);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var index in new List<int>(wanted))
        {
            if (baker == null) yield break;                              // suspended or disposed while waiting
            if (!NeedsBake(index)) continue;
            BakeChunk(index);
            if (clock.Elapsed.TotalMilliseconds >= budgetMs) { yield return null; clock.Restart(); }
        }
    }

    private void LateUpdate()
    {
        if (disposed || baker == null || Host == null || Host.Data == null) return;
        frame++;
        var camera = CameraOverride != null ? CameraOverride : PNViewCamera.Current;
        if (camera == null) return;
        ChooseWanted(Focus(camera), all: false);
        Trim(0);   // a lowered budget (a later Settings level) or a view that moved on releases what is no longer wanted
        // Resident chunks whose neighbourhood changed are baked again, nearest first like the wanted ones (after them).
        var clock = System.Diagnostics.Stopwatch.StartNew(); int baked = 0;
        foreach (var index in wanted)
        {
            if (baked >= BakesPerFrame || (baked > 0 && clock.Elapsed.TotalMilliseconds >= BakeBudgetMs)) return;
            if (NeedsBake(index)) { BakeChunk(index); baked++; }
        }
        foreach (var index in new List<int>(resident.Keys))
        {
            if (baked >= BakesPerFrame || (baked > 0 && clock.Elapsed.TotalMilliseconds >= BakeBudgetMs)) return;
            if (NeedsBake(index)) { BakeChunk(index); baked++; }
        }
    }

    // Where the view camera's forward ray meets the floor (y = 0 plane); the camera position when it looks up or sideways.
    private static Vector3 Focus(Camera camera)
    {
        var t = camera.transform; var forward = t.forward;
        if (forward.y < -.05f) { float d = -t.position.y / forward.y; if (d > 0 && d < 500) return t.position + forward * d; }
        return t.position;
    }

    private void ChooseWanted(Vector3 focus, bool all)
    {
        var data = Host.Data; float chunkMetres = PNGridWorldLimits.ChunkCells * data.CellSize;
        int fx = Mathf.Clamp(Mathf.FloorToInt(focus.x / chunkMetres), 0, data.ChunksX - 1), fz = Mathf.Clamp(Mathf.FloorToInt(focus.z / chunkMetres), 0, data.ChunksZ - 1);
        FocusChunk = new Vector2Int(fx, fz); LastFocus = focus;
        wanted.Clear();
        int radius = all || KeepsAll ? Math.Max(data.ChunksX, data.ChunksZ) : ViewRadius;
        for (int z = Math.Max(0, fz - radius); z <= Math.Min(data.ChunksZ - 1, fz + radius); z++)
            for (int x = Math.Max(0, fx - radius); x <= Math.Min(data.ChunksX - 1, fx + radius); x++)
            {
                int index = data.ChunkIndex(x, z); wanted.Add(index); lastWanted[index] = frame;
            }
        wanted.Sort((a, b) => Distance(a, fx, fz).CompareTo(Distance(b, fx, fz)));
    }
    private int Distance(int index, int fx, int fz) { int x = index % Host.Data.ChunksX, z = index / Host.Data.ChunksX; return Math.Max(Math.Abs(x - fx), Math.Abs(z - fz)) * 1000 + Math.Abs(x - fx) + Math.Abs(z - fz); }

    // The chunk versions of the 3 x 3 neighbourhood (a version only grows, so the sum changes whenever one of them does).
    private long Signature(int index)
    {
        var data = Host.Data; int cx = index % data.ChunksX, cz = index / data.ChunksX; long sum = 0;
        for (int z = Math.Max(0, cz - 1); z <= Math.Min(data.ChunksZ - 1, cz + 1); z++)
            for (int x = Math.Max(0, cx - 1); x <= Math.Min(data.ChunksX - 1, cx + 1); x++) sum += data.ChunkVersionAt(data.ChunkIndex(x, z)) + 1;
        return sum;
    }
    // A chunk needs a bake when it has no picture or its neighbourhood changed, and its mesh exists.
    private bool NeedsBake(int index) => Host.ChunkRenderer(index) != null && (!resident.ContainsKey(index) || signatureOf[index] != Signature(index));

    public void BakeChunk(int index)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNGroundView));
        if (baker == null) return;
        var data = Host.Data; int cx = index % data.ChunksX, cz = index / data.ChunksX;
        var renderer = Host.ChunkRenderer(index); if (renderer == null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!resident.TryGetValue(index, out var picture)) { Trim(1); picture = Take(); resident[index] = picture; }
        if (canvas == null) canvas = new RenderTexture(baker.CanvasPixels, baker.CanvasPixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "ground canvas", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        baker.Bake(cx, cz, canvas);
        // The chunk part of the canvas and its border into the chunk's picture, then its mips.
        var rect = baker.ChunkPixels; float scale = (float)PicturePixels / baker.CanvasPixels;
        Graphics.Blit(canvas, picture, new Vector2(scale, scale), new Vector2((float)(rect.x - PictureBorder) / baker.CanvasPixels, (float)(rect.y - PictureBorder) / baker.CanvasPixels));
        picture.GenerateMips();
        signatureOf[index] = Signature(index);
        renderer.GetPropertyBlock(block); block.SetTexture(BakedId, picture); block.SetFloat(BakedOnId, 1); block.SetVector(BakedPartId, new Vector4((float)ChunkPixels / PicturePixels, (float)PictureBorder / PicturePixels, 0, 0)); renderer.SetPropertyBlock(block);
        Bakes++; LastBakeMs = clock.Elapsed.TotalMilliseconds; TotalBakeMs += LastBakeMs; if (LastBakeMs > MaxBakeMs) MaxBakeMs = LastBakeMs;
    }

    private RenderTexture Take()
    {
        if (pool.Count > 0) return pool.Pop();
        var rt = new RenderTexture(PicturePixels, PicturePixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        { name = "ground chunk", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
        rt.Create(); return rt;
    }

    // Releases the least recently wanted pictures (never a wanted one) until `extra` more fit the budget.
    private void Trim(int extra)
    {
        while ((resident.Count + extra) * BytesPerChunk > MemoryBudget)
        {
            int victim = -1, oldest = int.MaxValue;
            foreach (var index in resident.Keys)
            {
                if (wanted.Contains(index)) continue;
                int seen = lastWanted.TryGetValue(index, out var f) ? f : -1;
                if (seen < oldest) { oldest = seen; victim = index; }
            }
            if (victim < 0) return;      // everything resident is wanted: go over the budget rather than drop a wanted chunk
            ReleaseChunk(victim);
        }
    }

    private void ReleaseChunk(int index)
    {
        if (!resident.TryGetValue(index, out var picture)) return;
        resident.Remove(index); signatureOf.Remove(index); Released++;
        if (pool.Count < PoolSize) pool.Push(picture); else { picture.Release(); Kill(picture); }   // a few spare pictures for the next bakes; the rest gives its memory back
        var renderer = Host.ChunkRenderer(index);
        if (renderer != null) { renderer.GetPropertyBlock(block); block.SetFloat(BakedOnId, 0); block.SetTexture(BakedId, Texture2D.whiteTexture); renderer.SetPropertyBlock(block); }
    }

    // True when chunk `index` currently draws a baked picture.
    public bool HasPicture(int index) => resident.ContainsKey(index);
    public RenderTexture PictureOf(int index) => resident.TryGetValue(index, out var p) ? p : null;

    private static void Kill(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        live.Remove(this);
        DropTextures();
        baker?.Dispose(); baker = null;
    }
    private void DropTextures()
    {
        foreach (var rt in resident.Values) { rt.Release(); Kill(rt); }
        foreach (var rt in pool) { rt.Release(); Kill(rt); }
        resident.Clear(); pool.Clear(); signatureOf.Clear();
        if (canvas != null) { canvas.Release(); Kill(canvas); canvas = null; }
    }
    private void OnDestroy() => Dispose();
}
#endif
