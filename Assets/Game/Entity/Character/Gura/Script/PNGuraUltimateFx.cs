#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

// EN: The picture of Gura's Ultimate inside Burst, apart from her body and the camera (PNGuraUltimateView): the burst of water she leaps off, the crown of water crescents that are her Fangs, the star
//     where each one leaves, the short turn after the last shot (water running from the empty crown into the trident), water drawn into her raised trident, the water shark that gathers over it curled in a C and dissolves into being, its flight with its body following the way its head went, the bite, and
//     the water left behind while she rises at her place. Everything is drawn from the ages it is given, so any moment can be drawn alone (Edit Mode: PNGuraUltimatePreview).
//     The surfaces are the All In 1 materials of beat 5 (PNGuraTideLayer) and the four-point stars of her Burst magic.
// VI: Phan hinh cua ulti trong Burst (khong gom than nhan vat va camera): vang rang, nuoc cuon vao dinh ba, ca map nuoc tu hinh chu C roi lao di uon theo duong bay, cu ngoam va nuoc de lai.
internal sealed class PNGuraUltimateFx : IDisposable
{
    internal const float ShotSeconds = .3f;
    // As parts of the gathering: the shark is whole at Whole, holds with opening jaws from Open and is let go at the end.
    internal const float Whole = .70f, Open = .74f;
    // The shark's size (model radius) as it forms and as it bites, against the hit radius; how long after the bite it is gone under.
    private const float FormSize = .14f, BiteSize = .2f, DiveUnder = .55f;
    private const float Coil = 1.65f;
    // The model's length from its head anchor to the end of its tail, in radii.
    private const float TailRadii = 9.3f;

    private static readonly Color Deep = new(.025f, .30f, .68f);
    private static readonly Color Aqua = new(.055f, .65f, .94f);
    private static readonly Color Foam = new(.54f, .94f, 1f);
    private static readonly Color White = new(.95f, 1f, 1f);
    private static readonly Color Abyss = new(.07f, .10f, .46f);
    private static readonly Color Teal = new(.10f, .90f, .82f);

    // What one cast is: places on the floor, the sizes and the times that never change.
    internal struct Setup
    {
        public Vector3 Feet, Hover, Aim;
        public float Scale, Radius, RingRadius, RingRaise, Jump, Settle, Pause, Flight, Recovery, Home;
        public Quaternion Look;
    }

    internal struct Shot { public Vector3 At; public float Time; }

    // One moment. Ages are seconds; a negative one means that part has not begun.
    internal struct Moment
    {
        public float Time;
        public float Ring;          // since the crown began to appear
        public int Fangs;
        public bool[] Spent;
        public float Turning;       // since the last shot left
        public float Gather;        // since the gathering began (the turn is over)
        public Vector3 Point;       // the tip of her trident now
        public Vector3 Grip;        // where her hand holds it
        public float Held;          // how much of it is in her hand (0: not drawn)
        public float Thrown;        // since the shark was let go
        public float Bite;          // since the bite
        public Vector3 Eye;         // where the camera looks from (zero: not known)
        public Vector3 Target;      // where it bites (known once thrown)
        public Vector3 Lift;        // where her picture hangs now
        public IReadOnlyList<Shot> Shots;
    }

    private readonly PNGuraTideLayer floor, waves, column, aura, streams, glow, stars, halo, bloom, flare, swirl, splash, flow, froth;
    private readonly PNGuraTideLayer[] layers;
    private readonly PNGuraWaterFx water;
    private readonly PNGuraSharkModel model;
    private readonly List<Vector3> path = new(32);
    private readonly Func<float, (Vector3 At, Quaternion Frame)> spine;

    private Setup setup;
    private Moment now;
    private Vector3 right, up, view;
    // The coil the shark gathers in: its centre, its two axes (X: the way its head points) and the point above the trident.
    private Vector3 centre, coilX, coilY, coilZ, tip, leaves;
    // The way of the flight.
    private const int Samples = 48;
    private readonly Vector3[] way = new Vector3[Samples + 1];
    private readonly float[] along = new float[Samples + 1];
    private Vector3 end, endTangent, wayFor;
    private bool wayBuilt;

    internal PNGuraUltimateFx(Transform owner)
    {
        PNGuraTideLayer Make(string name) => new PNGuraTideLayer(owner, name);
        layers = new[]
        {
            floor = Make("Floor"), waves = Make("Wave"), column = Make("Column"), aura = Make("Aura"), streams = Make("Stream"), glow = Make("Glow"),
            stars = Make("Star"), halo = Make("Halo"), bloom = Make("Bloom"), flare = Make("Flare"), swirl = Make("Swirl"), splash = Make("Splash"),
            flow = new PNGuraTideLayer(owner, "Flow", true), froth = new PNGuraTideLayer(owner, "Foam", true),
        };
        water = new PNGuraWaterFx(owner, "Gura ultimate water");
        model = new PNGuraSharkModel(owner);
        spine = Spine;
    }

