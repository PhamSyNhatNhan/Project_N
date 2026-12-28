#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Where a needle of the Starweaver strikes: any of its needles, someone or a wall, on every machine that shows the needle (PNProjectileInstance.OnImpact), so a needle that goes through people leaves one at each of them.
// It belongs to the world and not to the needle: the world's clock moves it, and it outlives the needle. A pure function of its age. The needle tears a violet-black streak through the place, a closed ring opens around its way and star
// dust flies on with it; at a wall all of that comes back off the wall. The Starweaver's own shader and textures.
public sealed class PNStarweaverNeedleImpact : MonoBehaviour
{
    public const float Duration = .60f;
    private const int Around = 36, Steps = 14, Grains = 26;
    private readonly List<Material> materials = new List<Material>(); private readonly List<Mesh> meshes = new List<Mesh>();
    private Mesh body, light, dust; private Material bodyMat, lightMat, dustMat; private EveWorldContext world; private double started; private Vector3 point, way; private float scale; private bool wall, disposed;
    private readonly Vector3[] bodyV = new Vector3[(Around + 1) * 2 + Steps * 4], lightV = new Vector3[8], dustV = new Vector3[Grains * 4]; private readonly Color[] bodyC = new Color[(Around + 1) * 2 + Steps * 4], lightC = new Color[8], dustC = new Color[Grains * 4];
    // Someone was struck (false = a wall), and the way everything flies.
    public bool Wall => wall;
    public Vector3 Point => point;
    public Vector3 Way => way;
    public static PNStarweaverNeedleImpact Create(Scene scene, EveWorldContext world, Vector3 at, Vector3 heading, Vector3 normal, bool wall, float size = 1f)
    {
        var go = new GameObject("Starweaver needle contact"); go.layer = PNLayers.Projectile; SceneManager.MoveGameObjectToScene(go, scene); var v = go.AddComponent<PNStarweaverNeedleImpact>();
        v.world = world; v.started = world?.GameplayTime ?? Time.timeAsDouble; v.point = at; v.scale = size; v.wall = wall; heading = heading.sqrMagnitude > 1e-6f ? heading.normalized : Vector3.right;
        v.way = wall ? (normal.sqrMagnitude > 1e-6f ? Vector3.Reflect(heading, normal.normalized) * .35f + normal.normalized : -heading).normalized : heading;
        try { v.Build(); if (world != null) PNWorldPresentationRegistration.Register(world, go); PNViewCamera.Updated += v.OnView; v.OnView(); return v; } catch { v.Dispose(); throw; }
    }
    private void Build()
    {
        bodyMat = Make(10, "Ribbon", Color.white, false, 3009); lightMat = Make(5, "Glow", new Color(2f, 2f, 2f), true, 3011); dustMat = Make(1, null, new Color(1.15f, 1.15f, 1.15f), false, 3013);      // vertex colours stay within 0..1
        body = Shape("Tear and ring", bodyMat); light = Shape("Flash", lightMat); dust = Shape("Star dust", dustMat);
        var uv = new Vector2[bodyV.Length]; var tri = new List<int>();
        for (int i = 0; i <= Around; i++) { uv[i * 2] = new Vector2(i / (float)Around * 2f, 0f); uv[i * 2 + 1] = new Vector2(i / (float)Around * 2f, 1f); if (i < Around) Quad(tri, i * 2); }
        int from = (Around + 1) * 2; for (int s = 0; s < 2; s++) for (int i = 0; i < Steps; i++) { int k = from + (s * Steps + i) * 2; float u = i / (Steps - 1f) * .8f + s * .37f; uv[k] = new Vector2(u, 0f); uv[k + 1] = new Vector2(u, 1f); if (i < Steps - 1) Quad(tri, k); }
        body.vertices = bodyV; body.colors = bodyC; body.uv = uv; body.SetTriangles(tri, 0); Squares(light, lightV, lightC, 2); Squares(dust, dustV, dustC, Grains);
    }
    private static void Quad(List<int> tri, int k) { tri.Add(k); tri.Add(k + 1); tri.Add(k + 3); tri.Add(k); tri.Add(k + 3); tri.Add(k + 2); }
    private static void Squares(Mesh mesh, Vector3[] v, Color[] c, int count)
    {
        var uv = new Vector2[count * 4]; var tri = new int[count * 6]; for (int i = 0; i < count; i++) { int k = i * 4, j = i * 6; uv[k] = Vector2.zero; uv[k + 1] = Vector2.right; uv[k + 2] = Vector2.one; uv[k + 3] = Vector2.up; tri[j] = k; tri[j + 1] = k + 1; tri[j + 2] = k + 2; tri[j + 3] = k; tri[j + 4] = k + 2; tri[j + 5] = k + 3; }
        mesh.vertices = v; mesh.colors = c; mesh.uv = uv; mesh.triangles = tri;
    }
    private Material Make(int mode, string mask, Color tint, bool additive, int queue)
    {
        var shader = Resources.Load<Shader>("PNStarweaverEffects") ?? throw new InvalidOperationException("Starweaver shader missing"); var m = new Material(shader) { name = "Starweaver needle contact " + mode, hideFlags = HideFlags.HideAndDontSave, renderQueue = queue }; materials.Add(m);
        m.SetFloat("_Mode", mode); m.SetFloat("_DstBlend", additive ? 1 : 10); m.SetColor("_Tint", tint); m.SetTexture("_NoiseTex", Resources.Load<Texture2D>("StarweaverVfx/Noise")); if (mask != null) m.SetTexture("_MainTex", Resources.Load<Texture2D>("StarweaverVfx/" + mask)); return m;
    }
    private Mesh Shape(string name, Material material)
    {
        var mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic(); meshes.Add(mesh); var go = new GameObject(name); go.layer = gameObject.layer; go.transform.SetParent(transform, false); go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; return mesh;
    }
    private float Age => (float)((world != null ? world.GameplayTime : Time.timeAsDouble) - started);
    private void LateUpdate()
    {
        if (disposed) return;
        if (Age >= Duration || (world != null && (!world.Session.IsActive || world.State == EveWorldState.Unloading || world.State == EveWorldState.Disposed || world.State == EveWorldState.Failed))) Dispose();
    }
    private void OnView() { if (this == null) { Release(); return; } Render(Age, PNViewCamera.Current); }
    private static float Hash(int i) { float v = Mathf.Sin(i * 12.9898f + 4.1f) * 43758.5453f; return v - Mathf.Floor(v); }
    private static float Out(float t) { t = 1f - Mathf.Clamp01(t); return 1f - t * t * t; }

