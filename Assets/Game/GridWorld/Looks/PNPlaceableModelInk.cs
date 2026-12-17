#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// EN: The ink of 3D placed things (Docs/PlaceablePlan.md 3.16b, 10.25, 10.27; PL4c2 B): the 2D ink bake itself (PNInkCore.hlsl, also used by PNInkBake for pictures, puppets and grounds)
//     run every frame on the screen, so a model reads like a placeable reach of the same ink. URP steps for every game camera that sees a model view: (1) after the opaques the models of
//     every registered PNPlaceableModelView are drawn again with the "Mask" pass of PN/PlaceableModel into three full-resolution masks (thing id + eye depth + art coordinate; ink row + fade;
//     surface colour) with their own depth; (2) "Reach" marks on a coarse target where the inked models are, with a margin, so the contour pass skips the rest of the screen; (3) before the
//     transparents "Ink" adds the bake's marks inside the models over their surface colour; (4) the contour, a thin line, is one screen triangle in the transparent queue (Hidden/PN/PlaceableModelInkRim),
//     over the ground surface and under the characters and effects that stand in front. The ink numbers come from a
//     table (IndexOf: one row per registered ink a model uses). Only drawing: every machine draws its own frame, nothing is sent; a mod model gets it through its look's ink.
// VI: Mực của vật đặt 3D: chạy đúng bộ nướng mực 2D trên màn hình, trên mặt nạ đủ độ phân giải của mô hình, nên mô hình trông như hình 2D cùng bộ mực.
public static class PNPlaceableModelInk
{
    public const float ReferencePixelsPerMetre = PNPlaceableLooks.PuppetPixelsPerMetre / PNInkBake.ReferenceScale;   // about 264: screen pixels per metre at 1080p and the reference zoom
    public const float ReachMetreTexels = 64f;     // texels per metre of the coarse coverage (its margin, ReachTexels, must stay wider than the contour and its wobble)
    // Width of the contour in reference pixels (about 12 mm of the world) of an ink with `outline` LineOutline and `scale` 1 (the base ink of placed things): half again a puppet's drawn outline
    // (2.1), because a thing is a large plain shape. It follows both numbers of the ink, as the outline of a picture does; 0 = no contour.
    public const float LineWidth = 3.2f, LineOutline = .55f, MaxLineWidth = 16f;
    public const int MinReachTexels = 2, MaxReachTexels = 8;
    public static float WidthOf(PNInkDefinition ink) => Mathf.Min(MaxLineWidth, LineWidth * ((float)ink.Value("outline") / LineOutline) * (float)ink.Value("scale"));
    // the margin of the coverage for the widest contour in use: half its width pressed hard, the wander of the hand and of the second trace (reference pixels), a quarter spare for what stands nearer than the focus
    internal static int ReachTexels { get; private set; } = MinReachTexels;
    private static int ReachOf(float width, float wander) => Mathf.Clamp(Mathf.CeilToInt((width * .65f + wander) * 1.25f / ReferencePixelsPerMetre * ReachMetreTexels), MinReachTexels, MaxReachTexels);
    private static float widest;
    public const int MaxInks = 23;                  // 24 x 8 vectors: a phone may give a shader only 224
    private static readonly List<PNPlaceableModelView> views = new List<PNPlaceableModelView>();
    private static readonly Dictionary<Camera, Passes> passes = new Dictionary<Camera, Passes>();
    private static readonly Dictionary<string, int> inkRows = new Dictionary<string, int>(System.StringComparer.Ordinal);
    private static readonly Vector4[] table = new Vector4[(MaxInks + 1) * Rows]; private const int Rows = 8; private static PNInkPatternImages patterns;
    private static bool subscribed, warnedFull;
    public static bool Enabled = true;
    // How models sit beside drawn pictures (Docs/PlaceablePlan.md 10.31, PNPlaceableModelSolid.hlsl): how much of the perspective inside one thing is removed (0..1; not on a look with
    // `perspective: true`), the strength of the flat face tones (0..1) and the width of the line between two faces (reference pixels; inked models only). 0 = off; only checks change them.
    public const float DefaultFlatness = 1f, DefaultTones = 1f, DefaultCreaseWidth = 2f;
    public static float Flatness = DefaultFlatness, Tones = DefaultTones, CreaseWidth = DefaultCreaseWidth;
    private static readonly int SolidId = Shader.PropertyToID("_PNModelSolid");
    internal static void SetSolid() => Shader.SetGlobalVector(SolidId, new Vector4(Mathf.Clamp01(Flatness), Mathf.Clamp01(Tones), Mathf.Max(0, CreaseWidth), 0));
    public static int MaskDrawsLastFrame { get; private set; }
    public static Vector2Int ReachSizeLastFrame { get; private set; }

