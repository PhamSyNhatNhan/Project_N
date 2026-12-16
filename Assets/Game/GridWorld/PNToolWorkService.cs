#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Working placed things with a held tool (Docs/ToolWorkPlan.md 4.2, TW2). One service per play session; only worlds with the feature `project_n:item_tools`, and only the host takes work off.
//     `Hit` is the one way a swing reaches the world: the tool is still held, the target is there and within reach, it takes this kind of tool and this much power (PNToolTargeting.Unfit), no registered
//     guard keeps it (PNWorkGuards: a thing that holds items, or holds one up), then the work comes off through PNGridPlacements.Work, which breaks it and drops its loot. A refusal is reported to the
//     player (PNRefusals, source `project_n:item_tools`), the same one again only after a pause, so a held button does not repeat itself. Half done work comes back after a while (RecoverWork).
//     Ground (TW4) goes the same way through PNGroundWork: one layer at a time, never the last one nor the one on an indestructible layer, not while someone stands there who could not stand on what is under it.
//     A bare hand takes what declares `pickup` (TW5, PickUp): the same guards, straight into the bag, what does not fit on the ground.
// VI: Dùng công cụ lên vật đặt: chỉ máy chủ trừ công. Kiểm món cầm, đích, tầm, loại, sức, chốt giữ rồi mới trừ; từ chối thì báo người chơi, không lặp trong lúc giữ chuột. Nền đi cùng đường, mỗi lần một lớp.
public sealed class PNToolWorkService : IDisposable
{
    public static readonly EveId Source = PNToolIds.Feature;
    // The same refusal of the same thing is not reported again within this long after it last happened.
    public const float RepeatSeconds = 1.5f;
    private static readonly Dictionary<EveSessionContext, PNToolWorkService> services = new Dictionary<EveSessionContext, PNToolWorkService>();
    public static PNToolWorkService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;

    public EveSessionContext Session { get; }
    private readonly Dictionary<Guid, EveWorldContext> worlds = new Dictionary<Guid, EveWorldContext>();
    private readonly Dictionary<long, (string Code, PNToolTarget Target, float At)> said = new Dictionary<long, (string, PNToolTarget, float)>();
    private float clock;
    // Evidence for checks.
    public int Worked { get; private set; }
    public int Broken { get; private set; }
    public int Dug { get; private set; }
    public int PickedUp { get; private set; }
    public int Refused { get; private set; }
    public int Reported { get; private set; }
    public string LastRefusal { get; private set; }

    public PNToolWorkService(EveSessionContext session) { Session = session ?? throw new ArgumentNullException(nameof(session)); services[session] = this; }
    public void Dispose()
    {
        worlds.Clear(); said.Clear();
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
    }

    // Called by the grid world provider on the authority.
    public void Enable(EveWorldContext world)
    {
        if (!Session.HasAuthority) throw new InvalidOperationException("Only the host works things.");
        worlds[world.InstanceId] = world;
        var controller = PNGridWorldController.Find(world); if (controller != null) controller.Editor.ProtectIndestructible = true;
    }
    public void Disable(EveWorldContext world) { if (world != null) worlds.Remove(world.InstanceId); }
    public bool IsEnabled(EveWorldContext world) => world != null && worlds.ContainsKey(world.InstanceId);

    public void Tick(float delta)
    {
        if (!Session.HasAuthority) return;
        clock += delta;
        foreach (var world in worlds.Values) { var placements = PNGridWorldController.Find(world)?.Placements; placements?.RecoverWork(delta); placements?.Ground?.Recover(delta); }
    }

    // The tool this body holds, or null (the same on the owner's machine and on the host).
    public static PNToolItemPart ToolOf(Component body)
    {
        var loader = body == null ? null : body.GetComponent<EveEntityLoader>(); if (loader == null || !loader.IsReady || loader.LoadContext == null) return null;
        var session = loader.LoadContext.Identity.World?.Session; var held = PNHeldItemService.Of(session); if (held == null) return null;
        return held.HeldOf(loader, out var stack) != null && PNItemCatalog.Of(session.Registry).TryGet(stack.Item, out var entry) ? entry.PartsOf<PNToolItemPart>().FirstOrDefault() : null;
    }

    // A tool as a number, the same on every machine of a session (they hold the same content): its place among the registered items that are tools. For the swing's picture.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PNItemCatalog, List<PNItemEntry>> toolLists = new System.Runtime.CompilerServices.ConditionalWeakTable<PNItemCatalog, List<PNItemEntry>>();
    private static List<PNItemEntry> Tools(EveRegistryHub hub)
        => toolLists.GetValue(PNItemCatalog.Of(hub), c => c.All.Where(e => e.PartsOf<PNToolItemPart>().Any()).OrderBy(e => e.Identity.ToString(), StringComparer.Ordinal).ToList());
    public static int IndexOf(EveRegistryHub hub, PNToolItemPart tool) => Tools(hub).FindIndex(e => e.PartsOf<PNToolItemPart>().Contains(tool));
    public static PNItemEntry ItemAt(EveRegistryHub hub, int index) { var list = Tools(hub); return index >= 0 && index < list.Count ? list[index] : null; }

