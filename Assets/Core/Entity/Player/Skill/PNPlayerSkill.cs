using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: What every player-driven body has in common, whatever its buttons are (Docs/SandboxControlsPlan.md, SC1): when it may take input (its own switch, the menu block, the shared environment gate), one InputAction
//     per slot that goes to the slot's binding, slots closed for a while, where the player points, using an item, and the order everything advances in. It names no button: a subclass says which slots the body
//     has, the action and the input config of each, and may add built-in skills of its own (PNRogueliteSkill: five buttons and the shared Dash).
// VI: Phần chung của thân do người chơi điều khiển, dù có những nút nào: khi nào được nhập, mỗi ô một InputAction, đóng ô tạm thời, điểm ngắm, dùng đồ và thứ tự chạy. Lớp con cho biết có những ô nào.
[DisallowMultipleComponent]
public abstract partial class PNPlayerSkill : PNSkill, IPNEntityResourceOwner
{
    protected bool canInput = true;
    private bool menuInputBlocked;
    public bool MenuInputBlocked
    {
        get => menuInputBlocked;
        set { if(menuInputBlocked==value)return; menuInputBlocked=value; if(HasInput)RefreshInput(); }
    }

    // ---- what a subclass says about its buttons ----
    // The slots this body listens on, in input order.
    public abstract IReadOnlyList<EveId> Slots { get; }
    // The action of a slot; null before the input exists or for a slot this body does not have.
    public abstract InputAction ActionOf(EveId slot);
    // How a slot listens while no binding profile says so.
    protected abstract PlayerSkillInputConfig InputConfigOf(EveId slot);
    // Whether the actions exist; CreateInput makes and subscribes them once, DisposeInput ends them.
    protected abstract bool HasInput { get; }
    protected abstract void CreateInput();
    protected abstract void DisposeInput();
    // What the slots hold when the character declares no bindings.
    protected abstract IEnumerable<KeyValuePair<EveId, EveId>> DefaultBindings { get; }

    // ---- built-in skills a subclass adds beside using an item (the shared Dash) ----
    protected virtual void LoadBuiltInSkills() { }
    // Also called for a body that never loaded, and twice for one that did.
    protected virtual void UnloadBuiltInSkills() { }
    protected virtual void CancelBuiltInSkills() { }
    // `predicted`: this machine only guesses (the owner's client); only what was guessed may advance.
    protected virtual void AdvanceBuiltInSkills(float delta, bool predicted) { }
    // Something of its own is running that using an item may not interrupt.
    protected virtual bool BuiltInSkillBusy => false;

    private PNPlayerInputGate gate;
    private bool gateSubscribed;
    // The environment half of input permission is shared with Move (PNPlayerInputGate); `canInput` and the menu block are this component's own switches.
    protected PNPlayerInputGate InputGate => gate != null ? gate : (gate = PNPlayerInputGate.For(this));
    // EN: Are the InputActions armed? An action is armed when this entity may receive the local player's input at all (authority + the gate's environment answer), whatever the switches say: while a
    //     switch is off the handlers drop what arrives, and turning a switch (or the environment) either way re-arms the actions through RefreshInput, which cancels any interaction in progress and
    //     does not fire again for a key that stays held. So a press that began while blocked never turns into a cast later.
    // VI: Action có được bật không? Bật khi thực thể này nhận được input cục bộ (quyền gameplay + môi trường), bất kể các công tắc; công tắc tắt thì handler bỏ qua, và đổi công tắc hay môi trường đều bật lại qua RefreshInput.
    protected bool InputArmed => isActiveAndEnabled && (HasGameplayAuthority || CanForwardInput) && InputGate.Allowed;
    public virtual bool CanInput
    {
        get => canInput && !menuInputBlocked && (HasGameplayAuthority || CanForwardInput) && (InputGate.Allowed || AcceptsRemoteInput && PNLocalPlayerInput.AllowsRemote(GetComponent<EveEntityLoader>()));
        set
        {
            if (canInput == value) return;
            canInput = value;
            if (HasInput) RefreshInput();
        }
    }

    // Whether a control of any slot is held now, armed or not: a menu that closes waits for this to end before it gives input back.
    public bool HasHeldMenuInput
    {
        get
        {
#if UNITY_5_3_OR_NEWER
            foreach (var slot in Slots)
            {
                var action = ActionOf(slot); if (action == null) continue;
                foreach (var control in action.controls) if (control.EvaluateMagnitude() > .2f) return true;
            }
#endif
            return false;
        }
    }

