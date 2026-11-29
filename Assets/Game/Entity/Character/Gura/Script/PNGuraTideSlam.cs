#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

// EN: The picture of Gura's Burst finisher (attack beat 5 and the chain's last milestone; Docs/GuraCharacter.md). Rough. She holds her own trident straight up; water runs along it, its prongs
//     light, and a ball of water turning on itself gathers above them: rings of water like her slashes, a lit heart, a little magic (motes, a small flare). Strips of water are drawn into it
//     from all around and threads of water lift off the floor into it; a column of light rises from it; a simple border of water just inside each side of the rectangle lights up from her
//     feet to the far end (full when a Dash can no longer take the strike back). A breath before the blow everything draws in and goes dim; she brings it down, the column lying along the
//     whole rectangle, a short flash, light to the far end, each border rises into a wave that curls outward and dissolves, and the strike's line stays wet with foam to the end. View only:
//     the hit, the held Burst timer and the Dash rule belong to the Action. Everything is drawn from the Action's age; the surfaces are All In 1 materials (PNGuraTideLayer). The camera (her
//     own player's view: the camera decides that) draws back once, runs with the slam and returns.
// VI: Hinh don ket Burst (ban tho): dinh ba co goc dung thang, khoi nuoc xoay tren ngach, dai nuoc bay vao, soi nuoc bay nguoc tu san, cot sang len troi; lang mot nhip roi dap, cot sang
//     nam dai het vung, chop ngan, hai ben dung song cuon ra ngoai, vet uot va bot con lai den het don.
internal sealed class PNGuraTideSlam : IDisposable
{
    // Sizes are drawn for a 3 m wide rectangle and grow with its width (melee_scale); the border ornament is drawn 10 m long and stretched to the real length.
    private const float BaseLength = 10f, BaseWidth = 3f, FormSeconds = .28f, ChargeFrom = .25f, SlamSeconds = .15f;
    private static readonly Color Deep = new(.025f, .30f, .68f);
    private static readonly Color Aqua = new(.055f, .65f, .94f);
    private static readonly Color Foam = new(.54f, .94f, 1f);
    private static readonly Color White = new(.95f, 1f, 1f);
    // A deep indigo behind and a green-leaning cyan between, so the water is more than one blue.
    private static readonly Color Abyss = new(.07f, .10f, .46f);
    private static readonly Color Teal = new(.10f, .90f, .82f);

    private readonly Transform owner;
    private readonly Vector3 forward, side;
    private readonly float width, length, hitAt, flashAt, duration, scale, stretch;
    private readonly PNGuraWaterFx water;
    private readonly PNGuraTideLayer floor, aura, streams, column, waves, slash, glow, stars, halo, bloom, flare, swirl, splash;
    private readonly PNGuraAttackWeapon trident;
    private readonly PNGuraTideLayer[] layers;
    private readonly List<Vector3> path = new(24);
    private readonly List<Stroke> border = new();
    private IPNCameraHandle cinematic, rumble, shake;
    private float previousAge = float.PositiveInfinity;
    private bool asked;
    // Cut by a Dash before the blow: the age it stopped at, where she stood, and how far it has broken up (0..1).
    private float brokenAt = -1f, burst;
    private Vector3 lastFeet;
    internal const float BreakSeconds = .4f;
#if UNITY_EDITOR
    internal Camera PreviewCamera;
#endif

    // One line of the border on one side: points as (metres ahead, metres inward from the edge) of the 10 m drawing, with the half width at each.
    private sealed class Stroke
    {
        public Vector2[] Points;
        public float[] Half;
        public int Seed;
    }

    // `width` / `length`: the scaled rectangle; `hitAt`: when it lands; `flashAt`: the registered end of the Dash cut.
    internal PNGuraTideSlam(Transform owner, Vector3 direction, float width, float length, float hitAt, float flashAt, float duration)
    {
        this.owner = owner;
        forward = direction;
        side = Vector3.Cross(Vector3.up, direction).normalized;
        this.width = width;
        this.length = length;
        this.hitAt = hitAt;
        this.flashAt = flashAt > 0f ? flashAt : hitAt - .35f;
        this.duration = duration;
        scale = width / BaseWidth;
        stretch = length / BaseLength;
        water = new PNGuraWaterFx(owner, "Gura tide slam water");
        trident = new PNGuraAttackWeapon(owner, "Gura tide slam trident");
        layers = new[]
        {
            floor = new PNGuraTideLayer(owner, "Floor"), waves = new PNGuraTideLayer(owner, "Wave"), column = new PNGuraTideLayer(owner, "Column"),
            aura = new PNGuraTideLayer(owner, "Aura"), slash = new PNGuraTideLayer(owner, "Slash"), streams = new PNGuraTideLayer(owner, "Stream"),
            glow = new PNGuraTideLayer(owner, "Glow"), stars = new PNGuraTideLayer(owner, "Star"), halo = new PNGuraTideLayer(owner, "Halo"), bloom = new PNGuraTideLayer(owner, "Bloom"),
            flare = new PNGuraTideLayer(owner, "Flare"), swirl = new PNGuraTideLayer(owner, "Swirl"), splash = new PNGuraTideLayer(owner, "Splash"),
        };
        BuildBorder();
    }

    private float SlamFrom => hitAt - SlamSeconds;

    internal void Draw(float age, bool seeking, Vector3 feet)
    {
        var camera = PNViewCamera.Current;
#if UNITY_EDITOR
        if (PreviewCamera != null) camera = PreviewCamera;
#endif
        Vector3 view = camera != null ? camera.transform.forward : Vector3.forward;

        Camera(age, seeking, camera);
        lastFeet = feet;
        burst = 0f;

        Vector3 right = camera != null ? camera.transform.right : Vector3.right;
        Vector3 up = camera != null ? camera.transform.up : Vector3.up;
        water.Begin();
        foreach (var layer in layers) layer.Begin();
        Border(age, feet);
        BorderAir(age, feet, right, up);
        Trident(age, feet, view, right, up);
        Orb(age, feet, view, right, up);
        Streams(age, feet, view);
        Rising(age, feet, view);
        Motes(age, feet, right, up);
        Pillar(age, feet, view);
        SlamEdge(age, feet);
        if (age >= hitAt) Impact(age - hitAt, feet, view, right, up);
        water.Draw();
        foreach (var layer in layers) layer.Draw(age);
        // The blow reaches into her tide's water along its whole length (once, as it lands; not when a view is only seeked here).
        if (!seeking && previousAge < hitAt && age >= hitAt)
            for (int i = 1; i <= 3; i++) PNGuraTidePool.Splash(feet + forward * (length * (.3f * i - .1f)), 1f);
        previousAge = age;
    }

    // A Dash took the strike back: the picture stays where it was and breaks up (Break, called by PNGuraTideSlamTail). False when there is nothing to break (not drawn, or already past the blow).
    internal bool Release()
    {
        if (float.IsInfinity(previousAge) || previousAge >= hitAt) return false;
        brokenAt = previousAge;
        DropCamera();
        trident.Hide();
        return true;
    }

    // `since` seconds after the cut: the ball swells and spills apart, its column and the borders fade, water flies off. False when it is over (everything hidden).
    internal bool Break(float since)
    {
        if (brokenAt < 0f || since >= BreakSeconds) { Hide(); return false; }
        var camera = PNViewCamera.Current;
#if UNITY_EDITOR
        if (PreviewCamera != null) camera = PreviewCamera;
#endif
        Vector3 view = camera != null ? camera.transform.forward : Vector3.forward;
        Vector3 right = camera != null ? camera.transform.right : Vector3.right;
        Vector3 up = camera != null ? camera.transform.up : Vector3.up;
        float p = since / BreakSeconds;
        burst = 1f - (1f - p) * (1f - p);
        water.Begin();
        foreach (var layer in layers) { layer.Begin(); layer.Opacity = 1f - Ease(0f, 1f, p); }
        Border(brokenAt, lastFeet);
        BorderAir(brokenAt, lastFeet, right, up);
        Orb(brokenAt, lastFeet, view, right, up);
        Pillar(brokenAt, lastFeet, view);
        Spill(since, lastFeet, right, up);
        water.Draw();
        foreach (var layer in layers) { layer.Draw(brokenAt + since); layer.Opacity = 1f; }
        return true;
    }

