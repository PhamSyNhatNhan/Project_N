#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

// What a hammer blow looks like on the floor: the ordinary landing, a Sidus hammer that breaks the floor, and the last one that bursts it open.
public enum PNStarforgerBlow { Landing, Crack, Shatter }

// The layers of the Sidus hammers, into a mesh the caller has begun. Everything is placed by the seconds since the blow; no state, no clock.
public static class PNStarforgerBlowFx
{
    public static readonly Color Gold = new Color(2.3f, 1.35f, .38f), White = new Color(3.6f, 3.1f, 2.1f), Violet = new Color(1.05f, .24f, 1.8f);
    public static float Hash(int i) => Mathf.Repeat(Mathf.Sin(i * 12.9898f + 4.1f) * 43758.5453f, 1f);
    private static Color Fade(Color c, float a) { c.a = Mathf.Clamp01(a); return c; }

    // The flash where the hammer's face meets something: a very short white-gold light, a closed ring around `way` and grains thrown along it. Without a way (the floor) the grains go up and out and there is no ring.
    // No drawn streaks and no long rays (the user: "bỏ mấy cái sợi trắng trắng đi"): what flies off is star dust and embers, the same as the comet tail loses.
    public const float FlashSeconds = .28f, GrainSeconds = .5f;
    public static void Flash(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 at, Vector3 way, float t, float size, float strength)
    {
        if (t < 0f || t >= GrainSeconds) return;
        var right = camera.transform.right; var up = camera.transform.up; var look = camera.transform.forward; var front = -look * .006f; bool thrown = way != Vector3.zero;
        if (t < FlashSeconds)
        {
            mesh.Quad(true, at + front * 3, right, up, .74f * size, .58f * size, Fade(White * 1.2f, Mathf.Exp(-Mathf.Max(0f, t - .02f) * 36f) * strength), 2);
            if (thrown) Ring(mesh, camera, at, way, t, size);
        }
        int grains = thrown ? 24 : 14;
        for (int i = 0; i < grains; i++)
        {
            Vector3 d;
            if (thrown) { var x = way.normalized; var y = Vector3.Cross(look, x).normalized; float open = (Hash(i + 20) - .5f) * 1.9f; d = (x * Mathf.Cos(open) + y * Mathf.Sin(open)).normalized; }
            else { float a = i * 2.39996f; d = (new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) + Vector3.up * (.35f + .9f * Hash(i + 20))).normalized; }
            Grain(mesh, camera, at + front * 2, d, i, t, GrainSeconds, .85f * size, size, thrown ? .7f : 1.6f, strength);
        }
    }

    // One thing thrown off by a blow, alive for its own part of `seconds`: a twinkling grain of star dust (gold) or an ember of the violet fire. It shoots out, is held by the air, drifts and sinks. `reach` metres at most.
    public static void Grain(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 at, Vector3 way, int i, float t, float seconds, float reach, float size, float sink, float strength)
    {
        float own = Hash(i + 211), life = seconds * (.55f + .45f * Hash(i + 223)); if (t >= life) return; float q = t / life, left = 1f - q * q; var right = camera.transform.right; var up = camera.transform.up;
        var spot = at + way * (reach * (.22f + .78f * Hash(i + 229)) * (1f - Mathf.Exp(-t * (6f + 5f * own)))) + Vector3.down * (t * t * sink) + right * (Mathf.Sin(t * 8f + i * 2.4f) * .03f * q * size);
        if (i % 5 < 3) { float s = (.11f + .10f * own) * (.55f + .45f * left) * size; mesh.Quad(true, spot, right, up, s, s, Fade(new Color(2.9f, 1.45f, .22f), left * strength * (.70f + .30f * Mathf.Sin(t * 40f + i * 1.9f))), 3); return; }
        float glow = (.085f + .085f * own) * (.45f + .55f * left) * size; mesh.Quad(true, spot, right, up, glow, glow, Fade(Violet * 1.5f, left * strength), 2);
    }

    // A closed ring that opens around `way`, for FlashSeconds.
    public static void Ring(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 at, Vector3 way, float t, float size)
    {
        if (t < 0f || t >= FlashSeconds) return; var look = camera.transform.forward; var front = -look * .006f; float q = t / FlashSeconds, grow = 1f - Mathf.Exp(-t * 20f);
        var x = way.normalized; var y = Vector3.Cross(look, x).normalized; if (y.sqrMagnitude < .001f) y = camera.transform.up;
        float radius = (.10f + .30f * grow) * size, fade = Mathf.Pow(1f - q, 1.4f); var centre = at + x * (.05f + .12f * grow) * size; const int Parts = 20;
        Vector3 On(float a) => centre + y * (Mathf.Sin(a) * radius) + x * (Mathf.Cos(a) * radius * .36f);
        for (int i = 0; i < Parts; i++)
        {
            float a0 = i * Mathf.PI * 2f / Parts, a1 = (i + 1) * Mathf.PI * 2f / Parts; Vector3 p0 = On(a0), p1 = On(a1), n0 = (p0 - centre).normalized, n1 = (p1 - centre).normalized;
            float near = .62f + .38f * Mathf.Cos((a0 + a1) * .5f + .6f);                     // the side toward the viewer is brighter: a ring around the blow, not a disc on the picture
            mesh.Strip(true, p0 + front * 4, p1 + front * 4, n0, n1, .10f * (1f - .5f * q) * size, Fade(Violet * .9f, fade * near), 5, .5f, .5f);      // one soft band, no threads
        }
    }

    // A struck star that met something blows up in the fire of its own tail: a flash, tongues of that fire thrown out all around a soft gold heart, a closed ring, and star dust and embers that outlive it.
    public const float FireSeconds = .42f;
    public static void BurstStar(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 at, Vector3 way, float t, float seconds, float size)
    {
        if (t < 0f || t >= seconds) return;
        var right = camera.transform.right; var up = camera.transform.up; var look = camera.transform.forward; var front = -look * .05f; float q = Mathf.Clamp01(t / FireSeconds), grow = 1f - Mathf.Exp(-t * 15f), open = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.10f, .95f, q)), fade = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.28f, .80f, q));
        var x = Vector3.ProjectOnPlane(way, look).normalized; if (x.sqrMagnitude < .001f) x = right; var y = Vector3.Cross(look, x).normalized; at += front;
        mesh.Quad(true, at - look * .02f, right, up, .62f * size, .54f * size, Fade(White, Mathf.Exp(-Mathf.Max(0f, t - .015f) * 34f)), 2);
        const int Tongues = 8;
        for (int i = 0; i < Tongues; i++)
        {
            float a = i * Mathf.PI * 2f / Tongues + (Hash(i + 141) - .5f) * .6f, own = .55f + .45f * Hash(i + 151), far = (.12f + .36f * own) * size; var dir = x * Mathf.Cos(a) + y * Mathf.Sin(a);
            Tongue(mesh, camera, at, dir, far * .78f * open, far * (.30f + .70f * grow), (.30f + .10f * Hash(i + 161)) * size * (1f - .60f * open), (Hash(i + 171) - .5f) * .20f * size * grow, fade);
        }
        Ring(mesh, camera, at, way, t, size * 1.05f);
        // the gold heart: one soft fire that swells and cools, no petals
        float heart = (.30f + .34f * grow) * size, glow = Mathf.Exp(-t * 9f) * (1f - q);
        mesh.Quad(true, at - look * .012f, right, up, heart * 1.5f, heart * 1.35f, new Color(1.25f, .52f, .07f, glow), 2);
        mesh.Quad(true, at - look * .014f, right, up, heart * .85f, heart * .75f, new Color(2.1f, 1.45f, .5f, glow * glow), 2);
        const int Grains = 30;
        for (int i = 0; i < Grains; i++) { float a = i * 2.39996f + Hash(i + 181) * .5f; Grain(mesh, camera, at - look * .02f, x * Mathf.Cos(a) + y * Mathf.Sin(a), i + 40, t, seconds, .62f * size, size, .55f, 1f); }
    }
    // One tongue of the tail's fire, pointed at both ends, from `near` to `far` metres out: a dark violet body with a torn lit edge.
    private static void Tongue(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 at, Vector3 dir, float near, float far, float width, float bend, float fade)
    {
        var look = camera.transform.forward; var side = Vector3.Cross(look, dir).normalized; var front = -look * .004f; const int Parts = 3;
        Vector3 On(float s) => at + dir * Mathf.Lerp(near, far, s) + side * (bend * s * s);
        Vector3 Across(float s) => Vector3.Cross(look, On(s + .02f) - On(s - .02f)).normalized;
        for (int i = 0; i < Parts; i++)
        {
            float s0 = i / (float)Parts, s1 = (i + 1f) / Parts, u0 = .10f + .90f * s0, u1 = .10f + .90f * s1; Vector3 a = On(s0), b = On(s1), na = Across(s0), nb = Across(s1);
            mesh.Strip(false, a, b, na, nb, width * 1.35f, new Color(.115f, .020f, .23f, .95f * fade), 10, u0, u1);
            mesh.Strip(true, a + front, b + front, na, nb, width * 1.30f, new Color(.62f, .13f, 1.1f, .9f * fade), 11, u0, u1);
        }
    }

    // A splinter of the floor: a crooked, pointed chip of dark stone with one side in the light, its edge hot for a moment. (The shape's own soft edge lies at three quarters of a strip's width.)
    private static void Rock(PNStarreaperEnergyMesh mesh, Vector3 at, Vector3 x, Vector3 y, Vector3 front, float s, int seed, float hot)
    {
        float belly = (Hash(seed + 71) - .62f) * .5f, thick = (.44f + .34f * Hash(seed + 83)) * 1.33f, bow = (Hash(seed + 91) - .5f) * .34f; Vector3 tail = at - x * s * .52f - y * s * bow * .5f, mid = at + x * s * belly + y * s * bow * .5f, tip = at + x * s * (.62f + .30f * Hash(seed + 101)) - y * s * bow;
        Vector3 blunt = y * .34f + x * .10f, wide = y + x * (Hash(seed + 111) - .5f) * .5f, sharp = y * .05f; Color stone = new Color(.030f, .018f, .046f, 1f), lit = new Color(.30f, .23f, .37f, 1f);
        mesh.Strip(false, tail + front * 3, mid + front * 3, blunt, wide, s * thick, stone, 18, .46f, .54f); mesh.Strip(false, mid + front * 3, tip + front * 3, wide, sharp, s * thick, stone, 18, .46f, .54f);
        // the upper half catches the light
        var rise = wide * (s * thick * .17f); mesh.Strip(false, tail + blunt * (s * thick * .15f) + front * 4, mid + rise + front * 4, blunt * .4f, wide * .48f, s * thick, lit, 18, .46f, .54f); mesh.Strip(false, mid + rise + front * 4, tip + front * 4, wide * .48f, sharp * .5f, s * thick, lit, 18, .46f, .54f);
        if (hot > .04f) mesh.Strip(true, tail + front * 5, tip + front * 5, blunt, wide * .3f, s * thick * 1.15f, Fade(new Color(1.7f, .55f, .10f), .65f * hot * hot), 18, .46f, .54f);
    }

    // Dust kicked back from where the body pushes off toward `way`, `t` seconds ago.
    public static void Kick(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 from, Vector3 way, float t)
    {
        float q = t / .5f; if (t < 0f || q >= 1f) return; float fade = 1f - Mathf.SmoothStep(0, 1, q), grow = 1f - Mathf.Exp(-t * 14f); var right = camera.transform.right; var up = camera.transform.up; var front = -camera.transform.forward * .004f;
        for (int i = 0; i < 6; i++)
        {
            var back = Quaternion.AngleAxis((Hash(i + 4) - .5f) * 90f, Vector3.up) * -way; var at = from + back * (.05f + grow * (.10f + .28f * Hash(i + 9))) + Vector3.up * (.05f + .10f * Hash(i + 2) * grow + t * .10f);
            float s = .17f + .20f * grow * (.6f + .6f * Hash(i + 6)), theta = i * 1.9f; var sx = right * Mathf.Cos(theta) + up * Mathf.Sin(theta); var sy = up * Mathf.Cos(theta) - right * Mathf.Sin(theta);
            mesh.Quad(false, at, sx, sy, s, s * .75f, new Color(.12f, .07f, .14f, fade * .55f), 23, frame: Mathf.Min(11f, q * 10f + i % 3));
        }
        for (int i = 0; i < 7; i++)
        {
            var back = Quaternion.AngleAxis((Hash(i + 21) - .5f) * 70f, Vector3.up) * -way; float go = (.12f + .42f * Hash(i + 13)) * (1f - Mathf.Exp(-t * 11f)), h = Mathf.Max(0f, (.5f + .7f * Hash(i + 15)) * t - 3.2f * t * t); var at = from + back * go + Vector3.up * (.03f + h);
            float s = (.06f + .05f * Hash(i + 17)) * fade; mesh.Quad(true, at + front, right, up, s, s, Fade(Gold, fade), 3);
        }
    }
    // The floor under a Sidus hammer. `last`: more and larger splinters are thrown up, and light bursts out along the cracks (PNStarforgerCracks draws the cracks themselves and outlives this).
    public static void Floor(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 centre, float radius, float t, bool last)
    {
        float q = t / .65f; if (q >= 1f) return; float fade = 1f - Mathf.SmoothStep(0, 1, q), grow = 1f - Mathf.Exp(-t * 22f); var right = camera.transform.right; var up = camera.transform.up; var look = camera.transform.forward; var front = -look * .004f; var ground = centre + Vector3.up * .025f;
        mesh.Quad(false, ground, Vector3.right, Vector3.forward, radius * 1.5f, radius * 1.5f, new Color(.03f, .01f, .045f, fade * (last ? .85f : .6f)), 17);
        Flash(mesh, camera, centre + Vector3.up * .09f, Vector3.zero, t, last ? 1.15f : .85f, last ? 1f : .85f);
        // the wave that shows how far the blow reaches
        float shock = Mathf.Clamp01(t / .16f), size = radius * 2f * shock / .82f; mesh.Quad(true, ground + Vector3.up * .008f, Vector3.right, Vector3.forward, size, size, Fade(last ? new Color(3.0f, 1.8f, .5f) : new Color(2.7f, 1.1f, .3f), (1f - shock) * 1.4f), 16);
        if (last && t < .28f)
        {
            float a = t / .28f, w = .35f + grow * 1.55f, h = .22f + grow * .80f; var at = centre + Vector3.up * (h * .34f);
            mesh.Quad(false, at, right, up, w, h, new Color(.03f, .006f, .055f, (1f - a) * .85f), 22, frame: a * 3f);
            mesh.Quad(true, at + front * 2, right, up, w * 1.05f, h * 1.04f, Fade(Color.Lerp(Gold, Violet, Mathf.Clamp01(a * 2f)), (1f - a) * 1.1f), 21, frame: a * 3f);
        }
        // dust rolls out low
        int puffs = last ? 9 : 6;
        for (int i = 0; i < puffs; i++)
        {
            float a = i * 2.39996f + .4f; var radial = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)); float s = (last ? .46f : .34f) + grow * (.20f + .18f * Hash(i + 7)); var at = centre + radial * (radius * (.12f + grow * (.34f + .34f * Hash(i + 3)))) + Vector3.up * (.05f + t * .22f);
            float theta = i * 1.7f; var sx = right * Mathf.Cos(theta) + up * Mathf.Sin(theta); var sy = up * Mathf.Cos(theta) - right * Mathf.Sin(theta);
            mesh.Quad(false, at, sx, sy, s, s * .75f, new Color(.10f, .05f, .12f, fade * .62f), 23, frame: Mathf.Min(11f, q * 10f + i % 3));
        }
        // broken floor: splinters that hop, or are thrown up; they turn, fall back and sink away
        int rocks = last ? 19 : 11;
        for (int i = 0; i < rocks; i++)
        {
            float a = i * 2.39996f + 1.1f, start = Hash(i + 11) * .05f, age = t - start; if (age <= 0f) continue; var radial = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            float throwUp = last ? 1.7f + 1.5f * Hash(i + 5) : 1.2f + .8f * Hash(i + 5), height = throwUp * age - 5.4f * age * age; if (height < -.05f) continue;
            float s = (last ? .075f + .15f * Hash(i + 17) * Hash(i + 17) : .06f + .07f * Hash(i + 17)) * Mathf.Clamp01(age * 30f) * Mathf.Clamp01((height + .05f) * 14f), spread = radius * (.14f + (last ? .62f : .48f) * Hash(i + 2)) * (.55f + .45f * (1f - Mathf.Exp(-age * 7f)));
            float turn = a * 3f + age * (Hash(i + 8) - .5f) * 16f; var sx = right * Mathf.Cos(turn) + up * Mathf.Sin(turn); var sy = up * Mathf.Cos(turn) - right * Mathf.Sin(turn); var at = centre + radial * spread + Vector3.up * (.04f + Mathf.Max(0f, height)); float hot = Mathf.Exp(-age * 5f);
            Rock(mesh, at, sx, sy, front, s, i, hot);
        }
    }
}

