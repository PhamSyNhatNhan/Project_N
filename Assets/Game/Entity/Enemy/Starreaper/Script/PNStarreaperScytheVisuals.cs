#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;

// The pictures of the three forms of the scythe skill in the Starreaper's own hands (PNStarreaperScytheViews places them by the cast's age): the bow becomes the scythe, is raised while its violet veins light up, strikes, and becomes
// the bow again. What flies or lies on the floor afterwards is drawn by the blade and the blasts themselves (PNStarreaperCrescent, PNStarreaperScytheBlasts).
public abstract class PNStarreaperFormVisual : IPNStarreaperHeld
{
    protected const float Leave = .20f, Wide = 1.35f, Grown = 1.12f, Swinging = 1.42f; private const float TakeOut = .28f, Resting = .92f;
    protected readonly Transform Home; protected readonly PNStarreaperScythe Scythe; protected readonly PNStarchanterTone Tone; protected readonly PNStarreaperEnergyMesh Floor, Air; private readonly float end, back;
    protected PNVisualActor Actor { get; private set; }
    protected float Age { get; private set; }
    protected float Left { get; private set; } = -1f;                                       // seconds since the cast ended, or -1
    protected float Size { get; private set; } = 1f;
    protected float Side { get; private set; } = 1f;
    protected bool Disposed { get; private set; }
    protected float Alive => Left >= 0f ? 1f - Mathf.Clamp01(Left / Leave) : 1f;
    public bool Finished => Disposed || Left >= Leave;
    public bool ShowsBow { get; private set; } = true;
    public float BowDissolve { get; protected set; }
    public float Glow => Scythe.Glow;
    public Transform ScytheNode => Scythe.Node;
    // `end`: when the cast is over, `struck`: when its last strike falls.
    protected PNStarreaperFormVisual(Transform home, float bowHeight, float end, float struck, int room = 128)
    {
        Home = home; this.end = end; back = Mathf.Min(.5f, (end - struck) * .5f);
        try { Tone = new PNStarchanterTone(home, "Starreaper scythe") { Paint = PNStarreaperArrowTail.Violet }; Scythe = new PNStarreaperScythe(home, bowHeight); Floor = new PNStarreaperEnergyMesh(home, "Starreaper scythe floor", 224 + 12 * 9); Floor.OnFloor(); Air = new PNStarreaperEnergyMesh(home, "Starreaper scythe air", room); }
        catch { Dispose(); throw; }
    }
    public void SetAge(float seconds) { if (Left < 0f) Age = seconds; }
    public virtual void End() { if (Left < 0f) Left = 0f; }

    // 1 = the bow, 0 = the scythe: it is taken out as the cast begins.
    protected virtual float Bow => 1f - Mathf.SmoothStep(0f, 1f, Age / TakeOut);
    protected virtual bool Away => false;                                                    // nothing is in its hands
    protected virtual float Gone => 0f;                                                      // how far the scythe is dissolved
    protected abstract PNStarreaperHold Pose();
    protected abstract float Shine();
    protected abstract void Paint(Camera camera);
    protected virtual void Body(Camera camera) { }
    public void Draw(float dt, PNVisualActor puppet, Transform bow, Camera camera)
    {
        if (Disposed || puppet == null || camera == null) return; Actor = puppet; Size = puppet.transform.localScale.x; Side = puppet.FacingLeft ? -1f : 1f; if (Left >= 0f) { Left += Mathf.Max(0f, dt); Age += Mathf.Max(0f, dt); }
        Body(camera); float turning = Mathf.Clamp01((Age - (end - back)) / back), turned = Mathf.Max(Mathf.Clamp01(Bow), Mathf.SmoothStep(0f, 1f, turning)); ShowsBow = turned >= 1f || Left >= 0f && turned > .5f;
        bool shown = !Away && turned < 1f && !(Left >= 0f && ShowsBow); Scythe.Show(shown);
        if (shown)
        {
            var hold = Pose(); if (turned > 0f) hold = PNStarreaperHold.Between(hold, PNStarreaperScythe.AsBow(bow, Side), turned);
            Scythe.Put(hold, Size, Mathf.Lerp(Wide, 1f, turned)); Scythe.Grow(1f, turned); Scythe.Light(Age, Gone, 1f - turned, Shine() * Alive);
        }
        Tone.Begin(Age); Floor.Begin(Age); Air.Begin(Age); Paint(camera); if (shown) Scythe.Halo(Tone, camera);
        if (turning > 0f && turning < 1f && shown) for (int i = 0; i < 12; i++) { float u = PNStarchanterTone.Hash(i + 5), aside = PNStarchanterTone.Hash(i + 9) - .5f; Tone.Grain(camera, Scythe.Node.TransformPoint(new Vector3(aside * .10f, Mathf.Lerp(-.40f, .28f, u), 0)), camera.transform.right * aside * 2f, i, turning * back - .12f * u, .24f, .45f, .55f, .8f); }
        Tone.End(); Floor.End(); Air.End();
    }

