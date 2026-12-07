#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// EN: Copy and paste of ground in the map tool (Docs/GroundSurfacePlan.md 10.8): drag with the Select tool to mark an area, Ctrl+C copies its ground (PNGridMapDoc.CopyGround: only the
//     ground, user decision), Ctrl+V (or right click > Paste here) starts pasting: the clip follows the cursor, R turns it, F mirrors it, a click pastes (Shift + click: only the clip's top
//     layer, on top of the ground there), Esc stops. The clip stays while the editor runs, so it can go to another map. "Copy whole area" (Ctrl+Shift+C) copies the ground, heights, walls and
//     things as the stamp "clip" (the generator's stamps); Ctrl+V pastes the last copy of either kind, R and F turn and mirror both.
// VI: Sao chép/dán nền: kéo bằng công cụ Chọn để khoanh vùng, Ctrl+C chép nền, Ctrl+V dán (bóng theo chuột, R xoay, F lật, bấm để dán, Shift + bấm để chồng lên trên, Esc dừng).
public sealed partial class PNGridMapEditorWindow
{
    private PNGridRegion? selArea;                  // navigation cells, snapped to ground cells
    private static PNGroundClip groundClip;         // kept over maps while the editor runs
    private PNGroundClip pasteClip;                 // the clip turned as it will be pasted, or null when not pasting
    private int pasteTurns; private bool pasteMirror;

    // A whole-area copy is the stamp "clip" (it can also be saved, loaded and used by the generator); the last copy of either kind is what Ctrl+V pastes.
    private PNGridStamp pasteStamp; private bool wholeCopied;

    public bool Pasting => pasteClip != null || pasteStamp != null;
    private int PasteColumns => pasteStamp != null ? pasteStamp.Width / pasteStamp.GroundFactor : pasteClip.Width;
    private int PasteRows => pasteStamp != null ? pasteStamp.Depth / pasteStamp.GroundFactor : pasteClip.Depth;
    private bool HasCopy => wholeCopied ? Stamps.ContainsKey("clip") : groundClip != null;
    private bool RegionSelected(out PNGridRegion region) { region = selArea ?? default; return selArea.HasValue; }

    private void SetArea(PNGridRegion region)
    {
        int f = Doc.Data.GroundFactor;
        selArea = new PNGridRegion(region.X0 / f * f, region.Z0 / f * f, Math.Min(Doc.Data.Width - 1, (region.X1 / f + 1) * f - 1), Math.Min(Doc.Data.Depth - 1, (region.Z1 / f + 1) * f - 1));
        Status = "Area " + selArea.Value.Width / f + " x " + selArea.Value.Depth / f + " ground cells: Ctrl+C copies its ground; right click a ground chip in Layers to replace a ground inside it.";
        cardKey = "";
    }

    public bool CopyArea()
    {
        if (Doc == null || !selArea.HasValue) { Status = "Drag with the Select tool to mark an area first."; return false; }
        return Try(() =>
        {
            groundClip = Doc.CopyGround(selArea.Value); wholeCopied = false; StopPaste();
            Status = "Copied the ground of " + groundClip.Width + " x " + groundClip.Depth + " cells (" + groundClip.LayerCount + " layers). Ctrl+V to paste.";
            cardKey = "";
        });
    }

    public bool CopyWholeArea()
    {
        if (Doc == null || !selArea.HasValue) { Status = "Drag with the Select tool to mark an area first."; return false; }
        return Try(() =>
        {
            var stamp = Doc.Copy(selArea.Value); StopPaste(); Stamps["clip"] = stamp; wholeCopied = true;
            Status = "Copied the whole area: " + stamp.Width / stamp.GroundFactor + " x " + stamp.Depth / stamp.GroundFactor + " ground cells, " + stamp.Things.Count + " things. Ctrl+V to paste.";
            cardKey = "";
        });
    }

    public bool StartPaste()
    {
        if (Doc == null) return false;
        if (!HasCopy) { Status = "Copy an area first (Select tool: drag, then Ctrl+C, or Ctrl+Shift+C for the whole area)."; return false; }
        pasteTurns = 0; pasteMirror = false; pasteClip = wholeCopied ? null : groundClip; pasteStamp = wholeCopied ? Stamps["clip"] : null;
        Status = PasteHint(); cardKey = ""; Redraw(); return true;
    }

    public void StopPaste() { if (!Pasting) return; pasteClip = null; pasteStamp = null; Status = "Paste ended."; cardKey = ""; Redraw(); }

    private string PasteHint() => "Pasting " + (pasteStamp != null ? "the whole area " : "ground ") + PasteColumns + " x " + PasteRows + " (turned " + pasteTurns * 90 + "°" + (pasteMirror ? ", mirrored" : "") + "): click to paste" + (pasteStamp != null ? " (replaces the ground, walls, heights and things there)" : ", Shift + click puts only the top layer on top of the ground there") + ", R turns, F mirrors, Esc stops.";

