#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEditor;
using UnityEngine;

// EN: Edit Mode comparison of the ground bake, pixel by pixel (Docs/PlaceablePagesPlan.md 16). Worlds: the demo of PNGroundBakePreview; a random mix of every baked base material with every registered shape
//     (clusters too), pinned surfaces and holes; the same with the drawn materials (frames, strokes); both mixes once more a kilometre away, where numbers are coarser, and the first at the far end of the largest world there can be (2 km). At 64, 32 and 16 px/m.
//       Capture(dir)   writes what the whole-canvas bake draws (raw RGBA of each chunk with its border): run it before a change of the baker.
//       Compare(dir)   the whole-canvas bake against such a capture, byte by byte; then the same chunks drawn in parts, as the game does, against the whole canvas, and what both cost the card.
// VI: So nền nướng từng điểm ảnh trong Edit Mode: chụp mốc trước khi sửa bộ nướng, rồi so lại.
public static class PNGroundPartsReview
{
    private static readonly float[] Densities = { 64, 32, 16 };
    private const int Cells = 24;            // ground cells on a side of the random ground (three chunks); the four chunks compared lie inside it, whole neighbours around the middle one

    private sealed class Stage { public string Name; public PNGridWorldData Data; public List<(int X, int Z)> Chunks = new List<(int, int)>(); }

    public static string Capture(string directory) => Run(directory, true);
    public static string Compare(string directory) => Run(directory, false);