    // ---- what the three share ----
    protected Vector3 Hands => Home.position + Vector3.up * (.29f * Size);
    protected Vector3 OnBody(float ahead, float up) => Actor.transform.TransformPoint(new Vector3(Side * ahead, up, -.03f));
    protected PNStarreaperHold Upright(float ahead, float up, float lean, float turned, float big) => new PNStarreaperHold(OnBody(ahead, up), PNStarreaperScythe.Upright(Actor, Side, lean, turned), big);
    protected PNStarreaperHold Rest() => Upright(.30f, .58f * Resting, -5f, 0f, Resting);
    // The blade at the part `u` of a way that `dir` gives (from the hands), `reach` metres out, its point ahead.
    protected PNStarreaperHold Along(Func<float, Vector3> dir, float u, float reach, float big = Swinging)
    {
        var shaft = dir(u).normalized; var tip = dir(u + .02f).normalized - dir(u - .02f).normalized; tip = (tip - shaft * Vector3.Dot(tip, shaft)).normalized; reach *= Size;
        return new PNStarreaperHold(Hands + shaft * Mathf.Max(.05f, reach - Scythe.Mounted * big * Size), PNStarreaperScythe.Held(tip, shaft), big);
    }
    // Rises to `full` until `strike`, shines most just then, and is dark again `fade` seconds later.
    protected static float Charge(float age, float from, float strike, float fade, float full = 1.1f, float peak = 1.7f)
        => age <= from ? 0f : age < strike ? Mathf.Lerp(.12f, full, Mathf.Pow(Mathf.InverseLerp(from, strike, age), 1.6f)) : peak * (1f - Mathf.Clamp01((age - strike) / fade));
    // What the blade leaves in the air: black with violet veins, whole where the blade is and coming apart behind it. `t`: seconds since the swing began, `swing`: how long it takes; `length`: of its way, in metres.
    protected void Sheet(Func<float, Vector3> dir, float inner, float outer, float t, float swing, float seconds, float length, int parts = 22)
    {
        if (t <= 0f || t >= swing + seconds) return; float head = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / swing)), ratio = length / (outer - inner); inner *= Size; outer *= Size;
        for (int lit = 0; lit < 2; lit++)
        {
            Vector3 innerA = default, outerA = default; float goneA = 0f, atA = 0f, broadA = 0f; var lift = Vector3.up * (.004f * lit);
            for (int k = 0; k <= parts; k++)
            {
                float u = k / (float)parts, at = u * head, passed = t - at * swing, gone = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(passed / (seconds * (.60f + .40f * at)))), broad = Mathf.Min(Mathf.SmoothStep(0f, 1f, u / .55f), Mathf.SmoothStep(0f, 1f, (1f - u) / .18f));
                var ray = dir(at).normalized; var innerB = Hands + ray * inner + lift; var outerB = Hands + ray * outer + lift; if (k > 0) Air.Slash(lit == 1, innerA, outerA, innerB, outerB, ratio, atA, at, goneA, gone, broadA, broad, Alive); innerA = innerB; outerA = outerB; goneA = gone; atA = at; broadA = broad;
            }
        }
    }
    public virtual void Dispose() { if (Disposed) return; Disposed = true; Scythe?.Dispose(); Tone?.Dispose(); Floor?.Dispose(); Air?.Dispose(); }
}