    // What this body's tool is pointed at on this machine: under its player's pointer, else (a pad, a finger) what is in front of it (PNToolTargeting.Ahead).
    public static PNToolTarget Aim(PNSkill skill, PNToolItemPart tool, PNToolTargetKind only = PNToolTargetKind.None)
    {
        var world = skill == null ? null : skill.GetComponent<EveEntityIdentity>()?.World; var controller = PNGridWorldController.Find(world);
        if (controller == null || tool == null) return PNToolTarget.None;
        var origin = controller.Host.transform.position; var body = skill.transform.position - origin;
        if (skill is PNPlayerSkill player && player.AimPoint.HasValue)
        {
            var at = player.AimPoint.Value - origin; var rise = player.AimRise;
            return PNToolTargeting.Resolve(controller.Data, controller.Placements, new PNToolPointer(at.x, at.z, rise.x, rise.y), body.x, body.z, tool.Reach, only);
        }
        var move = skill.GetComponent<PNMove>(); var last = move != null ? move.LastMoveDirection : Vector2.right;
        return PNToolTargeting.Ahead(controller.Data, controller.Placements, body.x, body.z, last.x, last.y, tool.Reach, tool.CreatePacket(), only);
    }

    // Where a swing at this thing faces (whole degrees, as PNHeldStrikeBehavior.Aim) when nothing points: toward the thing, which need not stand straight ahead (TW6). Null: no such thing, or a pointer decides.
    internal static int? Facing(PNSkill skill, PNToolTarget target)
    {
        if (target.Kind != PNToolTargetKind.Thing || skill is PNPlayerSkill player && player.AimPoint.HasValue) return null;
        var controller = PNGridWorldController.Find(skill.GetComponent<EveEntityIdentity>()?.World); var placed = controller?.Placements.Get(target.Id); if (placed == null) return null;
        var area = placed.Area(controller.Data.CellSize); var body = skill.transform.position - controller.Host.transform.position;
        float x = area.X - body.x, z = area.Z - body.z; return x * x + z * z < 1e-4f ? (int?)null : (Mathf.RoundToInt(Mathf.Atan2(z, x) * Mathf.Rad2Deg) % 360 + 360) % 360;
    }