    protected virtual void Awake()
        => EnsureInputInitialized();
    public void EnsureInputInitialized()
    {
        if (HasInput) return;
        PNRepeatInteraction.Register();
        CreateInput();
        AwakeSetUp();
    }
    protected virtual void Start() => StartSetUp();
    protected virtual void AwakeSetUp() { }
    protected virtual void StartSetUp() { }
    protected override void OnEnable() { if(GetComponent<EveEntityIdentity>()?.IsChangingWorld==true)return;base.OnEnable(); if (HasInput) RefreshInput(); }
    protected override void OnDisable() { if(GetComponent<EveEntityIdentity>()?.IsChangingWorld==true)return;try { CancelBuiltInSkills(); CancelItemUse(); DisableButtons(); } finally { base.OnDisable(); } }
    protected override void OnDestroy()
    {
        try
        {
            DisposeEntityResources();
        }
        finally { base.OnDestroy(); }
    }
    public void DisposeEntityResources()
    {
        UnloadBuiltInSkills(); bodyClock = null;
        UnsubscribeGate();
        if(!HasInput)return;
        DisableButtons();DisposeInput();
    }
    protected virtual void OnValidate()
    {
        if (Application.isPlaying && HasInput) RefreshInput();
    }
    public override void Load(EveEntityLoadContext context)
    {
        base.Load(context);
        if(Bindings==null) ConfigureBindings(DefaultBindings);
        BindingChanged += RefreshBindingInput;
        bodyClock = GetComponent<EveTimeScale>();
        LoadBuiltInSkills();
        SubscribeGate();
        if (HasInput) RefreshInput();
    }
    private void SubscribeGate() { if (gateSubscribed) return; gateSubscribed = true; InputGate.Changed += OnInputGateChanged; }
    private void UnsubscribeGate() { if (!gateSubscribed) return; gateSubscribed = false; if (gate != null) gate.Changed -= OnInputGateChanged; }
    private void OnInputGateChanged(bool allowed) { if (HasInput) RefreshInput(); }
    public override void Unload()
    {
        UnsubscribeGate();
        BindingChanged -= RefreshBindingInput;
        CancelItemUse();
        UnloadBuiltInSkills(); bodyClock = null;
        DisableButtons();
        closedSlots.Clear(); AimPoint = null; AimRise = default; PointerTaken = false; Choice.Clear();
        base.Unload();
    }

    // ---- the frame ----
    private EveTimeScale bodyClock;
    private float BodyDelta => bodyClock!=null&&bodyClock.isActiveAndEnabled?bodyClock.DeltaTime:Time.deltaTime;
    // This body's own time, in the seconds its casts run on: for a behavior that keeps a rhythm from one cast of a held button to the next.
    public double BodyTime { get; private set; }
    protected override void Update()
    {
        // The delta is read again after the built-in skills: ending one may change the body's clock.
        BodyTime += BodyDelta;
        if(!HasGameplayAuthority){AdvanceBuiltInSkills(BodyDelta,true);AdvancePredictedBindings(BodyDelta);return;}
        var delta = BodyDelta;
        AdvanceAuxiliaryEffects(delta); AdvanceBuiltInSkills(delta,false); AdvanceItemUse(delta); AdvanceBindings(delta);
    }

    // EN: Explicitly reapply after changing configuration; Disable ends the old input interaction first.
    // VI: Gọi sau khi đổi cấu hình; Disable kết thúc tương tác input cũ trước khi áp cấu hình mới.
    public virtual void RefreshInput()
    {
        if (!HasInput) return;
        foreach (var slot in Slots) InputConfigOf(slot).Validate();
        DisableButtons();
        foreach (var slot in Slots) Apply(ActionOf(slot), BindingInput(slot, InputConfigOf(slot)));
    }
    private void Apply(InputAction action, PlayerSkillInputConfig config)
    {
        string interactions = config.BuildInteractions();
        for (int i = 0; i < action.bindings.Count; i++)
        {
            var binding = action.bindings[i];
            if (binding.isPartOfComposite) continue;
            binding.overrideInteractions = interactions;
            action.ApplyBindingOverride(i, binding);
        }
        if (InputArmed && config.HasInteraction) action.Enable();
    }
    private void DisableButtons()
    {
        if (!HasInput) return;
        foreach (var slot in Slots) ActionOf(slot).Disable();
    }
}
