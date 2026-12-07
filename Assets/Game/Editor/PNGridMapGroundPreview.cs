#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEngine;

// EN: The map tool's baked ground (GS7): the pictures of the chunks on screen, made by the same baker the game uses (PNGroundBaker), at PixelsPerMetre. It keeps its own looks (the game's PNGroundLooks
//     belongs to a running session). Pictures are baked again when the chunk's 3 x 3 neighbourhood, the surface weights or the ink switch change; a few per repaint. Base content pictures only.
// VI: Ảnh nền nướng của công cụ map: cùng bộ nướng với game, giữ riêng bộ hình; nướng lại khi ô quanh chunk, trọng số bề mặt hoặc công tắc mực đổi.
public sealed class PNGridMapGroundPreview : IDisposable
{
    public const float PixelsPerMetre = 32f;
    public const int MaxPictures = 96;
    private const int BakesPerUpdate = 3;

    private sealed class Chunk { public Texture2D Picture; public long Signature; public int Used; }

    private readonly EveRegistryHub hub;
    private readonly string folder;
    private readonly Dictionary<string, PNGroundBaker.Look> looks = new Dictionary<string, PNGroundBaker.Look>(StringComparer.Ordinal);
    private readonly Dictionary<int, Chunk> chunks = new Dictionary<int, Chunk>();
    private PNGridWorldData data;
    private PNGroundBaker baker;
    private RenderTexture canvas;
    private string settings = "";
    private int round;

    public int Bakes { get; private set; }

    public PNGridMapGroundPreview(EveRegistryHub hub, string baseContentFolder)
    {
        this.hub = hub ?? throw new ArgumentNullException(nameof(hub));
        folder = Path.GetFullPath(baseContentFolder);
    }

    // The look of a material, built the first time it is asked for; null = no look, or it could not be built (said once, drawn in the flat colour).
    private PNGroundBaker.Look LookOf(string id)
    {
        if (looks.TryGetValue(id, out var look)) return look;
        looks[id] = null;
        if (!EveId.TryParse(id, out var parsed) || !hub.Grounds().TryGet(parsed, out var definition) || definition.Look == null || !definition.Visible) return null;
        var loaded = new List<Texture2D>();
        try
        {
            if (parsed.Namespace != "project_n") throw new InvalidOperationException("only the base content's pictures are read here");
            PNGroundInkDefinition ink = null;
            if (definition.Look.Ink.IsValid && !hub.GroundInks().TryGet(definition.Look.Ink, out ink)) throw new InvalidDataException("ink " + definition.Look.Ink + " is not registered");
            Texture2D Image(string relative)
            {
                var path = Path.GetFullPath(Path.Combine(folder, relative));
                if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("picture outside its pack: " + relative);
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                loaded.Add(texture);
                if (!texture.LoadImage(File.ReadAllBytes(path), false)) throw new InvalidDataException("not a readable PNG: " + relative);
                return texture;
            }
            looks[id] = look = PNGroundBaker.Look.Create(definition, ink, Image, PNGroundLooks.PictureSizeFor(PixelsPerMetre), keepReadable: false);
            return look;
        }
        catch (Exception error) { Debug.LogWarning("Ground " + id + " is shown in its flat colour: " + error.Message); return null; }
        finally { foreach (var t in loaded) UnityEngine.Object.DestroyImmediate(t); }
    }

