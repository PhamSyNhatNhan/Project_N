#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: The pictures of the ink patterns (registry `inkPatterns`, kind "image") of one content session, in ONE texture array the ink shaders read (`_PNInkPatterns`; an array because the screen ink of 3D
//     models draws many inks in one pass). Red = how much ink on dark paint, green = on bright paint. Each layer is Side x Side with mips, whatever the size of the PNG. All are read the first time an ink of
//     the session asks for a picture; content without picture patterns costs one empty texel. A picture that cannot be read is said once and its ink keeps the ordinary hatching.
//     A preset carries its set (PNInkBake.Preset.Images), so two contents in use at once (editor windows) do not take each other's layers.
// VI: Ảnh họa tiết của một phiên nội dung trong một mảng ảnh cho các shader mực. Đỏ = mực ở chỗ tối, lục = ở chỗ sáng. Ảnh hỏng thì báo một lần và bộ mực đó dùng nét gạch thường.
public sealed class PNInkPatternImages
{
    public const int Side = 256;
    public const float FainterOnLight = .5f;        // a pattern without `lightImage`: its ink on bright paint
    public static readonly int Property = Shader.PropertyToID("_PNInkPatterns");
    private static readonly List<PNInkPatternImages> sets = new List<PNInkPatternImages>(); private static Texture2DArray empty;
    private static readonly HashSet<string> warned = new HashSet<string>(StringComparer.Ordinal);

    private readonly WeakReference<EveRegistryHub> hub; private readonly Dictionary<string, int> layers = new Dictionary<string, int>(StringComparer.Ordinal); private Texture2DArray array; private bool loaded;
    public int Count => array != null ? array.depth : 0;
    public double LoadMilliseconds { get; private set; }
    private PNInkPatternImages(EveRegistryHub hub) { this.hub = new WeakReference<EveRegistryHub>(hub); }

    // The set of a session; those of sessions that are gone are destroyed here.
    public static PNInkPatternImages Of(EveRegistryHub registry)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry)); PNInkPatternImages found = null;
        for (int i = sets.Count - 1; i >= 0; i--) if (!sets[i].hub.TryGetTarget(out var of)) { Destroy(sets[i].array); sets.RemoveAt(i); } else if (ReferenceEquals(of, registry)) found = sets[i];
        if (found == null) sets.Add(found = new PNInkPatternImages(registry)); return found;
    }
    private static string Key(PNInkPatternDefinition pattern) => pattern.Image + "|" + pattern.LightImage;
    // The layer of a picture pattern, or -1 when its picture cannot be used.
    public int LayerOf(PNInkPatternDefinition pattern)
    {
        if (pattern.IsLines) throw new ArgumentException("A pattern of lines has no picture."); if (!loaded) Load();
        return layers.TryGetValue(Key(pattern), out int layer) ? layer : throw new ArgumentException("Ink pattern " + pattern.Id + " has a picture no registered pattern has.");
    }
    // Of the pixels of a layer: another picture, another number.
    public ulong SumOf(int layer) => layer >= 0 && layer < sums.Count ? sums[layer] : 0;
    private readonly List<ulong> sums = new List<ulong>();
    private void Load()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); loaded = true; var read = new List<Color32[]>(); if (!hub.TryGetTarget(out var registry)) return;
        foreach (var pattern in registry.InkPatterns().Snapshot().Values.Where(x => !x.IsLines).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal))
        {
            string key = Key(pattern); if (layers.ContainsKey(key)) continue;
            try
            {
                var dark = Ink(pattern.Image); var light = pattern.LightImage.HasValue ? Ink(pattern.LightImage.Value) : null; var pixels = new Color32[Side * Side];
                for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(dark[i], light != null ? light[i] : (byte)Mathf.RoundToInt(dark[i] * FainterOnLight), 0, 255);
                layers[key] = read.Count; read.Add(pixels); ulong sum = 14695981039346656037UL; foreach (var p in pixels) sum = (sum ^ (uint)(p.r << 8 | p.g)) * 1099511628211UL; sums.Add(sum);
            }
            catch (Exception error) { layers[key] = -1; if (warned.Add(key)) Debug.LogWarning("Ink pattern " + pattern.Id + " is drawn as ordinary hatching: " + error.Message); }
        }
        if (read.Count > 0) { array = New(Side, read.Count, "PN Ink patterns"); for (int i = 0; i < read.Count; i++) array.SetPixels32(read[i], i, 0); array.Apply(true, true); }
        LoadMilliseconds = clock.Elapsed.TotalMilliseconds;
    }
    // What to give the shaders: never nothing, since each of them names the array even when no ink uses a picture.
    public static Texture TextureOf(PNInkPatternImages set)
    {
        if (set?.array != null) return set.array;
        if (empty == null) { empty = New(1, 1, "PN Ink patterns (none)"); empty.SetPixels32(new[] { new Color32(0, 0, 0, 255) }, 0, 0); empty.Apply(false, true); }
        return empty;
    }
    private static Texture2DArray New(int side, int depth, string name)
    {
        var format = SystemInfo.SupportsTextureFormat(TextureFormat.RG16) ? TextureFormat.RG16 : TextureFormat.RGBA32;
        return new Texture2DArray(side, side, depth, format, side > 1, true) { name = name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 0 };
    }
    // Everything, whoever still uses it (the Editor before it loses its statics).
    public static void Release() { foreach (var set in sets) Destroy(set.array); sets.Clear(); Destroy(empty); empty = null; }
    private static void Destroy(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    private static byte[] Ink(PNLookPicture picture) { var dark = Read(PNVisualPacks.Read(picture.Pack, picture.Path), out int size); return Resample(dark, size, Side); }
    // How much ink each texel of a PNG holds (0-255, black = all, clear = none), bottom row first. Throws when it cannot be a pattern.
    public static byte[] Read(byte[] png, out int size)
    {
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            if (!texture.LoadImage(png, false)) throw new InvalidDataException("not a readable PNG");
            var refusal = PNInkPatternDefinition.Refusal(texture.width, texture.height); if (refusal != null) throw new InvalidDataException(refusal);
            size = texture.width; var pixels = texture.GetPixels32(); var ink = new byte[pixels.Length];
            for (int i = 0; i < ink.Length; i++) { var c = pixels[i]; ink[i] = (byte)Mathf.RoundToInt((255 - (c.r * .299f + c.g * .587f + c.b * .114f)) * c.a / 255f); }
            return ink;
        }
        finally { Destroy(texture); }
    }
    // To another side, joined to itself at the borders: a mean of as many samples as the source has texels under one of the result.
    private static byte[] Resample(byte[] from, int size, int side)
    {
        if (size == side) return from;
        var to = new byte[side * side]; float step = (float)size / side; int n = Mathf.Max(1, Mathf.CeilToInt(step));
        for (int y = 0; y < side; y++) for (int x = 0; x < side; x++)
        {
            float sum = 0;
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
            {
                float u = (x + (i + .5f) / n) * step - .5f, v = (y + (j + .5f) / n) * step - .5f; int x0 = Mathf.FloorToInt(u), y0 = Mathf.FloorToInt(v); float fx = u - x0, fy = v - y0;
                float At(int a, int b) => from[(b % size + size) % size * size + (a % size + size) % size];
                sum += Mathf.Lerp(Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), fx), Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), fx), fy);
            }
            to[y * side + x] = (byte)Mathf.RoundToInt(sum / (n * n));
        }
        return to;
    }
}
#endif
