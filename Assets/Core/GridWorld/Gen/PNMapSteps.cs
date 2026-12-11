using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: Map generator steps as a registry of the content session (Docs/PlaceablePlan.md 3.14, PL9a), replacing the static PNGridMapSteps: public ids with a namespace (`project_n:noise_ground`), `base:` aliases a mod
//     may override, implementations made by factories registered in a content module, sealed with the session. Each step DECLARES its fields (name, type, default, limits, description); a chain is checked against the
//     declarations before it runs and a step reads its arguments (or the declared default) through PNMapStepArgs, so a default lives in one place. A step runs behind PNGuardedMapStep: whatever it throws stops the
//     chain as a PNMapStepException naming the step. A chain names steps by full id; a bare name (the old form) is refused with the right id. Pure C#.
// VI: Bước sinh map thành sổ của phiên: mã có không gian tên, bí danh base:, factory đăng ký trong module nội dung; mỗi bước khai trường có kiểu; chạy qua lớp bảo vệ; chuỗi dùng mã đầy đủ.
public enum PNMapStepFieldType { Number, Integer, Text, Bool, Id, IdList, NumberList }

public sealed class PNMapStepField
{
    public const int MaxFields = 32, MaxText = 128, MaxDescription = 512, MaxList = 32;
    public string Name { get; }
    public PNMapStepFieldType Type { get; }
    public bool Required { get; }
    // The value used when the chain leaves the field out (null: none; a required field has none).
    public JToken Default { get; }
    public double? Min { get; }
    public double? Max { get; }
    public string Description { get; }

