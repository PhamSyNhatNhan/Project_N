#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// The look of the Starchanter's blows (Docs/StarSidusSkillsPlan.md, SS3; user, 2026-12-27: All In 1, not the Starkeeper's way, holy like its other skills): a stroke of light that covers the whole fan from the fork to the edge of the
// hit, shivers like a struck string and fades; a pillar of light, closed halos and motes that rise. No smoke, no debris, no signs or runes (user: they belong to another theme). Six All In 1 materials (Resources/PNVfx/StarchanterTone, written by
// PNStarchanterSidusPreview.Author) in one mesh, rebuilt from an age by its owner: Begin, the shapes, End. Alpha blended, over a darker underlay, so white stays readable on a pale floor.
public sealed class PNStarchanterTone : IDisposable
{
    public enum Layer { Under, Floor, Beam, Blade, Edge, Light }
    public const int Glow = 0, Star = 1, Dot = 2, Fine = 3, Halo = 4, Soft = 5, Inner = 6, Cross = 7;                      // cells of the atlas; Fine, Halo, Soft and Inner are closed circles
    private static readonly float[] RingAt = { 1f, 1f, 1f, .99f, .46f, .93f, .91f, 1f };                      // where the circle of a cell lies, as a part of its half
    public const string Folder = "PNVfx/StarchanterTone/";
    public static readonly EveId Prewarm = EveId.Parse("project_n:prewarm_starchanter_tone");
    // The colours of everything the fork does; the shapes never name one of their own. The Sidus light, blue-violet to white (user, 2026-12-27: this instead of white or gold), linear. `Holy` is the light itself: pillars, halos' glow and the part of a stroke that is nearest to the fork.
    // `Mercy` is the same light in green, for what heals.
    public sealed class Palette { public Color Body, Edge, Under, Holy, Grain; }
    public static readonly Palette Colours = new Palette { Body = new Color(.42f, .50f, 1.15f), Edge = new Color(.92f, .96f, 1.35f), Under = new Color(.060f, .065f, .27f), Holy = new Color(.34f, .44f, 1.20f), Grain = new Color(.85f, .92f, 1.40f) };
    public static readonly Palette Mercy = new Palette { Body = new Color(.34f, 1.05f, .60f), Edge = new Color(.92f, 1.30f, 1.00f), Under = new Color(.025f, .15f, .09f), Holy = new Color(.24f, 1.05f, .48f), Grain = new Color(.80f, 1.40f, .95f) };
    public Palette Paint = Colours;                 // of Omen, Chime and the motes
    private const int Layers = 6; private static readonly int TimeOn = Shader.PropertyToID("_VfxTimeOn"), TimeValue = Shader.PropertyToID("_VfxTime"); private static Material[] materials;
    public static Material[] Materials
    {
        get
        {
            if (materials != null && materials[0] != null) return materials; materials = new Material[Layers];
            for (int i = 0; i < Layers; i++) if ((materials[i] = Resources.Load<Material>(Folder + (Layer)i)) == null) Debug.LogError("Missing effect material " + Folder + (Layer)i);
            return materials;
        }
    }
    internal static void Warm() { foreach (var material in Materials) if (material != null && material.shader != null) PNShaderWarmup.Enqueue(material.shader, material.shaderKeywords); }