    // Water thrown off the ball as it breaks, falling.
    private void Spill(float since, Vector3 feet, Vector3 right, Vector3 up)
    {
        Vector3 core = Core(brokenAt, feet);
        float size = Size(brokenAt);
        for (int i = 0; i < 12; i++)
        {
            float turn = i / 12f * Mathf.PI * 2f + Hash(i) * .5f;
            Vector3 out_ = right * Mathf.Cos(turn) + up * Mathf.Sin(turn);
            float t = since * (1.1f + .5f * Hash(i + 3));
            Vector3 at = core + out_ * (size * (.8f + 3f * t)) - Vector3.up * (4f * t * t * scale);
            float q = since / BreakSeconds;
            Burst(at, size * (.25f + .3f * Hash(i + 5)) * (1f + q), Fade(Color.Lerp(Foam, Aqua, q), (1f - q) * .9f), right, up, i);
        }
    }

    private static float Ease(float from, float to, float t) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, t));
    private static Color Fade(Color color, float alpha) { color.a = Mathf.Clamp01(alpha); return color; }
    private static float Hash(int value) => Mathf.Repeat(value * .618034f + .137f, 1f);

    private static void Turned(PNGuraTideLayer layer, Vector3 at, float size, Color color, Vector3 right, Vector3 up, float turn)
        => layer.Sprite(at, size, color, right * Mathf.Cos(turn) + up * Mathf.Sin(turn), up * Mathf.Cos(turn) - right * Mathf.Sin(turn));

    // How full of power it is, 0..1: full at the end of the Dash cut.
    private float Charge(float age) => Ease(ChargeFrom, flashAt, age);

    // ---- the power she holds up ----

    // Her own trident at its usual size (the attacks' pose), and the tips of its three prongs in the model.
    private const float TridentLength = .86f, TridentWidth = .27f;
    private static readonly Vector3[] Prongs = { new(0f, 0f, 1f), new(-.47f, 0f, .955f), new(.47f, 0f, .955f) };

    // The breath before the blow: everything is drawn into the heart and goes dim, then comes down with her.
    private float QuietFrom => SlamFrom - .12f;
    private float Quiet(float age) => Ease(QuietFrom, SlamFrom, age) * (1f - Ease(SlamFrom, SlamFrom + .05f, age));

    // Angle from straight up, positive toward the way she strikes.
    private float Lean(float age)
    {
        // Held straight up for the charge, like a sword to the sky; a little back before it comes down, the prongs just off the floor at the blow.
        const float upright = 0f, back = -8f, down = 98f;
        if (age < SlamFrom) return upright + back * Ease(flashAt, SlamFrom, age);
        float p = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
        return Mathf.Lerp(back, down, p * p);
    }

    private Vector3 Way(float lean)
    {
        float radians = lean * Mathf.Deg2Rad;
        return Vector3.up * Mathf.Cos(radians) + forward * Mathf.Sin(radians);
    }

    private Vector3 Hand(float age, Vector3 feet)
    {
        float down = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
        return feet + Vector3.up * Mathf.Lerp(.6f, .4f, down) + forward * Mathf.Lerp(.05f, .45f, down);
    }

    // The trident in her hands; after the blow it is drawn back up a little.
    private PNGuraAttackWeapon.Pose Pose(float age, Vector3 feet, Vector3 view)
    {
        float lean = Lean(Mathf.Min(age, hitAt));
        lean = Mathf.Lerp(lean, 40f, Ease(hitAt + .2f, hitAt + .5f, age));
        Vector3 axis = Way(lean);
        // The prongs open toward the camera where they can.
        Vector3 across = Vector3.Cross(view, axis);
        across = across.sqrMagnitude > .04f ? across.normalized : Vector3.ProjectOnPlane(side, axis).normalized;
        return new PNGuraAttackWeapon.Pose(Hand(Mathf.Min(age, hitAt), feet), axis, across, TridentLength, TridentWidth, 0f);
    }

    // The heart of the ball: just above the prongs, brought down in front of her by the blow.
    private Vector3 Core(float age, Vector3 feet)
    {
        float at = Mathf.Min(age, hitAt);
        return Hand(at, feet) + Way(Lean(at)) * (TridentLength + .1f * scale + Size(at) * .7f);
    }

    private float Beat(float age) => age >= flashAt && age < QuietFrom ? .5f + .5f * Mathf.Cos((age - flashAt) * Mathf.PI * 2f / .14f) : 0f;

    // How big the ball is (radius).
    private float Size(float age)
    {
        float falling = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
        float burst = Mathf.Max(0f, age - hitAt);
        return (Ease(0f, .45f, age) * (.8f + 1f * Charge(age)) + .12f * Beat(age) - .3f * Quiet(age) - .3f * falling + 6f * burst) * scale;
    }

    // Her trident held up: water runs along it and its prongs light up as it fills.
    private void Trident(float age, Vector3 feet, Vector3 view, Vector3 right, Vector3 up)
    {
        var pose = Pose(age, feet, view);
        trident.Draw(pose, Ease(0f, .055f, age) * (1f - Ease(duration - .11f, duration, age)));
        float charge = Charge(age), fade = 1f - Ease(hitAt, hitAt + .2f, age);
        if (fade <= 0f) return;
        water.TridentStream(pose, age, TridentLength * 1.1f, Ease(.15f, .5f, age) * (.4f + .6f * charge) * fade);
        float lit = Ease(.3f, 1f, charge) * fade;
        if (lit <= 0f) return;
        for (int i = 0; i < Prongs.Length; i++)
        {
            Vector3 at = PNGuraAttackWeapon.At(pose, Prongs[i]);
            glow.Sprite(at, (.1f + .1f * charge + .08f * Beat(age) + .05f * Quiet(age)) * scale, Fade(Foam, lit), right, up);
            stars.Sprite(at, (.09f + .1f * charge) * scale * PNGuraStarFx.Trim, Fade(White, lit * (.6f + .4f * Mathf.Sin(age * 21f + i * 2.1f))), right, up);
        }
    }

    // A ball of water turning on itself above the prongs: a faint deep body, rings of water like her slashes wound round it at their own tilts, a lit heart seen through them, and a
    // little of the magic in it (a small flare, motes).
    private void Orb(float age, Vector3 feet, Vector3 view, Vector3 right, Vector3 up)
    {
        float on = Ease(0f, .2f, age) * (1f - Ease(hitAt, hitAt + .12f, age));
        if (on <= 0f) return;
        on *= 1f - burst;
        float charge = Charge(age), size = Size(age) * (1f + 1.4f * burst), beat = Beat(age), quiet = Quiet(age);
        Vector3 core = Core(age, feet);
        halo.Sprite(core, size * 2.1f, Fade(Abyss, on * (.3f + .15f * charge)), right, up);
        for (int i = 0; i < 3; i++)
        {
            float turn = (i % 2 == 0 ? 1f : -1f) * (age * (1.3f + .5f * i) + age * age * .5f) + i * 2.1f;
            Color color = i == 0 ? Color.Lerp(Deep, Aqua, .4f) : i == 1 ? Aqua : Color.Lerp(Aqua, Foam, .5f);
            Turned(aura, core, size * (1.45f - .22f * i), Fade(color, on * (.8f - .12f * i) * (1f - .4f * quiet)), right, up, turn);
        }
        Turned(swirl, core, size * 1.1f, Fade(Color.Lerp(Aqua, Teal, .4f), on * (.35f + .35f * charge)), right, up, age * 2.2f + age * age * 2.4f);
        Rings(age, core, size * (1f - .35f * quiet), on, charge, view);
        // The heart, seen through the water; brightest in the breath before the blow.
        glow.Sprite(core, size * (.35f + .15f * beat + .1f * quiet), Fade(Foam, on * (.45f + .35f * charge + .2f * quiet)), right, up);
        bloom.Sprite(core, size * (.22f + .1f * beat), Fade(White, on * (.3f + .45f * charge + .25f * quiet)), right, up);
        Turned(flare, core, size * (.45f + .25f * charge + .25f * beat - .2f * quiet), Fade(White, on * Ease(.4f, 1f, charge) * .5f), right, up, age * .8f);
        // Its light on the floor.
        Vector3 under = new Vector3(core.x, feet.y + .02f, core.z);
        halo.Sprite(under, size * 1.8f, Fade(Color.Lerp(Deep, Aqua, charge), on * (.2f + .3f * charge) * (1f - .5f * quiet)), side, forward);
    }

    // Rings of water round the ball, each a stroke like her slashes (a soft body and a bright strand), tilted its own way and running round it.
    private void Rings(float age, Vector3 core, float size, float on, float charge, Vector3 view)
    {
        const int count = 10;
        for (int i = 0; i < count; i++)
        {
            float tilt = 25f + 130f * Hash(i * 7 + 1), yaw = Hash(i * 3 + 2) * 360f + age * 20f * (i % 2 == 0 ? 1f : -1f);
            Quaternion plane = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(tilt, Vector3.right);
            float radius = size * (.55f + .5f * Hash(i + 5)) * (1f + .08f * Mathf.Sin(age * 6f + i));
            float spin = (i % 2 == 0 ? 1f : -1f) * (age * (3f + 1.5f * Hash(i + 9)) + age * age * 1.5f) + i;
            float arc = Mathf.Lerp(1.6f, 3.8f, Hash(i + 11)) * Mathf.Lerp(.5f, 1f, charge);
            float alpha = on * Ease(.1f + .08f * i, .35f + .08f * i, age) * (.6f + .4f * charge);
            if (alpha <= 0f) continue;
            path.Clear();
            for (int j = 0; j < 20; j++)
            {
                float a = spin - arc * (1f - j / 19f);
                path.Add(core + plane * new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius));
            }
            float wide = (.16f + .12f * Hash(i + 13)) * size;
            streams.Ribbon(path, u => wide * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .9f + .05f)), u => Fade(Color.Lerp(Deep, Foam, u), alpha * .6f * Mathf.Clamp01(u * 2f)), view);
            water.Strand(path, wide * .45f, alpha, view);
        }
    }

    // Water drawn in from all around: thin strips like her slashes that swing in and run into the rings at the edge of the ball.
    private void Streams(float age, Vector3 feet, Vector3 view)
    {
        if (age < FormSeconds || age >= flashAt + .15f) return;
        float charge = Charge(age), size = Size(age);
        Vector3 core = Core(age, feet);
        float phase = .8f * age + .5f * age * age;
        const int count = 10;
        for (int i = 0; i < count; i++)
        {
            float ph = phase + Hash(i * 5 + 2) * 2f;
            int cycle = Mathf.FloorToInt(ph);
            float q = ph - cycle;
            int seed = i * 31 + cycle * 13;
            float turn = Hash(seed) * Mathf.PI * 2f, far = (2.8f + 2.2f * Hash(seed + 1)) * scale;
            Vector3 from = feet + new Vector3(Mathf.Cos(turn) * far, (.15f + 4f * Hash(seed + 2)) * scale, Mathf.Sin(turn) * far);
            Vector3 into = core + (from - core).normalized * (size * .85f);
            Vector3 swing = Vector3.Cross(Vector3.up, into - from).normalized * (far * .5f);
            Vector3 bend = Vector3.Lerp(from, into, .55f) + swing + Vector3.up * ((Hash(seed + 4) - .3f) * 1.2f * scale);
            float head = Mathf.Clamp01(q * q * 1.35f + q * .1f), tail = Mathf.Clamp01(head - .8f + .85f * Ease(.75f, 1f, q));
            if (head - tail < .03f) continue;
            path.Clear();
            for (int j = 0; j < 20; j++)
            {
                float t = Mathf.Lerp(tail, head, j / 19f);
                path.Add((1f - t) * (1f - t) * from + 2f * (1f - t) * t * bend + t * t * into);
            }
            float alpha = Ease(0f, .18f, q) * (1f - Ease(.9f, 1f, q)) * (.65f + .35f * charge) * (1f - Ease(flashAt, flashAt + .15f, age));
            float wide = (.15f + .1f * Hash(seed + 5)) * scale;
            streams.Ribbon(path, u => wide * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .85f + .1f)), u => Fade(Color.Lerp(Deep, i % 3 == 0 ? Teal : Foam, u), alpha * .5f * Mathf.Clamp01(u * 2.5f)), view);
            water.Strand(path, wide * .45f, alpha, view);
        }
    }

    // Water lifting off the floor round her and pulled up into the ball: thin threads, each leaving a small ring where it left the floor.
    private void Rising(float age, Vector3 feet, Vector3 view)
    {
        if (age < .3f || age >= SlamFrom) return;
        float charge = Charge(age), keep = 1f - Quiet(age);
        Vector3 core = Core(age, feet);
        const int count = 18;
        for (int i = 0; i < count; i++)
        {
            float ph = age * (.9f + .5f * Hash(i * 3 + 1)) + Hash(i * 5 + 4);
            int cycle = Mathf.FloorToInt(ph);
            float q = ph - cycle;
            int seed = i * 41 + cycle * 7;
            if (Hash(seed + 2) > Mathf.Lerp(.4f, 1f, charge)) continue;
            float turn = Hash(seed) * Mathf.PI * 2f, far = (.6f + 2.2f * Hash(seed + 1)) * scale;
            Vector3 ground = feet + new Vector3(Mathf.Cos(turn) * far, .03f, Mathf.Sin(turn) * far);
            if (q < .35f) water.Ripple(ground, (.08f + .35f * q) * scale, .03f * scale, (1f - q / .35f) * .6f * keep);
            // It leaves slowly, straight up, then is pulled in ever faster.
            Vector3 lift = ground + Vector3.up * ((core.y - ground.y) * .75f);
            float head = q * q * q, tail = Mathf.Max(0f, head - .08f - .25f * q);
            if (head - tail < .01f) continue;
            path.Clear();
            for (int j = 0; j < 8; j++)
            {
                float t = Mathf.Lerp(tail, head, j / 7f);
                path.Add((1f - t) * (1f - t) * ground + 2f * (1f - t) * t * lift + t * t * core);
            }
            water.Strand(path, (.035f + .03f * Hash(seed + 3)) * scale, Ease(0f, .1f, q) * (1f - Ease(.85f, 1f, q)) * keep, view);
        }
    }

    // Glints drawn in from the air all around her, and motes of light adrift in and about the ball.
    private void Motes(float age, Vector3 feet, Vector3 right, Vector3 up)
    {
        if (age < .22f || age >= SlamFrom) return;
        float charge = Charge(age), size = Size(age), keep = 1f - Quiet(age);
        Vector3 core = Core(age, feet);
        float phase = .65f * age + .6f * age * age;
        const int glints = 30;
        for (int i = 0; i < glints; i++)
        {
            float ph = phase + Hash(i * 7 + 1) * 3f;
            int cycle = Mathf.FloorToInt(ph);
            float q = ph - cycle;
            int seed = i * 53 + cycle * 17;
            if (Hash(seed + 3) > Mathf.Lerp(.35f, 1f, charge)) continue;
            float turn = Hash(seed) * Mathf.PI * 2f, far = (1.8f + 3.6f * Hash(seed + 1)) * scale;
            Vector3 start = feet + new Vector3(Mathf.Cos(turn) * far, (.2f + 4.8f * Hash(seed + 2)) * scale, Mathf.Sin(turn) * far);
            float t = q * q;
            Vector3 at = Vector3.Lerp(start, core, t) + Vector3.up * (Mathf.Sin(Mathf.PI * t) * .35f * scale);
            float twinkle = .6f + .4f * Mathf.Sin(age * 23f + i * 1.7f);
            float glint = (.18f + .2f * Hash(seed + 6)) * scale * twinkle * (1f - .45f * t);
            stars.Sprite(at, glint * PNGuraStarFx.Trim, Fade(Color.Lerp(Foam, White, t), Ease(0f, .15f, q) * (1f - Ease(.9f, 1f, q)) * keep), right, up);
        }
        float on = Ease(.25f, .7f, age) * keep;
        const int motes = 36;
        for (int i = 0; i < motes; i++)
        {
            float q = Mathf.Repeat(age * (.3f + .35f * Hash(i + 4)) + Hash(i * 3 + 8), 1f);
            float turn = Hash(i * 9) * Mathf.PI * 2f + age * (Hash(i + 2) - .5f) * 2f;
            float out_ = size * (.3f + 1.4f * Hash(i * 11 + 3));
            Vector3 at = core + new Vector3(Mathf.Cos(turn) * out_, Mathf.Lerp(-1.2f, 1.5f, q) * size, Mathf.Sin(turn) * out_);
            float mote = (.07f + .09f * Hash(i + 13)) * scale * (.8f + .2f * Mathf.Sin(age * 11f + i));
            glow.Sprite(at, mote, Fade(Color.Lerp(Foam, White, Hash(i + 1)), on * Mathf.Sin(Mathf.PI * q)), right, up);
        }
    }

    // A column of light from the ball to the sky. It comes down with her and lies along the whole rectangle, its end on the far edge (it never sweeps past it).
    private void Pillar(float age, Vector3 feet, Vector3 view)
    {
        const float from = 1f, rise = .3f, sky = 16f;
        if (age < from || age >= hitAt + .06f) return;
        float grow = Ease(from, from + rise, age);
        float half = (.32f + .24f * Ease(from, flashAt, age) + .12f * Beat(age)) * scale * Mathf.Max(.3f, grow) * (1f - .45f * Quiet(age));
        float fade = (1f - Ease(hitAt, hitAt + .06f, age)) * (1f - burst) * (1f - burst);
        // Laid flat at the end however far the trident leans.
        Vector3 axis = Way(Mathf.Min(89f, Lean(Mathf.Min(age, hitAt))));
        Vector3 across = Vector3.ProjectOnPlane(side, axis).normalized;
        Vector3 root = Core(age, feet) + axis * (Size(Mathf.Min(age, hitAt)) * .35f);
        float tall = sky * scale * grow;
        if (age >= SlamFrom)
        {
            float p = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
            tall = Mathf.Lerp(tall, length - Vector3.Dot(root - feet, forward), Mathf.Sqrt(p));
        }
        path.Clear();
        for (int i = 0; i < 16; i++) path.Add(root + axis * (tall * (i / 15f)));
        halo.Ribbon(path, u => half * 2.8f * Mathf.Min(1f, .2f + u * 5f), u => Fade(Color.Lerp(Aqua, Abyss, u), fade * .6f * (1f - u * u)), view);
        Tube(root, axis, across, tall, half, Fade(Aqua, fade * .4f), Fade(Aqua, 0f), 0f);
        Spout(age, root, axis, across, tall, half, fade, view, sparkRightOf(view, axis), sparkUpOf(view, axis));
        Vector3 sparkRight = Vector3.Cross(view, axis).normalized, sparkUp = Vector3.Cross(sparkRight, view).normalized;
        for (int i = 0; i < 26; i++)
        {
            float q = Mathf.Repeat(age * (1.2f + Hash(i)) + Hash(i * 7), 1f);
            float turn = Hash(i * 3 + 1) * Mathf.PI * 2f + age * 3f;
            Vector3 at = root + axis * (q * Mathf.Min(tall, 7f * scale)) + (across * Mathf.Cos(turn) + Vector3.Cross(axis, across) * Mathf.Sin(turn)) * (half * (1.3f + .7f * Hash(i + 4)));
            stars.Sprite(at, (.08f + .14f * Hash(i + 2)) * scale * PNGuraStarFx.Trim, Fade(i % 3 == 0 ? Teal : White, fade * Mathf.Sin(Mathf.PI * q)), sparkRight, sparkUp);
        }
        Tube(root, axis, across, tall, half * .45f, Fade(White, fade), Fade(Foam, 0f), .31f);
        // An unbroken heart, so the column never reads as pieces.
        path.Clear();
        for (int i = 0; i < 20; i++) path.Add(root + axis * (tall * (i / 19f)));
        floor.Ribbon(path, u => half * .75f * Mathf.Min(1f, .12f + u * 7f), u => Fade(Color.Lerp(White, Aqua, u), fade * (1f - Mathf.InverseLerp(.65f, 1f, u))), view);
    }

    private static Vector3 sparkRightOf(Vector3 view, Vector3 axis) => Vector3.Cross(view, axis).normalized;
    private static Vector3 sparkUpOf(Vector3 view, Vector3 axis) => Vector3.Cross(Vector3.Cross(view, axis).normalized, view).normalized;

    // The water of the column: broad wavering sheets and uneven tongues of water shot up round its light, swells running up it with the beat, water thrown off its sides, and its top breaking into spray.
    private void Spout(float age, Vector3 root, Vector3 axis, Vector3 across, float tall, float half, float fade, Vector3 view, Vector3 right, Vector3 up)
    {
        if (fade <= 0f || tall <= .1f) return;
        Vector3 z = Vector3.Cross(axis, across).normalized;
        // A swell that runs up the column; on the beat it is quicker and fuller.
        float Swell(float metres) => 1f + (.18f + .25f * Beat(age)) * Mathf.Max(0f, Mathf.Sin(metres / scale * 1.3f - age * 11f));
        const int points = 20;
        float reach = Mathf.Min(tall, 11f * scale);
        Vector3 Round(float metres, float turn, float radius) => root + axis * metres + (across * Mathf.Cos(turn) + z * Mathf.Sin(turn)) * radius;
        float Foot(float metres) => Mathf.Lerp(.35f, 1f, Mathf.Clamp01(metres / (1.2f * scale)));
        // Its body: two broad sheets of water that waver up it, barely turning.
        for (int k = 0; k < 2; k++)
        {
            path.Clear();
            for (int j = 0; j < points; j++)
            {
                float metres = j / (points - 1f) * reach;
                float turn = k * 2.4f + metres / scale * .22f + .7f * Mathf.Sin(metres / scale * 1.1f - age * 7f + k * 3f) - age * 1.4f;
                path.Add(Round(metres, turn, half * (.45f + .2f * k) * Foot(metres) * Swell(metres)));
            }
            streams.Ribbon(path, u => half * (1.35f - .35f * k) * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .92f + .05f)) * (1f + .3f * Mathf.Sin(u * 17f - age * 12f + k)),
                u => Fade(Color.Lerp(Deep, Aqua, .4f + .4f * u), fade * .6f * (1f - u * u)), view);
        }
        // Tongues of water shot up it: each its own length, speed, place round it and distance out, its head peeling away from the column.
        const int tongues = 15;
        for (int i = 0; i < tongues; i++)
        {
            float ph = age * (.75f + .8f * Hash(i * 5 + 1)) + Hash(i * 13 + 2);
            int cycle = Mathf.FloorToInt(ph);
            float q = ph - cycle;
            int seed = i * 29 + cycle * 17;
            float span = (1.4f + 3.6f * Hash(seed + 1) * Hash(seed + 1)) * scale;
            float head = q * (reach * (.55f + .45f * Hash(seed + 2)) + span);
            float tail = Mathf.Max(0f, head - span);
            head = Mathf.Min(head, reach);
            if (head - tail < .25f * scale) continue;
            float start = Hash(seed + 3) * Mathf.PI * 2f, twist = (.15f + .75f * Hash(seed + 4)) * (Hash(seed + 5) < .8f ? 1f : -1f);
            float out_ = .5f + 1.1f * Hash(seed + 6), peel = Hash(seed + 7) < .4f ? .5f + .8f * Hash(seed + 8) : .15f;
            path.Clear();
            for (int j = 0; j < points; j++)
            {
                float u = j / (points - 1f), metres = Mathf.Lerp(tail, head, u);
                float wobble = .22f * Mathf.Sin(metres / scale * 2.7f + seed - age * 9f);
                float radius = half * (out_ + wobble + peel * u * u * u) * Foot(metres) * Swell(metres);
                // The peeling head droops as it leaves.
                path.Add(Round(metres, start + metres / scale * twist, radius) - Vector3.up * (peel * u * u * u * u * .35f * scale));
            }
            float wide = half * (.3f + .65f * Hash(seed + 9));
            float alpha = fade * Ease(0f, .12f, q) * (1f - Ease(.8f, 1f, q));
            streams.Ribbon(path, u => wide * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * u * .8f + u * .17f + .02f)), u => Fade(Color.Lerp(Deep, Foam, .15f + .75f * u), alpha * .7f * Mathf.Clamp01(u * 2.5f)), view);
            water.Strand(path, wide * .3f, alpha * (.5f + .5f * Hash(seed + 10)), view);
        }
        // Water thrown off its sides, falling away.
        for (int i = 0; i < 14; i++)
        {
            float q = Mathf.Repeat(age * (1.1f + .6f * Hash(i * 3)) + Hash(i * 5 + 1), 1f);
            float metres = (.4f + Hash(i * 7 + 2) * .8f) * reach;
            float turn = Hash(i * 11 + 4) * Mathf.PI * 2f;
            Vector3 out_ = across * Mathf.Cos(turn) + z * Mathf.Sin(turn);
            Vector3 at = root + axis * metres + out_ * (half * Swell(metres) * (1.2f + 2.5f * q)) - Vector3.up * (q * q * 1.2f * scale);
            Burst(at, half * (.6f + .5f * Hash(i + 9)) * (.6f + .8f * q), Fade(Color.Lerp(Foam, Aqua, q), fade * Mathf.Sin(Mathf.PI * q) * .85f), right, up, i);
        }
        // Its top: spray, not a cut-off end.
        Vector3 top = root + axis * reach;
        for (int i = 0; i < 6; i++)
        {
            float q = Mathf.Repeat(age * 1.4f + i / 6f, 1f);
            Vector3 at = top + axis * (q * 1.5f * scale) + (across * (Hash(i + 1) - .5f) + z * (Hash(i + 2) - .5f)) * (half * 3f * q);
            Burst(at, half * (1f + 1.5f * q), Fade(Color.Lerp(Foam, Deep, q), fade * (1f - q) * .6f * Mathf.InverseLerp(.5f * scale, 4f * scale, tall)), right, up, i + 2);
        }
    }

    // A round shaft of the column: narrow at its root, full, gone at its end. u = around, v = metres along / 4.
    private void Tube(Vector3 root, Vector3 axis, Vector3 across, float tall, float half, Color near, Color far, float turned)
    {
        const int around = 16, along = 20;
        Vector3 z = Vector3.Cross(axis, across).normalized;
        int first = -1;
        for (int i = 0; i <= along; i++)
        {
            float v = i / (float)along;
            v *= v * .5f + .5f;
            float radius = half * Mathf.Lerp(.25f, 1f, Mathf.SmoothStep(0f, 1f, v * tall / (1.2f * scale)));
            Color color = Color.Lerp(near, far, Mathf.InverseLerp(.55f, 1f, v));
            for (int j = 0; j <= around; j++)
            {
                float turn = j / (float)around * Mathf.PI * 2f;
                Vector3 outward = across * Mathf.Cos(turn) + z * Mathf.Sin(turn);
                int k = column.Vertex(root + axis * (v * tall) + outward * radius, new Vector2(j / (float)around + turned, v * tall / (4f * scale)), color, outward);
                if (first < 0) first = k;
            }
        }
        for (int i = 0; i < along; i++)
            for (int j = 0; j < around; j++)
            {
                int k = first + i * (around + 1) + j;
                column.Quad(k, k + 1, k + around + 2, k + around + 1);
            }
    }

    // ---- the borders ----

    private Vector3 OnFloor(Vector3 feet, float along, float across, float lift) => feet + forward * along + side * across + Vector3.up * lift;

    private void AddStroke(Vector2[] control, float[] half, int steps = 6)
    {
        // A smooth curve through the control points.
        var points = new List<Vector2>();
        var widths = new List<float>();
        for (int i = 0; i < control.Length - 1; i++)
        {
            Vector2 a = control[Mathf.Max(0, i - 1)], b = control[i], c = control[i + 1], d = control[Mathf.Min(control.Length - 1, i + 2)];
            for (int s = 0; s < steps; s++)
            {
                float t = s / (float)steps, t2 = t * t, t3 = t2 * t;
                points.Add(.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t2 + (3f * b - 3f * c + d - a) * t3));
                widths.Add(Mathf.Lerp(half[i], half[i + 1], t));
            }
        }
        points.Add(control[control.Length - 1]);
        widths.Add(half[half.Length - 1]);
        border.Add(new Stroke { Points = points.ToArray(), Half = widths.ToArray(), Seed = border.Count * 37 });
    }

    // One side of the ornament; the other side mirrors it. x = metres ahead, y = metres inward from the edge of the hit.
    private void BuildBorder()
    {
        // The line itself: swells and thins gently.
        float[] at = { 0f, 1.2f, 3.3f, 5.2f, 7.3f, 9.4f };
        float[] thick = { .01f, .06f, .04f, .07f, .045f, .075f };
        var rail = new Vector2[at.Length];
        for (int i = 0; i < at.Length; i++) rail[i] = new Vector2(at[i], .06f);
        AddStroke(rail, thick, 8);
        // Three curls, turned in, out and in, larger toward the far end.
        Curl(2.4f, .55f, 1f);
        Curl(5.0f, .65f, -.75f);
        Curl(7.6f, .8f, 1f);
        // The far end hooks back: where the strike ends.
        AddStroke(new[] { new Vector2(9.2f, .06f), new Vector2(9.8f, .14f), new Vector2(9.96f, .45f), new Vector2(9.7f, .68f), new Vector2(9.44f, .54f) }, new[] { .07f, .08f, .06f, .035f, .003f });
    }

    // One curl off the line: `size` metres, `way` 1 inward, negative outward.
    private void Curl(float z, float size, float way)
    {
        float s = size, w = Mathf.Abs(way);
        AddStroke(new[] { new Vector2(z - 1.2f * s, .06f), new Vector2(z - .35f * s, .06f + .16f * s * way), new Vector2(z + .2f * s, .06f + .48f * s * way),
                new Vector2(z - .08f * s, .06f + .7f * s * way), new Vector2(z - .3f * s, .06f + .52f * s * way) },
            new[] { .01f, .06f * w, .065f * w, .045f * w, .003f });
    }

    // How far along the rectangle the light has come, 0..1.
    private float Front(float age) => Mathf.Pow(Mathf.InverseLerp(.2f, flashAt, age), 1.15f);

    private Color Light(float metres, float age)
    {
        float charge = Charge(age);
        float front = Front(age) * BaseLength;
        float lit = Mathf.Clamp01((front - metres) / .5f + .5f);
        float crest = lit * (1f - Mathf.Clamp01((front - metres) / 1.3f)) * (age < flashAt ? 1f : 0f);
        // Water colours all along; white only where the light is running (and for a moment at the blow).
        Color on = Color.Lerp(Color.Lerp(Deep, Aqua, .6f + .4f * charge), Foam, charge * .3f);
        Color color = Color.Lerp(Fade(Deep, .5f), Fade(on, .85f + .15f * charge), lit);
        color = Color.Lerp(color, Fade(White, 1f), crest);
        if (age >= flashAt && age < hitAt)
        {
            float beat = .5f + .5f * Mathf.Cos((age - flashAt) * Mathf.PI * 2f / .14f);
            color = Color.Lerp(color, Fade(Foam, 1f), .55f * beat);
        }
        color.a *= Ease(0f, .2f, age) * (1f - .35f * Quiet(age));
        return color;
    }

    private void Border(float age, Vector3 feet)
    {
        float since = age - hitAt;
        float broken = since < 0f ? 0f : Ease(.08f, duration - hitAt - .03f, since);
        if (broken >= 1f) return;
        float wide = width / 3f;
        // A little inside the sides of the hit.
        float half = width * .5f - .22f * wide;
        float flare = since < 0f ? 0f : 1f - Ease(.04f, .22f, since);
        // A wider deep water under every line first (it reads on a light floor too), then the light itself.
        for (int layer = 0; layer < 3; layer++)
        for (int flank = -1; flank <= 1; flank += 2)
            foreach (var stroke in border)
            {
                int before = -1;
                float run = 0f;
                for (int i = 0; i < stroke.Points.Length; i++)
                {
                    Vector2 a = stroke.Points[i];
                    Vector2 prior = stroke.Points[Mathf.Max(0, i - 1)], next = stroke.Points[Mathf.Min(stroke.Points.Length - 1, i + 1)];
                    run += Vector2.Distance(prior, a);
                    // The water ripples along the line.
                    float ripple = Mathf.Sin(a.x * 4.2f - age * 7f + stroke.Seed) * .03f;
                    Vector3 at = OnFloor(feet, a.x * stretch, flank * (half - (a.y + ripple) * wide), layer == 0 ? .028f : layer == 1 ? .036f : .042f);
                    Vector3 tangent = OnFloor(feet, next.x * stretch, flank * (half - next.y * wide), 0f) - OnFloor(feet, prior.x * stretch, flank * (half - prior.y * wide), 0f);
                    Vector3 across = Vector3.Cross(Vector3.up, tangent).normalized;
                    float thick = wide * (stroke.Half[i] * (layer == 0 ? 4.4f : layer == 1 ? 2.8f : 1.1f) + (layer == 0 ? .05f : layer == 1 ? .006f : 0f)) * (1f + .35f * flare);
                    Color color = Light(a.x, age);
                    if (since >= 0f) color = Color.Lerp(color, Fade(White, 1f), flare * .85f);
                    if (layer == 0) color = Fade(Color.Lerp(Abyss, Deep, .5f), color.a * .8f);
                    if (layer == 2) color = Fade(Color.Lerp(color, Fade(Foam, 1f), .6f), color.a);
                    // It dissolves away, it does not go pale in one piece.
                    color.a *= 1f - broken;
                    int now = floor.Vertex(at - across * thick, new Vector2(run, 0f), color);
                    floor.Vertex(at + across * thick, new Vector2(run, 1f), color);
                    if (before >= 0) floor.Quad(before, before + 1, now + 1, now);
                    before = now;
                }
            }
    }

    // Light standing off the borders where it has run: soft glows along them and motes rising.
    private void BorderAir(float age, Vector3 feet, Vector3 right, Vector3 up)
    {
        if (age >= hitAt) return;
        float lit = Front(age) * length, charge = Charge(age);
        float at = width * .5f - .22f * width / 3f;
        for (int flank = -1; flank <= 1; flank += 2)
        {
            if (lit > .3f)
            {
                path.Clear();
                for (int i = 0; i < 16; i++) path.Add(OnFloor(feet, lit * i / 15f, flank * at, .015f));
                floor.Ribbon(path, u => (.28f + .08f * Mathf.Sin(u * 9f - age * 5f)) * scale * (.4f + .6f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .9f + .05f))),
                    u => Fade(Color.Lerp(Aqua, Teal, .5f + .5f * Mathf.Sin(u * 7f - age * 4f)), .22f + .2f * charge), Vector3.down);
            }
            for (int i = 0; i < 22; i++)
            {
                int seed = i * 2 + flank + 5;
                float along = Hash(seed) * length;
                if (along > lit) continue;
                float q = Mathf.Repeat(age * (.8f + .7f * Hash(seed + 1)) + Hash(seed + 2), 1f);
                Vector3 mote = OnFloor(feet, along, flank * (at + (Hash(seed + 3) - .5f) * .4f * scale), .05f + q * (.5f + .6f * charge) * scale);
                glow.Sprite(mote, (.05f + .07f * Hash(seed + 4)) * scale, Fade(Color.Lerp(Teal, White, Hash(seed + 6)), Mathf.Sin(Mathf.PI * q)), right, up);
            }
        }
    }

    // ---- the slam ----

    // The path of the prongs and the ball as it comes down: a short band of water behind them, gone quickly.
    private void SlamEdge(float age, Vector3 feet)
    {
        if (age < SlamFrom) return;
        float fade = 1f - Ease(hitAt, hitAt + .16f, age);
        if (fade <= 0f) return;
        float until = Mathf.Min(age, hitAt);
        const int sections = 24;
        Vector3 pivot = Hand(until, feet);
        float from = Lean(SlamFrom - .001f), to = Lean(until);
        float reach = TridentLength + .1f * scale + Size(SlamFrom) * .7f;
        int before = -1;
        for (int i = 0; i <= sections; i++)
        {
            float u = i / (float)sections;
            Vector3 way = Way(Mathf.Lerp(from, to, u));
            Color color = Fade(Color.Lerp(Deep, Foam, u), fade * u);

            int now = slash.Vertex(pivot + way * (reach * Mathf.Lerp(.85f, .45f, u)), new Vector2(u, 0f), color);
            slash.Vertex(pivot + way * (reach * 1.15f), new Vector2(u, 1f), color);
            if (before >= 0) slash.Quad(before, before + 1, now + 1, now);
            before = now;
        }
    }

    private void Impact(float since, Vector3 feet, Vector3 view, Vector3 right, Vector3 up)
    {
        // The column came down along the whole rectangle: its light lies there from where the ball lands to the far edge.
        float from = Mathf.Min(length * .92f, Vector3.Dot(Core(hitAt, feet) - feet, forward));
        float run = length;
        float beam = 1f - Ease(.1f, .36f, since);
        if (beam > 0f)
        {
            Spear(feet, from, run, 1.25f * scale * beam, Fade(Abyss, .75f * beam), .045f);
            Spear(feet, from, run, .75f * scale * beam, Fade(Aqua, beam), .05f);
            Spear(feet, from, run, .38f * scale * beam, Fade(White, beam), .07f);
            Spear(feet, from, run, .2f * scale * beam, Fade(White, beam), .075f);
        }
        float flash = 1f - Ease(0f, .16f, since);
        if (flash > 0f)
        {
            Vector3 at = OnFloor(feet, from, 0f, .5f * scale);
            float grown = 1f - flash;
            bloom.Sprite(at, (1.6f + 2.6f * grown) * scale, Fade(Aqua, flash), right, up);
            bloom.Sprite(at, (.8f + 1.2f * grown) * scale, Fade(White, flash), right, up);
            Turned(flare, at, (1.8f + 2.4f * grown) * scale, Fade(White, flash), right, up, since * 4f);
            halo.Sprite(OnFloor(feet, from, 0f, .02f), (2f + 3f * grown) * scale, Fade(Foam, flash * .8f), side, forward);
        }
        // One short flash over the whole strike (no distortion).
        float white = 1f - Mathf.Clamp01(since / .07f);
        if (white > 0f) bloom.Sprite(OnFloor(feet, length * .5f, 0f, .06f), 1f, Fade(Color.Lerp(Foam, White, .6f), white * .7f), side * (width * .65f), forward * (length * .58f));
        Wake(since, feet, from);
        // Splashes thrown where it lands and along the strike, each one of four shapes.
        for (int i = 0; i < 11; i++)
        {
            float u = Hash(i * 5 + 3);
            float local = since - u * .12f;
            float p = local / (.3f + .2f * Hash(i + 7));
            if (local <= 0f || p >= 1f) continue;
            Vector3 at = OnFloor(feet, Mathf.Lerp(from * .6f, length, u), (Hash(i + 2) - .5f) * width * .8f, (.25f + 1.4f * Hash(i + 9) * p) * scale);
            Burst(at, (.7f + .8f * Hash(i + 4)) * scale * (.5f + .8f * p), Fade(Color.Lerp(i % 2 == 0 ? Foam : Teal, Aqua, p), 1f - p * p), right, up, i);
        }
        Waves(since, feet, right, up);
    }

    // What the blow leaves: the strike's line wet and shining, with threads of foam on it, fading to the end of the strike.
    private void Wake(float since, Vector3 feet, float from)
    {
        float left = Ease(.06f, .2f, since) * (1f - Ease(.25f, duration - hitAt, since));
        if (left <= 0f) return;
        float near = from * .7f;
        path.Clear();
        for (int i = 0; i < 24; i++) path.Add(OnFloor(feet, Mathf.Lerp(near, length * .98f, i / 23f), 0f, .02f));
        floor.Ribbon(path, u => width * .3f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .9f + .05f)) * (1f + .12f * Mathf.Sin(u * 17f)),
            u => Fade(Color.Lerp(Aqua, Deep, u), left * .45f), Vector3.down);
        for (int k = 0; k < 7; k++)
        {
            float off = (Hash(k * 3 + 1) - .5f) * width * .55f;
            float a = Hash(k * 5 + 2) * .6f, b = Mathf.Min(1f, a + .25f + .3f * Hash(k + 8));
            path.Clear();
            for (int i = 0; i < 12; i++)
            {
                float u = Mathf.Lerp(a, b, i / 11f);
                path.Add(OnFloor(feet, Mathf.Lerp(near, length, u), off + Mathf.Sin(u * 11f + k * 2f + since * 2f) * .12f * scale, .035f));
            }
            water.Strand(path, (.05f + .04f * Hash(k + 4)) * scale, left * (.6f + .4f * Hash(k + 6)), Vector3.down);
        }
    }

    // One of the four splashes of the splash sheet, facing the camera.
    private void Burst(Vector3 at, float size, Color color, Vector3 right, Vector3 up, int which)
    {
        float u = (which & 1) * .5f, v = (which >> 1 & 1) * .5f;
        int a = splash.Vertex(at - right * size - up * size, new Vector2(u, v), color);
        int b = splash.Vertex(at - right * size + up * size, new Vector2(u, v + .5f), color);
        int c = splash.Vertex(at + right * size + up * size, new Vector2(u + .5f, v + .5f), color);
        int d = splash.Vertex(at + right * size - up * size, new Vector2(u + .5f, v), color);
        splash.Quad(a, b, c, d);
    }

    // A pointed band of light on the floor.
    private void Spear(Vector3 feet, float from, float to, float half, Color color, float lift)
    {
        const int sections = 16;
        int before = -1;
        for (int i = 0; i <= sections; i++)
        {
            float u = i / (float)sections;
            float wide = half * Mathf.Sin(Mathf.PI * Mathf.Clamp(u * .82f + .09f, 0f, 1f)) * (1f - u * u * u * .6f);
            float along = Mathf.Lerp(from, to, u);
            int now = column.Vertex(OnFloor(feet, along, -wide, lift), new Vector2(0f, along / (4f * scale)), color);
            column.Vertex(OnFloor(feet, along, wide, lift), new Vector2(.5f, along / (4f * scale)), color);
            if (before >= 0) column.Quad(before, before + 1, now + 1, now);
            before = now;
        }
    }

    // The borders rise into two waves that curl out to the sides, near to far, and dissolve. They keep within a short way outside the rectangle, so the sides do not look struck.
    private void Waves(float since, Vector3 feet, Vector3 right, Vector3 up)
    {
        const int sections = 44, rows = 7;
        const float life = .5f;
        float half = width * .5f;
        var colors = new[] { Deep, Aqua, Aqua, Foam, White, Foam, Aqua };
        for (int flank = -1; flank <= 1; flank += 2)
        for (int sheet = 0; sheet < 2; sheet++)
        {
            int first = -1;
            float late = sheet == 0 ? 0f : .035f;
            for (int j = 0; j <= sections; j++)
            {
                float u = j / (float)sections;
                float p = Mathf.Clamp01((since - late - u * .15f) / life);
                float whole = since - late - u * .15f <= 0f ? 0f : 1f - Ease(.5f, 1f, p);
                // Low and thin where it begins and ends.
                float ends = Mathf.SmoothStep(0f, 1f, u / .08f) * Mathf.SmoothStep(0f, 1f, (1f - u) / .06f);
                for (int row = 0; row < rows; row++)
                {
                    Vector3 point = WavePoint(feet, u, flank, half, p, row, ends);
                    Color color = colors[row];
                    // The first sheet is the darker body, a little taller and further out; the second the lit water in front of it.
                    if (sheet == 0)
                    {
                        point += side * (flank * .16f * scale);
                        point.y = feet.y + (point.y - feet.y) * 1.3f;
                        color = Color.Lerp(Abyss, color, .35f);
                    }
                    else point.y = feet.y + (point.y - feet.y) * .82f;
                    int k = waves.Vertex(point, new Vector2(u * length / (4f * scale) + (flank > 0 ? .5f : 0f) + sheet * .37f, row / (rows - 1f)),
                        Fade(color, whole * Mathf.Lerp(.4f, 1f, ends)));
                    if (first < 0) first = k;
                }
            }
            for (int j = 0; j < sections; j++)
                for (int row = 0; row < rows - 1; row++)
                {
                    int k = first + j * rows + row;
                    waves.Quad(k, k + rows, k + rows + 1, k + 1);
                }
            if (sheet == 0) continue;
            // Mist rolling out from the foot, and splashes breaking off the crest.
            for (int i = 0; i < 10; i++)
            {
                int seed = i * 3 + flank + 7;
                float u = (i + Hash(seed)) / 10f;
                float local = since - u * .15f - .04f;
                float p = local / (.4f + .15f * Hash(seed + 1));
                if (local <= 0f || p >= 1f) continue;
                if (i % 3 == 1)
                {
                    Vector3 crest = WavePoint(feet, u, flank, half, Mathf.Clamp01((since - u * .15f) / life), 4, 1f) + side * (flank * .5f * p * scale) + Vector3.up * (.5f * p * scale);
                    Burst(crest, (.6f + .6f * Hash(seed + 4)) * scale, Fade(Color.Lerp(White, Foam, p), 1f - p), right, up, seed);
                }
            }
            // Water spilled out along its foot, as one soft band.
            path.Clear();
            for (int j = 0; j < 24; j++)
            {
                float u = j / 23f;
                float p = Mathf.Clamp01((since - u * .15f - .04f) / .55f);
                path.Add(OnFloor(feet, Mathf.Lerp(.3f * scale, length * .99f, u), flank * (half + (.15f + .55f * p) * scale), .025f));
            }
            floor.Ribbon(path, u =>
                {
                    float p = Mathf.Clamp01((since - u * .15f - .04f) / .55f);
                    return (.22f + .1f * Mathf.Sin(u * 23f + flank)) * scale * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .92f + .04f)) * (.4f + .8f * p);
                },
                u =>
                {
                    float p = Mathf.Clamp01((since - u * .15f - .04f) / .55f);
                    return Fade(Color.Lerp(Foam, Aqua, p), .4f * Mathf.Sin(Mathf.PI * Mathf.Sqrt(p)));
                }, Vector3.down);
            // Spray off the crest.
            for (int i = 0; i < 26; i++)
            {
                int seed = i * 2 + flank + 9;
                float u = (i + Hash(seed)) / 26f;
                float local = since - u * .15f - .06f;
                float p = local / (.28f + .15f * Hash(seed + 1));
                if (local <= 0f || p >= 1f) continue;
                Vector3 crest = WavePoint(feet, u, flank, half, Mathf.Clamp01((since - u * .15f) / life), 4, 1f);
                Vector3 at = crest + (side * (flank * (.5f + .6f * Hash(seed + 2))) + Vector3.up * (.9f + Hash(seed + 3)) + forward * (Hash(seed + 4) - .3f)) * (local * 1.8f * scale)
                    - Vector3.up * (local * local * 5f * scale);
                glow.Sprite(at, (.07f + .1f * Hash(seed + 5)) * scale * (1f - .5f * p), Fade(Color.Lerp(Foam, White, Hash(seed + 6)), 1f - p * p), right, up);
            }
        }
    }

    // One point of the wave's cross-section: base, face, crest and the lip curling over, at its share p of its life.
    private Vector3 WavePoint(Vector3 feet, float u, int flank, float half, float p, int row, float ends)
    {
        float along = Mathf.Lerp(.3f * scale, length * .99f, u);
        // A swell that rolls: two slow waves along the side, never a row of equal teeth.
        float roll = .5f + .5f * Mathf.Sin(u * 13f + flank * 1.7f - p * 3f);
        float lump = .5f + .5f * Mathf.Sin(u * 29f + flank * .6f + p * 4f);
        float peak = (.85f + .65f * u) * scale * (.6f + .3f * roll + .1f * lump) * ends;
        float rise = 1f - Mathf.Pow(1f - Mathf.Clamp01(p / .32f), 3f), collapse = Ease(.4f, 1f, p);
        float h = peak * rise * (1f - .8f * collapse);
        float front = half - .35f * scale + .45f * scale * Ease(0f, .7f, p);
        Vector2 at = row switch
        {
            0 => new Vector2(front - .7f * h - .2f * scale, 0f),
            1 => new Vector2(front - .3f * h, .28f * h),
            2 => new Vector2(front - .08f * h, .66f * h),
            3 => new Vector2(front + .12f * h, .92f * h),
            4 => new Vector2(front + .36f * h, h),
            5 => new Vector2(front + .54f * h, (.86f - .25f * collapse) * h),
            _ => new Vector2(front + .52f * h, (.58f - .4f * collapse) * h),
        };
        return OnFloor(feet, along, flank * at.x, .03f + at.y);
    }

    // ---- the camera ----

    // Where the camera goes, as a change of its offset from her: out and ahead for the whole charge, then on with the slam.
    private Vector3 ChargeShot(Vector3 from) => from * (1f + .7f * Mathf.Min(1.4f, stretch)) + forward * (3.4f * stretch) + Vector3.up * (1.9f * scale);
    private Vector3 SlamShot(Vector3 from) => from * (1f + .6f * Mathf.Min(1.4f, stretch)) + forward * (4.5f * stretch) + Vector3.up * (.6f * scale);
    private const float DrawBack = .4f, HoldAfter = .38f, Return = .6f;

