#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The pictures of the placeables of one content session, as the card keeps them (Docs/PlaceablePagesPlan.md, PP2 and PP3; before it one atlas, Docs/PlaceablePlan.md 3.6). Every picture a registered
//     `look` names is cut into TILES (PNLookTiling: 192 to 384 pixels per metre whatever size the file has, at most 320 pixels a side), each baked with the ink of its look on the card (PNInkBake.Window,
//     at the tile's own place in the picture, so neighbours meet without a seam) and drawn into a slot of a stack of PAGES (one texture array, PNLookTileCache says where). A mesh names a tile by its
//     number; the shader finds the tile in the TABLE (one texel per number, PNPlaceablePages.hlsl), so a tile may come, go or move without a mesh being rebuilt.
//     Only what is NEAR THE SCREEN of the world this machine looks at is kept (PP3): the view of that world says what its camera sees (Watches, Show), sharp tiles up to SharpMargin metres outside the
//     screen, blurry copies up to BlurMargin, and the blurry copies of what lies in the player's quick bar. Loading goes by order: blurry on the screen, sharp on the screen, blurry further out, sharp
//     beside it. The blurry copies of EVERY KIND that stands in that world stay on the card as long as one is in it (Live), so that however fast one runs nothing is ever blank: a blurry copy of a building takes a
//     hundred steps to make, far too long for when it comes into view. They are made once and kept on disk (PNLookBlurStore), may fill BlurShare of the pages, and with more kinds than that the nearest have it. When the pages are full, what was not needed for longest makes room; when what is needed does not fit, the sharp tiles furthest from the middle of the screen are drawn blurry.
//     Files are read on other threads (PNPlaceableLookReader; a large picture is cut into a cache folder once and read in parts), and a frame bakes only so many pixels (PixelsPerFrame) unless the loading
//     cover is up or the camera has just jumped. The cover waits for Settled. Without a local player (the ink editor, the map tool, most checks) or with KeepEverything every tile is kept, up to the most
//     pages allowed. How many those are, and how much a frame bakes, goes by the machine's memory (PNPictureBudget).
//     An entry is a picture WITH the ink, the width in metres and the hatching of the look that names it: strokes are sized in metres, so one picture drawn at two sizes is baked twice. A look with
//     `"ink": null` is kept as it is. An ink that is not registered is said once and the picture has none.
//     A picture that cannot be used is said once and every definition naming it is drawn as the placeholder marker (a mod's mistake must not stop the game): a missing file or one that is no PNG is seen
//     from its header under the loading cover, a damaged one when it is first needed. `Changed` tells the views and the controllers that what can be drawn is not what it was.
//     The card may drop the pages (a phone that comes back from another app): Keep, once a frame, sees it and bakes them again, a few milliseconds per frame.
//     Sharpness: at the Low ground sharpness pictures are kept at half the density. Invalidate drops everything so the next Prepare rebuilds. Nothing here is sent or saved but the cache folder.
// VI: Ảnh vật đặt trên card: mỗi ảnh cắt thành mảnh, nướng mực từng mảnh rồi vẽ vào một ô của chồng tấm; lưới gọi mảnh theo số, shader tra bảng ra chỗ. Chỉ giữ mảnh ở gần màn hình của thế giới đang
//     xem (công cụ và bài kiểm thì giữ hết), đọc tệp ở luồng phụ, mỗi khung nướng một ít. Bản mờ của MỌI loại đồ đứng trong thế giới thì giữ sẵn suốt, nên chạy nhanh mấy cũng không có chỗ trống. Hết chỗ thì bỏ mảnh lâu không cần; vẫn thiếu thì mảnh xa giữa màn hình hiện bản mờ. Ảnh hỏng thì món đó vẽ
//     khối đánh dấu và cảnh báo một lần. Card làm mất ảnh thì nướng lại dần.
public static class PNPlaceableLooks
{
    public const float PuppetPixelsPerMetre = 1630f;   // the puppet art density PNInkBake.ReferenceScale is stated at (PNInkBake: 1630 px/m art)
    public const float SharpMargin = 2, BlurMargin = 16;   // metres outside the screen (Docs/PlaceablePagesPlan.md Q4)
    public const double RebakeMilliseconds = 6;        // per frame, while lost pages are baked again
    private const double CoverMilliseconds = 8, HurryMilliseconds = 4;   // under the loading cover; for HurryFrames after the camera jumped
    private const int HurryFrames = 30; private const float Jump = 6;    // metres the middle of the screen moved between two looks
    // What a frame may bake (Q5): PNPictureBudget.TilesPerFrame sharp tiles (the trial of PP0 kept 119 frames a second on a phone with eight). One step is always done, however large (one of a blurry copy is as much as
    // three sharp tiles). It may grow to three times as much while there is a hole on the screen and to eight times after a jump, as far as the card goes along (PNPicturePace); under the loading cover CoverTimes (more
    // would only make its picture stutter).
    private const int CoverTimes = 24; private const long TilePixels = (PNLookTileSlots.CellSize + 2 * PNLookTiling.Reach) * (PNLookTileSlots.CellSize + 2 * PNLookTiling.Reach);
    private const int BlurPart = 64;                   // a blurry tile is baked in squares of this many of its own pixels: baking it whole would need a texture of 2700 pixels a side
    private const int TableWidth = 256;
    public const float BlurShare = .4f;                // of the most pages: what the blurry copies of the world's kinds may fill
    private const float Headroom = .25f;               // pages given out under the cover beyond what the world's kinds need: what is built later brings its own
    private const int Upcoming = 24, StepsAhead = 3, MostParts = 10, MostHeld = 16, MostFetched = 12;   // how far ahead files are read: tiles, steps of one tile, parts of large pictures and small pictures at hand
    private static readonly int PagesId = Shader.PropertyToID("_PNLookPages"), TableId = Shader.PropertyToID("_PNLookTable"), TexelId = Shader.PropertyToID("_PNLookPageTexel");

    private sealed class Entry
    {
        public PNLookPicture Picture; public EveId Ink; public bool Hatch; public float Width; public string Key; public PNLookTiling Tiling; public PNInkBake.Preset? Preset; public float Scale;
        public string Path; public int Halvings;                 // before its ink is drawn
        public bool Large => Math.Max(Tiling.SourceWidth, Tiling.SourceHeight) > PNPlaceableLookReader.LargeSide;
        public PNPlaceableLookReading Reading;                   // a small picture being read, a large one being cut
        public Texture2D Source; public RenderTexture Shrunk;    // a small picture at hand on the card, at the size it is baked from
        public PNLookCut Cut; public int Tries;                  // a large one
        public List<Entry> Kin;                                  // the other pictures of its looks (an open door, the frames of a fire): any may show the next moment
        // Its finished blurry copies on disk: the words they are named by (null: none are kept), being read, read, or known not to be there.
        public string Recipe; public PNPlaceableLookReading Fetching; public PNLookBlurs Blurs; public bool Unmade, Kept; public PNLookBlurs.Tile[] Finished;
        public Texture Held => Shrunk != null ? Shrunk : (Texture)Source;
    }
    // A blurry tile in the making: it is drawn in steps, over several frames when it belongs to a large picture, and goes to its slot when it is whole.
    private sealed class Making { public RenderTexture Texture; public int Done; }
    private static EveRegistryHub hub;
    private static readonly List<Entry> pending = new List<Entry>();        // every picture the looks name
    private static readonly List<Entry> entries = new List<Entry>();        // the ones with a readable header, by the index the bookkeeping knows them by
    private static readonly Dictionary<string, int> indexOf = new Dictionary<string, int>(StringComparer.Ordinal);   // what can be drawn
    private static readonly HashSet<string> broken = new HashSet<string>(StringComparer.Ordinal), warned = new HashSet<string>(StringComparer.Ordinal);
    private static readonly List<int> held = new List<int>(), upcoming = new List<int>(), all = new List<int>(), onScreen = new List<int>(), blurOnScreen = new List<int>(), gone = new List<int>(), fetched = new List<int>();
    // The kinds of the watched world, and the numbers of their blurry tiles that stay on the card, the nearest kind first.
    private static readonly List<int> kinds = new List<int>(), residents = new List<int>(); private static readonly HashSet<int> lived = new HashSet<int>(); private static readonly int[] residentTiles = new int[PNLookTileSlots.Kinds];
    private static readonly Dictionary<int, Making> makings = new Dictionary<int, Making>();
    private static readonly Dictionary<long, PNPlaceableLookReading> parts = new Dictionary<long, PNPlaceableLookReading>();   // by tile number and step
    private static readonly List<long> goneParts = new List<long>(); private static readonly List<Texture2D> canvases = new List<Texture2D>(), slabs = new List<Texture2D>();
    private static int next, ahead, hurryUntil, generation; private static bool planned, everything, brokeLate, refusedSaid;
    private static PNPlaceableLookView watched; private static PNLookSight sight; private static Vector3 focus;

