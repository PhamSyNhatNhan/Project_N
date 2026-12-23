using System;
using System.Collections.Generic;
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
        if (!data.InBounds(x, z)) { reason = PNPlacementReasons.Outside; return false; }
        if (data.IsSolid(x, z)) { reason = PNPlacementReasons.Solid; return false; }
        int index = data.GroundIndexOf(hub.Grounds().ResolveIdentity(ground).ToString());
        if (index < 0 || index == data.VoidIndex) { reason = PNRefusalCodes.NoSuchGround; return false; }
        var cells = GroundCell(data, x, z); int gx = x / data.GroundFactor, gz = z / data.GroundFactor;
        int n = data.LayerCount(gx, gz); var square = PNGroundLayer.Square((ushort)index);
        if (n > 0 && data.Layer(gx, gz, n - 1) == square) { reason = PNRefusalCodes.GroundThere; return false; }
        edit = n == 0 ? PNGridEdit.GroundStack(cells.X0, cells.Z0, new[] { square }) : PNGridEdit.SetLayer(cells.X0, cells.Z0, n < PNGroundLimits.MaxLayers ? n : n - 1, square);
        return true;
    }

    // The cells a thing covers at (x, z) turned by `direction` (PL5: reach is measured to the turned footprint); a small thing at fine (px, pz): the cells its shape reaches into.
    public static PNGridRegion Region(PNGridWorldData data, PNPlaceableSettings settings, int x, int z, int direction, (int X, int Z)? fine = null)
    {
        if (settings.Small != null)
        {
            var at = fine ?? (PNPlacementFine.CellCentre(x, data.GroundFactor), PNPlacementFine.CellCentre(z, data.GroundFactor));
            return PNPlacementFine.Cells(PNPlacementFine.Shape(settings.Small, at.X, at.Z, direction & 3, data.GroundFactor));
        }
        var (w, d) = PNPlacementOrigin.Cells(settings, direction & 3);
        return new PNGridRegion(x, z, x + w - 1, z + d - 1);
    }

    // PL6 (Docs/PlaceablePlan.md 3.8): a material that declares `autoShape` is rounded (with the same material around it) by its rules once the layer is in, on the host, unless `plain` (the player held
    // Shift): then the square is put down HELD, so later rounding around it leaves it square too.
    public static bool PlaceGround(EveRegistryHub hub, PNGridWorldData data, PNGridEditor editor, EveId ground, int x, int z, out string reason, bool plain = false)
    {
        if (!CanPlaceGround(hub, data, ground, x, z, out var edit, out reason)) return false;
        var definition = hub.Grounds().TryGet(hub.Grounds().ResolveIdentity(ground), out var found) ? found : null;
        bool shaped = definition != null && definition.AutoShape && definition.Rules.IsValid;
        if (plain && shaped && edit.Layers != null && edit.Kind == PNGridEditKind.GroundLayer && edit.Index > 0)
            edit = PNGridEdit.SetLayer(edit.X, edit.Z, edit.Index, edit.Layers[0].WithHeld(true));
        var batch = new PNGridEditBatch(); batch.Add(edit);
        var result = editor.Submit(batch);
        reason = result.Reason;
        if (result.Accepted && shaped && !plain) PNGroundAutoShaper.For(editor, hub).Request(x / data.GroundFactor, z / data.GroundFactor);
        return result.Accepted;
    }

    // ---- the shape hammer (PL6, Docs/PlaceablePlan.md 3.8, decision 36) ----
    // The last stop of the hammer: the layer is freed and its material's rules round it again.
    public const string AutomaticShape = "automatic";

    // The hammer's choices for a material: its allowed one-cell shapes, each variant, the square first (the same list as the map tool's hammer), then AutomaticShape.
    public static List<(string Shape, int Variant)> HammerChoices(EveRegistryHub hub, PNGroundDefinition material)
    {
        var list = new List<(string, int)>();
        if (material == null) return list;
        foreach (var (id, shape) in PNGridMapContent.Of(hub).Shapes)
        {
            if (shape.IsMultiCell || !material.AllowsShape(id)) continue;
            for (int v = 0; v < shape.Variants; v++) list.Add((id, v));
        }
        list.Add((AutomaticShape, 0));
        return list;
    }

    // Whether the top layer of the ground cell of (x, z) can take `shape` (variant `variant`); `edit` is what would be submitted.
    public static bool CanHammer(EveRegistryHub hub, PNGridWorldData data, int x, int z, string shape, int variant, out PNGridEdit edit, out string reason)
    {
        edit = default; reason = null;
        if (!data.InBounds(x, z)) { reason = PNPlacementReasons.Outside; return false; }
        int gx = x / data.GroundFactor, gz = z / data.GroundFactor, top = data.LayerCount(gx, gz) - 1;
        // the bottom layer of a cell is always a full square
        if (top < 1) { reason = PNRefusalCodes.NothingToShape; return false; }
        var now = data.Layer(gx, gz, top);
        if (now.InCluster || data.Shapes[now.Shape].IsMultiCell) { reason = PNRefusalCodes.ShapeLocked; return false; }
        var cells = GroundCell(data, x, z);
        if (shape == AutomaticShape)
        {
            edit = PNGridEdit.Shape(cells.X0, cells.Z0, top, now.Shape, now.Variant, now.Pinned, -1, 0);
            return true;
        }
        var material = hub.Grounds().TryGet(EveId.Parse(data.Palette[now.Material]), out var found) ? found : null;
        var geometry = shape == null ? null : PNGridMapContent.Of(hub).Shape(shape);
        int index = geometry == null ? -1 : data.ShapeIndexOf(shape);
        if (material == null || geometry == null || index < 0 || geometry.IsMultiCell || !material.AllowsShape(shape) || variant < 0 || variant >= geometry.Variants) { reason = PNRefusalCodes.ShapeNotAllowed; return false; }
        edit = PNGridEdit.Shape(cells.X0, cells.Z0, top, index, variant, geometry.Variants > 1, -1, 1);
        return true;
    }

    // Gives the top layer the shape through the edit gateway: a chosen shape is HELD (auto-shaping leaves it); AutomaticShape frees it and asks its material to round it again.
    public static bool HammerShape(EveRegistryHub hub, PNGridWorldData data, PNGridEditor editor, int x, int z, string shape, int variant, out string reason)
    {
        if (!CanHammer(hub, data, x, z, shape, variant, out var edit, out reason)) return false;
        var batch = new PNGridEditBatch(); batch.Add(edit);
        var result = editor.Submit(batch);
        reason = result.Reason;
        if (result.Accepted && shape == AutomaticShape) PNGroundAutoShaper.For(editor, hub).Request(x / data.GroundFactor, z / data.GroundFactor);
        return result.Accepted;
    }
}

