using System;
using EveEngine;

// EN: The grid side of placing an item (Docs/ItemFoundationPlan.md IT4b): the reach of a cell and putting a ground as the top layer of a ground cell through the edit gateway. A placed thing goes through
//     PNGridPlacements.TryPlace, which has its own rules.
// VI: Phía lưới của việc đặt vật phẩm: tầm với và đặt một nền làm lớp trên cùng của ô nền qua cổng sửa ô.
public static class PNItemPlacing
{
    // Metres from a position to the nearest edge of the cells; the slack covers a little lag.
    public const float ReachSlack = .5f;
    public static bool InReach(float cellSize, float x, float z, PNGridRegion cells, float reach)
    {
        float dx = Math.Max(Math.Max(cells.X0 * cellSize - x, 0), x - (cells.X1 + 1) * cellSize);
        float dz = Math.Max(Math.Max(cells.Z0 * cellSize - z, 0), z - (cells.Z1 + 1) * cellSize);
        return Math.Sqrt(dx * dx + dz * dz) <= reach + ReachSlack;
    }

    // The navigation cells of the ground cell that holds (x, z).
    public static PNGridRegion GroundCell(PNGridWorldData data, int x, int z)
    {
        int f = data.GroundFactor, x0 = x / f * f, z0 = z / f * f;
        return new PNGridRegion(x0, z0, Math.Min(x0 + f, data.Width) - 1, Math.Min(z0 + f, data.Depth) - 1);
    }

    // Whether the ground can go on the ground cell of (x, z); `edit` is what would be submitted.
    public static bool CanPlaceGround(EveRegistryHub hub, PNGridWorldData data, EveId ground, int x, int z, out PNGridEdit edit, out string reason)
    {
        edit = default; reason = null;
        if (!data.InBounds(x, z)) { reason = "Outside the world."; return false; }
        if (data.IsSolid(x, z)) { reason = "Something solid is there."; return false; }
        int index = data.GroundIndexOf(hub.Grounds().ResolveIdentity(ground).ToString());
        if (index < 0 || index == data.VoidIndex) { reason = "This world has no such ground."; return false; }
        var cells = GroundCell(data, x, z); int gx = x / data.GroundFactor, gz = z / data.GroundFactor;
        int n = data.LayerCount(gx, gz); var square = PNGroundLayer.Square((ushort)index);
        if (n > 0 && data.Layer(gx, gz, n - 1) == square) { reason = "That ground is already there."; return false; }
        edit = n == 0 ? PNGridEdit.GroundStack(cells.X0, cells.Z0, new[] { square }) : PNGridEdit.SetLayer(cells.X0, cells.Z0, n < PNGroundLimits.MaxLayers ? n : n - 1, square);
        return true;
    }

    public static bool PlaceGround(EveRegistryHub hub, PNGridWorldData data, PNGridEditor editor, EveId ground, int x, int z, out string reason)
    {
        if (!CanPlaceGround(hub, data, ground, x, z, out var edit, out reason)) return false;
        var batch = new PNGridEditBatch(); batch.Add(edit);
        var result = editor.Submit(batch);
        reason = result.Reason; return result.Accepted;
    }
}