    public PNMapStepField(string name, PNMapStepFieldType type, JToken defaultValue = null, double? min = null, double? max = null, bool required = false, string description = "")
    {
        if (string.IsNullOrEmpty(name) || name.Length > 32 || !name.All(c => c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_')) throw new ArgumentException("A step field name is a word of letters, digits and _.", nameof(name));
        if (name == "step") throw new ArgumentException("\"step\" names the step itself.", nameof(name));
        if (min.HasValue && max.HasValue && min > max) throw new ArgumentException("A step field's min is at most its max.");
        if ((min.HasValue || max.HasValue) && type != PNMapStepFieldType.Number && type != PNMapStepFieldType.Integer && type != PNMapStepFieldType.NumberList) throw new ArgumentException("Only number fields have limits.");
        if (required && defaultValue != null) throw new ArgumentException("A required field has no default.");
        if (description != null && description.Length > MaxDescription) throw new ArgumentException("A step field description is at most " + MaxDescription + " characters.");
        Name = name; Type = type; Required = required; Min = min; Max = max; Description = description ?? "";
        if (defaultValue != null) { Check(defaultValue, "default"); Default = defaultValue.DeepClone(); }
    }

    public static PNMapStepField Number(string name, double fallback, double min, double max, string description = "") => new PNMapStepField(name, PNMapStepFieldType.Number, fallback, min, max, false, description);
    public static PNMapStepField Integer(string name, int? fallback, int min, int max, string description = "") => new PNMapStepField(name, PNMapStepFieldType.Integer, fallback.HasValue ? new JValue(fallback.Value) : null, min, max, false, description);
    public static PNMapStepField Id(string name, bool required, string description = "") => new PNMapStepField(name, PNMapStepFieldType.Id, null, null, null, required, description);
    public static PNMapStepField Text(string name, bool required, string description = "") => new PNMapStepField(name, PNMapStepFieldType.Text, null, null, null, required, description);
    public static PNMapStepField Ids(string name, bool required, string description = "") => new PNMapStepField(name, PNMapStepFieldType.IdList, null, null, null, required, description);
    public static PNMapStepField Numbers(string name, double min, double max, string description = "") => new PNMapStepField(name, PNMapStepFieldType.NumberList, null, min, max, false, description);
    public static PNMapStepField Bool(string name, bool fallback, string description = "") => new PNMapStepField(name, PNMapStepFieldType.Bool, fallback, null, null, false, description);

    // A value against the declaration (type and limits). `where` names it in the message. Throws FormatException.
    public void Check(JToken value, string where)
    {
        string what = "Field " + Name + (where == null ? "" : " (" + where + ")");
        switch (Type)
        {
            case PNMapStepFieldType.Number:
            case PNMapStepFieldType.Integer:
                if (Type == PNMapStepFieldType.Integer ? value.Type != JTokenType.Integer : value.Type != JTokenType.Integer && value.Type != JTokenType.Float) throw new FormatException(what + " must be " + (Type == PNMapStepFieldType.Integer ? "a whole number." : "a number."));
                double v = (double)value;
                if (double.IsNaN(v) || double.IsInfinity(v) || Min.HasValue && v < Min || Max.HasValue && v > Max) throw new FormatException(what + " is " + Format(Min) + " to " + Format(Max) + ".");
                break;
            case PNMapStepFieldType.Bool:
                if (value.Type != JTokenType.Boolean) throw new FormatException(what + " is true or false.");
                break;
            case PNMapStepFieldType.Text:
                if (value.Type != JTokenType.String || ((string)value).Length > MaxText) throw new FormatException(what + " is text of at most " + MaxText + " characters.");
                break;
            case PNMapStepFieldType.Id:
                if (value.Type != JTokenType.String || ((string)value).Length > MaxText || !EveId.TryParse((string)value, out _)) throw new FormatException(what + " is an id of the form namespace:name.");
                break;
            case PNMapStepFieldType.IdList:
                if (!(value is JArray ids) || ids.Count < 1 || ids.Count > MaxList || ids.Any(x => x.Type != JTokenType.String || ((string)x).Length > MaxText || !EveId.TryParse((string)x, out _))) throw new FormatException(what + " is a list of 1 to " + MaxList + " ids of the form namespace:name.");
                break;
            case PNMapStepFieldType.NumberList:
                if (!(value is JArray numbers) || numbers.Count < 1 || numbers.Count > MaxList || numbers.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float || double.IsNaN((double)x) || Min.HasValue && (double)x < Min || Max.HasValue && (double)x > Max))
                    throw new FormatException(what + " is a list of 1 to " + MaxList + " numbers, each " + Format(Min) + " to " + Format(Max) + ".");
                break;
        }
    }
    private static string Format(double? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "any";

    public JObject ToJson()
    {
        var o = new JObject { ["name"] = Name, ["type"] = Type.ToString().ToLowerInvariant() };
        if (Required) o["required"] = true;
        if (Default != null) o["default"] = Default.DeepClone();
        if (Min.HasValue) o["min"] = Min.Value;
        if (Max.HasValue) o["max"] = Max.Value;
        if (Description.Length > 0) o["description"] = Description;
        return o;
    }
}

// The arguments of one step in a chain, checked against its declaration; a field left out reads as its declared default.
public sealed class PNMapStepArgs
{
    private readonly Dictionary<string, PNMapStepField> fields;
    public JObject Raw { get; }
    public PNMapStepArgs(PNMapStepDefinition step, JObject raw) { fields = step.Fields.ToDictionary(x => x.Name, StringComparer.Ordinal); Raw = raw ?? new JObject(); }
    public bool Has(string name) => Raw[name] != null;
    private JToken Value(string name)
    {
        if (!fields.TryGetValue(name, out var field)) throw new InvalidOperationException("The step reads " + name + ", which it does not declare.");
        return Raw[name] ?? field.Default;
    }
    public double Number(string name) { var v = Value(name); return v == null ? double.NaN : (double)v; }
    public int Integer(string name, int whenAbsent = -1) { var v = Value(name); return v == null ? whenAbsent : (int)v; }
    public string Text(string name) { var v = Value(name); return v == null ? null : (string)v; }
    public bool Bool(string name) { var v = Value(name); return v != null && (bool)v; }
    public IReadOnlyList<string> Ids(string name) { var v = Value(name) as JArray; return v == null ? Array.Empty<string>() : v.Select(x => (string)x).ToArray(); }
    public IReadOnlyList<double> Numbers(string name) { var v = Value(name) as JArray; return v == null ? Array.Empty<double>() : v.Select(x => (double)x).ToArray(); }
}

public interface IPNMapStep
{
    // Edits the document of `context` (through its own operations, one undoable compound around the chain). Throws FormatException for an argument it cannot use on this map.
    void Run(PNGridGenContext context, PNMapStepArgs args);
}

// Thrown when a step fails: the chain stops, the message names the step id and what went wrong. A FormatException, so callers that refuse a bad chain keep refusing it.
public class PNMapStepException : FormatException
{
    public EveId Step { get; }
    public PNMapStepException(EveId step, string message, Exception inner = null) : base("Map step " + step + ": " + message, inner) { Step = step; }
}

public sealed class PNGuardedMapStep : IPNMapStep
{
    private readonly IPNMapStep inner;
    public EveId Id { get; }
    public PNGuardedMapStep(EveId id, IPNMapStep inner) { Id = id; this.inner = inner ?? throw new ArgumentNullException(nameof(inner)); }
    public void Run(PNGridGenContext context, PNMapStepArgs args)
    {
        try { inner.Run(context, args); }
        catch (PNMapStepException) { throw; }
        catch (Exception error) when (!(error is OutOfMemoryException) && !(error is StackOverflowException))
        {
            throw new PNMapStepException(Id, error.Message, error);
        }
    }
}

public sealed class PNMapStepDefinition : EveIIdentified
{
    public const int MaxText = 128, MaxDescription = 512;
    public EveId Id { get; }
    public string Implementation => ImplementationType.FullName;
    [JsonIgnore] public Type ImplementationType { get; }
    public string Description { get; }
    [JsonIgnore] public IReadOnlyList<PNMapStepField> Fields { get; }
    public JArray FieldsJson => new JArray(Fields.Select(x => x.ToJson()));
    // Shared: a step keeps no state between runs (it gets everything through the context). Always the guarded view.
    [JsonIgnore] public IPNMapStep Step { get; }

    public PNMapStepDefinition(EveId id, Type implementation, Func<IPNMapStep> create, IEnumerable<PNMapStepField> fields, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > MaxText) throw new ArgumentException("A map step needs a valid id.", nameof(id));
        if (implementation == null || implementation.IsAbstract || implementation.IsInterface || !typeof(IPNMapStep).IsAssignableFrom(implementation)) throw new ArgumentException("A map step implementation is a concrete IPNMapStep.", nameof(implementation));
        if (create == null) throw new ArgumentNullException(nameof(create));
        if (description != null && description.Length > MaxDescription) throw new ArgumentException("A map step description is at most " + MaxDescription + " characters.", nameof(description));
        var list = (fields ?? Enumerable.Empty<PNMapStepField>()).ToArray();
        if (list.Length > PNMapStepField.MaxFields) throw new ArgumentException("A map step declares at most " + PNMapStepField.MaxFields + " fields.");
        if (list.Any(x => x == null) || list.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != list.Length) throw new ArgumentException("A map step declares each field once.");
        var made = create() ?? throw new InvalidOperationException("Map step " + id + " made nothing.");
        if (made.GetType() != implementation) throw new InvalidOperationException("Map step " + id + " made a " + made.GetType().FullName + ", not its " + implementation.FullName + ".");
        Id = id; ImplementationType = implementation; Description = description ?? ""; Fields = list; Step = new PNGuardedMapStep(id, made);
    }

    // One step object of a chain against the declaration: only declared fields, each of its type and within its limits, the required ones present.
    public void CheckArgs(JObject o, int index)
    {
        string where = "step " + (index + 1) + " (" + Id + ")";
        foreach (var p in o.Properties())
        {
            if (p.Name == "step") continue;
            var field = Fields.FirstOrDefault(x => x.Name == p.Name) ?? throw new FormatException("Step " + Id + " has no argument " + p.Name + ".");
            field.Check(p.Value, where);
        }
        foreach (var field in Fields) if (field.Required && o[field.Name] == null) throw new FormatException("Step " + Id + " needs " + field.Name + " (" + where + ").");
    }
}

public static class PNMapStepIds
{
    public static readonly EveId NoiseGround = EveId.Parse("project_n:noise_ground");
    public static readonly EveId AutoShape = EveId.Parse("project_n:auto_shape");
    public static readonly EveId NoiseHeight = EveId.Parse("project_n:noise_height");
    public static readonly EveId Stamp = EveId.Parse("project_n:stamp");
    public static readonly EveId Scatter = EveId.Parse("project_n:scatter");
    public static readonly EveId Count = EveId.Parse("project_n:count");
    public static readonly EveId Cluster = EveId.Parse("project_n:cluster");
}

// Looking steps up in a session's registry (with `base:` aliases and overrides). A bare name is refused with the id it probably meant.
public static class PNMapSteps
{
    public static Func<string, PNMapStepDefinition> Of(EveRegistryHub hub)
    {
        if (hub == null) throw new ArgumentNullException(nameof(hub));
        var registry = hub.MapSteps();
        return name =>
        {
            if (name == null) return null;
            if (!name.Contains(":"))
            {
                var near = registry.Snapshot().Keys.FirstOrDefault(x => x.Path == name);
                throw new FormatException("Generator step \"" + name + "\" needs its full id" + (near.IsValid ? ": " + near : " (namespace:name)") + ".");
            }
            return EveId.TryParse(name, out var id) && registry.TryGet(id, out var step) ? step : null;
        };
    }
}

// The base steps (Docs/SandboxPlan.md G9, GroundSurfacePlan GS7/PL6): noise_ground, auto_shape, noise_height, stamp.
public sealed class PNNoiseGroundStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared =
    {
        PNMapStepField.Id("ground", true, "The ground material laid where the noise passes the threshold (the void clears the cell)."),
        PNMapStepField.Number("scale", 16, 2, 512, "Metres per noise lattice step."),
        PNMapStepField.Number("threshold", .5, 0, 1, "Cells whose noise is at least this get the ground."),
        PNMapStepField.Integer("layer", null, 0, PNGroundLimits.MaxLayers - 1, "The layer it goes on; absent = on top of what is there."),
    };
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        string ground = args.Text("ground");
        int index = c.Doc.Palette.ToList().IndexOf(ground);
        if (index < 0) throw new FormatException("noise_ground: the world has no ground type " + ground + ".");
        double scale = args.Number("scale"), threshold = args.Number("threshold");
        var data = c.Doc.Data; float cell = data.CellSize * data.GroundFactor;
        int layer = args.Integer("layer");
        var cells = new List<(int gx, int gz)>();
        for (int gz = 0; gz < data.GroundRows; gz++) for (int gx = 0; gx < data.GroundColumns; gx++)
            if (c.Noise((gx + .5) * cell, (gz + .5) * cell, scale) >= threshold) cells.Add((gx, gz));
        // The void clears the cell; otherwise the ground goes on `layer`, or on top of what is there (GS7; a full cell has its top replaced). A cell that already has it on top is left alone.
        var edits = new List<PNGridEdit>();
        foreach (var (gx, gz) in cells)
        {
            int x = gx * data.GroundFactor, z = gz * data.GroundFactor, count = data.LayerCount(gx, gz);
            if (index == data.VoidIndex) { edits.Add(new PNGridEdit(PNGridEditKind.Ground, x, z, index)); continue; }
            int at = layer >= 0 ? layer : count > 0 && data.TopGround(gx, gz) == index ? -1 : Math.Min(count, PNGroundLimits.MaxLayers - 1);
            if (at < 0 || at > count || at < count && data.Layer(gx, gz, at).Material == index) continue;
            edits.Add(PNGridEdit.SetLayer(x, z, at, PNGroundLayer.Square((ushort)index)));
        }
        c.Doc.Edit("noise ground", edits);
    }
}

