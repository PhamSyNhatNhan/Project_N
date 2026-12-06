#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: DRAFT (Docs/EnemyEntranceExitPlan.md P4/P5, not wired into the game yet): the look of the theme Star entrance (project_n:entrance.falling_star) and exit
//     (project_n:exit.star_dust), drawn from the phase and its elapsed time only, so any age can be drawn (a late joiner, a slow frame). One instance draws every
//     entity of a batch into two meshes (above / floor): one draw call per layer however many enemies arrive or die at once.
//     Art: the shared Herald atlas (PNHeraldArt: 4-point star, glow, line, flash, ring, rays, soft), additive, pale blue-white.
//     Entrance: a light point grows on the landing spot while a star falls along a diagonal with a tapering trail; on landing (start of Dormant) a short flash and
//     a star ripple spreads on the ground; a few sparks rise (the body itself is put together by PNVisualBody: dissolve backwards, white cooling, a short drop).
//     Exit: while the grey body breaks apart (PNVisualActor dissolve), a few small motes leave its dissolving border, rise and fade; sparse on purpose.
// VI: NHÁP hình sao rơi (entrance) và bụi sao (exit), vẽ theo pha + thời gian; một instance vẽ cả lô vào hai mesh.
public sealed class PNStarPresenceFx : IDisposable
{
    public static readonly Color Core = new Color(.95f, .96f, 1.25f), Pale = new Color(.62f, .72f, 1.45f), Ground = new Color(.55f, .6f, 1.25f);
    // Where the star starts, from the landing spot: up and off to one side (the side comes from the seed).
    public const float FallHeight = 3.1f, FallSide = 1.7f, TrailLength = 1.6f;
    public const float FlashSeconds = .28f, RippleSeconds = .6f, SparkSeconds = .7f, MoteSeconds = .95f;
    public const int TrailSegments = 7, Sparks = 4, Motes = 8;

    private readonly PNHeraldArt.Lease lease;
    private readonly PNHeraldQuads above, floor;

    public PNStarPresenceFx(Scene scene = default)
    {
        lease = PNHeraldArt.Acquire();
        above = new PNHeraldQuads("Star presence", lease.Get(PNHeraldArt.Layer.Above), 0, scene);
        floor = new PNHeraldQuads("Star presence floor", lease.Get(PNHeraldArt.Layer.Floor), 0, scene);
    }

    // In the game the batch outlives a world (PNPresenceLookSystem): keep its objects across scene loads.
    public void Persist() { if (!Application.isPlaying) return; UnityEngine.Object.DontDestroyOnLoad(above.Node); UnityEngine.Object.DontDestroyOnLoad(floor.Node); }
    public void Begin() { above.Begin(); floor.Begin(); }
    public void End() { above.End(); floor.End(); }

    // The entrance at `at` (the landing spot, on the ground). `elapsed` is the time inside `phase`.
    public void Entrance(Camera camera, Vector3 at, PNPresencePhase phase, float elapsed, PNEntranceTiming timing, int seed)
    {
        float arriving = (float)timing.Arriving, dormant = (float)timing.Dormant;
        // Time since the star landed (negative while it falls).
        float landed = phase == PNPresencePhase.Arriving ? elapsed - arriving : phase == PNPresencePhase.Dormant ? elapsed : phase == PNPresencePhase.Waking ? dormant + elapsed : float.PositiveInfinity;
        if (phase == PNPresencePhase.Arriving && arriving > 0f) Falling(camera, at, Mathf.Clamp01(elapsed / arriving), arriving, seed);
        if (landed >= 0f) Landing(camera, at, landed, dormant, seed);
    }