// EN: Where and how something is placed (Docs/PlaceablePlan.md 3.5, PL5; Docs/SandboxControlsPlan.md 6): the bag slot it comes from, the cell (x, z), the direction 0..3, the picture style 0..15 and, for a small
//     thing, its fine position `px`, `pz` in ticks of the ground lattice (instead of the cell's centre). PL6: `plain` (the player held Shift) puts a ground down without rounding it; the shape hammer names a
//     shape and its variant. The owner's machine chooses it, and it travels as the choice of a cast (`Encode`). TryDecode checks the ranges only; the host's placement rules decide the rest.
// VI: Đặt ở đâu và thế nào: ô túi, ô lưới, hướng, kiểu hình, vị trí mịn của đồ nhỏ, hình của búa. Máy người chơi chọn, đi kèm chiêu. Chỉ kiểm khoảng; luật đặt ở máy chủ quyết.
public readonly struct PNPlaceRequest
{
    public const int MaxStyle = 15;
    public readonly int Slot;
    public readonly int? X, Z, Px, Pz;
    public readonly int Direction, Style;
    public readonly bool Plain;
    // PL6, the shape hammer: the shape id (or PNItemPlacing.AutomaticShape) and its variant for the top layer of the ground cell of (x, z).
    public readonly string Shape;
    public readonly int Variant;
    public PNPlaceRequest(int slot, int? x = null, int? z = null, int direction = 0, int style = 0, int? px = null, int? pz = null, bool plain = false, string shape = null, int variant = 0)
    {
        Slot = slot; X = x; Z = z; Direction = direction; Style = style; Px = px; Pz = pz; Plain = plain; Shape = shape; Variant = variant;
    }
    public bool HasCell => X.HasValue && Z.HasValue;
    public (int X, int Z)? Fine => Px.HasValue && Pz.HasValue ? (Px.Value, Pz.Value) : ((int, int)?)null;
    // The highest tick a world can hold (its largest side in ground cells times the lattice).
    public static int MaxTick => PNGridWorldLimits.MaxCells * PNGroundLimits.Lattice;

    // One short text, because a choice travels with at most 256 bytes a message: slot|x|z|direction|style|px|pz|plain, an empty field is a missing one. The hammer's shape is a text of its own.
    public string Encode() => string.Join("|", Slot, X, Z, Direction, Style, Px, Pz, Plain ? 1 : 0);
    public string EncodeShape() => Shape == null ? null : Shape + "|" + Variant;
    // False when it is no such text, a number is out of its range, or half a pair is missing.
    public static bool TryDecode(string text, out PNPlaceRequest request) => TryDecode(text, null, out request);
    public static bool TryDecode(string text, string shape, out PNPlaceRequest request)
    {
        request = default; if (text == null || text.Length > 128) return false;
        var fields = text.Split('|'); if (fields.Length != 8 || fields[7] != "0" && fields[7] != "1") return false;
        int cell = PNGridWorldLimits.MaxCells - 1;
        if (!Whole(fields[0], PNContainerLimits.MaxSlots, out var slot) || !slot.HasValue || !Whole(fields[1], cell, out var x) || !Whole(fields[2], cell, out var z) || x.HasValue != z.HasValue
            || !Whole(fields[3], 3, out var direction) || !Whole(fields[4], MaxStyle, out var style) || !Whole(fields[5], MaxTick, out var px) || !Whole(fields[6], MaxTick, out var pz) || px.HasValue != pz.HasValue) return false;
        string name = null; int? variant = null;
        if (shape != null)
        {
            int cut = shape.LastIndexOf('|'); if (cut <= 0 || cut > PNGridDecorLimits.IdChars || !Whole(shape.Substring(cut + 1), PNGroundLimits.MaxVariants - 1, out variant)) return false;
            name = shape.Substring(0, cut); if (name != PNItemPlacing.AutomaticShape && !(EveId.TryParse(name, out var id) && id.IsValid)) return false;
        }
        request = new PNPlaceRequest(slot.Value, x, z, direction ?? 0, style ?? 0, px, pz, fields[7] == "1", name, variant ?? 0);
        return true;
    }
    private static bool Whole(string text, int most, out int? value)
    {
        value = null; if (text.Length == 0) return true;
        if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number) || number > most) return false;
        value = number; return true;
    }
}

