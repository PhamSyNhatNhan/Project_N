#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The Sidus light of a Star monster's weapon while a skill is used (Starkeeper's spear, Starforger's hammer, Starweaver's needle): the weapon's own facets lit in its tone (violet; the Starforger's hammer gold) and a soft glow that follows its outline. A child of the
//     weapon, made from its mesh; it is off when there is nothing to show. How bright it is comes from `Rhythm`: it swells toward each blow, is brightest at the blow and never goes out before the last one.
// VI: Ánh sáng Sidus của vũ khí nhóm Star lúc dùng chiêu: các mặt của vũ khí sáng lên (tím; búa Starforger màu vàng) và quầng mềm bám theo viền. Sáng dần tới mỗi đòn, sáng nhất lúc ra đòn, tắt sau đòn cuối.
public sealed class PNStarWeaponLight : IDisposable
{
    // The colours of one weapon's light: its shaded facets, its lit facets, the glow around it, and how much of the weapon's own colour the light covers.
    public readonly struct Tone { public readonly Color Deep, Bright, Halo; public readonly float Cover; public Tone(Color deep, Color bright, Color halo, float cover) { Deep = deep; Bright = bright; Halo = halo; Cover = cover; } }
    public static readonly Tone Violet = new Tone(new Color(.34f, .06f, .92f), new Color(1.25f, .72f, 1.95f), new Color(.62f, .16f, 1.30f), .74f);
    public static readonly Tone Gold = new Tone(new Color(1f, .60f, .03f), new Color(1f, .93f, .34f), new Color(1f, .68f, .09f), .92f);      // the Starforger's: metal at forging heat (a mesh colour stops at 1, so more would only turn it lemon)
    private const int Shells = 14; private readonly float cover;
    private readonly GameObject root; private readonly Transform back, front; private readonly Mesh facets, around; private readonly Material surface, halo; private bool shown = true, disposed;
    public float Light { get; private set; }
    // How often a weapon began to shine on this machine (checks).
    public static int Lit { get; private set; }

    // `soft`: how far the glow reaches from the outline, in the weapon's own metres.
    public PNStarWeaponLight(Transform weapon, Mesh mesh, int layer, float soft, Tone tone)
    {
        var shader = Resources.Load<Shader>("PNStarweaverEffects") ?? throw new InvalidOperationException("Missing star VFX shader.");
        Material Make(bool additive) { var m = new Material(shader) { name = "Star weapon light", hideFlags = HideFlags.HideAndDontSave }; m.SetFloat("_Mode", 0); m.SetFloat("_DstBlend", additive ? 1 : 10); m.SetColor("_Tint", Color.white); m.SetFloat("_Opacity", 0); return m; }
        surface = Make(false); halo = Make(true); cover = tone.Cover; facets = Facets(mesh, tone); around = Around(mesh, soft, tone.Halo);
        root = new GameObject("Sidus light of the weapon"); root.layer = layer; root.transform.SetParent(weapon, false);
        Transform Draw(string label, Mesh shape, Material material)
        {
            var go = new GameObject(label); go.layer = layer; go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = shape; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; return go.transform;
        }
        back = Draw("Glow along the outline", around, halo); front = Draw("Facets of light", facets, surface); Show(false);
    }
    private void Show(bool on) { if (shown == on) return; shown = on; root.SetActive(on); if (on) Lit++; }
    // The glow lies behind the weapon and the facets just before it as the camera sees them, however the weapon is turned.
    public void Set(float light, float time, Camera camera)
    {
        if (disposed) return; Light = light = Mathf.Clamp01(light); Show(light > .004f); if (!shown) return;
        if (camera != null) { var into = camera.transform.forward; back.position = root.transform.position + into * .06f; front.position = root.transform.position - into * .012f; }
        surface.SetFloat("_Opacity", Mathf.Pow(light, cover > .8f ? .65f : 1f) * cover); halo.SetFloat("_Opacity", light * (.90f + .10f * Mathf.Sin(time * 17f)));
    }

