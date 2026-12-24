#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: The ground bake (Docs/GroundSurfacePlan.md 5.1-5.5; GS4 draft, Edit Mode only until the look is approved; GS5 puts it in the game). Builds the picture of one chunk on a canvas that reaches
//     `BorderCells` ground cells into the neighbours (edges that spill over, the paper shadow, clusters across the boundary), GPU to GPU with Hidden/PN/GroundBake:
//     layers bottom up; within one layer index the materials by `order`, then id; for each (index, material): (1) mask from the canonical polygons (PNGroundTriangles), (2) blur, (3) edge + surfaces
//     (pass 2), (4) ink of the material (PNInkBake.BakeInto), (5) paper shadow onto what is under it and (6) composite (pass 3). Same seed, same picture.
//     Mode `drawn` (GS6, PNGroundDrawn): `frames` draws each shape's frame from the material's atlas over its footprint (cells with no frame go through the baked steps (1)-(3)); `strokes` fills the
//     inside from the surfaces with a hard edge and lays the edge strips along the region's outline (PNGroundDrawnGeometry.OutlineOf); both then get (4)-(6) like `baked`.
//     A custom shader, not VFX: All In 1 cannot compose per-chunk polygon masks.
//     The game draws a chunk in PARTS (PNGroundParts, BakePart), each on a small canvas with PartBorder pixels around it: as far as anything beside a pixel changes it (ReachPixels). A part shows what the whole
//     canvas (Bake: tools, checks) shows there, to a step or two of a colour channel (Docs/PlaceablePagesPlan.md 16; PNGroundPartsReview).
// VI: Bộ nướng ảnh nền một chunk (bản nháp GS4): từng lớp từ dưới lên, mỗi (lớp, vật liệu): mặt nạ đa giác, làm mềm, mép + bề mặt, mực, bóng giấy, ghép. Toàn bộ trên GPU.
public sealed class PNGroundBaker : IDisposable
{
    public const int BorderCells = 3;
    public const int OutlineCells = BorderCells + 2; // ground cells around a chunk the outline of a drawn material is taken over
    public const int PictureBorder = 8;              // pixels of its neighbours the picture of a chunk also holds (PNGroundView)
    public const float ReferencePixelsPerMetre = 32f, TileMetres = 16f;   // ReferencePixelsPerMetre: the density the ink stroke width (InkReference) is stated at
    // The texel density the user chose (2026-12-07, GS4 review): 64 px/m on PC (chunk 1024 px); 16 px/m is the phone value to measure in GS5.
    public const float PcPixelsPerMetre = 64f, PhonePixelsPerMetre = 16f;

    // What the bake needs of one material: its definition (look), its surfaces as one texture array (same size), and its ink.
    public sealed class Look : IDisposable
    {
        public PNGroundDefinition Definition;
        public Texture2DArray Surfaces;
        public bool HasInk;
        public PNInkBake.Preset Ink;
        public float InkScale = 1;
        public int Seed;
        public bool OwnsSurfaces;
        // Mode drawn (GS6). Frames: the atlas, each frame's uv rectangle (in FrameList order; zero = outside the atlas, unusable) and the frames by key. Strokes: the three pictures and how many metres
        // of edge one straight picture covers (its width/height times the strokes width).
        public Texture2D Atlas, StrokeStraight, StrokeConvex, StrokeConcave;
        public Rect[] FrameUv;
        public Dictionary<(string, int, int), List<int>> FrameIndex;
        public float StrokeTile;
        public int UnusableFrames;
        public bool IsFrames => Atlas != null && FrameIndex != null;
        public bool IsStrokes => StrokeStraight != null;
        public void Dispose()
        {
            if (OwnsSurfaces && Surfaces != null) Kill(Surfaces); Surfaces = null;
            Kill(Atlas); Kill(StrokeStraight); Kill(StrokeConvex); Kill(StrokeConcave); Atlas = StrokeStraight = StrokeConvex = StrokeConcave = null;
        }

