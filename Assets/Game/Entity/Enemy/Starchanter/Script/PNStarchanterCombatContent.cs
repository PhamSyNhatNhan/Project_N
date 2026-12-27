using System;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// The Starchanter's registered combat data (Docs/StarchanterSkillsPlan.md): two support skills, each with its own cooldown Ability (<skill id>_ready) and one registered Action.
//   starchanter_heal  (16 s) : teleports to the hurt ally with the lowest health, stands still, takes a block_hits guard and heals a zone for `duration` seconds (`tickPercent` of each
//                              recipient's maximum health every `interval`, `finalPercent` at the end). Losing the guard cancels the cast and skips the final heal.
//   starchanter_strike (5 s)  : one swing of the fork over a sector in front of it (1000% attack power, physical) after a windup, used only when the Starchanter has no ally left in sight.
//   starchanter_boost (10 s) : the behavior walks to the nearest ally first; the Action then gives speed_boost to the allies (and itself) within `radius`.
// While it is Sidus (Docs/StarSidusSkillsPlan.md 4.3) it fights close up and casts these, all of which need Sidus to begin (`requires`). They pay the ordinary skill's cooldown, except the throw:
//   starchanter_boost_sidus   : the boost, and `starchanter_rush` on itself (`selfBuffId`).
//   starchanter_heal_sidus    : a short channel with one heal at its end, only for someone below `hurtBelow` of its health, and `starchanter_rush` on itself when it is done.
//   starchanter_combo         : three blows of the strike's Action: two swings with a step toward the target, then a jump and a blow from above over a circle.
//   starchanter_leap          : that last blow alone, cast after the heal.
//   starchanter_throw (2.1 s) : throws the whole fork to where the target stands (500%); it stays in the floor for `fuse` seconds and rings (a Blast, 150%). Its cooldown is how long the hand is empty: from the start
//                               of the cast to the fork being back at the longest throw. Without the fork there is no blow (the behavior asks for this cooldown first).
// Numbers are the plan's starting values, tuned here and nowhere else; the user rebalances later.
public static class PNStarchanterCombatContent
{
    public static readonly EveId Heal = EveId.Parse("project_n:starchanter_heal"), Boost = EveId.Parse("project_n:starchanter_boost"), Strike = EveId.Parse("project_n:starchanter_strike"),
        HealAction = EveId.Parse("project_n:starchanter_heal_action"), BoostAction = EveId.Parse("project_n:starchanter_boost_action"),
        StrikesAction = EveId.Parse("project_n:starchanter_strikes_action"), ThrowAction = EveId.Parse("project_n:starchanter_throw_action"),
        HealSidus = EveId.Parse("project_n:starchanter_heal_sidus"), BoostSidus = EveId.Parse("project_n:starchanter_boost_sidus"), Combo = EveId.Parse("project_n:starchanter_combo"),
        Leap = EveId.Parse("project_n:starchanter_leap"), Throw = EveId.Parse("project_n:starchanter_throw"),
        Fork = EveId.Parse("project_n:starchanter_fork"), ForkBlast = EveId.Parse("project_n:starchanter_fork_blast"), Rush = EveId.Parse("project_n:starchanter_rush");
    public static void Register(EveRegistryHub hub)
    {
        // Its own haste: +100% move speed for 5 s, one instance, applied again it only starts over.
        hub.Buffs().Register(new PNBuffDefinition(Rush, EveId.Parse("project_n:buff_stat_template"), data => new PNBuffStatBehavior(data),
            JObject.Parse("{'duration':5,'clock':'Entity','statId':'base:move_speed','value':1.0,'group':1,'maximumStacks':1}"), new[] { EveId.Parse("project_n:buff") },
            iconPath: "PNBuffIcons/PNStarchanterRush", glow: "#f0b45a", validate: (data, content) => PNBuffBuiltinSettings.Validate("buff_stat_template", data, content),
            validateReferences: (data, context) => PNBuffPayloadReferences.Template("buff_stat_template", data, context)).WithCountdown(PNBuffCountdown.BottomRight));
        // The thrown fork: it goes through whoever it hits (each once) and stops at the distance the throw gives it, or at a wall. The blast is what rings where it stands.
        hub.Instances().Register(new PNProjectileDefinition(Fork, typeof(PNStarchanterForkProjectile),
            JObject.Parse(@"{'speed':7,'acceleration':0,'speedMin':0,'speedMax':7,'life':{'mode':'Distance','value':8},'volume':{'size':[0.4,0.5,0.4]},'environmentMask':['Wall'],'hitLimit':100}"),
            PNDirectionalSettings.ValidateDefinition, PNDirectionalSettings.ValidateInput));
        hub.Instances().Register(new PNBlastDefinition(ForkBlast, typeof(PNStarchanterForkBlast), new JObject(), (token, registry) => PNBuffContentBatch.Fields(PNBuffContentBatch.Object(token)),
            input => PNStarchanterForkBlast.Validate(input)));
        var healAction = new PNSkillActionDefinition(HealAction, typeof(PNStarchanterHealAction), (a, h) => ValidateHeal(a, h), PNSkillContextRequirements.Direction | PNSkillContextRequirements.Position,
            (data, references) =>
            {
                references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock");
                references.Require<PNBuffDefinition>(data["guard"]["buffId"], "guardBuff");
            });
        var boostAction = new PNSkillActionDefinition(BoostAction, typeof(PNStarchanterBoostAction), (a, h) => ValidateBoost(a, h), PNSkillContextRequirements.Direction,
            (data, references) =>
            {
                references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock");
                references.Require<PNBuffDefinition>(data["buffId"], "boostBuff");
            });
        var strikesAction = new PNSkillActionDefinition(StrikesAction, typeof(PNStarchanterStrikesAction), (a, h) => ValidateStrikes(a, h), PNSkillContextRequirements.Direction,
            (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock"));
        var throwAction = new PNSkillActionDefinition(ThrowAction, typeof(PNStarchanterThrowAction), (a, h) => ValidateThrow(a, h), PNSkillContextRequirements.Direction,
            (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock"));
#if UNITY_5_3_OR_NEWER
        // PV6: the picture of each run is a view placed by the run's age on every machine; the Actions draw nothing.
        // The six All In 1 materials of the blows (Resources/PNVfx/StarchanterTone) go into the shader warm-up.
        hub.GetOrCreate<PNPrewarmDefinition>().Register(new PNPrewarmDefinition(PNStarchanterTone.Prewarm, PNStarchanterTone.Warm));
        healAction.WithView(PNStarchanterHealView.Create);
        boostAction.WithView(PNStarchanterBoostView.Create);
        strikesAction.WithView(PNStarchanterStrikesView.Create, PNContentIds.MeleeScale);
        throwAction.WithView(PNStarchanterThrowView.Create);
#endif
        hub.Actions().Register(healAction);
        hub.Actions().Register(boostAction);
        hub.Actions().Register(strikesAction);
        hub.Actions().Register(throwAction);
        var skills = hub.GetOrCreate<EveSkillDefinition>();
        skills.Register(Skill(Heal, 16, HealAction, JObject.Parse(@"{
          'teleportOut':0.6,'teleportIn':0.7,'duration':5,'interval':1.5,'tickPercent':0.05,'finalPercent':0.10,'radius':2,'landingDistance':0.8,'recovery':0.4,
          'guard':{'buffId':'project_n:block_hits','duration':5.5,'hits':2}}")));
        // The strike (only when it has no ally left): one swing, 1000% attack power, physical, classified as an attack (so attack speed applies). Once it has begun it is swung to the end.
        skills.Register(Skill(Strike, 5, StrikesAction, JObject.Parse(@"{
          'range':1.2,'recovery':0.4,'tags':['base:physical'],
          'blows':[{'after':0.5,'lockBefore':0.2,'radius':1.2,'angle':100,'height':0.6,'forward':0,'value':{'amount':1000,'statId':'base:attack_power'},'canCrit':false,'tags':['base:physical']}]}"), "base:attack", true));
        skills.Register(Skill(Boost, 10, BoostAction, JObject.Parse(@"{
          'windup':0.3,'recovery':0.3,'radius':2,'timeout':4,'seek':8,'buffId':'project_n:speed_boost'}")));
        // ---- Sidus ----
        var boost = Perform(skills, Boost); boost["timeout"] = 2; boost["selfBuffId"] = Rush.ToString();
        skills.Register(SidusForm(BoostSidus, "base:skill", false, BoostAction, boost));
        skills.Register(SidusForm(HealSidus, "base:skill", false, HealAction, JObject.Parse(@"{
          'teleportOut':0.6,'teleportIn':0.7,'duration':0.9,'finalPercent':0.20,'radius':2,'landingDistance':0.8,'recovery':0.2,'hurtBelow':0.5,'selfBuffId':'project_n:starchanter_rush',
          'guard':{'buffId':'project_n:block_hits','duration':1.1,'hits':2}}")));
        var last = JObject.Parse(@"{'after':0.9,'lockBefore':0.9,'radius':1.0,'angle':360,'height':0.6,'forward':0.35,'value':{'amount':1200,'statId':'base:attack_power'},'canCrit':false,'tags':['base:physical'],
          'step':{'stop':0.35,'motion':{'kind':'Hop','distance':2.5,'height':1.0,'duration':0.5,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreEnemyBodies','maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64}}}");
        var combo = JObject.Parse(@"{'range':1.9,'recovery':1.0,'tags':['base:physical'],'blows':[]}");
        foreach (double after in new[] { .5, .45 })
        {
            var blow = JObject.Parse(@"{'lockBefore':0.2,'radius':1.1,'angle':100,'height':0.6,'forward':0,'value':{'amount':250,'statId':'base:attack_power'},'canCrit':false,'tags':['base:physical'],'iframeDuration':0.2,
              'step':{'stop':0.6,'motion':{'kind':'CurveXZ','distance':1.0,'lateralOffset':0,'duration':0.2,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreEnemyBodies','maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64}}}");
            blow["after"] = after; ((JArray)combo["blows"]).Add(blow);
        }
        ((JArray)combo["blows"]).Add(last.DeepClone());
        skills.Register(SidusForm(Combo, "base:attack", true, StrikesAction, combo));
        skills.Register(SidusForm(Leap, "base:attack", true, StrikesAction, new JObject { ["range"] = 2.8, ["recovery"] = 1.0, ["tags"] = new JArray("base:physical"), ["blows"] = new JArray(last) }));
        var thrown = (JObject)((JObject)Skill(Throw, 2.1, ThrowAction, JObject.Parse(@"{
          'range':6,'windup':0.5,'lockBefore':0.1,'reach':0.35,'height':0.25,'recovery':0.2,'fuse':0.5,'tags':['base:physical'],
          'shot':{'projectileId':'project_n:starchanter_fork','input':{},'count':1,'spread':0,'damage':{'value':{'amount':500,'statId':'base:attack_power'},'canCrit':false,'tags':['base:physical']}},
          'blast':{'tail':0.9,'radius':1.5,'height':0.6,'value':{'amount':150,'statId':'base:attack_power'},'canCrit':false,'tags':['base:physical']}}")).Data).DeepClone();
        thrown["requires"] = new JArray(PNSkillMetadata.RequiresSidus); skills.Register(new EveSkillDefinition(Throw, thrown));
    }
    private static JObject Perform(EveRegistry<EveSkillDefinition> skills, EveId id) => (JObject)((JObject)skills.Get(id).Data)["action"]["perform"].DeepClone();
    // A skill of the blessed Starchanter that pays the ordinary skill's cooldown (the behavior does), so an ending blessing never leaves both ready.
    private static EveSkillDefinition SidusForm(EveId id, string category, bool attackSpeed, EveId action, JObject perform) => new EveSkillDefinition(id, new JObject
    {
        ["categoryIds"] = new JArray(category), ["affectedByAttackSpeed"] = attackSpeed, ["requires"] = new JArray(PNSkillMetadata.RequiresSidus), ["skill"] = new JObject(),
        ["action"] = new JObject { ["id"] = action.ToString(), ["start"] = new JObject(), ["perform"] = perform, ["exit"] = new JObject(), ["cancel"] = new JObject() }
    });
    private static EveSkillDefinition Skill(EveId id, double cooldown, EveId action, JObject perform, string category = "base:skill", bool attackSpeed = false)
    {
        var ability = JObject.Parse(@"{'kind':'Cooldown','showInUI':false,'iconPath':'','displayOrder':0,'maximum':1,'initialAmount':1,'recovery':'PerStack','autoRecover':true,'clock':'Entity'}");
        ability["id"] = id + "_ready"; ability["cooldown"] = cooldown;
        return new EveSkillDefinition(id, new JObject
        {
            ["categoryIds"] = new JArray(category), ["affectedByAttackSpeed"] = attackSpeed, ["skill"] = new JObject { ["abilities"] = new JArray(ability) },
            ["action"] = new JObject { ["id"] = action.ToString(), ["start"] = new JObject(), ["perform"] = perform, ["exit"] = new JObject(), ["cancel"] = new JObject() }
        });
    }
    private static void Positive(JObject p, string key, double maximum)
    { double n = PNBuffContentBatch.Number(p, key); if (double.IsNaN(n) || double.IsInfinity(n) || n <= 0 || n > maximum) throw new FormatException("Invalid Starchanter number: " + key); }
    private static void BuffId(JObject p, string key, EveRegistryHub hub)
    {
        if (p[key]?.Type != JTokenType.String) throw new FormatException("Starchanter " + key + " must be a Buff id.");
        var id = EveId.Parse(p[key].Value<string>()); if (!id.IsValid) throw new FormatException("Starchanter " + key + " is not a valid id.");
    }
    public static void ValidateHeal(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform);
        PNBuffContentBatch.Fields(p, "teleportOut", "teleportIn", "duration", "interval", "tickPercent", "finalPercent", "radius", "landingDistance", "recovery", "guard", "hurtBelow", "selfBuffId");
        Positive(p, "teleportOut", 10); Positive(p, "teleportIn", 10); Positive(p, "duration", 60); Positive(p, "finalPercent", 1);
        Positive(p, "radius", 20); Positive(p, "landingDistance", 10); Positive(p, "recovery", 10);
        // The heals before the last one come together (`interval` and `tickPercent`), or there are none.
        if ((p["interval"] == null) != (p["tickPercent"] == null)) throw new FormatException("The heal's interval and tickPercent come together.");
        if (p["interval"] != null)
        {
            Positive(p, "interval", 60); Positive(p, "tickPercent", 1);
            if (PNBuffContentBatch.Number(p, "interval") >= PNBuffContentBatch.Number(p, "duration")) throw new FormatException("The heal interval must be shorter than the duration.");
        }
        if (p["hurtBelow"] != null) Positive(p, "hurtBelow", 1);
        if (p["selfBuffId"] != null) BuffId(p, "selfBuffId", hub);
        var guard = PNBuffContentBatch.Object(p["guard"]); PNBuffContentBatch.Fields(guard, "buffId", "duration", "hits");
        BuffId(guard, "buffId", hub); Positive(guard, "duration", 600);
        int hits = PNBuffContentBatch.Integer(guard, "hits"); if (hits < 1 || hits > 1000) throw new FormatException("Invalid Starchanter guard hits.");
        if (PNBuffContentBatch.Number(guard, "duration") < PNBuffContentBatch.Number(p, "duration")) throw new FormatException("The guard must last at least as long as the heal zone.");
    }
    public static void ValidateBoost(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform);
        PNBuffContentBatch.Fields(p, "windup", "recovery", "radius", "timeout", "seek", "buffId", "selfBuffId");
        if (p["selfBuffId"] != null) BuffId(p, "selfBuffId", hub);
        Positive(p, "windup", 10); Positive(p, "recovery", 10); Positive(p, "radius", 20); Positive(p, "timeout", 60); Positive(p, "seek", 100);
        BuffId(p, "buffId", hub);
    }
    private static void ValidateDamage(JObject p, EveRegistryHub hub)
    {
        if (p["canCrit"]?.Type != JTokenType.Boolean) throw new FormatException("canCrit required.");
        var values = PNSkillValues.Parse(p["value"]); values.ValidateStats(hub); values.ValidateNonnegativeAmounts();
        var tags = PNSkillEffect.Ids(p["tags"]).ToArray(); if (tags.Length == 0) throw new FormatException("Starchanter damage needs tags.");
        new PNStatSet(hub).ResolveDamageType(tags);
    }
    private static void NotNegative(JObject p, string key, double maximum) { double n = PNBuffContentBatch.Number(p, key); if (!(n >= 0 && n <= maximum)) throw new FormatException("Invalid Starchanter number: " + key); }
    public const int MaxBlows = 3;                                 // the first blow presents one fact, the others two, each may open one melee door: eight, the most a run may present
    // The blows, one after the other: each falls `after` seconds after the one before (the first: after the start). `lockBefore` seconds before it its place and direction are chosen and stay. `angle` 360 is a circle of
    // `radius` around the point `forward` metres in front of the body, less is a sector of that radius from there. `step` (optional) moves the body toward the target, `stop` metres short of it, in the last
    // `motion.duration` seconds before the blow.
    public static void ValidateStrikes(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "recovery", "tags", "blows"); Positive(p, "range", 30); Positive(p, "recovery", 10);
        new PNStatSet(hub).ResolveDamageType(data.PerformTags);
        if (!(p["blows"] is JArray list) || list.Count < 1 || list.Count > MaxBlows) throw new FormatException("blows must be a list of 1.." + MaxBlows + ".");
        foreach (var entry in list)
        {
            var blow = PNBuffContentBatch.Object(entry); PNBuffContentBatch.Fields(blow, "after", "lockBefore", "radius", "angle", "height", "forward", "value", "canCrit", "tags", "iframeDuration", "step");
            Positive(blow, "after", 10); Positive(blow, "lockBefore", 10); Positive(blow, "radius", 20); Positive(blow, "angle", 360); Positive(blow, "height", 20); NotNegative(blow, "forward", 10); ValidateDamage(blow, hub);
            if (PNBuffContentBatch.Number(blow, "lockBefore") > PNBuffContentBatch.Number(blow, "after")) throw new FormatException("A blow locks its place after the blow before.");
#if UNITY_5_3_OR_NEWER
            PNDamage.ParseIFrameDuration(blow);
#endif
            if (blow["step"] == null) continue;
            var step = PNBuffContentBatch.Object(blow["step"]); PNBuffContentBatch.Fields(step, "stop", "motion"); NotNegative(step, "stop", 20); var motion = PNBuffContentBatch.Object(step["motion"]);
            if (PNBuffContentBatch.Number(motion, "duration") > PNBuffContentBatch.Number(blow, "lockBefore")) throw new FormatException("The place of a step is locked before it begins.");
#if UNITY_5_3_OR_NEWER
            if (PNAgentTrajectorySettings.Parse(motion, hub, false).Kind == PNTrajectoryKind.OrbitSegment) throw new FormatException("A step goes straight or jumps.");
#endif
        }
    }
    public static void ValidateThrow(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "windup", "lockBefore", "reach", "height", "recovery", "fuse", "shot", "blast", "tags");
        foreach (var key in new[] { "windup", "lockBefore", "recovery", "fuse" }) Positive(p, key, 10); Positive(p, "range", 30); Positive(p, "reach", 5); Positive(p, "height", 5);
        if (PNBuffContentBatch.Number(p, "lockBefore") > PNBuffContentBatch.Number(p, "windup")) throw new FormatException("The throw locks its place within the windup.");
        PNCreateProjectileOperation.Validate(p["shot"], hub); if (PNBuffContentBatch.Integer(PNBuffContentBatch.Object(p["shot"]), "count") != 1) throw new FormatException("There is one fork to throw.");
        PNStarchanterForkBlast.Validate(BlastInput((JObject)p["blast"], 1 + PNBuffContentBatch.Number(p, "fuse"), PNBuffContentBatch.Number(p, "fuse"), 0), hub);
        new PNStatSet(hub).ResolveDamageType(data.PerformTags);
    }
    // The input of the blast where the fork stands: the registered part, how long until it rings (the flight and the fuse), the fuse itself, from which on the fork is seen in the floor, and the way it came (degrees).
    public static JObject BlastInput(JObject registered, double delay, double fuse, double heading)
    { var input = (JObject)(registered ?? throw new FormatException("blast required.")).DeepClone(); input["delay"] = delay; input["fuse"] = fuse; input["heading"] = heading; return input; }
}
