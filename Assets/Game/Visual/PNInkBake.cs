#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;

// EN: Draws the marks of the ink look that are fixed to an image (grain, wash, dry ink, hatching, ghost trace, broken contour, cut-edge ink) into a copy of that image, once, on the GPU with
//     Hidden/PN/VisualInkBake: the pages of the puppets (PNVisualPage), the grounds and the pictures of placed things. It happens at run time, so a mod's PNG gets the same look. The copy has
//     `Border` transparent pixels on every side so the marks can leave the silhouette.
// VI: Vẽ các nét cố định theo ảnh (hạt, loang, mực khô, gạch xiên, viền) vào bản sao của ảnh, một lần, trên card hình. Bản sao có viền `Border` pixel trong suốt mỗi phía.
public static class PNInkBake
{
    public const int Border = 16;                    // = PNVisualActor's geometry gutter: the actor already reads this much outside the source rect
    public const float ReferenceScale = 6.17f;        // art pixels per screen pixel at the reference game scale (1630 px/m art, about 264 px/m on a 1080p screen)

    public struct Preset
    {
        public float Paper, PaperScale, Outline, Sketch, Drawn, DryInk, Hatch, HatchCoverage, Pigment, Wobble, Loose, DryFiber;
        public Color Ink;
        // The pattern of the hatching (PNInkPatternDefinition), as PNInkCore.hlsl reads it. Pattern: 0 = lines or 1 + the layer of the picture, the direction (x, y) the marks are counted along, the art
        // pixels from one to the next. Shape: half width, waver, one line in N on bright paint, wear. PatternColour: what the paint is multiplied towards (linear).
        public Vector4 Pattern, Shape, PatternColour;
        // Cross: the direction of the second layer of lines and the brightness it starts under (0 = none). Pressure: PNInkDefinition `pressure`.
        public Vector4 Cross; public float Pressure;
        public PNInkPatternImages Images;
        // All of it, for the name of something baked with it that is kept on disk: the same words, the same marks.
        public string Words()
        {
            var words = new System.Text.StringBuilder(); void Say(float v) => words.Append(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(' '); void All(Vector4 v) { Say(v.x); Say(v.y); Say(v.z); Say(v.w); }
            foreach (float v in new[] { Paper, PaperScale, Outline, Sketch, Drawn, DryInk, Hatch, HatchCoverage, Pigment, Wobble, Loose, DryFiber, Pressure }) Say(v);
            All(Ink); All(Pattern); All(Shape); All(PatternColour); All(Cross); if (Images != null) words.Append(Images.SumOf(Mathf.RoundToInt(Pattern.x) - 1).ToString("x")); return words.ToString();
        }
        // The same marks turned by `degrees` (PNVisualPartDefinition.InkAngle).
        public Preset Turned(float degrees)
        {
            if (degrees == 0) return this; var p = this; float c = Mathf.Cos(degrees * Mathf.Deg2Rad), s = Mathf.Sin(degrees * Mathf.Deg2Rad);
            p.Pattern.y = Pattern.y * c - Pattern.z * s; p.Pattern.z = Pattern.y * s + Pattern.z * c; p.Cross.x = Cross.x * c - Cross.y * s; p.Cross.y = Cross.x * s + Cross.y * c; return p;
        }
    }
    // Tuned by eye (grounds, pictures of placed things). The puppets have their own number: their pages are drawn down through mips (IK2b), which softens a stroke once more.
    public const float HatchSoftness = .75f;         // multiplies the stroke softness of the hatching (1 = one screen pixel at the reference scale)
    public const float PuppetHatchSoftness = 1f;      // one screen pixel at the game scale, as the live ink draws it

