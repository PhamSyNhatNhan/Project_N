using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The first item parts (Docs/ItemFoundationPlan.md 3.2, IT4): usable (runs registered operations), place a placed thing, place a ground layer, equipment (stat modifiers while in the equipment
//     container). Parsed once per item, shared by every stack, no state. A mod adds part types by code and items by JSON. Unity-free.
// VI: Bộ phận vật phẩm đầu tiên: dùng được (chạy thao tác đã đăng ký), đặt vật, đặt nền, trang bị. Đọc một lần, không giữ trạng thái.
public static class PNItemPartIds
{
    public static readonly EveId Usable = EveId.Parse("project_n:usable");
    public static readonly EveId PlaceObject = EveId.Parse("project_n:place_object");
    public static readonly EveId PlaceGround = EveId.Parse("project_n:place_ground");
    public static readonly EveId Equip = EveId.Parse("project_n:equip");
    public static readonly EveId EquipAction = EveId.Parse("project_n:item_equip");
}

public static class PNItemUseLimits
{
    public const float MaxTime = 10f, MaxCooldown = 600f, MinReach = 0.5f, MaxReach = 12f, DefaultReach = 4f;
    public const int MaxConsume = 99, MaxOperations = 4, MaxModifiers = 8;
}

// What every part that takes time shares.
public abstract class PNTimedItemPart : IPNItemPart
{
    public float Time { get; }
    public float Cooldown { get; }
    protected PNTimedItemPart(JObject data) { Time = Number(data, "time", 0f, 0f, PNItemUseLimits.MaxTime); Cooldown = Number(data, "cooldown", 0f, 0f, PNItemUseLimits.MaxCooldown); }
    protected static void Fields(JObject data, params string[] allowed)
    { foreach (var p in data.Properties()) if (!allowed.Contains(p.Name)) throw new FormatException("Unknown field " + p.Name + "."); }
    protected static float Number(JObject data, string name, float fallback, float min, float max)
    {
        var token = data[name]; if (token == null) return fallback;
        if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) throw new FormatException(name + " is a number.");
        double value = token.Value<double>();
        if (double.IsNaN(value) || value < min || value > max) throw new FormatException(name + " is " + min + " to " + max + ".");
        return (float)value;
    }
    protected static EveId Id(JObject data, string name)
        => data[name]?.Type == JTokenType.String ? EveId.Parse((string)data[name]) : throw new FormatException(name + " names a registered id.");
}

public sealed class PNUsableItemPart : PNTimedItemPart
{
    public sealed class Step { public EveId Operation; public JToken Data; }
    // How many of the stack one use takes (0 = the item is not used up).
    public int Consume { get; }
    public IReadOnlyList<Step> Operations { get; }
    public PNUsableItemPart(JObject data) : base(data)
    {
        Fields(data, "time", "cooldown", "consume", "operations");
        var consume = data["consume"];
        if (consume != null && (consume.Type != JTokenType.Integer || (long)consume < 0 || (long)consume > PNItemUseLimits.MaxConsume)) throw new FormatException("consume is 0 to " + PNItemUseLimits.MaxConsume + ".");
        Consume = consume == null ? 1 : (int)consume;
        if (!(data["operations"] is JArray list) || list.Count < 1 || list.Count > PNItemUseLimits.MaxOperations) throw new FormatException("operations is a list of 1 to " + PNItemUseLimits.MaxOperations + ".");
        Operations = list.Select(token =>
        {
            if (!(token is JObject step)) throw new FormatException("An operation is an object {id, data}.");
            Fields(step, "id", "data");
            return new Step { Operation = Id(step, "id"), Data = step["data"]?.DeepClone() ?? new JObject() };
        }).ToList().AsReadOnly();
    }
}

public sealed class PNPlaceObjectItemPart : PNTimedItemPart
{
    public EveId Placeable { get; }
    public float Reach { get; }
    public PNPlaceObjectItemPart(JObject data) : base(data)
    {
        Fields(data, "time", "cooldown", "placeable", "reach");
        Placeable = Id(data, "placeable"); Reach = Number(data, "reach", PNItemUseLimits.DefaultReach, PNItemUseLimits.MinReach, PNItemUseLimits.MaxReach);
    }
}

