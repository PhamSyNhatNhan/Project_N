using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Registered content of Gura (Docs/GuraCharacter.md). The character and its skill data live in BaseContent/characters/GuraCharacter.json; this registers what that data names: the combo strike Action,
//     the attack behavior and the slot bindings. Numbers are in the JSON (D7: tentative values). Nothing here knows the network: the behaviors run the same code on every machine.
// VI: Noi dung dang ky cua Gura: Action chem combo, behavior danh thuong va binding cac o. So lieu o JSON.
public static class PNGuraContent
{
    public static readonly EveId Character = EveId.Parse("project_n:gura");
    public static readonly EveId Moveset = EveId.Parse("project_n:gura_moveset");
    public static readonly EveId DashSkill = EveId.Parse("project_n:gura_dash");
    public static readonly EveId DashProfile = EveId.Parse("project_n:binding_gura_dash");
    public static readonly EveId AttackProfile = EveId.Parse("project_n:binding_gura_attack");
    public static readonly EveId AttackBehavior = EveId.Parse("project_n:gura_attack");
    public static readonly EveId CombatStrikeAction = EveId.Parse("project_n:gura_combat_strike");
    public static readonly EveId DashAction = EveId.Parse("project_n:gura_dash_action");
    public static readonly EveId SlashWave = EveId.Parse("project_n:gura_slash_wave");
    public static readonly EveId ThrownTrident = EveId.Parse("project_n:gura_thrown_trident"), TridentSplash = EveId.Parse("project_n:gura_trident_splash");
    public static readonly EveId ComboStrikeAction = EveId.Parse("project_n:combo_strike_action");
    public static readonly EveId ComboStep = EveId.Parse("project_n:gura_combo_step"), ComboWindow = EveId.Parse("project_n:gura_combo_window"),
        NextFour = EveId.Parse("project_n:gura_next_four"), WaterCoat = EveId.Parse("project_n:gura_water_coat");
    public static readonly EveId SkillProfile = EveId.Parse("project_n:binding_gura_skill"), SkillBehavior = EveId.Parse("project_n:gura_cast"),
        TridentSkill = EveId.Parse("project_n:gura_trident"), TridentAction = EveId.Parse("project_n:gura_trident_action"), TridentProjectile = EveId.Parse("project_n:gura_trident"),
        SkillReady = EveId.Parse("project_n:gura_skill_ready"), MeleeReady = EveId.Parse("project_n:gura_melee_ready"),
        UltimateProfile = EveId.Parse("project_n:binding_gura_ultimate"), UltimateBehavior = EveId.Parse("project_n:gura_ultimate"),
        BurstUltimateProfile = EveId.Parse("project_n:binding_gura_ultimate_burst"), BurstUltimateBehavior = EveId.Parse("project_n:gura_burst_ultimate"), BurstProfile = EveId.Parse("project_n:binding_gura_burst"), BurstBehavior = EveId.Parse("project_n:gura_burst"),
        VortexSkill = EveId.Parse("project_n:gura_vortex"), RushSkill = EveId.Parse("project_n:gura_rush"),
        SharkSkill = EveId.Parse("project_n:gura_shark"), DiveSkill = EveId.Parse("project_n:gura_dive"), FangsSkill = EveId.Parse("project_n:gura_fangs"), BurstSlamSkill = EveId.Parse("project_n:gura_burst_slam"),
        FangAction = EveId.Parse("project_n:gura_fang_action"), TideArea = EveId.Parse("project_n:gura_burst_area");
    // The finisher's All In 1 materials, compiled under the transition cover instead of on the first beat 5.
    public static readonly EveId TideSlamPrewarm = EveId.Parse("project_n:prewarm_gura_tide_slam");
    public static readonly EveId BurstStack = EveId.Parse("project_n:gura_burst_stack"), WaveStack = EveId.Parse("project_n:gura_wave_stack"), FangStack = EveId.Parse("project_n:gura_fang_stack"),
        BurstState = EveId.Parse("project_n:gura_burst_state"), UltimateReady = EveId.Parse("project_n:gura_ultimate_ready"),
        BurstUltimateReady = EveId.Parse("project_n:gura_burst_ultimate_ready"), ChainCount = EveId.Parse("project_n:gura_chain_count"), ChainState = EveId.Parse("project_n:gura_chain_state"),
        Chain6 = EveId.Parse("project_n:gura_chain_6"), Chain12 = EveId.Parse("project_n:gura_chain_12"), ChainExhausted = EveId.Parse("project_n:gura_chain_exhausted");
    // The strikes of the held chain in Burst: [tier 0..2][first / second cut], and the two that reach a milestone. One skill per look, so the picture follows the cast on every machine.
    public static readonly EveId[][] ChainSkills = Enumerable.Range(0, 3).Select(tier => new[] { EveId.Parse("project_n:gura_chain_right_" + tier), EveId.Parse("project_n:gura_chain_left_" + tier) }).ToArray();
    public static readonly EveId[] ChainUpSkills = { EveId.Parse("project_n:gura_chain_up_1"), EveId.Parse("project_n:gura_chain_up_2") };
    public static readonly EveId[] AttackSkills = {
        EveId.Parse("project_n:gura_attack_1"), EveId.Parse("project_n:gura_attack_2"), EveId.Parse("project_n:gura_attack_3"), EveId.Parse("project_n:gura_attack_4"),
        EveId.Parse("project_n:gura_attack_5") };

