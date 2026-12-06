using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: How an entity comes into the world and how it leaves it (Docs/EnemyEntranceExitPlan.md). An entrance is a registered definition (registry `entrances`) with three phase lengths:
//     arriving (it is on its way: a falling star), dormant (it is there but lifeless: grey and slumped, strings lowering) and waking (strings attached, colour coming back, being pulled up).
//     An exit (registry `exits`) is what happens after death: grey (seconds the colour drains), hold (seconds lying still) and vanish (seconds it dissolves); then it is removed from the world.
//     A character picks one of each in `data.body` (an id, or { "id", ...overrides } within the definition's fields); a roguelite room may override an entrance's numbers again.
//     The phases are gameplay (PNEntityPresence): nothing targets or hits the entity before waking, it acts only once active. The look reads the phase and its time.
// VI: Cách xuất hiện (entrance) và cách rời đi (exit) đăng ký trong registry. Entrance có ba pha arriving / dormant / waking; exit có grey / hold / vanish rồi gỡ khỏi world.
public enum PNPresencePhase : byte { Active = 0, Arriving = 1, Dormant = 2, Waking = 3, Departing = 4 }

public static class PNPresenceIds
{
    // Theme Star: a star falls, the body lies grey, strings come down and attach, it is pulled up.
    public static readonly EveId FallingStar = EveId.Parse("project_n:entrance.falling_star");
    // Theme Star: grey, lie still, dissolve into star dust.
    public static readonly EveId StarDust = EveId.Parse("project_n:exit.star_dust");
}

public static class PNPresenceLimits
{
    // Seconds of one phase.
    public const double MaxPhaseSeconds = 10d;
    public const int MaxText = 128, MaxDescription = 256;

    public static double Seconds(JObject obj, string field, double fallback)
    {
        if (obj?[field] == null) return fallback;
        double value = PNBuffContentBatch.Number(obj, field);
        if (!(value >= 0d && value <= MaxPhaseSeconds)) throw new FormatException(field + " must be a number of seconds in [0, " + MaxPhaseSeconds + "].");
        return value;
    }

    public static double Level(JObject obj, string field, double fallback)
    {
        if (obj?[field] == null) return fallback;
        double value = PNBuffContentBatch.Number(obj, field);
        if (!(value >= 0d && value <= 1d)) throw new FormatException(field + " must be a number in [0, 1].");
        return value;
    }

    internal static void CheckSeconds(double value, string what)
    {
        if (double.IsNaN(value) || !(value >= 0d && value <= MaxPhaseSeconds)) throw new ArgumentException(what + " must be seconds in [0, " + MaxPhaseSeconds + "].");
    }

    internal static void CheckLevel(double value, string what)
    {
        if (double.IsNaN(value) || !(value >= 0d && value <= 1d)) throw new ArgumentException(what + " must be in [0, 1].");
    }

    internal static void CheckId(EveId id, string description, string what)
    {
        if (!id.IsValid || id.ToString().Length > MaxText) throw new ArgumentException(what + " needs a valid id of at most " + MaxText + " characters.");
        if (description != null && description.Length > MaxDescription) throw new ArgumentException(what + " description is at most " + MaxDescription + " characters.");
    }
}

// The numbers one entrance plays with (the definition's, overridden by the character and the room).
public sealed class PNEntranceTiming
{
    public static readonly string[] Fields = { "arriving", "dormant", "waking", "greyLevel" };
    public double Arriving { get; }
    public double Dormant { get; }
    public double Waking { get; }
    // How grey the lifeless body is, 0 (full colour) .. 1 (no colour at all).
    public double GreyLevel { get; }
    public double Total => Arriving + Dormant + Waking;

    public PNEntranceTiming(double arriving, double dormant, double waking, double greyLevel)
    {
        PNPresenceLimits.CheckSeconds(arriving, "entrance arriving"); PNPresenceLimits.CheckSeconds(dormant, "entrance dormant");
        PNPresenceLimits.CheckSeconds(waking, "entrance waking"); PNPresenceLimits.CheckLevel(greyLevel, "entrance greyLevel");
        Arriving = arriving; Dormant = dormant; Waking = waking; GreyLevel = greyLevel;
    }

    // These numbers with the fields of `overrides` (null = unchanged). Unknown fields are refused.
    public PNEntranceTiming With(JObject overrides)
    {
        if (overrides == null || overrides.Count == 0) return this;
        PNBuffContentBatch.Fields(overrides, Fields);
        return new PNEntranceTiming(PNPresenceLimits.Seconds(overrides, "arriving", Arriving), PNPresenceLimits.Seconds(overrides, "dormant", Dormant),
            PNPresenceLimits.Seconds(overrides, "waking", Waking), PNPresenceLimits.Level(overrides, "greyLevel", GreyLevel));
    }

    // Length of a phase of the entrance (0 for Active / Departing).
    public double Length(PNPresencePhase phase) => phase == PNPresencePhase.Arriving ? Arriving : phase == PNPresencePhase.Dormant ? Dormant : phase == PNPresencePhase.Waking ? Waking : 0d;
}

