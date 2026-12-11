#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// EN: The ink of 3D placed things (Docs/PlaceablePlan.md 3.16b, PL4c2 B): the 2D ink bake itself (PNInkCore.hlsl, also used by PNInkBake for pictures, puppets and grounds) run every
//     frame on the screen over a coarse "picture" of the models, so a model reads like a placeable picture of the same ink. Three URP steps for every game camera that sees a model view:
//     (1) after the opaques the models of every registered PNPlaceableModelView are drawn again with the "Mask" pass of PN/PlaceableModel into three full-resolution masks (thing id +
//     eye depth + art coordinate; ink row + fade; surface colour) with their own depth; (2) the "Picture" pass of Hidden/PN/PlaceableModelInk turns them into a picture at
//     PictureMetreTexels per metre at the camera's focus (the density of the placeholder pictures), with a drawn edge of DrawnTexels like theirs; (3) before the transparents the "Ink" pass
//     runs the bake over that picture per screen pixel and blends the result like a picture is drawn. The ink numbers come from a table (IndexOf: one row per registered placeable ink a
//     model uses). Only drawing: every machine draws its own frame, nothing is sent; a mod model gets it through its look's ink.
// VI: Mực của vật đặt 3D: chạy đúng bộ nướng mực 2D trên màn hình, trên một "tấm hình" thưa dựng từ mặt nạ của mô hình, nên mô hình trông như hình 2D cùng bộ mực.
public static class PNPlaceableModelInk
{
    public const float ReferencePixelsPerMetre = PNPlaceableLooks.PuppetPixelsPerMetre / PNInkBake.ReferenceScale;   // about 264: screen pixels per metre at 1080p and the reference zoom
    public const float PictureMetreTexels = 64f;   // texels per metre of the coarse picture (the placeholder pictures' density, PNPlaceablePlaceholderArt.PixelsPerMetre)
    public const float DrawnTexels = 2f;           // width of the drawn edge, in picture texels (as PNPlaceablePlaceholderArt draws its edge)
    public const int MaxInks = 31;
    private static readonly List<PNPlaceableModelView> views = new List<PNPlaceableModelView>();
    private static readonly Dictionary<Camera, Passes> passes = new Dictionary<Camera, Passes>();
    private static readonly Dictionary<string, int> inkRows = new Dictionary<string, int>(System.StringComparer.Ordinal);
    private static readonly Vector4[] table = new Vector4[(MaxInks + 1) * 4];
    private static bool subscribed, warnedFull;
    public static bool Enabled = true;
    public static int MaskDrawsLastFrame { get; private set; }
    public static Vector2Int PictureSizeLastFrame { get; private set; }

