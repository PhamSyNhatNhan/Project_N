using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Registers concrete game actions and operations, separate from Core contracts.
// VI: Đăng ký action và operation cụ thể của game, tách khỏi hợp đồng nền Core.
public class PNGameplayContentModule : EveIContentModule, EveIContentFinalizeModule, EveIContentReferenceValidator, EveIContentExtension
{
    // The look of the Hall and the Lobby (Docs/CameraSinglePathPlan.md C4): their shell scenes no longer carry a virtual camera, the world declares it. 45 degrees, 5.5 m, FOV 38, as the scene rigs were.
    private static readonly PNCameraViewLayer ShellView=new PNCameraViewLayer{Projection=PNCameraProjection.Perspective,FieldOfView=38f,Pitch=38f,Yaw=0f,Distance=6.5f};
    private readonly List<(EveId id,string owner,IReadOnlyCollection<string> dependencies)> motionReferences=new List<(EveId,string,IReadOnlyCollection<string>)>();
    public static readonly EveId LockMovementOperation = EveId.Parse("project_n:lock_movement");
    public static readonly EveId DamageAction = EveId.Parse("project_n:damage_action");
    public static readonly EveId WorkAction = EveId.Parse("project_n:work_action");
    public static readonly EveId LocomotionAction = EveId.Parse("project_n:locomotion_action");
    public static readonly EveId HealOperation = EveId.Parse("project_n:heal");
    public static readonly EveId ForcedMotionOperation = EveId.Parse("project_n:forced_motion");
    public static readonly EveId EveAttackEntry = EveId.Parse("project_n:eve_attack_entry");
    public static readonly EveId EveSkillEntry = EveId.Parse("project_n:eve_skill_entry");
    public static readonly EveId EveUltimateEntry = EveId.Parse("project_n:eve_ultimate_entry");
    public static readonly EveId EveBurstEntry = EveId.Parse("project_n:eve_burst_entry");

    public static readonly EveId SweepAction=EveId.Parse("project_n:eve_sweep_action");
    public static readonly EveId MotionAction=EveId.Parse("project_n:motion_action");
    public static readonly EveId PlayerDash=EveId.Parse("project_n:player_dash");
    public static readonly EveId EveDash=EveId.Parse("project_n:eve_dash");
    public static readonly EveId PlayerDashRecovery=EveId.Parse("project_n:player_dash_ready");

    public virtual void Register(EveRegistryHub hub)
    {
#if UNITY_5_3_OR_NEWER
        // A new content build starts without the previous build's mod prefabs (mods register theirs after the base modules).
        PNEntityPrefabs.ClearMods();
        var worlds=hub.GetOrCreate<PNWorldDefinition>();
        var transferParticipants=hub.GetOrCreate<PNWorldTransferParticipantDefinition>();
        transferParticipants.Register(new PNWorldTransferParticipantDefinition(EveId.Parse("project_n:world_gameplay"),typeof(PNWorldGameplayTransferParticipant),()=>new PNWorldGameplayTransferParticipant()));
        transferParticipants.RegisterBase(EveId.Parse("base:world_gameplay"),EveId.Parse("project_n:world_gameplay"),"project_n",compatible:(a,b)=>true);
        var stateProviders=hub.GetOrCreate<PNWorldStateDefinition>();
        stateProviders.Register(new PNWorldStateDefinition(EveId.Parse("project_n:actor_world_state"),1,8*1024*1024,typeof(PNActorWorldStateProvider),()=>new PNActorWorldStateProvider()));
        stateProviders.RegisterBase(EveId.Parse("base:actor_world_state"),EveId.Parse("project_n:actor_world_state"),"project_n",compatible:(a,b)=>a.Schema==b.Schema);
        // What a run keeps of a player between rooms (health ratio, dead flag); named by the run's transfer request, never by a world policy.
        stateProviders.Register(new PNWorldStateDefinition(PNRunActorStateProvider.Id,PNRunActorStateProvider.Schema,1024,typeof(PNRunActorStateProvider),()=>new PNRunActorStateProvider()));
        stateProviders.RegisterBase(EveId.Parse("base:run_actor_state"),PNRunActorStateProvider.Id,"project_n",compatible:(a,b)=>a.Schema==b.Schema);
        // The persistent world keys of the shared value store (G5): never named by a world policy, added to every world that has such a key (PNSharedWorldStateProvider.WorldProviders).
        stateProviders.Register(new PNWorldStateDefinition(PNSharedWorldStateProvider.Id,PNSharedWorldStateProvider.Schema,PNSharedLimits.BlockBytes,typeof(PNSharedWorldStateProvider),()=>new PNSharedWorldStateProvider()));
        // G13: the Hall and the Lobby are grid worlds (PNHallMaps); the scenes PNHall / PNLobby are only the shell (runtime, entry marker, camera).
        PNHallMaps.Register(hub);
        var hallDescriptor=PNHallMaps.HallDescriptor();var lobbyDescriptor=PNHallMaps.LobbyDescriptor();
        worlds.Register(new PNWorldDefinition(EveId.Parse("project_n:hall_world"),PNWorldDefinition.HashContent("project_n:hall_world/v2/"+hallDescriptor.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(hallDescriptor),
            new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature}),ShellView));
        worlds.RegisterBase(EveId.Parse("base:hall_world"),EveId.Parse("project_n:hall_world"),"project_n",compatible:(a,b)=>true);
        // The lobby exists only to gather a roguelite party; once everyone moved on, it is discarded.
        worlds.Register(new PNWorldDefinition(EveId.Parse("project_n:roguelite_lobby"),PNWorldDefinition.HashContent("project_n:roguelite_lobby/v2/"+lobbyDescriptor.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(lobbyDescriptor),
            new PNWorldPolicy(PNEmptyWorldPolicy.Discard,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature}),ShellView));
        worlds.RegisterBase(EveId.Parse("base:roguelite_lobby"),EveId.Parse("project_n:roguelite_lobby"),"project_n",compatible:(a,b)=>true);
        // A roguelite room map: one scene, a world of its own for every room played. Policy Continue (not Discard): a new room world is empty when it becomes ready and the team is only
        // transferred in afterwards, so an empty-world discard would remove it first; the run director unloads the room the team has left.
        // G10a: the room is grid data (PNRoomMaps), no longer a scene; the old scene PNRoomStarTest01 and the Recast path were removed in G14. The world has only the grid feature: a room world is not saved,
        // spawns nothing by itself and despawns nothing (the room director does the enemies).
        PNRoomMaps.Register(hub);
        var roomDescriptor=PNRoomMaps.Descriptor();
        worlds.Register(new PNWorldDefinition(EveId.Parse("project_n:map_star_room_01"),PNWorldDefinition.HashContent("project_n:map_star_room_01/v3/"+roomDescriptor.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(roomDescriptor),
            new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature,PNRunFeatures.RunWorld})));
        worlds.RegisterBase(EveId.Parse("base:map_star_room_01"),EveId.Parse("project_n:map_star_room_01"),"project_n",compatible:(a,b)=>true);
        // The Star Trial run's temporary room maps (combat arena, shop room, boss arena): grid data like the star room, the real maps replace them later by id.
        PNTrialMaps.Register(hub);
        foreach(var (worldName,trialMap) in new[]{("map_trial_arena",PNTrialMaps.ArenaMapId),("map_trial_shop",PNTrialMaps.ShopMapId),("map_trial_boss",PNTrialMaps.BossMapId)})
        {
            var trialDescriptor=PNTrialMaps.Descriptor(trialMap);var worldId=EveId.Parse("project_n:"+worldName);
            worlds.Register(new PNWorldDefinition(worldId,PNWorldDefinition.HashContent("project_n:"+worldName+"/v2/"+trialDescriptor.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(trialDescriptor),
                new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature,PNRunFeatures.RunWorld})));
            worlds.RegisterBase(EveId.Parse("base:"+worldName),worldId,"project_n",compatible:(a,b)=>true);
        }
        var modes=hub.GetOrCreate<PNModeDefinition>();
        hub.Lists().Register(new EveListDefinition(PNContentLists.Modes,typeof(PNModeDefinition)));
        var rogueliteListing=new PNModeListing("Roguelite","Vượt qua các căn phòng, một mình hoặc cùng bạn bè trong mạng LAN.",new[]{231,185,143},"UI/Gates/mode_roguelite",0,
            new[]{new PNModeStartOption("solo","Chơi đơn",PNModeStart.Offline),new PNModeStartOption("host","Tạo phòng LAN",PNModeStart.Host),new PNModeStartOption("join","Vào phòng LAN",PNModeStart.Join)});
        modes.Register(new PNModeDefinition(EveId.Parse("project_n:roguelite"),typeof(PNRoguelitePolicy),profile=>new PNRoguelitePolicy(profile),rogueliteListing));
        modes.RegisterBase(EveId.Parse("base:roguelite"),EveId.Parse("project_n:roguelite"),"project_n",compatible:(original,replacement)=>true);
        modes.Register(new PNModeDefinition(EveId.Parse("project_n:hall"),typeof(PNHallPolicy),profile=>new PNHallPolicy(profile)),EveShow.Nowhere);   // not a mode to pick
        modes.RegisterBase(EveId.Parse("base:hall"),EveId.Parse("project_n:hall"),"project_n",compatible:(original,replacement)=>true);
        var screens=hub.GetOrCreate<PNTransitionScreenDefinition>();
        screens.Register(new PNTransitionScreenDefinition(PNTransitionSelector.DefaultScreen,PNTransitionKind.UiToolkit,PNTransitionPayload.Default,typeof(PNUiToolkitTransitionScreen).FullName,payload=>new PNUiToolkitTransitionScreen(payload)));
        screens.RegisterBase(EveId.Parse("base:default_transition"),PNTransitionSelector.DefaultScreen,"project_n",compatible:(a,b)=>true);
        screens.Register(new PNTransitionScreenDefinition(EveId.Parse("project_n:no_transition"),PNTransitionKind.None,PNTransitionPayload.Default,"none",payload=>null));
        screens.RegisterBase(PNTransitionSelector.NoScreen,EveId.Parse("project_n:no_transition"),"project_n",compatible:(a,b)=>true);
