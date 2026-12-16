using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: Digging ground (Docs/ToolWorkPlan.md 2 and 4.2, TW4): one per grid world (PNGridPlacements.Ground), on the host and as a copy on a client. Work comes off the TOP layer of a 2 m ground cell; when none
//     is left the layer is taken away through the edit gateway (PNGridEdit.Dig), and `Dug` is raised only after the gateway did it, so a full queue or a cell that changed meanwhile never gives loot for nothing.
//     What can never be dug: a material without `work`, an indestructible one, the last layer of a cell, and the layer that lies right on an indestructible one (bedrock stays covered). Only the cells that
//     are half done are kept (at most MaxHalf; the one left alone the longest is forgotten first); a cell nobody works for PNWorkLimits.RecoverSeconds, or whose top layer changed, has all its work again.
//     Nothing of it is saved. A client holds what it is told (`Tell`, PNGridPlacementKind.GroundWork) and only draws it.
// VI: Đào nền: công trừ vào lớp TRÊN CÙNG của ô nền 2 m, hết thì gỡ lớp qua cổng sửa ô, gỡ xong mới báo `Dug` để rơi đồ. Không đào được: vật liệu không có `work`, vật liệu không phá được, lớp cuối, và lớp
//     nằm ngay trên đá gốc. Chỉ giữ các ô đang dở; bỏ đó một lúc hoặc lớp trên đổi thì đủ công lại. Không lưu. Máy khách chỉ giữ để vẽ.
public sealed class PNGroundWork
{
    public const int MaxHalf = 1024;
    private sealed class Half { public int Left, Whole, Layers; public ushort Material; public float Wait; public bool Digging; public byte Told; }
    private readonly PNGridWorldData data;
    private readonly PNGridEditor editor;
    private readonly PNGroundRules rules;
    private readonly EveRegistryHub hub;
    private readonly Dictionary<int, Half> half = new Dictionary<int, Half>();

    // Counts every change a client would be told about.
    public int Revision { get; private set; }
    public int HalfDone => half.Count;
    public IEnumerable<int> Cells => half.Keys;
    // The work left of a cell changed (a hit, it came back, a copy was told). `struck`: by a hit. Only the drawing listens.
    public event Action<int, bool> Changed;
    // One layer of this material left the ground cell (gx, gz). The drop service listens for the loot.
    public event Action<int, int, PNGroundDefinition> Dug;

