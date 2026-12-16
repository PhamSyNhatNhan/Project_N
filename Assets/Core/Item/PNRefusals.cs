using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Why a player's command was refused (Docs/PlaceablePlan.md 3.13, PL5). A reason is a public code (`project_n:refusal.*`), which is also its text key in the language tables; a mod's
//     rule or service returns its own code and adds the key. The host keeps, per player, the last few refusals in a PNRefusalLog and sends it to that player only (owner-only state
//     `project_n:refusals`, PNRefusalView); the player's machine shows the newest one. Placement reasons are PNPlacementReasons (same prefix, same table).
// VI: Lý do một lệnh của người chơi bị từ chối: mã công khai, cũng là khoá dịch. Máy chủ giữ vài lần gần nhất cho từng người và chỉ gửi cho người đó.
public static class PNRefusalCodes
{
    public const string Prefix = "project_n:refusal.";
    // A code without its own text shows this one.
    public const string Refused = Prefix + "refused";
    // Using items (PNItemUseService).
    public const string NotHere = Prefix + "not_here", NoPlayer = Prefix + "no_player", HandsBusy = Prefix + "hands_busy", SlotEmpty = Prefix + "slot_empty", UnknownItem = Prefix + "unknown_item",
        NotUsed = Prefix + "not_used", NotReady = Prefix + "not_ready", CannotUseNow = Prefix + "cannot_use_now", NoBuilding = Prefix + "no_building", NeedsCell = Prefix + "needs_cell",
        TooFar = Prefix + "too_far", ItemGone = Prefix + "item_gone", NotPlaced = Prefix + "not_placed", Style = Prefix + "style", NoGrid = Prefix + "no_grid";
    // Laying a ground (PNItemPlacing).
    public const string GroundThere = Prefix + "ground_there", NoSuchGround = Prefix + "no_such_ground";
    // The shape hammer (PNItemPlacing.HammerShape, PL6).
    public const string NothingToShape = Prefix + "nothing_to_shape", ShapeNotAllowed = Prefix + "shape_not_allowed", ShapeLocked = Prefix + "shape_locked";
    // Tools (PNToolWorkService, Docs/ToolWorkPlan.md TW2): another kind of tool is needed, this one is too weak, no tool takes it apart, it still holds items, something leaning on it does.
    public const string NeedsTool = Prefix + "needs_tool", ToolWeak = Prefix + "tool_weak", NoToolWork = Prefix + "no_tool_work", HoldsItems = Prefix + "holds_items", HoldsUpItems = Prefix + "holds_up_items";
    // A tool swung at what a bare hand takes (TW5).
    public const string TakenByHand = Prefix + "taken_by_hand";
    // Digging (PNGroundWork, TW4): this ground cannot be dug, nothing more to dig here, someone would lose their footing.
    public const string GroundFixed = Prefix + "ground_fixed", GroundLast = Prefix + "ground_last", SomeoneThere = Prefix + "someone_there";
    // Crafting and forging (PNCraftService, PNForgeService).
    public const string NotHost = Prefix + "not_host", Count = Prefix + "count", UnknownRecipe = Prefix + "unknown_recipe", UnknownStation = Prefix + "unknown_station", InStation = Prefix + "in_station",
        StationFar = Prefix + "station_far", NoBag = Prefix + "no_bag", MissingIngredients = Prefix + "missing_ingredients", TooManyStacks = Prefix + "too_many_stacks",
        NotUpgraded = Prefix + "not_upgraded", NoSocket = Prefix + "no_socket", GemSlotEmpty = Prefix + "gem_slot_empty", SocketTaken = Prefix + "socket_taken", SocketEmpty = Prefix + "socket_empty",
        NoStationOpen = Prefix + "no_station_open", NothingInStation = Prefix + "nothing_in_station", MaxLevel = Prefix + "max_level", BagFull = Prefix + "bag_full";

    // Every base code (these and the placement reasons): each has a text in the base language tables (smoke checks it).
    public static IReadOnlyList<string> Base { get; } = Array.AsReadOnly(new[]
    {
        Refused, NotHere, NoPlayer, HandsBusy, SlotEmpty, UnknownItem, NotUsed, NotReady, CannotUseNow, NoBuilding, NeedsCell, TooFar, ItemGone, NotPlaced, Style, NoGrid, GroundThere, NoSuchGround, NothingToShape, ShapeNotAllowed, ShapeLocked,
        NotHost, Count, UnknownRecipe, UnknownStation, InStation, StationFar, NoBag, MissingIngredients, TooManyStacks, NotUpgraded, NoSocket, GemSlotEmpty, SocketTaken, SocketEmpty, NoStationOpen,
        NothingInStation, MaxLevel, BagFull,
        NeedsTool, ToolWeak, NoToolWork, HoldsItems, HoldsUpItems, GroundFixed, GroundLast, SomeoneThere, TakenByHand,
        PNPlacementReasons.NoPlaceable, PNPlacementReasons.Direction, PNPlacementReasons.WorldFull, PNPlacementReasons.Outside, PNPlacementReasons.Solid, PNPlacementReasons.Taken, PNPlacementReasons.Ground,
        PNPlacementReasons.Height, PNPlacementReasons.Body, PNPlacementReasons.NeedsGround, PNPlacementReasons.NeedsTop, PNPlacementReasons.NeedsFace, PNPlacementReasons.NeedsNear,
        PNPlacementReasons.RuleFailed, PNPlacementReasons.NoRules, PNPlacementReasons.Busy, PNPlacementReasons.Key
    });