#endif
        // The shared value store (G5): one block for the session and one for each world instance (a WorldObject target with the reserved slot), each bounded by the sync block size.
        hub.SyncStates().Register(new PNSyncStateDefinition(PNSharedStore.SessionState,1,PNSharedLimits.BlockBytes,PNSyncTargets.Session));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNSharedStore.WorldState,1,PNSharedLimits.BlockBytes,PNSyncTargets.WorldObject));
        PNGameSkillBindings.RegisterBehaviors(hub);
        PNRogueBuiltIn.Register(hub);
        PNBuffGameplayContent.Register(hub);
        PNInstances.Create(hub);
        PNPlaceableContent.Register(hub);
        PNItemPartContent.Register(hub);
        PNRoomPieceContent.Register(hub);
        PNForgeContent.Register(hub);
        PNAreaGameplayContent.Register(hub);
        PNBlastGameplayContent.Register(hub);
        PNProjectileGameplayContent.Register(hub);
        PNEntityGameplayContent.Register(hub);
        // Entrances and exits (Docs/EnemyEntranceExitPlan.md): theme Star. The numbers are the defaults; each character sets its own in body.entrance / body.exit.
        var entrances = hub.GetOrCreate<PNEntranceDefinition>(); hub.NameRegistry<PNEntranceDefinition>("entrances");
        entrances.Register(new PNEntranceDefinition(PNPresenceIds.FallingStar, new PNEntranceTiming(.6, .5, .5, .65), "A star falls; the body lies grey until the strings come down and attach, then it is pulled up."));
        entrances.RegisterBase(EveId.Parse("base:entrance.falling_star"), PNPresenceIds.FallingStar, "project_n", compatible: (a, b) => true);
        var exits = hub.GetOrCreate<PNExitDefinition>(); hub.NameRegistry<PNExitDefinition>("exits");
        exits.Register(new PNExitDefinition(PNPresenceIds.StarDust, new PNExitTiming(.4, .6, 1.0, .65), "The body greys, lies still, then dissolves into star dust."));
        exits.RegisterBase(EveId.Parse("base:exit.star_dust"), PNPresenceIds.StarDust, "project_n", compatible: (a, b) => true);
        PNSummonGameplayContent.Register(hub);
        PNGuraContent.Register(hub);
        PNHeldItemContent.Register(hub);
        PNEnemyGameplayContent.Register(hub);
        PNStarweaverCombatContent.Register(hub);
        PNStarkeeperCombatContent.Register(hub);
        PNStarchanterCombatContent.Register(hub);
        PNHeraldCombatContent.Register(hub);
        PNStarforgerCombatContent.Register(hub);
        PNStarreaperCombatContent.Register(hub);
