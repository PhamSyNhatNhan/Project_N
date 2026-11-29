#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

// EN: The picture of Gura's Burst finisher (attack beat 5 and the chain's last milestone; Docs/GuraCharacter.md). Greybox: the floor shows the rectangle that will be hit and fills a third per step,
//     the trident she raises grows in three steps wrapped in water, a flash marks the last moment a Dash can take it back, then it comes down in a vertical arc, the floor splits along the whole length
//     and two walls of water stand up and fall. View only: the hit, the held Burst timer and the Dash rule belong to the Action. Everything is drawn from the Action's age. The camera (her own player's
//     view: the camera decides that) leans in, draws back with the trident, runs with the slam and returns.
// VI: Hinh don ket Burst (ban tho): san bao vung trung, dinh ba phinh ba nac, chop o moc het huy duoc bang Dash, dap xuong thi san che doi va hai tuong nuoc dung len roi do.
internal sealed class PNGuraTideSlam : IDisposable
{
    // The numbers below are drawn for the 10 m rectangle; a longer one (melee_scale) scales all of them.
    private const float BaseLength = 10f, SmallBlade = .86f, StepGrow = .16f, SlamSeconds = .15f, WallHeight = 1.15f;
    // The hands sit this share of the drawn length above the butt, so a grown trident does not run into the floor.
    private const float HandAt = .2f;
    private static readonly float[] StepAt = { .3f, .7f, 1.1f };
    private static readonly float[] StepBlade = { 1.6f, 2.9f, 4.4f };
    private static readonly Color Deep = new(.025f, .30f, .68f);
    private static readonly Color Aqua = new(.055f, .65f, .94f);
    private static readonly Color Foam = new(.54f, .94f, 1f);
    private static readonly Color White = new(.93f, 1f, 1f);

