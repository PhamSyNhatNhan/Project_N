using System;
using EveEngine;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Gura's Attack slot (Docs/GuraCharacter.md 4.1): four strikes in a row, and in Burst a fifth (the trident slam). The next-strike flag starts at the third. Profile data {comboStepId, comboWindowId, nextFourId, reach, steps[5]}: the combo counter says which strike is next while the combo
//     window (a timed State) lasts; the next-strike flag (`nextFourId`) makes the next press the third strike straight away and is spent by it. Each strike is a registered `combo_strike_action` (its numbers are the skill
//     data). The behavior makes one decision per press (`attack_target`: the nearest enemy in reach, `invocation.Choose`; a strike whose data has `skill.aimReach` looks that far instead of the slot's `reach`), runs the strike over several frames (`Advance`, scaled by attack speed) and ends the cast when
//     the strike ends. Whether a combo strike is paced by attack speed is its own skill data (`affectedByAttackSpeed`; the fifth is not). It has no network code: the owner's guess advances through the binding layer's predicted-behavior path (H1) and the authority replays the same.
//     Held in Burst the slot is the chain (like Eve's): a held press is a wide cut (one of two sides, by milestone tier) that spends one Wave and pays nothing when it hits; the next one follows while the button
//     is held. Spending the last Wave marks the chain exhausted: held presses do nothing until a new press.
// VI: O Attack cua Gura: bon nhat chem lien tiep, trong Burst them nhat thu nam. Moi lan bam co mot quyet dinh (muc tieu gan nhat trong tam), Action chay nhieu khung qua Advance.
public sealed class GuraAttackBehavior : PNSkillBehavior
{
    public const string DecisionPoint = "attack_target";
    public const int Steps = 5;
    public const int BurstSteps = 1;   // the last strikes of the list that exist only in Burst
    public const int FlagStep = 2;     // the next-strike flag starts the combo at the third strike, which goes on to the fourth
    private readonly PNSkillBehaviorContext context;
    private readonly EveId stepId, windowId, nextFourId;
    private readonly EveId[] steps = new EveId[Steps];
    private readonly float reach;
    private readonly int[] gainBurst = new int[Steps], gainWave = new int[Steps]; private readonly double[] gainCut = new double[Steps];
    private readonly EveId freeId; private readonly int freeBurst, freeWave;
    private readonly double[] milestones; private readonly double fangPerMilestone;
    private readonly EveId exhaustedId; private readonly EveId[][] chainStrikes = new EveId[3][]; private readonly EveId[] chainUps = new EveId[2];
    private PNSkillAction action; private PNSkillActionContext actionContext; private bool casting, paced;
    private PNStat stat;
    public static int Casts, NoTarget, Cancels;
    public bool IsCasting => casting;

