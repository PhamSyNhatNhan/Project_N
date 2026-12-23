using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Interactions;
#if UNITY_5_3_OR_NEWER
using UnityEngine.InputSystem.Controls;
#endif

public partial class PNPlayerSkill
{
    protected override bool AllowsBindingInput=>CanInput&&isActiveAndEnabled;
    private readonly HashSet<EveId> bindingNeutral=new HashSet<EveId>();
    private PlayerSkillInputConfig BindingInput(EveId slot,PlayerSkillInputConfig fallback)
        =>Bindings!=null&&Bindings.TryGet(slot,out var profile)?BindingProfile(profile).Input:fallback;
    private void RefreshBindingInput(PNSkillBindingChange change)
    {
        if(!HasInput)return;
        foreach(var slot in change.Previous.Keys.Where(x=>change.Previous[x]!=change.Current[x]))
        {
            var action=ActionOf(slot);if(action==null)continue;
#if UNITY_5_3_OR_NEWER
            if(action.controls.OfType<ButtonControl>().Any(x=>x.isPressed))bindingNeutral.Add(slot);else bindingNeutral.Remove(slot);
#else
            bindingNeutral.Remove(slot);
#endif
            action.Disable();Apply(action,BindingInput(slot,InputConfigOf(slot)));
        }
    }
    // Ends what the button is doing without waiting for the finger: the release goes out like a real one, the gesture ends here, and a control that is still down does nothing until it is pressed again.
    protected void ReleaseButton(EveId slot)
    {
#if UNITY_5_3_OR_NEWER
        var action=HasInput?ActionOf(slot):null;
        if(action!=null&&action.controls.OfType<ButtonControl>().Any(x=>x.isPressed))
        {action.Disable();bindingNeutral.Add(slot);Apply(action,BindingInput(slot,InputConfigOf(slot)));}
#endif
        ReleaseGesture(slot);
    }
    protected override void BeforeBindingTick()
    {
#if UNITY_5_3_OR_NEWER
        if(HasInput)foreach(var slot in bindingNeutral.ToArray()){var action=ActionOf(slot);if(action==null||!action.controls.OfType<ButtonControl>().Any(x=>x.isPressed))bindingNeutral.Remove(slot);}
#else
        bindingNeutral.Clear();
#endif
    }
    // A press of a slot goes to the slot's binding; false when the slot has none.
    protected bool RouteBindingInput(EveId slot,InputAction.CallbackContext ctx,PNSkillInputPhase phase)
    {
        if(Bindings==null||!Bindings.TryGet(slot,out _))return false;
        if(phase!=PNSkillInputPhase.Canceled&&(!CanInput||!isActiveAndEnabled||bindingNeutral.Contains(slot)))return true;
#if UNITY_5_3_OR_NEWER
        if(phase!=PNSkillInputPhase.Canceled&&PointerTaken&&ctx.control?.device is Mouse)return true;
#endif
        var interaction=ctx.interaction is PNRepeatInteraction?PNSkillInteraction.Repeat:ctx.interaction is HoldInteraction?PNSkillInteraction.Hold:ctx.interaction is SlowTapInteraction?PNSkillInteraction.SlowTap:PNSkillInteraction.Tap;
        RequestSlot(slot,new PNSkillInputEvent(phase,interaction));return true;
    }
}