    // The light of a cast at `age`, whose blows fall at `blows` (rising): it swells to the first, flares at each, keeps a glow between them and is gone `Out` seconds after the last.
    public const float Out = .3f;
    public static float Rhythm(float age, IReadOnlyList<float> blows, int count)
    {
        if (count <= 0) return 0f; int next = 0; while (next < count && age >= blows[next]) next++;
        if (next == 0) return .8f * Mathf.SmoothStep(0, 1, Mathf.Clamp01(age / Mathf.Max(.01f, blows[0])));
        float since = age - blows[next - 1]; if (next == count) return 1f - Mathf.SmoothStep(0, 1, Mathf.Clamp01((since - .06f) / Out));
        return Mathf.Max(Mathf.Lerp(.5f, 1f, Mathf.Exp(-since * 9f)), .8f * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(blows[next - 1], blows[next], age)));
    }

    // Normals that point out of the volume, whichever way its triangles are wound: moved along them the outermost vertices must go farther out.
    private static Vector3[] Outward(Mesh source)
    {
        var v = source.vertices; var n = source.normals; if (n.Length != v.Length) return n;
        var box = source.bounds; float reach = 0f;
        for (int i = 0; i < v.Length; i++) for (int axis = 0; axis < 3; axis++)
        {
            float half = box.extents[axis]; if (half < 1e-5f) continue; float at = (v[i][axis] - box.center[axis]) / half;
            if (Mathf.Abs(at) > .98f) reach += n[i][axis] * Mathf.Sign(at);
        }
        if (reach < 0f) for (int i = 0; i < n.Length; i++) n[i] = -n[i]; return n;
    }
    private static Mesh Facets(Mesh source, Tone tone)
    {
        var normals = Outward(source); var colors = new Color[source.vertexCount]; var key = new Vector3(-.45f, .70f, -.55f).normalized;
        for (int i = 0; i < colors.Length; i++) { float lit = i < normals.Length ? Mathf.Clamp01(.28f + .72f * Vector3.Dot(normals[i], key)) : .5f; colors[i] = Color.Lerp(tone.Deep, tone.Bright, lit * lit); colors[i].a = 1f; }
        var mesh = new Mesh { name = "Star weapon facets", hideFlags = HideFlags.HideAndDontSave, vertices = source.vertices, colors = colors, uv = new Vector2[colors.Length], triangles = source.triangles }; mesh.RecalculateBounds(); return mesh;
    }
    // Shells around the weapon, each a little farther out and fainter; corners stay closed because all vertices of one place move the same way.
    private static Mesh Around(Mesh source, float soft, Color halo)
    {
        var from = source.vertices; var normals = Outward(source); var triangles = source.triangles; var way = new Dictionary<Vector3Int, Vector3>(); Vector3Int Key(Vector3 p) => Vector3Int.RoundToInt(p * 4000f);
        for (int i = 0; i < from.Length; i++) { way.TryGetValue(Key(from[i]), out var sum); way[Key(from[i])] = sum + (i < normals.Length ? normals[i] : from[i].normalized); }
        var v = new List<Vector3>(from.Length * Shells); var c = new List<Color>(from.Length * Shells); var t = new List<int>(triangles.Length * Shells);
        float flat = Mathf.Clamp(source.bounds.size.z / Mathf.Max(.0001f, source.bounds.size.x), .15f, 1f); if (flat > .6f) flat = 1f;      // a flat weapon (the needle) glows from its rim, not from its two faces
        for (int s = 0; s < Shells; s++)
        {
            float u = (s + 1f) / Shells, a = .073f * Mathf.Pow(1f - u * .86f, 1.6f); var tone = halo; tone.a = flat < 1f ? a * .7f : a;
            // A flat weapon narrows to one point, which cannot swell: its shell is drawn twice, moved to either side.
            for (int copy = 0; copy < (flat < 1f ? 2 : 1); copy++) {
            int start = v.Count; var aside = flat < 1f ? new Vector3((copy * 2 - 1) * soft * u * .55f, 0, 0) : Vector3.zero;
            for (int i = 0; i < from.Length; i++) { var d = way[Key(from[i])]; d.z *= flat; v.Add(from[i] + aside + (d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.zero) * (soft * u)); c.Add(tone); }
            foreach (int i in triangles) t.Add(start + i); }
        }
        var mesh = new Mesh { name = "Star weapon glow", hideFlags = HideFlags.HideAndDontSave }; if (v.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(v); mesh.SetColors(c); mesh.SetUVs(0, new Vector2[v.Count]); mesh.SetTriangles(t, 0); mesh.RecalculateBounds(); return mesh;
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var o in new UnityEngine.Object[] { root, facets, around, surface, halo }) { if (o == null) continue; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    }
}
#endif
