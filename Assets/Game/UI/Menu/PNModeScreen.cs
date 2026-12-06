#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;

// EN: Screen 1 of the flow: the ring of mode gates (Docs/ModeMenuPlan.md, M3), the hexagon gate of the shared ring (PNGateRingScreen). Picking the front gate calls `onPick`.
// VI: Màn 1: vòng cổng chế độ (cổng lục giác), dùng vòng cổng chung.
internal sealed class PNModeScreen : PNGateRingScreen
{
    private readonly IReadOnlyList<PNListedMode> modes;
    private readonly Action<PNListedMode> onPick;

    public PNModeScreen(IReadOnlyList<PNListedMode> modes, Action<PNListedMode> onPick, int startIndex = 0)
        : base("pn-mode", Entries(modes), PNGateGeometry.Gate, startIndex)
    { this.modes = modes; this.onPick = onPick; }

    private static IReadOnlyList<PNGateEntry> Entries(IReadOnlyList<PNListedMode> modes)
    {
        if (modes == null || modes.Count == 0) throw new ArgumentException("At least one mode is needed.");
        return modes.Select(mode =>
        {
            var listing = mode.Listing; var id = mode.Id.ToString();
            return new PNGateEntry { ObjectName = "pn-gate-" + mode.Id.Path, Name = listing.Name, Art = listing.Art, Accent = listing.AccentRgb, BindName = label => PNLocalizationUI.Content(label, id, "mode", "name", listing.Name) };
        }).ToList();
    }

    public PNListedMode Front => modes[FrontIndex];
    protected override void Picked(int index) => onPick?.Invoke(modes[index]);
}
#endif