#if UNITY_5_3_OR_NEWER
        PNAgentToolkitContent.Register(hub);
        // Interactables of the rooms: the sync block and command every interactable uses, and the room handlers (switch, gate, fountain, shop).
        hub.SyncStates().Register(new PNSyncStateDefinition(PNInteractable.State,1,PNInteractable.StateBytes,PNSyncTargets.WorldObject));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNRunStateSync.State,1,PNRunStateSync.StateBytes,PNSyncTargets.Session));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNRogueStateSync.State,1,PNRogueStateSync.StateBytes,PNSyncTargets.Session));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNRogueEntityView.State,1,PNRogueEntityView.StateBytes,PNSyncTargets.Entity));
        // What a player carries in a world that has Roguelite Buff (before the entity modules the factory added these to every player everywhere): the buff manager, the numbers block and the sync binding that block needs.
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:rogue_buff_player"),PNEntityModuleRoles.Player,null,new[]{PNRunFeatures.RogueBuff},new[]{typeof(PNSyncEntity),typeof(PNRogueEntityView),typeof(PNRogueBuffManager)}));
        // The owner's skill state (Abilities + view binding), sent only to the owner (Docs/SkillNetworkingAPlan.md S1).
        hub.SyncStates().Register(new PNSyncStateDefinition(PNSkillOwnerView.State,2,PNSkillOwnerView.StateBytes,PNSyncTargets.Entity,true));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNForcedMotionView.State,1,PNForcedMotionView.StateBytes,PNSyncTargets.Entity,true));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNSkillScaleState.State,1,PNSkillScaleState.StateBytes,PNSyncTargets.Entity));
        // Where an entity is in its entrance or exit (Docs/EnemyEntranceExitPlan.md 3.5): phase, numbers, time into the phase; written when the phase changes.
        hub.SyncStates().Register(new PNSyncStateDefinition(PNEntityPresence.State,1,PNEntityPresence.StateBytes,PNSyncTargets.Entity));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNSkillOwnerView.BaselineCommand,typeof(PNSkillOwnerBaselineHandler),()=>new PNSkillOwnerBaselineHandler(),32,PNSyncTargets.Entity));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNPresentationSync.State,1,PNPresentationSync.StateBytes,PNSyncTargets.Entity));
        // The owner's skill input and its answer (S2): a command from the owner's client, the cast result back to the owner only.
        hub.SyncStates().Register(new PNSyncStateDefinition(PNSkillRemoteInput.ResultState,1,PNSkillRemoteInput.ResultBytes,PNSyncTargets.Entity,true));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNSkillRemoteInput.Command,typeof(PNSkillInputCommandHandler),()=>new PNSkillInputCommandHandler(),PNSkillRemoteInput.CommandBytes,PNSyncTargets.Entity));
        // The hits a player's machine decided (S4, 4.4c, one command both ways since V4a: Dealt = my cast hit these, Taken = this object hit me) and its choices at decision points (S5): proposals the authority checks, never orders.
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNSkillRemoteInput.HitReportCommand,typeof(PNHitReportCommandHandler),()=>new PNHitReportCommandHandler(),PNSkillRemoteInput.HitReportCommandBytes,PNSyncTargets.Entity));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNSkillRemoteInput.DecisionCommand,typeof(PNSkillDecisionCommandHandler),()=>new PNSkillDecisionCommandHandler(),PNSkillRemoteInput.DecisionCommandBytes,PNSyncTargets.Entity));
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:skill_owner_player"),PNEntityModuleRoles.Player,null,new[]{PNRunFeatures.SkillSync},new[]{typeof(PNSyncEntity),typeof(PNSkillOwnerView),typeof(PNSkillRemoteInput),typeof(PNPresentationSync),typeof(PNSkillScaleState),typeof(PNForcedMotionView)}));
        // O7 (Docs/SpawnedObjectSyncPlan.md): the other machines see what an enemy casts, through the Action stream's views (PV8); the shared presentation clock and the scale block; no owner, input or hit channel.
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:skill_sync_enemy"),PNEntityModuleRoles.None,new[]{PNEntityGameplayContent.Enemy},new[]{PNRunFeatures.SkillSync},new[]{typeof(PNSyncEntity),typeof(PNPresentationSync),typeof(PNSkillScaleState)}));
        // The size factors of a summon (its live body_scale; it inherits its owner's tags): nothing else of it is synced here.
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:skill_scale_summon"),PNEntityModuleRoles.None,new[]{PNEntityGameplayContent.Summon},new[]{PNRunFeatures.SkillSync},new[]{typeof(PNSyncEntity),typeof(PNSkillScaleState)}));
        // The two things an enemy owes a room (G6), answered by the world's features instead of flags on the role: the clear marker the room director counts and the loot source.
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:room_clear_enemy"),PNEntityModuleRoles.None,new[]{PNEntityGameplayContent.Enemy},new[]{PNRunFeatures.RoomClear},new[]{typeof(PNRoomClearMarker)}));
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:loot_enemy"),PNEntityModuleRoles.None,new[]{PNEntityGameplayContent.Enemy},new[]{PNRunFeatures.Loot},new[]{typeof(PNLootSource)}));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNRogueCommandHandler.Command,typeof(PNRogueCommandHandler),()=>new PNRogueCommandHandler(),PNRogueCommandHandler.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNInteractable.Command,typeof(PNInteractCommandHandler),()=>new PNInteractCommandHandler(),PNInteractable.CommandBytes,PNSyncTargets.WorldObject));
        PNRoomInteractions.Register(hub);
        PNPlaceableContent.RegisterInteractable(hub);
        // Placing and breaking things in a grid world (Docs/SandboxPlan.md G3): both commands go to the world's grid object and the host decides.
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNGridCommands.Place,typeof(PNGridPlaceCommandHandler),()=>new PNGridPlaceCommandHandler(),PNGridCommands.CommandBytes,PNSyncTargets.WorldObject));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNGridCommands.Break,typeof(PNGridBreakCommandHandler),()=>new PNGridBreakCommandHandler(),PNGridCommands.CommandBytes,PNSyncTargets.WorldObject));
        // TW5 (Docs/ToolWorkPlan.md 4.3): taking a placed thing by hand; the same grid object, the host decides.
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNThingPickups.Command,typeof(PNThingPickupCommandHandler),()=>new PNThingPickupCommandHandler(),PNThingPickups.CommandBytes,PNSyncTargets.WorldObject));
        // Containers (Docs/ItemFoundationPlan.md IT2b): a client's moves, with the versions it saw; the test command is test content (RegisterTest).
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNContainerService.MoveCommand,typeof(PNContainerMoveCommandHandler),()=>new PNContainerMoveCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNDropIds.PickupCommand,typeof(PNDropPickupCommandHandler),()=>new PNDropPickupCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNDropIds.ThrowCommand,typeof(PNDropThrowCommandHandler),()=>new PNDropThrowCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNItemUseIds.UseCommand,typeof(PNItemUseCommandHandler),()=>new PNItemUseCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        // Why a player's command was refused (Docs/PlaceablePlan.md 3.13, PL5): the last refusals, to that player only, on every player body in a world with item use.
        hub.SyncStates().Register(new PNSyncStateDefinition(PNRefusalView.State,1,PNRefusalView.StateBytes,PNSyncTargets.Entity,true));
        hub.EntityModules().Register(new PNEntityModuleDefinition(EveId.Parse("project_n:refusals_player"),PNEntityModuleRoles.Player,null,new[]{PNItemUseIds.Feature},new[]{typeof(PNSyncEntity),typeof(PNRefusalView)}));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNHeldItemIds.SelectCommand,typeof(PNHeldItemSelectHandler),()=>new PNHeldItemSelectHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNItemUseIds.SortCommand,typeof(PNContainerSortCommandHandler),()=>new PNContainerSortCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNItemUseIds.CloseCommand,typeof(PNContainerCloseCommandHandler),()=>new PNContainerCloseCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        // Crafting (IT7): the craft command, what process stations work on (per world) and which containers each person has open (session).
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNCraftIds.CraftCommand,typeof(PNCraftCommandHandler),()=>new PNCraftCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNCraftIds.StationState,1,PNCraftService.StationStateBytes,PNSyncTargets.WorldObject));
        hub.SyncStates().Register(new PNSyncStateDefinition(PNCraftIds.OpenedState,1,PNCraftService.OpenedStateBytes,PNSyncTargets.Session));
        // Upgrading and socketing (IT8): both are commands the host checks.
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNForgeIds.UpgradeCommand,typeof(PNUpgradeCommandHandler),()=>new PNUpgradeCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNForgeIds.SocketCommand,typeof(PNSocketCommandHandler),()=>new PNSocketCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNCarryIds.PutDownCommand,typeof(PNCarryPutDownCommandHandler),()=>new PNCarryPutDownCommandHandler(),PNSyncLimits.CommandBytes,PNSyncTargets.Session));
#endif
        PNShaderWarmupContent.Register(hub);
        PNPrewarmContent.Register(hub);
        motionReferences.Clear();
        // Activation identities are not action profiles and do not duplicate their tuning.
        foreach (var entry in new[] { EveAttackEntry, EveSkillEntry, EveUltimateEntry, EveBurstEntry })
        {
            string category = entry == EveAttackEntry ? "attack" : entry == EveSkillEntry ? "skill" : entry == EveUltimateEntry ? "ultimate" : "burst";
            hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(entry, new JObject { ["categoryIds"] = new JArray("base:" + category), ["affectedByAttackSpeed"] = entry == EveAttackEntry }));
        }
        hub.Actions().Register(new PNSkillActionDefinition(DamageAction, typeof(PNDamageAction), ValidateEffectAction, PNSkillContextRequirements.Targets).NoView());
        // One swing of a held tool (Docs/ToolWorkPlan.md TW2; its picture TW3).
        var toolSwing = new PNSkillActionDefinition(PNToolIds.Action, typeof(PNToolSwingAction), ValidateEffectAction, PNSkillContextRequirements.Direction);
