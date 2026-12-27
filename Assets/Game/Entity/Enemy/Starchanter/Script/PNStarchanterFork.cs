#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// The light of a fork that is being used (user, 2026-12-27: no lump of light between the tines, the fork itself shines in the Sidus colour): its own facets as light over the gold, a sheen that climbs from the shaft to the tips, and a soft
// glow that follows its outline and leaves the middle open. A child of the fork it lights; switched off when there is nothing to show.
public sealed class PNStarchanterForkLight : IDisposable
{
    private readonly GameObject root; private readonly Mesh body, glow; private readonly Material facets, around, sheen; private bool shown = true, disposed; public bool Shown => shown;
    public PNStarchanterForkLight(Transform fork, int layer)
    {
        var shader = Resources.Load<Shader>("PNStarweaverEffects") ?? throw new InvalidOperationException("Missing star VFX shader."); body = PNStarchanterPresentation.BuildFork(true); glow = BuildGlow();
        Material Make(int mode, bool additive, Color tint) { var m = new Material(shader) { name = "Starchanter fork light " + mode, hideFlags = HideFlags.HideAndDontSave }; m.SetFloat("_Mode", mode); m.SetFloat("_DstBlend", additive ? 1 : 10); tint.a = 1f; m.SetColor("_Tint", tint); m.SetTexture("_NoiseTex", Resources.Load<Texture2D>("StarweaverVfx/Noise")); return m; }
        facets = Make(0, false, Color.Lerp(PNStarchanterTone.Colours.Holy, PNStarchanterTone.Colours.Edge, .55f)); around = Make(0, true, PNStarchanterTone.Colours.Holy); sheen = Make(20, true, PNStarchanterTone.Colours.Edge);
        root = new GameObject("Sidus light of the fork"); root.layer = layer; root.transform.SetParent(fork, false);
        void Draw(string label, Mesh mesh, Material material, float depth)
        {
            var go = new GameObject(label); go.layer = layer; go.transform.SetParent(root.transform, false); go.transform.localPosition = new Vector3(0, 0, depth); go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        }
        Draw("Glow along the outline", glow, around, .030f); Draw("Facets of light", body, facets, -.018f); Draw("Climbing sheen", body, sheen, -.036f); Show(false);
    }
    private void Show(bool on) { if (shown == on) return; shown = on; root.SetActive(on); }
    // `light` 0..1; `opacity` of the fork itself; `reveal` how far the sheen has climbed; `more` on top, for the moment something is released.
    public void Set(float light, float opacity, float reveal, float more, float time)
    {
        light = Mathf.Clamp01(light) * opacity; Show(light > .003f); if (!shown) return; float beat = .92f + .08f * Mathf.Sin(time * 21f);
        facets.SetFloat("_Opacity", Mathf.Min(1f, light * .92f)); around.SetFloat("_Opacity", light * beat * (.55f + .45f * more)); sheen.SetFloat("_Opacity", light * (.30f + .50f * more)); sheen.SetFloat("_Reveal", reveal); sheen.SetFloat("_FxTime", time);
    }
    private static Mesh BuildGlow()
    {
        const float Wide = .046f; float[] at = { -1f, -.55f, 0f, .55f, 1f }, bright = { 0f, .26f, 1f, .26f, 0f }; var v = new System.Collections.Generic.List<Vector3>(); var c = new System.Collections.Generic.List<Color>(); var t = new System.Collections.Generic.List<int>();
        void Limb(System.Collections.Generic.List<Vector2> path)
        {
            var from = path[0]; var to = path[path.Count - 1]; var first = (from - path[1]).normalized * Wide; var last = (to - path[path.Count - 2]).normalized * Wide; path.Insert(0, from + first * .55f); path.Insert(0, from + first); path.Add(to + last * .55f); path.Add(to + last); int start = v.Count;
            for (int i = 0; i < path.Count; i++)
            {
                var way = (path[Mathf.Min(i + 1, path.Count - 1)] - path[Mathf.Max(i - 1, 0)]).normalized; var side = new Vector2(-way.y, way.x); int end = Mathf.Min(i, path.Count - 1 - i); float a = end == 0 ? 0f : end == 1 ? .26f : 1f;
                for (int k = 0; k < 5; k++) { v.Add(path[i] + side * (at[k] * Wide)); c.Add(new Color(1f, 1f, 1f, a * bright[k])); }
                if (i == 0) continue; int p = start + i * 5; for (int k = 0; k < 4; k++) t.AddRange(new[] { p + k - 5, p + k, p + k - 4, p + k - 4, p + k, p + k + 1 });
            }
        }
        const float R = .0635f; var tines = new System.Collections.Generic.List<Vector2> { new Vector2(-R, .172f), new Vector2(-R, .11f), new Vector2(-R, .05f) }; for (int i = 0; i <= 14; i++) { float a = Mathf.PI + Mathf.PI * i / 14f; tines.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * R); } tines.AddRange(new[] { new Vector2(R, .05f), new Vector2(R, .11f), new Vector2(R, .172f) });
        Limb(tines); Limb(new System.Collections.Generic.List<Vector2> { new Vector2(0, -.085f), new Vector2(0, -.13f), new Vector2(0, -.185f) });
        var mesh = new Mesh { name = "Starchanter fork glow", hideFlags = HideFlags.HideAndDontSave }; mesh.SetVertices(v); mesh.SetColors(c); mesh.SetUVs(0, new Vector2[v.Count]); mesh.SetTriangles(t, 0); mesh.RecalculateBounds(); return mesh;
    }
    public void Dispose() { if (disposed) return; disposed = true; foreach (var o in new UnityEngine.Object[] { root, body, glow, facets, around, sheen }) { if (o == null) continue; if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); } }
}

