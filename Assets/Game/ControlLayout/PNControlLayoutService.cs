#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Which control layout each player has right now (Docs/ItemFoundationPlan.md 3.9, IT6), derived every frame from the player's state and nothing else. The host (and offline) works it out for every
//     player, so a slot that is closed is refused there too; a client works it out for its own player from what it was sent. The service closes the skill slots and cuts an item use; the screen asks it
//     what to show. Nothing here is saved or sent.
// VI: Bộ điều khiển của từng người chơi lúc này, suy ra mỗi khung hình từ trạng thái. Máy chủ tính cho mọi người (ô đóng cũng bị từ chối ở đó); máy khách tính cho người của mình.
public sealed class PNControlLayoutService : IDisposable
{
    private static readonly Dictionary<EveSessionContext, PNControlLayoutService> services = new Dictionary<EveSessionContext, PNControlLayoutService>();
    public static PNControlLayoutService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    private sealed class Subject : IPNControlSubject
    {
        private readonly PNContainerService containers;
        private readonly string owner;
        private readonly EveWorldContext world;
        private readonly EveEntityLoader body;
        private readonly PNHeldItemService held;
        public PNStat Stat { get; }
        public Subject(PNContainerService containers, string owner, EveWorldContext world, EveEntityLoader body, PNHeldItemService held)
        { this.containers = containers; this.owner = owner; this.world = world; this.body = body; this.held = held; Stat = body.GetComponent<PNStat>(); }
        public bool Holds(EveId containerType)
        {
            var container = containers.Find(new PNContainerKey(containerType, owner));
            if (container == null) return false;
            for (int i = 0; i < container.Count; i++) if (container[i] != null) return true;
            return false;
        }
        // Every machine holds the host's feature set of a world.
        public bool WorldHas(EveId feature)
        {
            try { return PNWorldRuntime.Resolve(world.Session)?.Get(world).Features.Has(feature) == true; }
            catch (InvalidOperationException) { return false; }
        }
        // The slot is bound to the profile of the held item (on a client: as the host's image says), so the slot never opens on the character's own skill.
        public bool Grants(EveId slot)
        {
            var part = held?.PartOf(body); var skill = body.GetComponent<PNPlayerSkill>();
            if (part == null || part.Slot != slot || skill == null || skill.Bindings == null || !skill.Bindings.TryGet(slot, out var bound)) return false;
            var registry = body.LoadContext.Identity.World.Session.Registry;
            return registry.Get<PNSkillBindingProfile>().GetEffective(bound).Id == registry.Get<PNSkillBindingProfile>().GetEffective(part.Profile).Id;
        }
    }

    public EveSessionContext Session { get; }
    private readonly PNContainerService containers;
    private PNControlLayoutSet set;
    // What the last tick applied, for the screen.
    private readonly Dictionary<EveEntityLoader, PNControlLayoutDefinition> applied = new Dictionary<EveEntityLoader, PNControlLayoutDefinition>();
    private bool failed;

    public PNControlLayoutService(EveSessionContext session, PNContainerService containers)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        this.containers = containers ?? throw new ArgumentNullException(nameof(containers));
        services[session] = this;
    }
    public void Dispose()
    {
        foreach (var body in applied.Keys) if (body != null) { var skill = body.GetComponent<PNPlayerSkill>(); skill?.SetClosedSlots(null); skill?.SetSlotKeys(null); }
        applied.Clear();
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    // The layout the player's state gives now (not the one last applied), or null.
    public PNControlLayoutDefinition Resolve(EveEntityLoader body)
    {
        if (set == null) set = new PNControlLayoutSet(Session.Registry);
        if (set.Count == 0 || body == null || !body.IsReady || body.LoadContext == null) return null;
        var identity = body.LoadContext.Identity; var world = identity.World;
        if (world == null) return null;
        string person = Session.HasAuthority ? PNPlayerDirectories.Current.PlayerIdOf(identity.OwnerId) : PNPlayerProfileService.PlayerId;
        if (person == null) return null;
        return set.Active(new Subject(containers, person + "@" + world.DefinitionId, world, body, PNHeldItemService.Of(Session)), Failed);
    }
    private void Failed(Exception error) { if (!failed) { failed = true; Debug.LogException(error); } }
    // The layout the screen shows for this body (what its skill was last told).
    public PNControlLayoutDefinition Applied(EveEntityLoader body) => body != null && applied.TryGetValue(body, out var layout) ? layout : null;
    // Whether the bag, using items and opening chests are available to this body now.
    public bool AllowsItems(EveEntityLoader body) => Resolve(body)?.Items ?? true;

    public void Tick()
    {
        if (Session.Registry == null) return;
        long local = Session.Role == EveSessionRole.Client ? Session.LocalOwnerId.GetValueOrDefault(-1) : 0;
        var seen = new HashSet<EveEntityLoader>();
        foreach (var body in Session.Entities.Snapshot())
        {
            if (body == null || !body.IsReady || !PNEntityRoles.IsPlayer(body)) continue;
            if (!Session.HasAuthority && body.LoadContext.Identity.OwnerId != local) continue;
            var skill = body.GetComponent<PNPlayerSkill>(); if (skill == null || !skill.IsReady) continue;
            var layout = Resolve(body);
            seen.Add(body); applied[body] = layout;
            skill.SetClosedSlots(layout?.ClosedSlots);
            skill.SetSlotKeys(layout?.Keys);
            if (layout != null && !layout.Items && Session.HasAuthority) skill.CancelItemUse();
        }
        if (applied.Count == seen.Count) return;
        foreach (var gone in applied.Keys.Where(x => !seen.Contains(x)).ToList()) applied.Remove(gone);
    }
}
#endif
