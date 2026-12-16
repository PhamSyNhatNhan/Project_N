using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: Using, placing and wearing items (Docs/ItemFoundationPlan.md 3.8, IT4): the public ids and the rules that need no Unity. A world with `project_n:item_use` gives its players a bag and an equipment
//     container and lets them use and wear items; with `project_n:item_building` they may also place things and ground layers. A roguelite room has neither (plan decision 0.4).
//     The client only asks (`project_n:item_use_slot {slot[, x, z]}`, the cell for a placement); the host decides everything.
// VI: Dùng, đặt và mặc vật phẩm: id công khai và luật không cần Unity. World có `project_n:item_use` thì người chơi có túi, ô trang bị, dùng được đồ; có `project_n:item_building` thì đặt được.
public static class PNItemUseIds
{
    public static readonly EveId Feature = EveId.Parse("project_n:item_use");
    public static readonly EveId BuildFeature = EveId.Parse("project_n:item_building");
    public static readonly EveId UseCommand = EveId.Parse("project_n:item_use_slot");
    public static readonly EveId Equipment = EveId.Parse("project_n:equipment");
    public static readonly EveId SortCommand = EveId.Parse("project_n:container_sort");
    public static readonly EveId CloseCommand = EveId.Parse("project_n:container_close");
    public static readonly EveId OpenChestInteraction = EveId.Parse("project_n:open_chest");
    public static readonly EveId ChestPlaceable = EveId.Parse("project_n:placeable_chest");
    // The stat source of everything worn. Floor-local on purpose: it is put back from the container every time.
    public static readonly EveId EquipmentSource = EveId.Parse("project_n:equipment");
}

public static class PNItemUseLimits
{
    public const float MaxTime = 10f, MaxCooldown = 600f, MinReach = 0.5f, MaxReach = 12f, DefaultReach = 4f;
    public const int MaxConsume = 99, MaxOperations = 4, MaxModifiers = 8;
}

// Sorting the slots from `from` on (a bag keeps its quick bar): equal stacks are put together, then the stacks stand in item order with no gaps. Only moves, applied by the same gate.
public static class PNItemSort
{
    // False when it was already in order. Each step is its own transaction: a refused step stops the sort and loses nothing.
    public static bool Apply(PNContainerStore store, PNContainerKey key, int from)
    {
        if (!store.TryGet(key, out var c) || from < 0 || from >= c.Count) return false;
        bool changed = false;
        for (int i = from; i < c.Count; i++)
            for (int j = i + 1; j < c.Count; j++)
            {
                if (c[i] == null || c[j] == null || !c[i].CanStackWith(c[j])) continue;
                if (store.Apply(new PNItemTransaction(new PNItemMove(key, j, key, i, c[j].Count))).Ok) changed = true;
                if (!store.TryGet(key, out c)) return changed;
            }
        for (int i = from; i < c.Count; i++)
        {
            int best = -1;
            for (int j = i; j < c.Count; j++) if (c[j] != null && (best < 0 || Before(c[j], c[best]))) best = j;
            if (best < 0) break;
            if (best == i || c[i] != null && !Before(c[best], c[i])) continue;
            if (!store.Apply(new PNItemTransaction(new PNItemMove(key, best, key, i, c[best].Count))).Ok) break;
            changed = true;
            if (!store.TryGet(key, out c)) return changed;
        }
        return changed;
    }
    private static bool Before(PNItemStack a, PNItemStack b)
    {
        int order = string.CompareOrdinal(a.Item.ToString(), b.Item.ToString());
        return order < 0 || order == 0 && a.Count > b.Count;
    }
}

// Wearing: from a bag slot into the equipment container. An empty slot that takes the item first, else the first slot that takes it by swapping. One transaction: nothing is lost when nothing takes it.
public static class PNItemEquip
{
    public static PNItemResult Wear(PNContainerStore store, PNContainerKey bag, int slot, PNContainerKey equipment)
    {
        if (!store.TryGet(bag, out var from) || slot < 0 || slot >= from.Count || from[slot] == null) return PNItemResult.Refuse("nothing to wear");
        if (!store.TryGet(equipment, out var worn)) return PNItemResult.Refuse("no equipment here");
        var last = PNItemResult.Refuse("no slot takes it");
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < worn.Count; i++)
            {
                if ((worn[i] == null) != (pass == 0)) continue;
                var stack = store.TryGet(bag, out var now) ? now[slot] : null; if (stack == null) return last;
                last = store.Apply(new PNItemTransaction(new PNItemMove(bag, slot, equipment, i, stack.Count)));
                if (last.Ok) return last;
            }
        return last;
    }
}