// One gold tuning fork away from the hand: the same mesh as the held one, owned by whoever draws it.
public sealed class PNStarchanterFork : IDisposable
{
    public readonly Transform Body; private readonly Mesh mesh; private readonly Material gold; private readonly PNStarchanterForkLight light; private bool disposed;
    public PNStarchanterFork(Transform parent, int layer, string name)
    {
        var shader = Resources.Load<Shader>("PNStarweaverEffects") ?? throw new InvalidOperationException("Missing star VFX shader."); mesh = PNStarchanterPresentation.BuildFork();
        gold = new Material(shader) { name = "Starchanter thrown fork", hideFlags = HideFlags.HideAndDontSave }; gold.SetFloat("_Mode", 0); gold.SetFloat("_DstBlend", 10); gold.SetColor("_Tint", Color.white);
        var go = new GameObject(name); go.layer = layer; go.transform.SetParent(parent, false); go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = gold; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; Body = go.transform; light = new PNStarchanterForkLight(Body, layer);
    }
    // `at` is the middle of the shaft; `axis` points to the open end.
    public void Set(Vector3 at, Vector3 axis, Camera camera, float scale, float opacity, float shine, float more, float time)
    {
        bool on = opacity > 0f && scale > 0f; if (Body.gameObject.activeSelf != on) Body.gameObject.SetActive(on); if (!on) return;
        var look = Vector3.ProjectOnPlane(camera.transform.forward, axis); if (look.sqrMagnitude < 1e-4f) look = camera.transform.up; Body.SetPositionAndRotation(at, Quaternion.LookRotation(look, axis)); Body.localScale = Vector3.one * scale;
        gold.SetFloat("_Opacity", opacity); light.Set(shine, opacity, 1f, more, time);
    }
    public void Dispose() { if (disposed) return; disposed = true; light?.Dispose(); if (Body != null) Destroy(Body.gameObject); Destroy(mesh); Destroy(gold); }
    private static void Destroy(UnityEngine.Object value) { if (value == null) return; if (Application.isPlaying) UnityEngine.Object.Destroy(value); else UnityEngine.Object.DestroyImmediate(value); }
}

