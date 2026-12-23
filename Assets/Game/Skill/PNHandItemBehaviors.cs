using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The buttons of things that are placed, laid, shaped, drunk or put on (Docs/SandboxControlsPlan.md 6), written like any other held behavior. What an item does and how long it takes is in its own part, so all
//     of them share these few behaviors, the Action `project_n:hand_item_action` and their movesets (BaseContent/movesets/hand_items.json).
//       `project_n:hand_place`   one place per press; held, one more wherever the pointer goes, in the item's own rhythm. With a hammer: the next shape.
//       `project_n:hand_shape`   held: the ring of shapes stands around the pointer; letting go gives the ground the shape pointed at.
//       `project_n:hand_choice`  {change: turn | style}: only changes what the next place will be; no cast.
//       `project_n:hand_use`     drinks or puts on, once per press.
//     The place is the choice of the owner's machine (`hand_spot`): with nothing there to choose no cast begins on any machine (PNSkillBeginChoice.TryBeginWith). The host judges the place when the use takes effect.
// VI: Các nút của đồ đặt, vật liệu nền, búa, thuốc và đồ mặc, viết như mọi hành vi của món cầm. Vật phẩm tự nói nó làm gì và lâu bao nhiêu. Chỗ đặt là lựa chọn của máy người chơi; không có gì để chọn thì không
//     máy nào ra chiêu; máy chủ xét lại lúc có tác dụng.
public abstract class PNHandUseBase : PNHeldActionBehavior
{
    public const string SpotPoint = "hand_spot", ShapePoint = "hand_shape";
    private readonly EveId actionId;
    // Evidence for checks: the uses the authority began.
    public static int Begun { get; private set; }

    protected PNHandUseBase(PNSkillBehaviorContext context) : base(context) => actionId = EveId.Parse(PNBuffContentBatch.String(PNBuffContentBatch.Object(context.Profile.Data), "actionDataId"));
    public static void Validate(JToken data, EveRegistryHub hub) { var o = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(o, "actionDataId"); EveId.Parse(PNBuffContentBatch.String(o, "actionDataId")); }

    protected PNPlayerSkill Body => context.Skill as PNPlayerSkill;
    protected static bool IsPress(PNSkillInputEvent input) => !input.Borrowed && input.Phase == PNSkillInputPhase.Started && input.Interaction == PNSkillInteraction.Tap;

    // Begins one use of the item in the hand if `choose` finds something to do; `late` as in PNHandUse. The use as it runs, or null.
    protected PNHandUse Use(Func<PNPlaceRequest?> choose, Func<float> late = null)
    {
#if UNITY_5_3_OR_NEWER
        if (Body == null || !PNHandPlacing.InHand(Body, out var entry, out _)) return null;
        PNTimedItemPart part = null; foreach (var own in entry.PartsOf<PNTimedItemPart>()) if (!(own is PNEquipItemPart)) { part = own; break; }
        string text = null, shape = null; PNHandUse use = null;
        bool began = Cast(() => context.TryBeginWith(SpotPoint, () => { var chosen = choose(); shape = chosen?.EncodeShape(); return chosen?.Encode(); }, value => PNPlaceRequest.TryDecode(value, out _), out text), () =>
        {
            if (part is PNShapeHammerItemPart) { var own = shape; shape = context.Skill.CurrentInvocation.Choose<string>(ShapePoint, () => own, otherwise: () => null); }
            if (!PNPlaceRequest.TryDecode(text, shape, out var request)) PNPlaceRequest.TryDecode(text, out request);
            // A drink has no pause of its own: what keeps it from the next one is the Ability it leaves.
            use = new PNHandUse(request, part?.Time ?? 0f, part == null || part is PNUsableItemPart ? 0f : part.Cooldown, late?.Invoke() ?? 0f);
            var cast = StartAction(actionId, Vector3.right, false, action => (action as IPNHandItemAction ?? throw new InvalidOperationException("The Action does not use an item (IPNHandItemAction).")).Use(use), part is PNUsableItemPart ? Body.GetComponent<PNStat>() : null);
            if (cast.Mode == PNSkillMode.Authority) Begun++;
        });
        return began ? use : null;
#else
        return null;
#endif
    }
}

public sealed class PNHandPlaceBehavior : PNHandUseBase
{
    public static readonly EveId Id = EveId.Parse("project_n:hand_place");
    // A held button is asked again in steps. As long as it begins within one step (and a frame) of the moment it could have, the lost time is given back (PNHandUse.Late).
    private const float FrameSlack = 1f / 30f;
    private readonly float step;
    // The place this press put something on last, so that a resting pointer does not ask for it again; when the next one can begin.
    private string last; private double due = double.NegativeInfinity;
    public PNHandPlaceBehavior(PNSkillBehaviorContext context) : base(context) => step = (context.Profile.Input?.RepeatInterval ?? 0f) + FrameSlack;

