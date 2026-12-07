#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: The looks of the registered ground materials for one content session (Docs/GroundSurfacePlan.md 5.1, GS5): each material with a `look` block gets its surface pictures as one Texture2DArray
//     (PNGroundBaker.Look) and its ink. Pictures are read from the pack that wrote them (PNGroundDefinition.SurfacePack / DrawnPack, PNVisualPacks): a mod's material reads its own pack, and one that only `extends` a base material keeps reading the base pictures; a path that leaves the pack is
//     refused. Built in steps under the loading cover (Prepare, a few milliseconds per call) and kept while the content hub and the picture size stay the same; any grid world of the session shares them.
//     A material whose look cannot be built (missing picture, mixed sizes) is logged once and drawn in its placeholder colour.
// VI: Hình của các vật liệu nền cho một phiên nội dung: ảnh bề mặt thành Texture2DArray, mực; nạp từng bước dưới màn che, dùng chung cho mọi world lưới của phiên.
public static class PNGroundLooks
{
    private static EveRegistryHub hub;
    private static int pictureSize;
    private static readonly Dictionary<string, PNGroundBaker.Look> looks = new Dictionary<string, PNGroundBaker.Look>(StringComparer.Ordinal);
    private static readonly HashSet<string> failed = new HashSet<string>(StringComparer.Ordinal);
    private static readonly Queue<PNGroundDefinition> pending = new Queue<PNGroundDefinition>();
    public static int Total { get; private set; }
    public static int Done => Total - pending.Count;
    public static int Count => looks.Count;
    public static double LoadMilliseconds { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { looks.Clear(); failed.Clear(); pending.Clear(); hub = null; pictureSize = 0; Total = 0; LoadMilliseconds = 0; }

    // The picture size a device asks for: one 16 m tile at the bake density (1024 px at 64 px/m, 256 at 16).
    public static int PictureSizeFor(float pixelsPerMetre) => Mathf.RoundToInt(PNGroundBaker.TileMetres * pixelsPerMetre);

    // Loads the looks of `registry` at `size` px, spending about `budgetMs` per call (one material at least). True when every material is done.
    public static bool Prepare(EveRegistryHub registry, int size, double budgetMs)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry));
        if (!ReferenceEquals(hub, registry) || pictureSize != size)
        {
            Release(); hub = registry; pictureSize = size;
            foreach (var definition in registry.Get<PNGroundDefinition>().Snapshot().Values.Where(x => x.Look != null && x.Visible).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal)) pending.Enqueue(definition);
            Total = pending.Count;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew(); int built = 0;
        while (pending.Count > 0 && (built == 0 || clock.Elapsed.TotalMilliseconds < budgetMs))
        {
            var definition = pending.Dequeue(); built++;
            try { looks[definition.Id.ToString()] = Build(registry, definition, size); }
            catch (Exception error) { if (failed.Add(definition.Id.ToString())) Debug.LogWarning("Ground " + definition.Id + " is drawn in its placeholder colour: " + error.Message); }
        }
        LoadMilliseconds += clock.Elapsed.TotalMilliseconds;
        return pending.Count == 0;
    }

    // The look of a material id, or null (no look, failed, or not loaded yet).
    public static PNGroundBaker.Look Get(string materialId) => materialId != null && looks.TryGetValue(materialId, out var look) ? look : null;

    private static PNGroundBaker.Look Build(EveRegistryHub registry, PNGroundDefinition definition, int size)
    {
        PNGroundInkDefinition ink = null;
        if (definition.Look.Ink.IsValid && !registry.GroundInks().TryGet(definition.Look.Ink, out ink)) throw new InvalidDataException("ink " + definition.Look.Ink + " is not registered");
        var loaded = new List<Texture2D>();
        try
        {
            Texture2D Picture(string pack, string image)
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                loaded.Add(texture);
                if (!texture.LoadImage(PNVisualPacks.Read(pack, image), false)) throw new InvalidDataException("not a readable PNG: " + image);
                return texture;
            }
            var look = PNGroundBaker.Look.Create(definition, ink, image => Picture(definition.SurfacePack, image), size, keepReadable: false, drawnImage: image => Picture(definition.DrawnPack, image));
            // A `frames` material without a frame for some keys draws those cells baked (GS6); said once per material. The base content has every frame (smoke).
            var missing = PNGroundDrawnGeometry.MissingFrames(definition, PNGroundValidation.RegisteredShapes(registry));
            if (missing.Count > 0 || look.UnusableFrames > 0)
                Debug.LogWarning("Ground " + definition.Id + ": " + missing.Count + " frame keys have no frame (first " + string.Join("; ", missing.Take(3).Select(k => k.shape + " [" + PNGroundSides.Format(k.exposed) + "] v" + k.variant)) +
                    ")" + (look.UnusableFrames > 0 ? ", " + look.UnusableFrames + " frames lie outside the atlas" : "") + "; those cells are drawn baked.");
            return look;
        }
        finally { foreach (var t in loaded) UnityEngine.Object.DestroyImmediate(t); }
    }

    public static void Release()
    {
        foreach (var look in looks.Values) look.Dispose();
        looks.Clear(); failed.Clear(); pending.Clear(); hub = null; pictureSize = 0; Total = 0; LoadMilliseconds = 0;
    }
}
#endif
