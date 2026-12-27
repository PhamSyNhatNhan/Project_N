#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;

// The light of the heal that heals ONCE (the Sidus form). It stands on the mist, constellations and fronts of the ordinary heal (PNStarchanterHealingZone; user: a plain halo was less impressive than the ordinary one) and goes further: while the
// fork is held up everything turns and runs into it, streams of light along the floor with it; then a beat of rest, tight and still with a ring that closes on it (user); at the heal it all bursts out at once, a pillar of light comes down on the Starchanter and on every ally it healed (it stays with
// them while they walk), closed rings rise along their bodies and a curtain of light stands up at the edge. In the look of its blows (PNStarchanterTone) but in green, so nobody takes it for a floor that will hurt.
// Placed by the age of the run until the heal, on the puppet's clock after it, because the run ends before the light has gone.
public sealed class PNStarchanterMercyVisual : IDisposable
{
    public const float After = 1.25f; private const float Broken = .18f; private const int Most = PNStarchanterHealView.MaxRecipients;
    private readonly GameObject root; private readonly Transform[] healed = new Transform[Most]; private readonly Vector3[] places = new Vector3[Most]; private PNStarchanterTone tone;
    private int count; private float age, hold, rest, radius, since, fading; private bool holding, given, disposed; private Vector3 centre;
    public bool Holding => holding && !given; public bool Given => given && since < After; public int Healed => Given ? count : 0; public float Radius => radius; public bool Showing => tone != null && tone.Showing;
    public PNStarchanterMercyVisual(Transform parent) { root = new GameObject("Starchanter mercy"); root.layer = parent.gameObject.layer; root.transform.SetParent(parent, false); }

    // The fork is held up, `seconds` so far: everything runs in for `draw` seconds, then rests for `beat` seconds.
    public void Hold(float seconds, float draw, float beat, float size) { if (disposed) return; if (!holding) { holding = true; given = false; count = 0; } age = seconds; hold = draw; rest = beat; radius = size; }
    // It heals now (`late` seconds ago for a machine that hears of it later).
    public void Give(Transform caster, System.Collections.Generic.IReadOnlyList<Transform> who, float late)
    {
        if (disposed || given) return; given = true; since = Mathf.Max(0f, late); centre = caster.position; count = 0;
        for (int i = 0; i < who.Count && count < Most; i++) if (who[i] != null && who[i] != caster) { healed[count] = who[i]; places[count++] = who[i].position; }
    }
    public void End() { if (holding && !given) fading = Broken; holding = false; }
    public void Advance(float dt) { if (dt <= 0f) return; if (given) since += dt; if (fading > 0f) fading -= dt; }

