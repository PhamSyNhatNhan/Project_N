using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: The map tool's things, decor, per-world steps and ambience zones (Docs/PlaceablePlan.md 3.12, PL10). Pure C#: the Editor window is only a face for these calls. Every call is one undoable
//     step and goes through the same placement checks as a running world (a move takes the thing away, asks the check at the new spot and puts it back when refused).
// VI: Lõi công cụ map cho vật đặt, đồ trang trí, bước mỗi thế giới và vùng không khí (PL10). Mỗi thao tác một bước hoàn tác, qua cùng hàm kiểm của thế giới chạy.
public sealed partial class PNGridMapDoc
{
    // ---- moving and copying placed things (part 1) ----
    // Moves a thing on cells to (x, z) facing `direction` (same key, style). Refused, with nothing changed, when the rules refuse the new spot.
    public PNPlacedObject MoveThing(int id, int x, int z, int direction)
    {
        var thing = Placements.Get(id) ?? throw new ArgumentException("No placed thing " + id + ".");
        if (thing.IsSmall) throw new ArgumentException("A small thing moves by its fine position (MoveSmall).");
        return Move(thing, (d, key, style) => { if (!Placements.TryPlace(d, x, z, direction, key, style, out var p, out var why)) throw new InvalidOperationException(why); return p; });
    }

    // Moves a small thing to its fine position (px, pz) in ticks.
    public PNPlacedObject MoveSmall(int id, int px, int pz, int direction)
    {
        var thing = Placements.Get(id) ?? throw new ArgumentException("No placed thing " + id + ".");
        if (!thing.IsSmall) throw new ArgumentException("A thing on cells moves by its cell (MoveThing).");
        return Move(thing, (d, key, style) => { if (!Placements.TryPlaceSmall(d, px, pz, direction, key, style, out var p, out var why)) throw new InvalidOperationException(why); return p; });
    }

    private PNPlacedObject Move(PNPlacedObject thing, Func<PNPlaceableDefinition, string, int, PNPlacedObject> placeAt)
    {
        var definition = thing.Definition; string key = thing.Key; int style = thing.Style, ox = thing.X, oz = thing.Z, odir = thing.Direction; var ofine = thing.Fine;
        PNPlacedObject PutBack()
        {
            if (ofine.HasValue) { if (!Placements.TryPlaceSmall(definition, ofine.Value.X, ofine.Value.Z, odir, key, style, out var p, out var why)) throw new InvalidOperationException(why); return p; }
            if (!Placements.TryPlace(definition, ox, oz, odir, key, style, out var q, out var why2)) throw new InvalidOperationException(why2); Drain(); return q;
        }
        // try first, outside the undo list: a refused move leaves the thing where it was
        Placements.Remove(thing.Id); Drain();
        PNPlacedObject moved;
        try { moved = placeAt(definition, key, style); Drain(); }
        catch { PutBack(); throw; }
        Placements.Remove(moved.Id); Drain(); var current = PutBack();
        Do("move " + definition.Id, () => { Placements.Remove(current.Id); Drain(); current = placeAt(definition, key, style); Drain(); },
            () => { Placements.Remove(current.Id); Drain(); current = PutBack(); });
        return current;
    }

    // A copy of a placed thing (same definition, direction, style; no key) on cells at (x, z), or at the fine position (px, pz) for a small thing.
    public PNPlacedObject CopyThing(int id, int x, int z)
    {
        var thing = Placements.Get(id) ?? throw new ArgumentException("No placed thing " + id + ".");
        string definition = thing.Definition.Id.ToString();
        return thing.IsSmall ? PlaceSmall(definition, x, z, thing.Direction, thing.Style) : Place(definition, x, z, thing.Direction, thing.Style);
    }

    // ---- decor (parts 1 and 2) ----
    // Moves (or turns, restyles, lifts) one decor; the new one must stay inside the world.
    public PNGridDecor MoveDecor(PNGridDecor item, int px, int pz, int direction, int style, int liftCentimetres)
    {
        int chunk = Data.DecorChunk(item.Px, item.Pz);
        if (chunk < 0 || !Data.DecorOf(chunk).Contains(item)) throw new ArgumentException("That decor is not in the map.");
        var definition = resolve(item.Definition) ?? throw new ArgumentException("No such placeable: " + item.Definition);
        var check = Placements.CheckSmall(definition, px, pz, direction);
        if (!check.Ok && check.Code != PNPlacementReasons.WorldFull) throw new InvalidOperationException(check.Detail);
        var moved = new PNGridDecor(item.Definition, px, pz, style, direction, liftCentimetres);
        Do("move decor " + item.Definition, () => { Data.RemoveDecor(item); if (!Data.AddDecor(moved, out var why)) { Data.AddDecor(item, out _); throw new InvalidOperationException(why); } },
            () => { Data.RemoveDecor(moved); Data.AddDecor(item, out _); });
        return moved;
    }

