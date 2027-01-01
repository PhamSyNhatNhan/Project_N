using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The placeables the game ships with (Docs/SandboxPlan.md, step G3): three samples that exercise the footprint rules, the two logic classes and a thing that does not block the way. Registered in the gameplay
//     content module; a JSON `instances` entry derives more of them (same logic class, other numbers). Public ids with compatible `base:` aliases.
// VI: Các vật đặt có sẵn (G3): ba mẫu thử luật dấu chân, hai lớp logic và một vật không chặn đường. Đăng ký ở gameplay content module; JSON `instances` suy ra thêm.
public static class PNPlaceableContent
{
    public static void Register(EveRegistryHub hub)
    {
        var instances = hub.Instances();
        // Vanish, Marker and LeaveGround are templates other things are made from: usable and nameable, offered in no list (EveShow.Nowhere).
        // A 1x1 block that blocks the way and simply disappears when broken.
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.Vanish, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 1, ["depth"] = 1 }, ["health"] = 30 }), EveShow.Nowhere);
        // A 1x1 marker that does not block the way (a bodies walk over it) and keeps monsters from spawning near it.
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.Marker, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 1, ["depth"] = 1 }, ["blocksPath"] = false, ["health"] = 5, ["spawnBlock"] = true, ["safetyRadius"] = 6 }), EveShow.Nowhere);
        // Work samples (Docs/SandboxPlan.md, work of placeables): a tree only an axe brings down, a rock that needs a pickaxe of power 50, and a wall that takes both work and damage (a monster may work it).
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.Tree, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 1, ["depth"] = 1 }, ["breakable"] = false, ["work"] = new JObject { ["types"] = new JArray(PNWorkIds.Axe.ToString()), ["left"] = 30 } }));
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.Rock, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 2, ["depth"] = 2 }, ["breakable"] = false, ["work"] = new JObject { ["types"] = new JArray(PNWorkIds.Pickaxe.ToString()), ["left"] = 60, ["minPower"] = 50 } }));
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.Wall, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 1, ["depth"] = 1 }, ["health"] = 40, ["work"] = new JObject { ["types"] = new JArray(PNWorkIds.Pickaxe.ToString(), PNWorkIds.Axe.ToString()), ["left"] = 20, ["enemy"] = true } }));
        // The chest (Docs/ItemFoundationPlan.md IT5): a thing a player opens. Its interactable compiles in every build; opening it needs the live game.
        instances.Register(new PNInteractableDefinition(PNItemUseIds.OpenChestInteraction, typeof(PNOpenChestHandler), () => new PNOpenChestHandler(),
            new JObject { ["range"] = 1.6, ["permission"] = "everyone", ["uses"] = "repeat", ["label"] = "project_n:interact.open_chest" }));
        instances.RegisterBase<PNInteractableDefinition>(new EveId("base", PNItemUseIds.OpenChestInteraction.Path), PNItemUseIds.OpenChestInteraction, "project_n", compatible: (original, replacement) => true);
        // A process station (IT7, the furnace): opened like a chest; its container holds what it works on.
        instances.Register(new PNInteractableDefinition(PNCraftIds.OpenStationInteraction, typeof(PNOpenStationHandler), () => new PNOpenStationHandler(),
            new JObject { ["range"] = 1.6, ["permission"] = "everyone", ["uses"] = "repeat", ["label"] = PNCraftIds.OpenStationLabel }));
        instances.RegisterBase<PNInteractableDefinition>(new EveId("base", PNCraftIds.OpenStationInteraction.Path), PNCraftIds.OpenStationInteraction, "project_n", compatible: (original, replacement) => true);
        // The socket station (IT8): opened the same way, under its own label.
        instances.Register(new PNInteractableDefinition(PNForgeIds.OpenSocketStationInteraction, typeof(PNOpenStationHandler), () => new PNOpenStationHandler(),
            new JObject { ["range"] = 1.6, ["permission"] = "everyone", ["uses"] = "repeat", ["label"] = PNForgeIds.OpenSocketStationLabel }));
        // Carrying (IT6): picking a thing up by hand, and a machine's slot (its label is set by the host: install or take out).
        instances.Register(new PNInteractableDefinition(PNCarryIds.PickUpInteraction, typeof(PNCarryPickUpHandler), () => new PNCarryPickUpHandler(),
            new JObject { ["range"] = 1.6, ["permission"] = "everyone", ["uses"] = "repeat", ["label"] = "project_n:interact.pick_up_part" }));
        instances.Register(new PNInteractableDefinition(PNCarryIds.MachineInteraction, typeof(PNMachineHandler), () => new PNMachineHandler(),
            new JObject { ["range"] = 2.0, ["permission"] = "everyone", ["uses"] = "repeat", ["label"] = PNCarryIds.InstallLabel }));
        foreach (var id in new[] { PNCarryIds.PickUpInteraction, PNCarryIds.MachineInteraction })
            instances.RegisterBase<PNInteractableDefinition>(new EveId("base", id.Path), id, "project_n", compatible: (original, replacement) => true);
        foreach (var id in new[] { PNPlaceableIds.Vanish, PNPlaceableIds.Marker, PNPlaceableIds.Tree, PNPlaceableIds.Rock, PNPlaceableIds.Wall })
            instances.RegisterBase<PNPlaceableDefinition>(new EveId("base", id.Path), id, "project_n", compatible: (original, replacement) => true);
    }

    // Placeables that name a ground (Docs/GroundSurfacePlan.md GS1): the base grounds are JSON in BaseContent, so these are registered when the module finalizes, after the documents, and only when the ground
    // they leave is registered (the standalone smoke hubs load no BaseContent). A JSON `instances` entry cannot derive from them (it is parsed before they exist).
    public static void RegisterGroundSamples(EveRegistryHub hub)
    {
        if (!hub.Grounds().TryGet(PNGridIds.Sand, out _)) return;
        var instances = hub.Instances();
        // A 2x2 block that blocks the way and leaves sand behind.
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.LeaveGround, typeof(PNPlaceableLeaveGroundLogic), () => new PNPlaceableLeaveGroundLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 2, ["depth"] = 2 }, ["health"] = 20, ["params"] = new JObject { ["ground"] = PNGridIds.Sand.ToString() } },
            PNPlaceableLeaveGroundLogic.ValidateParams, PNPlaceableLeaveGroundLogic.ValidateReferences), EveShow.Nowhere);
        instances.RegisterBase<PNPlaceableDefinition>(new EveId("base", PNPlaceableIds.LeaveGround.Path), PNPlaceableIds.LeaveGround, "project_n", compatible: (original, replacement) => true);
    }

    // Placeables that name a loot table (Docs/ItemFoundationPlan.md IT3): the base tables are JSON in BaseContent, so like the ground samples these are registered when the module finalizes and only when
    // the table is registered.
    public static void RegisterLootSamples(EveRegistryHub hub)
    {
        if (!PNLoot.LootTables(hub).TryGet(EveId.Parse("project_n:loot.crate"), out _)) return;
        var instances = hub.Instances();
        // A 1x1 crate that blocks the way, breaks after a few hits and drops its table where it stood.
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.LootCrate, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 1, ["depth"] = 1 }, ["health"] = 10, ["loot"] = "project_n:loot.crate" }));
        instances.RegisterBase<PNPlaceableDefinition>(new EveId("base", PNPlaceableIds.LootCrate.Path), PNPlaceableIds.LootCrate, "project_n", compatible: (original, replacement) => true);
    }

    // Placeables that carry an interactable (G9c). Registered after the interactable definitions, which exist only in the Unity build (the standalone smoke suite has no interactables).
    public static void RegisterInteractable(EveRegistryHub hub)
    {
        var instances = hub.Instances();
        // A fountain a player uses: the same rest-heal definition the roguelite room fountain uses. It does not block the way and cannot be broken.
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.Fountain, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
            new JObject { ["footprint"] = new JObject { ["width"] = 2, ["depth"] = 2 }, ["blocksPath"] = false, ["breakable"] = false, ["interactable"] = "project_n:rest_heal" }));
        // The interactables of the roguelite rooms (G10a), an even number of cells wide so that they stand exactly on a room's middle line: all of them keep the way open and cannot be broken.
        void Room(EveId id, string interactable, int width, int depth)
            => instances.Register(new PNPlaceableDefinition(id, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(),
                new JObject { ["footprint"] = new JObject { ["width"] = width, ["depth"] = depth }, ["blocksPath"] = false, ["breakable"] = false, ["interactable"] = interactable }));
        Room(PNPlaceableIds.RoomStart, "project_n:room_start", 2, 2); Room(PNPlaceableIds.RoomExit, "project_n:room_exit", 2, 2);
        Room(PNPlaceableIds.ShopHeal, "project_n:shop_heal", 2, 2); Room(PNPlaceableIds.ShopRogue, "project_n:shop_rogue", 2, 2);
        foreach (var id in new[] { PNPlaceableIds.Fountain, PNPlaceableIds.RoomStart, PNPlaceableIds.RoomExit, PNPlaceableIds.ShopHeal, PNPlaceableIds.ShopRogue })
            instances.RegisterBase<PNPlaceableDefinition>(new EveId("base", id.Path), id, "project_n", compatible: (original, replacement) => true);
    }
}
