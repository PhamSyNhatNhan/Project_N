using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// The scythe skill of a Sidus Starreaper (Docs/StarSidusSkillsPlan.md 4.5; user, 2026-12-27: "one skill that rolls once when it is used"). It is one of three registered forms; the behavior rolls which, and all three pay the
// FIRST form's cooldown Ability (`starreaper_moon_cut_ready`, 12 s), so they come round as one skill:
//   starreaper_moon_cut : stands off its target and cuts the air three times; what the blade cuts out of the air flies on: over one half of him, over the other, and the last one, brought down from above, through the middle.
//   starreaper_eclipse  : a disc of darkness lies over him, off its middle; it hangs in the air over that middle, cuts the disc after `warning` seconds and only then comes down; the near edge has a lit rim: that way lies the way out.
//   starreaper_rush     : marks a circle round him, becomes darkness, is there a moment later (the way itself hurts nobody) and swings the blade once round itself; the line it came along bursts a moment later (the trail, a strip blast).
// Every number lives in these payloads.
public static class PNStarreaperScytheContent
{
    public static readonly EveId MoonCut = EveId.Parse("project_n:starreaper_moon_cut"), Eclipse = EveId.Parse("project_n:starreaper_eclipse"), Rush = EveId.Parse("project_n:starreaper_rush"),
        MoonCutAction = EveId.Parse("project_n:starreaper_moon_cut_action"), EclipseAction = EveId.Parse("project_n:starreaper_eclipse_action"), RushAction = EveId.Parse("project_n:starreaper_rush_action"),
        Crescent = EveId.Parse("project_n:starreaper_crescent"), UprightCrescent = EveId.Parse("project_n:starreaper_crescent_upright"), EclipseBlast = EveId.Parse("project_n:starreaper_eclipse_blast"), Trail = EveId.Parse("project_n:starreaper_rush_trail");
    public static IReadOnlyList<EveId> Forms { get; } = Array.AsReadOnly(new[] { MoonCut, Eclipse, Rush });
    public const int MaxSides = 4;

    private const string Damage = @"{'value':{'amount':150,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}";

