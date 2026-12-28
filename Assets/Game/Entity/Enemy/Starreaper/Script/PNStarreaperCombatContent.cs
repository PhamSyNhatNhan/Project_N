using System;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// The Starreaper's registered combat data (Docs/StarreaperSkillsPlan.md): three skills, each with its own cooldown Ability (<skill id>_ready) and Action, the arrow projectile and the two areas
// (the Tàn Ảnh shadow and the Mưa Tinh rain). Every number lives in these payloads and nowhere else; the Actions and areas read them.
//   starreaper_pierce      (8 s)  : Xuyên Tinh  - aims `windup` seconds, then shoots one arrow at the target (re-aimed at the shot); category attack, 250%.
//   starreaper_afterimage  (20 s) : Tàn Ảnh     - retreats `motion.distance` with a shadow left at the old spot, shoots the pierce arrow, the shadow shoots two arrows `delay` seconds later (120% each).
//   starreaper_rain        (12 s) : Mưa Tinh     - gathers `windup` seconds, shoots one arrow into the sky; the rain area warns the landing spots at once and lands 5-7 arrows (150% each, category skill).
// While it is Sidus (Docs/StarSidusSkillsPlan.md 4.5) it uses these instead of the first two; they need Sidus to begin (`requires`):
//   starreaper_reap        (10 s) : dissolves, stands behind its target and sweeps half a circle with its scythe, three times (200% each); whoever stands close to it (`inner`) is safe.
//   starreaper_grand_reap  (6 s)  : the same Action once, wider and harder (350%). The behavior rolls between the two and needs both to be ready.
//   starreaper_ring        (12 s) : steps back while three shadows appear around the target; they shoot one after the other (120% each), the Starreaper last (250%).
//   the scythe skill      (12 s) : instead of the rain, one of three forms, rolled each time (PNStarreaperScytheContent).
// What a shadow does is its registered skill (`starreaper_echo_shot`, `starreaper_ring_shot`, both on the shadow Action); the character's `shadow` block names the skill and the appearance it is drawn with.
public static class PNStarreaperCombatContent
{
    public static readonly EveId Pierce = EveId.Parse("project_n:starreaper_pierce"), Afterimage = EveId.Parse("project_n:starreaper_afterimage"), Rain = EveId.Parse("project_n:starreaper_rain"),
        PierceAction = EveId.Parse("project_n:starreaper_pierce_action"), AfterimageAction = EveId.Parse("project_n:starreaper_afterimage_action"), RainAction = EveId.Parse("project_n:starreaper_rain_action"),
        Arrow = EveId.Parse("project_n:starreaper_arrow"), EchoArrow = EveId.Parse("project_n:starreaper_echo_arrow"), EchoShot = EveId.Parse("project_n:starreaper_echo_shot"), Shadow = EveId.Parse("project_n:starreaper_shadow"),
        Reap = EveId.Parse("project_n:starreaper_reap"), GrandReap = EveId.Parse("project_n:starreaper_grand_reap"), ReapAction = EveId.Parse("project_n:starreaper_reap_action"), Ring = EveId.Parse("project_n:starreaper_ring"), RingAction = EveId.Parse("project_n:starreaper_ring_action"),
        RingShot = EveId.Parse("project_n:starreaper_ring_shot"), RingShadow = EveId.Parse("project_n:starreaper_ring_shadow"), ShadowAction = EveId.Parse("project_n:starreaper_shadow_action"),
        RainBlast = EveId.Parse("project_n:starreaper_rain_blast"), RainOperation = EveId.Parse("project_n:starreaper_rain_blasts");

    private const string ArrowShot = @"{'projectileId':'project_n:starreaper_arrow','input':{},'count':1,'spread':0,'aimRadius':12,
          'damage':{'value':{'amount':250,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}}";

    // Mob-private presentation input; physical directional settings are unchanged.
    public static void ValidateArrowInput(JToken input)
    {
        if(input==null||input.Type==JTokenType.Null)return;
        var obj=PNBuffContentBatch.Object(input);PNBuffContentBatch.Fields(obj,"echoVisual","art");
        if(obj["echoVisual"]!=null)PNBuffContentBatch.Bool(obj,"echoVisual");
        if(obj["art"]!=null){double art=PNBuffContentBatch.Number(obj,"art");if(!(art>=.5&&art<=2))throw new FormatException("art (the size of the arrow's picture) is .5 to 2.");}
    }

