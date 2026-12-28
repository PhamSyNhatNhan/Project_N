#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// The Starreaper's energy made with All In 1 (Docs/StarSidusSkillsPlan.md, SS5; user, 2026-12-28): the stroke that shoots along the line its scythe cut (the rush's trail, and inside the split disc of the eclipse), and the burst where the
// rush stops. Black with violet in it, like all it does. Materials in Resources/PNVfx/StarreaperSurge, written by PNStarreaperSidusPreview.Author, in one mesh that its owner rebuilds from an age: Begin, the shapes, End.
public sealed class PNStarreaperSurge : IDisposable
{
    // The strokes run along uv.x: their ink, torn like that of a dry brush, its body and the veins in it.
    public enum Layer { TornUnder, TornBody, TornVein, RaysUnder, RaysLight, CloudUnder, CloudLight, Dart }
    public const string Folder = "PNVfx/StarreaperSurge/";
    public static readonly EveId Prewarm = EveId.Parse("project_n:prewarm_starreaper_surge");
    private const int Layers = 8, Rows = 4; private static Material[] materials;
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

    private readonly GameObject node; private readonly Mesh mesh; private readonly MeshRenderer renderer; private readonly List<Vector3> points = new List<Vector3>(); private readonly List<Vector2> uvs = new List<Vector2>(); private readonly List<Color> colours = new List<Color>();
    private readonly List<int>[] triangles = new List<int>[Layers]; private bool disposed;
    public bool Showing => !disposed && renderer.enabled;
    public PNStarreaperSurge(Transform parent, string name)
    {
        for (int i = 0; i < Layers; i++) triangles[i] = new List<int>(); mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic(); mesh.subMeshCount = Layers;
        node = new GameObject(name) { layer = parent.gameObject.layer }; node.transform.SetParent(parent, false); node.AddComponent<MeshFilter>().sharedMesh = mesh; renderer = node.AddComponent<MeshRenderer>(); renderer.sharedMaterials = Materials;
        renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; renderer.enabled = false;
    }
    // All points are in world space.
    public void Begin() { points.Clear(); uvs.Clear(); colours.Clear(); foreach (var list in triangles) list.Clear(); node.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); }
    public void End()
    {
        renderer.enabled = points.Count > 0; if (points.Count == 0) return; mesh.Clear(true); mesh.SetVertices(points); mesh.SetUVs(0, uvs); mesh.SetColors(colours); mesh.subMeshCount = Layers; for (int i = 0; i < Layers; i++) mesh.SetTriangles(triangles[i], i, false);
        mesh.RecalculateBounds();
    }
    public void Clear() { if (!disposed) renderer.enabled = false; }

    private static readonly Color Ink = new Color(.016f, .004f, .040f), Violet = new Color(.40f, .070f, .98f), Bright = new Color(1.10f, .62f, 1.95f);
    private static float Smooth(float from, float to, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, x));
    // Energy shoots along the line from `a` to `b`, `after` seconds after it broke loose: it is there after `run` seconds, `half` metres to either side at its broadest, flows on along the line and comes apart from where it began, until `seconds`.
    // It lies on the floor; its light is turned a little toward the eye, so that the stroke has a body. No part of it stands up.
    public void Stroke(Camera camera, Vector3 a, Vector3 b, float half, float after, float run, float seconds, float seed = 0f)
    {
        var way = b - a; float length = way.magnitude; if (after <= 0f || after >= seconds + run || length < .05f) return; way /= length; var across = Vector3.Cross(Vector3.up, way); if (Vector3.Dot(across, camera.transform.forward) < 0f) across = -across;
        var raised = (across * .80f + Vector3.up * .60f).normalized; int parts = Mathf.Clamp(Mathf.CeilToInt(length / .12f), 10, 60); float head = after / run;
        for (int pass = 0; pass < 3; pass++)
        {
            // How much of the texture's height the stroke itself fills: the rest of a column is empty.
            float fills = pass == 0 ? .52f : pass == 1 ? .46f : .34f, broad = (pass == 0 ? 1.30f : pass == 1 ? .68f : .55f) * half / fills, tile = 3.2f * (pass == 2 ? .8f : 1f), flow = pass == 0 ? 1.5f : pass == 1 ? 3.4f : 5.2f; var side = pass == 0 ? across : raised; int start = points.Count, columns = 0;
            for (int i = 0; i <= parts; i++)
            {
                float u = Mathf.Min(i / (float)parts, head), t = after - run * u, left = 1f - u * .55f; float whole = 1f - Smooth(seconds * (.22f + .22f * u), seconds * (.72f + .28f * u), t);
                // Swells past its breadth as the head goes by and settles; runs out to points at both ends, and the front one goes with the head.
                float ends = Mathf.Pow(Mathf.Clamp01(Mathf.Min(u * length / .55f, (Mathf.Min(1f, head) - u) * length / (head < 1f ? .80f : .45f))), .6f), swell = (1f - Mathf.Exp(-t * 34f)) * (1f + .30f * Mathf.Exp(-t * 13f)) * Mathf.Lerp(.62f, 1f, whole), w = broad * ends * swell;
                var at = Vector3.Lerp(a, b, u) + Vector3.up * (.030f + .004f * pass) + (pass == 0 ? Vector3.zero : Vector3.up * (.05f * ends)); float hot = Mathf.Exp(-t * 10f); var colour = pass == 0 ? Ink : pass == 1 ? Color.LerpUnclamped(Violet * .70f, Bright, .35f * hot) : Color.LerpUnclamped(Color.LerpUnclamped(Violet, Bright, .30f), Bright * 1.4f, hot * .7f); colour.a = Mathf.Clamp01(whole);
                float x = u * length / tile - after * flow / tile + seed + pass * .37f; for (int r = 0; r <= Rows; r++) { float v = r / (float)Rows; points.Add(at + side * (w * (v * 2f - 1f))); uvs.Add(new Vector2(x, v)); colours.Add(colour); }
                columns++; if (u >= head) break;
            }
            var list = triangles[(int)Layer.TornUnder + pass]; for (int c = 0; c + 1 < columns; c++) for (int r = 0; r < Rows; r++) { int p = start + c * (Rows + 1) + r, q = p + Rows + 1; list.Add(p); list.Add(p + 1); list.Add(q); list.Add(p + 1); list.Add(q + 1); list.Add(q); }
        }
    }
    public const float BurstSeconds = .60f;
    // It hits the place with all its weight, `t` seconds ago: on the floor a blow of darkness runs out from `at`, most of it on along `way`, over it a burst of the same that is all light at first and black when it comes apart, and shreds of darkness go on ahead
    // with what it had of speed. `size`: how far it goes ahead, in metres. The rest of its light is drawn by `Flare`.
    public void Burst(Camera camera, Vector3 at, Vector3 way, float t, float size, float alive)
    {
        if (t < 0f || t >= BurstSeconds) return; float out_ = 1f - Mathf.Exp(-t * 14f), slow = 1f - Mathf.Exp(-t * 7f), hot = Mathf.Exp(-t * 11f); var right = camera.transform.right; var up = camera.transform.up; var look = camera.transform.forward; var across = Vector3.Cross(Vector3.up, way);
        Color Shade(Color colour, float whole) { colour.a = whole * alive; return colour; }
        // On the floor: it reaches further ahead than behind.
        for (int pass = 0; pass < 2; pass++) { float s = size * (pass == 0 ? 1.18f : .92f) * (.35f + .65f * out_), whole = 1f - Smooth(pass == 0 ? .17f : .05f, pass == 0 ? .50f : .34f, t); Whole(pass == 0 ? Layer.RaysUnder : Layer.RaysLight, at + way * (s * .34f) + Vector3.up * (.024f + .004f * pass), way * (s * 1.22f), across * (s * .94f), Shade(pass == 0 ? Ink : Color.LerpUnclamped(Violet, Bright, hot), whole)); }
        // Above it: turned to the eye, squeezed low.
        for (int pass = 0; pass < 2; pass++) { float s = size * (pass == 0 ? .78f : .62f) * (.40f + .60f * out_ + .18f * slow), whole = 1f - Smooth(pass == 0 ? .09f : .03f, pass == 0 ? .36f : .24f, t), turn = (pass == 0 ? .5f : -.4f) + t * .7f; var x = right * Mathf.Cos(turn) + up * Mathf.Sin(turn); var y = up * Mathf.Cos(turn) - right * Mathf.Sin(turn); Whole(pass == 0 ? Layer.CloudUnder : Layer.CloudLight, at + way * (size * (.10f + .30f * slow)) + Vector3.up * (.10f + .16f * slow) - look * (.03f + .01f * pass), x * s, y * (s * .82f), Shade(pass == 0 ? Ink : Color.LerpUnclamped(Violet, Bright * 1.3f, hot), whole)); }
        const int Darts = 11;
        for (int pass = 0; pass < 2; pass++) for (int i = 0; i < Darts; i++)
        {
            float own = PNStarchanterTone.Hash(i + 3), other = PNStarchanterTone.Hash(i + 41), aside = (i + .5f) / Darts * 2f - 1f, a = (Mathf.Sign(aside) * Mathf.Pow(Mathf.Abs(aside), 1.25f) * 118f + (own - .5f) * 16f) * Mathf.Deg2Rad, ahead = .5f + .5f * Mathf.Cos(a), begin = .10f + .10f * other, whole = 1f - Smooth(begin, begin + .30f, t); if (whole <= 0f) continue;
            var ray = (way * Mathf.Cos(a) + across * Mathf.Sin(a) + Vector3.up * (.16f + .34f * other)).normalized; float far = size * (.75f + .75f * own) * Mathf.Lerp(.55f, 1.15f, ahead) * out_, long_ = size * (.50f + .40f * other) * Mathf.Clamp01(t * 16f) * (1f - .40f * slow), wide = size * (.050f + .045f * own) * (pass == 0 ? 1f : .60f);
            var nose = at + ray * (far + .06f) + Vector3.up * .05f - look * (.008f * pass); var side = Vector3.Cross(look, ray).normalized; Whole(Layer.Dart, nose - ray * (long_ * .5f), -ray * (long_ * .5f), side * wide, Shade(pass == 0 ? Ink : Violet * (.6f + .5f * hot), pass == 0 ? whole : 1f - Smooth(.03f, .20f, t)));
        }
    }
    private void Whole(Layer layer, Vector3 centre, Vector3 x, Vector3 y, Color colour)
    {
        if (colour.a <= .003f) return; int p = points.Count; points.Add(centre - x - y); points.Add(centre - x + y); points.Add(centre + x + y); points.Add(centre + x - y); uvs.Add(new Vector2(0, 0)); uvs.Add(new Vector2(0, 1)); uvs.Add(new Vector2(1, 1)); uvs.Add(new Vector2(1, 0)); for (int i = 0; i < 4; i++) colours.Add(colour);
        var list = triangles[(int)layer]; list.Add(p); list.Add(p + 1); list.Add(p + 2); list.Add(p); list.Add(p + 2); list.Add(p + 3);
    }
    // The light of the burst: a short flare in its middle, bright enough for the camera's bloom, light on the floor and stardust thrown on ahead.
    public static void Flare(PNStarchanterTone tone, Camera camera, Vector3 at, Vector3 way, float t, float size, float alive)
    {
        if (t < 0f || t >= BurstSeconds) return; float flare = Mathf.Exp(-t * 15f) * alive, open = 1f - Mathf.Exp(-t * 26f); var right = camera.transform.right; var up = camera.transform.up; var middle = at + way * (size * .22f) + Vector3.up * .20f - camera.transform.forward * .05f;
        tone.Quad(PNStarchanterTone.Layer.Floor, at + way * (size * .25f) + Vector3.up * .02f, way, Vector3.Cross(Vector3.up, way), size * 3.1f * open, size * 2.5f * open, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Violet, .95f * Mathf.Exp(-t * 7f) * alive));
        tone.Quad(PNStarchanterTone.Layer.Light, middle, right, up, size * 2.0f * open, size * 1.6f * open, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Violet * 1.6f, flare)); tone.Quad(PNStarchanterTone.Layer.Light, middle, right, up, size * 1.0f * open, size * .80f * open, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Bright * 2.6f, flare));
        for (int i = 0; i < 34; i++)
        {
            float own = PNStarchanterTone.Hash(i + 71), aside = (i + .5f) / 34f * 2f - 1f, a = Mathf.Sign(aside) * Mathf.Pow(Mathf.Abs(aside), 1.4f) * 160f; var ray = Quaternion.AngleAxis(a, Vector3.up) * way; float ahead = .5f + .5f * Mathf.Cos(a * Mathf.Deg2Rad);
            tone.Grain(camera, at + ray * (size * .25f) + Vector3.up * .10f, (ray + Vector3.up * (.35f + .7f * own)).normalized, i + 130, t - .02f * own, .50f, size * Mathf.Lerp(.55f, 1.35f, ahead) * (.5f + .7f * own), 1.15f * alive, .35f);
        }
    }
    public void Dispose() { if (disposed) return; disposed = true; Free(mesh); Free(node); }
    private static void Free(UnityEngine.Object item) { if (item == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(item); else UnityEngine.Object.DestroyImmediate(item); }
}
#endif
