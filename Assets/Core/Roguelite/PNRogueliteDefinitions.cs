using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The three definitions of the roguelite frame (Docs/RogueliteFramePlan.md section 5, restructured by Docs/FloorRestructurePlan.md): a run (floors in order, rules), a floor (ONE stage:
//     the rooms it may be played in by weight, how many gates offer them, the enemy Buffs of the stage) and a
//     room (kind, map world, how it starts, waves, how it clears, reward, what leads out, the things in it). All are immutable content read from `extensions.project_n`
//     (rogueliteRuns / rogueliteFloors / rogueliteRooms). Unknown fields are refused, every number is finite and inside the hard limits (refused, never clamped).
//     A room is made from JSON alone; a map (a world with its scene and navigation) is code and Unity work.
// VI: Ba định nghĩa của khung roguelite: run, tầng, phòng. Bất biến, đọc từ JSON; trường lạ bị từ chối, số phải hữu hạn trong giới hạn cứng.
public static class PNRogueliteLimits
{
    public const int RunFloors = 64, FloorChoices = 3, FloorRooms = 16, RoomWaves = 16, WaveSpawns = 16, SpawnCount = 16, WaveEnemies = 32, RoomThings = 16, RoomNpcs = 8, FloorEnemyBuffs = 8, MaxShards = 100000, MaxDefinitionsPerDocument = 1024, MaxText = 128;
    public const double MaxCountdown = 10, MaxAutoDelay = 60, MaxWaveDelay = 30, MaxWeight = 1000, DefaultCountdown = 3;
    public static readonly EveId DefaultEntity = EveId.Parse("project_n:enemy");
}

public enum PNRoomKind { Combat, Boss, Rest, Shop, Event }
public enum PNRoomStartMode { Interact, Auto, None }
public enum PNRoomClear { AllWaves, None }
public enum PNRunVictory { LastRoomCleared }

internal static class PNRogueliteParse
{
    public static T Enum<T>(JObject obj, string field, params (string text, T value)[] map)
    {
        string text = PNBuffContentBatch.String(obj, field);
        foreach (var pair in map) if (pair.text == text) return pair.value;
        throw new FormatException(field + " must be one of " + string.Join(", ", map.Select(x => x.text)) + ".");
    }
    public static int IntegerIn(JObject obj, string field, int min, int max)
    {
        int value = PNBuffContentBatch.Integer(obj, field);
        if (value < min || value > max) throw new FormatException(field + " must be an integer in [" + min + ", " + max + "].");
        return value;
    }
    public static double NumberIn(JObject obj, string field, double min, double max, bool minExclusive = false)
    {
        double value = PNBuffContentBatch.Number(obj, field);
        if (value > max || (minExclusive ? value <= min : value < min)) throw new FormatException(field + " must be a number " + (minExclusive ? "above " : "from ") + min + " up to " + max + ".");
        return value;
    }
    public static JArray ArrayIn(JObject obj, string field, int min, int max)
    {
        var array = obj[field] as JArray ?? throw new FormatException(field + " must be an array.");
        if (array.Count < min || array.Count > max) throw new FormatException(field + " must hold " + min + "-" + max + " entries.");
        return array;
    }
    public static EveId Id(JToken token, string what)
    {
        if (token == null || token.Type != JTokenType.String || !EveId.TryParse(token.Value<string>(), out var id) || id.ToString().Length > PNRogueliteLimits.MaxText) throw new FormatException(what + " must be a namespaced id.");
        return id;
    }
    public static IReadOnlyList<string> Keys(JObject obj, string field, int min, int max, string what)
    {
        var array = ArrayIn(obj, field, min, max);
        var keys = new List<string>();
        foreach (var item in array)
        {
            if (item.Type != JTokenType.String) throw new FormatException(what + " keys must be strings.");
            keys.Add(PNSyncKey.Require(item.Value<string>(), what + " key"));
        }
        if (keys.Distinct().Count() != keys.Count) throw new FormatException(what + " keys must be unique.");
        return keys.AsReadOnly();
    }
}

// EN: How a room begins. interact: the room's start piece (PNRoomPieces.cs; `piece`, `at`, `params`, by default the switch at the point `start`) says when, then `countdown` seconds pass. auto: `delay` seconds after
//     entering, then `countdown`. none: the room acts at once (only for rooms without combat).
public sealed class PNRoomStart
{
    public PNRoomStartMode Mode { get; }
    // Mode interact: the piece that starts the room; null in the other modes.
    public PNRoomPieceUse Piece { get; }
    public double Countdown { get; }
    public double Delay { get; }
    public PNRoomStart(PNRoomStartMode mode, PNRoomPieceUse piece, double countdown, double delay)
    {
        if (!System.Enum.IsDefined(typeof(PNRoomStartMode), mode)) throw new FormatException("room start mode is unknown.");
        if (double.IsNaN(countdown) || double.IsInfinity(countdown) || countdown < 0 || countdown > PNRogueliteLimits.MaxCountdown) throw new FormatException("room start countdown must be in [0, " + PNRogueliteLimits.MaxCountdown + "].");
        if (double.IsNaN(delay) || double.IsInfinity(delay) || delay < 0 || delay > PNRogueliteLimits.MaxAutoDelay) throw new FormatException("room start delay must be in [0, " + PNRogueliteLimits.MaxAutoDelay + "].");
        if (mode == PNRoomStartMode.Interact != (piece != null)) throw new FormatException("a room that starts by interact, and only that one, has a start piece.");
        if (mode != PNRoomStartMode.Auto && delay != 0) throw new FormatException("room start delay is only for mode auto.");
        if (mode == PNRoomStartMode.None && countdown != 0) throw new FormatException("a room that starts at once has no countdown.");
        Mode = mode; Piece = piece; Countdown = countdown; Delay = delay;
    }
    public static PNRoomStart Parse(JToken token)
    {
        var obj = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(obj, "mode", "piece", "at", "params", "countdown", "delay");
        var mode = PNRogueliteParse.Enum(obj, "mode", ("interact", PNRoomStartMode.Interact), ("auto", PNRoomStartMode.Auto), ("none", PNRoomStartMode.None));
        double countdown = obj["countdown"] != null ? PNRogueliteParse.NumberIn(obj, "countdown", 0, PNRogueliteLimits.MaxCountdown) : mode == PNRoomStartMode.None ? 0 : PNRogueliteLimits.DefaultCountdown;
        double delay = obj["delay"] != null ? PNRogueliteParse.NumberIn(obj, "delay", 0, PNRogueliteLimits.MaxAutoDelay) : 0;
        if (mode != PNRoomStartMode.Interact && (obj["piece"] ?? obj["at"] ?? obj["params"]) != null) throw new FormatException("room start piece, at and params are only for mode interact.");
        return new PNRoomStart(mode, mode == PNRoomStartMode.Interact ? PNRoomPieceUse.Read(obj, PNRoomPieceIds.Switch, PNRoomPieceIds.StartPoint) : null, countdown, delay);
    }
}

public sealed class PNRoomSpawn
{
    public EveId Character { get; }
    public EveId Entity { get; }
    public int Count { get; }
    public string Group { get; }
    // The room's own numbers over the character's body.entrance (Docs/EnemyEntranceExitPlan.md 3.3): arriving, dormant, waking, greyLevel; null = the character's. It cannot change which entrance plays.
    public JObject Entrance { get; }
    public PNRoomSpawn(EveId character, EveId entity, int count, string group, JObject entrance = null)
    {
        if (!character.IsValid || !entity.IsValid) throw new FormatException("a spawn needs a character and an entity role.");
        if (count < 1 || count > PNRogueliteLimits.SpawnCount) throw new FormatException("a spawn count is 1-" + PNRogueliteLimits.SpawnCount + ".");
        if (entrance != null && entrance.Count > 0) new PNEntranceTiming(0, 0, 0, 0).With(entrance);   // only known fields, each within its limits
        Character = character; Entity = entity; Count = count; Group = PNSyncKey.Require(group, "spawn group"); Entrance = entrance != null && entrance.Count > 0 ? entrance : null;
    }
    public static PNRoomSpawn Parse(JToken token)
    {
        var obj = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(obj, "character", "entity", "count", "group", "entrance");
        foreach (var required in new[] { "character", "count", "group" }) if (obj[required] == null) throw new FormatException("spawn " + required + " is required.");
        JObject entrance = null;
        if (obj["entrance"] != null) entrance = (JObject)PNBuffContentBatch.Object(obj["entrance"]).DeepClone();
        return new PNRoomSpawn(PNRogueliteParse.Id(obj["character"], "spawn character"), obj["entity"] != null ? PNRogueliteParse.Id(obj["entity"], "spawn entity") : PNRogueliteLimits.DefaultEntity,
            PNRogueliteParse.IntegerIn(obj, "count", 1, PNRogueliteLimits.SpawnCount), PNBuffContentBatch.String(obj, "group"), entrance);
    }
}

public sealed class PNRoomWave
{
    public double Delay { get; }
    // Seconds between two enemies of the wave coming in (so their entrances do not all start at once).
    public double Stagger { get; }
    public const double DefaultStagger = .15, MaxStagger = 2;
    public IReadOnlyList<PNRoomSpawn> Spawns { get; }
    public int Total { get; }
    public PNRoomWave(double delay, IEnumerable<PNRoomSpawn> spawns, double stagger = DefaultStagger)
    {
        if (double.IsNaN(delay) || double.IsInfinity(delay) || delay < 0 || delay > PNRogueliteLimits.MaxWaveDelay) throw new FormatException("wave delay must be in [0, " + PNRogueliteLimits.MaxWaveDelay + "].");
        if (double.IsNaN(stagger) || stagger < 0 || stagger > MaxStagger) throw new FormatException("wave stagger must be in [0, " + MaxStagger + "].");
        Stagger = stagger;
        var list = (spawns ?? throw new ArgumentNullException(nameof(spawns))).ToList();
        if (list.Count < 1 || list.Count > PNRogueliteLimits.WaveSpawns) throw new FormatException("a wave holds 1-" + PNRogueliteLimits.WaveSpawns + " spawns.");
        int total = 0; foreach (var spawn in list) total += spawn.Count;
        if (total > PNRogueliteLimits.WaveEnemies) throw new FormatException("a wave spawns at most " + PNRogueliteLimits.WaveEnemies + " enemies.");
        Delay = delay; Spawns = list.AsReadOnly(); Total = total;
    }
    public static PNRoomWave Parse(JToken token)
    {
        var obj = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(obj, "delay", "spawns", "stagger");
        return new PNRoomWave(obj["delay"] != null ? PNRogueliteParse.NumberIn(obj, "delay", 0, PNRogueliteLimits.MaxWaveDelay) : 0,
            PNRogueliteParse.ArrayIn(obj, "spawns", 1, PNRogueliteLimits.WaveSpawns).Select(PNRoomSpawn.Parse),
            obj["stagger"] != null ? PNRogueliteParse.NumberIn(obj, "stagger", 0, MaxStagger) : DefaultStagger);
    }
}

public sealed class PNRoomReward
{
    public int Shards { get; }
    // True when clearing the room also offers a choice of Roguelite Buff items (only in a run that has the `rogue` block; Docs/RogueBuffPlan.md).
    public bool Rogue { get; }
    public PNRoomReward(int shards, bool rogue = false)
    { if (shards < 0 || shards > PNRogueliteLimits.MaxShards) throw new FormatException("reward shards must be an integer in [0, " + PNRogueliteLimits.MaxShards + "]."); Shards = shards; Rogue = rogue; }
    public static PNRoomReward Parse(JToken token)
    {
        if (token == null) return new PNRoomReward(0);
        var obj = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(obj, "shards", "rogue");
        if (obj["rogue"] != null && obj["rogue"].Type != JTokenType.Boolean) throw new FormatException("reward rogue must be true or false.");
        return new PNRoomReward(obj["shards"] != null ? PNRogueliteParse.IntegerIn(obj, "shards", 0, PNRogueliteLimits.MaxShards) : 0, obj["rogue"] != null && obj.Value<bool>("rogue"));
    }
}

// Where a room's enemies may come in (Docs/EnemyEntranceExitPlan.md 3.6): at least minPlayerDistance metres from the nearest living player and spacing metres from each other.
// Both relax when a group is too small to hold them; they never make a spawn fail.
public sealed class PNRoomPlacement
{
    public const double DefaultMinPlayerDistance = 4, DefaultSpacing = 1.5, MaxDistance = 50;
    public static readonly PNRoomPlacement Default = new PNRoomPlacement(DefaultMinPlayerDistance, DefaultSpacing);
    public double MinPlayerDistance { get; }
    public double Spacing { get; }
    public PNRoomPlacement(double minPlayerDistance, double spacing)
    {
        if (double.IsNaN(minPlayerDistance) || minPlayerDistance < 0 || minPlayerDistance > MaxDistance || double.IsNaN(spacing) || spacing < 0 || spacing > MaxDistance)
            throw new FormatException("placement distances must be in [0, " + MaxDistance + "].");
        MinPlayerDistance = minPlayerDistance; Spacing = spacing;
    }
    public static PNRoomPlacement Parse(JToken token)
    {
        if (token == null) return Default;
        var obj = PNBuffContentBatch.Object(token);
        PNBuffContentBatch.Fields(obj, "minPlayerDistance", "spacing");
        return new PNRoomPlacement(obj["minPlayerDistance"] != null ? PNRogueliteParse.NumberIn(obj, "minPlayerDistance", 0, MaxDistance) : DefaultMinPlayerDistance,
            obj["spacing"] != null ? PNRogueliteParse.NumberIn(obj, "spacing", 0, MaxDistance) : DefaultSpacing);
    }
}

// EN: Somebody who stands in the room from the moment it is entered: `character` (registered), `at` a named point of the map; optional `entity` its role (default project_n:npc) and `height`, metres above the floor (0 to 4).
//     An entity like any other (the host builds it, clients receive it). It does not count for the clear.
// VI: Nhân vật đứng sẵn trong phòng (người bán hàng): là entity thật, không tính vào số quái phải diệt.
public sealed class PNRoomNpc
{
    public const double MaxHeight = 4;
    public static readonly EveId DefaultEntity = EveId.Parse("project_n:npc");
    public EveId Character { get; }
    public EveId Entity { get; }
    public string At { get; }
    public double Height { get; }
    public PNRoomNpc(EveId character, EveId entity, string at, double height = 0)
    {
        if (!character.IsValid || !entity.IsValid) throw new FormatException("a room npc needs a character and an entity role.");
        if (double.IsNaN(height) || height < 0 || height > MaxHeight) throw new FormatException("a room npc's height is 0 to " + MaxHeight + " m.");
        Character = character; Entity = entity; At = PNSyncKey.Require(at, "room point"); Height = height;
    }
    public static PNRoomNpc Parse(JToken token)
    {
        var obj = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(obj, "character", "entity", "at", "height");
        foreach (var required in new[] { "character", "at" }) if (obj[required] == null) throw new FormatException("a room npc needs " + required + ".");
        return new PNRoomNpc(PNRogueliteParse.Id(obj["character"], "npc character"), obj["entity"] != null ? PNRogueliteParse.Id(obj["entity"], "npc entity") : DefaultEntity,
            PNBuffContentBatch.String(obj, "at"), obj["height"] != null ? PNBuffContentBatch.Number(obj, "height") : 0);
    }
}

public sealed class PNRoomDefinition : EveIIdentified
{
    public EveId Id { get; }
    public PNRoomKind Kind { get; }
    public EveId World { get; }
    public PNRoomStart Start { get; }
    public IReadOnlyList<PNRoomWave> Waves { get; }
    public PNRoomClear Clear { get; }
    public PNRoomReward Reward { get; }
    // What leads out once the room is cleared (by default the plain gates at the point `gates`). How many ways there are is the run's matter, not the room's.
    public PNRoomPieceUse Gate { get; }
    public IReadOnlyList<PNRoomThing> Things { get; }
    // Who stands in the room from the start (a shopkeeper): entities, never counted as enemies.
    public IReadOnlyList<PNRoomNpc> Npcs { get; }
    public PNRoomPlacement Placement { get; }
    public bool HasCombat => Kind == PNRoomKind.Combat || Kind == PNRoomKind.Boss;

    public PNRoomDefinition(EveId id, PNRoomKind kind, EveId world, PNRoomStart start, IEnumerable<PNRoomWave> waves, PNRoomClear clear, PNRoomReward reward, PNRoomPieceUse gate = null, IEnumerable<PNRoomThing> things = null, PNRoomPlacement placement = null, IEnumerable<PNRoomNpc> npcs = null)
    {
        Placement = placement ?? PNRoomPlacement.Default;
        if (!id.IsValid || id.ToString().Length > PNRogueliteLimits.MaxText) throw new FormatException("a room needs a valid id.");
        if (!System.Enum.IsDefined(typeof(PNRoomKind), kind) || !System.Enum.IsDefined(typeof(PNRoomClear), clear)) throw new FormatException("room kind or clear is unknown.");
        if (!world.IsValid) throw new FormatException("a room needs a world.");
        Id = id; Kind = kind; World = world; Start = start ?? throw new ArgumentNullException(nameof(start)); Clear = clear; Reward = reward ?? throw new ArgumentNullException(nameof(reward));
        Waves = (waves ?? throw new ArgumentNullException(nameof(waves))).ToList().AsReadOnly();
        Gate = gate ?? new PNRoomPieceUse(PNRoomPieceIds.SimpleGate, PNRoomPieceIds.GatePoint);
        Things = (things ?? Enumerable.Empty<PNRoomThing>()).ToList().AsReadOnly();
        if (Waves.Count > PNRogueliteLimits.RoomWaves) throw new FormatException("a room holds at most " + PNRogueliteLimits.RoomWaves + " waves.");
        Npcs = (npcs ?? Enumerable.Empty<PNRoomNpc>()).ToList().AsReadOnly();
        if (Npcs.Count > PNRogueliteLimits.RoomNpcs) throw new FormatException("a room holds at most " + PNRogueliteLimits.RoomNpcs + " npcs.");
        if (Things.Count > PNRogueliteLimits.RoomThings) throw new FormatException("a room holds at most " + PNRogueliteLimits.RoomThings + " things.");
        if (HasCombat)
        {
            if (Start.Mode == PNRoomStartMode.None) throw new FormatException("a combat or boss room starts by interact or auto.");
            if (Waves.Count < 1) throw new FormatException("a combat or boss room has at least one wave.");
            if (Clear != PNRoomClear.AllWaves) throw new FormatException("a combat or boss room clears when all waves are done.");
        }
        else
        {
            if (Start.Mode != PNRoomStartMode.None) throw new FormatException("a room without combat starts at once (mode none).");
            if (Waves.Count != 0) throw new FormatException("a room without combat has no waves.");
            if (Clear != PNRoomClear.None) throw new FormatException("a room without combat has clear none.");
        }
    }

    // Every named point of the map the pieces and the things of this room are put at.
    public IEnumerable<string> PointsUsed()
    {
        if (Start.Piece != null) yield return Start.Piece.At;
        yield return Gate.At;
        foreach (var thing in Things) yield return thing.At;
        foreach (var npc in Npcs) yield return npc.At;
    }

    public static PNRoomDefinition Parse(JObject obj, EveId id)
    {
        PNBuffContentBatch.Fields(obj, "id", "kind", "world", "start", "waves", "clear", "reward", "gate", "things", "npcs", "placement");
        foreach (var required in new[] { "kind", "world", "start", "clear" }) if (obj[required] == null) throw new FormatException("room " + required + " is required.");
        var kind = PNRogueliteParse.Enum(obj, "kind", ("combat", PNRoomKind.Combat), ("boss", PNRoomKind.Boss), ("rest", PNRoomKind.Rest), ("shop", PNRoomKind.Shop), ("event", PNRoomKind.Event));
        var clear = PNRogueliteParse.Enum(obj, "clear", ("all_waves", PNRoomClear.AllWaves), ("none", PNRoomClear.None));
        var waves = obj["waves"] == null ? Enumerable.Empty<PNRoomWave>() : PNRogueliteParse.ArrayIn(obj, "waves", 0, PNRogueliteLimits.RoomWaves).Select(PNRoomWave.Parse);
        var things = obj["things"] == null ? Enumerable.Empty<PNRoomThing>() : PNRogueliteParse.ArrayIn(obj, "things", 0, PNRogueliteLimits.RoomThings).Select(PNRoomThing.Parse);
        var npcs = obj["npcs"] == null ? Enumerable.Empty<PNRoomNpc>() : PNRogueliteParse.ArrayIn(obj, "npcs", 0, PNRogueliteLimits.RoomNpcs).Select(PNRoomNpc.Parse);
        PNRoomPieceUse gate = null;
        if (obj["gate"] != null) { var g = PNBuffContentBatch.Object(obj["gate"]); PNBuffContentBatch.Fields(g, "piece", "at", "params"); gate = PNRoomPieceUse.Read(g, PNRoomPieceIds.SimpleGate, PNRoomPieceIds.GatePoint); }
        return new PNRoomDefinition(id, kind, PNRogueliteParse.Id(obj["world"], "room world"), PNRoomStart.Parse(obj["start"]), waves.ToList(), clear, PNRoomReward.Parse(obj["reward"]),
            gate, things.ToList(), PNRoomPlacement.Parse(obj["placement"]), npcs.ToList());
    }
}

public sealed class PNFloorRoom
{
    public EveId Room { get; }
    public double Weight { get; }
    public PNFloorRoom(EveId room, double weight)
    {
        if (!room.IsValid) throw new FormatException("a floor entry needs a room.");
        if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0 || weight > PNRogueliteLimits.MaxWeight) throw new FormatException("a room weight is above 0 and at most " + PNRogueliteLimits.MaxWeight + ".");
        Room = room; Weight = weight;
    }
}

