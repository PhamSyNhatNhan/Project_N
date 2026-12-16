using System;
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: A tool (Docs/ToolWorkPlan.md 3.3): an item with the part `project_n:tool` beside `project_n:held`. The held part says which skill swings; this part is the ONE source of the tool's numbers:
//     {"types": [{"id", "power"}], "amount": work per hit, "interval": seconds between hits, "reach": metres (4), "damage": percent of attack on enemies the swing sweeps (0 = none)}.
// VI: Công cụ: món có phần `tool` cạnh phần `held`. Phần `held` chọn kỹ năng vung, phần này là nguồn duy nhất của các số.
public static class PNToolIds
{
    public static readonly EveId Part = EveId.Parse("project_n:tool");
    // The world feature (TW2): players work things with tools, a bare hand breaks nothing.
    public static readonly EveId Feature = EveId.Parse("project_n:item_tools");
    // The one skill every tool swings (a held part names this profile) and the registered Action it runs.
    public static readonly EveId Profile = EveId.Parse("project_n:binding_tool"), Skill = EveId.Parse("project_n:tool_swing"), Action = EveId.Parse("project_n:tool_swing_action");
}

public static class PNToolLimits
{
    public const float MinInterval = .1f, MaxInterval = 5f, MaxDamage = 1000f;
}

public sealed class PNToolItemPart : IPNItemPart
{
    private static readonly string[] Fields = { "types", "amount", "interval", "reach", "damage" };
    public IReadOnlyList<PNWorkEntry> Types { get; }
    public int Amount { get; }
    public float Interval { get; }
    public float Reach { get; }
    public float Damage { get; }
    public PNToolItemPart(JObject data)
    {
        foreach (var p in data.Properties()) if (Array.IndexOf(Fields, p.Name) < 0) throw new FormatException("Unknown tool field " + p.Name + ".");
        Types = PNWorkEntry.ParseList(data["types"], "tool");
        if (data["amount"]?.Type != JTokenType.Integer) throw new FormatException("tool amount must be an integer.");
        long amount = (long)data["amount"];
        if (amount < 1 || amount > PNWorkLimits.MaxAmount) throw new FormatException("tool amount is 1 to " + PNWorkLimits.MaxAmount + ".");
        Amount = (int)amount;
        if (data["interval"] == null) throw new FormatException("tool interval is required (seconds between hits).");
        Interval = Number(data, "interval", 0, PNToolLimits.MinInterval, PNToolLimits.MaxInterval);
        Reach = Number(data, "reach", PNItemUseLimits.DefaultReach, PNItemUseLimits.MinReach, PNItemUseLimits.MaxReach);
        Damage = Number(data, "damage", 0, 0, PNToolLimits.MaxDamage);
    }
    private static float Number(JObject data, string name, float fallback, float min, float max)
    {
        var token = data[name]; if (token == null) return fallback;
        if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException("tool " + name + " is a number.");
        float value = token.Value<float>();
        if (!(value >= min && value <= max)) throw new FormatException("tool " + name + " is " + min + " to " + max + ".");
        return value;
    }
    public PNWorkPacket CreatePacket() => new PNWorkPacket(Types, Amount);
    public void ValidateReferences(PNContentReferenceContext context) { foreach (var entry in Types) context.Require<PNWorkTypeDefinition>(entry.Type, "tool types"); }
}