    // A reason as a code: a valid public id stays as it is; anything else (an English detail from a lower layer: a container transaction, the edit gateway) becomes `refused`.
    public static string Of(string reason) => IsCode(reason) ? reason : Refused;
    public static bool IsCode(string reason) => !string.IsNullOrEmpty(reason) && reason.Length <= PNRefusalLog.MaxText && reason.IndexOf(':') > 0 && EveId.TryParse(reason, out var id) && id.IsValid;
}

// EN: The last refusals of one player, with a running number. The host adds; the owner's machine applies what the host captured (never older than what it holds) and shows the newest entry
//     whose number it has not shown yet. Bounded for the wire: 4 entries, ids of at most 96 characters, at most 2 short arguments each.
// VI: Mấy lần từ chối gần nhất của một người, kèm số thứ tự; máy chủ thêm, máy người chơi áp và hiện lần mới nhất chưa hiện.
public sealed class PNRefusalLog
{
    public const int Kept = 4, MaxText = 96, MaxArgs = 2, MaxArgText = 32, StateBytes = 1024;

    public readonly struct Entry
    {
        public readonly long Number; public readonly string Source, Code; public readonly IReadOnlyList<string> Args;
        public Entry(long number, string source, string code, IReadOnlyList<string> args) { Number = number; Source = source; Code = code; Args = args ?? Array.Empty<string>(); }
    }

    private readonly List<Entry> entries = new List<Entry>();
    public long Sequence { get; private set; }
    public IReadOnlyList<Entry> Entries => entries;
    public Entry? Latest => entries.Count == 0 ? (Entry?)null : entries[entries.Count - 1];
    public event Action Changed;

    // Host: one more refusal. `source` names what refused (an id such as project_n:item_use); a reason that is not a code becomes `refused`. Arguments are cut to their bound.
    public Entry Add(string source, string code, params string[] args)
    {
        if (!PNRefusalCodes.IsCode(source)) throw new ArgumentException("A refusal source is a public id of at most " + MaxText + " characters.", nameof(source));
        var kept = (args ?? Array.Empty<string>()).Where(a => a != null).Take(MaxArgs).Select(a => a.Length > MaxArgText ? a.Substring(0, MaxArgText) : a).ToArray();
        Sequence = checked(Sequence + 1);
        var entry = new Entry(Sequence, source, PNRefusalCodes.Of(code), kept);
        entries.Add(entry); if (entries.Count > Kept) entries.RemoveAt(0);
        Changed?.Invoke();
        return entry;
    }

    public JObject Capture()
        => new JObject { ["n"] = Sequence, ["e"] = new JArray(entries.Select(e => new JArray(e.Number, e.Source, e.Code, new JArray(e.Args)))) };

    public static void Validate(JToken value)
    {
        if (!(value is JObject o) || o["n"]?.Type != JTokenType.Integer || (long)o["n"] < 0 || !(o["e"] is JArray list) || list.Count > Kept || o.Count != 2) throw new FormatException("Refusals block.");
        long last = 0;
        foreach (var row in list)
        {
            if (!(row is JArray r) || r.Count != 4 || r[0].Type != JTokenType.Integer || r[1].Type != JTokenType.String || r[2].Type != JTokenType.String || !(r[3] is JArray a) || a.Count > MaxArgs) throw new FormatException("Refusal entry.");
            long number = (long)r[0];
            if (number <= last || number > (long)o["n"]) throw new FormatException("Refusal numbers rise and stay under the sequence.");
            last = number;
            if (!PNRefusalCodes.IsCode((string)r[1]) || !PNRefusalCodes.IsCode((string)r[2])) throw new FormatException("A refusal source and code are public ids.");
            foreach (var arg in a) if (arg.Type != JTokenType.String || ((string)arg).Length > MaxArgText) throw new FormatException("A refusal argument is a short text.");
        }
    }

    // Owner: the host's captured log. An older capture than what is held is ignored. True when it changed.
    public bool Apply(JToken value)
    {
        Validate(value);
        var o = (JObject)value; long sequence = (long)o["n"];
        if (sequence < Sequence) return false;
        bool changed = sequence != Sequence;
        Sequence = sequence; entries.Clear();
        foreach (JArray r in (JArray)o["e"]) entries.Add(new Entry((long)r[0], (string)r[1], (string)r[2], ((JArray)r[3]).Select(x => (string)x).ToArray()));
        if (changed) Changed?.Invoke();
        return changed;
    }

    public void Clear() { entries.Clear(); Sequence = 0; }
}
