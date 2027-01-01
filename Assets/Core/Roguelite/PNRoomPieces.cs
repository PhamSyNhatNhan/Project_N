using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: What starts a room and what leads out of it (Docs/FirstMapRoomPlan.md 3.2). Both are "pieces" of one registry, `roomPieces`: a piece begins when its condition is met, puts things into the room, reacts to them and
//     ends. A room names the piece it uses, so a boss may ask for more than one press without any change to the room code. The piece writes the RULE only; the runner does the rest:
//       - it runs on the authority alone. What the others see are placed things, which every machine gets anyway, so a piece never thinks about the network;
//       - one instance per room, so a piece keeps its state in plain fields (never static);
//       - everything it placed is taken away when it ends, whatever ended it (done, the team fell, the run was left, an error);
//       - what it throws ends the run as failed (the save stays), like any other fault of a room.
// VI: Thứ mở trận và thứ dẫn ra khỏi phòng, chung một sổ `roomPieces`. Loại chỉ viết luật; bộ chạy lo phần còn lại: chỉ chạy ở máy chủ phòng, mỗi phòng một bản riêng, tự gỡ mọi vật đã đặt dù kết thúc vì lý do gì, lỗi thì ván hỏng.
public enum PNRoomPieceRole { Start, Gate }

public static class PNRoomPieceIds
{
    public static readonly EveId Switch = EveId.Parse("project_n:start.switch"), SimpleGate = EveId.Parse("project_n:gate.simple");
    public const string StartPoint = "start", GatePoint = "gates";
}

// One way out: which option of the run it is and the label it shows (the kind of room behind it, or the end of the run).
public readonly struct PNRoomChoice
{
    public int Index { get; }
    public string LabelKey { get; }
    public PNRoomChoice(int index, string labelKey) { Index = index; LabelKey = labelKey ?? ""; }
}

// A living player near the piece's point; metres right (X) and away from the camera (Z) of the point.
public readonly struct PNRoomPiecePlayer
{
    public long Owner { get; }
    public double X { get; }
    public double Z { get; }
    public PNRoomPiecePlayer(long owner, double x, double z) { Owner = owner; X = x; Z = z; }
    public double Distance => Math.Sqrt(X * X + Z * Z);
}

// The rule of one kind. Override what it needs. `Room` is there from Begin until Ended has returned.
public abstract class PNRoomPiece
{
    internal PNRoomPieceRunner runner;
    protected PNRoomPieceRunner Room => runner ?? throw new InvalidOperationException("The piece is not running.");
    // Its condition was met: put the things into the room.
    public abstract void Begin();
    // A player used a thing of this piece (the permission, the range and the uses left were checked).
    public virtual void Used(int thing, long owner) { }
    public virtual void Tick(double seconds) { }
    // It is over (for any reason) and its things are about to go. Nothing may be placed any more.
    public virtual void Ended() { }
}

// What the room gives the runner; the room director is the one in the game, a test brings its own.
public interface IPNRoomPieceWorld
{
    // Puts a thing near the named point (metres right / away of it), on the nearest free spot, open and with this label. Throws when there is no room for it. Returns its handle.
    int Place(EveId placeable, string point, double x, double z, string labelKey);
    void SetOpen(int thing, bool open, string labelKey);
    void Remove(int thing);
    // The living players of the room, around the named point.
    IReadOnlyList<PNRoomPiecePlayer> Players(string point);
    // The room may start (role start) / the team takes this way out (role gate). False when the room does not take it now.
    bool StartRoom();
    bool TakeExit(int choice);
    void Fail(string reason);
}

public sealed class PNRoomPieceRunner
{
    public const int MaxThings = 16;
    private readonly IPNRoomPieceWorld world;
    private readonly PNRoomPiece piece;
    private readonly List<int> things = new List<int>();
    private readonly ulong seed;
    private ulong draws;
    private bool begun;
    public PNRoomPieceDefinition Definition { get; }
    public string Point { get; }
    // The `params` the room gave (an empty object when it gave none), checked when the content was loaded.
    public JObject Params { get; }
    // Role gate: the ways out, in the order the run drew them. Empty for role start.
    public IReadOnlyList<PNRoomChoice> Choices { get; }
    public bool Running { get; private set; }
    public IReadOnlyList<int> Things => things;

