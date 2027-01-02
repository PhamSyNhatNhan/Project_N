#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEditor;
using UnityEngine;

// EN: Native checks of temporary inks (Docs/InkPlan.md IK4), run in Edit Mode through the body: the page is made one picture a frame while the old picture stays, the change takes one frame, the own
//     ink comes back exactly, a frozen pose keeps its page, the cache keeps the last few. `dir` (optional) gets pictures.
// VI: Bài kiểm đổi mực tạm: dựng dần, giữ hình cũ, đổi một khung hình, trở về đúng như cũ, hình đông cứng giữ trang, bộ nhớ đệm.
public static class PNVisualInkSwapCheck
{
    private static int checks;
    private static void Require(bool condition, string message) { if (!condition) throw new Exception("Ink swap: " + message); checks++; }
    private static Color32[] Read(Texture texture)
    {
        var previous = RenderTexture.active; RenderTexture.active = (RenderTexture)texture; var copy = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, false);
        copy.ReadPixels(new Rect(0, 0, copy.width, copy.height), 0, 0); RenderTexture.active = previous; var pixels = copy.GetPixels32(); UnityEngine.Object.DestroyImmediate(copy); return pixels;
    }
    private static Color32[] Shot(PNVisualActor actor, string file)
    {
        var bounds = actor.Renderer.bounds; var go = new GameObject("swap camera") { hideFlags = HideFlags.HideAndDontSave }; var camera = go.AddComponent<Camera>(); var target = new RenderTexture(700, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        try
        {
            camera.orthographic = true; camera.orthographicSize = actor.BodyTopLocal * .62f; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.86f, .84f, .8f); camera.targetTexture = target; camera.nearClipPlane = .01f; camera.farClipPlane = 20;
            go.transform.position = actor.transform.position + new Vector3(0, actor.BodyTopLocal * .5f, -5); actor.transform.rotation = Quaternion.identity; camera.Render();
            var pixels = Read(target);
            if (file != null) { var t = new Texture2D(700, 900, TextureFormat.RGBA32, false); t.SetPixels32(pixels); File.WriteAllBytes(file, t.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(t); }
            return pixels;
        }
        finally { camera.targetTexture = null; UnityEngine.Object.DestroyImmediate(go); target.Release(); UnityEngine.Object.DestroyImmediate(target); }
    }
    private static int Differ(Color32[] a, Color32[] b) { if (a.Length != b.Length) return int.MaxValue; int n = 0; for (int i = 0; i < a.Length; i++) if (!a[i].Equals(b[i])) n++; return n; }
    private static (GameObject go, PNVisualBody body) Spawn(EveRegistryHub hub, string character)
    {
        var go = new GameObject("swap check " + character); go.AddComponent<CapsuleCollider>(); var body = go.AddComponent<PNVisualBody>(); body.Begin(hub.Get<EveCharacterDefinition>().Get(EveId.Parse(character)), hub); return (go, body);
    }

    public static string Run(string dir = null)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play Mode first.");
        checks = 0; var sb = new StringBuilder(); var ink = PNVisualPaperSettings.Ink; var mode = PNVisualPaperSettings.Mode; bool bake = PNVisualPaperSettings.BakeInk; var made = new List<GameObject>(); bool wasAsync = ShaderUtil.allowAsyncCompilation;
        if (dir != null) Directory.CreateDirectory(dir);
        try
        {
            ShaderUtil.allowAsyncCompilation = false; PNVisualRuntime.InkPageLimitOverride = 4;
            PNVisualPaperSettings.BakeInk = true; PNVisualPaperSettings.Ink = PNInkMode.Baked; PNVisualPaperSettings.Mode = PNPaperShadowMode.Off; PNVisualSystem.Prune(); PNVisualRuntime.Release();
            var hub = PNInkBaseline.Hub(); PNVisualInkSwapDefinition charmed = hub.VisualInkSwaps().Get(EveId.Parse("project_n:test_charmed_ink")), cursed = hub.VisualInkSwaps().Get(EveId.Parse("project_n:test_cursed_ink"));
            var characters = hub.Get<EveCharacterDefinition>().Snapshot().Values.Where(x => { try { return PNBodySettings.Parse(x.Data).Visual is EveId look && hub.Get<PNVisualAppearanceDefinition>().TryGet(look, out _); } catch { return false; } }).GroupBy(x => PNBodySettings.Parse(x.Data).Visual.Value).Select(x => x.First().Id.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToList();      // one per appearance

            // ---- every puppet: there and back (only the pages step, so the pose stands still) ----
            foreach (var character in characters)
            {
                var (go, body) = Spawn(hub, character); made.Add(go); var actor = body.Actor; var own = actor.Page; var before = Shot(actor, null); int images = own.ImageCount, frames = 0, most = 0, last = 0; double worst = 0, open = 0;
                int handle = body.AddInk(charmed); Require(ReferenceEquals(actor.Page, own) && PNVisualRuntime.InkPagesPending == 1, character + ": the old picture stays at first");
                while (ReferenceEquals(actor.Page, own) && frames < 500)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew(); PNVisualRuntime.StepInkPages(); double ms = clock.Elapsed.TotalMilliseconds; if (frames == 0) open = ms; else worst = Math.Max(worst, ms); frames++;
                }
                var worn = actor.Page; Require(frames == images + 1, character + ": one picture a frame and one frame for the empty page: " + frames + " frames, " + images + " pictures");
                Require(worn.Ink.Id == charmed.Ink && worn.Texture.width == own.Texture.width && worn.Texture.height == own.Texture.height && worn.Leases == 2, character + ": then the new page, held by the cache and the puppet");
                var changed = Shot(actor, dir == null ? null : Path.Combine(dir, character.Replace(':', '_') + ".png")); Require(Differ(before, changed) > 2000, character + ": it looks different");
                // the same page as one made in one go, from the files
                using (var fresh = new PNVisualPageBuilder(hub, actor.Appearance, worn.Ink, true, false)) { var lease = fresh.Finish()[0]; Require(Differ(Read(lease.Page.Texture), Read(worn.Texture)) == 0, character + ": the page made in steps is the page made at once"); lease.Dispose(); }
                body.RemoveInk(handle); Require(ReferenceEquals(actor.Page, own) && worn.Leases == 1, character + ": its own ink comes back at once"); Require(Differ(before, Shot(actor, null)) == 0, character + ": exactly as before");
                handle = body.AddInk(charmed); Require(ReferenceEquals(actor.Page, worn), character + ": the second time is instant"); body.Clear(); Require(body.Actor == null && worn.Leases == 1, character + ": the pool gets a clean body");
                body.RemoveInk(handle); sb.AppendLine(character + ": " + images + " pictures, " + frames + " frames, first " + open.ToString("F1") + " ms, worst " + worst.ToString("F1") + " ms");
                UnityEngine.Object.DestroyImmediate(go); PNVisualSystem.Tick(); Require(PNVisualRuntime.InkPagesReady <= 4, "the cache keeps four at most");
            }
            PNVisualRuntime.Release(); Require(PNVisualPage.All.Count == 0, "nothing left on the card: " + PNVisualPage.All.Count);
            void Settle() { int n = 0; do PNVisualSystem.Tick(); while (PNVisualRuntime.InkPagesPending > 0 && ++n < 2000); }

            // ---- several at once, through the presenter and by hand ----
            var (gura, guraBody) = Spawn(hub, "project_n:gura"); made.Add(gura); var puppet = guraBody.Actor; var home = puppet.Page; var stat = gura.AddComponent<PNPlayerStat>();
            hub.BuffPresenters().TryGet(charmed.Id, out var definition); var presenter = definition.Create(new PNBuffPresenterContext(stat, hub.Buffs().Get(EveId.Parse("project_n:test_charmed")), null)); Settle();
            Require(puppet.Page.Ink.Id == charmed.Ink, "a Buff's presenter changes the ink of its target"); var violet = puppet.Page;
            int low = guraBody.AddInk(cursed); Settle(); Require(ReferenceEquals(puppet.Page, violet) && PNVisualRuntime.InkPagesPending == 0, "a lower priority waits and makes nothing");
            presenter.Dispose(); Require(ReferenceEquals(puppet.Page, violet), "the next ink is not there yet: the picture stays"); Settle(); Require(puppet.Page.Ink.Id == cursed.Ink, "then it is worn"); presenter.Dispose();
            Require(puppet.Page.Ink.Id == cursed.Ink, "disposing a presenter twice does nothing"); guraBody.RemoveInk(low); Require(ReferenceEquals(puppet.Page, home), "none left: its own");

            // ---- a frozen pose, the cache and the end of the session ----
            low = guraBody.AddInk(cursed); var dots = puppet.Page; var frozen = dots.Hold(); var picture = dots.Texture; var dotted = Read(picture); guraBody.RemoveInk(low); PNVisualRuntime.InkPageLimitOverride = 1; int again = guraBody.AddInk(charmed); Settle();
            Require(dots.Leases >= 1 && picture != null && picture.IsCreated() && Differ(dotted, Read(picture)) == 0, "a pose frozen in an ink keeps its picture after the puppet went on");
            Require(PNVisualRuntime.InkPagesReady == 2, "a page in use is never taken away, whatever the cache holds"); frozen.Dispose(); PNVisualSystem.Tick(); Require(PNVisualRuntime.InkPagesReady == 1 && picture == null && ReferenceEquals(puppet.Page, violet), "a free one over the limit goes");
            guraBody.RemoveInk(again); PNVisualSystem.Tick(); Require(PNVisualRuntime.InkPagesReady == 1 && ReferenceEquals(puppet.Page, home) && violet.Texture != null, "a cache of one keeps the last one used");
            PNVisualRuntime.InkPageLimitOverride = 4;

            // ---- an effect that ends before the page is whole ----
            low = guraBody.AddInk(cursed); PNVisualSystem.Tick(); PNVisualSystem.Tick(); int pages = PNVisualPage.All.Count; guraBody.RemoveInk(low); PNVisualSystem.Tick();
            Require(PNVisualRuntime.InkPagesPending == 0 && PNVisualPage.All.Count == pages - 1 && ReferenceEquals(puppet.Page, home), "a page nobody waits for any more is dropped");

            // ---- live ink, the player alone live, pre-baked shade ----
            again = guraBody.AddInk(charmed); Settle();
            foreach (var setting in new[] { PNInkMode.LiveKeyActors, PNInkMode.LiveActors, PNInkMode.Baked })
            {
                PNVisualPaperSettings.Ink = setting; PNVisualRuntime.BeginRebuild(hub); while (!PNVisualRuntime.RebuildStep(50)) { }
                puppet.KeyActor = true; Settle(); bool live = setting != PNInkMode.Baked; Require(puppet.Page.Live == live && puppet.Page.Ink.Id == charmed.Ink, setting + ": the temporary ink follows the setting"); Shot(puppet, dir == null ? null : Path.Combine(dir, "gura_" + setting + ".png"));
                puppet.KeyActor = false; Settle(); Require(puppet.Page.Live == (setting == PNInkMode.LiveActors) && puppet.Page.Ink.Id == charmed.Ink, setting + ": and who the key actors are");
            }
            PNVisualPaperSettings.Mode = PNPaperShadowMode.Baked; PNVisualRuntime.BeginRebuild(hub); while (!PNVisualRuntime.RebuildStep(50)) { }
            puppet.RefreshShadowMode(); Settle(); Require(puppet.Page.Ink.Id == charmed.Ink && (puppet.CasterTriangles == 0 || puppet.ShadeActive), "the pre-baked shade is made on the temporary page"); Shot(puppet, dir == null ? null : Path.Combine(dir, "gura_shade.png"));
            guraBody.RemoveInk(again); Require(puppet.Page.Ink.Id == PNInkIds.Puppet && (puppet.CasterTriangles == 0 || puppet.ShadeActive), "and on its own page after it");

            // ---- no puppet, a body remade, a page that cannot be made ----
            var flat = new GameObject("swap check flat"); made.Add(flat); var flatBody = flat.AddComponent<PNVisualBody>(); int none = flatBody.AddInk(charmed); Settle(); flatBody.RemoveInk(none); Require(flatBody.Actor == null, "a body drawn with flat sprites: no change, no error");
            again = guraBody.AddInk(charmed); guraBody.Begin(hub.Get<EveCharacterDefinition>().Get(EveId.Parse("project_n:gura")), hub); Settle(); Require(guraBody.Actor != null && guraBody.Actor.Page.Ink.Id == charmed.Ink, "a puppet made again wears the ink that is still asked for");
            guraBody.RemoveInk(again); Require(guraBody.Actor.Page.Ink.Id == PNInkIds.Puppet, "and gives it back");
            UnityEngine.Object.DestroyImmediate(gura); PNVisualSystem.Prune(); PNVisualRuntime.Release(); Require(PNVisualPage.All.Count == 0 && PNVisualRuntime.InkPagesReady == 0, "nothing left at the end: " + PNVisualPage.All.Count);
            sb.Insert(0, "PASS " + checks + "\n"); return sb.ToString();
        }
        finally
        {
            foreach (var go in made) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            PNVisualRuntime.InkPageLimitOverride = 0; PNVisualPaperSettings.BakeInk = bake; PNVisualPaperSettings.Ink = ink; PNVisualPaperSettings.Mode = mode; PNVisualSystem.Prune(); PNVisualRuntime.Release(); ShaderUtil.allowAsyncCompilation = wasAsync;
        }
    }
}
#endif
