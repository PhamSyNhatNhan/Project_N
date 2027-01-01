using System;
using EveEngine;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: The test_star room (Docs/PlaceablePlan.md PL11): a trial map no run plays on. A 24 x 24 m square floor in void, with floating decor stones scattered in the void band around it on every run and a petal ambience zone over the
//     floor; it exists to try those two. The rooms the runs are played in are PNRoundRoomMaps (the square star room that this floor came from was removed with them, 2027-01-01).
//     Cells are 0.5 m and the floor is 10 m from the corner: the Lobby scene keeps a floor of 12 x 8 m around the world's origin and it must not show through. Ground comes in 2 m blocks (4 cells): the floor is cells Inset+1 .. Last-1.
// VI: Map thử test_star: sàn vuông 24 x 24 m giữa khoảng trống, đá trang trí lơ lửng rải quanh và cánh hoa rơi. Không ván nào dùng; phòng của các ván nằm ở PNRoundRoomMaps.
public static class PNRoomMaps
{
    public const int Cells = 128, Inset = 23, Last = Inset + 49, Shift = Inset - 7;
    public const float CellSize = .5f;

    // The named points the rooms put their things at (Docs/FirstMapRoomPlan.md): the map holds the places only, the room places what it needs when it needs it.
    private static readonly (string name, int x, int z)[] Points = { ("start", 32, 26), ("gates", 32, 54), ("fountain", 18, 26), ("shop_rogue", 41, 25), ("shop_heal", 45, 25) };

    private static PNGridMapMeta Meta()
    {
        var meta = new PNGridMapMeta();
        meta.Spawns.Add(new PNMapSpawn { Name = "player", Kind = PNGridMapMeta.PlayerKind, X = 32 + Shift, Z = 16 + Shift });
        meta.Groups.Add(new PNMapGroup { Name = "north", X = 32 + Shift, Z = 46 + Shift, Radius = 3 });
        meta.Groups.Add(new PNMapGroup { Name = "center", X = 32 + Shift, Z = 38 + Shift, Radius = 2.5 });
        meta.Groups.Add(new PNMapGroup { Name = "south", X = 18 + Shift, Z = 34 + Shift, Radius = 3 });
        foreach (var (name, x, z) in Points) meta.Groups.Add(new PNMapGroup { Name = name, X = x + Shift, Z = z + Shift, Radius = .5 });
        return meta;
    }

    public const string TestStarMapId = "project_n:test_star_room", TestStarWorldId = "project_n:map_test_star_room";
    public static PNGridWorldDescriptor TestStarDescriptor() => new PNGridWorldDescriptor(Cells, Cells, CellSize, TestStarMapId, 1);
    public static PNGridMapMeta TestStarMeta()
    {
        var meta = Meta();
        // four strips of void, 12 cells (6 m) wide, around the ring cells 23 and 72 (cells; x0 z0 x1 z1)
        foreach (var (x0, z0, x1, z1) in new[] { (9, 9, 20, 86), (75, 9, 86, 86), (21, 9, 74, 20), (21, 75, 74, 86) })
            meta.Steps.Add(new JObject { ["step"] = "project_n:scatter", ["things"] = new JArray("project_n:placeable_test_star_stone"), ["density"] = 3, ["x0"] = x0, ["z0"] = z0, ["x1"] = x1, ["z1"] = z1 });
        meta.Ambience.Add(new PNAmbienceZone(new JObject { ["kind"] = "project_n:test_star_petals", ["shape"] = "rect", ["rect"] = new JArray(12, 12, 36, 36), ["density"] = 6 }, false));
        return meta;
    }

    // PL9a: the step and the map(s) go into the session's registries (once per session; nothing static).
    public static readonly EveId StepId = EveId.Parse("project_n:star_room");
    public sealed class StarRoomStep : IPNMapStep { public void Run(PNGridGenContext context, PNMapStepArgs args) => BuildRoom(context, args.Raw); }
    public static void RegisterTest(EveRegistryHub hub)
    {
        hub.MapSteps().Register(new PNMapStepDefinition(StepId, typeof(StarRoomStep), () => new StarRoomStep(), Array.Empty<PNMapStepField>(), "The square floor of the test_star room (a fixed layout)."));
        hub.MapSteps().RegisterBase(EveId.Parse("base:" + StepId.Path), StepId, "project_n", compatible: (a, b) => true);
        hub.GridMaps().Register(PNGridMapDefinition.Generate(hub, TestStarMapId, new JArray(new JObject { ["step"] = StepId.ToString() }), null, TestStarMeta()));
    }

    private static void BuildRoom(PNGridGenContext context, JObject args)
    {
        var doc = context.Doc; var data = doc.Data;
        if (data.Width != Cells || data.Depth != Cells) throw new FormatException("The room map is " + Cells + " x " + Cells + " cells.");
        int floor = doc.Palette.ToList().IndexOf(PNGridIds.RoomFloor.ToString());
        if (floor < 0) throw new FormatException("The room map needs the ground " + PNGridIds.RoomFloor + ".");
        int nothing = doc.Palette.ToList().IndexOf(PNGridIds.Void.ToString());
        var edits = new List<PNGridEdit>();
        for (int gz = 0; gz < data.GroundRows; gz++) for (int gx = 0; gx < data.GroundColumns; gx++)
        {
            int x = gx * data.GroundFactor, z = gz * data.GroundFactor;
            bool inside = x > Inset && x < Last && z > Inset && z < Last;   // ground comes in 2 m blocks (4 cells): the floor is cells Inset+1 .. Last-1, the ring cells Inset and Last and everything outside are void
            edits.Add(PNGridEdit.GroundStack(x, z, inside || nothing < 0 ? new[] { PNGroundLayer.Square((ushort)floor) } : Array.Empty<PNGroundLayer>()));   // one layer of floor; outside is an empty cell (GroundSurfacePlan GS1)
        }
        doc.Edit("room floor", edits);
    }
}
