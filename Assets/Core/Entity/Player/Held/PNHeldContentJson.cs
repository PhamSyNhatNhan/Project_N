using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of hand buttons and held movesets inside `extensions.project_n` (Docs/SandboxControlsPlan.md 4 and 5.2):
//     "handButtons": [ { "id", "order", "key", "pad", "touch": { "x", "y", "size" }, "icon", "description" } ]
//     "heldMovesets": [ { "id", "skill": [ { "id", "data" } ], "slots": { hand button: { "profile", "aim": "cell" | "direction", "touch": "release" | "paint" | "hold" } },
//                         "applyTransition", "releaseTransition": "FinishCurrent" | "CancelCurrent", "implementation", "description" } ]
//     `skill` is a character's `skill` list; the profiles stand beside the moveset in `skillBindingProfiles`.
// VI: JSON của nút tay cầm và bộ chiêu món cầm. Mục `skill` giống hệt của nhân vật.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] HeldFields = { "handButtons", "heldMovesets" };
    private readonly Dictionary<EveId, PNHandButtonDefinition> handButtons = new Dictionary<EveId, PNHandButtonDefinition>();
    private readonly Dictionary<EveId, PNHeldMovesetDefinition> heldMovesets = new Dictionary<EveId, PNHeldMovesetDefinition>();
    private readonly Dictionary<EveId, EveSkillDefinition> heldSkills = new Dictionary<EveId, EveSkillDefinition>();
    private IEnumerable<EveIIdentified> HeldDefinitions => handButtons.Values.Cast<EveIIdentified>().Concat(heldSkills.Values).Concat(heldMovesets.Values);
    private void CommitHeld()
    {
        foreach (var button in handButtons.Values) hub.HandButtons().Register(button);
        foreach (var skill in heldSkills.Values) hub.Skills.Register(skill);
        foreach (var moveset in heldMovesets.Values) hub.HeldMovesets().Register(moveset);
    }

    private void ParseHeld(JObject root, EveContentExtensionDocument document, IReadOnlyList<EveIIdentified> pending)
    {
        foreach (var token in Array(root["handButtons"]))
        {
            var obj = Object(token); Fields(obj, "id", "order", "key", "pad", "touch", "icon", "description");
            var id = Owned(String(obj, "id"), document);
            if (handButtons.ContainsKey(id) || hub.HandButtons().TryGet(id, out _)) throw new FormatException("Duplicate hand button " + id);
            handButtons.Add(id, HeldChecked("Hand button " + id, () =>
            {
                PNHandTouch? touch = null;
                if (obj["touch"] != null)
                {
                    var place = Object(obj["touch"]); Fields(place, "x", "y", "size");
                    touch = new PNHandTouch((float)Number(place, "x"), (float)Number(place, "y"), (float)Number(place, "size"));
                }
                return new PNHandButtonDefinition(id, Integer(obj, "order"), String(obj, "key"), OptionalString(obj, "pad"), touch, EveId.Parse(String(obj, "icon")), OptionalString(obj, "description"));
            }));
        }
        foreach (var token in Array(root["heldMovesets"]))
        {
            var obj = Object(token); Fields(obj, "id", "skill", "slots", "applyTransition", "releaseTransition", "implementation", "description");
            var id = Owned(String(obj, "id"), document);
            if (heldMovesets.ContainsKey(id) || hub.HeldMovesets().TryGet(id, out _)) throw new FormatException("Duplicate held moveset " + id);
            var skills = new List<EveId>();
            foreach (var value in Array(obj["skill"]))
            {
                var entry = Object(value); Fields(entry, "id", "data");
                var skill = Owned(String(entry, "id"), document);
                if (heldSkills.ContainsKey(skill) || hub.Skills.TryGet(skill, out _) || (pending ?? System.Array.Empty<EveIIdentified>()).OfType<EveSkillDefinition>().Any(x => x.Id == skill))
                    throw new FormatException("Duplicate skill ID " + skill + ".");
                heldSkills.Add(skill, new EveSkillDefinition(skill, Object(entry["data"]).DeepClone())); skills.Add(skill);
            }
            var buttons = new List<PNHeldButton>();
            foreach (var property in Object(obj["slots"]).Properties())
            {
                var button = Object(property.Value); Fields(button, "profile", "aim", "touch");
                buttons.Add(HeldChecked("Held moveset " + id, () => new PNHeldButton(EveId.Parse(property.Name), EveId.Parse(String(button, "profile")),
                    HeldWord(button, "aim", PNHandAim.None, ("cell", PNHandAim.Cell), ("direction", PNHandAim.Direction)),
                    HeldWord(button, "touch", PNHandTouchMode.None, ("release", PNHandTouchMode.Release), ("paint", PNHandTouchMode.Paint), ("hold", PNHandTouchMode.Hold)))));
            }
            var words = new[] { ("FinishCurrent", PNSkillTransition.FinishCurrent), ("CancelCurrent", PNSkillTransition.CancelCurrent) };
            var moveset = HeldChecked("Held moveset " + id, () => new PNHeldMovesetDefinition(id, skills, buttons, HeldWord(obj, "applyTransition", PNSkillTransition.FinishCurrent, words),
                HeldWord(obj, "releaseTransition", PNSkillTransition.FinishCurrent, words), obj["implementation"] == null ? default : EveId.Parse(String(obj, "implementation")), OptionalString(obj, "description")));
            heldMovesets.Add(id, moveset);
            checks.Add(() =>
            {
                var refs = References(document, pending);
                foreach (var button in moveset.Buttons) { refs.Require<PNHandButtonDefinition>(button.Slot, "slots"); refs.Require<PNSkillBindingProfile>(button.Profile, "slots"); }
                refs.Require<PNHeldMovesetTypeDefinition>(moveset.Implementation, "implementation");
            });
        }
    }
    private static T HeldWord<T>(JObject obj, string field, T missing, params (string Word, T Value)[] words)
    {
        if (obj[field] == null) return missing;
        string text = String(obj, field);
        foreach (var word in words) if (word.Word == text) return word.Value;
        throw new FormatException(field + " is " + string.Join(" or ", words.Select(x => x.Word)) + ", not " + text + ".");
    }
    private static T HeldChecked<T>(string what, Func<T> build)
    {
        try { return build(); }
        catch (ArgumentException error) { throw new FormatException(what + ": " + error.Message, error); }
    }
}
