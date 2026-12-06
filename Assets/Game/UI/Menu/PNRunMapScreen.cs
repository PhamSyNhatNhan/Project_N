#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// EN: Screen after "Play alone" / "Host a room" (Docs/RunSavePlan.md 5.8): the maps (run definitions that are not hidden) as a ring of upright rhombus gates, the shared ring of PNGateRingScreen with its own gate shape so it
//     reads differently from the mode ring. The map played last is in front first. It always shows, even with a single map. Only the host (or a player alone) sees it; a client joins the map the host chose. Names and descriptions
//     are localization keys of the run, so a mod's map appears the same way; the gate takes the run's `art` and `accent` (the mode's colour when the run has none) and the description shows under the front gate.
// VI: Màn sau "Chơi đơn" / "Mở phòng": các map (run không ẩn) thành vòng cổng thoi dọc, dùng vòng cổng chung nhưng hình khác vòng chế độ. Map chơi lần trước ở giữa; luôn hiện, kể cả khi chỉ có một map.
internal sealed class PNRunMapScreen : PNGateRingScreen
{
    private readonly IReadOnlyList<PNRunDefinition> runs;
    private readonly Action<PNRunDefinition> onChoose;

    internal void Choose(int index) => onChoose(runs[index]);
    internal int Count => runs.Count;

    public PNRunMapScreen(IReadOnlyList<PNRunDefinition> runs, string lastRun, Color tint, Action<PNRunDefinition> onChoose)
        : base("pn-map", Entries(runs, tint), PNGateGeometry.Diamond, Math.Max(0, runs == null ? 0 : runs.ToList().FindIndex(x => x.Id.ToString() == lastRun)))
    { this.runs = runs; this.onChoose = onChoose ?? throw new ArgumentNullException(nameof(onChoose)); }

    private static IReadOnlyList<PNGateEntry> Entries(IReadOnlyList<PNRunDefinition> runs, Color tint)
    {
        if (runs == null || runs.Count == 0) throw new ArgumentException("There is no map to choose.", nameof(runs));
        var fallback = new[] { Mathf.RoundToInt(tint.r * 255f), Mathf.RoundToInt(tint.g * 255f), Mathf.RoundToInt(tint.b * 255f) };
        return runs.Select(run => new PNGateEntry
        {
            ObjectName = "pn-map-" + run.Id.ToString().Replace(':', '-'), Name = run.Name, Art = run.Art, Accent = run.Accent != null ? run.Accent.ToArray() : fallback,
            BindName = label => PNLocalizationUI.Bind(label, run.Name)
        }).ToList();
    }

    protected override void Picked(int index) => Choose(index);
}
#endif