// Runs the materials' shaping rules over a rectangle of cells (the whole map by default); `layer` absent = every layer above the bottom, `ground` = only that material, `fill` true = also round the inner corners.
public sealed class PNAutoShapeStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared =
    {
        PNMapStepField.Integer("layer", null, 1, PNGroundLimits.MaxLayers - 1, "Only this layer; absent = every layer above the bottom."),
        PNMapStepField.Id("ground", false, "Only this material."),
        PNMapStepField.Bool("fill", false, "Also round the inner corners (the rules' fill rows)."),
        PNMapStepField.Integer("x0", 0, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, first cell column."),
        PNMapStepField.Integer("z0", 0, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, first cell row."),
        PNMapStepField.Integer("x1", null, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, last cell column (absent = the last of the map)."),
        PNMapStepField.Integer("z1", null, 0, PNGridWorldLimits.MaxCells - 1, "Rectangle, last cell row (absent = the last of the map)."),
    };
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        var data = c.Doc.Data;
        int x0 = args.Integer("x0"), z0 = args.Integer("z0"), x1 = args.Integer("x1", data.Width - 1), z1 = args.Integer("z1", data.Depth - 1);
        if (x1 >= data.Width || z1 >= data.Depth) throw new FormatException("auto_shape: the rectangle is outside the map.");
        var region = new PNGridRegion(x0, z0, x1, z1);
        if (!region.IsValid) throw new FormatException("auto_shape: x0 <= x1 and z0 <= z1.");
        c.Doc.AutoShape(region, args.Integer("layer"), args.Text("ground"), args.Bool("fill"));
    }
}

public sealed class PNNoiseHeightStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared =
    {
        PNMapStepField.Number("scale", 24, 2, 512, "Metres per noise lattice step."),
        PNMapStepField.Number("amplitude", 4, 0, 40, "The highest hill, in height steps (0.25 m)."),
    };
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        double scale = args.Number("scale"), amplitude = args.Number("amplitude");
        var data = c.Doc.Data; var edits = new List<PNGridEdit>();
        for (int z = 0; z < data.Depth; z++) for (int x = 0; x < data.Width; x++)
            edits.Add(new PNGridEdit(PNGridEditKind.Height, x, z, (int)Math.Round(c.Noise((x + .5) * data.CellSize, (z + .5) * data.CellSize, scale) * amplitude)));
        c.Doc.Edit("noise height", edits);
    }
}

