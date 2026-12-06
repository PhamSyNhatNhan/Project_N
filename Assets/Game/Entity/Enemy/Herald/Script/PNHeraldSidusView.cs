#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The picture of one Herald Sidus cast (Docs/ObservedViewPlan.md PV6, look: Docs/BuffLookPlan.md 3.6): the cast pose and PNHeraldPresentation (halo rays, gathering stars and wall,
//     the spreading wall, its floor line and the stars it leaves) are placed by the run's AGE, so a joiner sees the same moment. The Action still presents `recipients` facts
//     (up to 4 entity ids each); the picture no longer draws anything at them (the recipients wear the Sidus crown, a Buff presenter), so they are ignored here.
// VI: Hình của một lần Herald Sidus: tư thế và hiệu ứng theo tuổi; dữ kiện `recipients` không còn vẽ gì (người nhận đã có vương miện Sidus).
public sealed class PNHeraldSidusView : IPNActionView
{
    public const string RecipientsFact = "recipients";
    public const int IdsPerFact = 4;
    private readonly PNSkill skill; private readonly float windup, release, recovery, radius;
    private PNHeraldPresentation presentation; private PNVisualBody body;
    private bool lead = true, pulsed, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public bool Pulsed => pulsed;

    public static IPNActionView Create(PNActionViewBuild build) => new PNHeraldSidusView(build);
    private PNHeraldSidusView(PNActionViewBuild build)
    {
        skill = build.Skill;
        var p = (JObject)build.Data.Action.Perform;
        windup = p["windup"].Value<float>(); release = p["release"].Value<float>(); recovery = p["recovery"].Value<float>(); radius = p["radius"].Value<float>();
        body = skill.GetComponent<PNVisualBody>(); presentation = skill.GetComponent<PNHeraldPresentation>();
    }

    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return;
        float t = (float)age;
        if (lead) body?.PlayActionAt("cast", age, windup + release + recovery, seeking);
        presentation?.Cast(t, windup, release, recovery, radius);
        if (t >= windup) pulsed = true;
    }
    public void Fact(string key, double[] values, double age) { }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind)
    {
        if (ended) return; ended = true;
        presentation?.EndCast(kind == PNActionViewEnd.Completed); presentation = null;
        body?.EndAction(); body = null;
    }
}
#endif
