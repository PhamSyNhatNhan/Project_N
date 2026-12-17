using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Another ink on a puppet for a while (Docs/InkPlan.md 3.7), declared in content: `extensions.project_n.visualInkSwaps`: [ { "id", "ink", "priority" } ]. Each entry is registered under its own ID
//     three times: the definition, a LOOK (a skill changes its own puppet: `stateEffects[].look`, `perform.look`, `SetLook`) and a Buff PRESENTER (a Buff changes its target: `"presenter": "<id>"`).
//     A Buff with a picture of its own calls IPNInkSurface from its presenter code instead. Order: the temporary ink, then the character's own, then the default.
//     Network: nothing of its own. The look rides the entity's picture and the presenter is built from the Buff every machine already has, late joiners included. Display only, never gameplay.
// VI: Đổi mực con rối trong một lúc, khai báo bằng JSON. Mỗi mục là một định nghĩa, một look và một presenter của Buff cùng ID. Không gửi gì thêm qua mạng, chỉ là hình.
public sealed class PNVisualInkSwapDefinition : EveIIdentified
{
    public const int MaxRegistry = 256;
    public EveId Id { get; }
    public EveId Ink { get; }
    public int Priority { get; }                    // several at once: the higher one is worn, then the newer
    public PNVisualInkSwapDefinition(EveId id, EveId ink, int priority = 0)
    {
        if (!id.IsValid) throw new ArgumentException("Ink swap ID is required.", nameof(id));
        if (!ink.IsValid) throw new FormatException("Ink swap " + id + " names no ink.");
        if (priority < -100 || priority > 100) throw new FormatException("Ink swap priority must be between -100 and 100.");
        Id = id; Ink = ink; Priority = priority;
    }
}

// What can wear a temporary ink (the puppet's body). A body drawn with flat sprites accepts it and shows nothing: no error. A handle is unique for the process, so a stale one never touches another life.
public interface IPNInkSurface
{
    int AddInk(PNVisualInkSwapDefinition swap);
    void RemoveInk(int handle);
}

// The temporary inks asked for on one body, and which of them is worn.
public sealed class PNInkSwapStack
{
    private struct Entry { public int Handle; public PNVisualInkSwapDefinition Swap; }
    private static int last;
    private readonly List<Entry> entries = new List<Entry>();
    public int Count => entries.Count;
    // null = its own ink.
    public PNVisualInkSwapDefinition Worn
    {
        get
        {
            PNVisualInkSwapDefinition worn = null;
            foreach (var entry in entries) if (worn == null || entry.Swap.Priority >= worn.Priority) worn = entry.Swap;     // in the order they came: the newer wins a tie
            return worn;
        }
    }
    public int Add(PNVisualInkSwapDefinition swap)
    {
        entries.Add(new Entry { Handle = ++last, Swap = swap ?? throw new ArgumentNullException(nameof(swap)) }); return last;
    }
    public bool Remove(int handle) => entries.RemoveAll(x => x.Handle == handle) > 0;
    public void Clear() => entries.Clear();
}

// The look behind an ink swap.
public sealed class PNInkSwapLook : PNLook
{
    private IPNInkSurface surface; private readonly int handle;
    private PNInkSwapLook(IPNInkSurface surface, int handle) { this.surface = surface; this.handle = handle; }
    public static PNLook Create(PNVisualInkSwapDefinition swap, PNLookBuild build)
    {
#if UNITY_5_3_OR_NEWER
        if (build.Skill == null) return null;
        var surface = build.Skill.GetComponent<IPNInkSurface>();
        return new PNInkSwapLook(surface, surface == null ? 0 : surface.AddInk(swap));
#else
        return null;
#endif
    }
    public override void End(PNActionViewEnd kind) { var held = surface; surface = null; PNInkSwapPresenter.Release(held, handle); }
}