// The thrown fork in flight: all movement, damage and admission rules stay in the directional implementation. It flies like a spear, the spike of its shaft first, and dips to the floor over its last stretch (the box itself keeps its height), with the
// two strokes of its prongs behind it (PNStarchanterTone).
public sealed class PNStarchanterForkProjectile : PNDirectionalProjectile
{
    public const float Size = PNStarchanterPresentation.WeaponScale * 1.7f;
    private PNStarchanterFork fork; private PNStarchanterTone tail; private float whole; private bool watching;
    public override void OnPoolCreated() { base.OnPoolCreated(); fork = new PNStarchanterFork(transform, PNLayers.Projectile, "Thrown tuning fork"); tail = new PNStarchanterTone(transform, "Thrown fork tail"); }
    protected override void OnStart(PNProjectileSpawn spawn) { base.OnStart(spawn); whole = (Launch.Input as JObject)?["distance"]?.Value<float>() ?? 0f; if (!watching) { watching = true; PNViewCamera.Updated += OnView; } OnView(); }
    private void OnView() { if (IsRunning) Render(PNViewCamera.Current); }
    public void Render(Camera camera)
    {
        if (fork == null || camera == null) return; var way = Forward; way.y = 0; way.Normalize(); float left = Mathf.Max(0f, whole - Distance), dip = whole > 0f ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, .55f, left)) : 0f;
        var at = Position + Vector3.down * (dip * .06f); var axis = (Vector3.up * (.06f + dip * .85f) - way).normalized; float scale = Size * (float)Launch.ScaleFactor;
        fork.Set(at, axis, camera, scale, 1f, 1f, .25f, Age); tail.Begin(Age); var prongs = at + axis * (.09f * scale);
        tail.Flight(camera, prongs, way, Distance, Age, .75f * (float)Launch.ScaleFactor, scale); tail.End();
    }
    private void Quiet() { if (watching) { watching = false; PNViewCamera.Updated -= OnView; } tail?.Clear(); if (fork != null) fork.Body.gameObject.SetActive(false); }
    protected override void Cleanup() { try { Quiet(); } finally { base.Cleanup(); } }
    public override void DisposePooledResources() { Quiet(); fork?.Dispose(); fork = null; tail?.Dispose(); tail = null; base.DisposePooledResources(); }
}

// Where the thrown fork stands: a cylinder blast whose `delay` covers the flight and the `fuse`. Its floor is warned of from the throw on (PNStarchanterTone.Omen). From `fuse` seconds before the end the fork stands in the floor, leaning the way it came
// (`heading`, degrees), and hums louder and louder under a thin ray that comes down on it; then it rings: a pillar of light and a halo as wide as the hit (PNStarchanterTone.Chime), and the fork goes up in motes.
public sealed class PNStarchanterForkBlast : PNCylinderBlast
{
    public static new void Validate(JToken token, EveRegistryHub hub = null)
    {
        var o = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(o, "delay", "tail", "radius", "height", "value", "canCrit", "tags", "fuse", "heading"); PNBlastSchema.ValidateCommon(o, hub);
        double fuse = PNBuffContentBatch.Number(o, "fuse"), heading = PNBuffContentBatch.Number(o, "heading"); if (!(fuse > 0) || fuse > PNBuffContentBatch.Number(o, "delay") + 1e-6) throw new FormatException("fuse must be in (0, delay]."); if (double.IsNaN(heading) || double.IsInfinity(heading)) throw new FormatException("heading must be finite.");
    }
    private float fuse, heading; private PNStarchanterForkRing visual;
    public PNStarchanterForkRing Visual => visual;
    protected override void ReadShape(JObject input) { fuse = input["fuse"].Value<float>(); heading = input["heading"].Value<float>(); }
    protected override void OnBegin(JObject input) { if (visual == null) visual = new PNStarchanterForkRing(transform, gameObject.layer); visual.Begin(Center, Quaternion.AngleAxis(heading, Vector3.up) * Vector3.forward, Radius, Delay, fuse); }
    protected override void OnPhase(float time, float delay) => visual?.Advance(time);
    protected override void OnEnded() => visual?.Stop();
    protected override void OnShapeChanged() => visual?.Resize(Radius);
    public override void DisposePooledResources() { visual?.Dispose(); visual = null; }
}

