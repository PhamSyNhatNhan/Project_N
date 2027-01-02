using System;
using EveEngine;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: The maps of the first roguelite map's rooms (Docs/FirstMapRoomPlan.md 3.1): a bare round floor in open space, 16 m across for every fight, rest and boss room and 10 m, of glass, for the shop. The floor is four quarter-disc ground
//     shapes on a layer of `open_sky` (nothing to stand on, no picture), so both the picture and the barrier round it are a true circle; what shows outside and through the rifts of the floor is the map's backdrop.
//     The world is 32 x 32 m with the room's middle at (16, 16) m: the floor picture is laid by world position and repeats every 16 m, so the clock face falls in the middle of the room. Another size keeps that middle.
//     The map places nothing: `start`, `gates`, `fountain`, `shop_rogue`, `shop_heal` (the shop: `keeper`, `counter`, `goods`, `friend`, `friend_b`) are the points a room names, `north`, `west`, `east`, `center` the places enemies come in.
// VI: Map phòng của map roguelite đầu tiên: sàn tròn trống giữa trời sao, 16 m cho phòng đánh, nghỉ, boss và 10 m cho phòng chợ. Tâm phòng phải ở (16, 16) m vì ảnh sàn neo theo thế giới, lặp mỗi 16 m. Map không đặt vật, chỉ có điểm tên.
public static class PNRoundRoomMaps
{
    public const string RoomMapId = "project_n:round_room_map", ShopMapId = "project_n:round_shop_map", RoomWorldId = "project_n:map_round_room", ShopWorldId = "project_n:map_round_shop";
    public const int Cells = 64, Middle = Cells / 2;   // cells of 0.5 m
    public const float CellSize = .5f;
    public static readonly EveId StarFloor = EveId.Parse("project_n:star_floor"), GlassFloor = EveId.Parse("project_n:glass_floor"), OpenSky = EveId.Parse("project_n:open_sky"), StepId = EveId.Parse("project_n:round_floor");
    public static readonly (string world, string map)[] Worlds = { (RoomWorldId, RoomMapId), (ShopWorldId, ShopMapId) };

    public static PNGridWorldDescriptor Descriptor(string mapId) => new PNGridWorldDescriptor(Cells, Cells, CellSize, mapId, 1);

    public static PNGridMapMeta Meta(string mapId)
    {
        bool shop = mapId == ShopMapId; var meta = new PNGridMapMeta();
        meta.Spawns.Add(new PNMapSpawn { Name = "player", Kind = PNGridMapMeta.PlayerKind, X = Middle, Z = Middle - 4, Corner = true });   // 2 m below the middle, so that the gates above it are in the picture on entering
        void Point(string name, int x, int z, double radius = .5) => meta.Groups.Add(new PNMapGroup { Name = name, X = Middle + x, Z = Middle + z, Corner = true, Radius = radius });   // on cell corners, as the room's middle is
        if (shop) { Point("keeper", 0, 0); Point("counter", 0, 0); Point("goods", 0, -2); Point("gates", 0, 7); Point("friend", -6, 2); Point("friend_b", 6, 2); }   // the keeper in the middle, her counter round her, what is for sale on its front, the way out behind her, and where the two small ones who stroll about begin
        else
        {
            Point("start", 0, 0); Point("gates", 0, 4); Point("fountain", 0, 0); Point("shop_rogue", -4, 0); Point("shop_heal", 4, 0);
            Point("north", 0, 9, 2.2); Point("west", -10, 1, 2); Point("east", 10, 1, 2); Point("center", 0, 5, 2.2);
        }
        var backdrop = new JObject { ["sky"] = "project_n:world/space/nebula.png", ["stars"] = "project_n:world/space/stars.png" };
        if (!shop) backdrop["openings"] = new JObject { ["image"] = "project_n:world/space/star_rifts.png", ["rect"] = new JArray(8, 8, 24, 24) };
        else ShopScene(backdrop);
        meta.Backdrop = new PNMapBackdrop(backdrop);
        return meta;
    }

