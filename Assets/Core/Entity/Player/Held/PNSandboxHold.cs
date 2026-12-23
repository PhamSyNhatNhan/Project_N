using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: What a sandbox body holds (Docs/SandboxControlsPlan.md 5.1 and 5.6): one state, the same question everywhere. `Take` and `LetGo` are the authority's (PNHeldItemService asks every frame, from the
//     selection it was told); the owner's machine is told which moveset it holds by its skill image (`MirrorHold`); no other machine knows.
//     It changes only when the thing in the hand really changes. A form that swaps buttons, a closed slot (carrying something), an upgrade of the same item do not leave it. The buttons and the item's stats
//     change in the same step, so no strike carries the stats of another item: a running strike is finished first (`releaseTransition` FinishCurrent; the held gesture is let go, so it does not start the
//     next one) or cut (CancelCurrent; death and leaving the world always cut).
// VI: Món thân sandbox đang cầm: một trạng thái duy nhất. Chỉ đổi khi món trên tay thật sự đổi; hóa dạng, khiêng đồ, nâng cấp món không tính là cất. Nút và chỉ số đổi cùng một lúc.
public sealed class PNHeldGrip
{
    public EveId Item { get; }
    public string Copy { get; }
    public PNHeldMovesetDefinition Moveset { get; }
    public PNHeldGrip(EveId item, string copy, PNHeldMovesetDefinition moveset) { Item = item; Copy = copy; Moveset = moveset ?? throw new ArgumentNullException(nameof(moveset)); }
    public bool Is(EveId item, string copy, PNHeldMovesetDefinition moveset) => Item == item && Copy == copy && ReferenceEquals(Moveset, moveset);
}

public partial class PNSandboxSkill
{
    private PNHeldMoveset running;
    private PNSkillBindingLease holdLease;
    private PNStat holdStat;
    private IReadOnlyList<EveStatModifier> holdModifiers = Array.Empty<EveStatModifier>();
    // On the authority and on the owner's machine; null with empty hands, or with something that gives no buttons.
    public PNHeldGrip Hold { get; private set; }
    // Authority: the weapon's own object.
    public PNHeldMoveset Running => running;
    // Raised after `Hold` changed, on the authority and on the owner's machine.
    public event Action HoldChanged;
    // The hand is about to change and waits for the running strike: no button starts another one.
    public bool SwapPending { get; private set; }
    // Evidence for checks.
    public int Entered { get; private set; }
    public int Exited { get; private set; }
    public PNHeldExit LastExit { get; private set; }

    private bool CastRuns => ExecutingProfile.IsValid;
    // Whether what is held could be changed right now: nothing runs that has to be finished first.
    public bool CanChangeHands => Hold == null || !CastRuns || Hold.Moveset.Release == PNSkillTransition.CancelCurrent;
    // The owner's machine: another thing was selected and waits for the strike this machine still shows, so no button starts one more of the old kind (what `LetGo` does on the authority).
    public void AwaitSwap(bool waits) { if (!HasGameplayAuthority) SwapPending = waits; }

    // Authority: this is in the hand now. False while it has to wait (a strike is being finished, the body may not change yet): ask again next frame. Throws when the moveset cannot be held.
    public bool Take(EveId item, string copy, PNHeldMovesetDefinition moveset, IReadOnlyList<EveStatModifier> modifiers)
    {
        if (moveset == null) throw new ArgumentNullException(nameof(moveset));
        if (!HasGameplayAuthority || !IsReady || Bindings == null) return false;
        modifiers = modifiers ?? Array.Empty<EveStatModifier>();
        if (Hold != null && Hold.Is(item, copy, moveset))
        {
            SwapPending = false;
            // The same thing with other numbers (a level, a gem): not a new hold, but the strike that runs keeps its numbers to its end.
            if (!holdModifiers.SequenceEqual(modifiers)) { if (CastRuns) return false; SetHeldStats(modifiers); }
            return true;
        }
        if (Hold != null && !LetGo(PNHeldExit.Switched)) return false;
        SwapPending = false;
        // A strike of empty hands does not exist, so what runs here can only be something the body itself does.
        var receipt = Bindings.AcquireOverride(PNHeldItemIds.LeaseOwner, new PNSkillOverrideRequest(moveset.Slots, 0, moveset.Apply, moveset.Release, copy));
        if (receipt.Status == PNSkillBindingReceiptStatus.Failed) throw receipt.Error ?? new InvalidOperationException("Held moveset " + moveset.Id + " was refused.");
        holdLease = receipt.Lease;
        try
        {
            SetHeldStats(modifiers);
            Hold = new PNHeldGrip(item, copy, moveset);
            GiveOwn(moveset);
            running = content.HeldMovesetTypes().GetEffective(moveset.Implementation).Create(new PNHeldMovesetContext(this, moveset, content, item, copy));
            Entered++; running.Enter();
        }
        catch { DropHold(); throw; }
        RaiseHoldChanged();
        return true;
    }