    public void Draw(Transform caster, Transform fork, Camera camera)
    {
        if (!Holding && !Given && fading <= 0f) { tone?.Clear(); return; }
        if (tone == null) tone = new PNStarchanterTone(root.transform, "Starchanter mercy") { Paint = PNStarchanterTone.Mercy }; tone.Begin(given ? since : age); if (given) Light(camera); else Gather(caster.position, fork, camera); tone.End();
    }
    private void Gather(Vector3 middle, Transform fork, Camera camera)
    {
        centre = middle; float p = Mathf.Clamp01(age / hold), still = rest > 0f ? Mathf.Clamp01((age - hold) / rest) : 0f, shown = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(age / .12f)) * (holding ? 1f : Mathf.Clamp01(fading / Broken)); var open = fork.TransformPoint(new Vector3(0f, .10f, 0f)); var front = -camera.transform.forward * .02f;
        tone.Quad(PNStarchanterTone.Layer.Floor, centre + Vector3.up * .02f, Vector3.right, Vector3.forward, radius * Mathf.Lerp(2f, .9f, p * p), radius * Mathf.Lerp(2f, .9f, p * p), PNStarchanterTone.Glow, PNStarchanterTone.Fade(tone.Paint.Holy, (.10f + .55f * p * p) * shown));
        for (int k = 0; k < Streams; k++) Stream(open, k, p, shown);
        if (still > 0f)
        {
            // The beat: the floor around goes darker, a ring closes on the Starchanter, a few motes circle tightly around it.
            float held = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(still * 3f)) * shown; tone.Quad(PNStarchanterTone.Layer.Floor, centre + Vector3.up * .014f, Vector3.right, Vector3.forward, radius * 2.1f, radius * 2.1f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(tone.Paint.Under, .55f * held));
            tone.Quad(PNStarchanterTone.Layer.Floor, centre + Vector3.up * .028f, Vector3.right, Vector3.forward, radius * Mathf.Lerp(.62f, .40f, still), radius * Mathf.Lerp(.62f, .40f, still), PNStarchanterTone.Glow, PNStarchanterTone.Fade(tone.Paint.Edge, .75f * held));
            tone.Ring(PNStarchanterTone.Layer.Floor, centre + Vector3.up * .034f, radius * Mathf.Lerp(.46f, .13f, still * still), PNStarchanterTone.Soft, 0f, tone.Paint.Edge, held);
            for (int i = 0; i < 14; i++) { float a = i * 2.39996f + age * 7f, far = (.20f + .12f * PNStarchanterTone.Hash(i + 71)) * (1f - .35f * still); tone.Mote(camera, centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * far + Vector3.up * (.05f + .40f * PNStarchanterTone.Hash(i + 83)), i, 1f, held, age); }
        }
        for (int i = 0; i < 60; i++)
        {
            float born = hold * .6f * PNStarchanterTone.Hash(i + 11), q = Mathf.InverseLerp(born, hold, age); if (q <= 0f || q >= 1f) continue; float far = (.45f + .52f * PNStarchanterTone.Hash(i + 23)) * (1f - q * q);
            var at = Along(open, i * 2.39996f, 1f - far, q * q) + Vector3.up * (.04f + Mathf.Sin(q * Mathf.PI) * (.12f + .30f * PNStarchanterTone.Hash(i + 31))); tone.Mote(camera, at, i, .9f + .6f * q, Mathf.Clamp01(q * 6f) * shown, age);
        }
        float thin = 1f - .60f * Mathf.SmoothStep(0f, 1f, still); tone.Pillar(camera, open - Vector3.up * .08f, (.10f + .26f * p * p) * thin, 2.2f, tone.Paint.Holy, (.20f + .55f * p) * shown); tone.Pillar(camera, open - Vector3.up * .08f + front, (.03f + .08f * p * p) * thin, 2.3f, tone.Paint.Edge, (.30f + .65f * p) * shown);
    }
    // A place on the way from the edge (0) into the fork (1), which turns more the nearer it comes.
    private Vector3 Along(Vector3 open, float angle, float s, float near) { angle += s * s * 3.4f; return Vector3.Lerp(centre, new Vector3(open.x, centre.y, open.z), near) + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (radius * .96f * (1f - s)) + Vector3.up * ((open.y - centre.y) * near * near); }
    private const int Streams = 9;
    // One stream of light along the floor into the fork: two in turn, the second leaves later.
    private void Stream(Vector3 open, int k, float p, float shown)
    {
        float leave = k % 3 * .16f, head = Mathf.InverseLerp(leave, .98f, p); if (head <= 0f || head >= 1f) return; head = Mathf.Pow(head, 1.5f); const int Parts = 18; float tail = Mathf.Max(0f, head - .70f), angle = k * Mathf.PI * 2f / Streams; int first = tone.Open(); var last = Along(open, angle, tail, tail * tail);
        for (int i = 0; i <= Parts; i++)
        {
            float u = i / (float)Parts, s = Mathf.Lerp(tail, head, u); var at = Along(open, angle, s, s * s * s); var way = Along(open, angle, s + .01f, (s + .01f) * (s + .01f) * (s + .01f)) - at; var side = Vector3.Cross(Vector3.up, way).normalized * ((.05f + .11f * Mathf.Sin(u * Mathf.PI)) * (1f - .40f * s));
            var colour = Color.Lerp(tone.Paint.Holy, tone.Paint.Edge, u * u); colour.a = .80f * shown * Mathf.SmoothStep(0f, 1f, u * 2.2f) * (1f - Mathf.SmoothStep(.9f, 1f, u)); at += Vector3.up * .05f; tone.Column(at - side, at + side, u, colour, colour);
        }
        tone.Close(first, PNStarchanterTone.Layer.Beam);
    }
    private static float Off(float from, float to, float t) => 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, t));
    private void Light(Camera camera)
    {
        float t = since, open = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / .26f), 3f), gone = Off(.40f, .95f, t); var floor = centre + Vector3.up * .03f;
        tone.Quad(PNStarchanterTone.Layer.Floor, floor, Vector3.right, Vector3.forward, radius * (.9f + 1.3f * open), radius * (.9f + 1.3f * open), PNStarchanterTone.Glow, PNStarchanterTone.Fade(Color.Lerp(tone.Paint.Edge, tone.Paint.Holy, open), .85f * Mathf.Exp(-t * 4.5f) + .16f * gone));
        tone.Ring(PNStarchanterTone.Layer.Floor, floor + Vector3.up * .004f, radius * Mathf.Lerp(.10f, 1f, open), PNStarchanterTone.Soft, 0f, Color.Lerp(tone.Paint.Body, tone.Paint.Edge, .55f), gone);
        tone.Curtain(floor, radius * open, .15f + .75f * open, tone.Paint.Holy, .62f * Off(.12f, .85f, t)); tone.Curtain(floor, radius * open * .985f, .08f + .30f * open, tone.Paint.Edge, .55f * Off(.10f, .60f, t));
        Blessed(camera, centre, t, 1.15f, 2.9f, 0); for (int i = 0; i < count; i++) { if (healed[i] != null) places[i] = healed[i].position; Blessed(camera, places[i], t - .06f, .85f, 2.5f, i + 1); }
        for (int i = 0; i < 54; i++) { float a = i * 2.39996f, far = radius * Mathf.Sqrt((i + .5f) / 54f) * .97f; tone.Grain(camera, centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * far + Vector3.up * .04f, Vector3.up, i + 240, t - .20f * (far / radius), 1.0f, .30f, 1.15f, .85f); }
    }
    // A pillar of light on somebody, a halo at the feet, a soft flash on the body, closed rings that rise along it and motes that go up around it.
    private void Blessed(Camera camera, Vector3 foot, float t, float width, float height, int seed)
    {
        if (t < 0f) return; float wide = Mathf.Sin(Mathf.PI * Mathf.Pow(Mathf.Clamp01((t + .05f) / 1.05f), .40f)), light = Off(.34f, 1.0f, t), open = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / .30f), 3f); var front = -camera.transform.forward;
        tone.Pillar(camera, foot - front * .02f, width * 1.25f * wide, height, tone.Paint.Holy, .40f * light); tone.Pillar(camera, foot, width * .62f * wide, height, tone.Paint.Body, .36f * light);
        tone.Pillar(camera, foot + Vector3.up * .30f + front * .02f, width * .24f * wide, height, tone.Paint.Edge, .90f * light);                 // the core begins above the body, so nobody's face is lost in it
        tone.Ring(PNStarchanterTone.Layer.Floor, foot + Vector3.up * .045f, width * Mathf.Lerp(.20f, .58f, open), PNStarchanterTone.Soft, 0f, tone.Paint.Edge, light);
        for (int i = 0; i < 3; i++) { float q = (t - .05f - .13f * i) / .60f; if (q <= 0f || q >= 1f) continue; float bright = Mathf.Sin(q * Mathf.PI); var ring = foot + Vector3.up * (.06f + .72f * q); float size = width * (.34f - .10f * q); tone.Ring(PNStarchanterTone.Layer.Floor, ring, size, PNStarchanterTone.Soft, 0f, tone.Paint.Edge, bright); tone.Ring(PNStarchanterTone.Layer.Light, ring, size, PNStarchanterTone.Soft, 0f, tone.Paint.Edge, bright * .35f); }
        tone.Quad(PNStarchanterTone.Layer.Light, foot + Vector3.up * .26f + front * .06f, camera.transform.right, camera.transform.up, width * 1.5f, width * 1.5f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(tone.Paint.Edge, .50f * Mathf.Exp(-t * 10f)));
        for (int i = 0; i < 20; i++) { float a = i * 2.39996f + seed; tone.Grain(camera, foot + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (width * (.18f + .34f * PNStarchanterTone.Hash(i + seed * 17))) + Vector3.up * (.05f + .30f * PNStarchanterTone.Hash(i + seed * 29)), Vector3.up, i + 300 + seed * 24, t - .025f * i, .90f, .40f, 1.25f, 1.15f); }
    }
    public void Dispose() { if (disposed) return; disposed = true; tone?.Dispose(); tone = null; if (ReferenceEquals(root, null)) return; root.SetActive(false); if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); }
}
#endif