        // Builds a look of `hub` (where the ink's pattern is) from a definition with a `look` block, its ink (or null) and a loader of its surface pictures (all the same size, RGBA). `maxSize` (> 0) halves the pictures (box filter)
        // until they fit: the game asks for TileMetres x its density (1024 px on PC, 256 on a phone), so a picture never holds more detail than the bake can show. `keepReadable` false frees the CPU copy.
        // `drawnImage` (default: `image`) loads the drawn pictures, which `extends` may take from another pack than the surfaces.
        public static Look Create(EveRegistryHub hub, PNGroundDefinition definition, PNInkDefinition ink, Func<string, Texture2D> image, int maxSize = 0, bool keepReadable = true, Func<string, Texture2D> drawnImage = null)
        {
            if (definition?.Look == null) throw new ArgumentException("Ground " + definition?.Id + " has no look.");
            var surfaces = definition.Look.Surfaces;
            Texture2D first = null; var pictures = new Texture2D[surfaces.Count];
            for (int i = 0; i < surfaces.Count; i++)
            {
                pictures[i] = image(surfaces[i].Image) ?? throw new InvalidOperationException("Ground " + definition.Id + ": surface " + surfaces[i].Image + " has no picture.");
                if (first == null) first = pictures[i];
                else if (pictures[i].width != first.width || pictures[i].height != first.height) throw new InvalidOperationException("Ground " + definition.Id + ": the surfaces of one material are the same size (" + surfaces[i].Image + ").");
            }
            int width = first.width, height = first.height, halvings = 0;
            while (maxSize > 0 && Math.Max(width, height) > maxSize && width % 2 == 0 && height % 2 == 0 && width > 1 && height > 1) { width /= 2; height /= 2; halvings++; }
            var array = new Texture2DArray(width, height, surfaces.Count, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
            for (int i = 0; i < pictures.Length; i++)
            {
                var pixels = pictures[i].GetPixels32(); int w = first.width, h = first.height;
                for (int k = 0; k < halvings; k++) { pixels = Half(pixels, w, h); w /= 2; h /= 2; }
                array.SetPixels32(pixels, i, 0);
            }
            array.Apply(true, !keepReadable);
            var look = new Look { Definition = definition, Surfaces = array, OwnsSurfaces = true, Seed = StableSeed(definition.Id.ToString()) };
            try { LoadDrawn(look, definition.Look.Drawn, drawnImage ?? image, maxSize > 0 ? maxSize / TileMetres : 0, keepReadable); }
            catch { look.Dispose(); throw; }
            if (ink != null) { look.HasInk = true; look.InkScale = (float)ink.Value("scale"); look.Ink = PNInkBake.PresetOf(hub, ink); }
            return look;
        }

        // The drawn pictures (GS6), halved while they hold more than twice the detail the bake shows (`density` px/m; 0 = keep).
        private static void LoadDrawn(Look look, PNGroundDrawn drawn, Func<string, Texture2D> image, float density, bool keepReadable)
        {
            if (drawn == null) return;
            if (drawn.Kind == PNGroundDrawn.Frames)
            {
                var source = image(drawn.Atlas) ?? throw new InvalidOperationException("Ground " + look.Definition.Id + ": atlas " + drawn.Atlas + " has no picture.");
                int width = source.width, height = source.height;
                // The atlas density from its smallest frame (a one-cell frame spans 2 m plus the margin on both sides).
                double artDensity = drawn.FrameList.Min(f => f.Width) / (PNGridWorldLimits.GroundMeters + 2 * drawn.Margin);
                look.Atlas = Copy(source, Halvings(artDensity, density, width, height), keepReadable, TextureWrapMode.Clamp, TextureWrapMode.Clamp);
                look.FrameUv = new Rect[drawn.FrameList.Count]; look.FrameIndex = new Dictionary<(string, int, int), List<int>>();
                for (int i = 0; i < drawn.FrameList.Count; i++)
                {
                    var f = drawn.FrameList[i];
                    if (f.X + f.Width > width || f.Y + f.Height > height) { look.UnusableFrames++; continue; }
                    look.FrameUv[i] = new Rect((float)f.X / width, 1f - (float)(f.Y + f.Height) / height, (float)f.Width / width, (float)f.Height / height);
                    if (!look.FrameIndex.TryGetValue(f.Key, out var list)) look.FrameIndex[f.Key] = list = new List<int>();
                    list.Add(i);
                }
            }
            else
            {
                Texture2D Load(string path) => image(path) ?? throw new InvalidOperationException("Ground " + look.Definition.Id + ": stroke " + path + " has no picture.");
                var straight = Load(drawn.Straight); var convex = Load(drawn.Convex); var concave = Load(drawn.Concave);
                double artDensity = straight.height / drawn.Width;
                look.StrokeStraight = Copy(straight, Halvings(artDensity, density, straight.width, straight.height), keepReadable, TextureWrapMode.Repeat, TextureWrapMode.Clamp);
                look.StrokeConvex = Copy(convex, Halvings(convex.height / drawn.Width, density, convex.width, convex.height), keepReadable, TextureWrapMode.Clamp, TextureWrapMode.Clamp);
                look.StrokeConcave = Copy(concave, Halvings(concave.height / drawn.Width, density, concave.width, concave.height), keepReadable, TextureWrapMode.Clamp, TextureWrapMode.Clamp);
                look.StrokeTile = (float)(drawn.Width * straight.width / straight.height);
            }
        }
        private static int Halvings(double artDensity, float density, int width, int height)
        {
            int n = 0;
            while (density > 0 && artDensity / 2 >= density && width % 2 == 0 && height % 2 == 0 && width > 2 && height > 2) { artDensity /= 2; width /= 2; height /= 2; n++; }
            return n;
        }
        private static Texture2D Copy(Texture2D source, int halvings, bool keepReadable, TextureWrapMode u, TextureWrapMode v)
        {
            var pixels = source.GetPixels32(); int w = source.width, h = source.height;
            for (int k = 0; k < halvings; k++) { pixels = Half(pixels, w, h); w /= 2; h /= 2; }
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, wrapModeU = u, wrapModeV = v, filterMode = FilterMode.Bilinear };
            texture.SetPixels32(pixels); texture.Apply(false, !keepReadable);
            return texture;
        }

        // A 2 x 2 box filter (deterministic, same on every machine).
        private static Color32[] Half(Color32[] source, int width, int height)
        {
            int w = width / 2, h = height / 2; var result = new Color32[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                var a = source[(2 * y) * width + 2 * x]; var b = source[(2 * y) * width + 2 * x + 1]; var c = source[(2 * y + 1) * width + 2 * x]; var d = source[(2 * y + 1) * width + 2 * x + 1];
                result[y * w + x] = new Color32((byte)((a.r + b.r + c.r + d.r + 2) >> 2), (byte)((a.g + b.g + c.g + d.g + 2) >> 2), (byte)((a.b + b.b + c.b + d.b + 2) >> 2), (byte)((a.a + b.a + c.a + d.a + 2) >> 2));
            }
            return result;
        }
    }

    // The map's surface weights (Docs/GroundSurfacePlan.md 4.6; PNGridMapMeta.SurfaceWeights): material id -> picture -> weight. A picture the map does not list keeps the material's weight.
    public IReadOnlyDictionary<string, SortedDictionary<string, double>> SurfaceWeights { get; set; }

