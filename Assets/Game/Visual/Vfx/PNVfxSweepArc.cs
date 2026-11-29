#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.Rendering;

// EN: A swept arc of water: layered ribbons laid on a hit sector (radius, angle), drawn from one age. The materials come from the VFX tool's URP shader, which takes the time through
//     `_VfxTime`, so nothing here has its own clock: the owner calls Sample(age, side). In Edit Mode `previewAge` shows one moment. Display only.
// VI: Cung chem nhieu lop dat tren quat hitbox, ve theo mot tuoi duy nhat; khong co dong ho rieng (chu so huu goi Sample). Chi de hien thi.
[ExecuteAlways]
public sealed class PNVfxSweepArc : MonoBehaviour
{
    public enum Role { Water, Glow, Mark, Mist }

    [Serializable]
    public sealed class Layer
    {
        public string name;
        public Role role;
        public Material material;
        public float inner = 1.5f, outer = 3.4f, height = .75f;
        [Range(0f, 1f)] public float fromV;
        [Range(0f, 1f)] public float tailTrim;       // Water: how far this layer's tail starts toward the head
        public float dissolve = 1f;                  // Water: how fast it breaks up
    }

    public float angle = 270f, tilt = 12f, duration = .36f;
    public Layer[] layers = Array.Empty<Layer>();
    [Range(0f, .36f)] public float previewAge = .12f;
    public float previewSide = 1f;

    private const int Columns = 72, Rows = 6;
    private static readonly int TimeOn = Shader.PropertyToID("_VfxTimeOn"), TimeValue = Shader.PropertyToID("_VfxTime"), FadeAmount = Shader.PropertyToID("_FadeAmount");
    private Mesh[] meshes;
    private MeshRenderer[] renderers;
    private MaterialPropertyBlock block;
    private float shownAge = -1f, shownSide;

    private void Update()
    {
        if (Application.isPlaying) return;
        if (renderers == null || !Mathf.Approximately(shownAge, previewAge) || !Mathf.Approximately(shownSide, previewSide)) Sample(previewAge, previewSide);
    }

    private void OnDisable() => Release();

