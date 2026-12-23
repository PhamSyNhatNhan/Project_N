#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: What each player holds (Docs/SandboxControlsPlan.md 5). One service per play session.
//     - Every machine: its own player's selected quick slot comes from the bag screen (`SelectLocal`); a change (or a new world) is sent once as `project_n:item_select {slot, n}`. A client's own hand changes at once
//       (PNSkillOwnerView.ExpectHold) and is set right by the host's answer.
//     - Host (or offline) only: for every sandbox body (PNSandboxSkill) in a world with `project_n:item_use`, the item in the selected bag slot is put in its hand every frame (`Take`, `LetGo`): the body keeps the
//       one state "what is held", with its buttons, stats and moveset. This service only says WHAT should be held; when it may change (a strike runs, the body enters a world) is the body's answer.
//     - Copies: an item whose moveset counts something per copy (PNItemCopies) gets its mark from the host the first time it is held.
//     - Every machine: how long each marked item its own player used still recovers (`RecoversIn`), also while it is put away, on a dead body or in another world. A picture for the quick bar only.
//     - `HeldOf(body)` answers "what is in this body's hand": on the host what it really holds (a strike that is being finished still has its own tool), on a client its own player's selection.
// VI: Món đang cầm của từng người chơi. Máy chủ mỗi khung nói thân sandbox nên cầm món nào; thân giữ trạng thái "đang cầm" và tự quyết khi nào đổi được. Máy khách chỉ báo ô đang chọn.
public sealed class PNHeldItemService : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNHeldItemService> services = new Dictionary<EveSessionContext, PNHeldItemService>();
    public static PNHeldItemService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    // What a body was last told to hold, so its modifiers are worked out once.
    private sealed class Told { public PNSandboxSkill Hand; public PNHeldItemPart Part; public PNItemStack Stack; public int Slot, Answer; public IReadOnlyList<EveStatModifier> Modifiers; }
    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    // Host: the quick slot each person selected (kept across worlds).
    private readonly Dictionary<string, (int Slot, int Number)> selected = new Dictionary<string, (int Slot, int Number)>();
    private readonly Dictionary<EveEntityId, Told> told = new Dictionary<EveEntityId, Told>();
    // Movesets a body refused: said once, not every frame.
    private readonly HashSet<EveId> failed = new HashSet<EveId>();
    // This machine's own selection, and what was last sent for it.
    public int LocalSelected { get; private set; }
    private (int Slot, Guid World)? sent;
    // A client's selections are numbered, so it knows which one the host's image of its hand answers; it waits for the answer to the last one until then.
    private int number;
    private double waitsUntil;
    // Evidence for checks.
    public int Granted { get; private set; }

    public PNHeldItemService(EveSessionContext session, PNContainerService containers)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        services[session] = this;
    }
    public void Dispose()
    {
        foreach (var h in told.Values) PutAway(h.Hand);
        told.Clear(); selected.Clear();
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    // The bag screen of this machine: its player's selection in the world it is in.
    public void SelectLocal(int slot, EveWorldContext world, PNSyncService sync)
    {
        // Another slot: the button that is held down belongs to the old thing. Let go here, before the host hears of the change, so both machines end the gesture and it has to be pressed again.
        var hand = LocalHand(); if (LocalSelected != slot) hand?.ReleaseButtons();
        LocalSelected = slot;
        if (world == null || sync == null) return;
        if (!sent.HasValue || sent.Value.Slot != slot || sent.Value.World != world.InstanceId)
            try
            {
                var view = hand != null ? hand.GetComponent<PNSkillOwnerView>() : null; number = Math.Max(number, view != null ? view.HoldAnswer : 0) + 1;
                sync.Send(PNSyncTarget.Session, PNHeldItemIds.SelectCommand, new JObject { ["slot"] = slot, ["n"] = number });
                // Only a swap in the hand goes ahead of the host; a body that just came into a world holds what the host gives it.
                waitsUntil = !Session.HasAuthority && sent.HasValue && sent.Value.World == world.InstanceId ? Time.realtimeSinceStartupAsDouble + PNSkillOwnerView.ExpectSeconds : 0;
                sent = (slot, world.InstanceId);
            }
            catch (Exception error) { Debug.LogException(error); }
        if (waitsUntil > 0 && hand != null) GoAhead(hand);
    }
    // A client: its own hand changes before the host answers, as soon as the strike it still shows is over.
    private void GoAhead(PNSandboxSkill hand)
    {
        if (!hand.TryGetComponent<PNSkillOwnerView>(out var view) || !hand.TryGetComponent<EveEntityLoader>(out var body)) { waitsUntil = 0; return; }
        if (view.HoldAnswer >= number || Time.realtimeSinceStartupAsDouble > waitsUntil) { waitsUntil = 0; hand.AwaitSwap(false); return; }
        if (containers.Find(PNContainerService.BagOf(PNPlayerProfileService.PlayerId, body.LoadContext.Identity.World)) == null) return;
        var part = Selected(body, out var stack, out _);
        var moveset = part == null ? null : Session.Registry.HeldMovesets().GetEffective(part.Moveset);
        if (view.ExpectHold(number, stack?.Item ?? default, CopyOf(moveset, stack), moveset)) waitsUntil = 0;
        else hand.AwaitSwap(!hand.CanChangeHands);
    }
    // The mark that names the copy in the hand; null for an item whose copies are all alike (and for one the host has not marked yet).
    private string CopyOf(PNHeldMovesetDefinition moveset, PNItemStack stack) => moveset != null && PNItemCopies.Needed(Session.Registry, moveset) ? PNItemCopies.MarkOf(stack) : null;

    // ---- how long a marked item still recovers ----
    private readonly Dictionary<string, (double Left, PNAbilityCollection From)> recovering = new Dictionary<string, (double Left, PNAbilityCollection From)>();
    private readonly Dictionary<string, double> reported = new Dictionary<string, double>();
    // Seconds until this item of this machine's player has a use again; 0 when it has one, or when it does not count its own.
    public double RecoversIn(PNItemStack stack) { var mark = PNItemCopies.MarkOf(stack); return mark != null && recovering.TryGetValue(mark, out var r) ? r.Left : 0d; }
    private void CountRecovery(float delta)
    {
        // What the body itself says comes first; what it does not know (it was made anew, it is dead or between two worlds) goes on counting here.
        var known = LocalHand()?.Abilities; if (known != null && known.IsDisposed) known = null; reported.Clear();
        if (known != null)
        {
            foreach (var ability in known.PutAwayCopies) Report(ability);
            foreach (var ability in known.Instances) if (ability.Definition.Scope == PNBuffInstanceScope.Source) Report(ability);
        }
        foreach (var pair in reported) if (pair.Value > 0d) recovering[pair.Key] = (pair.Value, known);
        foreach (var mark in recovering.Keys.ToArray())
        {
            if (reported.TryGetValue(mark, out double left) && left > 0d) continue;
            var was = recovering[mark]; double rest = was.Left - delta;
            // The body that counted it has it ready (or full, so it no longer lists it).
            if (rest <= 0d || reported.ContainsKey(mark) || known != null && ReferenceEquals(was.From, known)) recovering.Remove(mark); else recovering[mark] = (rest, was.From);
        }
    }
    // Several Abilities of one item: the one that takes longest.
    private void Report(PNAbility ability)
    {
        if (ability.Source.Length == 0) return;
        double left = ability.Amount == 0 ? ability.CooldownRemaining : 0d;
        if (!reported.TryGetValue(ability.Source, out double other) || left > other) reported[ability.Source] = left;
    }

    // Host: a person's selection arrived.
    public void Select(long owner, int slot, int number = 0)
    {
        if (!Session.HasAuthority) return;
        var person = PNPlayerDirectories.Current.PlayerIdOf(owner); if (person == null) return;
        selected[person] = (slot, number);
        // At once and not with the next frame: a press sent right behind the selection means the new thing.
        foreach (var body in Session.Entities.Snapshot())
            if (body != null && body.IsReady && body.LoadContext != null && body.LoadContext.Identity.OwnerId == owner && body.TryGetComponent<PNSandboxSkill>(out var hand) && hand.IsReady
                && body.TryGetComponent<EveEntityIdentity>(out var identity) && identity.HasId)
                try { Apply(identity.Id, body, hand); } catch (Exception error) { Debug.LogException(error, hand); }
    }
    public int SelectedOf(string person) => person != null && selected.TryGetValue(person, out var s) ? s.Slot : 0;
    // Host: the last selection of its player that this body's hand answers.
    public int AnswerOf(EveEntityLoader body) => body != null && body.TryGetComponent<EveEntityIdentity>(out var identity) && identity.HasId && told.TryGetValue(identity.Id, out var h) ? h.Answer : 0;
    private void Answer(EveEntityLoader body, Told h)
    {
        var person = PNPlayerDirectories.Current.PlayerIdOf(body.LoadContext.Identity.OwnerId); int n = person != null && selected.TryGetValue(person, out var s) ? s.Number : 0;
        if (h.Answer == n) return; h.Answer = n; if (body.TryGetComponent<PNSkillOwnerView>(out var view)) view.Resync();
    }

    private PNSandboxSkill LocalHand()
    {
        var local = PNLocalWorldContext.Current; var body = local != null && ReferenceEquals(local.Session, Session) ? local.Actor : null;
        return body != null && body.IsReady && body.TryGetComponent<PNSandboxSkill>(out var hand) ? hand : null;
    }

    // The held part of what this body holds now, or null.
    public PNHeldItemPart PartOf(EveEntityLoader body) => HeldOf(body, out _);
    // And the stack it is (its level and gems add to its modifiers, IT8).
    public PNHeldItemPart HeldOf(EveEntityLoader body, out PNItemStack stack)
    {
        stack = null;
        if (body == null || !body.IsReady || body.LoadContext == null) return null;
        if (!Session.HasAuthority) return body.LoadContext.Identity.OwnerId == Session.LocalOwnerId.GetValueOrDefault(-1) ? Selected(body, out stack, out _) : null;
        // What the body really holds: while a strike is being finished this is still the item it was begun with.
        if (!body.TryGetComponent<PNSandboxSkill>(out var hand) || hand.Hold == null) return null;
        var identity = body.GetComponent<EveEntityIdentity>();
        if (identity == null || !told.TryGetValue(identity.Id, out var h) || !ReferenceEquals(h.Hand, hand)) return null;
        stack = h.Stack; return h.Part;
    }
    // The thing itself, for whoever uses it: its registered item, the stack and the bag slot it stands in.
    public bool InHand(EveEntityLoader body, out PNItemEntry entry, out PNItemStack stack, out int slot)
    {
        entry = null; slot = -1; if (HeldOf(body, out stack) == null || stack == null) return false;
        slot = Session.HasAuthority ? told[body.GetComponent<EveEntityIdentity>().Id].Slot : LocalSelected;
        return PNItemCatalog.Of(Session.Registry).TryGet(stack.Item, out entry);
    }
    // What stands in the quick slot this body's player selected.
    private PNHeldItemPart Selected(EveEntityLoader body, out PNItemStack stack, out int slot)
    {
        stack = null; slot = -1;
        var identity = body.LoadContext.Identity; var world = identity.World; if (world == null) return null;
        string person;
        if (Session.HasAuthority) { person = PNPlayerDirectories.Current.PlayerIdOf(identity.OwnerId); slot = SelectedOf(person); }
        else { person = PNPlayerProfileService.PlayerId; slot = LocalSelected; }
        if (person == null) return null;
        if (Session.HasAuthority && PNItemUseService.Of(Session)?.IsEnabled(world) != true) return null;
        var bag = containers.Find(PNContainerService.BagOf(person, world));
        if (bag == null || slot < 0 || slot >= bag.Count || bag[slot] == null) return null;
        var part = PNItemCatalog.Of(Session.Registry).TryGet(bag[slot].Item, out var entry) ? entry.PartsOf<PNHeldItemPart>().FirstOrDefault() : null;
        if (part != null) stack = bag[slot];
        return part;
    }

    // Every frame; what is in the hands is the host's.
    public void Tick()
    {
        CountRecovery(Time.deltaTime);
        if (!Session.HasAuthority || Session.Registry == null) return;
        var seen = new HashSet<EveEntityId>();
        foreach (var body in Session.Entities.Snapshot())
        {
            if (body == null || !body.IsReady || body.LoadContext == null || !body.TryGetComponent<PNSandboxSkill>(out var hand) || !hand.IsReady) continue;
            var identity = body.GetComponent<EveEntityIdentity>(); if (identity == null || !identity.HasId) continue;
            seen.Add(identity.Id);
            try { Apply(identity.Id, body, hand); }
            catch (Exception error) { Debug.LogException(error, hand); }
        }
        foreach (var id in told.Keys.Where(x => !seen.Contains(x)).ToList()) told.Remove(id);
    }

    private void Apply(EveEntityId id, EveEntityLoader body, PNSandboxSkill hand)
    {
        // A body between two worlds, or still entering one, keeps things as they are; the transfer itself puts its item away (PutAway).
        if (!body.LoadContext.CanMutate || !PNWorldGameplay.CanExecute(hand)) return;
        if (!told.TryGetValue(id, out var h) || !ReferenceEquals(h.Hand, hand)) told[id] = h = new Told { Hand = hand, Slot = -1 };
        if (body.GetComponent<PNStat>()?.IsDead == true) { hand.LetGo(PNHeldExit.Died); return; }
        var part = Selected(body, out var stack, out int slot);
        if (part != null && failed.Contains(part.Moveset)) part = null;
        if (part == null)
        {
            // The same quick slot stands empty: the thing itself is gone (dropped, used up, given away).
            if (hand.LetGo(slot == h.Slot ? PNHeldExit.Gone : PNHeldExit.Switched)) { h.Part = null; h.Stack = null; h.Modifiers = null; h.Slot = slot; Answer(body, h); }
            return;
        }
        // Another item, or the same one upgraded or with another gem (IT8), has other numbers.
        var modifiers = ReferenceEquals(h.Part, part) && Equals(h.Stack, stack) && h.Modifiers != null ? h.Modifiers
            : PNItemStats.Of(Session.Registry, stack, part.Modifiers).Select(m => new EveStatModifier(m.Stat, m.Value, m.Group)).ToList();
        var moveset = Session.Registry.HeldMovesets().GetEffective(part.Moveset);
        int entered = hand.Entered;
        if (PNItemCopies.Needed(Session.Registry, moveset) && PNItemCopies.MarkOf(stack) == null)
        {
            var marked = PNItemCopies.Marked(stack); var bag = PNContainerService.BagOf(PNPlayerDirectories.Current.PlayerIdOf(body.LoadContext.Identity.OwnerId), body.LoadContext.Identity.World);
            var written = containers.World.Apply(new PNItemTransaction(new PNItemReplace(bag, slot, stack, marked)));
            if (!written.Ok) { Debug.LogWarning("Item " + stack.Item + " could not be marked: " + written.Refusal); return; }
            stack = marked;
        }
        try { if (!hand.Take(stack.Item, CopyOf(moveset, stack), moveset, modifiers)) return; }
        catch (Exception error) { failed.Add(part.Moveset); Debug.LogException(error, hand); return; }
        if (hand.Entered != entered) Granted++;
        h.Part = part; h.Stack = stack; h.Slot = slot; h.Modifiers = modifiers; Answer(body, h);
    }

    // Host: this body leaves its world (a transfer is about to read its state, the session ends). What it holds is put away at once and comes back by itself where it may hold again.
    public void PutAway(EveEntityLoader body) { if (body != null && body.TryGetComponent<PNSandboxSkill>(out var hand)) PutAway(hand); }
    private static void PutAway(PNSandboxSkill hand)
    {
        if (hand == null || hand.Hold == null || !hand.IsReady || !hand.TryGetComponent<EveEntityLoader>(out var body) || body.LoadContext == null || !body.LoadContext.CanMutate) return;
        hand.LetGo(PNHeldExit.LeftWorld);
    }
}

public sealed class PNHeldItemSelectHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNHeldItemService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["slot"]?.Type != JTokenType.Integer) return;
        long slot = (long)p["slot"]; if (slot < 0 || slot >= PNContainerLimits.MaxSlots) return;
        long number = p["n"]?.Type == JTokenType.Integer ? (long)p["n"] : 0; if (number < 0 || number > int.MaxValue) return;
        service.Select(context.SenderOwnerId, (int)slot, (int)number);
    }
}
#endif