    // Bake options (the draft compares variants of these).
    public bool InkEnabled = true;
    public bool ShadowEnabled = true;
    public float InkReference = 2f;           // texels per reference screen pixel at 32 px/m, times the ink's `scale` (density-independent stroke width in metres)
    public float ShadowOffsetMetres = .09f, ShadowBlurMetres = .05f, ShadowStrength = .45f;
    public float ColourVariation = .10f;
    public float HatchMultiplier = 1f;        // draft comparison: scales the ink's hatching
    // The map tool's layer and material hiding: null = draw everything (the game); false for (layer index, material) leaves that layer of that material out of the picture.
    public Func<int, ushort, bool> Draws;

    public PNGridWorldData Data { get; }
    public float PixelsPerMetre { get; }
    public float CanvasMetres { get; }
    public int CanvasPixels { get; }
    public int LastGroups { get; private set; }
    public long LastWork { get; private set; }       // what the last call costs the card: for every layer drawn its pixels, and LayerWork for its dozen of draws
    private const int LayerWork = 60000;
    public double LastMilliseconds { get; private set; }

    private readonly Func<ushort, Look> lookOf;
    private readonly float groundMetres;
    private Material material;
    private Mesh mesh, drawnMesh;
    private Texture2D pins, partPins;
    private readonly List<Vector2> uvs = new List<Vector2>();
    private readonly List<Color> colours = new List<Color>();
    // Drawn statistics of the last Bake (GS6): frames drawn, cells that fell back to baked, edge strips and corners.
    public int LastFrames { get; private set; }
    public int LastFallbackCells { get; private set; }
    public int LastStrips { get; private set; }
    public int LastCorners { get; private set; }
    private readonly List<Vector3> vertices = new List<Vector3>();
    private readonly List<int> triangles = new List<int>();
    private readonly List<int> scratch = new List<int>();
    private readonly Dictionary<(PNGroundShape, int, int), int[]> triangleCache = new Dictionary<(PNGroundShape, int, int), int[]>();

    public PNGroundBaker(PNGridWorldData data, Func<ushort, Look> lookOf, float pixelsPerMetre)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        this.lookOf = lookOf ?? throw new ArgumentNullException(nameof(lookOf));
        if (!(pixelsPerMetre >= 4 && pixelsPerMetre <= 256)) throw new ArgumentOutOfRangeException(nameof(pixelsPerMetre));
        PixelsPerMetre = pixelsPerMetre;
        groundMetres = data.CellSize * data.GroundFactor;
        CanvasMetres = (data.GroundPerChunk + 2 * BorderCells) * groundMetres;
        CanvasPixels = Mathf.RoundToInt(CanvasMetres * pixelsPerMetre); Parts = new PNGroundParts(ChunkPixels.width);
        var shader = Resources.Load<Shader>("PNGroundBake"); if (shader == null) shader = Shader.Find("Hidden/PN/GroundBake");
        if (shader == null || !shader.isSupported) throw new InvalidOperationException("Shader Hidden/PN/GroundBake is missing or unsupported.");
        material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "ground bake mask", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        drawnMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "ground bake drawn", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        int pinCells = data.GroundPerChunk + 2 * BorderCells;
        pins = new Texture2D(pinCells, pinCells, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
    }

    // ---- what one call draws ----
    // A square of the ground: where it starts, its size, the ground cells that may show in it, and the chunk it belongs to.
    private struct Area { public Vector2 Origin; public float Metres; public int Pixels, X, Z, Span, ChunkX, ChunkZ; }
    private Area area;
    public PNGroundParts Parts { get; }
    private int borderFor = -1, partBorder;
    // Pixels around a part on its canvas.
    public int PartBorder { get { if (borderFor != Data.Palette.Count) { borderFor = Data.Palette.Count; partBorder = (ReachPixels() + PictureBorder + 7) / 8 * 8; } return partBorder; } }
    public int PartCanvasPixels => Parts.Pixels + 2 * PartBorder;
    // How many pixels away something can still change a pixel, by the materials of this world: the softened edge (its blur ends at overlap + noise + soften), the strokes of an edge, the ink (wobble, outline or
    // the looks around a pixel, the loose line; PNInkCore.hlsl) and the paper shadow, one after the other.
    public int ReachPixels()
    {
        float most = 0;
        for (int m = 0; m < Data.Palette.Count; m++)
        {
            var look = lookOf((ushort)m); if (look == null) continue; var l = look.Definition.Look; float edge = Mathf.Max((float)(l.Overlap + l.Noise + l.Soften) * PixelsPerMetre, 3) + 1, ink = 0;
            if (look.IsStrokes) edge = (float)l.Drawn.Width * .71f * PixelsPerMetre + 1;   // a corner stroke lies across its corner
            if (look.HasInk) { float s = InkReference * look.InkScale * PixelsPerMetre / ReferencePixelsPerMetre; ink = look.Ink.Wobble * look.Ink.Drawn * s + Mathf.Max(Mathf.Min(look.Ink.Outline * 2.2f * s, 10), 1.6f * s, Mathf.Min(2 * s, 10) + .55f * s) + 1; }
            most = Mathf.Max(most, edge + ink);
        }
        return Mathf.CeilToInt(most + (ShadowOffsetMetres * 1.4f + ShadowBlurMetres) * PixelsPerMetre + 1);
    }
    private Area Whole(int cx, int cz) => new Area { Origin = CanvasOrigin(cx, cz), Metres = CanvasMetres, Pixels = CanvasPixels, X = cx * Data.GroundPerChunk - BorderCells, Z = cz * Data.GroundPerChunk - BorderCells, Span = Data.GroundPerChunk + 2 * BorderCells, ChunkX = cx, ChunkZ = cz };
    private Area Part(int cx, int cz, int px, int pz)
    {
        int cell = Mathf.RoundToInt(groundMetres * PixelsPerMetre), size = PartCanvasPixels, x = cx * Parts.ChunkPixels + px * Parts.Pixels - PartBorder, z = cz * Parts.ChunkPixels + pz * Parts.Pixels - PartBorder;
        // one cell more on every side: the frames of a drawn material reach out of their cell, a pinned surface colours the cells beside it
        return new Area { Origin = new Vector2(x / PixelsPerMetre, z / PixelsPerMetre), Metres = size / PixelsPerMetre, Pixels = size, X = Mathf.FloorToInt((float)x / cell) - 1, Z = Mathf.FloorToInt((float)z / cell) - 1, Span = (size + cell - 1) / cell + 3, ChunkX = cx, ChunkZ = cz };
    }
    // Draws part (px, pz) of chunk (cx, cz) into `target` (PartCanvasPixels square, ARGB32 sRGB); the part itself starts PartBorder pixels in.
    public void BakePart(int cx, int cz, int px, int pz, RenderTexture target) => Draw(Part(cx, cz, px, pz), target);