public sealed class PNPlaceGroundItemPart : PNTimedItemPart
{
    public EveId Ground { get; }
    public float Reach { get; }
    public PNPlaceGroundItemPart(JObject data) : base(data)
    {
        Fields(data, "time", "cooldown", "ground", "reach");
        Ground = Id(data, "ground"); Reach = Number(data, "reach", PNItemUseLimits.DefaultReach, PNItemUseLimits.MinReach, PNItemUseLimits.MaxReach);
    }
}

public sealed class PNEquipItemPart : PNTimedItemPart
{
    public sealed class Modifier { public EveId Stat; public double Value; public int Group; }
    public IReadOnlyList<Modifier> Modifiers { get; }
    public PNEquipItemPart(JObject data) : base(data)
    {
        Fields(data, "modifiers");
        if (!(data["modifiers"] is JArray list) || list.Count < 1 || list.Count > PNItemUseLimits.MaxModifiers) throw new FormatException("modifiers is a list of 1 to " + PNItemUseLimits.MaxModifiers + ".");
        Modifiers = list.Select(token =>
        {
            if (!(token is JObject m)) throw new FormatException("A modifier is an object {statId, value, group}.");
            Fields(m, "statId", "value", "group");
            var value = m["value"];
            if (value == null || value.Type != JTokenType.Integer && value.Type != JTokenType.Float || double.IsNaN(value.Value<double>()) || double.IsInfinity(value.Value<double>())) throw new FormatException("A modifier value is a number.");
            var group = m["group"];
            if (group != null && (group.Type != JTokenType.Integer || (long)group < 0 || (long)group > 16)) throw new FormatException("A modifier group is 0 to 16.");
            return new Modifier { Stat = Id(m, "statId"), Value = value.Value<double>(), Group = group == null ? 0 : (int)group };
        }).ToList().AsReadOnly();
    }
}

// Registered by the gameplay content module.
public static class PNItemPartContent
{
    public static void Register(EveRegistryHub hub)
    {
        var parts = hub.ItemPartFactories();
        parts.Register(new PNItemPartFactoryDefinition(PNItemPartIds.Usable, typeof(PNUsableItemPart), data => new PNUsableItemPart(data), new[] { PNItemActions.Use },
            validate: (data, content) => { foreach (var step in new PNUsableItemPart((JObject)data).Operations) content.Operations().Get(step.Operation); },
            validateReferences: (data, context) =>
            {
                foreach (var step in new PNUsableItemPart((JObject)data).Operations)
                { context.Require<PNSkillOperationDefinition>(step.Operation, "operations"); context.Registry.Operations().Get(step.Operation).ValidateReferences(step.Data, context); }
            }));
        parts.Register(new PNItemPartFactoryDefinition(PNItemPartIds.PlaceObject, typeof(PNPlaceObjectItemPart), data => new PNPlaceObjectItemPart(data), new[] { PNItemActions.Place },
            validate: (data, content) => content.Instances().GetKind<PNPlaceableDefinition>(new PNPlaceObjectItemPart((JObject)data).Placeable),
            validateReferences: (data, context) => context.Require<PNInstanceDefinition>(new PNPlaceObjectItemPart((JObject)data).Placeable, "placeable")));
        parts.Register(new PNItemPartFactoryDefinition(PNItemPartIds.PlaceGround, typeof(PNPlaceGroundItemPart), data => new PNPlaceGroundItemPart(data), new[] { PNItemActions.Place },
            validate: (data, content) => content.Grounds().Get(new PNPlaceGroundItemPart((JObject)data).Ground),
            validateReferences: (data, context) => context.Require<PNGroundDefinition>(new PNPlaceGroundItemPart((JObject)data).Ground, "ground")));
        parts.Register(new PNItemPartFactoryDefinition(PNItemPartIds.Equip, typeof(PNEquipItemPart), data => new PNEquipItemPart(data), new[] { PNItemPartIds.EquipAction },
            validate: (data, content) => { foreach (var m in new PNEquipItemPart((JObject)data).Modifiers) content.Stats.Get(m.Stat); }));
    }
}
