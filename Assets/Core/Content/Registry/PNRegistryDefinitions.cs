namespace EveEngine
{
    // EN: Extension accessors keep Core contracts in a separate assembly from the engine hub.
    // VI: Accessor mở rộng giữ hợp đồng Core trong assembly riêng khỏi hub engine.
    public static class PNRegistryDefinitions
    {
        public static EveRegistry<PNSkillCategoryDefinition> SkillCategories(this EveRegistryHub hub) => hub.Get<PNSkillCategoryDefinition>();
        public static EveRegistry<PNBuffDefinition> Buffs(this EveRegistryHub hub) => hub.Get<PNBuffDefinition>();
        public static EveRegistry<PNBuffPresenterDefinition> BuffPresenters(this EveRegistryHub hub) => hub.Get<PNBuffPresenterDefinition>();
        public static EveRegistry<PNBuffTagDefinition> BuffTags(this EveRegistryHub hub) => hub.Get<PNBuffTagDefinition>();
        public static EveRegistry<PNControlPermissionDefinition> ControlPermissions(this EveRegistryHub hub) => hub.Get<PNControlPermissionDefinition>();
        public static EveRegistry<PNSkillActionDefinition> Actions(this EveRegistryHub hub) => hub.Get<PNSkillActionDefinition>();
        public static EveRegistry<PNSkillOperationDefinition> Operations(this EveRegistryHub hub) => hub.Get<PNSkillOperationDefinition>();
        public static EveRegistry<PNStatCalculationDefinition> Calculations(this EveRegistryHub hub) => hub.Get<PNStatCalculationDefinition>();
        public static EveRegistry<PNStatContributionDefinition> Contributions(this EveRegistryHub hub) => hub.Get<PNStatContributionDefinition>();
        public static EveRegistry<PNDamageTypeDefinition> DamageTypes(this EveRegistryHub hub) => hub.Get<PNDamageTypeDefinition>();
        public static EveRegistry<PNElementDefinition> Elements(this EveRegistryHub hub) => hub.Get<PNElementDefinition>();
        public static EveRegistry<PNTagDefinition> Tags(this EveRegistryHub hub) => hub.Get<PNTagDefinition>();
        public static EveRegistry<PNEnemyTypeDefinition> EnemyTypes(this EveRegistryHub hub) => hub.Get<PNEnemyTypeDefinition>();
        public static EveRegistry<PNSyncStateDefinition> SyncStates(this EveRegistryHub hub) => hub.Get<PNSyncStateDefinition>();
        public static EveRegistry<PNSyncCommandDefinition> SyncCommands(this EveRegistryHub hub) => hub.Get<PNSyncCommandDefinition>();
        public static EveRegistry<PNAreaTraitDefinition> AreaTraits(this EveRegistryHub hub) => hub.Get<PNAreaTraitDefinition>();
        public static EveRegistry<PNSharedValueDefinition> SharedValues(this EveRegistryHub hub) => hub.Get<PNSharedValueDefinition>();
        public static EveRegistry<PNRunDefinition> RogueliteRuns(this EveRegistryHub hub) => hub.Get<PNRunDefinition>();
        public static EveRegistry<PNFloorDefinition> RogueliteFloors(this EveRegistryHub hub) => hub.Get<PNFloorDefinition>();
        public static EveRegistry<PNRoomDefinition> RogueliteRooms(this EveRegistryHub hub) => hub.Get<PNRoomDefinition>();
        // What starts a room and what leads out of it (Docs/FirstMapRoomPlan.md 3.2).
        public static EveRegistry<PNRoomPieceDefinition> RoomPieces(this EveRegistryHub hub) => hub.Get<PNRoomPieceDefinition>();
        public static EveRegistry<PNRogueConstellationDefinition> RogueConstellations(this EveRegistryHub hub) => hub.Get<PNRogueConstellationDefinition>();
        public static EveRegistry<PNRogueSparkDefinition> RogueSparks(this EveRegistryHub hub) => hub.Get<PNRogueSparkDefinition>();
        public static EveRegistry<PNRogueLodestarDefinition> RogueLodestars(this EveRegistryHub hub) => hub.Get<PNRogueLodestarDefinition>();
        public static EveRegistry<PNRogueFactoryDefinition> RogueFactories(this EveRegistryHub hub) => hub.Get<PNRogueFactoryDefinition>();
        public static EveRegistry<PNWorldFeatureDefinition> WorldFeatures(this EveRegistryHub hub) => hub.Get<PNWorldFeatureDefinition>();
        public static EveRegistry<PNEntityModuleDefinition> EntityModules(this EveRegistryHub hub) => hub.Get<PNEntityModuleDefinition>();
        public static EveRegistry<PNGroundDefinition> Grounds(this EveRegistryHub hub) => hub.Get<PNGroundDefinition>();
        // Ground shapes, their factories, shaping rules and inks (Docs/GroundSurfacePlan.md section 4).
        public static EveRegistry<PNGroundShapeDefinition> GroundShapes(this EveRegistryHub hub) => hub.Get<PNGroundShapeDefinition>();
        public static EveRegistry<PNGroundShapeFactoryDefinition> GroundShapeFactories(this EveRegistryHub hub) => hub.Get<PNGroundShapeFactoryDefinition>();
        public static EveRegistry<PNGroundShapeRulesDefinition> GroundShapeRules(this EveRegistryHub hub) => hub.Get<PNGroundShapeRulesDefinition>();
        public static EveRegistry<PNGroundShapeRulesFactoryDefinition> GroundShapeRuleFactories(this EveRegistryHub hub) => hub.Get<PNGroundShapeRulesFactoryDefinition>();
        public static EveRegistry<PNInkDefinition> Inks(this EveRegistryHub hub) => hub.Get<PNInkDefinition>();   // read with PNInks.TryFind (a pack may replace a base ink)
        public static EveRegistry<PNInkPatternDefinition> InkPatterns(this EveRegistryHub hub) => hub.Get<PNInkPatternDefinition>();   // read with PNInkPatterns.Of
        public static EveRegistry<PNVisualInkSwapDefinition> VisualInkSwaps(this EveRegistryHub hub) => hub.Get<PNVisualInkSwapDefinition>();   // each is a look and a Buff presenter of the same id too
        public static EveRegistry<PNWorkTypeDefinition> WorkTypes(this EveRegistryHub hub) => hub.Get<PNWorkTypeDefinition>();
        // What may keep a tool off a placed thing (Docs/ToolWorkPlan.md TW2).
        public static EveRegistry<PNWorkGuardDefinition> WorkGuards(this EveRegistryHub hub) => hub.Get<PNWorkGuardDefinition>();
        // Placement tags and rules (Docs/PlaceablePlan.md PL1).
        public static EveRegistry<PNPlacementTagDefinition> PlacementTags(this EveRegistryHub hub) => hub.Get<PNPlacementTagDefinition>();
        public static EveRegistry<PNPlacementRuleDefinition> PlacementRules(this EveRegistryHub hub) => hub.Get<PNPlacementRuleDefinition>();
        // Ambience kinds and conditions (Docs/PlaceablePlan.md PL8).
        public static EveRegistry<PNAmbienceDefinition> Ambience(this EveRegistryHub hub) => hub.Get<PNAmbienceDefinition>();
        public static EveRegistry<PNAmbienceConditionDefinition> AmbienceConditions(this EveRegistryHub hub) => hub.Get<PNAmbienceConditionDefinition>();
        // Map generator steps and maps (Docs/PlaceablePlan.md 3.14, PL9a).
        public static EveRegistry<PNMapStepDefinition> MapSteps(this EveRegistryHub hub) => hub.Get<PNMapStepDefinition>();
        public static EveRegistry<PNGridMapDefinition> GridMaps(this EveRegistryHub hub) => hub.Get<PNGridMapDefinition>();
        public static EveRegistry<PNTerrainDefinition> Terrains(this EveRegistryHub hub) => hub.Get<PNTerrainDefinition>();
        public static EveRegistry<PNLocomotionDefinition> Locomotions(this EveRegistryHub hub) => hub.Get<PNLocomotionDefinition>();
        public static EveRegistry<PNEntranceDefinition> Entrances(this EveRegistryHub hub) => hub.Get<PNEntranceDefinition>();
        public static EveRegistry<PNExitDefinition> Exits(this EveRegistryHub hub) => hub.Get<PNExitDefinition>();
    }
}