    // Bakes the stale pictures of `visible` (in its order). True while some are still waiting.
    // `draws` / `drawsKey`: the window's hidden layers and materials (null = all); a change of the key bakes every picture again.
    public bool Update(PNGridWorldData world, IReadOnlyDictionary<string, SortedDictionary<string, double>> weights, bool ink, IReadOnlyList<(int cx, int cz)> visible, Func<int, ushort, bool> draws = null, string drawsKey = "")
    {
        var key = new StringBuilder(ink ? "ink" : "plain").Append('|').Append(drawsKey);
        if (weights != null) foreach (var m in weights.OrderBy(x => x.Key, StringComparer.Ordinal)) foreach (var s in m.Value) key.Append('|').Append(m.Key).Append(',').Append(s.Key).Append(',').Append(s.Value);
        if (!ReferenceEquals(world, data)) { DropPictures(); DropBaker(); data = world; }
        if (key.ToString() != settings) { settings = key.ToString(); foreach (var c in chunks.Values) c.Signature = -1; }
        if (baker == null)
        {
            float canvasMetres = (data.GroundPerChunk + 2 * PNGroundBaker.BorderCells) * data.CellSize * data.GroundFactor;
            var bound = data;
            baker = new PNGroundBaker(bound, m => m < bound.Palette.Count ? LookOf(bound.Palette[m]) : null, Mathf.Min(PixelsPerMetre, Mathf.Floor(2048f / canvasMetres)));
        }
        baker.SurfaceWeights = weights; baker.InkEnabled = ink; baker.Draws = draws;
        round++; int baked = 0;
        for (int i = 0; i < visible.Count && i < MaxPictures; i++)
        {
            var (cx, cz) = visible[i]; int index = data.ChunkIndex(cx, cz);
            if (chunks.TryGetValue(index, out var chunk)) { chunk.Used = round; if (chunk.Signature == Signature(cx, cz)) continue; }
            if (baked >= BakesPerUpdate) return true;
            if (chunk == null) { Trim(); chunks[index] = chunk = new Chunk { Used = round }; }
            Bake(cx, cz, chunk); baked++;
        }
        return false;
    }

    public Texture2D Picture(int cx, int cz) => data != null && chunks.TryGetValue(data.ChunkIndex(cx, cz), out var chunk) ? chunk.Picture : null;

    private long Signature(int cx, int cz)
    {
        long sum = 0;
        for (int z = Math.Max(0, cz - 1); z <= Math.Min(data.ChunksZ - 1, cz + 1); z++)
            for (int x = Math.Max(0, cx - 1); x <= Math.Min(data.ChunksX - 1, cx + 1); x++) sum += data.ChunkVersionAt(data.ChunkIndex(x, z)) + 1;
        return sum;
    }

    // The baker draws on the GPU; the chunk part is read back into a plain texture the window can draw.
    private void Bake(int cx, int cz, Chunk chunk)
    {
        if (canvas == null) canvas = new RenderTexture(baker.CanvasPixels, baker.CanvasPixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "map tool ground canvas", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        baker.Bake(cx, cz, canvas);
        var rect = baker.ChunkPixels;
        if (chunk.Picture == null) chunk.Picture = new Texture2D(rect.width, rect.height, TextureFormat.RGBA32, true, false) { name = "map tool ground chunk", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
        var previous = RenderTexture.active;
        try { RenderTexture.active = canvas; chunk.Picture.ReadPixels(new Rect(rect.x, rect.y, rect.width, rect.height), 0, 0, false); chunk.Picture.Apply(true); }
        finally { RenderTexture.active = previous; }
        chunk.Signature = Signature(cx, cz); Bakes++;
    }

    private void Trim()
    {
        while (chunks.Count >= MaxPictures)
        {
            var oldest = chunks.OrderBy(x => x.Value.Used).First();
            if (oldest.Value.Picture != null) UnityEngine.Object.DestroyImmediate(oldest.Value.Picture);
            chunks.Remove(oldest.Key);
        }
    }

    private void DropPictures()
    {
        foreach (var chunk in chunks.Values) if (chunk.Picture != null) UnityEngine.Object.DestroyImmediate(chunk.Picture);
        chunks.Clear();
    }

    private void DropBaker()
    {
        baker?.Dispose(); baker = null;
        if (canvas != null) { canvas.Release(); UnityEngine.Object.DestroyImmediate(canvas); canvas = null; }
    }

    public void Dispose()
    {
        DropPictures(); DropBaker(); data = null;
        foreach (var look in looks.Values) look?.Dispose();
        looks.Clear();
        if (!Application.isPlaying) PNInkBake.Release();
    }
}
#endif