    private void Falling(Camera camera, Vector3 at, float u, float arriving, int seed)
    {
        var start = Start(camera, at, seed);
        // The light point on the landing spot grows while the star comes.
        float grow = u * u;
        floor.Flat(at + Vector3.up * .015f, Mathf.Lerp(.2f, 1.1f, grow), PNHeraldArt.Soft, Ground, .25f + .45f * grow);
        floor.Flat(at + Vector3.up * .02f, Mathf.Lerp(.08f, .32f, grow), 7, Core, .5f + .4f * grow);
        // The star: accelerating along the diagonal.
        float s = Mathf.Pow(u, 1.6f);
        var head = Vector3.Lerp(start, at + Vector3.up * .05f, s);
        var back = (start - at).normalized;
        float trail = Mathf.Min(TrailLength, Vector3.Distance(start, head) + .05f);
        // Tapering trail: a bright thin line inside a wide soft halo, both fading toward the tail.
        for (int i = 0; i < TrailSegments; i++)
        {
            float a = i / (float)TrailSegments, b = (i + 1) / (float)TrailSegments, k = 1f - a;
            var p0 = head + back * (trail * a); var p1 = head + back * (trail * b);
            Ribbon(camera, above, p0, p1, .26f * k + .04f, PNHeraldArt.Soft, Pale, .55f * k * k);
            Ribbon(camera, above, p0, p1, .07f * k + .015f, PNHeraldArt.Line, Core, .95f * k * k);
        }
        float twinkle = .85f + .15f * Mathf.Sin(u * arriving * 40f);
        above.Billboard(camera, head, Vector2.one * .62f * twinkle, u * 120f, PNHeraldArt.Star, Pale, 1f);
        above.Billboard(camera, head, Vector2.one * .36f, 0f, 7, Core, 1f);
        // A few sparks shed along the way, each living a moment where it was left.
        for (int k = 0; k < 4; k++)
        {
            float dropped = .18f + .17f * k + .05f * Hash(seed, 10 + k);
            float age = (u - dropped) * arriving; if (age < 0f || age > .35f) continue;
            var p = Vector3.Lerp(start, at, Mathf.Pow(dropped, 1.6f)) + (Vector3)(Jitter(seed, 20 + k) * .12f) + Vector3.down * age * .3f;
            above.Billboard(camera, p, Vector2.one * .16f * (1f - age / .35f), 45f, PNHeraldArt.Star, Core, .8f * (1f - age / .35f));
        }
    }

    private void Landing(Camera camera, Vector3 at, float t, float dormant, int seed)
    {
        // Flash on impact.
        if (t < FlashSeconds)
        {
            float x = t / FlashSeconds, fade = (1f - x) * (1f - x);
            above.Billboard(camera, at + Vector3.up * .25f, Vector2.one * Mathf.Lerp(.9f, 1.5f, Mathf.Sqrt(x)), 0f, PNHeraldArt.Flash, Core, fade);
            above.Billboard(camera, at + Vector3.up * .2f, Vector2.one * Mathf.Lerp(.7f, 1.1f, x), 0f, PNHeraldArt.Glow, Pale, .8f * fade);
        }
        // The star ripple on the ground: a thin ring then a ray ring just behind it.
        if (t < RippleSeconds)
        {
            float x = t / RippleSeconds, e = 1f - (1f - x) * (1f - x);
            floor.Flat(at + Vector3.up * .02f, 2f * (.2f + .85f * e), PNHeraldArt.Ring, Core, .85f * Mathf.Pow(1f - x, 1.3f));
        }
        float late = t - .07f;
        if (late >= 0f && late < RippleSeconds)
        {
            float x = late / RippleSeconds, e = 1f - (1f - x) * (1f - x);
            floor.Flat(at + Vector3.up * .025f, 2f * (.15f + .7f * e), PNHeraldArt.Rays, Pale, .55f * (1f - x));
        }
        // The glow on the ground stays a little while the body lies there.
        float glow = 1f - Mathf.Clamp01(t / (dormant + .35f));
        if (glow > 0f) floor.Flat(at + Vector3.up * .015f, 1.05f, PNHeraldArt.Soft, Ground, .5f * glow);
        // A few sparks rise from the spot.
        for (int k = 0; k < Sparks; k++)
        {
            float age = t - .04f * k; if (age < 0f || age > SparkSeconds) continue;
            float x = age / SparkSeconds; var j = Jitter(seed, 40 + k);
            var p = at + new Vector3(j.x * .45f, .1f + (.45f + .3f * Hash(seed, 50 + k)) * (1f - (1f - x) * (1f - x)), j.y * .25f);
            above.Billboard(camera, p, Vector2.one * .15f * (1f - .4f * x), 30f * k + 60f * x, PNHeraldArt.Star, k % 2 == 0 ? Core : Pale, .9f * (1f - x));
        }
    }

