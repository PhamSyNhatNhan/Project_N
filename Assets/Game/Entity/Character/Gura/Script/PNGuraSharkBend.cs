#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The water shark's body bent along a curve without bones. The model's rest shape (jaws shut, with the way to jaws wide beside it) is taken once into one still mesh shared by every shark:
//     normals smoothed and every triangle split in four on a rounded surface. A draw sends only the curve (Stations points and their turns, through the renderer's property block); the vertex
//     shader (GuraWater, `_Bent`) places every vertex at its own distance behind the head. No joint can crease or cave in, however hard the curve.
// VI: Than ca map uon theo duong cong lien (khong dung xuong): luoi dung yen dung chung, moi lan ve chi gui duong cong, vertex shader dat dinh.
internal sealed class PNGuraSharkBend : IDisposable
{
    internal const float ShutGape = -.85f, WideGape = 1.3f;
    // The same number as in GuraWater.shader.
    private const int Stations = 64;

    private static readonly int BendAt = Shader.PropertyToID("_BendAt"), BendTurn = Shader.PropertyToID("_BendTurn"),
        BendShape = Shader.PropertyToID("_BendShape"), BendAnchor = Shader.PropertyToID("_BendAnchor");

    // The prepared shape, shared by every shark: positions and normals in the model's own space with the jaws shut; uv1 and uv2 carry the way to the jaws wide.
    private static Mesh shared;
    private static float nose, tail, round;

    private readonly GameObject node;
    private readonly MeshRenderer renderer;
    private readonly Vector4[] at = new Vector4[Stations], turn = new Vector4[Stations];

    internal MeshRenderer Renderer => renderer;
    internal static bool Prepared => shared != null;

    // Stands on its own in `scene`: the shader places its vertices in world space.
    internal PNGuraSharkBend(UnityEngine.SceneManagement.Scene scene, int layer, Material[] materials)
    {
        node = new GameObject("Gura shark bent body") { layer = layer };
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(node, scene);
        node.AddComponent<MeshFilter>().sharedMesh = shared;
        renderer = node.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = materials;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        node.SetActive(false);
    }

    // Takes the shape from the model: `pose` puts the rig at rest with the jaws at the given gape.
    internal static void Prepare(SkinnedMeshRenderer skin, Transform source, Action<float> pose)
    {
        if (shared != null || skin == null || skin.sharedMesh == null || !skin.sharedMesh.isReadable) return;
        var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
        Vector3[] Take(float gape, out Vector3[] normal)
        {
            pose(gape);
            skin.forceMatrixRecalculationPerRender = true;
            skin.BakeMesh(baked, true);
            var from = baked.vertices;
            var turned = baked.normals;
            var result = new Vector3[from.Length];
            normal = new Vector3[from.Length];
            for (int i = 0; i < from.Length; i++)
            {
                result[i] = source.InverseTransformPoint(skin.transform.TransformPoint(from[i]));
                normal[i] = source.InverseTransformDirection(skin.transform.TransformDirection(turned[i])).normalized;
            }
            return result;
        }
        var a = Take(ShutGape, out var normalA);
        var b = Take(WideGape, out var normalB);
        var uv = skin.sharedMesh.uv;
        var triangles = skin.sharedMesh.triangles;
        if (Application.isPlaying) UnityEngine.Object.Destroy(baked);
        else UnityEngine.Object.DestroyImmediate(baked);

        // One normal for all the vertices that stand in one place: no facets, and no cracks when the split edges are rounded.
        var places = new Dictionary<Vector3Int, List<int>>();
        for (int i = 0; i < a.Length; i++)
        {
            var key = Vector3Int.RoundToInt(a[i] * 4000f);
            if (!places.TryGetValue(key, out var list)) places[key] = list = new List<int>();
            list.Add(i);
        }
        foreach (var list in places.Values)
        {
            Vector3 sumA = Vector3.zero, sumB = Vector3.zero;
            foreach (int i in list) { sumA += normalA[i]; sumB += normalB[i]; }
            foreach (int i in list) { normalA[i] = sumA.normalized; normalB[i] = sumB.normalized; }
        }

        var pa = new List<Vector3>(a); var pb = new List<Vector3>(b);
        var na = new List<Vector3>(normalA); var nb = new List<Vector3>(normalB);
        var coords = new List<Vector2>(uv);
        var split = new List<int>(triangles.Length * 4);
        var middles = new Dictionary<long, int>();
        // The middle of an edge, lifted onto the rounded surface its two ends describe.
        static Vector3 Rounded(Vector3 first, Vector3 firstNormal, Vector3 second, Vector3 secondNormal)
        {
            Vector3 middle = (first + second) * .5f;
            Vector3 one = middle - firstNormal * Vector3.Dot(middle - first, firstNormal);
            Vector3 two = middle - secondNormal * Vector3.Dot(middle - second, secondNormal);
            return Vector3.Lerp(middle, (one + two) * .5f, .65f);
        }
        int Middle(int i, int j)
        {
            long key = i < j ? (long)i << 32 | (uint)j : (long)j << 32 | (uint)i;
            if (middles.TryGetValue(key, out int found)) return found;
            int index = pa.Count;
            pa.Add(Rounded(pa[i], na[i], pa[j], na[j]));
            pb.Add(Rounded(pb[i], nb[i], pb[j], nb[j]));
            na.Add((na[i] + na[j]).normalized);
            nb.Add((nb[i] + nb[j]).normalized);
            coords.Add((coords[i] + coords[j]) * .5f);
            middles[key] = index;
            return index;
        }
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int i = triangles[t], j = triangles[t + 1], k = triangles[t + 2];
            int ij = Middle(i, j), jk = Middle(j, k), ki = Middle(k, i);
            split.AddRange(new[] { i, ij, ki, ij, j, jk, ki, jk, k, ij, jk, ki });
        }
        var opened = new Vector3[pa.Count];
        var turned = new Vector3[pa.Count];
        nose = float.MinValue; tail = float.MaxValue; round = 0f;
        for (int i = 0; i < pa.Count; i++)
        {
            opened[i] = pb[i] - pa[i];
            turned[i] = nb[i] - na[i];
            nose = Mathf.Max(nose, pa[i].z); tail = Mathf.Min(tail, pa[i].z);
        }
        // The furthest any vertex stands from the line along the body, for the bounds.
        foreach (var points in new[] { pa, pb })
            foreach (var point in points)
                round = Mathf.Max(round, new Vector2(point.x, point.y).magnitude);
        var mesh = new Mesh { name = "Gura shark bend shape", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
        mesh.SetVertices(pa);
        mesh.SetNormals(na);
        mesh.SetUVs(0, coords);
        mesh.SetUVs(1, opened);
        mesh.SetUVs(2, turned);
        mesh.SetTriangles(split, 0);
        shared = mesh;
    }

