#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

// EN: The ground bake (Docs/GroundSurfacePlan.md 5.1-5.5; GS4 draft, Edit Mode only until the look is approved; GS5 puts it in the game). Builds the picture of one chunk on a canvas that reaches
//     `BorderCells` ground cells into the neighbours (edges that spill over, the paper shadow, clusters across the boundary), GPU to GPU with Hidden/PN/GroundBake:
//     layers bottom up; within one layer index the materials by `order`, then id; for each (index, material): (1) mask from the canonical polygons (PNGroundTriangles), (2) blur, (3) edge + surfaces
//     (pass 2), (4) ink of the material (PNInkBake.BakeInto), (5) paper shadow onto what is under it and (6) composite (pass 3). Same seed, same picture.
//     A custom shader, not VFX: All In 1 cannot compose per-chunk polygon masks.
// VI: Bộ nướng ảnh nền một chunk (bản nháp GS4): từng lớp từ dưới lên, mỗi (lớp, vật liệu): mặt nạ đa giác, làm mềm, mép + bề mặt, mực, bóng giấy, ghép. Toàn bộ trên GPU.
public sealed class PNGroundBaker : IDisposable
{
    public const int BorderCells = 3;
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
        public void Dispose() { if (OwnsSurfaces && Surfaces != null) Kill(Surfaces); Surfaces = null; }

        // Builds a look from a definition with a `look` block, its ink (or null) and a loader of its surface pictures (all the same size, RGBA). `maxSize` (> 0) halves the pictures (box filter)
        // until they fit: the game asks for TileMetres x its density (1024 px on PC, 256 on a phone), so a picture never holds more detail than the bake can show. `keepReadable` false frees the CPU copy.
        public static Look Create(PNGroundDefinition definition, PNGroundInkDefinition ink, Func<string, Texture2D> image, int maxSize = 0, bool keepReadable = true)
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
            if (ink != null)
            {
                double V(string n) => ink.Value(n);
                look.HasInk = true; look.InkScale = (float)V("scale");
                look.Ink = new PNInkBake.Preset
                {
                    Paper = (float)V("paper"), PaperScale = (float)V("paperScale"), Outline = (float)V("outline"), Sketch = (float)V("sketch"), Drawn = (float)V("drawn"), DryInk = (float)V("dryInk"),
                    Hatch = (float)V("hatch"), HatchCoverage = (float)V("hatchCoverage"), Pigment = (float)V("pigment"), Wobble = (float)V("wobble"), Loose = (float)V("loose"), DryFiber = (float)V("dryFiber"),
                    Ink = new Color32(ink.InkRed, ink.InkGreen, ink.InkBlue, ink.InkAlpha)
                };
            }
            return look;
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

    public PNGridWorldData Data { get; }
    public float PixelsPerMetre { get; }
    public float CanvasMetres { get; }
    public int CanvasPixels { get; }
    public int LastGroups { get; private set; }
    public double LastMilliseconds { get; private set; }

    private readonly Func<ushort, Look> lookOf;
    private readonly float groundMetres;
    private Material material;
    private Mesh mesh;
    private Texture2D pins;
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
        CanvasPixels = Mathf.RoundToInt(CanvasMetres * pixelsPerMetre);
        var shader = Resources.Load<Shader>("PNGroundBake"); if (shader == null) shader = Shader.Find("Hidden/PN/GroundBake");
        if (shader == null || !shader.isSupported) throw new InvalidOperationException("Shader Hidden/PN/GroundBake is missing or unsupported.");
        material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "ground bake mask", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        int pinCells = data.GroundPerChunk + 2 * BorderCells;
        pins = new Texture2D(pinCells, pinCells, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
    }

    // The canvas of chunk (cx, cz) starts BorderCells ground cells before the chunk; the chunk itself is the middle (GroundPerChunk cells).
    public Vector2 CanvasOrigin(int cx, int cz) => new Vector2((cx * Data.GroundPerChunk - BorderCells) * groundMetres, (cz * Data.GroundPerChunk - BorderCells) * groundMetres);
    public RectInt ChunkPixels => new RectInt(Mathf.RoundToInt(BorderCells * groundMetres * PixelsPerMetre), Mathf.RoundToInt(BorderCells * groundMetres * PixelsPerMetre),
        Mathf.RoundToInt(Data.GroundPerChunk * groundMetres * PixelsPerMetre), Mathf.RoundToInt(Data.GroundPerChunk * groundMetres * PixelsPerMetre));

