using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;

// EN: What one swing of a tool is aimed at (Docs/ToolWorkPlan.md 4.1, TW2). One pure function answers for the skill, the outline and the host: the thing under the pointer, else the ground cell, else
//     nothing. Order at a point: what stands on a top, the standing thing, what hangs on a wall, a small thing on the floor, the floor thing, decor, the ground. A tall thing is also hit where its
//     picture is drawn: the pointer's ray is followed from above down to the ground. Out of reach is no target (the swing goes through the air).
// VI: Một nhát công cụ nhắm vào đâu: vật dưới con trỏ, không có thì ô nền, không có nữa thì không gì cả. Vật cao bấm vào đâu trên hình cũng trúng. Ngoài tầm thì không có đích.
public enum PNToolTargetKind { None, Thing, Ground }

// The value of the decision `tool_target`: "none", "thing:<placed id>" or "ground:<x>,<z>" (navigation cell). The placed id is the host's on every machine.
public readonly struct PNToolTarget : IEquatable<PNToolTarget>
{
    public readonly PNToolTargetKind Kind;
    public readonly int Id, X, Z;
    private PNToolTarget(PNToolTargetKind kind, int id, int x, int z) { Kind = kind; Id = id; X = x; Z = z; }
    public static readonly PNToolTarget None = default;
    public static PNToolTarget Thing(int id) => id > 0 ? new PNToolTarget(PNToolTargetKind.Thing, id, 0, 0) : throw new ArgumentOutOfRangeException(nameof(id));
    public static PNToolTarget Ground(int x, int z) => new PNToolTarget(PNToolTargetKind.Ground, 0, x, z);
    public string Encode() => Kind == PNToolTargetKind.Thing ? "thing:" + Id.ToString(CultureInfo.InvariantCulture)
        : Kind == PNToolTargetKind.Ground ? "ground:" + X.ToString(CultureInfo.InvariantCulture) + "," + Z.ToString(CultureInfo.InvariantCulture) : "none";
    public static bool TryParse(string text, out PNToolTarget target)
    {
        target = default;
        if (text == "none") return true;
        if (text == null || text.Length > 40) return false;
        if (text.StartsWith("thing:", StringComparison.Ordinal)) { if (!Int(text.Substring(6), out int id) || id < 1) return false; target = Thing(id); return true; }
        if (!text.StartsWith("ground:", StringComparison.Ordinal)) return false;
        var parts = text.Substring(7).Split(',');
        if (parts.Length != 2 || !Int(parts[0], out int x) || !Int(parts[1], out int z) || x < 0 || z < 0) return false;
        target = Ground(x, z); return true;
    }
    private static bool Int(string text, out int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    public bool Equals(PNToolTarget other) => Kind == other.Kind && Id == other.Id && X == other.X && Z == other.Z;
    public override bool Equals(object obj) => obj is PNToolTarget other && Equals(other);
    public override int GetHashCode() => ((int)Kind * 397 ^ Id) * 397 ^ X * 8191 ^ Z;
    public override string ToString() => Encode();
}

// Where a pointer is, in the world's own metres: the point of the ground it lies on, and how far its ray moves over the ground per metre of height (toward the camera; 0 and 0 looks straight down).
public readonly struct PNToolPointer
{
    public readonly float X, Z, RiseX, RiseZ;
    public PNToolPointer(float x, float z, float riseX = 0, float riseZ = 0) { X = x; Z = z; RiseX = riseX; RiseZ = riseZ; }
}

public static class PNToolTargeting
{
    // How far beside a small thing still counts as pointing at it; how near the wall, in the cell in front, points at what hangs there.
    public const float SmallSlack = .1f, HangSlack = .25f;
    // The highest picture looked for and the step down the pointer's ray (metres).
    public const float MaxTall = 5f, RayStep = .125f;
    // A picture may be wider than its footprint by this many cells on each side.
    private const int WideCells = 4;

    // `only`: what a held press that began on that kind may hit (Docs/ToolWorkPlan.md decision 6); None = anything. A target of the other kind is then no target, not the thing behind it.
    public static PNToolTarget Resolve(PNGridWorldData data, PNGridPlacements placements, PNToolPointer pointer, float bodyX, float bodyZ, float reach, PNToolTargetKind only = PNToolTargetKind.None)
    {
        if (data == null || placements == null) return PNToolTarget.None;
        var thing = ThingAt(data, placements, pointer);
        PNToolTarget target;
        if (thing != null) target = PNToolTarget.Thing(thing.Id);
        else
        {
            int x = Cell(pointer.X, data), z = Cell(pointer.Z, data);
            if (!data.InBounds(x, z) || data.LayerCount(x / data.GroundFactor, z / data.GroundFactor) == 0) return PNToolTarget.None;
            target = PNToolTarget.Ground(x, z);
        }
        if (only != PNToolTargetKind.None && target.Kind != only) return PNToolTarget.None;
        return InReach(data, placements, target, bodyX, bodyZ, reach) ? target : PNToolTarget.None;
    }

    // EN: What a tool is pointed at where nothing points (a pad, a phone; TW6): of the things in reach in front of the body, the nearest one THIS tool works. What stands on or hangs at a thing comes before
    //     it, what lies flat (a rug, a player's decor) only when nothing stands there. With none, the spot right in front: a thing there the tool does nothing to (so its reason is shown), else the ground.
    //     A thing only hands take is passed over: it must not keep the ground around it from being dug. `only` as in Resolve.
    // VI: Đích khi không có con trỏ (tay cầm, điện thoại): vật gần nhất trước mặt, trong tầm, mà công cụ này làm được; không có thì ô nền ngay trước mặt.
    public const float AheadMin = 1.2f, AheadCells = 2.5f, AheadSide = .4f;
    public static PNToolTarget Ahead(PNGridWorldData data, PNGridPlacements placements, float bodyX, float bodyZ, float towardX, float towardZ, float reach, PNWorkPacket packet, PNToolTargetKind only = PNToolTargetKind.None)
    {
        if (data == null || placements == null) return PNToolTarget.None;
        float length = (float)Math.Sqrt(towardX * towardX + towardZ * towardZ); if (!(length > 1e-4f)) { towardX = length = 1; towardZ = 0; }
        towardX /= length; towardZ /= length;
        if (only != PNToolTargetKind.Ground)
        {
            var near = new Nearest { Data = data, Placements = placements, X = bodyX, Z = bodyZ, TowardX = towardX, TowardZ = towardZ, Reach = reach, Packet = packet }.Find();
            if (near != null) return PNToolTarget.Thing(near.Id);
        }
        float far = Math.Min(reach, Math.Max(AheadMin, data.CellSize * AheadCells)), x = bodyX + towardX * far, z = bodyZ + towardZ * far;
        var at = OnGround(data, placements, x, z); var settings = at?.Definition.Settings; PNToolTarget target;
        if (at != null && (settings.Work != null || settings.Pickup == null)) target = PNToolTarget.Thing(at.Id);
        else
        {
            int cx = Cell(x, data), cz = Cell(z, data);
            if (!data.InBounds(cx, cz) || data.LayerCount(cx / data.GroundFactor, cz / data.GroundFactor) == 0) return PNToolTarget.None;
            target = PNToolTarget.Ground(cx, cz);
        }
        return only != PNToolTargetKind.None && target.Kind != only || !InReach(data, placements, target, bodyX, bodyZ, reach) ? PNToolTarget.None : target;
    }
    // One look over the cells in front: 45 degrees to each side, and at least AheadSide metres beside the line.
    private struct Nearest
    {
        public PNGridWorldData Data; public PNGridPlacements Placements; public float X, Z, TowardX, TowardZ, Reach; public PNWorkPacket Packet;
        private PNPlacedObject best; private bool flat; private float distance; private int rank;
        public PNPlacedObject Find()
        {
            float s = Data.CellSize;
            int x0 = Math.Max(0, Cell(X - Reach, Data)), x1 = Math.Min(Data.Width - 1, Cell(X + Reach, Data)), z0 = Math.Max(0, Cell(Z - Reach, Data)), z1 = Math.Min(Data.Depth - 1, Cell(Z + Reach, Data));
            for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
            {
                float ox = (x + .5f) * s - X, oz = (z + .5f) * s - Z, ahead = ox * TowardX + oz * TowardZ;
                if (ahead < 0 || Math.Abs(ox * TowardZ - oz * TowardX) > Math.Max(AheadSide, ahead)) continue;
                var stand = Placements.AtTier(x, z, PNPlaceTier.Stand);
                Take(Placements.AtTier(x, z, PNPlaceTier.Top), stand, false, 0);
                // Only the faces turned to the body.
                for (int face = 0; face < 4; face++) if (PNPlacementLimits.FaceDx(face) * ox + PNPlacementLimits.FaceDz(face) * oz < 0) Take(Placements.HangAt(x, z, face), stand, false, 1);
                Take(stand, null, false, 3); Take(Placements.AtTier(x, z, PNPlaceTier.Floor), null, true, 2);
                if (!Placements.HasLoose(x, z)) continue;
                foreach (var o in Placements.SmallsAt(x, z)) if (o.Definition.Settings.Tier == PNPlaceTier.Top) Take(o, stand, false, 0); else Take(o, null, false, 2);
                foreach (var o in Placements.DecorsAt(x, z)) Take(o, null, true, 1);
            }
            return best;
        }
        // `on`: what it stands on or hangs at; it then counts as just as near, so it goes first.
        private void Take(PNPlacedObject thing, PNPlacedObject on, bool lies, int order)
        {
            if (thing == null || ReferenceEquals(thing, best) || best != null && lies && !flat || Unfit(thing.Definition.Settings, Packet) != null) return;
            float far = Placements.EdgeDistance(thing, X, Z); if (on != null) far = Math.Min(far, Placements.EdgeDistance(on, X, Z));
            bool better = best == null || flat && !lies || flat == lies && (far < distance - .001f || far < distance + .001f && (order < rank || order == rank && thing.Id < best.Id));
            if (!better || !InReach(Data, Placements, PNToolTarget.Thing(thing.Id), X, Z, Reach)) return;
            best = thing; flat = lies; distance = far; rank = order;
        }
    }

    // Whether the target is there and near enough (the same measure as placing: PNItemPlacing.InReach). The host asks again for the target the player named.
    public static bool InReach(PNGridWorldData data, PNGridPlacements placements, PNToolTarget target, float bodyX, float bodyZ, float reach)
    {
        if (target.Kind == PNToolTargetKind.Thing) { var placed = placements.Get(target.Id); return placed != null && PNItemPlacing.InReach(data.CellSize, bodyX, bodyZ, placed.Region, reach); }
        return target.Kind == PNToolTargetKind.Ground && data.InBounds(target.X, target.Z) && PNItemPlacing.InReach(data.CellSize, bodyX, bodyZ, PNItemPlacing.GroundCell(data, target.X, target.Z), reach);
    }

    // Why this tool does nothing to the thing, or null when it works it: no tool can, another kind is needed, or this one is too weak.
    public static string Unfit(PNWorkDemand work, PNWorkPacket packet)
    {
        if (work == null) return PNRefusalCodes.NoToolWork;
        if (work.Accepts(packet)) return null;
        return packet.Entries.Any(e => work.Types.Contains(e.Type)) ? PNRefusalCodes.ToolWeak : PNRefusalCodes.NeedsTool;
    }

    // The same for a placed thing: what no tool takes apart but a bare hand takes says so (TW5).
    public static string Unfit(PNPlaceableSettings thing, PNWorkPacket packet) => thing.Work == null && thing.Pickup != null ? PNRefusalCodes.TakenByHand : Unfit(thing.Work, packet);

    public static PNPlacedObject ThingAt(PNGridWorldData data, PNGridPlacements placements, PNToolPointer pointer)
    {
        var at = OnGround(data, placements, pointer.X, pointer.Z); if (at != null) return at;
        if (pointer.RiseX == 0 && pointer.RiseZ == 0) return null;
        for (float y = MaxTall; y > 0; y -= RayStep)
        {
            var found = InAir(data, placements, pointer.X + pointer.RiseX * y, pointer.Z + pointer.RiseZ * y, y);
            if (found != null) return found;
        }
        return null;
    }

    private static PNPlacedObject OnGround(PNGridWorldData data, PNGridPlacements placements, float x, float z)
    {
        int cx = Cell(x, data), cz = Cell(z, data); if (!data.InBounds(cx, cz)) return null;
        return placements.AtTier(cx, cz, PNPlaceTier.Top) ?? Small(data, placements, x, z, PNPlaceTier.Top) ?? placements.AtTier(cx, cz, PNPlaceTier.Stand)
            ?? Hanging(data, placements, x, z, null) ?? Small(data, placements, x, z, PNPlaceTier.Floor) ?? placements.AtTier(cx, cz, PNPlaceTier.Floor)
            ?? Small(data, placements, x, z, PNPlaceTier.Floor, true) ?? placements.At(cx, cz);
    }

    // The small thing nearest the point among those it lies on or just beside.
    private static PNPlacedObject Small(PNGridWorldData data, PNGridPlacements placements, float x, float z, PNPlaceTier tier, bool decor = false)
    {
        int cx = Cell(x, data), cz = Cell(z, data); PNPlacedObject best = null; float nearest = float.MaxValue;
        for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
            foreach (var o in decor ? placements.DecorsAt(cx + dx, cz + dz) : placements.SmallsAt(cx + dx, cz + dz))
            {
                if (o.Definition.Settings.Tier != tier) continue;
                var area = o.Area(data.CellSize); float ox = Math.Abs(x - area.X), oz = Math.Abs(z - area.Z);
                if (ox > area.SizeX * .5f + SmallSlack || oz > area.SizeZ * .5f + SmallSlack) continue;
                float far = ox * ox + oz * oz; if (far < nearest) { nearest = far; best = o; }
            }
        return best;
    }

    // What hangs on a wall: the wall's own cell, or the cell in front close to the face. `height`: only a thing whose picture is there at that height (null: any).
    private static PNPlacedObject Hanging(PNGridWorldData data, PNGridPlacements placements, float x, float z, float? height)
    {
        int cx = Cell(x, data), cz = Cell(z, data); float s = data.CellSize;
        for (int face = 0; face < 4; face++)
        {
            int fx = PNPlacementLimits.FaceDx(face), fz = PNPlacementLimits.FaceDz(face);
            if (height == null && placements.HangAt(cx, cz, face) is PNPlacedObject own) return own;
            float off = fx > 0 ? x - cx * s : fx < 0 ? (cx + 1) * s - x : fz > 0 ? z - cz * s : (cz + 1) * s - z;
            if (off <= HangSlack && placements.HangAt(cx - fx, cz - fz, face) is PNPlacedObject hung && (height == null || Shows(hung, height.Value))) return hung;
        }
        return null;
    }
    private static bool Shows(PNPlacedObject placed, float height)
    {
        var look = placed.Definition.Settings.Look; float low = look == null ? 0 : (float)look.Lift;
        return height >= low && height <= low + (look == null ? 1f : (float)look.Height);
    }

    // The thing whose picture stands at this point of the air: wide as its picture, deep as its footprint.
    private static PNPlacedObject InAir(PNGridWorldData data, PNGridPlacements placements, float x, float z, float y)
    {
        int cx = Cell(x, data), cz = Cell(z, data); if (cz < 0 || cz >= data.Depth) return null;
        var hung = Hanging(data, placements, x, z, y); if (hung != null) return hung;
        for (int step = 0; step <= WideCells; step++) for (int side = step == 0 ? 1 : -1; side <= 1; side += 2)
        {
            var placed = placements.At(cx + step * side, cz); if (placed == null || y > TallOf(placed)) continue;
            var area = placed.Area(data.CellSize); var look = placed.Definition.Settings.Look;
            float half = Math.Max(area.SizeX, look == null || look.Flat ? 0 : (float)look.Width) * .5f;
            if (Math.Abs(x - area.X) <= half) return placed;
        }
        return null;
    }
    // How high a thing stands: its picture, else the wall block of its cells, else the one metre marker.
    public static float TallOf(PNPlacedObject placed)
    {
        var settings = placed.Definition.Settings; var look = settings.Look;
        return look != null ? look.Flat ? 0 : (float)(look.Lift + look.Height) : settings.BlocksPath ? PNGridWorldLimits.WallHeight : 1f;
    }
    private static int Cell(float metres, PNGridWorldData data) => (int)Math.Floor(metres / data.CellSize);
}

// EN: A work guard: a registered rule (`hub.WorkGuards()`, name "work_guards") that may keep a tool off a placed thing although the tool is right, like a chest that still holds something or, in a mod, a
//     lock. Asked on the host for every hit of a tool, before any work comes off. Monsters and bombs do not ask. `Falling`: the thing asked about is not the one hit but one that would lose its support.
//     A guard that throws or answers something that is no id counts as allowing, and is reported once.
// VI: Chốt giữ: luật đăng ký có thể giữ công cụ khỏi một vật dù đúng công cụ (rương còn đồ, khóa của mod). Chỉ máy chủ hỏi; chốt hỏng thì coi như cho phép, báo một lần.
public readonly struct PNWorkGuardQuery
{
    public readonly EveWorldContext World;
    public readonly PNGridPlacements Placements;
    public readonly PNPlacedObject Thing;
    public readonly bool Falling;
    public PNWorkGuardQuery(EveWorldContext world, PNGridPlacements placements, PNPlacedObject thing, bool falling) { World = world; Placements = placements; Thing = thing; Falling = falling; }
}
public interface IPNWorkGuard { string Check(in PNWorkGuardQuery query); }

public sealed class PNWorkGuardDefinition : EveIIdentified
{
    private readonly IPNWorkGuard guard;
    private bool warned;
    public EveId Id { get; }
    public string Implementation => guard.GetType().FullName;
    public string Description { get; }
    [JsonIgnore] public IPNWorkGuard Guard => guard;
    public PNWorkGuardDefinition(EveId id, IPNWorkGuard guard, string description = "")
    {
        if (!id.IsValid) throw new ArgumentException("A work guard needs a valid id.", nameof(id));
        Id = id; this.guard = guard ?? throw new ArgumentNullException(nameof(guard)); Description = description ?? "";
    }
    internal string Ask(in PNWorkGuardQuery query)
    {
        try
        {
            var answer = guard.Check(query);
            if (answer == null || PNRefusalCodes.IsCode(answer)) return answer;
            Fault("answered '" + answer + "', which is not a reason id");
        }
        catch (Exception error) when (!(error is OutOfMemoryException)) { Fault("threw " + error.GetType().Name + ": " + error.Message); }
        return null;
    }
    private void Fault(string what)
    {
        if (warned) return;
        warned = true; PNGroundModWarnings.Warn("Work guard " + Id + " (" + Implementation + ") " + what + ". It is taken as allowing.");
    }
}

public static class PNWorkGuards
{
    public static readonly EveId Contents = EveId.Parse("project_n:guard_contents");

    // The first reason a guard gives against taking the thing apart, for it or for what would fall with it; null when all allow.
    public static string Check(EveRegistryHub hub, EveWorldContext world, PNGridPlacements placements, PNPlacedObject thing)
    {
        var guards = hub.WorkGuards().Snapshot().Values.OrderBy(x => x.Id).ToList(); if (guards.Count == 0) return null;
        foreach (var guard in guards) { var why = guard.Ask(new PNWorkGuardQuery(world, placements, thing, false)); if (why != null) return why; }
        return Falling(guards, world, placements, placements.WouldFall(thing.Id));
    }
    // TW4: the same for taking the top layer of a ground cell away: only what would fall with it is asked about.
    public static string CheckDig(EveRegistryHub hub, EveWorldContext world, PNGridPlacements placements, int gx, int gz)
    {
        var guards = hub.WorkGuards().Snapshot().Values.OrderBy(x => x.Id).ToList();
        return guards.Count == 0 ? null : Falling(guards, world, placements, placements.WouldFallIfDug(gx, gz));
    }
    private static string Falling(List<PNWorkGuardDefinition> guards, EveWorldContext world, PNGridPlacements placements, List<PNPlacedObject> falling)
    {
        foreach (var o in falling) foreach (var guard in guards) { var why = guard.Ask(new PNWorkGuardQuery(world, placements, o, true)); if (why != null) return why; }
        return null;
    }
}