    public static EveId FloorOf(string mapId) => mapId == ShopMapId ? GlassFloor : StarFloor;

    // The shop is a sheet of night glass: the ground itself has no picture (`glass_floor`), the floor the player sees is a piece of the backdrop, so the three wheels turning 3 m below show through it. Round it runs one tilted silver
    // orbit that carries the six phases of the moon, clockwise, the full one at the north. Pictures: ArtSource/Rooms/shop_room.py and shop_export.py (ink and paper already in them).
    private static void ShopScene(JObject backdrop)
    {
        const double Mid = Middle * CellSize, Deep = -3, Pitch = 1.204, Step = 7.5; var pieces = new JArray(); string Picture(string name) => "project_n:world/space/shop/" + name + ".png";
        JObject Piece(string kind, string picture, double x, double y, double z) { var o = new JObject { ["kind"] = kind, ["image"] = Picture(picture), ["at"] = new JArray(Math.Round(Mid + x, 4), Math.Round(y, 4), Math.Round(Mid + z, 4)) }; pieces.Add(o); return o; }
        JObject OnFloor(JObject o) { o["layer"] = "floor"; return o; }
        double Radius(int teeth) => teeth * Pitch / (2 * Math.PI); double Degrees(double radians) => Math.Round(Math.IEEERemainder(radians * 180 / Math.PI, 360), 4);
        // Three toothed rings in mesh: the middle one steps half a tooth a second, the others follow by their number of teeth. `toward` is where a wheel lies from the middle one, in radians from the east, counterclockwise.
        void Wheel(int teeth, int repeats, double toward)
        {
            double away = teeth == 24 ? 0 : Radius(24) + Radius(teeth) + .05, r = Radius(teeth); var o = Piece("ring", "wheel" + teeth, Math.Cos(toward) * away, Deep, 3.6 + Math.Sin(toward) * away);
            o["radius"] = Math.Round(r * .915, 4); o["width"] = Math.Round(r * .37, 4); o["repeats"] = repeats; o["beyond"] = .55;
            o["turn"] = teeth == 24 ? new JObject { ["degrees"] = Step, ["steps"] = true } : new JObject { ["degrees"] = Math.Round(-Step * 24 / teeth, 6), ["phase"] = Degrees((Math.PI - 24 * toward) / teeth - toward - Math.PI), ["steps"] = true };
        }
        Wheel(30, 5, -.20); Wheel(18, 3, 3.62); Wheel(24, 6, 0);
        OnFloor(Piece("flat", "floor", 0, .003, 0))["size"] = new JArray(11, 11); OnFloor(Piece("flat", "dial", 0, .004, 0))["size"] = new JArray(4.2, 4.2);
        const double Orbit = 6.5, Height = .2, Tilt = .6; string Pearl(double strength) => "#B3D1FF" + ((int)Math.Round(strength * 255)).ToString("X2");
        for (int i = 0; i < 6; i++) { double a = (i + 1) * Math.PI / 3, full = i / 5.0; var o = OnFloor(Piece("flat", "glow", Math.Sin(a) * 4.5, .006, Math.Cos(a) * 4.5)); o["size"] = new JArray(3.2, 3.2); o["light"] = true; o["tint"] = Pearl(.07 + .10 * full); }
        var orbit = OnFloor(Piece("ring", "orbit", 0, Height, 0)); orbit["radius"] = Orbit; orbit["width"] = .16; orbit["repeats"] = 12; orbit["tilt"] = Tilt; orbit["facing"] = true;
        for (int i = 0; i < 6; i++)
        {
            double a = (i + 1) * Math.PI / 3, full = i / 5.0, size = i == 5 ? .66 : .48, x = Math.Sin(a) * Orbit, y = Height + Tilt * Math.Cos(a), z = Math.Cos(a) * Orbit;
            var halo = OnFloor(Piece("facing", "glow", x, y, z)); halo["size"] = new JArray(Math.Round(size * 2.8, 4), Math.Round(size * 2.8, 4)); halo["light"] = true; halo["tint"] = Pearl(.08 + .16 * full);
            OnFloor(Piece("facing", "moon" + i, x, y, z))["size"] = new JArray(size, size);
        }
        backdrop["about"] = new JObject { ["middle"] = new JArray(Mid, Mid), ["clear"] = 5 }; backdrop["turning"] = true; backdrop["pieces"] = pieces;
    }