    public static void Register(EveRegistryHub hub)
    {
        var instances = hub.Instances();
        instances.Register(new PNProjectileDefinition(Crescent, typeof(PNStarreaperCrescentProjectile), Blade(6, 6, 1.3, .4, .3), PNDirectionalSettings.ValidateDefinition, ValidateCrescentInput));
        instances.Register(new PNProjectileDefinition(UprightCrescent, typeof(PNStarreaperCrescentProjectile), Blade(8, 7, .5, .6, .5), PNDirectionalSettings.ValidateDefinition, ValidateCrescentInput));
        void Empty(JToken token, EveRegistryHub registry) => PNBuffContentBatch.Fields(PNBuffContentBatch.Object(token));
        instances.Register(new PNBlastDefinition(EclipseBlast, typeof(PNStarreaperEclipseBlast), new JObject(), Empty, input => ValidateEclipseBlast(input)));
        instances.Register(new PNBlastDefinition(Trail, typeof(PNStarreaperTrailBlast), new JObject(), Empty, input => PNBlastSchema.ValidateStrip(input)));
        Action<JToken, PNContentReferenceContext> locks = (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock");
        var moon = new PNSkillActionDefinition(MoonCutAction, typeof(PNStarreaperMoonCutAction), (a, h) => ValidateMoonCut(a, h), PNSkillContextRequirements.Direction, locks);
        var eclipse = new PNSkillActionDefinition(EclipseAction, typeof(PNStarreaperEclipseAction), (a, h) => ValidateEclipse(a, h), PNSkillContextRequirements.Direction, locks);
        var rush = new PNSkillActionDefinition(RushAction, typeof(PNStarreaperRushAction), (a, h) => ValidateRush(a, h), PNSkillContextRequirements.Direction | PNSkillContextRequirements.Position, locks);
#if UNITY_5_3_OR_NEWER
        hub.GetOrCreate<PNPrewarmDefinition>().Register(new PNPrewarmDefinition(PNStarreaperSurge.Prewarm, PNStarreaperSurge.Warm));
        moon.WithView(PNStarreaperMoonCutView.Create); eclipse.WithView(PNStarreaperEclipseView.Create); rush.WithView(PNStarreaperRushView.Create);
#endif
        foreach (var action in new[] { moon, eclipse, rush }) hub.Actions().Register(action);
        var skills = hub.GetOrCreate<EveSkillDefinition>();
        skills.Register(PNStarreaperCombatContent.Blessed(PNStarreaperCombatContent.Skill(MoonCut, "base:skill", false, 12, MoonCutAction, JObject.Parse(@"{
          'range':5.0,'stand':4.0,'dissolve':0.3,'windup':0.6,'interval':0.45,'recovery':0.8,'sides':[-0.5,0.5],
          'wide':{'projectileId':'project_n:starreaper_crescent','input':{},'count':1,'spread':0,'damage':" + Damage + @"},
          'last':{'projectileId':'project_n:starreaper_crescent_upright','input':{'upright':true},'count':1,'spread':0,'damage':" + Damage + @"},
          'tags':['base:magic']}"))));
        skills.Register(Free(PNStarreaperCombatContent.Skill(Eclipse, "base:skill", false, 12, EclipseAction, JObject.Parse(@"{
          'range':5.0,'warning':1.5,'aside':1.2,'recovery':0.9,
          'hover':{'dissolve':0.3,'height':1.6,'hang':0.15,'fall':0.25,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreAllActors'},
          'blast':{'tail':1.45,'radius':3.4,'height':0.6,'value':{'amount':300,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']},
          'tags':['base:magic']}"))));
        skills.Register(Free(PNStarreaperCombatContent.Skill(Rush, "base:skill", false, 12, RushAction, JObject.Parse(@"{
          'range':5.0,'windup':0.8,'swing':0.2,'recovery':0.9,'radius':1.8,'height':0.6,'value':{'amount':250,'statId':'base:attack_power'},'canCrit':true,
          'motion':{'kind':'CurveXZ','distance':5.5,'lateralOffset':0,'duration':0.2,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreAllActors',
            'maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64},
          'trail':{'delay':0.5,'tail':0.5,'radius':0.3,'height':0.6,'value':{'amount':120,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']},
          'tags':['base:magic']}"))));
    }
    // A form without a cooldown of its own: the behavior pays the first form's.
    private static EveSkillDefinition Free(EveSkillDefinition skill)
    { var data = (JObject)((JObject)PNStarreaperCombatContent.Blessed(skill).Data).DeepClone(); data["skill"] = new JObject(); return new EveSkillDefinition(skill.Id, data); }
    // A blade that flies `distance` metres along the floor, through people and, like the Starreaper's arrows, through walls. `wide` is across its way.
    private static JObject Blade(double speed, double distance, double wide, double high, double deep) => new JObject
    {
        ["speed"] = speed, ["acceleration"] = 0, ["speedMin"] = 0, ["speedMax"] = speed, ["life"] = new JObject { ["mode"] = "Distance", ["value"] = distance },
        ["volume"] = new JObject { ["size"] = new JArray(wide, high, deep) }, ["environmentMask"] = new JArray(), ["hitLimit"] = 100000
    };

    // ---- validation ----
    // For the picture: `upright`: the last cut, brought down from above; `aside`: how many metres beside the line to the target this blade flies, so it knows where the hands that cut it are.
    public static void ValidateCrescentInput(JToken input)
    {
        if (input == null || input.Type == JTokenType.Null) return;
        var o = PNBuffContentBatch.Object(input); PNBuffContentBatch.Fields(o, "upright", "aside"); if (o["upright"] != null) PNBuffContentBatch.Bool(o, "upright");
        if (o["aside"] != null) { double aside = PNBuffContentBatch.Number(o, "aside"); if (double.IsNaN(aside) || Math.Abs(aside) > 10) throw new FormatException("A cut is at most 10 m aside."); }
    }
    // The common blast fields and `lit`: the way (degrees, clockwise from above) in which the edge lies nearest to the one it was laid over.
    public static void ValidateEclipseBlast(JToken token, EveRegistryHub hub = null)
    {
        var o = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(o, PNBlastSchema.Common.Concat(new[] { "lit" }).ToArray()); PNBlastSchema.ValidateCommon(o, hub);
        double lit = PNBuffContentBatch.Number(o, "lit"); if (double.IsNaN(lit) || double.IsInfinity(lit)) throw new FormatException("lit must be finite.");
    }
    private static void Positive(JObject p, string key, double maximum) => PNStarreaperCombatContent.Positive(p, key, maximum);
    public static void ValidateMoonCut(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "stand", "dissolve", "windup", "interval", "recovery", "sides", "wide", "last", "tags");
        Positive(p, "range", 30); Positive(p, "stand", 30); CutTimes(p);
        foreach (var key in new[] { "wide", "last" }) { PNCreateProjectileOperation.Validate(p[key], hub); if (PNBuffContentBatch.Integer(PNBuffContentBatch.Object(p[key]), "count") != 1) throw new FormatException("A cut sends one blade."); }
    }
    public static float[] CutSides(JObject perform)
    {
        if (!(perform["sides"] is JArray list) || list.Count < 1 || list.Count > MaxSides || list.Any(x => x.Type != JTokenType.Float && x.Type != JTokenType.Integer)) throw new FormatException("sides must be a list of 1.." + MaxSides + " numbers.");
        var sides = list.Select(x => x.Value<float>()).ToArray(); if (sides.Any(x => float.IsNaN(x) || Math.Abs(x) > 10)) throw new FormatException("A cut is at most 10 m aside."); return sides;
    }
    public static PNStarreaperCutTimes CutTimes(JObject p)
    {
        foreach (var key in new[] { "dissolve", "windup", "interval", "recovery" }) Positive(p, key, 10);
        return new PNStarreaperCutTimes(p["dissolve"].Value<float>(), p["windup"].Value<float>(), p["interval"].Value<float>(), CutSides(p).Length + 1, p["recovery"].Value<float>());
    }
    public static void ValidateEclipse(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "warning", "aside", "recovery", "hover", "blast", "tags");
        Positive(p, "range", 30); Positive(p, "warning", 30); Positive(p, "aside", 30); Positive(p, "recovery", 10);
        var hover = PNBuffContentBatch.Object(p["hover"]); PNBuffContentBatch.Fields(hover, "dissolve", "height", "hang", "fall", "permissionId", "actorCollision"); Positive(hover, "dissolve", 10); Positive(hover, "height", 5); Positive(hover, "hang", 10); Positive(hover, "fall", 10);
        if (hover["dissolve"].Value<double>() >= p["warning"].Value<double>()) throw new FormatException("It hangs in the air before it cuts.");
        if (hover["permissionId"]?.Type != JTokenType.String) throw new FormatException("Motion permission required."); hub?.ControlPermissions().Get(EveId.Parse(hover["permissionId"].Value<string>()));
#if UNITY_5_3_OR_NEWER
        if (hover["actorCollision"]?.Type != JTokenType.String || !Enum.TryParse(hover["actorCollision"].Value<string>(), false, out PNMotionActorCollision collision) || collision.ToString() != hover["actorCollision"].Value<string>()) throw new FormatException("Explicit actor collision policy required.");
#endif
        ValidateEclipseBlast(EclipseInput(p, 0), hub); PNStarreaperCombatContent.ValidateDamage((JObject)p["blast"], hub);
        if (p["aside"].Value<double>() >= p["blast"]["radius"].Value<double>()) throw new FormatException("The eclipse lies over the one it is meant for: aside is smaller than its radius.");
    }
    public static JObject EclipseInput(JObject perform, double lit)
    { var input = (JObject)PNBuffContentBatch.Object(perform["blast"]).DeepClone(); input["delay"] = perform["warning"].DeepClone(); input["lit"] = Math.Round(lit, 3); return input; }
    public static void ValidateRush(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "windup", "swing", "recovery", "radius", "height", "value", "canCrit", "motion", "trail", "tags");
        Positive(p, "range", 30); Positive(p, "windup", 10); Positive(p, "swing", 5); Positive(p, "recovery", 10); Positive(p, "radius", 20); Positive(p, "height", 20); PNStarreaperCombatContent.ValidateDamage(p, hub);
        var motion = PNBuffContentBatch.Object(p["motion"]); foreach (string contact in new[] { "hitRadius", "activeStart", "activeEnd", "repeatInterval", "canCrit", "value" }) if (motion[contact] != null) throw new FormatException("The way of a rush hurts nobody: " + contact);
#if UNITY_5_3_OR_NEWER
        var settings = PNAgentTrajectorySettings.Parse(motion, hub, false);
        if (settings.Kind != PNTrajectoryKind.CurveXZ || settings.LateralOffset != 0) throw new FormatException("The rush is a straight CurveXZ.");
#else
        if (motion["kind"]?.Value<string>() != "CurveXZ") throw new FormatException("The rush is a straight CurveXZ.");
#endif
        PNBlastSchema.ValidateStrip(TrailInput((JObject)p["trail"], 1, 0), hub); PNStarreaperCombatContent.ValidateDamage((JObject)p["trail"], hub);
    }
    public static JObject TrailInput(JObject registered, double length, double rotation)
    { var input = (JObject)(registered ?? throw new FormatException("trail required.")).DeepClone(); input["length"] = Math.Round(length, 3); input["rotation"] = Math.Round(rotation, 3); return input; }
}