    // The canvas of chunk (cx, cz) starts BorderCells ground cells before the chunk; the chunk itself is the middle (GroundPerChunk cells).
    public Vector2 CanvasOrigin(int cx, int cz) => new Vector2((cx * Data.GroundPerChunk - BorderCells) * groundMetres, (cz * Data.GroundPerChunk - BorderCells) * groundMetres);
    public RectInt ChunkPixels => new RectInt(Mathf.RoundToInt(BorderCells * groundMetres * PixelsPerMetre), Mathf.RoundToInt(BorderCells * groundMetres * PixelsPerMetre),
        Mathf.RoundToInt(Data.GroundPerChunk * groundMetres * PixelsPerMetre), Mathf.RoundToInt(Data.GroundPerChunk * groundMetres * PixelsPerMetre));

    // Bakes chunk (cx, cz) into `target` (CanvasPixels square, ARGB32 sRGB): straight colour, alpha 0 where no ground (void).
    public void Bake(int cx, int cz, RenderTexture target) => Draw(Whole(cx, cz), target);

    private void Draw(Area at, RenderTexture target)
    {
        if (target == null || target.width != at.Pixels || target.height != at.Pixels) throw new ArgumentException("The target is " + at.Pixels + " px square.");
        var clock = System.Diagnostics.Stopwatch.StartNew(); area = at;
        int size = at.Pixels, g0x = at.X, g0z = at.Z, span = at.Span; var origin = at.Origin;
        var colour = new RenderTextureDescriptor(size, size, RenderTextureFormat.ARGB32, 0) { sRGB = true };
        var maskDescriptor = new RenderTextureDescriptor(size, size, RenderTextureFormat.RHalf, 0) { msaaSamples = 4 };
        var plain = new RenderTextureDescriptor(size, size, RenderTextureFormat.RHalf, 0);
        var accumA = RenderTexture.GetTemporary(colour); var accumB = RenderTexture.GetTemporary(colour);
        var layer = RenderTexture.GetTemporary(colour); var inked = RenderTexture.GetTemporary(colour);
        var mask = RenderTexture.GetTemporary(maskDescriptor); var blurA = RenderTexture.GetTemporary(plain); var blurB = RenderTexture.GetTemporary(plain);
        var drawnRt = RenderTexture.GetTemporary(colour); var merged = RenderTexture.GetTemporary(colour);
        foreach (var rt in new[] { accumA, accumB, layer, inked, blurA, blurB, drawnRt, merged }) { rt.wrapMode = TextureWrapMode.Clamp; rt.filterMode = FilterMode.Bilinear; }
        var previous = RenderTexture.active; int groups = 0;
        // A camera left current (the Scene view's, in the Editor) gives DrawMeshNow its own viewport, which squashes the masks: none while baking.
        var current = Camera.current; if (current != null) Camera.SetupCurrent(null);
        LastFrames = LastFallbackCells = LastStrips = LastCorners = 0;
        try
        {
            Clear(accumA, Color.clear);
            for (int index = 0; index < PNGroundLimits.MaxLayers; index++)
            {
                // The materials on this layer index inside the canvas, by order then id.
                var present = new HashSet<ushort>();
                for (int gz = Math.Max(0, g0z); gz < Math.Min(Data.GroundRows, g0z + span); gz++)
                    for (int gx = Math.Max(0, g0x); gx < Math.Min(Data.GroundColumns, g0x + span); gx++)
                        if (Data.LayerCount(gx, gz) > index) present.Add(Data.Layer(gx, gz, index).Material);
                if (present.Count == 0) break;
                var order = new List<(ushort material, Look look)>();
                foreach (var m in present) { if (Draws != null && !Draws(index, m)) continue; var look = lookOf(m); if (look != null) order.Add((m, look)); }
                order.Sort((a, b) => a.look.Definition.Order != b.look.Definition.Order ? a.look.Definition.Order.CompareTo(b.look.Definition.Order) : string.CompareOrdinal(a.look.Definition.Id.ToString(), b.look.Definition.Id.ToString()));
                foreach (var (m, look) in order)
                {
                    var l = look.Definition.Look;
                    if (look.IsFrames)
                    {
                        // Frames: each shape gets the frame of its key (a pinned surface's frame first); shapes without one go through the baked steps underneath.
                        var placements = PNGroundDrawnGeometry.Placements(Data, index, m, g0x, g0z, g0x + span, g0z + span);
                        if (placements.Count == 0) continue;
                        placements.Sort((a, b) => a.Az != b.Az ? a.Az.CompareTo(b.Az) : a.Ax.CompareTo(b.Ax));   // whose margin lies over whose does not depend on what else is drawn
                        var fallback = new HashSet<(int, int)>(); var chosen = new List<(PNGroundDrawnGeometry.Placement place, int frame)>();
                        foreach (var place in placements)
                        {
                            int frame = PickFrame(look, place, index);
                            if (frame < 0) fallback.Add((place.Ax, place.Az)); else chosen.Add((place, frame));
                        }
                        groups++;
                        if (fallback.Count > 0 && BuildMask(index, m, g0x, g0z, span, origin, fallback)) { BakedLayer(look, index, m, g0x, g0z, span, origin, layer, false, mask, blurA, blurB); LastFallbackCells += fallback.Count; }
                        else Clear(layer, Color.clear);
                        if (chosen.Count > 0)
                        {
                            FrameMesh(look, chosen, origin);
                            DrawOver(layer, merged, drawnRt, look.Atlas); (layer, merged) = (merged, layer);
                            LastFrames += chosen.Count;
                        }
                    }
                    else
                    {
                        if (!BuildMask(index, m, g0x, g0z, span, origin, null)) continue;
                        groups++;
                        BakedLayer(look, index, m, g0x, g0z, span, origin, layer, look.IsStrokes, mask, blurA, blurB);
                        if (look.IsStrokes)
                        {
                            // Strokes: the edge strips along the outline, the corners over them.
                            var outline = OutlineAround(index, m);
                            Clear(drawnRt, Color.clear);
                            if (StripMesh(look, outline, origin)) DrawInto(drawnRt, look.StrokeStraight);
                            if (CornerMesh(look, outline, origin, true)) DrawInto(drawnRt, look.StrokeConvex);
                            if (CornerMesh(look, outline, origin, false)) DrawInto(drawnRt, look.StrokeConcave);
                            Over(layer, drawnRt, merged); (layer, merged) = (merged, layer);
                        }
                    }
                    // (4) ink
                    var over = layer;
                    if (InkEnabled && look.HasInk)
                    {
                        var preset = look.Ink; preset.Hatch *= HatchMultiplier;
                        PNInkBake.BakeInto(layer, inked, preset, InkReference * look.InkScale * PixelsPerMetre / ReferencePixelsPerMetre, origin * PixelsPerMetre, far: true);   // world-anchored marks: chunks join
                        over = inked;
                    }
                    // (5) paper shadow + (6) composite
                    material.SetTexture("_Layer", over);
                    material.SetVector("_ShadowOffset", new Vector2(ShadowOffsetMetres, -ShadowOffsetMetres * 1.4f) / at.Metres);
                    material.SetFloat("_ShadowBlur", ShadowBlurMetres / at.Metres);
                    material.SetFloat("_ShadowStrength", ShadowEnabled ? (float)l.Shadow * ShadowStrength : 0);
                    Graphics.Blit(accumA, accumB, material, 3);
                    (accumA, accumB) = (accumB, accumA);
                }
            }
            Graphics.Blit(accumA, target);
        }
        finally
        {
            if (current != null) Camera.SetupCurrent(current);
            RenderTexture.active = previous;
            foreach (var rt in new[] { accumA, accumB, layer, inked, mask, blurA, blurB, drawnRt, merged }) RenderTexture.ReleaseTemporary(rt);
        }
        LastGroups = groups; LastWork = ((long)size * size + LayerWork) * Math.Max(1, groups); LastMilliseconds = clock.Elapsed.TotalMilliseconds;
    }

