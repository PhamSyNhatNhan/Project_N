#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

public enum PNHandPlaceKind { Thing, Small, Hang, Ground, Hammer }

// Where the item in the hand would go now: the choice as it travels, the cells it covers, and whether the rules allow it (else the code why not).
public sealed class PNHandSpot
{
    public PNHandPlaceKind Kind { get; internal set; }
    public PNGridWorldController World { get; internal set; }
    public PNPlaceRequest Request { get; internal set; }
    public PNGridRegion Region { get; internal set; }
    public string Reason { get; internal set; }
    public bool Allowed => Reason == null;
    // The thing as it would stand (its see-through picture), or null for a ground.
    public PNPlacedObject Ghost { get; internal set; }
    // The shapes the hammer can give the aimed layer (PNItemPlacing.HammerChoices, "automatic" last), and the one it has now (-1 none).
    public IReadOnlyList<(string Shape, int Variant)> Shapes { get; internal set; } = Array.Empty<(string, int)>();
    public int ShapeNow { get; internal set; } = -1;
    // The place itself, whatever picture the thing would have: two spots with one key are the same place.
    public string Key => Region.X0 + "|" + Region.Z0 + "|" + Request.Px + "|" + Request.Pz + "|" + Request.Direction;
}

// EN: Where the player's hand puts something (Docs/PlaceablePlan.md 3.5; Docs/SandboxControlsPlan.md 6): worked out in ONE place, from where the player points (PNPlayerSkill.AimPoint, else the spot in front of
//     the body) and what they have set (PNHandChoice), for the preview and for the behavior that places. A thing on cells is centred on the point (PNPlacementOrigin), a small thing snaps to 12.5 cm (Shift:
//     free), a hanging thing goes on the nearest wall face, a ground fills its ground cell. Only the owner's machine asks; the host checks the chosen spot again when the use takes effect.
// VI: Tay người chơi đặt đồ vào đâu: tính ở một chỗ duy nhất, cho cả hình xem trước lẫn hành vi đặt. Chỉ máy của người chơi hỏi; máy chủ kiểm lại lúc có tác dụng.
public static class PNHandPlacing
{
    public static PNTimedItemPart PlacePart(PNItemEntry entry)
    {
        if (entry != null) foreach (var part in entry.Parts) if (part.Value is PNPlaceObjectItemPart || part.Value is PNPlaceGroundItemPart || part.Value is PNShapeHammerItemPart) return (PNTimedItemPart)part.Value;
        return null;
    }
    public static float ReachOf(PNTimedItemPart part)
        => part is PNPlaceObjectItemPart thing ? thing.Reach : part is PNPlaceGroundItemPart ground ? ground.Reach : part is PNShapeHammerItemPart hammer ? hammer.Reach : PNItemUseLimits.DefaultReach;
    private static PNPlaceableDefinition DefinitionOf(EveRegistryHub hub, PNTimedItemPart part)
        => part is PNPlaceObjectItemPart thing ? hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(thing.Placeable) : null;

    // The item in this body's hand on this machine (PNHeldItemService), and its slot.
    public static bool InHand(PNSkill skill, out PNItemEntry entry, out int slot)
    {
        entry = null; slot = -1; var body = skill == null ? null : skill.GetComponent<EveEntityLoader>();
        var held = PNHeldItemService.Of(body == null || !body.IsReady ? null : body.LoadContext?.Identity.World?.Session);
        return held != null && held.InHand(body, out entry, out _, out slot);
    }
    private static PNPlaceableDefinition InHandThing(PNPlayerSkill skill)
        => InHand(skill, out var entry, out _) ? DefinitionOf(skill.GetComponent<EveEntityLoader>().LoadContext.Registry, PlacePart(entry)) : null;

    // Another item in the hand starts with direction 0 and any of its pictures.
    private static void Begin(PNPlayerSkill skill, PNItemEntry entry, PNPlaceableDefinition definition)
    { if (skill.Choice.Begin(entry.Identity) && definition != null) skill.Choice.Style = UnityEngine.Random.Range(0, PNPlaceTurns.Styles(definition.Settings)); }
    // The next direction the thing's look allows, the next picture. False when it has only one.
    public static bool Turn(PNPlayerSkill skill)
    {
        var definition = InHandThing(skill); if (definition == null) return false;
        int next = PNPlaceTurns.Next(definition.Settings, skill.Choice.Turn); if (next == skill.Choice.Turn) return false;
        skill.Choice.Turn = next; return true;
    }
    public static bool NextStyle(PNPlayerSkill skill)
    {
        var definition = InHandThing(skill); int styles = definition == null ? 1 : PNPlaceTurns.Styles(definition.Settings); if (styles < 2) return false;
        skill.Choice.Style = (skill.Choice.Style + 1) % styles; return true;
    }
    // After one was placed the next has any of its pictures (plan decision 12).
    public static void AnyStyle(PNPlayerSkill skill, PNSkillRandom random)
    { var definition = InHandThing(skill); if (definition != null) skill.Choice.Style = random.Range(0, PNPlaceTurns.Styles(definition.Settings)); }

