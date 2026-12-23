#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The pictures of the placeables of one content session, as the card keeps them (Docs/PlaceablePagesPlan.md, PP2; before it one atlas, Docs/PlaceablePlan.md 3.6). Every picture a registered `look`
//     names is cut into TILES (PNLookTiling: 192 to 384 pixels per metre whatever size the file has, at most 320 pixels a side), each baked with the ink of its look on the card (PNInkBake.Window, at the
//     tile's own place in the picture, so neighbours meet without a seam) and drawn into a slot of a stack of PAGES (one texture array, PNLookTileCache says where). A mesh names a tile by its number; the
//     shader finds the tile in the TABLE (one texel per number, PNPlaceablePages.hlsl), so a tile may move without a mesh being rebuilt.
//     All of it is loaded under the loading cover, in steps (Prepare), and kept while the content hub stays the same; every grid world of the session shares it. For now EVERY tile is kept, up to the most
//     pages allowed (PcPages, PhonePages); past them the sharp tiles that do not fit are drawn from the blurry copy, which every picture has (PP3 keeps only what is near the screen).
//     An entry is a picture WITH the ink, the width in metres and the hatching of the look that names it: strokes are sized in metres, so one picture drawn at two sizes is baked twice. A look with
//     `"ink": null` is kept as it is. An ink that is not registered is said once and the picture has none.
//     A picture that cannot be used is said once and every definition naming it is drawn as the placeholder marker (a mod's mistake must not stop the game): a missing file or one that is no PNG is seen
//     from its header before anything is baked, a damaged one when it is decoded. `Changed` tells the views and the controllers that what can be drawn is not what it was.
//     The card may drop the pages (a phone that comes back from another app): Keep, once a frame, sees it and bakes them again, a few milliseconds per frame.
//     Sharpness: at the Low ground sharpness pictures are kept at half the density. Invalidate drops everything so the next Prepare rebuilds. Nothing here is sent or saved.
// VI: Ảnh vật đặt trên card: mỗi ảnh cắt thành mảnh, nướng mực từng mảnh rồi vẽ vào một ô của chồng tấm; lưới gọi mảnh theo số, shader tra bảng ra chỗ. Hiện giữ mọi mảnh tới trần, quá trần thì
//     mảnh nét không vừa hiện bản mờ. Ảnh hỏng thì món đó vẽ khối đánh dấu và cảnh báo một lần. Card làm mất ảnh thì nướng lại dần.
public static class PNPlaceableLooks
{
    public const float PuppetPixelsPerMetre = 1630f;   // the puppet art density PNInkBake.ReferenceScale is stated at (PNInkBake: 1630 px/m art)
    public const int PcPageSize = 2048, PhonePageSize = 1024, PcPages = 8, PhonePages = 6;   // about 170 MB and 32 MB at most
    public const double RebakeMilliseconds = 6;        // per frame, while lost pages are baked again
    private const int BlurPart = 64;                   // a blurry tile is baked in squares of this many of its own pixels: baking it whole would need a texture of 2700 pixels a side
    private const int TableWidth = 256;
    private static readonly int PagesId = Shader.PropertyToID("_PNLookPages"), TableId = Shader.PropertyToID("_PNLookTable"), TexelId = Shader.PropertyToID("_PNLookPageTexel");

