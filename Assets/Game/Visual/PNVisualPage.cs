#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using EveEngine;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

// EN: The pictures of ONE appearance in ONE ink, on one texture that lives on the GPU (Docs/InkPlan.md 3.3, IK2a). `Live` false = the marks are baked in (shader PN_BAKED); true = the plain
//     pictures, the shader draws the marks. A page also owns what hangs on that texture: its materials and the pre-baked shade tiles, so they all go together.
//     Whoever draws from a page holds a lease (`Hold`); the page is destroyed when the last lease is disposed, so an effect that froze a pose outlives a change of ink or a rebuild.
//     The marks are drawn at the full size of the pictures, then everything is made smaller on the card (IK2b): a texel of the page covers `ArtPerTexel` art pixels (2 on a PC, 4 on a phone) and
//     the page has mips, so a puppet at the game scale does not flicker. Whoever counts in texels of a page multiplies by ArtPerTexel to get art pixels (shader property _ArtPerTexel).
//     The picture can be lost (a phone app put aside and brought back): `RestoreLost` draws it again into the same texture, so materials and uv stay right.
// VI: Ảnh của MỘT diện mạo theo MỘT bộ mực trên một tấm nằm ở card hình. Ai vẽ từ trang thì giữ phiếu mượn; hết phiếu trang mới bị hủy. Mất nội dung thì tự vẽ lại vào đúng tấm đó.
public sealed class PNVisualPage
{
    public const int MaxSize = 4096;
    // Art pixels under one texel of the smallest mip = the 16 px border, so the mips of a tile never reach its neighbour's drawing. Tiles sit on this grid, with at least Padding clear pixels behind them.
    public const int Grid = 16, Padding = 8;
    // 1 = full size, 2 = half, 4 = a quarter. The Override is for checks and previews: release the pages after changing it.
    public static int SizeOverride;
    public static int DefaultArtPerTexel => SizeOverride > 0 ? SizeOverride : Application.isMobilePlatform ? 4 : 2;
    public const GraphicsFormat Format = GraphicsFormat.R8G8B8A8_SRGB;

    // Which mip a puppet takes: 0 = the card's choice (smooth, lines a little grey), lower = crisper and nearer to flicker. Measured with PNInkBaseline.Motion at 180-530 screen pixels per metre: these keep
    // the contrast of a supersampled frame at the game scale. The Override is for such measurements; pages made after a change have it.
    public static float? MipBiasOverride;
    private static float MipBiasOf(int artPerTexel) => MipBiasOverride ?? (artPerTexel >= 4 ? -.25f : -.4f);

    internal struct Tile { public int X, Y; public Vector2Int Size; public Rect Uv; }      // X, Y: the corner of the tile WITH its border, in texels; Size: the original picture in art pixels; Uv: where it is
    internal sealed class Layout { public int Width, Height, ArtPerTexel; public readonly Dictionary<string, Tile> Tiles = new Dictionary<string, Tile>(StringComparer.Ordinal); }

    private static readonly List<PNVisualPage> all = new List<PNVisualPage>();
    public static IReadOnlyList<PNVisualPage> All => all;          // every page that exists, a replaced one still held by an effect included
    public static long Bytes { get { long sum = 0; foreach (var page in all) { sum += BytesOf(page.Texture); foreach (var set in page.shades.Values) sum += BytesOf(set.Texture); } return sum; } }     // mips and pre-baked shade tiles included
    private static long BytesOf(RenderTexture t) { long sum = 0; if (t != null) for (int level = 0; level < t.mipmapCount; level++) sum += (long)(t.width >> level) * (t.height >> level) * 4; return sum; }

