#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEditor;
using UnityEngine;

// EN: Native checks of the puppets' pages (Docs/InkPlan.md IK2a), run in Edit Mode: who keeps a page alive, what a lost picture does, and that every way to fill a page gives the same picture.
// VI: Bài kiểm trang ảnh của con rối: ai giữ trang sống, mất nội dung thì sao, và mọi cách vẽ trang đều ra cùng một ảnh.
public static class PNVisualPageCheck
{
    private static int checks;
    private static void Require(bool condition, string message) { if (!condition) throw new Exception("Page: " + message); checks++; }

    // Every mip level, one after the other.
    private static Color32[] Read(PNVisualPage page) => Read(page.Texture);
    private static Color32[] Read(RenderTexture texture) { var all = new List<Color32>(); for (int level = 0; level < texture.mipmapCount; level++) all.AddRange(Level(texture, level)); return all.ToArray(); }
    private static Color32[] Level(RenderTexture texture, int level)
    {
        // through a texture of the level's size: ReadPixels does not read a smaller level
        var flat = PNInkBake.Temporary(texture.width >> level, texture.height >> level, PNVisualPage.Format); Graphics.CopyTexture(texture, 0, level, flat, 0, 0);
        var previous = RenderTexture.active; RenderTexture.active = flat;
        var copy = new Texture2D(texture.width >> level, texture.height >> level, TextureFormat.RGBA32, false, false); copy.ReadPixels(new Rect(0, 0, copy.width, copy.height), 0, 0); RenderTexture.active = previous; RenderTexture.ReleaseTemporary(flat);
        var pixels = copy.GetPixels32(); UnityEngine.Object.DestroyImmediate(copy); return pixels;
    }
    private static double Cover(Color32[] pixels) { double sum = 0; foreach (var p in pixels) sum += p.a; return sum / 255 / pixels.Length; }
    private static string Difference(Color32[] a, Color32[] b)
    {
        if (a.Length != b.Length) return "sizes differ"; int count = 0, worst = 0;
        for (int i = 0; i < a.Length; i++) { int d = Math.Max(Math.Max(Math.Abs(a[i].r - b[i].r), Math.Abs(a[i].g - b[i].g)), Math.Max(Math.Abs(a[i].b - b[i].b), Math.Abs(a[i].a - b[i].a))); if (d > 0) { count++; worst = Math.Max(worst, d); } }
        return count == 0 ? null : count + " pixels, up to " + worst;
    }
    private static void Same(Color32[] a, Color32[] b, string message) { var d = Difference(a, b); Require(d == null, message + (d == null ? "" : " (" + d + ")")); }
    private static PNVisualActor Spawn(EveRegistryHub hub, PNVisualAppearanceDefinition appearance) { var go = new GameObject("page check"); var actor = go.AddComponent<PNVisualActor>(); actor.Bind(appearance, hub, Vector3.zero); return actor; }
    private static void Kill(PNVisualActor actor) => UnityEngine.Object.DestroyImmediate(actor.gameObject);