// The floor that hammers break open at one spot: jagged cracks from the point of the blow, longer with every hammer that falls there and never past its reach. They glow gold and cool to violet embers. The last
// hammer of the run bursts them into tall light; a spot it steps away from gets low tongues of light, and then the light runs back into the middle. Placed by the seconds since the landing.
public sealed class PNStarforgerCracks : IDisposable
{
    private const int Rays = 9, Parts = 6; private const float Shoot = .10f, Rest = .22f, Vanish = .72f;
    private readonly GameObject root; private readonly PNStarreaperEnergyMesh lines, burst; private readonly Vector3 centre; private readonly float[] beats, radii; private readonly float full; private readonly bool bursts; private float since = -1f; private bool disposed;
    // `lastBursts`: false when the last hammer of the run falls somewhere else (it steps away first): these cracks then only cool down.
    public PNStarforgerCracks(Scene scene, Vector3 at, float[] hammerBeats, float[] hammerRadii, bool lastBursts = true)
    {
        centre = at; bursts = lastBursts; beats = hammerBeats; radii = hammerRadii; foreach (float r in radii) full = Mathf.Max(full, r);
        root = new GameObject("Starforger ground cracks"); root.transform.position = at; SceneManager.MoveGameObjectToScene(root, scene);
        try { lines = new PNStarreaperEnergyMesh(root.transform, "Starforger cracks"); burst = new PNStarreaperEnergyMesh(root.transform, "Starforger crack light"); } catch { Dispose(); throw; }
        PNViewCamera.Updated += OnView;
    }
    public void Advance(float sinceLanding) { since = sinceLanding; }
    public void Hide(bool hidden) { if (!disposed) root.SetActive(!hidden); }
    // How far the cracks reach now.
    public float Reach { get { float reach = 0f; for (int i = 0; i < beats.Length; i++) if (since >= beats[i]) reach = Mathf.Lerp(reach, Mathf.Max(reach, radii[i]), 1f - Mathf.Pow(1f - Mathf.Clamp01((since - beats[i]) / Shoot), 3f)); return reach; } }
    private void OnView() { Render(PNViewCamera.Current); }

