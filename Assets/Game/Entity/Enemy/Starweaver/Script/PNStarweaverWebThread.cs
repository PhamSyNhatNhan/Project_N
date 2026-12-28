#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// One thread of the web (registered `project_n:starweaver_web_thread`): a strip blast under the whole path of one needle, made when the needle leaves. Its one clock carries everything: the faint trace ahead of the needle, the thread
// it lays (`flight` seconds), the `glow` in which the thread tightens and brightens, and the snap at `delay`. Touching it before that does nothing. Ended before the snap (the cast was cancelled) it sinks to the floor.
public sealed class PNStarweaverWebThread : PNStripBlast
{
    private PNStarweaverThreadVisual visual;
    public PNStarweaverThreadVisual Visual => visual;
    protected override float FallSeconds => PNStarweaverThreadVisual.FallSeconds;
    protected override void OnBegin(JObject input)
    {
        if (visual == null) visual = new PNStarweaverThreadVisual(transform, gameObject.layer);
        var half = Along * (Length * .5f); visual.Begin(Center - half, Center + half, input["lift"].Value<float>(), Radius, input["flight"].Value<float>(), input["glow"].Value<float>(), Delay);
    }
    protected override void OnPhase(float time, float delay) => visual?.Advance(time);
    protected override void OnFall(float seconds) => visual?.Fall(seconds);
    protected override void OnShapeChanged() => visual?.Resize(Radius);
    protected override void OnEnded() => visual?.Stop();
    public override void DisposePooledResources() { visual?.Dispose(); visual = null; }
}

// The picture of one thread, a pure function of the blast's seconds. The needle draws a gold wire `lift` metres above the floor; behind it the wire sinks and lies ON the floor, exactly where it will hurt: a thin line while it only lies
// there, with a violet light as wide as the hit when it is about to snap. All of it is drawn under the characters. It uses the Starweaver's own shader and textures (PNStarweaverEffects, StarweaverVfx).
public sealed class PNStarweaverThreadVisual : IDisposable
{
    public const float FallSeconds = .35f, SettleSeconds = .32f, Lying = .03f;
    private const int Points = 84, Grains = 34;
    private readonly GameObject root; private readonly List<Material> materials = new List<Material>(); private readonly List<Mesh> meshes = new List<Mesh>();
    private readonly LineRenderer wire, trace, aura, flash; private readonly Material wireMat, traceMat, auraMat, flashMat, floorMat, grainMat; private readonly Mesh floor, grain;
    private readonly Vector3[] path = new Vector3[Points], floorV = new Vector3[4], grainV = new Vector3[Grains * 4]; private readonly Color[] grainC = new Color[Grains * 4]; private readonly Vector2[] floorUv = new Vector2[4];
    private Vector3 from, to; private float lift, radius, flight, glow, delay, time, fall; private bool running, falling, disposed;
    // What the checks ask: how much of the thread is laid (0..1), how far it is on its way to the snap (0 hanging, 1 about to snap), whether it has snapped.
    public float Laid => Mathf.Clamp01(time / Mathf.Max(.001f, flight));
    public float Tension => Mathf.Clamp01(1f - (delay - time) / Mathf.Max(.001f, glow));
    public bool Snapped => running && !falling && time >= delay;
    public bool Falling => running && falling;
    public bool Shown => running;
    public (Vector3 From, Vector3 To, float Radius) Line => (from, to, radius);

