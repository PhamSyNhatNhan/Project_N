#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// EN: The baked ground of a grid world in the game (Docs/GroundSurfacePlan.md 5.1, GS5; drawn in parts since 2026-12-24, Docs/PlaceablePagesPlan.md 16). Sits on the grid host's root and gives each chunk near
//     the view a picture made by PNGroundBaker: its parts (PNGroundParts, about 256 px) are drawn one after the other onto a small canvas and copied into the chunk's own texture; when all are there it gets its mips
//     and is handed to the chunk's renderer (PN/GroundSurface, MaterialPropertyBlock). A chunk without a picture draws the placeholder colours.
//     - Which chunks: the chunk under the view's focus (where the view camera's forward ray meets the floor), the ring ViewRadius around it and whatever else is on the screen or within Margin of it (PNGroundSight: a
//       long screen seen from afar shows more than the ring) are wanted, drawn nearest first; then, when the budget has room,
//       those that will be wanted where the view gets to in AheadSeconds. Pictures are released least recently wanted first once the textures pass the memory budget, never a wanted one. A world whose every
//       chunk fits the budget keeps them all (rooms, the hall).
//     - Edits: PNGroundWatch says which ground cells LOOK different; only the parts within reach of one are drawn again, onto a copy of the picture (the old one stays on the chunk until all are done, so an edit
//       never shows half). What changes nothing to see (a thing put down, a kept shape) costs nothing.
//     - Budget: one part a frame (CalmWork), begun AheadSeconds before it is needed; more when somebody waits: up to WorkPerFrame for what changed or is about to come on the screen, up to SeenTimes as much while a
//       chunk on the screen has no picture (after a jump). It grows and shrinks with what the card can take (PNPicturePace). At most BakeBudgetMs of submit time; those on the screen without a picture come first.
//       Under the loading cover Prepare draws the first ring.
//     - Density: the player's ground sharpness (Settings, machine-local: 64 / 32 / 16 px/m; until chosen PC 64, a phone 32 or 16 by its memory), lowered when the whole canvas would pass 4096 px (big cells). A changed choice rebakes
//       the loaded worlds (Suspend / Resume, driven by PNGroundDetailApply). The memory follows the player's choice within what the machine bears (PNPictureBudget).
//     Presentation only: every machine bakes its own cells (host or replica), nothing is sent. No camera (a headless run) = nothing is baked.
// VI: Nền nướng trong game: mỗi chunk gần tầm nhìn có ảnh riêng (có mip) gắn vào renderer của chunk; ngoài ngân sách bộ nhớ thì nhả theo LRU; mỗi khung chỉ vẽ vài mảnh, sửa ô thì chỉ vẽ lại các mảnh quanh ô đổi hình.
public sealed class PNGroundView : MonoBehaviour
{
    public static int ViewRadius = 1;                // chunks around the focus chunk that are wanted (3 x 3)
    public static bool WholeScreen = true;           // checks: false = the ring alone, as before 2026-12-24
    public static Camera CameraOverride;             // checks: the camera whose focus is used instead of the view camera
    public const int MaxCanvasPixels = 4096;
    public const int PictureBorder = PNGroundBaker.PictureBorder;   // without it filtering stops at the chunk edge and the join shows as a line at a low density (seen on a phone at 16 px/m); 8 keeps three mips whole
    public const int PoolSize = 2;                   // released pictures kept for reuse (outside the budget)
    public static double BakeBudgetMs = 4;
    public static long WorkOverride;                 // checks: another WorkPerFrame (0 = the machine's own)
    // What a frame may draw when somebody waits for it: about 4 ms of a GTX 1650 Ti at its full clock, which takes 2.5 ms for a million, three or four times as long at the clock it rests at (a chunk at 64 px/m with
    // three layers: 9 million in 16 parts of 1.4 ms; at once it was 24 ms). A phone at 16 px/m: about a chunk, one part.
    public static long WorkPerFrame => WorkOverride > 0 ? WorkOverride : PNSettingsService.PictureBudget.Phone ? 500000 : 1600000;
    private const float Margin = 3;                  // metres past the edge of the screen: a view that turns round while it dashes (20 m/s) still gives a chunk its time
    private const int SightChunks = 3;               // how far from the focus a chunk on the screen may lie; what a level view shows beyond that keeps the placeholder colours
    private const float AheadSeconds = 1.5f, Jump = 8;   // a view that moves further than Jump metres in a frame did not walk there
    private const int SeenTimes = 5, CoverTimes = 8;
    private const long CalmWork = 500000;            // one part, the first always being drawn
    private const float SoonSeconds = .5f; private const long SoonWork = 1000000;   // for a chunk without a picture that comes on the screen that soon: may grow to at least so much a frame (enough at 30 m/s with three layers at 64 px/m)