    private static string Run(string directory, bool write)
    {
        if (EditorApplication.isPlaying || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        Directory.CreateDirectory(directory); var report = new StringBuilder(); var pictures = new Dictionary<string, Texture2D>(); var previous = RenderTexture.active;
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "NoProbeMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, documents);
        Texture2D Picture(string image)
        {
            if (pictures.TryGetValue(image, out var t)) return t; t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
            t.LoadImage(File.ReadAllBytes(Path.Combine(PNGroundBakePreview.Pictures, image.Replace('/', Path.DirectorySeparatorChar)))); return pictures[image] = t;
        }
        int wrong = 0, compared = 0, worst = 0; long pixels = 0, off = 0, far = 0;
        try
        {
            foreach (var stage in Stages(hub)) foreach (float density in Densities)
            {
                var looks = new Dictionary<ushort, PNGroundBaker.Look>();
                try
                {
                    for (int i = 0; i < stage.Data.Palette.Count; i++)
                    {
                        var definition = hub.Get<PNGroundDefinition>().Get(EveId.Parse(stage.Data.Palette[i]));
                        if (definition.Look != null) looks[(ushort)i] = PNGroundBaker.Look.Create(hub, definition, PNInks.TryFind(hub, definition.Look.Ink, out var ink) ? ink : null, Picture, PNGroundLooks.PictureSizeFor(density));
                    }
                    using (var baker = new PNGroundBaker(stage.Data, g => looks.TryGetValue(g, out var l) ? l : null, density))
                    {
                        var target = new RenderTexture(baker.CanvasPixels, baker.CanvasPixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); var small = new RenderTexture(baker.PartCanvasPixels, baker.PartCanvasPixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                        double wholeMs = 0, partMs = 0; long wholeWork = 0, partWork = 0, stageOff = 0, stageFar = 0, stagePixels = 0; int stageWorst = 0;
                        try
                        {
                            foreach (var (x, z) in stage.Chunks)
                            {
                                baker.Bake(x, z, target); var whole = Read(target, baker.ChunkPixels, PNGroundView.PictureBorder); string file = Path.Combine(directory, stage.Name + "_" + density + "_" + x + "_" + z + ".raw");
                                if (write) { File.WriteAllBytes(file, Bytes(whole)); compared++; continue; }
                                compared++; if (!File.ReadAllBytes(file).SequenceEqual(Bytes(whole))) { wrong++; report.AppendLine("whole canvas differs: " + Path.GetFileName(file)); }
                                var parts = Parts(baker, x, z, small); int side = baker.ChunkPixels.width + 2 * PNGroundView.PictureBorder; int chunkWorst = 0; var marks = new Color32[parts.Length];
                                for (int i = 0; i < parts.Length; i++)
                                {
                                    int d = Math.Max(Math.Max(Math.Abs(parts[i].r - whole[i].r), Math.Abs(parts[i].g - whole[i].g)), Math.Max(Math.Abs(parts[i].b - whole[i].b), Math.Abs(parts[i].a - whole[i].a)));
                                    chunkWorst = Math.Max(chunkWorst, d); if (d > 2) stageOff++; if (d > 16) stageFar++; marks[i] = new Color32((byte)Math.Min(255, d * 16), (byte)(d > 2 ? 255 : 0), 0, 255);
                                }
                                stagePixels += parts.Length; stageWorst = Math.Max(stageWorst, chunkWorst); if (chunkWorst > 16) Marks(marks, side, Path.Combine(directory, "off_" + stage.Name + "_" + density + "_" + x + "_" + z + ".png"));
                                // what the card needs: drawn eight times, then one pixel read back (waits for all of it)
                                for (int turn = 0; turn < 2; turn++)
                                {
                                    var clock = System.Diagnostics.Stopwatch.StartNew(); if (turn == 0) { for (int k = 0; k < 8; k++) { baker.Bake(x, z, target); wholeWork += baker.LastWork; } Wait(target); wholeMs += clock.Elapsed.TotalMilliseconds; }
                                    else { for (int k = 0; k < 8; k++) for (int p = 0; p < baker.Parts.Count; p++) { baker.BakePart(x, z, p % baker.Parts.PerSide, p / baker.Parts.PerSide, small); partWork += baker.LastWork; } Wait(small); partMs += clock.Elapsed.TotalMilliseconds; }
                                }
                            }
                        }
                        finally { RenderTexture.active = previous; UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(small); }
                        if (!write)
                        {
                            int drawn = 8 * stage.Chunks.Count; pixels += stagePixels; off += stageOff; far += stageFar; worst = Math.Max(worst, stageWorst);
                            report.AppendLine(stage.Name + " " + density + " px/m: " + stageOff + " of " + stagePixels + " pixels off by more than 2 steps, " + stageFar + " by more than 16, at most " + stageWorst + "; whole canvas " + baker.CanvasPixels + " px " + (wholeMs / drawn).ToString("F1") + " ms (" + (wholeWork / drawn / 1e6).ToString("F2") + " M), " +
                                baker.Parts.Count + " parts of " + baker.PartCanvasPixels + " px (border " + baker.PartBorder + ") " + (partMs / drawn).ToString("F1") + " ms (" + (partWork / drawn / 1e6).ToString("F2") + " M), one " + (partMs / drawn / baker.Parts.Count).ToString("F2") + " ms");
                        }
                    }
                }
                finally { foreach (var look in looks.Values) look.Dispose(); }
            }
        }
        finally { RenderTexture.active = previous; foreach (var t in pictures.Values) UnityEngine.Object.DestroyImmediate(t); PNInkBake.Release(); }
        report.AppendLine((write ? "captured " : "compared ") + compared + " chunks" + (write ? "" : ", " + wrong + " differ from the capture; in parts " + off + " of " + pixels + " pixels are off by more than 2 steps, " + far + " by more than 16, at most " + worst));
        File.WriteAllText(Path.Combine(directory, write ? "capture.txt" : "compare.txt"), report.ToString()); return report.ToString();
    }

    // A chunk with its border, put together from its parts as PNGroundView does.
    private static Color32[] Parts(PNGroundBaker baker, int cx, int cz, RenderTexture canvas)
    {
        int rim = PNGroundView.PictureBorder, side = baker.ChunkPixels.width + 2 * rim, border = baker.PartBorder; var all = new Color32[side * side]; var previous = RenderTexture.active; var t = new Texture2D(canvas.width, canvas.height, TextureFormat.RGBA32, false);
        try
        {
            for (int pz = 0; pz < baker.Parts.PerSide; pz++) for (int px = 0; px < baker.Parts.PerSide; px++)
            {
                baker.BakePart(cx, cz, px, pz, canvas); RenderTexture.active = canvas; t.ReadPixels(new Rect(0, 0, canvas.width, canvas.height), 0, 0, false); var from = t.GetPixels32();
                var (x0, x1) = baker.Parts.Shown(px, rim); var (z0, z1) = baker.Parts.Shown(pz, rim);
                for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) all[(z + rim) * side + x + rim] = from[(border + z - pz * baker.Parts.Pixels) * canvas.width + border + x - px * baker.Parts.Pixels];
            }
        }
        finally { RenderTexture.active = previous; UnityEngine.Object.DestroyImmediate(t); }
        return all;
    }
    private static void Wait(RenderTexture drawn) { var previous = RenderTexture.active; RenderTexture.active = drawn; var t = new Texture2D(1, 1, TextureFormat.RGBA32, false); t.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false); RenderTexture.active = previous; UnityEngine.Object.DestroyImmediate(t); }
    private static void Marks(Color32[] pixels, int side, string path) { var t = new Texture2D(side, side, TextureFormat.RGBA32, false); t.SetPixels32(pixels); File.WriteAllBytes(path, t.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(t); }
    private static Color32[] Read(RenderTexture from, RectInt chunk, int border)
    {
        var previous = RenderTexture.active; RenderTexture.active = from; int side = chunk.width + 2 * border; var t = new Texture2D(side, side, TextureFormat.RGBA32, false);
        try { t.ReadPixels(new Rect(chunk.x - border, chunk.y - border, side, side), 0, 0, false); t.Apply(false); return t.GetPixels32(); }
        finally { RenderTexture.active = previous; UnityEngine.Object.DestroyImmediate(t); }
    }
    private static byte[] Bytes(Color32[] pixels) { var bytes = new byte[pixels.Length * 4]; for (int i = 0; i < pixels.Length; i++) { bytes[i * 4] = pixels[i].r; bytes[i * 4 + 1] = pixels[i].g; bytes[i * 4 + 2] = pixels[i].b; bytes[i * 4 + 3] = pixels[i].a; } return bytes; }

    private static IEnumerable<Stage> Stages(EveRegistryHub hub)
    {
        var definitions = hub.Get<PNGroundDefinition>().Snapshot().Values.Where(x => x.Look != null).ToList(); var baked = definitions.Where(x => x.Look.Drawn == null).Select(x => x.Id.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var all = definitions.Select(x => x.Id.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToList(); var shapes = PNGroundValidation.RegisteredShapes(hub).Select(x => x.shape).ToList();
        var demo = new PNGridWorldData(new PNGridWorldDescriptor(64, 64, .5f, "project_n:ground_bake_preview", 7), all);
        PNGroundBakePreview.Layout(demo, name => (ushort)demo.GroundIndexOf("project_n:" + name), name => ShapeOf(demo, hub.GroundShapes().Get(EveId.Parse("project_n:shape." + name)).Geometry));
        yield return new Stage { Name = "demo", Data = demo, Chunks = { (0, 0), (1, 0), (0, 1), (1, 1) } };
        foreach (var (name, side, size, ids) in new[] { ("mixed", 96, .5f, baked), ("drawn", 96, .5f, all), ("mixed_far", 2048, .5f, baked), ("drawn_far", 2048, .5f, all), ("end", PNGridWorldLimits.MaxCells, PNGridWorldLimits.MaxCellSize, baked) })
        {
            var data = new PNGridWorldData(new PNGridWorldDescriptor(side, side, size, "project_n:ground_parts_" + name, 23), ids); Mix(data, shapes, data.GroundColumns - Cells, name.Length * 7 + 5);
            int last = data.ChunksX - 1; yield return new Stage { Name = name, Data = data, Chunks = size > .5f ? new List<(int, int)> { (last, last) } : new List<(int, int)> { (last - 2, last - 2), (last - 1, last - 2), (last - 1, last - 1), (last, last - 1) } };
        }
    }
    private static int ShapeOf(PNGridWorldData data, PNGroundShape shape) { int i = data.ShapeIndexOf(shape.Id); return i >= 0 ? i : data.AddShape(shape); }

    // Patches of materials in up to four layers, random shapes on their cells, a few pinned surfaces, turned shapes and holes, from ground cell (at, at) on.
    private static void Mix(PNGridWorldData data, List<PNGroundShape> shapes, int at, int seed)
    {
        var random = new System.Random(seed); int kinds = data.Palette.Count;
        for (int z = 0; z < Cells; z++) for (int x = 0; x < Cells; x++)
        {
            var stack = new List<PNGroundLayer> { PNGroundLayer.Square((ushort)(PNGroundSeed.Hash(seed, x / 7, z / 6, 0) % (uint)kinds)) };
            for (int i = 1; i < 4; i++) { if (PNGroundSeed.Hash(seed, x / (2 + i), z / 3, i) % 100 >= 62) break; stack.Add(PNGroundLayer.Square((ushort)(PNGroundSeed.Hash(seed, x / (2 + i), z / 3, 10 + i) % (uint)kinds))); }
            if (random.Next(60) == 0) stack.Clear(); data.SetStack(at + x, at + z, stack);
        }
        int shaped = 0, surfaced = 0;
        for (int n = 0; n < 900; n++)
        {
            int x = at + random.Next(Cells), z = at + random.Next(Cells), count = data.LayerCount(x, z); if (count < 2) continue; int i = 1 + random.Next(count - 1);
            if (n % 5 == 0) { var look = data.Layer(x, z, i); try { data.SetSurface(x, z, i, 1 + random.Next(2)); surfaced++; } catch (Exception) { } continue; }
            var shape = shapes[random.Next(shapes.Count)]; int index = ShapeOf(data, shape); bool pinned = random.Next(3) == 0; try { data.SetShape(x, z, i, index, pinned ? random.Next(shape.Variants) : 0, pinned); shaped++; } catch (Exception) { }
        }
        if (shaped < 100 || surfaced < 10) throw new InvalidOperationException("The random ground came out plain (" + shaped + " shapes, " + surfaced + " surfaces).");
    }
}
#endif
