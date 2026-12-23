using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.InputSystem;

// EN: The controls of a player body in the sandbox (Docs/SandboxControlsPlan.md 2 to 4), one class for every character. Its slots are the registered hand buttons, all equal; it has no Dash and none of the
//     character's own skills. What a button does comes only from what is held (PNSandboxHold.cs): with nothing held, or nothing for that button, the slot holds the empty profile and its press goes nowhere.
//     `sandbox_player` bodies carry it; a roguelite body never does.
// VI: Điều khiển của thân người chơi trong sandbox, một lớp cho mọi nhân vật. Ô là các nút tay cầm đã đăng ký, ngang hàng nhau; không có lướt, không nạp kỹ năng của nhân vật. Nút làm gì chỉ do món đang cầm.
[DisallowMultipleComponent]
public partial class PNSandboxSkill : PNPlayerSkill
{
    // A button nothing gives work to does not listen at all.
    private static readonly PlayerSkillInputConfig Silent = new PlayerSkillInputConfig { CanTap = false };
    private IReadOnlyList<PNHandButtonDefinition> buttons = Array.Empty<PNHandButtonDefinition>();
    private IReadOnlyList<EveId> slots = Array.Empty<EveId>();
    private readonly Dictionary<EveId, InputAction> actions = new Dictionary<EveId, InputAction>();
    private EveRegistryHub content;

    // The buttons of this session, in the order they stand in; empty before the body is loaded.
    public IReadOnlyList<PNHandButtonDefinition> Buttons => buttons;
    public override IReadOnlyList<EveId> Slots => slots;
    public override bool UsesCharacterSkills => false;
    // An Ability that items name (what a potion leaves behind) belongs to the body, not to a button: it must be there before the item was ever held, and it counts while something else is held.
    public override IEnumerable<EveId> StandingSkillIds(EveRegistryHub hub) => base.StandingSkillIds(hub).Concat(PNHeldMovesets.StandingSkills(hub));
    public override InputAction ActionOf(EveId slot) => actions.TryGetValue(slot, out var action) ? action : null;
    protected override PlayerSkillInputConfig InputConfigOf(EveId slot) => Silent;
    protected override bool HasInput => actions.Count != 0;
    protected override IEnumerable<KeyValuePair<EveId, EveId>> DefaultBindings => slots.Select(x => new KeyValuePair<EveId, EveId>(x, PNHandButtonIds.EmptyProfile));

    // The buttons are content: they are known when the body loads, so its actions are made then (Awake and the factory ask earlier and get none).
    protected override void LoadDefinition(EveRegistryHub registry, EveId id)
    {
        if (!IsInitialized)
        {
            content = registry; Entered = Exited = 0; LastExit = default; buttons = PNHandButtons.Ordered(registry); slots = Array.AsReadOnly(buttons.Select(x => x.Id).ToArray());
            if (Application.isPlaying) EnsureInputInitialized();
        }
        base.LoadDefinition(registry, id);
    }
    protected override void CreateInput()
    {
        foreach (var button in buttons)
        {
            var action = new InputAction(button.Id.ToString(), InputActionType.Button);
            action.AddBinding(new InputBinding { path = button.Key });
            if (button.Pad != null) action.AddBinding(new InputBinding { path = button.Pad });
            var slot = button.Id;
            action.started += ctx => RouteBindingInput(slot, ctx, PNSkillInputPhase.Started);
            action.performed += ctx => RouteBindingInput(slot, ctx, PNSkillInputPhase.Performed);
            action.canceled += ctx => RouteBindingInput(slot, ctx, PNSkillInputPhase.Canceled);
            actions.Add(slot, action);
        }
    }
    protected override void DisposeInput() { foreach (var action in actions.Values) action.Dispose(); actions.Clear(); }

    // An empty button is nobody's press: it is not sent, not queued and not answered.
    protected override bool AllowsSlot(EveId slot) => base.AllowsSlot(slot) && HasWork(slot) && !SwapPending;
    // Whether what is held (or a form it put the body in) gives this button something to do.
    public bool HasWork(EveId slot) => Bindings != null && Bindings.TryGet(slot, out var profile) && profile != PNHandButtonIds.EmptyProfile;

    public override void Unload()
    {
        // The body goes with what it held; there is nobody left to tell.
        AbandonHold();
        base.Unload();
        // The next load may be another session with other buttons.
        if (HasInput) DisposeInput();
        buttons = Array.Empty<PNHandButtonDefinition>(); slots = Array.Empty<EveId>(); content = null;
    }

    // A skill of what is held is not among the character's: its numbers are read from the registry.
    private readonly Dictionary<EveId, PNSkillData> heldData = new Dictionary<EveId, PNSkillData>();
    public override PNSkillData GetData(EveId skillId)
    {
        if (content == null) return base.GetData(skillId);
        var identity = content.Skills.ResolveIdentity(skillId);
        if (heldData.TryGetValue(identity, out var known)) return known;
        try { return base.GetData(skillId); }
        catch (KeyNotFoundException) when (Hold != null && Hold.Moveset.Uses(identity, content))
        { return heldData[identity] = (PNSkillData)LoadSkillData(identity, content.Skills.GetEffective(identity).Data); }
    }
}