#if UNITY_5_3_OR_NEWER
        toolSwing.WithView(PNToolSwingView.Create);
#else
        toolSwing.NoView();
#endif
        hub.Actions().Register(toolSwing);
#if UNITY_5_3_OR_NEWER
        hub.WorkGuards().Register(new PNWorkGuardDefinition(PNWorkGuards.Contents, new PNContentsWorkGuard(), "A thing that holds items is not taken apart, nor is what holds it up."));
        // Work on placed things of a grid world (Docs/SandboxPlan.md): the registered way for a skill to bring things down. Not wired into any existing skill.
        hub.Actions().Register(new PNSkillActionDefinition(WorkAction, typeof(PNWorkAction), ValidateEffectAction, PNSkillContextRequirements.Position).NoView());
        // Puts a locomotion on the skill body for a while (Docs/SandboxPlan.md G12): the registered way for a skill to fly or cross a hole. Not wired into any existing skill.
        hub.Actions().Register(new PNSkillActionDefinition(LocomotionAction, typeof(PNLocomotionAction), ValidateEffectAction, PNSkillContextRequirements.None).NoView());
#endif
        var sweep = new PNSkillActionDefinition(SweepAction, typeof(EveSweepAction), ValidateEffectAction, PNSkillContextRequirements.Direction).WithDriverProgress();
#if UNITY_5_3_OR_NEWER
        sweep.WithView(EveSweepVisual.CreateView,PNContentIds.MeleeScale); // PV5: one view for Authority, Predicted and Observed
#endif
        hub.Actions().Register(sweep);
        // Looks (Docs/ObservedViewPlan.md PV3): pictures that logic only names; the engine draws them on every machine.
        var looks = hub.GetOrCreate<PNLookDefinition>();
        looks.Register(new PNLookDefinition(PNGuraCoatLooks.Id, PNGuraCoatLooks.Create)); // named by Gura's `stateEffects`, so every build knows the ID
        looks.Register(new PNLookDefinition(PNGuraBurstEyeLooks.Id, PNGuraBurstEyeLooks.Create));
        looks.Register(new PNLookDefinition(PNHeldItemContent.SlashLook, PNHeldItemContent.CreateSlash)); // named by the data of a held weapon's strike
#if UNITY_5_3_OR_NEWER
        looks.Register(new PNLookDefinition(EveBurstLook.Id, EveBurstLook.Create));
        looks.Register(new PNLookDefinition(EveMotionTrailLook.Id, EveMotionTrailLook.Create));
#endif
        foreach (var look in looks.Snapshot().Values)
            if (look.Id.Namespace == "project_n")
                looks.RegisterBase(new EveId("base", look.Id.Path), look.Id, "project_n", compatible: (original, replacement) => true);
        hub.Actions().Register(new PNSkillActionDefinition(MotionAction,typeof(PNMotionAction), ValidateEffectAction, PNSkillContextRequirements.Direction).NoView());
        hub.Actions().Register(new PNSkillActionDefinition(EveId.Parse("project_n:buff_action"), typeof(PNBuffAction), ValidateEffectAction, PNSkillContextRequirements.None,
            (data, context) => { var obj = PNBuffContentBatch.Object(data); context.Require<PNSkillOperationDefinition>(obj["operationId"], "operationId"); context.Registry.Operations().Get(context.Read(obj["operationId"], "operationId")).ValidateReferences(obj["data"], context); }).NoView());
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(PlayerDash,JObject.Parse(@"{
          'categoryIds':['base:dash'],'affectedByAttackSpeed':false,
          'skill': {'recoveryId':'project_n:player_dash_ready',
            'abilities':[{'id':'project_n:player_dash_ready','kind':'Cooldown','showInUI':true,'iconPath':'','displayOrder':0,'maximum':3,'initialAmount':3,
              'cooldown':5,'recovery':'PerStack','autoRecover':true,'applyCooldownReduction':true,'clock':'Game'}]},
          'action': {'id':'base:motion_action','start':{},'perform':{'distance':1.5,'duration':0.16,'ignoreEntities':true,'permissionId':'base:motion_voluntary'},'exit':{},'cancel':{}}
        }")));
        // The shared "use an item" cast of every player (ItemFoundationPlan IT4): no action and no category, so only SkillAll and its own id can lock it.
        hub.GetOrCreate<EveSkillDefinition>().Register(new EveSkillDefinition(PNPlayerSkill.ItemUseSkillId, new JObject { ["categoryIds"] = new JArray(), ["affectedByAttackSpeed"] = false }));
        var operations = hub.GetOrCreate<PNSkillOperationDefinition>();
        operations.Register(new PNSkillOperationDefinition(EveId.Parse("project_n:apply_buff"), typeof(PNApplyBuffOperation), (data, content) => { PNApplyBuffOperation.Validate(data, content); }, PNSkillContextRequirements.Targets,
            (data, context) => context.Require<PNBuffDefinition>(PNBuffContentBatch.Object(data)["buffId"], "buffId"), sourceIndependent: true));
        operations.Register(new PNSkillOperationDefinition(EveId.Parse("project_n:remove_buff"), typeof(PNRemoveBuffOperation), (data, content) => { PNRemoveBuffOperation.Validate(data, content); }, PNSkillContextRequirements.None,
            (data, context) => context.Require<PNBuffDefinition>(PNBuffContentBatch.Object(data)["buffId"], "buffId"), sourceIndependent: true));
        operations.Register(new PNSkillOperationDefinition(EveId.Parse("project_n:bypass_remove_buff"), typeof(PNBypassRemoveBuffOperation), (data, content) => { PNRemoveBuffOperation.Validate(data, content); }, PNSkillContextRequirements.None,
            (data, context) => context.Require<PNBuffDefinition>(PNBuffContentBatch.Object(data)["buffId"], "buffId"), sourceIndependent: true));
        operations.Register(new PNSkillOperationDefinition(EveId.Parse("project_n:trigger_buff"), typeof(PNTriggerBuffOperation), (data, content) => { PNTriggerBuffOperation.Validate(data, content); }, PNSkillContextRequirements.None,
            (data, context) => context.Require<PNBuffDefinition>(PNBuffContentBatch.Object(data)["buffId"], "buffId"), sourceIndependent: true));
        operations.Register(new PNSkillOperationDefinition(EveId.Parse("project_n:change_buff_stacks"), typeof(PNChangeBuffStacksOperation), (data, content) => { PNTriggerBuffOperation.Validate(data, content, true); }, PNSkillContextRequirements.None,
            (data, context) => context.Require<PNBuffDefinition>(PNBuffContentBatch.Object(data)["buffId"], "buffId"), sourceIndependent: true));
        operations.Register(new PNSkillOperationDefinition(LockMovementOperation, typeof(PNLockMovementOperation)));
        // Ability hold (Docs/AbilityHoldPlan.md): chosen parts of the caster's Ability clocks stand still while it runs.
        operations.Register(new PNSkillOperationDefinition(PNHoldAbilityOperation.Id, typeof(PNHoldAbilityOperation), (data, content) => { PNHoldAbilityOperation.Parse(data); }));
        operations.Register(new PNSkillOperationDefinition(HealOperation, typeof(PNHealOperation), (data, content) => PNHealSettings.Parse(data).ValidateContent(content)));
        // Body motion (Docs/BodyMotionPlan.md M4): the host moves the bodies a skill hit; the strength goes through the crowd_control tag.
        operations.Register(new PNSkillOperationDefinition(ForcedMotionOperation, typeof(PNForcedMotionOperation), (data, content) => PNForcedMotionSettings.Parse(data), PNSkillContextRequirements.Targets));
        foreach (var definition in hub.Actions().Snapshot().Values)
            if (definition.Id.Namespace == "project_n")
                hub.Actions().RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n",
                    compatible: (original, replacement) => original.ImplementationType.IsAssignableFrom(replacement.ImplementationType));
        foreach (var definition in operations.Snapshot().Values)
            if (definition.Id.Namespace == "project_n")
                operations.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n",
                    compatible: (original, replacement) => original.ImplementationType.IsAssignableFrom(replacement.ImplementationType));
    }

    // The game's test content in code (Docs/ContentStageInventory.md 1.3): the trial worlds with their maps, and the command that hands out items. Absent from a game people play.
    public virtual void RegisterTest(EveRegistryHub hub)
    {
#if UNITY_5_3_OR_NEWER
        var worlds=hub.GetOrCreate<PNWorldDefinition>();
        // G14: the developers' test arena is a grid world (PNArenaMaps); the scene ErMode becomes its shell.
        PNArenaMaps.Register(hub);
        var arenaDescriptor=PNArenaMaps.Descriptor();
        worlds.Register(new PNWorldDefinition(EveId.Parse("project_n:test_arena"),PNWorldDefinition.HashContent("project_n:test_arena/v1/"+arenaDescriptor.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(arenaDescriptor),
            new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature,PNRunFeatures.RunWorld}),ShellView));
        worlds.RegisterBase(EveId.Parse("base:test_arena"),EveId.Parse("project_n:test_arena"),"project_n",compatible:(a,b)=>true);
