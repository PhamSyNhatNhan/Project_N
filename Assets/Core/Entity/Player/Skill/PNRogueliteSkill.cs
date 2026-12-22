using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Interactions;

// EN: The roguelite controls of a player body: the five buttons Attack, Skill, Ultimate, Dash and Burst with the project's bindings, the shared Dash (PNPlayerDash.cs) and the overridable input hooks. Every
//     playable character's skill class derives from this one. A press goes to the slot's binding; the hooks run only for a slot without one.
// VI: Bộ nút roguelite: năm nút, Dash chung và các hook input. Lớp kỹ năng của mọi nhân vật kế thừa từ đây; skill cụ thể nối hook input với hook action.
public partial class PNRogueliteSkill : PNPlayerSkill
{
    [SerializeField] private PlayerSkillInputConfig attackInput = new PlayerSkillInputConfig();
    [SerializeField] private PlayerSkillInputConfig skillInput = new PlayerSkillInputConfig();
    [SerializeField] private PlayerSkillInputConfig ultiInput = new PlayerSkillInputConfig();
    [SerializeField] private PlayerSkillInputConfig dashInput = new PlayerSkillInputConfig();
    [SerializeField] private PlayerSkillInputConfig burstInput = new PlayerSkillInputConfig();
    protected PNPlayerSkillControls pc;
    public virtual PNPlayerSkillControls PC => pc;
    public virtual PlayerSkillInputConfig AttackInput => attackInput;
    public virtual PlayerSkillInputConfig SkillInput => skillInput;
    public virtual PlayerSkillInputConfig UltiInput => ultiInput;
    public virtual PlayerSkillInputConfig DashInput => dashInput;
    public virtual PlayerSkillInputConfig BurstInput => burstInput;

    private static readonly IReadOnlyList<EveId> ButtonSlots = PNSkillSlots.Player;
    public override IReadOnlyList<EveId> Slots => ButtonSlots;
    public override InputAction ActionOf(EveId slot)=>pc==null?null:slot==PNSkillSlots.Attack?pc.Controller.Attack:slot==PNSkillSlots.Skill?pc.Controller.Skill:slot==PNSkillSlots.Ultimate?pc.Controller.Ulti:slot==PNSkillSlots.Dash?pc.Controller.Dash:slot==PNSkillSlots.Burst?pc.Controller.Burst:null;
    protected override PlayerSkillInputConfig InputConfigOf(EveId slot)=>slot==PNSkillSlots.Attack?AttackInput:slot==PNSkillSlots.Skill?SkillInput:slot==PNSkillSlots.Ultimate?UltiInput:slot==PNSkillSlots.Dash?DashInput:BurstInput;
    protected override bool HasInput => pc != null;
    protected override void CreateInput()
    {
        DashInput.CanTap=true;DashInput.PressImmediately=true;DashInput.HoldMode=PlayerSkillHoldMode.None;
        pc = new PNPlayerSkillControls();
        Subscribe();
    }
    protected override void DisposeInput() { Unsubscribe();pc.Dispose();pc=null; }

