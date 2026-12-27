#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The pictures of the two Starforger runs (Docs/ObservedViewPlan.md PV6), placed by the run's AGE the same way on the machine that runs the Action and on one that only watches it.
//     Slam: the warning ring (sized by melee_scale like the hit), the crouch / air / slam body states, the hammer pose and the landing burst. The Action keeps the hop, the invulnerability and the hit and presents the
//     one physical result the picture depends on: `land` (1 = it landed and slammed, 0 = it was stopped before). With no `land` the landing is shown at its registered time.
//     With `hammers` (the Sidus form) each one has its own ring for the seconds before it, its own swing and its own blow: they break the floor, the cracks stay for the next one and the last bursts them open.
//     With a `step` before the last hammer the Action presents where it goes (`step`: x, y, z): that hammer's ring, blow and cracks are there, and the first cracks cool down where they are. The body itself is Move's.
//     Star: the cast pose and the forge. The star itself is a summon and is not part of the picture.
// VI: Hình của hai run Starforger theo tuổi của run. Slam: vòng cảnh báo, các trạng thái thân, tư thế búa, vụ nổ chạm đất; Action cấp dữ kiện `land` (1 chạm đất và nện, 0 bị chặn).
public sealed class PNStarforgerSlamView : IPNActionView, IPNActionViewState
{
    public const string LandFact = "land", StepFact = "step";
    public bool IsState(string factKey) => factKey == StepFact;                  // where the last hammer falls: true for the rest of the run
    private const float ArrivalGrace = .1f, ImpactSeconds = .65f;                // a landing older than the burst's life is not replayed for a late joiner
    private readonly PNSkill skill;
    private readonly float crouch, hop, recovery;
    private readonly float[] hammerAt = Array.Empty<float>(), hammerRadius; private readonly PNStarforgerTelegraph[] hammers; private readonly Vector3 landing; private PNStarforgerCracks cracks, lastCracks;
    private readonly float stepLock, stepSeconds; private bool stepKnown; private Vector3 stepTo;
    private PNStarforgerPresentation presentation; private PNVisualBody body; private PNStarforgerTelegraph telegraph;
    private bool lead = true, landed, slammed, ended, hidden; private float landAt;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public PNStarforgerTelegraph Telegraph => telegraph;
    public bool Landed => landed;
    public PNStarforgerCracks Cracks => cracks;
    public PNStarforgerCracks LastCracks => lastCracks;                          // of a last hammer that fell somewhere else
    public PNStarforgerTelegraph Hammer(int index) => hammers != null && index >= 0 && index < hammers.Length ? hammers[index] : null;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarforgerSlamView(build);
    private PNStarforgerSlamView(PNActionViewBuild build)
    {
        skill = build.Skill;
        var p = (JObject)build.Data.Action.Perform;
        crouch = p["crouch"].Value<float>(); recovery = p["recovery"].Value<float>(); hop = p["hop"]["duration"].Value<float>();
        landing = build.Position ?? throw new InvalidOperationException("The slam view needs the landing point.");
        float radius = PNHitCapture.ScaleLength(p["hit"]["radius"].Value<float>(), build.Scale);
        if (p["hammers"] is JArray more)
        {
            hammerAt = new float[more.Count]; hammerRadius = new float[more.Count]; hammers = new PNStarforgerTelegraph[more.Count];
            for (int i = 0; i < more.Count; i++) { hammerAt[i] = (i > 0 ? hammerAt[i - 1] : 0f) + more[i]["after"].Value<float>(); hammerRadius[i] = PNHitCapture.ScaleLength(more[i]["radius"].Value<float>(), build.Scale); }
            if (more.Last["step"] is JObject step) { stepLock = step["lockBefore"].Value<float>(); stepSeconds = step["hop"]["duration"].Value<float>(); }
        }
        try
        {
            body = skill.GetComponent<PNVisualBody>();
            var d = build.Direction; d.y = 0;
            Face(d);
            presentation = skill.GetComponent<PNStarforgerPresentation>(); presentation?.BeginSlam(crouch, hop, recovery, hammerAt, stepSeconds);
            telegraph = PNStarforgerTelegraph.Create(skill.gameObject.scene, landing, radius, crouch + hop);
        }
        catch { Release(); throw; }
    }
    private void Face(Vector3 direction)
    {
        if (!lead || direction.sqrMagnitude < 1e-8f) return;
        var actor = body != null ? body.Actor : null; var camera = PNViewCamera.Current;
        if (actor != null) actor.SetFacingLeft(Vector3.Dot(direction, camera != null ? camera.transform.right : Vector3.right) < 0);
    }

    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return;
        float t = (float)age;
        if (hidden) { cracks?.Hide(false); lastCracks?.Hide(false); telegraph?.SetVisible(true); for (int i = 0; i < hammerAt.Length; i++) hammers[i]?.SetVisible(true); hidden = false; }
        if (!landed && t >= crouch + hop + ArrivalGrace) Land(true, crouch + hop, t);
        if (lead)
        {
            if (!landed) { if (t < crouch) body?.PlayActionAt("crouch", age, crouch, seeking); else body?.PlayActionAt("air", t - crouch, hop, seeking); }
            else if (slammed)
            {
                float rest = hammerAt.Length > 0 ? hammerAt[hammerAt.Length - 1] + recovery : recovery;
                if (hammerAt.Length == 0 || body == null || !body.PlayActionAt("slam_sidus", t - landAt, rest, seeking)) body?.PlayActionAt("slam", t - landAt, rest, seeking);
            }
            presentation?.SetAge(t);
        }
        telegraph?.SetTime(t);
        if (landed && slammed) Hammers(t - landAt);
    }
    // Each hammer's ring fills in the time before it and bursts on its beat; one that is over when a machine begins to look is not replayed.
    private void Hammers(float since)
    {
        int last = hammerAt.Length - 1, here = stepLock > 0f ? last : hammerAt.Length;       // how many fall where it landed
        if (here > 0 && since >= hammerAt[0]) { if (cracks == null) cracks = new PNStarforgerCracks(skill.gameObject.scene, landing, First(hammerAt, here), First(hammerRadius, here), here == hammerAt.Length); cracks.Advance(since); }
        for (int i = 0; i < hammerAt.Length; i++)
        {
            bool steps = i >= here; float from = steps ? hammerAt[i] - stepLock : i > 0 ? hammerAt[i - 1] : 0f, wait = hammerAt[i] - from; if (since < from) return;
            if (steps && !stepKnown) { if (since < hammerAt[i]) return; var body = skill.transform.position; Step(new Vector3(body.x, landing.y, body.z)); }      // never told: it fell where the body stands
            if (steps && since >= hammerAt[i]) { if (lastCracks == null) lastCracks = new PNStarforgerCracks(skill.gameObject.scene, stepTo, new[] { hammerAt[i] }, new[] { hammerRadius[i] }); lastCracks.Advance(since); }
            if (since - hammerAt[i] > ImpactSeconds) { hammers[i]?.Dispose(); hammers[i] = null; continue; }
            if (hammers[i] == null)
            {
                hammers[i] = PNStarforgerTelegraph.Create(skill.gameObject.scene, steps ? stepTo : landing, hammerRadius[i], wait, i == last ? PNStarforgerBlow.Shatter : PNStarforgerBlow.Crack);
                if (steps) hammers[i].Kick(landing, stepLock - stepSeconds);
            }
            if (since >= hammerAt[i] && !hammers[i].Impacted) { hammers[i].SetTime(wait); hammers[i].Impact(); }
            hammers[i].SetTime(since - from);
        }
    }
    private static float[] First(float[] list, int count) { var part = new float[count]; Array.Copy(list, part, count); return part; }
    private void Step(Vector3 to) { stepKnown = true; stepTo = to; Face(new Vector3(to.x - landing.x, 0, to.z - landing.z)); }
    private void Land(bool slam, float at, float now)
    {
        landed = true; slammed = slam; landAt = at;
        if (presentation != null) { presentation.SetAge(at); presentation.Slam(); }
        telegraph?.SetTime(at);
        if (now - at <= ImpactSeconds) telegraph?.Impact();
        else { telegraph?.Dispose(); telegraph = null; }
        telegraph?.SetTime(now);
    }

    public void Fact(string key, double[] values, double age)
    {
        if (ended || values == null) return;
        if (key == StepFact) { if (!stepKnown && stepLock > 0f && values.Length >= 3) Step(new Vector3((float)values[0], (float)values[1], (float)values[2])); return; }
        if (landed || key != LandFact || values.Length < 1) return;
        float at = Mathf.Max((float)age, crouch);
        Land(values[0] > .5, at, Mathf.Max(at, telegraph != null ? telegraph.Age : at));
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { if (ended) return; hidden = true; cracks?.Hide(true); lastCracks?.Hide(true); telegraph?.SetVisible(false); for (int i = 0; i < hammerAt.Length; i++) hammers[i]?.SetVisible(false); }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; Release(); }
    private void Release()
    {
        cracks?.Dispose(); cracks = null; lastCracks?.Dispose(); lastCracks = null; telegraph?.Dispose(); telegraph = null; for (int i = 0; hammers != null && i < hammers.Length; i++) { hammers[i]?.Dispose(); hammers[i] = null; }
        presentation?.EndPose(); presentation = null;
        body?.EndAction(); body = null;
    }
}

