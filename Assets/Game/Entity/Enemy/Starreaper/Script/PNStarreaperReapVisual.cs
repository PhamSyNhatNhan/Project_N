#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The picture of a reap (Docs/StarSidusSkillsPlan.md 4.5), a function of the cast's age: the Starreaper and its bow dissolve into darkness; it comes out of it behind its target with a scythe, the bow's upper limb on a long shaft;
// darkness with veins of light gathers on the floor it is about to sweep; the blade sweeps it and leaves one black sheet with violet veins over exactly that floor. A `rising` reap turns the scythe once round, lowers it to the floor and hooks upward
// from the side near the camera to the far one, leaving copies of its blade that go out one after the other. After the last sweep it stands still beside the planted scythe, which becomes the bow again. Owned by PNStarreaperPresentation, which draws the bow and gives this class the puppet. The colours are the Starreaper's (PNStarreaperArrowTail.Violet), the drawer is the shared All In 1 one.
public sealed class PNStarreaperReapVisual : IPNStarreaperHeld
{
    private const float Arrive = .16f, Lead = .13f, Through = .05f, Leave = .20f;      // the blade starts `Lead` before the hit and is through `Through` after it
    private const float Climb = .62f, Flick = .17f, GhostSeconds = .34f; private const int Trail = 3;            // how high a rising blade is at the end of the swept floor, and the seconds in which it then goes on up; how long the first copy it leaves stays (each later one a little longer)
    private static readonly float[] Left = { .14f, .36f, .58f, .80f, 1.30f, 1.75f };                          // where along its way it leaves them; over 1: on its way up afterwards
    private struct Blow { public bool There; public Vector3 At, Way, Left; }
    private readonly Transform home; private readonly PNStarreaperReapTimes times; private readonly float radius, inner, span, bowHeight, grown, wide, back; private readonly bool rising; private readonly Blow[] blows;
    private readonly PNStarchanterTone tone; private readonly PNStarreaperScythe scythe; private readonly PNStarreaperDarkBody darkness; private readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
    private readonly PNStarreaperEnergyMesh floor, air; private readonly Ghost[] ghosts; private sealed class Ghost { public GameObject Node, Blade; public MeshRenderer Renderer; public readonly MaterialPropertyBlock Block = new MaterialPropertyBlock(); }
    private PNVisualActor actor; private float age, left = -1f; private bool disposed; private Vector3 way;
    public bool Finished => disposed || left >= Leave;
    public bool Leaving => left >= 0f;
    // The bow is drawn by its own presentation until it has dissolved, and again when the scythe has turned back.
    public bool ShowsBow { get; private set; }
    // 0 = whole, 1 = gone.
    public float BowDissolve { get; private set; }
    public Transform Scythe => scythe.Node;
    public float Glow => scythe.Glow;
    public PNStarreaperReapVisual(Transform home, PNStarreaperReapTimes times, float radius, float inner, float angle, bool rising, float bowHeight, Vector3 way)
    {
        this.home = home; this.times = times; this.radius = radius; this.inner = inner; span = angle; this.bowHeight = bowHeight; this.way = way; this.rising = rising; grown = Mathf.Clamp(.52f + .375f * radius, 1.05f, 1.6f); wide = Mathf.Clamp(1.04f + .2125f * radius, 1.2f, 1.75f); back = Mathf.Min(.6f, (times.End - times.Hit(times.Count - 1)) * .4f); blows = new Blow[times.Count]; for (int i = 0; i < blows.Length; i++) { blows[i].Way = way; blows[i].At = blows[i].Left = home.position; }
        try
        {
            tone = new PNStarchanterTone(home, "Starreaper reap") { Paint = PNStarreaperArrowTail.Violet };
            scythe = new PNStarreaperScythe(home, bowHeight); darkness = new PNStarreaperDarkBody(home);
            floor = new PNStarreaperEnergyMesh(home, "Starreaper omen"); floor.OnFloor(); air = new PNStarreaperEnergyMesh(home, "Starreaper cut"); ghosts = new Ghost[rising ? Trail + Left.Length : 0];
            for (int i = 0; i < ghosts.Length; i++)
            {
                var g = ghosts[i] = new Ghost(); g.Node = Own(PNStarreaperScythe.Child(home, "Starreaper scythe left behind", home)); g.Blade = PNStarreaperScythe.Child(home, "Blade", g.Node.transform); g.Blade.AddComponent<MeshFilter>().sharedMesh = scythe.BladeMesh;
                g.Renderer = g.Blade.AddComponent<MeshRenderer>(); g.Renderer.sharedMaterial = scythe.Dark; g.Renderer.shadowCastingMode = ShadowCastingMode.Off; g.Renderer.receiveShadows = false; g.Node.SetActive(false);
            }
        }
        catch { Dispose(); throw; }
    }
    private T Own<T>(T item) where T : UnityEngine.Object { owned.Add(item); return item; }