    // age = seconds since the swing began; side = +1 / -1, the way it turns. The arc is centred on this object's forward.
    public void Sample(float age, float side)
    {
        Build();
        shownAge = age; shownSide = side;
        float head = Out(age / .13f);                              // the head crosses the sector
        float tail = In((age - .085f) / .27f) * .86f;              // the tail leaves after the head is home
        float gone = Mathf.InverseLerp(.13f, duration - .02f, age);
        bool alive = age >= 0f && age < duration - .01f;
        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            switch (layer.role)
            {
                case Role.Water:
                    Draw(i, age, side, Mathf.Lerp(tail, head, layer.tailTrim), head, alive ? 1f : 0f, gone * layer.dissolve, true);
                    break;
                case Role.Glow:
                    Draw(i, age, side, Mathf.Max(tail, head - .26f), head, alive ? 1f - Mathf.InverseLerp(.1f, .2f, age) : 0f, 0f, true);
                    break;
                case Role.Mark:
                    Draw(i, age, side, Mathf.Clamp01((age - .15f) / .3f), Out((age - .03f) / .13f), alive ? 1f - In((age - .2f) / .16f) : 0f, 0f, false);
                    break;
                default:
                    Draw(i, age, side, tail * .8f, Out((age - .025f) / .15f),
                        alive ? Mathf.InverseLerp(.04f, .14f, age) * (1f - Mathf.InverseLerp(.2f, duration, age)) : 0f, 0f, true);
                    break;
            }
        }
    }

    private void Build()
    {
        if (renderers != null && renderers.Length == layers.Length) return;
        Release();
        block = new MaterialPropertyBlock();
        meshes = new Mesh[layers.Length];
        renderers = new MeshRenderer[layers.Length];
        for (int i = 0; i < layers.Length; i++)
        {
            var node = new GameObject(layers[i].name) { hideFlags = HideFlags.DontSave, layer = gameObject.layer };
            node.transform.SetParent(transform, false);
            meshes[i] = new Mesh { name = layers[i].name, hideFlags = HideFlags.DontSave };
            meshes[i].MarkDynamic();
            node.AddComponent<MeshFilter>().sharedMesh = meshes[i];
            renderers[i] = node.AddComponent<MeshRenderer>();
            renderers[i].sharedMaterial = layers[i].material;
            renderers[i].shadowCastingMode = ShadowCastingMode.Off;
            renderers[i].receiveShadows = false;
            renderers[i].sortingOrder = i;
        }
    }

    // The part [from, to] (0..1 of the swing) of the sector. u = tail -> head, v = inner -> outer. Thin tail, full head.
    private void Draw(int index, float age, float side, float from, float to, float alpha, float dissolve, bool lifted)
    {
        var renderer = renderers[index];
        bool on = to - from > .004f && alpha > .001f;
        renderer.enabled = on;
        if (!on) return;
        var layer = layers[index];
        var points = new Vector3[(Columns + 1) * (Rows + 1)];
        var uv = new Vector2[points.Length];
        var colors = new Color[points.Length];
        float slope = lifted ? Mathf.Tan(tilt * Mathf.Deg2Rad) : 0f;
        for (int column = 0; column <= Columns; column++)
        {
            float u = column / (float)Columns;
            float a = (-angle * .5f + angle * Mathf.Lerp(from, to, u)) * side * Mathf.Deg2Rad;
            float across = Mathf.Sin(a);
            var direction = new Vector3(across, 0f, Mathf.Cos(a));
            float width = Mathf.Lerp(.38f, 1f, Mathf.Pow(u, .8f)) * Mathf.Lerp(.35f, 1f, Mathf.Clamp01((1f - u) / .08f));
            for (int row = 0; row <= Rows; row++)
            {
                float w = row / (float)Rows;
                float reach = layer.outer - (layer.outer - layer.inner) * (1f - w) * width;
                int i = column * (Rows + 1) + row;
                points[i] = direction * reach + Vector3.up * (layer.height - slope * reach * across * side);
                uv[i] = new Vector2(u, Mathf.Lerp(layer.fromV, 1f, w));
                colors[i] = new Color(1f, 1f, 1f, alpha * Mathf.Clamp01(u * 14f));
            }
        }
        var triangles = new int[Columns * Rows * 6];
        int n = 0;
        for (int column = 0; column < Columns; column++)
            for (int row = 0; row < Rows; row++)
            {
                int a = column * (Rows + 1) + row, b = a + Rows + 1;
                triangles[n++] = a; triangles[n++] = a + 1; triangles[n++] = b;
                triangles[n++] = b; triangles[n++] = a + 1; triangles[n++] = b + 1;
            }
        var mesh = meshes[index];
        mesh.Clear();
        mesh.vertices = points; mesh.uv = uv; mesh.colors = colors; mesh.triangles = triangles;
        mesh.RecalculateBounds();
        block.SetFloat(TimeOn, 1f);
        block.SetFloat(TimeValue, age);
        block.SetFloat(FadeAmount, dissolve <= 0f ? -.1f : Mathf.Min(1f, dissolve));
        renderer.SetPropertyBlock(block);
    }

    private void Release()
    {
        if (renderers != null)
            foreach (var renderer in renderers)
                if (renderer != null) Discard(renderer.gameObject);
        if (meshes != null)
            foreach (var mesh in meshes)
                if (mesh != null) Discard(mesh);
        renderers = null;
        meshes = null;
    }

    private static void Discard(UnityEngine.Object target)
    {
        if (Application.isPlaying) Destroy(target);
        else DestroyImmediate(target);
    }

    private static float Out(float t) { t = Mathf.Clamp01(t); return 1f - (1f - t) * (1f - t) * (1f - t); }
    private static float In(float t) { t = Mathf.Clamp01(t); return t * t; }
}
#endif
