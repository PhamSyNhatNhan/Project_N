using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Registers definitions owned by Project_N; add further game definitions here.
// VI: Đăng ký định nghĩa thuộc Project_N; thêm các định nghĩa của game tại đây.
public class PNContentModule : EveIContentModule, EveIContentFinalizeModule, EveICharacterContentReferenceValidator
{
    public static readonly EveId Health = EveId.Parse("project_n:health");
    public static readonly EveId AttackPower = EveId.Parse("project_n:attack_power");
    public static readonly EveId Defense = EveId.Parse("project_n:defense")
        ;
    public static readonly EveId Physical = EveId.Parse("project_n:physical");
    public static readonly EveId Magic = EveId.Parse("project_n:magic");
    public static readonly EveId True = EveId.Parse("project_n:true");
    
    public static readonly EveId Fire = EveId.Parse("project_n:fire");
    public static readonly EveId Ice = EveId.Parse("project_n:ice");
    public static readonly EveId Lightning = EveId.Parse("project_n:lightning");
    public static readonly EveId Scale = EveId.Parse("project_n:scale");
    public static readonly EveId Mitigation = EveId.Parse("project_n:mitigation");
    public static readonly EveId Penetration = EveId.Parse("project_n:penetration");

    public virtual void RegisterTest(EveRegistryHub hub) { }
    public virtual void Register(EveRegistryHub hub)
    {
        PNSkillBindingContent.RegisterRegistries(hub);
        PNContentLists.Register(hub);
        hub.GetOrCreate<PNBuffDefinition>(); hub.NameRegistry<PNBuffDefinition>("buffs");
        hub.GetOrCreate<PNBuffPresenterDefinition>(); hub.NameRegistry<PNBuffPresenterDefinition>("buff_presenters");
        var buffTags = hub.GetOrCreate<PNBuffTagDefinition>(); hub.NameRegistry<PNBuffTagDefinition>("buff_tags");
        foreach (var name in new[] { "buff", "debuff", "neutral", "stun", "silence", "dot", "fire", "ice", "lightning", "vulnerability", "stat", "timescale", "sidus" })
        {
            var id = EveId.Parse("project_n:" + name); buffTags.Register(new PNBuffTagDefinition(id));
            buffTags.RegisterBase(new EveId("base", name), id, "project_n");
        }
        var permissions = hub.GetOrCreate<PNControlPermissionDefinition>();
        foreach (var id in PNControlIds.All)
        {
            permissions.Register(new PNControlPermissionDefinition(id));
            permissions.RegisterBase(new EveId("base", id.Path), id, "project_n");
        }
        hub.NameRegistry<PNControlPermissionDefinition>("control_permissions");
        var categories = hub.GetOrCreate<PNSkillCategoryDefinition>(); hub.NameRegistry<PNSkillCategoryDefinition>("skill_categories");
        var categoryPermissions = new[] { PNControlIds.Attack, PNControlIds.Skill, PNControlIds.Ultimate, PNControlIds.Dash, PNControlIds.Burst };
        var categoryNames = new[] { "attack", "skill", "ultimate", "dash", "burst" };
        for (int i = 0; i < categoryNames.Length; i++)
        {
            var category = new PNSkillCategoryDefinition(EveId.Parse("project_n:" + categoryNames[i]), categoryPermissions[i],
                EveId.Parse("base:" + categoryNames[i]));
            categories.Register(category); categories.RegisterBase(new EveId("base", categoryNames[i]), category.Id, "project_n");
        }
        hub.GetOrCreate<PNSkillActionDefinition>();
        hub.GetOrCreate<PNSkillOperationDefinition>();
        var enemyTypes = hub.GetOrCreate<PNEnemyTypeDefinition>();
        enemyTypes.Register(new PNEnemyTypeDefinition(PNContentIds.NormalEnemy, "Normal"));
        enemyTypes.Register(new PNEnemyTypeDefinition(PNContentIds.BossEnemy, "Boss"));
        foreach (var type in enemyTypes.Snapshot().Values)
            enemyTypes.RegisterBase(new EveId("base", type.Id.Path), type.Id, "project_n");
        hub.NameRegistry<PNEnemyTypeDefinition>("enemy_types");
        var stats = hub.GetOrCreate<EveStatDefinition>();
        stats.Register(new EveStatDefinition(Health, EveStatKind.Resource, EveMaxChangePolicy.PreserveRatio, EveStatReplication.Everyone));
        stats.Register(new EveStatDefinition(PNContentIds.Lorica, EveStatKind.Resource, EveMaxChangePolicy.PreserveRatio, EveStatReplication.Everyone));
        stats.Register(new EveStatDefinition(AttackPower, EveStatKind.Number));
        stats.Register(new EveStatDefinition(PNContentIds.AttackSpeed, EveStatKind.Number));
        stats.Register(new EveStatDefinition(PNContentIds.CooldownReduction, EveStatKind.Number));
        stats.Register(new EveStatDefinition(PNContentIds.CritRate, EveStatKind.Number));
        stats.Register(new EveStatDefinition(PNContentIds.CritDamage, EveStatKind.Number));
        stats.Register(new EveStatDefinition(Defense, EveStatKind.Number));
        // Targeting weight in world meters, signed (see PNTargetRule).
        stats.Register(new EveStatDefinition(PNContentIds.Aggro, EveStatKind.Number));

        var damageTypes = hub.GetOrCreate<PNDamageTypeDefinition>();
        // Popup colour = damage number over the world; panel colour = deeper tone of the same hue for light UI text.
        damageTypes.Register(new PNDamageTypeDefinition(Physical, 1f,
            new PNDisplayColor(.15f, .9f, 1f), PNDisplayColor.FromHex("#0a7592")));
        damageTypes.Register(new PNDamageTypeDefinition(Magic, 0.5f,
            new PNDisplayColor(1f, .3f, .9f), PNDisplayColor.FromHex("#b0249a")));
        damageTypes.Register(new PNDamageTypeDefinition(True, 0f,
            new PNDisplayColor(1f, 1f, 1f), PNDisplayColor.FromHex("#4d5a62")));

        var elements = hub.GetOrCreate<PNElementDefinition>();
        elements.Register(new PNElementDefinition(Fire,
            new PNDisplayColor(1f, .3f, .08f), PNDisplayColor.FromHex("#c2380a")));
        elements.Register(new PNElementDefinition(Ice,
            new PNDisplayColor(.3f, .8f, 1f), PNDisplayColor.FromHex("#1f7fa8")));
        elements.Register(new PNElementDefinition(Lightning,
            new PNDisplayColor(1f, .85f, .15f), PNDisplayColor.FromHex("#9a7a00")));

        var tags = hub.GetOrCreate<PNTagDefinition>();
        foreach (var id in new[] { Physical, Magic, True, Fire, Ice, Lightning, PNContentIds.Heal, PNContentIds.CrowdControl })
            tags.Register(new PNTagDefinition(id));
        foreach (var id in new[] { PNContentIds.AttackTag, PNContentIds.SkillTag, PNContentIds.UltimateTag, PNContentIds.DashTag, PNContentIds.BurstTag })
            tags.Register(new PNTagDefinition(id));
        foreach (var id in new[] { PNContentIds.ProjectileSpeed, PNContentIds.ProjectileScale, PNContentIds.ProjectileLifetime,
            PNContentIds.SummonScale, PNContentIds.AreaScale, PNContentIds.MeleeScale, PNContentIds.BlastScale, PNContentIds.BodyScale })
            tags.Register(new PNTagDefinition(id, skillReplicaFactor: true));
        foreach (var id in new[] { PNContentIds.ProjectileDamage, PNContentIds.SummonDamage, PNContentIds.AreaDamage,
            PNContentIds.MeleeDamage, PNContentIds.BlastDamage })
            tags.Register(new PNTagDefinition(id));

        var calculations = hub.GetOrCreate<PNStatCalculationDefinition>();
        var contributions = hub.GetOrCreate<PNStatContributionDefinition>();
        contributions.Register(new PNStatContributionDefinition(PNContentIds.Before));
        contributions.Register(new PNStatContributionDefinition(PNContentIds.After));
        foreach (var definition in contributions.Snapshot().Values)
            contributions.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n");
        hub.NameRegistry<PNStatContributionDefinition>("contributions");
        calculations.Register(new PNStatCalculationDefinition(Scale, typeof(PNScaleCalculation)));
        calculations.Register(new PNStatCalculationDefinition(Mitigation, typeof(PNMitigationCalculation)));
        calculations.Register(new PNStatCalculationDefinition(Penetration, typeof(PNPenetrationCalculation)));

        // EN: Project_N owns the public vocabulary; the engine remains namespace-independent.
        // VI: Project_N sở hữu bộ tên công khai; engine không phụ thuộc namespace game.
        foreach (var definition in stats.Snapshot().Values)
            if (definition.Id.Namespace == "eve" || definition.Id.Namespace == "project_n")
                stats.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n",
                    compatible: (original, replacement) => original.Kind == replacement.Kind);
        foreach (var definition in damageTypes.Snapshot().Values)
            damageTypes.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n",
                compatible: (original, replacement) => true);
        foreach (var definition in elements.Snapshot().Values)
            elements.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n");
        foreach (var definition in tags.Snapshot().Values)
            tags.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n");
        foreach (var definition in calculations.Snapshot().Values)
            calculations.RegisterBase(new EveId("base", definition.Id.Path), definition.Id, "project_n",
                compatible: (original, replacement) => true);
        hub.NameRegistry<PNSkillActionDefinition>("actions");
        hub.NameRegistry<PNSkillOperationDefinition>("operations");
        hub.NameRegistry<PNStatCalculationDefinition>("calculations");
        hub.NameRegistry<PNDamageTypeDefinition>("damage_types");
        hub.NameRegistry<PNElementDefinition>("elements");
        // Shared keywords of skill descriptions (Docs/CharacterScreenPlan.md C2): the five skill kinds (each tied to its kind tag) and shared effects.
        // A character's own keywords sit in its `data.skillPage.keywords`; a mod adds or overrides shared ones here.
        var keywords = hub.GetOrCreate<PNKeywordDefinition>(); hub.NameRegistry<PNKeywordDefinition>("keywords");
        foreach (var (name, tag) in new[] { ("attack", PNContentIds.AttackTag), ("skill", PNContentIds.SkillTag), ("ultimate", PNContentIds.UltimateTag),
            ("dash", PNContentIds.DashTag), ("burst", PNContentIds.BurstTag) })
            keywords.Register(new PNKeywordDefinition(EveId.Parse("project_n:kind_" + name), "project_n:keyword.kind_" + name + ".name",
                "project_n:keyword.kind_" + name + ".text", tag));
        keywords.Register(new PNKeywordDefinition(EveId.Parse("project_n:untouchable"), "project_n:keyword.untouchable.name", "project_n:keyword.untouchable.text"));
        // The five hit kinds (Docs/SkillGlossaryPlan.md G2): real engine kinds with their own stats, so a skill text names them only through these.
        foreach (var name in HitKinds)
            keywords.Register(new PNKeywordDefinition(HitKind(name), "project_n:keyword.hit_" + name + ".name", "project_n:keyword.hit_" + name + ".text"));
        keywords.Register(new PNKeywordDefinition(PNContentIds.StatTier, "project_n:keyword.stat_tier.name", "project_n:keyword.stat_tier.text"));
        // A keyword with a stat's (or stat-like tag's) ID: `{mod}` links the stat's name to it (crowd control strength needs explaining).
        keywords.Register(new PNKeywordDefinition(PNContentIds.CrowdControl, "project_n:keyword.crowd_control.name", "project_n:keyword.crowd_control.text"));
        // What the screen shows for a Buff, an area trait or an area when its text needs numbers (Docs/SkillGlossaryPlan.md G1); the gameplay
        // modules register them beside their definitions. Names and texts are localization keys by convention (PNDisplayDefinition).
        hub.GetOrCreate<PNDisplayDefinition>(); hub.NameRegistry<PNDisplayDefinition>("displays");
        hub.NameRegistry<PNTagDefinition>("tags");
        hub.GetOrCreate<PNVisualRigDefinition>(); hub.NameRegistry<PNVisualRigDefinition>("visual_rigs");
        hub.GetOrCreate<PNVisualPartDefinition>(); hub.NameRegistry<PNVisualPartDefinition>("visual_parts");
        hub.GetOrCreate<PNVisualBuildDefinition>(); hub.NameRegistry<PNVisualBuildDefinition>("visual_builds");
        hub.GetOrCreate<PNVisualMotionDefinition>(); hub.NameRegistry<PNVisualMotionDefinition>("visual_motions");
        hub.GetOrCreate<PNVisualMotionSetDefinition>(); hub.NameRegistry<PNVisualMotionSetDefinition>("visual_motion_sets");
        hub.GetOrCreate<PNVisualExpressionDefinition>(); hub.NameRegistry<PNVisualExpressionDefinition>("visual_expressions");
        hub.GetOrCreate<PNVisualAppearanceDefinition>(); hub.NameRegistry<PNVisualAppearanceDefinition>("visual_appearances");
        hub.GetOrCreate<PNVisualStringShapeDefinition>(); hub.NameRegistry<PNVisualStringShapeDefinition>("visual_string_shapes");
        hub.GetOrCreate<PNVisualStringColorDefinition>(); hub.NameRegistry<PNVisualStringColorDefinition>("visual_string_colors");
        hub.GetOrCreate<PNVisualStringStyleDefinition>(); hub.NameRegistry<PNVisualStringStyleDefinition>("visual_string_styles");
        hub.GetOrCreate<PNVisualGlowDefinition>(); hub.NameRegistry<PNVisualGlowDefinition>("visual_glows");
        hub.GetOrCreate<PNVisualInkSwapDefinition>(); hub.NameRegistry<PNVisualInkSwapDefinition>("visual_ink_swaps");
        hub.GetOrCreate<PNVisualWornDefinition>(); hub.NameRegistry<PNVisualWornDefinition>("visual_worn");
        hub.GetOrCreate<PNVisualModelDefinition>(); hub.NameRegistry<PNVisualModelDefinition>("visual_models");
        hub.GetOrCreate<PNSyncStateDefinition>(); hub.GetOrCreate<PNSyncCommandDefinition>();
        hub.GetOrCreate<PNSharedValueDefinition>(); hub.NameRegistry<PNSharedValueDefinition>("shared_values");
        hub.GetOrCreate<PNRunDefinition>(); hub.NameRegistry<PNRunDefinition>("roguelite_runs");
        hub.GetOrCreate<PNFloorDefinition>(); hub.NameRegistry<PNFloorDefinition>("roguelite_floors");
        hub.GetOrCreate<PNRoomDefinition>(); hub.NameRegistry<PNRoomDefinition>("roguelite_rooms");
        hub.GetOrCreate<PNRoomPieceDefinition>(); hub.NameRegistry<PNRoomPieceDefinition>("roomPieces");
        hub.GetOrCreate<PNRogueConstellationDefinition>(); hub.NameRegistry<PNRogueConstellationDefinition>("rogue_constellations");
        hub.GetOrCreate<PNRogueSparkDefinition>(); hub.NameRegistry<PNRogueSparkDefinition>("rogue_sparks");
        hub.GetOrCreate<PNRogueLodestarDefinition>(); hub.NameRegistry<PNRogueLodestarDefinition>("rogue_lodestars");
        hub.GetOrCreate<PNRogueFactoryDefinition>(); hub.NameRegistry<PNRogueFactoryDefinition>("rogue_factories");
        hub.GetOrCreate<PNWorldFeatureDefinition>(); hub.NameRegistry<PNWorldFeatureDefinition>("world_features");
        hub.GetOrCreate<PNEntityModuleDefinition>(); hub.NameRegistry<PNEntityModuleDefinition>("entity_modules");
        // The world feature a run with Roguelite Buff gives its rooms (Docs/EntityModulePlan.md): the vocabulary lives here, the module that answers to it in the gameplay module.
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNRunFeatures.SkillSync, "Worlds of a run whose players sync their skill state to their owner."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNRunFeatures.RogueBuff, "Worlds of a run that has Roguelite Buff."));
        // Rooms of a run count their enemies for the clear and let them drop loot (G6); the sandbox declares neither.
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNRunFeatures.RoomClear, "Worlds whose enemies count for a room clear."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNRunFeatures.RunWorld, "Worlds played like a run: the flow and the menus treat the player as being in a run."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNRunFeatures.Loot, "Worlds whose enemies drop loot."));
        // Grid worlds (Docs/SandboxPlan.md G1): the feature they all have and the ground types they can be painted with (colour is the placeholder look).
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNGridIds.GridWorldFeature, "Worlds built from grid cell data."));
        // Worlds whose enemies are removed when no player is near for a while (Docs/SandboxPlan.md G4); a roguelite room does not have it.
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNDespawnIds.Feature, "Worlds that remove enemies far from every living player."));
        // Worlds that bring monsters to the players on their own (Docs/SandboxPlan.md G9); the service stays idle until a mode configures it.
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNSpawnerIds.Feature, "Worlds whose monsters are brought to the players by the spawner."));
        // Drops (Docs/ItemFoundationPlan.md IT3): a world that keeps items lying on its ground; that saves them with its grid save; whose players pick up only by asking.
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNDropIds.Feature, "Worlds that keep items lying on the ground (drops); players there pick them up into their sandbox bag."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNDropIds.SavedFeature, "Worlds whose drops are kept in their grid save."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNItemUseIds.Feature, "Worlds whose players have a bag and equipment and may use and wear items."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNItemUseIds.BuildFeature, "Worlds whose players may place things and ground layers from their bag."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNToolIds.Feature, "Worlds whose players take things apart with tools; there a bare hand breaks nothing and indestructible ground is protected."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNHeldItemIds.SandboxControls, "Worlds played with the sandbox controls: the character's own skills are gone and what is held gives the hand buttons their work.", PNHeldItemIds.PlayerRole));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNCarryIds.Feature, "Worlds whose players may carry a thing by hand and install it."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNDropIds.PressFeature, "Worlds whose drops are picked up only when a player asks (no automatic pickup)."));
        hub.WorldFeatures().Register(new PNWorldFeatureDefinition(PNGridSaveIds.Feature, "Grid worlds that save their ground, placed things and player places, and can be restored from that save."));
        // Terrains and locomotions (Docs/SandboxPlan.md G12): what a ground makes, and what a body can stand on. A mod registers more of both; at most PNTerrainLayers.LayerCount terrains besides land.
        hub.GetOrCreate<PNTerrainDefinition>(); hub.NameRegistry<PNTerrainDefinition>("terrains");
        hub.Terrains().Register(new PNTerrainDefinition(PNTerrainIds.Land, "Ground one can walk on."));
        hub.Terrains().Register(new PNTerrainDefinition(PNTerrainIds.Void, "Nothing under the cell: a hole, or the outside of a map."));
        hub.Terrains().Register(new PNTerrainDefinition(PNTerrainIds.Rock, "A floor that is drawn but cannot be walked on."));
        hub.Terrains().Register(new PNTerrainDefinition(PNTerrainIds.Water, "Still water: no walking."));
        hub.GetOrCreate<PNLocomotionDefinition>(); hub.NameRegistry<PNLocomotionDefinition>("locomotions");
        hub.Locomotions().Register(new PNLocomotionDefinition(PNTerrainIds.Ground, new[] { PNTerrainIds.Land }, 0, "Walking: on land only (the default)."));
        hub.Locomotions().Register(new PNLocomotionDefinition(PNTerrainIds.Air, new[] { PNTerrainIds.Land, PNTerrainIds.Void, PNTerrainIds.Rock, PNTerrainIds.Water }, 10, "Flying: over land, holes, rock and water alike."));
        // Ground materials, shapes and shaping rules (Docs/GroundSurfacePlan.md section 4, GS1): the registries and the built-in implementations live here; the base materials, shapes and rules
        // are JSON (BaseContent/world/grounds.json). A mod adds factories in code and definitions in JSON.
        hub.GetOrCreate<PNGroundDefinition>(); hub.NameRegistry<PNGroundDefinition>("grounds");
        hub.GetOrCreate<PNGroundShapeFactoryDefinition>(); hub.NameRegistry<PNGroundShapeFactoryDefinition>("groundShapeFactories");
        hub.GetOrCreate<PNGroundShapeDefinition>(); hub.NameRegistry<PNGroundShapeDefinition>("groundShapes");
        hub.GetOrCreate<PNGroundShapeRulesFactoryDefinition>(); hub.NameRegistry<PNGroundShapeRulesFactoryDefinition>("groundShapeRuleFactories");
        hub.GetOrCreate<PNGroundShapeRulesDefinition>(); hub.NameRegistry<PNGroundShapeRulesDefinition>("groundShapeRules");
        // Inks of puppets, grounds and placed things (Docs/InkPlan.md IK1): the base inks are JSON (BaseContent/world/inks.json); `base:ink.*` is published here so a pack can replace one.
        hub.GetOrCreate<PNInkPatternDefinition>(); hub.NameRegistry<PNInkPatternDefinition>("inkPatterns"); PNInkPatterns.PublishBases(hub);
        hub.GetOrCreate<PNInkDefinition>(); hub.NameRegistry<PNInkDefinition>("inks"); PNInks.PublishBases(hub);
        hub.GroundShapeFactories().Register(new PNGroundShapeFactoryDefinition(PNGroundPolygonShapes.FactoryId, typeof(PNGroundPolygonShapes), () => new PNGroundPolygonShapes(), "Polygons and arcs given as data."));
        hub.GroundShapeRuleFactories().Register(new PNGroundShapeRulesFactoryDefinition(PNGroundRulesTable.FactoryId, typeof(PNGroundRulesTable), parameters => new PNGroundRulesTable(parameters), "A table of neighbour masks; the first match wins."));
        // The full square is shape 0 of every world (the only shape a bottom layer has), so it is part of the engine, not of a pack.
        hub.GroundShapes().Register(new PNGroundShapeDefinition(PNGridIds.SquareShape, hub.GroundShapeFactories().Get(PNGroundPolygonShapes.FactoryId), 1, 1, 1,
            JObject.Parse("{\"outline\":[[0,0],[256,0],[256,256],[0,256]]}"), "The full square of one ground cell."));
        // Work types of placeable things (Docs/SandboxPlan.md): the vocabulary a work packet and a placeable's `work.types` share. Named after the tool, like Terraria; a mod registers more.
        hub.GetOrCreate<PNWorkTypeDefinition>(); hub.NameRegistry<PNWorkTypeDefinition>("work_types");
        hub.GetOrCreate<PNWorkGuardDefinition>(); hub.NameRegistry<PNWorkGuardDefinition>("work_guards");
        hub.WorkTypes().Register(new PNWorkTypeDefinition(PNWorkIds.Pickaxe, "Digs and breaks stone and ore."));
        hub.WorkTypes().Register(new PNWorkTypeDefinition(PNWorkIds.Axe, "Chops wood."));
        // Placement tags and rules of placeables (Docs/PlaceablePlan.md PL1): the base tags and rules in code; a mod adds tags in JSON (`placementTags`) and rules in code.
        PNPlacementRegistries.Create(hub);
        // Ambience (Docs/PlaceablePlan.md PL8): kinds in JSON (`ambience`), conditions in code; the base condition here.
        PNAmbienceRegistries.Create(hub);
        // Map generator steps and maps (Docs/PlaceablePlan.md 3.14, PL9a): the two registries and the base steps; the game's maps and steps come from PNGameplayContentModule.
        PNMapStepRegistries.Create(hub);
        // Items (Docs/ItemFoundationPlan.md IT1): their registries and the base classification tags. Items are JSON (BaseContent/items); part types are registered by gameplay modules.
        PNItemRegistries.Create(hub);
        // Containers (IT2): the base scopes in code; container types are JSON (BaseContent/items/containers.json).
        PNContainerRegistries.Create(hub);
        // Loot tables (IT3): JSON `lootTables`. A table of one placeable stands in that item's own file, a shared one in BaseContent/items/loot.json.
        PNLoot.Create(hub);
        // Crafting (IT7): JSON `stations` (BaseContent/items/crafting.json) and `recipes` (each in the file of the item it makes).
        PNRecipeRegistries.Create(hub);
        // Upgrading and socketing (IT8): JSON `upgrades`, the level compartment and the gem tag.
        PNUpgrades.Create(hub);
        // The mark of one item copy (Docs/SandboxControlsPlan.md 5.6), for weapons that recover copy by copy.
        PNItemCopies.Create(hub);
        // Control layouts (IT6): which controls a player has while a mechanism holds them. Condition kinds are code, layouts are JSON.
        PNControlLayoutRegistries.Create(hub);
        // Sandbox controls (Docs/SandboxControlsPlan.md): the hand buttons are JSON `handButtons` (BaseContent/items/hand_buttons.json), movesets of held items are JSON `heldMovesets` (BaseContent/movesets).
        PNHandButtons.Create(hub);
        PNHeldMovesets.Create(hub);
    }

    public virtual void FinalizeContent(EveRegistryHub hub) { }

    // The hit kinds: melee, projectile, blast, area, summon (IDs in PNContentIds).
    public static readonly string[] HitKinds = { "melee", "projectile", "blast", "area", "summon" };
    public static EveId HitKind(string name) => EveId.Parse("project_n:hit_" + name);

    public virtual void ValidateContent(EveRegistryHub hub)
    {
        foreach (var display in hub.Displays().Snapshot().Values) display.Validate(hub);
        PNContentLists.Validate(hub);
        PNTerrainLayers.Validate(hub);
        PNGroundValidation.Validate(hub); PNInkPatterns.Validate(hub); PNInkSwaps.Validate(hub);
        // Building the catalog checks every item: tags, part data, one part per action, no part twice.
        PNItemCatalog.Of(hub);
        PNContainerRegistries.Validate(hub);
        PNLoot.Validate(hub);
        PNRecipeRegistries.Validate(hub);
        PNUpgrades.Validate(hub);
        PNControlLayoutRegistries.Validate(hub);
        foreach (var warning in PNHandButtons.Validate(hub).Concat(PNHeldItemContent.Warnings(hub)))
        {
#if UNITY_5_3_OR_NEWER
            UnityEngine.Debug.LogWarning(warning);
#endif
        }
        PNHeldMovesets.Validate(hub);
        PNHeldItemContent.Validate(hub);
        // Covers code-registered character definitions as well as JSON.
        foreach (var character in hub.Characters.Snapshot().Values)
        {
            PNEnemyContent.ResolveType(character.Data, hub);
            PNLoricaSettings.Parse(character.Data);
            PNPlayableSettings.Parse(character.Data);
            // The character screen's Skills tab (Docs/CharacterScreenPlan.md C2): every reference of the page resolves now, not when the screen opens.
            PNSkillPage.Parse(character.Data)?.Validate(hub, character);
            PNCombatSettings.Parse(character.Data);
            PNStrollSettings.Validate(character, hub);
            var body = PNBodySettings.Read(character);
            if (!hub.Get<PNLocomotionDefinition>().TryGet(body.Locomotion, out _)) throw new System.FormatException("Character " + character.Id + ": body locomotion " + body.Locomotion + " is not registered.");
            // IT3: `body.loot` names a registered loot table.
            if (body.Loot.HasValue && !hub.LootTables().TryGet(body.Loot.Value, out _)) throw new System.FormatException("Character " + character.Id + ": body loot " + body.Loot + " is not a registered loot table.");
            // Entrance / exit (Docs/EnemyEntranceExitPlan.md): the id is registered and the overrides fit its numbers.
            if (body.Entrance != null)
            {
                if (!hub.Get<PNEntranceDefinition>().TryGet(body.Entrance.Id, out var entrance)) throw new System.FormatException("Character " + character.Id + ": body entrance " + body.Entrance.Id + " is not registered.");
                try { entrance.Timing.With(body.Entrance.Overrides); } catch (System.Exception error) when (error is System.FormatException || error is System.ArgumentException) { throw new System.FormatException("Character " + character.Id + ": body entrance: " + error.Message, error); }
            }
            if (body.Exit != null)
            {
                if (!hub.Get<PNExitDefinition>().TryGet(body.Exit.Id, out var exit)) throw new System.FormatException("Character " + character.Id + ": body exit " + body.Exit.Id + " is not registered.");
                try { exit.Timing.With(body.Exit.Overrides); } catch (System.Exception error) when (error is System.FormatException || error is System.ArgumentException) { throw new System.FormatException("Character " + character.Id + ": body exit: " + error.Message, error); }
            }
            if (body.Visual.HasValue)
            {
                var appearance = hub.Get<PNVisualAppearanceDefinition>();
                bool solid = hub.Snapshot().ContainsKey(typeof(PNVisualModelDefinition)) && hub.Get<PNVisualModelDefinition>().TryGet(body.Visual.Value, out _);      // a 3D body (visualModels)
                if (!solid && !appearance.TryGet(body.Visual.Value, out _)) throw new System.FormatException("Character " + character.Id + ": body visual " + body.Visual.Value + " is not a registered appearance or 3D body.");
                if (solid && body.BuildOverride.HasValue) throw new System.FormatException("Character " + character.Id + ": a 3D body has no build (" + body.Build + "); its size is the `height` of " + body.Visual.Value + ".");
                if (body.BuildOverride.HasValue && !hub.Get<PNVisualBuildDefinition>().TryGet(body.BuildOverride.Value, out _)) throw new System.FormatException("Character " + character.Id + ": build " + body.Build + " is not registered.");
            }
        }
    }

    public virtual void ValidateCharacterReferences(EveId characterId, object data, string contentNamespace,
        System.Collections.Generic.IReadOnlyCollection<string> dependencies, EveRegistryHub hub)
    {
        var type = PNEnemyContent.ReadTypeId(data);
        var registry = hub.EnemyTypes();
        registry.Get(type);
        // Omission uses the game's compatibility default, not an authored external reference.
        if (!(data is Newtonsoft.Json.Linq.JObject obj) || obj["enemyTypeId"] == null) return;
        string owner = type.Namespace == "base" ? registry.BindingOwner(type) : type.Namespace;
        if (contentNamespace == null || dependencies == null || owner == contentNamespace ||
            System.Linq.Enumerable.Contains(dependencies, owner)) return;
        throw new System.FormatException($"Character {characterId} enemy type {type} requires dependency on {owner}.");
    }
}