    public void SetAge(float seconds) { if (left < 0f) age = seconds; }
    public void Appeared(int sweep, Vector3 at, Vector3 toward) { if (sweep < 0 || sweep >= blows.Length) return; blows[sweep].There = true; blows[sweep].At = at; blows[sweep].Way = way = toward; }
    // The cast is over or was stopped: the body is whole at once, what is still in the air goes out.
    public void End() { if (left < 0f) left = 0f; darkness?.Restore(); }

    // One frame: `bow` is where the bow would be, `size` the size of the body.
    public void Draw(float dt, PNVisualActor puppet, Transform bow, Camera camera)
    {
        if (disposed || puppet == null || camera == null) return; actor = puppet; float size = puppet.transform.localScale.x, side = puppet.FacingLeft ? -1f : 1f; if (left >= 0f) { left += Mathf.Max(0f, dt); age += Mathf.Max(0f, dt); }
        int now = 0; while (now + 1 < times.Count && age >= times.Vanish(now + 1)) now++;
        if (age < times.Appear(now)) blows[now].Left = home.position;                       // it goes from where it stands
        else if (!blows[now].There) blows[now].At = home.position;                          // nobody said where it stands: where it is
        float vanish = Mathf.Clamp01((age - times.Vanish(now)) / times.Dissolve), arrive = Mathf.Clamp01((age - times.Appear(now)) / Arrive), rest = times.Hit(times.Count - 1) + Through;
        bool away = age < times.Appear(now); float gone = left >= 0f ? 0f : away ? vanish : 1f - arrive;
        darkness.Draw(puppet, gone, age, camera);
        float turning = Mathf.Clamp01((age - (times.End - back)) / back), turned = Mathf.SmoothStep(0f, 1f, turning);
        ShowsBow = now == 0 && away || turning >= 1f || left >= 0f && turning > .5f; BowDissolve = ShowsBow && now == 0 && away ? vanish : 0f;
        Weapon(now, away, away ? vanish : 1f - arrive, turned, rest, size, side, bow, camera);

        Ghosts(now, away, size, side);
        tone.Begin(age); floor.Begin(age); air.Begin(age);
        for (int i = 0; i < times.Count; i++)
        {
            PNStarreaperDarkBody.Pool(tone, camera, blows[i].Left, age - times.Vanish(i), true, times.Dissolve, i); if (age < times.Appear(i)) break;
            PNStarreaperDarkBody.Pool(tone, camera, blows[i].At, age - times.Appear(i), false, times.Dissolve, i); if (left < 0f) Warning(blows[i], i); Stroke(camera, blows[i], i);
        }
        if (turning > 0f && turning < 1f || left >= 0f) for (int i = 0; i < 12; i++) { float u = PNStarchanterTone.Hash(i + 5), aside = PNStarchanterTone.Hash(i + 9) - .5f; tone.Grain(camera, scythe.Node.TransformPoint(new Vector3(aside * .10f, Mathf.Lerp(-.40f, .28f, u), 0)), camera.transform.right * aside * 2f, i, (left >= 0f ? left : turning * back) - .12f * u, .24f, .45f, .55f, .8f); }
        scythe.Halo(tone, camera); tone.End(); floor.End(); air.End();
    }