// EN: How a thing turns when the player presses R (plan decisions 12-13, PL5), from its look: `rotate: none` never turns; `flip` mirrors (direction 0 <-> 1) when the footprint is square (or a
//     small circle), and does not turn a longer footprint (a mirrored picture on a turned footprint would not match it: declare `four` for that); `four`, and a thing without a look (the marker),
//     turn a quarter at a time. A hanging thing takes its direction from the wall face it is put on, never from R. Styles: the look's picture (or model) count, 1 without a look.
// VI: Vật xoay ra sao khi bấm R, theo `look`: none không xoay, flip lật khi dấu chân vuông, four và vật không có hình xoay từng phần tư; đồ treo lấy hướng từ mặt tường.
public static class PNPlaceTurns
{
    public static bool Square(PNPlaceableSettings s) => s.Small != null ? s.Small.Circle || Math.Abs(s.Small.Width - s.Small.Depth) < 1e-9 : s.Width == s.Depth;
    public static bool Allows(PNPlaceableSettings s, int direction)
    {
        if (direction < 0 || direction > 3) return false;
        if (s.Tier == PNPlaceTier.Hang || s.Look == null || s.Look.Rotate == PNLookRotate.Four) return true;
        if (s.Look.Rotate == PNLookRotate.None) return direction == 0;
        return direction == 0 || direction == 1 && Square(s);
    }
    // The direction after one press of R (the same when the thing does not turn).
    public static int Next(PNPlaceableSettings s, int direction)
    {
        if (s.Tier == PNPlaceTier.Hang) return direction & 3;
        for (int i = 1; i <= 4; i++) { int next = (direction + i) & 3; if (Allows(s, next)) return next; }
        return 0;
    }
    public static int Styles(PNPlaceableSettings s) => s.Look == null ? 1 : Math.Max(1, s.Look.IsModel ? s.Look.Models.Count : s.Look.Styles.Count);
}