#if UNITY_EDITOR
        // The map tool's play test (editor only, while one is asked for): the open map as the world project_n:map_playtest.
        PNMapPlaytest.Register(hub,worlds,ShellView);
#endif
        PNRoomMaps.RegisterTest(hub);
        PNTestCopyShotBehavior.Register(hub);
        // The test_star room (PlaceablePlan PL11): a trial world beside the real star room, with scattered floating decor and petals; the real room is untouched.
        {
            var testStar=PNRoomMaps.TestStarDescriptor();var testStarId=EveId.Parse(PNRoomMaps.TestStarWorldId);
            worlds.Register(new PNWorldDefinition(testStarId,PNWorldDefinition.HashContent(PNRoomMaps.TestStarWorldId+"/v2/"+testStar.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(testStar),
                new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature,PNRunFeatures.RunWorld})));
            worlds.RegisterBase(EveId.Parse("base:map_test_star_room"),testStarId,"project_n",compatible:(a,b)=>true);
        }
        worlds.Register(new PNWorldDefinition(EveId.Parse("project_n:generated_world"),PNWorldDefinition.HashContent("project_n:generated_world/v1/empty-main"),typeof(PNGeneratedWorldProvider),()=>new PNGeneratedWorldProvider()));
        worlds.RegisterBase(EveId.Parse("base:generated_world"),EveId.Parse("project_n:generated_world"),"project_n",compatible:(a,b)=>true);
        // Grid worlds built from cell data (Docs/SandboxPlan.md G1/G2): test worlds with a built-in map. Policy Continue, and the grid_world feature.
        foreach(var (worldId,mapId,width,depth) in new[]{(PNGridIds.SandboxTestFlat,PNGridIds.FlatMap,64,64),(PNGridIds.SandboxTestMaze,PNGridIds.TestMazeMap,96,64)})
        {
            var gridDescriptor=new PNGridWorldDescriptor(width,depth,.5f,mapId.ToString(),1);
            worlds.Register(new PNWorldDefinition(worldId,PNWorldDefinition.HashContent(worldId+"/v1/"+gridDescriptor.ToJson().ToString(Newtonsoft.Json.Formatting.None)),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(gridDescriptor),
                new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature,PNDespawnIds.Feature,PNGridSaveIds.Feature,PNSpawnerIds.Feature,PNRunFeatures.Loot,PNDropIds.Feature,PNDropIds.SavedFeature,PNItemUseIds.Feature,PNItemUseIds.BuildFeature,PNCarryIds.Feature,PNHeldItemIds.SandboxControls,PNToolIds.Feature,PNRunFeatures.SkillSync})));
        }
        // Check-only world (Docs/SandboxPlan.md "Đóng nền chung"): 1024 x 1024 cells of noise, registered only when the Player is started with `--pn-grid-large=<folder>`, `--pn-floor-coop=<folder>` or `--pn-phone-map=<folder>` (which also gets 768 m, 1 km and an empty 5 km), so ordinary content and the RulesVersion stay as they are.
        if(Environment.GetCommandLineArgs().Any(a=>a.StartsWith("--pn-grid-large=",StringComparison.Ordinal)||a.StartsWith("--pn-floor-coop=",StringComparison.Ordinal)||a.StartsWith("--pn-phone-map=",StringComparison.Ordinal)))
        {
            const string largeMap="check:large_noise";
            hub.GridMaps().Register(PNGridMapDefinition.Generate(hub,largeMap,JArray.Parse("[{\"step\":\"project_n:noise_ground\",\"ground\":\"project_n:grass\",\"threshold\":0},{\"step\":\"project_n:noise_ground\",\"ground\":\"project_n:sand\",\"scale\":6,\"threshold\":0.5}]")));
            var largeDescriptor=new PNGridWorldDescriptor(1024,1024,.5f,largeMap,7);
            var largeId=EveId.Parse("project_n:check_large_grid");
            worlds.Register(new PNWorldDefinition(largeId,PNWorldDefinition.HashContent("project_n:check_large_grid/v1"),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(largeDescriptor),
                new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),Environment.GetCommandLineArgs().Any(a=>a.StartsWith("--pn-floor-coop=",StringComparison.Ordinal))?new[]{PNGridIds.GridWorldFeature,PNRunFeatures.SkillSync}:new[]{PNGridIds.GridWorldFeature})));
            if(Environment.GetCommandLineArgs().Any(a=>a.StartsWith("--pn-phone-map=",StringComparison.Ordinal)))
            {
                const string emptyMap="check:empty";hub.GridMaps().Register(PNGridMapDefinition.Generate(hub,emptyMap,new JArray()));
                foreach(var (name,cells,map) in new[]{("768",1536,largeMap),("1km",2048,largeMap),("5km",PNGridWorldLimits.MaxCells,emptyMap)})
                {
                    var descriptor=new PNGridWorldDescriptor(cells,cells,.5f,map,7);var id=EveId.Parse("project_n:check_large_grid_"+name);
                    worlds.Register(new PNWorldDefinition(id,PNWorldDefinition.HashContent(id+"/v1"),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(descriptor),new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature})));
                }
            }
            // the floor check throws the players about, which travels with the skill sync
        }
        // Check-only world of `--pn-map-measure=<folder>` (PNMapMeasureCoopChecks, Docs/WorldNavigationPlan.md WN6): noise ground, lakes and `--pn-map-things=` things on `--pn-map-cells=` cells a side, with what a sandbox world can do. Every machine of a room is given the same numbers.
        if(Environment.GetCommandLineArgs().Any(a=>a.StartsWith("--pn-map-measure=",StringComparison.Ordinal)))
        {
            int Of(string flag,int otherwise)=>int.TryParse(Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith(flag,StringComparison.Ordinal))?.Substring(flag.Length),out int n)?n:otherwise;
            int cells=Of("--pn-map-cells=",1024),things=Of("--pn-map-things=",6000);const string map="check:measure";double area=cells*.5*cells*.5;
            var steps=JArray.Parse("[{\"step\":\"project_n:noise_ground\",\"ground\":\"project_n:grass\",\"threshold\":0},{\"step\":\"project_n:noise_ground\",\"ground\":\"project_n:sand\",\"scale\":6,\"threshold\":0.5},{\"step\":\"project_n:noise_ground\",\"ground\":\"project_n:water\",\"scale\":24,\"threshold\":0.68}]");
            steps.Add(new JObject{["step"]="project_n:scatter",["things"]=new JArray(new[]{"pebble_pick","twig","chair","frame","candle","berry_bush","bare_bush"}.Select(x=>"project_n:placeable_test_"+x)),["weights"]=new JArray(3,3,1,1,1,1,1),["density"]=Math.Min(100,things*1.6*100/area)});
            hub.GridMaps().Register(PNGridMapDefinition.Generate(hub,map,steps));
            var descriptor=new PNGridWorldDescriptor(cells,cells,.5f,map,7);var id=EveId.Parse("project_n:check_measure_grid");
            worlds.Register(new PNWorldDefinition(id,PNWorldDefinition.HashContent(id+"/v1/"+cells+"/"+things),typeof(PNGridWorldProvider),()=>new PNGridWorldProvider(descriptor),
                new PNWorldPolicy(PNEmptyWorldPolicy.Continue,null,null,null,default(EveId),new[]{PNGridIds.GridWorldFeature,PNDespawnIds.Feature,PNGridSaveIds.Feature,PNSpawnerIds.Feature,PNRunFeatures.Loot,PNDropIds.Feature,PNDropIds.SavedFeature,PNItemUseIds.Feature,PNItemUseIds.BuildFeature,PNCarryIds.Feature,PNHeldItemIds.SandboxControls,PNToolIds.Feature,PNRunFeatures.SkillSync})));
        }
        // Gives items, opens chests and sends stacks for the checks (PNContainerService.RunTest).
        hub.SyncCommands().Register(new PNSyncCommandDefinition(PNContainerService.TestCommand,typeof(PNContainerTestCommandHandler),()=>new PNContainerTestCommandHandler(),PNContainerService.TestCommandBytes,PNSyncTargets.Session));
