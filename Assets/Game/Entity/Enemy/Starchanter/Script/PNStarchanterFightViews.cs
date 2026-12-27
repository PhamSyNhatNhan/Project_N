#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The pictures of the Starchanter's blows and of its throw, placed by the run's AGE the same on every machine (Docs/StarSidusSkillsPlan.md 4.3).
//     Blows: the body's motion, the fork's swing with its stroke and what the blow leaves. Until its place is chosen a blow follows the `aim` facts (the first one: the cast's own direction and target), then it stays where it will
//     fall. The fans have no floor warning (user, 2026-12-27): the drawn-back, shining fork is the sign. The jump has one (PNStarchanterTone.Omen).
//     Throw: the arm goes back, the fork leaves (`thrown`) and the hand stays empty until it has rung. The flying fork is the projectile's picture, the ringing one the blast's.
// VI: Hình của các cái gõ và cú ném theo tuổi của run. Hai nhát quạt không có vệt báo trên sàn, dấu hiệu là âm thoa giơ lên và sáng; cú nhảy nện thì có. Ném xong tay trống tới khi âm thoa ngân xong.
public sealed class PNStarchanterStrikesView : IPNActionView, IPNActionViewState
{
    public const string AimFact = "aim";
    public bool IsState(string factKey) => factKey == AimFact;                   // where a blow falls stays true for a machine that begins to look late
    private sealed class Blow { public PNStarchanterBlowSpec Spec; public float Reach, Stop; public bool Locked; public Vector3 Point, Way; }
    private readonly PNSkill skill; private readonly Blow[] blows; private readonly float length; private readonly string motion; private PNStarchanterPresentation presentation; private PNVisualBody body; private bool lead = true, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public int Count => blows.Length;
    public float Radius(int index) => blows[index].Spec.Radius;
    public Vector3 Way(int index) => blows[index].Way;
    public Vector3 Point(int index) => blows[index].Point;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarchanterStrikesView(build);
    private PNStarchanterStrikesView(PNActionViewBuild build)
    {
        skill = build.Skill; var p = (JObject)build.Data.Action.Perform; var list = (JArray)p["blows"]; blows = new Blow[list.Count]; float at = 0f; bool leaps = false; var from = skill.transform.position; var way = build.Direction; way.y = 0; way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.forward;
        for (int i = 0; i < blows.Length; i++)
        {
            var data = list[i]; float start = at; at += data["after"].Value<float>(); float angle = data["angle"].Value<float>(); var step = data["step"] as JObject; leaps = angle >= 360f;
            blows[i] = new Blow { Way = way, Point = from, Stop = step?["stop"].Value<float>() ?? 0f, Reach = step?["motion"]["distance"].Value<float>() ?? 0f,
                Spec = new PNStarchanterBlowSpec { Start = start, At = at, Angle = angle, Radius = PNHitCapture.ScaleLength(data["radius"].Value<float>(), build.Scale), Forward = data["forward"].Value<float>(), Swing = leaps ? PNStarchanterSwing.Overhead : i % 2 == 0 ? PNStarchanterSwing.Across : PNStarchanterSwing.Rising } };
        }
        length = at + p["recovery"].Value<float>(); motion = blows.Length > 1 ? "combo" : leaps ? "leap" : "strike";
        if (build.Position.HasValue) { var delta = build.Position.Value - from; delta.y = 0; float distance = delta.magnitude; blows[0].Point = from + way * Mathf.Clamp(distance - blows[0].Stop, 0f, blows[0].Reach); }
        body = skill.GetComponent<PNVisualBody>(); presentation = skill.GetComponent<PNStarchanterPresentation>(); presentation?.BeginBlows(Array.ConvertAll(blows, x => x.Spec), way); body?.FaceAction(way);
    }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended || !lead) return; body?.PlayActionAt(motion, age, length, seeking); presentation?.SetBlowAge((float)age);
    }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || key != AimFact || values == null || values.Length < 7) return; int index = (int)values[0]; if (index < 0 || index >= blows.Length) return; var blow = blows[index]; if (blow.Locked) return;
        blow.Point = new Vector3((float)values[1], (float)values[2], (float)values[3]); blow.Way = new Vector3((float)values[4], 0f, (float)values[5]); blow.Locked = values[6] > .5;
        presentation?.AimBlow(index, blow.Point, blow.Way); if (lead) body?.FaceAction(blow.Way);
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind)
    {
        if (ended) return; ended = true; presentation?.EndBlows(); presentation = null; body?.EndAction(); body = null;
    }
}

public sealed class PNStarchanterThrowView : IPNActionView
{
    public const string AimFact = "aim", ThrownFact = "thrown";
    private const float Return = .12f;                                          // after the fork has rung
    private readonly float windup, length, fuse; private PNStarchanterPresentation presentation; private PNVisualBody body; private bool lead = true, thrown, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public bool Thrown => thrown;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarchanterThrowView(build);
    private PNStarchanterThrowView(PNActionViewBuild build)
    {
        var skill = build.Skill; var p = (JObject)build.Data.Action.Perform; windup = p["windup"].Value<float>(); length = windup + p["recovery"].Value<float>(); fuse = p["fuse"].Value<float>(); var way = build.Direction; way.y = 0;
        body = skill.GetComponent<PNVisualBody>(); presentation = skill.GetComponent<PNStarchanterPresentation>(); presentation?.BeginThrow(windup, way); body?.FaceAction(way);
    }
    public void Advance(double age, double rate, bool seeking) { if (ended || !lead) return; body?.PlayActionAt("throw", age, length, seeking); presentation?.SetBlowAge((float)age); }
    public void Fact(string key, double[] values, double age)
    {
        if (ended || values == null) return;
        if (key == AimFact && values.Length >= 2) { var way = new Vector3((float)values[0], 0f, (float)values[1]); presentation?.AimThrow(way); if (lead) body?.FaceAction(way); }
        else if (key == ThrownFact && values.Length >= 4) { thrown = true; presentation?.ForkAway((float)values[3] + fuse + Return); }
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; presentation?.EndBlows(); presentation = null; body?.EndAction(); body = null; }
}
#endif