    public void TurnPaste(bool mirror)
    {
        if (!Pasting) return;
        // The clip is mirrored first and turned after, so flipping what is on screen left-right also reverses the turn.
        if (mirror) { pasteMirror = !pasteMirror; pasteTurns = (4 - pasteTurns) & 3; } else pasteTurns = (pasteTurns + 1) & 3;
        Try(() => { if (pasteStamp != null) pasteStamp = Doc.TurnStamp(Stamps["clip"], pasteTurns, pasteMirror); else pasteClip = Doc.TurnClip(groundClip, pasteTurns, pasteMirror); });
        Status = PasteHint(); Redraw();
    }

    // The lower-left ground cell of the clip when the cursor is on navigation cell (x, z): the clip is centred on the cursor.
    private (int gx, int gz) PasteCorner(int x, int z)
    {
        int f = Doc.Data.GroundFactor;
        return (x / f - (PasteColumns - 1) / 2, z / f - (PasteRows - 1) / 2);
    }

    public bool PasteAt(int x, int z, bool onTop)
    {
        if (Doc == null || !Pasting) return false;
        var skipped = new List<(int gx, int gz, PNGroundPaintSkip why)>();
        var (gx, gz) = PasteCorner(x, z);
        bool ok = Try(() =>
        {
            if (pasteStamp != null)
            {
                int f = Doc.Data.GroundFactor;
                Doc.Paste(pasteStamp, gx * f, gz * f);
                Status = "Pasted the whole area. " + PasteHint();
                return;
            }
            var result = Doc.PasteGround(pasteClip, gx, gz, onTop, LockedLayers, skipped);
            Status = "Pasted" + (onTop ? " on top" : "") + ": " + result.Changed + " cells" + MoveSkipText(skipped) + ". " + PasteHint();
        });
        Flash(skipped); Dirty(); bodyKey = ""; RefreshUi();
        return ok;
    }

    partial void AddCellMenuItems(GenericMenu menu, int x, int z)
    {
        menu.AddSeparator("");
        if (HasCopy && Doc != null) menu.AddItem(new GUIContent("Paste here"), false, () => { if (!Pasting) StartPaste(); PasteAt(x, z, false); });
        else menu.AddDisabledItem(new GUIContent("Paste here"));
        if (selArea.HasValue) { menu.AddItem(new GUIContent("Copy the area's ground"), false, () => CopyArea()); menu.AddItem(new GUIContent("Copy the whole area"), false, () => CopyWholeArea()); menu.AddItem(new GUIContent("Clear the area"), false, () => { selArea = null; cardKey = ""; Redraw(); RefreshUi(); }); }
    }

    // The card of the Select tool while an area is marked or a clip waits.
    private void AreaCard(VisualElement c)
    {
        int f = Doc.Data.GroundFactor;
        if (selArea.HasValue)
        {
            c.Add(Text("Area", bold: true));
            c.Add(Text(selArea.Value.Width / f + " x " + selArea.Value.Depth / f + " ground cells from (" + selArea.Value.X0 + "," + selArea.Value.Z0 + ")", true));
        }
        var row = Row(); row.style.marginTop = 6; row.style.flexWrap = Wrap.Wrap; c.Add(row);
        Button B(string text, string tip, Action click, bool enabled = true) { var b = Chip(text, click, false); b.tooltip = tip; b.style.fontSize = 11; b.SetEnabled(enabled); row.Add(b); return b; }
        B("Copy ground", "Ctrl+C: only the ground (layers, shapes, surfaces); heights, walls and things are not copied", () => { CopyArea(); RefreshUi(); }, selArea.HasValue);
        B("Copy whole area", "Ctrl+Shift+C: ground, heights, walls and things (at most " + PNGridStamp.MaxSide + " cells on a side)", () => { CopyWholeArea(); RefreshUi(); }, selArea.HasValue);
        B(Pasting ? "Stop pasting" : "Paste", "Ctrl+V pastes the last copy; R turns, F mirrors", () => { if (Pasting) StopPaste(); else StartPaste(); RefreshUi(); }, HasCopy);
        B("Clear area", "Forget the marked area", () => { selArea = null; cardKey = ""; Redraw(); RefreshUi(); }, selArea.HasValue);
        if (HasCopy)
        {
            var t = Text(wholeCopied ? "Copied: whole area " + Stamps["clip"].Width / Stamps["clip"].GroundFactor + " x " + Stamps["clip"].Depth / Stamps["clip"].GroundFactor + " ground cells"
                : "Copied: ground " + groundClip.Width + " x " + groundClip.Depth + " cells", true);
            t.style.marginTop = 4; c.Add(t);
        }
    }