    public override void Input(PNSkillInputEvent input)
    {
        if (input.Borrowed) return;
        bool held = input.Interaction == PNSkillInteraction.Repeat && input.Phase == PNSkillInputPhase.Performed;
        if (IsPress(input)) { last = null; due = double.NegativeInfinity; Place(false); }
        else if (held) Place(true);
    }
    private void Place(bool held)
    {
#if UNITY_5_3_OR_NEWER
        if (Casting || Body == null) return;
        string key = null; float late = 0f;
        var use = Use(() =>
        {
            var spot = PNHandPlacing.Aim(Body);
            if (spot == null || !spot.Allowed) { if (!held) Body.Choice.Refuse(); return null; }
            if (held && spot.Key == last) return null;
            key = spot.Key; return spot.Request;
        }, () => { double lag = Body.BodyTime - due; return late = held && lag > 0d && lag <= step ? (float)lag : 0f; });
        if (use == null) return;
        last = key; due = Body.BodyTime - late + use.Length;
        PNHandPlacing.AnyStyle(Body, context.Skill.CurrentInvocation?.Random ?? new PNSkillRandom(0));
#endif
    }
}

public sealed class PNHandShapeBehavior : PNHandUseBase
{
    public static readonly EveId Id = EveId.Parse("project_n:hand_shape");
    private PNPlaceRequest at;
    public PNHandShapeBehavior(PNSkillBehaviorContext context) : base(context) { }
    public override void Input(PNSkillInputEvent input)
    {
#if UNITY_5_3_OR_NEWER
        if (input.Borrowed || Body == null) return;
        var choice = Body.Choice;
        if (input.Phase == PNSkillInputPhase.Canceled) { choice.CloseRing(); return; }
        if (input.Phase == PNSkillInputPhase.Started)
        {
            var spot = PNHandPlacing.Aim(Body);
            if (spot == null || spot.Shapes.Count < 2) { choice.Refuse(); return; }
            at = spot.Request; choice.OpenRing(spot.Shapes, spot.ShapeNow); return;
        }
        var shapes = choice.Ring; int picked = choice.Picked; choice.CloseRing();
        Use(() => shapes == null || picked < 0 || picked >= shapes.Count ? (PNPlaceRequest?)null : new PNPlaceRequest(at.Slot, at.X, at.Z, shape: shapes[picked].Shape, variant: shapes[picked].Variant));
#endif
    }
}

public sealed class PNHandUseBehavior : PNHandUseBase
{
    public static readonly EveId Id = EveId.Parse("project_n:hand_use");
    public PNHandUseBehavior(PNSkillBehaviorContext context) : base(context) { }
    public override void Input(PNSkillInputEvent input)
    {
#if UNITY_5_3_OR_NEWER
        if (!IsPress(input) || Casting || Body == null) return;
        Use(() =>
        {
            if (!PNHandPlacing.InHand(Body, out var entry, out int slot)) return null;
            foreach (var part in entry.PartsOf<IPNAbilityItemPart>()) if (part.Ability.IsValid && Body.Abilities.IsActive(part.Ability)) { Body.Choice.Refuse(PNRefusalCodes.NotReady); return null; }
            return new PNPlaceRequest(slot);
        });
#endif
    }
}

public sealed class PNHandChoiceBehavior : PNSkillBehavior
{
    public static readonly EveId Id = EveId.Parse("project_n:hand_choice");
    private readonly PNSkillBehaviorContext context;
    private readonly bool turn;
    public PNHandChoiceBehavior(PNSkillBehaviorContext context) { this.context = context; turn = Turns(context.Profile.Data); }
    private static bool Turns(JToken data)
    {
        var o = PNBuffContentBatch.Object(data); PNBuffContentBatch.Fields(o, "change"); var change = PNBuffContentBatch.String(o, "change");
        return change == "turn" || (change == "style" ? false : throw new FormatException("hand_choice change is turn or style."));
    }
    public static void Validate(JToken data, EveRegistryHub hub) => Turns(data);
    public override void Input(PNSkillInputEvent input)
    {
#if UNITY_5_3_OR_NEWER
        if (input.Borrowed || input.Phase != PNSkillInputPhase.Started || input.Interaction != PNSkillInteraction.Tap || !(context.Skill is PNPlayerSkill body)) return;
        if (turn) PNHandPlacing.Turn(body); else PNHandPlacing.NextStyle(body);
#endif
    }
}
