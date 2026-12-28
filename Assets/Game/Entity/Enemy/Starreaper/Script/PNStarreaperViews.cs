#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The pictures of the three Starreaper runs (Docs/ObservedViewPlan.md PV6), placed by the run's AGE the same on the machine that runs the Action and on one that only watches it.
//     Pierce and Rain draw the bow back for `windup`, release it, and rest; the Action keeps the timeline and the shot and presents the one decision that changes the picture while the bow is drawn:
//     the `aim` fact (planar x, z; sent only when the aim has turned noticeably, a few times per run). Afterimage retreats, then shoots: the Action presents `finish` (1 = the shot was made, 0 = the cast ended
//     without it) with the planar aim at that moment; with no `finish` the shot is shown when the registered retreat is over.
// VI: Hình của ba run Starreaper theo tuổi của run. Pierce/Rain: kéo cung `windup` rồi thả; Action cấp dữ kiện `aim` (x, z) khi hướng ngắm đổi đáng kể. Afterimage: lùi rồi bắn; Action cấp `finish`.
public static class PNStarreaperViewShared
{
    public const string AimFact = "aim";
    public static Vector3 Flat(Vector3 v, Vector3 fallback) { v.y = 0; return v.sqrMagnitude < 1e-6f ? fallback : v.normalized; }
    public static void Face(PNVisualBody body, bool lead, Vector3 direction)
    {
        if (!lead || direction.sqrMagnitude < 1e-8f) return;
        var actor = body != null ? body.Actor : null; var camera = PNViewCamera.Current;
        if (actor != null) actor.SetFacingLeft(Vector3.Dot(direction, camera != null ? camera.transform.right : Vector3.right) < 0);
    }
}

// Xuyen Tinh and Mua Tinh share one picture: the bow drawn for `windup` (rain: raised to the sky), then released.
public sealed class PNStarreaperDrawView : IPNActionView
{
    private readonly bool rain; private readonly float windup, recovery;
    private readonly string charge, release;
    private PNStarreaperPresentation presentation; private PNVisualBody body;
    private bool lead = true, fired, ended; private Vector3 aim;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public bool Fired => fired;

    public static IPNActionView CreatePierce(PNActionViewBuild build) => new PNStarreaperDrawView(build, false);
    public static IPNActionView CreateRain(PNActionViewBuild build) => new PNStarreaperDrawView(build, true);
    private PNStarreaperDrawView(PNActionViewBuild build, bool rain)
    {
        this.rain = rain;
        var p = (JObject)build.Data.Action.Perform;
        windup = p["windup"].Value<float>(); recovery = p["recovery"].Value<float>();
        charge = rain ? "rain_charge" : "pierce_charge"; release = rain ? "rain_release" : "pierce_release";
        var skill = build.Skill; aim = PNStarreaperViewShared.Flat(build.Direction, new Vector3(0f, 0f, 1f));
        body = skill.GetComponent<PNVisualBody>();
        PNStarreaperViewShared.Face(body, lead, aim);
        presentation = skill.GetComponent<PNStarreaperPresentation>();
        presentation?.BeginDraw(windup, Pose(), true, rain);
    }
    private Vector3 Pose() => rain ? Vector3.up * .99f + aim * .14f : aim;

    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return;
        float t = (float)age;
        if (t < windup)
        {
            if (lead) body?.PlayActionAt(charge, age, windup, seeking);
            presentation?.SetAge(t);
            return;
        }
        if (!fired)
        {
            fired = true;
            if (presentation != null) { presentation.SetAge(windup); presentation.Tick(0); presentation.Release(); presentation.EndPose(); }
        }
        if (lead) body?.PlayActionAt(release, t - windup, recovery, seeking);
    }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || key != PNStarreaperViewShared.AimFact || values == null || values.Length < 2) return;
        aim = PNStarreaperViewShared.Flat(new Vector3((float)values[0], 0f, (float)values[1]), aim);
        if (!fired) presentation?.SetAim(Pose());
        PNStarreaperViewShared.Face(body, lead, aim);
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind)
    {
        if (ended) return; ended = true;
        presentation?.EndPose(); presentation = null;
        body?.EndAction(); body = null;
    }
}

