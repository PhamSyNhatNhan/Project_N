#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: What each player holds (Docs/ItemFoundationPlan.md 0.20-0.21). One service per play session.
//     - Every machine: its own player's selected quick slot comes from the bag screen (`SelectLocal`); a change (or a new world) is sent once as `project_n:item_select {slot}`.
//     - Host (or offline) only: for every player in a world with `project_n:item_use`, the item in the selected bag slot is held. Its `project_n:held` part binds its profile to its slot through a binding
//       lease (owner `project_n:held_item`) and its modifiers are the stat source `project_n:held_item`. Both follow the selection, the bag and the world every frame and go when the item, the
//       selection or the world goes. The owner's client sees the binding through its skill's owner image (`project_n:skill_sync`); nothing else is sent.
//     - `PartOf(body)` answers "what does this body hold" on any machine (the host from the selection it was told, a client for its own player from its own screen), for the control layout.
// VI: Món đang cầm của từng người chơi. Máy chủ gắn bộ kỹ năng của món vào ô và cộng chỉ số khi món còn được chọn; máy khách chỉ báo ô đang chọn.
public sealed class PNHeldItemService : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNHeldItemService> services = new Dictionary<EveSessionContext, PNHeldItemService>();
    public static PNHeldItemService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    private sealed class Held
    {
        public EveEntityLoader Body; public PNSkillBindingState Bindings; public PNSkillBindingLease Lease; public EveId Slot, Profile;
        public PNStat Stat; public PNHeldItemPart StatPart; public PNItemStack StatStack; public bool StatApplied;
    }
    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    // Host: the quick slot each person selected (kept across worlds).
    private readonly Dictionary<string, int> selected = new Dictionary<string, int>();
    private readonly Dictionary<EveEntityId, Held> held = new Dictionary<EveEntityId, Held>();
    private readonly HashSet<EveId> failedProfiles = new HashSet<EveId>();
    // This machine's own selection, and what was last sent for it.
    public int LocalSelected { get; private set; }
    private (int Slot, Guid World)? sent;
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
        foreach (var h in held.Values) Release(h, true);
        held.Clear(); selected.Clear();
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    // The bag screen of this machine: its player's selection in the world it is in.
    public void SelectLocal(int slot, EveWorldContext world, PNSyncService sync)
    {
        LocalSelected = slot;
        if (world == null || sync == null || sent.HasValue && sent.Value.Slot == slot && sent.Value.World == world.InstanceId) return;
        try { sync.Send(PNSyncTarget.Session, PNHeldItemIds.SelectCommand, new JObject { ["slot"] = slot }); sent = (slot, world.InstanceId); }
        catch (Exception error) { Debug.LogException(error); }
    }
    // Host: a person's selection arrived.
    public void Select(long owner, int slot)
    {
        if (!Session.HasAuthority) return;
        var person = PNPlayerDirectories.Current.PlayerIdOf(owner); if (person == null) return;
        selected[person] = slot;
    }
    public int SelectedOf(string person) => person != null && selected.TryGetValue(person, out var slot) ? slot : 0;

    // The held part of what this body holds now, or null.
    public PNHeldItemPart PartOf(EveEntityLoader body) => HeldOf(body, out _);
    // And the stack it is (its level and gems add to its modifiers, IT8).
    public PNHeldItemPart HeldOf(EveEntityLoader body, out PNItemStack stack)
    {
        stack = null;
        if (body == null || !body.IsReady || body.LoadContext == null) return null;
        var identity = body.LoadContext.Identity; var world = identity.World; if (world == null) return null;
        string person; int slot;
        if (Session.HasAuthority) { person = PNPlayerDirectories.Current.PlayerIdOf(identity.OwnerId); slot = SelectedOf(person); }
        else { if (identity.OwnerId != Session.LocalOwnerId.GetValueOrDefault(-1)) return null; person = PNPlayerProfileService.PlayerId; slot = LocalSelected; }
        if (person == null) return null;
        if (Session.HasAuthority && PNItemUseService.Of(Session)?.IsEnabled(world) != true) return null;
        var bag = containers.Find(PNContainerService.BagOf(person, world));
        if (bag == null || slot < 0 || slot >= bag.Count || bag[slot] == null) return null;
        var part = PNItemCatalog.Of(Session.Registry).TryGet(bag[slot].Item, out var entry) ? entry.PartsOf<PNHeldItemPart>().FirstOrDefault() : null;
        if (part != null) stack = bag[slot];
        return part;
    }

    // Host only, every frame.
    public void Tick()
    {
        if (!Session.HasAuthority || Session.Registry == null) return;
        var seen = new HashSet<EveEntityId>();
        foreach (var body in Session.Entities.Snapshot())
        {
            if (body == null || !body.IsReady || !PNEntityRoles.IsPlayer(body)) continue;
            var identity = body.GetComponent<EveEntityIdentity>(); if (identity == null || !identity.HasId) continue;
            var part = HeldOf(body, out var stack);
            if (part == null && !held.ContainsKey(identity.Id)) continue;
            seen.Add(identity.Id);
            Apply(identity.Id, body, part, stack);
        }
        foreach (var id in held.Keys.Where(x => !seen.Contains(x)).ToList()) { Release(held[id], true); held.Remove(id); }
    }

    private void Apply(EveEntityId id, EveEntityLoader body, PNHeldItemPart part, PNItemStack stack)
    {
        var skill = body.GetComponent<PNPlayerSkill>(); var stat = body.GetComponent<PNStat>();
        if (!held.TryGetValue(id, out var h)) held[id] = h = new Held { Body = body };
        // A body that was loaded again has a new binding state and stat: what was given to the old one went with it.
        if (h.Bindings != null && skill != null && !ReferenceEquals(h.Bindings, skill.Bindings)) { h.Lease = null; h.Bindings = null; h.Slot = h.Profile = default; }
        if (h.Stat != null && !ReferenceEquals(h.Stat, stat)) { h.Stat = null; h.StatPart = null; h.StatStack = null; h.StatApplied = false; }
        var slot = part?.Slot ?? default; var profile = part?.Profile ?? default;
        // A body still entering a world (a transfer, a world just built from a save) may not change its bindings yet: it is asked again next frame.
        if (skill != null && skill.IsReady && skill.Bindings != null && (h.Slot != slot || h.Profile != profile) && (part == null || PNWorldGameplay.CanExecute(skill)))
        {
            ReleaseLease(h);
            if (part != null && !failedProfiles.Contains(profile))
            {
                try
                {
                    var receipt = skill.Bindings.AcquireOverride(PNHeldItemIds.LeaseOwner, new PNSkillOverrideRequest(new[] { new KeyValuePair<EveId, EveId>(slot, profile) }));
                    if (receipt.Status == PNSkillBindingReceiptStatus.Failed) { failedProfiles.Add(profile); Debug.LogException(receipt.Error ?? new InvalidOperationException("Held profile " + profile + " was refused."), skill); }
                    else { h.Lease = receipt.Lease; Granted++; }
                }
                catch (Exception error) { failedProfiles.Add(profile); Debug.LogException(error, skill); }
            }
            h.Bindings = skill.Bindings; h.Slot = slot; h.Profile = profile;
        }
        // Another item, or the same one upgraded or with another gem (IT8), changes the source.
        if (stat != null && stat.IsReady && body.LoadContext.CanMutate && (!ReferenceEquals(h.StatPart, part) || !Equals(h.StatStack, stack)))
        {
            try
            {
                var modifiers = part == null ? null : PNItemStats.Of(Session.Registry, stack, part.Modifiers).Select(m => new EveStatModifier(m.Stat, m.Value, m.Group)).ToList();
                if (modifiers != null && modifiers.Count > 0) { stat.SetSource(PNHeldItemIds.Source, modifiers); h.StatApplied = true; }
                else if (h.StatApplied) { stat.RemoveSource(PNHeldItemIds.Source); h.StatApplied = false; }
            }
            catch (Exception error) { Debug.LogException(error, stat); }
            h.Stat = stat; h.StatPart = part; h.StatStack = stack;
        }
    }
    private static void ReleaseLease(Held h)
    {
        var lease = h.Lease; h.Lease = null;
        try { lease?.Dispose(); } catch (Exception error) { Debug.LogException(error); }
    }
    private static void Release(Held h, bool stat)
    {
        ReleaseLease(h);
        if (!stat || !h.StatApplied || h.Stat == null || !h.Stat.IsReady || h.Body == null || h.Body.LoadContext == null || !h.Body.LoadContext.CanMutate) return;
        try { h.Stat.RemoveSource(PNHeldItemIds.Source); } catch (Exception error) { Debug.LogException(error, h.Stat); }
        h.StatApplied = false;
    }
}

public sealed class PNHeldItemSelectHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNHeldItemService.Of(context.Session);
        if (service == null || !(context.Payload is JObject p) || p["slot"]?.Type != JTokenType.Integer) return;
        long slot = (long)p["slot"]; if (slot < 0 || slot >= PNContainerLimits.MaxSlots) return;
        service.Select(context.SenderOwnerId, (int)slot);
    }
}
#endif