// The moon cut: it dissolves with its bow, comes out of the dark with the scythe already raised, and cuts: in from one side, in from the other, then down from above. The sheet each cut leaves belongs to it until the moment of the
// cut; from then on the blade that flies off draws the same sheet (PNStarreaperCutWay), so nothing stays behind.
public sealed class PNStarreaperMoonCutVisual : PNStarreaperFormVisual
{
    private const float Lead = .13f, Through = .07f, Arrive = .16f, Reach = .66f, Past = 1.35f, Handed = .05f; private const int Parts = 24;
    private readonly PNStarreaperCutTimes times; private readonly float[] sides; private readonly PNStarreaperDarkBody darkness; private readonly Vector3[] ways; private Vector3 left, at; private bool there; private Vector3 way;
    public PNStarreaperMoonCutVisual(Transform home, float bowHeight, PNStarreaperCutTimes times, float[] sides, Vector3 way) : base(home, bowHeight, times.End, times.Cut(times.Count - 1))
    { this.times = times; this.sides = sides; this.way = way; left = at = home.position; ways = new Vector3[times.Count]; try { darkness = new PNStarreaperDarkBody(home); } catch { Dispose(); throw; } }
    public void Appeared(Vector3 where, Vector3 toward) { there = true; at = where; way = toward; }
    public void Cut(int index, Vector3 toward) { if (index >= 0 && index < ways.Length) { ways[index] = toward; way = toward; } }
    public override void End() { base.End(); darkness?.Restore(); }
    private float Vanish => Mathf.Clamp01(Age / times.Appear);
    protected override bool Away => Age < times.Appear;
    protected override float Gone => Left >= 0f ? 0f : 1f - Mathf.Clamp01((Age - times.Appear) / Arrive);
    protected override float Bow => Away ? 1f : 0f;
    protected override void Body(Camera camera)
    {
        if (Away) left = Home.position; else if (!there) at = Home.position; float gone = Left >= 0f ? 0f : Away ? Vanish : 1f - Mathf.Clamp01((Age - times.Appear) / Arrive); BowDissolve = Away ? Vanish : 0f; darkness.Draw(Actor, gone, Age, camera);
    }
    private bool Last(int i) => i + 1 >= times.Count;
    private Vector3 Dir(int i, float u) { var toward = ways[i] == Vector3.zero ? way : ways[i]; bool last = Last(i); return PNStarreaperCutWay.Dir(toward, last ? 0f : sides[i], last, u, last ? PNStarreaperCutWay.Up(toward, PNViewCamera.Current) : Vector3.up); }
    private float Begin(int i) => times.Cut(i) - Lead;
    // How far the scythe is along its way `t` seconds after the swing began: 1 just at the cut. A cut from above falls faster and faster and stops in the floor.
    private float Swing(int i, float t) => Last(i) ? t < Lead ? Mathf.Pow(Mathf.Clamp01(t / Lead), 1.8f) : 1f + .05f * Mathf.Clamp01((t - Lead) / Through) : Past * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / (Lead + Through))) * .9992f;
    private PNStarreaperHold Swung(int i, float t) => Along(x => Dir(i, x), Swing(i, t), Reach);
    protected override PNStarreaperHold Pose()
    {
        float pull = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(times.Appear, Begin(0), Age)), over = 180f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(times.Appear + .03f, times.Appear + .25f, Age))); var raised = Upright(Mathf.Lerp(.05f, -.05f, pull), .37f + .08f * pull, -Mathf.Lerp(12f, 50f, pull) - Mathf.Sin(Age * 46f) * .8f * pull, over, Grown);
        if (Age < Begin(0)) return raised; int i = 0; while (i + 1 < times.Count && Age >= Begin(i + 1)) i++; float t = Age - Begin(i), whole = Lead + Through;
        if (t < whole) { var hold = Swung(i, t); return i == 0 ? PNStarreaperHold.Between(raised, hold, Mathf.Clamp01(t / (Lead * .5f))) : hold; }
        if (i + 1 < times.Count) return PNStarreaperHold.Between(Swung(i, whole), Swung(i + 1, 0f), Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(whole, times.Interval, t)));
        return PNStarreaperHold.Between(Swung(i, whole), Rest(), Mathf.SmoothStep(0f, 1f, (t - whole - .16f) / .30f));
    }
    protected override float Shine()
    {
        if (Age < times.Cut(0)) return Charge(Age, times.Appear, times.Cut(0), .3f); int i = 0; while (i + 1 < times.Count && Age >= times.Cut(i + 1)) i++; float since = Age - times.Cut(i);
        return i + 1 < times.Count ? Mathf.Lerp(1.7f, .75f, Mathf.Clamp01(since / times.Interval * 1.4f)) : 1.7f * (1f - Mathf.Clamp01(since / .3f));
    }
    protected override void Paint(Camera camera)
    {
        PNStarreaperDarkBody.Pool(Tone, camera, left, Age, true, times.Appear, 0); PNStarreaperDarkBody.Pool(Tone, camera, at, Age - times.Appear, false, times.Appear, 1); var front = -camera.transform.forward * .004f;
        for (int i = 0; i < times.Count; i++)
        {
            float t = Age - Begin(i); if (t <= 0f) break; float head = Mathf.Min(1f, Swing(i, t)), going = Mathf.Clamp01((t - Lead) / Handed);
            if (going < 1f && head > .02f) for (int lit = 0; lit < 2; lit++)
            {
                Vector3 innerA = default, outerA = default; float atA = 0f, goneA = 0f, broadA = 0f;
                for (int k = 0; k <= Parts; k++)
                {
                    float u = k / (float)Parts, along = u * head, gone = Mathf.Max(going, .30f * (1f - u) * (1f - head)), broad = Mathf.Min(Mathf.Pow(4f * along * (1f - along), .5f) + (1f - head), Mathf.SmoothStep(0f, 1f, u / .3f)); var ray = Dir(i, along); var innerB = Hands + ray * (PNStarreaperCutWay.Inner * Size) + front * lit; var outerB = Hands + ray * (PNStarreaperCutWay.Outer * Size) + front * lit;
                    if (k > 0) Air.Slash(lit == 1, innerA, outerA, innerB, outerB, 2f, atA, along, goneA, gone, broadA, broad, Alive); innerA = innerB; outerA = outerB; atA = along; goneA = gone; broadA = broad;
                }
            }
            for (int k = 0; k < 14; k++) { float u = (k + .5f) / 14f; var ray = Dir(i, u); var along = (Dir(i, u + .02f) - Dir(i, u - .02f)).normalized; Tone.Grain(camera, Hands + ray * (Mathf.Lerp(.45f, .9f, PNStarchanterTone.Hash(k + 17)) * Size), along + ray * .3f, k + i * 50, t - u * Lead, .36f, .5f, .9f * Alive, .2f); }
        }
    }
    public override void Dispose() { darkness?.Dispose(); base.Dispose(); }
}