public sealed class PNStarreaperAfterimageView : IPNActionView
{
    public const string FinishFact = "finish";
    private const float ArrivalGrace = .1f;                                     // a retreat that sent no `finish` this long after its registered time is shown as over, the shot made
    private readonly float retreat, recovery;
    private PNStarreaperPresentation presentation; private PNVisualBody body;
    private bool lead = true, finished, shot, ended, overlayStarted; private float finishAt; private Vector3 aim;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public bool Shot => shot;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperAfterimageView(build);
    private PNStarreaperAfterimageView(PNActionViewBuild build)
    {
        var p = (JObject)build.Data.Action.Perform;
        recovery = p["recovery"].Value<float>(); retreat = p["motion"]["duration"].Value<float>();
        aim = PNStarreaperViewShared.Flat(build.Direction, new Vector3(0f, 0f, 1f));
        var skill = build.Skill;
        body = skill.GetComponent<PNVisualBody>();
        PNStarreaperViewShared.Face(body, lead, aim);
        presentation = skill.GetComponent<PNStarreaperPresentation>(); presentation?.BeginRetreat(retreat);
    }

    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return;
        float t = (float)age;
        if (!finished && t >= retreat + ArrivalGrace) Finish(true, retreat, aim);
        if (!finished) { if (lead) body?.PlayActionAt("dash", age, retreat + .1f, seeking); return; }
        if (!shot) return;
        if (lead)
        {
            // `shoot` is an Overlay motion on the rig: it is started once and plays on the actor's clock over the base. The base stays `dash`, held at the end of the retreat
            // (driving the base with the shot's age would pull it back to the start of the dash).
            body?.PlayActionAt("dash", Mathf.Min(t, retreat), retreat + .1f, seeking);
            if (!overlayStarted) { overlayStarted = true; body?.Actor?.Play("shoot", true); }
        }
        presentation?.SetAge(t - finishAt);
    }
    private void Finish(bool made, float at, Vector3 direction)
    {
        finished = true; finishAt = at; shot = made; aim = direction;
        if (!made) return;
        PNStarreaperViewShared.Face(body, lead, aim);
        if (presentation != null) { presentation.BeginDraw(recovery, aim); presentation.Release(); }
    }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || finished || key != FinishFact || values == null || values.Length < 1) return;
        var direction = values.Length >= 3 ? PNStarreaperViewShared.Flat(new Vector3((float)values[1], 0f, (float)values[2]), aim) : aim;
        Finish(values[0] > .5, Mathf.Max((float)age, 0f), direction);
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind)
    {
        if (ended) return; ended = true;
        presentation?.EndPose(); presentation = null;
        body?.EndAction(); body = null;
    }
}