    // Her leap as a picture: where it has her `t` seconds in. The view hangs her body there and the water under it follows the same line.
    internal static Vector3 Leap(Vector3 hover, float jump, float t)
        => hover * Ease(0f, jump, t) + Vector3.up * (.35f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / Mathf.Max(.05f, jump))));
    // The turn after the last shot (`turning` seconds in, of `settle`): how far she has sunk, and how far the trident has come up.
    internal static float Sink(float turning, float settle) => turning < 0f ? 0f : .16f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(turning / Mathf.Max(.05f, settle)));
    internal static float Raise(float turning, float settle) => turning < 0f ? 0f : Ease(Mathf.Min(.1f, settle * .2f), Mathf.Max(.3f, settle), turning);

    internal void Place(in Setup value)
    {
        setup = value;
        right = value.Look * Vector3.right;
        up = value.Look * Vector3.up;
        view = value.Look * Vector3.forward;
        float side = value.Aim.x >= -.01f ? 1f : -1f;
        coilX = right * side;
        coilY = up;
        coilZ = view;
        var hand = PNGuraFangAction.Hand(value.Feet, value.Hover, value.Aim);
        tip = hand + (Vector3.up + value.Aim * .2f).normalized * (PNGuraFangAction.TridentLength * Mathf.Max(.5f, value.Scale));
        centre = tip + up * (1.85f * value.Scale);
        leaves = centre + coilY * (Coil * value.Scale);
        wayBuilt = false;
    }

    // ---- what the camera must see ----

    // Her where she hangs with her crown, the floor under her and the ground the shots fly over.
    internal void VolleyPoints(List<Vector3> points)
    {
        points.Clear();
        Vector3 aim = setup.Aim, side = new(aim.z, 0f, -aim.x), hung = setup.Feet + setup.Hover;
        Vector3 middle = PNGuraFangAction.RingCentre(setup.Feet, setup.Hover, setup.RingRaise);
        float ring = setup.RingRadius + .35f;
        points.Add(middle + Vector3.up * ring);
        points.Add(middle + Vector3.right * ring);
        points.Add(middle - Vector3.right * ring);
        points.Add(hung);
        points.Add(new Vector3(hung.x, setup.Feet.y, hung.z));
        for (int i = -1; i <= 1; i += 2) points.Add(setup.Feet + aim * 6f + side * (2.5f * i));
    }

    // Her where she hangs and the crown behind her, with room over it for what stands above her head.
    internal void ClosePoints(List<Vector3> points)
    {
        points.Clear();
        Vector3 middle = PNGuraFangAction.RingCentre(setup.Feet, setup.Hover, setup.RingRaise);
        float ring = setup.RingRadius + .2f;
        points.Add(middle + Vector3.up * (ring + .1f));
        points.Add(middle + Vector3.right * ring);
        points.Add(middle - Vector3.right * ring);
        points.Add(setup.Feet + setup.Hover - Vector3.up * .45f);
    }

    // The shark curled over her, her and the floor under her.
    internal void FormPoints(List<Vector3> points)
    {
        points.Clear();
        CoilPoints(points);
        Vector3 hung = setup.Feet + setup.Hover;
        points.Add(hung);
        points.Add(new Vector3(hung.x, setup.Feet.y + .2f, hung.z));
    }

    // The coil it leaves, the whole way and the water of the bite.
    internal void FlightPoints(List<Vector3> points, Vector3 target)
    {
        Build(target);
        points.Clear();
        CoilPoints(points);
        points.Add(setup.Feet + setup.Hover);
        float thick = setup.Radius * BiteSize * 1.4f;
        for (int i = 4; i <= Samples; i += 4)
        {
            points.Add(way[i] + Vector3.up * thick);
            points.Add(way[i] - Vector3.up * (thick * .5f));
        }
        float wave = setup.Radius * 1.1f;
        points.Add(target + Vector3.right * wave);
        points.Add(target - Vector3.right * wave);
        points.Add(target + Vector3.forward * (wave * .8f));
        points.Add(target - Vector3.forward * (wave * .8f));
        points.Add(target + Vector3.up * (3.5f * setup.Scale));
    }

    private void CoilPoints(List<Vector3> points)
    {
        float reach = (Coil + .75f) * setup.Scale;
        points.Add(centre + up * reach);
        points.Add(centre - up * (reach * .8f));
        points.Add(centre + right * reach);
        points.Add(centre - right * reach);
        // Its nose stands out beyond the coil, the way it faces.
        points.Add(leaves + coilX * (setup.Radius * FormSize * 2.6f));
    }

    internal void Draw(in Moment moment)
    {
        now = moment;
        water.Begin();
        foreach (var layer in layers) layer.Begin();
        Leaping();
        Trident();
        Crown();
        Shots();
        if (now.Turning >= 0f && now.Thrown < 0f) Settling();
        bool shark = false;
        if (now.Gather >= 0f && now.Thrown < 0f) shark = Forming();
        if (now.Thrown >= 0f) shark = Flying();
        if (!shark) model.Hide();
        if (now.Thrown >= 0f && now.Bite >= 0f) { Biting(now.Bite); Ending(now.Bite); }
        water.Draw();
        foreach (var layer in layers) layer.Draw(now.Time);
    }

    internal void Hide()
    {
        water.Hide();
        model.Hide();
        foreach (var layer in layers) layer.Hide();
    }

    public void Dispose()
    {
        water.Dispose();
        model.Dispose();
        foreach (var layer in layers) layer.Dispose();
    }

    private static float Ease(float from, float to, float t) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, t));
    private static Color Fade(Color color, float alpha) { color.a = Mathf.Clamp01(alpha); return color; }
    private static float Hash(int value) => Mathf.Repeat(value * .618034f + .137f, 1f);
    private static float Bow(float u) => Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .9f + .05f));

    private void Star(Vector3 at, float size, Color color, float turn = 0f)
        => stars.Sprite(at, size * PNGuraStarFx.Trim, color, right * Mathf.Cos(turn) + up * Mathf.Sin(turn), up * Mathf.Cos(turn) - right * Mathf.Sin(turn));

    private void Turned(PNGuraTideLayer layer, Vector3 at, float size, Color color, float turn)
        => layer.Sprite(at, size, color, right * Mathf.Cos(turn) + up * Mathf.Sin(turn), up * Mathf.Cos(turn) - right * Mathf.Sin(turn));

    // One of the four splashes of the splash sheet, facing the camera.
    private void Splash(Vector3 at, float size, Color color, int which)
    {
        float u = (which & 1) * .5f, v = (which >> 1 & 1) * .5f;
        int a = splash.Vertex(at - right * size - up * size, new Vector2(u, v), color);
        int b = splash.Vertex(at - right * size + up * size, new Vector2(u, v + .5f), color);
        int c = splash.Vertex(at + right * size + up * size, new Vector2(u + .5f, v + .5f), color);
        int d = splash.Vertex(at + right * size - up * size, new Vector2(u + .5f, v), color);
        splash.Quad(a, b, c, d);
    }

    // The same picture on the screen, nearer the camera: so that something `half` high around `at` is not cut off by the floor.
    private void Clear(ref Vector3 at, ref float half, float reach)
    {
        float under = setup.Feet.y + .05f + half * reach * up.y - at.y;
        if (under <= 0f || now.Eye.y <= at.y) return;
        float t = Mathf.Min(.8f, under / (now.Eye.y - at.y + half * reach * up.y));
        at = Vector3.Lerp(at, now.Eye, t);
        half *= 1f - t;
    }

    // A flash of the magic: soft light, a turning flare and a big four-point star.
    private void Flash(Vector3 at, float size, float fade, float turn)
    {
        if (fade <= 0f) return;
        Clear(ref at, ref size, 1f);
        bloom.Sprite(at, size * .75f, Fade(Aqua, fade), right, up);
        bloom.Sprite(at, size * .3f, Fade(White, fade), right, up);
        Turned(flare, at, size, Fade(White, fade), turn);
        Star(at, size * 1.15f, Fade(White, fade));
    }

    // A band of water along `path`, thick in the middle or towards its head, with a bright thread in it. u = 1 is its head.
    private void Band(float wide, Color tail, Color head, float alpha, float thread = .4f)
    {
        if (alpha <= 0f || path.Count < 2) return;
        float tile = Mathf.Max(.8f, wide * 7f);
        halo.Ribbon(path, u => wide * 1.5f * Bow(u), u => Fade(Color.Lerp(Abyss, Deep, u), alpha * .45f * u), view);
        flow.Ribbon(path, u => wide * 1.25f * Bow(u), u => Fade(Color.Lerp(tail, head, u), alpha * Mathf.Clamp01(.2f + u * 1.4f)), view, tile);
        if (thread <= 0f) return;
        froth.Ribbon(path, u => wide * .6f * Bow(u), u => Fade(Color.Lerp(head, White, u * u * .6f), alpha * .6f * Mathf.Clamp01(u * 1.3f)), view, tile * 1.1f);
        floor.Ribbon(path, u => wide * thread * .35f * Bow(u), u => Fade(White, alpha * u * u), view);
    }

    // A stroke of water along `path`, widest near its start and drawn out to nothing (u = 0 is the start): a deep soft edge, a body of running water, froth breaking
    // off it and a short white heart.
    private void Stroke(float wide, Color near, Color far, float alpha, Func<float, float> shape = null)
    {
        if (alpha <= 0f || path.Count < 2) return;
        shape ??= u => Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .86f + .025f)) * (1f - u * u * u);
        float tile = Mathf.Max(.8f, wide * 6f);
        halo.Ribbon(path, u => wide * 1.7f * shape(u), u => Fade(Color.Lerp(Deep, Abyss, u), alpha * .4f * (1f - u)), view);
        flow.Ribbon(path, u => wide * 1.35f * shape(u), u => Fade(Color.Lerp(near, far, u), alpha * (1f - u * u * .8f)), view, tile);
        froth.Ribbon(path, u => wide * .65f * shape(u), u => Fade(Color.Lerp(Foam, near, u), alpha * .6f * (1f - u)), view, tile * 1.1f);
        floor.Ribbon(path, u => wide * .16f * shape(u), u => Fade(White, alpha * (1f - u) * (1f - u)), view);
    }

    // Water running round the body: short arcs that hug it, each travelling from the nose end towards the tail and fading.
    private void Wrap(float size, float from, float to, float alpha, float age)
    {
        if (alpha <= 0f) return;
        float length = TailRadii * size;
        const int arcs = 7;
        for (int k = 0; k < arcs; k++)
        {
            float q = Mathf.Repeat(age * .9f + k / (float)arcs, 1f);
            float middle = Mathf.Lerp(from, to, q), turned = k * 2.39996f + age * 5f;
            path.Clear();
            for (int j = 0; j < 16; j++)
            {
                float v = j / 15f;
                float u = middle + (v - .5f) * .15f;
                var here = Spine(u * length);
                float turn = turned + v * 3.4f;
                float round = size * Mathf.Lerp(1.45f, .5f, Mathf.InverseLerp(.3f, 1f, u));
                path.Add(here.At + (here.Frame * Vector3.up * Mathf.Cos(turn) + here.Frame * Vector3.right * Mathf.Sin(turn)) * round);
            }
            float shown = alpha * Mathf.Sin(Mathf.PI * q);
            Func<float, float> thin = v => Mathf.Sin(Mathf.PI * v) * Mathf.Sqrt(v);
            flow.Ribbon(path, v => size * .85f * thin(v), v => Fade(Color.Lerp(Deep, Foam, v), shown * .9f), view, size * 3.5f);
            froth.Ribbon(path, v => size * .4f * thin(v), v => Fade(Color.Lerp(Foam, White, v), shown * v), view, size * 2.6f);
        }
    }

    // ---- the volley ----

    // She goes up off a burst of water: a crown of it thrown from the floor, rings on the floor, water winding up after her along the line of her leap, and a star where she stops.
    private void Leaping()
    {
        float t = now.Time, jump = Mathf.Max(.05f, setup.Jump), scale = setup.Scale;
        if (t < 0f || t > jump + .55f) return;
        Vector3 foot = setup.Feet + Vector3.up * .025f;
        float burst = Mathf.Clamp01(t / .5f), open = 1f - (1f - burst) * (1f - burst) * (1f - burst), gone = 1f - Ease(.25f, .75f, t);
        if (gone > 0f)
        {
            halo.Sprite(foot, (.7f + 1.2f * open) * scale, Fade(Abyss, .6f * gone), Vector3.right, Vector3.forward);
            Vector3 a = new(Mathf.Cos(t * 7f), 0f, Mathf.Sin(t * 7f)), b = new(-a.z, 0f, a.x);
            swirl.Sprite(foot + Vector3.up * .01f, (.5f + 1.1f * open) * scale, Fade(Foam, gone), a, b);
            water.Ripple(foot, (.25f + 1.7f * open) * scale, .09f * scale, gone);
            water.Ripple(foot, (.15f + 1.1f * open) * scale, .05f * scale, gone * .8f);
            // The crown: curls of water thrown up and out from where she stood.
            for (int i = 0; i < 10; i++)
            {
                float turn = i * .6283f + .3f * Hash(i + 2);
                Vector3 out_ = new(Mathf.Cos(turn), 0f, Mathf.Sin(turn));
                float high = (.7f + .8f * Hash(i + 5)) * scale, far = (.55f + .5f * Hash(i + 8)) * scale;
                path.Clear();
                for (int j = 0; j < 14; j++)
                {
                    float u = j / 13f;
                    path.Add(foot + out_ * (.18f * scale + far * open * u * u + .2f * u * open) + Vector3.up * (high * open * (u * 1.7f - u * u * .9f)));
                }
                Stroke((.2f + .1f * Hash(i)) * scale, Aqua, Foam, gone, u => Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .84f + .1f)));
                var top = path[path.Count - 1];
                if (i % 2 == 0) Splash(top, (.2f + .22f * open) * scale, Fade(Foam, gone), i / 2);
                else Star(top + Vector3.up * (.12f * scale), (.12f + .1f * Hash(i + 3)) * scale, Fade(White, gone), t * 6f);
            }
            Flash(foot + Vector3.up * (.35f * scale), (.55f + .8f * open) * scale, 1f - Mathf.Clamp01(t / .22f), t * 8f);
        }
        // The water that follows her up, from her heels back down the way she came.
        float trail = Ease(0f, .08f, t) * (1f - Ease(jump * .75f, jump + .3f, t));
        if (trail > 0f)
        {
            float head = Mathf.Min(t, jump), tail = Mathf.Max(0f, head - .34f) + Mathf.Max(0f, t - jump) * .9f;
            if (head - tail > .02f)
                for (int k = 0; k < 3; k++)
                {
                    path.Clear();
                    for (int j = 0; j < 20; j++)
                    {
                        float u = j / 19f, when = Mathf.Lerp(tail, head, u);
                        float turn = k * 2.0944f + when * 14f;
                        Vector3 round = (right * Mathf.Cos(turn) + view * Mathf.Sin(turn)) * ((.38f - .2f * u) * scale);
                        path.Add(setup.Feet + Leap(setup.Hover, jump, when) + Vector3.up * (.15f * scale) + round);
                    }
                    Band((.3f - .04f * k) * scale, Deep, k == 1 ? Teal : Foam, trail, .3f);
                }
            for (int i = 0; i < 10; i++)
            {
                float when = Hash(i + 1) * jump, q = (t - when) / .4f;
                if (q <= 0f || q >= 1f) continue;
                Vector3 at = setup.Feet + Leap(setup.Hover, jump, when) + right * ((Hash(i + 4) - .5f) * .8f * scale) + Vector3.down * (q * q * .7f * scale);
                if (i % 2 == 0) Splash(at, (.14f + .2f * q) * scale, Fade(Foam, 1f - q), i);
                else Star(at, (.1f + .1f * Hash(i + 6)) * scale, Fade(White, 1f - q), q * 4f);
            }
        }
        // Where she stops.
        float stop = Mathf.InverseLerp(jump * .8f, jump + .45f, t);
        if (stop > 0f && stop < 1f)
        {
            Vector3 at = setup.Feet + setup.Hover + Vector3.up * (.4f * scale);
            float out_ = 1f - (1f - stop) * (1f - stop);
            for (int i = 0; i < 8; i++)
            {
                float a = i * .7854f + .4f;
                Vector3 place = at + (right * Mathf.Cos(a) + up * Mathf.Sin(a)) * ((.4f + .9f * out_) * scale);
                Star(place, (i % 2 == 0 ? .2f : .12f) * scale, Fade(i % 2 == 0 ? White : Teal, 1f - stop), a);
            }
            water.Ripple(foot, (.4f + 1.1f * out_) * scale, .04f * scale, (1f - stop) * .7f);
        }
    }

    // One crescent of water per Fang, standing in an arc behind her, a small star at its outer point.
    private void Crown()
    {
        if (now.Ring < 0f || now.Turning > .15f) return;
        Vector3 middle = PNGuraFangAction.RingCentre(setup.Feet, setup.Hover, setup.RingRaise);
        float leaving = now.Turning < 0f ? 1f : 1f - Ease(0f, .15f, now.Turning);
        for (int i = 0; i < now.Fangs; i++)
        {
            if (now.Spent != null && i < now.Spent.Length && now.Spent[i]) continue;
            // They come out one after the other, so the number can be counted.
            float born = Mathf.Clamp01((now.Ring - .028f * i) / .28f);
            if (born <= 0f) continue;
            float out_ = 1f - (1f - born) * (1f - born);
            Vector3 offset = PNGuraFangAction.RingOffset(i, now.Fangs, 1f);
            Vector3 at = middle + offset * (setup.RingRadius * out_) + Vector3.up * (.03f * Mathf.Sin(now.Time * 4f + i * 1.7f));
            Vector3 outward = offset.normalized, across = new Vector3(-outward.y, outward.x, 0f);
            float size = .17f * out_ * (1f + .06f * Mathf.Sin(now.Time * 7f + i * 2.3f));
            // The crescent: its back outward, its two points back toward her.
            path.Clear();
            for (int j = 0; j < 14; j++)
            {
                float a = Mathf.Lerp(-1.75f, 1.75f, j / 13f);
                path.Add(at + (outward * (Mathf.Cos(a) - .45f) + across * (Mathf.Sin(a) * .82f)) * size);
            }
            float alpha = born * leaving;
            halo.Sprite(at, size * 1.7f, Fade(Abyss, alpha * .25f), right, up);
            glow.Sprite(at, size * 1.35f, Fade(Aqua, alpha * .5f), right, up);
            flow.Ribbon(path, u => size * .9f * Mathf.Sin(Mathf.PI * u), u => Fade(Color.Lerp(Aqua, Foam, Mathf.Sin(Mathf.PI * u)), alpha), view, size * 3f);
            froth.Ribbon(path, u => size * .45f * Mathf.Sin(Mathf.PI * u), u => Fade(White, alpha * .8f), view, size * 2.2f);
            water.Strand(path, size * .22f, alpha, view);
            glow.Sprite(at + outward * (size * .5f), size * .55f, Fade(White, alpha), right, up);
            float twinkle = .75f + .25f * Mathf.Sin(now.Time * 9f + i * 1.9f);
            Star(at + outward * (size * 1.25f), size * .85f * twinkle, Fade(White, alpha));
        }
    }

    // Where a Fang left: a star opens and a few more stay a moment.
    private void Shots()
    {
        if (now.Shots == null) return;
        foreach (var shot in now.Shots)
        {
            float q = (now.Time - shot.Time) / ShotSeconds;
            if (q < 0f || q >= 1f) continue;
            float open = 1f - (1f - q) * (1f - q);
            Flash(shot.At, .22f + .5f * open, 1f - q, shot.Time * 9f + q);
            for (int i = 0; i < 4; i++)
            {
                float a = i * 1.7f + shot.Time * 13f;
                Vector3 at = shot.At + (right * Mathf.Cos(a) + up * Mathf.Sin(a)) * ((.2f + .45f * open) * (.7f + .6f * Hash(i + 3)));
                Star(at, .12f * (1f - q), Fade(i % 2 == 0 ? Foam : Teal, 1f - q));
            }
        }
    }

    // ---- the turn from shooting to gathering ----

    // What is left of the crown runs back into the trident as it comes up: threads of water from the empty places, a ring closing on the tip, the light there growing into the gathering's.
    // The trident in her hand: a faint light at its head and one thin strand of water turning round the shaft.
    private void Trident()
    {
        float held = now.Held, scale = setup.Scale;
        if (held <= .01f) return;
        Vector3 shaft = now.Point - now.Grip;
        if (shaft.sqrMagnitude < 1e-4f) return;
        Vector3 axis = shaft.normalized, side = Vector3.Cross(axis, view);
        side = side.sqrMagnitude > 1e-6f ? side.normalized : right;
        Vector3 other = Vector3.Cross(axis, side);
        float breathe = .85f + .15f * Mathf.Sin(now.Time * 4f);
        bloom.Sprite(now.Point, .2f * scale * breathe, Fade(Aqua, .45f * held), right, up);
        glow.Sprite(now.Point, .075f * scale, Fade(White, .55f * held * breathe), right, up);
        path.Clear();
        for (int i = 0; i < 28; i++)
        {
            float u = i / 27f;
            float angle = u * Mathf.PI * 3.4f - now.Time * 7f;
            float wide = .062f * scale * Mathf.Sin(Mathf.PI * Mathf.Clamp01(.15f + u * .78f));
            path.Add(now.Grip + shaft * Mathf.Lerp(.08f, .92f, u) + (side * Mathf.Cos(angle) + other * Mathf.Sin(angle)) * wide);
        }
        flow.Ribbon(path, u => .032f * scale * Bow(u), u => Fade(Color.Lerp(Aqua, Foam, u), .85f * held), view, .5f);
        floor.Ribbon(path, u => .008f * scale * Bow(u), u => Fade(White, .7f * held * u), view);
    }

    private void Settling()
    {
        float settle = Mathf.Max(.05f, setup.Settle), q = now.Turning / settle, scale = setup.Scale;
        Vector3 point = now.Point;
        if (q < 1.35f)
        {
            Vector3 middle = PNGuraFangAction.RingCentre(setup.Feet, setup.Hover, setup.RingRaise);
            int count = Mathf.Clamp(now.Fangs, 5, 11);
            for (int i = 0; i < count; i++)
            {
                float start = .25f * i / count;
                float head = Mathf.Clamp01((q - start) / .75f), tail = Mathf.Clamp01((q - start - .3f) / .75f);
                if (head - tail < .02f) continue;
                Vector3 from = middle + PNGuraFangAction.RingOffset(i, count, setup.RingRadius);
                Vector3 side = (from - middle).normalized;
                Vector3 bend = from + side * (.55f * scale) + up * (.5f * scale);
                path.Clear();
                for (int j = 0; j < 18; j++)
                {
                    float u = Mathf.Lerp(tail, head, j / 17f);
                    u *= u * (3f - 2f * u);
                    path.Add(Vector3.Lerp(Vector3.Lerp(from, bend, u), Vector3.Lerp(bend, point, u), u));
                }
                float alpha = Ease(0f, .12f, head) * (1f - Ease(.8f, 1f, tail));
                Band(.17f * scale, Deep, i % 3 == 0 ? Teal : Foam, alpha, .3f);
                Star(path[path.Count - 1], (.15f + .08f * Hash(i)) * scale, Fade(White, alpha * (1f - Ease(.92f, 1f, head))), q * 5f + i);
            }
            // A ring of water closing on the tip.
            float close = Mathf.Clamp01(q);
            float shown = Ease(0f, .25f, close) * (1f - Ease(.85f, 1f, close));
            if (shown > 0f)
                for (int k = 0; k < 3; k++)
                {
                    float radius = Mathf.Lerp(1.5f, .18f, close * close) * scale;
                    path.Clear();
                    for (int j = 0; j < 14; j++)
                    {
                        float a = k * 2.0944f + now.Turning * 9f + j / 13f * 1.7f;
                        path.Add(point + (right * Mathf.Cos(a) + up * (Mathf.Sin(a) * .75f)) * radius);
                    }
                    Band(.13f * scale, Deep, Foam, shown, .35f);
                }
        }
        // Until the gathering is well under way the light at the tip is this one.
        float lit = Ease(.2f, 1f, q) * (1f - Ease(0f, .12f, now.Gather < 0f ? 0f : Part));
        if (lit > 0f)
        {
            glow.Sprite(point, (.18f + .14f * Mathf.Clamp01(q)) * scale, Fade(Foam, lit), right, up);
            Star(point, (.2f + .2f * Mathf.Clamp01(q)) * scale, Fade(White, lit), now.Time * 1.7f);
        }
    }

    // ---- the gathering ----

    private float Part => Mathf.Clamp01(now.Gather / Mathf.Max(.05f, setup.Pause));

    // A point of the coil, `back` metres behind the head along it.
    private Vector3 CoilAt(float back)
    {
        float radius = Coil * setup.Scale;
        if (back < 0f)
        {
            float wider = radius * 2.4f, turned = Mathf.PI * .5f + back / wider;
            return leaves - coilY * wider + (coilX * Mathf.Cos(turned) + coilY * Mathf.Sin(turned)) * wider;
        }
        float angle = Mathf.PI * .5f + back / radius;
        float length = TailRadii * FormSize * setup.Radius;
        float r = radius * (1f - .12f * Mathf.Clamp01(back / length)) * (1f + .025f * Mathf.Sin(now.Time * 3.4f) * Mathf.Clamp01(back));
        // The tail passes a little behind the head.
        return centre + (coilX * Mathf.Cos(angle) + coilY * Mathf.Sin(angle)) * r + coilZ * (.09f * back);
    }

    // The water drawn into the trident's tip from all round and from the floor, the mass it makes and the shark that dissolves into being out of it.
    private bool Forming()
    {
        float part = Part, scale = setup.Scale;
        float made = Ease(.2f, Whole - .02f, part);
        Vector3 foot = setup.Feet + new Vector3(now.Lift.x, .02f, now.Lift.z);

        Flash(tip, (.6f + .9f * Ease(0f, .12f, part)) * scale, Ease(0f, .05f, part) * (1f - Ease(.08f, .24f, part)), part * 14f);
        float lit = Ease(0f, .1f, part) * (1f - Ease(.92f, 1f, part));
        glow.Sprite(tip, (.28f + .08f * Mathf.Sin(now.Time * 17f)) * scale, Fade(Foam, lit), right, up);
        Star(tip, .3f * scale, Fade(White, lit), now.Time * 1.7f);

        // Its light on the floor, turning.
        float onFloor = Ease(0f, .2f, part) * (1f - Ease(.8f, 1f, part));
        halo.Sprite(foot, 1.9f * scale, Fade(Abyss, .55f * onFloor), Vector3.right, Vector3.forward);
        float spin = now.Time * 4f;
        swirl.Sprite(foot + Vector3.up * .01f, 1.6f * scale, Fade(Aqua, .8f * onFloor),
            new Vector3(Mathf.Cos(spin), 0f, Mathf.Sin(spin)), new Vector3(-Mathf.Sin(spin), 0f, Mathf.Cos(spin)));

        // Streams from the floor and the air, spiralling in ever faster; stars sucked along them.
        float feeding = Ease(0f, .08f, part) * (1f - Ease(.55f, .74f, part));
        if (feeding > 0f)
        {
            float phase = 1.1f * now.Gather + 1.3f * now.Gather * now.Gather;
            for (int i = 0; i < 16; i++)
            {
                float ph = phase + Hash(i * 5 + 2) * 2f;
                int cycle = Mathf.FloorToInt(ph);
                float q = ph - cycle;
                int seed = i * 31 + cycle * 13;
                bool ground = i % 2 == 0;
                float turn = Hash(seed) * Mathf.PI * 2f, far = (2.2f + 2f * Hash(seed + 1)) * scale;
                float height = ground ? setup.Feet.y + .05f : tip.y + (Hash(seed + 2) * 2.6f - .6f) * scale;
                Vector3 At(float t)
                {
                    float left = 1f - t, a = turn + t * 3.1f;
                    Vector3 at = tip + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (far * Mathf.Pow(left, 1.15f));
                    at.y = Mathf.Lerp(height, tip.y, ground ? t * t : t);
                    return at;
                }
                float head = Mathf.Clamp01(q * q * 1.3f + q * .15f), tail = Mathf.Max(0f, head - .45f - .2f * q);
                if (head - tail < .02f) continue;
                path.Clear();
                for (int j = 0; j < 22; j++) path.Add(At(Mathf.Lerp(tail, head, j / 21f)));
                float alpha = feeding * Ease(0f, .15f, q) * (1f - Ease(.9f, 1f, q));
                Band((.2f + .14f * Hash(seed + 5)) * scale, Deep, i % 3 == 0 ? Teal : Foam, alpha, .3f);
                if (i % 2 == 1) Star(At(head), (.16f + .12f * Hash(seed + 6)) * scale, Fade(White, alpha), q * 5f);
                if (ground && q < .3f) water.Ripple(At(0f), (.1f + .6f * q) * scale, .035f * scale, (1f - q / .3f) * feeding);
            }
        }

        // The mass: water turning on itself where the shark will be.
        float mass = Ease(.06f, .26f, part) * (1f - Ease(.46f, .72f, part));
        if (mass > 0f)
        {
            float size = (.9f + .8f * Ease(.1f, .45f, part)) * scale;
            halo.Sprite(centre, size * 1.8f, Fade(Abyss, mass * .55f), right, up);
            for (int i = 0; i < 2; i++)
                Turned(aura, centre, size * (1.35f - .3f * i), Fade(i == 0 ? Color.Lerp(Deep, Aqua, .5f) : Foam, mass * (.75f - .2f * i)), (i == 0 ? 3.2f : -4.4f) * now.Time);
            Turned(swirl, centre, size, Fade(Teal, mass * .55f), now.Time * 5f);
            glow.Sprite(centre, size * .4f, Fade(Foam, mass * .7f), right, up);
        }

        // It takes the shape of the C first: water drawn out along the coil, head to tail.
        float length = TailRadii * FormSize * setup.Radius;
        float drawn = length * Ease(.08f, .46f, part);
        float shaping = Ease(.08f, .2f, part) * (1f - Ease(.5f, Whole, part));
        if (shaping > 0f && drawn > .3f)
            for (int k = 0; k < 4; k++)
            {
                path.Clear();
                for (int j = 0; j < 26; j++)
                {
                    float back = drawn * (1f - j / 25f) - .2f;
                    Vector3 at = CoilAt(Mathf.Max(0f, back));
                    Vector3 out_ = (at - centre).normalized;
                    float wave = Mathf.Sin(back * 2.6f - now.Time * 14f + k * 1.8f);
                    path.Add(at + out_ * (wave * .28f * scale + (k - 1.5f) * .12f * scale) + coilZ * (Mathf.Cos(back * 2f + k * 2f - now.Time * 9f) * .25f * scale));
                }
                Band((.42f - .05f * k) * scale, Deep, k % 2 == 0 ? Foam : Aqua, shaping * (.85f - .1f * k), .22f);
            }
        // A stalk of water from the tip into the body.
        float stalk = Ease(.05f, .15f, part) * (1f - Ease(.6f, Whole + .08f, part));
        if (stalk > 0f)
        {
            path.Clear();
            for (int j = 0; j < 12; j++)
            {
                float u = j / 11f;
                path.Add(Vector3.Lerp(tip, centre, u) + right * (Mathf.Sin(u * 7f - now.Time * 11f) * .12f * u * scale));
            }
            Band(.3f * scale, Foam, Aqua, stalk * .8f, .35f);
        }

        // The body itself.
        float size_ = FormSize * setup.Radius;
        float strain = Ease(Open, 1f, part);
        float gape = Mathf.Lerp(.1f, 1.3f, Ease(Open, .92f, part));
        model.DrawAlong(spine, size_, setup.Feet.y, gape, now.Gather * 1.4f, made);
        Wrap(size_, 0f, 1f, Ease(.22f, .4f, part) * (1f - .55f * Ease(Whole, Open + .1f, part)), now.Time);
        // Foam and glints where it is still being made.
        float making = Ease(.18f, .3f, part) * (1f - Ease(Whole - .08f, Whole + .06f, part));
        if (making > 0f)
            for (int i = 0; i < 26; i++)
            {
                float q = Mathf.Repeat(now.Time * (1.6f + Hash(i)) + Hash(i * 7), 1f);
                int seed = i * 11 + Mathf.FloorToInt(now.Time * (1.6f + Hash(i)) + Hash(i * 7)) * 5;
                Vector3 at = CoilAt(Hash(seed) * length) + (right * (Hash(seed + 1) - .5f) + up * (Hash(seed + 2) - .5f)) * (1.2f * scale) - view * (.5f * scale);
                float alpha = making * Mathf.Sin(Mathf.PI * q);
                if (i % 3 == 0) Splash(at, (.22f + .3f * q) * scale, Fade(Foam, alpha * .8f), seed);
                else if (i % 3 == 1) Star(at, (.1f + .14f * Hash(seed + 3)) * scale, Fade(White, alpha));
                else glow.Sprite(at, .1f * scale, Fade(Foam, alpha), right, up);
            }

        // The held breath: eyes flash, a ring of stars from its head.
        float breath = Ease(Whole, Whole + .07f, part);
        if (breath > 0f)
        {
            var head = Spine(0f);
            Vector3 fwd = head.Frame * Vector3.forward, back_ = head.Frame * Vector3.up, side = head.Frame * Vector3.right;
            if (Vector3.Dot(side, view) > 0f) side = -side;
            Vector3 eye = head.At + fwd * (size_ * 1.35f) + back_ * (size_ * .12f) + side * (size_ * .95f);
            float flash = breath * (1f - Ease(.94f, 1f, part));
            glow.Sprite(eye, .3f * scale, Fade(White, flash), right, up);
            Turned(flare, eye, (.5f + .35f * Mathf.Sin(Mathf.PI * Mathf.InverseLerp(Whole, .9f, part))) * scale, Fade(White, flash), now.Time * 2f);
            Star(eye, .55f * scale, Fade(White, flash));
            float spread = Mathf.InverseLerp(Whole + .02f, 1f, part);
            Vector3 face = head.At + fwd * (size_ * 1.4f);
            for (int i = 0; i < 14; i++)
            {
                float a = i / 14f * Mathf.PI * 2f + spread * 1.2f;
                Vector3 at = face + (right * Mathf.Cos(a) + up * Mathf.Sin(a)) * ((.5f + 1.7f * (1f - (1f - spread) * (1f - spread))) * scale);
                Star(at, (i % 2 == 0 ? .26f : .16f) * scale, Fade(i % 2 == 0 ? White : Teal, flash * (1f - spread * spread)), a);
            }
            halo.Sprite(centre, (2.4f + .3f * strain) * scale, Fade(Abyss, .4f * flash), right, up);
        }
        return made > 0f;
    }

    // ---- the flight ----

    private void Build(Vector3 target)
    {
        if (wayBuilt && (wayFor - target).sqrMagnitude < 1e-6f) return;
        wayBuilt = true;
        wayFor = target;
        Vector3 toward = target - leaves;
        toward.y = 0f;
        toward = toward.sqrMagnitude > .01f ? toward.normalized : setup.Aim;
        // High enough at the end that the thick head is not swallowed by the floor before the bite.
        end = target + Vector3.up * (setup.Radius * BiteSize * 1.15f);
        // Up or down the screen the way swings out to the side, so the shark is seen along its body and not from its tail. It is a wide, shallow
        // bow, already leaning forward as it leaves: a deep one folds a body this long back on itself.
        float upright = toward.z * toward.z;
        // Going away from the camera the dive would run down the line of sight and be seen from the tail: it goes over high and comes down steeply.
        float away = toward.z > 0f ? upright : 0f;
        Vector3 swing = coilX * (2.1f * upright);
        Vector3 a = leaves, b = leaves + coilX * (2.2f - .4f * upright) + Vector3.up * (.7f + .9f * away) + toward * (1.9f * upright) + swing * .6f, c = end + Vector3.up * (3.4f + 2.4f * away) - toward * (2.4f + .6f * upright - 2.2f * away) + swing * .5f, d = end;
        along[0] = 0f;
        way[0] = a;
        for (int i = 1; i <= Samples; i++)
        {
            float u = i / (float)Samples, v = 1f - u;
            way[i] = a * (v * v * v) + b * (3f * v * v * u) + c * (3f * v * u * u) + d * (u * u * u);
            along[i] = along[i - 1] + Vector3.Distance(way[i - 1], way[i]);
        }
        endTangent = (d - c).normalized;
    }

    // The point `metres` along the way; before its start straight back, past its end straight on.
    private Vector3 OnWay(float metres)
    {
        if (metres <= 0f) return leaves + coilX * metres;
        float total = along[Samples];
        if (metres >= total) return end + endTangent * (metres - total);
        int low = 0, high = Samples;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (along[middle] <= metres) low = middle; else high = middle;
        }
        return Vector3.Lerp(way[low], way[high], Mathf.InverseLerp(along[low], along[high], metres));
    }

    // How far along the way its head has come: slow over the top, fast at the end, and on at that speed.
    private float HeadAt(float thrown)
    {
        float total = along[Samples], flight = Mathf.Max(.05f, setup.Flight);
        float fall = thrown / flight;
        return fall <= 1f ? total * fall * (.55f + .45f * fall) : total + total * 1.45f * (fall - 1f);
    }

    // A point of the body's axis, `back` metres behind the head: the coil it gathered in, then the way its head has gone.
    private Vector3 Axis(float back)
    {
        if (now.Thrown < 0f) return CoilAt(back);
        float u = HeadAt(now.Thrown) - back;
        if (u >= 0f) return OnWay(u);
        // Still in the coil: it snaps straight as it is let go.
        return Vector3.Lerp(CoilAt(-u), leaves + coilX * u, Ease(0f, .16f, now.Thrown));
    }

    private (Vector3 At, Quaternion Frame) Spine(float back)
    {
        // In flight the head is one rigid piece on the neck: bent along the way still ahead of it, its snout would droop into a lump.
        float neck = FormSize * setup.Radius * 2.2f;
        if (now.Thrown >= 0f && back < neck)
        {
            var held = Bent(neck);
            var bent = Bent(back);
            float rigid = Ease(0f, .22f, now.Thrown);
            return (Vector3.Lerp(bent.At, held.At + held.Frame * Vector3.forward * (neck - back), rigid), Quaternion.Slerp(bent.Frame, held.Frame, rigid));
        }
        return Bent(back);
    }

    private (Vector3 At, Quaternion Frame) Bent(float back)
    {
        float length = TailRadii * FormSize * setup.Radius;
        Vector3 at = Axis(back);
        Vector3 forward = Axis(back - .16f) - Axis(back + .16f);
        forward = forward.sqrMagnitude > 1e-8f ? forward.normalized : coilX;
        // Its back: outward from the coil while it gathers, up as it flies.
        Vector3 radial = CoilAt(Mathf.Max(0f, back)) - centre;
        Vector3 skyward = Vector3.ProjectOnPlane(Vector3.up, forward);
        if (skyward.sqrMagnitude < 1e-5f) skyward = -setup.Aim;
        float straight = now.Thrown < 0f ? 0f : Ease(0f, .22f, now.Thrown);
        Vector3 coiled = Vector3.ProjectOnPlane(radial, forward).normalized;
        Vector3 backbone = Vector3.Slerp(coiled, skyward.normalized, straight);
        backbone = Vector3.ProjectOnPlane(backbone, forward);
        if (backbone.sqrMagnitude < 1e-6f) backbone = skyward;
        var frame = Quaternion.LookRotation(forward, backbone.normalized);
        // The tail beats: an S running down the body, strong in the dive, a slow breath while it gathers.
        float reach = Mathf.Clamp01((back - .8f) / length);
        float beat = now.Thrown < 0f
            ? .05f * Mathf.Sin(back * 1.1f - now.Time * 3.4f)
            : Mathf.Lerp(.12f, .6f, Ease(0f, .5f, now.Thrown)) * Mathf.Sin(back * .85f - now.Thrown * 13f);
        Vector3 offset = (frame * Vector3.up * .75f + frame * Vector3.right * .5f) * (beat * reach * setup.Scale);
        return (at + offset, frame);
    }

    private bool Flying()
    {
        Build(now.Target);
        float thrown = now.Thrown, scale = setup.Scale;
        // The coil lets go in a burst.
        float go = 1f - Mathf.Clamp01(thrown / .22f);
        if (go > 0f)
        {
            Flash(leaves, (1.1f + 1.6f * (1f - go)) * scale, go, thrown * 8f);
            for (int i = 0; i < 12; i++)
            {
                float a = i * .5236f + Hash(i);
                Vector3 out_ = right * Mathf.Cos(a) + up * Mathf.Sin(a);
                Splash(centre + out_ * ((1f + 2.2f * (1f - go)) * scale), (.35f + .3f * Hash(i + 4)) * scale, Fade(Foam, go), i);
            }
        }
        if (now.Bite >= DiveUnder) return false;
        float fall = Mathf.Clamp01(thrown / Mathf.Max(.05f, setup.Flight));
        float bite = now.Bite;
        // Full well before it bites; once in, it runs on and shrinks into the water it throws up.
        float size = setup.Radius * Mathf.Lerp(FormSize, BiteSize, Ease(0f, .85f, fall)) * Mathf.Lerp(1f, .3f, Ease(.05f, DiveUnder, bite));
        float gape = bite < -.07f ? Mathf.Lerp(1.3f, .75f, Mathf.Sin(Mathf.PI * Mathf.InverseLerp(0f, .85f, fall))) : Mathf.Lerp(1.3f, -.85f, Mathf.InverseLerp(-.07f, 0f, bite));

        // Strokes of water drawn out from the tail and the tips of the fins, back along the way it came, stars among them.
        float wake = Ease(0f, .12f, thrown) * (1f - Ease(-.02f, .26f, bite));
        if (wake > 0f)
        {
            float tail = size * TailRadii * .93f;
            // Where on the body (metres behind the head) and where off its axis (in radii: sideways, up), how wide and how long.
            var roots = new[] { (tail, 0f, .6f, .95f, 5.2f), (size * 3.3f, 1.9f, -.9f, .5f, 3.8f), (size * 3.3f, -1.9f, -.9f, .5f, 3.8f), (size * 3.6f, 0f, 2.1f, .45f, 3.4f) };
            for (int k = 0; k < roots.Length; k++)
            {
                var (from, side, lift, wide, long_) = roots[k];
                path.Clear();
                for (int j = 0; j < 24; j++)
                {
                    float u = j / 23f;
                    var here = Spine(from + u * long_ * scale);
                    float hold = size * (1f - .55f * u);
                    path.Add(here.At + here.Frame * Vector3.right * (side * hold) + here.Frame * Vector3.up * (lift * hold + Mathf.Sin(u * 4f - now.Time * 12f + k * 2f) * .12f * u * scale));
                }
                Stroke(wide * size, Foam, Deep, wake);
            }
            Wrap(size, .25f, 1f, wake * .8f, now.Time);
            for (int i = 0; i < 30; i++)
            {
                float q = Mathf.Repeat(now.Time * (1.1f + .8f * Hash(i)) + Hash(i * 5), 1f);
                int seed = i * 13 + Mathf.FloorToInt(now.Time * (1.1f + .8f * Hash(i)) + Hash(i * 5)) * 7;
                Vector3 at = Spine(size * 2f + Hash(seed) * (tail + 2.5f * scale)).At + (right * (Hash(seed + 1) - .5f) + up * (Hash(seed + 2) - .5f)) * ((1.2f + 1.4f * q) * scale);
                if (at.y < setup.Feet.y + .1f) continue;
                float alpha = wake * Mathf.Sin(Mathf.PI * q);
                if (i % 3 == 0) Splash(at, (.18f + .3f * q) * scale, Fade(Foam, alpha * .8f), seed);
                else Star(at, (.09f + .17f * Hash(seed + 3)) * scale, Fade(i % 3 == 1 ? White : Teal, alpha), q * 4f);
            }
        }
        // Light about its head.
        var head = Spine(0f);
        if (bite < 0f) halo.Sprite(head.At - head.Frame * Vector3.forward * (size * 2f), size * 4.5f, Fade(Abyss, .35f), right, up);
        model.DrawAlong(spine, size, setup.Feet.y, gape, thrown * 2.4f, 1f);
        return true;
    }

    // ---- the bite ----

    // A round shaft of water standing on the floor, wide at its foot. u = around, v = metres up / 4.
    private void Tube(Vector3 root, float tall, float low, float high, Color near, Color far, float turned)
    {
        const int around = 18, rows = 18;
        int first = -1;
        for (int i = 0; i <= rows; i++)
        {
            float v = i / (float)rows;
            float radius = Mathf.Lerp(low, high, Mathf.Sqrt(v)) * (1f + .12f * Mathf.Sin(v * 13f - now.Time * 21f));
            Color color = Color.Lerp(near, far, Ease(.35f, 1f, v));
            for (int j = 0; j <= around; j++)
            {
                float turn = j / (float)around * Mathf.PI * 2f;
                Vector3 outward = new(Mathf.Cos(turn), 0f, Mathf.Sin(turn));
                int k = column.Vertex(root + Vector3.up * (v * tall) + outward * radius, new Vector2(j / (float)around + turned, v * tall / 4f - now.Time * 1.4f), color, outward);
                if (first < 0) first = k;
            }
        }
        for (int i = 0; i < rows; i++)
            for (int j = 0; j < around; j++)
            {
                int k = first + i * (around + 1) + j;
                column.Quad(k, k + 1, k + around + 2, k + around + 1);
            }
    }

    private void Biting(float since)
    {
        if (since >= 1.35f) return;
        float scale = setup.Scale, hit = setup.Radius;
        Vector3 point = now.Target + Vector3.up * .03f;

        // The column bursts up very fast and falls apart.
        float rise = 1f - Mathf.Pow(1f - Mathf.Clamp01(since / .12f), 3f);
        float column_ = 1f - Ease(.2f, .75f, since);
        if (column_ > 0f)
        {
            float tall = (3f + 5.5f * rise) * scale * rise;
            float thin = 1f - .55f * Ease(.1f, .7f, since);
            path.Clear();
            for (int i = 0; i < 14; i++) path.Add(point + Vector3.up * (tall * 1.1f * i / 13f));
            halo.Ribbon(path, u => hit * .75f * thin * (1f - .5f * u), u => Fade(Color.Lerp(Aqua, Abyss, u), column_ * .65f * (1f - u * u)), view);
            Tube(point, tall, hit * .42f * thin, hit * .2f * thin, Fade(Aqua, column_), Fade(Deep, 0f), 0f);
            Tube(point, tall * .85f, hit * .2f * thin, hit * .07f * thin, Fade(White, column_), Fade(Foam, 0f), .37f);
            // Its body and an unbroken heart, so it never reads as separate threads.
            floor.Ribbon(path, u => hit * .27f * thin * Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .82f + .12f)), u => Fade(Color.Lerp(Foam, Aqua, u), column_ * (1f - u * u * u)), view);
            floor.Ribbon(path, u => hit * .11f * thin * (1f - u), u => Fade(White, column_ * (1f - u * u)), view);
            // Thick tongues of water twisting up the shaft, each to its own height.
            for (int k = 0; k < 5; k++)
            {
                path.Clear();
                for (int j = 0; j < 18; j++)
                {
                    float u = j / 17f;
                    float turn = k * 1.2566f + u * 2.4f - since * 6f;
                    path.Add(point + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (hit * (.22f - .08f * u + .1f * u * u * u) * thin) + Vector3.up * (tall * u * (.6f + .4f * Hash(k + 2))));
                }
                Stroke((.65f + .35f * Hash(k + 7)) * scale * thin, Aqua, Foam, column_, u => Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .84f + .12f)) * (1f - .6f * u * u));
                Splash(path[path.Count - 1], (.45f + .3f * Hash(k)) * scale, Fade(Foam, column_), k);
            }
            for (int i = 0; i < 14; i++)
            {
                float turn = i * 2.39996f, out_ = hit * (.1f + .26f * Hash(i + 2));
                float high = tall * (.35f + .6f * Hash(i + 5));
                float fall = Ease(.1f, .75f, since);
                path.Clear();
                for (int j = 0; j < 18; j++)
                {
                    float u = j / 17f;
                    // Up from the foot, then bending out and over at the top.
                    float curl = out_ * (1f + (2.2f * u * u) * (.5f + Hash(i + 8)) + fall);
                    float lift = high * (u - .22f * u * u * u * u) - 3.2f * fall * fall * u;
                    path.Add(point + new Vector3(Mathf.Cos(turn + u * .5f), 0f, Mathf.Sin(turn + u * .5f)) * (curl * thin) + Vector3.up * Mathf.Max(0f, lift));
                }
                Stroke((.22f + .2f * Hash(i + 1)) * scale, Aqua, Foam, column_, u => Mathf.Sin(Mathf.PI * Mathf.Clamp01(u * .86f + .1f)) * (1f + .5f * u));
                var top = path[path.Count - 1];
                if (i % 2 == 0) Splash(top, (.4f + .35f * Hash(i + 3)) * scale, Fade(Foam, column_), i);
                else Star(top, (.18f + .2f * Hash(i + 4)) * scale, Fade(White, column_), since * 4f);
            }
        }

        // The star of her magic, and water and stars thrown out of it.
        float flash = 1f - Mathf.Clamp01(since / .38f);
        if (flash > 0f)
        {
            Vector3 at = point + Vector3.up * (1.6f * scale);
            Flash(at, (2.7f + 2.7f * (1f - flash)) * scale, flash, since * 4f);
            // The cross of the star, across the whole blow.
            Vector3 cross = at;
            float wide = (4.5f + 2f * (1f - flash)) * scale;
            Clear(ref cross, ref wide, .9f);
            Star(cross, wide, Fade(White, flash), .3f);
            halo.Sprite(point, hit * (.6f + .9f * (1f - flash)), Fade(Foam, flash * .9f), Vector3.right, Vector3.forward);
        }
        for (int i = 0; i < 34; i++)
        {
            float p = since / (.45f + .5f * Hash(i + 7));
            if (p >= 1f) continue;
            float turn = i * 2.39996f, speed = .45f + .8f * Hash(i + 3);
            float out_ = hit * speed * (1f - (1f - p) * (1f - p));
            float height = (.3f + (2f + 3.5f * Hash(i + 9)) * p - 4.2f * p * p) * scale;
            Vector3 at = point + new Vector3(Mathf.Cos(turn) * out_, Mathf.Max(.05f, height), Mathf.Sin(turn) * out_);
            if (i % 2 == 0) Splash(at, (.35f + .45f * Hash(i + 4)) * scale * (.6f + .8f * p), Fade(Color.Lerp(White, Aqua, p), 1f - p * p), i / 2);
            else Star(at, (.16f + .3f * Hash(i + 11)) * scale, Fade(i % 4 == 1 ? White : Teal, 1f - p * p), p * 5f);
        }

        Ring(point, since);
        Crack(point, since);
    }

    // The one wave that runs out of the bite: it rises, curls over and dissolves.
    private void Ring(Vector3 point, float since)
    {
        float p = since / .68f;
        if (p >= 1f) return;
        const int around = 56, rows = 6;
        float hit = setup.Radius, scale = setup.Scale;
        float reach = hit * Mathf.Lerp(.35f, 1.15f, 1f - Mathf.Pow(1f - p, 2.2f));
        float rise = Ease(0f, .16f, p) * (1f - Ease(.35f, 1f, p));
        float fade = 1f - Ease(.4f, .95f, p);
        var profile = new[] { new Vector2(-1.15f, 0f), new Vector2(-.5f, .34f), new Vector2(-.12f, .8f), new Vector2(.28f, 1f), new Vector2(.56f, .86f), new Vector2(.54f, .55f) };
        var colors = new[] { Deep, Aqua, Aqua, Foam, White, Aqua };
        int first = -1;
        for (int j = 0; j <= around; j++)
        {
            float turn = j / (float)around * Mathf.PI * 2f;
            Vector3 out_ = new(Mathf.Cos(turn), 0f, Mathf.Sin(turn));
            float high = 1.35f * scale * rise * Lump(turn, p);
            for (int row = 0; row < rows; row++)
            {
                // The foot of the wall is only a hint, so it never closes into a bowl.
                int k = waves.Vertex(point + out_ * (reach + profile[row].x * high) + Vector3.up * (profile[row].y * high), new Vector2(j / (float)around * 5f, row / (rows - 1f)), Fade(Color.Lerp(colors[row], Aqua, row == 4 ? .55f : 0f), fade * Mathf.Clamp01(.2f + row * .26f) * Mathf.Lerp(1f, Gap(turn, p), row / (rows - 1f))));
                if (first < 0) first = k;
            }
        }
        for (int j = 0; j < around; j++)
            for (int row = 0; row < rows - 1; row++)
            {
                int k = first + j * rows + row;
                waves.Quad(k, k + rows, k + rows + 1, k + 1);
            }
        path.Clear();
        for (int j = 0; j <= around; j++)
        {
            float turn = j / (float)around * Mathf.PI * 2f;
            float high = 1.35f * scale * rise * Lump(turn, p);
            path.Add(point + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (reach + .38f * high) + Vector3.up * (.97f * high));
        }
        froth.Ribbon(path, u => .3f * scale * rise, u => Fade(Foam, fade * .8f * Gap(u * Mathf.PI * 2f, p)), view, 2.2f * scale);
        for (int i = 0; i < 30; i++)
        {
            float turn = i * .2094f + Hash(i);
            Vector3 at = point + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (reach + .4f * scale) + Vector3.up * (1.35f * scale * rise * (.8f + .6f * Hash(i + 2)));
            Splash(at, (.25f + .3f * Hash(i + 5)) * scale, Fade(Foam, rise * fade), i);
        }
    }

    // How whole the wave is at `turn`: near nothing in its gaps.
    private static float Gap(float turn, float p) => Mathf.Clamp01((Lump(turn, p) - .36f) * 2.6f);

    // How high the wave stands at `turn`: tall tongues and low gaps, shifting as it runs out.
    private static float Lump(float turn, float p)
        => .3f + .7f * Mathf.Abs(Mathf.Sin(turn * 4f + p * 5f)) * (.65f + .35f * Mathf.Sin(turn * 11f - p * 7f));

    // The floor breaks in lines of water from the bite, each with a branch, hot at first; they dry from their ends back.
    private void Crack(Vector3 point, float since)
    {
        float fade = 1f - Ease(.55f, 1.3f, since);
        if (fade <= 0f) return;
        float grown = Ease(0f, .2f, since), left = 1f - .65f * Ease(.5f, 1.3f, since), hit = setup.Radius, scale = setup.Scale;
        float hot = 1f - Ease(.05f, .45f, since);
        halo.Sprite(point, hit * 1.05f * grown, Fade(Abyss, .6f * fade), Vector3.right, Vector3.forward);
        swirl.Sprite(point + Vector3.up * .008f, hit * .6f * grown, Fade(Color.Lerp(Aqua, Foam, hot), .75f * fade), Quaternion.Euler(0f, since * 60f, 0f) * Vector3.right, Quaternion.Euler(0f, since * 60f, 0f) * Vector3.forward);
        for (int i = 0; i < 11; i++)
        {
            float turn = i * .571f + .45f * Hash(i + 3);
            float length = hit * (.35f + .65f * Hash(i + 6)) * grown * left;
            Vector3 Along(float u, float start, float bend)
            {
                float a = start + bend * u * u + Mathf.Sin(u * 6f + i * 2f) * .07f;
                return point + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (u * length) + Vector3.up * .02f;
            }
            float bend = (Hash(i + 9) - .5f) * .9f;
            for (int branch = 0; branch < 2; branch++)
            {
                path.Clear();
                for (int j = 0; j < 16; j++)
                {
                    float u = j / 15f;
                    if (branch == 0) path.Add(Along(u, turn, bend));
                    else
                    {
                        var fork = Along(.45f, turn, bend);
                        float a = turn + bend * .3f + (i % 2 == 0 ? .7f : -.7f) + u * .35f * (i % 2 == 0 ? 1f : -1f);
                        path.Add(fork + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (u * length * .38f));
                    }
                }
                float wide = (branch == 0 ? .28f : .17f) * (.6f + .8f * Hash(i + 12)) * scale;
                halo.Ribbon(path, u => wide * 1.9f * (1f - u), u => Fade(Color.Lerp(Deep, Abyss, u), fade * .45f), Vector3.down);
                flow.Ribbon(path, u => wide * 1.3f * Mathf.Sin(Mathf.PI * (.12f + .88f * u)), u => Fade(Color.Lerp(Foam, Aqua, Mathf.Max(u, 1f - hot)), fade * (1f - u * .6f)), Vector3.down, 2.4f * scale);
                froth.Ribbon(path, u => wide * .6f * (1f - u), u => Fade(Color.Lerp(Foam, Aqua, u), fade * (.35f + .65f * hot) * (1f - u)), Vector3.down, 1.8f * scale);
            }
        }
    }

    // ---- what is left ----

    private void Ending(float since)
    {
        float scale = setup.Scale;
        // Where she hung she comes apart into water.
        float pour = since / .6f;
        if (pour < 1f)
        {
            Vector3 body = setup.Feet + setup.Hover + Vector3.up * (.45f * scale);
            Flash(body, (.7f + .6f * pour) * scale, 1f - Mathf.Clamp01(since / .18f), since * 6f);
            for (int i = 0; i < 18; i++)
            {
                float q = Mathf.Clamp01((pour - Hash(i) * .25f) / .75f);
                if (q <= 0f || q >= 1f) continue;
                Vector3 start = body + right * ((Hash(i + 3) - .5f) * .8f * scale) + Vector3.up * ((Hash(i + 5) - .5f) * 1.1f * scale);
                Vector3 at = start + Vector3.down * (q * q * (start.y - setup.Feet.y)) + right * ((Hash(i + 7) - .5f) * q * scale);
                if (i % 3 == 0) Splash(at, (.2f + .25f * q) * scale, Fade(Foam, 1f - q), i);
                else
                {
                    water.Streak(at + Vector3.up * ((.25f + .4f * q) * scale), at, .06f * scale, 1f - q, view);
                    if (i % 3 == 1) Star(at, .14f * scale, Fade(White, 1f - q), q * 3f);
                }
            }
        }
        // Sparse rain with stars where it bit.
        for (int i = 0; i < 30; i++)
        {
            float q = (since - .28f - Hash(i + 2) * .8f) / .34f;
            if (q <= 0f || q >= 1f) continue;
            float turn = i * 2.39996f, out_ = setup.Radius * .95f * Mathf.Sqrt(Hash(i * 7 + 1));
            Vector3 place = now.Target + new Vector3(Mathf.Cos(turn) * out_, 0f, Mathf.Sin(turn) * out_);
            float low = 3.4f * scale * (1f - q);
            if (i % 3 == 0) Star(place + Vector3.up * (low + .1f), .17f * scale, Fade(White, Mathf.Sin(Mathf.PI * q)), q * 4f);
            else water.Streak(place + Vector3.up * (low + .6f), place + Vector3.up * low, .028f, .75f * Mathf.Sin(Mathf.PI * q), view);
            if (q > .85f) water.Ripple(place + Vector3.up * .025f, .24f * Mathf.InverseLerp(.85f, 1f, q) + .05f, .03f, (1f - q) * 5f);
        }
        Rising(since - setup.Home);
    }

    // At her place: a turning pool, water winding up round her as she comes, a few stars that rise and fade.
    private void Rising(float back)
    {
        if (back < 0f) return;
        float scale = setup.Scale, left = Mathf.Max(.2f, setup.Recovery - setup.Home);
        float settle = 1f - Ease(left * .6f, left, back);
        if (settle <= 0f) return;
        Vector3 foot = setup.Feet + Vector3.up * .025f;
        float grown = Ease(0f, .14f, back);
        float spin = back * 6.5f;
        Vector3 a = new(Mathf.Cos(spin), 0f, Mathf.Sin(spin)), b = new(-a.z, 0f, a.x);
        halo.Sprite(foot, 1.7f * scale * grown, Fade(Abyss, .65f * settle), Vector3.right, Vector3.forward);
        swirl.Sprite(foot + Vector3.up * .01f, 1.45f * scale * grown, Fade(Foam, settle), a, b);
        aura.Sprite(foot + Vector3.up * .02f, 1.1f * scale * grown, Fade(Aqua, .8f * settle), b, -a);
        Flash(foot + Vector3.up * (.6f * scale), (.8f + 1.2f * Mathf.Clamp01(back / .2f)) * scale, 1f - Mathf.Clamp01(back / .2f), back * 5f);
        float winding = Ease(0f, .12f, back) * (1f - Ease(.4f, .8f, back));
        if (winding > 0f)
            for (int k = 0; k < 4; k++)
            {
                path.Clear();
                float high = (.4f + 1.7f * Ease(0f, .45f, back)) * scale;
                for (int j = 0; j < 22; j++)
                {
                    float u = j / 21f;
                    float turn = k * 1.5708f + u * 4.2f + back * 9f;
                    path.Add(foot + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * ((.85f - .45f * u) * scale) + Vector3.up * (u * high));
                }
                Band(.2f * scale, Deep, Foam, winding * .9f, .3f);
            }
        for (int i = 0; i < 12; i++)
        {
            float q = (back - .08f - .35f * Hash(i + 1)) / .75f;
            if (q <= 0f || q >= 1f) continue;
            float turn = i * 2.39996f;
            Vector3 at = foot + new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * ((.35f + .6f * Hash(i + 4)) * scale) + Vector3.up * ((.3f + 2.1f * q) * scale);
            Star(at, (.1f + .16f * Hash(i + 6)) * scale, Fade(i % 3 == 0 ? Teal : White, Mathf.Sin(Mathf.PI * q) * settle), q * 2f);
        }
    }
}
#endif
