#if UNITY_5_3_OR_NEWER
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// The views of the three forms of the scythe skill: placed by the run's age and the registered times on every machine; the facts bring only what age cannot tell. A machine that heard none keeps the cast's own direction.
public abstract class PNStarreaperFormView : IPNActionView, IPNActionViewState
{
    protected PNStarreaperPresentation Presentation { get; private set; }
    protected PNVisualBody Body { get; private set; }
    protected bool Leading { get; private set; } = true;
    public bool HasTail => false;
    public bool Lead { set { Leading = value; } }
    public bool Ended { get; private set; }
    public Vector3 Way { get; protected set; }
    protected abstract string State { get; }
    public abstract bool IsState(string factKey);
    protected PNStarreaperFormView(PNActionViewBuild build)
    { Way = PNStarreaperViewShared.Flat(build.Direction, Vector3.forward); Body = build.Skill.GetComponent<PNVisualBody>(); Presentation = build.Skill.GetComponent<PNStarreaperPresentation>(); PNStarreaperViewShared.Face(Body, Leading, Way); }
    // The body's motion is authored by phase, so it fits whatever the registered times are.
    protected abstract float Phase(float t);
    public virtual void Advance(double age, double rate, bool seeking) { if (Ended) return; Presentation?.SetHeldAge((float)age); if (Leading) Body?.PlayActionAt(State, Mathf.Clamp01(Phase((float)age)), 1f, seeking); }
    public abstract void Fact(string key, double[] values, double age);
    protected static float Part(float from, float to, float t0, float t1, float t) => Mathf.Lerp(from, to, Mathf.InverseLerp(t0, t1, t));
    protected static Vector3 At(double[] v, int i) => new Vector3((float)v[i], (float)v[i + 1], (float)v[i + 2]);
    protected void Turn(double x, double z) { Way = PNStarreaperViewShared.Flat(new Vector3((float)x, 0f, (float)z), Way); PNStarreaperViewShared.Face(Body, Leading, Way); }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind) { if (Ended) return; Ended = true; Presentation?.EndHeld(); Presentation = null; Body?.EndAction(); Body = null; }
}

public sealed class PNStarreaperMoonCutView : PNStarreaperFormView
{
    public const string AppearFact = "appear", CutFact = "cut"; public const float AppearPhase = .15f, FirstPhase = .40f, LastPhase = .70f;
    private readonly PNStarreaperCutTimes times; private readonly PNStarreaperMoonCutVisual visual;
    public int Cuts { get; private set; }
    public Vector3 Point { get; private set; }
    public override bool IsState(string factKey) => factKey == AppearFact;
    protected override string State => "moon_cut";
    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperMoonCutView(build);
    private PNStarreaperMoonCutView(PNActionViewBuild build) : base(build)
    { times = PNStarreaperScytheContent.CutTimes((JObject)build.Data.Action.Perform); Point = build.Skill.transform.position; Presentation?.BeginHeld(height => new PNStarreaperMoonCutVisual(Presentation.transform, height, times, PNStarreaperScytheContent.CutSides((JObject)build.Data.Action.Perform), Way)); visual = Presentation?.Held as PNStarreaperMoonCutVisual; }
    protected override float Phase(float t) { float first = times.Cut(0), last = times.Cut(times.Count - 1); return t < times.Appear ? Part(0f, AppearPhase, 0f, times.Appear, t) : t < first ? Part(AppearPhase, FirstPhase, times.Appear, first, t) : t < last ? Part(FirstPhase, LastPhase, first, last, t) : Part(LastPhase, 1f, last, times.End, t); }
    public override void Fact(string key, double[] v, double age)
    {
        if (Ended || v == null) return;
        if (key == AppearFact && v.Length >= 5) { Point = At(v, 0); Turn(v[3], v[4]); visual?.Appeared(Point, Way); }
        else if (key == CutFact && v.Length >= 3 && v[0] >= 0 && v[0] < times.Count) { Cuts = (int)v[0] + 1; Turn(v[1], v[2]); visual?.Cut((int)v[0], Way); }
    }
}