    // The outline of a material's region around the chunk being drawn, two cells wider than the whole canvas so a strip near its border is whole: the same for every part, because where a chain starts decides
    // how its strips run on. Kept until another chunk is drawn or the cells change.
    private readonly Dictionary<(int, ushort), PNGroundDrawnGeometry.Outline> outlines = new Dictionary<(int, ushort), PNGroundDrawnGeometry.Outline>();
    private (int, int, long) outlinesOf = (-1, -1, 0);
    private PNGroundDrawnGeometry.Outline OutlineAround(int index, ushort m)
    {
        long versions = 0; for (int z = Math.Max(0, area.ChunkZ - 1); z <= Math.Min(Data.ChunksZ - 1, area.ChunkZ + 1); z++) for (int x = Math.Max(0, area.ChunkX - 1); x <= Math.Min(Data.ChunksX - 1, area.ChunkX + 1); x++) versions += Data.ChunkVersion(x, z);
        if (outlinesOf != (area.ChunkX, area.ChunkZ, versions)) { outlines.Clear(); outlinesOf = (area.ChunkX, area.ChunkZ, versions); }
        if (outlines.TryGetValue((index, m), out var outline)) return outline;
        int around = OutlineCells, x0 = area.ChunkX * Data.GroundPerChunk, z0 = area.ChunkZ * Data.GroundPerChunk, side = Data.GroundPerChunk;
        return outlines[(index, m)] = PNGroundDrawnGeometry.OutlineOf(Data, index, m, x0 - around, z0 - around, x0 + side + around, z0 + side + around);
    }