    // EN: A press is only the skill's if it STARTED while input was allowed: the legacy hooks run for Started/Performed/Canceled of an interaction only when its Started was accepted (the binding path keeps
    //     its own gesture record). Actions stay armed while a switch is off, so a press made under a block still produces Started/Performed/Canceled events; without this a hold or repeat that began under
    //     the block would fire when the block lifts, and a Canceled hook would run cleanup for something that never started.
    // VI: Một lần nhấn chỉ thuộc về skill nếu BẮT ĐẦU lúc được phép nhập: hook cũ chỉ chạy khi Started đã được nhận.
    private readonly bool[] acceptedStart = new bool[5 * 4];
    private static int InteractionKind(InputAction.CallbackContext ctx)
        => ctx.interaction is HoldInteraction ? 1 : ctx.interaction is SlowTapInteraction ? 2 : ctx.interaction is PNRepeatInteraction ? 3 : 0;
    private bool AcceptStarted(int slot, InputAction.CallbackContext ctx)
    {
        bool ok = CanInput && isActiveAndEnabled && IsSlotOpen(PNSkillSlots.Player[slot]);
        acceptedStart[slot * 4 + InteractionKind(ctx)] = ok;
        return ok;
    }
    private bool AcceptPerformed(int slot, InputAction.CallbackContext ctx) => CanInput && isActiveAndEnabled && acceptedStart[slot * 4 + InteractionKind(ctx)];
    private bool AcceptCanceled(int slot, InputAction.CallbackContext ctx)
    {
        int index = slot * 4 + InteractionKind(ctx); bool was = acceptedStart[index]; acceptedStart[index] = false; return was;
    }
    private void Subscribe()
    {
        pc.Controller.Attack.started += StartedAttack;
        pc.Controller.Attack.performed += PerformedAttack;
        pc.Controller.Attack.canceled += CanceledAttack;
        pc.Controller.Skill.started += StartedSkill;
        pc.Controller.Skill.performed += PerformedSkill;
        pc.Controller.Skill.canceled += CanceledSkill;
        pc.Controller.Ulti.started += StartedUlti;
        pc.Controller.Ulti.performed += PerformedUlti;
        pc.Controller.Ulti.canceled += CanceledUlti;
        pc.Controller.Dash.started += StartedDash;
        pc.Controller.Dash.performed += PerformedDash;
        pc.Controller.Dash.canceled += CanceledDash;
        pc.Controller.Burst.started += StartedBurst;
        pc.Controller.Burst.performed += PerformedBurst;
        pc.Controller.Burst.canceled += CanceledBurst;
    }
    private void Unsubscribe()
    {
        pc.Controller.Attack.started -= StartedAttack;
        pc.Controller.Attack.performed -= PerformedAttack;
        pc.Controller.Attack.canceled -= CanceledAttack;
        pc.Controller.Skill.started -= StartedSkill;
        pc.Controller.Skill.performed -= PerformedSkill;
        pc.Controller.Skill.canceled -= CanceledSkill;
        pc.Controller.Ulti.started -= StartedUlti;
        pc.Controller.Ulti.performed -= PerformedUlti;
        pc.Controller.Ulti.canceled -= CanceledUlti;
        pc.Controller.Dash.started -= StartedDash;
        pc.Controller.Dash.performed -= PerformedDash;
        pc.Controller.Dash.canceled -= CanceledDash;
        pc.Controller.Burst.started -= StartedBurst;
        pc.Controller.Burst.performed -= PerformedBurst;
        pc.Controller.Burst.canceled -= CanceledBurst;
    }
    protected virtual void StartedAttack(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Attack, ctx, PNSkillInputPhase.Started)) return;
        if (!AcceptStarted(0, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { StartTapAttack(); }
        else if (ctx.interaction is HoldInteraction)
        { StartHoldAttack(); }
        else if (ctx.interaction is SlowTapInteraction)
        { StartSlowTapAttack(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { StartRepeatAttack(); }
    }
    protected virtual void PerformedAttack(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Attack, ctx, PNSkillInputPhase.Performed)) return;
        if (!AcceptPerformed(0, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { EnterTapAttack(); TapAttack(); ExitTapAttack(); }
        else if (ctx.interaction is HoldInteraction)
        { EnterHoldAttack(); HoldAttack(); ExitHoldAttack(); }
        else if (ctx.interaction is SlowTapInteraction)
        { EnterSlowTapAttack(); SlowTapAttack(); ExitSlowTapAttack(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { RepeatAttack(); }
    }
    protected virtual void CanceledAttack(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Attack, ctx, PNSkillInputPhase.Canceled)) return;
        if (!AcceptCanceled(0, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { CanceledTapAttack(); }
        else if (ctx.interaction is HoldInteraction)
        { CanceledHoldAttack(); }
        else if (ctx.interaction is SlowTapInteraction)
        { CanceledSlowTapAttack(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { CanceledRepeatAttack(); }
    }
    protected virtual void StartTapAttack() { }
    protected virtual void TapAttack() { }
    protected virtual void CanceledTapAttack() { }
    protected virtual void EnterTapAttack() { }
    protected virtual void ExitTapAttack() { }
    protected virtual void StartHoldAttack() { }
    protected virtual void HoldAttack() { }
    protected virtual void CanceledHoldAttack() { }
    protected virtual void EnterHoldAttack() { }
    protected virtual void ExitHoldAttack() { }
    protected virtual void StartSlowTapAttack() { }
    protected virtual void SlowTapAttack() { }
    protected virtual void CanceledSlowTapAttack() { }
    protected virtual void EnterSlowTapAttack() { }
    protected virtual void ExitSlowTapAttack() { }
    protected virtual void StartRepeatAttack() { }
    protected virtual void RepeatAttack() { }
    protected virtual void CanceledRepeatAttack() { }
    protected virtual void StartedSkill(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Skill, ctx, PNSkillInputPhase.Started)) return;
        if (!AcceptStarted(1, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { StartTapSkill(); }
        else if (ctx.interaction is HoldInteraction)
        { StartHoldSkill(); }
        else if (ctx.interaction is SlowTapInteraction)
        { StartSlowTapSkill(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { StartRepeatSkill(); }
    }
    protected virtual void PerformedSkill(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Skill, ctx, PNSkillInputPhase.Performed)) return;
        if (!AcceptPerformed(1, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { EnterTapSkill(); TapSkill(); ExitTapSkill(); }
        else if (ctx.interaction is HoldInteraction)
        { EnterHoldSkill(); HoldSkill(); ExitHoldSkill(); }
        else if (ctx.interaction is SlowTapInteraction)
        { EnterSlowTapSkill(); SlowTapSkill(); ExitSlowTapSkill(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { RepeatSkill(); }
    }
    protected virtual void CanceledSkill(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Skill, ctx, PNSkillInputPhase.Canceled)) return;
        if (!AcceptCanceled(1, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { CanceledTapSkill(); }
        else if (ctx.interaction is HoldInteraction)
        { CanceledHoldSkill(); }
        else if (ctx.interaction is SlowTapInteraction)
        { CanceledSlowTapSkill(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { CanceledRepeatSkill(); }
    }
    protected virtual void StartTapSkill() { }
    protected virtual void TapSkill() { }
    protected virtual void CanceledTapSkill() { }
    protected virtual void EnterTapSkill() { }
    protected virtual void ExitTapSkill() { }
    protected virtual void StartHoldSkill() { }
    protected virtual void HoldSkill() { }
    protected virtual void CanceledHoldSkill() { }
    protected virtual void EnterHoldSkill() { }
    protected virtual void ExitHoldSkill() { }
    protected virtual void StartSlowTapSkill() { }
    protected virtual void SlowTapSkill() { }
    protected virtual void CanceledSlowTapSkill() { }
    protected virtual void EnterSlowTapSkill() { }
    protected virtual void ExitSlowTapSkill() { }
    protected virtual void StartRepeatSkill() { }
    protected virtual void RepeatSkill() { }
    protected virtual void CanceledRepeatSkill() { }
    protected virtual void StartedUlti(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Ultimate, ctx, PNSkillInputPhase.Started)) return;
        if (!AcceptStarted(2, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { StartTapUlti(); }
        else if (ctx.interaction is HoldInteraction)
        { StartHoldUlti(); }
        else if (ctx.interaction is SlowTapInteraction)
        { StartSlowTapUlti(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { StartRepeatUlti(); }
    }
    protected virtual void PerformedUlti(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Ultimate, ctx, PNSkillInputPhase.Performed)) return;
        if (!AcceptPerformed(2, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { EnterTapUlti(); TapUlti(); ExitTapUlti(); }
        else if (ctx.interaction is HoldInteraction)
        { EnterHoldUlti(); HoldUlti(); ExitHoldUlti(); }
        else if (ctx.interaction is SlowTapInteraction)
        { EnterSlowTapUlti(); SlowTapUlti(); ExitSlowTapUlti(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { RepeatUlti(); }
    }
    protected virtual void CanceledUlti(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Ultimate, ctx, PNSkillInputPhase.Canceled)) return;
        if (!AcceptCanceled(2, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { CanceledTapUlti(); }
        else if (ctx.interaction is HoldInteraction)
        { CanceledHoldUlti(); }
        else if (ctx.interaction is SlowTapInteraction)
        { CanceledSlowTapUlti(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { CanceledRepeatUlti(); }
    }
    protected virtual void StartTapUlti() { }
    protected virtual void TapUlti() { }
    protected virtual void CanceledTapUlti() { }
    protected virtual void EnterTapUlti() { }
    protected virtual void ExitTapUlti() { }
    protected virtual void StartHoldUlti() { }
    protected virtual void HoldUlti() { }
    protected virtual void CanceledHoldUlti() { }
    protected virtual void EnterHoldUlti() { }
    protected virtual void ExitHoldUlti() { }
    protected virtual void StartSlowTapUlti() { }
    protected virtual void SlowTapUlti() { }
    protected virtual void CanceledSlowTapUlti() { }
    protected virtual void EnterSlowTapUlti() { }
    protected virtual void ExitSlowTapUlti() { }
    protected virtual void StartRepeatUlti() { }
    protected virtual void RepeatUlti() { }
    protected virtual void CanceledRepeatUlti() { }
    protected virtual void StartedDash(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Dash, ctx, PNSkillInputPhase.Started)) return;
        if (!AcceptStarted(3, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { StartTapDash(); }
        else if (ctx.interaction is HoldInteraction)
        { StartHoldDash(); }
        else if (ctx.interaction is SlowTapInteraction)
        { StartSlowTapDash(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { StartRepeatDash(); }
    }
    protected virtual void PerformedDash(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Dash, ctx, PNSkillInputPhase.Performed)) return;
        if (!AcceptPerformed(3, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { EnterTapDash(); TapDash(); ExitTapDash(); }
        else if (ctx.interaction is HoldInteraction)
        { EnterHoldDash(); HoldDash(); ExitHoldDash(); }
        else if (ctx.interaction is SlowTapInteraction)
        { EnterSlowTapDash(); SlowTapDash(); ExitSlowTapDash(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { RepeatDash(); }
    }
    protected virtual void CanceledDash(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Dash, ctx, PNSkillInputPhase.Canceled)) return;
        if (!AcceptCanceled(3, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { CanceledTapDash(); }
        else if (ctx.interaction is HoldInteraction)
        { CanceledHoldDash(); }
        else if (ctx.interaction is SlowTapInteraction)
        { CanceledSlowTapDash(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { CanceledRepeatDash(); }
    }
    protected virtual void StartTapDash() { }
    protected virtual void TapDash() => TryDash();
    protected virtual void CanceledTapDash() { }
    protected virtual void EnterTapDash() { }
    protected virtual void ExitTapDash() { }
    protected virtual void StartHoldDash() { }
    protected virtual void HoldDash() { }
    protected virtual void CanceledHoldDash() { }
    protected virtual void EnterHoldDash() { }
    protected virtual void ExitHoldDash() { }
    protected virtual void StartSlowTapDash() { }
    protected virtual void SlowTapDash() { }
    protected virtual void CanceledSlowTapDash() { }
    protected virtual void EnterSlowTapDash() { }
    protected virtual void ExitSlowTapDash() { }
    protected virtual void StartRepeatDash() { }
    protected virtual void RepeatDash() { }
    protected virtual void CanceledRepeatDash() { }
    protected virtual void StartedBurst(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Burst, ctx, PNSkillInputPhase.Started)) return;
        if (!AcceptStarted(4, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { StartTapBurst(); }
        else if (ctx.interaction is HoldInteraction)
        { StartHoldBurst(); }
        else if (ctx.interaction is SlowTapInteraction)
        { StartSlowTapBurst(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { StartRepeatBurst(); }
    }
    protected virtual void PerformedBurst(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Burst, ctx, PNSkillInputPhase.Performed)) return;
        if (!AcceptPerformed(4, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { EnterTapBurst(); TapBurst(); ExitTapBurst(); }
        else if (ctx.interaction is HoldInteraction)
        { EnterHoldBurst(); HoldBurst(); ExitHoldBurst(); }
        else if (ctx.interaction is SlowTapInteraction)
        { EnterSlowTapBurst(); SlowTapBurst(); ExitSlowTapBurst(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { RepeatBurst(); }
    }
    protected virtual void CanceledBurst(InputAction.CallbackContext ctx)
    {
        if (RouteBindingInput(PNSkillSlots.Burst, ctx, PNSkillInputPhase.Canceled)) return;
        if (!AcceptCanceled(4, ctx)) return;
        if (ctx.interaction is TapInteraction || ctx.interaction is PressInteraction)
        { CanceledTapBurst(); }
        else if (ctx.interaction is HoldInteraction)
        { CanceledHoldBurst(); }
        else if (ctx.interaction is SlowTapInteraction)
        { CanceledSlowTapBurst(); }
        else if (ctx.interaction is PNRepeatInteraction)
        { CanceledRepeatBurst(); }
    }
    protected virtual void StartTapBurst() { }
    protected virtual void TapBurst() { }
    protected virtual void CanceledTapBurst() { }
    protected virtual void EnterTapBurst() { }
    protected virtual void ExitTapBurst() { }
    protected virtual void StartHoldBurst() { }
    protected virtual void HoldBurst() { }
    protected virtual void CanceledHoldBurst() { }
    protected virtual void EnterHoldBurst() { }
    protected virtual void ExitHoldBurst() { }
    protected virtual void StartSlowTapBurst() { }
    protected virtual void SlowTapBurst() { }
    protected virtual void CanceledSlowTapBurst() { }
    protected virtual void EnterSlowTapBurst() { }
    protected virtual void ExitSlowTapBurst() { }
    protected virtual void StartRepeatBurst() { }
    protected virtual void RepeatBurst() { }
    protected virtual void CanceledRepeatBurst() { }

    // Legacy adapter invokes semantic hooks, never calls the InputAction callbacks again.
    public void DispatchLegacyBindingInput(EveId slot,PNSkillInputEvent input)
    {
        if(!IsBindingInputDispatch)throw new InvalidOperationException("Legacy dispatch requires a binding input owner.");
        bool start=input.Phase==PNSkillInputPhase.Started,cancel=input.Phase==PNSkillInputPhase.Canceled;
        if(slot==PNSkillSlots.Attack){switch(input.Interaction){case PNSkillInteraction.Tap:if(start)StartTapAttack();else if(cancel)CanceledTapAttack();else{EnterTapAttack();TapAttack();ExitTapAttack();}break;case PNSkillInteraction.Hold:if(start)StartHoldAttack();else if(cancel)CanceledHoldAttack();else{EnterHoldAttack();HoldAttack();ExitHoldAttack();}break;case PNSkillInteraction.SlowTap:if(start)StartSlowTapAttack();else if(cancel)CanceledSlowTapAttack();else{EnterSlowTapAttack();SlowTapAttack();ExitSlowTapAttack();}break;default:if(start)StartRepeatAttack();else if(cancel)CanceledRepeatAttack();else RepeatAttack();break;}}
        else if(slot==PNSkillSlots.Skill){switch(input.Interaction){case PNSkillInteraction.Tap:if(start)StartTapSkill();else if(cancel)CanceledTapSkill();else{EnterTapSkill();TapSkill();ExitTapSkill();}break;case PNSkillInteraction.Hold:if(start)StartHoldSkill();else if(cancel)CanceledHoldSkill();else{EnterHoldSkill();HoldSkill();ExitHoldSkill();}break;case PNSkillInteraction.SlowTap:if(start)StartSlowTapSkill();else if(cancel)CanceledSlowTapSkill();else{EnterSlowTapSkill();SlowTapSkill();ExitSlowTapSkill();}break;default:if(start)StartRepeatSkill();else if(cancel)CanceledRepeatSkill();else RepeatSkill();break;}}
        else if(slot==PNSkillSlots.Ultimate){switch(input.Interaction){case PNSkillInteraction.Tap:if(start)StartTapUlti();else if(cancel)CanceledTapUlti();else{EnterTapUlti();TapUlti();ExitTapUlti();}break;case PNSkillInteraction.Hold:if(start)StartHoldUlti();else if(cancel)CanceledHoldUlti();else{EnterHoldUlti();HoldUlti();ExitHoldUlti();}break;case PNSkillInteraction.SlowTap:if(start)StartSlowTapUlti();else if(cancel)CanceledSlowTapUlti();else{EnterSlowTapUlti();SlowTapUlti();ExitSlowTapUlti();}break;default:if(start)StartRepeatUlti();else if(cancel)CanceledRepeatUlti();else RepeatUlti();break;}}
        else if(slot==PNSkillSlots.Dash){switch(input.Interaction){case PNSkillInteraction.Tap:if(start)StartTapDash();else if(cancel)CanceledTapDash();else{EnterTapDash();TapDash();ExitTapDash();}break;case PNSkillInteraction.Hold:if(start)StartHoldDash();else if(cancel)CanceledHoldDash();else{EnterHoldDash();HoldDash();ExitHoldDash();}break;case PNSkillInteraction.SlowTap:if(start)StartSlowTapDash();else if(cancel)CanceledSlowTapDash();else{EnterSlowTapDash();SlowTapDash();ExitSlowTapDash();}break;default:if(start)StartRepeatDash();else if(cancel)CanceledRepeatDash();else RepeatDash();break;}}
        else if(slot==PNSkillSlots.Burst){switch(input.Interaction){case PNSkillInteraction.Tap:if(start)StartTapBurst();else if(cancel)CanceledTapBurst();else{EnterTapBurst();TapBurst();ExitTapBurst();}break;case PNSkillInteraction.Hold:if(start)StartHoldBurst();else if(cancel)CanceledHoldBurst();else{EnterHoldBurst();HoldBurst();ExitHoldBurst();}break;case PNSkillInteraction.SlowTap:if(start)StartSlowTapBurst();else if(cancel)CanceledSlowTapBurst();else{EnterSlowTapBurst();SlowTapBurst();ExitSlowTapBurst();}break;default:if(start)StartRepeatBurst();else if(cancel)CanceledRepeatBurst();else RepeatBurst();break;}}
        TrackLegacyBindingExecution();
    }
}