    // Bakes chunk (cx, cz) into `target` (CanvasPixels square, ARGB32 sRGB): straight colour, alpha 0 where no ground (void).
    public void Bake(int cx, int cz, RenderTexture target)
    {
        if (target == null || target.width != CanvasPixels || target.height != CanvasPixels) throw new ArgumentException("The target is " + CanvasPixels + " px square.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int size = CanvasPixels; var origin = CanvasOrigin(cx, cz);
        int g0x = cx * Data.GroundPerChunk - BorderCells, g0z = cz * Data.GroundPerChunk - BorderCells, span = Data.GroundPerChunk + 2 * BorderCells;
        var colour = new RenderTextureDescriptor(size, size, RenderTextureFormat.ARGB32, 0) { sRGB = true };
        var maskDescriptor = new RenderTextureDescriptor(size, size, RenderTextureFormat.RHalf, 0) { msaaSamples = 4 };
        var plain = new RenderTextureDescriptor(size, size, RenderTextureFormat.RHalf, 0);
        var accumA = RenderTexture.GetTemporary(colour); var accumB = RenderTexture.GetTemporary(colour);
        var layer = RenderTexture.GetTemporary(colour); var inked = RenderTexture.GetTemporary(colour);
        var mask = RenderTexture.GetTemporary(maskDescriptor); var blurA = RenderTexture.GetTemporary(plain); var blurB = RenderTexture.GetTemporary(plain);
        foreach (var rt in new[] { accumA, accumB, layer, inked, blurA, blurB }) { rt.wrapMode = TextureWrapMode.Clamp; rt.filterMode = FilterMode.Bilinear; }
        var previous = RenderTexture.active; int groups = 0;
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
                foreach (var m in present) { var look = lookOf(m); if (look != null) order.Add((m, look)); }
                order.Sort((a, b) => a.look.Definition.Order != b.look.Definition.Order ? a.look.Definition.Order.CompareTo(b.look.Definition.Order) : string.CompareOrdinal(a.look.Definition.Id.ToString(), b.look.Definition.Id.ToString()));
                foreach (var (m, look) in order)
                {
                    if (!BuildMask(index, m, g0x, g0z, span, origin)) continue;
                    groups++;
                    var l = look.Definition.Look;
                    // (1) mask
                    RenderTexture.active = mask; GL.Clear(false, true, Color.clear);
                    material.SetPass(0); GL.PushMatrix(); GL.LoadOrtho(); Graphics.DrawMeshNow(mesh, Matrix4x4.identity); GL.PopMatrix();
                    // (2) blur: wide enough that the signed distance reaches overlap + noise + soften
                    float sigma = Mathf.Max((float)(l.Overlap + l.Noise + l.Soften) / 3f * PixelsPerMetre, 1f);
                    material.SetFloat("_Sigma", sigma);
                    material.SetVector("_Direction", new Vector2(1, 0)); Graphics.Blit(mask, blurA, material, 1);
                    material.SetVector("_Direction", new Vector2(0, 1)); Graphics.Blit(blurA, blurB, material, 1);
                    // (3) edge + surfaces
                    FillPins(index, m, g0x, g0z, span);
                    material.SetTexture("_Surfaces", look.Surfaces); material.SetTexture("_Pins", pins);
                    material.SetFloat("_Px", PixelsPerMetre); material.SetFloat("_Overlap", (float)l.Overlap); material.SetFloat("_Noise", (float)l.Noise); material.SetFloat("_NoiseScale", (float)l.NoiseScale);
                    material.SetFloat("_Soften", (float)l.Soften); material.SetFloat("_Patch", (float)l.SurfacePatch); material.SetFloat("_Blend", (float)l.SurfaceBlend); material.SetFloat("_Seed", look.Seed % 9973 + Data.Seed % 997);
                    material.SetFloat("_SurfaceCount", l.Surfaces.Count); material.SetFloat("_Tile", TileMetres); material.SetFloat("_Variation", ColourVariation);
                    material.SetVector("_Canvas", new Vector4(origin.x, origin.y, CanvasMetres, CanvasMetres));
                    material.SetVector("_PinsCanvas", new Vector4(origin.x, origin.y, groundMetres, 0));
                    var w = Weights(look);
                    material.SetFloatArray("_Weights", w);
                    var tint = PNGroundColor.Parse(l.Tint, "tint"); material.SetColor("_Tint", new Color(tint[0] / 255f, tint[1] / 255f, tint[2] / 255f, 1));
                    Graphics.Blit(blurB, layer, material, 2);
                    // (4) ink
                    var over = layer;
                    if (InkEnabled && look.HasInk)
                    {
                        var preset = look.Ink; preset.Hatch *= HatchMultiplier;
                        PNInkBake.BakeInto(layer, inked, preset, InkReference * look.InkScale * PixelsPerMetre / ReferencePixelsPerMetre, origin * PixelsPerMetre);   // world-anchored marks: chunks join
                        over = inked;
                    }
                    // (5) paper shadow + (6) composite
                    material.SetTexture("_Layer", over);
                    material.SetVector("_ShadowOffset", new Vector2(ShadowOffsetMetres, -ShadowOffsetMetres * 1.4f) / CanvasMetres);
                    material.SetFloat("_ShadowBlur", ShadowBlurMetres / CanvasMetres);
                    material.SetFloat("_ShadowStrength", ShadowEnabled ? (float)l.Shadow * ShadowStrength : 0);
                    Graphics.Blit(accumA, accumB, material, 3);
                    (accumA, accumB) = (accumB, accumA);
                }
            }
            Graphics.Blit(accumA, target);
        }
        finally
        {
            RenderTexture.active = previous;
            foreach (var rt in new[] { accumA, accumB, layer, inked, mask, blurA, blurB }) RenderTexture.ReleaseTemporary(rt);
        }
        LastGroups = groups; LastMilliseconds = clock.Elapsed.TotalMilliseconds;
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
    private bool BuildMask(int index, ushort m, int g0x, int g0z, int span, Vector2 origin)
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
                        vertices.Add(new Vector3((x - origin.x) / CanvasMetres, (z - origin.y) / CanvasMetres, 0));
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
        pins.SetPixels32(pixels); pins.Apply(false);
    }

    public static int StableSeed(string text)
    {
        unchecked { uint h = 2166136261; foreach (char c in text) { h ^= c; h *= 16777619; } return (int)(h & 0x7FFFFFFF); }
    }

    private static void Kill(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    public void Dispose() { Kill(material); Kill(mesh); Kill(pins); material = null; mesh = null; pins = null; triangleCache.Clear(); }
}
#endif