    // `along`: for a distance behind the head (negative: in front of it) a point of the body's axis and its frame (forward to the nose, up its back).
    // `anchor`: the model's point that stands on the axis at distance 0; `size`: world metres per model unit. The curve goes into `block`, which the caller puts on Renderer.
    internal void Draw(Func<float, (Vector3 At, Quaternion Frame)> along, Vector3 anchor, float size, float gape, MaterialPropertyBlock block)
    {
        if (shared == null) { node.SetActive(false); return; }
        float front = (anchor.z - nose) * size, back = (anchor.z - tail) * size, step = (back - front) / (Stations - 1);
        Vector3 low = default, high = default;
        Vector4 last = default;
        for (int i = 0; i < Stations; i++)
        {
            var there = along(front + step * i);
            Vector3 point = there.At;
            Quaternion frame = there.Frame;
            var next = new Vector4(frame.x, frame.y, frame.z, frame.w);
            // The same turn can be written two ways: keep neighbours on one side, so the shader can blend them.
            if (i > 0 && Vector4.Dot(next, last) < 0f) next = -next;
            at[i] = point; turn[i] = last = next;
            low = i == 0 ? point : Vector3.Min(low, point);
            high = i == 0 ? point : Vector3.Max(high, point);
        }
        block.SetVectorArray(BendAt, at);
        block.SetVectorArray(BendTurn, turn);
        block.SetVector(BendShape, new Vector4(front, 1f / step, size, (gape - ShutGape) / (WideGape - ShutGape)));
        block.SetVector(BendAnchor, anchor);
        // The body lives in world space: its node stands at nothing, and its bounds follow the curve.
        node.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        var bounds = new Bounds();
        // Jaws opened past the wide shape reach a little further than either.
        float reach = round * size * 1.25f;
        bounds.SetMinMax(low - Vector3.one * reach, high + Vector3.one * reach);
        renderer.localBounds = bounds;
        node.SetActive(true);
    }

    internal void Hide() { if (node != null) node.SetActive(false); }

    public void Dispose()
    {
        if (node == null) return;
        // The shape stays: it is shared.
        if (Application.isPlaying) UnityEngine.Object.Destroy(node);
        else UnityEngine.Object.DestroyImmediate(node);
    }
}
#endif
