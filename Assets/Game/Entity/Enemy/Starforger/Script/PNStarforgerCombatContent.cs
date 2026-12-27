using System;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// The Starforger's registered combat data (Docs/StarforgerSkillsPlan.md): two skills, each with its own cooldown Ability (<skill id>_ready) and Action, the slam's damage Operation, the star bolt
// projectile and the star summon. Every number lives in these payloads and nowhere else.
//   starforger_slam (10 s) : crouches `crouch` seconds (a warning ring shows the landing), jumps to the target's spot (a Hop trajectory of `hop.duration`, invulnerable and immune to control while
//                            airborne), slams on landing (`starforger_slam_hit`: radius 0.7 m, 300%, physical) and rests `recovery`. Every star shoots one extra bolt toward the landing at take-off.
//   starforger_star (5 s)  : gathers `cast` seconds and makes one star (at most `maxStars`; the skill is not used with all of them alive). A star is a dependent summon (one group per slot): no health, lives `summon.lifetime`,
//                            shoots a bolt (50%) at the nearest hostile within `range` every `interval`, its first one `firstDelay` + slot * `stagger` after it appeared.
// While the Starforger is Sidus (Docs/StarSidusSkillsPlan.md 4.2) it casts the `_sidus` record of the same two skills, which need Sidus to begin (`requires`) and pay the ordinary skill's cooldown, and one skill more:
//   starforger_slam_sidus         : after the landing it hammers twice more (`hammers`: each `after` seconds later, in a wider circle, 120%); before the last one it jumps toward the target (`step`: at most
//                                   the hop's 1.5 m, `stop` short of the target, the place locked `lockBefore` seconds before the blow); a stun stops the ones to come. `recovery` counts from the last.
//   starforger_star_sidus         : its stars live 20 s.
//   starforger_strike_stars (10 s): forges `stars` stars in `forge` seconds (pictures, not summons), then hits one away every `interval` seconds: the star comes forward `ready` seconds before, the direction to the
//                                   target locks `lockBefore` seconds before, and the hit launches the ordinary projectile `starforger_ingot` (100%) from `reach` m in front of the body, `height` m up.
public static class PNStarforgerCombatContent
{
    public static readonly EveId Slam = EveId.Parse("project_n:starforger_slam"), Star = EveId.Parse("project_n:starforger_star"),
        SlamAction = EveId.Parse("project_n:starforger_slam_action"), StarAction = EveId.Parse("project_n:starforger_star_action"),
        SlamHit = EveId.Parse("project_n:starforger_slam_hit"), Bolt = EveId.Parse("project_n:starforger_bolt"), StarCharacter = EveId.Parse("project_n:starforger_star"), StarBolt = EveId.Parse("project_n:starforger_star_bolt"),
        SlamSidus = EveId.Parse("project_n:starforger_slam_sidus"), StarSidus = EveId.Parse("project_n:starforger_star_sidus"), StrikeStars = EveId.Parse("project_n:starforger_strike_stars"),
        StrikeStarsAction = EveId.Parse("project_n:starforger_strike_stars_action"), Ingot = EveId.Parse("project_n:starforger_ingot"), CreateSummon = EveId.Parse("project_n:create_summon");