// EN: Where a pointer puts a thing (plan decisions 17, 19; PL5), for the hand's preview; the host gets only the result. A thing on cells: PNPlacementOrigin.Corner (the footprint's centre, or its
//     origin, under the pointer). A small thing: its fine position, snapped to `SnapTicks` (12.5 cm) unless the snap is off (Shift). A hanging thing: the wall face nearest the pointer among the
//     cells around it (a face of a solid cell or of a standing thing whose cell in front is open), the footprint laid along that face around the pointer.
// VI: Chuột đặt vật vào đâu: vật theo ô lấy tâm dưới chuột; đồ nhỏ hút bước 12,5 cm (giữ Shift để tắt); đồ treo lấy mặt tường gần chuột nhất.
public enum PNAimKind { None, Thing, Small, Hang }

// PL10 (plan 3.12 part 1): one aimed placement, the same for the hand in the game and for the map tool: where the thing goes, the region it covers, the ONE rule check and the ghost to draw.
public readonly struct PNAimedThing
{
    public readonly PNAimKind Kind;
    public readonly int X, Z, Direction, Style;
    public readonly (int X, int Z)? Fine;
    public readonly PNGridRegion Region;
    public readonly PNPlacementCheck Check;
    public readonly PNPlacedObject Ghost;
    public PNAimedThing(PNAimKind kind, int x, int z, int direction, int style, (int X, int Z)? fine, PNGridRegion region, PNPlacementCheck check, PNPlacedObject ghost)
    { Kind = kind; X = x; Z = z; Direction = direction; Style = style; Fine = fine; Region = region; Check = check; Ghost = ghost; }
}

public static class PNPlaceAim
{
    public const int SnapTicks = 16;