public sealed class PNStarforgerStarView : IPNActionView
{
    private readonly PNSkill skill;
    private readonly float cast, recovery;
    private PNStarforgerPresentation presentation; private PNVisualBody body;
    private bool lead = true, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarforgerStarView(build);
    private PNStarforgerStarView(PNActionViewBuild build)
    {
        skill = build.Skill;
        var p = (JObject)build.Data.Action.Perform;
        cast = p["cast"].Value<float>(); recovery = p["recovery"].Value<float>();
        body = skill.GetComponent<PNVisualBody>();
        var d = build.Direction; d.y = 0;
        var actor = body != null ? body.Actor : null; var camera = PNViewCamera.Current;
        if (lead && actor != null && d.sqrMagnitude > 1e-8f) actor.SetFacingLeft(Vector3.Dot(d, camera != null ? camera.transform.right : Vector3.right) < 0);
        presentation = skill.GetComponent<PNStarforgerPresentation>(); presentation?.BeginStar(cast, recovery);
    }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return;
        body?.PlayActionAt("cast_star", age, cast + recovery, seeking);
        presentation?.SetAge((float)age);
    }
    public void Fact(string key, double[] values, double age) { }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind)
    {
        if (ended) return; ended = true;
        presentation?.EndPose(); presentation = null;
        body?.EndAction(); body = null;
    }
}
#endif