    // Steps (1)-(3) of a material into `target`: mask (already built in `mesh`), blur, edge + surfaces. `hardEdge` (strokes): no blur, overlap or noise, the edge stays on the polygons.
    private void BakedLayer(Look look, int index, ushort m, int g0x, int g0z, int span, Vector2 origin, RenderTexture target, bool hardEdge, RenderTexture mask, RenderTexture blurA, RenderTexture blurB)
    {
        var l = look.Definition.Look;
        {
            // (1) mask
            RenderTexture.active = mask; GL.Clear(false, true, Color.clear);
            material.SetPass(0); GL.PushMatrix(); GL.LoadOrtho(); Graphics.DrawMeshNow(mesh, Matrix4x4.identity); GL.PopMatrix();
            // (2) blur: wide enough that the signed distance reaches overlap + noise + soften (none for a hard edge: the pass copies)
            float sigma = hardEdge ? 0f : Mathf.Max((float)(l.Overlap + l.Noise + l.Soften) / 3f * PixelsPerMetre, 1f);
            material.SetFloat("_Sigma", sigma);
            material.SetVector("_Direction", new Vector2(1, 0)); Graphics.Blit(mask, blurA, material, 1);
            material.SetVector("_Direction", new Vector2(0, 1)); Graphics.Blit(blurA, blurB, material, 1);
            // (3) edge + surfaces
            FillPins(index, m, g0x, g0z, span);
            material.SetTexture("_Surfaces", look.Surfaces); material.SetTexture("_Pins", Pins(span));
            material.SetFloat("_Px", PixelsPerMetre); material.SetFloat("_Overlap", hardEdge ? 0 : (float)l.Overlap); material.SetFloat("_Noise", hardEdge ? 0 : (float)l.Noise); material.SetFloat("_NoiseScale", (float)l.NoiseScale);
            material.SetFloat("_Soften", hardEdge ? 0 : (float)l.Soften); material.SetFloat("_Patch", (float)l.SurfacePatch); material.SetFloat("_Blend", (float)l.SurfaceBlend); material.SetFloat("_Seed", look.Seed % 9973 + Data.Seed % 997);
            material.SetFloat("_SurfaceCount", l.Surfaces.Count); material.SetFloat("_Tile", TileMetres); material.SetFloat("_Variation", ColourVariation);
            material.SetVector("_Canvas", new Vector4(origin.x, origin.y, area.Metres, area.Metres));
            material.SetVector("_PinsCanvas", new Vector4(g0x * groundMetres, g0z * groundMetres, groundMetres, 0));
            material.SetFloatArray("_Weights", Weights(look));
            var tint = PNGroundColor.Parse(l.Tint, "tint"); material.SetColor("_Tint", new Color(tint[0] / 255f, tint[1] / 255f, tint[2] / 255f, 1));
            Graphics.Blit(blurB, target, material, 2);
        }
    }

    // The frame of a placement: frames of its pinned surface first, else surface 0; several with the same key are picked by the cell seed. -1 = none (the cell falls back to baked).
    private int PickFrame(Look look, PNGroundDrawnGeometry.Placement place, int index)
    {
        if (!look.FrameIndex.TryGetValue((place.Shape.Id, place.Exposed, place.Variant), out var list)) return -1;
        var frames = look.Definition.Look.Drawn.FrameList;
        int count = 0, any = 0;
        foreach (var i in list) { if (place.Surface != 0 && frames[i].Surface == place.Surface) count++; if (frames[i].Surface == 0) any++; }
        int want = count > 0 ? place.Surface : 0, n = count > 0 ? count : any;
        if (n == 0) return -1;
        int pick = (int)(PNGroundSeed.Hash(Data.Seed, place.Ax, place.Az, index) % (uint)n);
        foreach (var i in list) if (frames[i].Surface == want && pick-- == 0) return i;
        return -1;
    }

    // One quad per chosen frame over its footprint plus the margin, in canvas coordinates 0..1.
    private void FrameMesh(Look look, List<(PNGroundDrawnGeometry.Placement place, int frame)> chosen, Vector2 origin)
    {
        vertices.Clear(); triangles.Clear(); uvs.Clear(); colours.Clear();
        float margin = (float)look.Definition.Look.Drawn.Margin;
        foreach (var (place, frame) in chosen)
        {
            var uv = look.FrameUv[frame];
            float x0 = place.Ax * groundMetres - margin, z0 = place.Az * groundMetres - margin, x1 = (place.Ax + place.Shape.SizeX) * groundMetres + margin, z1 = (place.Az + place.Shape.SizeZ) * groundMetres + margin;
            Quad(new Vector2(x0, z0), new Vector2(x1, z0), new Vector2(x1, z1), new Vector2(x0, z1), origin, uv.xMin, uv.yMin, uv.xMax, uv.yMax, 1, 1);
        }
        drawnMesh.Clear(); drawnMesh.SetVertices(vertices); drawnMesh.SetUVs(0, uvs); drawnMesh.SetColors(colours); drawnMesh.SetTriangles(triangles, 0, false);
    }

