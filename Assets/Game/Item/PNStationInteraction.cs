// EN: Opening a process station (Docs/ItemFoundationPlan.md 0.22, IT7: the furnace): the actor now has its container open; the bag screen of their machine shows its in and out slots and the bar.
//     An instant station (the workbench) has no interaction: its recipes are in the bag screen while the player stands near it.
// VI: Mở trạm xử lý (lò nung): người đó được xem ô vào, ô ra; màn hình túi hiện chúng kèm thanh tiến độ. Bàn chế tạo không có tương tác.
public sealed class PNOpenStationHandler : IPNInteractionHandler
{
    public PNInteractionAvailability CanUse(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        if (PNControlLayoutService.Of(context.Session)?.AllowsItems(context.Actor) == false) return PNInteractionAvailability.Denied();
#endif
        return PNInteractionAvailability.Yes;
    }
    public void Interact(PNInteractionContext context)
    {
#if UNITY_5_3_OR_NEWER
        if (context.Owner is PNWorldObject worldObject) PNCraftService.Of(context.Session)?.OpenStation(context.World, context.OwnerId, worldObject.Key);
#endif
    }
}
