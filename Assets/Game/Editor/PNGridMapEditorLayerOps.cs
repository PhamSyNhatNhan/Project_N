#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// EN: The map tool's whole-map layer operations (Docs/GroundSurfacePlan.md 10.8): the up/down arrows of a layer row (PNGridMapDoc.MoveLayer) and "Replace with ..." on a ground chip of the
//     Layers section (PNGridMapDoc.ReplaceGround: whole map, the edit layer, or the selected region). The cells an operation left alone flash red on the map for a few seconds.
// VI: Thao tác lớp toàn bản đồ: mũi tên lên/xuống ở dòng lớp và "Thay bằng ..." (chuột phải) trên vật liệu ở phần Layers; các ô bị bỏ qua nháy đỏ vài giây.
public sealed partial class PNGridMapEditorWindow
{
    private readonly List<(int gx, int gz)> flashCells = new List<(int gx, int gz)>(); private double flashUntil;

    private static string MoveSkipText(List<(int gx, int gz, PNGroundPaintSkip why)> skipped)
    {
        if (skipped.Count == 0) return "";
        string Why(PNGroundPaintSkip w) => w == PNGroundPaintSkip.Gap ? "only one of the two layers" : w == PNGroundPaintSkip.Locked ? "locked layer" : w == PNGroundPaintSkip.Bottom ? "a shape cannot be the bottom layer"
            : w == PNGroundPaintSkip.Frame ? "part of a multi-cell shape" : w == PNGroundPaintSkip.Refused ? "the ground rules refuse it" : w.ToString();
        return "; left alone: " + string.Join(", ", skipped.GroupBy(s => s.why).Select(g => g.Count() + " (" + Why(g.Key) + ")"));
    }

    private void Flash(List<(int gx, int gz, PNGroundPaintSkip why)> skipped)
    {
        flashCells.Clear(); flashCells.AddRange(skipped.Select(s => (s.gx, s.gz)).Distinct().Take(4096));
        flashUntil = EditorApplication.timeSinceStartup + 4.0;
        if (flashCells.Count > 0) { rootVisualElement.schedule.Execute(Redraw).StartingIn(4100); }
    }

    // On the 2D canvas, after the map: a red frame around every cell an operation left alone.
    private void DrawFlash()
    {
        if (flashCells.Count == 0 || Doc == null) return;
        if (EditorApplication.timeSinceStartup > flashUntil) { flashCells.Clear(); return; }
        int f = Doc.Data.GroundFactor; var colour = new Color(1f, .25f, .2f, .9f);
        foreach (var (gx, gz) in flashCells)
        {
            var a = ToScreen(gx * f, gz * f); var b = ToScreen(gx * f + f, gz * f + f);
            var r = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            float t = Mathf.Max(1f, Mathf.Min(2f, r.width * .15f));
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, t), colour); EditorGUI.DrawRect(new Rect(r.x, r.yMax - t, r.width, t), colour);
            EditorGUI.DrawRect(new Rect(r.x, r.y, t, r.height), colour); EditorGUI.DrawRect(new Rect(r.xMax - t, r.y, t, r.height), colour);
        }
    }

    private void MoveLayerClick(int layer, bool up)
    {
        if (Doc == null) return;
        var skipped = new List<(int gx, int gz, PNGroundPaintSkip why)>();
        if (!Try(() =>
        {
            var result = Doc.MoveLayer(layer, up, LockedLayers, skipped);
            int to = up ? layer + 1 : layer - 1;
            Status = result.Changed == 0 && skipped.Count == 0 ? "Layer " + layer + " and layer " + to + " are the same everywhere: nothing moved."
                : "Layer " + layer + " moved " + (up ? "up" : "down") + " to " + to + ": " + result.Changed + " cells" + MoveSkipText(skipped) + ".";
            if (result.Changed > 0 && EditLayer == layer) EditLayer = to;
        })) return;
        Flash(skipped); Dirty(); bodyKey = ""; RefreshUi();
    }

    // The right-click menu of a ground chip in the Layers section.
    private void GroundChipMenu(ContextualMenuPopulateEvent e, string id)
    {
        if (Doc == null) return;
        int from = Doc.Data.Palette.ToList().IndexOf(id), to = GroundIndex >= 0 && GroundIndex < groundNames.Length ? Doc.Data.Palette.ToList().IndexOf(groundNames[GroundIndex]) : -1;
        bool ok = from >= 0 && to >= 0 && to != from;
        string with = ok ? Pretty(groundNames[to]) : "the chosen ground";
        var status = ok ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;
        e.menu.AppendAction("Replace " + Pretty(id) + " with " + with + "/On the whole map", a => ReplaceGround(id, -1, null), status);
        if (EditLayer >= 0) e.menu.AppendAction("Replace " + Pretty(id) + " with " + with + "/On layer " + EditLayer + " only", a => ReplaceGround(id, EditLayer, null), status);
        if (RegionSelected(out var region)) e.menu.AppendAction("Replace " + Pretty(id) + " with " + with + "/In the selected area", a => ReplaceGround(id, EditLayer, region), status);
        if (!ok) e.menu.AppendAction("Choose the new ground in the palette first", a => { }, DropdownMenuAction.Status.Disabled);
    }

    private void ReplaceGround(string fromId, int layer, PNGridRegion? region)
    {
        if (Doc == null) return;
        int from = Doc.Data.Palette.ToList().IndexOf(fromId);
        int to = Doc.Data.Palette.ToList().IndexOf(groundNames[GroundIndex]);
        if (from < 0 || to < 0) { Status = "This map's palette does not have " + (from < 0 ? fromId : groundNames[GroundIndex]) + "."; RefreshUi(); return; }
        var skipped = new List<(int gx, int gz, PNGroundPaintSkip why)>();
        if (!Try(() =>
        {
            var result = Doc.ReplaceGround(from, to, layer, region, LockedLayers, skipped);
            Status = "Replaced " + Pretty(fromId) + " with " + Pretty(groundNames[GroundIndex]) + (layer >= 0 ? " on layer " + layer : "") + (region.HasValue ? " in the area" : "") + ": " + result.Changed + " cells" + MoveSkipText(skipped) + ".";
            Remember(groundNames[GroundIndex]);
        })) return;
        Flash(skipped); Dirty(); bodyKey = ""; RefreshUi();
    }
}
#endif