    // Puts many decor down as ONE undo step (a brush stroke); the ones that do not fit (outside the world, a chunk full) are skipped. Returns those put down.
    public List<PNGridDecor> PlaceDecors(IEnumerable<PNGridDecor> items, string name = "decor brush")
    {
        var added = new List<PNGridDecor>();
        foreach (var item in items)
        {
            var definition = resolve(item.Definition);
            if (definition == null || !definition.Settings.Decor) throw new ArgumentException(item.Definition + " is not decor.");
            var check = Placements.CheckSmall(definition, item.Px, item.Pz, item.Direction);
            if (!check.Ok && check.Code != PNPlacementReasons.WorldFull) continue;
            if (Data.AddDecor(item, out _)) added.Add(item);
        }
        if (added.Count == 0) return added;
        var copy = added.ToArray();
        // already applied: the redo puts them back, the undo takes them away
        var step = new Step { Name = name, Undo = () => { foreach (var d in copy) Data.RemoveDecor(d); }, Redo = () => { foreach (var d in copy) Data.AddDecor(d, out _); } };
        if (compound != null) compound.Add(step); else Push(step);
        return added;
    }

    // Takes away many decor as ONE undo step. Returns how many went.
    public int RemoveDecors(IEnumerable<PNGridDecor> items, string name = "erase decor")
    {
        var gone = items.Where(d => { int c = Data.DecorChunk(d.Px, d.Pz); return c >= 0 && Data.DecorOf(c).Contains(d); }).Distinct().ToArray();
        if (gone.Length == 0) return 0;
        Do(name, () => { foreach (var d in gone) Data.RemoveDecor(d); }, () => { foreach (var d in gone) Data.AddDecor(d, out _); });
        return gone.Length;
    }

    // The decor whose centre lies within `radius` metres of (x, z) metres.
    public List<PNGridDecor> DecorWithin(double x, double z, double radius)
    {
        var found = new List<PNGridDecor>(); double r2 = radius * radius;
        foreach (var d in Data.AllDecor)
        {
            double dx = PNPlacementFine.Metres(d.Px) - x, dz = PNPlacementFine.Metres(d.Pz) - z;
            if (dx * dx + dz * dz <= r2) found.Add(d);
        }
        return found;
    }

    // ---- the map block's steps after the build and its ambience zones (parts 3 and 4) ----
    // Replaces the steps the map runs after it is built (checked against `steps` first).
    public void SetAfterSteps(JArray chain, Func<string, PNMapStepDefinition> steps)
    {
        if (chain == null) throw new ArgumentNullException(nameof(chain));
        if (chain.Count > 0) PNGridMapGen.Validate(chain, steps);
        Meta2("steps after the build", m => { m.Steps.Clear(); foreach (var s in chain) m.Steps.Add(s.DeepClone()); });
    }

    public void SetBackdrop(PNMapBackdrop backdrop) => Meta2("backdrop", m => m.Backdrop = backdrop);   // null = none
    public void AddAmbience(PNAmbienceZone zone) => Meta2("ambience " + zone.Kind, m => m.Ambience.Add(zone ?? throw new ArgumentNullException(nameof(zone))));
    public void SetAmbience(int index, PNAmbienceZone zone) => Meta2("ambience " + zone.Kind, m => { if (index < 0 || index >= m.Ambience.Count) throw new ArgumentException("No ambience zone " + index + "."); m.Ambience[index] = zone; });
    public void RemoveAmbience(int index) => Meta2("remove ambience", m => { if (index < 0 || index >= m.Ambience.Count) throw new ArgumentException("No ambience zone " + index + "."); m.Ambience.RemoveAt(index); });

    // ---- the preview of the steps after the build (part 4): run on a copy with a world seed, never saved ----
    // The decor the map's steps after the build would add for `worldSeed` (the same seed mix as a loaded world). Throws the step's error (a shortfall too).
    public List<PNGridDecor> PreviewAfterSteps(Func<string, PNMapStepDefinition> steps, long worldSeed)
    {
        if (Meta.Steps.Count == 0) return new List<PNGridDecor>();
        var copy = FromSnapshot(ToSnapshot(), walkable, resolve, Content, Descriptor.WithSeed(worldSeed));
        var before = new HashSet<PNGridDecor>(copy.Data.AllDecor);
        PNGridMapGen.Run(copy, Meta.Steps, PNGridMapEntry.AfterSeed(worldSeed), steps, null, decorOnly: true);
        return copy.Data.AllDecor.Where(d => !before.Contains(d)).ToList();
    }
}

// The palette filter of the map tool (part 1): by kind, tier, tag and a search text over the id and description.
public sealed class PNThingFilter
{
    public enum Kinds { All, Things, Decor }
    public Kinds Kind = Kinds.All;
    public PNPlaceTier? Tier;
    public string Tag = "", Text = "";
    public bool Matches(PNPlaceableDefinition definition)
    {
        if (definition == null) return false;
        var s = definition.Settings;
        if (Kind == Kinds.Things && s.Decor || Kind == Kinds.Decor && !s.Decor) return false;
        if (Tier.HasValue && s.Tier != Tier.Value) return false;
        if (!string.IsNullOrEmpty(Tag) && !Tags(definition).Contains(Tag)) return false;
        if (string.IsNullOrWhiteSpace(Text)) return true;
        string id = definition.Id.ToString();
        return Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(word => id.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
    }
    // The tags a thing gives or asks for (its provides, and the `tag` of its requires), which the palette offers as filters.
    public static IEnumerable<string> Tags(PNPlaceableDefinition definition)
    {
        var s = definition.Settings;
        foreach (var p in s.Provides) yield return p.Tag.ToString();
        foreach (var r in s.Requires) if (r.Args["tag"]?.Type == JTokenType.String) yield return (string)r.Args["tag"];
    }
}