    private Vector3 Ray(in Blow blow, float u) => Quaternion.AngleAxis(Mathf.Lerp(Start(blow), -Start(blow), u), Vector3.up) * blow.Way;
    // How high the blade's way is at a part 0..1 of the sweep and `reach` metres out: flat over the floor, or from the floor up.
    private float Height(float u, float reach) => rising ? Mathf.LerpUnclamped(.22f, .06f + Climb * Mathf.Pow(Mathf.Clamp01(u), 1.35f), Mathf.Clamp01(reach / radius)) : Mathf.Lerp(.27f, .17f, Mathf.Clamp01(reach / radius)) + .05f * Mathf.Sin(Mathf.Clamp01(u) * Mathf.PI);
    // Over the ring it sweeps: the shaft from the body outward, the point ahead along its way. The blade comes in with its back on the first edge of the swept floor and ends with its point on the last one, so it is never outside what was announced; `up` 0..1: hooked upward from there, over the head.
    private PNStarreaperHold Swung(Blow blow, float u, float size, float up = 0f)
    {
        float big = grown * 1.28f, reach = Mathf.Lerp(inner, radius, .74f), hand = Mathf.Sign(Start(blow)), mounted = scythe.Mounted; var hands = blow.At + Vector3.up * (.24f * size);
        var shaftWay = (Quaternion.AngleAxis(hand * 28f * u, Vector3.up) * Ray(blow, u) * reach * (1f - .60f * up) + Vector3.up * (rising ? Height(u, reach) - .24f + 1.05f * up : 0f)).normalized;
        Vector3 Way(float at) => Ray(blow, at) * reach + Vector3.up * (rising ? Height(at, reach) : 0f); var tip = Way(Mathf.Min(1f, u + .02f)) - Way(Mathf.Max(0f, u - .02f)); tip = tip.normalized * (1f - .5f * up) + Vector3.up * (1.1f * up); tip = (tip - shaftWay * Vector3.Dot(tip, shaftWay)).normalized;
        return new PNStarreaperHold { At = hands + shaftWay * Mathf.Max(.2f, reach - mounted * big * size), Turn = PNStarreaperScythe.Held(tip, shaftWay), Big = big };
    }
    private float Up(float sinceBegin) { float u = rising ? Mathf.Clamp01((sinceBegin - Lead - Through) / Flick) : 0f; return u * (2f - u); }
    // Where the scythe is at age `a` of the sweep `now`, up to the end of its swing.
    private PNStarreaperHold Pose(int now, float a, float size, float side)
    {
        var blow = blows[now]; float appear = times.Appear(now), begin = times.Hit(now) - Lead, q = Mathf.InverseLerp(appear, begin, a), swing = Mathf.InverseLerp(begin, begin + Lead + Through, a);
        // It is the bow's limb that becomes the blade: it turns over to the front as it comes out of the dark.
        float over = now == 0 ? 180f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(appear + .03f, appear + .27f, a))) : 0f; PNStarreaperHold raised;
        if (rising)
        {
            float round = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.10f, .70f, q)), down = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.68f, 1f, q));          // once round, then down to the floor
            raised = new PNStarreaperHold { At = actor.transform.TransformPoint(new Vector3(side * .06f, .34f + .06f * Mathf.Sin(round * Mathf.PI), -.03f)), Turn = PNStarreaperScythe.Upright(actor, side, -14f + 360f * round, over), Big = grown };
            if (down > 0f) raised = PNStarreaperHold.Between(raised, Swung(blow, 0f, size), down); return swing > 0f ? Swung(blow, Mathf.SmoothStep(0f, 1f, swing), size, Up(a - begin)) : raised;
        }
        float pull = Mathf.SmoothStep(0f, 1f, q), shake = Mathf.Sin(a * 46f) * .8f * Mathf.InverseLerp(.72f, 1f, q);
        raised = new PNStarreaperHold { At = actor.transform.TransformPoint(new Vector3(side * Mathf.Lerp(.05f, -.05f, pull), .36f + .07f * pull, -.03f)), Turn = PNStarreaperScythe.Upright(actor, side, -Mathf.Lerp(14f, 52f, pull) - shake, over), Big = grown };
        return swing <= 0f ? raised : PNStarreaperHold.Between(raised, Swung(blow, Mathf.SmoothStep(0f, 1f, swing), size), Mathf.Clamp01(swing / .30f));
    }
    private void Weapon(int now, bool away, float gone, float turned, float rest, float size, float side, Transform bow, Camera camera)
    {
        bool shown = !(now == 0 && away) && turned < 1f && !(left >= 0f && ShowsBow); scythe.Show(shown); if (!shown) return;
        // While it dissolves before the next sweep it is still at the end of the last one.
        bool still = now > 0 && away; float hit = times.Hit(now), swing = still ? 1f : Mathf.InverseLerp(hit - Lead, hit + Through, age), calm = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(rest + (rising ? .26f : .16f), rest + (rising ? .52f : .46f), age)), warned = Mathf.InverseLerp(times.Appear(now), hit - Lead, age);
        var hold = still ? Swung(blows[now - 1], 1f, size) : Pose(now, age, size, side);
        const float Resting = .92f; if (calm > 0f) hold = PNStarreaperHold.Between(hold, new PNStarreaperHold { At = actor.transform.TransformPoint(new Vector3(side * .30f, .58f * Resting, -.03f)), Turn = PNStarreaperScythe.Upright(actor, side, -5f, 0f), Big = Resting }, calm);
        if (turned > 0f) hold = PNStarreaperHold.Between(hold, PNStarreaperScythe.AsBow(bow, side), turned);
        // The blade is larger than the bow's limb was; the shaft grows out of it as it appears and goes back at the end.
        scythe.Put(hold, size, Mathf.Lerp(wide, 1f, turned));
        scythe.Grow(now == 0 ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(times.Appear(0) + .02f, times.Appear(0) + .30f, age)) : 1f, turned);
        scythe.Light(age, gone, 1f - turned, swing > 0f && age < hit + .34f ? 1.7f * (1f - Mathf.InverseLerp(hit + .04f, hit + .34f, age)) : now < times.Count && age < hit ? .15f + .85f * warned * warned : 0f);
    }
    // Copies of the blade: a few close behind it while it turns round, then those a rising swing leaves along its way; the oldest goes out first.
    private void Ghosts(int now, bool away, float size, float side)
    {
        if (ghosts.Length == 0) return; float appear = times.Appear(now), begin = times.Hit(now) - Lead, q = Mathf.InverseLerp(appear, begin, age);
        for (int i = 0; i < ghosts.Length; i++)
        {
            float whole, born, glow; if (i < Trail) { born = age - .030f * (i + 1); whole = away || q <= .12f || q >= .76f ? 0f : .42f * (1f - i / (float)Trail) * Mathf.Sin(Mathf.InverseLerp(.12f, .76f, q) * Mathf.PI); glow = .34f; }
            else
            {
                float along = Left[i - Trail], life = GhostSeconds + .085f * (i - Trail), late = along <= 1f ? PassedAt(along) * (Lead + Through) : Lead + Through + (along - 1f) * Flick, since = age - begin - late; born = begin + late; whole = since <= 0f || since >= life ? 0f : 1f - since / life; whole *= whole > 0f ? .95f : 0f; glow = .46f;
            }
            if (left >= 0f) whole *= 1f - Mathf.Clamp01(left / Leave); var g = ghosts[i]; bool shown = whole > .004f; if (g.Node.activeSelf != shown) g.Node.SetActive(shown); if (!shown) continue;
            scythe.Put(g.Node.transform, g.Blade.transform, Pose(now, born, size, side), size, wide);
            g.Block.SetFloat("_EchoOpacity", Mathf.Sqrt(whole)); g.Block.SetFloat("_EchoDissolve", i < Trail ? 0f : Mathf.Clamp01(1.02f - whole / .95f) * .92f); g.Block.SetFloat("_EchoGlow", glow); g.Block.SetFloat("_EchoVein", 1f); g.Block.SetFloat("_FxTime", age); g.Renderer.SetPropertyBlock(g.Block);
        }
    }
    // The end of the arc the blade starts from, in degrees from the way it looks (clockwise from above): the one farther from the camera, so it comes round toward the eye; a rising one starts at the near end and goes up away from it.
    private float Start(in Blow blow) { var camera = PNViewCamera.Current; var deep = camera != null ? Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up) : Vector3.forward; float half = span * .5f, away = Vector3.Dot(Quaternion.AngleAxis(half, Vector3.up) * blow.Way, deep) >= Vector3.Dot(Quaternion.AngleAxis(-half, Vector3.up) * blow.Way, deep) - 1e-3f ? half : -half; return rising ? -away : away; }

    private static Color Shade(Color colour, float alpha) => PNStarchanterTone.Fade(colour, Mathf.Clamp01(alpha));
    // The floor it is about to sweep: darkness in the look of its arrows, at once over the whole of it, whose veins grow in from the edges and light up just before the blade falls, first where it comes in. Its bright edge is where the hit ends, also around the safe middle. The blade takes it up as it passes: what it has swept is gone from the floor.
    private void Warning(in Blow blow, int i)
    {
        float from = times.Appear(i), hit = times.Hit(i); if (age < from || age >= hit + Through) return; float shown = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - from) / .16f)), beyond = rising ? 13f : 10f, point = rising ? 44f : 36f, half = (span * .5f + beyond) * Mathf.Sign(Start(blow)), swept = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hit - Lead, hit + Through, age));
        floor.Omen(blow.At + Vector3.up * .022f, blow.Way, half, -half, inner, radius, Mathf.Pow(Mathf.InverseLerp(from, hit - Lead * .5f, age), 1.2f), point / Mathf.Abs(half * 2f), shown * Mathf.SmoothStep(0f, 1f, (1f - swept) / .16f), swept);
    }

    // What the blade leaves: the darkness it took off the floor, one black sheet with violet veins over exactly the swept part, whole where the blade is and coming apart behind it.
    private void Stroke(Camera camera, in Blow blow, int i)
    {
        float hit = times.Hit(i), begin = hit - Lead, t = age - begin; float seconds = rising ? .50f : .42f; if (t <= 0f || t >= Lead + Through + seconds) return; float start = Start(blow), head = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / (Lead + Through))), dying = left >= 0f ? 1f - Mathf.Clamp01(left / Leave) : 1f; const int Parts = 56;
        var centre = blow.At; float rim = (radius - inner) * .085f, ratio = (inner + radius) * .5f * span * Mathf.Deg2Rad / (radius - inner);
        for (int lit = 0; lit < 2; lit++)
        {
            Vector3 innerA = default, outerA = default; float goneA = 0f, atA = 0f, broadA = 0f; var lift = Vector3.up * (.004f * lit);
            for (int k = 0; k <= Parts; k++)
            {
                float u = k / (float)Parts, at = u * head, passed = t - PassedAt(at) * (Lead + Through), gone = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(passed / (seconds * (.62f + .38f * at)))); var ray = Ray(blow, at);
                float ends = Mathf.Min(Mathf.SmoothStep(0f, 1f, u / (rising ? .85f : .45f)), Mathf.SmoothStep(0f, 1f, (1f - u) / .16f)), b = radius + rim * .10f;
                var innerB = centre + ray * inner + Vector3.up * Height(at, inner) + lift; var outerB = centre + ray * b + Vector3.up * Height(at, b) + lift; if (k > 0) air.Slash(lit == 1, innerA, outerA, innerB, outerB, ratio, atA, at, goneA, gone, broadA, ends, dying); innerA = innerB; outerA = outerB; goneA = gone; atA = at; broadA = ends;
            }
        }
        int grains = rising ? 30 : 22; for (int k = 0; k < grains; k++)
        {
            float at = (k + .5f) / grains, born = PassedAt(at) * (Lead + Through); var ray = Ray(blow, at); float far = Mathf.Lerp(inner, radius, .35f + .65f * PNStarchanterTone.Hash(k + 17)); var along = Vector3.Cross(Vector3.up, ray) * -Mathf.Sign(start);
            tone.Grain(camera, centre + ray * far + Vector3.up * Height(at, far), along + ray * .35f, k + i * 50, t - born, .42f, .55f, 1f * dying, .25f);
        }
    }
    // When the blade passes a part 0..1 of the arc, as a part of the swing (the inverse of its SmoothStep, close enough).
    private static float PassedAt(float part) => .5f - Mathf.Sin(Mathf.Asin(Mathf.Clamp(1f - 2f * part, -1f, 1f)) / 3f);

    public void Dispose()
    {
        if (disposed) return; disposed = true; darkness?.Dispose(); scythe?.Dispose(); tone?.Dispose(); floor?.Dispose(); air?.Dispose(); foreach (var o in owned) if (o != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); } owned.Clear();
    }
}
#endif