    public static void Register(EveRegistryHub hub)
    {
        hub.Instances().Register(new PNProjectileDefinition(Bolt, typeof(PNStarforgerBoltProjectile),
            JObject.Parse(@"{'speed':4,'acceleration':0,'speedMin':0,'speedMax':4,'life':{'mode':'Time','value':3},'volume':{'size':[0.2,0.3,0.3]},'environmentMask':['Wall'],'hitLimit':1}"),
            PNDirectionalSettings.ValidateDefinition, PNDirectionalSettings.ValidateInput));
        // A struck star: heavier, wider and faster than a bolt; it flies straight to where the target stood, ends on its first hit, on a wall or after 8 m.
        hub.Instances().Register(new PNProjectileDefinition(Ingot, typeof(PNStarforgerIngotProjectile),
            JObject.Parse(@"{'speed':6,'acceleration':0,'speedMin':0,'speedMax':6,'life':{'mode':'Distance','value':8},'volume':{'size':[0.35,0.35,0.35]},'environmentMask':['Wall'],'hitLimit':1}"),
            PNDirectionalSettings.ValidateDefinition, PNDirectionalSettings.ValidateInput));
        hub.Operations().Register(new PNSkillOperationDefinition(SlamHit, typeof(PNStarforgerSlamHitOperation), ValidateSlamHit, PNSkillContextRequirements.Position));
        var slamAction = new PNSkillActionDefinition(SlamAction, typeof(PNStarforgerSlamAction), (a, h) => ValidateSlam(a, h), PNSkillContextRequirements.Direction | PNSkillContextRequirements.Position,
            (data, references) => references.Require<PNSkillOperationDefinition>(new JValue("base:lock_movement"), "movementLock"));
        var starAction = new PNSkillActionDefinition(StarAction, typeof(PNStarforgerStarAction), (a, h) => ValidateStar(a, h), PNSkillContextRequirements.Direction);
        var strikeAction = new PNSkillActionDefinition(StrikeStarsAction, typeof(PNStarforgerStrikeStarsAction), (a, h) => ValidateStrikeStars(a, h), PNSkillContextRequirements.Direction);
#if UNITY_5_3_OR_NEWER
        // PV6: the picture of each run is a view placed by the run's age on every machine (the slam's ring is sized by melee_scale like its hit); the Actions draw nothing.
        slamAction.WithView(PNStarforgerSlamView.Create, PNContentIds.MeleeScale);
        starAction.WithView(PNStarforgerStarView.Create);
        strikeAction.WithView(PNStarforgerStrikeView.Create);
#endif
        hub.Actions().Register(slamAction);
        hub.Actions().Register(starAction);
        hub.Actions().Register(strikeAction);
        var skills = hub.GetOrCreate<EveSkillDefinition>();
        skills.Register(Skill(Slam, "base:skill", false, 10, SlamAction, JObject.Parse(@"{
          'range':3.5,'crouch':0.5,'recovery':0.8,
          'hop':{'kind':'Hop','distance':3.5,'height':2.0,'duration':0.8,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreEnemyBodies','maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64},
          'hit':{'radius':0.7,'height':0.6,'value':{'amount':300,'statId':'base:attack_power'},'canCrit':true,'tags':['base:physical']},
          'tags':['base:physical']}")));
        skills.Register(Skill(Star, "base:attack", false, 5, StarAction, JObject.Parse(@"{
          'range':4,'cast':0.8,'recovery':0.2,'maxStars':3,'orbit':1.2,'slotDegrees':120,
          'summon':{'character':'project_n:starforger_star','lifetime':16},
          'tags':['base:magic']}")));
        // Sidus: the same slam and two hammers more, the same star with a longer life, and the struck stars.
        var slam = Perform(skills, Slam);
        slam["hammers"] = JArray.Parse(@"[
          {'after':0.5,'radius':1.1,'height':0.6,'value':{'amount':120,'statId':'base:attack_power'},'canCrit':true,'tags':['base:physical']},
          {'after':0.8,'radius':1.5,'height':0.6,'value':{'amount':120,'statId':'base:attack_power'},'canCrit':true,'tags':['base:physical'],
            'step':{'lockBefore':0.7,'stop':0.4,
              'hop':{'kind':'Hop','distance':1.5,'height':1.0,'duration':0.5,'permissionId':'base:motion_voluntary','actorCollision':'IgnoreEnemyBodies','maxSegmentLength':0.12,'maxChordError':0.015,'maxSubsteps':64}}}]");
        skills.Register(SidusForm(SlamSidus, "base:skill", false, SlamAction, slam));
        var star = Perform(skills, Star); star["summon"]["lifetime"] = 20;
        skills.Register(SidusForm(StarSidus, "base:attack", false, StarAction, star));
        var strike = (JObject)((JObject)Skill(StrikeStars, "base:skill", false, 10, StrikeStarsAction, JObject.Parse(@"{
          'range':6,'forge':1.0,'stars':3,'interval':0.5,'ready':0.3,'lockBefore':0.1,'reach':0.4,'height':0.25,'recovery':0.6,
          'shot':{'projectileId':'project_n:starforger_ingot','input':{},'count':1,'spread':0,
            'damage':{'value':{'amount':100,'statId':'base:attack_power'},'canCrit':true,'tags':['base:physical']}},
          'tags':['base:physical']}")).Data).DeepClone();
        strike["requires"] = new JArray(PNSkillMetadata.RequiresSidus); skills.Register(new EveSkillDefinition(StrikeStars, strike));
        // The star's bolt: a registered skill of the star (the character `project_n:starforger_star`), a plain projectile_action over create_projectile. The star's behavior only decides when and where
        // (its `star` block: first delay, stagger, interval, range); the damage is read from the star's own stats (attack power, inherited from the Starforger when the star is made).
#if UNITY_5_3_OR_NEWER
        skills.Register(new EveSkillDefinition(StarBolt, JObject.Parse(@"{
          'categoryIds':['base:attack'],'affectedByAttackSpeed':false,'skill':{},
          'action':{'id':'project_n:projectile_action','start':{},'perform':{'operationId':'base:create_projectile','data':{
            'projectileId':'project_n:starforger_bolt','input':{},'count':1,'spread':0,
            'damage':{'value':{'amount':50,'statId':'base:attack_power'},'canCrit':true,'tags':['project_n:attack','base:magic']}}},'exit':{},'cancel':{}}}")));
#endif
    }
    private static JObject Perform(EveRegistry<EveSkillDefinition> skills, EveId id) => (JObject)((JObject)skills.Get(id).Data)["action"]["perform"].DeepClone();
    // The stronger form of a skill while Sidus: a record of its own with no cooldown Ability (the behavior pays the ordinary skill's, so an ending blessing never leaves both ready).
    private static EveSkillDefinition SidusForm(EveId id, string category, bool attackSpeed, EveId action, JObject perform) => new EveSkillDefinition(id, new JObject
    {
        ["categoryIds"] = new JArray(category), ["affectedByAttackSpeed"] = attackSpeed, ["requires"] = new JArray(PNSkillMetadata.RequiresSidus), ["skill"] = new JObject(),
        ["action"] = new JObject { ["id"] = action.ToString(), ["start"] = new JObject(), ["perform"] = perform, ["exit"] = new JObject(), ["cancel"] = new JObject() }
    });
    private static EveSkillDefinition Skill(EveId id, string category, bool attackSpeed, double cooldown, EveId action, JObject perform)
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
    private static void Positive(JObject p, string key, double maximum)
    { double n = PNBuffContentBatch.Number(p, key); if (double.IsNaN(n) || double.IsInfinity(n) || n <= 0 || n > maximum) throw new FormatException("Invalid Starforger number: " + key); }
    private static void ValidateDamage(JObject p, EveRegistryHub hub)
    {
        if (p["canCrit"]?.Type != JTokenType.Boolean) throw new FormatException("canCrit required.");
        var values = PNSkillValues.Parse(p["value"]); values.ValidateStats(hub); values.ValidateNonnegativeAmounts();
        var tags = PNSkillEffect.Ids(p["tags"]).ToArray(); if (tags.Length == 0) throw new FormatException("Starforger damage needs tags.");
        new PNStatSet(hub).ResolveDamageType(tags);
    }
    public static void ValidateSlamHit(JToken token, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(p, "radius", "height", "value", "canCrit", "tags");
        Positive(p, "radius", 20); Positive(p, "height", 20); ValidateDamage(p, hub);
    }
    // The hammers after the landing. Hit 0 is the landing; hammer n is hit n + 1.
    public const int MaxHammers = 4, MaxStrikeStars = 3;           // a struck star presents two facts of its run, and a run may present eight
    public static void ValidateHammers(JToken token, EveRegistryHub hub)
    {
        if (!(token is JArray list) || list.Count < 1 || list.Count > MaxHammers) throw new FormatException("hammers must be a list of 1.." + MaxHammers + ".");
        foreach (var entry in list)
        {
            var hammer = PNBuffContentBatch.Object(entry); PNBuffContentBatch.Fields(hammer, "after", "radius", "height", "value", "canCrit", "tags", "iframeDuration", "step");
            Positive(hammer, "after", 10); Positive(hammer, "radius", 20); Positive(hammer, "height", 20); ValidateDamage(hammer, hub);
#if UNITY_5_3_OR_NEWER
            PNDamage.ParseIFrameDuration(hammer);
#endif
            if (hammer["step"] == null) continue;
            // A step before the blow, for the last hammer only: the place it goes to is a fact of the run, and there is one such fact.
            if (!ReferenceEquals(entry, list.Last)) throw new FormatException("Only the last hammer may have a step.");
            var step = PNBuffContentBatch.Object(hammer["step"]); PNBuffContentBatch.Fields(step, "lockBefore", "stop", "hop"); Positive(step, "lockBefore", 10);
            double stop = PNBuffContentBatch.Number(step, "stop"); if (!(stop >= 0 && stop <= 20)) throw new FormatException("Invalid Starforger number: stop");
            var hop = PNBuffContentBatch.Object(step["hop"]); ValidateHop(hop, hub);
            if (!(PNBuffContentBatch.Number(hop, "duration") <= PNBuffContentBatch.Number(step, "lockBefore") && PNBuffContentBatch.Number(step, "lockBefore") <= PNBuffContentBatch.Number(hammer, "after")))
                throw new FormatException("The place of a step is locked before it begins and after the blow before.");
        }
    }
    private static void ValidateHop(JObject hop, EveRegistryHub hub)
    {
#if UNITY_5_3_OR_NEWER
        if (PNAgentTrajectorySettings.Parse(hop, hub, false).Kind != PNTrajectoryKind.Hop) throw new FormatException("The slam jump is a Hop.");
#else
        if (hop["kind"]?.Value<string>() != "Hop") throw new FormatException("The slam jump is a Hop.");
#endif
    }
    public static void ValidateStrikeStars(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "forge", "stars", "interval", "ready", "lockBefore", "reach", "height", "recovery", "shot", "tags");
        Positive(p, "range", 30); Positive(p, "forge", 10); Positive(p, "interval", 10); Positive(p, "ready", 10); Positive(p, "lockBefore", 10); Positive(p, "reach", 5); Positive(p, "height", 5); Positive(p, "recovery", 10);
        int stars = PNBuffContentBatch.Integer(p, "stars"); if (stars < 1 || stars > MaxStrikeStars) throw new FormatException("stars must be 1.." + MaxStrikeStars + ".");
        double ready = PNBuffContentBatch.Number(p, "ready");
        if (ready > PNBuffContentBatch.Number(p, "interval") || PNBuffContentBatch.Number(p, "lockBefore") >= ready) throw new FormatException("A star comes forward within the interval, and its direction locks after that.");
        PNCreateProjectileOperation.Validate(p["shot"], hub);
        new PNStatSet(hub).ResolveDamageType(data.PerformTags);
    }
    public static void ValidateSlam(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "crouch", "recovery", "hop", "hit", "tags", "hammers");
        if (p["hammers"] != null) ValidateHammers(p["hammers"], hub);
        Positive(p, "range", 30); Positive(p, "crouch", 10); Positive(p, "recovery", 10);
        var hop = PNBuffContentBatch.Object(p["hop"]); ValidateHop(hop, hub);
        if (Math.Abs(PNBuffContentBatch.Number(hop, "distance") - PNBuffContentBatch.Number(p, "range")) > 1e-4) throw new FormatException("range must equal the hop distance.");
        ValidateSlamHit(p["hit"], hub);
        new PNStatSet(hub).ResolveDamageType(data.PerformTags);
    }
    public static void ValidateStar(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "range", "cast", "recovery", "maxStars", "orbit", "slotDegrees", "summon", "tags");
        Positive(p, "range", 30); Positive(p, "cast", 10); Positive(p, "recovery", 10); Positive(p, "orbit", 20); Positive(p, "slotDegrees", 360);
        int max = PNBuffContentBatch.Integer(p, "maxStars"); if (max < 1 || max > 8) throw new FormatException("maxStars must be 1..8.");
        // The star is a summon (Docs/StrikeBlastPlan.md U2): the skill names the character and its lifetime; the slot's group, its limit and the offset are added when the star is made, and what the star does
        // is the character's `star` block (ValidateCharacters).
        var summon = PNBuffContentBatch.Object(p["summon"]); PNBuffContentBatch.Fields(summon, "character", "lifetime");
        if (PNBuffContentBatch.String(summon, "character") != StarCharacter.ToString()) throw new FormatException("The star skill summons " + StarCharacter + ".");
        var made = (JObject)summon.DeepClone(); made["group"] = SlotGroup(0); made["limit"] = 1; made["whenFull"] = "reject";
        if (PNCreateSummonSettings.Parse(made).Lifetime == null) throw new FormatException("A star needs a lifetime.");
    }
    // The limit group of the star in `slot`: one star per slot, counted by the summon index (also while its entity is still being prepared).
    public const string SlotGroupPrefix = "starforger_star_";
    public static string SlotGroup(int slot) => SlotGroupPrefix + slot;
    public static bool TrySlot(string group, out int slot)
    {
        slot = -1; return group != null && group.StartsWith(SlotGroupPrefix, StringComparison.Ordinal) && int.TryParse(group.Substring(SlotGroupPrefix.Length), out slot) && slot >= 0 && slot < 8;
    }
    // Content check: the `star` block of every character that has one.
    public static void ValidateCharacters(EveRegistryHub hub)
    {
        foreach (var character in hub.Characters.Snapshot().Values)
        {
            var block = (character.Data as JObject)?["star"]; if (block == null) continue;
            try { ValidateStarInput(block); }
            catch (FormatException error) { throw new FormatException("Character " + character.Id + " star block: " + error.Message); }
        }
    }
    public static void ValidateStarInput(JToken token)
    {
        var o = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(o, "firstDelay", "stagger", "interval", "range");
        Positive(o, "firstDelay", 60); Positive(o, "interval", 60); Positive(o, "range", 100);
        if (PNBuffContentBatch.Number(o, "stagger") < 0) throw new FormatException("stagger must not be negative.");
    }
}
