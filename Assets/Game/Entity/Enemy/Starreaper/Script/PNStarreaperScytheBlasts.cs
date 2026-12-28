#if UNITY_5_3_OR_NEWER
using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The eclipse (registered `project_n:starreaper_eclipse_blast`): a plain disc that depends on its cast. `lit` says on which side its edge is near; the light there is the way out.
public sealed class PNStarreaperEclipseBlast : PNCylinderBlast
{
    private PNStarreaperEclipseVisual visual;
    public PNStarreaperEclipseVisual Visual => visual;
    protected override float FallSeconds => PNStarreaperEclipseVisual.FallSeconds;
    protected override void OnBegin(JObject input) { if (visual == null) visual = new PNStarreaperEclipseVisual(transform); visual.Begin(Center, Radius, Quaternion.AngleAxis(input["lit"].Value<float>(), Vector3.up) * Vector3.forward, Delay, input["tail"].Value<float>()); }
    protected override void OnPhase(float time, float delay) => visual?.Advance(time);
    protected override void OnFall(float seconds) => visual?.Fall(seconds);
    protected override void OnShapeChanged() => visual?.Resize(Radius);
    protected override void OnEnded() => visual?.Stop();
    public override void DisposePooledResources() { visual?.Dispose(); visual = null; }
}

// What the scythe drags over the floor (registered `project_n:starreaper_rush_trail`): a strip that depends on its owner, laid when the rush ends.
public sealed class PNStarreaperTrailBlast : PNStripBlast
{
    private PNStarreaperTrailVisual visual;
    public PNStarreaperTrailVisual Visual => visual;
    protected override float FallSeconds => PNStarreaperTrailVisual.FallSeconds;
    protected override void OnBegin(JObject input) { if (visual == null) visual = new PNStarreaperTrailVisual(transform); var half = Along * (Length * .5f); visual.Begin(Center - half, Center + half, Radius, Delay, input["tail"].Value<float>()); }
    protected override void OnPhase(float time, float delay) => visual?.Advance(time);
    protected override void OnFall(float seconds) => visual?.Fall(seconds);
    protected override void OnShapeChanged() => visual?.Resize(Radius);
    protected override void OnEnded() => visual?.Stop();
    public override void DisposePooledResources() { visual?.Dispose(); visual = null; }
}

// A picture that is a pure function of a blast's own seconds and is drawn for the eye of the moment.
public abstract class PNStarreaperFloorVisual : IDisposable
{
    protected readonly PNStarreaperEnergyMesh Floor, Air; protected readonly PNStarchanterTone Tone; protected readonly PNStarreaperSurge Surge; private bool disposed;
    protected float Radius { get; private set; }
    protected float Delay { get; private set; }
    protected float Tail { get; private set; }
    protected float Time { get; private set; }
    protected float Falling { get; private set; }                                          // 0 = it stands; then up to 1 as a disc that never struck sinks away
    public bool Running { get; private set; }
    protected PNStarreaperFloorVisual(Transform parent, string name, int room = 128)
    { try { Floor = new PNStarreaperEnergyMesh(parent, name + " floor"); Floor.OnFloor(); Air = new PNStarreaperEnergyMesh(parent, name + " air", room); Tone = new PNStarchanterTone(parent, name) { Paint = PNStarreaperArrowTail.Violet }; Surge = new PNStarreaperSurge(parent, name + " surge"); } catch { Dispose(); throw; } }
    protected void Open(float radius, float delay, float tail) { Stop(); Radius = radius; Delay = delay; Tail = Mathf.Max(.05f, tail); Time = 0f; Falling = 0f; Running = true; PNViewCamera.Updated += OnView; OnView(); }
    public void Advance(float seconds) { if (!Running) return; float before = Time; Time = seconds; if (before < Delay && seconds >= Delay && seconds < Delay + .15f) Struck(); OnView(); }
    protected virtual void Struck() { }                                                      // the moment it strikes, while somebody watches
    public void Fall(float seconds) { if (!Running) return; Falling = Mathf.Clamp01(seconds / FallTime); OnView(); }
    public void Resize(float radius) { Radius = radius; }
    protected abstract float FallTime { get; }
    protected abstract void Paint(Camera camera);
    private void OnView() => Render(PNViewCamera.Current);
    public void Render(Camera camera) { if (!Running || disposed || camera == null) return; Floor.Begin(Time); Air.Begin(Time); Tone.Begin(Time); Surge.Begin(); Paint(camera); Surge.End(); Tone.End(); Air.End(); Floor.End(); }
    public void Stop() { if (!Running) return; Running = false; PNViewCamera.Updated -= OnView; Floor.Clear(); Air.Clear(); Surge.Clear(); Tone.Begin(0f); Tone.End(); Released(); }
    protected virtual void Released() { }
    public void Dispose() { if (disposed) return; Stop(); disposed = true; Floor?.Dispose(); Air?.Dispose(); Tone?.Dispose(); Surge?.Dispose(); }
}