#endif
    }

    public virtual void FinalizeContent(EveRegistryHub hub)
    {
        PNGameSkillBindings.Register(hub);
        PNSummonGameplayContent.RegisterBindings(hub);
        PNGuraContent.RegisterBindings(hub);
        PNPlaceableContent.RegisterGroundSamples(hub);
        PNPlaceableContent.RegisterLootSamples(hub);
        foreach(var behavior in hub.Get<PNSkillBehaviorDefinition>().Snapshot().Values.Where(x=>x.Id.Namespace=="project_n"))
            hub.Get<PNSkillBehaviorDefinition>().RegisterBase(new EveId("base",behavior.Id.Path),behavior.Id,"project_n",compatible:(original,replacement)=>true);
        foreach(var profile in hub.Get<PNSkillBindingProfile>().Snapshot().Values.Where(x=>x.Id.Namespace=="project_n"))
            hub.Get<PNSkillBindingProfile>().RegisterBase(new EveId("base",profile.Id.Path),profile.Id,"project_n",compatible:(original,replacement)=>true);
        foreach (var definition in hub.Buffs().Snapshot().Values)
            if (definition.Id.Namespace == "project_n" && !hub.Buffs().BindingSnapshot().Any(x => x.Identity == definition.Id))
                hub.Buffs().RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n", compatible: (original, replacement) => true);
        foreach (var definition in hub.Characters.Snapshot().Values)
            if (definition.Id.Namespace == "project_n")
                hub.Characters.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n");
        foreach (var definition in hub.Skills.Snapshot().Values)
            if (definition.Id.Namespace == "project_n")
                hub.Skills.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n",
                    compatible:definition.Id==PlayerDash?(Func<EveSkillDefinition,EveSkillDefinition,bool>)CompatiblePlayerDash:null);
    }

    private static bool CompatiblePlayerDash(EveSkillDefinition original,EveSkillDefinition replacement)
    {
        try
        {
            var data=PNSkillData.Parse(replacement.Data);
            var settings=PNPlayerDashSettings.Parse(data);
            var abilities=PNAbilityDefinition.Parse(((JObject)data.Skill)["abilities"].ToString());
            return data.Action.Id==PNSkillData.Parse(original.Data).Action.Id &&
                abilities.Count(x=>x.Id==settings.RecoveryId && x.Kind==PNAbilityKind.Cooldown)==1;
        }
        catch(Exception error) when(error is FormatException || error is ArgumentException || error is NullReferenceException){return false;}
    }

    // EN: Validate recognized Core envelopes against the selected action before publishing a session.
    internal static void ValidateEffectAction(PNSkillActionData data, EveRegistryHub hub)
    {
        var implementation = hub.Actions().Get(data.Id).ImplementationType;
        if (typeof(PNBuffAction).IsAssignableFrom(implementation)) PNBuffAction.Validate(data.Perform, hub);
        else if (typeof(PNToolSwingAction).IsAssignableFrom(implementation)) PNToolSwingAction.Validate(data, hub);
#if UNITY_5_3_OR_NEWER
        else if (typeof(PNAreaAction).IsAssignableFrom(implementation)) PNAreaAction.Validate(data.Perform, hub);
        else if (typeof(PNProjectileAction).IsAssignableFrom(implementation)) PNProjectileAction.Validate(data.Perform, hub);
        else if (typeof(PNWorkAction).IsAssignableFrom(implementation)) PNWorkAction.Validate(data.Perform, hub);
        else if (typeof(PNLocomotionAction).IsAssignableFrom(implementation)) PNLocomotionAction.Validate(data.Perform, hub);
#endif
        else if (typeof(PNMotionAction).IsAssignableFrom(implementation)) hub.ControlPermissions().Get(PNMotionSettings.Parse(data.Perform).PermissionId);
        else if (typeof(EveSweepAction).IsAssignableFrom(implementation))
        { EveSweepSettings.Parse(data.Perform).Values.ValidateStats(hub); new PNStatSet(hub).ResolveDamageType(data.PerformTags); }
        else if (typeof(PNDamageAction).IsAssignableFrom(implementation))
        { PNSkillValues.Parse((data.Perform as JObject)?["value"]).ValidateStats(hub); PNDamage.ParseIFrameDuration(data.Perform as JObject); new PNStatSet(hub).ResolveDamageType(data.PerformTags); }
    }

    // VI: Kiểm tra khung Core được nhận diện với action đã chọn trước khi công bố phiên.
    public virtual void ValidateContent(EveRegistryHub hub)
    {
        PNRogueValidation.Validate(hub);
        PNEntityModuleValidation.Validate(hub);
        // Work, loot, becomes, pickup and tools (Docs/ToolWorkPlan.md TW1), over code and JSON content alike.
        PNHarvest.Validate(hub);
#if UNITY_5_3_OR_NEWER
        PNModeCatalog.Validate(hub);
        // A control layout's button sends a registered command to the session (IT6).
        foreach(var layout in hub.ControlLayouts().Snapshot().Values)
            foreach(var button in layout.Buttons)
                if(!hub.SyncCommands().TryGet(button.Command,out var sent)||(sent.Targets&PNSyncTargets.Session)==0)throw new FormatException("Control layout "+layout.Id+" sends "+button.Command+", which is not a session command.");
        PNEntityPrefabReferences.Validate(hub, PNEntityPrefabs.Source);
        foreach(var world in hub.Get<PNWorldDefinition>().Snapshot().Values)
        {
            foreach(var id in world.Policy.TransferParticipants)hub.Get<PNWorldTransferParticipantDefinition>().Get(id);
            foreach(var id in world.Policy.ActorStateProviders.Concat(world.Policy.WorldStateProviders))hub.Get<PNWorldStateDefinition>().Get(id);
            foreach(var id in world.Policy.Features)if(!hub.Get<PNWorldFeatureDefinition>().TryGet(id,out _))throw new FormatException("World "+world.Id+" has unregistered feature "+id+".");
        }
        // A room names the map it is played on: the world must be registered, and a grid map must have every point and spawn group the room names (another kind of world is asked when the room is entered).
        foreach(var room in hub.RogueliteRooms().Snapshot().Values)
        {
            if(!hub.Get<PNWorldDefinition>().TryGet(room.World,out var played))throw new FormatException("Room "+room.Id+" uses unknown world "+room.World+".");
            foreach(var thing in room.Things)if(!hub.Instances().TryGetKind<PNPlaceableDefinition>(thing.Placeable,out _))throw new FormatException("Room "+room.Id+" things: unknown placeable "+thing.Placeable+".");
            var map=played.Create() is PNGridWorldProvider provider?PNGridMaps.Find(hub,provider.DefaultDescriptor.Map)?.Meta:null;
            if(map==null)continue;
            foreach(var point in room.PointsUsed().Concat(room.Waves.SelectMany(w=>w.Spawns).Select(s=>s.Group)))
                if(map.Groups.All(g=>g.Name!=point))throw new FormatException("Room "+room.Id+" names '"+point+"', which the map of "+room.World+" does not have.");
        }
#endif
        foreach (var action in hub.Actions().Snapshot().Values)
        {
#if UNITY_5_3_OR_NEWER
            // A view is Unity-only code, so the declaration is required where views exist (the standalone smoke build has none to declare).
            PNActionViewPolicy.ValidateDeclaration(action, PNActionViewPolicy.DeclarationRequired);
#endif
            if (action.PresentationScaleTag.HasValue) hub.Get<PNTagDefinition>().Get(action.PresentationScaleTag.Value);
        }
#if UNITY_5_3_OR_NEWER
        PNSkillScaleState.SelectFactors(hub);
#endif
        PNSkillBindingContent.Validate(hub);
        PNPetSettings.ValidateAll(hub);
        PNStarreaperCombatContent.ValidateCharacters(hub);
        PNStarforgerCombatContent.ValidateCharacters(hub);
        foreach (var category in hub.SkillCategories().Snapshot().Values) category.Validate(hub);
        foreach (var definition in hub.Buffs().Snapshot().Values) definition.Validate(hub);
        foreach (var definition in hub.Instances().Snapshot().Values) definition.Validate(hub);
        foreach(var reference in motionReferences)ValidateReference(reference.id,hub.Skills,reference.owner,reference.dependencies);
        foreach (var definition in hub.Skills.Snapshot().Values)
        {
            if (!(definition.Data is JObject root)) continue;
            if (root["categoryIds"] != null || root["affectedByAttackSpeed"] != null || root["effects"] != null || root["requires"] != null) PNSkillMetadata.Parse(root, hub);
            if (!(root["action"] is JObject)) continue;
            var data = PNSkillData.Parse(root);
            var action = hub.Actions().Get(data.Action.Id);
            if (typeof(PNBuffAction).IsAssignableFrom(action.ImplementationType)) PNBuffAction.Validate(data.Action.Perform, hub);
#if UNITY_5_3_OR_NEWER
            if (typeof(PNAreaAction).IsAssignableFrom(action.ImplementationType)) PNAreaAction.Validate(data.Action.Perform, hub);
            else if (typeof(PNProjectileAction).IsAssignableFrom(action.ImplementationType)) PNProjectileAction.Validate(data.Action.Perform, hub);
            else if (typeof(PNSummonAction).IsAssignableFrom(action.ImplementationType)) PNSummonAction.Validate(data.Action.Perform, hub);
#endif
            data.Action.ValidateTags(hub);
            var metadata = data.Skill as JObject;
            if (metadata?["abilities"] != null) PNAbilityDefinition.Parse(metadata["abilities"].ToString());
            if (metadata?["stateEffects"] != null)
            {
                // G2c: state-bound effects. Each state must be one of the skill's own Abilities; modifiers and Buffs must resolve.
                var declared = new HashSet<EveId>();
                if (metadata["abilities"] is JArray owned) foreach (var item in owned) if (item?["id"]?.Type == JTokenType.String) declared.Add(EveId.Parse(item["id"].Value<string>()));
                foreach (var effect in PNStateEffectData.ParseAll(metadata["stateEffects"]))
                {
                    if (metadata["abilities"] != null && !declared.Contains(effect.State)) throw new FormatException("stateEffects names an Ability the skill does not declare: " + effect.State);
                    effect.Validate(hub);
                }
            }
            if (metadata?["tuning"] != null && definition.Id == EveId.Parse("project_n:eve_moveset"))
            {
                var moveset=EveMovesetSettings.Parse(metadata["tuning"]);
                PNSkillData Motion(EveId id)
                {
                    var selected=PNSkillData.Parse(hub.Skills.GetEffective(id).Data);
                    if(!typeof(PNMotionAction).IsAssignableFrom(hub.Actions().Get(selected.Action.Id).ImplementationType))throw new FormatException("Eve motion profile requires a motion-compatible action: "+id);
                    return selected;
                }
                moveset.ResolveMotionProfiles(Motion,PNPlayerDashSettings.Parse(Motion(EveId.Parse("base:eve_dash"))).Motion);
            }
            if(typeof(PNMotionAction).IsAssignableFrom(action.ImplementationType)) hub.ControlPermissions().Get(PNMotionSettings.Parse(data.Action.Perform).PermissionId);
            if(metadata?["recoveryId"]!=null)PNPlayerDashSettings.Parse(data);
            if (typeof(EveSweepAction).IsAssignableFrom(action.ImplementationType))
            {
                var sweep = EveSweepSettings.Parse(data.Action.Perform);
                sweep.Values.ValidateStats(hub);
                new PNStatSet(hub).ResolveDamageType(data.Action.PerformTags);
            }
            if (typeof(PNDamageAction).IsAssignableFrom(action.ImplementationType))
            {
                PNDamage.ParseIFrameDuration(data.Action.Perform as JObject);
                var values = PNSkillValues.Parse((data.Action.Perform as JObject)?["value"]);
                values.ValidateStats(hub);
            }
        }
    }

    public EveIContentExtensionBatch PrepareExtensions(IReadOnlyList<EveContentExtensionDocument> documents, EveRegistryHub hub, IReadOnlyList<EveIIdentified> pendingDefinitions) => new PNBuffContentBatch(documents, hub, pendingDefinitions);
    public string ExtensionKey => "project_n";

    public virtual void ValidateReferences(EveId skillId, object payload, string contentNamespace,
        IReadOnlyCollection<string> dependencies, EveRegistryHub hub)
    {
        if (!(payload is JObject root)) return;
        foreach (var category in PNSkillEffect.Ids(root["categoryIds"])) ValidateReference(category, hub.SkillCategories(), contentNamespace, dependencies);
        ValidateEffectReferences(root["effects"], hub, contentNamespace, dependencies);
        if (!(root["action"] is JObject)) return;
        var data = PNSkillData.Parse(root);
        ValidateReference(data.Action.Id, hub.Actions(), contentNamespace, dependencies);
        foreach (var id in data.Action.StartTags.Concat(data.Action.PerformTags).Concat(data.Action.ExitTags).Concat(data.Action.CancelTags))
            ValidateReference(id, hub.Tags(), contentNamespace, dependencies);
        var tuning=(data.Skill as JObject)?["tuning"] as JObject;
        foreach(var key in new[]{"skillMotion","empoweredMotion","repeatMotion","ultimateMotion","retreatMotion"})
            if(tuning?[key]?.Type==JTokenType.String)motionReferences.Add((EveId.Parse(tuning[key].Value<string>()),contentNamespace,dependencies));
        if ((data.Skill as JObject)?["stateEffects"] is JArray stateEffects)
            foreach (var effect in stateEffects)
            {
                if (effect?["buffs"] is JArray effectBuffs)
                    foreach (var buff in effectBuffs) if (buff.Type == JTokenType.String) ValidateReference(EveId.Parse(buff.Value<string>()), hub.Buffs(), contentNamespace, dependencies);
                foreach (var look in effect?["look"] is JArray effectLooks ? (IEnumerable<JToken>)effectLooks : new[] { effect?["look"] })
                    if (look?.Type == JTokenType.String) ValidateReference(EveId.Parse(look.Value<string>()), hub.Get<PNLookDefinition>(), contentNamespace, dependencies);
            }
        foreach (var phasePayload in new[] { data.Action.Start, data.Action.Perform, data.Action.Exit, data.Action.Cancel })
        {
            var operation = (phasePayload as JObject)?["operationId"];
            if (operation?.Type == JTokenType.String)
            {
                ValidateReference(EveId.Parse(operation.Value<string>()), hub.Operations(), contentNamespace, dependencies);
                var buffId = (phasePayload as JObject)?["data"]?["buffId"];
                if (buffId?.Type == JTokenType.String) ValidateReference(EveId.Parse(buffId.Value<string>()), hub.Buffs(), contentNamespace, dependencies);
                var areaId = (phasePayload as JObject)?["data"]?["areaId"];
                if (areaId?.Type == JTokenType.String) ValidateReference(EveId.Parse(areaId.Value<string>()), hub.Instances(), contentNamespace, dependencies);
                var projectileId = (phasePayload as JObject)?["data"]?["projectileId"];
                if (projectileId?.Type == JTokenType.String) ValidateReference(EveId.Parse(projectileId.Value<string>()), hub.Instances(), contentNamespace, dependencies);
            }
            if ((phasePayload as JObject)?["permissionId"]?.Type == JTokenType.String)
                ValidateReference(EveId.Parse(phasePayload["permissionId"].Value<string>()), hub.ControlPermissions(), contentNamespace, dependencies);
            var value = (phasePayload as JObject)?["value"];
            if (value == null) continue;
            var components = value is JArray array ? (System.Collections.Generic.IEnumerable<JToken>)array : new[] { value };
            foreach (var component in components)
                if ((component as JObject)?["statId"]?.Type == JTokenType.String)
                    ValidateReference(EveId.Parse(component["statId"].Value<string>()), hub.Stats, contentNamespace, dependencies);
        }
    }

    private static void ValidateReference<T>(EveId id, EveRegistry<T> registry, string contentNamespace,
        IReadOnlyCollection<string> dependencies) where T : class, EveIIdentified
    {
        string owner = id.Namespace == "base" ? registry.BindingOwner(id) : id.Namespace;
        if (contentNamespace == null || dependencies == null || owner == contentNamespace || owner == "eve" || dependencies.Contains(owner)) return;
        throw new FormatException($"Reference {id} requires pack {contentNamespace} to depend on {owner}.");
    }
    private static void ValidateEffectReferences(JToken token, EveRegistryHub hub, string owner, IReadOnlyCollection<string> dependencies)
    {
        if (token is JObject obj)
        {
            if (obj["kind"]?.Type == JTokenType.String && obj["id"]?.Type == JTokenType.String)
            {
                var id = EveId.Parse(obj["id"].Value<string>());
                if (obj["kind"].Value<string>() == "Action") ValidateReference(id, hub.Actions(), owner, dependencies);
                else ValidateReference(id, hub.Operations(), owner, dependencies);
            }
            if (obj["buffId"]?.Type == JTokenType.String) ValidateReference(EveId.Parse(obj["buffId"].Value<string>()), hub.Buffs(), owner, dependencies);
            if (obj["areaId"]?.Type == JTokenType.String) ValidateReference(EveId.Parse(obj["areaId"].Value<string>()), hub.Instances(), owner, dependencies);
            if (obj["projectileId"]?.Type == JTokenType.String) ValidateReference(EveId.Parse(obj["projectileId"].Value<string>()), hub.Instances(), owner, dependencies);
            if (obj["statId"]?.Type == JTokenType.String) ValidateReference(EveId.Parse(obj["statId"].Value<string>()), hub.Stats, owner, dependencies);
            foreach (var tag in PNSkillEffect.Ids(obj["tags"])) ValidateReference(tag, hub.Tags(), owner, dependencies);
            foreach (var value in obj.Properties()) ValidateEffectReferences(value.Value, hub, owner, dependencies);
        }
        else if (token is JArray array) foreach (var value in array) ValidateEffectReferences(value, hub, owner, dependencies);
    }
}