    public void Render(float age, Camera camera)
    {
        if (disposed || camera == null) return; foreach (var m in materials) m.SetFloat("_FxTime", age);
        Vector3 right = camera.transform.right, up = camera.transform.up, view = camera.transform.forward; var along = Vector3.ProjectOnPlane(way, view); along = along.sqrMagnitude > .01f ? along.normalized : right; var across = Vector3.Cross(view, along).normalized; var at = point - view * .05f;

        // The ring around its way, seen a little from the side. It opens, thins and is gone.
        float open = Out(age / .30f), thin = 1f - Mathf.Clamp01(age / .34f), radius = (.06f + .27f * open) * scale, band = (.040f + .110f * thin) * scale; var mid = at + along * (.10f * open * scale); int n = 0;
        for (int i = 0; i <= Around; i++)
        {
            float a = i / (float)Around * Mathf.PI * 2f; var spoke = along * (Mathf.Cos(a) * .46f) + across * Mathf.Sin(a); var tone = new Color(1f, 1f, 1f, thin > 0f ? Mathf.Pow(thin, .6f) : 0f);
            bodyV[n] = mid + spoke * Mathf.Max(0f, radius - band * .5f); bodyC[n++] = tone; bodyV[n] = mid + spoke * (radius + band * .5f); bodyC[n++] = tone;
        }
        // The tear: out on the far side with the needle, a short one back where it went in. At a wall only the one that comes back.
        Tear(wall ? .34f : .66f, wall ? .19f : .23f, along, .28f); Tear(wall ? .14f : .22f, .14f, -along, .18f);
        body.vertices = bodyV; body.colors = bodyC; body.RecalculateBounds();

        float flash = Mathf.Exp(-age * 21f); if (flash < .01f) flash = 0f;
        Square(lightV, lightC, 0, at - view * .01f, right, up, (.30f + .26f * Out(age / .12f)) * scale, new Color(.40f, .10f, .72f, flash)); Square(lightV, lightC, 1, at - view * .02f, right, up, (.14f + .16f * Out(age / .10f)) * scale, new Color(1f, .68f, .30f, flash * flash));
        light.vertices = lightV; light.colors = lightC; light.RecalculateBounds();

        // Star dust: most of it on with the needle, slowed by the air, sinking, each grain going out on its own.
        var side = Vector3.Cross(Vector3.up, way).normalized; if (side.sqrMagnitude < .1f) side = right;
        for (int i = 0; i < Grains; i++)
        {
            float h = Hash(i), g = Hash(i + 57), k = Hash(i + 113), life = .30f + .28f * g, u = age / life; if (u >= 1f) { Square(dustV, dustC, i, at, right, up, 0f, Color.clear); continue; }
            var fly = way * (i % 4 == 0 && !wall ? -.45f : .35f + .75f * h) + side * ((k - .5f) * 1.25f) + Vector3.up * (.12f + .75f * g); float far = (1.5f + 2.1f * h) * (1f - Mathf.Exp(-5.5f * age)) / 5.5f;
            var place = point + fly * (far * scale) + Vector3.down * (.9f * age * age); place.y = Mathf.Max(place.y, Mathf.Min(point.y, .02f)); float size = Mathf.Lerp(.060f, .145f, k * k) * (1f - u * u) * (.82f + .18f * Mathf.Sin(age * 46f + i * 2.1f)) * scale;
            Square(dustV, dustC, i, place - view * .06f, right, up, size, i % 3 == 0 ? new Color(.40f, .07f, 1f, 1f - u * u) : new Color(1f, .56f, .06f, 1f - u * u));
        }
        dust.vertices = dustV; dust.colors = dustC; dust.RecalculateBounds();

        void Tear(float reach, float width, Vector3 toward, float lasts)
        {
            float front = Out(age / (lasts * .45f)) * reach, rear = Out((age - lasts * .30f) / (lasts * .9f)) * reach * .92f, left = 1f - Mathf.Clamp01(age / (lasts * 1.2f));
            for (int i = 0; i < Steps; i++)
            {
                float u = i / (Steps - 1f), wide = Mathf.Pow(Mathf.Sin(Mathf.PI * Mathf.Pow(u, .62f)), .8f) * width * (.35f + .65f * left) * .5f * scale; if (float.IsNaN(wide)) wide = 0f;
                var p = at + toward * (Mathf.Lerp(rear, front, u) * scale); var tone = new Color(1f, 1f, 1f, left > 0f ? Mathf.Pow(left, .5f) : 0f); bodyV[n] = p - across * wide; bodyC[n++] = tone; bodyV[n] = p + across * wide; bodyC[n++] = tone;
            }
        }
    }
    private static void Square(Vector3[] v, Color[] c, int i, Vector3 at, Vector3 right, Vector3 up, float size, Color color)
    { int k = i * 4; var x = right * (size * .5f); var y = up * (size * .5f); v[k] = at - x - y; v[k + 1] = at + x - y; v[k + 2] = at + x + y; v[k + 3] = at - x + y; for (int j = 0; j < 4; j++) c[k + j] = color; }
    private void Release() { if (disposed) return; disposed = true; PNViewCamera.Updated -= OnView; foreach (var m in materials) Destroy2(m); foreach (var m in meshes) Destroy2(m); materials.Clear(); meshes.Clear(); }
    public void Dispose() { if (disposed) return; Release(); Destroy2(gameObject); }
    private void OnDestroy() { Release(); }
    private static void Destroy2(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
}
#endif