    // The spot in front of the body, on its ground: where a pad starts choosing and what counts when nothing points.
    public static Vector3 Front(Component body, float cellSize = 1f)
    {
        var move = body.GetComponent<PNMove>(); var last = move != null ? move.LastMoveDirection : Vector2.right;
        var facing = last.sqrMagnitude < 1e-6f ? Vector3.right : new Vector3(last.x, 0f, last.y).normalized;
        return body.transform.position + facing * Mathf.Max(1.2f, cellSize * 2.5f);
    }

    // Null: nothing to place in the hand, or the point is outside the world.
    public static PNHandSpot Aim(PNPlayerSkill skill)
    {
        if (!InHand(skill, out var entry, out int slot)) return null;
        var part = PlacePart(entry); var identity = skill.GetComponent<EveEntityLoader>().LoadContext.Identity;
        var controller = part == null ? null : PNGridWorldController.Find(identity.World); if (controller == null) return null;
        var hub = identity.World.Session.Registry; var definition = DefinitionOf(hub, part); var choice = skill.Choice;
        Begin(skill, entry, definition);
        var data = controller.Data; var origin = controller.Host.transform.position;
        var local = (skill.AimPoint ?? Front(skill, data.CellSize)) - origin; var body = skill.transform.position - origin;
        var spot = new PNHandSpot { World = controller };
        if (part is PNPlaceObjectItemPart thing)
        {
            if (definition == null) return null;
            var settings = definition.Settings;
            if (!PNPlaceTurns.Allows(settings, choice.Turn)) choice.Turn = 0;
            if (choice.Style >= PNPlaceTurns.Styles(settings)) choice.Style = 0;
            // PL10: the same aim as the map tool's.
            var aim = PNPlaceAim.Thing(data, controller.Placements, definition, local.x, local.z, choice.Turn, choice.Style, choice.Free);
            if (aim.Kind == PNAimKind.None) return null;
            choice.Turn = aim.Direction; spot.Region = aim.Region; spot.Ghost = aim.Ghost;
            spot.Kind = aim.Kind == PNAimKind.Hang ? PNHandPlaceKind.Hang : aim.Kind == PNAimKind.Small ? PNHandPlaceKind.Small : PNHandPlaceKind.Thing;
            spot.Request = new PNPlaceRequest(slot, aim.X, aim.Z, aim.Direction, choice.Style, aim.Fine?.X, aim.Fine?.Z);
            spot.Reason = !PNItemPlacing.InReach(data.CellSize, body.x, body.z, spot.Region, thing.Reach) ? PNRefusalCodes.TooFar : aim.Check.Ok ? null : aim.Check.Code;
            return spot;
        }
        int x = Mathf.FloorToInt(local.x / data.CellSize), z = Mathf.FloorToInt(local.z / data.CellSize); if (!data.InBounds(x, z)) return null;
        spot.Region = PNItemPlacing.GroundCell(data, x, z); string why;
        bool near = PNItemPlacing.InReach(data.CellSize, body.x, body.z, spot.Region, ReachOf(part));
        if (part is PNPlaceGroundItemPart ground)
        {
            // PL6: Shift puts the ground down without rounding it.
            spot.Kind = PNHandPlaceKind.Ground; spot.Request = new PNPlaceRequest(slot, x, z, plain: choice.Free);
            spot.Reason = !near ? PNRefusalCodes.TooFar : PNItemPlacing.CanPlaceGround(hub, data, ground.Ground, x, z, out _, out why) ? null : why;
            return spot;
        }
        spot.Kind = PNHandPlaceKind.Hammer;
        int gx = x / data.GroundFactor, gz = z / data.GroundFactor, top = data.LayerCount(gx, gz) - 1; var next = (Shape: PNItemPlacing.AutomaticShape, Variant: 0);
        if (top >= 1)
        {
            var now = data.Layer(gx, gz, top);
            var shapes = PNItemPlacing.HammerChoices(hub, hub.Grounds().TryGet(EveId.Parse(data.Palette[now.Material]), out var material) ? material : null);
            int at = now.Held && !now.InCluster ? shapes.IndexOf((data.Shapes[now.Shape].Id, data.EffectiveVariant(gx, gz, top))) : -1; if (at < 0) at = shapes.Count - 1;
            // One use gives the next shape (Shift: the one before).
            if (shapes.Count > 1) next = shapes[((at + (choice.Free ? -1 : 1)) % shapes.Count + shapes.Count) % shapes.Count];
            spot.Shapes = shapes; spot.ShapeNow = at;
        }
        spot.Request = new PNPlaceRequest(slot, x, z, shape: next.Shape, variant: next.Variant);
        spot.Reason = !near ? PNRefusalCodes.TooFar : PNItemPlacing.CanHammer(hub, data, x, z, next.Shape, next.Variant, out _, out why) ? null : why;
        return spot;
    }
}
#endif
