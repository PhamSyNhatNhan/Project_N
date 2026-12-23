using System;
using System.Collections;
using System.Reflection;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProjectN.Coop.Tests
{
    // EN: What the Player checks use to work with the thing in this machine's hand (Docs/SandboxControlsPlan.md 6) without a mouse: pick a quick slot on the bag screen, point, press the hand button. It goes the way
    //     a real press goes, so a joined player's choice travels with its cast and the host judges it. `forged` sends another choice than the one made here: a late or a dishonest machine.
    // VI: Cho bài kiểm dùng món trên tay mà không cần chuột: chọn ô nhanh, trỏ, bấm nút. Đi đúng đường của một lần bấm thật. `forged` gửi lựa chọn khác với cái máy này chọn.
    public static class PNHandTestUse
    {
        public static readonly EveId Hand1 = EveId.Parse("project_n:hand_1"), Hand2 = EveId.Parse("project_n:hand_2");
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        // The quick slot goes into the hand; waits until the buttons are the item's.
        public static IEnumerator Hold(EveEntityLoader body, int slot, float seconds = 5f)
        {
            var ui = UnityEngine.Object.FindAnyObjectByType<PNUiRuntime>(); var bag = ui == null ? null : typeof(PNUiRuntime).GetProperty("Bag", Any)?.GetValue(ui);
            if (bag == null) throw new InvalidOperationException("This machine has no bag screen.");
            bag.GetType().GetMethod("Pick", Any).Invoke(bag, new object[] { slot });
            var skill = body.GetComponent<PNSandboxSkill>(); float until = Time.realtimeSinceStartup + seconds;
            bool Ready() => PNHandPlacing.InHand(skill, out var entry, out int held) && held == slot && skill.Hold != null && skill.Hold.Item == entry.Identity;
            while (Time.realtimeSinceStartup < until && !Ready()) yield return null;
            if (!Ready()) Debug.LogWarning("PNHandTestUse: quick slot " + slot + " did not come into the hand (holds " + (skill.Hold?.Item.ToString() ?? "nothing") + ").");
        }
        private static void Press(PNPlayerSkill skill, EveId button, PNSkillInteraction kind, PNPlaceRequest? forged = null)
        {
            var sink = skill.ReportSink; if (forged.HasValue) skill.ReportSink = new Forger(sink, forged.Value);
            try { skill.RequestSlot(button, new PNSkillInputEvent(PNSkillInputPhase.Started, kind)); }
            finally { skill.ReportSink = sink; }
        }
        private static void Release(PNPlayerSkill skill, EveId button, PNSkillInteraction kind) => skill.RequestSlot(button, new PNSkillInputEvent(PNSkillInputPhase.Canceled, kind));

        // Drinks or puts on what stands in the quick slot, with the hand button.
        public static IEnumerator Use(EveEntityLoader body, int slot)
        { yield return Hold(body, slot); var skill = body.GetComponent<PNPlayerSkill>(); Press(skill, Hand1, PNSkillInteraction.Tap); Release(skill, Hand1, PNSkillInteraction.Tap); }

        // Puts the thing (or the ground) in the quick slot down with its lowest cell at (x, z); `result` gets the spot this machine aimed at, or null.
        public static IEnumerator Place(EveEntityLoader body, int slot, int x, int z, int direction = 0, int style = 0, (int X, int Z)? fine = null, PNPlaceRequest? forged = null, Action<PNHandSpot> result = null)
        {
            yield return Hold(body, slot);
            var skill = body.GetComponent<PNPlayerSkill>(); var controller = PNGridWorldController.Find(body.LoadContext.Identity.World); float cell = controller.Data.CellSize;
            double cx = (x + .5) * cell, cz = (z + .5) * cell; PNHandPlacing.InHand(skill, out var entry, out _);
            if (PNHandPlacing.PlacePart(entry) is PNPlaceObjectItemPart thing)
            {
                var settings = body.LoadContext.Registry.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable).Settings;
                if (fine.HasValue) { cx = PNPlacementFine.Metres(fine.Value.X); cz = PNPlacementFine.Metres(fine.Value.Z); }
                else if (settings.Small == null) { var (w, d) = PNPlacementOrigin.Cells(settings, direction); cx = (x + w * .5) * cell; cz = (z + d * .5) * cell; }
            }
            PNHandPlacing.Aim(skill);   // the first look at a new item draws its picture; what is set after that stays
            skill.AimPoint = controller.Host.transform.position + new Vector3((float)cx, 0, (float)cz); skill.Choice.Turn = direction; skill.Choice.Style = style; skill.Choice.Free = fine.HasValue;
            var spot = PNHandPlacing.Aim(skill); result?.Invoke(spot);
            if (spot == null || !spot.Allowed) Debug.LogWarning("PNHandTestUse: nothing goes at " + x + "," + z + ": " + (spot?.Reason ?? "no spot"));
            Press(skill, Hand1, PNSkillInteraction.Tap, forged); Release(skill, Hand1, PNSkillInteraction.Tap);
        }
        // Gives the ground at (x, z) the shape through the hammer's ring.
        public static IEnumerator Shape(EveEntityLoader body, int slot, int x, int z, string shape, int variant)
        {
            yield return Hold(body, slot);
            var skill = body.GetComponent<PNPlayerSkill>(); var controller = PNGridWorldController.Find(body.LoadContext.Identity.World); float cell = controller.Data.CellSize;
            skill.AimPoint = controller.Host.transform.position + new Vector3((x + .5f) * cell, 0, (z + .5f) * cell); Press(skill, Hand2, PNSkillInteraction.SlowTap);
            var shapes = skill.Choice.Ring; if (shapes == null) { Debug.LogWarning("PNHandTestUse: no ring of shapes at " + x + "," + z); yield break; }
            yield return null; yield return null;
            for (int i = 0; i < shapes.Count; i++) if (shapes[i].Shape == shape && shapes[i].Variant == variant) skill.Choice.Picked = i;
            skill.RequestSlot(Hand2, new PNSkillInputEvent(PNSkillInputPhase.Performed, PNSkillInteraction.SlowTap)); Release(skill, Hand2, PNSkillInteraction.SlowTap);
        }

        private sealed class Forger : IPNSkillReportSink
        {
            private readonly IPNSkillReportSink inner; private readonly PNPlaceRequest request;
            public Forger(IPNSkillReportSink inner, PNPlaceRequest request) { this.inner = inner; this.request = request; }
            public void ReportHit(long castKey, PNStat target, int step) => inner?.ReportHit(castKey, target, step);
            public void ReportDecision(long castKey, string point, JToken value) => inner?.ReportDecision(castKey, point, point == PNHandUseBase.SpotPoint ? new JObject { ["v"] = request.Encode() } : value);
        }
    }
}
