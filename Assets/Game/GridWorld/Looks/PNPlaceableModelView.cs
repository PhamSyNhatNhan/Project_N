#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// EN: Draws the placed things whose look is a 3D model in one grid world (Docs/PlaceablePlan.md 3.16, PL4c), owned by PNPlaceableLookView (same events, same fade globals). GPU instancing:
//     per loaded model, the matrices of its things in batches of up to 1023, one Graphics.RenderMeshInstanced per part and batch every frame; the arrays are rebuilt only when a thing of that
//     model comes, goes or shakes (a hit: 0.3 s). Why instancing here and chunk meshes for pictures: a picture is 4 vertices, a model up to 20 000, so merging models into chunk meshes would
//     copy them per thing; measured in the look review (Docs/PlaceablePlan.md 10.7). Every machine draws its own copy; nothing is sent.
//     The map's decor with a model look (10.32) goes into the same groups, handed over chunk by chunk (SetDecor); the hand's preview (ShowGhost) is one ordinary renderer of its own.
// VI: Vẽ vật đặt mô hình 3D bằng vẽ nhân bản trên GPU: mỗi mô hình một mảng ma trận, dựng lại khi có vật đến, đi hoặc rung. Đồ trang trí 3D đi chung nhóm; hình xem trước vẽ riêng.
public sealed class PNPlaceableModelView : IDisposable
{
    public const int Batch = 1023;
    private static readonly int BobId = Shader.PropertyToID("_Bob"), BoxId = Shader.PropertyToID("_Box"), ThingId = Shader.PropertyToID("_Thing"), BottomId = Shader.PropertyToID("_BottomCentre"), ShadeAtId = Shader.PropertyToID("_ShadeAt"), ShadeBottomId = Shader.PropertyToID("_ShadeBottom");
    // the drawn shadows (PNDrawnShadows): the model flattened on its ground and the foot patch (a shared quad), Hidden/PN/PlaceableModelShade
    private static Material shadowMaterial, footMaterial; private static Mesh footQuad;
    private readonly PNGridWorldData data;
    private readonly PNGridPlacements placements;
    private readonly Transform root;
    private readonly Func<PNPlacedObject, PNPlacedObject> supportOf;
    internal sealed class Group
    {
        public PNPlaceableModels.Model Model;
        public readonly SortedSet<int> Ids = new SortedSet<int>();
        public readonly List<(PNPlacedObject Placed, float Lift)> Decor = new List<(PNPlacedObject, float)>();   // the map's decor of this model, no id
        public bool Foot;   // a thing of it asks for the foot patch (look `shadow.foot`, default none)
        public readonly List<Matrix4x4[]> Matrices = new List<Matrix4x4[]>();
        public readonly List<int> Counts = new List<int>();
        public readonly List<MaterialPropertyBlock> Blocks = new List<MaterialPropertyBlock>();
        public readonly List<Matrix4x4[]> Feet = new List<Matrix4x4[]>();
        public bool Dirty = true;
    }
    internal readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(StringComparer.Ordinal);
    private readonly Dictionary<int, string> groupOf = new Dictionary<int, string>();
    private readonly Dictionary<int, float> loose = new Dictionary<int, float>();
    private readonly SortedDictionary<int, List<(PNPlacedObject Placed, float Lift)>> decorOf = new SortedDictionary<int, List<(PNPlacedObject, float)>>();   // chunk -> its decor with a model look
    private bool decorDirty;
    public int Drawn => groupOf.Count;
    public int DecorDrawn { get; private set; }
    public int DrawCallsLastFrame { get; private set; }
    public double RebuildMilliseconds { get; private set; }
    public bool Shows(int id) => groupOf.ContainsKey(id);

    public PNPlaceableModelView(PNGridWorldData data, PNGridPlacements placements, Transform root, Func<PNPlacedObject, PNPlacedObject> supportOf)
    { this.data = data; this.placements = placements; this.root = root; this.supportOf = supportOf; PNPlaceableModelInk.Add(this); }
    internal Transform Root => root;

    public static bool Draws(PNPlacedObject placed) => placed?.Definition.Settings.Look != null && placed.Definition.Settings.Look.IsModel && PNPlaceableModels.Drawable(placed.Definition);

