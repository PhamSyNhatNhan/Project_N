using System;
using EveEngine;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: The three temporary room maps of the Star Trial run (roadmap 5b3; user: "map ô dựng tạm"): a combat arena (24 x 24 m, a few rocks as cover), a small shop room (12 x 12 m) and a boss arena
//     (32 x 32 m, four rock pillars). Like `PNRoomMaps` they are GENERATED grid maps (the same cells on every machine), 128 x 128 cells of 0.5 m, the floor starting at cell Inset + 1 with a ring of void
//     around it (the border is terrain, see PNRoomMaps), and the interactables are placeables with a key the room director finds by name. The look is a placeholder: the real maps are drawn later with the map tool and
//     replace these by id. Ground comes in 2 m blocks (4 cells), so every floor size is a multiple of 4 cells.
// VI: Ba map phòng tạm của run Star Trial: đấu trường chiến đấu 24 x 24 m (vài tảng đá làm vật cản), phòng cửa hàng nhỏ 12 x 12 m và đấu trường boss 32 x 32 m (bốn cột đá). Là map SINH như PNRoomMaps; map thật vẽ sau.
public static class PNTrialMaps
{
    public const string ArenaMapId = "project_n:trial_arena_map", ShopMapId = "project_n:trial_shop_map", BossMapId = "project_n:trial_boss_map";
    public static readonly string[] WorldIds = { "project_n:map_trial_arena", "project_n:map_trial_shop", "project_n:map_trial_boss" };
    private const int Cells = PNRoomMaps.Cells, Start = PNRoomMaps.Inset + 1;   // the floor's first cell

    private sealed class Layout
    {
        public string MapId; public int Size;   // floor size in cells (a multiple of 4)
        public (string placeable, string key, int x, int z)[] Things;
        public (int x, int z)[] Rocks;
        public (string name, int x, int z, double radius)[] Groups;
        public (int x, int z) Player;
    }

    // Absolute cells. The floor of the arena is 24..71 (as the old star room), the shop's 24..47, the boss arena's 24..87.
    private static readonly Layout[] Layouts =
    {
        new Layout
        {
            MapId = ArenaMapId, Size = 48, Player = (48, 32),
            Things = new[]
            {
                ("project_n:placeable_room_start", "start_switch", 48, 42),
                ("project_n:placeable_room_exit", "gate_a", 35, 70), ("project_n:placeable_room_exit", "gate_b", 47, 70), ("project_n:placeable_room_exit", "gate_c", 59, 70)
            },
            Rocks = new[] { (60, 50), (60, 56), (34, 62) },
            Groups = new[] { ("north", 48, 62, 3.0), ("center", 48, 54, 2.5), ("south", 34, 50, 3.0) }
        },
        new Layout
        {
            MapId = ShopMapId, Size = 24, Player = (36, 28),
            Things = new[]
            {
                ("project_n:placeable_shop_rogue", "shop_rogue", 30, 38), ("project_n:placeable_shop_heal", "shop_heal", 42, 38),
                ("project_n:placeable_room_exit", "gate_a", 36, 44)
            },
            Rocks = new (int, int)[0], Groups = new (string, int, int, double)[0]
        },
        new Layout
        {
            MapId = BossMapId, Size = 64, Player = (56, 32),
            Things = new[] { ("project_n:placeable_room_start", "start_switch", 56, 42), ("project_n:placeable_room_exit", "gate_a", 56, 84) },
            Rocks = new[] { (38, 46), (74, 46), (38, 74), (74, 74) },
            Groups = new[] { ("center", 56, 62, 3.0) }
        }
    };

    public static PNGridWorldDescriptor Descriptor(string mapId) => new PNGridWorldDescriptor(Cells, Cells, PNRoomMaps.CellSize, mapId, 1);

    public static PNGridMapMeta Meta(string mapId)
    {
        var layout = Layouts.First(x => x.MapId == mapId); var meta = new PNGridMapMeta();
        meta.Spawns.Add(new PNMapSpawn { Name = "player", Kind = PNGridMapMeta.PlayerKind, X = layout.Player.x, Z = layout.Player.z });
        foreach (var group in layout.Groups) meta.Groups.Add(new PNMapGroup { Name = group.name, X = group.x, Z = group.z, Radius = group.radius });
        return meta;
    }

    // PL9a: the step and the map(s) go into the session's registries (once per session; nothing static).
    public static readonly EveId StepId = EveId.Parse("project_n:trial_room");
    public sealed class TrialRoomStep : IPNMapStep { public void Run(PNGridGenContext context, PNMapStepArgs args) => Build(context, args.Raw); }
    public static void Register(EveRegistryHub hub)
    {
        hub.MapSteps().Register(new PNMapStepDefinition(StepId, typeof(TrialRoomStep), () => new TrialRoomStep(), new[] { PNMapStepField.Id("map", true, "The trial room map whose layout is built.") }, "A trial room of the roguelite, laid out by its map id."));
        hub.MapSteps().RegisterBase(EveId.Parse("base:" + StepId.Path), StepId, "project_n", compatible: (a, b) => true);
        foreach (var layout in Layouts)
            hub.GridMaps().Register(PNGridMapDefinition.Generate(hub, layout.MapId, new JArray(new JObject { ["step"] = StepId.ToString(), ["map"] = layout.MapId }), null, Meta(layout.MapId)));
    }

    private static void Build(PNGridGenContext context, JObject args)
    {
        var doc = context.Doc; var data = doc.Data;
        var mapId = (string)args["map"] ?? throw new FormatException("The trial room step needs the map id.");
        var layout = Layouts.FirstOrDefault(x => x.MapId == mapId) ?? throw new FormatException("Unknown trial room map " + mapId + ".");
        if (data.Width != Cells || data.Depth != Cells) throw new FormatException("The trial room map is " + Cells + " x " + Cells + " cells.");
        int floor = doc.Palette.ToList().IndexOf(PNGridIds.RoomFloor.ToString());
        if (floor < 0) throw new FormatException("The trial room map needs the ground " + PNGridIds.RoomFloor + ".");
        int nothing = doc.Palette.ToList().IndexOf(PNGridIds.Void.ToString());
        int end = Start + layout.Size;   // the first cell past the floor
        var edits = new List<PNGridEdit>();
        for (int gz = 0; gz < data.GroundRows; gz++) for (int gx = 0; gx < data.GroundColumns; gx++)
        {
            int x = gx * data.GroundFactor, z = gz * data.GroundFactor;
            bool inside = x >= Start && x < end && z >= Start && z < end;
            edits.Add(PNGridEdit.GroundStack(x, z, inside || nothing < 0 ? new[] { PNGroundLayer.Square((ushort)floor) } : Array.Empty<PNGroundLayer>()));   // one layer of floor; outside is an empty cell (GroundSurfacePlan GS1)
        }
        doc.Edit("trial room floor", edits);
        foreach (var thing in layout.Things) doc.Place(thing.placeable, thing.x, thing.z, 0, thing.key);
        foreach (var rock in layout.Rocks) doc.Place(PNPlaceableIds.Rock.ToString(), rock.x, rock.z, 0);
    }
}
