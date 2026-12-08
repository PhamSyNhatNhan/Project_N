using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Carrying a thing by hand and installing it (Docs/ItemFoundationPlan.md 3.6 and 3.9, IT6): the public ids and the one item part that needs no Unity. A world with `project_n:carrying` gives each player
//     a one-slot "hands" container. A placed thing with the interaction `project_n:carry_pick_up` goes into it as the item whose `place_object` part names that thing; `project_n:carry_put_down` stands it
//     back on the ground. A placed thing with the interaction `project_n:machine` has one slot of its own: what is installed there works while it stays (`project_n:machine_part`).
// VI: Cầm một món trên tay và lắp nó: id công khai và bộ phận linh kiện máy. World có `project_n:carrying` cho mỗi người một ô "tay"; máy có một ô lắp riêng, linh kiện chạy khi còn nằm trong ô.
public static class PNCarryIds
{
    public static readonly EveId Feature = EveId.Parse("project_n:carrying");
    public static readonly EveId Hands = EveId.Parse("project_n:carry");
    public static readonly EveId MachineSlot = EveId.Parse("project_n:machine_slot");
    public static readonly EveId PickUpInteraction = EveId.Parse("project_n:carry_pick_up");
    public static readonly EveId MachineInteraction = EveId.Parse("project_n:machine");
    public static readonly EveId PutDownCommand = EveId.Parse("project_n:carry_put_down");
    public static readonly EveId MachinePart = EveId.Parse("project_n:machine_part");
    public static readonly EveId InstallAction = EveId.Parse("project_n:item_install");
    public const string InstallLabel = "project_n:interact.install_part", RemoveLabel = "project_n:interact.remove_part";
}

// What a part does while it is installed in a machine: every `every` seconds, `count` of `produces` falls beside the machine.
public sealed class PNMachinePartItemPart : IPNItemPart
{
    public const float MinEvery = 0.5f, MaxEvery = 3600f;
    public const int MaxCount = 99;
    public EveId Produces { get; }
    public int Count { get; }
    public float Every { get; }
    public PNMachinePartItemPart(JObject data)
    {
        foreach (var p in data.Properties()) if (p.Name != "produces" && p.Name != "count" && p.Name != "every") throw new FormatException("Unknown field " + p.Name + ".");
        if (data["produces"]?.Type != JTokenType.String) throw new FormatException("produces names an item.");
        Produces = EveId.Parse((string)data["produces"]);
        var count = data["count"];
        if (count != null && (count.Type != JTokenType.Integer || (long)count < 1 || (long)count > MaxCount)) throw new FormatException("count is 1 to " + MaxCount + ".");
        Count = count == null ? 1 : (int)count;
        var every = data["every"];
        if (every == null || every.Type != JTokenType.Integer && every.Type != JTokenType.Float) throw new FormatException("every is a number of seconds.");
        double seconds = every.Value<double>();
        if (double.IsNaN(seconds) || seconds < MinEvery || seconds > MaxEvery) throw new FormatException("every is " + MinEvery + " to " + MaxEvery + " seconds.");
        Every = (float)seconds;
    }
}