    // The table row of a placeable ink (1..MaxInks), filled from its numbers the first time; 0 when the table is full (the model is then drawn without ink, said once).
    public static int IndexOf(string key, PNPlaceableInkDefinition ink)
    {
        if (ink == null) return 0;
        if (inkRows.TryGetValue(key, out var row)) return row;
        if (inkRows.Count >= MaxInks) { if (!warnedFull) { warnedFull = true; Debug.LogWarning("More than " + MaxInks + " placeable inks on 3D models; the rest are drawn without ink."); } return 0; }
        row = inkRows.Count + 1; inkRows[key] = row;
        var p = PNInkBake.PresetOf(ink);
        table[row * 4] = new Vector4(p.Paper, p.PaperScale, p.Outline, p.Sketch);
        table[row * 4 + 1] = new Vector4(p.Drawn, p.DryInk, p.Hatch, p.HatchCoverage);
        table[row * 4 + 2] = new Vector4(p.Pigment, p.Wobble, p.Loose, p.DryFiber);
        table[row * 4 + 3] = new Vector4(p.Ink.r, p.Ink.g, p.Ink.b, (float)ink.Value("scale"));
        return row;
    }
    // Called when the models are released (a new content session can register different inks under the same ids).
    public static void ResetInks() { inkRows.Clear(); System.Array.Clear(table, 0, table.Length); warnedFull = false; }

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
    { views.Clear(); ResetInks(); if (subscribed) RenderPipelineManager.beginCameraRendering -= BeginCamera; subscribed = false; foreach (var p in passes.Values) p.Dispose(); passes.Clear(); }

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
        pair.Ink.GroundY = 0;
        foreach (var view in views) if (view.Root != null && (camera.cullingMask & (1 << view.Root.gameObject.layer)) != 0 && view.groups.Count > 0) { pair.Ink.GroundY = view.Root.position.y; break; }
        Shader.SetGlobalVectorArray("_PNInkTable", table);
        additional.scriptableRenderer.EnqueuePass(pair.Mask);
        additional.scriptableRenderer.EnqueuePass(pair.Ink);
        pair.Rim.Material = pair.Ink.Material;
        additional.scriptableRenderer.EnqueuePass(pair.Rim);
    }

    private sealed class Passes
    {
        public readonly MaskPass Mask = new MaskPass();
        public readonly InkPass Ink = new InkPass();
        public readonly RimPass Rim = new RimPass();
        public void Dispose() { Ink.Dispose(); }
    }

    internal sealed class FrameData : ContextItem
    {
        public TextureHandle A, C, D, Picture, Owner;
        public Vector4 MaskSize, PictureSize; public float Pixels;
        public override void Reset() { A = default; C = default; D = default; Picture = default; Owner = default; }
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
            var c = Make("Project_N Model Mask C", GraphicsFormat.R16G16B16A16_SFloat);
            var d = Make("Project_N Model Mask D", GraphicsFormat.R8G8B8A8_UNorm);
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

    // the smoothed rim of the ink, after the transparents (over the ground surface already drawn), no depth
    private sealed class RimPass : ScriptableRenderPass
    {
        public Material Material;
        public RimPass() { renderPassEvent = RenderPassEvent.AfterRenderingTransparents; ConfigureInput(ScriptableRenderPassInput.Depth); }
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var frame = frameData.GetOrCreate<FrameData>(); if (!frame.Picture.IsValid() || Material == null) return;
            InkPass.RecordInk(graph, frame, frameData.Get<UniversalResourceData>(), Material, true);
        }
    }

    private sealed class InkPass : ScriptableRenderPass
    {
        public Material Material;
        public float GroundY;   // height of the world the camera looks at (its focus is where the view meets it)
        private static readonly int MaskA = Shader.PropertyToID("_PNModelMaskA"), MaskC = Shader.PropertyToID("_PNModelMaskC"), MaskD = Shader.PropertyToID("_PNModelMaskD"),
            MaskSize = Shader.PropertyToID("_PNModelMaskSize"), PictureSize = Shader.PropertyToID("_PNModelPictureSize"), Drawn = Shader.PropertyToID("_PNModelDrawnTexels"),
            Picture = Shader.PropertyToID("_PNModelPicture"), Owner = Shader.PropertyToID("_PNModelPictureOwner"), Pixels = Shader.PropertyToID("_PNModelInkPixels"),
            ReferenceScale = Shader.PropertyToID("_PNInkReferenceScale"), Depth = Shader.PropertyToID("_CameraDepthTexture");
        internal sealed class Data { internal TextureHandle A, C, D, Picture, Owner, Depth; internal Material Material; internal Vector4 MaskSize, PictureSize; internal float Pixels; }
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
            float focus = camera.orthographic ? 1f : FocusDistance(camera, GroundY);
            // the picture: PictureMetreTexels per metre at the focus distance (never finer than the screen)
            float screenPerTexel = Mathf.Max(1f, perMetreAtOne / focus / PictureMetreTexels);
            int pw = Mathf.Max(1, Mathf.CeilToInt(width / screenPerTexel)), ph = Mathf.Max(1, Mathf.CeilToInt(height / screenPerTexel));
            PictureSizeLastFrame = new Vector2Int(pw, ph);
            var picture = graph.CreateTexture(new TextureDesc(pw, ph) { name = "Project_N Model Picture", colorFormat = GraphicsFormat.R8G8B8A8_SRGB, clearBuffer = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp });
            var owner = graph.CreateTexture(new TextureDesc(pw, ph) { name = "Project_N Model Picture Owner", colorFormat = GraphicsFormat.R32G32B32A32_SFloat, clearBuffer = false, filterMode = FilterMode.Point });
            var maskSize = new Vector4(width, height, 0, 0); var pictureSize = new Vector4(pw, ph, 1f / pw, 1f / ph);
            using (var builder = graph.AddRasterRenderPass<Data>("Project_N Placeable Model Picture", out var data))
            {
                data.A = frame.A; data.C = frame.C; data.D = frame.D; data.Material = Material; data.MaskSize = maskSize; data.PictureSize = pictureSize;
                builder.UseTexture(data.A, AccessFlags.Read); builder.UseTexture(data.C, AccessFlags.Read); builder.UseTexture(data.D, AccessFlags.Read);
                builder.SetRenderAttachment(picture, 0, AccessFlags.Write); builder.SetRenderAttachment(owner, 1, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((Data pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(MaskA, pass.A); context.cmd.SetGlobalTexture(MaskC, pass.C); context.cmd.SetGlobalTexture(MaskD, pass.D);
                    context.cmd.SetGlobalVector(MaskSize, pass.MaskSize); context.cmd.SetGlobalVector(PictureSize, pass.PictureSize); context.cmd.SetGlobalFloat(Drawn, DrawnTexels);
                    Blitter.BlitTexture(context.cmd, pass.A, new Vector4(1, 1, 0, 0), pass.Material, 0);
                });
            }
            frame.Picture = picture; frame.Owner = owner; frame.MaskSize = maskSize; frame.PictureSize = pictureSize; frame.Pixels = perMetreAtOne / ReferencePixelsPerMetre;
            RecordInk(graph, frame, resources, Material, false);
        }
        // the solid part (pass 1) or the smoothed rim (pass 2) over the picture this frame built; the rim writes no depth
        internal static void RecordInk(RenderGraph graph, FrameData frame, UniversalResourceData resources, Material material, bool rim)
        {
            using (var builder = graph.AddRasterRenderPass<Data>(rim ? "Project_N Placeable Model Ink Rim" : "Project_N Placeable Model Ink", out var data))
            {
                data.A = frame.A; data.C = frame.C; data.Picture = frame.Picture; data.Owner = frame.Owner; data.Depth = resources.cameraDepthTexture; data.Material = material;
                data.MaskSize = frame.MaskSize; data.PictureSize = frame.PictureSize; data.Pixels = frame.Pixels;
                builder.UseTexture(data.A, AccessFlags.Read); builder.UseTexture(data.C, AccessFlags.Read); builder.UseTexture(data.Picture, AccessFlags.Read); builder.UseTexture(data.Owner, AccessFlags.Read);
                if (data.Depth.IsValid()) builder.UseTexture(data.Depth, AccessFlags.Read);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                // the solid part writes its owner's depth (the ground surface is drawn later, without depth, and must not cover the band outside the silhouette)
                if (!rim) builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                builder.AllowGlobalStateModification(true);
                int shaderPass = rim ? 2 : 1;
                builder.SetRenderFunc((Data pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(MaskA, pass.A); context.cmd.SetGlobalTexture(MaskC, pass.C);
                    context.cmd.SetGlobalTexture(Picture, pass.Picture); context.cmd.SetGlobalTexture(Owner, pass.Owner);
                    if (pass.Depth.IsValid()) context.cmd.SetGlobalTexture(Depth, pass.Depth);
                    context.cmd.SetGlobalVector(MaskSize, pass.MaskSize); context.cmd.SetGlobalVector(PictureSize, pass.PictureSize);
                    context.cmd.SetGlobalFloat(Pixels, pass.Pixels); context.cmd.SetGlobalFloat(ReferenceScale, PNInkBake.ReferenceScale);
                    Blitter.BlitTexture(context.cmd, pass.A, new Vector4(1, 1, 0, 0), pass.Material, shaderPass);
                });
            }
        }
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
