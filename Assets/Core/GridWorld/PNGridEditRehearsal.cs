using System;
using System.Linq;

// EN: Edits of every kind on a small world nobody sees, once per run of the game and under the loading cover (Docs/PlaceablePagesPlan.md 17). A PC build compiles code the first time it is called: the first cell anybody
//     dug or laid took a frame of 32 ms, the next ones 0.1 ms. Nothing of the real world is touched: its palette and shapes are copied, its material rules are only asked.
// VI: Sửa thử đủ loại ô trên một thế giới nhỏ không ai thấy, một lần dưới màn chờ, để lần đào đầu tiên trong game không bị khựng (bản PC dịch mã ở lần gọi đầu).
public static class PNGridEditRehearsal
{
    private static bool done;
    public static int Applied { get; private set; }     // edits taken the last time (checks)

    // `kind` tells the terrains of the palette apart: with it the trial has a border between two of them. `shown` gets the small world before the first edit and after each one (the Unity side builds its chunk then).
    public static bool Once(PNGridWorldData like, PNGroundRules rules, Func<int, int> kind = null, Action<PNGridWorldData> shown = null) { if (done) return false; done = true; Run(like, rules, kind, shown); return true; }

    public static void Run(PNGridWorldData like, PNGroundRules rules, Func<int, int> kind = null, Action<PNGridWorldData> shown = null)
    {
        if (like == null) throw new ArgumentNullException(nameof(like));
        var data = new PNGridWorldData(new PNGridWorldDescriptor(PNGridWorldLimits.MinCells, PNGridWorldLimits.MinCells, like.CellSize, "project_n:edit_rehearsal", 0), like.Palette); for (int i = 1; i < like.Shapes.Count; i++) data.AddShape(like.Shapes[i]);
        var solid = Enumerable.Range(0, data.Palette.Count).Where(i => i != data.VoidIndex).ToArray(); if (solid.Length == 0) return;
        int other = kind == null ? -1 : Array.FindIndex(solid, i => kind(i) != kind(solid[0])); PNGroundLayer low = PNGroundLayer.Square((ushort)solid[0]), top = PNGroundLayer.Square((ushort)solid[other > 0 ? other : Math.Min(1, solid.Length - 1)]);
        for (int z = 0; z < data.GroundRows; z++) for (int x = 0; x < data.GroundColumns; x++) data.SetStack(x, z, new[] { low });
        shown?.Invoke(data);
        var regions = new System.Collections.Generic.List<PNGridRegion>(); int f = data.GroundFactor; Applied = 0;
        // With the rules the way a player's edit goes (one that they refuse is refused); without them so that every kind is really applied.
        foreach (var asked in new[] { rules, null })
        {
            // Those who listen to a real world's edits listen here too: the things that lean on something near, and the half dug cells.
            var editor = new PNGridEditor(data) { GroundRules = asked }; new PNGridPlacements(data, editor, _ => true) { Dislodges = true }; if (asked != null) new PNGroundWork(data, editor, asked);
            Do(new PNGridEditBatch().Add(PNGridEdit.GroundStack(f, f, new[] { low, top }))); Do(new PNGridEditBatch().Add(PNGridEdit.Shape(f, f, 1, Math.Min(1, data.Shapes.Count - 1)))); Do(new PNGridEditBatch().Add(PNGridEdit.Dig(f, f, 1, top)));
            Do(new PNGridEditBatch().Add(PNGridEdit.SetLayer(f * 2, f, 1, top)).Add(PNGridEdit.SetLayer(f * 5, f * 5, 1, top))); Do(new PNGridEditBatch().Add(PNGridEdit.RemoveLayer(f * 2, f, 1))); Do(new PNGridEditBatch().AddGround(f, f, low.Material).AddSolid(3, 3, true)); Do(new PNGridEditBatch().AddSolid(3, 3, false));
            void Do(PNGridEditBatch batch) { if (!editor.Submit(batch).Accepted) return; regions.Clear(); Applied += editor.Tick(PNGridEditLimits.MaxCellsPerTickTimed, regions, long.MaxValue, 1); shown?.Invoke(data); }
        }
    }
}
