#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The picture of one Diem sao run (Docs/ObservedViewPlan.md PV6): the thrown gold spear and its mark, the spectral spear, the trails, the spear pose and the body's motion, placed by the run's AGE.
//     The marked point is the run's context position (the behavior already clamps it to the registered range), so a machine that joins late needs nothing else. The Action keeps the motion and presents
//     the one physical result the picture depends on: `finish` (1 = the Starkeeper reached the star, 0 = a wall stopped it). With no `finish` the lunge is shown as arriving.
//     The Sidus form throws a second star when the first lunge ends (`again` = its place); its `finish` carries a 1 as second value.
// VI: Hình của một lần Diem sao theo tuổi của run. Điểm đánh dấu là vị trí trong ngữ cảnh run; Action chỉ cấp dữ kiện `finish` (1 tới sao, 0 bị tường chặn).
public sealed class PNStarkeeperPointView : IPNActionView, IPNActionViewState
{
    public const string FinishFact = "finish", AgainFact = "again";
    private const float ArrivalGrace = .1f;                                    // a lunge that sent no `finish` this long after its registered time is shown as arrived
    private const float TrailSeconds = .35f;                                   // what is left of the first lunge when the second star is thrown is gone after this
    // The body's motion `star_point` is drawn for a windup of 2 s, fully drawn back from 1.2 s on; other windups play it faster or slower up to the lunge.
    private const float DrawnWindup = 2f, DrawnBack = 1.2f, PullBackSeconds = .12f;
    private sealed class Star { public PNStarkeeperPointVisual Visual; public float Start, Windup; public bool Finished; }
    private readonly PNSkill skill;
    private readonly float windup, lunge, recovery, againWindup, markRadius;
    private readonly Vector3 anchor;
    private PNStarkeeperPresentation presentation; private PNVisualBody body; private Star star, past;     // the star being lunged at; the first one while its trails fade
    private float pullFrom;
    private bool lead = true, ended, hidden; private float shown;
    public bool HasTail => star?.Visual != null && star.Visual.IsFading;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public PNStarkeeperPointVisual Visual => star?.Visual;
    public bool SecondStar { get; private set; }

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarkeeperPointView(build);
    private PNStarkeeperPointView(PNActionViewBuild build)
    {
        skill = build.Skill;
        var p = (JObject)build.Data.Action.Perform;
        windup = p["windup"].Value<float>(); recovery = p["recovery"].Value<float>(); lunge = p["motion"]["duration"].Value<float>(); markRadius = p["markRadius"].Value<float>();
        againWindup = p["again"]?["windup"].Value<float>() ?? 0f;
        anchor = build.Position ?? throw new InvalidOperationException("The star point view needs the marked point.");
        try
        {
            body = skill.GetComponent<PNVisualBody>();
            var facing = build.Direction; facing.y = 0;
            presentation = skill.GetComponent<PNStarkeeperPresentation>(); presentation?.BeginPoint(windup, lunge, facing.sqrMagnitude > 1e-6f ? facing.normalized : new Vector3(0f, 0f, 1f));
            star = new Star { Windup = windup }; star.Visual = PNStarkeeperPointVisual.Create(skill.transform, presentation, anchor, markRadius, windup, null, facing);
        }
        catch { Release(false); throw; }
    }

    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return;
        float t = (float)age, local = t - star.Start; shown = t;
        if (hidden) { if (star.Visual != null) star.Visual.gameObject.SetActive(true); hidden = false; }
        if (lead)
        {
            body?.PlayActionAt("star_point", BodyAge(t), DrawnWindup + lunge + recovery, seeking);
            presentation?.SetAge(local);
        }
        if (past != null) { if (t - star.Start >= TrailSeconds) { past.Visual?.Dispose(); past = null; } else past.Visual.SetTime(t - past.Start, false); }
        if (star.Visual == null) return;
        if (!star.Finished && local >= star.Windup + lunge + ArrivalGrace) Finish(true, star.Windup + lunge, local);
        star.Visual.SetTime(local, local >= star.Windup && !star.Finished);
    }
    private float BodyAge(float t)
    {
        float local = t - star.Start;
        if (local >= star.Windup) return DrawnWindup + (local - star.Windup);
        if (!SecondStar) return local * DrawnWindup / star.Windup;
        float pull = Mathf.Min(PullBackSeconds, star.Windup * .5f);            // the lean of the first lunge goes back into the drawn-back pose, then the last of the charge
        return local < pull ? Mathf.Lerp(pullFrom, DrawnBack, Mathf.Max(0f, local) / pull) : Mathf.Lerp(DrawnBack, DrawnWindup, (local - pull) / (star.Windup - pull));
    }
    private void Finish(bool arrived, float at, float now)
    {
        star.Finished = true;
        star.Visual.SetTime(at, false); star.Visual.Finish(arrived); star.Visual.SetTime(now, false);
    }
    private void Again(Vector3 mark, float at)
    {
        if (SecondStar || againWindup <= 0f || star.Visual == null) return;
        if (!star.Finished) Finish(true, Mathf.Max(at, star.Windup), Mathf.Max(at, star.Visual.VisualAge));
        pullFrom = BodyAge(Mathf.Min(at, windup + lunge));
        var way = mark - skill.transform.position; way.y = 0; if (way.sqrMagnitude < .01f) { way = mark - anchor; way.y = 0; }
        way = way.sqrMagnitude > 1e-6f ? way.normalized : new Vector3(0f, 0f, 1f);
        presentation?.BeginPoint(againWindup, lunge, way, true);
        past = star; SecondStar = true;
        star = new Star { Start = at, Windup = againWindup }; star.Visual = PNStarkeeperPointVisual.Create(skill.transform, presentation, mark, markRadius, againWindup, null, way, past.Visual);
        if (lead) body?.FaceAction(way);
        if (hidden) star.Visual.gameObject.SetActive(false);
    }

    // The second star is true for the rest of the run: a machine that begins to show it late still needs it.
    public bool IsState(string factKey) => factKey == AgainFact;
    public void Fact(string key, double[] values, double age)
    {
        if (ended || star.Visual == null || values == null || values.Length < 1) return;
        if (key == AgainFact) { if (values.Length >= 3) Again(new Vector3((float)values[0], (float)values[1], (float)values[2]), (float)age); if (SecondStar) Advance(shown, 0, false); return; }     // a view that joins late takes this fact after its frame was placed: place it again
        if (key != FinishFact || star.Finished || (values.Length >= 2 && values[1] > .5) != SecondStar) return;
        float at = Mathf.Max((float)age - star.Start, star.Windup); Finish(values[0] > .5, at, Mathf.Max(at, star.Visual.VisualAge));
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { if (ended) return; hidden = true; past?.Visual?.Dispose(); past = null; if (star.Visual != null) star.Visual.gameObject.SetActive(false); }
    public void End(PNActionViewEnd kind)
    {
        if (ended) { star?.Visual?.Dispose(); star = null; return; }                              // the second end is the teardown: the recall fade is cut
        ended = true; Release(kind == PNActionViewEnd.Cancelled);
    }
    private void Release(bool fade)
    {
        past?.Visual?.Dispose(); past = null;
        if (star?.Visual != null) { if (fade) star.Visual.CancelFade(); else { star.Visual.Dispose(); star = null; } }
        presentation?.EndPose(); presentation = null;
        body?.EndAction(); body = null;
    }
}
#endif