    public PNRoomPieceRunner(PNRoomPieceDefinition definition, PNRoomPieceUse use, IPNRoomPieceWorld world, IEnumerable<PNRoomChoice> choices, ulong seed)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition)); this.world = world ?? throw new ArgumentNullException(nameof(world));
        if (use == null) throw new ArgumentNullException(nameof(use));
        Point = use.At; Params = (JObject)use.Params?.DeepClone() ?? new JObject(); Choices = (choices ?? Enumerable.Empty<PNRoomChoice>()).ToList().AsReadOnly(); this.seed = seed;
        piece = definition.Create();
    }

    // ---- what the room calls ----
    public void Begin()
    {
        if (begun) throw new InvalidOperationException("A piece begins once.");
        begun = true; Running = true; piece.runner = this;
        Guard(piece.Begin);
    }
    public void Tick(double seconds) { if (Running) Guard(() => piece.Tick(seconds)); }
    public bool Owns(int thing) => Running && things.Contains(thing);
    public void Use(int thing, long owner) { if (Owns(thing)) Guard(() => piece.Used(thing, owner)); }
    // Ends it and takes its things away. Safe to call at any time and more than once.
    public void Stop()
    {
        if (!Running) return;
        Running = false;
        try { piece.Ended(); } catch (Exception error) { world.Fail(Say(error)); }
        piece.runner = null;
        foreach (var thing in things.ToArray()) { things.Remove(thing); world.Remove(thing); }
    }
    private void Guard(Action act)
    {
        try { act(); }
        catch (Exception error) { Stop(); world.Fail(Say(error)); }
    }
    private string Say(Exception error) => "The room piece " + Definition.Id + " failed: " + error.Message;

    // ---- what the piece calls ----
    public int Place(EveId placeable, double x = 0, double z = 0, string labelKey = "")
    {
        RequireRunning();
        if (things.Count >= MaxThings) throw new InvalidOperationException("a piece holds at most " + MaxThings + " things.");
        if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(z) || double.IsInfinity(z)) throw new ArgumentException("a place is two finite numbers.");
        int thing = world.Place(placeable, Point, x, z, labelKey ?? ""); things.Add(thing); return thing;
    }
    public void Remove(int thing) { RequireRunning(); if (things.Remove(thing)) world.Remove(thing); }
    // A closed thing stays where it is and cannot be used; an empty label shows the thing's own.
    public void SetOpen(int thing, bool open, string labelKey = "") { RequireRunning(); if (things.Contains(thing)) world.SetOpen(thing, open, labelKey ?? ""); }
    public IReadOnlyList<PNRoomPiecePlayer> PlayersNear(double metres) { RequireRunning(); return world.Players(Point).Where(p => p.Distance <= metres).ToList(); }
    // [0, 1), the piece's own numbers: drawing them moves nothing else of the run.
    public double Random() { draws++; return (PNGridRandom.Mix(unchecked(seed + draws * 0x9E3779B97F4A7C15UL)) >> 11) * (1.0 / 9007199254740992.0); }
    // Role start: the condition is met, the room starts. The piece ends.
    public void Done()
    {
        RequireRunning(); if (Definition.Role != PNRoomPieceRole.Start) throw new InvalidOperationException("only a start piece starts a room.");
        Stop(); world.StartRoom();
    }
    // Role gate: the team takes this choice. The piece ends when the run accepts it.
    public void Take(int choice)
    {
        RequireRunning(); if (Definition.Role != PNRoomPieceRole.Gate) throw new InvalidOperationException("only a gate piece leads out of a room.");
        if (Choices.All(x => x.Index != choice)) throw new ArgumentException("there is no way out " + choice + ".");
        if (world.TakeExit(choice)) Stop();
    }
    private void RequireRunning() { if (!Running) throw new InvalidOperationException("the piece has ended."); }
}

// A registered kind. `checkParams` checks the room's `params` (null = it takes none); `references` names the content they point at.
public sealed class PNRoomPieceDefinition : EveIIdentified
{
    public const int MaxDescription = 512;
    public EveId Id { get; }
    public PNRoomPieceRole Role { get; }
    public string Description { get; }
    public string Implementation => ImplementationType.FullName;
    [JsonIgnore] public Type ImplementationType { get; }
    private readonly Func<PNRoomPiece> create;
    private readonly Action<JObject> checkParams;
    private readonly Action<JObject, PNContentReferenceContext, string> references;

