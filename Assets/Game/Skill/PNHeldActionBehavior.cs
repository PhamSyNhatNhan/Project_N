using System;
using EveEngine;
using UnityEngine;

// EN: What the buttons of held things have in common (Docs/SandboxControlsPlan.md 5): one cast that runs one registered Action to its end, on the body's clock, with attack speed when the skill declares it, and
//     that leaves nothing behind when it is cut at any moment. A subclass says when to cast (`Input`), what it chooses inside the cast, and which Action it starts. It has no network code.
// VI: Phần chung của nút món cầm: một chiêu chạy một Action tới hết, cắt lúc nào cũng sạch. Lớp con nói khi nào ra chiêu, chọn gì trong chiêu và chạy Action nào.
public abstract class PNHeldActionBehavior : PNSkillBehavior
{
    protected readonly PNSkillBehaviorContext context;
    private PNSkillAction action; private PNSkillActionContext actionContext;
    protected bool Casting { get; private set; }

    protected PNHeldActionBehavior(PNSkillBehaviorContext context) => this.context = context ?? throw new ArgumentNullException(nameof(context));

    // One cast: `begin` begins it (context.TryBegin, or TryBeginWith a choice), `run` makes its choices and calls StartAction once. False when it did not begin. A `run` that throws takes the cast down with it.
    protected bool Cast(Func<bool> begin, Action run)
    {
        if (Casting || !begin()) return false;
        Casting = true; bool failed = true;
        try { run(); if (action == null) throw new InvalidOperationException("A held cast starts one Action."); failed = false; return true; }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
    }
    // `prepare` gives the Action what it needs before it starts; `face` turns the body toward the direction; `target` is whom the cast is for from the start (a drink: the body itself), null = it finds its own.
    protected PNSkillActionContext StartAction(EveId actionDataId, Vector3 direction, bool face, Action<PNSkillAction> prepare = null, PNStat target = null)
    {
        action = context.CreateAction(actionDataId, out actionContext, target == null ? Array.Empty<PNStat>() : new[] { target }, direction);
        (action as IPNSkillMotionAction)?.BindMovementOwner(() => context.Skill.CancelBindingExecution());
        prepare?.Invoke(action);
        if (face) context.Skill.GetComponent<PNPlayerMove>()?.FaceSkillDirection(new Vector2(direction.x, direction.z));
        action.Start(actionContext); action.Perform(actionContext);
        context.Commit(null, direction);
        return actionContext;
    }

    public override void Advance(float delta)
    {
        if (!Casting || action == null) return;
        bool done = false;
        try
        {
            // Attack speed, when the skill declares `affectedByAttackSpeed`.
            float speed = context.Skill.ExecutionSpeed;
            using var frame = context.Skill.BeginActionExecutionFrame(delta);
            if (delta == 0f || speed <= 0f) { frame.Hold(actionContext); done = action.AdvanceAuxiliary(0f); }
            else frame.Advance(actionContext, delta * speed, speed, step => done = action.AdvanceAuxiliary(step));
        }
        catch { try { action.Cancel(actionContext); } catch { } Finish(true); throw; }
        if (!done) return;
        bool failed = true;
        try { action.Exit(actionContext); failed = false; }
        finally { if (failed) { try { action?.Cancel(actionContext); } catch { } Finish(true); } }
        Finish(false);
    }
    public override void Cancel()
    {
        if (!Casting) return;
        try { action?.Cancel(actionContext); } finally { DisposeAction(); Casting = false; }
    }
    private void Finish(bool cancelled) { var owner = Casting; DisposeAction(); Casting = false; if (owner) context.Complete(cancelled); }
    private void DisposeAction() { try { action?.Dispose(); } finally { action = null; actionContext = null; } }
    public override void Dispose() { DisposeAction(); Casting = false; }
}