// The dark moon on the floor: it spreads over its whole size at once, the light behind it stands out as a crescent on the side where its edge is near, its veins grow inward; one thin cut goes through it from edge to edge, and after a moment either half wanes like the moon, unevenly, into star dust that is carried off.
public sealed class PNStarreaperEclipseVisual : PNStarreaperFloorVisual
{
    public const float FallSeconds = .35f, Spread = .26f; private const float Rim = .30f, Still = .10f, Run = .07f, Waning = 1.0f, Slowing = 1.35f, Early = .035f; private const int Dust = 320; private Vector3 centre, lit;
    public Vector3 Centre => centre;
    public Vector3 Lit => lit;
    // Along which line the cut runs: slanting across the picture, so that the blow from above is seen from its side; of the two slants the one that runs less along the way out. It points to the side the light is on, where the one it is meant for stood.
    public static Vector3 Chord(Vector3 lit, Camera camera)
    {
        var across = camera != null ? Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized : Vector3.right; var a = Quaternion.AngleAxis(24f, Vector3.up) * across; var b = Quaternion.AngleAxis(-24f, Vector3.up) * across;
        var chord = Mathf.Abs(Vector3.Dot(a, lit)) <= Mathf.Abs(Vector3.Dot(b, lit)) + 1e-3f ? a : b; return Vector3.Dot(chord, lit) < -.01f ? -chord : chord;
    }
    protected override float FallTime => FallSeconds;
    private readonly GameObject source; private IPNCameraHandle shake;
    public PNStarreaperEclipseVisual(Transform parent) : base(parent, "Starreaper eclipse") { source = parent.gameObject; }
    protected override void Struck() { if (!Application.isPlaying) return; shake?.Dispose(); shake = PNCameraServices.Current.RequestShake(source, "starreaper.eclipse", new PNShakeSpec(.075f, 24, .24f, .18f, 0, PNShakeShape.Recoil, .35f, 1f, 0f, 8f, PNShakeFalloff.Quadratic)); }
    protected override void Released() { shake?.Dispose(); shake = null; }
    public void Begin(Vector3 at, float radius, Vector3 way, float delay, float tail) { centre = at; lit = way; Open(radius, delay, tail); }
    // The blade goes in, `t` seconds ago: one narrow flash lying along the cut, and dust knocked on the way the blade goes, most where it goes in, a little out of the whole cut and where it comes out again.
    private void Enter(Camera camera, float t)
    {
        var chord = Chord(lit, camera); var across = Vector3.Cross(Vector3.up, chord); var into = centre + chord * (Radius * .95f) + Vector3.up * .04f; var out_ = centre - chord * (Radius * .95f) + Vector3.up * .04f; float left = 1f - Mathf.Clamp01(t / .16f);
        if (left > 0f) { float along = 1.5f + 1.3f * (1f - left); var at = into - chord * (along * .30f); Tone.Quad(PNStarchanterTone.Layer.Light, at, chord, across, along * 1.25f, .42f * left, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Body, left)); Tone.Quad(PNStarchanterTone.Layer.Light, at + Vector3.up * .004f, chord, across, along, .15f * left, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Edge, left)); }
        for (int k = 0; k < 22; k++) { float own = PNStarchanterTone.Hash(k + 7); Tone.Grain(camera, into - chord * (.25f * own), (-chord + Vector3.up * (.35f + .9f * own) + across * (PNStarchanterTone.Hash(k + 13) - .5f) * .7f).normalized, k + 90, t - .02f * own, .36f + .22f * own, 1.5f, 1.25f, -.35f); }
        for (int k = 0; k < 30; k++) { float u = (k + .5f) / 30f, own = PNStarchanterTone.Hash(k + 47); Tone.Grain(camera, Vector3.Lerp(into, out_, u), (Vector3.up * (.6f + .6f * own) - chord * .9f).normalized, k + 130, t - u * Run, .30f + .2f * own, .60f, .95f, -.2f); }
    }
    protected override void Paint(Camera camera)
    {
        float open = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Time / Spread)), radius = Radius * Mathf.Lerp(.30f, 1f, open), after = Time - Delay, near = Mathf.Clamp01(Time / Delay), whole = 1f - Falling; var floor = centre + Vector3.up * .02f;
        if (after > -Early) Enter(camera, after + Early);
        if (after < 0f)
        {
            Floor.Crescent(floor, lit, radius, Rim * open, .75f + .25f * Mathf.Sin(Time * 6f) * near + .35f * near, open * whole);
            Floor.Disc(floor + Vector3.up * .003f, radius, Mathf.Pow(near, 1.15f), open * whole);
            for (int k = 0; k < 26; k++) { float u = Mathf.Repeat(Time * .55f + k * .618034f, 1f), a = k * 2.39996f, r = radius * Mathf.Sqrt((k + .5f) / 26f); var p = centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r + Vector3.up * (.03f + .30f * u); float s = .05f + .05f * PNStarchanterTone.Hash(k); Tone.Quad(PNStarchanterTone.Layer.Light, p, camera.transform.right, camera.transform.up, s, s * 1.3f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(k % 3 == 0 ? Tone.Paint.Body : Tone.Paint.Under, .7f * Mathf.Sin(u * Mathf.PI) * whole * open * (.4f + .6f * near))); }
            return;
        }
        float q = Mathf.Clamp01(after / Tail), flash = 1f - Mathf.Clamp01(after / .12f); var chord = Chord(lit, camera);
        if (flash > 0f) Floor.Crescent(floor, lit, Radius, Rim * flash, .3f + flash, Mathf.Min(1f, flash * 2.5f));
        var front = centre + chord * (Radius * .985f); var back = centre - chord * (Radius * .985f); var across = Vector3.Cross(Vector3.up, chord);
        // Cut: a thin line runs from where the blade went in to where it comes out. For a moment the disc holds, whole; then either half wanes like the moon, from the cut outward, quickly at first, until a thin crescent of light stands at the edge and goes out.
        float u_ = Mathf.Clamp01((after - Still) / Waning), waned = 1f - Mathf.Pow(1f - u_, Slowing), last = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Still + Waning * .80f, Tail - .02f, after));
        Floor.Wane(floor + Vector3.up * .003f, chord, Radius, waned, Mathf.Clamp01((after - Still * .5f) / .06f), last);
        float head = Mathf.Clamp01((after + Early) / Run), left = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.10f, .32f, q)); var tip = Vector3.Lerp(front, back, head); var middle = (front + tip) * .5f + Vector3.up * .012f; float length = Radius * 1.97f * head;
        if (left > 0f && length > .01f)
        {
            Tone.Quad(PNStarchanterTone.Layer.Floor, middle, chord, across, length * 1.12f, .34f + .30f * flash, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Under, .9f * left));
            Tone.Quad(PNStarchanterTone.Layer.Light, middle, chord, across, length * 1.06f, (.09f + .08f * flash) * (.4f + .6f * left), PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Body, left));
        }
        // What it comes apart into: star dust, many small ones and a few large, taken up as the edge passes them and carried off the way the blade went, each on a winding way of its own.
        for (int k = 0; k < Dust; k++)
        {
            float a = k * 2.39996f, r = Mathf.Sqrt((k + .5f) / Dust), x = Mathf.Cos(a) * r, y = Mathf.Sin(a) * r, own = PNStarchanterTone.Hash(k + 31), other = PNStarchanterTone.Hash(k + 57), share = Mathf.Abs(y) / Mathf.Sqrt(1f - x * x), when = Still + Waning * (1f - Mathf.Pow(1f - Mathf.Min(.99f, share), 1f / Slowing)) * .92f + .12f * (own - .5f);
            float life = .45f + .50f * other, t = after - when, w = t / life; if (w <= 0f || w >= 1f) continue; float gone = 1f - Mathf.Pow(1f - w, 1.8f), wind = Mathf.Sin(w * 5f + own * 6.28f) * .16f * w;
            var at = centre + (chord * x + across * y) * Radius + chord * (-(.45f + 1.05f * own) * gone) + across * (Mathf.Sign(y) * .28f * other * gone + wind) + Vector3.up * (.03f + (.25f + .75f * other * own) * gone);
            float size = k % 13 == 0 ? 1.5f : .42f + .62f * own * own; Tone.Mote(camera, at, k, size * (1f - .45f * w), Mathf.Clamp01(w * 9f) * (1f - w * w) * Mathf.Clamp01((Tail - after) / .08f), Time);
        }
    }
}