    private readonly Transform owner;
    private readonly Vector3 forward, side;
    private readonly float width, length, hitAt, flashAt, duration, scale;
    private readonly PNGuraWaterFx floor, water;
    private readonly PNGuraAttackWeapon trident;
    private readonly List<Vector3> path = new(16);
    private IPNCameraHandle cinematic, shake;
    private float previousAge = float.PositiveInfinity;
    private bool asked;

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
        scale = length / BaseLength;
        floor = new PNGuraWaterFx(owner, "Gura tide slam floor", 3010);
        water = new PNGuraWaterFx(owner, "Gura tide slam water");
        trident = new PNGuraAttackWeapon(owner, "Gura tide slam trident");
    }

    private float SlamFrom => hitAt - SlamSeconds;

    internal void Draw(float age, bool seeking, Vector3 feet)
    {
        var camera = PNViewCamera.Current;
        Vector3 view = camera != null ? camera.transform.forward : Vector3.forward;

        Camera(age, seeking, camera);

        floor.Begin();
        water.Begin();
        var pose = Blade(age, feet, view);
        Floor(age, feet);
        DrawTrident(age, pose, view);
        if (age >= StepAt[0] && age < flashAt) DrawIn(age, feet, pose, view);
        if (age >= SlamFrom) SlamTrail(age, feet, view);
        if (age >= hitAt) Impact(age - hitAt, feet, view);
        floor.Draw();
        water.Draw();
        previousAge = age;
    }

    // ---- the trident ----

    private float BladeLength(float age)
    {
        float size = SmallBlade;
        for (int i = 0; i < StepAt.Length; i++)
        {
            float p = Mathf.Clamp01((age - StepAt[i]) / StepGrow);
            if (p <= 0f) break;
            // Jumps past its size and settles.
            float back = p - 1f;
            float eased = 1f + back * back * (2.7f * back + 1.7f);
            size = Mathf.LerpUnclamped(size, StepBlade[i] * scale, eased);
        }
        float shrink = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hitAt + .18f, hitAt + .45f, age));
        return Mathf.Lerp(size, SmallBlade, shrink);
    }

    // Angle from straight up, positive toward the way she strikes.
    private float Lean(float age, float blade)
    {
        const float held = 65f, raised = -14f;
        float down = 90f + Mathf.Asin(Mathf.Clamp01(.3f / Mathf.Max(.3f, blade * (1f + HandAt)))) * Mathf.Rad2Deg;
        if (age < StepAt[0]) return Mathf.Lerp(held, raised, Mathf.SmoothStep(0f, 1f, age / StepAt[0]));
        if (age < SlamFrom) return raised - 6f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(flashAt, SlamFrom, age));
        float p = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
        return Mathf.Lerp(raised - 6f, down, p * p);
    }

    private Vector3 Way(float lean)
    {
        float radians = lean * Mathf.Deg2Rad;
        return Vector3.up * Mathf.Cos(radians) + forward * Mathf.Sin(radians);
    }

    private Vector3 Grip(float age, Vector3 feet)
    {
        float down = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
        return feet + Vector3.up * Mathf.Lerp(.6f, .4f, down) + forward * Mathf.Lerp(.05f, .45f, down) + Way(Lean(age, BladeLength(age))) * (BladeLength(age) * HandAt);
    }

    private PNGuraAttackWeapon.Pose Blade(float age, Vector3 feet, Vector3 view)
    {
        float blade = BladeLength(age);
        Vector3 axis = Way(Lean(age, blade));
        // Raised, the prongs face the camera; coming down they spread across the rectangle.
        Vector3 facing = Vector3.Cross(view, axis);
        facing = facing.sqrMagnitude < 1e-6f ? side : facing.normalized;
        if (Vector3.Dot(facing, side) < 0f) facing = -facing;
        float down = Mathf.Clamp01((age - SlamFrom) / SlamSeconds);
        Vector3 across = Vector3.ProjectOnPlane(Vector3.Slerp(facing, side, down), axis).normalized;
        Vector3 grip = Grip(age, feet);
        if (age >= flashAt && age < SlamFrom) grip += across * (Mathf.Sin(age * 95f) * .018f * scale);
        // Grown evenly, so the giant one is the same trident as hers.
        return new PNGuraAttackWeapon.Pose(grip, axis, across, blade, blade * PNGuraAttackWeapon.Pose.ModelWidth, 0f, PNGuraAttackWeapon.Pose.ModelHead);
    }

    private void DrawTrident(float age, in PNGuraAttackWeapon.Pose pose, Vector3 view)
    {
        // Whole or gone: a part-faded solid reads as a black shape.
        bool held = age < duration - .08f;
        trident.Draw(pose, held ? 1f : 0f);
        float wrap = Mathf.Clamp01((age - .1f) / .3f) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hitAt + .1f, hitAt + .4f, age)));
        if (wrap <= 0f) return;
        water.TridentStream(pose, age, pose.Length * .9f, wrap);
        // Two ribbons winding up the shaft.
        Vector3 normal = Vector3.Cross(pose.Axis, pose.Across).normalized;
        for (int k = 0; k < 2; k++)
        {
            path.Clear();
            for (int i = 0; i < 14; i++)
            {
                float u = i / 13f;
                float turn = u * 8f - age * 11f + k * Mathf.PI;
                float reach = pose.Width * Mathf.Lerp(.2f, .48f, u);
                path.Add(pose.At(Mathf.Lerp(.05f, .95f, u)) + (pose.Across * Mathf.Cos(turn) + normal * Mathf.Sin(turn)) * reach);
            }
            water.Strand(path, .028f * pose.Length * .5f + .03f, .85f * wrap, view);
        }
        float flash = Flash(age);
        if (flash > 0f)
        {
            water.Streak(pose.Grip, pose.At(1.04f), pose.Width * .5f, flash, view);
            water.Streak(pose.At(1.04f), pose.Grip, pose.Width * .22f, flash, view);
        }
    }

    // The last moment of the Dash cut: bright, then it stays lit until the blow.
    private float Flash(float age) => age < flashAt || age >= hitAt ? 0f : Mathf.Max(.35f, 1f - (age - flashAt) / .2f);

    // Water of the rectangle drawn back to the prongs while she charges.
    private void DrawIn(float age, Vector3 feet, in PNGuraAttackWeapon.Pose pose, Vector3 view)
    {
        float reached = length * Filled(age);
        if (reached <= .2f) return;
        Vector3 tip = pose.At(.95f);
        for (int i = 0; i < 12; i++)
        {
            float seed = Mathf.Repeat(i * .618034f + .15f, 1f), other = Mathf.Repeat(i * .414214f + .28f, 1f);
            float q = Mathf.Repeat(age * 1.7f + seed, 1f);
            Vector3 from = feet + forward * (reached * Mathf.Lerp(.08f, 1f, other)) + side * ((seed - .5f) * width) + Vector3.up * .05f;
            Vector3 mid = Vector3.Lerp(from, tip, .45f) + Vector3.up * (pose.Length * .22f);
            float head = q * q, tail = Mathf.Max(0f, head - .3f);
            if (head - tail < .04f) continue;
            path.Clear();
            for (int j = 0; j < 12; j++)
            {
                float u = Mathf.Lerp(tail, head, j / 11f);
                path.Add(Vector3.Lerp(Vector3.Lerp(from, mid, u), Vector3.Lerp(mid, tip, u), u));
            }
            water.Strand(path, .06f * scale, .8f * Mathf.Sin(Mathf.PI * q), view);
        }
    }

    // ---- the floor ----

    // How much of the rectangle is full (0..1): a third at each step.
    private float Filled(float age)
    {
        float filled = 0f;
        for (int i = 0; i < StepAt.Length; i++) filled += Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - StepAt[i]) / .18f)) / StepAt.Length;
        return filled;
    }

    private Vector3 OnFloor(Vector3 feet, float along, float across, float lift) => feet + forward * along + side * across + Vector3.up * lift;

    // A flat rectangle on the floor between `from` and `to` metres ahead, `left`..`right` metres across.
    private void Flat(Vector3 feet, float from, float to, float left, float right, float lift, Color near, Color far)
        => floor.Panel(OnFloor(feet, from, left, lift), OnFloor(feet, from, right, lift), OnFloor(feet, to, right, lift), OnFloor(feet, to, left, lift), near, far);

    private static Color Fade(Color color, float alpha) { color.a = Mathf.Clamp01(alpha); return color; }

    private void Floor(float age, Vector3 feet)
    {
        float half = width * .5f;
        float shown = Mathf.Clamp01(age / .22f) * (1f - Mathf.Clamp01((age - hitAt) / .16f));
        if (shown > 0f)
        {
            float flash = Flash(age);
            Color edge = Color.Lerp(Aqua, White, flash);
            float alpha = shown * Mathf.Lerp(.7f, 1f, flash), thick = (.07f + .07f * flash) * scale;
            Flat(feet, 0f, length, -half, -half + thick, .04f, Fade(edge, alpha), Fade(edge, alpha));
            Flat(feet, 0f, length, half - thick, half, .04f, Fade(edge, alpha), Fade(edge, alpha));
            Flat(feet, 0f, thick, -half, half, .04f, Fade(edge, alpha), Fade(edge, alpha));
            Flat(feet, length - thick, length, -half, half, .04f, Fade(edge, alpha), Fade(edge, alpha));

            float reached = length * Filled(age);
            if (reached > .05f)
            {
                Flat(feet, 0f, reached, -half, half, .032f, Fade(Deep, .16f * shown), Fade(Deep, .38f * shown));
                // The front of the water.
                Flat(feet, Mathf.Max(0f, reached - .45f * scale), reached, -half, half, .036f, Fade(Aqua, 0f), Fade(Foam, .75f * shown));
                // Lines of water running back to her.
                for (int i = 0; i < 5; i++)
                {
                    float run = Mathf.Repeat(1f - age * .9f - i * .2f, 1f) * reached;
                    Flat(feet, run, Mathf.Min(reached, run + .1f * scale), -half * .9f, half * .9f, .038f, Fade(Foam, 0f), Fade(Foam, .35f * shown));
                }
            }
        }
        if (age < StepAt[0] + .1f)
        {
            float p = Mathf.Clamp01(age / StepAt[0]);
            floor.Ripple(feet + Vector3.up * .045f, Mathf.Lerp(2.2f, .35f, p * p) * scale, .1f, Mathf.Clamp01(p * 3f));
        }
        float wet = Mathf.Clamp01((age - hitAt) / .08f) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hitAt + .25f, duration, age)));
        if (wet > 0f) Flat(feet, 0f, length, -half, half, .028f, Fade(new Color(.004f, .03f, .12f), .45f * wet), Fade(new Color(.004f, .03f, .12f), .45f * wet));
    }

    // ---- the slam ----

    // The water left in the air along the path of the prongs: a flat fan in the vertical plane.
    private void SlamTrail(float age, Vector3 feet, Vector3 view)
    {
        float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hitAt, hitAt + .12f, age));
        if (fade <= 0f) return;
        float until = Mathf.Min(age, hitAt);
        const int sections = 22;
        float blade = BladeLength(until);
        Vector3 pivot = Grip(until, feet);
        float from = Lean(SlamFrom, blade), to = Lean(until, blade);
        for (int i = 0; i < sections; i++)
        {
            float a = i / (float)sections, b = (i + 1f) / sections;
            Vector3 one = Way(Mathf.Lerp(from, to, a)), two = Way(Mathf.Lerp(from, to, b));
            water.Panel(pivot + one * (blade * .72f), pivot + one * (blade * 1.02f), pivot + two * (blade * 1.02f), pivot + two * (blade * .72f),
                Fade(Color.Lerp(Deep, Aqua, a), .38f * a * fade), Fade(Color.Lerp(Deep, Aqua, b), .38f * b * fade));
            water.Panel(pivot + one * (blade * .97f), pivot + one * (blade * 1.03f), pivot + two * (blade * 1.03f), pivot + two * (blade * .97f),
                Fade(White, .85f * a * a * fade), Fade(White, .85f * b * b * fade));
        }
    }

    private void Impact(float since, Vector3 feet, Vector3 view)
    {
        float half = width * .5f;
        // The split: a bright line from her feet to the far end.
        float run = length * (1f - Mathf.Pow(1f - Mathf.Clamp01(since / .06f), 2f));
        float line = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.1f, .42f, since));
        if (line > 0f)
        {
            float wide = Mathf.Lerp(.25f, .75f, Mathf.Clamp01(since / .2f)) * scale;
            Flat(feet, 0f, run, -wide, wide, .06f, Fade(Aqua, .55f * line), Fade(Aqua, .75f * line));
            Flat(feet, 0f, run, -wide * .35f, wide * .35f, .065f, Fade(White, line), Fade(White, line));
        }
        Walls(since, feet, half, view);
        Vector3 far = feet + forward * (length - .6f * scale) + Vector3.up * .03f;
        float burst = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.2f, .5f, since));
        if (burst > 0f)
        {
            float open = 1f - Mathf.Pow(1f - Mathf.Clamp01(since / .16f), 3f);
            water.Crown(far, Mathf.Lerp(.4f, half * 1.1f, open), 1.7f * scale * Mathf.Sin(Mathf.PI * Mathf.Lerp(.15f, 1f, Mathf.Clamp01(since / .45f))), since, burst);
            water.Ripple(far + Vector3.up * .02f, Mathf.Lerp(.3f, half * 1.5f, open), .16f, burst);
        }
    }

    // The two walls on the long sides: up fast, leaning outward as they fall.
    private void Walls(float since, Vector3 feet, float half, Vector3 view)
    {
        const int sections = 30;
        for (int flank = -1; flank <= 1; flank += 2)
        {
            Vector3 lastFoot = default, lastMid = default, lastCrest = default;
            float lastAlpha = 0f;
            float near = Vector3.Dot(side * flank, new Vector3(view.x, 0f, view.z).normalized) < -.2f ? .55f : 1f;
            path.Clear();
            for (int i = 0; i <= sections; i++)
            {
                float u = i / (float)sections;
                // It stands up from her feet outward.
                float local = since - u * .07f;
                float rise = 1f - Mathf.Pow(1f - Mathf.Clamp01(local / .13f), 3f);
                float fall = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.16f, .5f, local));
                float rough = .84f + .12f * Mathf.Sin(u * 24f + flank * 1.7f) + .05f * Mathf.Sin(u * 51f - since * 9f);
                float height = near * WallHeight * scale * rough * rise * (1f - fall) * Mathf.Lerp(.55f, 1f, Mathf.Sin(Mathf.PI * Mathf.Lerp(.12f, .94f, u)));
                float outward = half * .75f + Mathf.Max(0f, since) * .5f;
                Vector3 foot = feet + forward * (length * u) + side * (flank * outward) + Vector3.up * .04f;
                Vector3 lean = side * (flank * (.25f + fall * 1.5f) * Mathf.Max(.2f, height));
                Vector3 mid = foot + lean * .35f + Vector3.up * (height * .62f);
                Vector3 crest = foot + lean + Vector3.up * height;
                float alpha = Mathf.Clamp01(rise * 2f) * (1f - fall * fall);
                if (i > 0)
                {
                    water.Panel(lastFoot, foot, mid, lastMid, Fade(Deep, .28f * lastAlpha), Fade(Aqua, .4f * alpha));
                    water.Panel(lastMid, mid, crest, lastCrest, Fade(Aqua, .4f * lastAlpha), Fade(Foam, .72f * alpha));
                }
                lastFoot = foot; lastMid = mid; lastCrest = crest; lastAlpha = alpha;
                if (i % 2 == 0) path.Add(crest);
            }
            water.Strand(path, .06f * scale, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.22f, .5f, since)), view);
        }
        // Thin jets thrown off the walls.
        float p = Mathf.Clamp01(since / .45f);
        if (p >= 1f) return;
        for (int i = 0; i < 22; i++)
        {
            float seed = Mathf.Repeat(i * .618034f + .15f, 1f), other = Mathf.Repeat(i * .414214f + .28f, 1f);
            float flank = i % 2 == 0 ? 1f : -1f;
            Vector3 root = feet + forward * (length * seed) + side * (flank * half * .8f) + Vector3.up * .1f;
            Vector3 outward = side * (flank * Mathf.Lerp(.5f, 1.5f, other)) + forward * .3f;
            float top = WallHeight * scale * Mathf.Lerp(.9f, 1.6f, other);
            Vector3 head = root + outward * p + Vector3.up * (top * Mathf.Sin(Mathf.PI * Mathf.Lerp(.15f, 1f, p)));
            Vector3 tail = root + outward * (p * .4f) + Vector3.up * (top * Mathf.Sin(Mathf.PI * Mathf.Lerp(.05f, .75f, p)));
            water.Streak(tail, head, .07f * scale * (1f - .5f * p), 1f - p * p, view);
        }
    }

    // ---- the camera ----

    private bool Crossed(float age, bool seeking, float at) => !seeking && previousAge < at && age >= at && Application.isPlaying;

    private void Camera(float age, bool seeking, Camera camera)
    {
        // One sequence, asked once at the start: lean in, draw back and look ahead while the trident grows, run with the slam, blend home.
        if (!asked && camera != null && Application.isPlaying && age < StepAt[0])
        {
            asked = true;
            Vector3 from = camera.transform.position - owner.position, euler = camera.transform.eulerAngles;
            euler.y = 0f; euler.z = 0f;
            Vector3 ahead = forward * scale;
            float wide = 1f + .75f * Mathf.Min(1.4f, scale);
            cinematic = PNCameraServices.Current.RequestCinematicSequence(owner, "gura.tide_slam", new PNCinematicSequence(new[]
            {
                PNCinematicShot.Follow(owner, from * .88f + ahead * .6f, euler, duration: StepAt[0], blendIn: .28f),
                PNCinematicShot.Follow(owner, from * wide + ahead * 3.8f + Vector3.up * (2.4f * scale), euler, duration: SlamFrom - StepAt[0], blendIn: StepAt[2] - StepAt[0] + StepGrow),
                PNCinematicShot.Follow(owner, from * (wide * .93f) + ahead * 4.8f + Vector3.up * (.7f * scale), euler, duration: hitAt - SlamFrom + .38f, blendIn: SlamSeconds, blendOut: .6f, easeIn: PNCameraEase.EaseIn),
            }));
        }
        for (int i = 0; i < StepAt.Length; i++)
            if (Crossed(age, seeking, StepAt[i]))
                Shake("gura.tide_step", new PNShakeSpec(.018f + .01f * i, 24f, .14f, .1f));
        if (Crossed(age, seeking, hitAt))
            Shake("gura.tide_hit", new PNShakeSpec(.16f, 22f, .38f, .28f, 0f, PNShakeShape.Recoil, .68f, 1f, .12f, 7f, PNShakeFalloff.Quadratic));
    }

    private void Shake(string key, PNShakeSpec spec) => shake = PNCameraServices.Current.RequestShake(owner.gameObject, key, spec);

    private void DropCamera()
    {
        cinematic?.Dispose();
        shake?.Dispose();
        cinematic = shake = null;
        asked = false;
    }

    internal void Hide()
    {
        DropCamera();
        previousAge = float.PositiveInfinity;
        floor.Hide();
        water.Hide();
        trident.Hide();
    }

    public void Dispose()
    {
        DropCamera();
        floor.Dispose();
        water.Dispose();
        trident.Dispose();
    }
}
#endif