    public PNRoomPieceDefinition(EveId id, PNRoomPieceRole role, Type implementation, Func<PNRoomPiece> create, Action<JObject> checkParams = null, Action<JObject, PNContentReferenceContext, string> references = null, string description = "")
    {
        if (!id.IsValid || id.ToString().Length > PNRogueliteLimits.MaxText) throw new ArgumentException("A room piece needs a valid id.", nameof(id));
        if (!Enum.IsDefined(typeof(PNRoomPieceRole), role)) throw new ArgumentException("A room piece is a start or a gate.", nameof(role));
        if (implementation == null || implementation.IsAbstract || implementation.ContainsGenericParameters || !typeof(PNRoomPiece).IsAssignableFrom(implementation)) throw new ArgumentException("A room piece implementation is a concrete PNRoomPiece.", nameof(implementation));
        if (description != null && description.Length > MaxDescription) throw new ArgumentException("A room piece description is at most " + MaxDescription + " characters.", nameof(description));
        Id = id; Role = role; ImplementationType = implementation; this.create = create ?? throw new ArgumentNullException(nameof(create)); this.checkParams = checkParams; this.references = references; Description = description ?? "";
    }
    public PNRoomPiece Create()
    {
        var made = create();
        if (made == null || made.GetType() != ImplementationType || made.runner != null) throw new InvalidOperationException("Room piece " + Id + " must make a new " + ImplementationType.Name + " each time.");
        return made;
    }
    public void CheckParams(JObject given)
    {
        given = given ?? new JObject();
        if (checkParams != null) checkParams((JObject)given.DeepClone());
        else if (given.HasValues) throw new FormatException("room piece " + Id + " takes no params.");
    }
    public void CheckReferences(JObject given, PNContentReferenceContext context, string path) => references?.Invoke((JObject)(given ?? new JObject()).DeepClone(), context, path);
}

// How a room names a piece: which kind, at which named point of its map, with which params.
public sealed class PNRoomPieceUse
{
    public EveId Piece { get; }
    public string At { get; }
    public JObject Params { get; }
    public PNRoomPieceUse(EveId piece, string at, JObject given = null)
    {
        if (!piece.IsValid) throw new FormatException("a room piece needs an id.");
        Piece = piece; At = PNSyncKey.Require(at, "room point"); Params = given != null && given.HasValues ? (JObject)given.DeepClone() : null;
    }
    // `obj` has "piece", "at" and "params", all optional.
    internal static PNRoomPieceUse Read(JObject obj, EveId piece, string at)
    {
        if (obj["params"] != null && !(obj["params"] is JObject)) throw new FormatException("piece params must be an object.");
        return new PNRoomPieceUse(obj["piece"] != null ? PNRogueliteParse.Id(obj["piece"], "room piece") : piece, obj["at"] != null ? PNBuffContentBatch.String(obj, "at") : at, (JObject)obj["params"]);
    }
}

// A thing that is there from the moment the room is entered (a shop stand, a fountain), put near a named point like the pieces' things.
public sealed class PNRoomThing
{
    public EveId Placeable { get; }
    public string At { get; }
    public PNRoomThing(EveId placeable, string at) { if (!placeable.IsValid) throw new FormatException("a room thing needs a placeable."); Placeable = placeable; At = PNSyncKey.Require(at, "room point"); }
    public static PNRoomThing Parse(JToken token)
    {
        var obj = PNBuffContentBatch.Object(token); PNBuffContentBatch.Fields(obj, "placeable", "at");
        foreach (var required in new[] { "placeable", "at" }) if (obj[required] == null) throw new FormatException("a room thing needs " + required + ".");
        return new PNRoomThing(PNRogueliteParse.Id(obj["placeable"], "thing placeable"), PNBuffContentBatch.String(obj, "at"));
    }
}

// ---- the first kinds ----
// One thing at the point; the first use starts the room.
public sealed class PNSwitchPiece : PNRoomPiece
{
    public const string DefaultPlaceable = "project_n:placeable_room_start";
    public override void Begin() => Room.Place(PNRoomPieceContent.Placeable(Room.Params, DefaultPlaceable));
    public override void Used(int thing, long owner) => Room.Done();
}