    private static JArray Chain(string mapId) => new JArray(new JObject { ["step"] = StepId.ToString(), ["floor"] = FloorOf(mapId).ToString(), ["outside"] = OpenSky.ToString(), ["shape"] = mapId == ShopMapId ? "project_n:shape.disc10" : "project_n:shape.disc16" });

    public static void Register(EveRegistryHub hub)
    {
        hub.MapSteps().Register(new PNMapStepDefinition(StepId, typeof(RoundFloorStep), () => new RoundFloorStep(), new[]
        {
            PNMapStepField.Id("floor", true, "The ground of the floor."), PNMapStepField.Id("outside", true, "The ground all around it and under it, a full square in every cell."),
            PNMapStepField.Id("shape", true, "The name the four quarter shapes share: <shape>_ne, _nw, _sw and _se; their size is the floor's radius.")
        }, "A round floor in the middle of the map, made of four quarter-disc shapes."));
        hub.MapSteps().RegisterBase(EveId.Parse("base:" + StepId.Path), StepId, "project_n", compatible: (a, b) => true);
        foreach (var (_, map) in Worlds) hub.GridMaps().Register(PNGridMapDefinition.Generate(hub, map, Chain(map), null, Meta(map)));
    }

    public sealed class RoundFloorStep : IPNMapStep
    {
        public void Run(PNGridGenContext context, PNMapStepArgs args)
        {
            var doc = context.Doc; var data = doc.Data; var palette = doc.Palette.ToList();
            ushort Ground(string field) { string id = (string)args.Raw[field]; int i = palette.IndexOf(id); return i >= 0 ? (ushort)i : throw new FormatException("A round floor needs the ground " + id + "."); }
            ushort floor = Ground("floor"), outside = Ground("outside"); string shape = (string)args.Raw["shape"];
            PNGroundShape Quarter(string side) => doc.Content?.Shape(shape + "_" + side) ?? throw new FormatException("A round floor needs the ground shape " + shape + "_" + side + ".");
            int n = Quarter("ne").SizeX, cx = data.GroundColumns / 2, cz = data.GroundRows / 2;
            foreach (var side in new[] { "ne", "nw", "sw", "se" }) { var q = Quarter(side); if (q.SizeX != n || q.SizeZ != n) throw new FormatException("The four quarters of a round floor are square and of one size."); }
            if (n > cx || n > cz) throw new FormatException("The round floor does not fit in the map.");
            var edits = new List<PNGridEdit>();
            for (int z = 0; z < data.GroundRows; z++) for (int x = 0; x < data.GroundColumns; x++)
            {
                bool inside = x >= cx - n && x < cx + n && z >= cz - n && z < cz + n;
                edits.Add(PNGridEdit.GroundStack(x * data.GroundFactor, z * data.GroundFactor, inside ? new[] { PNGroundLayer.Square(outside), PNGroundLayer.Square(floor) } : new[] { PNGroundLayer.Square(outside) }));
            }
            doc.Edit("round floor", edits);
            doc.SetShape(cx, cz, 1, shape + "_ne"); doc.SetShape(cx - n, cz, 1, shape + "_nw"); doc.SetShape(cx - n, cz - n, 1, shape + "_sw"); doc.SetShape(cx, cz - n, 1, shape + "_se");
        }
    }
}
