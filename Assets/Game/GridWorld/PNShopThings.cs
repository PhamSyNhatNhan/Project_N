using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: What stands in the roguelite shop (Docs/FirstMapRoomPlan.md): the counter, a crescent moon of pearl that floats round the shopkeeper and opens the shop, and the goods lying on it, each a thing of its own that is bought by itself. Their
//     looks are `pieces` (PNMapBackdropPiece); the pictures come from ArtSource/Rooms/shop_room.py and shop_export.py with the ink and the paper already in them. Distances are metres from the middle of the thing.
// VI: Đồ trong phòng chợ: quầy trăng lơ lửng quanh người bán (mở cửa hàng) và các món bày trên quầy, mỗi món là một vật mua riêng.
public static class PNShopThings
{
    // The moon: its height over the floor, how thick it is, the radius of its back, the hollow's and how far the hollow lies back. Its middle is a little in front of the keeper's.
    public const double High = .52, Edge = .11, Outer = 1.26, Hollow = .9702, Shift = .2982, Front = -.10;
    private const double Sheet = 2.6727;   // metres the moon's whole picture covers
    // All that lies on the moon goes up and down with it.
    private static JObject Float() => new JObject { ["metres"] = .018, ["seconds"] = 5.7 };
    private static JObject Wave(string size, double value, double seconds, double phase = 0) { var o = new JObject { [size] = value, ["seconds"] = seconds }; if (phase != 0) o["phase"] = phase; return o; }

    private sealed class Pieces
    {
        public readonly JArray List = new JArray();
        public JObject Add(string kind, string picture, double x, double y, double z, double width = 0, double height = 0, string tint = null, bool light = false, string layer = "stand")
        {
            var o = new JObject { ["kind"] = kind, ["image"] = "project_n:world/space/shop/" + picture + ".png", ["at"] = new JArray(Math.Round(x, 4), Math.Round(y, 4), Math.Round(z, 4)), ["layer"] = layer };
            if (width > 0) o["size"] = new JArray(Math.Round(width, 4), Math.Round(height, 4)); if (tint != null) o["tint"] = tint; if (light) o["light"] = true; List.Add(o); return o;
        }
    }
    // A point of the moon: degrees from the customer's side (towards the east), 0 to 1 from the hollow to the back.
    private static (double x, double z) On(double degrees, double share)
    {
        double a = degrees * Math.PI / 180, along = Math.Cos(a), inside = -Shift * along + Math.Sqrt(Hollow * Hollow - Shift * Shift * (1 - along * along)), r = inside + (Outer - inside) * share;
        return (Math.Sin(a) * r, Front - along * r);
    }

    private static JArray Counter()
    {
        var p = new Pieces();
        p.Add("flat", "glow", 0, .006, Front - .5, 5.2, 5.2, "#B3D1FF33", true, "floor");
        p.Add("flat", "counter", .10, .007, Front + .14, Sheet, Sheet, "#00000375", false, "floor");
        JObject Wall(string picture, double y, double height, string tint) { var o = p.Add("wall", picture, 0, y, Front, 0, 0, tint); o["radius"] = Outer * .992; o["height"] = height; o["arc"] = new JArray(86, 274); o["bob"] = Float(); return o; }
        var veil = Wall("glow", .01, High - Edge - .01, "#8CB3FF80"); veil["foot"] = Outer * .962; veil["veil"] = true; veil["light"] = true;
        p.Add("flat", "counterglow", 0, High - .02, Front, Sheet * 1.43, Sheet * 1.43, "#9EBDFF80", true)["bob"] = Float();
        foreach (var (q, name, size, seconds, phase) in new[] { (-58.0, "hung_long", .29, 4.2, 0.0), (-49.0, "hung_short", .20, 3.7, 97.0), (54.0, "hung_long", .25, 4.5, 178.0) })
        { var (x, z) = On(q, .97); var o = p.Add("facing", name, x, High - Edge * .5, z, size * (name == "hung_long" ? .28 : .35), size); o["pivot"] = new JArray(.5, 1); o["swing"] = Wave("degrees", 7, seconds, phase); o["bob"] = Float(); }
        var rim = Wall("counterside", High - Edge, Edge, null); rim["solid"] = true;
        var top = p.Add("flat", "counter", 0, High, Front, Sheet, Sheet); top["pearl"] = true; top["solid"] = true; top["bob"] = Float();
        foreach (var (q, name) in new[] { (-88.0, "sandglass"), (88.0, "jar") })
        {
            var (x, z) = On(q, .5); p.Add("flat", "glow", x, High + .006, z, .19, .19, "#050819CC")["bob"] = Float();
            var o = p.Add("facing", name, x, High + .012, z, .155, .189); o["pivot"] = new JArray(.5, .05); o["solid"] = true; o["bob"] = Float();
        }
        // Motes of light that rise from it, spread by the golden angle
        for (int i = 0; i < 12; i++)
        {
            double share = (i * .618) % 1, phase = (i * 137.5) % 360; var (x, z) = On(-120 + 240 * ((i * .382 + .1) % 1), share); double size = .025 + .025 * ((i * .27) % 1);
            p.Add("facing", "glow", x, High + .01, z, size, size, "#CCE0FFCC", true)["rise"] = Wave("metres", .45, Math.Round(7 + 6 * ((i * .41) % 1), 2), Math.Round(phase, 1));
        }
        return p.List;
    }

    // One thing for sale: it floats over the front of the moon, low enough to leave the keeper in sight, with its light behind it and its shade on the pearl. The point it is placed at (`goods`) is 1 m in front of the keeper.
    private static JArray Good(string picture, double width, double height, string glow)
    {
        const double Z = -.20; var p = new Pieces(); p.Add("flat", "glow", 0, High + .006, Z, .26, .26, "#050819BF")["bob"] = Float();
        p.Add("facing", "glow", 0, High + .03 + height * .4, Z + .01, .62, .62, glow, true)["bob"] = Wave("metres", .025, 3.9);
        var o = p.Add("facing", picture, 0, High + .035, Z, width, height); o["pivot"] = new JArray(.5, 0); o["solid"] = true; o["bob"] = Wave("metres", .025, 3.9); o["swing"] = Wave("degrees", 3, 7);
        return p.List;
    }

    private static JObject Thing(string interactable, JArray pieces) => new JObject { ["footprint"] = new JObject { ["width"] = 2, ["depth"] = 2 }, ["blocksPath"] = false, ["breakable"] = false, ["interactable"] = interactable, ["pieces"] = pieces };

    public static void Register(EveRegistry<PNInstanceDefinition> instances)
    {
        var counter = Thing("project_n:shop_rogue", Counter()); counter["round"] = new JObject { ["radius"] = Outer, ["at"] = new JArray(0, Front) };
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.ShopRogue, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(), counter));
        instances.Register(new PNPlaceableDefinition(PNPlaceableIds.ShopHeal, typeof(PNPlaceableVanishLogic), () => new PNPlaceableVanishLogic(), Thing("project_n:shop_heal", Good("flask", .215, .262, "#FFB3CC4D"))));
    }
}
