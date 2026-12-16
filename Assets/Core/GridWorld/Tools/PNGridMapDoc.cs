using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: The map tool's core (Docs/SandboxPlan.md, step G9). A document is an OFFLINE grid world (cells, placed things, the map block with spawn points, gates, zones and groups) edited through the same gateway as a
//     running world (`PNGridEditor`, `PNGridPlacements`), so a tool can never make a state that a live world cannot reach. Every operation is one undoable step; a compound step (a pasted stamp) is one step too.
//     Pure C#, no Unity: the Editor window and the in-game UI are only faces for this class, and the smoke suite checks it. The result is a `PNGridWorldSnapshot` (the file format of step G7 plus the optional
//     map block), so a map file and a saved world are the same kind of file.
// VI: Lõi công cụ dựng map (G9). Tài liệu là world lưới NGOẠI TUYẾN, sửa qua cùng cổng (`PNGridEditor`, `PNGridPlacements`) nên công cụ không thể tạo trạng thái mà world chạy không đạt tới. Mỗi thao tác là một bước hoàn tác được.
public enum PNMapIssueLevel { Error, Warning }

public sealed class PNMapIssue
{
    public PNMapIssueLevel Level;
    public string Code, Message;
    public int X = -1, Z = -1;
    public override string ToString() => (Level == PNMapIssueLevel.Error ? "error " : "warning ") + Code + ": " + Message + (X >= 0 ? " at (" + X + "," + Z + ")" : "");
}

public sealed partial class PNGridMapDoc
{
    public const int MaxUndo = 256, MaxCellsPerSlice = 60000;
    private sealed class Step { public string Name; public Action Undo, Redo; public object Stroke; public List<Step> Parts; }

    public PNGridWorldDescriptor Descriptor { get; }
    public PNGridWorldData Data { get; }
    public PNGridEditor Editor { get; }
    public PNGridPlacements Placements { get; }
    public PNGridMapMeta Meta { get; private set; } = new PNGridMapMeta();
    public IReadOnlyList<string> Palette => Data.Palette;
    public bool Dirty { get; private set; }
    public int UndoCount => undo.Count;
    public int RedoCount => redo.Count;
    // Goes up with every change, undo and redo (a dab that joins a stroke leaves UndoCount as it is): what a view compares to know that it is old.
    public int Revision { get; private set; }
    public string LastUndoName => undo.Count == 0 ? null : undo[undo.Count - 1].Name;

    private readonly bool[] walkable;
    private readonly Func<string, PNPlaceableDefinition> resolve;
    private readonly List<Step> undo = new List<Step>(), redo = new List<Step>();
    private List<Step> compound;
    private object joining;
    private readonly List<PNGridRegion> scratch = new List<PNGridRegion>();

    // `walkable[i]`: palette entry i can be walked on (and built on). `resolve(id)`: the placeable definition of that id, or null.
    public PNGridMapDoc(PNGridWorldDescriptor descriptor, IReadOnlyList<string> palette, bool[] walkable, Func<string, PNPlaceableDefinition> resolve)
    {
        Descriptor = (descriptor ?? throw new ArgumentNullException(nameof(descriptor))).WithoutRestore();
        Data = new PNGridWorldData(Descriptor, palette ?? throw new ArgumentNullException(nameof(palette)));
        if (walkable == null || walkable.Length != Data.Palette.Count) throw new ArgumentException("One walkability flag per palette entry is required.", nameof(walkable));
        this.walkable = (bool[])walkable.Clone();
        this.resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        Editor = new PNGridEditor(Data) { AllowHeight = true };
        Placements = new PNGridPlacements(Data, Editor, index => index >= 0 && index < this.walkable.Length && this.walkable[index]);
    }