    // ---- GPU helpers of the puppets' pages (PNVisualPage): nothing is read back ----
    public static RenderTexture Temporary(int width, int height, UnityEngine.Experimental.Rendering.GraphicsFormat format)
    { var t = RenderTexture.GetTemporary(width, height, 0, format); t.filterMode = FilterMode.Bilinear; t.wrapMode = TextureWrapMode.Clamp; return t; }
    public static void Clear(RenderTexture target) { var previous = RenderTexture.active; for (int level = 0; level < target.mipmapCount; level++) { Graphics.SetRenderTarget(target, level); GL.Clear(false, true, Color.clear); } RenderTexture.active = previous; }
    // Set by a check: use the drawing path even where the card can copy (OpenGL ES 3.0 phones cannot).
    public static bool NoCopy;
    // Puts `part` of `source` (texels) at (x, y) of `target`, texel for texel. `sourceLevel`, `level`: the mip level read and written (part, x and y count in texels of those levels). `slice`: the page of a
    // texture array. `draw`: by drawing even where the card can copy (the same texels; for many small parts of a large page it is several times faster, Docs/PlaceablePagesPlan.md 11).
    public static void Place(Texture source, RectInt part, RenderTexture target, int x, int y, int sourceLevel = 0, int level = 0, int slice = 0, bool draw = false)
    {
        const UnityEngine.Rendering.CopyTextureSupport needed = UnityEngine.Rendering.CopyTextureSupport.Basic | UnityEngine.Rendering.CopyTextureSupport.TextureToRT;
        if (!draw && !NoCopy && (SystemInfo.copyTextureSupport & needed) == needed && source.graphicsFormat == target.graphicsFormat)
        { Graphics.CopyTexture(source, 0, sourceLevel, part.x, part.y, part.width, part.height, target, slice, level, x, y); return; }
        var m = GpuMaterial(); var previous = RenderTexture.active; Graphics.SetRenderTarget(target, level, CubemapFace.Unknown, slice); GL.PushMatrix();
        try
        {
            GL.LoadPixelMatrix(0, target.width >> level, 0, target.height >> level); m.SetTexture("_MainTex", source); m.SetFloat("_Level", sourceLevel); m.SetPass(1);
            float sw = source.width >> sourceLevel, sh = source.height >> sourceLevel, u0 = part.xMin / sw, u1 = part.xMax / sw, v0 = part.yMin / sh, v1 = part.yMax / sh;
            GL.Begin(GL.QUADS);
            GL.TexCoord2(u0, v0); GL.Vertex3(x, y, 0); GL.TexCoord2(u0, v1); GL.Vertex3(x, y + part.height, 0);
            GL.TexCoord2(u1, v1); GL.Vertex3(x + part.width, y + part.height, 0); GL.TexCoord2(u1, v0); GL.Vertex3(x + part.width, y, 0);
            GL.End();
        }
        finally { GL.PopMatrix(); RenderTexture.active = previous; }
    }
    // Puts `source` at (x, y) of `target` on every mip level of it: halved `halvings` times for level 0 and once more for each level after it. The colour of a smaller texel is weighted by alpha, so a clear
    // texel never darkens an edge (a card's own mip generation would). The sides of `source`, x and y divide by every level used. `margin`: texels of `source` left out on every side (they only feed the
    // smaller levels), which divide by them too. `slice`, `draw`: as Place.
    public static void PlaceChain(RenderTexture source, int halvings, RenderTexture target, int x, int y, int margin = 0, int slice = 0, bool draw = false)
    {
        var current = source; int last = halvings + target.mipmapCount - 1;
        try
        {
            for (int step = 0; ; step++)
            {
                int level = step - halvings, m = margin >> step; if (level >= 0) Place(current, new RectInt(m, m, current.width - 2 * m, current.height - 2 * m), target, x >> level, y >> level, 0, level, slice, draw);
                if (step == last) return;
                var half = Halved(current);
                if (current != source) RenderTexture.ReleaseTemporary(current); current = half;
            }
        }
        finally { if (current != source) RenderTexture.ReleaseTemporary(current); }
    }
    // A temporary half as large (the alpha-weighted pass of PlaceChain); the caller releases it.
    public static RenderTexture Halved(Texture source)
    {
        var half = Temporary(Mathf.Max(1, source.width / 2), Mathf.Max(1, source.height / 2), source is RenderTexture ? source.graphicsFormat : UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB);
        try { Graphics.Blit(source, half, GpuMaterial(), 2); return half; } catch { RenderTexture.ReleaseTemporary(half); throw; }
    }
    // Copies one level of a whole slice of a texture array into another array (the pages grow). False: this card cannot, and the slice must be drawn anew.
    public static bool PlacePage(RenderTexture source, int slice, RenderTexture target, int level)
    {
        if (NoCopy || (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) == 0) return false;
        Graphics.CopyTexture(source, slice, level, target, slice, level); return true;
    }
    // Part of a page of a texture array to another place in it, all mip levels, by way of a temporary: a page cannot be read and written at once. False: the card cannot.
    public static bool MovePart(RenderTexture pages, RectInt from, int fromSlice, int x, int y, int slice)
    {
        const UnityEngine.Rendering.CopyTextureSupport needed = UnityEngine.Rendering.CopyTextureSupport.Basic | UnityEngine.Rendering.CopyTextureSupport.DifferentTypes;
        if (NoCopy || (SystemInfo.copyTextureSupport & needed) != needed) return false;
        var between = RenderTexture.GetTemporary(new RenderTextureDescriptor(from.width, from.height, pages.graphicsFormat, 0, pages.mipmapCount) { useMipMap = true, autoGenerateMips = false, msaaSamples = 1 });
        for (int level = 0; level < pages.mipmapCount; level++) Graphics.CopyTexture(pages, fromSlice, level, from.x >> level, from.y >> level, from.width >> level, from.height >> level, between, 0, level, 0, 0);
        for (int level = 0; level < pages.mipmapCount; level++) Graphics.CopyTexture(between, 0, level, 0, 0, from.width >> level, from.height >> level, pages, slice, level, x >> level, y >> level);
        RenderTexture.ReleaseTemporary(between); return true;
    }
    // ---- one tile of a picture (Docs/PlaceablePagesPlan.md 4.8) ----
    // A temporary of `width` x `height`: that window of `source` drawn `enlarge` times larger inside `border` clear pixels, begun at (x, y) of the whole (the border counted in, below 0 allowed), with the
    // marks of `preset` (null: none) at `scale` and its colours bled past the edges. A mark is the same whichever window it is baked in, as long as the window reaches 16 pixels past what is kept.
    // `partX`, `partY`: `source` is only a part of the picture, begun at that pixel of it (PNPlaceableLooks reads large pictures in parts); it must hold every pixel the window is drawn from.
    public static RenderTexture Window(Texture source, int x, int y, int width, int height, int border, int enlarge, Preset? preset, float scale, int partX = 0, int partY = 0)
    {
        const UnityEngine.Experimental.Rendering.GraphicsFormat format = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB;
        RenderTexture cut = null, inked = null, result = null; bool done = false;
        try
        {
            cut = Temporary(width, height, format); var m = GpuMaterial(); m.SetVector("_Canvas", new Vector4(x - partX * enlarge, y - partY * enlarge, enlarge, border)); m.SetVector("_Size", new Vector4(width, height)); Graphics.Blit(source, cut, m, 3);
            if (preset.HasValue) { inked = Temporary(width, height, format); BakeInto(cut, inked, preset.Value, scale, new Vector2(x, y)); }
            result = Temporary(width, height, format); Bleed(inked != null ? inked : cut, result); done = true; return result;
        }
        finally { if (cut != null) RenderTexture.ReleaseTemporary(cut); if (inked != null) RenderTexture.ReleaseTemporary(inked); if (!done && result != null) RenderTexture.ReleaseTemporary(result); }
    }
    // Every clear texel beside drawn ones takes their colour, alpha kept 0 (same size, another texture).
    public static void Bleed(RenderTexture source, RenderTexture target) => Graphics.Blit(source, target, GpuMaterial(), 4);
    // The live shader (PN/VisualActor without PN_BAKED) draws the same marks (PNInkCore.hlsl) per pixel: this gives it the numbers of an ink. The shader's own defaults are NOT an ink.
    public static void ApplyLive(Material m, Preset p, float scale = 1f)
    {
        Numbers(m, p); m.SetFloat("_InkScale", scale); m.SetVector("_OverlapOffset", new Vector4(2, -3.6f, 0, 0)); m.SetFloat("_OverlapSoftness", .8f);
    }
    private static void Numbers(Material m, Preset p)
    {
        m.SetFloat("_PaperStrength", p.Paper); m.SetFloat("_PaperScale", p.PaperScale); m.SetFloat("_OutlineWidth", p.Outline); m.SetFloat("_SketchStrength", p.Sketch); m.SetFloat("_DrawnAmount", p.Drawn);
        m.SetFloat("_DryInk", p.DryInk); m.SetFloat("_HatchStrength", p.Hatch); m.SetFloat("_HatchCoverage", p.HatchCoverage); m.SetFloat("_PigmentStrength", p.Pigment); m.SetFloat("_LineWobble", p.Wobble);
        m.SetFloat("_LooseOutline", p.Loose); m.SetFloat("_DryFiber", p.DryFiber); m.SetColor("_OutlineColor", p.Ink);
        m.SetVector("_HatchPattern", p.Pattern); m.SetVector("_HatchShape", p.Shape); m.SetVector("_HatchColour", p.PatternColour); m.SetVector("_HatchCross", p.Cross); m.SetFloat("_Pressure", p.Pressure); m.SetTexture(PNInkPatternImages.Property, PNInkPatternImages.TextureOf(p.Images));
    }
    // GPU to GPU (Docs/GroundSurfacePlan.md GS4, the ground bake): draws `source` with the ink marks of `preset` into `target` (same size, no border, nothing read back). `scale` is source texels per screen pixel
    // at the reference game scale (stroke widths); the art-space pattern sizes follow it so they keep their size against the outline as on an actor (ReferenceScale = the puppets' own). `artOrigin`: the texel position of the source's corner in a shared space (world texels for chunks), so neighbouring pictures join without a seam.
    // `far`: that space is a world, whose corner may be a hundred thousand art pixels away: the noise takes its numbers from whole-number arithmetic (PNInkCore.hlsl), so the marks lie elsewhere than without it.
    public static void BakeInto(Texture source, RenderTexture target, Preset preset, float scale, Vector2 artOrigin = default, float hatchSoftness = HatchSoftness, bool far = false)
    {
        if (source == null) throw new System.ArgumentNullException(nameof(source));
        if (target == null) throw new System.ArgumentNullException(nameof(target));
        if (!(scale > 0)) throw new System.ArgumentOutOfRangeException(nameof(scale));
        var m = GpuMaterial(); Numbers(m, preset);
        m.SetFloat("_Scale", scale); m.SetFloat("_ArtPerTexel", ReferenceScale / scale); m.SetFloat("_AaScale", hatchSoftness); m.SetVector("_ArtOrigin", new Vector4(artOrigin.x, artOrigin.y, far ? 1 : 0, 0));
        Graphics.Blit(source, target, m, 0);
    }
    private static Material gpuMaterial;
    private static Material GpuMaterial()
    {
        if (gpuMaterial != null) return gpuMaterial;
        var shader = Resources.Load<Shader>("PNInkBake"); if (shader == null) shader = Shader.Find("Hidden/PN/VisualInkBake");
        if (shader == null || !shader.isSupported) throw new System.InvalidOperationException("Shader Hidden/PN/VisualInkBake is missing or unsupported.");
        return gpuMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
    }

