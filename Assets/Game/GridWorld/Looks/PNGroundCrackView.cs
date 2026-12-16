#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The cracks of half dug ground (Docs/ToolWorkPlan.md 5, TW4): a see-through square on each such ground cell, the same crack pattern as on things, lying right on the ground and under everything that
//     stands there. Every machine draws it from PNGroundWork (the host's own, or a client's copy). A hit shakes the square for a moment.
// VI: Vết nứt của ô nền đang đào dở: một tấm trong suốt nằm sát nền, cùng kiểu nứt với vật đặt. Trúng một nhát thì rung nhẹ.
public sealed class PNGroundCrackView : MonoBehaviour
{
    private PNGroundWork ground; private PNGridWorldData data;
    private Mesh mesh; private MeshRenderer picture; private static Material material;
    private bool dirty = true;
    private readonly Dictionary<int, float> shaking = new Dictionary<int, float>();
    // Cells drawn now (for checks), and the hits shown.
    public int Drawn { get; private set; }
    public int Struck { get; private set; }

    public static PNGroundCrackView Create(Transform root, PNGridWorldData data, PNGroundWork ground)
    {
        var go = new GameObject("PN ground cracks"); go.transform.SetParent(root, false);
        var view = go.AddComponent<PNGroundCrackView>(); view.ground = ground; view.data = data; ground.Changed += view.OnChanged; return view;
    }
    private void OnChanged(int cell, bool struck) { dirty = true; if (struck) { Struck++; shaking[cell] = Time.time + PNPlaceableLookView.ShakeSeconds; } }
    private void LateUpdate()
    {
        if (ground == null || !dirty && shaking.Count == 0) return;
        dirty = false; Rebuild();
        foreach (var cell in shaking.Where(p => p.Value <= Time.time).Select(p => p.Key).ToList()) { shaking.Remove(cell); dirty = true; }
    }
    private void Rebuild()
    {
        var positions = new List<Vector3>(); List<Vector4> zero = new List<Vector4>(), corners = new List<Vector4>(), extras = new List<Vector4>(), shades = new List<Vector4>(); var indices = new List<int>();
        float side = data.GroundFactor * data.CellSize, half = side * .5f; Drawn = 0;
        foreach (var cell in ground.Cells)
        {
            int stage = PNWorkShare.Crack(ground.ShareOf(cell)); if (stage == 0) continue;
            var (gx, gz) = ground.At(cell); float end = shaking.TryGetValue(cell, out var until) ? Mathf.Max(0f, until - Time.time) / PNPlaceableLookView.ShakeSeconds : 0f;
            var anchor = new Vector3((gx + .5f) * side + Mathf.Sin(Time.time * 70f + cell) * PNPlaceableLookView.ShakeMetres * end, data.Height(gx * data.GroundFactor, gz * data.GroundFactor) + .01f, (gz + .5f) * side);
            var shade = new Vector4(0, 0, stage, Mathf.Repeat(cell * .61803f, 1f) * 8f); int b = positions.Count;
            foreach (var (x, z) in new[] { (-half, -half), (half, -half), (half, half), (-half, half) }) { positions.Add(anchor); zero.Add(Vector4.zero); corners.Add(new Vector4(x, z, 0, 0)); extras.Add(new Vector4(0, 0, half, half)); shades.Add(shade); }
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1); indices.Add(b); indices.Add(b + 3); indices.Add(b + 2); Drawn++;
        }
        if (Drawn == 0) { if (picture != null) picture.enabled = false; return; }
        if (material == null) material = PNPlaceableLookView.GroundCracks(); if (material == null) return;
        if (mesh == null)
        {
            mesh = new Mesh { name = "PN ground cracks", hideFlags = HideFlags.HideAndDontSave }; gameObject.AddComponent<MeshFilter>().sharedMesh = mesh; picture = gameObject.AddComponent<MeshRenderer>();
            picture.sharedMaterial = material; picture.sortingOrder = PNGridWorldHost.GroundSortingOrder + 1; picture.shadowCastingMode = ShadowCastingMode.Off; picture.receiveShadows = false;
        }
        mesh.Clear(); mesh.SetVertices(positions); mesh.SetUVs(0, zero); mesh.SetUVs(1, corners); mesh.SetUVs(2, extras); mesh.SetUVs(3, zero); mesh.SetUVs(4, shades); mesh.SetTriangles(indices, 0, false);
        mesh.bounds = new Bounds(new Vector3(data.Width * data.CellSize * .5f, 0, data.Depth * data.CellSize * .5f), new Vector3(data.Width * data.CellSize + 4, 80, data.Depth * data.CellSize + 4));
        picture.enabled = true;
    }
    private void OnDestroy() { if (ground != null) ground.Changed -= OnChanged; ground = null; if (mesh != null) DestroyImmediate(mesh); }
}
#endif