    // The table row of an ink (1..MaxInks), filled from its numbers the first time; 0 when the table is full (the model is then drawn without ink, said once).
    public static int IndexOf(string key, EveRegistryHub hub, PNInkDefinition ink, bool hatch)
    {
        if (ink == null) return 0;
        if (hatch) key += "|hatch";   // an ink with and without its hatching lines is two rows
        if (inkRows.TryGetValue(key, out var row)) return row;
        if (inkRows.Count >= MaxInks) { if (!warnedFull) { warnedFull = true; Debug.LogWarning("More than " + MaxInks + " inks on 3D models; the rest are drawn without ink."); } return 0; }
        row = inkRows.Count + 1; inkRows[key] = row;
        var p = PNInkBake.PresetOf(hub, ink); if (!hatch) p.Hatch = 0;
        table[row * Rows] = new Vector4(p.Paper, p.PaperScale, p.Outline, p.Sketch);
        table[row * Rows + 1] = new Vector4(p.Drawn, p.DryInk, p.Hatch, p.HatchCoverage);
        table[row * Rows + 2] = new Vector4(p.Pigment, p.Wobble, p.Loose, p.DryFiber);
        var linear = p.Ink.linear;   // the bake sets this colour with SetColor, which converts it; a vector array is sent as it is
        float scale = (float)ink.Value("scale"); table[row * Rows + 3] = new Vector4(linear.r, linear.g, linear.b, scale);
        table[row * Rows + 4] = p.Pattern; table[row * Rows + 5] = p.Shape; if (p.Images != null) patterns = p.Images;
        table[row * Rows + 7] = new Vector4(p.Cross.x, p.Cross.y, p.Cross.z, p.Pressure);
        float line = WidthOf(ink); table[row * Rows + 6] = new Vector4(p.PatternColour.x, p.PatternColour.y, p.PatternColour.z, line);
        widest = Mathf.Max(widest, line); if (line > 0) ReachTexels = Mathf.Max(ReachTexels, ReachOf(line, (p.Wobble + (p.Loose > 0 ? 2 : 0)) * p.Drawn * scale));
        return row;
    }
    // Called when the models are released (a new content session can register different inks under the same ids).
    public static void ResetInks() { inkRows.Clear(); System.Array.Clear(table, 0, table.Length); patterns = null; widest = 0; ReachTexels = MinReachTexels; warnedFull = false; }

