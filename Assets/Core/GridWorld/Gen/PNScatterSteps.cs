using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The scatter steps (Docs/PlaceablePlan.md 3.11, PL9): `project_n:scatter` (by density over a rectangle), `project_n:count` (exactly N or a number in a range) and `project_n:cluster` (around points, within a
//     radius, apart from each other). Each picks things from `things` by `weights`, tries spots from its own random stream and puts a thing down only where the ONE placement check of a running world allows it
//     (PNGridPlacements.CanPlace / CheckSmall through the map document; a decor only has to stay inside the world). A step names a `group`; the world's descriptor scales the group's density or count (`scatter`,
//     default 1). `require` n: when fewer than n were put down the step reports a shortfall and the chain runs again from the start with the next seed (PNGridMapGen, at most 8 runs), then fails naming the step.
// VI: Ba bước rải: theo mật độ, đúng số hoặc khoảng, theo cụm. Mỗi chỗ thử đi qua cùng hàm kiểm đặt; nhóm có hệ số trong mô tả thế giới; `require` thiếu thì chạy lại cả chuỗi với hạt giống kế tiếp.
public sealed class PNMapShortfallException : PNMapStepException
{
    public int Placed { get; }
    public int Required { get; }
    public PNMapShortfallException(EveId step, int placed, int required) : base(step, "placed " + placed + " of the " + required + " it requires.") { Placed = placed; Required = required; }
}

internal sealed class PNScatter
{
    public const int MaxAttemptsPerThing = 12, MaxAttempts = 200000;
    private readonly PNGridGenContext c;
    private readonly PNPlaceableDefinition[] things;
    private readonly double[] cumulative;
    private readonly int ground;
    private readonly bool turn;
    private readonly int style;
    private readonly double spacing;
    private readonly List<(double x, double z)> placed = new List<(double, double)>();
    public PNGridRegion Region { get; }
    public int Count => placed.Count;
    public double Scale { get; }

    public PNScatter(PNGridGenContext context, PNMapStepArgs args, double spacing = 0)
    {
        c = context; this.spacing = spacing;
        var ids = args.Ids("things");
        things = ids.Select(id => c.Doc.Definition(id) ?? throw new FormatException("There is no placeable " + id + ".")).ToArray();
        if (c.DecorOnly) foreach (var t in things) if (!t.Settings.Decor) throw new FormatException(t.Id + " is not decor; the steps a map runs after it is built put down only decor.");
        var weights = args.Numbers("weights");
        if (weights.Count > 0 && weights.Count != things.Length) throw new FormatException("weights has one number per thing.");
        cumulative = new double[things.Length]; double sum = 0;
        for (int i = 0; i < things.Length; i++) { sum += weights.Count > 0 ? weights[i] : 1; cumulative[i] = sum; }
        if (sum <= 0) throw new FormatException("At least one weight is above 0.");
        var data = c.Doc.Data;
        int x1 = args.Integer("x1", data.Width - 1), z1 = args.Integer("z1", data.Depth - 1);
        Region = new PNGridRegion(args.Integer("x0"), args.Integer("z0"), x1, z1);
        if (!Region.IsValid || x1 >= data.Width || z1 >= data.Depth) throw new FormatException("The rectangle (x0, z0, x1, z1) is inside the map with x0 <= x1 and z0 <= z1.");
        string groundId = args.Text("ground");
        ground = groundId == null ? -1 : c.Doc.Palette.ToList().IndexOf(groundId);
        if (groundId != null && ground < 0) throw new FormatException("The world has no ground type " + groundId + ".");
        turn = args.Bool("turn"); style = args.Integer("style");
        Scale = c.Doc.Descriptor.ScaleOf(args.Text("group"));
    }

    public double AreaSquareMetres => (Region.X1 - Region.X0 + 1) * (double)(Region.Z1 - Region.Z0 + 1) * c.Doc.Data.CellSize * c.Doc.Data.CellSize;

    // A random point (metres) in the rectangle.
    public (double x, double z) Point()
    {
        float cell = c.Doc.Data.CellSize;
        return ((Region.X0 + c.Random.NextDouble() * (Region.X1 - Region.X0 + 1)) * cell, (Region.Z0 + c.Random.NextDouble() * (Region.Z1 - Region.Z0 + 1)) * cell);
    }

    // Tries to put one thing (picked by weight) at a point in metres; true when it went down.
    public bool Try(double x, double z)
    {
        var data = c.Doc.Data; float cellSize = data.CellSize;
        // the draws come first, so a refused spot uses the stream the same way as an accepted one
        double pick = c.Random.NextDouble() * cumulative[cumulative.Length - 1];
        int dir = turn ? c.Random.NextInt(4) : 0;
        var thing = things[Array.FindIndex(cumulative, w => pick < w) is int i && i >= 0 ? i : things.Length - 1];
        int styles = Styles(thing);
        int chosenStyle = style >= 0 ? style : c.Random.NextInt(styles);
        if (x < 0 || z < 0) return false;
        int cx = (int)Math.Floor(x / cellSize), cz = (int)Math.Floor(z / cellSize);
        if (!data.InBounds(cx, cz)) return false;
        if (ground >= 0 && data.GroundAt(cx, cz) != ground) return false;
        if (spacing > 0) foreach (var p in placed) if ((p.x - x) * (p.x - x) + (p.z - z) * (p.z - z) < spacing * spacing) return false;
        string id = thing.Id.ToString();
        if (thing.Settings.Small != null)
        {
            int px = PNPlacementFine.Ticks(x), pz = PNPlacementFine.Ticks(z);
            var check = c.Doc.Placements.CheckSmall(thing, px, pz, dir);
            // decor takes no room, but it is not strewn over a wall or a placed thing (decision 27: the scatter leaves what blocks or breaks alone)
            if (thing.Settings.Decor && (data.IsSolid(cx, cz) || c.Doc.Placements.At(cx, cz) != null)) return false;
            if (thing.Settings.Decor) { if (!check.Ok && check.Code != PNPlacementReasons.WorldFull) return false; c.Doc.PlaceDecor(id, px, pz, dir, chosenStyle); }
            else { if (!check.Ok) return false; c.Doc.PlaceSmall(id, px, pz, dir, chosenStyle); }
        }
        else
        {
            if (!c.Doc.Placements.CanPlace(thing, cx, cz, dir, out _)) return false;
            c.Doc.Place(id, cx, cz, dir, chosenStyle);
        }
        placed.Add((x, z)); return true;
    }

    private static int Styles(PNPlaceableDefinition thing)
    {
        var look = thing.Settings.Look;
        int n = look == null ? 1 : Math.Max(look.Styles.Count, look.Models?.Count ?? 0);
        return Math.Max(1, Math.Min(n, PNLookLimits.MaxStyles));
    }

    // Common fields of the three steps.
    public static IEnumerable<PNMapStepField> Common() => new[]
    {
        PNMapStepField.Ids("things", true, "The placeables to put down (decor or not)."),
        PNMapStepField.Numbers("weights", 0, 1000, "One weight per thing (absent = equal)."),
        PNMapStepField.Text("group", false, "The density group; the world's descriptor may scale it (`scatter`, default 1)."),
        PNMapStepField.Id("ground", false, "Only spots whose ground is this material."),
        PNMapStepField.Bool("turn", false, "Turn each thing to a random one of the four directions."),
        PNMapStepField.Integer("style", -1, -1, PNLookLimits.MaxStyles - 1, "The look style (-1 = a random one of the thing's)."),
        PNMapStepField.Integer("x0", 0, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, first cell column."),
        PNMapStepField.Integer("z0", 0, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, first cell row."),
        PNMapStepField.Integer("x1", null, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, last cell column (absent = the last of the map)."),
        PNMapStepField.Integer("z1", null, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, last cell row (absent = the last of the map)."),
        PNMapStepField.Integer("require", 0, 0, 100000, "At least this many must go down, or the chain runs again with the next seed."),
    };

    public static void Require(PNGridGenContext context, PNMapStepArgs args, int placed, EveId step)
    {
        int required = args.Integer("require");
        if (placed < required) throw new PNMapShortfallException(step, placed, required);
    }
}

public sealed class PNScatterStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared = PNScatter.Common().Concat(new[]
    {
        PNMapStepField.Number("density", 1, 0, 100, "Things per 100 square metres of the rectangle (times the group's factor)."),
    }).ToArray();
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        var s = new PNScatter(c, args);
        int wanted = (int)Math.Round(args.Number("density") * s.Scale * s.AreaSquareMetres / 100);
        int attempts = (int)Math.Min(PNScatter.MaxAttempts, (long)wanted * PNScatter.MaxAttemptsPerThing);
        // density means "about this many": each try is one spot; a refused spot is not tried again elsewhere (the count follows the free space)
        for (int i = 0; i < wanted && i < attempts; i++) { var p = s.Point(); s.Try(p.x, p.z); }
        PNScatter.Require(c, args, s.Count, PNMapStepIds.Scatter);
    }
}

public sealed class PNCountStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared = PNScatter.Common().Concat(new[]
    {
        PNMapStepField.Integer("count", 1, 0, 10000, "How many (when min/max are absent)."),
        PNMapStepField.Integer("min", null, 0, 10000, "A range: at least (with max)."),
        PNMapStepField.Integer("max", null, 0, 10000, "A range: at most (with min)."),
    }).ToArray();
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        var s = new PNScatter(c, args);
        int min = args.Integer("min"), max = args.Integer("max");
        if ((min >= 0) != (max >= 0)) throw new FormatException("count: min and max go together.");
        if (min > max) throw new FormatException("count: min <= max.");
        int wanted = min >= 0 ? min + c.Random.NextInt(max - min + 1) : args.Integer("count");
        wanted = (int)Math.Round(wanted * s.Scale);
        int attempts = (int)Math.Min(PNScatter.MaxAttempts, (long)Math.Max(1, wanted) * PNScatter.MaxAttemptsPerThing);
        for (int i = 0; i < attempts && s.Count < wanted; i++) { var p = s.Point(); s.Try(p.x, p.z); }
        PNScatter.Require(c, args, s.Count, PNMapStepIds.Count);
    }
}

public sealed class PNClusterStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared = PNScatter.Common().Concat(new[]
    {
        PNMapStepField.Integer("clusters", 1, 1, 256, "How many clusters (their centres random in the rectangle, unless x and z are given)."),
        PNMapStepField.Integer("x", null, 0, PNGridWorldLimits.MaxCells - 1, "The cell column of the one cluster's centre."),
        PNMapStepField.Integer("z", null, 0, PNGridWorldLimits.MaxCells - 1, "The cell row of the one cluster's centre."),
        PNMapStepField.Number("radius", 3, .1, 64, "Metres from the centre."),
        PNMapStepField.Number("spacing", 0, 0, 16, "The least distance between two things of the step, in metres."),
        PNMapStepField.Integer("count", 6, 0, 1000, "Things per cluster (times the group's factor)."),
    }).ToArray();
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        var s = new PNScatter(c, args, args.Number("spacing"));
        bool fixedCentre = args.Has("x") || args.Has("z");
        if (fixedCentre && !(args.Has("x") && args.Has("z"))) throw new FormatException("cluster: x and z go together.");
        int clusters = fixedCentre ? 1 : args.Integer("clusters");
        double radius = args.Number("radius"); float cell = c.Doc.Data.CellSize;
        int perCluster = (int)Math.Round(args.Integer("count") * s.Scale);
        for (int k = 0; k < clusters; k++)
        {
            var centre = fixedCentre ? ((args.Integer("x") + .5) * cell, (args.Integer("z") + .5) * cell) : s.Point();
            int before = s.Count, attempts = Math.Max(1, perCluster) * PNScatter.MaxAttemptsPerThing;
            for (int i = 0; i < attempts && s.Count - before < perCluster; i++)
            {
                // uniform in the disc
                double r = radius * Math.Sqrt(c.Random.NextDouble()), a = c.Random.NextDouble() * 2 * Math.PI;
                s.Try(centre.Item1 + r * Math.Cos(a), centre.Item2 + r * Math.Sin(a));
            }
        }
        PNScatter.Require(c, args, s.Count, PNMapStepIds.Cluster);
    }
}