    // Authority: the hand is empty, or about to hold something else. False while a strike has to be finished first.
    public bool LetGo(PNHeldExit reason)
    {
        if (Hold == null) { SwapPending = false; return true; }
        bool cut = reason == PNHeldExit.Died || reason == PNHeldExit.LeftWorld || Hold.Moveset.Release == PNSkillTransition.CancelCurrent;
        if (CastRuns && !cut)
        {
            if (!SwapPending) { SwapPending = true; ReleaseButtons(); }
            // Letting go of the button may have ended it (a held stream).
            if (CastRuns) return false;
        }
        if (CastRuns) CancelBindingExecution();
        Exited++; LastExit = reason;
        try { running?.Exit(reason); }
        catch (Exception error) { Debug.LogException(error, this); }
        try { EndOwnStates(); }
        catch (Exception error) { Debug.LogException(error, this); }
        finally { DropHold(); }
        RaiseHoldChanged();
        return true;
    }

    // ---- what the moveset declares for itself (PNHeldOwnData) ----
    private PNHeldOwnData own = PNHeldOwnData.Empty;
    private void GiveOwn(PNHeldMovesetDefinition moveset)
    {
        own = PNHeldMovesets.OwnOf(content, moveset);
        if (own.Abilities.Count == 0) return;
        ProvideAbilities(own.Abilities); BindStateEffects(Abilities, own.Effects);
        // The owner's machine may know such a State as on already (its image came first).
        if (!HasGameplayAuthority) foreach (var effect in own.Effects) if (Abilities.IsActive(effect.State)) foreach (var look in effect.LookIds) SetLook(look, true);
    }
    // A form belongs to what is held: every State of the moveset that is on ends with it, while its weapon still hears of it. Cooldowns go on. What should stay longer is a Buff the weapon grants in `Exit`.
    private void EndOwnStates()
    {
        foreach (var ability in own.Abilities)
            if (ability.Kind == PNAbilityKind.State && Abilities.Defines(ability.Id)) foreach (var state in Abilities.GetStates(ability.Id)) if (state.IsActive) state.End();
    }
    private void TakeOwnBack()
    {
        if (ReferenceEquals(own, PNHeldOwnData.Empty) || own.Abilities.Count == 0) { own = PNHeldOwnData.Empty; return; }
        own = PNHeldOwnData.Empty; UnbindStateEffects(); ProvideAbilities(Array.Empty<PNAbilityDefinition>());
    }
    // The Buffs of the moveset's States, granted to the body itself (authority only; the engine calls this).
    protected override IDisposable StartStateBuff(EveId buffId)
    {
        if (Hold == null) throw new InvalidOperationException("Nothing is held that could grant " + buffId + ".");
        var skill = content.Skills.ResolveIdentity(Hold.Moveset.Id);
        return new PNOwnedBuff(new PNSkillActionContext(this, skill, GetData(skill), content, new[] { GetComponent<PNStat>() }, null, CurrentInvocation), buffId);
    }
    protected override bool KeepsStateEffects(EveId state) => running != null && running.KeepsStateEffects(state);
    internal void ReleaseHeldEffects(EveId state, PNAbilityChangeReason reason) => ReleaseStateEffects(state, reason);