    private sealed class Entry { public PNLookPicture Picture; public EveId Ink; public bool Hatch; public float Width; public string Key; public PNLookTiling Tiling; public PNInkBake.Preset? Preset; public float Scale; }
    private static EveRegistryHub hub;
    private static readonly List<Entry> pending = new List<Entry>();        // every picture the looks name
    private static readonly List<Entry> entries = new List<Entry>();        // the ones with a readable header, by the index the bookkeeping knows them by
    private static readonly Dictionary<string, int> indexOf = new Dictionary<string, int>(StringComparer.Ordinal);   // what can be drawn
    private static readonly HashSet<string> broken = new HashSet<string>(StringComparer.Ordinal), warned = new HashSet<string>(StringComparer.Ordinal);
    private static int next; private static bool planned, brokeLate;
    private static int open = -1; private static Texture source; private static RenderTexture shrunk;   // the picture being baked, at the size it is baked from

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
    private static int PageSize => PageSizeOverride > 0 ? PageSizeOverride : Application.isMobilePlatform ? PhonePageSize : PcPageSize;
    private static int MaxPages => MaxPagesOverride > 0 ? MaxPagesOverride : Application.isMobilePlatform ? PhonePages : PcPages;
    private static bool LowNow => (DetailOverride > 0 ? DetailOverride : PNSettingsService.GroundPixelsPerMetre) <= PNGroundDetails.LowPixelsPerMetre;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Release(); hub = null; warned.Clear(); Changed = null; PageSizeOverride = MaxPagesOverride = DetailOverride = 0; }

    // One kept picture: the file, the width in metres it is drawn at (its density and its strokes follow it) and, with an ink, the ink and whether it is hatched.
    public static string Key(PNPlaceableLook look, PNLookPicture picture)
        => picture.Pack + "|" + picture.Path + "|" + (look?.Width ?? 0).ToString("R", System.Globalization.CultureInfo.InvariantCulture) + (look != null && look.Ink.IsValid ? "|" + look.Ink + (look.Hatch ? "|hatch" : "") : "");

    // The placeables of a registry that have a look with pictures, by id.
    public static IEnumerable<PNPlaceableDefinition> Definitions(EveRegistryHub registry)
        => registry.Instances().Snapshot().Values.OfType<PNPlaceableDefinition>().Where(x => x.Settings.Look != null && !x.Settings.Look.IsModel).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);

    // Loads the pictures of `registry`, spending about `budgetMs` per call (one step at least). True when all of them are kept.
    public static bool Prepare(EveRegistryHub registry, double budgetMs)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry));
        if (ReferenceEquals(hub, registry) && Ready && LowNow != Low) Invalidate();   // a sharpness chosen since (Settings while no grid world was loaded)
        if (!ReferenceEquals(hub, registry))
        {
            Release(); hub = registry; Low = LowNow;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in Definitions(registry))
            {
                var look = definition.Settings.Look;
                foreach (var picture in look.AllPictures()) { var key = Key(look, picture); if (seen.Add(key)) pending.Add(new Entry { Picture = picture, Ink = look.Ink, Hatch = look.Hatch, Width = (float)look.Width, Key = key }); }
            }
            Tiles = new PNLookTileCache(PageSize, MaxPages);
        }
        if (Ready) return true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (next < pending.Count) { Open(pending[next++]); if (clock.Elapsed.TotalMilliseconds >= budgetMs) return false; }
            if (!planned) { Plan(); planned = true; }
            if (!Work(clock, budgetMs)) return false;
        }
        finally { LoadMilliseconds += clock.Elapsed.TotalMilliseconds; }
        Ready = true; brokeLate = false; Raise();
        return true;
    }

    // Once per frame while things are drawn (PNPlaceableLookView): pages the card dropped are made and baked again.
    public static void Keep()
    {
        if (!Ready || Pages == null) return;
        if (!Pages.IsCreated())
        {
            Losses++; Close(); if (!Pages.Create()) return;
            ClearPages(); Tiles.Clear(); Bind(); WriteTable();
        }
        if (Tiles.Waiting > 0) Work(System.Diagnostics.Stopwatch.StartNew(), RebakeMilliseconds);
        if (brokeLate) { brokeLate = false; Raise(); }
    }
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
            entry.Tiling = new PNLookTiling(size.x, size.y, entry.Width, ink != null, Low);
            if (ink != null)
            {
                var preset = PNInkBake.PresetOf(hub, ink); if (!entry.Hatch) preset.Hatch = 0;   // hatching only where the look asks for it (Docs/PlaceablePlan.md 10.28)
                entry.Preset = preset; entry.Scale = PNInkBake.ReferenceScale * (float)entry.Tiling.Density / PuppetPixelsPerMetre * (float)ink.Value("scale"); InkedCount++;
            }
            indexOf[entry.Key] = Tiles.Add(entry.Tiling); entries.Add(entry);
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

    // Every tile of every picture, the blurry copies first, as many as the pages may hold; then the pages and the table are made.
    private static void Plan()
    {
        Tiles.Begin();
        for (int p = 0; p < entries.Count; p++)
        {
            for (int i = 0; i < entries[p].Tiling.BlurCount; i++) Tiles.Need(Tiles.BlurNumber(p, i), 0);
            for (int i = 0; i < entries[p].Tiling.Count; i++) Tiles.Need(Tiles.SharpNumber(p, i), 1);
        }
        Tiles.Plan();
        if (entries.Count == 0) return;
        if (Tiles.RefusedSharp + Tiles.RefusedBlurry > 0)
            Debug.LogWarning("Placeable pictures: " + Tiles.RefusedSharp + " of " + Tiles.Numbers + " tiles do not fit " + Tiles.MaxPages + " pages of " + Tiles.PageSize + " and are drawn blurry" + (Tiles.RefusedBlurry > 0 ? ", " + Tiles.RefusedBlurry + " blurry ones not at all." : "."));
        var descriptor = new RenderTextureDescriptor(Tiles.PageSize, Tiles.PageSize, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, 0, PNLookTiling.Levels)
        { dimension = TextureDimension.Tex2DArray, volumeDepth = Tiles.Pages, useMipMap = true, autoGenerateMips = false, msaaSamples = 1 };
        Pages = new RenderTexture(descriptor) { name = "PN Placeable Pages", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0, hideFlags = HideFlags.HideAndDontSave };
        if (!Pages.Create()) throw new InvalidOperationException("The card refused " + Tiles.Pages + " pages of " + Tiles.PageSize + " for the placeable pictures.");
        Table = new Texture2D(TableWidth, (Tiles.Numbers + TableWidth - 1) / TableWidth, TextureFormat.RGBAFloat, false, true) { name = "PN Placeable Table", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        ClearPages(); Bind(); WriteTable();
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

    // Bakes the tiles that wait, picture by picture so each file is decoded once. True when none is left.
    private static bool Work(System.Diagnostics.Stopwatch clock, double budgetMs)
    {
        try
        {
            while (Tiles.Waiting > 0)
            {
                if (open < 0) { Load(Tiles.WaitingPicture); if (clock.Elapsed.TotalMilliseconds >= budgetMs) return Tiles.Waiting == 0; continue; }
                if (!Tiles.Next(IsOpen, out var job)) { Close(); continue; }
                double before = clock.Elapsed.TotalMilliseconds; Bake(job); BakedTiles++; BakeMilliseconds += clock.Elapsed.TotalMilliseconds - before;
                if (clock.Elapsed.TotalMilliseconds >= budgetMs) return Tiles.Waiting == 0;
            }
            return true;
        }
        finally { if (Tiles.Waiting == 0) Close(); if (Table != null) WriteTable(); }
    }
    private static readonly Func<int, bool> IsOpen = picture => picture == open;

    private static void Load(int picture)
    {
        var entry = entries[picture]; var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        try
        {
            if (!texture.LoadImage(PNVisualPacks.Read(entry.Picture.Pack, entry.Picture.Path), false)) throw new InvalidOperationException("not a readable PNG");
            if (texture.width != entry.Tiling.SourceWidth || texture.height != entry.Tiling.SourceHeight) throw new InvalidOperationException("damaged: it is not the size its header says");
            Tiles.MarkEmpty(picture, entry.Tiling.EmptyTiles(MemoryMarshal.Cast<Color32, byte>(texture.GetPixels32()).ToArray()));
        }
        catch (Exception error) { UnityEngine.Object.DestroyImmediate(texture); Break(entry, error.Message); return; }
        source = texture; open = picture;
        // sharper than any tile is kept: half as large, as often as its tiling says; the last of it after the ink (Finer)
        for (int i = entry.Tiling.Doublings + Finer(entry); i < 0; i++) { var half = PNInkBake.Halved(shrunk != null ? shrunk : source); if (shrunk != null) RenderTexture.ReleaseTemporary(shrunk); shrunk = half; }
        if (shrunk != null) { UnityEngine.Object.DestroyImmediate(texture); source = null; }
    }
    private static void Close()
    {
        open = -1; if (source != null) UnityEngine.Object.DestroyImmediate(source); source = null; if (shrunk != null) RenderTexture.ReleaseTemporary(shrunk); shrunk = null;
    }

    // How many of a sharp picture's halvings wait until its ink is drawn. A contour is about one pixel wide at 256 pixels a metre: drawn on a picture already reduced it is thinner than a pixel and fades.
    private const int MostFiner = 2;
    private static int Finer(Entry entry) => entry.Preset.HasValue ? Math.Min(MostFiner, Math.Max(0, -entry.Tiling.Doublings)) : 0;
    private static void Bake(in PNLookTileJob job)
    {
        var entry = entries[job.Picture]; var tiling = entry.Tiling; var slot = job.Slot; var from = shrunk != null ? shrunk : source; int enlarge = 1 << Math.Max(0, tiling.Doublings), finer = Finer(entry);
        if (!job.Blurry)
        {
            const int around = PNLookTiling.Gutter + PNLookTiling.Reach; var tile = tiling.Tile(job.Index);
            Put(tile.X - around, tile.Y - around, slot.Width + 2 * PNLookTiling.Reach, slot.Height + 2 * PNLookTiling.Reach, 0, PNLookTiling.Reach, slot.X, slot.Y);
            return;
        }
        // the blurry copy: the same bake, halved until it is BlurDivisor times smaller, a square at a time
        int divisor = tiling.BlurDivisor, halvings = 0, margin = Math.Max(PNLookTiling.Reach, PNLookTiling.Gutter * divisor); while (1 << halvings < divisor) halvings++;
        var blur = tiling.BlurTile(job.Index);
        for (int y = 0; y < slot.Height; y += BlurPart) for (int x = 0; x < slot.Width; x += BlurPart)
        {
            int w = Math.Min(BlurPart, slot.Width - x), h = Math.Min(BlurPart, slot.Height - y);
            Put((blur.X - PNLookTiling.Gutter + x) * divisor - margin, (blur.Y - PNLookTiling.Gutter + y) * divisor - margin, w * divisor + 2 * margin, h * divisor + 2 * margin, halvings, margin, slot.X + x, slot.Y + y);
        }
        void Put(int left, int bottom, int width, int height, int times, int out_, int atX, int atY)
        {
            var window = PNInkBake.Window(from, left << finer, bottom << finer, width << finer, height << finer, tiling.Border << finer, enlarge, entry.Preset, entry.Scale * (1 << finer));
            try { PNInkBake.PlaceChain(window, times + finer, Pages, atX, atY, out_ << finer, slot.Page, true); } finally { RenderTexture.ReleaseTemporary(window); }
        }
    }

    // ---- what the views and tools ask ----
    // The picture of a look as the bookkeeping knows it: its tiling is Tiles.Tiling(index), its tiles Tiles.SharpNumber(index, i). False when it is broken or nothing is loaded.
    public static bool TryGet(PNPlaceableLook look, PNLookPicture picture, out int index) => indexOf.TryGetValue(Key(look, picture), out index);

    // True when every picture of a definition's look can be drawn (otherwise it is drawn as the marker).
    public static bool Drawable(PNPlaceableDefinition definition)
    {
        var look = definition?.Settings.Look;
        if (look == null || look.IsModel || !Ready || Pages == null) return false;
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
        Close(); pending.Clear(); entries.Clear(); indexOf.Clear(); broken.Clear(); Tiles = null; next = 0; planned = Ready = brokeLate = Low = false; LoadMilliseconds = BakeMilliseconds = 0; InkedCount = BakedTiles = Losses = 0;
        if (Pages != null) { Shader.SetGlobalTexture(PagesId, null); Pages.Release(); UnityEngine.Object.DestroyImmediate(Pages); }
        if (Table != null) { Shader.SetGlobalTexture(TableId, null); UnityEngine.Object.DestroyImmediate(Table); }
        Pages = null; Table = null;
    }
}
#endif