    private Vector3 On(int ray, float metres)
    {
        float a = ray * (Mathf.PI * 2f / Rays) + (PNStarforgerBlowFx.Hash(ray + 3) - .5f) * .5f, u = metres / full; int corner = (int)(u * Parts); float part = u * Parts - corner;
        // A corner is about as far to the side near the middle as at the end.
        float Bend(int k) => k <= 0 ? 0f : (PNStarforgerBlowFx.Hash(ray * 7 + k) - .5f) * .24f / (full * k / Parts);
        a += Mathf.Lerp(Bend(corner), Bend(corner + 1), part);
        return centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * metres + Vector3.up * .018f;
    }
    public void Render(Camera camera)
    {
        if (disposed || camera == null || !root.activeInHierarchy) return; lines.Begin(Mathf.Max(0f, since)); burst.Begin(Mathf.Max(0f, since));
        float reach = Reach; int last = beats.Length - 1; float fade = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(beats[last] + Rest, beats[last] + Vanish, since));
        if (reach > .01f && fade > 0f)
        {
            float struck = 0f, next = -1f; for (int i = 0; i <= last; i++) { if (since >= beats[i]) struck = beats[i]; else if (next < 0f) next = beats[i]; }
            float heat = Mathf.Exp(-(since - struck) * 5.5f); if (next > 0f) heat = Mathf.Max(heat, .75f * Mathf.Pow(Mathf.InverseLerp(next - .22f, next, since), 2f));      // they light up again just before the next hammer
            var core = Color.Lerp(new Color(1.25f, .46f, .16f), new Color(3.9f, 2.9f, 1.3f), heat); core.a = fade * (.6f + .4f * heat); var glow = Color.Lerp(new Color(.62f, .16f, 1.05f), new Color(2.1f, 1.05f, .3f), heat); glow.a = fade * (.20f + .42f * heat);
            for (int ray = 0; ray < Rays; ray++)
            {
                float length = reach * (.74f + .22f * PNStarforgerBlowFx.Hash(ray + 31)) * (bursts ? 1f : 1f - .8f * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(beats[last] + .16f, beats[last] + Vanish, since))), step = full / Parts; Line(ray, 0f, length, .13f + .07f * PNStarforgerBlowFx.Hash(ray + 12), fade, core, step);
                Vector3 a = On(ray, length * .06f), b = On(ray, length * .92f), d = b - a; lines.Quad(true, (a + b) * .5f, d.normalized, Vector3.Cross(Vector3.up, d).normalized, d.magnitude, .34f, glow, 9);
                // one branch
                float at = length * (.38f + .22f * PNStarforgerBlowFx.Hash(ray + 50)); Vector3 root0 = On(ray, at), way = (On(ray, at + .05f) - root0).normalized; way = Quaternion.AngleAxis(ray % 2 == 0 ? 42f : -42f, Vector3.up) * way; float twig = length * .27f; var bent = Quaternion.AngleAxis(ray % 2 == 0 ? -24f : 24f, Vector3.up) * way;
                Vector3 mid = root0 + way * twig * .5f, end = mid + bent * twig * .5f, n0 = Vector3.Cross(Vector3.up, way).normalized, n1 = Vector3.Cross(Vector3.up, way + bent).normalized, n2 = Vector3.Cross(Vector3.up, bent).normalized;
                Piece(root0, mid, n0, n1, .09f, .55f, .78f, fade, core); Piece(mid, end, n1, n2, .09f, .78f, 1f, fade, core);
            }
        }
        // light breaks out along the cracks, from the middle outward: tall under the last hammer of the run
        float open = since - beats[last];
        if (open >= 0f && open < .42f)
        {
            var up = camera.transform.up; var front = -camera.transform.forward * .01f;
            int Tongues = bursts ? 5 : 3; float power = bursts ? 1f : .45f;
            for (int ray = 0; ray < Rays; ray++) for (int k = 0; k < Tongues; k++)
            {
                float out01 = .30f + .68f * (k + .5f * PNStarforgerBlowFx.Hash(ray * 5 + k)) / Tongues, metres = radii[last] * out01 * .95f, chance = PNStarforgerBlowFx.Hash(ray * 11 + k * 3), t = open - .10f * out01 - .03f * chance; const float Seconds = .26f; if (t <= 0f || t >= Seconds) continue;
                float q = t / Seconds, rise = 1f - Mathf.Exp(-t * 24f), left = 1f - q, tall = power * (.24f + .52f * chance * chance) * rise * (1.25f - .5f * out01), wide = (.10f + .05f * PNStarforgerBlowFx.Hash(ray + k * 5)) * (1f - .5f * q);
                var foot = On(ray, metres); var lean = (up + (foot - centre).normalized * .22f).normalized; var side = Vector3.Cross(camera.transform.forward, lean).normalized;
                burst.Quad(true, foot + lean * tall * .40f + front, lean, side, tall * 1.25f, wide * 1.9f, new Color(.62f, .15f, 1.0f, .6f * left), 9);
                burst.Quad(true, foot + lean * tall * .36f + front * 2, lean, side, tall * 1.1f, wide * 1.15f, new Color(3.0f, 1.45f, .16f, left), 0);
            }
            if (open < .16f) burst.Quad(true, centre + Vector3.up * .02f, Vector3.right, Vector3.forward, radii[last] * 1.3f, radii[last] * 1.3f, new Color(2.2f, 1.1f, .3f, .4f * (1f - open / .16f)), 2);
        }
        if (bursts && open >= 0f && open < Vanish) Breach(camera, open);
        lines.End(); burst.End();
    }
    // The last hammer breaks through: the floor glows from below for a moment, and a ring of dust rolls out low to the edge of the blow.
    private void Breach(Camera camera, float open)
    {
        float radius = radii[beats.Length - 1], left = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.40f, Vanish, open)), hot = Mathf.Exp(-open * 4.2f); var ground = centre + Vector3.up * .020f; var up = camera.transform.up; var look = camera.transform.forward;
        burst.Quad(false, ground, Vector3.right, Vector3.forward, radius * .98f, radius * .98f, new Color(.03f, .008f, .045f, .92f * left), 17);
        burst.Quad(true, ground + Vector3.up * .004f, Vector3.right, Vector3.forward, radius * .92f, radius * .92f, new Color(2.0f, .85f, .20f, .75f * hot * left), 2);
        const int Puffs = 20; const float Seconds = .66f; if (open >= Seconds) return;
        float q = open / Seconds, roll = 1f - Mathf.Exp(-open * 9f), thin = 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.35f, 1f, q));
        for (int i = 0; i < Puffs; i++)
        {
            float a = (i + .7f * PNStarforgerBlowFx.Hash(i + 61)) * Mathf.PI * 2f / Puffs, own = PNStarforgerBlowFx.Hash(i + 71); var radial = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            float cell = (.62f + .34f * own) * (.45f + .55f * roll), far = radius * (.20f + (.52f + .16f * PNStarforgerBlowFx.Hash(i + 81)) * roll); var at = centre + radial * far + Vector3.up * (.05f + .04f * roll + .12f * open);
            float sway = (PNStarforgerBlowFx.Hash(i + 91) - .5f) * 1.1f; var lean = (up * 1.1f + (radial - look * Vector3.Dot(radial, look)) + camera.transform.right * sway).normalized; var side = Vector3.Cross(look, lean).normalized; float frame = Mathf.Lerp(1.4f, 9f, Mathf.Clamp01(q * (.85f + .3f * own)));
            burst.Quad(false, at, side, lean, cell * (i % 2 == 0 ? 1.35f : -1.35f), cell * .72f, new Color(.22f, .165f, .29f, .46f * thin), 23, frame: frame);
            if (hot > .1f) burst.Quad(true, at - look * .01f, side, lean, cell * (i % 2 == 0 ? 1.2f : -1.2f), cell * .62f, new Color(.80f, .28f, .08f, .30f * hot * hot * thin), 23, frame: frame);
        }
    }
    // One crack from the middle to `length`, thin toward its end: a dark groove with light in it.
    private void Line(int ray, float from, float length, float width, float fade, Color core, float step)
    {
        for (float m = from; m < length - .01f; m += step)
        {
            float n = Mathf.Min(length, m + step); Vector3 a = On(ray, m), b = On(ray, n), na = Across(ray, m), nb = Across(ray, n);
            Piece(a, b, na, nb, width, .42f + .58f * (m / length), .42f + .58f * (n / length), fade, core);
        }
    }
    private Vector3 Across(int ray, float metres) => Vector3.Cross(Vector3.up, On(ray, metres + .04f) - On(ray, Mathf.Max(0f, metres - .04f))).normalized;
    private void Piece(Vector3 a, Vector3 b, Vector3 na, Vector3 nb, float width, float u0, float u1, float fade, Color core)
    {
        lines.Strip(false, a, b, na, nb, width * 1.35f, new Color(.022f, .008f, .034f, fade), 10, u0, u1);
        lines.Strip(true, a + Vector3.up * .003f, b + Vector3.up * .003f, na, nb, width * 1.35f, core, 1, u0, u1);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; PNViewCamera.Updated -= OnView; lines?.Dispose(); burst?.Dispose();
        if (root != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); }
    }
}