    public PNVisualAppearanceDefinition Appearance { get; }
    public PNInkDefinition Ink { get; }
    public bool Live { get; }
    public bool Baked => !Live;
    public RenderTexture Texture { get; private set; }
    public int ImageCount => layout.Tiles.Count;
    public int ArtPerTexel => layout.ArtPerTexel;
    public int Leases { get; private set; }
    internal readonly PNInkBake.Preset Preset; internal readonly float InkScale;
    internal readonly Layout Places; internal readonly List<PNVisualPageImage> Images;
    private Layout layout => Places; private List<PNVisualPageImage> images => Images;
    private bool restoreFailed;

    internal PNVisualPage(EveRegistryHub hub, PNVisualAppearanceDefinition appearance, PNInkDefinition ink, bool live, Layout layout, List<PNVisualPageImage> images)
    {
        Appearance = appearance; Ink = ink; Live = live; Places = layout; Images = images; Preset = PNInkBake.PresetOf(hub, ink); InkScale = (float)ink.Value("scale");
        Texture = NewTexture("PN Visual page " + appearance.Id + (live ? " (live ink)" : ""), layout.Width, layout.Height, layout.ArtPerTexel); all.Add(this);
    }
    // A clear texture on the card with the mip levels the border allows: the last one has Grid art pixels a texel.
    internal static RenderTexture NewTexture(string name, int width, int height, int artPerTexel)
    {
        int levels = 1; while (artPerTexel << levels <= Grid) levels++;
        var texture = new RenderTexture(new RenderTextureDescriptor(width, height, Format, 0, levels) { useMipMap = levels > 1, autoGenerateMips = false, msaaSamples = 1 })
        { name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, mipMapBias = MipBiasOf(artPerTexel) };
        if (!texture.Create()) { Destroy(texture); throw new InvalidOperationException("The graphics card refused a " + width + " x " + height + " page."); }
        PNInkBake.Clear(texture); return texture;
    }
    // Texels a tile takes for a picture side of `art` pixels: its two borders and the padding, up to the grid.
    internal static int Box(int art, int artPerTexel) => (art + 2 * PNInkBake.Border + Padding + Grid - 1) / Grid * Grid / artPerTexel;