    private readonly GameObject node; private readonly Mesh mesh; private readonly MeshRenderer renderer; private readonly MaterialPropertyBlock block = new MaterialPropertyBlock(); private readonly List<Vector3> points = new List<Vector3>();
    private readonly List<Vector2> uvs = new List<Vector2>(); private readonly List<Color> colours = new List<Color>(); private readonly List<int>[] triangles = new List<int>[Layers]; private bool disposed;
    public bool Showing => !disposed && renderer.enabled;
    public PNStarchanterTone(Transform parent, string name)
    {
        for (int i = 0; i < Layers; i++) triangles[i] = new List<int>(); mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic(); mesh.subMeshCount = Layers;
        node = new GameObject(name) { layer = parent.gameObject.layer }; node.transform.SetParent(parent, false); node.AddComponent<MeshFilter>().sharedMesh = mesh; renderer = node.AddComponent<MeshRenderer>(); renderer.sharedMaterials = Materials;
        renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; renderer.enabled = false;
    }
    // All points are in world space.
    // The floor warning drawn since `Begin` (centre and radius), null without one.
    public (Vector3 Centre, float Radius)? Warned { get; private set; }
    public void Begin(float age) { Warned = null; points.Clear(); uvs.Clear(); colours.Clear(); foreach (var list in triangles) list.Clear(); block.SetFloat(TimeOn, 1f); block.SetFloat(TimeValue, age); node.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); }
    public void End()
    {
        renderer.enabled = points.Count > 0; if (points.Count == 0) return; mesh.Clear(true); mesh.SetVertices(points); mesh.SetUVs(0, uvs); mesh.SetColors(colours); mesh.subMeshCount = Layers; for (int i = 0; i < Layers; i++) mesh.SetTriangles(triangles[i], i, false);
        mesh.RecalculateBounds(); renderer.SetPropertyBlock(block);
    }
    public void Clear() { Warned = null; if (!disposed) renderer.enabled = false; }

    // A sheet of light of any course: `Column` from its tail to its head, each from its inner to its outer (hard) edge, `Close` once. On the strokes the colour's alpha is how whole they still are (1 whole, 0 dissolved), on beams how bright.
    private const int Rows = 4;
    public int Open() => points.Count;
    public void Column(Vector3 inner, Vector3 outer, float u, Color near, Color far) { for (int r = 0; r <= Rows; r++) { float v = r / (float)Rows; points.Add(Vector3.LerpUnclamped(inner, outer, v)); uvs.Add(new Vector2(u, v)); colours.Add(Color.LerpUnclamped(near, far, v)); } }
    public void Close(int first, Layer layer) { var list = triangles[(int)layer]; for (int a = first; a + Rows + 1 < points.Count; a += Rows + 1) for (int r = 0; r < Rows; r++) { int p = a + r, q = p + Rows + 1; list.Add(p); list.Add(p + 1); list.Add(q); list.Add(p + 1); list.Add(q + 1); list.Add(q); } }
    // An upright pillar of light that faces the camera: soft sides, open above. `bright` 0..1.
    public void Pillar(Camera camera, Vector3 foot, float width, float height, Color colour, float bright)
    {
        if (bright <= .004f || width <= .004f) return; var across = Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized * (width * .5f); const int Parts = 8; int first = Open();
        for (int i = 0; i <= Parts; i++) { float u = i / (float)Parts; colour.a = bright * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u * 9f)) * (1f - Mathf.SmoothStep(0f, 1f, u)); var at = foot + Vector3.up * (height * u); Column(at - across, at + across, u * 1.6f, colour, colour); }
        Close(first, Layer.Beam);
    }
    // A low curtain of light that stands on a circle.
    public void Curtain(Vector3 centre, float radius, float height, Color colour, float bright)
    {
        if (bright <= .004f || height <= .004f) return; const int Parts = 56; int first = points.Count; var list = triangles[(int)Layer.Beam]; var top = colour; top.a = 0f; colour.a = bright;
        for (int i = 0; i <= Parts; i++)
        {
            float a = i * Mathf.PI * 2f / Parts; var at = centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius; points.Add(at); points.Add(at + Vector3.up * height); uvs.Add(new Vector2(i * 4f / Parts, .5f)); uvs.Add(new Vector2(i * 4f / Parts, .98f)); colours.Add(colour); colours.Add(top);
            if (i == Parts) break; int p = first + i * 2; list.Add(p); list.Add(p + 1); list.Add(p + 2); list.Add(p + 1); list.Add(p + 3); list.Add(p + 2);
        }
    }
    // A closed circle of light of exactly `radius` lying on a plane, turned by `turn` radians.
    public void Ring(Layer layer, Vector3 centre, float radius, int cell, float turn, Color colour, float bright)
    {
        float size = radius * 2f / RingAt[cell], cos = Mathf.Cos(turn), sin = Mathf.Sin(turn); colour.a = bright; Quad(layer, centre, new Vector3(cos, 0f, sin), new Vector3(-sin, 0f, cos), size, size, cell, colour);
    }
    public void Quad(Layer layer, Vector3 centre, Vector3 right, Vector3 up, float width, float height, int cell, Color colour)
    {
        if (colour.a <= .003f || width <= 0f || height <= 0f) return; colour.a = Mathf.Min(1f, colour.a); float u = cell % 4 * .25f, v = 1f - (cell / 4 + 1) * .5f; const float pad = .004f; var x = right * (width * .5f); var y = up * (height * .5f); int a = points.Count;
        points.Add(centre - x - y); points.Add(centre - x + y); points.Add(centre + x + y); points.Add(centre + x - y); uvs.Add(new Vector2(u + pad, v + pad)); uvs.Add(new Vector2(u + pad, v + .5f - pad)); uvs.Add(new Vector2(u + .25f - pad, v + .5f - pad)); uvs.Add(new Vector2(u + .25f - pad, v + pad));
        for (int i = 0; i < 4; i++) colours.Add(colour); var list = triangles[(int)layer]; list.Add(a); list.Add(a + 1); list.Add(a + 2); list.Add(a); list.Add(a + 2); list.Add(a + 3);
    }
    // A plain part of a flat ring around `centre` between two radii, from one angle to another (degrees, counted from `way` clockwise from above), shaded from `near` (inner) to `far` (outer).
    public void Band(Vector3 centre, Vector3 way, float from, float to, float inner, float outer, Color near, Color far)
    {
        if (Mathf.Approximately(from, to) || outer <= inner || near.a <= .003f && far.a <= .003f) return; int parts = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(to - from) / 5f)), first = points.Count; var list = triangles[(int)Layer.Floor]; var solid = new Vector2(.125f, .75f);      // the middle of the Glow cell
        for (int i = 0; i <= parts; i++)
        {
            var ray = Quaternion.AngleAxis(Mathf.Lerp(from, to, i / (float)parts), Vector3.up) * way; points.Add(centre + ray * inner); points.Add(centre + ray * outer); uvs.Add(solid); uvs.Add(solid); colours.Add(near); colours.Add(far);
            if (i == parts) break; int p = first + i * 2; list.Add(p); list.Add(p + 1); list.Add(p + 2); list.Add(p + 1); list.Add(p + 3); list.Add(p + 2);
        }
    }
    public static Color Fade(Color colour, float alpha) { colour.a = alpha; return colour; }
    public static float Hash(int i) => PNStarforgerBlowFx.Hash(i);

    // One mote of light, alive for its own part of `seconds`: it is thrown a little way, held by the air and goes up from then on, and out by itself. One of three is a small four-pointed glint.
    public void Grain(Camera camera, Vector3 at, Vector3 way, int i, float t, float seconds, float reach, float size, float rise)
    {
        float own = Hash(i + 211), life = seconds * (.55f + .45f * Hash(i + 223)); if (t < 0f || t >= life) return; float q = t / life, left = Mathf.Clamp01(t * 20f) * (1f - q * q); var right = camera.transform.right; var up = camera.transform.up;
        var spot = at + way * (reach * (.22f + .78f * Hash(i + 229)) * (1f - Mathf.Exp(-t * (6f + 5f * own)))) + Vector3.up * (t * rise) + right * (Mathf.Sin(t * 6f + i * 2.4f) * .03f * q * size);
        Mote(camera, spot, i, (.5f + .5f * left) * size, left, t);
    }
    // The floor a Chime will fall on, `phase` 0..1 of the time until it does (user, 2026-12-27: only the jump and the ringing fork are warned of, in the look of the hit itself). The halo stands at the edge of the hit from the start, the
    // floor inside fills with light, and a second ring closes on the middle: when it is there, the pillar comes down.
    public void Omen(Camera camera, Vector3 centre, float radius, float phase, float seconds)
    {
        if (phase < 0f || phase >= 1f) return; Warned = (centre, radius); var floor = centre + Vector3.up * .02f; float shown = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(seconds / .14f)), near = phase * phase;
        Quad(Layer.Floor, floor, Vector3.right, Vector3.forward, radius * 2.15f, radius * 2.15f, Glow, Fade(Paint.Under, .42f * shown)); Quad(Layer.Floor, floor + Vector3.up * .003f, Vector3.right, Vector3.forward, radius * 2f, radius * 2f, Glow, Fade(Paint.Holy, (.12f + .42f * near) * shown));
        Ring(Layer.Floor, floor + Vector3.up * .006f, radius, Soft, 0f, Paint.Under, .85f * shown); Ring(Layer.Floor, floor + Vector3.up * .009f, radius, Soft, 0f, Paint.Body, shown); Ring(Layer.Floor, floor + Vector3.up * .012f, radius * .985f, Fine, seconds * .6f, Paint.Holy, (.35f + .45f * near) * shown);
        Ring(Layer.Floor, floor + Vector3.up * .015f, radius * Mathf.Lerp(.96f, .06f, Mathf.Pow(phase, 1.5f)), Inner, 0f, Color.Lerp(Paint.Body, Paint.Edge, .25f), (.45f + .55f * phase) * shown);
        for (int i = 0; i < 12; i++)
        {
            float turn = seconds * 1.1f + Hash(i + 71), a = i * Mathf.PI / 6f + Mathf.Floor(turn) * 1.7f; Grain(camera, centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (radius * .96f) + Vector3.up * .03f, Vector3.up, i + 190, Mathf.Repeat(turn, 1f) * .8f, .8f, .08f, .75f * shown, .35f);
        }
    }
    // A mote alone; `whole` 0..1, a glint twinkles by `t`.
    public void Mote(Camera camera, Vector3 at, int i, float size, float whole, float t)
    {
        bool glint = i % 3 == 0; float own = Hash(i + 211), s = (glint ? .085f + .065f * own : .040f + .035f * own) * size; var right = camera.transform.right; var up = camera.transform.up;
        Quad(Layer.Floor, at, right, up, s * 2.4f, s * 2.4f, Glow, Fade(Paint.Holy, whole * .45f)); Quad(Layer.Light, at, right, up, s, s, glint ? Star : Dot, Fade(Paint.Grain, whole * (glint ? .75f + .25f * Mathf.Sin(t * 40f + i * 1.9f) : 1f)));
    }
    // What a blow onto the floor and the ringing fork call down, `t` seconds after the hit: a pillar of light opens on the place and closes again, a cross of light at its foot, a halo that opens to exactly the edge of the hit with a low
    // curtain of light on it, a second, thinner halo that follows it inside, and motes that go up. `height`: how tall the pillar is.
    public const float ChimeSeconds = .9f;                    // also the `tail` of the blast in the content
    public void Chime(Camera camera, Vector3 centre, float radius, float t, float height)
    {
        if (t < 0f || t >= ChimeSeconds) return; var right = camera.transform.right; var up = camera.transform.up; var front = -camera.transform.forward; var floor = centre + Vector3.up * .02f; float open = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / .30f), 3f), gone = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.38f, .74f, t));
        Quad(Layer.Floor, floor, Vector3.right, Vector3.forward, radius * 2.1f, radius * 2.1f, Glow, Fade(Paint.Under, .34f * gone)); Quad(Layer.Floor, floor + Vector3.up * .003f, Vector3.right, Vector3.forward, radius * (1.1f + .9f * open), radius * (1.1f + .9f * open), Glow, Fade(Paint.Holy, .80f * Mathf.Exp(-t * 3.2f) * gone));
        Ring(Layer.Floor, floor + Vector3.up * .006f, radius * open, Soft, 0f, Paint.Under, gone * .85f); Ring(Layer.Floor, floor + Vector3.up * .009f, radius * open, Soft, 0f, Paint.Edge, gone); Ring(Layer.Floor, floor + Vector3.up * .012f, radius * open * .985f, Fine, t * .5f, Paint.Holy, gone);
        float inner = 1f - Mathf.Pow(1f - Mathf.Clamp01((t - .06f) / .42f), 3f), echo = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.06f, .16f, t)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.34f, .70f, t))); Ring(Layer.Floor, floor + Vector3.up * .015f, radius * .70f * Mathf.Max(.02f, inner), Inner, 0f, Color.Lerp(Paint.Body, Paint.Edge, .35f), echo * .8f);
        Curtain(floor, radius * open, .10f + .42f * radius * open, Paint.Holy, .60f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.08f, .55f, t))));
        float wide = Mathf.Sin(Mathf.PI * Mathf.Pow(Mathf.Clamp01((t + .05f) / .75f), .42f)), light = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.22f, .72f, t));
        Pillar(camera, centre, radius * 1.25f * wide, height, Paint.Holy, .62f * light); Pillar(camera, centre + front * .02f, radius * .55f * wide, height * 1.05f, Paint.Edge, .95f * light);
        float cross = Mathf.Exp(-t * 7f); Quad(Layer.Light, centre + Vector3.up * .22f + front * .05f, right, up, radius * (.9f + .5f * open), radius * (.9f + .5f * open), Cross, Fade(Paint.Edge, cross * 1.1f));
        for (int i = 0; i < 30; i++)
        {
            float a = i * 2.39996f, far = radius * Mathf.Sqrt((i + .5f) / 30f) * .92f; Grain(camera, centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * far + Vector3.up * .04f, Vector3.up, i + 90, t - .02f - .12f * Hash(i + 51), .76f, .22f, 1.2f, .75f + .5f * Hash(i + 57));
        }
    }
    // The two strokes the prongs of a fork in flight leave behind it, `length` metres at most.
    public void Flight(Camera camera, Vector3 prongs, Vector3 way, float flown, float t, float length, float scale)
    {
        length = Mathf.Min(length, flown); if (length < .02f) return; const int Parts = 22; var look = camera.transform.forward; var side = Vector3.Cross(look, way).normalized;
        for (int prong = -1; prong <= 1; prong += 2) for (int pass = 0; pass < 3; pass++)
        {
            var paint = pass == 0 ? Colours.Under : pass == 1 ? Colours.Body : Colours.Edge; var near = pass == 1 ? Colours.Holy : paint; near.a = 1f; int first = Open(); float wide = scale * (pass == 0 ? .110f : pass == 1 ? .092f : .040f); paint.a = 1f;
            for (int i = 0; i <= Parts; i++)
            {
                float u = i / (float)Parts, back = 1f - u, shiver = Mathf.Sin(back * 13f - t * 46f) * .020f * back * scale; var at = prongs - way * (length * back) + side * (prong * scale * Mathf.Lerp(.030f, .052f, u) + shiver) - look * (.004f * pass); float w = wide * Mathf.Pow(u, .7f);
                Column(at - side * (prong * w), at + side * (prong * w * .12f), u, near, paint);
            }
            Close(first, pass == 0 ? Layer.Under : pass == 1 ? Layer.Blade : Layer.Edge);
        }
        for (int i = 0; i < 8; i++) { float own = Mathf.Repeat(t * 2.6f + i / 8f, 1f), behind = length * (.35f + own); if (behind > flown) continue; float s = .05f * scale * (1f - own) * (i % 3 == 0 ? 1.8f : 1f); Quad(Layer.Light, prongs - way * behind + side * ((Hash(i + 41) - .5f) * .16f * scale) + Vector3.down * (own * .10f), camera.transform.right, camera.transform.up, s, s, i % 3 == 0 ? Star : Dot, Fade(Colours.Grain, 1f - own)); }
    }
    public void Dispose() { if (disposed) return; disposed = true; Free(mesh); Free(node); }
    private static void Free(UnityEngine.Object item) { if (item == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(item); else UnityEngine.Object.DestroyImmediate(item); }
}
#endif