    public PNGridWorldHost Host { get; private set; }
    public float PixelsPerMetre { get; private set; }
    public int ChunkPixels { get; private set; }       // the side of the chunk itself; its picture also holds PictureBorder pixels of the neighbours on every side
    public int PicturePixels => ChunkPixels + 2 * PictureBorder;
    public long MemoryBudget { get; set; }
    public long BytesPerChunk { get; private set; }
    public int Resident => resident.Count;
    public int Bakes { get; private set; }             // pictures finished (new, or with changed parts)
    public int PartsDrawn { get; private set; }
    public double LastBakeMs { get; private set; }
    public double MaxBakeMs { get; private set; }
    public double TotalBakeMs { get; private set; }
    public int Released { get; private set; }
    public int PendingWanted { get { int n = 0; foreach (var i in wanted) if (NeedsBake(i)) n++; return n; } }
    public int MissingWanted { get { int n = 0; foreach (var i in wanted) if (!resident.ContainsKey(i) && Host.ChunkRenderer(i) != null) n++; return n; } }
    public Vector2Int FocusChunk { get; private set; }

    private PNGroundBaker baker;
    public PNGroundBaker Baker => baker;
    private static readonly List<PNGroundView> live = new List<PNGroundView>();
    public static IReadOnlyList<PNGroundView> Live => live;
    public Vector3 LastFocus { get; private set; }
    public bool Suspended => !disposed && baker == null;
    private Func<string, PNGroundBaker.Look> lookByMaterial;
    private IReadOnlyDictionary<string, SortedDictionary<string, double>> weights;
    private RenderTexture canvas;                      // of one part
    // A picture on the way: the parts still to draw and what they are drawn onto (a new texture, or a copy of the picture the chunk shows).
    // Since: the frame it was begun. Later: parts that changed when it had been under way for Patience frames; drawn next, so a chunk that is dug without pause still shows what was done so far.
    private sealed class Work { public ulong Due, Later; public int Since; public RenderTexture Making; public double Milliseconds; }
    private const int Patience = 15;
    private readonly Dictionary<int, Work> works = new Dictionary<int, Work>();
    private readonly List<int> ahead = new List<int>(), order = new List<int>();
    private readonly List<PNGroundCellChange> changes = new List<PNGroundCellChange>();
    private readonly HashSet<int> watched = new HashSet<int>();
    private PNGroundWatch watch;
    private bool rewatch;
    private PNGroundSight sight;                       // what the camera shows of the floor, from its focus
    private Vector3 speed;
    private readonly PNPicturePace pace = new PNPicturePace();
    public PNPicturePace Pace => pace;
    private readonly Dictionary<int, RenderTexture> resident = new Dictionary<int, RenderTexture>();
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
        view.MemoryBudget = PNSettingsService.PictureBudget.GroundBytes;
        view.block = new MaterialPropertyBlock();
        live.Add(view); host.PictureShown += view.Show;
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
        watch = new PNGroundWatch(data, m => { var look = m < data.Palette.Count ? looks(data.Palette[m]) : null; return look != null && (look.IsFrames || look.IsStrokes); });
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
        var eye = CameraOverride != null ? CameraOverride : PNViewCamera.Current; if (eye != null) sight = Sight(eye, Focus(eye));   // the camera is not there yet, but it will look the same way
        ChooseWanted(focus, all: KeepsAll);
        Notice(); var clock = System.Diagnostics.Stopwatch.StartNew(); long spent = 0;
        foreach (var index in new List<int>(wanted))
        {
            if (baker == null) yield break;                              // suspended or disposed while waiting
            if (!NeedsBake(index)) continue;
            Begin(index);
            while (works.TryGetValue(index, out var work))
            {
                spent += Advance(index, work);
                if (clock.Elapsed.TotalMilliseconds < budgetMs && spent < WorkPerFrame * CoverTimes) continue;
                yield return null; if (baker == null) yield break; clock.Restart(); spent = 0;
            }
        }
    }

    private void LateUpdate()
    {
        if (disposed || baker == null || Host == null || Host.Data == null) return;
        frame++;
        var camera = CameraOverride != null ? CameraOverride : PNViewCamera.Current;
        if (camera == null) return;
        var focus = Focus(camera); Follow(focus); sight = Sight(camera, focus);
        ChooseWanted(focus, all: false);
        Trim(0);   // a lowered budget (a later Settings level) or a view that moved on releases what is no longer wanted
        Notice();
        // The wanted chunks without a picture first (else steady digging nearby would keep them waiting), those on the screen before the others, nearest first; then in turn the changed ones and those the view is
        // heading for; then what changed elsewhere.
        order.Clear(); bool soon = false, changed = false; int shown = 0;
        foreach (int index in wanted)
        {
            if (resident.ContainsKey(index) || Host.ChunkRenderer(index) == null) continue;
            if (Comes(index, out bool shows)) { if (shows) { order.Insert(shown++, index); continue; } soon = true; }
            order.Add(index);
        }
        bool turn = (frame & 1) == 0; if (turn) Changed();
        foreach (int index in ahead) if (works.ContainsKey(index) || !resident.ContainsKey(index) && Host.ChunkRenderer(index) != null && HasRoom()) { order.Add(index); if (!soon) soon = Comes(index, out _); }
        if (!turn) Changed(); void Changed() { foreach (int index in wanted) if (resident.ContainsKey(index) && works.ContainsKey(index)) { order.Add(index); changed = true; } }
        foreach (var pair in works) if (!wanted.Contains(pair.Key) && !ahead.Contains(pair.Key)) order.Add(pair.Key);
        // How much: nobody waits, one part (every other frame while the card is behind); else it grows as far as the card goes along.
        long full = WorkPerFrame, calm = Math.Min(CalmWork, full), most = shown > 0 ? pace.Next(Math.Min(2 * calm, full), full * SeenTimes) : pace.Next(calm, soon || changed ? Math.Max(full, SoonWork) : calm);
        if (order.Count == 0 || shown == 0 && !soon && !changed && pace.Strained && turn) return;
        long spent = 0, last = 0; var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (int index in order)
        {
            if (!resident.ContainsKey(index) && !wanted.Contains(index) && !ahead.Contains(index)) { Cancel(index); continue; }   // the view went elsewhere before it was done
            Begin(index);
            while (works.TryGetValue(index, out var work))
            {
                if (spent > 0 && (spent + last / 2 > most || clock.Elapsed.TotalMilliseconds >= BakeBudgetMs)) return;
                spent += last = Advance(index, work);
            }
        }
    }

    // Whether a chunk without a picture is on the screen (it shows the placeholder colours) or will be within SoonSeconds.
    private bool Comes(int index, out bool shows)
    {
        shows = false; if (resident.ContainsKey(index) || Host.ChunkRenderer(index) == null) return false;
        shows = InSight(index, LastFocus, .2f); return shows || InSight(index, LastFocus + speed * (SoonSeconds / 2), Margin) || InSight(index, LastFocus + speed * SoonSeconds, Margin);
    }
    // Whether any of a chunk shows, or is within `margin` metres of it, when the view looks at `from`.
    private bool InSight(int index, Vector3 from, float margin)
    {
        float side = PNGridWorldLimits.ChunkCells * Host.Data.CellSize, x = index % Host.Data.ChunksX * side - from.x, z = index / Host.Data.ChunksX * side - from.z; return sight.Shows(x, z, x + side, z + side, margin);
    }
    // The floor the camera shows, from its focus. A corner that looks over the floor is taken as far as chunks are counted.
    private PNGroundSight Sight(Camera camera, Vector3 focus)
    {
        float most = (SightChunks + 1) * PNGridWorldLimits.ChunkCells * Host.Data.CellSize; Vector3 a = Corner(0, 0), b = Corner(1, 0), c = Corner(1, 1), d = Corner(0, 1);
        return new PNGroundSight(a.x, a.z, b.x, b.z, c.x, c.z, d.x, d.z);
        Vector3 Corner(float x, float y)
        {
            var ray = camera.ViewportPointToRay(new Vector3(x, y, 0)); var flat = new Vector3(ray.direction.x, 0, ray.direction.z); float down = ray.direction.y < -.001f ? -ray.origin.y / ray.direction.y : float.MaxValue; if (down < 0) down = 0;
            var at = ray.origin - focus; at.y = 0; return Vector3.ClampMagnitude(at + flat * Mathf.Min(down, 2 * most / Mathf.Max(flat.magnitude, .001f)), most);
        }
    }

    // Where the view camera's forward ray meets the floor (y = 0 plane); the camera position when it looks up or sideways.
    public static Vector3 Focus(Camera camera)
    {
        var t = camera.transform; var forward = t.forward;
        if (forward.y < -.05f) { float d = -t.position.y / forward.y; if (d > 0 && d < 500) return t.position + forward * d; }
        return t.position;
    }

    // How fast the view moves over the floor; a jump starts anew.
    private void Follow(Vector3 focus)
    {
        var step = focus - LastFocus; step.y = 0; float dt = Time.unscaledDeltaTime;
        if (step.magnitude > Jump) speed = Vector3.zero; else if (dt > 0) speed = Vector3.Lerp(speed, step / dt, 1 - Mathf.Exp(-8 * dt));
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
        bool screen = WholeScreen && !all && !KeepsAll; if (screen) Seen(focus, wanted);
        wanted.Sort((a, b) => Distance(a, focus).CompareTo(Distance(b, focus)));
        // Where the view will be: at most a chunk further.
        ahead.Clear(); if (all || KeepsAll) return; var next = focus + Vector3.ClampMagnitude(speed * AheadSeconds, chunkMetres);
        int nx = Mathf.Clamp(Mathf.FloorToInt(next.x / chunkMetres), 0, data.ChunksX - 1), nz = Mathf.Clamp(Mathf.FloorToInt(next.z / chunkMetres), 0, data.ChunksZ - 1);
        if (nx != fx || nz != fz)
        for (int z = Math.Max(0, nz - radius); z <= Math.Min(data.ChunksZ - 1, nz + radius); z++)
            for (int x = Math.Max(0, nx - radius); x <= Math.Min(data.ChunksX - 1, nx + radius); x++)
            {
                int index = data.ChunkIndex(x, z); if (wanted.Contains(index)) continue; ahead.Add(index); lastWanted[index] = frame;
            }
        if (screen) { Seen(focus + (next - focus) / 2, ahead); Seen(next, ahead); }
        ahead.Sort((a, b) => Distance(a, next).CompareTo(Distance(b, next)));
        void Seen(Vector3 from, List<int> into)
        {
            int sx = Mathf.FloorToInt(from.x / chunkMetres), sz = Mathf.FloorToInt(from.z / chunkMetres);
            for (int z = Math.Max(0, sz - SightChunks); z <= Math.Min(data.ChunksZ - 1, sz + SightChunks); z++)
                for (int x = Math.Max(0, sx - SightChunks); x <= Math.Min(data.ChunksX - 1, sx + SightChunks); x++)
                {
                    int index = data.ChunkIndex(x, z); if (wanted.Contains(index) || into.Contains(index) || !InSight(index, from, Margin)) continue; into.Add(index); lastWanted[index] = frame;
                }
        }
    }
    // How far a chunk lies from a point of the floor (squared), its middle deciding between those that hold or touch it.
    private float Distance(int index, Vector3 from)
    {
        float side = PNGridWorldLimits.ChunkCells * Host.Data.CellSize, x = index % Host.Data.ChunksX * side, z = index / Host.Data.ChunksX * side, dx = Mathf.Max(x - from.x, 0, from.x - x - side), dz = Mathf.Max(z - from.z, 0, from.z - z - side);
        float mx = x + side / 2 - from.x, mz = z + side / 2 - from.z; return dx * dx + dz * dz + (mx * mx + mz * mz) * .001f;
    }

    // A chunk needs work when it has no picture, parts of it are to be drawn, or something near it was written since that was last looked at, and its mesh exists.
    private bool NeedsBake(int index)
    {
        if (Host.ChunkRenderer(index) == null) return false; if (!resident.ContainsKey(index) || works.ContainsKey(index)) return true;
        var data = Host.Data; int cx = index % data.ChunksX, cz = index / data.ChunksX;
        for (int z = Math.Max(0, cz - 1); z <= Math.Min(data.ChunksZ - 1, cz + 1); z++) for (int x = Math.Max(0, cx - 1); x <= Math.Min(data.ChunksX - 1, cx + 1); x++) if (!watch.IsCurrent(data.ChunkIndex(x, z))) return true;
        return false;
    }

    // ---- what changed ----
    // Marks the parts within reach of every cell that looks different than when it was last read, in the chunks that have or are getting a picture.
    private void Notice()
    {
        var data = Host.Data;
        if (rewatch)
        {
            rewatch = false; watched.Clear(); foreach (int index in resident.Keys) Around(index); foreach (int index in works.Keys) Around(index);
            watch.Keep(watched); foreach (int chunk in watched) watch.Learn(chunk);
        }
        foreach (int chunk in watched) { if (watch.IsCurrent(chunk)) continue; changes.Clear(); watch.Changes(chunk, changes); foreach (var change in changes) Mark(change, chunk); }
        void Around(int index) { int cx = index % data.ChunksX, cz = index / data.ChunksX; for (int z = Math.Max(0, cz - 1); z <= Math.Min(data.ChunksZ - 1, cz + 1); z++) for (int x = Math.Max(0, cx - 1); x <= Math.Min(data.ChunksX - 1, cx + 1); x++) watched.Add(data.ChunkIndex(x, z)); }
    }
    private void Mark(PNGroundCellChange change, int chunk)
    {
        var data = Host.Data; int cx = chunk % data.ChunksX, cz = chunk / data.ChunksX, cell = ChunkPixels / data.GroundPerChunk, reach = baker.PartBorder - PictureBorder + (change.Pinned ? cell / 2 : 0), wide = change.Wide ? PNGroundLimits.MaxShapeCells : 1;
        for (int z = Math.Max(0, cz - 1); z <= Math.Min(data.ChunksZ - 1, cz + 1); z++) for (int x = Math.Max(0, cx - 1); x <= Math.Min(data.ChunksX - 1, cx + 1); x++)
        {
            int index = data.ChunkIndex(x, z); if (!resident.ContainsKey(index) && !works.ContainsKey(index)) continue;
            int px = change.X * cell - x * ChunkPixels, pz = change.Z * cell - z * ChunkPixels, far = (PNGroundBaker.OutlineCells + 1) * cell;   // the outline of a drawn material is taken this far around a chunk
            ulong parts = change.Drawn ? px + wide * cell > -far && pz + wide * cell > -far && px < ChunkPixels + far && pz < ChunkPixels + far ? baker.Parts.All : 0 : baker.Parts.Touching(px - reach, pz - reach, px + wide * cell + reach, pz + wide * cell + reach, PictureBorder); if (parts == 0) continue;
            if (!works.TryGetValue(index, out var work)) works[index] = new Work { Due = parts, Since = frame }; else if (frame - work.Since > Patience) work.Later |= parts; else work.Due |= parts;
        }
    }

    // ---- drawing ----
    // A chunk without a picture gets one: all its parts are to be drawn. What is around it is read first, so a later change is noticed.
    private void Begin(int index)
    {
        if (resident.ContainsKey(index) || works.ContainsKey(index)) return; works[index] = new Work { Due = baker.Parts.All, Since = frame }; rewatch = true; Notice();
    }
    private void Cancel(int index) { if (!works.TryGetValue(index, out var work)) return; works.Remove(index); rewatch = true; if (work.Making != null) Spare(work.Making); }

    // Draws one part of a picture; with the last of them the chunk shows it. What it cost (as WorkPerFrame).
    private long Advance(int index, Work work)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); var data = Host.Data; var parts = baker.Parts; resident.TryGetValue(index, out var shown); long cost = 0;
        if (work.Making == null)
        {
            if (shown == null) Trim(1); work.Making = Take();
            if (shown != null) { PNInkBake.Place(shown, new RectInt(0, 0, PicturePixels, PicturePixels), work.Making, 0, 0); cost += (long)PicturePixels * PicturePixels / 4; }
        }
        int size = baker.PartCanvasPixels, border = baker.PartBorder;
        if (canvas == null || canvas.width != size) { DropCanvas(); canvas = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "ground part", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave }; }
        int part = 0; while ((work.Due >> part & 1) == 0) part++; int px = part % parts.PerSide, pz = part / parts.PerSide; work.Due &= ~(1UL << part);
        baker.BakePart(index % data.ChunksX, index / data.ChunksX, px, pz, canvas); cost += baker.LastWork; PartsDrawn++;
        var (x0, x1) = parts.Shown(px, PictureBorder); var (z0, z1) = parts.Shown(pz, PictureBorder);
        PNInkBake.Place(canvas, new RectInt(border + x0 - px * parts.Pixels, border + z0 - pz * parts.Pixels, x1 - x0, z1 - z0), work.Making, PictureBorder + x0, PictureBorder + z0);
        if (work.Due == 0)
        {
            var picture = work.Making; picture.GenerateMips(); cost += (long)PicturePixels * PicturePixels / 4; works.Remove(index); if (work.Later != 0) works[index] = new Work { Due = work.Later, Since = frame }; resident[index] = picture; if (shown != null) Spare(shown);
            Show(index); Bakes++;
        }
        double took = clock.Elapsed.TotalMilliseconds; work.Milliseconds += took; TotalBakeMs += took; if (work.Due == 0) { LastBakeMs = work.Milliseconds; if (LastBakeMs > MaxBakeMs) MaxBakeMs = LastBakeMs; }
        return cost;
    }

    // Hands a chunk's picture to its renderer: when it is finished, and when a chunk of a large world is drawn again while its picture is still in memory (PNGridWorldHost.PictureShown).
    private void Show(int index)
    {
        var renderer = Host.ChunkRenderer(index); if (renderer == null || !resident.TryGetValue(index, out var picture)) return;
        renderer.GetPropertyBlock(block); block.SetTexture(BakedId, picture); block.SetFloat(BakedOnId, 1); block.SetVector(BakedPartId, new Vector4((float)ChunkPixels / PicturePixels, (float)PictureBorder / PicturePixels, 0, 0)); renderer.SetPropertyBlock(block);
    }

    // Draws a chunk's whole picture at once (tools).
    public void BakeChunk(int index)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PNGroundView));
        if (baker == null || Host.ChunkRenderer(index) == null) return;
        Notice(); Begin(index); if (!works.TryGetValue(index, out var work)) works[index] = work = new Work(); work.Due = baker.Parts.All;
        while (work.Due != 0) Advance(index, work);
    }

    private RenderTexture Take()
    {
        if (pool.Count > 0) return pool.Pop();
        var rt = new RenderTexture(PicturePixels, PicturePixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        { name = "ground chunk", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
        rt.Create(); return rt;
    }

    private void Spare(RenderTexture picture) { if (pool.Count < PoolSize) pool.Push(picture); else { picture.Release(); Kill(picture); } }   // a few spare pictures for the next ones; the rest gives its memory back

    // Pictures that count against the budget: those shown, and new ones being drawn (the copy an edit is drawn onto lives a few frames and does not).
    private int Held { get { int n = resident.Count; foreach (var pair in works) if (pair.Value.Making != null && !resident.ContainsKey(pair.Key)) n++; return n; } }
    // Whether one more picture fits, at the cost of those nobody needs now.
    private bool HasRoom()
    {
        int needed = 0; foreach (int index in resident.Keys) if (wanted.Contains(index) || ahead.Contains(index)) needed++; foreach (var pair in works) if (!resident.ContainsKey(pair.Key)) needed++;
        foreach (int index in wanted) if (!resident.ContainsKey(index) && !works.ContainsKey(index)) needed++; return (needed + 1) * BytesPerChunk <= MemoryBudget;
    }

    // Releases the least recently wanted pictures (never a wanted one) until `extra` more fit the budget.
    private void Trim(int extra)
    {
        while ((Held + extra) * BytesPerChunk > MemoryBudget)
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
        Cancel(index); resident.Remove(index); Released++; rewatch = true; Spare(picture);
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
        live.Remove(this); if (Host != null) Host.PictureShown -= Show;
        DropTextures();
        baker?.Dispose(); baker = null;
    }
    private void DropTextures()
    {
        foreach (var rt in resident.Values) { rt.Release(); Kill(rt); }
        foreach (var rt in pool) { rt.Release(); Kill(rt); }
        foreach (var work in works.Values) if (work.Making != null) { work.Making.Release(); Kill(work.Making); }
        resident.Clear(); pool.Clear(); works.Clear(); watched.Clear(); watch?.Clear(); rewatch = false; DropCanvas();
    }
    private void DropCanvas() { if (canvas == null) return; canvas.Release(); Kill(canvas); canvas = null; }
    private void OnDestroy() => Dispose();
}
#endif