    // The Actions and behaviors (content session startup; shared definitions only, no entity state).
    public static void Register(EveRegistryHub hub)
    {
        var action = new PNSkillActionDefinition(ComboStrikeAction, typeof(PNComboStrikeAction), (a, h) => PNComboStrikeAction.Validate(a, h), PNSkillContextRequirements.Direction).NoView();
        hub.Actions().Register(action);
        var combat = new PNSkillActionDefinition(CombatStrikeAction, typeof(PNComboStrikeAction), ValidateCombatStrike, PNSkillContextRequirements.Direction);
        var dash = new PNSkillActionDefinition(DashAction, typeof(PNMotionAction), PNGameplayContentModule.ValidateEffectAction, PNSkillContextRequirements.Direction).WithDriverProgress();
        var throwing = new PNSkillActionDefinition(TridentAction, typeof(PNGuraTridentAction), PNGuraTridentAction.Validate, PNSkillContextRequirements.Direction);
#if UNITY_5_3_OR_NEWER
        combat.WithView(PNGuraCombatView.CreateStrike, PNContentIds.MeleeScale);
        dash.WithView(PNGuraCombatView.CreateDash);
        throwing.WithView(PNGuraCombatView.CreateThrow);
        var prewarm = hub.GetOrCreate<PNPrewarmDefinition>();
        prewarm.Register(new PNPrewarmDefinition(TideSlamPrewarm, PNGuraTideLayer.Warm));
        prewarm.RegisterBase(EveId.Parse("base:prewarm_gura_tide_slam"), TideSlamPrewarm, "project_n");
#else
        combat.NoView(); dash.NoView(); throwing.NoView();
#endif
        hub.Actions().Register(combat);
        hub.Actions().Register(dash);
        hub.Actions().Register(throwing);
        // The trident: Eve-like homing, one hit ends it; the Action blasts where it ends (the projectile itself deals no damage).
        var trident = JObject.Parse("{'speed':14,'acceleration':0,'speedMin':0,'speedMax':40,'life':{'mode':'Time','value':1.6},'volume':{'size':[0.3,0.3,0.3]},'environmentMask':['Wall'],'hitLimit':1,'turnRate':720,'homeAfter':0,'lostTarget':'Reacquire','searchRadius':10,'searchInterval':0.2}");
        hub.Instances().Register(new PNProjectileDefinition(TridentProjectile, typeof(PNGuraFangProjectile), trident, PNHomingSettings.ValidateDefinition, PNDirectionalSettings.ValidateInput));
        // The Skill's own throw is quick and ends at 6 m; the Fangs keep the slower, longer one above.
        var thrown = JObject.Parse("{'speed':11.76,'acceleration':0,'speedMin':0,'speedMax':40,'life':{'mode':'Distance','value':6},'volume':{'size':[0.3,0.3,0.3]},'environmentMask':['Wall'],'hitLimit':1,'turnRate':720,'homeAfter':0,'lostTarget':'Reacquire','searchRadius':6,'searchInterval':0.1}");
        hub.Instances().Register(new PNProjectileDefinition(ThrownTrident, typeof(PNGuraThrownTrident), thrown, PNHomingSettings.ValidateDefinition, PNDirectionalSettings.ValidateInput));
        // The flying slashes of the near form: straight, through every enemy (each once), gone after 3 s or at a wall.
        var slashWave = JObject.Parse("{'speed':6,'acceleration':0,'speedMin':0,'speedMax':40,'life':{'mode':'Time','value':3},'volume':{'size':[1.2,1.0,0.4]},'environmentMask':['Wall'],'hitLimit':64}");
        hub.Instances().Register(new PNProjectileDefinition(SlashWave, typeof(PNGuraSlashWave), slashWave, PNDirectionalSettings.ValidateDefinition, PNGuraSlashWave.ValidateLaunch));
        hub.Instances().Register(new PNBlastDefinition(TridentSplash, typeof(PNGuraTridentSplash), new JObject(),
            (token, _) => PNBuffContentBatch.Fields(PNBuffContentBatch.Object(token)), input => PNCylinderBlast.Validate(input)));
        var fangsAction = new PNSkillActionDefinition(FangAction, typeof(PNGuraFangAction), (a, h) => PNGuraFangAction.Validate(a, h), PNSkillContextRequirements.Direction);
#if UNITY_5_3_OR_NEWER
        fangsAction.WithView(PNGuraUltimateView.Create);
#else
        fangsAction.NoView();
#endif
        hub.Actions().Register(fangsAction);
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(UltimateBehavior, UltimateBehavior, c => new GuraUltimateBehavior(c), GuraUltimateBehavior.Validate, GuraUltimateBehavior.ValidateReferences));
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(BurstUltimateBehavior, BurstUltimateBehavior, c => new GuraBurstUltimateBehavior(c), GuraBurstUltimateBehavior.Validate, GuraBurstUltimateBehavior.ValidateReferences));
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(BurstBehavior, BurstBehavior, c => new GuraBurstBehavior(c), GuraBurstBehavior.Validate, GuraBurstBehavior.ValidateReferences));
        // The tide of the Burst: its own area class, carrying the one-per-world trait (D2).
        hub.Instances().Register(new PNAreaDefinition(TideArea, typeof(PNGuraTideArea), JObject.Parse("{'pollPeriod':0.2,'slowBuffId':'base:timescale_reduction_area','blessingId':'project_n:gura_blessing','burstStateId':'project_n:gura_burst_state'}"),
            PNGuraTideArea.ValidateDefinition, input => { new PNGuraTideSettings(input); },
            (payload, context) => { context.Require<PNBuffDefinition>(payload["slowBuffId"], "slowBuffId"); context.Require<PNBuffDefinition>(payload["blessingId"], "blessingId"); },
            new[] { new PNAreaTraitUse(PNAreaTraits.Solizeitastronhringur) }));
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(SkillBehavior, SkillBehavior, c => new GuraCastBehavior(c), GuraCastBehavior.Validate, GuraCastBehavior.ValidateReferences));
        hub.Get<PNSkillBehaviorDefinition>().Register(new PNSkillBehaviorDefinition(AttackBehavior, AttackBehavior, c => new GuraAttackBehavior(c), GuraAttackBehavior.Validate, GuraAttackBehavior.ValidateReferences));
    }

    private static void ValidateCombatStrike(PNSkillActionData data, EveRegistryHub hub)
    {
        PNComboStrikeAction.Validate(data, hub);
        var payload = (JObject)data.Perform;
        switch (payload["visualState"]?.Value<string>())
        {
            case "attack_1": case "attack_2": case "attack_3": case "attack_4": case "shark": case "dive": case "vortex": case "rush": case "burst":
                break;
            // The Burst finisher draws the rectangle it hits.
            case "tide_slam":
                if (payload["box"] == null) throw new FormatException("Gura tide_slam needs a box.");
                break;
            default:
                throw new FormatException("Gura combat strike requires an attack, vortex, rush, burst, shark, dive or tide_slam visualState.");
        }
        // View only: how much water a strike of the held chain carries, and whether it reaches a milestone.
        if (payload["chain"] != null)
        {
            var chain = PNBuffContentBatch.Object(payload["chain"]); PNBuffContentBatch.Fields(chain, "tier", "up");
            int tier = PNBuffContentBatch.Integer(chain, "tier");
            if (tier < 0 || tier > 2 || chain["up"]?.Type != JTokenType.Boolean) throw new FormatException("Gura chain look needs tier 0..2 and a boolean up.");
        }
    }

    // The slot bindings, once the characters (and so the skill data in their JSON) exist. Attack and Dash are Gura's; the other slots join with the later stages.
    public static void RegisterBindings(EveRegistryHub hub)
    {
        if (!hub.Characters.TryGet(Character, out _)) return;
        var steps = new JArray(); foreach (var id in AttackSkills) steps.Add(id.ToString());
        var data = new JObject { ["comboStepId"] = ComboStep.ToString(), ["comboWindowId"] = ComboWindow.ToString(), ["nextFourId"] = NextFour.ToString(), ["reach"] = 2.5, ["steps"] = steps,
            ["gains"] = JArray.Parse("[{'burst':3,'wave':2,'cut':1},{'burst':3,'wave':2,'cut':1},{'burst':6,'wave':3,'cut':1.5},{'burst':5,'wave':3,'cut':3},{'burst':0,'wave':4,'cut':0}]"),
            ["chain"] = new JObject { ["milestones"] = new JArray(6, 12, 18), ["fang"] = 2, ["exhaustedId"] = ChainExhausted.ToString(),
                ["strikes"] = new JArray(ChainSkills.Select(pair => new JArray(pair.Select(x => x.ToString())))), ["ups"] = new JArray(ChainUpSkills.Select(x => x.ToString())) }, ["freeSkillId"] = AttackSkills[4].ToString(), ["free"] = JObject.Parse("{'burst':10,'wave':4}") };
        // The tap's Started phase strikes on key-down; held past the tap window it repeats (the same input Eve uses for her held chain).
        var attackInput = new PlayerSkillInputConfig { HoldMode = PlayerSkillHoldMode.Repeat, RepeatDelay = .3f, RepeatInterval = .05f };
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(AttackProfile, AttackSkills[0], AttackBehavior, data, attackInput, actionDataIds: AttackSkills.Concat(ChainSkills.SelectMany(x => x)).Concat(ChainUpSkills).ToArray()));
        // Dash: the shared player Dash logic. A tap dashes on release; a press still held after the tap window dashes once and keeps the water coat until released (PNGuraSkill.RepeatDash).
        var dashInput = new PlayerSkillInputConfig { TapDuration = .15f, HoldMode = PlayerSkillHoldMode.Repeat, RepeatDelay = .16f, RepeatInterval = .1f };
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(DashProfile, DashSkill, PNGameSkillBindings.LegacyBehavior,
            new JObject { ["slot"] = PNSkillSlots.Dash.ToString(), ["eve"] = false }, dashInput));
        var skillData = new JObject { ["cooldownAbilityId"] = SkillReady.ToString(), ["meleeCooldownAbilityId"] = MeleeReady.ToString(), ["actionDataId"] = TridentSkill.ToString(), ["meleeActionDataId"] = VortexSkill.ToString(), ["rushActionDataId"] = RushSkill.ToString(),
            ["formRange"] = 2.0, ["reach"] = 8.0 };
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(SkillProfile, TridentSkill, SkillBehavior, skillData, new PlayerSkillInputConfig { PressImmediately = true }, actionDataIds: new[] { TridentSkill, VortexSkill, RushSkill }));
        var ultimateData = new JObject { ["cooldownAbilityId"] = UltimateReady.ToString(), ["reach"] = 3.0, ["shark"] = SharkSkill.ToString(), ["dive"] = DiveSkill.ToString(),
            ["gain"] = new JObject { ["burst"] = 15, ["wave"] = 0, ["cut"] = 0 } };
        // Tap on release; a hold fires once held long enough and its release (Canceled) lets go of the dive.
        var ultimateInput = new PlayerSkillInputConfig { TapDuration = .2f, HoldMode = PlayerSkillHoldMode.Hold, HoldDuration = .2f };
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(UltimateProfile, SharkSkill, UltimateBehavior, ultimateData, ultimateInput, actionDataIds: new[] { SharkSkill, DiveSkill }, borrowSlots: new[] { PNSkillSlots.Attack }));
        // In Burst the Burst state binds the Ultimate slot to this profile (the moveset's `stateEffects`). Its taps of Attack fire the Fangs.
        var burstUltimateData = new JObject { ["reach"] = 12.0, ["fangs"] = FangsSkill.ToString(), ["fangId"] = FangStack.ToString(), ["burstStateId"] = BurstState.ToString() };
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(BurstUltimateProfile, SharkSkill, BurstUltimateBehavior, burstUltimateData, ultimateInput, actionDataIds: new[] { FangsSkill }, borrowSlots: new[] { PNSkillSlots.Attack }));
        var burstData = new JObject { ["actionDataId"] = BurstSlamSkill.ToString(), ["reach"] = 6.0, ["cost"] = 125, ["startWave"] = 10, ["burstStateId"] = BurstState.ToString(), ["stackId"] = BurstStack.ToString(), ["waveId"] = WaveStack.ToString() };
        hub.Get<PNSkillBindingProfile>().Register(new PNSkillBindingProfile(BurstProfile, BurstSlamSkill, BurstBehavior, burstData, new PlayerSkillInputConfig { PressImmediately = true }, actionDataIds: new[] { BurstSlamSkill }));
        if (!hub.Get<PNSkillBaseBindings>().TryGet(Character, out _))
            hub.Get<PNSkillBaseBindings>().Register(new PNSkillBaseBindings(Character, new[]
            {
                new KeyValuePair<EveId, EveId>(PNSkillSlots.Attack, AttackProfile),
                new KeyValuePair<EveId, EveId>(PNSkillSlots.Skill, SkillProfile),
                new KeyValuePair<EveId, EveId>(PNSkillSlots.Ultimate, UltimateProfile),
                new KeyValuePair<EveId, EveId>(PNSkillSlots.Burst, BurstProfile),
                new KeyValuePair<EveId, EveId>(PNSkillSlots.Dash, DashProfile)
            }));
    }
}
