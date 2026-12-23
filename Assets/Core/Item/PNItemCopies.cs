using System;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The mark of one item copy (Docs/SandboxControlsPlan.md 5.6): a short random text in the stack's own state that tells it from every other of its kind, so that five of the same weapon recover one by one.
//     Only an item whose moveset counts something per copy (an Ability with `scope: Source`) gets one; the host writes it the first time the item is held, and it stays with the item from then on.
//     It says nothing about the item: a marked item is as plain as an unmarked one for a recipe, a station or a pair of hands (`IsPlain`).
// VI: Dấu riêng của từng món: một mã ngắn trong trạng thái của món, để năm cây giống nhau hồi riêng từng cây. Chỉ món có lượt riêng mới có dấu; máy chủ ghi ở lần đầu món được cầm.
//     Dấu không nói gì về món, nên món có dấu vẫn là món trơn với công thức và trạm chế tạo.
public static class PNItemCopies
{
    public static readonly EveId State = EveId.Parse("project_n:copy");
    public const string MarkField = "mark";
    public const int MarkLength = 12;

    public static void Create(EveRegistryHub hub)
        => hub.ItemStates().Register(new PNItemStateDefinition(State, new[] { new PNItemStateField(MarkField, PNItemFieldKind.Text, length: MarkLength) }));

    // Whether a moveset counts something for each item copy, so its items have to be told apart.
    public static bool Needed(EveRegistryHub hub, PNHeldMovesetDefinition moveset)
    {
        var profiles = hub.Get<PNSkillBindingProfile>();
        foreach (var button in moveset.Buttons) foreach (var ability in profiles.GetEffective(button.Profile).Abilities) if (ability.Scope == PNBuffInstanceScope.Source) return true;
        return false;
    }

    public static string MarkOf(PNItemStack stack)
        => stack != null && stack.State.TryGet(State, MarkField, out var value) && value.Type == JTokenType.String && ((string)value).Length != 0 ? (string)value : null;
    // The same stack with a mark; one that has a mark keeps it.
    public static PNItemStack Marked(PNItemStack stack)
        => MarkOf(stack) != null ? stack : stack.WithState(stack.State.With(State, MarkField, new JValue(Guid.NewGuid().ToString("N").Substring(0, MarkLength))));
    // Nothing done to it and nothing inside, whatever its mark.
    public static bool IsPlain(PNItemStack stack)
        => stack != null && stack.Contents.Count == 0 && (stack.State.IsEmpty || MarkOf(stack) != null && stack.State.With(State, MarkField, null).IsEmpty);
}