    // The exit at `at` (where the body lies). `height` is how tall the lying body is; `length` how long it lies along the camera's right.
    public void Exit(Camera camera, Vector3 at, float elapsed, PNExitTiming timing, int seed, float height = .35f, float length = .9f)
    {
        float start = (float)(timing.Grey + timing.Hold), vanish = Mathf.Max(.05f, (float)timing.Vanish), t = elapsed - start;
        if (t < 0f) return;
        var right = camera.transform.right; right.y = 0f; right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
        // A faint glow under the body while it goes.
        float x0 = Mathf.Clamp01(t / vanish);
        if (x0 < 1f) floor.Flat(at + Vector3.up * .015f, length + .5f, PNHeraldArt.Soft, Ground, .28f * Mathf.Sin(Mathf.PI * x0));
        // Small motes leave the body one after another, rise, twinkle and fade.
        for (int k = 0; k < Motes; k++)
        {
            float born = vanish * (.15f + .75f * (k + Hash(seed, 60 + k) * .6f) / Motes), age = t - born;
            if (age < 0f || age > MoteSeconds) continue;
            float x = age / MoteSeconds, rise = (.55f + .35f * Hash(seed, 70 + k)) * (1f - (1f - x) * (1f - x));
            var j = Jitter(seed, 80 + k);
            // Leaves from the dissolving border: the body goes top first (PNVisualActor.SetDissolve), so the border's height when the mote is born.
            float border = Mathf.Clamp01((1f - born / vanish - .275f) / PNVisualActor.DissolveHeightWeight) * (.85f + .15f * Hash(seed, 90 + k));
            var p = at + right * (j.x * length * .5f) + Vector3.up * (.04f + border * height + rise) + Vector3.forward * (j.y * .1f) + right * (Mathf.Sin(x * 5f + k) * .04f);
            float twinkle = .75f + .25f * Mathf.Sin(age * 22f + k * 1.7f);
            float alpha = Mathf.Min(1f, x * 6f) * (1f - x) * twinkle;
            bool star = k % 3 == 0;
            above.Billboard(camera, p, Vector2.one * (star ? .17f : .12f) * (1f - .35f * x), 20f * k, star ? PNHeraldArt.Star : 7, star ? Core : Pale, .95f * alpha);
        }
    }

    // Where the star begins: up and to the left or right of the camera, a little behind.
    public static Vector3 Start(Camera camera, Vector3 at, int seed)
    {
        var right = camera.transform.right; right.y = 0f; right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
        float side = Hash(seed, 1) < .5f ? -1f : 1f, spread = .75f + .5f * Hash(seed, 2);
        return at + Vector3.up * FallHeight + right * (side * FallSide * spread) + Vector3.forward * (.6f * (Hash(seed, 3) - .3f));
    }

    // A camera-facing strip from p0 to p1.
    private static void Ribbon(Camera camera, PNHeraldQuads quads, Vector3 p0, Vector3 p1, float width, int cell, Color color, float alpha)
    {
        var along = p1 - p0; if (along.sqrMagnitude < 1e-8f) return;
        var side = Vector3.Cross(along, camera.transform.forward); if (side.sqrMagnitude < 1e-8f) return;
        side = side.normalized * (width * .5f);
        quads.Corners(p0 - side, p1 - side, p1 + side, p0 + side, cell, cell == PNHeraldArt.Line ? .45f : .5f, cell == PNHeraldArt.Line ? .55f : .5f, color, alpha);
    }

    private static float Hash(int seed, int k)
    {
        unchecked
        {
            uint h = (uint)seed * 0x9E3779B1u ^ (uint)k * 0x85EBCA77u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }
    private static Vector2 Jitter(int seed, int k) => new Vector2(Hash(seed, k) * 2f - 1f, Hash(seed, k + 1000) * 2f - 1f);

    public void Dispose() { above.Dispose(); floor.Dispose(); lease.Dispose(); }
}
#endif