    // The edge strips: one quad per straight run of the outline, `width` across (centred on the edge, v = 0 outside, 1 inside), u anchored in the world along the run's direction so chunks join.
    // A run that follows a gentle turn (arcs) continues the u of the run before it; a run long enough to anchor itself fades in over one width where it meets a run it does not continue, drawn over it.
    // Runs stop at a sharp corner; the corner stroke (a square centred on it) draws the turn.
    private bool StripMesh(Look look, PNGroundDrawnGeometry.Outline outline, Vector2 origin)
    {
        vertices.Clear(); triangles.Clear(); uvs.Clear(); colours.Clear();
        var drawn = look.Definition.Look.Drawn; float width = (float)drawn.Width, tile = look.StrokeTile, unit = groundMetres / PNGroundLimits.Lattice;
        float anchorLength = .75f;
        for (int c = 0; c < outline.Chains.Count; c++)
        {
            var points = outline.Chains[c]; bool closed = outline.Closed[c]; int n = points.Count, runs = closed ? n : n - 1;
            float carriedU = 0; bool carry = false;
            for (int r = 0; r < runs; r++)
            {
                var a = new Vector2((float)points[r].x, (float)points[r].z) * unit; var b = new Vector2((float)points[(r + 1) % n].x, (float)points[(r + 1) % n].z) * unit;
                var d = b - a; float length = d.magnitude; if (length <= 1e-5f) continue;
                var t = d / length;
                // The turn into this run (from the previous one) and out of it.
                float turnIn = 0, turnOut = 0;
                if (closed || r > 0) { var p = new Vector2((float)points[(r - 1 + n) % n].x, (float)points[(r - 1 + n) % n].z) * unit; turnIn = Vector2.SignedAngle(a - p, d); }
                if (closed || r < runs - 1) { var q = new Vector2((float)points[(r + 2) % n].x, (float)points[(r + 2) % n].z) * unit; turnOut = Vector2.SignedAngle(d, q - b); }
                bool sharpIn = Mathf.Abs(turnIn) > PNGroundDrawnGeometry.CornerDegrees, sharpOut = Mathf.Abs(turnOut) > PNGroundDrawnGeometry.CornerDegrees;
                bool anchored = length >= anchorLength || !carry || sharpIn;
                float u0 = anchored ? Vector2.Dot(a, t) : carriedU;
                bool fadeIn = anchored && carry && !sharpIn;     // meets a run whose u it does not continue
                // A run stops at a sharp corner (its line would cross the next run's band there); the corner stroke draws the turn.
                float start = fadeIn ? -width / 2 : 0, end = length;
                var left = new Vector2(-t.y, t.x);
                // Columns along the run: start, (fade end), end. Alpha 0 -> 1 over the fade.
                var columns = new List<(float s, float alpha)> { (start, fadeIn ? 0f : 1f) };
                if (fadeIn) columns.Add((Mathf.Min(width / 2, end), 1f));
                columns.Add((end, 1f));
                for (int k = 0; k + 1 < columns.Count; k++)
                {
                    var (s0, a0) = columns[k]; var (s1, a1) = columns[k + 1];
                    if (s1 <= s0) continue;
                    var p0 = a + t * s0; var p1 = a + t * s1;
                    Quad(p0 - left * width / 2, p1 - left * width / 2, p1 + left * width / 2, p0 + left * width / 2, origin, (u0 + s0) / tile, 0, (u0 + s1) / tile, 1, a0, a1);
                }
                LastStrips++;
                carriedU = u0 + length; carry = !sharpOut;
            }
        }
        if (triangles.Count == 0) return false;
        drawnMesh.Clear(); drawnMesh.SetVertices(vertices); drawnMesh.SetUVs(0, uvs); drawnMesh.SetColors(colours); drawnMesh.SetTriangles(triangles, 0, false);
        return true;
    }

    // The corner strokes (convex or concave): a square of the strokes width centred on the corner. Picture convention: the edge comes in from the left along the middle (v = .5) heading +u; a convex
    // corner turns it up (+v; the region is the upper-left quarter), a concave one down (-v; the region is all but the lower-left quarter). A turn other than 90 degrees rotates the square by half the
    // difference.
    public const double CornerSpriteDegrees = 60;
    private bool CornerMesh(Look look, PNGroundDrawnGeometry.Outline outline, Vector2 origin, bool convex)
    {
        vertices.Clear(); triangles.Clear(); uvs.Clear(); colours.Clear();
        float width = (float)look.Definition.Look.Drawn.Width, unit = groundMetres / PNGroundLimits.Lattice;
        foreach (var corner in outline.Corners)
        {
            if (corner.Convex != convex || Math.Abs(corner.Degrees) < CornerSpriteDegrees) continue;   // a gentler corner (a 45 degree diagonal): the two strips meet at it, no picture
            var at = new Vector2((float)corner.X, (float)corner.Z) * unit;
            float rotate = ((float)corner.Degrees - (convex ? 90f : -90f)) / 2f;
            var e1 = (Vector2)(Quaternion.Euler(0, 0, rotate) * new Vector3((float)corner.InX, (float)corner.InZ, 0)); var e2 = new Vector2(-e1.y, e1.x);
            var h1 = e1 * width / 2; var h2 = e2 * width / 2;
            Quad(at - h1 - h2, at + h1 - h2, at + h1 + h2, at - h1 + h2, origin, 0, 0, 1, 1, 1, 1);
            LastCorners++;
        }
        if (triangles.Count == 0) return false;
        drawnMesh.Clear(); drawnMesh.SetVertices(vertices); drawnMesh.SetUVs(0, uvs); drawnMesh.SetColors(colours); drawnMesh.SetTriangles(triangles, 0, false);
        return true;
    }

    // A quad (world metres, counter-clockwise from (u0, v0)) into the drawn mesh; alpha a0 on the u0 side, a1 on the u1 side.
    private void Quad(Vector2 p00, Vector2 p10, Vector2 p11, Vector2 p01, Vector2 origin, float u0, float v0, float u1, float v1, float a0, float a1)
    {
        int start = vertices.Count;
        foreach (var p in new[] { p00, p10, p11, p01 }) vertices.Add(new Vector3((p.x - origin.x) / area.Metres, (p.y - origin.y) / area.Metres, 0));
        uvs.Add(new Vector2(u0, v0)); uvs.Add(new Vector2(u1, v0)); uvs.Add(new Vector2(u1, v1)); uvs.Add(new Vector2(u0, v1));
        colours.Add(new Color(1, 1, 1, a0)); colours.Add(new Color(1, 1, 1, a1)); colours.Add(new Color(1, 1, 1, a1)); colours.Add(new Color(1, 1, 1, a0));
        triangles.Add(start); triangles.Add(start + 2); triangles.Add(start + 1); triangles.Add(start); triangles.Add(start + 3); triangles.Add(start + 2);
    }

    // Draws the drawn mesh with `texture` into `target` (premultiplied, over what is there): pass 4.
    private void DrawInto(RenderTexture target, Texture texture)
    {
        RenderTexture.active = target;
        material.SetTexture("_Art", texture);
        material.SetPass(4); GL.PushMatrix(); GL.LoadOrtho(); Graphics.DrawMeshNow(drawnMesh, Matrix4x4.identity); GL.PopMatrix();
    }
    // `drawn` (premultiplied) over `layer` (straight) into `result` (straight): pass 5.
    private void Over(RenderTexture layer, RenderTexture drawn, RenderTexture result)
    {
        material.SetTexture("_Drawn", drawn);
        Graphics.Blit(layer, result, material, 5);
    }
    private void DrawOver(RenderTexture layer, RenderTexture result, RenderTexture scratch, Texture texture)
    {
        Clear(scratch, Color.clear); DrawInto(scratch, texture); Over(layer, scratch, result);
    }