    internal static void Add(PNPlaceableModelView view)
    {
        if (!views.Contains(view)) views.Add(view);
        if (!subscribed) { RenderPipelineManager.beginCameraRendering += BeginCamera; subscribed = true; }
    }
    internal static void Remove(PNPlaceableModelView view)
    {
        views.Remove(view);
        if (views.Count > 0) return;
        if (subscribed) RenderPipelineManager.beginCameraRendering -= BeginCamera;
        subscribed = false;
        foreach (var p in passes.Values) p.Dispose(); passes.Clear();
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    { Flatness = DefaultFlatness; Tones = DefaultTones; CreaseWidth = DefaultCreaseWidth; views.Clear(); ResetInks(); if (subscribed) RenderPipelineManager.beginCameraRendering -= BeginCamera; subscribed = false; foreach (var p in passes.Values) p.Dispose(); passes.Clear(); }

    private static void BeginCamera(ScriptableRenderContext context, Camera camera)
    {
        if (!Enabled || camera.cameraType != CameraType.Game || !camera.TryGetComponent<UniversalAdditionalCameraData>(out var additional) || additional.renderType != CameraRenderType.Base) return;
        bool any = false;
        foreach (var view in views)
            if (view.Root != null && (camera.cullingMask & (1 << view.Root.gameObject.layer)) != 0 && view.groups.Count > 0) { any = true; break; }
        if (!any || inkRows.Count == 0) return;
        foreach (var dead in new List<Camera>(passes.Keys)) if (dead == null) { passes[dead].Dispose(); passes.Remove(dead); }
        if (!passes.TryGetValue(camera, out var pair)) passes.Add(camera, pair = new Passes());
        if (pair.Ink.Material == null) return;
        pair.Mask.Camera = camera;
        pair.Ink.GroundY = 0; int layer = 0;
        foreach (var view in views) if (view.Root != null && (camera.cullingMask & (1 << view.Root.gameObject.layer)) != 0 && view.groups.Count > 0) { pair.Ink.GroundY = view.Root.position.y; layer = view.Root.gameObject.layer; break; }
        Shader.SetGlobalVectorArray("_PNInkRows", table); Shader.SetGlobalTexture(PNInkPatternImages.Property, PNInkPatternImages.TextureOf(patterns)); Shader.SetGlobalVector("_PNModelLine", new Vector4(widest, LineWidth, ReachTexels, InkPass.FocusOf(camera, pair.Ink.GroundY)));
        additional.scriptableRenderer.EnqueuePass(pair.Mask);
        additional.scriptableRenderer.EnqueuePass(pair.Ink);
        if (pair.Rim == null) return;
        // The contour is a mesh of this camera's transparent queue, just before what stands there (characters, effects): after the ground surface and the drawn shadows, under whatever is in front.
        var rim = new RenderParams(pair.Rim) { camera = camera, layer = layer, worldBounds = new Bounds(camera.transform.position, Vector3.one * 1e5f), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, lightProbeUsage = LightProbeUsage.Off, reflectionProbeUsage = ReflectionProbeUsage.Off };
        Graphics.RenderMesh(rim, Triangle(), 0, Matrix4x4.identity);
    }

    private sealed class Passes
    {
        public readonly MaskPass Mask = new MaskPass();
        public readonly InkPass Ink = new InkPass();
        public Material Rim;
        public Passes()
        {
            var shader = Resources.Load<Shader>("PNPlaceableModelInkRim");
            if (shader != null) { Rim = CoreUtils.CreateEngineMaterial(shader); Rim.renderQueue = (int)RenderQueue.Transparent - 1; }
        }
        public void Dispose() { Ink.Dispose(); CoreUtils.Destroy(Rim); Rim = null; }
    }

    // one triangle over the whole screen, in clip space
    private static Mesh triangle;
    private static Mesh Triangle()
    {
        if (triangle != null) return triangle;
        triangle = new Mesh { name = "PN Model Ink Rim", hideFlags = HideFlags.HideAndDontSave };
        triangle.SetVertices(new[] { new Vector3(-1, -1, 0), new Vector3(3, -1, 0), new Vector3(-1, 3, 0) }); triangle.SetTriangles(new[] { 0, 1, 2 }, 0, false);
        triangle.bounds = new Bounds(Vector3.zero, Vector3.one * 1e5f);
        return triangle;
    }

    internal sealed class FrameData : ContextItem
    {
        public TextureHandle A, C, D, Reach;
        public Vector4 MaskSize, ReachSize; public float Pixels;
        public override void Reset() { A = default; C = default; D = default; Reach = default; }
    }

    private sealed class MaskPass : ScriptableRenderPass
    {
        public Camera Camera;
        private sealed class Data { internal readonly List<(Mesh Mesh, int Sub, Material Material, int Pass, Matrix4x4[] Matrices, int Count, MaterialPropertyBlock Block)> Draws = new List<(Mesh, int, Material, int, Matrix4x4[], int, MaterialPropertyBlock)>(); }
        public MaskPass() { renderPassEvent = RenderPassEvent.AfterRenderingOpaques; }
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var descriptor = cameraData.cameraTargetDescriptor;
            int w = descriptor.width, h = descriptor.height;
            TextureHandle Make(string name, GraphicsFormat format) => graph.CreateTexture(new TextureDesc(w, h) { name = name, colorFormat = format, clearBuffer = true, clearColor = Color.clear, filterMode = FilterMode.Point });
            var a = Make("Project_N Model Mask A", GraphicsFormat.R32G32B32A32_SFloat);
            var c = Make("Project_N Model Mask C", GraphicsFormat.R8G8B8A8_UNorm);
            var d = Make("Project_N Model Mask D", GraphicsFormat.R8G8B8A8_SRGB);
            var z = graph.CreateTexture(new TextureDesc(w, h) { name = "Project_N Model Mask Z", depthBufferBits = DepthBits.Depth32, clearBuffer = true });
            using (var builder = graph.AddRasterRenderPass<Data>("Project_N Placeable Model Mask", out var data))
            {
                int draws = 0;
                foreach (var view in views)
                {
                    if (view.Root == null || (Camera.cullingMask & (1 << view.Root.gameObject.layer)) == 0) continue;
                    foreach (var group in view.groups.Values)
                    {
                        var model = group.Model; if (model?.Mesh == null) continue;
                        for (int s = 0; s < model.Materials.Length; s++)
                        {
                            var material = model.Materials[s]; if (material == null) continue;
                            int pass = material.FindPass("Mask"); if (pass < 0) continue;
                            for (int i = 0; i < group.Matrices.Count; i++) { data.Draws.Add((model.Mesh, s, material, pass, group.Matrices[i], group.Counts[i], group.Blocks[i])); draws++; }
                        }
                    }
                }
                MaskDrawsLastFrame = draws;
                builder.SetRenderAttachment(a, 0, AccessFlags.Write);
                builder.SetRenderAttachment(c, 1, AccessFlags.Write);
                builder.SetRenderAttachment(d, 2, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(z, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((Data pass, RasterGraphContext context) =>
                {
                    foreach (var draw in pass.Draws) context.cmd.DrawMeshInstanced(draw.Mesh, draw.Sub, draw.Material, draw.Pass, draw.Matrices, draw.Count, draw.Block);
                    pass.Draws.Clear();
                });
            }
            var frame = frameData.GetOrCreate<FrameData>(); frame.A = a; frame.C = c; frame.D = d;
        }
    }

    private sealed class InkPass : ScriptableRenderPass
    {
        public Material Material;
        public float GroundY;   // height of the world the camera looks at (its focus is where the view meets it)
        private static readonly int MaskA = Shader.PropertyToID("_PNModelMaskA"), MaskC = Shader.PropertyToID("_PNModelMaskC"), MaskD = Shader.PropertyToID("_PNModelMaskD"),
            MaskSize = Shader.PropertyToID("_PNModelMaskSize"), ReachSize = Shader.PropertyToID("_PNModelReachSize"),
            Reach = Shader.PropertyToID("_PNModelReach"), Pixels = Shader.PropertyToID("_PNModelInkPixels"),
            ReferenceScale = Shader.PropertyToID("_PNInkReferenceScale"), Depth = Shader.PropertyToID("_CameraDepthTexture");
        internal sealed class Data { internal TextureHandle A, C, D, Reach, Depth; internal Material Material; internal Vector4 MaskSize, ReachSize; internal float Pixels; }
        public InkPass()
        {
            var shader = Resources.Load<Shader>("PNPlaceableModelInk");
            if (shader == null) shader = Shader.Find("Hidden/PN/PlaceableModelInk");
            if (shader != null) Material = CoreUtils.CreateEngineMaterial(shader);
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var frame = frameData.GetOrCreate<FrameData>(); if (!frame.A.IsValid()) return;
            var resources = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>(); var camera = cameraData.camera;
            int width = cameraData.cameraTargetDescriptor.width, height = cameraData.cameraTargetDescriptor.height;
            // screen pixels per metre at eye depth 1 (perspective; an orthographic camera has one depth-free value, carried at depth 1)
            float perMetreAtOne = camera.orthographic ? height / (2f * camera.orthographicSize) : height / (2f * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad));
            float focus = FocusOf(camera, GroundY);
            // the reach: ReachMetreTexels per metre at the focus distance (never finer than the screen)
            float screenPerTexel = Mathf.Max(1f, perMetreAtOne / focus / ReachMetreTexels);
            int pw = Mathf.Max(1, Mathf.CeilToInt(width / screenPerTexel)), ph = Mathf.Max(1, Mathf.CeilToInt(height / screenPerTexel));
            ReachSizeLastFrame = new Vector2Int(pw, ph);
            var reach = graph.CreateTexture(new TextureDesc(pw, ph) { name = "Project_N Model Reach", colorFormat = GraphicsFormat.R8_UNorm, clearBuffer = false, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp });
            var maskSize = new Vector4(width, height, 0, 0); var reachSize = new Vector4(pw, ph, 1f / pw, 1f / ph);
            using (var builder = graph.AddRasterRenderPass<Data>("Project_N Placeable Model Reach", out var data))
            {
                data.A = frame.A; data.C = frame.C; data.D = frame.D; data.Material = Material; data.MaskSize = maskSize; data.ReachSize = reachSize;
                builder.UseTexture(data.A, AccessFlags.Read); builder.UseTexture(data.C, AccessFlags.Read); builder.UseTexture(data.D, AccessFlags.Read);
                builder.SetRenderAttachment(reach, 0, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((Data pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(MaskA, pass.A); context.cmd.SetGlobalTexture(MaskC, pass.C); context.cmd.SetGlobalTexture(MaskD, pass.D);
                    context.cmd.SetGlobalVector(MaskSize, pass.MaskSize); context.cmd.SetGlobalVector(ReachSize, pass.ReachSize);
                    Blitter.BlitTexture(context.cmd, pass.A, new Vector4(1, 1, 0, 0), pass.Material, 0);
                });
            }
            frame.Reach = reach; frame.MaskSize = maskSize; frame.ReachSize = reachSize; frame.Pixels = perMetreAtOne / ReferencePixelsPerMetre;
            RecordInk(graph, frame, resources, Material);
        }
        // the marks inside the models (no depth written); it also leaves the masks and numbers for the contour, drawn in the transparent queue
        internal static void RecordInk(RenderGraph graph, FrameData frame, UniversalResourceData resources, Material material)
        {
            using (var builder = graph.AddRasterRenderPass<Data>("Project_N Placeable Model Ink", out var data))
            {
                data.A = frame.A; data.C = frame.C; data.D = frame.D; data.Reach = frame.Reach; data.Depth = resources.cameraDepthTexture; data.Material = material;
                data.MaskSize = frame.MaskSize; data.ReachSize = frame.ReachSize; data.Pixels = frame.Pixels;
                builder.UseTexture(data.A, AccessFlags.Read); builder.UseTexture(data.C, AccessFlags.Read); builder.UseTexture(data.D, AccessFlags.Read); builder.UseTexture(data.Reach, AccessFlags.Read);
                if (data.Depth.IsValid()) builder.UseTexture(data.Depth, AccessFlags.Read);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(data.A, MaskA); builder.SetGlobalTextureAfterPass(data.C, MaskC); builder.SetGlobalTextureAfterPass(data.D, MaskD); builder.SetGlobalTextureAfterPass(data.Reach, Reach);
                builder.SetRenderFunc((Data pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(MaskA, pass.A); context.cmd.SetGlobalTexture(MaskC, pass.C);
                    context.cmd.SetGlobalTexture(MaskD, pass.D); context.cmd.SetGlobalTexture(Reach, pass.Reach);
                    if (pass.Depth.IsValid()) context.cmd.SetGlobalTexture(Depth, pass.Depth);
                    context.cmd.SetGlobalVector(MaskSize, pass.MaskSize); context.cmd.SetGlobalVector(ReachSize, pass.ReachSize);
                    context.cmd.SetGlobalFloat(Pixels, pass.Pixels); context.cmd.SetGlobalFloat(ReferenceScale, PNInkBake.ReferenceScale);
                    Blitter.BlitTexture(context.cmd, pass.A, new Vector4(1, 1, 0, 0), pass.Material, 1);
                });
            }
        }
        internal static float FocusOf(Camera camera, float groundY) => camera.orthographic ? 1f : FocusDistance(camera, groundY);
        private static float FocusDistance(Camera camera, float groundY)
        {
            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (Mathf.Abs(ray.direction.y) > 1e-3f) { float t = (groundY - ray.origin.y) / ray.direction.y; if (t > 0) return t; }
            return 10f;
        }
        public void Dispose() { CoreUtils.Destroy(Material); Material = null; }
    }
}
#endif
