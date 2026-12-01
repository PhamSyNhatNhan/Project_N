#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// EN: One material's share of the finisher's picture: geometry rebuilt every draw (UVs, normals, vertex colour) and its own copy of an All In 1 material whose shader clock is the Action's age.
//     Points are given in world space. The game loads the exported material (Resources/PNVfx/GuraTideSlam); until it is exported the Editor reads the authored one and a Player build shows
//     nothing on this layer.
// VI: Mot lop hinh cua don ket: luoi dung lai moi lan ve + ban sao material All In 1, dong ho shader theo tuoi cua Action.
internal sealed class PNGuraTideLayer : IDisposable
{
    private const string Exported = "PNVfx/GuraTideSlam/";
    private const string Authored = "Assets/VFX/AllIn1/Materials/GuraTideSlam/";
    // The materials of the Ultimate inside Burst: flowing water and its froth (exported as Resources/PNVfx/GuraUlt; the finisher's floor band stands in if they are missing).
    private const string UltExported = "PNVfx/GuraUlt/";
    private const string UltAuthored = "Assets/VFX/AllIn1/Materials/GuraUlt/";

    private readonly GameObject node;
    private readonly Mesh mesh;
    private readonly Material material;
    private readonly List<Vector3> points = new(512);
    private readonly List<Vector3> normals = new(512);
    private readonly List<Color> colors = new(512);
    private readonly List<Vector2> uv = new(512);
    private readonly List<int> triangles = new(1536);
    // Multiplies every vertex alpha added while it is set (the finisher fades all of itself at once when a Dash cuts it).
    internal float Opacity = 1f;

    internal PNGuraTideLayer(Transform owner, string name, bool ult = false)
    {
        node = new GameObject("Gura tide slam " + name) { layer = owner.gameObject.layer };
        node.transform.SetParent(owner, false);
        mesh = new Mesh { name = node.name, hideFlags = HideFlags.HideAndDontSave };
        mesh.MarkDynamic();
        node.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = node.AddComponent<MeshRenderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        var source = Resources.Load<Material>((ult ? UltExported : Exported) + name);
#if UNITY_EDITOR
        if (source == null) source = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>((ult ? UltAuthored : Authored) + name + ".mat");
#endif
        if (source == null && ult) source = Resources.Load<Material>(Exported + "Floor");
        if (source != null)
        {
            material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
            material.renderQueue = source.renderQueue;
            renderer.sharedMaterial = material;
        }
        node.SetActive(false);
    }

    // Prewarm entry (PNGuraContent): the exported materials' shader variants go into the warm-up queue. Nothing is exported yet: then there is nothing to warm.
    internal static void Warm()
    {
        foreach (var folder in new[] { Exported, UltExported })
            foreach (var source in Resources.LoadAll<Material>(folder.TrimEnd('/')))
                if (source != null && source.shader != null) PNShaderWarmup.Enqueue(source.shader, source.shaderKeywords);
    }

    internal void Begin()
    {
        points.Clear();
        normals.Clear();
        colors.Clear();
        uv.Clear();
        triangles.Clear();
    }

    // Adds one vertex and returns its index. `color` is the sRGB colour as authored; its alpha is the opacity (or, on a dissolving material, how whole it still is).
    internal int Vertex(Vector3 at, Vector2 coordinate, Color color, Vector3 normal = default)
    {
        points.Add(node.transform.InverseTransformPoint(at));
        normals.Add(node.transform.InverseTransformDirection(normal == default ? Vector3.up : normal));
        float alpha = Mathf.Clamp01(color.a * Opacity);
        color = color.linear;
        color.a = alpha;
        colors.Add(color);
        uv.Add(coordinate);
        return points.Count - 1;
    }

    internal void Quad(int a, int b, int c, int d)
    {
        triangles.Add(a); triangles.Add(b); triangles.Add(c);
        triangles.Add(a); triangles.Add(c); triangles.Add(d);
    }

    // A square facing the camera.
    internal void Sprite(Vector3 at, float size, Color color, Vector3 right, Vector3 up)
    {
        int a = Vertex(at - right * size - up * size, new Vector2(0f, 0f), color);
        int b = Vertex(at - right * size + up * size, new Vector2(0f, 1f), color);
        int c = Vertex(at + right * size + up * size, new Vector2(1f, 1f), color);
        int d = Vertex(at + right * size - up * size, new Vector2(1f, 0f), color);
        Quad(a, b, c, d);
    }

    // A band along a path, facing the camera: `half` its half width, `color` its colour at 0..1 along. `tile` > 0: the texture repeats every `tile` metres instead of being
    // stretched once over the whole path, so long and short bands carry the same grain.
    internal void Ribbon(List<Vector3> path, Func<float, float> half, Func<float, Color> color, Vector3 view, float tile = 0f)
    {
        int count = path.Count;
        if (count < 2) return;
        int before = -1;
        float run = 0f;
        for (int i = 0; i < count; i++)
        {
            float u = i / (count - 1f);
            if (i > 0) run += Vector3.Distance(path[i], path[i - 1]);
            float along = tile > 0f ? run / tile : u;
            Vector3 tangent = path[Mathf.Min(count - 1, i + 1)] - path[Mathf.Max(0, i - 1)];
            Vector3 across = Vector3.Cross(view, tangent);
            across = across.sqrMagnitude < 1e-10f ? Vector3.right : across.normalized;
            across *= half(u);
            Color c = color(u);
            int now = Vertex(path[i] - across, new Vector2(along, 0f), c);
            Vertex(path[i] + across, new Vector2(along, 1f), c);
            if (before >= 0) Quad(before, before + 1, now + 1, now);
            before = now;
        }
    }

    internal void Draw(float age)
    {
        if (mesh == null) return;
        mesh.Clear();
        if (points.Count > 0)
        {
            mesh.SetVertices(points);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
        }
        if (material != null)
        {
            material.SetFloat("_VfxTimeOn", 1f);
            material.SetFloat("_VfxTime", age);
        }
        node.SetActive(points.Count > 0 && material != null);
    }

    internal void Hide() { if (node != null) node.SetActive(false); }

    public void Dispose()
    {
        if (node == null) return;
        Free(material);
        Free(mesh);
        Free(node);
    }

    private static void Free(UnityEngine.Object item)
    {
        if (item == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(item);
        else UnityEngine.Object.DestroyImmediate(item);
    }
}
#endif