    // The same picture on two parts that are hatched at different angles (PNVisualPartDefinition.InkAngle) is on the page twice.
    public static string Key(string contentNamespace, string path, float inkAngle = 0) => contentNamespace + "|" + path + (inkAngle == 0 ? "" : "|" + inkAngle.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
    // The picture's own rect: the 16 px border sits around it.
    public bool TryGet(string contentNamespace, string path, out Rect uv, out Vector2Int size, float inkAngle = 0)
    {
        bool found = layout.Tiles.TryGetValue(Key(contentNamespace, path, inkAngle), out var tile); uv = tile.Uv; size = tile.Size; return found;
    }
    internal bool Has(string key) => layout.Tiles.ContainsKey(key);
    internal bool Alive => Texture != null && Texture.IsCreated();

    // ---- what the page owns ----
    private Material material, noShadow; private readonly Dictionary<Texture, Material> shaded = new Dictionary<Texture, Material>();
    private readonly Dictionary<EveId, PNVisualShadeSet> shades = new Dictionary<EveId, PNVisualShadeSet>();
    // The pre-baked shade tiles of this appearance in one build.
    public bool TryGetShade(EveId build, out PNVisualShadeSet set) => shades.TryGetValue(build, out set);
    internal void StoreShade(EveId build, PNVisualShadeSet set) => shades[build] = set;

    // `overlapShadow` false returns the twin material with the overlap shadow switched off: an actor on it carries no MaterialPropertyBlock, so the SRP batcher can group it.
    public Material MaterialFor(bool overlapShadow = true, Texture shadeTexture = null)
    {
        if (material == null)
        {
            var shader = Resources.Load<Shader>("PNVisualActor"); if (shader == null) shader = Shader.Find("PN/VisualActor"); if (shader == null) throw new InvalidOperationException("Shader PN/VisualActor is missing.");
            material = new Material(shader) { name = Live ? "PN Visual Actor (live ink)" : "PN Visual Actor", hideFlags = HideFlags.HideAndDontSave, enableInstancing = false };
            material.SetTexture("_MainTex", Texture); material.SetFloat("_ArtPerTexel", ArtPerTexel);
            if (Live) PNInkBake.ApplyLive(material, Preset, InkScale); else material.EnableKeyword("PN_BAKED");      // a baked page: the shader skips every fixed-to-the-image effect
        }
        if (shadeTexture != null)           // an appearance with pre-baked shadow tiles: its own material (the same shader), no dynamic shadow
        {
            if (!shaded.TryGetValue(shadeTexture, out var own) || own == null)
            {
                own = new Material(MaterialFor(false)) { name = "PN Visual Actor (pre-baked shade)", hideFlags = HideFlags.HideAndDontSave };
                own.SetTexture("_ShadeTex", shadeTexture); shaded[shadeTexture] = own;
            }
            return own;
        }
        if (overlapShadow) return material;
        if (noShadow == null) { noShadow = new Material(material) { name = "PN Visual Actor (no overlap shadow)", hideFlags = HideFlags.HideAndDontSave }; RefreshVariants(); }
        return noShadow;
    }
    // Copies the page material's values to the no-shadow twin (call after changing the page material's properties by code).
    public void RefreshVariants() { if (noShadow == null || material == null) return; noShadow.CopyPropertiesFromMaterial(material); noShadow.SetFloat("_OverlapShadow", 0f); }

    // ---- leases ----
    public sealed class Lease : IDisposable
    {
        private PNVisualPage page;
        internal Lease(PNVisualPage page) { this.page = page; page.Leases++; }
        public PNVisualPage Page => page;
        public void Dispose() { var held = page; page = null; if (held != null && --held.Leases == 0 && held.Texture != null) held.DestroyAll(); }
    }
    public Lease Hold() { if (Texture == null) throw new ObjectDisposedException(nameof(PNVisualPage)); return new Lease(this); }

    // The Editor is about to lose its statics (scripts reload, Play Mode starts or stops): nothing may outlive them on the card, held or not.
    public static void ReleaseAll() { while (all.Count > 0) all[all.Count - 1].DestroyAll(); }
    private static void Destroy(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    internal void DestroyAll()
    {
        all.Remove(this);
        foreach (var m in shaded.Values) Destroy(m); shaded.Clear(); Destroy(material); Destroy(noShadow); material = noShadow = null;
        foreach (var set in shades.Values) set.Dispose(); shades.Clear();
        if (Texture != null) { if (RenderTexture.active == Texture) RenderTexture.active = null; Texture.Release(); Destroy(Texture); Texture = null; }
    }

    // ---- drawing ----
    // Draws one picture into every page of `pages` (they share the layout). A page in the session that already has this picture in the same ink gives its tile; otherwise the PNG is read, once for all.
    internal static void Draw(PNVisualPageImage image, IReadOnlyList<PNVisualPage> pages, Func<string, PNVisualPage, PNVisualPage> donor)
    {
        string key = image.Key; RenderTexture padded = null; const int border = PNInkBake.Border;
        try
        {
            foreach (var page in pages)
            {
                var tile = page.layout.Tiles[key]; int art = page.ArtPerTexel, halvings = art == 4 ? 2 : art == 2 ? 1 : 0, w = Box(tile.Size.x, art), h = Box(tile.Size.y, art);
                var from = donor?.Invoke(key, page);
                if (from != null && from.ArtPerTexel == art)
                {
                    var there = from.layout.Tiles[key];
                    for (int level = 0; level < page.Texture.mipmapCount; level++)
                        PNInkBake.Place(from.Texture, new RectInt(there.X >> level, there.Y >> level, w >> level, h >> level), page.Texture, tile.X >> level, tile.Y >> level, level, level);
                    continue;
                }
                w *= art; h *= art;         // full size: the strokes keep their shape
                if (padded == null)
                {
                    padded = PNInkBake.Temporary(w, h, Format); PNInkBake.Clear(padded);
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                    try
                    {
                        if (!texture.LoadImage(PNVisualPacks.Read(image.Space, image.Path), true)) throw new InvalidDataException("Not a readable PNG: " + key);
                        if (texture.width != tile.Size.x || texture.height != tile.Size.y) throw new InvalidDataException("The size in the PNG header is wrong: " + key);
                        PNInkBake.Place(texture, new RectInt(0, 0, texture.width, texture.height), padded, border, border);
                    }
                    finally { Destroy(texture); }
                }
                if (page.Live) { PNInkBake.PlaceChain(padded, halvings, page.Texture, tile.X, tile.Y); continue; }
                var inked = PNInkBake.Temporary(w, h, Format);
                try { PNInkBake.BakeInto(padded, inked, page.Preset.Turned(image.InkAngle), PNInkBake.ReferenceScale * page.InkScale, default, PNInkBake.PuppetHatchSoftness); PNInkBake.PlaceChain(inked, halvings, page.Texture, tile.X, tile.Y); }
                finally { RenderTexture.ReleaseTemporary(inked); }
            }
        }
        finally { if (padded != null) RenderTexture.ReleaseTemporary(padded); }
    }
    // Once a frame (PNVisualSystem.Tick): a page whose picture is gone from the card is drawn again, in place. Returns how many were.
    public static int RestoreLost()
    {
        int restored = 0;
        for (int i = 0; i < all.Count; i++)
        {
            var page = all[i]; if (page.restoreFailed) continue;
            try
            {
                if (!page.Alive)
                {
                    if (!page.Texture.Create()) throw new InvalidOperationException("the graphics card refused the texture");
                    PNInkBake.Clear(page.Texture); var self = new[] { page }; foreach (var image in page.images) Draw(image, self, null); restored++;
                }
                foreach (var set in page.shades.Values) if (set.Lost) set.Redraw(page);
            }
            catch (Exception error) { page.restoreFailed = true; Debug.LogError("Visual page of " + page.Appearance.Id + " was lost and cannot be drawn again: " + error.Message + "\n" + error); }
        }
        return restored;
    }

    // The pictures an appearance can show: the parts on its slots and free parts, with their variants.
    public static List<PNVisualPageImage> ImagesOf(EveRegistryHub hub, PNVisualAppearanceDefinition appearance)
    {
        var parts = hub.Get<PNVisualPartDefinition>(); var list = new List<PNVisualPageImage>(); var seen = new HashSet<string>(StringComparer.Ordinal); var hidden = new HashSet<string>(appearance.Hide);
        void One(string space, string path, float angle) { var image = new PNVisualPageImage(space, path, angle); if (seen.Add(image.Key)) list.Add(image); }
        void Add(EveId id) { var part = parts.Get(id); One(part.Id.Namespace, part.Image, part.InkAngle); foreach (var variant in part.Variants.Values) One(part.Id.Namespace, variant, part.InkAngle); }
        foreach (var slot in appearance.Slots) if (!hidden.Contains(slot.Key)) Add(slot.Value);
        foreach (var free in appearance.Free) Add(free.Part);
        return list;
    }

    // Places the pictures (sizes from the PNG headers) on the smallest page a skyline packing finds; the same pictures always give the same page.
    internal static Layout Arrange(List<PNVisualPageImage> images, int artPerTexel)
    {
        var sizes = new Vector2Int[images.Count]; var boxes = new Vector2Int[images.Count];
        for (int i = 0; i < images.Count; i++)
        {
            sizes[i] = PNVisualPacks.ReadSize(images[i].Space, images[i].Path);
            if (Mathf.Max(sizes[i].x, sizes[i].y) + 3 * Grid > SystemInfo.maxTextureSize)       // it is inked at its full size first
                throw new InvalidOperationException("its picture " + images[i].Key + " (" + sizes[i].x + " x " + sizes[i].y + ") is too large for this graphics card");
            boxes[i] = new Vector2Int(Box(sizes[i].x, artPerTexel), Box(sizes[i].y, artPerTexel));
        }
        var at = Pack(boxes, "pictures", out int width, out int height);
        var layout = new Layout { Width = width, Height = height, ArtPerTexel = artPerTexel };
        for (int i = 0; i < images.Count; i++)
        {
            float x = at[i].x + PNInkBake.Border / (float)artPerTexel, y = at[i].y + PNInkBake.Border / (float)artPerTexel;
            layout.Tiles[images[i].Key] = new Tile { X = at[i].x, Y = at[i].y, Size = sizes[i],
                Uv = Rect.MinMaxRect(x / width, y / height, (x + sizes[i].x / (float)artPerTexel) / width, (y + sizes[i].y / (float)artPerTexel) / height) };
        }
        return layout;
    }
    // Boxes (texels, on the tile grid) on the smallest texture; the corners stay on the grid, so every mip level of a tile is its own.
    internal static Vector2Int[] Pack(Vector2Int[] boxes, string what, out int bestWidth, out int bestHeight)
    {
        int limit = Mathf.Min(MaxSize, SystemInfo.maxTextureSize), widest = 1; foreach (var box in boxes) widest = Mathf.Max(widest, box.x);
        var at = new Vector2Int[boxes.Length]; Vector2Int[] best = null; bestWidth = bestHeight = 0;
        for (int width = Mathf.Min(limit, (widest + 31) / 32 * 32); width <= limit; width += 32)
        {
            int height = Skyline(boxes, width, at); if (height < 0) continue; height = (height + Grid - 1) / Grid * Grid; if (height > limit) continue;
            long area = (long)width * height, bestArea = (long)bestWidth * bestHeight;
            if (best == null || area < bestArea || area == bestArea && Mathf.Max(width, height) < Mathf.Max(bestWidth, bestHeight)) { best = (Vector2Int[])at.Clone(); bestWidth = width; bestHeight = height; }
        }
        if (best == null)
        {
            long area = 0; foreach (var box in boxes) area += (long)box.x * box.y;
            throw new InvalidOperationException("its " + boxes.Length + " " + what + " (" + (area / 1e6).ToString("F1") + " million pixels) do not fit one " + limit + " x " + limit + " page");
        }
        return best;
    }
    // Bottom-left skyline: the tallest box first, each on the lowest place it fits. Returns the used height, -1 when a box is wider than the page.
    private static int Skyline(Vector2Int[] boxes, int width, Vector2Int[] at)
    {
        var order = new int[boxes.Length]; for (int i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, (a, b) => boxes[a].y != boxes[b].y ? boxes[b].y - boxes[a].y : boxes[a].x != boxes[b].x ? boxes[b].x - boxes[a].x : a - b);
        var xs = new List<int> { 0, width }; var ys = new List<int> { 0, int.MaxValue }; int top = 0;        // segment k spans xs[k]..xs[k + 1] at height ys[k]
        foreach (int i in order)
        {
            int w = boxes[i].x, h = boxes[i].y, bestX = -1, bestY = int.MaxValue;
            for (int k = 0; k < xs.Count - 1 && xs[k] + w <= width; k++)
            {
                int y = 0; for (int j = k; xs[j] < xs[k] + w; j++) y = Math.Max(y, ys[j]);
                if (y < bestY) { bestY = y; bestX = xs[k]; }
            }
            if (bestX < 0) return -1;
            at[i] = new Vector2Int(bestX, bestY); top = Math.Max(top, bestY + h);
            int end = bestX + w, first = xs.IndexOf(bestX), last = first; while (xs[last] < end) last++;
            int under = ys[last - 1]; bool cut = xs[last] > end;
            xs.RemoveRange(first, last - first); ys.RemoveRange(first, last - first);
            xs.Insert(first, bestX); ys.Insert(first, bestY + h); if (cut) { xs.Insert(first + 1, end); ys.Insert(first + 1, under); }
        }
        return top;
    }
}

// One picture of a page: the namespace of its pack, the path in it, and the degrees its hatching is turned by.
public readonly struct PNVisualPageImage
{
    public readonly string Space, Path; public readonly float InkAngle;
    public PNVisualPageImage(string space, string path, float inkAngle) { Space = space; Path = path; InkAngle = inkAngle; }
    public string Key => PNVisualPage.Key(Space, Path, InkAngle);
}

// The pages of one appearance in one ink, made in steps: Step draws pictures until the time budget is spent (at least one per call). The loading cover calls it a few milliseconds per frame.
public sealed class PNVisualPageBuilder : IDisposable
{
    private readonly List<PNVisualPageImage> images; private readonly bool baked, live; private readonly Func<string, PNVisualPage, PNVisualPage> donor; private readonly EveRegistryHub hub;
    private List<PNVisualPage.Lease> leases; private readonly List<PNVisualPage> pages = new List<PNVisualPage>(); private int index;
    public PNVisualAppearanceDefinition Appearance { get; }
    public PNInkDefinition Ink { get; }
    public int Total => images.Count;
    public int Done => index;
    public bool Makes(bool liveInk) => liveInk ? live : baked;
    private readonly PNVisualPage.Layout places;
    // `like`: a page of the same appearance in another ink or flavour. Its pictures and their places are used, so none is measured or packed again.
    public PNVisualPageBuilder(EveRegistryHub hub, PNVisualAppearanceDefinition appearance, PNInkDefinition ink, bool baked, bool live, Func<string, PNVisualPage, PNVisualPage> donor = null, PNVisualPage like = null)
    {
        Appearance = appearance ?? throw new ArgumentNullException(nameof(appearance)); Ink = ink ?? throw new ArgumentNullException(nameof(ink));
        if (!baked && !live) throw new ArgumentException("A page is baked or live.");
        if (like != null && !ReferenceEquals(like.Appearance, appearance)) throw new ArgumentException("The page is of another appearance.", nameof(like));
        if (like != null && like.ArtPerTexel == PNVisualPage.DefaultArtPerTexel) places = like.Places;
        this.hub = hub; images = places != null ? like.Images : PNVisualPage.ImagesOf(hub, appearance); this.baked = baked; this.live = live; this.donor = donor;
    }
    // True when every picture is drawn. A failure names the appearance: the others are not touched by it.
    public bool Step(double budgetMs)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); int done = 0;
        try
        {
            MakePages();
            while (index < images.Count && (done == 0 || clock.Elapsed.TotalMilliseconds < budgetMs)) { PNVisualPage.Draw(images[index], pages, donor); index++; done++; }
        }
        catch (Exception error) { throw Failed(error); }
        return index >= images.Count;
    }
    // The empty pages (and the picture of the ink's pattern); Step does it first when nobody did.
    public bool Opened => leases != null;
    public void Open() { try { MakePages(); } catch (Exception error) { throw Failed(error); } }
    private Exception Failed(Exception error) { Dispose(); return new InvalidOperationException("Visual page of " + Appearance.Id + " cannot be built: " + error.Message, error); }
    private void MakePages()
    {
        if (leases != null) return;
        var layout = places ?? PNVisualPage.Arrange(images, PNVisualPage.DefaultArtPerTexel); leases = new List<PNVisualPage.Lease>();
        foreach (bool liveInk in new[] { false, true }) if (Makes(liveInk)) { var page = new PNVisualPage(hub, Appearance, Ink, liveInk, layout, images); pages.Add(page); leases.Add(page.Hold()); }
    }
    // The finished pages, each with one lease the caller now owns.
    public List<PNVisualPage.Lease> Finish() { while (!Step(double.MaxValue)) { } var result = leases; leases = new List<PNVisualPage.Lease>(); return result; }
    public void Dispose() { if (leases != null) foreach (var lease in leases) lease.Dispose(); leases = new List<PNVisualPage.Lease>(); pages.Clear(); }
}
#endif