    // The normalised surface weights of a material, with the map's overrides (SurfaceWeights).
    private float[] Weights(Look look)
    {
        var l = look.Definition.Look; var w = new float[8]; double total = 0;
        SortedDictionary<string, double> map = null;
        if (SurfaceWeights != null) SurfaceWeights.TryGetValue(look.Definition.Id.ToString(), out map);
        for (int i = 0; i < l.Surfaces.Count; i++)
        {
            double v = l.Surfaces[i].Weight;
            if (map != null && map.TryGetValue(l.Surfaces[i].Image, out var o)) v = o;
            w[i] = (float)Math.Max(0, v); total += w[i];
        }
        if (!(total > 0)) { total = 0; for (int i = 0; i < l.Surfaces.Count; i++) { w[i] = (float)l.Surfaces[i].Weight; total += w[i]; } }   // a map cannot remove every surface (checked on load); be safe anyway
        for (int i = 0; i < l.Surfaces.Count; i++) w[i] = (float)(w[i] / total);
        return w;
    }

    private static void Clear(RenderTexture rt, Color c) { var previous = RenderTexture.active; RenderTexture.active = rt; GL.Clear(false, true, c); RenderTexture.active = previous; }

    // The triangles of every polygon of material `m` on layer `index` that can reach the canvas (multi-cell shapes drawn once, from their anchor), in canvas coordinates 0..1.
    // `only` (frames fallback): only the shapes anchored at these cells.
    private bool BuildMask(int index, ushort m, int g0x, int g0z, int span, Vector2 origin, HashSet<(int, int)> only)
    {
        vertices.Clear(); triangles.Clear();
        var anchors = new HashSet<(int, int)>();
        float lattice = PNGroundLimits.Lattice;
        for (int gz = Math.Max(0, g0z); gz < Math.Min(Data.GroundRows, g0z + span); gz++)
            for (int gx = Math.Max(0, g0x); gx < Math.Min(Data.GroundColumns, g0x + span); gx++)
            {
                if (Data.LayerCount(gx, gz) <= index) continue;
                var layer = Data.Layer(gx, gz, index);
                if (layer.Material != m) continue;
                int ax = gx, az = gz; PNGroundShape shape;
                if (layer.InCluster)
                {
                    if (!Data.TryClusterOf(gx, gz, index, out ax, out az, out shape)) { ax = gx; az = gz; shape = PNGroundShape.Square; }
                }
                else shape = Data.Shapes[layer.Shape];
                if (shape.IsMultiCell && !anchors.Add((ax, az))) continue;
                if (only != null && !only.Contains((ax, az))) continue;
                int variant = shape == PNGroundShape.Square ? 0 : Data.EffectiveVariant(ax, az, index);
                var polygons = shape.Polygons(variant);
                for (int p = 0; p < polygons.Count; p++)
                {
                    var polygon = polygons[p];
                    if (!triangleCache.TryGetValue((shape, variant, p), out var tri))
                    {
                        scratch.Clear(); PNGroundTriangles.Triangulate(polygon, scratch); tri = scratch.ToArray(); triangleCache[(shape, variant, p)] = tri;
                    }
                    int start = vertices.Count;
                    for (int v = 0; v < polygon.Count; v++)
                    {
                        float x = (ax + polygon.X(v) / lattice) * groundMetres, z = (az + polygon.Z(v) / lattice) * groundMetres;
                        vertices.Add(new Vector3((x - origin.x) / area.Metres, (z - origin.y) / area.Metres, 0));
                    }
                    foreach (var i in tri) triangles.Add(start + i);
                }
            }
        if (triangles.Count == 0) return false;
        mesh.Clear(); mesh.SetVertices(vertices); mesh.SetTriangles(triangles, 0, false);
        return true;
    }

    // Pinned surfaces of this (index, material) per ground cell of the canvas: value surface + 1, 0 = not pinned.
    private void FillPins(int index, ushort m, int g0x, int g0z, int span)
    {
        var pixels = new Color32[span * span];
        for (int z = 0; z < span; z++) for (int x = 0; x < span; x++)
        {
            int gx = g0x + x, gz = g0z + z;
            if (gx < 0 || gz < 0 || gx >= Data.GroundColumns || gz >= Data.GroundRows || Data.LayerCount(gx, gz) <= index) continue;
            var layer = Data.Layer(gx, gz, index);
            if (layer.Material == m && layer.Surface != 0) pixels[z * span + x] = new Color32(layer.Surface, 0, 0, 255);
        }
        var texture = Pins(span); texture.SetPixels32(pixels); texture.Apply(false);
    }
    // One texture for the cells of the whole canvas, one for those of a part.
    private Texture2D Pins(int span)
    {
        if (pins.width == span) return pins; if (partPins != null && partPins.width == span) return partPins;
        Kill(partPins); return partPins = new Texture2D(span, span, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
    }

    public static int StableSeed(string text)
    {
        unchecked { uint h = 2166136261; foreach (char c in text) { h ^= c; h *= 16777619; } return (int)(h & 0x7FFFFFFF); }
    }

    private static void Kill(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    public void Dispose() { Kill(material); Kill(mesh); Kill(drawnMesh); Kill(pins); Kill(partPins); material = null; mesh = null; drawnMesh = null; pins = partPins = null; triangleCache.Clear(); outlines.Clear(); }
}
#endif
