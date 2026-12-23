using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: The buttons of a sandbox body (Docs/SandboxControlsPlan.md 4): registered data, all equal. A button is also the skill slot `PNSkill` binds a profile to, so its id is the slot id; what it does is said by the
//     moveset of what is held (PNHeldMovesetDefinition), never by the button. One JSON line adds one: `order` (where it stands in the row), `key` (keyboard or mouse), `pad` (optional), `touch` (optional place on
//     a phone; it needs `pad`, the touch button presses that control), `icon`.
// VI: Sổ nút của thân sandbox, các nút ngang hàng. Mã nút cũng là mã ô. Nút làm gì do bộ chiêu của món đang cầm nói, không do nút. Thêm nút chỉ cần một dòng JSON.
public static class PNHandButtonIds
{
    // What a button is bound to while nothing held gives it something to do.
    public static readonly EveId EmptyProfile = EveId.Parse("project_n:binding_hand_empty");
    public static readonly EveId EmptyBehavior = EveId.Parse("project_n:hand_empty");
    public static readonly EveId EmptySkill = EveId.Parse("project_n:hand_empty");
}

public static class PNHandButtonLimits
{
    public const int MaxButtons = 8, MaxOrder = 1000;
    public const float MaxPlace = 1000f, MinSize = 40f, MaxSize = 256f;
    // Keys the sandbox screen itself listens on: a button may take one, with a warning.
    public static readonly IReadOnlyList<string> SystemKeys = Array.AsReadOnly(new[] { "b", "f", "r", "t", "escape", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" }.Select(x => "<Keyboard>/" + x).ToArray());
}

// The middle of the touch button and its size, in the units of the phone's button cluster (from its bottom right corner).
public readonly struct PNHandTouch
{
    public float X { get; }
    public float Y { get; }
    public float Size { get; }
    public PNHandTouch(float x, float y, float size)
    {
        if (!(x >= 0f && x <= PNHandButtonLimits.MaxPlace) || !(y >= 0f && y <= PNHandButtonLimits.MaxPlace)) throw new ArgumentException("A touch button stands at 0 to " + PNHandButtonLimits.MaxPlace + ".");
        if (!(size >= PNHandButtonLimits.MinSize && size <= PNHandButtonLimits.MaxSize)) throw new ArgumentException("A touch button is " + PNHandButtonLimits.MinSize + " to " + PNHandButtonLimits.MaxSize + " wide.");
        X = x; Y = y; Size = size;
    }
}

public sealed class PNHandButtonDefinition : EveIIdentified
{
    public EveId Id { get; }
    public int Order { get; }
    public string Key { get; }
    public string Pad { get; }
    public PNHandTouch? Touch { get; }
    public EveId Icon { get; }
    public string Description { get; }

    public PNHandButtonDefinition(EveId id, int order, string key, string pad, PNHandTouch? touch, EveId icon, string description = "")
    {
        if (!id.IsValid || id.Namespace == "base") throw new ArgumentException("Original hand button ID required.");
        if (PNSkillSlots.Player.Contains(id)) throw new ArgumentException("Hand button " + id + " has the id of a roguelite slot.");
        if (order < 0 || order > PNHandButtonLimits.MaxOrder) throw new ArgumentException("Hand button " + id + ": order is 0 to " + PNHandButtonLimits.MaxOrder + ".");
        if (!PNControlButton.IsKeyPath(key) || !key.StartsWith("<Keyboard>/", StringComparison.Ordinal) && !key.StartsWith("<Mouse>/", StringComparison.Ordinal))
            throw new ArgumentException("Hand button " + id + ": key is a keyboard or mouse path such as <Mouse>/leftButton.");
        if (!string.IsNullOrEmpty(pad) && (!PNControlButton.IsKeyPath(pad) || !pad.StartsWith("<Gamepad>/", StringComparison.Ordinal)))
            throw new ArgumentException("Hand button " + id + ": pad is a gamepad path such as <Gamepad>/rightTrigger.");
        if (touch.HasValue && string.IsNullOrEmpty(pad)) throw new ArgumentException("Hand button " + id + ": a touch place needs a pad path (the touch button presses it).");
        if (!icon.IsValid) throw new ArgumentException("Hand button " + id + " names its icon.");
        Id = id; Order = order; Key = key; Pad = string.IsNullOrEmpty(pad) ? null : pad; Touch = touch; Icon = icon; Description = description ?? "";
    }
}

public static class PNHandButtons
{
    public static EveRegistry<PNHandButtonDefinition> HandButtons(this EveRegistryHub hub) => hub.Get<PNHandButtonDefinition>();
    public static void Create(EveRegistryHub hub) { hub.GetOrCreate<PNHandButtonDefinition>(); hub.NameRegistry<PNHandButtonDefinition>("handButtons"); }

    // Every button in the order it stands in (then by id), the same on every machine.
    public static IReadOnlyList<PNHandButtonDefinition> Ordered(EveRegistryHub hub)
        => Array.AsReadOnly(hub.HandButtons().Snapshot().Values.OrderBy(x => x.Order).ThenBy(x => x.Id.ToString(), StringComparer.Ordinal).ToArray());

    // After sealing. Throws for a set that cannot be played with; the result is what to warn about.
    public static IReadOnlyList<string> Validate(EveRegistryHub hub)
    {
        var all = Ordered(hub); var warnings = new List<string>();
        if (all.Count > PNHandButtonLimits.MaxButtons) throw new FormatException("At most " + PNHandButtonLimits.MaxButtons + " hand buttons, not " + all.Count + ".");
        var used = new Dictionary<string, EveId>(StringComparer.OrdinalIgnoreCase);
        foreach (var button in all)
            foreach (var path in new[] { button.Key, button.Pad })
            {
                if (path == null) continue;
                if (used.TryGetValue(path, out var other)) throw new FormatException("Hand buttons " + other + " and " + button.Id + " both use " + path + ".");
                used.Add(path, button.Id);
                if (PNHandButtonLimits.SystemKeys.Contains(path, StringComparer.OrdinalIgnoreCase)) warnings.Add("Hand button " + button.Id + " uses " + path + ", a key of the sandbox screen.");
            }
        return warnings;
    }
}