// The hot hammer head and the short streak behind a fast swing. The presentation gives the places of the head over the last moments, after the camera has its pose of the frame; nothing is drawn while the hammer hangs still.
public sealed class PNStarforgerSwingFx : IDisposable
{
    private readonly PNStarreaperEnergyMesh mesh; private bool shown, disposed;
    public PNStarforgerSwingFx(Transform parent) { mesh = new PNStarreaperEnergyMesh(parent, "Starforger swing"); }
    // `width`: how broad the streak is, 1 for a swing; the wheel of the last hammer draws a broader and longer one.
    public void Draw(Camera camera, Vector3[] heads, float size, float age, Color hot, float heat, float width = 1f)
    {
        if (disposed || camera == null) return; int n = heads.Length; float length = 0f; for (int i = 1; i < n; i++) length += (heads[i] - heads[i - 1]).magnitude; float speed = Mathf.Clamp01((length / size - .10f) / .28f);
        if (heat < .02f && speed <= 0f) { Clear(); return; }
        shown = true; mesh.Begin(age); var look = camera.transform.forward; var front = -look * .05f; var head = heads[0];
        if (heat > .02f)
        {
            mesh.Quad(true, head + front, camera.transform.right, camera.transform.up, .56f * size, .46f * size, new Color(hot.r, hot.g, hot.b, .55f * heat), 2);
            for (int i = 0; i < 6; i++) { float u = Mathf.Repeat(age * 2.3f + i * .618034f, 1f), a = i * 2.39996f; var spot = head + (camera.transform.right * Mathf.Cos(a) + camera.transform.up * Mathf.Sin(a)) * .10f * size + Vector3.up * (u * .20f * size); mesh.Quad(true, spot + front, camera.transform.right, camera.transform.up, .04f * size, .04f * size, new Color(hot.r, hot.g, hot.b, Mathf.Sin(u * Mathf.PI) * heat), 3); }
        }
        if (speed > 0f)
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 a = heads[i], b = heads[i + 1]; if ((b - a).sqrMagnitude < 1e-7f) continue; Vector3 na = Across(i), nb = Across(i + 1); float u0 = .5f + .5f * i / (n - 1f), u1 = .5f + .5f * (i + 1) / (n - 1f);
                mesh.Strip(false, a, b, na, nb, .20f * width * size, new Color(.05f, .015f, .08f, .7f * speed), 10, u0, u1);
                mesh.Strip(true, a + front * .1f, b + front * .1f, na, nb, .21f * width * size, new Color(.95f, .26f, 1.5f, .6f * speed), 11, u0, u1);
                mesh.Strip(true, a + front * .2f, b + front * .2f, na, nb, .15f * size, new Color(hot.r, hot.g, hot.b, (width > 1f ? .55f : .8f) * speed), 5, u0, u1);
            }
        mesh.End();
        Vector3 Across(int i) { var d = heads[Mathf.Min(n - 1, i + 1)] - heads[Mathf.Max(0, i - 1)]; return Vector3.Cross(look, d).normalized; }
    }
    public void Clear() { if (disposed || !shown) return; shown = false; mesh.Clear(); }
    public void Dispose() { if (disposed) return; disposed = true; mesh.Dispose(); }
}

