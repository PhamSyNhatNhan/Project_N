#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: The pages of temporary inks (Docs/InkPlan.md 3.7, IK4). One that is not there yet is made while the game runs: once a frame at most one picture (PNVisualSystem.Tick), one page at a time; the puppets
//     that want it keep their picture until it is whole, then change in that frame. The last few are kept for the next time; one a puppet wears, or an effect holds, is never taken away.
// VI: Trang của mực tạm: dựng dần mỗi khung hình tối đa một ảnh, con rối giữ hình cũ tới khi xong. Giữ vài trang gần nhất cho lần sau.
public static partial class PNVisualRuntime
{
    private sealed class InkPage
    {
        public PNVisualAppearanceDefinition Appearance; public PNInkDefinition Ink; public bool Live, Failed; public long Used;
        public PNVisualPageBuilder Builder; public PNVisualPage.Lease Lease;
        public bool Is(PNVisualAppearanceDefinition appearance, PNInkDefinition ink, bool live) => ReferenceEquals(Appearance, appearance) && Ink.Id == ink.Id && Live == live;
        public void Drop() { Builder?.Dispose(); Builder = null; Lease?.Dispose(); Lease = null; }
    }
    private static readonly List<InkPage> inkPages = new List<InkPage>(); private static long inkClock;
    public static int InkPageLimitOverride;                          // for checks
    public static int InkPageLimit => InkPageLimitOverride > 0 ? InkPageLimitOverride : Application.isMobilePlatform ? 1 : 4;
    public static int InkPagesReady { get { int n = 0; foreach (var x in inkPages) if (x.Lease != null) n++; return n; } }
    public static int InkPagesPending { get { int n = 0; foreach (var x in inkPages) if (x.Builder != null) n++; return n; } }

    // Under the loading cover: the pictures of the patterns are read (all at once, tens of milliseconds) when a temporary ink of this content needs one, so it does not happen in the middle of a fight.
    private static void PrepareTemporaryInks(EveRegistryHub hub)
    {
        if (!hub.Snapshot().ContainsKey(typeof(PNVisualInkSwapDefinition))) return;
        foreach (var swap in hub.VisualInkSwaps().Snapshot().Values) if (PNInks.TryFind(hub, swap.Ink, out var ink) && !PNInkPatterns.Of(hub, ink).IsLines) { PNInkBake.PresetOf(hub, ink); return; }
    }

    internal enum InkPageState { Ready, Pending, Failed }
    // The page of a temporary ink; asking for one that is not there puts it in the queue.
    internal static InkPageState InkPageFor(EveRegistryHub hub, PNVisualAppearanceDefinition appearance, PNInkDefinition ink, bool live, out PNVisualPage page)
    {
        Adopt(hub); page = null;
        var found = inkPages.Find(x => x.Is(appearance, ink, live));
        if (found == null)
        {
            found = new InkPage { Appearance = appearance, Ink = ink, Live = live }; inkPages.Add(found);
            PNVisualPage like = TryGetPage(hub, appearance, live, out var own) || TryGetPage(hub, appearance, !live, out own) ? own : null;      // the same pictures in the same places: nothing to read or pack again
            found.Builder = new PNVisualPageBuilder(hub, appearance, ink, !live, live, Donor, like);
        }
        found.Used = ++inkClock; page = found.Lease?.Page;
        return page != null ? InkPageState.Ready : found.Failed ? InkPageState.Failed : InkPageState.Pending;
    }

    // Once a frame.
    internal static void StepInkPages()
    {
        if (inkPages.Count == 0) return;
        for (int i = 0; i < inkPages.Count; i++)
        {
            var next = inkPages[i]; if (next.Builder == null) continue;
            bool wanted = false; foreach (var actor in PNVisualSystem.Actors) if (actor != null && actor.Wants(next.Appearance, next.Ink, next.Live)) { wanted = true; break; }
            if (!wanted) { next.Drop(); inkPages.RemoveAt(i--); continue; }                  // the effect ended before the page was whole
            try
            {
                if (!next.Builder.Opened) { next.Builder.Open(); break; }                   // the empty texture is a frame of its own
                if (!next.Builder.Step(0)) break;
                next.Lease = next.Builder.Finish()[0]; next.Builder = null;
            }
            catch (Exception error) { next.Drop(); next.Failed = true; Debug.LogError("Temporary ink " + next.Ink.Id + " is left out, the puppet keeps its own: " + error.Message + "\n" + error); }
            PNVisualSystem.Rebind(x => x.Wants(next.Appearance, next.Ink, next.Live));
            break;
        }
        TrimInkPages();
    }
    private static void TrimInkPages()
    {
        int ready = 0; foreach (var x in inkPages) if (x.Lease != null) { ready++; if (x.Lease.Page.Leases > 1) x.Used = ++inkClock; }
        while (ready > InkPageLimit)
        {
            InkPage oldest = null; foreach (var x in inkPages) if (x.Lease != null && x.Lease.Page.Leases == 1 && (oldest == null || x.Used < oldest.Used)) oldest = x;
            if (oldest == null) return;
            oldest.Drop(); inkPages.Remove(oldest); ready--;
        }
    }
    private static void DropInkPages(Predicate<PNVisualPage> which = null)
    {
        for (int i = inkPages.Count - 1; i >= 0; i--) if (which == null || inkPages[i].Lease != null && which(inkPages[i].Lease.Page)) { inkPages[i].Drop(); inkPages.RemoveAt(i); }
    }
}
#endif