    // Opens a map file (or a saved world): cells, placed things and the map block.
    // `world` (optional, PL9): the descriptor of the world the map is built for (same shape), so steps run on it see the world's seed and scatter factors.
    public static PNGridMapDoc FromSnapshot(PNGridWorldSnapshot snapshot, bool[] walkable, Func<string, PNPlaceableDefinition> resolve, PNGridMapContent content = null, PNGridWorldDescriptor world = null)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        if (world != null && (world.Width != snapshot.Descriptor.Width || world.Depth != snapshot.Descriptor.Depth || world.CellSize != snapshot.Descriptor.CellSize)) throw new FormatException("The map is " + snapshot.Descriptor.Width + " x " + snapshot.Descriptor.Depth + " cells of " + snapshot.Descriptor.CellSize + " m; the world is not.");
        var doc = new PNGridMapDoc(world ?? snapshot.Descriptor, snapshot.Palette, walkable, resolve);
        snapshot.ApplyAll(doc.Data, content == null ? (Func<string, PNGroundShape>)null : content.Shape);
        foreach (var item in snapshot.Placed)
        {
            var definition = resolve(item.Definition) ?? throw new FormatException("The map places " + item.Definition + ", which this game does not register.");
            doc.Placements.Restore(definition, item.Id, item.X, item.Z, item.Direction, item.Health, item.Key, item.Fine, item.Style);
        }
        foreach (var id in doc.Data.AllDecor.Select(x => x.Definition).Distinct(StringComparer.Ordinal))
            if (resolve(id)?.Settings.Decor != true) throw new FormatException("The map has decor " + id + ", which this game does not register as decor.");
        if (snapshot.Meta != null) doc.Meta = snapshot.Meta.Clone();
        doc.Content = content;
        doc.Dirty = false;
        return doc;
    }

    public PNGridWorldSnapshot ToSnapshot()
    {
        var placed = Placements.All.OrderBy(x => x.Id).Select(x => new PNGridSavedPlacement { Id = x.Id, Definition = x.Definition.Id.ToString(), X = x.X, Z = x.Z, Direction = x.Direction, Health = x.Health, Key = x.Key, Fine = x.Fine, Style = x.Style }).ToList();
        return PNGridWorldSnapshot.Build(Data, Descriptor, placed, null, Meta.IsEmpty ? null : Meta.Clone());
    }

    public void MarkSaved() { Dirty = false; }
    public void MarkUnsaved() { Dirty = true; }   // a copy reopened in place of the file it came from (the map tool after a script reload)

    // ---- steps and undo ----
    private void Do(string name, Action redoAction, Action undoAction)
    {
        redoAction();
        var step = new Step { Name = name, Undo = undoAction, Redo = redoAction };
        if (compound != null) { compound.Add(step); return; }
        Push(step);
    }
    private void Push(Step step)
    {
        redo.Clear(); Dirty = true; Revision++;
        if (joining != null)
        {
            var last = undo.Count == 0 ? null : undo[undo.Count - 1];
            if (last != null && ReferenceEquals(last.Stroke, joining)) { last.Parts.Add(step); return; }
            step = Joined(step, joining);
        }
        undo.Add(step); if (undo.Count > MaxUndo) undo.RemoveAt(0);
    }
    private static Step Joined(Step first, object stroke)
    {
        var parts = new List<Step> { first };
        return new Step { Name = first.Name, Stroke = stroke, Parts = parts, Undo = () => { for (int i = parts.Count - 1; i >= 0; i--) parts[i].Undo(); }, Redo = () => { foreach (var s in parts) s.Redo(); } };
    }
    // Runs `body` as a part of a stroke: what calls with the same `stroke` object do one after another is ONE undoable step. Anything done in between (another tool, an undo) ends it: the next part starts a new step.
    public void InStroke(object stroke, Action body)
    {
        if (stroke == null) throw new ArgumentNullException(nameof(stroke));
        var before = joining; joining = stroke;
        try { body(); } finally { joining = before; }
    }
    // Runs `body`; everything it does becomes ONE undoable step. A failure inside rolls the already done parts back and rethrows.
    public void Compound(string name, Action body)
    {
        if (compound != null) { body(); return; }
        compound = new List<Step>();
        var done = compound;
        try { body(); }
        catch { compound = null; for (int i = done.Count - 1; i >= 0; i--) done[i].Undo(); throw; }
        compound = null;
        if (done.Count == 0) return;
        Push(new Step
        {
            Name = name,
            Undo = () => { for (int i = done.Count - 1; i >= 0; i--) done[i].Undo(); },
            Redo = () => { foreach (var s in done) s.Redo(); }
        });
    }
    public bool Undo()
    {
        if (undo.Count == 0) return false;
        var step = undo[undo.Count - 1]; undo.RemoveAt(undo.Count - 1);
        step.Undo(); redo.Add(step); Dirty = true; Revision++; return true;
    }
    public bool Redo()
    {
        if (redo.Count == 0) return false;
        var step = redo[redo.Count - 1]; redo.RemoveAt(redo.Count - 1);
        step.Redo(); undo.Add(step); Dirty = true; Revision++; return true;
    }

    // ---- cell edits through the gateway ----
    // Applies edits as 64 x 64 tile batches and drains the queue (a document has no frame to spread them over).
    private void Apply(IReadOnlyList<PNGridEdit> edits)
    {
        var tiles = new Dictionary<long, PNGridEditBatch>(); int queued = 0;
        void Flush()
        {
            if (tiles.Count == 0) return;
            var result = Editor.SubmitGroup(tiles.Values.ToList());
            if (!result.Accepted) throw new InvalidOperationException(result.Reason);
            tiles.Clear(); queued = 0;
            while (Editor.QueuedCells > 0) { scratch.Clear(); Editor.Tick(PNGridEditLimits.MaxCellsPerTick, scratch); }
        }
        foreach (var e in edits)
        {
            long key = ((long)(e.Z >> 6) << 32) | (uint)(e.X >> 6);
            if (!tiles.TryGetValue(key, out var batch)) tiles[key] = batch = new PNGridEditBatch();
            switch (e.Kind)
            {
                case PNGridEditKind.Solid: batch.AddSolid(e.X, e.Z, e.Value != 0); break;
                case PNGridEditKind.Ground: batch.AddGround(e.X, e.Z, e.Value); break;
                case PNGridEditKind.Height: batch.AddHeight(e.X, e.Z, e.Value); break;
                default: batch.Add(e); break;
            }
            if (++queued >= MaxCellsPerSlice) Flush();
        }
        Flush();
    }

    // Edits that really change something, with the values they replace.
    // Several cell edits as one undoable step (the generator and the UI use it). Cells that already hold the value are skipped.
    public void Edit(string name, IEnumerable<PNGridEdit> wanted) => Change(name, wanted);

    private void Change(string name, IEnumerable<PNGridEdit> wanted)
    {
        var forward = new List<PNGridEdit>(); var backward = new List<PNGridEdit>(); var ground = new List<PNGridEdit>(); var seenGround = new HashSet<long>();
        foreach (var e in wanted)
        {
            switch (e.Kind)
            {
                case PNGridEditKind.Solid:
                    if (Data.IsSolid(e.X, e.Z) == (e.Value != 0)) continue;
                    forward.Add(e); backward.Add(new PNGridEdit(PNGridEditKind.Solid, e.X, e.Z, e.Value != 0 ? 0 : 1)); break;
                case PNGridEditKind.Ground:
                case PNGridEditKind.GroundStack:
                {
                    // A ground cell takes the first edit that names it. Multi-cell shapes under it split (GS7); undo puts every touched stack back.
                    int gx = e.X / Data.GroundFactor, gz = e.Z / Data.GroundFactor;
                    var target = e.Kind == PNGridEditKind.GroundStack ? e.Layers.ToArray() : e.Value == Data.VoidIndex ? new PNGroundLayer[0] : new[] { PNGroundLayer.Square((ushort)e.Value) };
                    var current = Data.Stack(gx, gz);
                    if (current.SequenceEqual(target) || !seenGround.Add(((long)gz << 32) | (uint)gx)) continue;
                    ground.Add(PNGridEdit.GroundStack(gx * Data.GroundFactor, gz * Data.GroundFactor, target)); break;
                }
                case PNGridEditKind.GroundLayer:
                case PNGridEditKind.GroundShape:
                    ground.Add(e); break;
                default:
                    if (Data.HeightRaw(e.X, e.Z) == e.Value) continue;
                    forward.Add(e); backward.Add(new PNGridEdit(PNGridEditKind.Height, e.X, e.Z, Data.HeightRaw(e.X, e.Z))); break;
            }
        }
        if (forward.Count == 0 && ground.Count == 0) return;
        Compound(name, () =>
        {
            if (forward.Count > 0) Do(name, () => Apply(forward), () => Apply(backward));
            if (ground.Count > 0) GroundEdits(name, ground);
        });
    }

    private PNGridRegion Clip(PNGridRegion region)
    {
        var r = region.Clip(Data.Width, Data.Depth);
        if (!r.IsValid) throw new ArgumentException("The region is outside the world.");
        return r;
    }

    public void PaintGround(PNGridRegion region, int paletteIndex)
    {
        if (paletteIndex < 0 || paletteIndex >= Data.Palette.Count) throw new ArgumentOutOfRangeException(nameof(paletteIndex));
        var r = Clip(region);
        Change("paint ground", Cells(r, (x, z) => new PNGridEdit(PNGridEditKind.Ground, x, z, paletteIndex)));
    }

    // Walls on or off. A cell under a placed thing is refused (take the thing away first): its footprint and the cells must agree.
    public void SetSolid(PNGridRegion region, bool value)
    {
        var r = Clip(region);
        var inside = Placements.InRegion(r).FirstOrDefault(t => value || t.Definition.Settings.BlocksPath);
        if (inside != null) throw new InvalidOperationException("A " + inside.Definition.Id + " stands in the region; remove it first.");
        Change(value ? "draw wall" : "erase wall", Cells(r, (x, z) => new PNGridEdit(PNGridEditKind.Solid, x, z, value ? 1 : 0)));
    }

    public void SetHeight(PNGridRegion region, int raw)
    {
        var r = Clip(region);
        Change("set height", Cells(r, (x, z) => new PNGridEdit(PNGridEditKind.Height, x, z, raw)));
    }

    private static IEnumerable<PNGridEdit> Cells(PNGridRegion r, Func<int, int, PNGridEdit> make)
    {
        for (int z = r.Z0; z <= r.Z1; z++) for (int x = r.X0; x <= r.X1; x++) yield return make(x, z);
    }

    // The placeable definition of an id (the document's resolver), or null.
    public PNPlaceableDefinition Definition(string id) => resolve(id);

    // ---- placed things ----
    // PL7: a decor (`decor: true`) goes into the map's decor list instead (PlaceDecor, at the cell's centre) and the result is null.
    public PNPlacedObject Place(string definitionId, int x, int z, int direction, int style = 0)
    {
        var definition = resolve(definitionId) ?? throw new ArgumentException("No such placeable: " + definitionId);
        if (definition.Settings.Decor)
        {
            if (!Data.InBounds(x, z)) throw new InvalidOperationException("The cell is outside the world.");
            PlaceDecor(definitionId, PNPlacementFine.CellCentre(x, Data.GroundFactor), PNPlacementFine.CellCentre(z, Data.GroundFactor), direction, style);
            return null;
        }
        if (!Placements.CanPlace(definition, x, z, direction, out string reason)) throw new InvalidOperationException(reason);
        PNPlacedObject placed = null;
        Do("place " + definitionId, () =>
        {
            if (!Placements.TryPlace(definition, x, z, direction, null, style, out placed, out string why)) throw new InvalidOperationException(why);
            Drain();
        }, () => { Placements.Remove(placed.Id); Drain(); });
        return placed;
    }

    // Places a thing with an interactable under an authored key (G9c). The key is checked before anything changes.
    // PL2: a small thing at a fine position (its centre in ticks, PNPlacementFine).
    public PNPlacedObject PlaceSmall(string definitionId, int px, int pz, int direction, int style = 0)
    {
        var definition = resolve(definitionId) ?? throw new ArgumentException("No such placeable: " + definitionId);
        if (definition.Settings.Decor) { PlaceDecor(definitionId, px, pz, direction, style); return null; }
        var check = Placements.CheckSmall(definition, px, pz, direction); if (!check.Ok) throw new InvalidOperationException(check.Detail);
        PNPlacedObject placed = null;
        Do("place " + definitionId, () => { if (!Placements.TryPlaceSmall(definition, px, pz, direction, null, style, out placed, out string why)) throw new InvalidOperationException(why); },
            () => Placements.Remove(placed.Id));
        return placed;
    }

    public PNPlacedObject Place(string definitionId, int x, int z, int direction, string key)
    {
        var definition = resolve(definitionId) ?? throw new ArgumentException("No such placeable: " + definitionId);
        if (!Placements.CanPlace(definition, x, z, direction, out string reason)) throw new InvalidOperationException(reason);
        PNPlacedObject placed = null;
        Do("place " + definitionId, () =>
        {
            if (!Placements.TryPlace(definition, x, z, direction, key, out placed, out string why)) throw new InvalidOperationException(why);
            Drain();
        }, () => { Placements.Remove(placed.Id); Drain(); });
        return placed;
    }

    // Gives the thing at a cell another authored key (null or empty = the generated one).
    public void SetKey(int x, int z, string key)
    {
        var thing = Placements.At(x, z) ?? throw new ArgumentException("No thing at (" + x + "," + z + ").");
        key = string.IsNullOrEmpty(key) ? null : key; var before = thing.Key; int id = thing.Id;
        if (before == key) return;
        Do("key of " + thing.Definition.Id, () => { if (!Placements.SetKey(id, key, out string why)) throw new InvalidOperationException(why); }, () => Placements.SetKey(id, before, out _));
    }

    // ---- decor (PL7, Docs/PlaceablePlan.md 3.9) ----
    // Puts a decor into the map's decor list (no id, no code; it travels with its chunk). Its shape stays inside the world; nothing else is asked (it takes no room). One undo step.
    public PNGridDecor PlaceDecor(string definitionId, int px, int pz, int direction = 0, int style = 0, int liftCentimetres = 0)
    {
        var definition = resolve(definitionId) ?? throw new ArgumentException("No such placeable: " + definitionId);
        if (!definition.Settings.Decor) throw new ArgumentException(definitionId + " is not decor.");
        var check = Placements.CheckSmall(definition, px, pz, direction);
        if (!check.Ok && check.Code != PNPlacementReasons.WorldFull) throw new InvalidOperationException(check.Detail);
        var item = new PNGridDecor(definition.Id.ToString(), px, pz, style, direction, liftCentimetres);
        Do("decor " + definitionId, () => { if (!Data.AddDecor(item, out var why)) throw new InvalidOperationException(why); }, () => Data.RemoveDecor(item));
        return item;
    }
    public bool RemoveDecor(PNGridDecor item)
    {
        int chunk = Data.DecorChunk(item.Px, item.Pz);
        if (chunk < 0 || !Data.DecorOf(chunk).Contains(item)) return false;
        Do("remove decor " + item.Definition, () => Data.RemoveDecor(item), () => Data.AddDecor(item, out _));
        return true;
    }
    // The decor drawn over a cell (its shape reaches into it; the one put down last first), or null.
    public PNGridDecor? DecorAt(int x, int z)
    {
        if (!Data.InBounds(x, z)) return null;
        var cell = PNPlacementFine.CellRect(x, z); int c = PNGridWorldLimits.ChunkCells, ccx = x / c, ccz = z / c;
        for (int dz = 1; dz >= -1; dz--) for (int dx = 1; dx >= -1; dx--)
        {
            int cx = ccx + dx, cz = ccz + dz; if (cx < 0 || cz < 0 || cx >= Data.ChunksX || cz >= Data.ChunksZ) continue;
            var list = Data.DecorOf(Data.ChunkIndex(cx, cz));
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var d = list[i]; var definition = resolve(d.Definition); if (definition?.Settings.Small == null) continue;
                if (PNPlacementFine.OverlapsRect(PNPlacementFine.Shape(definition.Settings.Small, d.Px, d.Pz, d.Direction, Data.GroundFactor), cell)) return d;
            }
        }
        return null;
    }

    // Takes away the thing at a cell; with none there, the decor over it (PL7).
    public bool RemoveAt(int x, int z)
    {
        var thing = Placements.At(x, z);
        if (thing == null) { var decor = DecorAt(x, z); return decor.HasValue && RemoveDecor(decor.Value); }
        var definition = thing.Definition; int tx = thing.X, tz = thing.Z, dir = thing.Direction; string key = thing.Key; PNPlacedObject current = thing; var fine = thing.Fine; int style = thing.Style;
        Do("remove " + definition.Id, () => { Placements.Remove(current.Id); Drain(); },
            () =>
            {
                bool back = fine != null ? Placements.TryPlaceSmall(definition, fine.Value.X, fine.Value.Z, dir, key, style, out current, out string why) : Placements.TryPlace(definition, tx, tz, dir, key, style, out current, out why);
                if (!back) throw new InvalidOperationException(why);
                Drain();
            });
        return true;
    }

    private void Drain() { while (Editor.QueuedCells > 0) { scratch.Clear(); Editor.Tick(PNGridEditLimits.MaxCellsPerTick, scratch); } }

    // ---- the map block ----
    private void Meta2(string name, Action<PNGridMapMeta> edit)
    {
        var before = Meta.Clone(); var after = Meta.Clone(); edit(after);
        after.CheckShape(Data.Width, Data.Depth);
        Do(name, () => Meta = after.Clone(), () => Meta = before.Clone());
    }

    public void SetSpawn(string name, string kind, int x, int z) => Meta2("spawn " + name, m =>
    {
        m.Spawns.RemoveAll(s => s.Name == name); m.Spawns.Add(new PNMapSpawn { Name = name, Kind = kind, X = x, Z = z });
    });
    public void RemoveSpawn(string name) => Meta2("remove spawn " + name, m => { if (m.Spawns.RemoveAll(s => s.Name == name) == 0) throw new ArgumentException("No spawn point " + name); });

    public void SetGate(string name, PNGridRegion region, string to = "") => Meta2("gate " + name, m =>
    {
        m.Gates.RemoveAll(g => g.Name == name); m.Gates.Add(new PNMapGate { Name = name, Region = region, To = to ?? "" });
    });
    public void RemoveGate(string name) => Meta2("remove gate " + name, m => { if (m.Gates.RemoveAll(g => g.Name == name) == 0) throw new ArgumentException("No gate " + name); });

    public void SetZone(string name, PNGridRegion region, bool spawnBlock, double rateScale = 1) => Meta2("zone " + name, m =>
    {
        m.Zones.RemoveAll(z => z.Name == name); m.Zones.Add(new PNMapZone { Name = name, Region = region, SpawnBlock = spawnBlock, RateScale = rateScale });
    });
    public void RemoveZone(string name) => Meta2("remove zone " + name, m => { if (m.Zones.RemoveAll(z => z.Name == name) == 0) throw new ArgumentException("No zone " + name); });

    public void SetGroup(string name, int x, int z, IEnumerable<(string entity, int count)> entries, double radius = PNMapGroup.DefaultRadius) => Meta2("group " + name, m =>
    {
        m.Groups.RemoveAll(g => g.Name == name);
        m.Groups.Add(new PNMapGroup { Name = name, X = x, Z = z, Radius = radius, Entries = entries.Select(e => new PNMapGroupEntry { Entity = e.entity, Count = e.count }).ToList() });
    });
    public void RemoveGroup(string name) => Meta2("remove group " + name, m => { if (m.Groups.RemoveAll(g => g.Name == name) == 0) throw new ArgumentException("No group " + name); });

    // ---- stamps ----
    // Copies a region (aligned to the 2 m ground cell) with the placed things inside it.
    public PNGridStamp Copy(PNGridRegion region)
    {
        var r = Clip(region);
        return PNGridStamp.Capture(Data, Placements, r);
    }

    // Puts a stamp down with its corner at (x, z) (a multiple of the ground cell): replaces the cells and the placed things in its area, as one step.
    public void Paste(PNGridStamp stamp, int x, int z)
    {
        if (stamp == null) throw new ArgumentNullException(nameof(stamp));
        var target = new PNGridRegion(x, z, x + stamp.Width - 1, z + stamp.Depth - 1);
        if (x < 0 || z < 0 || target.X1 >= Data.Width || target.Z1 >= Data.Depth) throw new InvalidOperationException("The stamp does not fit there.");
        if (x % Data.GroundFactor != 0 || z % Data.GroundFactor != 0) throw new InvalidOperationException("A stamp goes on a multiple of the ground cell (" + Data.GroundFactor + " cells).");
        if (stamp.GroundFactor != Data.GroundFactor) throw new InvalidOperationException("The stamp's ground cell (" + stamp.GroundFactor + " cells) is not this world's (" + Data.GroundFactor + ").");
        var map = stamp.PaletteMap(Data.Palette); var shapeMap = stamp.ShapeMap(Data.Shapes);
        Compound("paste stamp", () =>
        {
            foreach (var thing in Placements.InRegion(target).ToList()) RemoveAt(thing.X, thing.Z);
            foreach (var decor in Data.AllDecor.Where(d => target.Contains(Data.FineCell(d.Px, d.Pz).X, Data.FineCell(d.Px, d.Pz).Z)).ToList()) RemoveDecor(decor);
            var edits = new List<PNGridEdit>();
            for (int cz = 0; cz < stamp.Depth; cz++) for (int cx = 0; cx < stamp.Width; cx++)
            {
                edits.Add(new PNGridEdit(PNGridEditKind.Solid, x + cx, z + cz, stamp.SolidAt(cx, cz) ? 1 : 0));
                edits.Add(new PNGridEdit(PNGridEditKind.Height, x + cx, z + cz, stamp.HeightAt(cx, cz)));
            }
            // The stacks go down first with every multi-cell shape as squares, then each such shape is placed on its anchor (the copy never cuts one).
            var shaped = new List<PNGridEdit>();
            for (int gz = 0; gz < stamp.Depth / Data.GroundFactor; gz++) for (int gx = 0; gx < stamp.Width / Data.GroundFactor; gx++)
            {
                var stack = stamp.MappedStack(gx, gz, map, shapeMap); int cx = x + gx * Data.GroundFactor, cz = z + gz * Data.GroundFactor;
                for (int k = 0; k < stack.Length; k++)
                {
                    var layer = stack[k];
                    if (layer.InCluster) { stack[k] = layer.Detached(); continue; }
                    if (!Data.Shapes[layer.Shape].IsMultiCell) continue;
                    shaped.Add(PNGridEdit.Shape(cx, cz, k, layer.Shape, layer.Variant, layer.Pinned, layer.Surface, layer.Held ? 1 : 0));
                    stack[k] = layer.Detached();
                }
                edits.Add(PNGridEdit.GroundStack(cx, cz, stack));
            }
            // the solid flags of a stamp already include the footprints of its blocking things
            Change("stamp cells", edits);
            if (shaped.Count > 0) GroundEdits("stamp shapes", shaped);
            foreach (var thing in stamp.Things) PlaceStamped(thing, x, z);
        });
    }

    private void PlaceStamped(PNStampThing thing, int ox, int oz)
    {
        var definition = resolve(thing.Definition) ?? throw new InvalidOperationException("The stamp places " + thing.Definition + ", which this game does not register.");
        int tx = ox + thing.X, tz = oz + thing.Z;
        if (definition.Settings.Decor && thing.Fine != null)
        {
            PlaceDecor(thing.Definition, OriginTicks(ox) + thing.Fine.Value.X, OriginTicks(oz) + thing.Fine.Value.Z, thing.Direction, thing.Style, thing.Lift);
            return;
        }
        if (thing.Fine != null)
        {
            PlaceSmall(thing.Definition, OriginTicks(ox) + thing.Fine.Value.X, OriginTicks(oz) + thing.Fine.Value.Z, thing.Direction, thing.Style);
            return;
        }
        // the cells of a blocking thing are solid already (they came with the stamp); the gateway wants them free, so free them for the placement
        if (definition.Settings.BlocksPath)
        {
            bool turned = (thing.Direction & 1) == 1;
            int w = turned ? definition.Settings.Depth : definition.Settings.Width, d = turned ? definition.Settings.Width : definition.Settings.Depth;
            Change("stamp thing cells", Cells(new PNGridRegion(tx, tz, tx + w - 1, tz + d - 1), (cx, cz) => new PNGridEdit(PNGridEditKind.Solid, cx, cz, 0)));
        }
        Place(thing.Definition, tx, tz, thing.Direction, thing.Style);
    }

    // The fine tick of a cell's lower edge (exact on ground cells, where stamps go).
    private int OriginTicks(int cell) => (int)((long)cell * PNPlacementFine.Lattice / Data.GroundFactor);

    // ---- validation ----
    public const int MaxIssues = 200;

    // The checks a map must pass before it is exported: a way in for players, every spawn and gate standing on room to walk in and connected to where players enter, things on solid ground, no height yet.
    // PL10 (part 5): `steps` given = the steps the map runs after it is built are tried on a copy with the world's seed (a shortfall or an error is an issue).
    public List<PNMapIssue> Validate(Func<string, bool> entityKnown = null, Func<string, PNMapStepDefinition> steps = null)
    {
        var issues = new List<PNMapIssue>();
        void Add(PNMapIssueLevel level, string code, string message, int x = -1, int z = -1)
        { if (issues.Count < MaxIssues) issues.Add(new PNMapIssue { Level = level, Code = code, Message = message, X = x, Z = z }); }
        var nav = new PNGridNavigationSource(Data, walkable, PNNavigationProfile.GroundSmall);
        ValidateGround(Add);
        var players = Meta.Spawns.Where(s => s.Kind == PNGridMapMeta.PlayerKind).ToList();
        if (players.Count == 0) Add(PNMapIssueLevel.Error, "no-player-spawn", "The map has no player spawn point.");
        if (!Data.IsFlat()) Add(PNMapIssueLevel.Error, "height", "The grid navigation supports a flat floor only; set every height back to 0.");
        foreach (var s in Meta.Spawns)
            if (!nav.Walkable(s.X, s.Z)) Add(PNMapIssueLevel.Error, "spawn-blocked", "Spawn point " + s.Name + " has no room to stand (wall, ground that cannot be walked on, or too close to a wall).", s.X, s.Z);
        foreach (var g in Meta.Groups)
            if (!nav.Walkable(g.X, g.Z)) Add(PNMapIssueLevel.Error, "group-blocked", "Group " + g.Name + " stands where a monster cannot.", g.X, g.Z);
        foreach (var g in Meta.Gates)
        {
            bool any = false;
            for (int z = g.Region.Z0; z <= g.Region.Z1 && !any; z++) for (int x = g.Region.X0; x <= g.Region.X1 && !any; x++) any = nav.Walkable(x, z);
            if (!any) Add(PNMapIssueLevel.Error, "gate-blocked", "Gate " + g.Name + " has no walkable cell.", g.Region.X0, g.Region.Z0);
        }
        if (entityKnown != null) foreach (var g in Meta.Groups) foreach (var e in g.Entries)
            if (!entityKnown(e.Entity)) Add(PNMapIssueLevel.Error, "group-entity", "Group " + g.Name + " names " + e.Entity + ", which is not registered.", g.X, g.Z);
        // connected to where the players enter (4-neighbour flood fill over the cells a small body can stand on)
        var first = players.FirstOrDefault(s => nav.Walkable(s.X, s.Z));
        if (first != null)
        {
            var reach = Flood(nav, first.X, first.Z);
            foreach (var s in Meta.Spawns) if (nav.Walkable(s.X, s.Z) && !reach[s.Z * Data.Width + s.X]) Add(PNMapIssueLevel.Error, "spawn-cut-off", "Spawn point " + s.Name + " cannot be reached from the first player spawn.", s.X, s.Z);
            foreach (var g in Meta.Groups) if (nav.Walkable(g.X, g.Z) && !reach[g.Z * Data.Width + g.X]) Add(PNMapIssueLevel.Warning, "group-cut-off", "Group " + g.Name + " cannot be reached from the first player spawn.", g.X, g.Z);
            foreach (var g in Meta.Gates)
            {
                bool reachable = false;
                for (int z = g.Region.Z0; z <= g.Region.Z1 && !reachable; z++) for (int x = g.Region.X0; x <= g.Region.X1 && !reachable; x++) reachable = nav.Walkable(x, z) && reach[z * Data.Width + x];
                if (!reachable) Add(PNMapIssueLevel.Error, "gate-cut-off", "Gate " + g.Name + " cannot be reached from the first player spawn.", g.Region.X0, g.Region.Z0);
            }
        }
        foreach (var thing in Placements.All)
            if (thing.Definition.Settings.BlocksPath)
                for (int z = thing.Z; z < thing.Z + thing.CellsZ; z++) for (int x = thing.X; x < thing.X + thing.CellsX; x++)
                    if (!Data.IsSolid(x, z)) { Add(PNMapIssueLevel.Error, "thing-cells", "A " + thing.Definition.Id + " stands on a cell that is not solid.", x, z); z = thing.Z + thing.CellsZ; break; }
        // PL10: things that lost what holds them (a cup without its table, a frame without its wall); in a running world they would fall
        foreach (var thing in Placements.All)
        {
            string why = Placements.HeldReason(thing);
            if (why != null) Add(PNMapIssueLevel.Warning, "thing-unsupported", "A " + thing.Definition.Id + " has lost what holds it (" + why + ").", thing.X, thing.Z);
        }
        if (steps != null && Meta.Steps.Count > 0)
        {
            try { PreviewAfterSteps(steps, Descriptor.Seed); }
            catch (Exception error) when (error is FormatException || error is ArgumentException || error is InvalidOperationException)
            { Add(PNMapIssueLevel.Error, "after-steps", "The steps after the build fail: " + error.Message); }
        }
        return issues;
    }

    // Cells connected (4 ways) to a start cell through walkable cells; index z * Width + x.
    public bool[] Flood(IPNNavigationSource nav, int sx, int sz)
    {
        var seen = new bool[Data.Width * Data.Depth];
        if (!nav.Walkable(sx, sz)) return seen;
        var stack = new Stack<int>(); stack.Push(sz * Data.Width + sx); seen[sz * Data.Width + sx] = true;
        while (stack.Count > 0)
        {
            int at = stack.Pop(), x = at % Data.Width, z = at / Data.Width;
            void Visit(int nx, int nz)
            {
                if (nx < 0 || nz < 0 || nx >= Data.Width || nz >= Data.Depth) return;
                int i = nz * Data.Width + nx; if (seen[i] || !nav.Walkable(nx, nz)) return;
                seen[i] = true; stack.Push(i);
            }
            Visit(x + 1, z); Visit(x - 1, z); Visit(x, z + 1); Visit(x, z - 1);
        }
        return seen;
    }
}