// The tail of a struck star: one connected band, wide at the star and pointed at its end, gold in the middle with a torn violet edge, and star dust that falls out of it. `after`: seconds since the star met something
// (0 while it flies); the tail then runs into the place of the hit and fades instead of vanishing with the star.
public static class PNStarforgerComet
{
    public const float Length = 1.1f; private const int Parts = 11;
    public static void Draw(PNStarreaperEnergyMesh mesh, Camera camera, Vector3 head, Vector3 heading, float travelled, float age, float scale, float after, float fadeSeconds)
    {
        var x = heading.normalized; var look = camera.transform.forward; var y = Vector3.Cross(look, x).normalized; if (y.sqrMagnitude < .001f) y = camera.transform.up; var front = -look * .004f;
        float gone = after > 0f ? Mathf.Clamp01(after / fadeSeconds) : 0f, alpha = 1f - gone * gone, length = Mathf.Min(travelled, Length * scale) * (1f - .75f * gone), thin = 1f - .55f * gone; if (length < .01f || alpha <= 0f) return;
        Vector3 On(float s) => head - x * (s * length) + y * (Mathf.Sin(age * 11f + after * 11f - s * 6.5f) * .035f * s * scale);
        Vector3 Across(float s) => Vector3.Cross(look, On(Mathf.Max(0f, s - .02f)) - On(Mathf.Min(1f, s + .02f))).normalized;
        for (int i = 0; i < Parts; i++)
        {
            float s0 = i / (float)Parts, s1 = (i + 1f) / Parts, u0 = .5f + .5f * s0, u1 = .5f + .5f * s1; Vector3 a = On(s0), b = On(s1), na = Across(s0), nb = Across(s1);
            mesh.Strip(false, a, b, na, nb, .58f * scale * thin, new Color(.115f, .020f, .23f, .95f * alpha), 10, u0, u1);
            mesh.Strip(true, a + front, b + front, na, nb, .56f * scale * thin, new Color(.55f, .11f, 1.0f, .8f * alpha), 11, u0, u1);
            mesh.Strip(true, a + front * 2, b + front * 2, na, nb, .30f * scale * thin, new Color(.95f, .38f, .05f, .55f * alpha), 6, .10f + .85f * s0, .10f + .85f * s1);
            mesh.Strip(true, a + front * 3, b + front * 3, na, nb, .29f * scale * thin, new Color(1.45f, .74f, .06f, alpha), 5, u0, u1);
            if (s1 < .55f) mesh.Strip(true, a + front * 4, b + front * 4, na, nb, .11f * scale * thin, new Color(1.0f, .85f, .45f, .8f * alpha), 5, .5f + .5f * s0 / .55f, .5f + .5f * s1 / .55f);
        }
        // dust: a grain is lost every few centimetres and stays where it fell out, sinking
        const float Every = .085f, Life = .5f; float speed = age > .001f ? travelled / age : 0f; if (speed <= 0f) return;
        for (int n = (int)(travelled / Every), k = 0; n > 0 && k < 20; n--, k++)
        {
            float lost = (travelled - n * Every) / speed + after; if (lost > Life) break; float left = 1f - lost / Life; var spot = head - x * (travelled - n * Every) + y * ((PNStarforgerBlowFx.Hash(n) - .5f) * (.16f + lost * .5f) * scale) + Vector3.down * (lost * lost * .8f);
            float s = (.045f + .05f * PNStarforgerBlowFx.Hash(n + 9)) * left * scale; mesh.Quad(true, spot + front * 5, camera.transform.right, camera.transform.up, s, s, new Color(2.4f, 1.6f, .6f, Mathf.Clamp01(lost * 20f) * left * alpha), 3);
        }
    }
}
#endif
