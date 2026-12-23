using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: One use of the item in the hand (Docs/SandboxControlsPlan.md 6): placing a thing, laying a ground, giving a ground another shape, drinking, putting on. One Action for all of them, because an item's own part
//     says what happens and how long it takes: the use takes effect once, `Time` seconds in, and the next one can begin after `Time + After`, or `atLeast` (the skill's payload) when that is longer. What it does
//     is asked of PNItemUseService, which lets only the authority do anything; a refused use ends at once, so the button can be pressed again. It hits nobody and declares no
//     tags; what a skill's effects do beside it (a thrown thing) carries its own.
// VI: Một lần dùng món trên tay: đặt vật, lát nền, đổi hình nền, uống, mặc. Có tác dụng đúng một lần sau `Time` giây; bị từ chối thì kết thúc ngay. Không gây sát thương nên không khai tag.
public sealed class PNHandUse
{
    // What was chosen: the slot, and for something placed where and how.
    public PNPlaceRequest Request { get; }
    public float Time { get; }
    public float After { get; }
    // This use began so much later than it could have (a held button is asked in steps): it is over that much sooner, and the rhythm of a held button is the item's.
    public float Late { get; }
    // Above 0: the item is not used the way its own part says; it only gives this many of its stack (a thing that is thrown: the rest is the skill's effects).
    public int Spend { get; }
    // How long the whole use lasts, known once the Action has started.
    public float Length { get; internal set; }
    public PNHandUse(PNPlaceRequest request, float time, float after, float late = 0f, int spend = 0) { Request = request; Time = time; After = after; Late = late; Spend = spend; }
}
// An Action that uses the item in the hand; its behavior gives it the use before it starts.
public interface IPNHandItemAction { void Use(PNHandUse use); }

public sealed class PNHandItemAction : PNSkillAction, IPNHandItemAction
{
    public static readonly EveId Id = EveId.Parse("project_n:hand_item_action");
    public static void Validate(PNSkillActionData data, EveRegistryHub hub)
    {
        var p = PNBuffContentBatch.Object(data.Perform); PNBuffContentBatch.Fields(p, "atLeast");
        double least = PNBuffContentBatch.Number(p, "atLeast"); if (!(least > 0d && least <= PNItemUseLimits.MaxTime)) throw new FormatException("hand item atLeast is above 0 and at most " + PNItemUseLimits.MaxTime + " seconds.");
        if (data.PerformTags.Count != 0) throw new FormatException("Using an item hits nobody: hand_item_action takes no tags.");
    }
    private PNHandUse use;
    public void Use(PNHandUse value) { if (use != null) throw new InvalidOperationException("A use is given once."); use = value ?? throw new ArgumentNullException(nameof(value)); }

#if UNITY_5_3_OR_NEWER
    private PNSkillActionContext context;
    private float age;
    private bool done, refused, ended;
    public override bool HasAuxiliaryTimeline => true;
    public override void Start(PNSkillActionContext c)
    {
        if (context != null || ended) throw new InvalidOperationException("Fresh cast required");
        if (use == null) throw new InvalidOperationException("The use of an item needs the item (IPNHandItemAction.Use) before it starts.");
        Validate(c.Data.Action, c.Registry);
        use.Length = Math.Max(((JObject)c.Data.Action.Perform)["atLeast"].Value<float>(), use.Time + use.After);
        context = c; c.BeginAction();
    }
    public override void Perform(PNSkillActionContext c) { if (use.Time <= 0f) Act(); }
    public override bool AdvanceAuxiliary(float dt)
    {
        if (ended) return true;
        age += dt;
        if (!done && age >= use.Time) Act();
        return refused || age >= use.Length - use.Late;
    }
    private void Act() { done = true; refused = !PNItemUseService.UseHeld(context, use.Request, use.Spend); }
    public override void Exit(PNSkillActionContext c) { try { c.CompleteAction(); } finally { Dispose(); } }
    public override void Cancel(PNSkillActionContext c) { try { c.CancelEffects(); } finally { Dispose(); } }
    public override void Dispose() { ended = true; context = null; }
#else
    // Standalone validates the registered payload; the use itself runs in the native checks.
    public override void Start(PNSkillActionContext c) { Validate(c.Data.Action, c.Registry); }
    public override void Perform(PNSkillActionContext c) { }
    public override void Exit(PNSkillActionContext c) { }
    public override void Cancel(PNSkillActionContext c) { }
#endif
}
