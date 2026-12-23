#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: The placeables the items in this machine's quick bar put down (any item part that says so, IPNPlacingItemPart: a mod's own too), so that their pictures are at hand before one is held
//     (PNPlaceableLookView, Docs/PlaceablePagesPlan.md 4.4). Reads what this machine knows of its own player's bag; nothing is sent.
// VI: Những vật đặt được nằm trong ô nhanh của người chơi trên máy này, để nạp sẵn hình.
public static class PNCarriedPlaceables
{
    // Fills `into` when the bag is not at the version it was at (`at`, 0 = never read). True when it did.
    public static bool Changed(EveWorldContext world, ref ulong at, List<PNPlaceableDefinition> into)
    {
        var bag = world == null || PNPlayerProfileService.PlayerId == null ? null : PNContainerService.Of(world.Session)?.Find(PNContainerService.BagOf(PNPlayerProfileService.PlayerId, world));
        ulong now = bag == null ? 0 : bag.Version + 1; if (now == at) return false;
        at = now; into.Clear(); if (bag == null) return true;
        var registry = world.Session.Registry; var items = PNItemCatalog.Of(registry); var instances = registry.Instances();
        for (int i = 0; i < bag.Count && i < bag.Type.QuickSlots; i++)
        {
            if (bag[i] == null || !items.TryGet(bag[i].Item, out var entry)) continue;
            foreach (var part in entry.PartsOf<IPNPlacingItemPart>())
                if (part.PlacedThing.IsValid && instances.TryGet(part.PlacedThing, out _) && instances.GetEffectiveKind<PNPlaceableDefinition>(part.PlacedThing) is PNPlaceableDefinition thing && !into.Contains(thing)) into.Add(thing);
        }
        return true;
    }
}
#endif
