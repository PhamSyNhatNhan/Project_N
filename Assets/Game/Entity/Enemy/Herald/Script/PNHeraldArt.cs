#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Shared art of every Starherald effect (the cast and the Sidus crown): one All In 1 atlas (Resources/PNVfx/Herald, source
// Assets/VFX/AllIn1, built from the pack shapes Flare9/Glow7/Line6/Flare4/Circle4/Circle17/Glow3) and the Herald colours
// (project-n-vfx skill: pale blue-violet, near-white cores, violet floor glows, additive; no warm tones).
// Materials are copied once and shared by every user through a lease; the last lease destroys the copies.
public static class PNHeraldArt
{
    public static readonly Color Pale = new Color(.6f, .66f, 1.5f), White = new Color(.92f, .94f, 1.2f), Violet = new Color(.72f, .6f, 1.3f);
    // Atlas cells, 4 x 2, left to right then top to bottom.
    public const int Star = 0, Glow = 1, Line = 2, Flash = 3, Ring = 4, Rays = 5, Soft = 6;
    public const string Exported = "PNVfx/Herald/";
    private const string Authored = "Assets/VFX/AllIn1/Materials/Herald/";
    public static Rect Cell(int index)
    {
        const float pad = 4f / 256f * .25f;   // stay inside the 4 px padding of each 256 px cell (u is in 1024 px, v in 512 px)
        float u = (index % 4) * .25f, v = 1f - (index / 4 + 1) * .5f;
        return new Rect(u + pad, v + pad * 2f, .25f - 2f * pad, .5f - 4f * pad);
    }

    // Edit Mode preview only (Assets/Tests/Core/PNHeraldFxPreview): the camera Herald effects face and the scene their objects go to. Unset in the game.
    public static Camera PreviewCamera;
    public static Scene PreviewScene;
    public static Camera ViewCamera() => PreviewCamera != null ? PreviewCamera : PNCameraFacing.ResolveCamera(null, Application.isPlaying);
    // A top-level effect object lives in the scene of the entity it belongs to (a world's scene unloads it with the world), or in the preview scene.
    public static void Adopt(GameObject node, Scene owner)
    {
        if (node.transform.parent != null) return;
        var scene = PreviewScene.IsValid() ? PreviewScene : owner;
        if (scene.IsValid() && scene.isLoaded && node.scene != scene) SceneManager.MoveGameObjectToScene(node, scene);
    }
    public enum Layer { Above, Floor, OverFloor, WallBack, WallFront, RingWallBack, RingWallFront }
    private static readonly Dictionary<Layer, Material> materials = new Dictionary<Layer, Material>();
    private static int leases;
    public static int LeaseCount => leases;
    public sealed class Lease : IDisposable
    {
        private bool done;
        public Material Get(Layer layer) => done ? null : Material(layer);
        public void Dispose() { if (done) return; done = true; if (--leases == 0) Release(); }
    }
    public static Lease Acquire() { leases++; return new Lease(); }
    private static Material Material(Layer layer)
    {
        if (materials.TryGetValue(layer, out var made) && made != null) return made;
        bool wall = layer >= Layer.WallBack;
        var source = Load(wall ? "Wall" : "Atlas");
        if (source == null) return null;
        var m = new Material(source) { name = "Herald " + layer, hideFlags = HideFlags.HideAndDontSave };
        m.SetFloat("_VfxTimeOn", 1f);
        switch (layer)
        {
            case Layer.Above: m.renderQueue = 3010; break;
            case Layer.Floor: m.renderQueue = 2990; break;
            case Layer.OverFloor: m.renderQueue = 2995; m.SetFloat("_ZTestMode", (float)CompareFunction.Always); break;
            case Layer.WallBack: m.renderQueue = 2985; m.SetFloat("_CullingOption", 1f); break;   // back faces before the puppets
            case Layer.WallFront: m.renderQueue = 3004; m.SetFloat("_CullingOption", 2f); break;  // front faces after them
            case Layer.RingWallBack: m.renderQueue = 2985; m.SetFloat("_CullingOption", 1f); Sideways(m); break;
            case Layer.RingWallFront: m.renderQueue = 3004; m.SetFloat("_CullingOption", 2f); Sideways(m); break;
        }
        materials[layer] = m; return m;
    }
    // The spreading wall's streaks drift round it instead of up (the gathering wall's export scrolls up).
    private static void Sideways(Material m) { m.SetFloat("_TextureScrollXSpeed", .15f); m.SetFloat("_TextureScrollYSpeed", 0f); }
    private static Material Load(string name)
    {
        var source = Resources.Load<Material>(Exported + name);
#if UNITY_EDITOR
        if (source == null) source = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(Authored + name + ".mat");
#endif
        return source;
    }
    private static void Release()
    {
        foreach (var m in materials.Values) Destroy(m);
        materials.Clear();
    }
    // The shader warm-up wants the exported materials.
    public static IEnumerable<Material> WarmMaterials() { foreach (var name in new[] { "Atlas", "Wall" }) { var m = Load(name); if (m != null) yield return m; } }
    public static void Destroy(UnityEngine.Object value)
    {
        if (value == null) return;   // also skips objects a scene unload already destroyed
        if (Application.isPlaying) UnityEngine.Object.Destroy(value); else UnityEngine.Object.DestroyImmediate(value);
    }
}