    // The preset of an ink of `hub`, with its pattern (`scale` is read separately by the caller).
    public static Preset PresetOf(EveRegistryHub hub, PNInkDefinition ink)
    {
        if (ink == null) throw new System.ArgumentNullException(nameof(ink));
        float V(string n) => (float)ink.Value(n);
        var pattern = PNInkPatterns.Of(hub, ink); PNInkPatternImages images = null; int layer = -1;
        if (!pattern.IsLines) { images = PNInkPatternImages.Of(hub); layer = images.LayerOf(pattern); if (layer < 0) { pattern = PNInkPatterns.Ordinary(hub); images = null; } }
        double turn = (pattern.Value("angle") + (pattern.IsLines ? 90 : 0)) * System.Math.PI / 180; float W(string n) => (float)pattern.Value(n);
        double across = turn + (pattern.IsLines ? W("crossAngle") * System.Math.PI / 180 : 0);
        var colour = ((Color)new Color32(pattern.Red, pattern.Green, pattern.Blue, 255)).linear;
        return new Preset
        {
            Paper = V("paper"), PaperScale = V("paperScale"), Outline = V("outline"), Sketch = V("sketch"), Drawn = V("drawn"), DryInk = V("dryInk"), Hatch = V("hatch"),
            HatchCoverage = V("hatchCoverage"), Pigment = V("pigment"), Wobble = V("wobble"), Loose = V("loose"), DryFiber = V("dryFiber"),
            Ink = new Color32(ink.InkRed, ink.InkGreen, ink.InkBlue, ink.InkAlpha),
            Pattern = new Vector4(layer + 1, (float)System.Math.Cos(turn), (float)System.Math.Sin(turn), pattern.IsLines ? W("spacing") : W("size") * PNInkPatternDefinition.ArtPixelsPerMetre),
            Shape = pattern.IsLines ? new Vector4(W("width"), W("waver"), W("light"), W("wear")) : new Vector4(0, 0, 1, W("wear")), PatternColour = new Vector4(colour.r, colour.g, colour.b, 0), Images = images,
            Cross = pattern.IsLines && W("cross") > 0 ? new Vector4((float)System.Math.Cos(across), (float)System.Math.Sin(across), W("cross"), 0) : Vector4.zero, Pressure = V("pressure")
        };
    }

    public static void Release()
    {
        if (gpuMaterial != null) { if (Application.isPlaying) Object.Destroy(gpuMaterial); else Object.DestroyImmediate(gpuMaterial); gpuMaterial = null; }
    }
}
#endif
