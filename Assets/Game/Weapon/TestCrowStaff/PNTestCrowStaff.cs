using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Checks only (stage `test`): a staff that calls crows and turns its holder into one (Docs/SandboxControlsPlan.md, SC2c), built the way a weapon with a form is built: every button asks one flag, the State
//     `project_n:test_crow_form` of the moveset's own entry, when it is pressed. Calm: button 1 calls a crow (the data says how many may live), button 2 turns into a crow, 3 and 4 do nothing. As a crow each
//     button has its own strike. The crows live as long as the staff is held; the form and the crows do not touch each other. When it is really used it will be reworked.
// VI: Chỉ để kiểm: gậy gọi quạ và hóa quạ. Nút nào cũng hỏi một cờ lúc bấm. Cất gậy thì quạ mất; hóa quạ không làm mất quạ. Dùng thật thì làm lại.
public static class PNTestCrowStaff
{
    public static readonly EveId Item = EveId.Parse("project_n:test_crow_staff"), Moveset = EveId.Parse("project_n:test_crow_staff_moveset"), Form = EveId.Parse("project_n:test_crow_form");
    public static readonly EveId FormReady = EveId.Parse("project_n:test_crow_ready"), Call = EveId.Parse("project_n:test_crow_call"), Peck = EveId.Parse("project_n:test_crow_peck"), Crow = EveId.Parse("project_n:test_crow");

    public static void Register(EveRegistryHub hub)
    {
        var behaviors = hub.Get<PNSkillBehaviorDefinition>();
        void Button(string name, Func<PNSkillBehaviorContext, PNSkillBehavior> create, params string[] fields)
        {
            var id = EveId.Parse("project_n:" + name);
            behaviors.Register(new PNSkillBehaviorDefinition(id, id, create, (data, h) => PNTestCrowButton.Validate(data, fields), PNTestCrowButton.ValidateReferences));
        }
        Button("test_crow_call", c => new PNTestCrowCall(c), "strikeId", "calmId");
        Button("test_crow_turn", c => new PNTestCrowTurn(c), "strikeId", "calmId", "readyId");
        Button("test_crow_strike", c => new PNTestCrowButton(c), "strikeId");
        hub.HeldMovesetTypes().Register(new PNHeldMovesetTypeDefinition(Moveset, c => new PNTestCrowMoveset(c), "Checks only: takes its crows along when it is put away."));
        // The crow's own skill: one slow shot, read from the crow's inherited stats. Unity builds only, like every projectile Action.
#if UNITY_5_3_OR_NEWER
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(Peck, JObject.Parse(@"{
          'categoryIds':['base:attack'],'affectedByAttackSpeed':false,'skill':{},
          'action':{'id':'project_n:projectile_action','start':{},'perform':{'operationId':'base:create_projectile','data':{
            'projectileId':'project_n:eve2_pet_shot','input':{},'count':1,'spread':0,
            'damage':{'value':{'amount':20,'statId':'base:attack_power'},'canCrit':false,'tags':['base:magic','project_n:summon_damage']}}},'exit':{},'cancel':{}}}")));
#endif
    }
    // The group the staff's crows are counted in, as the calling skill's data names it.
    public static string GroupOf(EveRegistryHub hub) => PNCreateSummonSettings.Parse(((JObject)hub.Skills.GetEffective(Call).Data)["action"]["perform"]["data"]).Group;
}

// One button of the staff: a strike as a crow, `Calm` otherwise. By itself (buttons 3 and 4) it does nothing while calm.
public class PNTestCrowButton : PNHeldActionBehavior
{
    private readonly EveId strikeId;
    // Evidence for checks: the strikes the authority made, by skill.
    public static readonly System.Collections.Generic.Dictionary<EveId, int> Strikes = new System.Collections.Generic.Dictionary<EveId, int>();
    public PNTestCrowButton(PNSkillBehaviorContext context) : base(context) => strikeId = Read("strikeId");
    protected EveId Read(string field) => EveId.Parse(PNBuffContentBatch.String(PNBuffContentBatch.Object(context.Profile.Data), field));

    internal static void Validate(JToken data, string[] fields)
    {
        var obj = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(obj, fields);
        foreach (var field in fields) EveId.Parse(PNBuffContentBatch.String(obj, field));
    }
    internal static void ValidateReferences(PNContentReferenceContext context, JToken data)
    {
        var obj = PNBuffContentBatch.Object(data);
        foreach (var field in new[] { "strikeId", "calmId" }) if (obj[field] != null) context.Require<EveSkillDefinition>(obj[field], field);
    }

    public override void Input(PNSkillInputEvent input)
    {
        bool press = input.Phase == PNSkillInputPhase.Started && input.Interaction == PNSkillInteraction.Tap, held = input.Phase == PNSkillInputPhase.Performed && input.Interaction == PNSkillInteraction.Repeat;
        if (input.Borrowed || !press && !held) return;
        if (context.Abilities.IsActive(PNTestCrowStaff.Form)) Strike();
        // Holding the button strikes on; it does not call crow after crow.
        else if (press) Calm();
    }
    protected virtual void Calm() { }
    private void Strike() => Cast(context.TryBegin, () =>
    {
        int yaw = context.Skill.CurrentInvocation.Choose<int>(PNHeldStrikeBehavior.DecisionPoint, () => PNHeldStrikeBehavior.Aim(context.Skill, 6f), value => value >= 0 && value < 360);
        if (StartAction(strikeId, PNHeldStrikeBehavior.Direction(yaw), true).Mode == PNSkillMode.Authority) Strikes[strikeId] = (Strikes.TryGetValue(strikeId, out int n) ? n : 0) + 1;
    });
}

// Button 1 while calm: one crow for one press.
public sealed class PNTestCrowCall : PNTestCrowButton
{
    private readonly EveId callId;
    public PNTestCrowCall(PNSkillBehaviorContext context) : base(context) => callId = Read("calmId");
    protected override void Calm() => Cast(context.TryBegin, () => StartAction(callId, Vector3.right, false));
}

// Button 2 while calm: spends the form's cooldown and starts the form.
public sealed class PNTestCrowTurn : PNTestCrowButton
{
    private readonly EveId turnId, readyId;
    public PNTestCrowTurn(PNSkillBehaviorContext context) : base(context) { turnId = Read("calmId"); readyId = Read("readyId"); }
    protected override void Calm()
    {
        var ready = context.Abilities.GetCooldown(readyId);
        if (!ready.CanConsume()) return;
        Cast(context.TryBegin, () =>
        {
            if (!ready.TryConsume()) throw new InvalidOperationException("The form was spent during its own cast.");
            StartAction(turnId, Vector3.right, false);
            context.Abilities.GrantState(PNTestCrowStaff.Form);
        });
    }
}

// What the staff does as a whole: its crows go with it. The form needs no code: a State of the moveset ends when the item is put away.
public sealed class PNTestCrowMoveset : PNHeldMoveset
{
    public PNTestCrowMoveset(PNHeldMovesetContext context) : base(context) { }
    public override void Exit(PNHeldExit reason)
    {
#if UNITY_5_3_OR_NEWER
        var identity = Context.Skill.GetComponent<EveEntityIdentity>(); string group = PNTestCrowStaff.GroupOf(Context.Registry);
        foreach (var summon in PNSummons.Of(identity.Id)) if (summon.Group == group) summon.Retire();
#endif
    }
}