    // One swing arrived at its moment. Anything but the authority's own cast changes nothing; the owner's machine only answers what it can tell by itself (the tool does not fit the thing), so its picture
    // springs back at once instead of after the host's word.
    internal static PNWorkOutcome Hit(PNSkillActionContext context, PNToolSwing swing)
    {
        var world = context.World;
        if (context.Mode == PNSkillMode.Predicted) return Guess(world, swing);
        if (context.Mode != PNSkillMode.Authority || world == null || !world.CanExecute || !world.Session.HasAuthority || !PNWorldGameplay.CanExecute(context.Skill)) return PNWorkOutcome.None;
        var service = Of(world.Session); if (service == null || !service.IsEnabled(world) || swing.Target.Kind == PNToolTargetKind.None) return PNWorkOutcome.None;
        // Another item came into the hand during the swing.
        if (!ReferenceEquals(ToolOf(context.Skill), swing.Tool)) return PNWorkOutcome.None;
        return service.Work(world, context.Skill, swing);
    }
    private static PNWorkOutcome Guess(EveWorldContext world, PNToolSwing swing)
    {
        var controller = world == null || swing.Target.Kind == PNToolTargetKind.None ? null : PNGridWorldController.Find(world); if (controller == null || !controller.ItemTools) return PNWorkOutcome.None;
        if (swing.Target.Kind == PNToolTargetKind.Ground) return controller.Ground?.Unfit(swing.Target.X, swing.Target.Z, swing.Tool.CreatePacket()) != null ? PNWorkOutcome.Refused : PNWorkOutcome.None;
        var placed = controller.Placements.Get(swing.Target.Id);
        return placed != null && PNToolTargeting.Unfit(placed.Definition.Settings, swing.Tool.CreatePacket()) != null ? PNWorkOutcome.Refused : PNWorkOutcome.None;
    }
    private PNWorkOutcome Work(EveWorldContext world, PNSkill skill, PNToolSwing swing)
    {
        var controller = PNGridWorldController.Find(world); if (controller == null) return PNWorkOutcome.None;
        var body = skill.transform.position - controller.Host.transform.position;
        // Gone (someone else was quicker) or walked away from: the swing just misses.
        if (!PNToolTargeting.InReach(controller.Data, controller.Placements, swing.Target, body.x, body.z, swing.Tool.Reach)) return PNWorkOutcome.None;
        var packet = swing.Tool.CreatePacket(); if (swing.Target.Kind == PNToolTargetKind.Ground) return Dig(world, controller, skill, swing.Target, packet);
        var placed = controller.Placements.Get(swing.Target.Id);
        var why = PNToolTargeting.Unfit(placed.Definition.Settings, packet) ?? PNWorkGuards.Check(Session.Registry, world, controller.Placements, placed);
        if (why != null) { Refuse(skill.GetComponent<EveEntityLoader>().LoadContext.Identity.OwnerId, why, swing.Target, placed.Definition.Settings.Work); return PNWorkOutcome.Refused; }
        var outcome = controller.Placements.Work(placed.Id, packet);
        if (outcome == PNWorkOutcome.Worked) Worked++; else if (outcome == PNWorkOutcome.Broken) { Worked++; Broken++; }
        return outcome;
    }
    private PNWorkOutcome Dig(EveWorldContext world, PNGridWorldController controller, PNSkill skill, PNToolTarget target, PNWorkPacket packet)
    {
        var ground = controller.Ground; if (ground == null) return PNWorkOutcome.None;
        int gx = target.X / controller.Data.GroundFactor, gz = target.Z / controller.Data.GroundFactor;
        var why = ground.Unfit(target.X, target.Z, packet) ?? (controller.WouldLoseFooting(gx, gz) ? PNRefusalCodes.SomeoneThere : null) ?? PNWorkGuards.CheckDig(Session.Registry, world, controller.Placements, gx, gz);
        if (why != null) { Refuse(skill.GetComponent<EveEntityLoader>().LoadContext.Identity.OwnerId, why, PNToolTarget.Ground(gx, gz), ground.Top(target.X, target.Z)?.Work); return PNWorkOutcome.Refused; }
        var outcome = ground.Work(target.X, target.Z, packet);
        if (outcome == PNWorkOutcome.Worked) Worked++; else if (outcome == PNWorkOutcome.Broken) { Worked++; Dug++; }
        return outcome;
    }
    // TW5: a player takes a thing by hand. The host checks that they live and stand close enough and asks the guards; of two people who ask for one thing the first gets it, the other nothing (it is gone,
    // which their screen shows). What it gives goes into their bag.
    public bool PickUp(EveWorldContext world, long owner, int id)
    {
        if (!Session.HasAuthority || !IsEnabled(world) || !world.CanExecute) return false;
        var controller = PNGridWorldController.Find(world); var drops = PNDropService.Of(Session); if (controller == null || drops == null) return false;
        var body = Session.Entities.Snapshot(world).FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner); var stat = body == null ? null : body.GetComponent<PNStat>();
        if (stat == null || stat.IsDead) return false;
        var placed = controller.Placements.Get(id); var pickup = placed?.Definition.Settings.Pickup; if (pickup == null) return false;
        var at = body.transform.position - controller.Host.transform.position;
        if (controller.Placements.EdgeDistance(placed, at.x, at.z) > PNThingPickup.Range + PNThingPickup.RangeSlack) return false;
        var why = PNWorkGuards.Check(Session.Registry, world, controller.Placements, placed);
        if (why != null) { Refuse(owner, why, PNToolTarget.Thing(id), null); return false; }
        if (!controller.Placements.PickUp(id)) return false;
        PickedUp++;
        var area = placed.Area(controller.Data.CellSize);
        drops.Hand(world, owner, pickup.Loot ?? placed.Definition.Settings.Loot, placed.Definition.Id, new Vector3(area.X, 0, area.Z));
        return true;
    }
    private void Refuse(long owner, string code, PNToolTarget target, PNWorkDemand work)
    {
        Refused++; LastRefusal = code;
        bool again = said.TryGetValue(owner, out var last) && last.Code == code && last.Target.Equals(target) && clock - last.At < RepeatSeconds;
        said[owner] = (code, target, clock);
        if (again) return;
        // The kind of tool it wants travels with the reason; the screen names it (PNBagView.ReasonText).
        var needs = code == PNRefusalCodes.NeedsTool && work != null ? work.Types[0].ToString() : null;
        Reported++;
        if (needs != null && needs.Length <= PNRefusalLog.MaxArgText) PNRefusals.Report(Session, owner, Source, code, needs); else PNRefusals.Report(Session, owner, Source, code);
    }
}

// The base guard: a placed thing that holds items (a chest, a furnace, a machine with its part) is not taken apart, nor is what holds it up (Docs/ToolWorkPlan.md decisions 10 and 18).
public sealed class PNContentsWorkGuard : IPNWorkGuard
{
    public string Check(in PNWorkGuardQuery query)
    {
        var key = query.Thing.EffectiveKey; var containers = key == null || query.World == null ? null : PNContainerService.Of(query.World.Session)?.World;
        if (containers == null) return null;
        string owner = key + "@" + query.World.DefinitionId;
        foreach (var container in containers.All)
            if (container.Key.Owner == owner && container.Filled().Any()) return query.Falling ? PNRefusalCodes.HoldsUpItems : PNRefusalCodes.HoldsItems;
        return null;
    }
}
#endif
