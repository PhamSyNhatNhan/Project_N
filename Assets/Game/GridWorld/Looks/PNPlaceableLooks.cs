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
// VI: Bảng ảnh của vật đặt cho một phiên nội dung: mọi hình `look` gom vào một ảnh, nạp từng bước dưới màn che. Hình hỏng thì định nghĩa đó vẽ khối đánh dấu và cảnh báo một lần.
public static class PNPlaceableLooks
{
    public const int MaxSize = 4096, Padding = 4;
    private static EveRegistryHub hub;
    private static readonly List<PNLookPicture> pending = new List<PNLookPicture>();
    private static readonly Dictionary<string, Texture2D> loaded = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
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
    public static double LoadMilliseconds { get; private set; }
    public static bool Ready => packed;
    // Raised when a new atlas is ready (views rebuild their meshes).
    public static event Action Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Release(); hub = null; warned.Clear(); Changed = null; }

    public static string Key(PNLookPicture picture) => picture.Pack + "|" + picture.Path;

    // Loads the pictures of `registry`, spending about `budgetMs` per call (one picture at least). True when the atlas is packed.
    public static bool Prepare(EveRegistryHub registry, double budgetMs)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry));
        if (!ReferenceEquals(hub, registry))
        {
            Release(); hub = registry;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in Definitions(registry))
                foreach (var picture in definition.Settings.Look.AllPictures()) if (seen.Add(Key(picture))) pending.Add(picture);
        }
        if (packed) return true;
        var clock = System.Diagnostics.Stopwatch.StartNew(); int done = 0;
        while (next < pending.Count && (done == 0 || clock.Elapsed.TotalMilliseconds < budgetMs))
        {
            var picture = pending[next++]; done++; string key = Key(picture);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!texture.LoadImage(PNVisualPacks.Read(picture.Pack, picture.Path), false)) throw new InvalidOperationException("not a readable PNG");
                loaded[key] = texture;
            }
            catch (Exception error)
            {
                UnityEngine.Object.DestroyImmediate(texture); broken.Add(key);
                if (warned.Add(key)) Debug.LogWarning("Placeable picture " + picture + " cannot be read (" + error.Message + "); the things that show it are drawn as markers.");
            }
        }
        if (next < pending.Count) { LoadMilliseconds += clock.Elapsed.TotalMilliseconds; return false; }
        Pack();
        LoadMilliseconds += clock.Elapsed.TotalMilliseconds;
        try { Changed?.Invoke(); } catch (Exception error) { Debug.LogException(error); }
        return true;
    }

    // The placeables of a registry that have a look, by id.
    public static IEnumerable<PNPlaceableDefinition> Definitions(EveRegistryHub registry)
        => registry.Instances().Snapshot().Values.OfType<PNPlaceableDefinition>().Where(x => x.Settings.Look != null).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);

    private static void Pack()
    {
        packed = true;
        var keys = loaded.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return;
        var textures = keys.Select(k => loaded[k]).ToArray();
        var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "PN Placeable Looks" };
        var placed = atlas.PackTextures(textures, Padding, MaxSize, false);
        if (placed == null || placed.Length != keys.Count) { UnityEngine.Object.DestroyImmediate(atlas); foreach (var k in keys) broken.Add(k); Debug.LogWarning("Placeable pictures could not be packed; things are drawn as markers."); return; }
        long area = textures.Sum(t => (long)t.width * t.height);
        if (atlas.width >= MaxSize && atlas.height >= MaxSize && area > (long)MaxSize * MaxSize) Debug.LogWarning("Placeable pictures were scaled down to fit one " + MaxSize + " atlas.");
        for (int i = 0; i < keys.Count; i++) rects[keys[i]] = placed[i];
        foreach (var t in textures) UnityEngine.Object.DestroyImmediate(t);
        loaded.Clear();
        Atlas = atlas;
    }

    // The atlas rectangle of a picture; false when it is broken or not loaded.
    public static bool TryGet(PNLookPicture picture, out Rect uv) => rects.TryGetValue(Key(picture), out uv);

    // True when every picture of a definition's look is in the atlas (otherwise it is drawn as the marker).
    public static bool Drawable(PNPlaceableDefinition definition)
    {
        var look = definition?.Settings.Look;
        if (look == null || !packed || Atlas == null) return false;
        foreach (var picture in look.AllPictures()) if (!rects.ContainsKey(Key(picture))) return false;
        return true;
    }

    public static void Release()
    {
        foreach (var t in loaded.Values) if (t != null) UnityEngine.Object.DestroyImmediate(t);
        loaded.Clear(); rects.Clear(); broken.Clear(); pending.Clear(); next = 0; packed = false; LoadMilliseconds = 0;
        if (Atlas != null) { UnityEngine.Object.DestroyImmediate(Atlas); Atlas = null; }
    }
}
#endif