// EN: The reap: the body dissolves, stands where the `appear` fact says, and sweeps; everything between is placed by the run's age and the registered times. A machine that saw no `appear` keeps the cast's own direction.
// VI: Gặt: tan biến, hiện ra ở chỗ dữ kiện `appear` báo, báo trước rồi quét; các nhịp còn lại đặt theo tuổi của run.
public sealed class PNStarreaperReapView : IPNActionView, IPNActionViewState
{
    public const string AppearFact = "appear";
    public bool IsState(string factKey) => factKey == AppearFact;
    private readonly PNStarreaperReapTimes times; private PNStarreaperPresentation presentation; private PNVisualBody body; private bool lead = true, rising, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public float Radius { get; }
    public float Inner { get; }
    public int Appeared { get; private set; }
    public Vector3 Point { get; private set; }
    public Vector3 Way { get; private set; }

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperReapView(build);
    private PNStarreaperReapView(PNActionViewBuild build)
    {
        var p = (JObject)build.Data.Action.Perform; times = PNStarreaperCombatContent.ReapTimes(p);
        Radius = PNHitCapture.ScaleLength(p["radius"].Value<float>(), build.Scale); Inner = PNHitCapture.ScaleLength(p["inner"].Value<float>(), build.Scale);
        Way = PNStarreaperViewShared.Flat(build.Direction, Vector3.forward); Point = build.Skill.transform.position;
        body = build.Skill.GetComponent<PNVisualBody>(); presentation = build.Skill.GetComponent<PNStarreaperPresentation>();
        PNStarreaperViewShared.Face(body, lead, Way); presentation?.BeginReap(times, Radius, Inner, p["angle"].Value<float>(), rising = p["rising"].Value<bool>(), Way);
    }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return; float t = (float)age; presentation?.SetHeldAge(t); if (!lead) return;
        // One motion per sweep, by phase: whatever the numbers are, the body appears at `AppearPhase` and the blade falls at `HitPhase`; the last one goes on into the rest.
        int sweep = 0; while (sweep + 1 < times.Count && t >= times.Vanish(sweep + 1)) sweep++; bool last = sweep + 1 == times.Count;
        body?.PlayActionAt(rising ? "reap_hook" : last ? "reap_last" : "reap", Phase(sweep, t), 1f, seeking);
    }
    public const float AppearPhase = .2f, HitPhase = .6f;
    public float Phase(int sweep, float t)
    {
        float end = sweep + 1 < times.Count ? times.Vanish(sweep + 1) : times.End;
        return t < times.Appear(sweep) ? AppearPhase * Mathf.InverseLerp(times.Vanish(sweep), times.Appear(sweep), t) : t < times.Hit(sweep) ? Mathf.Lerp(AppearPhase, HitPhase, Mathf.InverseLerp(times.Appear(sweep), times.Hit(sweep), t)) : Mathf.Lerp(HitPhase, 1f, Mathf.InverseLerp(times.Hit(sweep), end, t));
    }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || key != AppearFact || values == null || values.Length < 6) return; int sweep = (int)values[0]; if (sweep < 0 || sweep >= times.Count) return;
        Appeared = sweep + 1; Point = new Vector3((float)values[1], (float)values[2], (float)values[3]); Way = PNStarreaperViewShared.Flat(new Vector3((float)values[4], 0f, (float)values[5]), Way);
        presentation?.ReapAppeared(sweep, Point, Way); PNStarreaperViewShared.Face(body, lead, Way);
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; presentation?.EndHeld(); presentation = null; body?.EndAction(); body = null; }
}

// The ring: the step back, then the bow drawn until its turn comes (the last), then the shot. The shadows draw themselves (PNStarreaperShadowView).
public sealed class PNStarreaperRingView : IPNActionView
{
    public const string FinishFact = "finish";
    private readonly float retreat, shotAt, recovery; private PNStarreaperPresentation presentation; private PNVisualBody body; private bool lead = true, drawn, fired, ended; private Vector3 aim;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public bool Fired => fired;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperRingView(build);
    private PNStarreaperRingView(PNActionViewBuild build)
    {
        var p = (JObject)build.Data.Action.Perform; retreat = p["motion"]["duration"].Value<float>(); recovery = p["recovery"].Value<float>(); shotAt = p["aim"].Value<float>() + p["summon"]["limit"].Value<int>() * p["interval"].Value<float>();
        aim = PNStarreaperViewShared.Flat(build.Direction, Vector3.forward); body = build.Skill.GetComponent<PNVisualBody>(); PNStarreaperViewShared.Face(body, lead, aim);
        presentation = build.Skill.GetComponent<PNStarreaperPresentation>(); presentation?.BeginRetreat(retreat);
    }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return; float t = (float)age;
        if (t < retreat) { if (lead) body?.PlayActionAt("dash", age, retreat + .1f, seeking); return; }
        if (!drawn) { drawn = true; presentation?.BeginDraw(shotAt - retreat, aim, true); }
        if (t < shotAt) { if (lead) body?.PlayActionAt("pierce_charge", t - retreat, shotAt - retreat, seeking); if (!fired) presentation?.SetAge(t - retreat); return; }
        if (!fired) Release();
        if (lead) body?.PlayActionAt("pierce_release", t - shotAt, recovery, seeking);
    }
    private void Release()
    {
        fired = true; if (presentation == null) return; if (!drawn) { drawn = true; presentation.BeginDraw(shotAt - retreat, aim, true); }
        presentation.SetAge(shotAt - retreat); presentation.Tick(0); presentation.Release(); presentation.EndPose();
    }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || fired || values == null) return;
        if (key == PNStarreaperViewShared.AimFact && values.Length >= 2) aim = PNStarreaperViewShared.Flat(new Vector3((float)values[0], 0f, (float)values[1]), aim);
        else if (key == FinishFact && values.Length >= 3) aim = PNStarreaperViewShared.Flat(new Vector3((float)values[1], 0f, (float)values[2]), aim); else return;
        if (drawn) presentation?.SetAim(aim); PNStarreaperViewShared.Face(body, lead, aim); if (key == FinishFact) Release();
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; presentation?.EndPose(); presentation = null; body?.EndAction(); body = null; }
}

