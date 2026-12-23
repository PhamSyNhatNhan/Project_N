using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

public partial class PNSkill
{
    private sealed class BehaviorState:IDisposable
    {
        internal PNSkillBindingProfile Profile;internal PNSkillBehaviorContext Context;internal PNSkillBehavior Behavior;internal PNBuffResourceScope Scope;internal bool Selected,Faulted;
        public void Dispose(){try{if(Selected){Selected=false;Context.IsSelected=false;Behavior?.SelectionChanged(false);}}finally{try{Behavior?.Dispose();}finally{Context.SelectionResources?.Dispose();Scope?.Dispose();if(Scope?.CleanupFailed==true||Context.SelectionResources?.CleanupFailed==true)throw new InvalidOperationException("Skill behavior resource cleanup failed.");}}}
    }
    private readonly Dictionary<EveId,BehaviorState> bindingBehaviors=new Dictionary<EveId,BehaviorState>();
    private readonly Dictionary<(EveId Profile,EveId Slot),BehaviorState> slotBehaviors=new Dictionary<(EveId,EveId),BehaviorState>();
    private readonly Dictionary<EveId,BehaviorState> gestures=new Dictionary<EveId,BehaviorState>();
    // The gestures a running cast took through its profile's `borrowSlots` (Docs/SkillSlotBorrowPlan.md); they stay with that behavior until released.
    private readonly HashSet<EveId> borrowedGestures=new HashSet<EveId>();
    // G3b. The held gestures: a gesture that has Performed (a hold, a repeat) and not yet Canceled. The binding layer owns this state, on every side: the authority records it as it dispatches the input, a
    // client as it forwards it (it has no behavior to dispatch to). A skill reads `IsGestureHeld`; the release hook of its behavior keeps its own side effects.
    // VI: Cử chỉ đang giữ: đã Performed, chưa Canceled. Lớp binding giữ trạng thái này ở mọi phía; skill chỉ đọc.
    private readonly HashSet<(EveId slot,PNSkillInteraction interaction)> heldGestures=new HashSet<(EveId,PNSkillInteraction)>();
    public bool IsGestureHeld(EveId slot,PNSkillInteraction interaction)=>heldGestures.Contains((slot,interaction));
    // The cast the gesture drove ended (interrupted, died): the gesture is still down but it is no longer held for that cast, until it Performs again.
    protected void EndGestureHold(EveId slot,PNSkillInteraction interaction)=>heldGestures.Remove((slot,interaction));
    private void TrackHold(EveId slot,PNSkillInputEvent input)
    {
        if(input.Interaction==PNSkillInteraction.Tap)return;
        if(input.Phase==PNSkillInputPhase.Performed)heldGestures.Add((slot,input.Interaction));
        else if(input.Phase==PNSkillInputPhase.Canceled)heldGestures.Remove((slot,input.Interaction));
    }
    private readonly Dictionary<EveId,PNSkillInteraction> gestureInteractions=new Dictionary<EveId,PNSkillInteraction>();
    private readonly Dictionary<EveId,string> stateSchemas=new Dictionary<EveId,string>();
    private readonly Dictionary<EveId,bool> stateDeathPolicies=new Dictionary<EveId,bool>();
    private readonly HashSet<EveId> bindingAbilityIds=new HashSet<EveId>();
    private readonly Queue<PNSkillBindingChange> bindingChanges=new Queue<PNSkillBindingChange>();
    // `scope: Source` Abilities (Docs/AbilitySourcePlan.md 2.3): every one a profile of this body declared, and the copies the running cast began with. The authority picks the copy in use from the item its slot
    // was given; a cast that outlives the swap keeps its own copy until it ends. The owner's machine is told by the image.
    // VI: Ability đếm theo từng món: máy chủ chọn bản đang dùng theo món đã gắn vào nút; chiêu chạy dở giữ bản của nó tới khi xong.
    private readonly HashSet<EveId> copyAbilityIds=new HashSet<EveId>();
    private readonly Dictionary<EveId,string> executingCopies=new Dictionary<EveId,string>();
    private bool copiesStale;
    private BehaviorState inputBehavior,executingBehavior;
    private EveId inputSlot,executingSlot;
    private PNSkillInputPhase inputPhase;
    protected bool IsBindingInputDispatch=>inputBehavior!=null;
    private bool bindingsTicking,bindingsDisposed,bindingsSuspended;
    public PNSkillBindingState Bindings {get;private set;}
    public PNSkillBindingProfile BindingProfile(EveId id)=>registry.Get<PNSkillBindingProfile>().GetEffective(id);
    public EveId ExecutingProfile=>executingBehavior?.Profile.Id??default;
    // Another slot's cast runs and would not take a press of `slot` (it does not borrow it).
    // A cast of a binding runs, whichever slot began it.
    public bool IsBindingBusy=>executingBehavior!=null&&CurrentInvocation!=null;
    public bool IsBusyWithOtherSlot(EveId slot)=>executingBehavior!=null&&CurrentInvocation!=null&&executingSlot!=slot&&!executingBehavior.Profile.Borrows(slot);
    // A press of `slot` would cut the cast its own behavior runs now.
    public bool CutsOwnCast(EveId slot)=>IsBindingBusy&&executingSlot==slot&&executingBehavior.Behavior.CutsOwnCast;
    public event Action<PNSkillBindingChange> BindingChanged;
    private IReadOnlyCollection<EveId> bindingAbilityView=Array.Empty<EveId>(),selectedAbilityView=Array.Empty<EveId>();
    public IReadOnlyCollection<EveId> BindingAbilityIds=>bindingAbilityView;
    public IReadOnlyCollection<EveId> SelectedBindingAbilityIds=>selectedAbilityView;
    private void RefreshBindingView()
    {
        foreach(var id in bindingBehaviors.Values.SelectMany(x=>x.Profile.DisplayAbilityIds))bindingAbilityIds.Add(id);
        bindingAbilityView=Array.AsReadOnly(bindingAbilityIds.ToArray());
        selectedAbilityView=Bindings==null?Array.Empty<EveId>():Array.AsReadOnly(Bindings.Snapshot().Values.SelectMany(id=>BindingProfile(id).DisplayAbilityIds).Concat(providedAbilities).Distinct().ToArray());
    }
    // Abilities that come with what the body holds and not with one button (a held moveset's own): declared like a profile's, by the same rules, and shown for as long as they are provided. Taking them back
    // (an empty list) only stops showing them; what they count goes on.
    private IReadOnlyList<EveId> providedAbilities=Array.Empty<EveId>();
    protected void ProvideAbilities(IReadOnlyList<PNAbilityDefinition> definitions)
    {
        if(definitions.Count==0&&providedAbilities.Count==0)return;
        foreach(var definition in definitions)
        {
            string schema=PNSkillBindingProfile.AbilitySchema(definition);
            if(Abilities.Instances.Any(x=>x.Id==definition.Id&&PNSkillBindingProfile.AbilitySchema(x.Definition)!=schema)||stateSchemas.TryGetValue(definition.Id,out var known)&&known!=schema)
                throw new InvalidOperationException("Incompatible Ability: "+definition.Id);
        }
        foreach(var definition in definitions)EnsureBindingAbility(definition);
        providedAbilities=definitions.Where(x=>x.ShowInUI).Select(x=>x.Id).ToArray();RefreshBindingView();
    }
    protected virtual bool CanBeginBindingExecution=>CurrentInvocation==null;
    protected virtual bool UsesCharacterBindings=>false;
    protected virtual bool AllowsBindingInput=>isActiveAndEnabled;
    // A slot may be closed from outside (a control layout, IT6): its presses are refused on every machine that runs input for the entity; releases still pass.
    protected virtual bool AllowsSlot(EveId slot)=>true;
    // Lets go of what the slot is doing now: its held gesture and the cast it started.
    protected void ReleaseSlot(EveId slot)
    {if(bindingsDisposed||inputBehavior!=null)return;CancelGesture(slot,true);if(executingBehavior!=null&&executingSlot==slot)CancelBindingExecution();}
    // Lets go of the held gesture of the slot only: its behavior sees the release, a cast that does not depend on the button runs on.
    protected void ReleaseGesture(EveId slot)
    {if(bindingsDisposed||inputBehavior!=null)return;CancelGesture(slot,true);}
    protected virtual bool LegacyBindingBusy=>false;
    protected virtual void BeforeBindingTick() { }
    protected virtual void CancelLegacyBindingExecution()=>TryInterrupt(EveId.Parse("project_n:binding_changed"));
    // Passive profile declarations belong to the loader's initialization scope,
    // before publication. A held/loading authority must never masquerade as replica.
    public virtual void CommitEntity(EveEntityLoadContext context) { EnsureSelectedBindingAbilities(true); }
    public virtual void EntityPublished(EveEntityLoadContext context){EnsureSelectedBindingAbilities();UpdateBindingSelections();}
    private void UpdateBindingSelections()
    {
        if(Bindings==null||!IsReady||!HasGameplayAuthority||!isActiveAndEnabled||GetComponent<PNStat>()?.IsDead==true)return;
        bindingsSuspended=false;
        foreach(var pair in slotBehaviors.ToArray())
        {
            var value=pair.Value;bool selected=Bindings.TryGet(pair.Key.Slot,out var id)&&BindingProfile(id).Id==pair.Key.Profile;
            if(value.Selected==selected)continue;value.Selected=selected;value.Context.IsSelected=selected;
            try
            {
                if(selected)value.Context.SelectionResources=new PNBuffResourceScope(BindingError);
                try{if(!value.Faulted)value.Behavior.SelectionChanged(selected);}
                finally{if(!selected){value.Context.SelectionResources?.Dispose();value.Context.SelectionResources=null;}}
            }
            catch(Exception error){value.Faulted=true;value.Context.SelectionResources?.Dispose();value.Context.SelectionResources=null;if(ReferenceEquals(executingBehavior,value))CancelBindingExecution();BindingError(error);}
        }
    }
    private void SuspendBindingSelections()
    {
        bindingsSuspended=true;
        foreach(var value in slotBehaviors.Values.Where(x=>x.Selected).ToArray())
        {
            value.Selected=false;value.Context.IsSelected=false;
            try{value.Behavior.SelectionChanged(false);}catch(Exception e){value.Faulted=true;BindingError(e);}
            finally{value.Context.SelectionResources?.Dispose();value.Context.SelectionResources=null;}
        }
    }
    protected virtual void OnEnable()=>UpdateBindingSelections();
    private void EnsureSelectedBindingAbilities(bool initializing = false)
    {
        if(Bindings==null||!initializing&&!IsReady)return; // G7: the owner's client declares the same passive profile states.
        foreach(var id in Bindings.Snapshot().Values.Distinct())
        {
            var profile=BindingProfile(id);
            foreach(var definition in profile.Abilities)EnsureBindingAbility(definition);
        }
        copiesStale=true;SyncAbilityCopies();
        RefreshBindingView();
    }
    private void EnsureBindingAbility(PNAbilityDefinition definition)
    {
        Abilities.EnsureBindingAbility(definition);if(definition.Scope==PNBuffInstanceScope.Source)copyAbilityIds.Add(definition.Id);
        stateSchemas[definition.Id]=PNSkillBindingProfile.AbilitySchema(definition);bindingAbilityIds.Add(definition.Id);
    }
    private void SyncAbilityCopies()
    {
        // Not writable at this moment (the body is held for a transfer): asked again with the next step.
        if(!copiesStale||Bindings==null||copyAbilityIds.Count!=0&&(Abilities.IsReplica||!Abilities.MayMutate))return;
        copiesStale=false;if(copyAbilityIds.Count==0)return;
        var wanted=new Dictionary<EveId,(string Source,int Order)>();
        foreach(var pair in Bindings.Snapshot())
        {
            Bindings.TryGetSource(pair.Key,out var source,out int order);
            foreach(var definition in BindingProfile(pair.Value).Abilities)
                if(definition.Scope==PNBuffInstanceScope.Source&&(!wanted.TryGetValue(definition.Id,out var other)||order>other.Order))wanted[definition.Id]=(source,order);
        }
        if(executingBehavior!=null)foreach(var pair in executingCopies)
            if(!wanted.TryGetValue(pair.Key,out var next)||next.Source!=pair.Value){wanted[pair.Key]=(pair.Value,int.MaxValue);copiesStale=true;}
        foreach(var id in copyAbilityIds)if(wanted.TryGetValue(id,out var copy))Abilities.UseCopy(id,copy.Source);else Abilities.PutAwayCopy(id);
    }
    private void BeginExecuting(BehaviorState value,EveId slot)
    {
        executingBehavior=value;executingSlot=slot;executingCopies.Clear();
        if(copyAbilityIds.Count!=0)foreach(var definition in value.Profile.Abilities)
            if(definition.Scope==PNBuffInstanceScope.Source)foreach(var used in Abilities.Find(definition.Id))executingCopies[definition.Id]=used.Source;
    }
    private void LoadBindings(EveId character)
    {
        bindingsDisposed=false;
        if(!UsesCharacterBindings||!registry.Get<PNSkillBaseBindings>().TryGet(character,out var selected))return;
        ConfigureBindings(selected.Slots);
    }
    protected void ConfigureBindings(IEnumerable<KeyValuePair<EveId,EveId>> slots)
    {
        if(Bindings!=null)throw new InvalidOperationException("Bindings already configured.");
        bindingsDisposed=false;
        Bindings=new PNSkillBindingState(slots,ValidateBindingProfile,()=>IsReady&&HasGameplayAuthority,PrepareBindingProfiles);
        Bindings.Changed+=BindingsChanged;Bindings.Failed+=BindingError;
        RefreshBindingView();
        var stat=GetComponent<PNStat>();if(stat!=null)stat.Died+=BindingDeath;
    }
    private void ValidateBindingProfile(EveId id)
    {
        var profile=registry.Get<PNSkillBindingProfile>().GetEffective(id);profile.Validate(registry);
        foreach(var display in profile.DisplayAbilityIds)if(!profile.Abilities.Any(x=>x.Id==display)&&!Abilities.Instances.Any(x=>x.Id==display))throw new InvalidOperationException("Missing displayed profile Ability: "+display);
        // Validate the complete Ability requirement set before defining any of them.
        foreach(var definition in profile.Abilities)
        {
            string schema=PNSkillBindingProfile.AbilitySchema(definition);
            if(stateDeathPolicies.TryGetValue(definition.Id,out var reset)&&reset!=profile.ResetAbilitiesOnDeath)throw new InvalidOperationException("Conflicting shared Ability death policy: "+definition.Id);
            var existing=Abilities.Instances.Where(x=>x.Id==definition.Id).ToArray();
            if(existing.Any(x=>PNSkillBindingProfile.AbilitySchema(x.Definition)!=schema)||stateSchemas.TryGetValue(definition.Id,out var cached)&&cached!=schema)
                throw new InvalidOperationException("Incompatible profile Ability: "+definition.Id);
        }
    }
    private void PrepareBindingProfiles(IReadOnlyDictionary<EveId,EveId> mappings)
    {
        var created=new List<BehaviorState>();
        var stagedSlots=new List<(EveId Profile,EveId Slot,BehaviorState State)>();
        var schemas=new Dictionary<EveId,string>(stateSchemas);
        var deathPolicies=new Dictionary<EveId,bool>(stateDeathPolicies);
        try
        {
            foreach(var id in mappings.Values.Distinct())
            {
                var profile=BindingProfile(id);
                foreach(var definition in profile.Abilities)
                {
                    var schema=PNSkillBindingProfile.AbilitySchema(definition);
                    if(deathPolicies.TryGetValue(definition.Id,out var reset)&&reset!=profile.ResetAbilitiesOnDeath)throw new InvalidOperationException("Conflicting shared Ability death policy: "+definition.Id);
                    deathPolicies[definition.Id]=profile.ResetAbilitiesOnDeath;
                    if(schemas.TryGetValue(definition.Id,out var previous)&&previous!=schema)throw new InvalidOperationException("Conflicting profile Ability: "+definition.Id);
                    schemas[definition.Id]=schema;
                }
                if(bindingBehaviors.ContainsKey(profile.Id)||created.Any(x=>x.Profile.Id==profile.Id))continue;
                var scope=new PNBuffResourceScope(BindingError);var context=new PNSkillBehaviorContext(this,profile,registry,scope);var value=new BehaviorState{Profile=profile,Context=context,Scope=scope};created.Add(value);
                value.Behavior=registry.Get<PNSkillBehaviorDefinition>().GetEffective(profile.BehaviorId).Create(context);
            }
            foreach(var mapping in mappings.Where(x=>x.Key.IsValid))
            {
                var profile=BindingProfile(mapping.Value);
                if(slotBehaviors.ContainsKey((profile.Id,mapping.Key)))continue;
                var scope=new PNBuffResourceScope(BindingError);var context=new PNSkillBehaviorContext(this,profile,registry,scope,mapping.Key);
                var value=new BehaviorState{Profile=profile,Context=context,Scope=scope};created.Add(value);
                value.Behavior=registry.Get<PNSkillBehaviorDefinition>().GetEffective(profile.BehaviorId).Create(context);
                stagedSlots.Add((profile.Id,mapping.Key,value));
            }
        }
        catch{foreach(var value in created)try{value.Dispose();}catch(Exception e){BindingError(e);}throw;}
        foreach(var value in created.Where(x=>!stagedSlots.Any(slot=>ReferenceEquals(slot.State,x))))bindingBehaviors.Add(value.Profile.Id,value);
        foreach(var slot in stagedSlots)slotBehaviors.Add((slot.Profile,slot.Slot),slot.State);
        foreach(var pair in schemas)stateSchemas[pair.Key]=pair.Value;
        foreach(var pair in deathPolicies)stateDeathPolicies[pair.Key]=pair.Value;
    }
    private BehaviorState Behavior(EveId id,EveId slot=default)
    {
        var profile=registry.Get<PNSkillBindingProfile>().GetEffective(id);ValidateBindingProfile(id);PrepareBindingProfiles(new Dictionary<EveId,EveId>{{slot,id}});
        foreach(var definition in profile.Abilities)
        {
            EnsureBindingAbility(definition);
            // Asked for without a slot: nothing brought it, so it counts for the body itself.
            if(!slot.IsValid&&definition.Scope==PNBuffInstanceScope.Source&&!Abilities.IsReplica&&Abilities.Find(definition.Id).Count==0)Abilities.UseCopy(definition.Id,"");
        }
        if(!slot.IsValid)return bindingBehaviors[profile.Id];
        if(!slotBehaviors.TryGetValue((profile.Id,slot),out var value))
        {
            var scope=new PNBuffResourceScope(BindingError);var context=new PNSkillBehaviorContext(this,profile,registry,scope);value=new BehaviorState{Profile=profile,Context=context,Scope=scope};
            try{value.Behavior=registry.Get<PNSkillBehaviorDefinition>().GetEffective(profile.BehaviorId).Create(context);slotBehaviors.Add((profile.Id,slot),value);}catch{value.Dispose();throw;}
        }
        return value;
    }
    public bool RequestSlot(EveId slot,PNSkillInputEvent input)
    {
        if(input.Phase!=PNSkillInputPhase.Canceled&&!AllowsSlot(slot))return false;
        if(!HasGameplayAuthority)
        {
            // The held state is set before the guess runs (it reads it) and is only kept when the input really went out.
            bool hold=input.Phase==PNSkillInputPhase.Performed&&input.Interaction!=PNSkillInteraction.Tap;
            if(hold)heldGestures.Add((slot,input.Interaction));
            // G6a: the same event also runs through this machine's own binding path, as a guess (Predicted); the forwarder decides whether it may (paused, no key) and keeps what began with the press.
            bool sent=CanForwardInput&&isActiveAndEnabled&&IsReady&&InputForwarder.Forward(slot,input,()=>DispatchSlot(slot,input));
            if(hold&&!sent)heldGestures.Remove((slot,input.Interaction));
            if(input.Phase==PNSkillInputPhase.Canceled)TrackHold(slot,input);
            return sent;
        }
        if(Bindings==null||Bindings.IsFaulted||!IsReady||!HasGameplayAuthority||bindingsDisposed||input.Phase!=PNSkillInputPhase.Canceled&&!AllowsBindingInput)return false;
        return DispatchSlot(slot,input);
    }
    // The one path a slot input takes through the binding layer, on the authority and (as a guess) on the owner's client.
    // Borrowing (Docs/SkillSlotBorrowPlan.md): a press that starts while a cast runs whose profile lists the slot in `borrowSlots` goes to that cast's behavior for the whole gesture (its release too,
    // even after the cast ended); the slot's own profile never sees it. Both machines route the same way because both run this method, so nothing about it travels.
    private bool DispatchSlot(EveId slot,PNSkillInputEvent input)
    {
        if(Bindings==null||Bindings.IsFaulted||bindingsDisposed||input.Phase!=PNSkillInputPhase.Canceled&&!AllowsBindingInput)return false;
        if(!Bindings.TryGet(slot,out var profile))return false;
        SyncAbilityCopies();
        BehaviorState value;
        if(input.Phase==PNSkillInputPhase.Started)
        {
            if(gestures.ContainsKey(slot))CancelGesture(slot,false);
            var running=executingBehavior;
            if(running!=null&&!running.Faulted&&slot!=executingSlot&&running.Profile.Borrows(slot)){value=running;borrowedGestures.Add(slot);}
            else value=Behavior(profile,slot);
            gestures[slot]=value;gestureInteractions[slot]=input.Interaction;
        }
        else if(!gestures.TryGetValue(slot,out value))return false;
        TrackHold(slot,input);
        bool result=SendInput(value,slot,input,borrowedGestures.Contains(slot));
        if(input.Phase==PNSkillInputPhase.Canceled){gestures.Remove(slot);gestureInteractions.Remove(slot);borrowedGestures.Remove(slot);}return result;
    }
    public bool RequestExact(EveId profile,PNSkillInputEvent input)
    {if(!IsReady||!HasGameplayAuthority||!AllowsBindingInput) return false;return SendInput(Behavior(profile),default,input);}
    // Counts the presses (each phase) a running cast took through `borrowSlots`. The authority reads it to tell a borrowed press, which begins no activation, from a declined one.
    public long BorrowedInputSerial {get;private set;}
    private bool SendInput(BehaviorState value,EveId slot,PNSkillInputEvent input,bool borrowed=false)
    {
        if(value.Faulted)return false;
        if(inputBehavior!=null)throw new InvalidOperationException("Reentrant Skill input.");
        if(borrowed)BorrowedInputSerial++;
        inputBehavior=value;inputSlot=slot;inputPhase=input.Phase;input=input.Dispatched(slot,borrowed);
        try{value.Behavior.Input(input);return true;}catch(Exception error){if(ReferenceEquals(executingBehavior,value))CancelBindingExecution();BindingError(error);return false;}finally{inputBehavior=null;inputSlot=default;while(bindingChanges.Count>0)ApplyBindingChange(bindingChanges.Dequeue());}
    }
    private void CancelGesture(EveId slot,bool changed)
    {if(!gestures.TryGetValue(slot,out var owner))return;var interaction=gestureInteractions[slot];bool borrowed=borrowedGestures.Remove(slot);gestures.Remove(slot);gestureInteractions.Remove(slot);heldGestures.Remove((slot,interaction));SendInput(owner,slot,new PNSkillInputEvent(PNSkillInputPhase.Canceled,interaction,changed),borrowed);}
    private void BindingsChanged(PNSkillBindingChange change)
    {if(inputBehavior!=null){bindingChanges.Enqueue(change);return;}ApplyBindingChange(change);}
    private void ApplyBindingChange(PNSkillBindingChange change)
    {
        EnsureSelectedBindingAbilities();
        RefreshBindingView();
        foreach(var slot in change.ChangedSlots)
        {
            CancelGesture(slot,true);
            if(executingSlot==slot&&change.Transition==PNSkillTransition.CancelCurrent)CancelBindingExecution();
        }
        SyncAbilityCopies();
        UpdateBindingSelections();
        foreach(Action<PNSkillBindingChange> observer in BindingChanged?.GetInvocationList()??Array.Empty<Delegate>())try{observer(change);}catch(Exception e){BindingError(e);}
    }
    internal bool BeginBindingExecution(PNSkillBehaviorContext context)
    {
        if(inputBehavior==null||inputPhase==PNSkillInputPhase.Canceled||!ReferenceEquals(inputBehavior.Context,context)||executingBehavior!=null||!CanBeginBindingExecution||!AllowsBindingInput||inputSlot.IsValid&&(Bindings==null||!Bindings.TryGet(inputSlot,out var selected)||BindingProfile(selected).Id!=context.Profile.Id)||!CanActivateSkill(context.Profile.EntrySkillId))return false;
        BeginActivation(context.Profile.EntrySkillId);BeginExecuting(inputBehavior,inputSlot);return true;
    }
    internal bool IsBindingContextExecuting(PNSkillBehaviorContext context)=>ReferenceEquals(executingBehavior?.Context,context);
    internal void CommitBindingExecution(PNSkillBehaviorContext context,IEnumerable<PNStat> targets,Vector3? direction)
    {if(executingBehavior==null||!ReferenceEquals(executingBehavior.Context,context))throw new InvalidOperationException("Execution owner mismatch.");CommitActivation(targets,direction);}
    internal void EndBindingExecution(PNSkillBehaviorContext context,bool cancelled)
    {if(executingBehavior==null||!ReferenceEquals(executingBehavior.Context,context))return;executingBehavior=null;executingSlot=default;EndActivation(cancelled);}
    protected void TrackLegacyBindingExecution()
    {if(inputBehavior!=null&&LegacyBindingBusy)BeginExecuting(inputBehavior,inputSlot);}
    // The Dash cutting a running cast: only a cast that says so, and only from a slot input other than its own. A Dash another machine pressed gets a little more time (its way here may jitter).
    protected const float DashCutSlack = .15f;
    protected void CutBindingForDash()
    {
        var value = executingBehavior;
        if (value == null || ReferenceEquals(inputBehavior, value)) return;
        float slack = HasGameplayAuthority && PendingGuessed ? DashCutSlack : 0f;
        if (value.Behavior.CanBeCutByDash(slack)) CancelBindingExecution();
    }
    public bool CancelBindingExecution()
    {
        var value=executingBehavior;if(value==null)return false;
        executingBehavior=null;executingSlot=default;
        try{value.Behavior.Cancel();}finally{EndActivation(true);}return true;
    }
    // H1 (Docs/GuraCharacter.md 5.3): a behavior's cast that runs as a GUESS on the owner's client (Predicted) is advanced there too, with the machine's own delta, exactly as on the authority.
    // The behavior writes no network code: the same Input/Advance/Cancel run on both machines, the invocation's mode is what the services read. A machine with neither authority nor a guess running advances nothing.
    protected bool IsPredictedBindingRunning=>executingBehavior!=null&&CurrentInvocation!=null&&CurrentInvocation.Mode==PNSkillMode.Predicted;
    // A button that has to come up first is watched here too when no guess runs; without that it stayed deaf on a client until some other cast ran.
    protected void AdvancePredictedBindings(float delta){if(IsPredictedBindingRunning)AdvanceBindings(delta);else BeforeBindingTick();}
    protected void AdvanceBindings(float delta)
    {
        BeforeBindingTick();if(bindingsTicking||bindingsDisposed||!IsReady||!HasGameplayAuthority&&!IsPredictedBindingRunning)return;if(HasGameplayAuthority)SyncAbilityCopies();if(bindingsSuspended)UpdateBindingSelections();bindingsTicking=true;
        try{var value=executingBehavior;if(value!=null){value.Behavior.Advance(delta);if(ReferenceEquals(executingBehavior,value)&&CurrentInvocation==null&&!LegacyBindingBusy){executingBehavior=null;executingSlot=default;}}}
        catch(Exception error){CancelBindingExecution();BindingError(error);}finally{bindingsTicking=false;}
    }
    protected void CancelBindingInputs(){try{foreach(var slot in gestures.Keys.ToArray())CancelGesture(slot,false);CancelBindingExecution();}finally{heldGestures.Clear();}}
    private void BindingDeath(PNDamageResult result)
    {
        try{CancelBindingInputs();}finally{SuspendBindingSelections();}
        foreach(var id in bindingBehaviors.Values.Where(x=>x.Profile.ResetAbilitiesOnDeath).SelectMany(x=>x.Profile.Abilities).Select(x=>x.Id).Distinct())Abilities.Reset(id);
    }
    private void UnloadBindings()
    {
        var failures=new List<Exception>();
        bindingsDisposed=true;try{CancelBindingInputs();}finally{
            var stat=GetComponent<PNStat>();if(stat!=null)stat.Died-=BindingDeath;
            Bindings?.Dispose();Bindings=null;foreach(var value in bindingBehaviors.Values.Concat(slotBehaviors.Values))try{value.Dispose();}catch(Exception e){failures.Add(e);}bindingBehaviors.Clear();slotBehaviors.Clear();gestures.Clear();borrowedGestures.Clear();gestureInteractions.Clear();bindingChanges.Clear();stateSchemas.Clear();stateDeathPolicies.Clear();bindingAbilityIds.Clear();copyAbilityIds.Clear();executingCopies.Clear();copiesStale=false;bindingAbilityView=selectedAbilityView=Array.Empty<EveId>();BindingChanged=null;
        }
        if(failures.Count>0)throw new AggregateException("Skill binding cleanup failed.",failures);
    }
    private void BindingError(Exception error)=>Debug.LogException(error,this);
}
