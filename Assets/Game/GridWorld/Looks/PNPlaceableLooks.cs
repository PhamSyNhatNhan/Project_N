#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: The picture atlas of the placeables of one content session (Docs/PlaceablePlan.md 3.6, PL4): every picture a registered `look` names, read from its pack (PNVisualPacks) and packed into one
//     texture with mipmaps, in steps under the loading cover (Prepare, a few milliseconds per call), kept while the content hub stays the same; every grid world of the session shares it.
//     A picture that cannot be read (missing file, not a PNG) is said once and every definition naming it is drawn as the placeholder marker (a mod's mistake must not stop the game); the base content
//     is checked by the smoke suite instead. Nothing here is sent or saved.
//     Ink (PL4b, plan 3.15): an entry is a picture WITH the ink of the look that names it, so one picture used with two inks is baked twice. A picture is always baked when it is loaded (like the
//     ground, never live): PNInkBake.BakeCopy with the look's registered placeable ink, its strokes sized like the puppets' (the picture's pixels per metre against the puppet art's, times the ink's
//     `scale`). The baked copy is larger by a border on every side so the marks can leave the silhouette; TryGet returns how much (Grow) so the quad grows by the same share. A look with
//     `"ink": null` is packed as it is. An ink that is not registered is said once and the picture is packed without ink.
//     A thin picture is ENLARGED to about StrokePixelsPerMetre and kept that size (plan 10.26): hatching lines are 18 mm apart, so a picture of 64 px/m averaged them away when its bake was halved
//     back. The strokes follow the size in METRES the look draws the picture at, so one picture drawn at two sizes (a rock and a pebble) is baked twice: the entry's key holds the width.
//     Sharpness and memory: at the Low ground sharpness every picture is halved once before baking and the bake keeps half the density; when the packed atlas (with mips) would pass the device's budget (PC 64 MB, phone 16 MB)
//     every picture is halved again and the atlas packed anew (at most MaxBudgetHalvings times). Invalidate drops everything so the next Prepare rebuilds (a changed sharpness).
// VI: Bảng ảnh của vật đặt cho một phiên nội dung. PL4b: mỗi hình nướng mực theo bộ mực của `look` khi nạp (luôn nướng sẵn như nền), nới viền cho nét ra ngoài; độ nét thấp thì thu nhỏ một lần;
//     vượt ngân sách bộ nhớ thì thu nhỏ tiếp rồi gom lại. Hình hỏng thì định nghĩa đó vẽ khối đánh dấu và cảnh báo một lần.
public static class PNPlaceableLooks
{
    public const int MaxSize = 4096, Padding = 4, MaxBudgetHalvings = 3;
    public const float PuppetPixelsPerMetre = 1630f;   // the puppet art density PNInkBake.ReferenceScale is stated at (PNInkBake: 1630 px/m art)
    public const float StrokePixelsPerMetre = 256f;    // the density an inked picture is baked and kept at, at least (three quarters of it is let through as it is); below about 128 the hatching is lost
    public const int MaxEnlargedSize = 2048;           // a picture is not enlarged past this many pixels a side (a very large thing with a thin picture keeps softer marks)
    public const float MinInkScale = 1f;               // the models' texture bake still keeps strokes at a texel at least (PL4c2 replaces their contour)
    public static long PcMemoryBudget = 64L << 20, PhoneMemoryBudget = 16L << 20;   // bytes of the atlas with mips
    private static EveRegistryHub hub;
    private sealed class Entry { public PNLookPicture Picture; public EveId Ink; public bool Hatch; public float Width; public string Key; }
    private static readonly List<Entry> pending = new List<Entry>();
    private static readonly Dictionary<string, Texture2D> loaded = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
    private static readonly Dictionary<string, Vector2> grows = new Dictionary<string, Vector2>(StringComparer.Ordinal);
    private static readonly Dictionary<string, Rect> rects = new Dictionary<string, Rect>(StringComparer.Ordinal);
    private static readonly HashSet<string> broken = new HashSet<string>(StringComparer.Ordinal);
    private static readonly HashSet<string> warned = new HashSet<string>(StringComparer.Ordinal);
    private static int next;
    private static bool packed;
    public static Texture2D Atlas { get; private set; }
    public static int Total => pending.Count;
    public static int Done => next;
    public static int PictureCount => rects.Count;
    public static int BrokenCount => broken.Count;
    public static int InkedCount { get; private set; }
    public static int BudgetHalvings { get; private set; }
    public static int DetailHalvings { get; private set; }
    public static int LastEnlarge { get; private set; } = 1;
    public static long AtlasBytes => Atlas == null ? 0 : (long)Atlas.width * Atlas.height * 4 * 4 / 3;
    public static double LoadMilliseconds { get; private set; }
    public static double BakeMilliseconds { get; private set; }
    public static bool Ready => packed;
    // Raised when a new atlas is ready (views rebuild their meshes).
    public static event Action Changed;
    // The budget in force (a test may set it; the device's otherwise).
    public static long MemoryBudget => MemoryBudgetOverride > 0 ? MemoryBudgetOverride : Application.isMobilePlatform ? PhoneMemoryBudget : PcMemoryBudget;
    public static long MemoryBudgetOverride;
    // The ground sharpness the pictures are loaded for (px/m of PNGroundDetails; Low halves every picture once). A test may set it.
    public static int DetailOverride;
    private static int Detail => DetailOverride > 0 ? DetailOverride : PNSettingsService.GroundPixelsPerMetre;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Release(); hub = null; warned.Clear(); Changed = null; MemoryBudgetOverride = 0; DetailOverride = 0; }

    public static string Key(PNLookPicture picture) => picture.Pack + "|" + picture.Path;
    // An atlas entry: the picture, its ink and, with an ink, the width in metres it is drawn at (the strokes are sized by it) and whether it is hatched; without ink neither matters.
    public static string Key(PNLookPicture picture, EveId ink, float width, bool hatch) => Key(picture) + "|" + (ink.IsValid ? ink + "|" + width.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + (hatch ? "|hatch" : "") : "");
    public static string Key(PNPlaceableLook look, PNLookPicture picture) => Key(picture, look?.Ink ?? default, look == null ? 0 : (float)look.Width, look != null && look.Hatch);

    // Loads the pictures of `registry`, spending about `budgetMs` per call (one picture at least). True when the atlas is packed.
    public static bool Prepare(EveRegistryHub registry, double budgetMs)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry));
        // a sharpness chosen since the atlas was built (Settings while no grid world was loaded): build again at the new one
        if (ReferenceEquals(hub, registry) && packed && (Detail <= PNGroundDetails.LowPixelsPerMetre ? 1 : 0) != DetailHalvings) Invalidate();
        if (!ReferenceEquals(hub, registry))
        {
            Release(); hub = registry;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in Definitions(registry))
            {
                var look = definition.Settings.Look;
                foreach (var picture in look.AllPictures())
                {
                    var key = Key(look, picture);
                    if (seen.Add(key)) pending.Add(new Entry { Picture = picture, Ink = look.Ink, Hatch = look.Hatch, Width = (float)look.Width, Key = key });
                }
            }
            DetailHalvings = Detail <= PNGroundDetails.LowPixelsPerMetre ? 1 : 0;
        }
        if (packed) return true;
        var clock = System.Diagnostics.Stopwatch.StartNew(); int done = 0;
        while (next < pending.Count && (done == 0 || clock.Elapsed.TotalMilliseconds < budgetMs))
        {
            var entry = pending[next++]; done++;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!texture.LoadImage(PNVisualPacks.Read(entry.Picture.Pack, entry.Picture.Path), false)) throw new InvalidOperationException("not a readable PNG");
                for (int i = 0; i < DetailHalvings; i++) texture = Half(texture);
                loaded[entry.Key] = Inked(entry, texture, registry);
            }
            catch (Exception error)
            {
                if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
                broken.Add(entry.Key);
                if (warned.Add(entry.Key)) Debug.LogWarning("Placeable picture " + entry.Picture + " cannot be read (" + error.Message + "); the things that show it are drawn as markers.");
            }
        }
        if (next < pending.Count) { LoadMilliseconds += clock.Elapsed.TotalMilliseconds; return false; }
        Pack();
        LoadMilliseconds += clock.Elapsed.TotalMilliseconds;
        try { Changed?.Invoke(); } catch (Exception error) { Debug.LogException(error); }
        return true;
    }

    // Bakes the ink of the entry's look into a copy of `texture` (destroyed when replaced); records how far the copy grew on each side, as a share of the picture.
    private static Texture2D Inked(Entry entry, Texture2D texture, EveRegistryHub registry)
    {
        grows[entry.Key] = Vector2.zero;
        if (!entry.Ink.IsValid) return texture;
        if (!registry.PlaceableInks().TryGet(entry.Ink, out var ink))
        {
            if (warned.Add("ink|" + entry.Ink)) Debug.LogWarning("Placeable ink " + entry.Ink + " is not registered; pictures that name it are drawn without ink.");
            return texture;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        float pixelsPerMetre = texture.width / Mathf.Max(entry.Width, .001f);
        // enlarge a thin picture until the marks fit in its texels, and keep it that size
        float target = StrokePixelsPerMetre / (1 << DetailHalvings); int enlarge = 1, longest = Mathf.Max(texture.width, texture.height);
        while (enlarge < 16 && pixelsPerMetre * enlarge < target * .75f && longest * enlarge * 2 <= MaxEnlargedSize) enlarge *= 2;
        float scale = PNInkBake.ReferenceScale * pixelsPerMetre * enlarge / PuppetPixelsPerMetre * (float)ink.Value("scale");
        int border = Mathf.Clamp(Mathf.CeilToInt(PNInkBake.Border * scale / PNInkBake.ReferenceScale / enlarge), 2, PNInkBake.Border);
        LastEnlarge = enlarge;
        var preset = PNInkBake.PresetOf(ink); if (!entry.Hatch) preset.Hatch = 0;   // hatching only where the look asks for it (plan 10.28)
        var baked = PNInkBake.BakeCopy(texture, preset, scale, border, 1, enlarge);
        Bleed(baked, BleedTexels * enlarge);   // as wide, in source texels, as for a picture that is not enlarged: the smaller mip levels reach that far
        grows[entry.Key] = new Vector2((float)border / texture.width, (float)border / texture.height);
        UnityEngine.Object.DestroyImmediate(texture);
        InkedCount++; BakeMilliseconds += clock.Elapsed.TotalMilliseconds;
        return baked;
    }

    // The placeables of a registry that have a look, by id.
    public static IEnumerable<PNPlaceableDefinition> Definitions(EveRegistryHub registry)
        => registry.Instances().Snapshot().Values.OfType<PNPlaceableDefinition>().Where(x => x.Settings.Look != null && !x.Settings.Look.IsModel).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);

    private static void Pack()
    {
        packed = true;
        var keys = loaded.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return;
        var textures = keys.Select(k => loaded[k]).ToArray();
        foreach (var t in textures) Bleed(t, BleedTexels);
        long budget = MemoryBudget;
        for (int attempt = 0; ; attempt++)
        {
            var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "PN Placeable Looks" };
            var placed = atlas.PackTextures(textures, Padding, MaxSize, false);
            if (placed == null || placed.Length != keys.Count)
            {
                UnityEngine.Object.DestroyImmediate(atlas); foreach (var k in keys) broken.Add(k);
                foreach (var t in textures) UnityEngine.Object.DestroyImmediate(t);
                loaded.Clear(); Debug.LogWarning("Placeable pictures could not be packed; things are drawn as markers."); return;
            }
            long bytes = (long)atlas.width * atlas.height * 4 * 4 / 3;
            if (bytes > budget && attempt < MaxBudgetHalvings && textures.All(t => t.width > 1 && t.height > 1))
            {
                UnityEngine.Object.DestroyImmediate(atlas);
                for (int i = 0; i < textures.Length; i++) textures[i] = Half(textures[i]);
                BudgetHalvings++;
                continue;
            }
            long area = textures.Sum(t => (long)t.width * t.height);
            if (atlas.width >= MaxSize && atlas.height >= MaxSize && area > (long)MaxSize * MaxSize) Debug.LogWarning("Placeable pictures were scaled down to fit one " + MaxSize + " atlas.");
            if (bytes > budget) Debug.LogWarning("Placeable pictures take " + (bytes >> 20) + " MB, above the budget of " + (budget >> 20) + " MB, after " + BudgetHalvings + " halvings.");
            for (int i = 0; i < keys.Count; i++) rects[keys[i]] = placed[i];
            foreach (var t in textures) UnityEngine.Object.DestroyImmediate(t);
            loaded.Clear();
            Atlas = atlas;
            return;
        }
    }

    // Colour bleed (PL4c2 follow-up, the smoothed cut of PN/PlaceableLook): every fully transparent texel within `texels` of a visible one takes the average colour of its visible
    // neighbours, alpha kept 0, so bilinear filtering and the mip levels blend the edge with the edge's own colour instead of whatever the transparent texels held (a light halo).
    public const int BleedTexels = 4;
    public static void Bleed(Texture2D texture, int texels)
    {
        int w = texture.width, h = texture.height;
        var pixels = texture.GetPixels32();
        var filled = new bool[pixels.Length];
        for (int i = 0; i < pixels.Length; i++) filled[i] = pixels[i].a > 0;
        var next = new List<(int index, Color32 colour)>();
        // each pass looks only at the empty texels beside the ones the pass before filled (the first at all of them), so a wide bleed of a large picture stays cheap
        var front = new List<int>(); var queued = new bool[pixels.Length];
        void Queue(int index)
        {
            int cx = index % w, cy = index / w;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                int nx = cx + dx, ny = cy + dy; if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                int j = ny * w + nx; if (filled[j] || queued[j]) continue;
                queued[j] = true; front.Add(j);
            }
        }
        for (int i = 0; i < pixels.Length; i++) if (filled[i]) Queue(i);
        for (int pass = 0; pass < texels; pass++)
        {
            next.Clear();
            foreach (int i in front)
            {
                int x = i % w, y = i / w;
                int r = 0, g = 0, b = 0, n = 0;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy; if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int j = ny * w + nx; if (!filled[j]) continue;
                    r += pixels[j].r; g += pixels[j].g; b += pixels[j].b; n++;
                }
                if (n > 0) next.Add((i, new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), 0)));
            }
            if (next.Count == 0) break;
            foreach (var (index, colour) in next) { pixels[index] = colour; filled[index] = true; }
            front.Clear(); foreach (var (index, _) in next) Queue(index);
        }
        texture.SetPixels32(pixels); texture.Apply(false);
    }

    // A half-size copy (2x2 box average, alpha-weighted colour so transparent texels do not darken the edge); the source is destroyed.
    private static Texture2D Half(Texture2D source)
    {
        int w = source.width, h = source.height, W = Mathf.Max(1, w / 2), H = Mathf.Max(1, h / 2);
        var from = source.GetPixels32(); var to = new Color32[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int r = 0, g = 0, b = 0, a = 0;
            for (int dy = 0; dy < 2; dy++) for (int dx = 0; dx < 2; dx++)
            {
                var c = from[Mathf.Min(h - 1, y * 2 + dy) * w + Mathf.Min(w - 1, x * 2 + dx)];
                r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a;
            }
            to[y * W + x] = a == 0 ? new Color32(0, 0, 0, 0) : new Color32((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)((a + 2) / 4));
        }
        var half = new Texture2D(W, H, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        half.SetPixels32(to); half.Apply(false); Bleed(half, BleedTexels);
        UnityEngine.Object.DestroyImmediate(source);
        return half;
    }

    // The atlas rectangle of a picture as the look draws it (with its ink), and how far the baked copy grew past the picture on each side (a share of its width and height; zero without ink).
    // False when it is broken or not loaded.
    public static bool TryGet(PNPlaceableLook look, PNLookPicture picture, out Rect uv, out Vector2 grow)
    {
        var key = Key(look, picture);
        grow = Vector2.zero;
        if (!rects.TryGetValue(key, out uv)) return false;
        grows.TryGetValue(key, out grow);
        return true;
    }

    // True when every picture of a definition's look is in the atlas (otherwise it is drawn as the marker).
    public static bool Drawable(PNPlaceableDefinition definition)
    {
        var look = definition?.Settings.Look;
        if (look == null || look.IsModel || !packed || Atlas == null) return false;
        foreach (var picture in look.AllPictures()) if (!rects.ContainsKey(Key(look, picture))) return false;
        return true;
    }

    // Drops the atlas and the session it was built for: the next Prepare rebuilds it (a changed ground sharpness).
    public static void Invalidate() { Release(); hub = null; }

    public static void Release()
    {
        foreach (var t in loaded.Values) if (t != null) UnityEngine.Object.DestroyImmediate(t);
        loaded.Clear(); rects.Clear(); grows.Clear(); broken.Clear(); pending.Clear(); next = 0; packed = false; LoadMilliseconds = 0; BakeMilliseconds = 0; InkedCount = 0; BudgetHalvings = 0; DetailHalvings = 0;
        if (Atlas != null) { UnityEngine.Object.DestroyImmediate(Atlas); Atlas = null; }
    }
}
#endif
