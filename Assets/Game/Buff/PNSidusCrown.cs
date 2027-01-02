using System;
using System.Collections.Generic;
using EveEngine;
#if UNITY_5_3_OR_NEWER
using UnityEngine;
#endif

// The Sidus look (Buff presenter `project_n:sidus_crown`, alias `base:sidus_crown`): five stars in a flat ring joined by lines over the
// head and a violet glow under the feet. On (0-0.45 s: stars light one by one, lines draw, a small flash and a floor ripple), hold,
// warn (the last 3 s blink 4 times a second), off (the stars shatter, 0.5 s). Driven by the Buff's visual time from the replica, so
// every machine and a late joiner see the same phase (a Buff older than 0.45 s starts in the hold). It reads no payload, so any Buff
// may name it in its JSON `presenter`. Art: PNHeraldArt (Herald colours). Plan: Docs/BuffLookPlan.md 3.5.
public static class PNSidusCrownContent
{
    public static readonly EveId Id = EveId.Parse("project_n:sidus_crown");
    public static void Register(EveRegistryHub hub)
    {
        hub.BuffPresenters().Register(new PNBuffPresenterDefinition(Id, Id, context => new PNSidusCrownPresenter(context), _ => { }));
        hub.BuffPresenters().RegisterBase(EveId.Parse("base:sidus_crown"), Id, "project_n",
            compatible: (original, replacement) => original.PayloadVersion == replacement.PayloadVersion && original.GroupByProfile == replacement.GroupByProfile);
    }
}

public enum PNSidusCrownEnd { None, Shatter, Fade }

