using EveEngine;

public sealed class PNMobileUiContentModule : EveIContentModule
{
    public void RegisterTest(EveRegistryHub hub) { }
    public void Register(EveRegistryHub hub)
    {
        hub.NameRegistry<PNMobileIconSetDefinition>("mobile_icon_sets");
        hub.NameRegistry<PNMobilePaletteDefinition>("mobile_palettes");
        hub.Lists().Register(new EveListDefinition(PNContentLists.MobileStyles,typeof(PNMobileIconSetDefinition),typeof(PNMobilePaletteDefinition)));
        foreach(var set in PNMobileStyleDefaults.IconSets)hub.MobileIconSets().Register(set);
        foreach(var palette in PNMobileStyleDefaults.Palettes)hub.MobilePalettes().Register(palette);
    }
}