public sealed class PNStarreaperEclipseView : PNStarreaperFormView
{
    public const string HoverFact = "hover"; public const float AppearPhase = .15f, StrikePhase = .6f, LandPhase = .72f; private readonly float dissolve, strike, land, end; private readonly PNStarreaperEclipseHandVisual visual;
    public Vector3 Point { get; private set; }
    public float Height { get; private set; }
    public override bool IsState(string factKey) => factKey == HoverFact;
    protected override string State => "eclipse";
    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperEclipseView(build);
    private PNStarreaperEclipseView(PNActionViewBuild build) : base(build)
    {
        var p = build.Data.Action.Perform; var hover = p["hover"]; dissolve = hover["dissolve"].Value<float>(); strike = p["warning"].Value<float>(); land = strike + hover["hang"].Value<float>() + hover["fall"].Value<float>(); end = land + p["recovery"].Value<float>(); Height = hover["height"].Value<float>(); Point = build.Skill.transform.position;
        Presentation?.BeginHeld(height => new PNStarreaperEclipseHandVisual(Presentation.transform, height, dissolve, strike, land, end - land, Height, p["blast"]["radius"].Value<float>(), Way)); visual = Presentation?.Held as PNStarreaperEclipseHandVisual;
    }
    protected override float Phase(float t) => t < dissolve ? Part(0f, AppearPhase, 0f, dissolve, t) : t < strike ? Part(AppearPhase, StrikePhase, dissolve, strike, t) : t < land ? Part(StrikePhase, LandPhase, strike, land, t) : Part(LandPhase, 1f, land, end, t);
    public override void Fact(string key, double[] v, double age)
    {
        if (Ended || v == null || key != HoverFact || v.Length < 6) return; Point = At(v, 0); Height = Mathf.Clamp((float)v[3], 0f, 10f); var lit = PNStarreaperViewShared.Flat(new Vector3((float)v[4], 0f, (float)v[5]), Vector3.forward);
        // It looks along the cut, toward the side its target was on.
        var along = PNStarreaperEclipseVisual.Chord(lit, PNViewCamera.Current); Turn(along.x, along.z); visual?.Hover(Point, Height, lit, Way);
    }
}

public sealed class PNStarreaperRushView : PNStarreaperFormView
{
    public const string LineFact = "line", FinishFact = "finish"; public const float RushPhase = .4f, ArrivePhase = .55f, HitPhase = .65f;
    private readonly float windup, duration, swing, recovery; private readonly PNStarreaperRushVisual visual;
    public float Length { get; private set; }
    public Vector3 Origin { get; private set; }
    public bool Finished { get; private set; }
    public override bool IsState(string factKey) => factKey == LineFact;
    protected override string State => "rush";
    public static IPNActionView Create(PNActionViewBuild build) => new PNStarreaperRushView(build);
    private PNStarreaperRushView(PNActionViewBuild build) : base(build)
    {
        var p = build.Data.Action.Perform; var motion = p["motion"]; windup = p["windup"].Value<float>(); swing = p["swing"].Value<float>(); recovery = p["recovery"].Value<float>(); duration = motion["duration"].Value<float>(); Length = motion["distance"].Value<float>(); Origin = build.Skill.transform.position;
        float radius = PNHitCapture.ScaleLength(p["radius"].Value<float>(), build.Scale); Presentation?.BeginHeld(height => new PNStarreaperRushVisual(Presentation.transform, height, windup, duration, swing, recovery, radius, Length, Way)); visual = Presentation?.Held as PNStarreaperRushVisual;
    }
    protected override float Phase(float t)
    { float there = windup + duration, hit = there + swing; return t < windup ? Part(0f, RushPhase, 0f, windup, t) : t < there ? Part(RushPhase, ArrivePhase, windup, there, t) : t < hit ? Part(ArrivePhase, HitPhase, there, hit, t) : Part(HitPhase, 1f, hit, hit + recovery, t); }
    public override void Fact(string key, double[] v, double age)
    {
        if (Ended || v == null) return;
        if (key == LineFact && v.Length >= 6) { Origin = At(v, 0); Turn(v[3], v[4]); Length = Mathf.Clamp((float)v[5], 0f, 100f); visual?.Line(Origin, Way, Length); }
        else if (key == FinishFact && v.Length >= 1) { Finished = true; visual?.Arrived(); }
    }
}
#endif