// The numbers one exit plays with.
public sealed class PNExitTiming
{
    public static readonly string[] Fields = { "greySeconds", "hold", "vanish", "greyLevel" };
    public double Grey { get; }
    public double Hold { get; }
    public double Vanish { get; }
    public double GreyLevel { get; }
    public double Total => Grey + Hold + Vanish;

    public PNExitTiming(double grey, double hold, double vanish, double greyLevel)
    {
        PNPresenceLimits.CheckSeconds(grey, "exit greySeconds"); PNPresenceLimits.CheckSeconds(hold, "exit hold");
        PNPresenceLimits.CheckSeconds(vanish, "exit vanish"); PNPresenceLimits.CheckLevel(greyLevel, "exit greyLevel");
        Grey = grey; Hold = hold; Vanish = vanish; GreyLevel = greyLevel;
    }

    public PNExitTiming With(JObject overrides)
    {
        if (overrides == null || overrides.Count == 0) return this;
        PNBuffContentBatch.Fields(overrides, Fields);
        return new PNExitTiming(PNPresenceLimits.Seconds(overrides, "greySeconds", Grey), PNPresenceLimits.Seconds(overrides, "hold", Hold),
            PNPresenceLimits.Seconds(overrides, "vanish", Vanish), PNPresenceLimits.Level(overrides, "greyLevel", GreyLevel));
    }
}

public sealed class PNEntranceDefinition : EveIIdentified
{
    public EveId Id { get; }
    public PNEntranceTiming Timing { get; }
    public string Description { get; }
    // The look that draws it (a registered look id of the game's PNPresenceLookSystem; the definition's own id when none is named). A mod's entrance may name another look.
    public EveId Look { get; }
    public PNEntranceDefinition(EveId id, PNEntranceTiming timing, string description = "", EveId look = default)
    {
        PNPresenceLimits.CheckId(id, description, "An entrance");
        if (look.IsValid && look.ToString().Length > PNPresenceLimits.MaxText) throw new ArgumentException("An entrance look id is at most " + PNPresenceLimits.MaxText + " characters.");
        Id = id; Timing = timing ?? throw new ArgumentNullException(nameof(timing)); Description = description ?? ""; Look = look.IsValid ? look : id;
    }
}

public sealed class PNExitDefinition : EveIIdentified
{
    public EveId Id { get; }
    public PNExitTiming Timing { get; }
    public string Description { get; }
    // The look that draws it (see PNEntranceDefinition.Look).
    public EveId Look { get; }
    public PNExitDefinition(EveId id, PNExitTiming timing, string description = "", EveId look = default)
    {
        PNPresenceLimits.CheckId(id, description, "An exit");
        if (look.IsValid && look.ToString().Length > PNPresenceLimits.MaxText) throw new ArgumentException("An exit look id is at most " + PNPresenceLimits.MaxText + " characters.");
        Id = id; Timing = timing ?? throw new ArgumentNullException(nameof(timing)); Description = description ?? ""; Look = look.IsValid ? look : id;
    }
}

// A character's pick in `data.body.entrance` / `data.body.exit`: the id and the fields it overrides (checked against the definition when the content is validated).
public sealed class PNPresenceChoice
{
    public const int MaxOverrides = 8;
    public EveId Id { get; }
    // Null when nothing is overridden.
    public JObject Overrides { get; }
    public PNPresenceChoice(EveId id, JObject overrides)
    {
        if (!id.IsValid) throw new FormatException("A presence choice needs a valid id.");
        Id = id; Overrides = overrides != null && overrides.Count > 0 ? overrides : null;
    }

    // "namespace:id" or { "id": "namespace:id", ...fields }. `fields` are the override fields allowed besides id.
    public static PNPresenceChoice Parse(JToken token, string what, string[] fields)
    {
        if (token == null) return null;
        if (token.Type == JTokenType.String)
        {
            if (!EveId.TryParse((string)token, out var plain)) throw new FormatException("body " + what + " must be a namespaced id.");
            return new PNPresenceChoice(plain, null);
        }
        if (!(token is JObject obj)) throw new FormatException("body " + what + " must be an id or an object with an id.");
        if (obj.Count > MaxOverrides + 1) throw new FormatException("body " + what + " has too many fields.");
        if (!EveId.TryParse(PNBuffContentBatch.String(obj, "id"), out var id)) throw new FormatException("body " + what + " id must be a namespaced id.");
        var overrides = new JObject();
        foreach (var property in obj.Properties())
        {
            if (property.Name == "id") continue;
            if (Array.IndexOf(fields, property.Name) < 0) throw new FormatException("body " + what + " field " + property.Name + " is not one of " + string.Join(", ", fields) + ".");
            overrides[property.Name] = property.Value.DeepClone();
        }
        return new PNPresenceChoice(id, overrides);
    }
}