    public GuraAttackBehavior(PNSkillBehaviorContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        var data = PNBuffContentBatch.Object(context.Profile.Data);
        stepId = EveId.Parse(PNBuffContentBatch.String(data, "comboStepId")); windowId = EveId.Parse(PNBuffContentBatch.String(data, "comboWindowId")); nextFourId = EveId.Parse(PNBuffContentBatch.String(data, "nextFourId"));
        reach = (float)PNBuffContentBatch.Number(data, "reach");
        var list = (JArray)data["steps"]; for (int i = 0; i < Steps; i++) steps[i] = EveId.Parse(list[i].Value<string>());
        var gains = (JArray)data["gains"];
        for (int i = 0; i < Steps; i++) { var g = (JObject)gains[i]; gainBurst[i] = PNBuffContentBatch.Integer(g, "burst"); gainWave[i] = PNBuffContentBatch.Integer(g, "wave"); gainCut[i] = PNBuffContentBatch.Number(g, "cut"); }
        freeId = EveId.Parse(PNBuffContentBatch.String(data, "freeSkillId")); var free = (JObject)data["free"]; freeBurst = PNBuffContentBatch.Integer(free, "burst"); freeWave = PNBuffContentBatch.Integer(free, "wave");
        var chain = (JObject)data["chain"]; milestones = ((JArray)chain["milestones"]).Select(x => x.Value<double>()).ToArray(); fangPerMilestone = PNBuffContentBatch.Number(chain, "fang");
        exhaustedId = EveId.Parse(PNBuffContentBatch.String(chain, "exhaustedId"));
        for (int tier = 0; tier < 3; tier++) chainStrikes[tier] = chain["strikes"][tier].Select(x => EveId.Parse(x.Value<string>())).ToArray();
        for (int i = 0; i < 2; i++) chainUps[i] = EveId.Parse(chain["ups"][i].Value<string>());
    }
    public static void Validate(JToken data, EveRegistryHub hub)
    {
        var obj = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(obj, "comboStepId", "comboWindowId", "nextFourId", "reach", "steps", "gains", "chain", "freeSkillId", "free");
        EveId.Parse(PNBuffContentBatch.String(obj, "comboStepId")); EveId.Parse(PNBuffContentBatch.String(obj, "comboWindowId")); EveId.Parse(PNBuffContentBatch.String(obj, "nextFourId"));
        double r = PNBuffContentBatch.Number(obj, "reach"); if (!(r > 0d && r <= 50d)) throw new FormatException("gura_attack reach must be in (0, 50].");
        if (!(obj["steps"] is JArray list) || list.Count != Steps) throw new FormatException("gura_attack needs " + Steps + " step skills.");
        foreach (var item in list) { if (item.Type != JTokenType.String) throw new FormatException("gura_attack steps are skill IDs."); EveId.Parse(item.Value<string>()); }
        if (!(obj["gains"] is JArray gains) || gains.Count != Steps) throw new FormatException("gura_attack needs one gain entry per step.");
        foreach (var token in gains) { var g = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(g, "burst", "wave", "cut"); if (PNBuffContentBatch.Integer(g, "burst") < 0 || PNBuffContentBatch.Integer(g, "wave") < 0 || PNBuffContentBatch.Number(g, "cut") < 0d) throw new FormatException("gura_attack gains are not negative."); }
        EveId.Parse(PNBuffContentBatch.String(obj, "freeSkillId")); var freeGain = PNBuffContentBatch.Object(obj["free"]); PNBuffContentBatch.Fields(freeGain, "burst", "wave"); PNBuffContentBatch.Integer(freeGain, "burst"); PNBuffContentBatch.Integer(freeGain, "wave");
        var chain = PNBuffContentBatch.Object(obj["chain"]); PNBuffContentBatch.Fields(chain, "milestones", "fang", "exhaustedId", "strikes", "ups");
        if (!(chain["milestones"] is JArray ms) || ms.Count != 3) throw new FormatException("gura_attack chain needs three milestones."); PNBuffContentBatch.Number(chain, "fang");
        EveId.Parse(PNBuffContentBatch.String(chain, "exhaustedId"));
        if (!(chain["strikes"] is JArray tiers) || tiers.Count != 3 || tiers.Any(t => !(t is JArray pair) || pair.Count != 2 || pair.Any(x => x.Type != JTokenType.String))) throw new FormatException("gura_attack chain needs three tiers of two strikes.");
        if (!(chain["ups"] is JArray ups) || ups.Count != 2 || ups.Any(x => x.Type != JTokenType.String)) throw new FormatException("gura_attack chain needs two milestone strikes.");
    }
    public static void ValidateReferences(PNContentReferenceContext context, JToken data)
    {
        var obj = PNBuffContentBatch.Object(data);
        foreach (var item in (JArray)obj["steps"]) context.Require<EveSkillDefinition>(item, "steps");
        context.Require<EveSkillDefinition>(obj["freeSkillId"], "freeSkillId");
        foreach (var tier in (JArray)obj["chain"]["strikes"]) foreach (var item in (JArray)tier) context.Require<EveSkillDefinition>(item, "chain.strikes");
        foreach (var item in (JArray)obj["chain"]["ups"]) context.Require<EveSkillDefinition>(item, "chain.ups");
        foreach (var item in ((JArray)obj["steps"]).Append(obj["freeSkillId"]))
            if (context.Registry.Skills.TryGet(EveId.Parse(item.Value<string>()), out var strike)) AimReach(strike.Data, 1f);
    }

    public override void Input(PNSkillInputEvent input)
    {
        // A tap presses at once (Started); a held press repeats (Performed). Releasing ends nothing: the strike in flight finishes.
        bool held = input.Interaction == PNSkillInteraction.Repeat && input.Phase == PNSkillInputPhase.Performed;
        bool press = input.Interaction == PNSkillInteraction.Tap ? input.Phase == PNSkillInputPhase.Started : held;
        if (press) Cast(held);
    }

