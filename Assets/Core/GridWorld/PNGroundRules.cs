using System;
using System.Collections.Generic;
using System.Linq;

// EN: The material rules of a ground stack (Docs/GroundSurfacePlan.md 3.1, 4.4, GS1), pure so the edit gateway and map checks share them: every layer's shape is one its material allows, every layer's material
//     allows the material right under it (`allowedBelow`), and, for a sandbox edit, a layer of an indestructible material is not taken away or replaced. The structure (at most 8 layers, a full-square bottom, valid
//     clusters) is PNGridWorldData's own check.
// VI: Luật vật liệu của chồng lớp: hình được phép, vật liệu được nằm ngay dưới, không phá vật liệu indestructible (chỉ khi sửa kiểu sandbox).
public sealed class PNGroundRules
{
    private readonly Dictionary<string, PNGroundDefinition> materials;
    public PNGroundRules(IEnumerable<PNGroundDefinition> definitions)
    {
        materials = (definitions ?? throw new ArgumentNullException(nameof(definitions))).ToDictionary(x => x.Id.ToString(), StringComparer.Ordinal);
    }

    public PNGroundDefinition Material(PNGridWorldData data, int index) => index < data.Palette.Count && materials.TryGetValue(data.Palette[index], out var d) ? d : null;

    // Null when `after` may replace `before`; otherwise why not. `shaped` is the layer a shape edit changes (-1 for other edits).
    public string Check(PNGridWorldData data, IReadOnlyList<PNGroundLayer> before, IReadOnlyList<PNGroundLayer> after, int shaped, bool protectIndestructible)
    {
        var why = CheckStack(data, after);
        if (why != null) return why;
        if (protectIndestructible)
            for (int i = 0; i < before.Count; i++)
            {
                var m = Material(data, before[i].Material);
                if (m != null && m.Indestructible && (i >= after.Count || after[i].Material != before[i].Material)) return "layer " + i + " is " + m.Id + ", which cannot be dug or replaced.";
            }
        return null;
    }

    public string CheckStack(PNGridWorldData data, IReadOnlyList<PNGroundLayer> stack)
    {
        for (int i = 0; i < stack.Count; i++)
        {
            var layer = stack[i]; var m = Material(data, layer.Material);
            if (m == null) return "material " + (layer.Material < data.Palette.Count ? data.Palette[layer.Material] : layer.Material.ToString()) + " is not registered.";
            if (!layer.InCluster && layer.Shape < data.Shapes.Count && !m.AllowsShape(data.Shapes[layer.Shape].Id)) return m.Id + " does not allow shape " + data.Shapes[layer.Shape].Id + ".";
            if (i > 0 && !m.AllowsBelow(data.Palette[stack[i - 1].Material])) return m.Id + " may not lie on " + data.Palette[stack[i - 1].Material] + ".";
        }
        return null;
    }

    // The first ground cell of a whole world that breaks a material rule (a map or save that is loaded), or null.
    public string CheckWorld(PNGridWorldData data)
    {
        int g = data.GroundPerChunk; var fine = new HashSet<object>();
        for (int chunk = 0; chunk < data.ChunkCount; chunk++)
        {
            var form = data.PlainGround(chunk); if (form != null && fine.Contains(form)) continue;   // the same ground all over, and a chunk of it was fine
            int x0 = chunk % data.ChunksX * g, z0 = chunk / data.ChunksX * g;
            for (int gz = z0; gz < z0 + g; gz++) for (int gx = x0; gx < x0 + g; gx++)
            {
                var why = CheckStack(data, data.Stack(gx, gz));
                if (why != null) return "Ground cell (" + gx + "," + gz + "): " + why;
            }
            if (form != null) fine.Add(form);
        }
        return null;
    }
}