#if UNITY_EDITOR
    // The same path for the Edit Mode preview (the game asks the camera service for it).
    internal Vector3 Framing(float age, Vector3 from)
    {
        Vector3 offset = Vector3.Lerp(from, ChargeShot(from), Ease(0f, DrawBack, age));
        if (age > SlamFrom) { float p = Mathf.Clamp01((age - SlamFrom) / SlamSeconds); offset = Vector3.Lerp(offset, SlamShot(from), p * p); }
        return Vector3.Lerp(offset, from, Ease(hitAt + HoldAfter, hitAt + HoldAfter + Return, age));
    }
#endif

    private bool Crossed(float age, bool seeking, float at) => !seeking && previousAge < at && age >= at && Application.isPlaying;

    private void Camera(float age, bool seeking, Camera camera)
    {
        // One sequence, asked once at the start: draw back and look ahead, hold, run with the slam, blend home.
        if (!asked && camera != null && Application.isPlaying && age < DrawBack)
        {
            asked = true;
            Vector3 from = camera.transform.position - owner.position, euler = camera.transform.eulerAngles;
            euler.y = 0f; euler.z = 0f;
            cinematic = PNCameraServices.Current.RequestCinematicSequence(owner, "gura.tide_slam", new PNCinematicSequence(new[]
            {
                PNCinematicShot.Follow(owner, ChargeShot(from), euler, duration: SlamFrom, blendIn: DrawBack),
                PNCinematicShot.Follow(owner, SlamShot(from), euler, duration: hitAt - SlamFrom + HoldAfter, blendIn: SlamSeconds, blendOut: Return, easeIn: PNCameraEase.EaseIn),
            }));
        }
        // A tremble that grows with the power, then the blow.
        if (Crossed(age, seeking, ChargeFrom))
            rumble = PNCameraServices.Current.RequestShake(owner.gameObject, "gura.tide_charge",
                new PNShakeSpec(.035f, 22f, hitAt - ChargeFrom - .1f, .06f, flashAt - ChargeFrom, PNShakeShape.Rumble));
        if (Crossed(age, seeking, hitAt))
            shake = PNCameraServices.Current.RequestShake(owner.gameObject, "gura.tide_hit",
                new PNShakeSpec(.16f, 22f, .38f, .28f, 0f, PNShakeShape.Recoil, .68f, 1f, .12f, 7f, PNShakeFalloff.Quadratic));
    }

    private void DropCamera()
    {
        cinematic?.Dispose();
        rumble?.Dispose();
        shake?.Dispose();
        cinematic = rumble = shake = null;
        asked = false;
    }

    internal void Hide()
    {
        DropCamera();
        previousAge = float.PositiveInfinity;
        water.Hide();
        trident.Hide();
        foreach (var layer in layers) layer.Hide();
    }

    public void Dispose()
    {
        DropCamera();
        water.Dispose();
        trident.Dispose();
        foreach (var layer in layers) layer.Dispose();
    }
}
#endif