    // Public so a fixture can strike without input.
    public bool Cast(bool held = false)
    {
        // A new press ends the exhaustion; a held one waits for it (checked first, so the strike in flight is not cut short).
        if (!held) GuraResources.End(context.Abilities, exhaustedId);
        else if (IsOn(context.Abilities, exhaustedId)) return false;
        // A press during the recovery of a strike (all its hits done) cuts the recovery short and starts the next strike; during the hits it is ignored.
        if (casting)
        {
            if (!(action is PNComboStrikeAction strike && strike.IsRecovering)) return false;
            context.Skill.CancelBindingExecution();
        }
        var abilities = context.Abilities; var step = abilities.GetCounter(stepId);
        if (!context.TryBegin()) return false;
        casting = true; bool failed = true;
        try
        {
            stat = context.Skill.GetComponent<PNStat>();
            // The next strike. In the chain (held, in Burst, with Wave): the n-th cut, one of the two sides by turns, with more water from each milestone on; the one that reaches the last milestone is the free
            // fifth strike. Otherwise the combo: the flag makes it the third at once, and the combo goes on while the window lasts and starts over after it (the fifth only in Burst). The chain leaves the combo and the flag alone.
            var waveCounter = abilities.GetCounter(PNGuraContent.WaveStack); var chainCount = abilities.GetCounter(PNGuraContent.ChainCount);
            bool chainStrike = held && GuraResources.InBurst(abilities) && waveCounter.Current > 0;
            int n = chainStrike ? (IsOn(abilities, PNGuraContent.ChainState) ? chainCount.Current : 0) + 1 : 0;
            bool final = chainStrike && n >= (int)milestones[2];
            bool flagged = !chainStrike && IsOn(abilities, nextFourId);
            // Outside Burst the combo is shorter: a combo left waiting for a Burst strike starts over.
            int count = GuraResources.InBurst(abilities) ? Steps : Steps - BurstSteps;
            int index = flagged ? FlagStep : IsOn(abilities, windowId) && step.Current < count ? step.Current : 0;
            EveId skill = final ? freeId : chainStrike ? ChainStrike(n) : steps[index];
            var strikeData = context.Registry.Skills.GetEffective(skill).Data;
            // The target is looked for after the strike is known: a long strike looks further.
            float within = AimReach(strikeData, reach);
            var target = context.Skill.CurrentInvocation.Choose<PNStat>(DecisionPoint, () => Nearest(within), null, within);
            if (target == null) NoTarget++;
            Vector3 direction = AimAt(target);
            // A chain cut keeps the slot's pace; a strike of the list (the chain's last one too) follows its own data.
            paced = chainStrike && !final || PNSkillMetadata.Parse(strikeData, context.Registry).AffectedByAttackSpeed;
            action = context.CreateAction(skill, out actionContext, target != null ? new[] { target } : Array.Empty<PNStat>(), direction);
            (action as IPNSkillMotionAction)?.BindMovementOwner(() => context.Skill.CancelBindingExecution());
            context.Skill.GetComponent<PNPlayerMove>()?.FaceSkillDirection(new Vector2(direction.x, direction.z));
            action.Start(actionContext); action.Perform(actionContext);
            if (flagged) foreach (var on in abilities.Find(nextFourId)) if (on is PNAbilityState s && s.IsActive) s.End();
            if (chainStrike) SpendChain(abilities, n, final);
            else
            {
                step.SetAmount((index + 1) % count);
                if (flagged) PayFlagged(abilities, index, actionContext.Mode == PNSkillMode.Authority);
                abilities.GrantState(windowId);
            }
            context.Commit(target != null ? new[] { target } : null, direction);
            if (actionContext.Mode == PNSkillMode.Authority) Casts++;
            failed = false;
            return true;
        }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
    }

    // The flagged strike needs no hit: it pays when it is cast (and its hits pay nothing more). Any other strike pays per hit (PNGuraSkill.OnHitConfirmed).
    private void PayFlagged(PNAbilityCollection abilities, int index, bool authority)
    {
        GuraResources.Gain(abilities, gainBurst[index], gainWave[index], gainCut[index], authority);
        context.Skill.GetComponent<PNGuraSkill>()?.Prepaid(actionContext);
    }

    private EveId ChainStrike(int n)
    {
        if (n == (int)milestones[0]) return chainUps[0];
        if (n == (int)milestones[1]) return chainUps[1];
        int tier = n > (int)milestones[1] ? 2 : n > (int)milestones[0] ? 1 : 0;
        return chainStrikes[tier][(n - 1) % 2];
    }