// EN: A shadow, on every machine: the puppet of the character's `shadow.appearance`, its bow, its shots and how it dissolves (PNStarreaperEchoVisual). It lives as long as the shadow's one cast.
// VI: Bóng của Starreaper trên mọi máy: hình con rối, cây cung, phát bắn và lúc tan, theo tuổi của lượt chiêu duy nhất của bóng.
public sealed class PNStarreaperShadowView : IPNActionView, IPNActionViewState
{
    public const string PlanFact = "plan", ShotFact = "shot", GoneFact = "gone";
    private const float Late = .15f;                                            // a shadow whose shot was never told dissolves this long after its last arrow was due
    public bool IsState(string factKey) => factKey == PlanFact;
    private readonly PNSkill skill; private readonly float gap; private readonly int count; private PNStarreaperEchoVisual echo; private PNGroundShadow ground; private float first, shown, dissolvedAt = -1f; private int shots; private bool begun, ended;
    public bool HasTail => false;
    public bool Lead { set { } }
    public bool Ended => ended;
    public int Shots => shots;
    public PNStarreaperEchoVisual Echo => echo;
    // Of all shadows this machine has drawn since it started: how many (evidence for the checks).
    public static int Drawn;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperShadowView(build);
    private PNStarreaperShadowView(PNActionViewBuild build)
    {
        skill = build.Skill; var p = build.Data.Action.Perform; first = p["delay"].Value<float>(); gap = p["gap"].Value<float>(); count = p["count"].Value<int>();
        var registry = EveRegistrySession.Context.Registry; var block = PNStarreaperShadowSummon.Block(registry, skill.GetComponent<PNStat>().CharacterId);
        echo = new PNStarreaperEchoVisual(skill.transform, registry, EveId.Parse(block["appearance"].Value<string>())); skill.GetComponent<PNStarreaperShadowSummon>()?.Shown(echo); Drawn++;
    }
    private void Begin(bool left) { begun = true; echo?.Begin(left, first, gap); }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended || echo == null) return; float t = (float)age, step = Mathf.Max(0f, t - shown); shown = t; if (!begun) Begin(false);
        echo.SetSize(PNBodyScale.Of(skill));                                    // as big as the Starreaper was: the shadow inherits its body_scale
        if (dissolvedAt < 0f && (shots >= count || t >= first + (count - 1) * gap + Late)) { dissolvedAt = t; echo.Dissolve(); }
        echo.Advance(t, step); if (ground == null) ground = skill.GetComponentInChildren<PNGroundShadow>(true); if (ground != null) ground.Suppressed = echo.IsTorn || echo.Gone > .5f;            // a torn one stands in its own pool
    }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || echo == null) return;
        if (key == PlanFact && values != null && values.Length >= 3 && shots == 0)
        {
            first = Mathf.Max(.05f, (float)values[0]); var look = new Vector3((float)values[1], 0f, (float)values[2]); bool left = PNStarreaperEchoVisual.IsLeft(look); if (!begun) Begin(left);
            echo.Aim(left ? Vector3.left : Vector3.right, first);       // it turns to his side with the bow upright, wherever the arrow will go
            if (values.Length >= 7) echo.Torn(new Vector3((float)values[3], 0f, (float)values[4]), new Vector3((float)values[5], 0f, (float)values[6]));
        }
        else if (key == ShotFact && values != null && values.Length >= 3) { if (!begun) Begin(false); shots = Mathf.Max(shots, (int)values[0] + 1); echo.Shot(new Vector3((float)values[1], 0f, (float)values[2])); }
        else if (key == GoneFact && dissolvedAt < 0f) { if (!begun) Begin(false); dissolvedAt = (float)age; echo.Dissolve(); }
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; if (skill != null) skill.GetComponent<PNStarreaperShadowSummon>()?.Shown(null); echo?.Dispose(); echo = null; }
}
#endif
