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
// VI: Vẽ vật đặt mô hình 3D bằng vẽ nhân bản trên GPU: mỗi mô hình một mảng ma trận, dựng lại khi có vật đến, đi hoặc rung.
public sealed class PNPlaceableModelView : IDisposable
{
    public const int Batch = 1023;
    private static readonly int BobId = Shader.PropertyToID("_Bob"), BoxId = Shader.PropertyToID("_Box"), ThingId = Shader.PropertyToID("_Thing"), BottomId = Shader.PropertyToID("_BottomCentre"), ShadeAtId = Shader.PropertyToID("_ShadeAt");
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
    public int Drawn => groupOf.Count;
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
    public void Reload() { groups.Clear(); groupOf.Clear(); loose.Clear(); foreach (var p in placements.All) Added(p); }

    private Matrix4x4 MatrixOf(PNPlacedObject placed, PNPlaceableModels.Model model, out Vector4 bob, out Vector4 box, out Vector4 shadeAt, out Matrix4x4 foot)
    {
        var look = placed.Definition.Settings.Look;
        var support = supportOf(placed);
        var pose = PNLookPlacement.ModelPose(placed, data.CellSize, support);
        float scale = PNModelData.FitScale(model.Bounds, look.Width, look.Height);
        float ground = data.Height(Mathf.Clamp(placed.X, 0, data.Width - 1), Mathf.Clamp(placed.Z, 0, data.Depth - 1));
        var anchor = new Vector3(pose.X, ground + pose.Y, pose.Z);
        if (loose.TryGetValue(placed.Id, out var end))
        {
            float left = Mathf.Max(0f, end - Time.time) / PNPlaceableLookView.ShakeSeconds;
            anchor.x += Mathf.Sin(Time.time * 70f + placed.Id) * PNPlaceableLookView.ShakeMetres * left;
        }
        bob = new Vector4(pose.BobAmplitude, pose.BobPeriod, pose.Phase, 0);
        // the drawn shadow: ground height (world), on/off (none on a top or hanging), lift; the foot patch over the footprint, reaching a little beyond it
        // a model on a top casts onto the ground from its height like a lifted one (continuing its support's shadow), without a foot patch (10.15)
        bool shades = placed.Definition.Settings.Tier != PNPlaceTier.Hang;
        shadeAt = new Vector4(root.TransformPoint(new Vector3(0, ground, 0)).y, shades ? (float)look.ShadowCast : 0, pose.Y, shades && support == null ? (float)look.ShadowFoot : 0);   // y, w: the look's `shadow` multipliers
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
        for (int start = 0; start < ids.Count; start += Batch)
        {
            int n = Math.Min(Batch, ids.Count - start);
            var matrices = new Matrix4x4[n]; var bobs = new Vector4[n]; var boxes = new Vector4[n]; var things = new Vector4[n]; var shades = new Vector4[n]; var feet = new Matrix4x4[n];
            for (int i = 0; i < n; i++)
            {
                var placed = placements.Get(ids[start + i]);
                if (placed == null) { matrices[i] = feet[i] = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.zero); continue; }
                matrices[i] = MatrixOf(placed, group.Model, out bobs[i], out boxes[i], out shades[i], out feet[i]);
                things[i] = new Vector4(placed.Id + 1, 0, 0, 0); if (shades[i].w > 0) group.Foot = true;
            }
            var block = new MaterialPropertyBlock(); block.SetVectorArray(BobId, bobs); block.SetVectorArray(BoxId, boxes); block.SetVectorArray(ThingId, things); block.SetVectorArray(ShadeAtId, shades);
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
        foreach (var group in groups.Values) if (group.Dirty) { Rebuild(group); rebuilt = true; }
        if (rebuilt) RebuildMilliseconds = clock.Elapsed.TotalMilliseconds;
        int calls = 0;
        EnsureShade();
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

    public void Dispose() { PNPlaceableModelInk.Remove(this); groups.Clear(); groupOf.Clear(); loose.Clear(); }
}
#endif