// The crown's timeline, pure (no Unity), shared by the presenter, the end effect and the checks.
public static class PNSidusCrownTimeline
{
    public const int Stars = 5, Shards = 7;
    public const float OnSeconds = .45f, FlashAt = .12f, WarnSeconds = 3f, WarnHertz = 4f, ShatterSeconds = .5f, FadeSeconds = .1f;
    public const float Radius = .2f, Lift = .21f, Bob = .012f, Tilt = -12f, SpinDegrees = 40f, Reserve = .24f, FootSize = 1f, FootAlpha = .35f;
    public static float Smooth(float a, float b, float x) { float t = Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
    public static float EaseOut(float t) { t = Clamp01(t); return 1f - (1f - t) * (1f - t); }
    private static float Clamp01(float x) => x < 0 ? 0 : x > 1 ? 1 : x;
    // Star i lights over 0.07 s, 0.06 s after the one before.
    public static float Lit(int star, float time) => Smooth(star * .06f, .07f + star * .06f, time);
    // How far the lines have drawn (each line runs from star i to i+1 in turn).
    public static float Links(float time) => Smooth(.25f, .45f, time);
    // The small flash after the stars appear: 0 before, then decays.
    public static float Flash(float time) => time < FlashAt ? 0f : (float)Math.Exp(-(time - FlashAt) / .1f);
    // 1 while holding; blinks between 0.4 and 1 in the last WarnSeconds. No expiration: never warns.
    public static float Warn(double remaining)
    {
        if (double.IsNaN(remaining) || double.IsInfinity(remaining) || remaining >= WarnSeconds) return 1f;
        float into = (float)(WarnSeconds - Math.Max(0, remaining));
        return .4f + .6f * (.5f + .5f * (float)Math.Cos(into * Math.PI * 2 * WarnHertz));
    }
    public static float Foot(float time, float warn) => Smooth(0f, .3f, time) * (.85f + .15f * (float)Math.Sin(time * 3f)) * (.6f + .4f * warn);
    public static float Spin(float time, int seed) => time * SpinDegrees + (seed % 12) * 30f;
    public static float Height(float time) => Lift + (float)Math.Sin(time * 2.2f) * Bob;
    // How the look leaves for each end reason (plan 3.5 table): gameplay endings shatter, a replacement fades fast,
    // death, unload, session end and errors hide at once.
    public static PNSidusCrownEnd EndFor(PNBuffEndReason reason)
    {
        switch (reason)
        {
            case PNBuffEndReason.Expired: case PNBuffEndReason.Dispelled: case PNBuffEndReason.Bypass: case PNBuffEndReason.ImmunityRemoved:
            case PNBuffEndReason.LimitReduced: case PNBuffEndReason.StacksDepleted: case PNBuffEndReason.SourceUnavailable: return PNSidusCrownEnd.Shatter;
            case PNBuffEndReason.Replaced: return PNSidusCrownEnd.Fade;
            default: return PNSidusCrownEnd.None;
        }
    }
    public static float EndSeconds(PNSidusCrownEnd end) => end == PNSidusCrownEnd.Shatter ? ShatterSeconds : end == PNSidusCrownEnd.Fade ? FadeSeconds : 0f;
}

public sealed class PNSidusCrownPresenter : PNBuffPresenter
{
    private readonly PNBuffPresenterContext context;
    private PNBuffWireState state; private double now; private int seed;
#if UNITY_5_3_OR_NEWER
    private PNSidusCrownView view;
    internal PNSidusCrownView View => view;
#endif
    public PNSidusCrownPresenter(PNBuffPresenterContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
#if UNITY_5_3_OR_NEWER
        if (context.Target != null)
        {
            context.Resources.Own(PNOverheadSpace.Reserve(context.Target.gameObject, PNSidusCrownTimeline.Reserve));
            view = context.Resources.Own(new PNSidusCrownView(context.Target, this));
        }
#endif
    }
    public override void Update(IReadOnlyList<PNBuffWireState> states, double authoritativeNow)
    {
        state = null; foreach (var s in states) if (state == null || s.VisualTime(authoritativeNow) > state.VisualTime(authoritativeNow)) state = s;
        if (state != null) seed = Math.Abs(state.InstanceId.GetHashCode()); now = authoritativeNow;
    }
    public override void Advance(double authoritativeNow) => now = authoritativeNow;
    // Buff visual time and seconds left (infinity without an expiration).
    internal bool TryRead(out float time, out double remaining, out int spinSeed)
    {
        time = 0; remaining = double.PositiveInfinity; spinSeed = seed; if (state == null) return false;
        double visual = state.VisualTime(now); time = (float)visual;
        if (state.Expiration.HasValue) remaining = state.Expiration.Value - visual;
        return true;
    }
    public override void Removed(PNBuffWireState removed, PNBuffEndReason reason)
    {
#if UNITY_5_3_OR_NEWER
        var end = PNSidusCrownTimeline.EndFor(reason);
        if (end == PNSidusCrownEnd.None || view == null || context.DetachedEffects == null) return;
        if (!view.TryFreeze(out var pose)) return;
        context.DetachedEffects.TryCreate(reason, PNSidusCrownTimeline.EndSeconds(end) + .05, scope => scope.Own(new PNSidusCrownEnding(pose, end, context.Target.gameObject.layer)));
#endif
    }
}

#if UNITY_5_3_OR_NEWER
// The crown's pose at the moment it ends, copied so the ending needs no actor reference.
public struct PNSidusCrownPose { public Vector3 Center, Feet; public float Spin, Time; public UnityEngine.SceneManagement.Scene Scene; }

// Draws the live crown after the camera pose of the frame (PNCameraFacingSystem), in two batches: above the puppets and on the floor.
internal sealed class PNSidusCrownView : IPNCameraFacing, IDisposable
{
    private readonly PNStat target; private readonly PNSidusCrownPresenter presenter;
    private readonly PNHeraldArt.Lease art; private readonly PNHeraldQuads above, floor;
    private IPNBodyPicture actor; private bool disposed, drawn; private PNSidusCrownPose last;
    private readonly float[] lit = new float[PNSidusCrownTimeline.Stars];
    public PNSidusCrownView(PNStat target, PNSidusCrownPresenter presenter)
    {
        this.target = target; this.presenter = presenter; art = PNHeraldArt.Acquire();
        try
        {
            above = new PNHeraldQuads("Sidus crown", art.Get(PNHeraldArt.Layer.Above), target.gameObject.layer, target.gameObject.scene);
            floor = new PNHeraldQuads("Sidus crown floor", art.Get(PNHeraldArt.Layer.Floor), target.gameObject.layer, target.gameObject.scene);
            PNCameraFacingSystem.Register(this);
        }
        catch { Dispose(); throw; }
    }
    // Head: the puppet's head_top socket, else its body top, else the sprite top, else the entity plus 1.6 m.
    private Vector3 Head(Vector3 feet)
    {
        if (!PNBodyPictures.Alive(actor)) actor = target.GetComponentInChildren<IPNBodyPicture>();
        if (PNBodyPictures.Alive(actor) && actor.isActiveAndEnabled)
        {
            if (actor.TryGetSocketWorld("head_top", out var socket)) return socket;
            return actor.transform.TransformPoint(new Vector3(0f, actor.BodyTopLocal, 0f));
        }
        var sprite = target.GetComponentInChildren<SpriteRenderer>();
        if (sprite != null && sprite.enabled) return new Vector3(feet.x, sprite.bounds.max.y, feet.z);
        return feet + Vector3.up * 1.6f;
    }
    public bool Align()
    {
        if (disposed || target == null) return false;
        var camera = PNHeraldArt.ViewCamera();
        above.Begin(); floor.Begin();
        if (camera != null && target.gameObject.activeInHierarchy && presenter.TryRead(out float t, out double remaining, out int seed))
        {
            var feet = target.transform.position + PNPhysicsPose.OffsetOf(target.transform);
            var center = Head(feet) + Vector3.up * PNSidusCrownTimeline.Height(t);
            float spin = PNSidusCrownTimeline.Spin(t, seed), warn = PNSidusCrownTimeline.Warn(remaining);
            for (int i = 0; i < lit.Length; i++) lit[i] = PNSidusCrownTimeline.Lit(i, t);
            Draw(above, floor, camera, center, feet, t, lit, PNSidusCrownTimeline.Links(t), warn, spin, 1f);
            last = new PNSidusCrownPose { Center = center, Feet = feet, Spin = spin, Time = t, Scene = target.gameObject.scene }; drawn = true;
        }
        above.End(); floor.End(); return true;
    }
    public bool TryFreeze(out PNSidusCrownPose pose) { pose = last; return drawn && !disposed; }
    // One crown: stars, their glows and lines, the on flash and ripple, the floor glow. `fade` scales everything (1 = live).
    internal static void Draw(PNHeraldQuads above, PNHeraldQuads floor, Camera camera, Vector3 center, Vector3 feet, float t, float[] lit, float links, float warn, float spin, float fade)
    {
        const int n = PNSidusCrownTimeline.Stars; var pts = new Vector3[n];
        float flash = PNSidusCrownTimeline.Flash(t), size = 1f + .2f * flash, bright = 1f + .7f * flash, alpha = warn * fade;
        var tilt = Quaternion.Euler(PNSidusCrownTimeline.Tilt, 0f, 0f);
        for (int i = 0; i < n; i++) { float a = (i * 360f / n + spin) * Mathf.Deg2Rad; pts[i] = center + tilt * new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (PNSidusCrownTimeline.Radius * size); }
        for (int i = 0; i < n; i++)
        {
            float l = lit[i] * alpha, pop = lit[i] > 0f ? 1f + .6f * (1f - lit[i]) : 1f;
            above.Billboard(camera, pts[i], Vector2.one * .2f * size, 0f, PNHeraldArt.Glow, PNHeraldArt.Pale, .5f * l * bright);
            above.Billboard(camera, pts[i], Vector2.one * .1f * size * pop * bright, spin * 1.5f + i * 25f, PNHeraldArt.Star, PNHeraldArt.White * 1.6f, l);
            float grow = Mathf.Clamp01(links * n - i); if (grow <= 0f) continue;
            // The line's ends ARE the two stars in 3D (only its width turns to the camera), so under perspective they project exactly onto the stars;
            // a camera-plane quad of the in-plane length missed them by up to ~7 px at the arena camera (user 2026-12-06).
            var p = pts[i]; var q = Vector3.Lerp(pts[i], pts[(i + 1) % n], grow);
            var across = Vector3.Cross(q - p, camera.transform.position - (p + q) * .5f);
            if (across.sqrMagnitude < 1e-12f) continue;
            across = across.normalized * (.01f * size);
            above.Corners(p - across, q - across, q + across, p + across, PNHeraldArt.Line, 0f, 1f, PNHeraldArt.Pale * 1.3f, .85f * alpha);
        }
        float fl = t - PNSidusCrownTimeline.FlashAt;
        if (fl >= 0f && fl <= .3f) above.Billboard(camera, center, Vector2.one * Mathf.Lerp(.2f, .42f, PNSidusCrownTimeline.EaseOut(fl / .06f)), fl * 80f, PNHeraldArt.Flash, PNHeraldArt.White * 1.3f, (1f - PNSidusCrownTimeline.Smooth(.03f, .3f, fl)) * fade);
        if (fl >= 0f && fl <= .4f) floor.Flat(feet + Vector3.up * .02f, Mathf.Lerp(.3f, 1.2f, PNSidusCrownTimeline.EaseOut(fl / .35f)), PNHeraldArt.Ring, PNHeraldArt.Pale, .8f * (1f - PNSidusCrownTimeline.Smooth(.1f, .4f, fl)) * fade);
        floor.Flat(feet + Vector3.up * .015f, PNSidusCrownTimeline.FootSize, PNHeraldArt.Glow, PNHeraldArt.Violet, PNSidusCrownTimeline.FootAlpha * PNSidusCrownTimeline.Foot(t, warn) * fade);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        PNCameraFacingSystem.Unregister(this); above?.Dispose(); floor?.Dispose(); art.Dispose();
    }
}

// The crown leaving after its Buff ended: shatter (7 stars thrown out and falling, the floor glow fading) or a fast fade.
// Lives in PNBuffDetachedEffects, so it outlasts the presenter and is cleaned with the session; real-time clock.
internal sealed class PNSidusCrownEnding : IPNCameraFacing, IDisposable
{
    private readonly PNSidusCrownPose pose; private readonly PNSidusCrownEnd end;
    private readonly PNHeraldArt.Lease art; private readonly PNHeraldQuads above, floor;
    private readonly float born; private readonly Func<float> clock; private bool disposed;
    private static readonly float[] AllLit = { 1, 1, 1, 1, 1 };
    // `clock`: seconds, real time by default (the Edit Mode preview passes its own).
    public PNSidusCrownEnding(PNSidusCrownPose pose, PNSidusCrownEnd end, int layer, Func<float> clock = null)
    {
        this.pose = pose; this.end = end; this.clock = clock ?? (() => Time.realtimeSinceStartup); born = this.clock(); art = PNHeraldArt.Acquire();
        try
        {
            above = new PNHeraldQuads("Sidus crown ending", art.Get(PNHeraldArt.Layer.Above), layer, pose.Scene);
            floor = new PNHeraldQuads("Sidus crown ending floor", art.Get(PNHeraldArt.Layer.Floor), layer, pose.Scene);
            PNCameraFacingSystem.Register(this);
        }
        catch { Dispose(); throw; }
    }
    public bool Align()
    {
        if (disposed) return false;
        var camera = PNHeraldArt.ViewCamera(); if (camera == null) return false;
        float off = clock() - born, length = PNSidusCrownTimeline.EndSeconds(end);
        above.Begin(); floor.Begin();
        if (off <= length)
        {
            float t = Mathf.Max(pose.Time, 1f);   // no on-flash replay
            if (end == PNSidusCrownEnd.Fade)
                PNSidusCrownView.Draw(above, floor, camera, pose.Center, pose.Feet, t, AllLit, 1f, 1f, pose.Spin, 1f - off / length);
            else
            {
                for (int i = 0; i < PNSidusCrownTimeline.Shards; i++)
                {
                    float a = (i * 360f / PNSidusCrownTimeline.Shards + pose.Spin) * Mathf.Deg2Rad; var outward = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    var p = pose.Center + outward * (.18f + .5f * off) + Vector3.up * (.2f * off - 2f * off * off);
                    above.Billboard(camera, p, Vector2.one * .07f * (1f - off / length * .6f), off * 300f, PNHeraldArt.Star, PNHeraldArt.White * 1.5f, 1f - PNSidusCrownTimeline.Smooth(.15f, length, off));
                }
                floor.Flat(pose.Feet + Vector3.up * .015f, PNSidusCrownTimeline.FootSize, PNHeraldArt.Glow, PNHeraldArt.Violet, PNSidusCrownTimeline.FootAlpha * (1f - PNSidusCrownTimeline.Smooth(0f, length, off)));
            }
        }
        above.End(); floor.End(); return true;
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        PNCameraFacingSystem.Unregister(this); above?.Dispose(); floor?.Dispose(); art.Dispose();
    }
}
#endif
