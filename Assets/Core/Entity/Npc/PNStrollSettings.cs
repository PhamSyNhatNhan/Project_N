using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The `stroll` block of a character's data (Docs/Entity3DPlan.md 5.8): how somebody who lives in a room or a world passes the time. Read by PNStrollBehavior, for every NPC that walks (prefab `project_n:npc_walker`).
//       radius      metres round the place where it came into the world that it stays within, 0.5 to 50
//       walk        [least, most] metres of one walk
//       rest        [least, most] seconds it stands between two walks
//       pace        the share of its move speed it walks at, above 0 to 1 (default 1)
//       activities  up to 16 of { skill, when, ... }: a registered skill of this character (usually the Action project_n:emote) and the occasion for it
//         when "rest"    at the start of a rest, with `chance` 0..1 (the chances of a character add up to at most 1)
//         when "near"    a player comes within `range` metres; then not again for `pause` seconds; it turns to the player
//         when "alone"   nobody was within `range` metres for `after` seconds; it ends as soon as somebody comes
//         when "moment"  something happened in the world: `moment` is the id it is told by (PNWorldMoments), `range` how far it notices (default 50), `pause` as above
//     Absent = it stands where it is. Unknown fields are refused.
// VI: Khối `stroll` trong dữ liệu nhân vật: một NPC đi lại giết thời gian thế nào. Hoạt động là skill đăng ký của chính nhân vật đó, kèm dịp để làm.
public enum PNStrollWhen { Rest, Near, Alone, Moment }
public sealed class PNStrollActivity
{
    public EveId Skill { get; internal set; }
    public PNStrollWhen When { get; internal set; }
    public float Chance { get; internal set; }
    public float Range { get; internal set; }
    public float Pause { get; internal set; }
    public float After { get; internal set; }
    public EveId Moment { get; internal set; }
}
public sealed class PNStrollSettings
{
    public const int MaxActivities = 16;
    public float Radius { get; private set; }
    public float WalkLeast { get; private set; }
    public float WalkMost { get; private set; }
    public float RestLeast { get; private set; }
    public float RestMost { get; private set; }
    public float Pace { get; private set; }
    public IReadOnlyList<PNStrollActivity> Activities { get; private set; }

    // Null when the character has no such block.
    public static PNStrollSettings Parse(object data)
    {
        if (!(data is JObject root) || root["stroll"] == null) return null;
        var o = PNBuffContentBatch.Object(root["stroll"]); PNBuffContentBatch.Fields(o, "radius", "walk", "rest", "pace", "activities");
        var s = new PNStrollSettings { Radius = Number(o, "radius", .5, 50), Pace = o["pace"] == null ? 1f : Number(o, "pace", .01, 1) };
        (s.WalkLeast, s.WalkMost) = Pair(o, "walk", .1, 100); (s.RestLeast, s.RestMost) = Pair(o, "rest", 0, 600);
        var list = new List<PNStrollActivity>();
        if (o["activities"] != null)
        {
            if (!(o["activities"] is JArray array) || array.Count > MaxActivities) throw new FormatException("stroll activities must be a list of at most " + MaxActivities + ".");
            foreach (var token in array) list.Add(Activity(PNBuffContentBatch.Object(token)));
        }
        if (list.Where(a => a.When == PNStrollWhen.Rest).Sum(a => a.Chance) > 1.0001f) throw new FormatException("the chances of the stroll activities of a rest add up to more than 1.");
        s.Activities = list.AsReadOnly(); return s;
    }
    private static PNStrollActivity Activity(JObject o)
    {
        var skill = EveId.Parse(PNBuffContentBatch.String(o, "skill")); string when = PNBuffContentBatch.String(o, "when");
        switch (when)
        {
            case "rest": PNBuffContentBatch.Fields(o, "skill", "when", "chance"); return new PNStrollActivity { Skill = skill, When = PNStrollWhen.Rest, Chance = Number(o, "chance", 0, 1) };
            case "near": PNBuffContentBatch.Fields(o, "skill", "when", "range", "pause"); return new PNStrollActivity { Skill = skill, When = PNStrollWhen.Near, Range = Number(o, "range", .1, 50), Pause = Number(o, "pause", 0, 3600) };
            case "alone": PNBuffContentBatch.Fields(o, "skill", "when", "range", "after"); return new PNStrollActivity { Skill = skill, When = PNStrollWhen.Alone, Range = Number(o, "range", .1, 50), After = Number(o, "after", 0, 3600) };
            case "moment":
                PNBuffContentBatch.Fields(o, "skill", "when", "moment", "range", "pause");
                return new PNStrollActivity { Skill = skill, When = PNStrollWhen.Moment, Moment = EveId.Parse(PNBuffContentBatch.String(o, "moment")), Range = o["range"] == null ? 50f : Number(o, "range", .1, 200), Pause = o["pause"] == null ? 0f : Number(o, "pause", 0, 3600) };
            default: throw new FormatException("a stroll activity's when is rest, near, alone or moment, not " + when + ".");
        }
    }
    private static float Number(JObject o, string key, double least, double most)
    {
        double n = PNBuffContentBatch.Number(o, key);
        if (double.IsNaN(n) || n < least || n > most) throw new FormatException("stroll " + key + " must be from " + least + " to " + most + ".");
        return (float)n;
    }
    private static (float, float) Pair(JObject o, string key, double least, double most)
    {
        if (!(o[key] is JArray a) || a.Count != 2 || a.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float)) throw new FormatException("stroll " + key + " must be [least, most].");
        double x0 = a[0].Value<double>(), x1 = a[1].Value<double>();
        if (!(x0 >= least) || !(x1 >= x0) || !(x1 <= most)) throw new FormatException("stroll " + key + " must be [least, most] from " + least + " to " + most + ".");
        return ((float)x0, (float)x1);
    }

    // Every activity names a skill the character itself has.
    public static void Validate(EveCharacterDefinition character, EveRegistryHub hub)
    {
        var s = Parse(character.Data); if (s == null) return;
        var own = new HashSet<EveId>(character.SkillIds.Select(hub.Skills.ResolveIdentity));
        foreach (var a in s.Activities)
        {
            if (!own.Contains(hub.Skills.ResolveIdentity(a.Skill))) throw new FormatException("Character " + character.Id + ": stroll activity " + a.Skill + " is not a skill of this character.");
            // Checked now and not when it first does it, minutes into a room.
            var data = PNSkillData.Parse(hub.Skills.Get(a.Skill).Data); if (data == null) throw new FormatException("Character " + character.Id + ": stroll activity " + a.Skill + " has no action.");
            hub.Actions().Get(data.Action.Id).ValidatePayload(data.Action, hub);
        }
    }
}