    // Which tiles are kept and where; null before the headers are read.
    public static PNLookTileCache Tiles { get; private set; }
    public static RenderTexture Pages { get; private set; }
    public static Texture2D Table { get; private set; }
    public static bool Ready { get; private set; }
    public static int Total => pending.Count;
    public static int Done => next;
    public static int PictureCount => indexOf.Count;
    public static int BrokenCount => broken.Count;
    public static int InkedCount { get; private set; }
    public static int BakedTiles { get; private set; }
    // Of those, the blurry ones that came from disk.
    public static int FetchedTiles { get; private set; }
    // The kinds of the watched world, and those of them whose blurry copies found no place in BlurShare (they are loaded when they come near).
    public static int LiveKinds => kinds.Count;
    public static int DistantKinds { get; private set; }
    public static bool ResidentsReady { get { foreach (int n in residents) if (Tiles.IsWaiting(n)) return false; return true; } }
    // The last look: sharp tiles on the screen that are there, that are drawn from the blurry copy, and that show nothing.
    // Why the first tile that is on the screen and not there is missing (checks); null when nothing is.
    public static string DescribeHole()
    {
        if (Tiles != null) foreach (int n in onScreen) if (!Tiles.IsEmpty(n) && !Tiles.IsKept(n) && !Tiles.IsKept(Tiles.BlurOf(n)))
        {
            int p = Tiles.PictureOf(n), blur = Tiles.BlurOf(n); var entry = entries[p]; makings.TryGetValue(blur, out var making);
            return entry.Picture + " tile " + Tiles.IndexOf(n) + " of " + entry.Tiling.Count + (entry.Large ? entry.Cut == null ? ", not cut" : ", cut" : entry.Held != null ? ", at hand" : entry.Reading != null ? ", being read" : ", not read")
                + ", sharp " + (Tiles.IsWaiting(n) ? "waits" : "refused") + ", blurry " + (Tiles.IsWaiting(blur) ? "waits (" + (making?.Done ?? 0) + " of " + StepsOf(blur) + " steps)" : "refused") + ", " + Tiles.Waiting + " wait, " + Tiles.Repacked + " moved so far";
        }
        return null;
    }
    public static void CountView(out int sharp, out int blurry, out int blank)
    {
        sharp = blurry = blank = 0; if (Tiles == null) return;
        foreach (int n in onScreen) if (Tiles.IsEmpty(n)) { } else if (Tiles.IsKept(n)) sharp++; else if (Tiles.IsKept(Tiles.BlurOf(n))) blurry++; else blank++;
    }
    // For a log line.
    public static string Describe() { CountView(out int sharp, out int blurry, out int blank); return sharp + " sharp tiles, " + blurry + " blurry, " + blank + " not there" + (Everything ? " (every tile is kept)" : ""); }
    public static int Looks { get; private set; }
    public static double LookMilliseconds { get; private set; }
    // The part of it that decides what is kept.
    public static double PlanMilliseconds { get; private set; }
    // What the last frame spent on loading.
    public static double KeepMilliseconds { get; private set; }
    // How often the card had dropped the pages.
    public static int Losses { get; private set; }
    public static long PageBytes => Tiles?.Bytes ?? 0;
    public static double LoadMilliseconds { get; private set; }
    public static double BakeMilliseconds { get; private set; }
    // The pictures are kept at half the density (the Low ground sharpness).
    public static bool Low { get; private set; }
    // Raised when what can be drawn changed: the pages are ready anew, or a picture turned out to be damaged. Views rebuild their meshes, controllers their markers.
    public static event Action Changed;
    // A check may set the size and number of the pages, and the ground sharpness (px/m of PNGroundDetails) the pictures are kept for; 0 = the device's own.
    public static int PageSizeOverride, MaxPagesOverride, DetailOverride;
    // A check may keep every tile although there is a local player, or say which view is looked at and with which camera although there is none.
    public static bool KeepEverything; public static Camera EyeCamera; public static PNPlaceableLookView EyeView;
    public static bool Everything => KeepEverything || EyeView == null && PNLocalWorldContext.Current == null;
    // A check may load like another machine (PNPictureBudget.Override).
    private static PNPictureBudget Budget => PNSettingsService.PictureBudget;
    private static int PageSize => PageSizeOverride > 0 ? PageSizeOverride : Budget.PageSize;
    private static int MaxPages => MaxPagesOverride > 0 ? MaxPagesOverride : Budget.Pages;
    private static bool LowNow => (DetailOverride > 0 ? DetailOverride : PNSettingsService.GroundPixelsPerMetre) <= PNGroundDetails.LowPixelsPerMetre;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Release(); hub = null; warned.Clear(); Changed = null; PageSizeOverride = MaxPagesOverride = DetailOverride = 0; KeepEverything = CoverOverride = false; EyeCamera = null; EyeView = null; }

    // One kept picture: the file, the width in metres it is drawn at (its density and its strokes follow it) and, with an ink, the ink and whether it is hatched.
    public static string Key(PNPlaceableLook look, PNLookPicture picture)
        => picture.Pack + "|" + picture.Path + "|" + (look?.Width ?? 0).ToString("R", System.Globalization.CultureInfo.InvariantCulture) + (look != null && look.Ink.IsValid ? "|" + look.Ink + (look.Hatch ? "|hatch" : "") : "");

    // The placeables of a registry that have a look with pictures, by id.
    public static IEnumerable<PNPlaceableDefinition> Definitions(EveRegistryHub registry)
        => registry.Instances().Snapshot().Values.OfType<PNPlaceableDefinition>().Where(x => x.Settings.Look != null && !x.Settings.Look.IsModel).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);

    // Reads the headers of the pictures of `registry` and gives out the pages, spending about `budgetMs` per call; where every tile is kept, bakes them too. True when that is done.
    public static bool Prepare(EveRegistryHub registry, double budgetMs)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry));
        if (ReferenceEquals(hub, registry) && Ready && (LowNow != Low || Tiles != null && (Tiles.PageSize != PageSize || Tiles.MaxPages != MaxPages))) Invalidate();   // a sharpness or memory chosen since (Settings while no grid world was loaded)
        if (!ReferenceEquals(hub, registry))
        {
            Release(); hub = registry; Low = LowNow;
            var seen = new Dictionary<string, Entry>(StringComparer.Ordinal); var family = new List<Entry>();
            foreach (var definition in Definitions(registry))
            {
                var look = definition.Settings.Look;
                family.Clear();
                foreach (var picture in look.AllPictures()) { var key = Key(look, picture); if (!seen.TryGetValue(key, out var entry)) { seen[key] = entry = new Entry { Picture = picture, Ink = look.Ink, Hatch = look.Hatch, Width = (float)look.Width, Key = key }; pending.Add(entry); } if (!family.Contains(entry)) family.Add(entry); }
                if (family.Count > 1) foreach (var one in family) foreach (var other in family) if (one != other && !(one.Kin ?? (one.Kin = new List<Entry>())).Contains(other)) one.Kin.Add(other);
            }
            Tiles = new PNLookTileCache(PageSize, MaxPages) { Copy = (from, to) => Pages != null && Pages.IsCreated() && PNInkBake.MovePart(Pages, new RectInt(from.X, from.Y, from.Width, from.Height), from.Page, to.X, to.Y, to.Page) };
        }
        if (Ready) return true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (next < pending.Count) { Open(pending[next++]); if (clock.Elapsed.TotalMilliseconds >= budgetMs) return false; }
            if (!planned) { Lay(); planned = true; }
            if (Everything && entries.Count > 0) { if (!everything) NeedEverything(); if (!Work(Math.Max(1, budgetMs - clock.Elapsed.TotalMilliseconds), long.MaxValue, true)) return false; }
        }
        finally { LoadMilliseconds += clock.Elapsed.TotalMilliseconds; }
        Ready = true; brokeLate = false; hurryUntil = Time.frameCount + HurryFrames; Raise();
        return true;
    }

    // Once per frame while things are drawn (PNPlaceableLookView): pages the card dropped are made again, and some of what waits is baked.
    public static void Keep()
    {
        KeepMilliseconds = 0; if (!Ready || Pages == null) return;
        var time = System.Diagnostics.Stopwatch.StartNew();
        if (!Pages.IsCreated())
        {
            Losses++; DropSources(); if (!Pages.Create()) return;
            ClearPages(); Tiles.Clear(); Bind(); WriteTable(); hurryUntil = Time.frameCount + HurryFrames;
        }
        if (Everything) { if (!everything) NeedEverything(); if (Tiles.Waiting > 0) Work(RebakeMilliseconds, long.MaxValue, false); }
        else
        {
            bool cover = Covered; long pixels = Budget.TilesPerFrame * TilePixels;
            bool hole = !cover && Tiles.Waiting > 0 && Hole(); long most = cover ? pixels * CoverTimes : pace.Next(hole ? pixels * 2 : Math.Max(1, pixels / 2), pixels * (Time.frameCount < hurryUntil ? 8 : hole ? 3 : 1));
            if (Tiles.Waiting > 0) Work(cover ? CoverMilliseconds : HurryMilliseconds, most, cover);
            CutAhead(cover);
        }
        KeepMilliseconds = time.Elapsed.TotalMilliseconds;
        if (brokeLate) { brokeLate = false; Raise(); }
    }
    private static readonly PNPicturePace pace = new PNPicturePace();
    public static bool CoverOverride;   // a check loads as under the loading cover
    private static bool Covered => CoverOverride || PNTransitionController.Current != null && PNTransitionController.Current.Covers;
    private static bool Hole() { foreach (int n in onScreen) if (Tiles.Row(n).Page == PNLookTileRow.Missing) return true; return false; }
    private static void Raise() { try { Changed?.Invoke(); } catch (Exception error) { Debug.LogException(error); } }

    // ---- loading ----
    // What is known without decoding the picture: its size, so its tiles, and that the file is there and is a PNG.
    private static void Open(Entry entry)
    {
        try
        {
            var size = PNVisualPacks.ReadSize(entry.Picture.Pack, entry.Picture.Path);
            PNInkDefinition ink = null;
            if (entry.Ink.IsValid && !PNInks.TryFind(hub, entry.Ink, out ink) && warned.Add("ink|" + entry.Ink)) Debug.LogWarning("Ink " + entry.Ink + " is not registered; pictures that name it are drawn without ink.");
            entry.Tiling = new PNLookTiling(size.x, size.y, entry.Width, ink != null, Low); if (!PNVisualPacks.TryResolve(entry.Picture.Pack, entry.Picture.Path, out entry.Path)) throw new InvalidOperationException("its pack is unknown");
            if (ink != null)
            {
                var preset = PNInkBake.PresetOf(hub, ink); if (!entry.Hatch) preset.Hatch = 0;   // hatching only where the look asks for it (Docs/PlaceablePlan.md 10.28)
                entry.Preset = preset; entry.Scale = PNInkBake.ReferenceScale * (float)entry.Tiling.Density / PuppetPixelsPerMetre * (float)ink.Value("scale"); InkedCount++;
            }
            entry.Halvings = Math.Max(0, -(entry.Tiling.Doublings + Finer(entry))); indexOf[entry.Key] = Tiles.Add(entry.Tiling); entries.Add(entry);
            if (PNPlaceableLookReader.BlurStore != null) entry.Recipe = Application.buildGUID + "|" + SystemInfo.graphicsDeviceType + "|" + (Low ? "low|" : "|") + entry.Width.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + entry.Scale.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + entry.Preset?.Words();
        }
        catch (Exception error) { Break(entry, error.Message); }
    }
    private static void Break(Entry entry, string why)
    {
        if (!broken.Add(entry.Key)) return;
        if (indexOf.TryGetValue(entry.Key, out int index))
        {
            indexOf.Remove(entry.Key); if (entry.Preset.HasValue) InkedCount--; brokeLate = true;
            var none = new bool[entry.Tiling.Count]; for (int i = 0; i < none.Length; i++) none[i] = true; Tiles.MarkEmpty(index, none);
        }
        if (warned.Add(entry.Key)) Debug.LogWarning("Placeable picture " + entry.Picture + " cannot be read (" + why + "); the things that show it are drawn as markers.");
    }

    // The table and the first page. The rest of the pages is given out with the first look at a world (Live).
    private static void Lay()
    {
        if (entries.Count == 0) return;
        Table = new Texture2D(TableWidth, (Tiles.Numbers + TableWidth - 1) / TableWidth, TextureFormat.RGBAFloat, false, true) { name = "PN Placeable Table", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        if (Everything) { NeedEverything(); return; }
        MakePages(); WriteTable();
    }

    // Every tile of every picture, as many as the pages may hold, the blurry copies first; when all of them fit, picture by picture, so that each file is read once.
    private static void NeedEverything()
    {
        everything = true; watched = null; onScreen.Clear(); blurOnScreen.Clear(); kinds.Clear(); residents.Clear();
        for (int pass = 0; pass < 2; pass++)
        {
            Tiles.Begin();
            for (int p = 0; p < entries.Count; p++)
            {
                for (int i = 0; i < entries[p].Tiling.BlurCount; i++) Tiles.Need(Tiles.BlurNumber(p, i), pass == 0 ? 0 : p);
                for (int i = 0; i < entries[p].Tiling.Count; i++) Tiles.Need(Tiles.SharpNumber(p, i), pass == 0 ? 1 : p);
            }
            Tiles.Plan(); if (Tiles.RefusedSharp + Tiles.RefusedBlurry > 0) break;
        }
        if (Tiles.RefusedSharp + Tiles.RefusedBlurry > 0)
            Debug.LogWarning("Placeable pictures: " + Tiles.RefusedSharp + " of " + Tiles.Numbers + " tiles do not fit " + Tiles.MaxPages + " pages of " + Tiles.PageSize + " and are drawn blurry" + (Tiles.RefusedBlurry > 0 ? ", " + Tiles.RefusedBlurry + " blurry ones not at all." : "."));
        MakePages();
    }

    // As many pages as the bookkeeping has; what the old ones hold is taken over.
    private static void MakePages()
    {
        if (Pages != null && Pages.volumeDepth == Tiles.Pages) return;
        var descriptor = new RenderTextureDescriptor(Tiles.PageSize, Tiles.PageSize, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, 0, PNLookTiling.Levels)
        { dimension = TextureDimension.Tex2DArray, volumeDepth = Tiles.Pages, useMipMap = true, autoGenerateMips = false, msaaSamples = 1 };
        var old = Pages; Pages = new RenderTexture(descriptor) { name = "PN Placeable Pages", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0, hideFlags = HideFlags.HideAndDontSave };
        if (!Pages.Create())
        {
            UnityEngine.Object.DestroyImmediate(Pages); Pages = old; throw new InvalidOperationException("The card refused " + Tiles.Pages + " pages of " + Tiles.PageSize + " for the placeable pictures.");
        }
        ClearPages();
        if (old != null)
        {
            bool taken = Tiles.Kept == 0; if (!taken && old.IsCreated()) { taken = true; for (int page = 0; page < old.volumeDepth; page++) for (int level = 0; level < PNLookTiling.Levels; level++) taken &= PNInkBake.PlacePage(old, page, Pages, level); }
            if (!taken) Tiles.Clear();
            old.Release(); UnityEngine.Object.DestroyImmediate(old);
        }
        Bind();
    }
    private static void ClearPages()
    {
        var previous = RenderTexture.active;
        for (int page = 0; page < Pages.volumeDepth; page++) for (int level = 0; level < PNLookTiling.Levels; level++) { Graphics.SetRenderTarget(Pages, level, CubemapFace.Unknown, page); GL.Clear(false, true, Color.clear); }
        RenderTexture.active = previous;
    }
    private static void Bind()
    {
        Shader.SetGlobalTexture(PagesId, Pages); Shader.SetGlobalTexture(TableId, Table); Shader.SetGlobalFloat(TexelId, 1f / Tiles.PageSize);
    }
    private static readonly List<int> changedRows = new List<int>();
    private static void WriteTable()
    {
        changedRows.Clear(); Tiles.TakeChanged(changedRows); if (changedRows.Count == 0) return;
        var rows = Table.GetPixelData<Vector4>(0);
        foreach (int number in changedRows) { var row = Tiles.Row(number); rows[number] = new Vector4(row.X, row.Y, row.Scale, row.Page); }
        Table.Apply(false, false);
    }

    // ---- what the camera sees ----
    // Whether `view` is what this machine looks at, and with which camera. Never true where every tile is kept.
    public static bool Watches(PNPlaceableLookView view, out Camera camera)
    {
        camera = null; if (!Ready || Tiles == null || entries.Count == 0 || Everything) return false;
        if (EyeView != null) { camera = EyeCamera; return camera != null && EyeView == view; }
        var world = PNLocalWorldContext.Current?.World; if (world == null || PNGridWorldController.Find(world)?.Looks != view) return false;
        camera = PNViewCamera.Current; return camera != null;
    }
    internal static bool IsWatched(PNPlaceableLookView view) => watched == view;
    // Something may be loaded now that was not wanted or had no room at the last look.
    internal static bool Stale { get; set; }

    // `all`: the view shows every thing near it (Show). Otherwise the camera moved less than FarStep since such a look: ShowAgain, which goes over only the things at most that much too far to matter by now, and
    // asks again for the blurry copies of the many further away as they were asked for then.
    internal const float FarStep = 2;
    // How far outside the screen a look goes over the things. While the blurry copy of every kind of this world is there and stays (Live), nothing further out has anything to ask for but its sharp tiles: hardly half as many.
    internal static float Reach { get; private set; } = BlurMargin;
    internal static void Measure() => Reach = DistantKinds == 0 && residents.Count > 0 && ResidentsReady ? SharpMargin + FarStep : BlurMargin;
    public static bool Partial { get; private set; }   // the last look was such a one (checks)
    private static readonly List<PNLookShown> closeBy = new List<PNLookShown>(); private static readonly List<(int Number, float Order)> further = new List<(int, float)>(); private static bool noting;
    internal static void ShowAgain()
    {
        noting = false; foreach (var thing in closeBy) Show(thing);
        foreach (var (number, order) in further) Tiles.Need(number, order);
    }
    internal static void BeginLook(PNPlaceableLookView view, PNLookSight from, bool all)
    {
        noting = all; Partial = !all; if (all) { closeBy.Clear(); further.Clear(); }
        everything = false; Stale = false; sight = from; var middle = new Vector3(from.FocusX, from.FocusY, from.FocusZ);
        if (watched != view) { kinds.Clear(); residents.Clear(); }
        if (watched != view || (middle - focus).sqrMagnitude > Jump * Jump) hurryUntil = Time.frameCount + HurryFrames;
        watched = view; focus = middle; onScreen.Clear(); blurOnScreen.Clear(); Asked = Looked = 0; Tiles.Begin(); clock.Restart();
    }
    private static readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
    // Within a look: the kinds (pictures) that stand anywhere in the world, the nearest first. Said again when they changed, and when the camera is elsewhere.
    internal static void Live(List<(int Picture, float Away)> near)
    {
        kinds.Clear(); residents.Clear(); lived.Clear(); Array.Clear(residentTiles, 0, residentTiles.Length); DistantKinds = 0; int most = (int)(Tiles.MaxPages * Tiles.Slots.CellsPerPage * BlurShare), cells = 0;
        foreach (var (picture, _) in near) if (lived.Add(picture)) kinds.Add(picture);
        for (int i = 0, shown = kinds.Count; i < shown; i++) if (entries[kinds[i]].Kin != null) foreach (var other in entries[kinds[i]].Kin) if (indexOf.TryGetValue(other.Key, out int index) && lived.Add(index)) kinds.Add(index);
        foreach (int picture in kinds)
        {
            var tiling = Tiles.Tiling(picture); int before = cells;
            for (int i = 0; i < tiling.BlurCount; i++) { int kind = Tiles.KindOf(Tiles.BlurNumber(picture, i)); if (residentTiles[kind]++ % PNLookTileSlots.PerCell(kind) == 0) cells++; }
            if (cells <= most) { for (int i = 0; i < tiling.BlurCount; i++) residents.Add(Tiles.BlurNumber(picture, i)); continue; }
            for (int i = 0; i < tiling.BlurCount; i++) residentTiles[Tiles.KindOf(Tiles.BlurNumber(picture, i))]--; cells = before; DistantKinds++;
        }
        // Adding pages holds the card up (40 to 75 ms measured for eight of 2048): all that the kinds of this world can ever fill is given out at once, under the cover.
        if (!Covered && Tiles.Kept > 0) return; int all = Tiles.CellsOf(kinds, true, true); if (Tiles.Reserve(all + (int)(all * Headroom))) MakePages();
    }
    // Who gets a ROOM first (order): the blurry copies on the screen and up to BlurFirst metres outside it (with them nothing is blank), then the sharp tiles on it, nearest first, the blurry copies further away, the
    // sharp tiles just outside. The blurry copies of the world's kinds (Resident) come before every sharp tile.
    // Who is BAKED first (urge): the blurry copies on the screen, its sharp tiles (first those with no blurry copy to stand in), the blurry copies that come on it next (BlurFirst), the sharp ones just outside, then the blurry copies further away. The blurry copy of a large picture takes dozens of steps: when only a few
    // sharp tiles of it show, those come first.
    private const float BlurFirst = 7, Resident = 8, ResidentSoon = 2500, InHand = 900, SharpOnScreen = 1000, AfterSharp = 1950, SoonSeen = 1951, NextToScreen = 1960, BlurOutside = 2000, SharpOutside = 3000;
    // Things of the areas near the view, and those of them near it themselves, in the last look (checks).
    public static int Asked { get; private set; }
    public static int Looked { get; private set; }
    internal static void Show(in PNLookShown thing)
    {
        Asked++; if (sight.Beyond(thing, Reach)) return; Looked++; var tiling = Tiles.Tiling(thing.Picture); int blurs = tiling.BlurCount;
        float px = thing.Width / (tiling.Width - 2 * tiling.Border), py = thing.Height / (tiling.Height - 2 * tiling.Border), half = tiling.Width * .5f * px, foot = -tiling.Border * py, head = foot + tiling.Height * py;
        // the shadow of what is beside the screen is drawn from the blurry copy; it matters only when it may lie on the screen
        float reach = thing.Casts ? sight.ShadowReach(thing, head) : -1, whole = sight.Outside(thing, -half, half, foot, head, Reach + reach); if (whole > Reach + reach) return;
        // (a large thing that touches the screen may show the shadow of its other parts)
        bool casts = thing.Casts && whole <= SharpMargin + reach && (whole > 0 || blurs > 1); float cast = casts && whole > 0 ? sight.ShadowOutside(thing, -half, half, foot, head) : float.PositiveInfinity;
        if (Mathf.Min(whole, cast) > Reach) return; bool away = noting && whole > BlurFirst + FarStep + Mathf.Max(0, reach); if (noting && !away) closeBy.Add(thing);
        for (int i = 0; i < blurs; i++)
        {
            float part = whole, shade = cast;
            if (blurs > 1)
            {
                var blur = tiling.BlurTile(i); int d = tiling.BlurDivisor; Span(thing, tiling, new PNLookTile(blur.X * d, blur.Y * d, blur.Width * d, blur.Height * d), px, py, out float left, out float right, out float bottom, out float top);
                part = sight.Outside(thing, left, right, bottom, top); shade = casts && part > 0 ? sight.ShadowOutside(thing, left, right, bottom, top) : float.PositiveInfinity;
            }
            float outside = Mathf.Min(part, shade); if (outside > Reach) continue;
            int number = Tiles.BlurNumber(thing.Picture, i); if (away) further.Add((number, BlurOutside + outside)); if (outside > SharpMargin) { if (outside > BlurFirst) Tiles.Need(number, BlurOutside + outside); else Tiles.Need(number, outside, SoonSeen + outside); continue; }   // most of what is looked at
            int seen = part <= SharpMargin ? ShowSharp(thing, tiling, i, part, px, py) : 0, steps = StepsOf(number); float near = Mathf.Max(0, outside);
            Tiles.Need(number, near, steps > 4 && seen * 2 < steps ? AfterSharp : near); if (outside <= 0) blurOnScreen.Add(number);
        }
    }
    // The sharp tiles one blurry tile covers, row by row. How many of them are on the screen.
    private static int ShowSharp(in PNLookShown thing, PNLookTiling tiling, int blur, float part, float px, float py)
    {
        int d = tiling.BlurDivisor, fromColumn = blur % tiling.BlurColumns * d, fromRow = blur / tiling.BlurColumns * d, columns = Math.Min(tiling.Columns, fromColumn + d), rows = Math.Min(tiling.Rows, fromRow + d), seen = 0; bool one = columns - fromColumn == 1 && rows - fromRow == 1, stoodIn = Tiles.IsKept(Tiles.BlurNumber(thing.Picture, blur));
        for (int row = fromRow; row < rows; row++)
        {
            if (!one && columns - fromColumn > 1)
            {
                var first = tiling.Tile(row * tiling.Columns + fromColumn); var last = tiling.Tile(row * tiling.Columns + columns - 1); Span(thing, tiling, new PNLookTile(first.X, first.Y, last.X + last.Width - first.X, first.Height), px, py, out float l, out float r, out float b, out float t);
                if (sight.Outside(thing, l, r, b, t, SharpMargin) > SharpMargin) continue;
            }
            for (int column = fromColumn; column < columns; column++)
            {
                int i = row * tiling.Columns + column, number = Tiles.SharpNumber(thing.Picture, i); if (Tiles.IsEmpty(number)) continue;
                Span(thing, tiling, tiling.Tile(i), px, py, out float left, out float right, out float bottom, out float top); float outside = one ? part : sight.Outside(thing, left, right, bottom, top, SharpMargin);
                if (outside > SharpMargin) continue;
                if (outside > 0) { Tiles.Need(number, SharpOutside + outside, NextToScreen + outside); continue; }
                float away = Mathf.Min(900, sight.FromFocus(thing, (left + right) * .5f, (bottom + top) * .5f)); Tiles.Need(number, SharpOnScreen + away, stoodIn ? SharpOnScreen + away : away); onScreen.Add(number); seen++;
            }
        }
        return seen;
    }
    // Where a part of a picture lies on the thing, in metres from its middle and its bottom.
    private static void Span(in PNLookShown thing, PNLookTiling tiling, PNLookTile tile, float px, float py, out float left, out float right, out float bottom, out float top)
    {
        left = (tile.X - tiling.Width * .5f) * px; right = left + tile.Width * px; bottom = (tile.Y - tiling.Border) * py; top = bottom + tile.Height * py; if (thing.Mirror) { float t = -left; left = -right; right = t; }
    }
    // The blurry copies of a thing the player may put down any moment.
    internal static void Carry(PNPlaceableDefinition definition)
    {
        var look = definition?.Settings.Look; if (look == null || look.IsModel) return;
        foreach (var picture in look.AllPictures()) if (indexOf.TryGetValue(Key(look, picture), out int p)) for (int i = 0; i < entries[p].Tiling.BlurCount; i++) Tiles.Need(Tiles.BlurNumber(p, i), InHand);
    }
    internal static void EndLook()
    {
        for (int i = 0; i < residents.Count; i++) Tiles.Need(residents[i], Resident + i * .001f, ResidentSoon + i * .001f);
        double shown = clock.Elapsed.TotalMilliseconds; bool grown = Tiles.Plan(); PlanMilliseconds = clock.Elapsed.TotalMilliseconds - shown; if (grown) MakePages();
        Looks++; LookMilliseconds = clock.Elapsed.TotalMilliseconds;
        if (Tiles.RefusedSharp + Tiles.RefusedBlurry == 0 || refusedSaid) return; refusedSaid = true;
        Debug.Log("Placeable pictures: what is near the screen does not fit " + Tiles.MaxPages + " pages of " + Tiles.PageSize + " (" + Tiles.RefusedSharp + " sharp tiles, " + Tiles.RefusedBlurry + " blurry); what is furthest from its middle is drawn blurry. Said once.");
    }
    // True when all that is on the screen of a world is as sharp as it will get and the blurry copies of its kinds are there: the loading cover waits for it (PNTransitionController).
    public static bool Settled(EveWorldContext world)
    {
        if (!Ready || entries.Count == 0 || Everything) return true;
        var view = EyeView != null ? EyeView : PNGridWorldController.Find(world)?.Looks; if (view == null || !Watches(view, out var camera)) return true;   // no grid world, or nothing looks at it
        if (watched != view || Stale || !view.IsLookCurrent(camera)) return false;
        foreach (int n in blurOnScreen) if (Tiles.IsWaiting(n)) return false; foreach (int n in onScreen) if (Tiles.IsWaiting(n)) return false;
        return ResidentsReady;
    }

    // ---- loading ----
    // Bakes what waits, most important first, as long as its file was read: at most so long and so many pixels, but one step at least. `wait`: sleeps while the files are read. True when nothing waits.
    private static bool Work(double budgetMs, long pixels, bool wait)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (Tiles.Waiting > 0)
            {
                bool any = false; upcoming.Clear(); if (!everything) BeginCuts(); Tiles.Upcoming(upcoming, Upcoming, everything ? null : HeldUp); Ask();
                foreach (int number in upcoming)
                {
                    while (Tiles.IsWaiting(number) && Step(number, ref pixels))
                    {
                        any = true; if (time.Elapsed.TotalMilliseconds >= budgetMs || pixels <= 0) return Tiles.Waiting == 0;
                    }
                    if (everything && Tiles.IsWaiting(number)) break;   // strictly in order, so that every tile gets the same slot each time (tools compare frames pixel by pixel)
                }
                if (any) continue;
                double left = budgetMs - time.Elapsed.TotalMilliseconds; if (!wait || left <= 0 || !PNPlaceableLookReader.Busy) return Tiles.Waiting == 0;
                PNPlaceableLookReader.Await(left);
            }
            return true;
        }
        finally { Tidy(); if (Table != null) WriteTable(); }
    }

    // A large picture takes a second or more to be cut the first time it is met: its tiles are passed over meanwhile.
    private static readonly Func<int, bool> HeldUp = number => { var entry = entries[Tiles.PictureOf(number)]; return entry.Large && entry.Cut == null && entry.Reading?.Done != true && !(Tiles.IsBlurry(number) && OnDisk(entry)); };
    private static int Cutters => Budget.Phone ? 1 : 2;
    // Its blurry copies may lie finished on disk (or it is not known yet that they do not).
    private static bool OnDisk(Entry entry) => !everything && entry.Recipe != null && !entry.Unmade;
    private static void BeginCuts()
    {
        if (PNPlaceableLookReader.Cutting >= Cutters) return; all.Clear(); Tiles.Upcoming(all);
        foreach (int number in all)
        {
            var entry = entries[Tiles.PictureOf(number)]; if (!entry.Large || entry.Cut != null || entry.Reading != null || Tiles.IsBlurry(number) && OnDisk(entry)) continue;
            entry.Reading = StartCut(entry, false); if (PNPlaceableLookReader.Cutting >= Cutters) return;
        }
    }

    // Starts reading what the next tiles are baked from.
    private static void Ask()
    {
        const int readers = 4; int cutters = Cutters;   // files being read at once; what is finished is met once a frame, so fewer would hold up the baking
        // parts read for tiles that were more urgent once make room for the ones that are now
        if (parts.Count >= MostParts)
        {
            goneParts.Clear(); foreach (var pair in parts) if (pair.Value.Done && !upcoming.Contains((int)(pair.Key >> 20))) goneParts.Add(pair.Key);
            foreach (long key in goneParts) { PNPlaceableLookReader.Return(parts[key].Pixels); parts.Remove(key); }
        }
        foreach (int number in upcoming)
        {
            var entry = entries[Tiles.PictureOf(number)];
            if (Tiles.IsBlurry(number) && OnDisk(entry))
            {
                if (entry.Blurs == null && entry.Fetching == null && PNPlaceableLookReader.Fetching < MostFetched) entry.Fetching = PNPlaceableLookReader.Fetch(PNPlaceableLookReader.BlurStore, entry.Path, entry.Recipe, entry.Tiling);
                continue;
            }
            if (!entry.Large) { if (entry.Held == null && entry.Reading == null && PNPlaceableLookReader.Reading < readers) entry.Reading = PNPlaceableLookReader.Whole(entry.Path, entry.Tiling); continue; }
            if (entry.Cut == null) { if (entry.Reading == null && PNPlaceableLookReader.Cutting < cutters) entry.Reading = StartCut(entry, false); continue; }
            int done = makings.TryGetValue(number, out var making) ? making.Done : 0, steps = StepsOf(number);
            for (int step = done; step < steps && step < done + StepsAhead; step++)
            {
                long key = PartKey(number, step); if (parts.ContainsKey(key)) continue;
                if (parts.Count >= MostParts || PNPlaceableLookReader.Reading >= readers) break;
                parts[key] = PNPlaceableLookReader.Part(entry.Cut, entry.Halvings, PartOf(entry, WindowOf(number, step)));
            }
        }
    }
    private static long PartKey(int number, int step) => (long)number << 20 | (long)step;
    private static PNPlaceableLookReading StartCut(Entry entry, bool spare) { int mine = generation; return PNPlaceableLookReader.Cut(entry.Path, entry.Tiling, spare, () => generation != mine); }

    // Large pictures nobody needs yet are cut while nothing else is read, one at a time, so that the first sight of one does not wait for it.
    private static void CutAhead(bool cover)
    {
        while (ahead < entries.Count)
        {
            var entry = entries[ahead];
            if (!entry.Large || entry.Cut != null || broken.Contains(entry.Key)) { ahead++; continue; }
            if (entry.Reading == null) { if (cover || Tiles.Waiting > 0 || PNPlaceableLookReader.Cutting > 0) return; entry.Reading = StartCut(entry, true); return; }
            if (!entry.Reading.Done) return;
            Opened(entry); ahead++;
        }
    }

    // One step of a tile's bake. False when what it is baked from is not at hand yet.
    private static bool Step(int number, ref long pixels)
    {
        int picture = Tiles.PictureOf(number); var entry = entries[picture]; bool blurry = Tiles.IsBlurry(number); makings.TryGetValue(number, out var making); int step = making?.Done ?? 0;
        if (blurry && OnDisk(entry)) return FromDisk(picture, entry, number, ref pixels);
        Texture from; int partX = 0, partY = 0;
        if (entry.Large)
        {
            if (!Opened(entry) || !Tiles.IsWaiting(number)) return false;
            long key = PartKey(number, step); if (!parts.TryGetValue(key, out var part) || !part.Done) return false;
            parts.Remove(key);
            if (part.Error != null) { if (part.From == entry.Cut) Retry(entry, part.Error); return false; }   // else it was read from a file that is already being made anew
            from = Canvas(part); partX = part.Part.x; partY = part.Part.y;
        }
        else { if (!Held(picture, entry) || !Tiles.IsWaiting(number)) return false; from = entry.Held; }
        var time = System.Diagnostics.Stopwatch.StartNew(); var window = WindowOf(number, step); int finer = Finer(entry); pixels -= (long)window.Width * window.Height << 2 * finer;
        var drawn = PNInkBake.Window(from, window.X << finer, window.Y << finer, window.Width << finer, window.Height << finer, entry.Tiling.Border << finer, 1 << Math.Max(0, entry.Tiling.Doublings), entry.Preset, entry.Scale * (1 << finer), partX, partY);
        try
        {
            if (!blurry) { if (Tiles.Give(number, out var job)) PNInkBake.PlaceChain(drawn, finer, Pages, job.Slot.X, job.Slot.Y, window.Margin << finer, job.Slot.Page, true); BakedTiles++; }
            else
            {
                if (making == null) makings[number] = making = new Making { Texture = Slate(number) };
                PNInkBake.PlaceChain(drawn, window.Halvings + finer, making.Texture, window.AtX, window.AtY, window.Margin << finer, 0, true);
                if (++making.Done == StepsOf(number))
                {
                    if (Tiles.Give(number, out var job)) for (int level = 0; level < PNLookTiling.Levels; level++) PNInkBake.Place(making.Texture, new RectInt(0, 0, job.Slot.Width >> level, job.Slot.Height >> level), Pages, job.Slot.X >> level, job.Slot.Y >> level, level, level, job.Slot.Page, true);
                    Remember(picture, entry, number, making.Texture); makings.Remove(number); RenderTexture.ReleaseTemporary(making.Texture); BakedTiles++;
                }
            }
        }
        finally { RenderTexture.ReleaseTemporary(drawn); }
        BakeMilliseconds += time.Elapsed.TotalMilliseconds; return true;
    }
    // A blurry tile that was finished once. False when the file is not read yet, or there is none: then it is baked.
    private static bool FromDisk(int picture, Entry entry, int number, ref long pixels)
    {
        if (entry.Blurs == null)
        {
            var reading = entry.Fetching; if (reading == null || !reading.Done) return false;
            entry.Fetching = null; if (reading.Blurs == null) { entry.Unmade = true; return false; }
            entry.Blurs = reading.Blurs; fetched.Add(picture); Empty(picture, reading.Blurs.Empty); if (!Tiles.IsWaiting(number)) return true;
        }
        var tile = entry.Blurs.Tiles[Tiles.IndexOf(number)]; if (tile == null) { entry.Unmade = true; return false; }
        var time = System.Diagnostics.Stopwatch.StartNew(); int at = slabs.FindIndex(x => x.width == tile.Width && x.height == tile.Height); Texture2D slab;
        if (at >= 0) { slab = slabs[at]; slabs.RemoveAt(at); }
        else
        {
            if (slabs.Count == 8) { UnityEngine.Object.DestroyImmediate(slabs[0]); slabs.RemoveAt(0); }
            slab = new Texture2D(tile.Width, tile.Height, TextureFormat.RGBA32, PNLookTiling.Levels, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        }
        slabs.Add(slab); for (int level = 0; level < PNLookTiling.Levels; level++) slab.SetPixelData(tile.Levels[level], level); slab.Apply(false, false);
        if (Tiles.Give(number, out var job)) for (int level = 0; level < PNLookTiling.Levels; level++) PNInkBake.Place(slab, new RectInt(0, 0, tile.Width >> level, tile.Height >> level), Pages, job.Slot.X >> level, job.Slot.Y >> level, level, level, job.Slot.Page, true);
        pixels -= (long)tile.Width * tile.Height; BakedTiles++; FetchedTiles++; BakeMilliseconds += time.Elapsed.TotalMilliseconds; return true;
    }
    // A blurry tile just finished is read back as it is (no frame waits for it); when all of its picture are there they are written to disk.
    private static void Remember(int picture, Entry entry, int number, RenderTexture slate)
    {
        if (entry.Recipe == null || entry.Kept || everything) return; int index = Tiles.IndexOf(number), of = generation, left = PNLookTiling.Levels, width = slate.width, height = slate.height;
        if (entry.Finished == null) entry.Finished = new PNLookBlurs.Tile[entry.Tiling.BlurCount]; if (entry.Finished[index] != null) return; var levels = new byte[PNLookTiling.Levels][];
        for (int i = 0; i < PNLookTiling.Levels; i++)
        {
            int level = i;
            AsyncGPUReadback.Request(slate, level, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, asked =>
            {
                if (generation != of || entry.Kept || entry.Finished == null) return; if (asked.hasError) { entry.Kept = true; entry.Finished = null; return; }
                levels[level] = asked.GetData<byte>().ToArray(); if (--left > 0) return; entry.Finished[index] = new PNLookBlurs.Tile(width, height, levels);
                for (int other = 0; other < entry.Finished.Length; other++) if (entry.Finished[other] == null && !Tiles.IsEmpty(Tiles.BlurNumber(picture, other))) return;
                var nothing = new bool[entry.Tiling.Count]; for (int tile = 0; tile < nothing.Length; tile++) nothing[tile] = Tiles.IsEmpty(Tiles.SharpNumber(picture, tile));
                entry.Kept = true; if (!broken.Contains(entry.Key)) PNPlaceableLookReader.Store(PNPlaceableLookReader.BlurStore, entry.Path, entry.Recipe, new PNLookBlurs(nothing, entry.Finished)); entry.Finished = null;
            });
        }
    }
    private static RenderTexture Slate(int number)
    {
        int kind = Tiles.KindOf(number); var descriptor = new RenderTextureDescriptor(PNLookTileSlots.WidthOf(kind), PNLookTileSlots.HeightOf(kind), UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, 0, PNLookTiling.Levels) { useMipMap = true, autoGenerateMips = false, msaaSamples = 1 };
        var slate = RenderTexture.GetTemporary(descriptor); var previous = RenderTexture.active;   // the picture may not fill it
        for (int level = 0; level < PNLookTiling.Levels; level++) { Graphics.SetRenderTarget(slate, level); GL.Clear(false, true, Color.clear); }
        RenderTexture.active = previous; return slate;
    }

    // A small picture on the card. False: not read yet, or damaged.
    private static bool Held(int picture, Entry entry)
    {
        if (entry.Held != null) return true;
        var reading = entry.Reading; if (reading == null || !reading.Done) return false;
        entry.Reading = null; if (reading.Error != null) { Break(entry, reading.Error.Message); return false; }
        Empty(picture, reading.Empty); int width = entry.Tiling.SourceWidth, height = entry.Tiling.SourceHeight;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        Send(reading, texture, width * height * 4); entry.Source = texture; held.Add(picture);
        // sharper than any tile is kept: half as large, as often as its tiling says; the last of it after the ink (Finer)
        for (int i = 0; i < entry.Halvings; i++) { var half = PNInkBake.Halved(entry.Held); if (entry.Shrunk != null) RenderTexture.ReleaseTemporary(entry.Shrunk); entry.Shrunk = half; }
        if (entry.Shrunk != null) { UnityEngine.Object.DestroyImmediate(texture); entry.Source = null; }
        return true;
    }
    private static void Send(PNPlaceableLookReading reading, Texture2D into, int bytes)
    {
        Unity.Collections.NativeArray<byte>.Copy(reading.Pixels, 0, into.GetRawTextureData<byte>(), 0, bytes); into.Apply(false, false); PNPlaceableLookReader.Return(reading.Pixels); reading.Pixels = null;
    }
    private static void Drop(Entry entry)
    {
        if (entry.Source != null) UnityEngine.Object.DestroyImmediate(entry.Source); entry.Source = null; if (entry.Shrunk != null) RenderTexture.ReleaseTemporary(entry.Shrunk); entry.Shrunk = null;
    }
    // A large picture whose cut file is open. False: not cut yet, or damaged.
    private static bool Opened(Entry entry)
    {
        if (entry.Cut != null) return true;
        var reading = entry.Reading; if (reading == null || !reading.Done) return false;
        entry.Reading = null; if (reading.Error != null) { Break(entry, reading.Error.Message); return false; }
        if (reading.Cut == null) return false;   // cut ahead, and there was no room in the folder
        entry.Cut = reading.Cut; Empty(indexOf[entry.Key], reading.Empty); return true;
    }
    // The cut file could not be read: once more from the picture itself, then the picture counts as damaged.
    private static void Retry(Entry entry, Exception error)
    {
        entry.Cut.Dispose(); entry.Cut = null; if (entry.Tries++ > 0) { Break(entry, error.Message); return; }
        PNPlaceableLookReader.Cache.Forget(entry.Path);
    }
    private static void Empty(int picture, bool[] tiles) { Tiles.MarkEmpty(picture, tiles); if (!everything && Tiles.RefusedSharp + Tiles.RefusedBlurry > 0) Stale = true; }

    // The pixels of a part, on a texture at least as large (what lies past them is never looked at).
    private static Texture2D Canvas(PNPlaceableLookReading part)
    {
        int at = canvases.FindIndex(x => x.width == part.Part.width && x.height == part.Part.height); Texture2D canvas;
        if (at >= 0) { canvas = canvases[at]; canvases.RemoveAt(at); }
        else
        {
            if (canvases.Count == 4) { UnityEngine.Object.DestroyImmediate(canvases[0]); canvases.RemoveAt(0); }
            canvas = new Texture2D(part.Part.width, part.Part.height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        }
        canvases.Add(canvas); Send(part, canvas, part.Part.width * part.Part.height * 4); return canvas;
    }

    // Lets go of what no waiting tile is baked from any more.
    private static void Tidy()
    {
        if (held.Count > 0)
        {
            all.Clear(); Tiles.Upcoming(all); for (int i = 0; i < all.Count; i++) all[i] = Tiles.PictureOf(all[i]);
            for (int i = held.Count - 1; i >= 0; i--) if (!all.Contains(held[i])) { Drop(entries[held[i]]); held.RemoveAt(i); }
            for (int i = 0; i < held.Count && held.Count > MostHeld; i++) if (all.IndexOf(held[i]) >= Upcoming) { Drop(entries[held[i]]); held.RemoveAt(i--); }
        }
        for (int i = fetched.Count - 1; i >= 0; i--)
        {
            bool waits = false; for (int blur = 0; blur < Tiles.Tiling(fetched[i]).BlurCount && !waits; blur++) waits = Tiles.IsWaiting(Tiles.BlurNumber(fetched[i], blur));
            if (!waits) { entries[fetched[i]].Blurs = null; fetched.RemoveAt(i); }
        }
        if (makings.Count > 0)
        {
            gone.Clear(); foreach (int n in makings.Keys) if (!Tiles.IsWaiting(n)) gone.Add(n);
            foreach (int n in gone) { RenderTexture.ReleaseTemporary(makings[n].Texture); makings.Remove(n); }
        }
        if (parts.Count > 0)
        {
            goneParts.Clear(); foreach (var pair in parts) if (pair.Value.Done && !Tiles.IsWaiting((int)(pair.Key >> 20))) goneParts.Add(pair.Key);
            foreach (long key in goneParts) { PNPlaceableLookReader.Return(parts[key].Pixels); parts.Remove(key); }
        }
    }
    private static void DropSources()
    {
        foreach (int p in held) Drop(entries[p]); held.Clear(); foreach (var making in makings.Values) RenderTexture.ReleaseTemporary(making.Texture); makings.Clear();
        foreach (var canvas in canvases) UnityEngine.Object.DestroyImmediate(canvas); canvases.Clear(); foreach (var slab in slabs) UnityEngine.Object.DestroyImmediate(slab); slabs.Clear();
    }

    // ---- the steps of a bake ----
    // One window of the baked picture: where it begins (its border counted in), how much of it only feeds the marks and the smaller levels (Margin), how often it is halved, and where it goes in the slot.
    private readonly struct BakeWindow
    {
        public readonly int X, Y, Width, Height, Margin, Halvings, AtX, AtY;
        public BakeWindow(int x, int y, int width, int height, int margin, int halvings, int atX, int atY) { X = x; Y = y; Width = width; Height = height; Margin = margin; Halvings = halvings; AtX = atX; AtY = atY; }
    }
    private static int StepsOf(int number)
    {
        if (!Tiles.IsBlurry(number)) return 1; var blur = Tiles.Tiling(Tiles.PictureOf(number)).BlurTile(Tiles.IndexOf(number));
        return (Filled(blur.Width) + BlurPart - 1) / BlurPart * ((Filled(blur.Height) + BlurPart - 1) / BlurPart);
    }
    // How much of its slot a tile fills, its gutters counted in, in pixels that can be halved for every level.
    private static int Filled(int content) => (content + 2 * PNLookTiling.Gutter + (1 << PNLookTiling.Levels - 1) - 1) >> PNLookTiling.Levels - 1 << PNLookTiling.Levels - 1;
    private static BakeWindow WindowOf(int number, int step)
    {
        var tiling = Tiles.Tiling(Tiles.PictureOf(number)); int index = Tiles.IndexOf(number), kind = Tiles.KindOf(number), wide = PNLookTileSlots.WidthOf(kind), high = PNLookTileSlots.HeightOf(kind);
        if (!Tiles.IsBlurry(number))
        {
            const int around = PNLookTiling.Gutter + PNLookTiling.Reach; var tile = tiling.Tile(index);
            return new BakeWindow(tile.X - around, tile.Y - around, wide + 2 * PNLookTiling.Reach, high + 2 * PNLookTiling.Reach, PNLookTiling.Reach, 0, 0, 0);
        }
        // the blurry copy: the same bake, halved until it is BlurDivisor times smaller, a square at a time
        int divisor = tiling.BlurDivisor, halvings = 0, margin = Math.Max(PNLookTiling.Reach, PNLookTiling.Gutter * divisor); while (1 << halvings < divisor) halvings++;
        var blur = tiling.BlurTile(index); wide = Filled(blur.Width); high = Filled(blur.Height);
        int columns = (wide + BlurPart - 1) / BlurPart, x = step % columns * BlurPart, y = step / columns * BlurPart, w = Math.Min(BlurPart, wide - x), h = Math.Min(BlurPart, high - y);
        return new BakeWindow((blur.X - PNLookTiling.Gutter + x) * divisor - margin, (blur.Y - PNLookTiling.Gutter + y) * divisor - margin, w * divisor + 2 * margin, h * divisor + 2 * margin, margin, halvings, x, y);
    }
    // The pixels of the source (halved Halvings times) such a window is drawn from, one more on every side for the filter, rounded up so that few sizes of texture are needed.
    private static RectInt PartOf(Entry entry, in BakeWindow window)
    {
        int finer = Finer(entry), enlarge = 1 << Math.Max(0, entry.Tiling.Doublings), border = entry.Tiling.Border;
        int From(int at) => Mathf.FloorToInt((float)((at - border) << finer) / enlarge) - 1; int Size(int length) => ((length << finer) / enlarge + 4 + 63) / 64 * 64;
        return new RectInt(From(window.X), From(window.Y), Size(window.Width), Size(window.Height));
    }

    // How many of a sharp picture's halvings wait until its ink is drawn. A contour is about one pixel wide at 256 pixels a metre: drawn on a picture already reduced it is thinner than a pixel and fades.
    private const int MostFiner = 2;
    private static int Finer(Entry entry) => entry.Preset.HasValue ? Math.Min(MostFiner, Math.Max(0, -entry.Tiling.Doublings)) : 0;

    // ---- what the views and tools ask ----
    // The picture of a look as the bookkeeping knows it: its tiling is Tiles.Tiling(index), its tiles Tiles.SharpNumber(index, i). False when it is broken or nothing is loaded.
    public static bool TryGet(PNPlaceableLook look, PNLookPicture picture, out int index) => indexOf.TryGetValue(Key(look, picture), out index);

    // True when every picture of a definition's look can be drawn (otherwise it is drawn as the marker).
    public static bool Drawable(PNPlaceableDefinition definition)
    {
        var look = definition?.Settings.Look;
        if (look == null || look.IsModel || !Ready || Table == null) return false;
        foreach (var picture in look.AllPictures()) if (!indexOf.ContainsKey(Key(look, picture))) return false;
        return true;
    }

    // A whole kept picture put together from its tiles and read back, with its ink border (checks and tools). `blurry`: its blurry copy.
    public static Texture2D ReadBack(int index, bool blurry = false)
    {
        var tiling = Tiles.Tiling(index); int count = blurry ? tiling.BlurCount : tiling.Count, page = Tiles.PageSize; var previous = RenderTexture.active;
        var whole = new Texture2D(blurry ? tiling.BlurWidth : tiling.Width, blurry ? tiling.BlurHeight : tiling.Height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave }; whole.SetPixels32(new Color32[whole.width * whole.height]);
        try
        {
            for (int i = 0; i < count; i++)
            {
                int number = blurry ? Tiles.BlurNumber(index, i) : Tiles.SharpNumber(index, i); if (!Tiles.IsKept(number)) continue;
                var row = Tiles.Row(number); var part = blurry ? tiling.BlurTile(i) : tiling.Tile(i);
                Graphics.SetRenderTarget(Pages, 0, CubemapFace.Unknown, row.Page); whole.ReadPixels(new Rect(Mathf.Round(row.X * page), Mathf.Round(row.Y * page), part.Width, part.Height), part.X, part.Y, false);
            }
        }
        finally { RenderTexture.active = previous; }
        whole.Apply(false); return whole;
    }

    // Drops everything and the session it was built for: the next Prepare rebuilds it (a changed ground sharpness).
    public static void Invalidate() { Release(); hub = null; }

    public static void Release()
    {
        generation++; DropSources(); foreach (var entry in entries) { entry.Cut?.Dispose(); entry.Cut = null; if (entry.Reading?.Done == true) entry.Reading.Cut?.Dispose(); } parts.Clear();
        pending.Clear(); entries.Clear(); indexOf.Clear(); broken.Clear(); onScreen.Clear(); blurOnScreen.Clear(); kinds.Clear(); residents.Clear(); lived.Clear(); fetched.Clear(); Tiles = null; next = ahead = hurryUntil = 0; planned = Ready = brokeLate = Low = everything = refusedSaid = Stale = false; watched = null; sight = null;
        LoadMilliseconds = BakeMilliseconds = LookMilliseconds = 0; InkedCount = BakedTiles = FetchedTiles = DistantKinds = Losses = Looks = 0;
        if (Pages != null) { Shader.SetGlobalTexture(PagesId, null); Pages.Release(); UnityEngine.Object.DestroyImmediate(Pages); }
        if (Table != null) { Shader.SetGlobalTexture(TableId, null); UnityEngine.Object.DestroyImmediate(Table); }
        Pages = null; Table = null; PNPlaceableLookReader.Release();
    }
}
#endif