// EN: One stage of a run (Docs/FloorRestructurePlan.md): the rooms it may be played in (weighted), how many of them the gates of the stage before offer (`Choices`), and the enemy Buffs of the stage.
//     The first floor of a run is played in one room drawn from it, whatever `Choices` says. A floor id may be listed more than once in a run.
// VI: Một chặng của run: các phòng có thể chơi (có trọng số), số cổng ở chặng trước đưa ra (`Choices`), và Buff quái của chặng. Chặng đầu rút một phòng, không theo Choices. Một id tầng được lặp trong run.
public sealed class PNFloorDefinition : EveIIdentified
{
    public EveId Id { get; }
    public int Choices { get; }
    public IReadOnlyList<PNFloorRoom> Rooms { get; }
    public IReadOnlyList<EveId> EnemyBuffs { get; }
    public PNFloorDefinition(EveId id, int choices, IEnumerable<PNFloorRoom> rooms, IEnumerable<EveId> enemyBuffs)
    {
        if (!id.IsValid || id.ToString().Length > PNRogueliteLimits.MaxText) throw new FormatException("a floor needs a valid id.");
        var list = (rooms ?? throw new ArgumentNullException(nameof(rooms))).ToList();
        if (list.Count < 1 || list.Count > PNRogueliteLimits.FloorRooms) throw new FormatException("a floor offers 1-" + PNRogueliteLimits.FloorRooms + " rooms.");
        if (list.Select(x => x.Room).Distinct().Count() != list.Count) throw new FormatException("a floor lists each room once.");
        if (choices < 1 || choices > PNRogueliteLimits.FloorChoices) throw new FormatException("a floor gives 1-" + PNRogueliteLimits.FloorChoices + " choices.");
        if (choices > list.Count) throw new FormatException("a floor cannot give more choices (" + choices + ") than it has rooms (" + list.Count + ").");
        var buffs = (enemyBuffs ?? Enumerable.Empty<EveId>()).ToList();
        if (buffs.Count > PNRogueliteLimits.FloorEnemyBuffs || buffs.Any(x => !x.IsValid) || buffs.Distinct().Count() != buffs.Count) throw new FormatException("floor enemyBuffs are up to " + PNRogueliteLimits.FloorEnemyBuffs + " unique valid ids.");
        Id = id; Choices = choices; Rooms = list.AsReadOnly(); EnemyBuffs = buffs.AsReadOnly();
    }
    public static PNFloorDefinition Parse(JObject obj, EveId id)
    {
        PNBuffContentBatch.Fields(obj, "id", "choices", "rooms", "enemyBuffs");
        if (obj["choices"] == null) throw new FormatException("floor choices is required.");
        var buffs = obj["enemyBuffs"] == null ? new List<EveId>() : PNRogueliteParse.ArrayIn(obj, "enemyBuffs", 0, PNRogueliteLimits.FloorEnemyBuffs).Select(x => PNRogueliteParse.Id(x, "enemy buff")).ToList();
        var rooms = PNRogueliteParse.ArrayIn(obj, "rooms", 1, PNRogueliteLimits.FloorRooms).Select(entry =>
        {
            var e = PNBuffContentBatch.Object(entry);
            PNBuffContentBatch.Fields(e, "room", "weight");
            if (e["room"] == null || e["weight"] == null) throw new FormatException("a floor entry needs room and weight.");
            return new PNFloorRoom(PNRogueliteParse.Id(e["room"], "floor room"), PNBuffContentBatch.Number(e, "weight"));
        });
        return new PNFloorDefinition(id, PNRogueliteParse.IntegerIn(obj, "choices", 1, PNRogueliteLimits.FloorChoices), rooms, buffs);
    }
}

