// EN: Opening a placed chest (Docs/ItemFoundationPlan.md IT5): the actor now has its container open; the bag screen of their machine shows it beside the bag.
// VI: Mở rương đã đặt: người đó được xem kho của rương; màn hình túi ở máy họ hiện nó cạnh túi.
public sealed class PNOpenChestHandler : IPNInteractionHandler
{
    public PNInteractionAvailability CanUse(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        // A control layout that takes the bag away (carrying) takes the chest with it (IT6).
        if (PNControlLayoutService.Of(context.Session)?.AllowsItems(context.Actor) == false) return PNInteractionAvailability.Denied();
#endif
        return PNInteractionAvailability.Yes;
    }
    public void Interact(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        if (context.Owner is PNWorldObject worldObject) PNItemUseService.Of(context.Session)?.OpenChest(context.World, context.OwnerId, worldObject.Key);
#endif
    }
}