// As many gates as there are ways out, side by side and centred on the point, each showing what is behind it.
public sealed class PNSimpleGatePiece : PNRoomPiece
{
    public const string DefaultPlaceable = "project_n:placeable_room_exit";
    public const double DefaultSpacing = 2, MinSpacing = 1.5, MaxSpacing = 8;
    private readonly Dictionary<int, int> choiceOf = new Dictionary<int, int>();
    public override void Begin()
    {
        var placeable = PNRoomPieceContent.Placeable(Room.Params, DefaultPlaceable); double spacing = Room.Params["spacing"] != null ? (double)Room.Params["spacing"] : DefaultSpacing; bool north = (string)Room.Params["along"] == "z";
        for (int i = 0; i < Room.Choices.Count; i++) { double off = (i - (Room.Choices.Count - 1) * .5) * spacing; choiceOf[Room.Place(placeable, north ? 0 : off, north ? -off : 0, Room.Choices[i].LabelKey)] = Room.Choices[i].Index; }   // along z: the first way out is the northern one
    }
    public override void Used(int thing, long owner) => Room.Take(choiceOf[thing]);
}

public static class PNRoomPieceContent
{
    public static EveId Placeable(JObject given, string fallback) => EveId.Parse((string)given["placeable"] ?? fallback);

    // Called by the gameplay module: the two base kinds with their `base:` aliases.
    public static void Register(EveRegistryHub hub)
    {
        var pieces = hub.RoomPieces();
        pieces.Register(new PNRoomPieceDefinition(PNRoomPieceIds.Switch, PNRoomPieceRole.Start, typeof(PNSwitchPiece), () => new PNSwitchPiece(), p => Check(p, false), PlaceableReference, "One thing to use: the room starts."));
        pieces.Register(new PNRoomPieceDefinition(PNRoomPieceIds.SimpleGate, PNRoomPieceRole.Gate, typeof(PNSimpleGatePiece), () => new PNSimpleGatePiece(), p => Check(p, true), PlaceableReference, "A gate for each way out, side by side, along x or z."));
        pieces.RegisterBase(EveId.Parse("base:start.switch"), PNRoomPieceIds.Switch, "project_n", compatible: SameRole); pieces.RegisterBase(EveId.Parse("base:gate.simple"), PNRoomPieceIds.SimpleGate, "project_n", compatible: SameRole);
    }
    private static bool SameRole(PNRoomPieceDefinition original, PNRoomPieceDefinition replacement) => original.Role == replacement.Role;
    private static void Check(JObject given, bool spacing)
    {
        if (spacing) PNBuffContentBatch.Fields(given, "placeable", "spacing", "along"); else PNBuffContentBatch.Fields(given, "placeable");
        if (given["placeable"] != null) PNRogueliteParse.Id(given["placeable"], "piece placeable");
        if (given["spacing"] != null) PNRogueliteParse.NumberIn(given, "spacing", PNSimpleGatePiece.MinSpacing, PNSimpleGatePiece.MaxSpacing);
        if (given["along"] != null && !(given["along"].Type == JTokenType.String && ((string)given["along"] == "x" || (string)given["along"] == "z"))) throw new FormatException("A gate piece's along is x or z.");
    }
    private static void PlaceableReference(JObject given, PNContentReferenceContext context, string path) 
    {
        if (given["placeable"] == null) return;
        context.Require<PNPlaceableDefinition>(given["placeable"], path + " placeable");
        // Nobody could use it: the room would never start, or never let the team out.
        if (context.Registry.Instances().TryGet(EveId.Parse((string)given["placeable"]), out var found) && found is PNPlaceableDefinition thing && thing.Settings.Interactable == null) throw new FormatException(path + ": " + thing.Id + " has no interactable to use.");
    }
}

// Where a thing asked for at a place in metres may go: the origin cells of a footprint centred on it as closely as the cells allow, then the ones around it, nearest first, up to `metres` away.
public static class PNRoomSpots
{
    public const double Reach = 2;
    public static IEnumerable<(int X, int Z)> Around(double x, double z, int width, int depth, double cellSize, double metres = Reach)
    {
        int ox = (int)Math.Floor(x / cellSize - width * .5 + .5), oz = (int)Math.Floor(z / cellSize - depth * .5 + .5), reach = (int)Math.Floor(metres / cellSize);
        var cells = new List<(int X, int Z)>();
        for (int dz = -reach; dz <= reach; dz++) for (int dx = -reach; dx <= reach; dx++) if (dx * dx + dz * dz <= reach * reach) cells.Add((dx, dz));
        return cells.OrderBy(c => c.X * c.X + c.Z * c.Z).ThenBy(c => c.Z).ThenBy(c => c.X).Select(c => (ox + c.X, oz + c.Z));
    }
}