    // `hub` may be null (a test without auto-shaping).
    public PNGroundWork(PNGridWorldData data, PNGridEditor editor, PNGroundRules rules, EveRegistryHub hub = null)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data)); this.editor = editor ?? throw new ArgumentNullException(nameof(editor)); this.rules = rules ?? throw new ArgumentNullException(nameof(rules)); this.hub = hub;
        editor.Applied += OnApplied; editor.Dug += OnDug;
    }

    public int CellOf(int x, int z) => z / data.GroundFactor * data.GroundColumns + x / data.GroundFactor;
    public (int X, int Z) At(int cell) => (cell % data.GroundColumns, cell / data.GroundColumns);
    public bool IsCell(int cell) => cell >= 0 && cell < data.GroundColumns * data.GroundRows;
    // The work left as a share of 255 (PNWorkShare); 255 for a cell nobody works.
    public byte ShareOf(int cell) => !half.TryGetValue(cell, out var h) ? PNWorkShare.Full : h.Told != 0 ? h.Told : PNWorkShare.Of(h.Left, h.Whole);
    public int LeftAt(int x, int z) { if (half.TryGetValue(CellOf(x, z), out var h) && h.Told == 0) return h.Left; return Top(x, z)?.Work?.Left ?? 0; }
    // The material a dig at navigation cell (x, z) would take; null for an empty cell.
    public PNGroundDefinition Top(int x, int z)
    {
        if (!data.InBounds(x, z)) return null;
        int gx = x / data.GroundFactor, gz = z / data.GroundFactor, n = data.LayerCount(gx, gz);
        return n == 0 ? null : rules.Material(data, data.Layer(gx, gz, n - 1).Material);
    }

    // Why nothing is dug at navigation cell (x, z) with this packet, or null when it is. The same on every machine that holds the cells; what only the host knows (bodies, guards) is asked apart.
    public string Unfit(int x, int z, PNWorkPacket packet)
    {
        var top = Top(x, z);
        if (top == null || !top.Diggable || data.IsSolid(x, z)) return PNRefusalCodes.GroundFixed;   // under a wall of the map the pointer is on the wall
        int gx = x / data.GroundFactor, gz = z / data.GroundFactor, n = data.LayerCount(gx, gz);
        if (n < 2) return PNRefusalCodes.GroundLast;
        var below = rules.Material(data, data.Layer(gx, gz, n - 2).Material); if (below == null || below.Indestructible) return PNRefusalCodes.GroundLast;
        return PNToolTargeting.Unfit(top.Work, packet);
    }

    // One hit. Broken: the last work came off and the layer is on its way out (Dug follows when the gateway has applied it).
    public PNWorkOutcome Work(int x, int z, PNWorkPacket packet)
    {
        if (packet == null) throw new ArgumentNullException(nameof(packet));
        if (Unfit(x, z, packet) != null) return PNWorkOutcome.Refused;
        int cell = CellOf(x, z), gx = x / data.GroundFactor, gz = z / data.GroundFactor, n = data.LayerCount(gx, gz); var layer = data.Layer(gx, gz, n - 1); var demand = Top(x, z).Work;
        if (half.TryGetValue(cell, out var h) && (h.Material != layer.Material || h.Layers != n)) { half.Remove(cell); h = null; }
        if (h != null && h.Digging) return PNWorkOutcome.None;   // someone else was quicker
        if (h == null)
        {
            if (half.Count >= MaxHalf) Forget(half.Where(p => !p.Value.Digging).OrderBy(p => p.Value.Wait).ThenBy(p => p.Key).Select(p => (int?)p.Key).FirstOrDefault());
            half[cell] = h = new Half { Left = demand.Left, Whole = demand.Left, Layers = n, Material = layer.Material };
        }
        h.Wait = PNWorkLimits.RecoverSeconds; h.Left = Math.Max(0, h.Left - packet.Amount);
        bool through = false;
        if (h.Left == 0)
        {
            h.Left = 1;   // until it is really gone; with a full queue the next hit tries again
            through = h.Digging = editor.Submit(new PNGridEditBatch().Add(PNGridEdit.Dig(gx * data.GroundFactor, gz * data.GroundFactor, n - 1, layer))).Accepted;
            if (through && hub != null) PNGroundAutoShaper.For(editor, hub).Request(gx, gz);   // what is left around is rounded again, as after laying
        }
        Revision++; Changed?.Invoke(cell, true);
        return through ? PNWorkOutcome.Broken : PNWorkOutcome.Worked;
    }

    // Only the authority calls it, with its game time.
    public void Recover(float delta)
    {
        if (half.Count == 0 || !(delta > 0)) return;
        foreach (var cell in half.Keys.ToList()) { var h = half[cell]; if (!h.Digging && (h.Wait -= delta) <= 0) Forget(cell); }
    }

    // A copy is told the work left of a cell; 255 takes it off the list. `hit`: it was just hit (it shakes); false = only how it is.
    public void Tell(int cell, byte share, bool hit = true)
    {
        if (!IsCell(cell)) throw new FormatException("Ground cell " + cell + " is outside the world.");
        if (share < 1) throw new FormatException("A work share is 1 to 255.");
        if (share == PNWorkShare.Full) { Forget(cell); return; }
        if (!half.TryGetValue(cell, out var h)) { if (half.Count >= MaxHalf) Forget(half.Keys.Min()); half[cell] = h = new Half { Told = PNWorkShare.Full }; }
        if (h.Told == share) return;
        bool struck = hit && share < h.Told; h.Told = share; Revision++; Changed?.Invoke(cell, struck);
    }

    private void Forget(int? cell) { if (cell.HasValue && half.Remove(cell.Value)) { Revision++; Changed?.Invoke(cell.Value, false); } }
    // A cell whose top is no longer the layer that was worked starts anew.
    private void OnApplied(IReadOnlyList<PNGridRegion> regions)
    {
        if (half.Count == 0) return;
        foreach (var cell in half.Keys.ToList())
        {
            var h = half[cell]; var (gx, gz) = At(cell); int n = data.LayerCount(gx, gz);
            if (!h.Digging && (n != h.Layers || data.Layer(gx, gz, n - 1).Material != h.Material)) Forget(cell);
        }
    }
    private void OnDug(PNGridEdit edit, bool done)
    {
        int gx = edit.X / data.GroundFactor, gz = edit.Z / data.GroundFactor;
        Forget(gz * data.GroundColumns + gx);
        if (done && rules.Material(data, edit.Layers[0].Material) is PNGroundDefinition material) Dug?.Invoke(gx, gz, material);
    }
}
