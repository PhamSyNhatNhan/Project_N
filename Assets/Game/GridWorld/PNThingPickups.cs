#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: Taking a placed thing by hand (Docs/ToolWorkPlan.md 4.3, TW5). A thing that declares `pickup` is offered in the interaction list like any interactable, but it has no object of its own: the list asks
//     the cell index around the player (PNGridPlacements.PickablesNear), so thousands of flowers cost nothing. The command `project_n:thing_pickup` {"id"} goes to the world's grid object; the host decides
//     (PNToolWorkService.PickUp) and nothing is predicted: the thing leaves every machine with the host's word. Only worlds with `project_n:item_tools`.
// VI: Nhặt vật đặt bằng tay. Danh sách tương tác hỏi bảng ô quanh người chơi, không tạo đối tượng cho từng bông hoa. Lệnh gửi tới đối tượng lưới, máy chủ quyết định, không đoán trước.
public static class PNThingPickups
{
    public static readonly EveId Command = EveId.Parse("project_n:thing_pickup");
    public const int CommandBytes = 48;
    public const string LabelKey = "project_n:interact.pick_up_thing", NamedLabelKey = LabelKey + "_named";
    // How many things around the player are looked at for the list.
    public const int MaxExamined = 16;

    private static readonly List<(PNPlacedObject Thing, float Distance)> near = new List<(PNPlacedObject, float)>();
    // The things in reach of a body, the nearest of each kind: five flowers of one sort are one line.
    public static void Near(EveWorldContext world, Vector3 position, List<(PNPlacedObject Thing, float Distance)> into)
    {
        into.Clear();
        var controller = PNGridWorldController.Find(world); if (controller == null || !controller.ItemTools) return;
        var at = position - controller.Host.transform.position;
        controller.Placements.PickablesNear(at.x, at.z, PNThingPickup.Range, MaxExamined, near);
        foreach (var found in near)
        {
            bool listed = false; foreach (var other in into) if (ReferenceEquals(other.Thing.Definition, found.Thing.Definition)) { listed = true; break; }
            if (!listed) into.Add(found);
        }
        near.Clear();
    }

    // Asks the host for a thing. False when the world's grid object cannot be addressed yet.
    public static bool Ask(PNSyncService sync, EveWorldContext world, int id)
    {
        var target = PNGridWorldController.Find(world)?.Host.GetComponent<PNWorldObject>(); if (sync == null || target == null || !target.IsBound) return false;
        sync.Send(target.Target, Command, new JObject { ["id"] = id }); return true;
    }

    // The words of its line: its own name (text `<pack>:placeable.<id>.name`), else the name of the item it gives, else just "pick up".
    public static string Text(EveRegistryHub hub, PNPlaceableDefinition thing)
    {
        const string none = "\u0001";
        string name = PNLocalization.ContentText(thing.Id.ToString(), "placeable", "name", none);
        if (name == none)
        {
            var loot = thing.Settings.Pickup?.Loot ?? thing.Settings.Loot; EveId item = default;
            if (loot != null && (loot.Kind == PNThingLootKind.Item || loot.Kind == PNThingLootKind.Self && PNHarvest.TrySelfItem(hub, thing.Id, false, out item, out _)))
                name = PNLocalization.ContentText((loot.Kind == PNThingLootKind.Item ? loot.Id : item).ToString(), "item", "name", none);
        }
        return name == none ? PNLocalization.Text(LabelKey) : PNLocalization.Text(NamedLabelKey, new Dictionary<string, object> { ["name"] = name });
    }
}

public sealed class PNThingPickupCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        if (!(context.TargetObject is PNWorldObject worldObject) || worldObject.Key != PNGridCommands.ObjectKey || context.Session == null) return;
        if (!(context.Payload is JObject payload) || payload.Count != 1 || !PNGridCommands.Int(payload, "id", out int id) || id < 1) return;
        if (!context.Session.Worlds.TryGet(context.Target.World, context.Target.Incarnation, out var world) || !world.CanExecute) return;
        PNToolWorkService.Of(context.Session)?.PickUp(world, context.SenderOwnerId, id);
    }
}
#endif
