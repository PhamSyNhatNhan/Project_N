using EveEngine;

// EN: The two interactions of carrying (Docs/ItemFoundationPlan.md IT6): pick a thing up by hand, and a machine's slot (install what is carried, or take it back). Whether the entry is usable is read from
//     the containers this machine knows (a client's own hands and the machines' slots are sent to it); the host checks again and acts.
// VI: Hai tương tác của việc cầm đồ: nhặt lên tay, và ô lắp của máy (lắp món đang cầm, hoặc tháo ra tay).
public sealed class PNCarryPickUpHandler : IPNInteractionHandler
{
    public PNInteractionAvailability CanUse(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        var hands = PNCarryAvailability.Hands(context);
        return hands != null && hands[0] == null ? PNInteractionAvailability.Yes : PNInteractionAvailability.Denied();
#else
        return PNInteractionAvailability.Yes;
#endif
    }
    public void Interact(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        if (context.Owner is PNWorldObject worldObject) PNCarryService.Of(context.Session)?.PickUp(context.World, context.OwnerId, worldObject.Key);
#endif
    }
}

public sealed class PNMachineHandler : IPNInteractionHandler
{
    public PNInteractionAvailability CanUse(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        var hands = PNCarryAvailability.Hands(context);
        var containers = PNContainerService.Of(context.Session);
        if (hands == null || containers == null || !(context.Owner is PNWorldObject worldObject)) return PNInteractionAvailability.Denied();
        var slot = containers.Find(PNCarryService.SlotOf(worldObject.Key, context.World));
        if (slot == null) return PNInteractionAvailability.Denied();
        bool usable = slot[0] == null
            ? hands[0] != null && PNItemCatalog.Of(context.Session.Registry).TryGet(hands[0].Item, out var entry) && slot.Type.Accepts(0, entry)
            : hands[0] == null;
        return usable ? PNInteractionAvailability.Yes : PNInteractionAvailability.Denied();
#else
        return PNInteractionAvailability.Yes;
#endif
    }
    public void Interact(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        if (context.Owner is PNWorldObject worldObject) PNCarryService.Of(context.Session)?.UseMachine(context.World, context.OwnerId, worldObject.Key);
#endif
    }
}

#if UNITY_5_3_OR_NEWER
internal static class PNCarryAvailability
{
    // The asking player's hands as this machine knows them, or null where nothing is carried.
    public static PNContainer Hands(PNInteractionContext context)
    {
        var containers = PNContainerService.Of(context.Session);
        if (containers == null || context.World == null) return null;
        string person = context.Session.HasAuthority ? PNPlayerDirectories.Current.PlayerIdOf(context.OwnerId) : PNPlayerProfileService.PlayerId;
        return person == null ? null : containers.Find(PNCarryService.HandsOf(person, context.World));
    }
}
#endif