    // Where a pointer at (x, z) metres (world-local) puts `definition` with `direction` and `style`: a hanging thing on the nearest wall face (its direction is the face's), a small thing at its
    // fine position (snapped unless `free`), a thing on cells by PNPlacementOrigin.Corner. Kind None when a hanging thing finds no face. The check is the placements' own (Check / CheckSmall).
    public static PNAimedThing Thing(PNGridWorldData data, PNGridPlacements placements, PNPlaceableDefinition definition, double x, double z, int direction, int style, bool free)
    {
        var settings = definition.Settings;
        if (settings.Tier == PNPlaceTier.Hang)
        {
            if (!Hang(data, placements, settings, x, z, out int hx, out int hz, out int face)) return default;
            return new PNAimedThing(PNAimKind.Hang, hx, hz, face, style, null, PNItemPlacing.Region(data, settings, hx, hz, face), placements.Check(definition, hx, hz, face), PNPlacedObject.Preview(definition, hx, hz, face, style));
        }
        if (settings.Small != null)
        {
            var fine = Fine(x, z, !free);
            int cx = Math.Max(0, Math.Min(data.Width - 1, (int)Math.Floor(x / data.CellSize))), cz = Math.Max(0, Math.Min(data.Depth - 1, (int)Math.Floor(z / data.CellSize)));
            return new PNAimedThing(PNAimKind.Small, cx, cz, direction, style, fine, PNItemPlacing.Region(data, settings, cx, cz, direction, fine), placements.CheckSmall(definition, fine.X, fine.Z, direction),
                PNPlacedObject.PreviewSmall(definition, fine.X, fine.Z, direction, data.GroundFactor, style));
        }
        var corner = PNPlacementOrigin.Corner(settings, direction, data.CellSize, x, z);
        return new PNAimedThing(PNAimKind.Thing, corner.X, corner.Z, direction, style, null, PNItemPlacing.Region(data, settings, corner.X, corner.Z, direction), placements.Check(definition, corner.X, corner.Z, direction),
            PNPlacedObject.Preview(definition, corner.X, corner.Z, direction, style));
    }

    public static (int X, int Z) Fine(double x, double z, bool snap)
    {
        if (!snap) return (PNPlacementFine.Ticks(x), PNPlacementFine.Ticks(z));
        double step = PNPlacementFine.Metres(SnapTicks);
        return ((int)Math.Round(x / step, MidpointRounding.AwayFromZero) * SnapTicks, (int)Math.Round(z / step, MidpointRounding.AwayFromZero) * SnapTicks);
    }

    // The face cell (x, z) and direction for a hanging thing whose footprint lies along the face; false when no face is near.
    public static bool Hang(PNGridWorldData data, PNGridPlacements placements, PNPlaceableSettings settings, double x, double z, out int cx, out int cz, out int direction)
    {
        cx = cz = direction = 0;
        float s = data.CellSize; int mx = (int)Math.Floor(x / s), mz = (int)Math.Floor(z / s);
        double best = double.MaxValue; bool found = false;
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
        {
            int wx = mx + dx, wz = mz + dz;
            if (!data.InBounds(wx, wz) || !data.IsSolid(wx, wz) && placements?.AtTier(wx, wz, PNPlaceTier.Stand) == null) continue;
            for (int face = 0; face < 4; face++)
            {
                int fx = wx + PNPlacementLimits.FaceDx(face), fz = wz + PNPlacementLimits.FaceDz(face);
                if (!data.InBounds(fx, fz) || data.IsSolid(fx, fz)) continue;
                // the face's edge as a segment (in cells), and the pointer's distance to it
                double ax, az, bx, bz;
                if (face == 0 || face == 2) { ax = wx; bx = wx + 1; az = bz = face == 0 ? wz + 1 : wz; } else { az = wz; bz = wz + 1; ax = bx = face == 1 ? wx + 1 : wx; }
                double px = Math.Max(ax, Math.Min(x / s, bx)), pz = Math.Max(az, Math.Min(z / s, bz));
                double distance = (px - x / s) * (px - x / s) + (pz - z / s) * (pz - z / s);
                if (distance < best - 1e-9) { best = distance; found = true; direction = face; cx = wx; cz = wz; }
            }
        }
        if (!found) return false;
        // lay the footprint along the face around the pointer: the corner of a thing whose middle cell is the pointer's projection on the wall row
        double along = direction == 0 || direction == 2 ? x : z;
        double wallX = direction == 0 || direction == 2 ? along : (cx + .5) * s, wallZ = direction == 0 || direction == 2 ? (cz + .5) * s : along;
        var corner = PNPlacementOrigin.Corner(settings, direction, s, wallX, wallZ);
        if (direction == 0 || direction == 2) { cx = corner.X; } else { cz = corner.Z; }
        return true;
    }
}