// The Buff presenter behind an ink swap: the ink is worn while the Buff is there and not suspended. It reads no payload, so any Buff may name it.
public sealed class PNInkSwapPresenter : PNBuffPresenter
{
    private IPNInkSurface surface; private readonly int handle;
    public PNInkSwapPresenter(PNVisualInkSwapDefinition swap, PNBuffPresenterContext context)
    {
#if UNITY_5_3_OR_NEWER
        if (context.Target != null) surface = context.Target.GetComponent<IPNInkSurface>();
#endif
        if (surface != null) handle = surface.AddInk(swap);
    }
    public override void Update(IReadOnlyList<PNBuffWireState> states, double authoritativeNow) { }
    public override void Dispose() { var held = surface; surface = null; Release(held, handle); }
    internal static void Release(IPNInkSurface surface, int handle)
    {
        if (surface == null || surface is UnityEngine.Object body && body == null) return;          // the entity is gone
        surface.RemoveInk(handle);
    }
}

public static class PNInkSwaps
{
    // Needs every registry, so it runs after the content is in (PNInkPatterns.Validate).
    public static void Validate(EveRegistryHub hub)
    {
        foreach (var swap in hub.VisualInkSwaps().Snapshot().Values) if (!hub.Inks().TryGet(swap.Ink, out _)) throw new FormatException("Ink swap " + swap.Id + " names unregistered ink " + swap.Ink + ".");
    }
}

// EN: JSON of the swaps. Same rules as the other Visual JSON; the path follows the look rule (lowercase, digits, underscores, at most 24).
// VI: JSON của các mục đổi mực; luật như các mục Visual khác.
public sealed partial class PNBuffContentBatch
{
    private readonly Dictionary<EveId, PNVisualInkSwapDefinition> visualInkSwaps = new Dictionary<EveId, PNVisualInkSwapDefinition>();
    private readonly List<PNLookDefinition> visualInkSwapLooks = new List<PNLookDefinition>();
    private readonly List<PNBuffPresenterDefinition> visualInkSwapPresenters = new List<PNBuffPresenterDefinition>();
    private IEnumerable<EveIIdentified> VisualInkSwapDefinitions => visualInkSwaps.Values.Cast<EveIIdentified>().Concat(visualInkSwapLooks).Concat(visualInkSwapPresenters);
    private void CommitVisualInkSwaps()
    {
        foreach (var d in visualInkSwaps.Values) hub.GetOrCreate<PNVisualInkSwapDefinition>().Register(d);
        foreach (var d in visualInkSwapLooks) hub.RegisterBeside(hub.VisualInkSwaps(), d.Id, () => hub.GetOrCreate<PNLookDefinition>().Register(d));
        foreach (var d in visualInkSwapPresenters) hub.RegisterBeside(hub.VisualInkSwaps(), d.Id, () => hub.GetOrCreate<PNBuffPresenterDefinition>().Register(d));
    }
    private void ParseVisualInkSwaps(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["visualInkSwaps"]))
        {
            var obj = Object(token); Fields(obj, "id", "ink", "priority");
            var swap = new PNVisualInkSwapDefinition(Owned(String(obj, "id"), document), EveId.Parse(String(obj, "ink")), Integer(obj, "priority", 0));
            Reference(swap.Ink, document, hub.Inks());
            var swaps = hub.GetOrCreate<PNVisualInkSwapDefinition>();
            if (visualInkSwaps.ContainsKey(swap.Id) || visualGlows.ContainsKey(swap.Id) || swaps.TryGet(swap.Id, out _) || hub.GetOrCreate<PNLookDefinition>().TryGet(swap.Id, out _)
                || hub.GetOrCreate<PNBuffPresenterDefinition>().TryGet(swap.Id, out _)) throw new FormatException("Duplicate ink swap, look or Buff presenter " + swap.Id);
            if (visualInkSwaps.Count + swaps.Snapshot().Count >= PNVisualInkSwapDefinition.MaxRegistry) throw new FormatException("Too many ink swaps (" + PNVisualInkSwapDefinition.MaxRegistry + ").");
            PNLookDefinition look;
            try { look = new PNLookDefinition(swap.Id, build => PNInkSwapLook.Create(swap, build)); }
            catch (ArgumentException error) { throw new FormatException("ink swap " + swap.Id + ": " + error.Message); }
            visualInkSwaps.Add(swap.Id, swap); visualInkSwapLooks.Add(look);
            visualInkSwapPresenters.Add(new PNBuffPresenterDefinition(swap.Id, swap.Id, context => new PNInkSwapPresenter(swap, context), _ => { }));
        }
    }
}