    public PNStarweaverThreadVisual(Transform parent, int layer)
    {
        root = new GameObject("Starweaver web thread"); root.layer = layer; root.transform.SetParent(parent, false);
        try
        {
            floorMat = Make(10, "Ribbon", Color.white, false, 2991); traceMat = Make(13, null, new Color(1f, .92f, .8f), false, 2992); auraMat = Make(5, "Ribbon", new Color(.50f, .13f, .95f), true, 2993);
            wireMat = Make(13, null, new Color(1.25f, 1.15f, 1f), false, 2995); flashMat = Make(5, "Ribbon", new Color(.95f, .38f, 1.35f), true, 2994); grainMat = Make(1, null, new Color(1.15f, 1.15f, 1.15f), false, 3011);      // vertex colours stay within 0..1
            trace = Wire("Trace ahead of the needle", traceMat); aura = Wire("Violet light around the thread", auraMat); wire = Wire("Gold thread", wireMat); flash = Wire("Snap", flashMat);
            floor = Shape("Light on the floor", floorMat, 1); grain = Shape("Star dust", grainMat, Grains);
            var white = new[] { Color.white, Color.white, Color.white, Color.white }; floor.vertices = floorV; floor.colors = white; floor.uv = new Vector2[4]; floor.triangles = Quads(1);
            var uv = new Vector2[Grains * 4]; for (int i = 0; i < Grains; i++) { uv[i * 4] = Vector2.zero; uv[i * 4 + 1] = Vector2.right; uv[i * 4 + 2] = Vector2.one; uv[i * 4 + 3] = Vector2.up; }
            grain.vertices = grainV; grain.colors = grainC; grain.uv = uv; grain.triangles = Quads(Grains); root.SetActive(false);
        }
        catch { Dispose(); throw; }
    }
    private Material Make(int mode, string mask, Color tint, bool additive, int queue)
    {
        var shader = Resources.Load<Shader>("PNStarweaverEffects") ?? throw new InvalidOperationException("Starweaver shader missing"); var m = new Material(shader) { name = "Starweaver thread " + mode, hideFlags = HideFlags.HideAndDontSave, renderQueue = queue }; materials.Add(m);
        m.SetFloat("_Mode", mode); m.SetFloat("_DstBlend", additive ? 1 : 10); m.SetColor("_Tint", tint); m.SetTexture("_NoiseTex", Resources.Load<Texture2D>("StarweaverVfx/Noise")); if (mask != null) m.SetTexture("_MainTex", Resources.Load<Texture2D>("StarweaverVfx/" + mask)); return m;
    }
    private T Child<T>(string name, Material material) where T : Renderer
    {
        var go = new GameObject(name); go.layer = root.layer; go.transform.SetParent(root.transform, false); var r = go.AddComponent<T>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; return r;
    }
    private LineRenderer Wire(string name, Material material) { var r = Child<LineRenderer>(name, material); r.useWorldSpace = true; r.positionCount = Points; return r; }
    private Mesh Shape(string name, Material material, int quads)
    { var mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic(); meshes.Add(mesh); Child<MeshRenderer>(name, material).gameObject.AddComponent<MeshFilter>().sharedMesh = mesh; return mesh; }
    private static int[] Quads(int count) { var t = new int[count * 6]; for (int i = 0; i < count; i++) { int k = i * 4, j = i * 6; t[j] = k; t[j + 1] = k + 1; t[j + 2] = k + 2; t[j + 3] = k; t[j + 4] = k + 2; t[j + 5] = k + 3; } return t; }

    public void Begin(Vector3 start, Vector3 end, float height, float halfWidth, float flightSeconds, float glowSeconds, float delaySeconds)
    {
        Stop(); from = start; to = end; lift = height; radius = halfWidth; flight = flightSeconds; glow = glowSeconds; delay = delaySeconds; time = fall = 0f; falling = false; running = true; root.SetActive(true); PNViewCamera.Updated += OnView; OnView();
    }
    public void Resize(float halfWidth) { if (running) radius = halfWidth; }
    public void Advance(float seconds) { if (!running) return; time = seconds; OnView(); }
    public void Fall(float seconds) { if (!running) return; falling = true; fall = seconds; OnView(); }
    private void OnView() => Render(PNViewCamera.Current);
    private static float Hash(int i) { float v = Mathf.Sin(i * 12.9898f + 4.1f) * 43758.5453f; return v - Mathf.Floor(v); }

    public void Render(Camera camera)
    {
        if (!running || disposed || camera == null) return;
        root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); foreach (var m in materials) m.SetFloat("_FxTime", time);
        float laid = Laid, tension = Tension, snap = time - delay, drop = falling ? Mathf.Clamp01(fall / FallSeconds) : 0f, left = 1f - drop; bool snapped = Snapped;
        var along = to - from; float length = along.magnitude; along /= Mathf.Max(.001f, length); var side = Vector3.Cross(Vector3.up, along); var up = Vector3.up;

        // The trace: the whole way at once, faint, gone once the thread lies there.
        float traced = Mathf.Clamp01(time / .10f) * (1f - Mathf.Clamp01((time - flight) / .2f)) * left; trace.enabled = traced > .01f;
        if (trace.enabled) { for (int i = 0; i < Points; i++) path[i] = Vector3.Lerp(from, to, i / (Points - 1f)) + up * Lying; trace.SetPositions(path); Width(trace, .010f, .010f); traceMat.SetFloat("_Reveal", 1f); traceMat.SetFloat("_Opacity", .40f * traced); }

        // The wire: it sinks behind the needle and lies slack, is straight and trembles when it is pulled, whips up off the floor when it snaps.
        float shown = Mathf.Max(.002f, laid), pull = tension * tension * (3f - 2f * tension), shake = snapped ? .05f * Mathf.Exp(-snap * 11f) : .0015f + .0075f * pull, whip = snapped ? .17f * Mathf.Exp(-snap * 9f) * Mathf.Clamp01(snap / .02f) : 0f;
        for (int i = 0; i < Points; i++)
        {
            float u = i / (Points - 1f), at = u * shown, arch = Mathf.Sin(Mathf.PI * at), sunk = Mathf.SmoothStep(0f, 1f, (time - at * flight) / SettleSeconds), wave = Mathf.Sin(at * length * 2.3f + Hash((int)(length * 7f)) * 6f) * .022f * sunk * (1f - pull);
            float tremble = shake * arch * Mathf.Sin(time * 95f + at * length * (snapped ? 2.1f : 3.4f));
            path[i] = Vector3.Lerp(from, to, at) + up * (Mathf.Lerp(lift, Lying, sunk) + whip * arch * Mathf.Abs(Mathf.Sin(at * length * 1.7f + snap * 40f))) + side * (wave * arch + tremble);
        }
        float broken = snapped ? Mathf.Clamp01(snap / .20f) : 0f; wire.enabled = broken < 1f && left > .01f;
        if (wire.enabled) { wire.SetPositions(path); float w = .010f + .009f * pull; Width(wire, w, w); wireMat.SetFloat("_Reveal", 1f - broken); wireMat.SetFloat("_Opacity", left); wireMat.SetColor("_Tint", Color.Lerp(new Color(1.2f, 1.1f, .95f), new Color(2.6f, 2.2f, 1.7f), snapped ? 1f : pull)); }
        float aural = snapped ? Mathf.Clamp01(1f - snap / .30f) : .16f + .84f * pull; aura.enabled = aural * left > .01f;
        if (aura.enabled) { aura.SetPositions(path); float w = Mathf.Lerp(.045f, radius * 2.6f, snapped ? 1f : pull); Width(aura, w, w); auraMat.SetFloat("_Opacity", aural * left * .9f); }
        float flashed = snapped ? 1f - Mathf.Clamp01(snap / .20f) : 0f; flash.enabled = flashed > .01f;
        if (flash.enabled) { flash.SetPositions(path); float w = radius * Mathf.Lerp(1.2f, 2.7f, flashed); Width(flash, w, w); flashMat.SetFloat("_Opacity", flashed); }