    public void Added(PNPlacedObject placed)
    {
        if (!Draws(placed)) return;
        var look = placed.Definition.Settings.Look; var model = look.ModelOf(placed.Style);
        if (!PNPlaceableModels.TryGet(look, model, out var loaded)) return;
        var key = PNPlaceableModels.Key(look, model);
        if (!groups.TryGetValue(key, out var group)) groups[key] = group = new Group { Model = loaded };
        group.Ids.Add(placed.Id); group.Dirty = true; groupOf[placed.Id] = key;
        MarkAbove(placed);
    }
    public void Removed(PNPlacedObject placed)
    {
        loose.Remove(placed.Id);
        if (groupOf.TryGetValue(placed.Id, out var key)) { groupOf.Remove(placed.Id); if (groups.TryGetValue(key, out var group)) { group.Ids.Remove(placed.Id); group.Dirty = true; } }
        MarkAbove(placed);
    }
    // what stands on a thing follows its top: every group is rebuilt (cheap; a top thing is rare)
    private void MarkAbove(PNPlacedObject placed) { if (placed.Definition.Settings.Look?.Top > 0) foreach (var g in groups.Values) g.Dirty = true; }
    public void Hit(PNPlacedObject placed)
    {
        if (!groupOf.TryGetValue(placed.Id, out var key)) return;
        loose[placed.Id] = Time.time + PNPlaceableLookView.ShakeSeconds; groups[key].Dirty = true;
    }
    // TW3: the cracks of a half worked thing changed.
    public void Cracked(PNPlacedObject placed) { if (groupOf.TryGetValue(placed.Id, out var key)) groups[key].Dirty = true; }
    public void Reload() { HideGhost(); groups.Clear(); groupOf.Clear(); loose.Clear(); foreach (var p in placements.All) Added(p); decorDirty = true; }

    // The decor of a chunk whose look is a model (previews without id, and how far each is lifted), in place of what it had; null or empty = none.
    public void SetDecor(int chunk, List<(PNPlacedObject Placed, float Lift)> decor)
    {
        bool none = decor == null || decor.Count == 0;
        if (none && !decorOf.ContainsKey(chunk)) return;
        if (none) decorOf.Remove(chunk); else decorOf[chunk] = decor;
        decorDirty = true;
    }
    private void GroupDecor()
    {
        decorDirty = false; DecorDrawn = 0;
        foreach (var g in groups.Values) if (g.Decor.Count > 0) { g.Decor.Clear(); g.Dirty = true; }
        foreach (var list in decorOf.Values) foreach (var d in list)
        {
            if (!Draws(d.Placed)) continue;
            var look = d.Placed.Definition.Settings.Look; var model = look.ModelOf(d.Placed.Style);
            if (!PNPlaceableModels.TryGet(look, model, out var loaded)) continue;
            var key = PNPlaceableModels.Key(look, model);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = new Group { Model = loaded };
            group.Decor.Add(d); group.Dirty = true; DecorDrawn++;
        }
    }
    // What the ink's masks tell two things apart by: a placed thing's id + 1; a decor has no id, so a number from its spot, above every id and still exact in a float.
    private static float MaskOf(PNPlacedObject placed)
    {
        if (placed.Id >= 0) return placed.Id + 1;
        var (x, z) = placed.Fine ?? (placed.X, placed.Z); return 8388608 + (unchecked((uint)(x * 73856093 ^ z * 19349663)) & 0x7FFFFF);
    }

    private Matrix4x4 MatrixOf(PNPlacedObject placed, float lift, PNPlaceableModels.Model model, out Vector4 bob, out Vector4 box, out Vector4 shadeAt, out Matrix4x4 foot)
    {
        var look = placed.Definition.Settings.Look;
        var support = supportOf(placed);
        var pose = PNLookPlacement.ModelPose(placed, data.CellSize, support);
        float scale = PNModelData.FitScale(model.Bounds, look.Width, look.Height);
        float ground = data.Height(Mathf.Clamp(placed.X, 0, data.Width - 1), Mathf.Clamp(placed.Z, 0, data.Depth - 1));
        var anchor = new Vector3(pose.X, ground + pose.Y + lift, pose.Z);
        if (loose.TryGetValue(placed.Id, out var end))
        {
            float left = Mathf.Max(0f, end - Time.time) / PNPlaceableLookView.ShakeSeconds;
            anchor.x += Mathf.Sin(Time.time * 70f + placed.Id) * PNPlaceableLookView.ShakeMetres * left;
        }
        bob = new Vector4(pose.BobAmplitude, pose.BobPeriod, pose.Phase, 0);
        // the drawn shadow: ground height (world), on/off (none on a top or hanging), lift; the foot patch over the footprint, reaching a little beyond it
        // a model on a top casts onto the ground from its height like a lifted one (continuing its support's shadow), without a foot patch (10.15)
        bool shades = placed.Definition.Settings.Tier != PNPlaceTier.Hang;
        shadeAt = new Vector4(root.TransformPoint(new Vector3(0, ground, 0)).y, shades ? (float)look.ShadowCast : 0, pose.Y + lift, shades && support == null ? (float)look.ShadowFoot : 0);   // y, w: the look's `shadow` multipliers
        var area = placed.Area(data.CellSize);
        foot = root.localToWorldMatrix * Matrix4x4.TRS(new Vector3(area.X + anchor.x - pose.X, ground + .015f, area.Z), Quaternion.identity, new Vector3(area.SizeX * .5f * 1.4f, 1, area.SizeZ * .5f * 1.4f));   // a little beyond the footprint: the model covers its own footprint
        var b = model.Bounds;
        box = new Vector4(Mathf.Max(b.X1 - b.X0, b.Z1 - b.Z0) * scale * .5f, (b.Y1 - b.Y0) * scale, 0, 0);
        return root.localToWorldMatrix * Matrix4x4.TRS(anchor, Quaternion.Euler(0, 90f * pose.Turns, 0), Vector3.one * scale) * Matrix4x4.Translate(-model.BottomCentre);
    }