    public static string Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play Mode first.");
        checks = 0; var sb = new StringBuilder(); var ink = PNVisualPaperSettings.Ink; var mode = PNVisualPaperSettings.Mode; bool bake = PNVisualPaperSettings.BakeInk;
        try
        {
            PNVisualPaperSettings.BakeInk = true; PNVisualPaperSettings.Ink = PNInkMode.Baked; PNVisualPaperSettings.Mode = PNPaperShadowMode.Off; PNVisualSystem.Prune(); PNVisualRuntime.Release();
            var hub = PNInkBaseline.Hub(); var all = hub.Get<PNVisualAppearanceDefinition>().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
            Require(PNVisualPage.All.Count == 0, "nothing on the card before the first puppet: " + string.Join(", ", PNVisualPage.All.Select(x => x.Appearance.Id.ToString())));

            // ---- every page: drawn alone, drawn with tiles of its neighbours, drawn without the card's copy ----
            var alone = new Dictionary<(string, bool), Color32[]>(); long used = 0, texels = 0;
            foreach (var appearance in all) foreach (bool live in new[] { false, true })
            {
                PNVisualRuntime.Release(); var page = PNVisualRuntime.PageFor(hub, appearance, live); alone[(appearance.Id.ToString(), live)] = Read(page);
                if (live) continue;
                long area = 0; foreach (var image in PNVisualPage.ImagesOf(hub, appearance)) { page.TryGet(image.Space, image.Path, out _, out var size, image.InkAngle); area += (long)(size.x + 32) * (size.y + 32) / (page.ArtPerTexel * page.ArtPerTexel); }
                Require(page.Texture.mipmapCount == 4 && page.ArtPerTexel == 2, appearance.Id + ": half the size of the pictures, four levels"); double full = Cover(Level(page.Texture, 0));
                for (int level = 1; level < 4; level++) { double cover = Cover(Level(page.Texture, level)); Require(Math.Abs(cover - full) < .003, appearance.Id + ": level " + level + " covers as much as the page: " + cover.ToString("F4") + ", " + full.ToString("F4")); }
                used += area; texels += (long)page.Texture.width * page.Texture.height;
                sb.AppendLine(appearance.Id + ": " + page.ImageCount + " pictures, " + page.Texture.width + " x " + page.Texture.height + ", " + (100.0 * area / page.Texture.width / page.Texture.height).ToString("F0") + "% filled");
            }
            sb.AppendLine("baked pages: " + (texels * 4 * 85 / 64 / 1048576.0).ToString("F1") + " MB with their mips, " + (100.0 * used / texels).ToString("F0") + "% filled");
            PNVisualRuntime.Release(); PNVisualPaperSettings.Ink = PNInkMode.LiveKeyActors; PNVisualRuntime.BeginPreload(hub); while (!PNVisualRuntime.PreloadStep(50)) { }
            Require(PNVisualPage.All.Count == all.Count * 2, "both flavours are made when the player's ink is live");
            foreach (var appearance in all) foreach (bool live in new[] { false, true }) Same(alone[(appearance.Id.ToString(), live)], Read(PNVisualRuntime.PageFor(hub, appearance, live)), appearance.Id + (live ? " live" : " baked") + ": a tile taken from another page equals a tile drawn from its PNG");
            PNVisualRuntime.Release(); PNInkBake.NoCopy = true;
            try { foreach (var appearance in all) foreach (bool live in new[] { false, true }) Same(alone[(appearance.Id.ToString(), live)], Read(PNVisualRuntime.PageFor(hub, appearance, live)), appearance.Id + (live ? " live" : " baked") + ": a card that cannot copy textures draws the same page"); }
            finally { PNInkBake.NoCopy = false; }

            // ---- the other sizes: the same picture of a part, whatever the page ----
            foreach (int art in new[] { 1, 4 })
                foreach (var appearance in all)
                {
                    PNVisualRuntime.Release(); PNVisualPage.SizeOverride = art; var page = PNVisualRuntime.PageFor(hub, appearance, false);
                    Require(page.ArtPerTexel == art && page.Texture.mipmapCount == (art == 1 ? 5 : 3), appearance.Id + ": a page of 1/" + art); double there = Cover(Level(page.Texture, 0)) * page.Texture.width * page.Texture.height * art * art;
                    PNVisualRuntime.Release(); PNVisualPage.SizeOverride = 0; page = PNVisualRuntime.PageFor(hub, appearance, false); double here = Cover(Level(page.Texture, 0)) * page.Texture.width * page.Texture.height * 4;
                    Require(Math.Abs(there - here) < here * .003, appearance.Id + ": 1/" + art + " holds the same drawing as 1/2 (" + there.ToString("F0") + ", " + here.ToString("F0") + " art pixels)");
                }

            // ---- leases ----
            PNVisualRuntime.Release(); PNVisualPaperSettings.Ink = PNInkMode.Baked; var star = hub.Get<PNVisualAppearanceDefinition>().Get(EveId.Parse("project_n:starweaver"));
            var actor = Spawn(hub, star); var first = actor.Page; var kept = first.Hold();
            Require(first.Leases == 3, "the session, the puppet and the effect each hold the page: " + first.Leases);
            var material = actor.Renderer.sharedMaterial; var picture = first.Texture;
            PNVisualRuntime.Release(); Require(first.Leases == 2 && picture != null && material != null && actor.Renderer.sharedMaterial == material, "ending the session takes nothing from a puppet that still stands");
            Kill(actor); Require(first.Leases == 1 && picture != null && picture.IsCreated(), "a frozen pose keeps the picture after its puppet is gone");
            kept.Dispose(); kept.Dispose(); Require(first.Leases == 0 && picture == null && material == null && PNVisualPage.All.Count == 0, "the last lease destroys the page with its materials; disposing twice counts once");
            bool refused = false; try { first.Hold(); } catch (ObjectDisposedException) { refused = true; } Require(refused, "a destroyed page cannot be held");
            // another content session: a puppet of the old one keeps its page
            var old = Spawn(hub, star); var oldPage = old.Page; var hubB = PNInkBaseline.Hub(); var other = Spawn(hubB, hubB.Get<PNVisualAppearanceDefinition>().Get(star.Id));
            Require(!ReferenceEquals(oldPage, other.Page) && oldPage.Alive && oldPage.Leases == 1, "two contents, two pages"); Kill(old); Require(PNVisualPage.All.Count == 1, "and the old one goes with its last puppet"); Kill(other);

            // ---- a lost picture ----
            PNVisualRuntime.Release(); PNVisualPaperSettings.Ink = PNInkMode.LiveKeyActors;
            foreach (bool live in new[] { false, true })
            {
                var page = PNVisualRuntime.PageFor(hub, star, live); var texture = page.Texture; page.Texture.Release(); Require(!page.Alive, "the picture is gone from the card");
                Require(PNVisualPage.RestoreLost() == 1 && page.Alive && ReferenceEquals(texture, page.Texture), "it is drawn again into the same texture"); Same(alone[(star.Id.ToString(), live)], Read(page), "with the same picture (" + (live ? "live" : "baked") + ")");
            }
            Require(PNVisualPage.RestoreLost() == 0, "and only once");
            PNVisualPaperSettings.Ink = PNInkMode.Baked; PNVisualPaperSettings.Mode = PNPaperShadowMode.Baked; var dark = Spawn(hub, star); dark.Tick(0); Require(dark.ShadeTiles > 0 && dark.Page.TryGetShade(dark.BuildId.Value, out _), "a puppet with pre-baked shade");
            dark.Page.TryGetShade(dark.BuildId.Value, out var tiles); var shadeBefore = Read(tiles.Texture); Require(tiles.Texture.mipmapCount == dark.Page.Texture.mipmapCount && Cover(shadeBefore) > .05, "its tiles have the mips of the page");
            tiles.Texture.Release(); dark.Page.Texture.Release(); PNVisualPage.RestoreLost(); Require(tiles.Texture.IsCreated(), "lost shade tiles are drawn again"); Same(shadeBefore, Read(tiles.Texture), "the same tiles"); Kill(dark); PNVisualPaperSettings.Mode = PNPaperShadowMode.Off;
            long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 1000; i++) PNVisualPage.RestoreLost(); long bytes = GC.GetAllocatedBytesForCurrentThread() - before; Require(bytes == 0, "looking for lost pages allocates nothing: " + bytes);
            PNVisualRuntime.Release(); Require(PNVisualPage.All.Count == 0 && !Resources.FindObjectsOfTypeAll<RenderTexture>().Any(x => x.name.StartsWith("PN Visual page")), "nothing is left on the card");
        }
        finally { PNVisualPage.SizeOverride = 0; PNInkBake.NoCopy = false; PNVisualPaperSettings.Ink = ink; PNVisualPaperSettings.Mode = mode; PNVisualPaperSettings.BakeInk = bake; PNVisualSystem.Prune(); PNVisualRuntime.Release(); PNVisualPacks.Clear(); }
        return "PASS " + checks + " page checks\n" + sb;
    }
}
#endif