public sealed class PNStarchanterForkRing : IDisposable
{
    private readonly GameObject root; private readonly PNStarchanterFork fork; private readonly PNStarchanterTone fx; private Vector3 centre, way; private float radius, delay, fuse, age; private bool running, disposed;
    public bool Standing => running && age >= delay - fuse && age < delay;
    public (Vector3 Centre, float Radius)? Warned => fx?.Warned;
    public PNStarchanterForkRing(Transform parent, int layer)
    {
        root = new GameObject("Starchanter ringing fork"); root.layer = layer; root.transform.SetParent(parent, false);
        try { fork = new PNStarchanterFork(root.transform, layer, "Standing tuning fork"); fx = new PNStarchanterTone(root.transform, "Ringing fork"); fork.Body.gameObject.SetActive(false); } catch { Dispose(); throw; }
    }
    public void Begin(Vector3 at, Vector3 heading, float size, float delaySeconds, float fuseSeconds)
    {
        Stop(); centre = at; way = heading; radius = size; delay = delaySeconds; fuse = fuseSeconds; age = 0; running = true; PNViewCamera.Updated += OnView; OnView();
    }
    public void Resize(float size) { if (running) radius = size; }
    public void Advance(float seconds) { if (!running) return; age = seconds; OnView(); }
    private void OnView() => Render(PNViewCamera.Current);
    public void Render(Camera camera)
    {
        if (!running || disposed || camera == null) return;
        float stood = age - (delay - fuse), rung = age - delay; root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); fx.Begin(age);
        fx.Omen(camera, centre, radius, age / delay, age);      // from the throw on, so there is time to leave
        if (stood < 0f) { fork.Set(centre, Vector3.up, camera, 0f, 0f, 0f, 0f, age); fx.End(); return; }
        float hum = Mathf.Clamp01(stood / fuse), gone = rung > 0f ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.02f, .26f, rung)) : 0f, shiver = Mathf.Sin(age * 95f) * (.010f + .035f * hum * hum) + Mathf.Sin(stood * 34f) * .30f * Mathf.Exp(-stood * 11f);
        const float Size = PNStarchanterForkProjectile.Size; var side = Vector3.Cross(Vector3.up, way); var axis = (Vector3.up * .94f - way * .34f + side * shiver).normalized;            // the spike is in the floor, the prongs up
        var middle = centre - Vector3.up * .02f + axis * (.19f * Size); fork.Set(middle, axis, camera, Size, 1f - gone, 1f, hum, age); var open = middle + axis * (.09f * Size);
        var right = camera.transform.right; var up = camera.transform.up; var front = -camera.transform.forward * .006f;
        if (rung < 0f)
        {   // the hum: a thin ray from above that grows brighter, a halo over the prongs, and motes that begin to rise
            float beat = .5f + .5f * Mathf.Sin(stood * (16f + 14f * hum));
            fx.Pillar(camera, centre, .10f + .14f * hum, 2.2f, PNStarchanterTone.Colours.Holy, (.30f + .50f * hum) * Mathf.Clamp01(stood * 8f)); fx.Pillar(camera, centre + front * 2f, .03f + .05f * hum, 2.3f, PNStarchanterTone.Colours.Edge, (.35f + .60f * hum) * Mathf.Clamp01(stood * 8f));
            var above = open + Vector3.up * .14f; float ring = .12f + .015f * beat; fx.Ring(PNStarchanterTone.Layer.Light, above, ring, PNStarchanterTone.Halo, 0f, PNStarchanterTone.Colours.Holy, .55f + .35f * hum); fx.Ring(PNStarchanterTone.Layer.Light, above, ring, PNStarchanterTone.Soft, 0f, PNStarchanterTone.Colours.Edge, .8f);
            for (int i = 0; i < 10; i++) { float a = i * 2.39996f; fx.Grain(camera, centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (.10f + .16f * PNStarchanterTone.Hash(i + 5)), Vector3.up, i + 160, stood - i * .035f, .5f, .10f, .9f, .7f); }
        }
        else
        {
            fx.Chime(camera, centre, radius, rung, 2.6f);
            for (int i = 0; i < 16; i++) { float a = i * 2.39996f; fx.Grain(camera, middle + axis * ((i / 16f - .5f) * .34f * Size), (right * Mathf.Cos(a) + up * (Mathf.Sin(a) + .6f)).normalized, i + 130, rung, .7f, .16f, 1.1f, .8f); }      // the fork itself goes up as light
        }
        fx.End();
    }
    public void Stop() { if (!running) return; running = false; PNViewCamera.Updated -= OnView; fx?.Clear(); if (fork != null) fork.Body.gameObject.SetActive(false); }
    public void Dispose() { if (disposed) return; Stop(); disposed = true; fork?.Dispose(); fx?.Dispose(); if (root != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); } }
}
#else
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
public sealed class PNStarchanterForkProjectile { }
public sealed class PNStarchanterForkBlast
{
    public static void Validate(JToken token, EveRegistryHub hub = null)
    {
        var o = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(o, "delay", "tail", "radius", "height", "value", "canCrit", "tags", "fuse", "heading"); PNBlastSchema.ValidateCommon(o, hub);
        double fuse = PNBuffContentBatch.Number(o, "fuse"), heading = PNBuffContentBatch.Number(o, "heading"); if (!(fuse > 0) || fuse > PNBuffContentBatch.Number(o, "delay") + 1e-6) throw new FormatException("fuse must be in (0, delay]."); if (double.IsNaN(heading) || double.IsInfinity(heading)) throw new FormatException("heading must be finite.");
    }
}
#endif