public sealed class PNRunDefinition : EveIIdentified
{
    public EveId Id { get; }
    public string Name { get; }
    public IReadOnlyList<EveId> Floors { get; }
    public int StartShards { get; }
    public double ReviveHealth { get; }
    public PNRunVictory Victory { get; }
    // How the map is shown where it is chosen (Docs/RunSavePlan.md 5.2): `Art` is a Resources path like a playable character's art, `Description` a localization key; both may be empty.
    // A run offered on the map screen (`project_n:list.runs`) needs a name; an internal one says `show: "none"` and may have none.
    public string Art { get; }
    public string Description { get; }
    // What a run of this map pays in stella when it is summed up (Docs/StellaPlan.md); null = nothing.
    public PNStellaRule Stella { get; }
    // The numbers of the Roguelite Buff of this run; null = the run has none (Docs/RogueBuffPlan.md).
    public PNRogueRunRules Rogue { get; }
    // World features this run declares for its rooms (not the ones its data blocks imply: see PNRunFeatures.Of).
    public IReadOnlyList<EveId> Features { get; }
    // The colour of the map's gate where it is chosen (red, green, blue, 0-255); null = the screen uses the mode's colour.
    public IReadOnlyList<int> Accent { get; }
    public PNRunDefinition(EveId id, string name, IEnumerable<EveId> floors, int startShards, double reviveHealth, PNRunVictory victory, string art = "", string description = "", PNStellaRule stella = null, PNRogueRunRules rogue = null, IEnumerable<EveId> features = null, IReadOnlyList<int> accent = null)
    {
        var declared = (features ?? Array.Empty<EveId>()).ToArray();
        if (declared.Length > PNRunFeatures.MaxDeclared || declared.Any(x => !x.IsValid || x.ToString().Length > PNRogueliteLimits.MaxText) || declared.Distinct().Count() != declared.Length) throw new FormatException("run features are at most " + PNRunFeatures.MaxDeclared + " valid, different ids.");
        foreach (var feature in declared) if (PNRunFeatures.IsImpliedByABlock(feature)) throw new FormatException("run feature " + feature + " comes from the run's data block and is never declared.");

        if (!id.IsValid || id.ToString().Length > PNRogueliteLimits.MaxText) throw new FormatException("a run needs a valid id.");
        name = name ?? "";
        if (name.Length > PNRogueliteLimits.MaxText || name.Length > 0 && !EveId.TryParse(name, out _)) throw new FormatException("a run name is a namespaced localization key of at most " + PNRogueliteLimits.MaxText + " characters.");
        var list = (floors ?? throw new ArgumentNullException(nameof(floors))).ToList();
        if (list.Count < 1 || list.Count > PNRogueliteLimits.RunFloors || list.Any(x => !x.IsValid)) throw new FormatException("a run lists 1-" + PNRogueliteLimits.RunFloors + " floors (an id may repeat).");
        if (startShards < 0 || startShards > PNRogueliteLimits.MaxShards) throw new FormatException("startShards must be an integer in [0, " + PNRogueliteLimits.MaxShards + "].");
        if (double.IsNaN(reviveHealth) || double.IsInfinity(reviveHealth) || reviveHealth <= 0 || reviveHealth > 1) throw new FormatException("reviveHealth must be above 0 and at most 1.");
        if (!System.Enum.IsDefined(typeof(PNRunVictory), victory)) throw new FormatException("run victory is unknown.");
        description = description ?? "";
        if (description.Length > PNRogueliteLimits.MaxText || description.Length > 0 && !EveId.TryParse(description, out _)) throw new FormatException("a run description is a namespaced localization key of at most " + PNRogueliteLimits.MaxText + " characters.");
        Id = id; Name = name; Floors = list.AsReadOnly(); StartShards = startShards; ReviveHealth = reviveHealth; Victory = victory;
        if (accent != null && (accent.Count != 3 || accent.Any(x => x < 0 || x > 255))) throw new FormatException("a run accent is three integers from 0 to 255.");
        Accent = accent == null ? null : Array.AsReadOnly(accent.ToArray());
        Art = string.IsNullOrEmpty(art) ? "" : EveResourcePath.Validate(art); Description = description; Stella = stella; Rogue = rogue; Features = Array.AsReadOnly(declared);
    }
    public static PNRunDefinition Parse(JObject obj, EveId id)
    {
        PNBuffContentBatch.Fields(obj, "id", "name", "floors", "startShards", "reviveHealth", "victory", "art", "description", "stella", "rogue", "features", "accent");
        if (obj["stella"] != null && !(obj["stella"] is JObject)) throw new FormatException("run stella must be an object.");
        foreach (var required in new[] { "floors", "startShards", "reviveHealth", "victory" }) if (obj[required] == null) throw new FormatException("run " + required + " is required.");
        return new PNRunDefinition(id, PNBuffContentBatch.OptionalString(obj, "name"), PNRogueliteParse.ArrayIn(obj, "floors", 1, PNRogueliteLimits.RunFloors).Select(x => PNRogueliteParse.Id(x, "run floor")),
            PNRogueliteParse.IntegerIn(obj, "startShards", 0, PNRogueliteLimits.MaxShards), PNBuffContentBatch.Number(obj, "reviveHealth"),
            PNRogueliteParse.Enum(obj, "victory", ("last_room_cleared", PNRunVictory.LastRoomCleared)),
            PNBuffContentBatch.OptionalString(obj, "art"), PNBuffContentBatch.OptionalString(obj, "description"),
            obj["stella"] is JObject stella ? PNStellaRule.Parse(stella) : null, obj["rogue"] != null ? PNRogueRunRules.Parse(obj["rogue"]) : null,
            obj["features"] != null ? PNRogueliteParse.ArrayIn(obj, "features", 0, PNRunFeatures.MaxDeclared).Select(x => PNRogueliteParse.Id(x, "run feature")) : null,
            obj["accent"] != null ? PNRogueliteParse.ArrayIn(obj, "accent", 3, 3).Select(x => x.Type == JTokenType.Integer ? (int)x : throw new FormatException("run accent holds integers.")).ToList() : null);
    }
}