    // Lets go of every button held down: what runs on without the button runs on, and a press is needed to start again.
    public void ReleaseButtons() { foreach (var button in slots) ReleaseButton(button); }
    // Takes back everything the hold gave, in the order that leaves nothing behind: the buttons, the stats, the weapon's object.
    private void DropHold()
    {
        var lease = holdLease; var old = running; holdLease = null; running = null; Hold = null; SwapPending = false;
        try { TakeOwnBack(); } catch (Exception error) { Debug.LogException(error, this); }
        try { lease?.Dispose(); } catch (Exception error) { Debug.LogException(error, this); }
        try { SetHeldStats(Array.Empty<EveStatModifier>()); } catch (Exception error) { Debug.LogException(error, this); }
        try { old?.Dispose(); } catch (Exception error) { Debug.LogException(error, this); }
    }
    // The body is unloaded: its bindings and stats go by themselves.
    private void AbandonHold()
    {
        var old = running; running = null; holdLease = null; holdStat = null; holdModifiers = Array.Empty<EveStatModifier>(); Hold = null; SwapPending = false; heldData.Clear();
        own = PNHeldOwnData.Empty; UnbindStateEffects();
        try { old?.Dispose(); } catch (Exception error) { Debug.LogException(error, this); }
    }
    private void SetHeldStats(IReadOnlyList<EveStatModifier> modifiers)
    {
        if (holdStat == null) holdStat = GetComponent<PNStat>();
        if (holdStat != null && holdStat.IsReady)
        {
            if (modifiers.Count != 0) holdStat.SetSource(PNHeldItemIds.Source, modifiers);
            else if (holdModifiers.Count != 0) holdStat.RemoveSource(PNHeldItemIds.Source);
        }
        holdModifiers = modifiers.ToArray();
    }
    private void RaiseHoldChanged()
    { foreach (Action observer in HoldChanged?.GetInvocationList() ?? Array.Empty<Delegate>()) try { observer(); } catch (Exception error) { Debug.LogException(error, this); } }

    // The owner's machine: what the authority's image says is held, or what this machine expects it to say (PNSkillOwnerView.ExpectHold). The gesture on the old thing ends here too, also between two of a kind whose buttons are the same.
    public void MirrorHold(EveId item, string copy, EveId moveset)
    {
        if (content == null || EveRegistrySession.IsReady && EveRegistrySession.Context.HasAuthority) return;
        SwapPending = false;
        PNHeldMovesetDefinition definition = null;
        if (moveset.IsValid && !content.HeldMovesets().TryGet(moveset, out definition)) return;
        if (definition == null ? Hold == null : Hold != null && Hold.Is(item, copy, definition)) return;
        // The same thing, which the authority has just given its mark (PNItemCopies): nothing left the hand.
        if (Hold != null && definition != null && Hold.Copy == null && Hold.Item == item && ReferenceEquals(Hold.Moveset, definition)) { Hold = new PNHeldGrip(item, copy, definition); RaiseHoldChanged(); return; }
        ReleaseButtons();
        // The authority cut its strike with the item (LetGo); this machine's guess of it ends too.
        if (Hold != null && Hold.Moveset.Release == PNSkillTransition.CancelCurrent && CastRuns) CancelBindingExecution();
        TakeOwnBack();
        Hold = definition == null ? null : new PNHeldGrip(item, copy, definition);
        if (definition != null) GiveOwn(definition);
        RaiseHoldChanged();
    }

    public override void OnHitConfirmed(PNSkillActionContext context, PNStat target, PNDamageResult result)
    {
        base.OnHitConfirmed(context, target, result);
        if (running != null && context != null && Hold.Moveset.Uses(context.SkillId, content)) running.OnHitConfirmed(context, target, result);
    }
    protected override void OnAbilityEnded(EveId state, PNAbilityChangeReason reason)
    { base.OnAbilityEnded(state, reason); running?.OnAbilityEnded(state, reason); }
}