    private void Rebuild(Group group)
    {
        group.Matrices.Clear(); group.Counts.Clear(); group.Blocks.Clear(); group.Feet.Clear(); group.Foot = false;
        var ids = group.Ids.ToList();
        int total = ids.Count + group.Decor.Count;
        for (int start = 0; start < total; start += Batch)
        {
            int n = Math.Min(Batch, total - start);
            var matrices = new Matrix4x4[n]; var bobs = new Vector4[n]; var boxes = new Vector4[n]; var things = new Vector4[n]; var shades = new Vector4[n]; var feet = new Matrix4x4[n];
            for (int i = 0; i < n; i++)
            {
                int at = start + i; float lift = 0; PNPlacedObject placed;
                if (at < ids.Count) placed = placements.Get(ids[at]); else (placed, lift) = group.Decor[at - ids.Count];
                if (placed == null) { matrices[i] = feet[i] = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.zero); continue; }
                matrices[i] = MatrixOf(placed, lift, group.Model, out bobs[i], out boxes[i], out shades[i], out feet[i]);
                things[i] = new Vector4(MaskOf(placed), placed.Definition.Settings.Look.Perspective ? 1 : 0, PNWorkShare.Crack(placed.WorkShare), PNPlaceableLookView.CrackSeed(placed)); if (shades[i].w > 0) group.Foot = true;
            }
            var block = new MaterialPropertyBlock(); block.SetVectorArray(BobId, bobs); block.SetVectorArray(BoxId, boxes); block.SetVectorArray(ThingId, things); block.SetVectorArray(ShadeAtId, shades); block.SetVector(ShadeBottomId, group.Model.BottomCentre);
            group.Feet.Add(feet);
            group.Matrices.Add(matrices); group.Counts.Add(n); group.Blocks.Add(block);
        }
        group.Dirty = false;
    }

    // Once per frame (PNPlaceableLookView.LateUpdate, after the fade globals are set). `camera`: only for that camera (a check rendering by hand); every camera otherwise.
    public void Draw(Camera camera = null)
    {
        if (loose.Count > 0)
        {
            foreach (var id in loose.Where(p => p.Value <= Time.time).Select(p => p.Key).ToList()) loose.Remove(id);
            foreach (var id in loose.Keys) if (groupOf.TryGetValue(id, out var k)) groups[k].Dirty = true;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew(); bool rebuilt = false;
        if (decorDirty) GroupDecor();
        foreach (var group in groups.Values) if (group.Dirty) { Rebuild(group); rebuilt = true; }
        if (rebuilt) RebuildMilliseconds = clock.Elapsed.TotalMilliseconds;
        int calls = 0;
        EnsureShade(); PNPlaceableModelInk.SetSolid();
        var bounds = new Bounds(root.position + new Vector3(data.Width * data.CellSize * .5f, 0, data.Depth * data.CellSize * .5f), new Vector3(data.Width * data.CellSize + 40, 120, data.Depth * data.CellSize + 40));
        foreach (var group in groups.Values)
        {
            var model = group.Model; if (model.Mesh == null) continue;
            for (int s = 0; s < model.Materials.Length; s++)
            {
                var material = model.Materials[s]; material.SetVector(BottomId, model.BottomCentre);
                for (int b = 0; b < group.Matrices.Count; b++)
                {
                    var rp = new RenderParams(material) { worldBounds = bounds, matProps = group.Blocks[b], shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = root.gameObject.layer, camera = camera };
                    Graphics.RenderMeshInstanced(rp, model.Mesh, s, group.Matrices[b], group.Counts[b]);
                    calls++;
                    if (shadowMaterial == null) continue;
                    var sp = rp; sp.material = shadowMaterial;
                    Graphics.RenderMeshInstanced(sp, model.Mesh, s, group.Matrices[b], group.Counts[b]);
                    calls++;
                }
            }
            if (footMaterial != null && group.Foot)
                for (int b = 0; b < group.Feet.Count; b++)
                {
                    var fp = new RenderParams(footMaterial) { worldBounds = bounds, matProps = group.Blocks[b], shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = root.gameObject.layer, camera = camera };
                    Graphics.RenderMeshInstanced(fp, footQuad, 0, group.Feet[b], group.Counts[b]);
                    calls++;
                }
        }
        DrawCallsLastFrame = calls;
    }

    private static void EnsureShade()
    {
        if (shadowMaterial != null) return;
        var shader = Shader.Find("Hidden/PN/PlaceableModelShade");
        if (shader == null) { Debug.LogWarning("Hidden/PN/PlaceableModelShade is missing; model shadows are not drawn."); return; }
        shadowMaterial = new Material(shader) { name = "PN Placeable Model (shadow)", hideFlags = HideFlags.HideAndDontSave, enableInstancing = true };
        shadowMaterial.SetFloat("_Mode", 1); shadowMaterial.SetFloat("_StencilRef", PNDrawnShadows.StencilBit); shadowMaterial.SetFloat("_StencilComp", (float)CompareFunction.NotEqual); shadowMaterial.SetFloat("_StencilPass", (float)StencilOp.Replace);
        footMaterial = new Material(shader) { name = "PN Placeable Model (foot)", hideFlags = HideFlags.HideAndDontSave, enableInstancing = true };
        footMaterial.SetFloat("_Mode", 2);
        footQuad = new Mesh { name = "PN shadow foot quad", hideFlags = HideFlags.HideAndDontSave };
        footQuad.SetVertices(new[] { new Vector3(-1, 0, -1), new Vector3(1, 0, -1), new Vector3(1, 0, 1), new Vector3(-1, 0, 1) });
        footQuad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
        footQuad.RecalculateBounds();
    }

    // ---- the hand's preview (Docs/PlaceablePlan.md 10.32) ----
    private static readonly int GhostTintId = Shader.PropertyToID("_GhostTint"), GhostBottomId = Shader.PropertyToID("_GhostBottom");
    private GameObject ghost; private MeshRenderer ghostDepth, ghostColour; private PNPlaceableModels.Model ghostModel; private Material[] ghostMaterials;

    // Shows `candidate` (a preview, never placed) see-through with `tint` where its model would stand; false when its model is not loaded.
    public bool ShowGhost(PNPlacedObject candidate, Color tint)
    {
        var look = candidate?.Definition.Settings.Look;
        if (look == null || !look.IsModel || !PNPlaceableModels.TryGet(look, look.ModelOf(candidate.Style), out var model) || model.Mesh == null || !MakeGhost(model)) { HideGhost(); return false; }
        var matrix = MatrixOf(candidate, 0, model, out var bob, out _, out _, out _);
        ghost.transform.SetPositionAndRotation(matrix.GetPosition(), matrix.rotation); ghost.transform.localScale = matrix.lossyScale;
        var block = new MaterialPropertyBlock(); block.SetColor(GhostTintId, tint); block.SetVector(BobId, bob);
        block.SetVector(GhostBottomId, new Vector4(model.BottomCentre.x, model.BottomCentre.y, model.BottomCentre.z, look.Perspective ? 1 : 0));
        ghostDepth.SetPropertyBlock(block); ghostColour.SetPropertyBlock(block);
        ghost.SetActive(true); return true;
    }
    public void HideGhost() { if (ghost != null) ghost.SetActive(false); }

    private bool MakeGhost(PNPlaceableModels.Model model)
    {
        if (ghost != null && ReferenceEquals(ghostModel, model)) return true;
        var shader = Resources.Load<Shader>("PNPlaceableModelGhost"); if (shader == null) return false;
        if (ghost == null)
        {
            ghost = new GameObject("model preview"); ghost.transform.SetParent(root, false); ghost.layer = root.gameObject.layer;
            MeshRenderer Part(string name)
            {
                var go = new GameObject(name); go.transform.SetParent(ghost.transform, false); go.layer = ghost.layer; go.AddComponent<MeshFilter>();
                var r = go.AddComponent<MeshRenderer>(); r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.sortingOrder = 20; return r;
            }
            ghostDepth = Part("depth"); ghostColour = Part("colour");
        }
        FreeGhostMaterials();
        int n = model.Materials.Length; var depth = new Material[n]; var colour = new Material[n];
        for (int i = 0; i < n; i++)
        {
            Material Make(bool first)
            {
                var m = new Material(shader) { name = "PN Placeable Model (preview)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent + (first ? 3 : 4) };
                m.SetTexture("_MainTex", model.Materials[i].GetTexture("_MainTex")); m.SetColor("_BaseColor", model.Materials[i].GetColor("_BaseColor")); m.SetFloat("_Cutoff", model.Materials[i].GetFloat("_Cutoff"));
                m.SetFloat("_ColorMask", first ? 0 : 15); m.SetFloat("_ZWrite", first ? 1 : 0); return m;
            }
            depth[i] = Make(true); colour[i] = Make(false);
        }
        ghostMaterials = depth.Concat(colour).ToArray(); ghostModel = model;
        ghostDepth.sharedMaterials = depth; ghostColour.sharedMaterials = colour;
        ghostDepth.GetComponent<MeshFilter>().sharedMesh = model.Mesh; ghostColour.GetComponent<MeshFilter>().sharedMesh = model.Mesh;
        return true;
    }
    // ---- the outline of what a tool points at (Docs/ToolWorkPlan.md 5, TW3) ----
    private static readonly int OutlineColourId = Shader.PropertyToID("_OutlineColour"), ShiftId = Shader.PropertyToID("_Shift");
    private static readonly Vector2[] shifts = { new Vector2(1, 0), new Vector2(-1, 0), new Vector2(0, 1), new Vector2(0, -1), new Vector2(.7f, .7f), new Vector2(-.7f, .7f), new Vector2(.7f, -.7f), new Vector2(-.7f, -.7f) };
    private static Material outlineMark, outlineDraw;
    // Once per frame while it is pointed at; nothing is kept. `pixels`: how wide, on a screen 1080 high. False when its model is not loaded.
    public bool DrawOutline(PNPlacedObject placed, Color colour, float pixels, Camera camera = null)
    {
        var look = placed?.Definition.Settings.Look;
        if (look == null || !look.IsModel || !PNPlaceableModels.TryGet(look, look.ModelOf(placed.Style), out var model) || model.Mesh == null) return false;
        if (outlineMark == null)
        {
            var shader = Resources.Load<Shader>("PNPlaceableModelOutline"); if (shader == null) return false;
            outlineMark = new Material(shader) { name = "PN Placeable Model (outline mark)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent + 4 };
            outlineMark.SetFloat("_ColorMask", 0); outlineMark.SetFloat("_StencilComp", (float)CompareFunction.Always); outlineMark.SetFloat("_StencilPass", (float)StencilOp.Replace);
            outlineDraw = new Material(shader) { name = "PN Placeable Model (outline)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent + 5 };
        }
        var matrix = MatrixOf(placed, 0, model, out var bob, out _, out _, out _);
        float width = pixels * Mathf.Max(1f, Screen.height / 1080f);
        var bounds = new Bounds(matrix.MultiplyPoint3x4(model.BottomCentre), Vector3.one * ((float)PNLookLimits.MaxSize * 2 + 4));
        for (int i = -1; i < shifts.Length; i++)
        {
            for (int s = 0; s < model.Materials.Length; s++)
            {
                var block = new MaterialPropertyBlock(); block.SetColor(OutlineColourId, colour); block.SetVector(BobId, bob);
                block.SetVector(GhostBottomId, new Vector4(model.BottomCentre.x, model.BottomCentre.y, model.BottomCentre.z, look.Perspective ? 1 : 0));
                block.SetVector(ShiftId, i < 0 ? Vector4.zero : (Vector4)(shifts[i] * width));
                var texture = model.Materials[s].GetTexture("_MainTex"); if (texture != null) block.SetTexture("_MainTex", texture); block.SetFloat("_Cutoff", model.Materials[s].GetFloat("_Cutoff"));
                var rp = new RenderParams(i < 0 ? outlineMark : outlineDraw) { worldBounds = bounds, matProps = block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = root.gameObject.layer, camera = camera };
                Graphics.RenderMesh(rp, model.Mesh, s, matrix);
            }
        }
        return true;
    }

    private void FreeGhostMaterials() { if (ghostMaterials != null) foreach (var m in ghostMaterials) if (m != null) UnityEngine.Object.DestroyImmediate(m); ghostMaterials = null; ghostModel = null; }

    public void Dispose() { PNPlaceableModelInk.Remove(this); FreeGhostMaterials(); if (ghost != null) UnityEngine.Object.DestroyImmediate(ghost); ghost = null; decorOf.Clear(); DecorDrawn = 0; groups.Clear(); groupOf.Clear(); loose.Clear(); }
}
#endif
