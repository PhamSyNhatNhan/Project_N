using EveEngine;

// EN: The lists the game offers content in (Docs/ContentStagePlan.md section 3). A screen, a shop or a tool that shows or draws from a kind of content reads `hub.List<T>(id)`; an entry's
//     `show` says which lists have it.
// VI: Các danh sách game dùng để chào nội dung. Màn hình, cửa hàng hay công cụ đọc `hub.List<T>(id)`; `show` của mục nói danh sách nào có nó.
public static class PNContentLists
{
    private static EveId Id(string name) => EveId.Parse("project_n:list." + name);
    public static readonly EveId Characters = Id("characters"), Modes = Id("modes"), Runs = Id("runs"), Recipes = Id("recipes"), RogueOffers = Id("rogue_offers"),
        MapGrounds = Id("map_grounds"), MapThings = Id("map_things"), MapSteps = Id("map_steps"), MapAmbience = Id("map_ambience"), MobileStyles = Id("mobile_styles");

    // The lists of content that is registered without Unity; `Modes` and `MobileStyles` are registered next to their definitions.
    public static void Register(EveRegistryHub hub)
    {
        var lists = hub.Lists();
        lists.Register(new EveListDefinition(Characters, typeof(EveCharacterDefinition)));
        lists.Register(new EveListDefinition(Runs, typeof(PNRunDefinition)));
        lists.Register(new EveListDefinition(Recipes, typeof(PNRecipeDefinition)));
        lists.Register(new EveListDefinition(RogueOffers, typeof(PNRogueConstellationDefinition), typeof(PNRogueSparkDefinition), typeof(PNRogueLodestarDefinition)));
        lists.Register(new EveListDefinition(MapGrounds, typeof(PNGroundDefinition)));
        lists.Register(new EveListDefinition(MapThings, typeof(PNPlaceableDefinition)));
        lists.Register(new EveListDefinition(MapSteps, typeof(PNMapStepDefinition)));
        lists.Register(new EveListDefinition(MapAmbience, typeof(PNAmbienceDefinition)));
    }

    // What an offered entry must have so its screen can show it (run after sealing).
    public static void Validate(EveRegistryHub hub)
    {
        foreach (var row in hub.List<PNRunDefinition>(Runs, true))
            if (row.Definition.Name.Length == 0) throw new System.FormatException("Run " + row.Id + " is offered on the map screen and needs a name (or show: \"none\").");
    }
}