    // One Wave per cut. The count reaches the milestones (each +Fang; the first two keep their bonus state alive; the last one is the free fifth strike). The chain lives while its short State is refreshed;
    // when it lapses the milestone states (the bonuses) lapse with it. Its cuts have no `skill.reward`, so a hit pays nothing back; the free fifth strike pays what the fifth strike pays.
    private void SpendChain(PNAbilityCollection abilities, int n, bool final)
    {
        var wave = abilities.GetCounter(PNGuraContent.WaveStack);
        if (!wave.TryConsume(1)) return;
        var count = abilities.GetCounter(PNGuraContent.ChainCount);
        if (!GuraResources.IsOn(abilities, PNGuraContent.ChainState)) { count.SetAmount(0); GuraResources.End(abilities, PNGuraContent.Chain6); GuraResources.End(abilities, PNGuraContent.Chain12); }
        count.SetAmount(n);
        abilities.GrantState(PNGuraContent.ChainState);
        var fang = abilities.GetCounter(PNGuraContent.FangStack);
        if (n >= (int)milestones[0]) abilities.GrantState(PNGuraContent.Chain6);
        if (n >= (int)milestones[1]) abilities.GrantState(PNGuraContent.Chain12);
        for (int i = 0; i < milestones.Length; i++) if (n == (int)milestones[i]) fang.Add((int)fangPerMilestone);
        // The last milestone: the next-strike flag; the chain starts over.
        if (final) { count.SetAmount(0); GuraResources.End(abilities, PNGuraContent.ChainState); abilities.GrantState(nextFourId); }
        if (wave.Current == 0) abilities.GrantState(exhaustedId);
    }

    // Reads work on the owner's guess too (a replica); the states are only written through the collection's own grant, which a guess may do.
    private static bool IsOn(PNAbilityCollection abilities, EveId id) => GuraResources.IsOn(abilities, id);

    // `skill.aimReach` of the strike's own data, else the slot's reach.
    private static float AimReach(object strikeData, float otherwise)
    {
        if (!(PNSkillData.Parse(strikeData).Skill is JObject skill) || skill["aimReach"] == null) return otherwise;
        double value = PNBuffContentBatch.Number(skill, "aimReach");
        if (!(value > 0d && value <= 50d)) throw new FormatException("skill.aimReach must be in (0, 50].");
        return (float)value;
    }
    private PNStat Nearest(float within)
    {
#if UNITY_5_3_OR_NEWER
        return PNAutoTarget.For(stat).Resolve(within, stat.TargetLayers.Mask, PNTargetRule.Autotarget(PNTargetMode.Nearest));
#else
        return null;
#endif
    }
    private Vector3 AimAt(PNStat target)
    {
#if UNITY_5_3_OR_NEWER
        var self = context.Skill.transform.position;
        if (target != null) { var toward = target.transform.position - self; toward.y = 0; if (toward.sqrMagnitude > 1e-6f) return toward.normalized; }
        var move = context.Skill.GetComponent<PNMove>(); var last = move != null ? move.LastMoveDirection : Vector2.right;
        return last.sqrMagnitude < 1e-6f ? Vector3.right : new Vector3(last.x, 0f, last.y).normalized;
#else
        return Vector3.right;
#endif
    }

    public override void Advance(float delta)
    {
        if (!casting || action == null) return;
        // The strike's clock is attack speed (a normal attack): the registered speed stat, 100 = normal.
        double speed = paced && context.Skill.CurrentInvocation?.Metadata.AffectedByAttackSpeed == true && stat != null ? Math.Max(0d, stat.Evaluate(PNContentIds.AttackSpeed) / 100d) : 1d;
        bool done = false;
        try
        {
            using var frame = context.Skill.BeginActionExecutionFrame(delta);
            if (speed == 0d || delta == 0f) { frame.Hold(actionContext); done = action.AdvanceAuxiliary(0f); }
            else frame.Advance(actionContext, delta * (float)speed, speed, step => done = action.AdvanceAuxiliary(step));
        }
        catch { try { action.Cancel(actionContext); } catch { } Finish(true); throw; }
        if (!done) return;
        try { action.Exit(actionContext); } finally { Finish(false); }
    }

    public override bool CanBeCutByDash(float slack) => casting && action is IPNDashCuttableAction cut && cut.CanCutForDash(slack);

    // Cancelled by the binding layer (an interruption, death, a changed binding, the body motion lost): the strike is taken back.
    public override void Cancel()
    {
        if (!casting) return;
        Cancels++;
        try { action?.Cancel(actionContext); } finally { DisposeAction(); casting = false; }
    }
    private void Finish(bool cancelled)
    {
        var owner = casting; DisposeAction(); casting = false;
        if (owner) context.Complete(cancelled);
    }
    private void DisposeAction() { try { action?.Dispose(); } finally { action = null; actionContext = null; } }
    public override void Dispose() { DisposeAction(); casting = false; }
}
