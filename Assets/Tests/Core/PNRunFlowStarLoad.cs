#if UNITY_5_3_OR_NEWER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: What the heaviest Sidus skills cost (Docs/StarSidusSkillsPlan.md SS6): `-pn-run-flow-scenario=starload`, made for a release Player. The first room of the Star Trial is cleared, then groups of blessed Star monsters
//     fight a player that cannot die, on their own AI; their heavy skill is refilled only when all of the group are free, so they begin it together. The frame rate has no limit. For each group: frames a second, median, slowest
//     hundredth, frames over 16.7 and 33 ms, main thread and graphics card, over the frames in which at least two of them run the heavy skill, and over all the others.
// VI: Đo các chiêu Sidus nặng nhất của nhóm Star trên bản phát hành: từng nhóm quái được ban phước cùng ra chiêu nặng một lúc, không giới hạn số khung.
public sealed partial class PNRunFlowPlayReview
{
    private sealed class LoadPart { public readonly List<double> Frame = new List<double>(), Main = new List<double>(), Card = new List<double>(); }
    private static string Ms(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
    private void Report(string name, LoadPart part)
    {
        if (part.Frame.Count < 30) { lines.Add("LOAD " + name + ": only " + part.Frame.Count + " frames"); return; }
        double At(List<double> list, double share) { if (list.Count == 0) return -1; var sorted = list.OrderBy(x => x).ToList(); return sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * share))]; }
        lines.Add("LOAD " + name + ": " + Ms(part.Frame.Count * 1000d / part.Frame.Sum()) + " fps over " + Ms(part.Frame.Sum() / 1000) + " s; frame median " + Ms(At(part.Frame, .5)) + ", slowest hundredth " + Ms(At(part.Frame, .99)) + ", longest " + Ms(part.Frame.Max())
            + " ms; over 16.7 ms " + part.Frame.Count(x => x > 16.7) + ", over 33 ms " + part.Frame.Count(x => x > 33.4) + " of " + part.Frame.Count + "; main thread " + Ms(At(part.Main, .5)) + " / " + Ms(At(part.Main, .99)) + " ms; card " + Ms(At(part.Card, .5)) + " / " + Ms(At(part.Card, .99)) + " ms");
    }
    private IEnumerator StarLoad()
    {
        var room = Game.Runs.Room; var world = room.World; var nav = PNWorldNavigation.Find(world); PNStat Tough() { var stat = PlayerStat; stat.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e9, 0) }); stat.SetCurrent(PNContentIds.Health, stat.GetMax(PNContentIds.Health)); return stat; }
        Tough(); if (room.Flow.Phase == PNRoomPhase.Waiting) { var start = StartItem(room); yield return WalkTo(start); Game.Sync.Send(start.Target, PNInteractable.Command); }
        float end = Time.realtimeSinceStartup + 60f; while (room.Flow.Phase != PNRoomPhase.Cleared && Time.realtimeSinceStartup < end) { Kill(room); yield return null; }
        if (!Check(room.Flow.Phase == PNRoomPhase.Cleared, "the room is cleared before measuring")) yield break;
        yield return Seconds(3f); var centre = Player.transform.position; QualitySettings.vSyncCount = 0; Application.targetFrameRate = Application.isMobilePlatform ? 120 : -1;   /* -1 means 30 on Android */
        lines.Add("LOAD machine: " + SystemInfo.processorType + ", " + SystemInfo.graphicsDeviceName + ", " + Screen.width + " x " + Screen.height + ", quality " + QualitySettings.names[QualitySettings.GetQualityLevel()] + ", development build " + Debug.isDebugBuild);
        var timing = new FrameTiming[1]; int round = 0;
        void Take(LoadPart part)
        {
            part.Frame.Add(Time.unscaledDeltaTime * 1000d); FrameTimingManager.CaptureFrameTimings(); if (FrameTimingManager.GetLatestTimings(1, timing) == 0) return;
            double main = timing[0].cpuMainThreadFrameTime - timing[0].cpuMainThreadPresentWaitTime; if (main > 0 && main < 1000) part.Main.Add(main); if (timing[0].gpuFrameTime > 0 && timing[0].gpuFrameTime < 1000) part.Card.Add(timing[0].gpuFrameTime);
        }
        var empty = new LoadPart(); yield return null; end = Time.realtimeSinceStartup + 6f; while (Time.realtimeSinceStartup < end) { yield return null; Take(empty); } Report("empty room", empty);
        foreach (var (kind, count, heavy) in new[] { ("starweaver", 2, "starweaver_web"), ("starreaper", 2, "starreaper_ring"), ("starweaver", 4, "starweaver_web"), ("starreaper", 4, "starreaper_ring"), ("both", 4, null) })
        {
            var made = new List<EveEntityLoader>(); var leases = new List<IDisposable>(); round++; var host = PNEntityHosts.For(Game.Session); Exception wrong = null;
            string Kind(int i) => kind != "both" ? kind : i % 2 == 0 ? "starweaver" : "starreaper";
            for (int i = 0; i < count; i++)
            {
                var wish = centre + Quaternion.AngleAxis(360f * i / count + 20f, Vector3.up) * Vector3.right * 2.4f;
                if (!nav.TryProject(wish, 1.5f, out var place)) { Fail("no floor for monster " + i); yield break; }
                string id = "project_n:" + Kind(i); host.TrySpawn(new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = id, World = world, WorldIncarnation = world.Incarnation, ContentSlot = "starload_" + round + "_" + i, SceneKey = "starload", EntityKey = "", Position = place }, null, made.Add, error => wrong = error);
            }
            yield return Until(count + " " + kind + " arrive", () => wrong != null || made.Count == count && made.All(x => x.GetComponent<PNEnemyStat>().CanBeSidus), 25); if (wrong != null) Fail(kind + " could not be made: " + wrong.Message); if (failed) yield break;
            foreach (var body in made) { var stat = body.GetComponent<PNEnemyStat>(); stat.SetSource(EveId.Parse("test:tough"), new[] { new EveStatModifier(PNContentIds.Health, 1e9, 0) }); stat.SetCurrent(PNContentIds.Health, stat.GetMax(PNContentIds.Health)); leases.Add(stat.LockSidus("test:starload")); }
            var skills = made.Select(x => x.GetComponent<PNEnemySkill>()).ToArray(); bool Heavy(PNEnemySkill s) { var running = s.CurrentInvocation; if (!s.IsExecutingEnemyAction || running == null) return false; var id = running.SkillId.ToString(); return id.EndsWith("starweaver_web") || id.EndsWith("starreaper_ring"); }
            yield return Seconds(2f);
            var together = new LoadPart(); var others = new LoadPart(); int began = 0; bool was = false, shot = false; float since = 0f; end = Time.realtimeSinceStartup + 40f;
            while (Time.realtimeSinceStartup < end)
            {
                yield return null; int running = skills.Count(Heavy); bool now = running >= Math.Min(count, 2); if (now && !was) { began++; since = Time.realtimeSinceStartup; } was = now;
                if (skills.Any(x => x.Failure != null)) { Fail("a monster failed: " + skills.First(x => x.Failure != null).Failure.Message); yield break; }
                // What a cast leaves behind (needles on their way, threads, the shadows' arrows) belongs to it.
                Take(now || began > 0 && !now && Time.realtimeSinceStartup - since < 5.5f ? together : others);
                if (skills.All(x => !x.IsExecutingEnemyAction)) foreach (var skill in skills) foreach (var ready in skill.GetComponent<PNAbilityManager>().Abilities.Instances.OfType<PNAbilityCooldown>()) { var id = ready.Id.ToString(); if (ready.Current == 0 && (id.Contains("starweaver_web") || id.Contains("starreaper_ring"))) ready.ResetToFull(); }
                if (!shot && began == 2 && Time.realtimeSinceStartup - since > (kind == "starweaver" ? 4.4f : 1.5f)) { shot = true; yield return Shot("load_" + kind + "_" + count); yield return null; yield return null; }
            }
            Report(count + " " + kind + ", heavy skill together (" + began + " times)", together); Report(count + " " + kind + ", the rest", others); Check(began >= 3, count + " " + kind + " began the heavy skill together " + began + " times");
            foreach (var lease in leases) lease?.Dispose(); var source = PNCombatSource.Capture(PlayerStat); foreach (var body in made) if (body != null) { var stat = body.GetComponent<PNStat>(); stat.RemoveSource(EveId.Parse("test:tough")); stat.ReceiveDamage(source.Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True)); }
            yield return Seconds(4f); Tough(); Player.transform.position = centre;
        }
    }
}
#endif
