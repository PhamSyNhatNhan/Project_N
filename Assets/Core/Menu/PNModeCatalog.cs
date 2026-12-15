#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

public sealed class PNListedMode
{
    public EveId Id { get; }
    public PNModeListing Listing { get; }
    internal PNListedMode(EveId id, PNModeListing listing) { Id = id; Listing = listing; }
}

// EN: The modes the menu shows: those offered in `project_n:list.modes` (the Hall is not), the effective definition's listing winning over the
//     original's, mobile builds limited to shipped content, ordered by Order then id. The listing is only how a mode looks; an offered mode must have one.
// VI: Danh sách chế độ menu hiện: chế độ có trong `project_n:list.modes`, theo thứ tự; mobile chỉ nội dung gốc.
public static class PNModeCatalog
{
    public static IReadOnlyList<PNListedMode> Listed(EveRegistryHub hub, bool mobile)
    {
        if (hub == null) throw new ArgumentNullException(nameof(hub));
        var result = new List<PNListedMode>();
        foreach (var row in hub.List<PNModeDefinition>(PNContentLists.Modes))
            if (PNModeListing.VisibleOn(row.Id, mobile)) result.Add(new PNListedMode(row.Id, ListingOf(hub, row)));
        return result.OrderBy(x => x.Listing.Order).ThenBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
    }

    private static PNModeListing ListingOf(EveRegistryHub hub, EveListRow<PNModeDefinition> row)
        => row.Definition.Listing ?? hub.Get<PNModeDefinition>().Get(row.Id).Listing
            ?? throw new FormatException("Mode " + row.Id + " is offered in the menu and needs a listing (or register it with EveShow.Nowhere).");

    // Run after sealing: every offered mode, test ones too, can be shown.
    public static void Validate(EveRegistryHub hub) { foreach (var row in hub.List<PNModeDefinition>(PNContentLists.Modes, true)) ListingOf(hub, row); }
}
#endif