public sealed class PNStampStep : IPNMapStep
{
    public static readonly PNMapStepField[] Declared =
    {
        PNMapStepField.Text("stamp", true, "The stamp's name in the chain's stamp library."),
        new PNMapStepField("x", PNMapStepFieldType.Integer, null, 0, PNGridWorldLimits.MaxCells - 1, true, "Cell column of the stamp's corner."),
        new PNMapStepField("z", PNMapStepFieldType.Integer, null, 0, PNGridWorldLimits.MaxCells - 1, true, "Cell row of the stamp's corner."),
    };
    public void Run(PNGridGenContext c, PNMapStepArgs args)
    {
        string name = args.Text("stamp");
        var stamp = c.Stamps?.Invoke(name) ?? throw new FormatException("stamp: there is no stamp named " + name + ".");
        c.Doc.Paste(stamp, args.Integer("x"), args.Integer("z"));
    }
}

public static class PNMapStepRegistries
{
    // Called by PNContentModule: the step and map registries and the base steps with their `base:` aliases.
    public static void Create(EveRegistryHub hub)
    {
        hub.GetOrCreate<PNMapStepDefinition>(); hub.NameRegistry<PNMapStepDefinition>("mapSteps");
        hub.GetOrCreate<PNGridMapDefinition>(); hub.NameRegistry<PNGridMapDefinition>("gridMaps");
        var steps = hub.MapSteps();
        steps.Register(new PNMapStepDefinition(PNMapStepIds.NoiseGround, typeof(PNNoiseGroundStep), () => new PNNoiseGroundStep(), PNNoiseGroundStep.Declared, "A ground material where smooth noise passes a threshold, on a layer or on top."));
        steps.Register(new PNMapStepDefinition(PNMapStepIds.AutoShape, typeof(PNAutoShapeStep), () => new PNAutoShapeStep(), PNAutoShapeStep.Declared, "The materials' shaping rules over a rectangle."));
        steps.Register(new PNMapStepDefinition(PNMapStepIds.NoiseHeight, typeof(PNNoiseHeightStep), () => new PNNoiseHeightStep(), PNNoiseHeightStep.Declared, "Smooth hills."));
        steps.Register(new PNMapStepDefinition(PNMapStepIds.Stamp, typeof(PNStampStep), () => new PNStampStep(), PNStampStep.Declared, "A stamp from the chain's library, put down at a cell."));
        // PL9: the three scatter steps (PNScatterSteps.cs)
        steps.Register(new PNMapStepDefinition(PNMapStepIds.Scatter, typeof(PNScatterStep), () => new PNScatterStep(), PNScatterStep.Declared, "Things by density over a rectangle, chosen by weight."));
        steps.Register(new PNMapStepDefinition(PNMapStepIds.Count, typeof(PNCountStep), () => new PNCountStep(), PNCountStep.Declared, "Exactly N things, or a number in a range, over a rectangle."));
        steps.Register(new PNMapStepDefinition(PNMapStepIds.Cluster, typeof(PNClusterStep), () => new PNClusterStep(), PNClusterStep.Declared, "Things around points, within a radius and apart from each other."));
        foreach (var id in new[] { PNMapStepIds.NoiseGround, PNMapStepIds.AutoShape, PNMapStepIds.NoiseHeight, PNMapStepIds.Stamp, PNMapStepIds.Scatter, PNMapStepIds.Count, PNMapStepIds.Cluster })
            steps.RegisterBase(EveId.Parse("base:" + id.Path), id, "project_n", compatible: (a, b) => true);
    }
}