// The eclipse: it dissolves on the floor and comes out hanging in the air over the disc with the scythe high over its head; the scythe goes slowly once round, like the shadow over the moon, while the veins of the blade light up with
// the disc below; then it brings it down, one huge cut that spans the disc: over its head, into the floor in front, through under the disc and out again behind it, 270 degrees, along the line where that splits, with a second one inside it a beat behind; and only after that it falls.
public sealed class PNStarreaperEclipseHandVisual : PNStarreaperFormVisual
{
    private const float Lead = .20f, Through = .11f, Arrive = .16f, Heavy = 2.5f, From = 100f, Sweep = 270f, Struck = 190f / 270f, Under = .80f; private const int Parts = 60; private readonly float dissolve, strike, land, wide; private readonly PNStarreaperDarkBody darkness; private Vector3 way, chord, left, below; private float height; private bool there;
    public PNStarreaperEclipseHandVisual(Transform home, float bowHeight, float dissolve, float strike, float land, float recovery, float height, float radius, Vector3 way) : base(home, bowHeight, land + recovery, strike, Parts * 2 + 8)
    { wide = radius * .92f; this.dissolve = dissolve; this.strike = strike; this.land = land; this.height = height; this.way = chord = way; left = below = home.position; try { darkness = new PNStarreaperDarkBody(home); } catch { Dispose(); throw; } }
    // Where it hangs: over which point of the floor, how high, and which way the disc's light lies.
    public void Hover(Vector3 floor, float metres, Vector3 lit, Vector3 toward) { there = true; below = floor; height = metres; way = toward; chord = PNStarreaperEclipseVisual.Chord(lit, PNViewCamera.Current); }
    public override void End() { base.End(); darkness?.Restore(); }
    protected override bool Away => Age < dissolve;
    protected override float Gone => Left >= 0f ? 0f : 1f - Mathf.Clamp01((Age - dissolve) / Arrive);
    protected override float Bow => Away ? 1f : 0f;
    protected override void Body(Camera camera)
    {
        float vanish = Mathf.Clamp01(Age / dissolve); if (Away) left = Home.position; else if (!there) below = new Vector3(Home.position.x, left.y, Home.position.z); BowDissolve = Away ? vanish : 0f;
        darkness.Draw(Actor, Left >= 0f ? 0f : Away ? vanish : 1f - Mathf.Clamp01((Age - dissolve) / Arrive), Age, camera);
    }
    // The way of the cut, from the hands: it spans the disc below, begins high behind its head and passes under the floor, straight below it as it strikes (`u` = Struck), and comes out behind. Only what is above the floor is drawn.
    private float High => Mathf.Max(.35f, height + .29f * Size - .03f);
    private Vector3 Way_(float u)
    {
        float a = (From - Sweep * u) * Mathf.Deg2Rad, x = Mathf.Cos(a), y = Mathf.Sin(a); if (y < 0f) x = Mathf.Sign(x) * Mathf.Pow(Mathf.Abs(x), .55f); return chord * (x * wide) + (y > 0f ? PNStarreaperCutWay.Up(chord, PNViewCamera.Current) * (y * 1.75f) : Vector3.down * (Mathf.Pow(-y, .8f) * (High + Under)));
    }
    // Which part of the way out from the hands, along `ray`, lies above the floor.
    private float Above(Vector3 ray) => ray.y >= -High ? 1f : High / -ray.y;
    private Vector3 Dir(float u) => Way_(u).normalized;
    private static float Swing(float t) => t < Lead ? Struck * Mathf.Pow(Mathf.Clamp01(t / Lead), 1.6f) : 1f - (1f - Struck) * Mathf.Pow(1f - Mathf.Clamp01((t - Lead) / Through), 2.4f);
    protected override PNStarreaperHold Pose()
    {
        float q = Mathf.InverseLerp(dissolve, strike - Lead, Age), round = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.12f, .68f, q)), pull = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.66f, 1f, q)), over = 180f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(dissolve + .03f, dissolve + .25f, Age)));
        var raised = Upright(Mathf.Lerp(.06f, -.05f, pull), .50f + .04f * pull, 360f * round - 8f - 46f * pull - Mathf.Sin(Age * 46f) * .8f * pull, over, Mathf.Lerp(Grown, Swinging, pull)); float t = Age - (strike - Lead); if (t <= 0f) return raised;
        var ray = Way_(Mathf.Min(.9999f, Swing(t))); var hold = Along(Dir, Swing(t), Mathf.Min(1.62f, ray.magnitude / Size * Mathf.Min(.66f, Above(ray))), Heavy); if (t < Lead) return PNStarreaperHold.Between(raised, hold, Mathf.Clamp01(t / (Lead * .45f)));
        return PNStarreaperHold.Between(hold, Rest(), Mathf.SmoothStep(0f, 1f, (Age - land - .10f) / .34f));
    }
    protected override float Shine() => Charge(Age, dissolve, strike, .3f);
    protected override void Paint(Camera camera)
    {
        PNStarreaperDarkBody.Pool(Tone, camera, left, Age, true, dissolve, 0); PNStarreaperDarkBody.Pool(Tone, camera, below + Vector3.up * height, Age - dissolve, false, dissolve, 1); PNStarreaperDarkBody.Pool(Tone, camera, below, Age - land, false, dissolve, 2);
        float t = Age - (strike - Lead); Cut(t - .04f, .36f, .68f, .38f, 3.3f, Vector3.zero); Cut(t, .50f, 1f, .50f, 1.7f, -camera.transform.forward * .006f);
        // Where the blade is in the floor just now.
        if (t > 0f && t < Lead + Through && Left < 0f) { var ray = Way_(Swing(t)); float above = Above(ray); if (above < 1f) { var spot = Hands + ray * above; Tone.Quad(PNStarchanterTone.Layer.Light, spot, camera.transform.right, camera.transform.up, 1.15f, .80f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Body, .9f)); Tone.Quad(PNStarchanterTone.Layer.Light, spot, camera.transform.right, camera.transform.up, .50f, .34f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Edge, 1f)); } }
        for (int k = 0; k < 28; k++) { float u = (k + .5f) / 28f; var ray = Dir(u); Tone.Grain(camera, Hands + Way_(u) * (Above(Way_(u)) * Mathf.Lerp(.55f, .98f, PNStarchanterTone.Hash(k + 17))), (Dir(u + .02f) - Dir(u - .02f)).normalized + ray * .3f, k, t - u * (Lead + Through), .4f, .5f, .9f * Alive, .25f); }
        // While it hangs there, darkness is drawn up from the disc into the raised blade.
        if (Age > dissolve && Age < strike && Left < 0f) for (int k = 0; k < 16; k++) { float u = Mathf.Repeat(Age * .7f + k * .618034f, 1f), a = k * 2.39996f; var from = below + new Vector3(Mathf.Cos(a) * .9f, .03f, Mathf.Sin(a) * .7f); var p = Vector3.Lerp(from, Scythe.Edge(.5f), u * u); Tone.Quad(PNStarchanterTone.Layer.Light, p, camera.transform.right, camera.transform.up, .13f * (1f - .5f * u), .17f * (1f - .5f * u), PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Under, .60f * Mathf.Sin(u * Mathf.PI) * Mathf.Clamp01((Age - dissolve) / .3f))); }
    }
    private void Cut(float t, float inner, float outer, float seconds, float seed, Vector3 front)
    {
        float swing = Lead + Through; if (t <= 0f || t >= swing + seconds) return; float head = Mathf.Min(1f, Swing(t)); Vector3 innerA = default, outerA = default; float goneA = 0f, atA = 0f, broadA = 0f, highA = 0f;
        for (int k = 0; k <= Parts; k++)
        {
            float u = k / (float)Parts, at = u * head, passed = t - swing * Mathf.Pow(at, .6f), gone = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((passed - .06f) / (seconds * (.55f + .45f * at)))), broad = Mathf.Min(Mathf.Pow(Mathf.SmoothStep(0f, 1f, u / .5f), .8f), Mathf.SmoothStep(0f, 1f, (1f - u) / .07f)); var ray = Way_(at); var innerB = Hands + ray * inner + front; var outerB = Hands + ray * outer + front;
            float highB = Mathf.Clamp01((Above(ray) - inner) / (outer - inner)); if (k > 0 && highA + highB > .02f) Air.Brush(innerA, outerA, innerB, outerB, 9f, atA, at, goneA, gone, broadA, broad, Alive, seed, false, highA, highB); innerA = innerB; outerA = outerB; goneA = gone; atA = at; broadA = broad; highA = highB;
        }
    }
    public override void Dispose() { darkness?.Dispose(); base.Dispose(); }
}

