#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// Opt-in Play review of the test arena (Docs/SandboxPlan.md, step G14): with the scene ErMode (now a shell) open in the Editor, a trigger file `.utmp/ArenaTrigger.txt` (line 1 = output folder) makes the next Play Mode
// start check that the default world is `project_n:test_arena`, the player stands at the entry, the dummy and the four star creatures are made, the camera shows the world's view, then it writes a frame and the
// result to <output>/arena.txt. Not production code.
public sealed class PNArenaPlayReview : MonoBehaviour
{
#if UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        var trigger = Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "ArenaTrigger.txt");
        if (!File.Exists(trigger)) return;
        var rows = File.ReadAllLines(trigger); File.Delete(trigger);
        var host = new GameObject("PNArenaPlayReview"); DontDestroyOnLoad(host); var review = host.AddComponent<PNArenaPlayReview>(); review.output = rows.Length > 0 ? rows[0].Trim() : null; review.hold = rows.Length > 1 && rows[1].Trim() == "hold";
    }
#endif
    public string output; public bool hold;   // line 2 of the trigger "hold": leave Play Mode running after the review (for measuring by hand)
    private readonly List<string> lines = new List<string>(); private bool failed;
    private void Check(bool value, string what) { if (!value) failed = true; lines.Add((value ? "PASS " : "FAIL ") + what); Debug.Log("Arena " + (value ? "PASS " : "FAIL ") + what); }

    private IEnumerator Start()
    {
        output = string.IsNullOrEmpty(output) ? Path.Combine(Application.temporaryCachePath, "Arena") : output; Directory.CreateDirectory(output);
        float end = Time.realtimeSinceStartup + 60f;
        while (!(EveRegistrySession.IsReady && PNLocalWorldContext.Current?.World != null && PNLocalWorldContext.Current.Actor != null) && Time.realtimeSinceStartup < end) yield return null;
        Check(EveRegistrySession.IsReady && PNLocalWorldContext.Current?.World != null, "the session is ready and a world is viewed");
        if (failed) { Finish(); yield break; }
        var world = PNLocalWorldContext.Current.World;
        Check(world.DefinitionId.ToString() == "project_n:test_arena", "the viewed world is the test arena (" + world.DefinitionId + ")");
        Check(PNGameFlow.Phase == PNFlowPhase.Run, "the flow phase is Run");
        string[] wanted = { "project_n:dummy", "project_n:starkeeper", "project_n:starchanter", "project_n:starreaper", "project_n:starforger", "project_n:starherald" };
        end = Time.realtimeSinceStartup + 30f;
        while (wanted.Any(id => UnityEngine.Object.FindObjectsByType<PNStat>().Count(x => x.CharacterDefinitionId == id) != 1) && Time.realtimeSinceStartup < end) yield return null;
        foreach (var id in wanted) Check(UnityEngine.Object.FindObjectsByType<PNStat>().Count(x => x.CharacterDefinitionId == id) == 1, "exactly one " + id + " is made by the map's fixed groups");
        var player = PNLocalWorldContext.Current.Actor;
        Check(player != null && PNEntityRoles.IsPlayer(player), "the local actor is a player");
        if (player != null)
        {
            var p = player.transform.position; lines.Add("NOTE player at " + p);
            Check(Mathf.Abs(p.x - 12f) < 1.5f && Mathf.Abs(p.z - 12f) < 1.5f, "the player stands at the entry (cell 24,24 = 12 m,12 m)");
            foreach (var stat in UnityEngine.Object.FindObjectsByType<PNStat>().Where(x => wanted.Contains(x.CharacterDefinitionId))) lines.Add("NOTE " + stat.CharacterDefinitionId + " at " + stat.transform.position);
        }
        // The Starherald stands 2 m from the Starchanter and 3 m from the Starkeeper: within a few seconds it must have given Sidus (the Star package) to two of its neighbours and never to itself.
        end = Time.realtimeSinceStartup + 20f; int sidus = 0;
        while (Time.realtimeSinceStartup < end && (sidus = UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Count(x => x.IsSidus)) < 2) yield return null;
        var herald = UnityEngine.Object.FindObjectsByType<PNEnemyStat>().FirstOrDefault(x => x.CharacterDefinitionId == "project_n:starherald");
        Check(sidus == 2, "the Starherald cast once: exactly two monsters are Sidus (" + sidus + ")");
        Check(herald != null && !herald.IsSidus, "the Starherald did not give itself Sidus");
        foreach (var stat in UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Where(x => x.IsSidus)) lines.Add("NOTE Sidus on " + stat.CharacterDefinitionId);
        var presentation = herald != null ? herald.GetComponent<PNHeraldPresentation>() : null; lines.Add("NOTE herald effect objects: " + (presentation != null && presentation.HasEffects));
        // The Sidus look (Docs/BuffLookPlan.md): every Sidus monster wears the star crown (a Buff presenter fed by the replica), which reserves room over its head; end effects are configured for the session.
        yield return new WaitForSeconds(.6f);
        int crowns = UnityEngine.Object.FindObjectsByType<MeshRenderer>().Count(r => r.name == "Sidus crown" && r.enabled);
        Check(crowns == sidus, "each Sidus monster draws a star crown (" + crowns + ")");
        foreach (var stat in UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Where(x => x.IsSidus)) Check(Mathf.Abs(PNOverheadSpace.HeightOf(stat.gameObject) - PNSidusCrownTimeline.Reserve) < 1e-4f, "the crown reserves room over " + stat.CharacterDefinitionId);
        Check(PNBuffDetachedEffects.For(EveRegistrySession.Context) != null, "Buff end effects are configured for the session");
        {   // diagnostics (screen px): head_top, body top, crown mesh bounds, health bar root, per Sidus monster
            var cam = PNCameraDirector.Current?.ViewCamera;
            var crownRenderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>().Where(r => r.name == "Sidus crown").ToArray();
            foreach (var stat in UnityEngine.Object.FindObjectsByType<PNEnemyStat>().Where(x => x.IsSidus))
            {
                var actor = stat.GetComponentInChildren<PNVisualActor>(); if (cam == null || actor == null) continue;
                actor.TryGetSocketWorld("head_top", out var headTop); var bodyTop = actor.transform.TransformPoint(new Vector3(0, actor.BodyTopLocal, 0));
                var crown = crownRenderers.OrderBy(r => Vector3.Distance(r.bounds.center, headTop)).FirstOrDefault();
                var bar = GameObject.Find("Combat UI " + stat.EntityId);
                Vector3 S(Vector3 w) => cam.WorldToScreenPoint(w);
                float ringTop = float.MinValue; var ringCenter = bodyTop + Vector3.up * PNSidusCrownTimeline.Height(1f); var tilt = Quaternion.Euler(PNSidusCrownTimeline.Tilt, 0f, 0f);
                for (int a = 0; a < 360; a += 5) ringTop = Mathf.Max(ringTop, S(ringCenter + tilt * new Vector3(Mathf.Cos(a * Mathf.Deg2Rad), 0f, Mathf.Sin(a * Mathf.Deg2Rad)) * PNSidusCrownTimeline.Radius + cam.transform.up * .05f).y);
                lines.Add("NOTE " + stat.CharacterDefinitionId + " ring top (stars included) " + ringTop.ToString("0") + " bar root " + (bar != null ? S(bar.transform.position).y.ToString("0") : "none") + " room " + PNOverheadSpace.HeightOf(stat.gameObject));
                if (crown != null && bar != null)
                {   // the highest star (its centre plus half its size) against the bar's ring, both in screen px: the bar sits just over the crown
                    var mesh = crown.GetComponent<MeshFilter>().sharedMesh; var v = mesh.vertices; var uv = mesh.uv; var cell = PNHeraldArt.Cell(PNHeraldArt.Star); float top = float.MinValue;
                    for (int k = 0; k < v.Length; k += 4) if (cell.Contains(uv[k] + new Vector2(1e-4f, 1e-4f))) top = Mathf.Max(top, S((v[k] + v[k + 2]) * .5f).y + .5f * Mathf.Abs(S(v[k + 2]).y - S(v[k]).y));
                    float ring = S(bar.transform.position).y + 6f * cam.pixelHeight / 720f;   // the ring's lower edge sits one glow margin over the document root (PNUiRuntime.WorldView)
                    float gap = ring - top; lines.Add("NOTE " + stat.CharacterDefinitionId + " crown-to-bar gap " + gap.ToString("0.0") + " px");
                    Check(gap > -6f * cam.pixelHeight / 720f && gap < 14f * cam.pixelHeight / 720f, "the bar sits just over the crown (a light touch is fine, user 2026-12-06) on " + stat.CharacterDefinitionId + " (" + gap.ToString("0.0") + " px)");
                }
                lines.Add("NOTE " + stat.CharacterDefinitionId + " feet " + S(stat.transform.position) + " headTop " + S(headTop) + " bodyTop " + S(bodyTop)
                    + " crown " + (crown != null ? S(crown.bounds.center) + " ext " + crown.bounds.extents : "none") + " bar " + (bar != null ? S(bar.transform.position).ToString() : "none")
                    + " actorScale " + actor.transform.lossyScale + " actorRot " + actor.transform.rotation.eulerAngles + " headLocal " + actor.transform.InverseTransformPoint(headTop) + " bodyTopLocal " + actor.BodyTopLocal);
            }
        }
        yield return new WaitForEndOfFrame();
        var crownFrame = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, "crown.png"), crownFrame.EncodeToPNG()); Destroy(crownFrame); lines.Add("frame " + Path.Combine(output, "crown.png"));
        yield return EndingsInPlay();
        yield return new WaitForSeconds(3f);
        // The camera follows the view the world asks for (pitch and background from the camera view definition, not fixed numbers: the shell view went from 45 to 38).
        var director = PNCameraDirector.Current; var view = director?.ViewCamera; var shellView = director?.View;
        var background = shellView != null ? new Color(shellView.BackgroundR, shellView.BackgroundG, shellView.BackgroundB, 1f) : Color.clear;
        Check(view != null && shellView != null && Mathf.Abs(Mathf.DeltaAngle(view.transform.rotation.eulerAngles.x, shellView.Pitch)) < 1f && view.clearFlags == CameraClearFlags.SolidColor
            && Mathf.Abs(view.backgroundColor.r - background.r) + Mathf.Abs(view.backgroundColor.g - background.g) + Mathf.Abs(view.backgroundColor.b - background.b) < .01f,
            "the camera shows the world's view (pitch " + (shellView != null ? shellView.Pitch.ToString("0") : "?") + ", its solid background)");
        if (view != null) lines.Add("NOTE camera at " + view.transform.position + " rot " + view.transform.rotation.eulerAngles + " bg " + view.backgroundColor + " view bg " + background);
        yield return new WaitForEndOfFrame();
        var texture = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, "arena.png"), texture.EncodeToPNG()); Destroy(texture); lines.Add("frame " + Path.Combine(output, "arena.png"));
        Finish();
    }
    // The crown's warning and both gameplay endings in Play (user 2026-12-06): the Starherald refreshes Sidus every 12 s before its 15 s run out, so the review fast-forwards
    // the Starchanter's Buffs (authority collection) into the last 3 s, records the warning, lets it expire (shatter), then dispels the Starkeeper's (shatter). Frames go to
    // <output>/end/NNN.png; the health bar's height is sampled every frame after each ending (it must ease down, not jump).
    private IEnumerator EndingsInPlay()
    {
        var cam = PNCameraDirector.Current?.ViewCamera; var sidusId = EveId.Parse("project_n:sidus_star");
        var chanter = UnityEngine.Object.FindObjectsByType<PNEnemyStat>().FirstOrDefault(x => x.IsSidus && x.CharacterDefinitionId == "project_n:starchanter");
        var keeper = UnityEngine.Object.FindObjectsByType<PNEnemyStat>().FirstOrDefault(x => x.IsSidus && x.CharacterDefinitionId == "project_n:starkeeper");
        if (cam == null || chanter == null || keeper == null) { Check(false, "endings in Play: a camera and both Sidus monsters"); yield break; }
        var folder = Path.Combine(output, "end"); Directory.CreateDirectory(folder); foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        int frame = 0;
        IEnumerator Shot() { yield return new WaitForEndOfFrame(); var t = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(folder, (frame++).ToString("D3") + ".png"), t.EncodeToPNG()); Destroy(t); }
        float Bar(PNStat stat) { var bar = GameObject.Find("Combat UI " + stat.EntityId); return bar != null ? cam.WorldToScreenPoint(bar.transform.position).y - cam.WorldToScreenPoint(stat.transform.position).y : float.NaN; }
        int Endings() => UnityEngine.Object.FindObjectsByType<MeshRenderer>().Count(r => r.name == "Sidus crown ending" && r.enabled);

        var buffs = chanter.GetComponent<PNBuffManager>().Buffs; var sidus = buffs.Snapshot().FirstOrDefault(x => x.Id == sidusId);
        Check(sidus?.Remaining != null, "the Starchanter's Sidus has a countdown (" + sidus?.Remaining + ")");
        if (sidus?.Remaining == null) yield break;
        buffs.Advance(sidus.Remaining.Value - 2.6);
        yield return new WaitForSeconds(.4f);
        var left = buffs.Snapshot().FirstOrDefault(x => x.Id == sidusId)?.Remaining; lines.Add("NOTE Starchanter Sidus left after fast-forward " + left);
        Check(left != null && left < PNSidusCrownTimeline.WarnSeconds, "the Starchanter's Sidus is in its last " + PNSidusCrownTimeline.WarnSeconds + " s");
        float warnFrom = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup - warnFrom < .5f) yield return Shot();   // a few warning frames (4 Hz blink)
        float before = Bar(chanter); var heights = new List<float>(); bool shattered = false; float end = Time.realtimeSinceStartup + 4f;
        while (Time.realtimeSinceStartup < end && chanter.IsSidus) yield return null;
        Check(!chanter.IsSidus, "the Starchanter's Sidus expired");
        for (float t0 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t0 < .6f;) { shattered |= Endings() > 0; heights.Add(Bar(chanter)); yield return Shot(); }
        Check(shattered, "expiry draws the shatter in Play");
        lines.Add("NOTE bar of Starchanter (expired, frames slowed by screenshots): " + string.Join(" ", heights.Select(h => h.ToString("0"))));

        yield return null; yield return null;   // the frame after the last screenshot is as long as writing it: the bar would come down within it
        var keeperBuffs = keeper.GetComponent<PNBuffManager>().Buffs; before = Bar(keeper); heights.Clear(); shattered = false;
        keeperBuffs.RemoveMatching(x => x.Id == sidusId, PNBuffEndReason.Dispelled);
        yield return null;
        Check(!keeper.IsSidus, "the Starkeeper's Sidus was dispelled");
        for (float t0 = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t0 < .6f;) { shattered |= Endings() > 0; heights.Add(Bar(keeper)); yield return null; }   // no screenshots here: capturing makes each frame long, which hides the easing
        Check(shattered, "a dispel draws the shatter in Play");
        Ease("Starkeeper (dispelled)", before, heights);
        Check(PNOverheadSpace.HeightOf(chanter.gameObject) == 0 || chanter.IsSidus, "the Starchanter's room is returned");
        lines.Add("frames " + frame + " in " + folder);
        yield return new WaitForSeconds(.3f);
        Check(Endings() == 0, "the shatters finish and leave nothing drawn");
    }
    // The bar comes down by the reserved height over several frames (PNOverheadSpace eases at 1.5 m/s), not in one step.
    private void Ease(string who, float before, List<float> heights)
    {
        var valid = heights.Where(h => !float.IsNaN(h)).ToList(); if (valid.Count == 0 || float.IsNaN(before)) { Check(false, "the bar of " + who + " can be measured"); return; }
        float drop = before - valid[valid.Count - 1], biggest = 0, prev = before; int moving = 0;
        foreach (var h in valid) { float step = prev - h; biggest = Mathf.Max(biggest, step); if (step > .5f) moving++; prev = h; }
        lines.Add("NOTE bar of " + who + ": down " + drop.ToString("0.0") + " px over " + moving + " frames, biggest step " + biggest.ToString("0.0") + " px; " + string.Join(" ", valid.Take(20).Select(h => h.ToString("0"))));
        Check(drop > 10f && moving >= 3 && biggest < drop * .6f, "the bar of " + who + " eases down after the crown ends (" + drop.ToString("0") + " px, " + moving + " frames)");
    }

    private void Finish()
    {
        File.WriteAllText(Path.Combine(output, "arena.txt"), (failed ? "FAIL\n" : "PASS\n") + string.Join("\n", lines));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Application.dataPath), ".utmp", "ArenaDone.txt"), failed ? "FAIL" : "PASS");
#if UNITY_EDITOR
        if (!hold) UnityEditor.EditorApplication.isPlaying = false;
#endif
    }
}
#endif