        // Its light on the floor: where it hits, thin while it lies there, the whole width of the hit when it snaps.
        float ground = snapped ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((snap - .08f) / .34f)) : Mathf.Clamp01(time / Mathf.Max(.05f, flight)) * (.26f + .66f * pull), half = Mathf.Lerp(.018f, radius, snapped ? 1f : pull); var lay = up * .012f;
        Vector3 a = from + lay, b = Vector3.Lerp(from, to, shown) + lay; if (pull > 0f || snapped) { a -= along * half; b += along * half; }
        floorV[0] = a - side * half; floorV[1] = b - side * half; floorV[2] = b + side * half; floorV[3] = a + side * half; float tiles = length * shown / 1.6f; floorUv[0] = Vector2.zero; floorUv[1] = new Vector2(tiles, 0f); floorUv[2] = new Vector2(tiles, 1f); floorUv[3] = Vector2.up;
        floor.vertices = floorV; floor.uv = floorUv; floor.RecalculateBounds(); floorMat.SetFloat("_Opacity", ground * left);

        // A small star at each end, and the dust it leaves.
        var right = camera.transform.right; var rise = camera.transform.up; var front = -camera.transform.forward * .01f; float near = Mathf.Lerp(lift, Lying, Mathf.SmoothStep(0f, 1f, time / SettleSeconds)), end = Mathf.Lerp(lift, Lying, Mathf.SmoothStep(0f, 1f, (time - flight) / SettleSeconds)), knot = snapped ? Mathf.Clamp01(1f - snap / .25f) : 1f, twinkle = 1f + .18f * Mathf.Sin(time * 11f);
        Star(0, from + up * near + front, (.055f + .055f * pull) * twinkle * Mathf.Clamp01(time / .08f), new Color(1f, .56f, .06f, knot * left)); Star(1, to + up * end + front, laid >= 1f ? (.055f + .055f * pull) * twinkle : 0f, new Color(1f, .56f, .06f, knot * left));
        for (int i = 2; i < Grains; i++)
        {
            float h = Hash(i), g = Hash(i + 57), age = snap - .05f * g, life = .32f + .25f * Hash(i + 91); if (!snapped || age <= 0f || age >= life) { Star(i, from, 0f, Color.clear); continue; }
            float gone = age / life; var place = Vector3.Lerp(from, to, (i - 2 + h) / (Grains - 2f)) + up * (.06f + (.75f + .85f * g) * age - 1.7f * age * age) + side * ((h - .5f) * 1.5f * age) + front;
            Star(i, place, Mathf.Lerp(.030f, .062f, g) * (1f - gone * gone), i % 3 == 0 ? new Color(.40f, .07f, 1f, 1f - gone) : new Color(1f, .56f, .06f, 1f - gone));
        }
        grain.vertices = grainV; grain.colors = grainC; grain.RecalculateBounds();

        void Star(int i, Vector3 at, float size, Color color)
        { int k = i * 4; var x = right * (size * .5f); var y = rise * (size * .5f); grainV[k] = at - x - y; grainV[k + 1] = at + x - y; grainV[k + 2] = at + x + y; grainV[k + 3] = at - x + y; for (int j = 0; j < 4; j++) grainC[k + j] = color; }
    }
    private static void Width(LineRenderer line, float start, float end) { line.startWidth = start; line.endWidth = end; }
    public void Stop() { if (!running) return; running = false; falling = false; PNViewCamera.Updated -= OnView; if (root != null) root.SetActive(false); }
    public void Dispose()
    {
        if (disposed) return; Stop(); disposed = true; foreach (var m in materials) Destroy(m); foreach (var m in meshes) Destroy(m); materials.Clear(); meshes.Clear(); Destroy(root);
    }
    private static void Destroy(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
}
#else
public sealed class PNStarweaverWebThread { }
#endif