    public static void Register(EveRegistryHub hub)
    {
        var instances = hub.Instances();
        instances.Register(new PNProjectileDefinition(Arrow, typeof(PNStarreaperProjectile),
            JObject.Parse(@"{'speed':4,'acceleration':0,'speedMin':0,'speedMax':4,'life':{'mode':'Time','value':5},'volume':{'size':[0.5,0.3,0.5]},'environmentMask':[],'hitLimit':100000}"),
            PNDirectionalSettings.ValidateDefinition, ValidateArrowInput));
        var echoArrowData=(JObject)instances.GetKind<PNProjectileDefinition>(Arrow).Payload.DeepClone();
        echoArrowData["speed"]=2;echoArrowData["speedMax"]=2;
        instances.Register(new PNProjectileDefinition(EchoArrow,typeof(PNStarreaperProjectile),echoArrowData,PNDirectionalSettings.ValidateDefinition,ValidateArrowInput));
        instances.Register(new PNBlastDefinition(RainBlast, typeof(PNStarreaperRainBlast), new JObject(), (token, registry) => PNBuffContentBatch.Fields(PNBuffContentBatch.Object(token)), ValidateRainBlastInput));
        hub.Operations().Register(new PNSkillOperationDefinition(RainOperation, typeof(PNStarreaperRainOperation), (token, registry) => { ValidateRainInput(token); ValidateDamage(PNBuffContentBatch.Object(token), registry); }, PNSkillContextRequirements.Position));
        var pierceAction = new PNSkillActionDefinition(PierceAction, typeof(PNStarreaperPierceAction), (a, h) => ValidatePierce(a, h), PNSkillContextRequirements.Direction | PNSkillContextRequirements.Position);
        var afterimageAction = new PNSkillActionDefinition(AfterimageAction, typeof(PNStarreaperAfterimageAction), (a, h) => ValidateAfterimage(a, h),
            PNSkillContextRequirements.Direction | PNSkillContextRequirements.Position,
            (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock"));
        var rainAction = new PNSkillActionDefinition(RainAction, typeof(PNStarreaperRainAction), (a, h) => ValidateRain(a, h), PNSkillContextRequirements.Direction | PNSkillContextRequirements.Position);
        var reapAction = new PNSkillActionDefinition(ReapAction, typeof(PNStarreaperReapAction), (a, h) => ValidateReap(a, h), PNSkillContextRequirements.Direction,
            (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock"));
        var ringAction = new PNSkillActionDefinition(RingAction, typeof(PNStarreaperRingAction), (a, h) => ValidateRing(a, h), PNSkillContextRequirements.Direction,
            (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock"));
        var shadowAction = new PNSkillActionDefinition(ShadowAction, typeof(PNStarreaperShadowAction), (a, h) => ValidateShadowShots(a, h), PNSkillContextRequirements.Direction);
#if UNITY_5_3_OR_NEWER
        // PV6: the picture of each run is a view placed by the run's age on every machine; the Actions draw nothing.
        pierceAction.WithView(PNStarreaperDrawView.CreatePierce);
        afterimageAction.WithView(PNStarreaperAfterimageView.Create);
        rainAction.WithView(PNStarreaperDrawView.CreateRain);
        reapAction.WithView(PNStarreaperReapView.Create, PNContentIds.MeleeScale);
        ringAction.WithView(PNStarreaperRingView.Create);
        shadowAction.WithView(PNStarreaperShadowView.Create);
#endif
        hub.Actions().Register(pierceAction);
        hub.Actions().Register(afterimageAction);
        hub.Actions().Register(rainAction);
        hub.Actions().Register(reapAction);
        hub.Actions().Register(ringAction);
        hub.Actions().Register(shadowAction);
        var skills = hub.GetOrCreate<EveSkillDefinition>();
        skills.Register(Skill(Pierce, "base:attack", true, 8, PierceAction, JObject.Parse(@"{
          'windup':1.5,'recovery':0.4,'range':3.0,'shot':" + ArrowShot + @",'tags':['base:magic']}")));
        skills.Register(Skill(Afterimage, "base:attack", false, 20, AfterimageAction, JObject.Parse(@"{
          'range':1.5,'recovery':0.4,
          'motion':{'kind':'CurveXZ','distance':1.5,'lateralOffset':0,'duration':0.16,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreEnemyBodies','maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64},
          'shot':" + ArrowShot + @",
          'summon':{'character':'project_n:starreaper_shadow','group':'starreaper_shadow','limit':1,'whenFull':'replaceOldest'},
          'tags':['base:magic']}")));
        skills.Register(Skill(Rain, "base:skill", false, 12, RainAction, JObject.Parse(@"{
          'windup':2.0,'recovery':0.5,'range':2.5,
          'rain':{'seek':6,'flight':1.0,'interval':0.15,'tail':0.45,'minCount':5,'maxCount':7,'scatterRadius':2.0,'minSpacing':0.8,'radius':0.5,'height':0.5,
            'value':{'amount':150,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']},
          'tags':['base:magic']}")));
        // ---- Sidus ----
        skills.Register(Blessed(Skill(Reap, "base:attack", true, 10, ReapAction, JObject.Parse(@"{
          'range':4.0,'behind':1.1,'dissolve':0.3,'warnings':[0.7,0.5,0.5],'follow':0.2,'recovery':1.5,'rising':false,
          'inner':0.6,'radius':1.6,'angle':160,'height':0.6,'value':{'amount':200,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}"))));
        skills.Register(Blessed(Skill(GrandReap, "base:attack", true, 6, ReapAction, JObject.Parse(@"{
          'range':4.0,'behind':1.3,'dissolve':0.3,'warnings':[0.9],'follow':0.2,'recovery':0.8,'rising':true,
          'inner':0.6,'radius':2.4,'angle':210,'height':0.6,'value':{'amount':350,'statId':'base:attack_power'},'canCrit':true,'tags':['base:magic']}"))));
        skills.Register(Blessed(Skill(Ring, "base:attack", false, 12, RingAction, JObject.Parse(@"{
          'range':3.0,'recovery':0.4,'aim':1.0,'interval':0.35,'distance':2.0,
          'motion':{'kind':'CurveXZ','distance':1.5,'lateralOffset':0,'duration':0.16,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreEnemyBodies','maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64},
          'shot':" + ArrowShot.Replace("'input':{}", "'input':{'art':1.25}") + @",
          'summon':{'character':'project_n:starreaper_ring_shadow','group':'starreaper_ring_shadow','limit':3,'whenFull':'replaceOldest'},
          'tags':['base:magic']}"))));
        PNStarreaperScytheContent.Register(hub);
        // What a shadow does, as its own registered skill: `count` arrows, the first `delay` seconds after it appeared, `gap` apart, the second turned `sideAngle` degrees away, then it dissolves. With `ordered` the one that made it
        // says when its arrow leaves and at whom (the ring). The damage is read from the shadow's own attack power, which it inherits from the Starreaper.
        skills.Register(ShadowSkill(EchoShot, JObject.Parse(@"{
          'delay':2.0,'gap':0.15,'count':2,'sideAngle':10,'aimRadius':12,'dissolve':0.65,'ordered':false,'shot':{
            'projectileId':'project_n:starreaper_echo_arrow','input':{'echoVisual':true},'count':1,'spread':0,
            'damage':{'value':{'amount':120,'statId':'base:attack_power'},'canCrit':true,'tags':['project_n:attack','base:magic']}}}")));
        skills.Register(ShadowSkill(RingShot, JObject.Parse(@"{
          'delay':1.0,'gap':0.15,'count':1,'sideAngle':0,'aimRadius':12,'dissolve':0.65,'ordered':true,'shot':{
            'projectileId':'project_n:starreaper_arrow','input':{},'count':1,'spread':0,
            'damage':{'value':{'amount':120,'statId':'base:attack_power'},'canCrit':true,'tags':['project_n:attack','base:magic']}}}")));
    }
    private static EveSkillDefinition ShadowSkill(EveId id, JObject perform) => new EveSkillDefinition(id, new JObject
    {
        ["categoryIds"] = new JArray("base:attack"), ["affectedByAttackSpeed"] = false, ["skill"] = new JObject(),
        ["action"] = new JObject { ["id"] = ShadowAction.ToString(), ["start"] = new JObject(), ["perform"] = perform, ["exit"] = new JObject(), ["cancel"] = new JObject() }
    });
    internal static EveSkillDefinition Blessed(EveSkillDefinition skill)
    { var data = (JObject)((JObject)skill.Data).DeepClone(); data["requires"] = new JArray(PNSkillMetadata.RequiresSidus); return new EveSkillDefinition(skill.Id, data); }
    internal static EveSkillDefinition Skill(EveId id, string category, bool attackSpeed, double cooldown, EveId action, JObject perform)
    {
        var ability = JObject.Parse(@"{'kind':'Cooldown','showInUI':false,'iconPath':'','displayOrder':0,'maximum':1,'initialAmount':1,'recovery':'PerStack','autoRecover':true,'clock':'Entity'}");
        ability["id"] = id + "_ready"; ability["cooldown"] = cooldown;
        return new EveSkillDefinition(id, new JObject
        {
            ["categoryIds"] = new JArray(category), ["affectedByAttackSpeed"] = attackSpeed, ["skill"] = new JObject { ["abilities"] = new JArray(ability) },
            ["action"] = new JObject { ["id"] = action.ToString(), ["start"] = new JObject(), ["perform"] = perform, ["exit"] = new JObject(), ["cancel"] = new JObject() }
        });
    }

    // ---- validation ----
    internal static void Positive(JObject p, string key, double maximum)
    { double n = PNBuffContentBatch.Number(p, key); if (double.IsNaN(n) || double.IsInfinity(n) || n <= 0 || n > maximum) throw new FormatException("Invalid Starreaper number: " + key); }
    internal static void ValidateDamage(JObject p, EveRegistryHub hub)
    {
        if (p["canCrit"]?.Type != JTokenType.Boolean) throw new FormatException("canCrit required.");
        var values = PNSkillValues.Parse(p["value"]); values.ValidateStats(hub); values.ValidateNonnegativeAmounts();
        var tags = PNSkillEffect.Ids(p["tags"]).ToArray(); if (tags.Length == 0) throw new FormatException("Starreaper damage needs tags.");
        new PNStatSet(hub).ResolveDamageType(tags);
    }
    private static void ValidateShot(JToken shot, EveRegistryHub hub) => PNCreateProjectileOperation.Validate(shot, hub);
    public static void ValidatePierce(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "windup", "recovery", "range", "shot", "tags");
        Positive(p, "windup", 10); Positive(p, "recovery", 10); Positive(p, "range", 30); ValidateShot(p["shot"], hub);
    }
    public static void ValidateAfterimage(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "recovery", "motion", "shot", "summon", "tags");
        Positive(p, "range", 30); Positive(p, "recovery", 10); ValidateShot(p["shot"], hub);
        ValidateRetreat(p["motion"], hub);
        // The shadow is a summon (Docs/StrikeBlastPlan.md U1): the skill only says which character and how many may live; what the shadow does is the character's `shadow` block (ValidateCharacters).
        var summon = PNCreateSummonSettings.Parse(p["summon"]);
        if (summon.Character != Shadow || summon.Limit != 1 || summon.Lifetime.HasValue) throw new FormatException("The afterimage summons its shadow: character " + Shadow + ", limit 1, no lifetime (the shadow ends itself).");
    }
    private static void ValidateRetreat(JToken token, EveRegistryHub hub)
    {
        var motion = PNBuffContentBatch.Object(token);
#if UNITY_5_3_OR_NEWER
        var settings = PNAgentTrajectorySettings.Parse(motion, hub, false);
        if (settings.Kind != PNTrajectoryKind.CurveXZ || settings.LateralOffset != 0) throw new FormatException("The retreat is a straight CurveXZ.");
#else
        if (motion["kind"]?.Value<string>() != "CurveXZ") throw new FormatException("The retreat is a straight CurveXZ.");
#endif
    }
    public const int MaxSweeps = 3, MaxRing = 7;            // a sweep takes two of the eight facts a run may show (where it stands, and the door of a player who judges his own hits)
    public static void ValidateReap(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "behind", "dissolve", "warnings", "follow", "recovery", "rising", "inner", "radius", "angle", "height", "value", "canCrit", "tags"); PNBuffContentBatch.Bool(p, "rising");
        Positive(p, "range", 30); Positive(p, "behind", 10); Positive(p, "dissolve", 5); Positive(p, "follow", 5); Positive(p, "recovery", 10); Positive(p, "inner", 20); Positive(p, "radius", 20); Positive(p, "angle", 360); Positive(p, "height", 20);
        if (PNBuffContentBatch.Number(p, "inner") >= PNBuffContentBatch.Number(p, "radius")) throw new FormatException("The safe middle of a reap is smaller than its reach.");
        ReapTimes(p); ValidateDamage(p, hub);
    }
    public static PNStarreaperReapTimes ReapTimes(JObject perform)
    {
        if (!(perform["warnings"] is JArray list) || list.Count < 1 || list.Count > MaxSweeps) throw new FormatException("warnings must be a list of 1.." + MaxSweeps + " numbers.");
        var warnings = new float[list.Count];
        for (int i = 0; i < warnings.Length; i++)
        {
            if (list[i].Type != JTokenType.Float && list[i].Type != JTokenType.Integer) throw new FormatException("A warning is a number of seconds.");
            warnings[i] = list[i].Value<float>(); if (float.IsNaN(warnings[i]) || warnings[i] <= 0f || warnings[i] > 10f) throw new FormatException("A warning lasts more than 0 and at most 10 seconds.");
        }
        return new PNStarreaperReapTimes(perform["dissolve"].Value<float>(), warnings, perform["follow"].Value<float>(), perform["recovery"].Value<float>());
    }
    public static void ValidateRing(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "recovery", "aim", "interval", "distance", "motion", "shot", "summon", "tags");
        Positive(p, "range", 30); Positive(p, "recovery", 10); Positive(p, "aim", 30); Positive(p, "interval", 10); Positive(p, "distance", 20); ValidateRetreat(p["motion"], hub); ValidateShot(p["shot"], hub);
        var summon = PNCreateSummonSettings.Parse(p["summon"]);
        if (summon.Limit < 1 || summon.Limit > MaxRing || summon.Lifetime.HasValue || PNBuffContentBatch.Object(p["summon"])["offset"] != null) throw new FormatException("The ring summons its shadows: limit 1.." + MaxRing + " (how many), no lifetime (a shadow ends itself), no offset (the ring places them).");
        if (PNBuffContentBatch.Object(p["motion"])["duration"].Value<double>() > PNBuffContentBatch.Number(p, "aim")) throw new FormatException("The step back ends before the first arrow.");
    }
    public static void ValidateShadowShots(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "delay", "gap", "count", "sideAngle", "aimRadius", "dissolve", "ordered", "shot");
        Positive(p, "delay", 30); Positive(p, "gap", 10); Positive(p, "aimRadius", 100); Positive(p, "dissolve", 10); PNBuffContentBatch.Bool(p, "ordered"); int count = PNBuffContentBatch.Integer(p, "count"); if (count < 1 || count > 2) throw new FormatException("A shadow shoots one or two arrows.");
        double angle = PNBuffContentBatch.Number(p, "sideAngle"); if (double.IsNaN(angle) || angle < 0 || angle > 90) throw new FormatException("sideAngle must be 0..90 degrees.");
        ValidateShot(p["shot"], hub);
    }
    public static void ValidateRain(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "windup", "recovery", "range", "rain", "tags");
        Positive(p, "windup", 10); Positive(p, "recovery", 10); Positive(p, "range", 30);
        ValidateRainInput(p["rain"]); ValidateDamage((JObject)p["rain"], hub);
    }
    public static void ValidateRainInput(JToken token)
    {
        var o = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(o, "seek", "flight", "interval", "tail", "minCount", "maxCount", "scatterRadius", "minSpacing", "radius", "height", "value", "canCrit", "tags");
        Positive(o, "seek", 100); Positive(o, "flight", 30); Positive(o, "interval", 10); Positive(o, "scatterRadius", 50); Positive(o, "radius", 20); Positive(o, "height", 20);
        if (PNBuffContentBatch.Number(o, "tail") < 0) throw new FormatException("tail must not be negative.");
        if (PNBuffContentBatch.Number(o, "minSpacing") < 0) throw new FormatException("minSpacing must not be negative.");
        int min = PNBuffContentBatch.Integer(o, "minCount"), max = PNBuffContentBatch.Integer(o, "maxCount");
        if (min < 1 || max < min || max > 16) throw new FormatException("The rain count must be 1 <= minCount <= maxCount <= 16.");
        PNSkillValues.Parse(o["value"]).ValidateNonnegativeAmounts(); PNSkillEffect.Ids(o["tags"]).ToArray();
    }
    // One landing of the rain: the common blast fields plus the landing's number and whether it draws the arrow shot into the sky.
    public static void ValidateRainBlastInput(JToken token)
    {
        var o = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(o, PNBlastSchema.Common.Concat(new[] { "index", "sky" }).ToArray());
        PNBlastSchema.ValidateCommon(o); if (PNBuffContentBatch.Integer(o, "index") < 0) throw new FormatException("index must not be negative."); PNBuffContentBatch.Bool(o, "sky");
    }
    // Content check: the `shadow` block of every character that has one: the skill the shadow casts and the appearance it is drawn with.
    public static void ValidateCharacters(EveRegistryHub hub)
    {
        foreach (var character in hub.Characters.Snapshot().Values)
        {
            var block = (character.Data as JObject)?["shadow"]; if (block == null) continue;
            try { ValidateShadowInput(block); if (!hub.Skills.Snapshot().ContainsKey(hub.Skills.ResolveIdentity(EveId.Parse(block["skill"].Value<string>())))) throw new FormatException("unknown skill " + block["skill"]); }
            catch (FormatException error) { throw new FormatException("Character " + character.Id + " shadow block: " + error.Message); }
        }
    }
    public static void ValidateShadowInput(JToken token)
    {
        var o = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(o, "appearance", "skill"); EveId.Parse(PNBuffContentBatch.String(o, "skill"));
        EveId.Parse(PNBuffContentBatch.String(o, "appearance"));
    }
}
