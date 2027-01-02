using System;
using EveEngine;
using Newtonsoft.Json.Linq;
#if UNITY_5_3_OR_NEWER
using UnityEngine;
#endif

// EN: `project_n:emote`: the body plays one of its motions for a while and, if asked, turns to where the skill is aimed. It does nothing else, so any character can use it: a greeting, a nap, a hop for joy. Payload:
//       motion   a state of the character's picture (2D or 3D), at most 64 characters; a picture without it just stands
//       seconds  above 0 to 600 (a looping motion repeats, one that does not stays in its last pose)
//       turn     true (default) = it turns to the aim, false = it stays as it faces
// VI: Thân phát một động tác trong một lúc và quay về hướng ngắm nếu muốn; không làm gì khác, nhân vật nào cũng dùng được.
public static class PNEmote
{
    public static readonly EveId Action = EveId.Parse("project_n:emote");
    public static (string Motion, float Seconds, bool Turn) Parse(JToken payload)
    {
        var p = PNBuffContentBatch.Object(payload); PNBuffContentBatch.Fields(p, "motion", "seconds", "turn");
        string motion = PNBuffContentBatch.String(p, "motion"); if (motion.Length == 0 || motion.Length > 64) throw new FormatException("emote motion is a name of 1 to 64 characters.");
        double seconds = PNBuffContentBatch.Number(p, "seconds"); if (!(seconds > 0) || seconds > 600) throw new FormatException("emote seconds must be above 0 and at most 600.");
        if (p["turn"] != null && p["turn"].Type != JTokenType.Boolean) throw new FormatException("emote turn is true or false.");
        return (motion, (float)seconds, p["turn"] == null || p["turn"].Value<bool>());
    }
    public static void Register(EveRegistryHub hub)
    {
        var emote = new PNSkillActionDefinition(Action, typeof(PNEmoteAction), (data, _) => Parse(data.Perform), PNSkillContextRequirements.Direction);
#if UNITY_5_3_OR_NEWER
        emote.WithView(PNEmoteView.Create);
#endif
        hub.Actions().Register(emote);
    }
}
public class PNEmoteAction : PNSkillAction
{
    private PNSkillActionContext context; private float seconds, age; private bool performed, ended;
#if UNITY_5_3_OR_NEWER
    public override bool HasAuxiliaryTimeline => true;
    public override bool AdvanceAuxiliary(float delta) { if (performed && !ended && delta > 0) age += delta; return performed && age >= seconds; }
#endif
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("An emote starts once.");
        seconds = PNEmote.Parse(c.Data.Action.Perform).Seconds; context = c; c.BeginAction();
    }
    public override void Perform(PNSkillActionContext c) { if (!ReferenceEquals(c, context) || performed) throw new InvalidOperationException("Invalid emote Perform."); performed = true; }
    public override void Exit(PNSkillActionContext c) { c.CompleteAction(); ended = true; }
    public override void Cancel(PNSkillActionContext c) { c?.CancelEffects(); ended = true; }
}
#if UNITY_5_3_OR_NEWER
// The motion, placed by the age of the cast: the same moment on every machine, whoever comes later included.
public sealed class PNEmoteView : IPNActionView
{
    private readonly string motion; private readonly float seconds; private readonly bool turn; private readonly Vector3 way; private PNVisualBody body; private bool lead = true, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public static IPNActionView Create(PNActionViewBuild build) => new PNEmoteView(build);
    private PNEmoteView(PNActionViewBuild build) { (motion, seconds, turn) = PNEmote.Parse(build.Data.Action.Perform); way = build.Direction; way.y = 0; body = build.Skill.GetComponent<PNVisualBody>(); }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended || !lead || body == null) return;
        if (turn && way.sqrMagnitude > 1e-6f) body.FaceAction(way);
        body.PlayActionAt(motion, age, seconds, seeking);
    }
    public void Fact(string key, double[] values, double age) { }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; if (body != null) body.EndAction(); body = null; }
}
#endif