// The thin line the scythe cut into the floor as it was dragged along: it lies there and lights up, then energy shoots along it from where it began to where it ended, as wide as it hits, and comes apart.
public sealed class PNStarreaperTrailVisual : PNStarreaperFloorVisual
{
    public const float FallSeconds = .30f;
    private Vector3 from, to, way;
    public Vector3 From => from;
    public Vector3 To => to;
    protected override float FallTime => FallSeconds;
    public PNStarreaperTrailVisual(Transform parent) : base(parent, "Starreaper trail") { }
    public void Begin(Vector3 a, Vector3 b, float radius, float delay, float tail) { from = a; to = b; way = (b - a).normalized; Open(radius, delay, tail); }
    // The scar in the floor, `t` seconds after it was begun; `swell` 1 = as thin as when it was cut.
    public static void Scar(PNStarreaperEnergyMesh mesh, Vector3 a, Vector3 b, Vector3 across, float t, float alpha, float swell = 1f)
    {
        const int Parts = 10; var lift = Vector3.up * .034f; float wide = (.15f + .015f * Mathf.Sin(t * 31f)) * swell;
        for (int i = 0; i < Parts; i++) { float u0 = i / (float)Parts, u1 = (i + 1) / (float)Parts; Vector3 P(float u) => Vector3.Lerp(a, b, u) + across * (.018f * Mathf.Sin(u * 19f)) + lift; mesh.Strip(false, P(u0), P(u1), across, across, wide, new Color(.014f, .003f, .030f, .95f * alpha), 10, u0, u1); mesh.Strip(false, P(u0), P(u1), across, across, wide, new Color(.62f, .16f, 1.30f, alpha), 11, u0, u1); }
    }
    protected override void Paint(Camera camera)
    {
        var across = Vector3.Cross(Vector3.up, way); if (Vector3.Dot(across, camera.transform.forward) > 0f) across = -across; float after = Time - Delay, near = Mathf.Clamp01(Time / Delay), whole = 1f - Falling, length = Vector3.Distance(from, to);
        if (after < 0f)
        {
            Scar(Floor, from, to, across, Time, whole, 1f + .5f * near * near);
            for (int k = 0; k < 18; k++) { float u = Mathf.Repeat(Time * 1.1f + k * .618034f, 1f); var p = Vector3.Lerp(from, to, (k + .5f) / 18f) + across * (.10f * (PNStarchanterTone.Hash(k) - .5f)) + Vector3.up * (.03f + .22f * u); float s = .05f + .05f * PNStarchanterTone.Hash(k + 9); Tone.Quad(PNStarchanterTone.Layer.Light, p, camera.transform.right, camera.transform.up, s, s * 1.4f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(k % 3 == 0 ? Tone.Paint.Body : Tone.Paint.Under, .8f * Mathf.Sin(u * Mathf.PI) * whole * near)); }
            return;
        }
        float q = Mathf.Clamp01(after / Tail); Scar(Floor, from, to, across, Time, 1f - Mathf.SmoothStep(0f, 1f, q * 1.5f), 1.5f);
        Surge.Stroke(camera, from, to, Radius, after, .11f, Tail - .10f);
        for (int k = 0; k < 46; k++) { float u = (k + .5f) / 46f, side = PNStarchanterTone.Hash(k + 7) - .5f; Tone.Grain(camera, Vector3.Lerp(from, to, u) + across * (side * .3f) + Vector3.up * .06f, across * side + Vector3.up * 1.4f, k, after - .12f * u - .06f * PNStarchanterTone.Hash(k), .48f, .60f, 1.05f, .5f); }
    }
}
#endif