// The rush: only the circle round its target is marked. The darkness on the floor runs together under its feet and over its body, it goes down low and sets the scythe on the floor behind it, and for a moment nothing moves. Then it is off, black
// from head to foot, dark copies of it behind it, the blade dragged along: that is what cuts the thin line. In the circle it stops as if it had run into something: darkness lit from inside bursts out ahead of it (a picture only). Then the scythe comes round through that: once round itself, crossed by a second cut the
// other way, with a third deeper inside. The strike lights the whole circle for a moment. The line stays until the registered trail, which draws itself, takes it over.
public sealed class PNStarreaperRushVisual : PNStarreaperFormVisual
{
    private const float Lead = .16f, Through = .18f, Hold = .12f, Bare = .26f, Heavy = 1.9f, Low = 1.5f, Drag = .95f, Still = .12f, Flashing = .30f, Weight = 1.25f; private const int Round = 52, Layers = 3, Links = 9;
    private readonly float windup, duration, swing, radius, vanish; private readonly PNStarreaperDarkBody darkness; private readonly PNStarreaperSurge surge; private readonly IPNCameraHandle[] shakes = new IPNCameraHandle[3]; private Vector3 from, way; private float length, over = -1f; private int shaken;
    public PNStarreaperRushVisual(Transform home, float bowHeight, float windup, float duration, float swing, float recovery, float radius, float length, Vector3 way) : base(home, bowHeight, windup + duration + swing + recovery, windup + duration + swing, Round * Layers + 8 + Pulled.GetLength(0) * Links)
    { this.windup = windup; this.duration = duration; this.swing = swing; this.radius = radius; this.length = length; this.way = way; vanish = Mathf.Min(.30f, windup * .5f); from = home.position; try { darkness = new PNStarreaperDarkBody(home); surge = new PNStarreaperSurge(home, "Starreaper rush surge"); } catch { Dispose(); throw; } }
    public void Line(Vector3 origin, Vector3 toward, float metres) { from = origin; way = toward; length = metres; }
    public void Arrived() { if (over < 0f) over = Age; }
    public override void End() { base.End(); darkness?.Restore(); Settle(); }
    private void Settle() { for (int i = 0; i < shakes.Length; i++) { shakes[i]?.Dispose(); shakes[i] = null; } }
    // The camera answers the start, the stop and the strike, once each, while somebody plays.
    private void Shake(int i, float at, float strength)
    { if (Left >= 0f || Age < at || (shaken & 1 << i) != 0) return; shaken |= 1 << i; if (Application.isPlaying && Age < at + .15f) shakes[i] = PNCameraServices.Current.RequestShake(Home.gameObject, "starreaper.rush" + i, new PNShakeSpec(strength, 25f, .20f, .15f, 0f, PNShakeShape.Recoil, .5f, 1f, 0f, 8f, PNShakeFalloff.Quadratic)); }
    private float There => over >= 0f ? over : windup + duration;
    private float Hit => There + swing;
    // How far the darkness covers it, how much of a run it leaves behind it, how far the scythe is down on the floor behind it.
    private float Over => Left >= 0f ? 0f : Age < Hit + .06f ? Mathf.Clamp01((Age - windup + vanish) / vanish) : 1f - Mathf.Clamp01((Age - Hit - .06f) / Bare);
    private float Running => Left >= 0f || Age < windup ? 0f : Mathf.Clamp01((Age - windup) / .04f) * (1f - Mathf.Clamp01((Age - There) / .10f));
    private float Set => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(windup * .48f, windup * .72f, Age));
    protected override void Body(Camera camera) { darkness.Cover(Actor, Over, Running, -way, Age, camera); }
    private Vector3 Across { get { var side = Vector3.Cross(Vector3.up, way); var camera = PNViewCamera.Current; return camera != null && Vector3.Dot(side, camera.transform.forward) > 0f ? -side : side; } }       // on the side of the eye
    private float Turn => Vector3.Dot(Vector3.Cross(Vector3.up, way), Across) > 0f ? 1f : -1f;
    // Once round it, beginning behind it on the side away from the eye.
    private Vector3 Dir(float u) => Ray(Turn, Mathf.LerpUnclamped(-160f, 206f, u), .16f, .06f).normalized;
    // A level direction, raised on one side of the picture and lowered on the other by `slope`: the plane of one cut. `lift`: how high its middle lies over the hands, as a part of its reach.
    private Vector3 Ray(float turn, float degrees, float slope, float lift) { var ray = Quaternion.AngleAxis(turn * degrees, Vector3.up) * way; var camera = PNViewCamera.Current; var seen = camera != null ? Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized : Vector3.right; return ray + Vector3.up * (lift + slope * Vector3.Dot(ray, seen)); }
    // The scythe behind it with its point in the floor.
    private PNStarreaperHold Dragged()
    {
        var shaft = (-way + Vector3.down * .20f + Across * .10f).normalized; var tip = Vector3.down + Across * .55f - way * .15f; tip = (tip - shaft * Vector3.Dot(tip, shaft)).normalized; var hands = Hands + Vector3.up * (.012f * Mathf.Sin(Age * 90f) * Running);
        return new PNStarreaperHold(hands + shaft * Mathf.Max(.05f, Drag * Size - Scythe.Mounted * Low * Size), PNStarreaperScythe.Held(tip, shaft), Low);
    }
    protected override PNStarreaperHold Pose()
    {
        float pull = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(windup * .20f, windup * .50f, Age)), down = Set; float t = Age - (Hit - Lead);
        if (t < 0f) { var raised = Upright(Mathf.Lerp(.04f, -.10f, pull), .42f, -Mathf.Lerp(10f, 62f, pull), 0f, Mathf.Lerp(Grown, Low, pull)); return down <= 0f ? raised : down >= 1f ? Dragged() : PNStarreaperHold.Between(raised, Dragged(), down); }
        var hold = Along(Dir, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / (Lead + Through))), radius / Size * .70f, Heavy); if (t < .06f) hold = PNStarreaperHold.Between(Dragged(), hold, t / .06f); return PNStarreaperHold.Between(hold, Rest(), Mathf.SmoothStep(0f, 1f, (t - Lead - Through - .16f) / .34f));
    }
    // It lights up with what it gathers, flares once as it stops, and shines most as it strikes.
    protected override float Shine() => Age < windup ? Charge(Age, .1f, windup, .3f) : Age < Hit ? 1.2f + 1.3f * Mathf.Clamp01(1f - Mathf.Abs(Age - There - .03f) / .07f) : 2.1f * (1f - Mathf.Clamp01((Age - Hit) / .3f));
    protected override void Paint(Camera camera)
    {
        Shake(0, windup, .035f); if (over >= 0f) Shake(1, over, .095f); Shake(2, Hit, .055f); float t = Age - (Hit - Lead), struck = Age - Hit; var to = from + way * length; var here = Home.position; var foot = Vector3.up * .02f;
        float shown = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Age / .16f)), leaving = over >= 0f ? 1f - Mathf.Clamp01((Age - over) / .12f) : Age > There + .1f ? 0f : 1f;
        if (struck < 0f) Floor.Disc(to + Vector3.up * .022f, radius, Mathf.Pow(Mathf.InverseLerp(0f, windup, Age), 1.2f), shown * Alive);
        Gather(camera); PNStarreaperDarkBody.Pool(Tone, camera, from, Age - windup + .10f, true, .22f, 0);
        surge.Begin(); surge.Burst(camera, here, way, Age - There, Weight, Alive); surge.End(); PNStarreaperSurge.Flare(Tone, camera, here, way, Age - There, Weight, Alive);
        // The strike: the whole circle is lit for a moment, and a soft ring runs out to its edge.
        if (struck >= 0f && struck < Flashing) { float left = 1f - struck / Flashing, light = .60f * Mathf.Clamp01(1f - struck / .16f); Floor.Flash(to + Vector3.up * .026f, radius, Mathf.Lerp(.30f, 1f, 1f - Mathf.Exp(-struck * 22f)), light, left, Alive); Tone.Quad(PNStarchanterTone.Layer.Light, Hands, camera.transform.right, camera.transform.up, radius * 1.9f, radius * 1.4f, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Body, 1.2f * light * light * Alive)); }
        float since = Age - windup, went = Mathf.Max(0f, Vector3.Dot(here - from, way)); if (since > 0f)
        {
            // The line ends where the blade is in the floor, until that comes up to where the body stopped.
            float cut = Mathf.Max(0f, went - Drag * Size * .9f * (1f - Mathf.Clamp01((since - duration * .7f) / (duration * .3f)))); if (cut > .05f && leaving > 0f) PNStarreaperTrailVisual.Scar(Floor, from, from + way * cut, Across, since, leaving * Alive, 1.25f);
            for (int k = 0; k < 34; k++) { float u = (k + .5f) / 34f, late = since - u * duration - .02f; Tone.Grain(camera, from + way * (u * length) + foot, (way * -.5f + Vector3.up * .9f + Across * (PNStarchanterTone.Hash(k + 3) - .5f)).normalized, k + 60, u * length > cut + .2f ? -1f : late, .34f, .50f, 1.05f * Alive, .25f); }
        }
        Cuts(camera, t, struck);
        for (int k = 0; k < 30; k++) { float u = (k + .5f) / 30f; var ray = Dir(u); Tone.Grain(camera, Hands + ray * (Mathf.Lerp(.45f, .97f, PNStarchanterTone.Hash(k + 17)) * radius) + Vector3.down * .15f, (Dir(u + .02f) - Dir(u - .02f)).normalized + ray * .35f, k, t - u * (Lead + Through), .50f, .55f, 1f * Alive, .3f); }
    }
    // The darkness on the floor runs together under its feet, and lies there without a move just before it starts.
    private void Gather(Camera camera)
    {
        if (Age >= windup + .1f) return; float still = windup - Still, pool = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.12f, still, Age)) * (1f - Mathf.Clamp01((Age - windup) / .1f)) * Alive;
        Tone.Quad(PNStarchanterTone.Layer.Floor, from + Vector3.up * .016f, Vector3.right, Vector3.forward, 1.5f * pool, 1.5f * pool, PNStarchanterTone.Glow, PNStarchanterTone.Fade(Tone.Paint.Under, .95f * pool));
        // Strokes of darkness are drawn out of the room around it, not over the floor alone: from low and from high, a few heavy ones among many thin ones, in three pulls that follow each other faster. What passes behind it is drawn behind it and is darker, what passes before it is broader.
        var ahead = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up).normalized;
        for (int i = 0; i < Pulled.GetLength(0); i++)
        {
            float begin = Pulled[i, 6] * (still - .24f), q = (Age - begin) / Pulled[i, 7]; if (q <= 0f || q >= 1f) continue;
            float far = Pulled[i, 1], high = Pulled[i, 2], thick = .03f + 1.1f * Pulled[i, 5], head = Mathf.Pow(q, 1.9f) * 1.30f, tail = Mathf.Max(0f, head - Mathf.Lerp(.16f, .62f, Mathf.Clamp01(q * 1.5f))); head = Mathf.Min(.74f, head); if (head - tail < .01f) continue; thick *= Mathf.Clamp01((head - tail) * far / (thick * 3.5f));      // a short one is thin: it begins as a point
            var goal = Vector3.up * (i % 3 == 0 ? .07f : .36f) * Size; float gone = 1f - Mathf.Clamp01(q * 7f) * Mathf.Clamp01((1f - q) * 6f);
            Vector3 At(float s) { float w = 1f - s, a = (Pulled[i, 0] + .60f * Pulled[i, 4] * s * s) * Mathf.Deg2Rad, r = far * w * (1f + .16f * Mathf.Sin(s * 7f + i * 1.7f) * w); return from + Quaternion.AngleAxis(a * Mathf.Rad2Deg, Vector3.up) * way * r + Vector3.up * (.04f + high * w + Pulled[i, 3] * Mathf.Sin(s * Mathf.PI)) + goal * s; }
            Vector3 innerA = default, outerA = default; float broadA = 0f, deepA = 0f;
            for (int k = 0; k <= Links; k++)
            {
                float u = k / (float)Links, s = Mathf.Lerp(tail, head, u); var p = At(s); var along = At(s + .02f) - At(s - .02f); var side = Vector3.Cross(along, camera.transform.forward).normalized; float deep = Mathf.Clamp(Vector3.Dot(p - from, ahead), -1f, 1f), broad = Mathf.Pow(Mathf.Sin(Mathf.PI * Mathf.Pow(Mathf.Clamp(u, .001f, .999f), 1.5f)), .8f), width = thick * (1f - .32f * deep) * Mathf.Lerp(1f, .55f, s) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.30f, .66f, (deep < 0f ? Vector3.ProjectOnPlane(p - from - Vector3.up * (.32f * Size), camera.transform.forward) : p - from - Vector3.up * (.32f * Size)).magnitude / Size));      // gone before it touches the body, or, before it, covers it in the picture
                var inner = p - side * (width * .5f); var outer = p + side * (width * .5f);
                if (k > 0) { float middle = (deep + deepA) * .5f; (middle > 0f ? Floor : Air).Brush(innerA, outerA, inner, outer, .9f / thick * (head - tail) * far, (k - 1f) / Links, u, gone, gone, broadA, broad, Alive * (middle > 0f ? .72f : 1f), i * .61f); }
                innerA = inner; outerA = outer; broadA = broad; deepA = deep;
            }
        }
        // Dust that is drawn along with them, at every height.
        for (int i = 0; i < 26; i++)
        {
            float own = PNStarchanterTone.Hash(i + 40), begin = (still - .30f) * Mathf.Pow(PNStarchanterTone.Hash(i + 71), .7f), q = (Age - begin) / (.24f + .18f * own); if (q <= 0f || q >= 1f) continue;
            float w = 1f - Mathf.Pow(q, 1.8f), r = (.7f + 1.1f * PNStarchanterTone.Hash(i + 90)) * w; var p = from + Quaternion.AngleAxis(360f * PNStarchanterTone.Hash(i + 120) + 70f * (1f - w), Vector3.up) * way * r + Vector3.up * (.30f * Size + (1.5f * PNStarchanterTone.Hash(i + 150) - .28f) * w); float near = 1f - .35f * Mathf.Clamp(Vector3.Dot(p - from, ahead), -1f, 1f);
            Tone.Mote(camera, p, i, (.45f + .9f * own * own) * near, Mathf.Clamp01(q * 6f) * Mathf.Clamp01((1f - q) * 5f) * Alive, Age);
        }
    }
    // One stroke a row: where it comes from (degrees off the way it will run), how far away, how high, how far it arches up, how far it turns, how thick, when it is pulled (0..1), how long that takes.
    private static readonly float[,] Pulled =
    {
        { 205f, 1.90f, .10f, .55f,  95f, .30f, .00f, .52f }, { 158f, 1.35f, .95f, .10f, 130f, .10f, .10f, .40f }, { 236f, 1.20f, .02f, .12f,  60f, .08f, .16f, .34f },
        {  62f, 1.55f, 1.25f, .05f, 150f, .21f, .34f, .42f }, {  84f, 1.05f, .35f, .30f, 110f, .07f, .40f, .30f }, { 310f, 1.70f, .02f, .20f,  70f, .13f, .46f, .36f }, { 292f, 1.00f, .75f, .00f, 120f, .06f, .55f, .28f },
        { 140f, 1.75f, .02f, .75f, 105f, .26f, .74f, .32f }, { 182f, 1.15f, 1.30f, .00f, 165f, .09f, .80f, .28f }, {  18f, 1.30f, .05f, .10f,  80f, .07f, .86f, .26f }, { 262f, 1.45f, .55f, .35f, 125f, .15f, .92f, .27f }, { 340f, .95f, 1.00f, .05f, 140f, .05f, 1.00f, .24f },
    };
    // The cut of the scythe itself, a second one that comes round the other way on the opposite slant, so that the two cross, and a third, level and deeper inside them. Pictures only: the swing hits once.
    private void Cuts(Camera camera, float t, float struck)
    {
        float turn = Turn; var front = -camera.transform.forward * .006f;
        Cut(turn, t - Behind * 1.6f, 40f, 330f, -.02f, 0f, .40f, .64f, .42f, 5.1f, front * 0f);
        Cut(-turn, t - Behind, -170f, 172f, -.24f, .15f, .56f, .92f, .52f, 2.7f, front);
        Cut(turn, t, -160f, 206f, .16f, .06f, .58f, 1f, .58f, 1f, front * 2f);
        float light = 1f - Mathf.Clamp01(Mathf.Abs(struck - .02f) / .13f); if (light > 0f) Cut(turn, t, -160f, 206f, .16f, .06f, .58f, 1f, .58f, 1f, front * 3f, .85f * light);
    }
    private const float Behind = .05f;
    // `lit` > 0: the same cut once more as light.
    private void Cut(float turn, float t, float from, float to, float slope, float lift, float inner, float outer, float seconds, float seed, Vector3 front, float lit = 0f)
    {
        float swing = Lead + Through; if (t <= 0f || t >= swing + Hold + seconds) return; float head = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / swing)), ratio = (to - from) * Mathf.Deg2Rad * outer / (outer - inner);
        Vector3 innerA = default, outerA = default; float goneA = 0f, atA = 0f, broadA = 0f;
        for (int k = 0; k <= Round; k++)
        {
            // Broadest shortly behind the blade, running out to a point where it began. It stands whole for a moment before it comes apart.
            float u = k / (float)Round, at = u * head, passed = t - at * swing, gone = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((passed - Hold) / (seconds * (.60f + .40f * at)))), broad = Mathf.Min(Mathf.Pow(Mathf.SmoothStep(0f, 1f, u / .75f), .8f), Mathf.SmoothStep(0f, 1f, (1f - u) / .16f)) * Mathf.Clamp01(head * 4f);
            var ray = Ray(turn, Mathf.Lerp(from, to, at), slope, lift); var innerB = Hands + ray * (inner * radius) + front; var outerB = Hands + ray * (outer * radius) + front;
            if (k > 0) Air.Brush(innerA, outerA, innerB, outerB, ratio, atA, at, goneA, gone, broadA, broad, lit > 0f ? lit * Alive : Alive, seed, lit > 0f); innerA = innerB; outerA = outerB; goneA = gone; atA = at; broadA = broad;
        }
    }
    public override void Dispose() { Settle(); darkness?.Dispose(); surge?.Dispose(); base.Dispose(); }
}
#endif