    // On the 2D canvas: the marked area (dashed) and the clip under the cursor while pasting.
    private void DrawAreaAndPaste()
    {
        if (Doc == null) return;
        var accent = new Color(.35f, .75f, 1f, .95f);
        if (selArea.HasValue)
        {
            var r = RegionRect(selArea.Value);
            for (float x = r.x; x < r.xMax; x += 10) { EditorGUI.DrawRect(new Rect(x, r.y, Mathf.Min(6, r.xMax - x), 2), accent); EditorGUI.DrawRect(new Rect(x, r.yMax - 2, Mathf.Min(6, r.xMax - x), 2), accent); }
            for (float y = r.y; y < r.yMax; y += 10) { EditorGUI.DrawRect(new Rect(r.x, y, 2, Mathf.Min(6, r.yMax - y)), accent); EditorGUI.DrawRect(new Rect(r.xMax - 2, y, 2, Mathf.Min(6, r.yMax - y)), accent); }
        }
        if (!Pasting || hoverX < 0) return;
        if (pasteStamp != null) { DrawStampGhost(pasteStamp, accent); return; }
        int f = Doc.Data.GroundFactor; var (gx, gz) = PasteCorner(hoverX, hoverZ);
        var palette = Doc.Data.Palette.ToList(); bool pictures = pasteClip.Width * pasteClip.Depth <= 4096;
        for (int z = 0; z < pasteClip.Depth; z++) for (int x = 0; x < pasteClip.Width; x++)
        {
            var stack = pasteClip.At(x, z); if (stack.Length == 0) continue;
            var cell = RegionRect(new PNGridRegion((gx + x) * f, (gz + z) * f, (gx + x) * f + f - 1, (gz + z) * f + f - 1));
            int i = Array.IndexOf(groundNames, stack[stack.Length - 1].Material);
            var picture = pictures && i >= 0 ? MaterialThumb(i) : null;
            if (picture != null) GUI.DrawTexture(cell, picture, ScaleMode.StretchToFill, true, 0, new Color(1, 1, 1, .7f), 0, 0);
            else EditorGUI.DrawRect(cell, new Color(1, 1, 1, .3f));
        }
        var all = RegionRect(new PNGridRegion(gx * f, gz * f, (gx + pasteClip.Width) * f - 1, (gz + pasteClip.Depth) * f - 1));
        EditorGUI.DrawRect(new Rect(all.x, all.y, all.width, 2), accent); EditorGUI.DrawRect(new Rect(all.x, all.yMax - 2, all.width, 2), accent);
        EditorGUI.DrawRect(new Rect(all.x, all.y, 2, all.height), accent); EditorGUI.DrawRect(new Rect(all.xMax - 2, all.y, 2, all.height), accent);
    }

    // The whole-area ghost: the top ground of every ground cell, the walls darkened, the things outlined; a red frame when it would not fit.
    private void DrawStampGhost(PNGridStamp stamp, Color accent)
    {
        int f = Doc.Data.GroundFactor; var (gx, gz) = PasteCorner(hoverX, hoverZ);
        int x0 = gx * f, z0 = gz * f;
        var all = RegionRect(new PNGridRegion(x0, z0, x0 + stamp.Width - 1, z0 + stamp.Depth - 1));
        if (stamp.GroundFactor == f)
            for (int z = 0; z < stamp.Depth / f; z++) for (int x = 0; x < stamp.Width / f; x++)
            {
                var stack = stamp.StackAt(x, z); if (stack.Count == 0) continue;
                var cell = RegionRect(new PNGridRegion(x0 + x * f, z0 + z * f, x0 + x * f + f - 1, z0 + z * f + f - 1));
                int i = Array.IndexOf(groundNames, stamp.Palette[stack[stack.Count - 1].Material]);
                var picture = i >= 0 ? MaterialThumb(i) : null;
                if (picture != null) GUI.DrawTexture(cell, picture, ScaleMode.StretchToFill, true, 0, new Color(1, 1, 1, .7f), 0, 0);
                else EditorGUI.DrawRect(cell, new Color(1, 1, 1, .3f));
            }
        for (int z = 0; z < stamp.Depth; z++) for (int x = 0; x < stamp.Width; x++)
            if (stamp.SolidAt(x, z)) EditorGUI.DrawRect(RegionRect(new PNGridRegion(x0 + x, z0 + z, x0 + x, z0 + z)), new Color(0, 0, 0, .5f));
        foreach (var t in stamp.Things)
        {
            int i = Array.IndexOf(thingNames, t.Definition); bool side = (t.Direction & 1) == 1;
            int w = i < 0 ? 1 : side ? things[i].Settings.Depth : things[i].Settings.Width, d = i < 0 ? 1 : side ? things[i].Settings.Width : things[i].Settings.Depth;
            Frame(RegionRect(new PNGridRegion(x0 + t.X, z0 + t.Z, x0 + t.X + w - 1, z0 + t.Z + d - 1)), new Color(1f, .8f, .3f, .95f));
        }
        bool fits = x0 >= 0 && z0 >= 0 && x0 + stamp.Width <= Doc.Data.Width && z0 + stamp.Depth <= Doc.Data.Depth;
        Frame(all, fits ? accent : new Color(1f, .25f, .2f, .95f));
    }

    private static void Frame(Rect r, Color colour)
    {
        EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 2), colour); EditorGUI.DrawRect(new Rect(r.x, r.yMax - 2, r.width, 2), colour);
        EditorGUI.DrawRect(new Rect(r.x, r.y, 2, r.height), colour); EditorGUI.DrawRect(new Rect(r.xMax - 2, r.y, 2, r.height), colour);
    }
}
#endif