// A growable batch of atlas quads in world space, written each frame into one mesh (one draw call per batch).
// Positions are world space; the renderer stays at the origin with an identity transform.
public sealed class PNHeraldQuads : IDisposable
{
    private readonly GameObject node; private readonly Mesh mesh; private readonly MeshRenderer renderer;
    private readonly List<Vector3> vertices = new List<Vector3>(); private readonly List<Vector2> uvs = new List<Vector2>();
    private readonly List<Color> colors = new List<Color>(); private readonly List<int> triangles = new List<int>();
    public int Count => vertices.Count / 4;
    public GameObject Node => node;
    public PNHeraldQuads(string name, Material material, int layer, Scene scene = default)
    {
        node = new GameObject(name) { layer = layer }; PNHeraldArt.Adopt(node, scene);
        mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic();
        node.AddComponent<MeshFilter>().sharedMesh = mesh;
        renderer = node.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; renderer.enabled = false;
    }
    public void Begin() { vertices.Clear(); uvs.Clear(); colors.Clear(); triangles.Clear(); }
    // A quad centred on `center`, spanning `right` and `up` (full extents).
    public void Add(Vector3 center, Vector3 right, Vector3 up, int cell, Color color, float alpha)
    {
        if (alpha <= .001f) return;
        int v = vertices.Count; var r = right * .5f; var u = up * .5f; var c = Cell(cell);
        vertices.Add(center - r - u); vertices.Add(center + r - u); vertices.Add(center + r + u); vertices.Add(center - r + u);
        uvs.Add(new Vector2(c.xMin, c.yMin)); uvs.Add(new Vector2(c.xMax, c.yMin)); uvs.Add(new Vector2(c.xMax, c.yMax)); uvs.Add(new Vector2(c.xMin, c.yMax));
        color.a = Mathf.Clamp01(alpha); for (int i = 0; i < 4; i++) colors.Add(color);
        triangles.Add(v); triangles.Add(v + 2); triangles.Add(v + 1); triangles.Add(v); triangles.Add(v + 3); triangles.Add(v + 2);
    }
    // Any four corners (bottom-left, bottom-right, top-right, top-left); u0/u1 pick where across the cell's width the left and right edges read.
    public void Corners(Vector3 bl, Vector3 br, Vector3 tr, Vector3 tl, int cell, float u0, float u1, Color color, float alpha)
    {
        if (alpha <= .001f) return;
        int v = vertices.Count; var c = Cell(cell); float a = Mathf.Lerp(c.xMin, c.xMax, u0), b = Mathf.Lerp(c.xMin, c.xMax, u1);
        vertices.Add(bl); vertices.Add(br); vertices.Add(tr); vertices.Add(tl);
        uvs.Add(new Vector2(a, c.yMin)); uvs.Add(new Vector2(b, c.yMin)); uvs.Add(new Vector2(b, c.yMax)); uvs.Add(new Vector2(a, c.yMax));
        color.a = Mathf.Clamp01(alpha); for (int i = 0; i < 4; i++) colors.Add(color);
        triangles.Add(v); triangles.Add(v + 2); triangles.Add(v + 1); triangles.Add(v); triangles.Add(v + 3); triangles.Add(v + 2);
    }
    // Facing the camera, turned by `roll` degrees in the view plane.
    public void Billboard(Camera camera, Vector3 center, Vector2 size, float roll, int cell, Color color, float alpha)
    {
        var turn = Quaternion.AngleAxis(roll, camera.transform.forward);
        Add(center, turn * camera.transform.right * size.x, turn * camera.transform.up * size.y, cell, color, alpha);
    }
    // Lying on the ground (normal up).
    public void Flat(Vector3 center, float size, int cell, Color color, float alpha) => Add(center, Vector3.right * size, Vector3.forward * size, cell, color, alpha);
    public void End()
    {
        mesh.Clear(); renderer.enabled = vertices.Count > 0; if (vertices.Count == 0) return;
        mesh.SetVertices(vertices); mesh.SetUVs(0, uvs); mesh.SetColors(colors); mesh.SetTriangles(triangles, 0, true);
    }
    private static Rect Cell(int index) => PNHeraldArt.Cell(index);
    public void Dispose() { PNHeraldArt.Destroy(node); PNHeraldArt.Destroy(mesh); }
}
#endif
