#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

// EN: How much memory and time the cells of a large world take (Docs/WorldNavigationPlan.md WN5): made, edited, read, looked over for a client, saved and restored. Edit Mode, no scene, nothing kept; `Run` returns the numbers.
// VI: Dữ liệu ô của thế giới lớn tốn bao nhiêu bộ nhớ và thời gian: tạo, sửa, đọc, soát cho khách, lưu, mở lại. Chạy ở Edit Mode, không đụng cảnh.
public static class PNGridCellsBench
{
    private static readonly string[] Palette = { "project_n:grass", "project_n:void", "project_n:stone", "project_n:water" };
    private static long Memory() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return GC.GetTotalMemory(true); }
    private static double Ms(Action work) { var clock = Stopwatch.StartNew(); work(); return clock.Elapsed.TotalMilliseconds; }

    public static string Run(int side)
    {
        var descriptor = new PNGridWorldDescriptor(side, side, .5f, "project_n:test_flat", 1); PNGridWorldData data = null; long before = Memory(); double make = Ms(() => data = new PNGridWorldData(descriptor, Palette)); long made = Memory();
        var random = new Random(5); int near = Math.Min(side, 1024);
        double solid = Ms(() => { for (int i = 0; i < 2000; i++) data.SetSolid(random.Next(near), random.Next(near), true); }), ground = Ms(() => { for (int i = 0; i < 2000; i++) data.SetGroundCell(random.Next(near / 4), random.Next(near / 4), 2); });
        long edited = Memory(), sum = 0;
        double read = Ms(() => { for (int k = 0; k < 4; k++) for (int z = 0; z < 512; z++) for (int x = 0; x < 512; x++) { sum += data.GroundAt(x, z); if (data.IsSolid(x, z)) sum++; } }), flat = Ms(() => { if (!data.IsFlat()) sum++; });
        var sender = new PNGridChunkSender(data); var focus = new List<(float, float)> { (100f, 100f) };
        while (sender.Collect(focus, 64, 1 << 20, 0, out _, out _)) sender.Commit();
        double collect = Ms(() => { for (int i = 0; i < 50; i++) sender.Collect(focus, 1, 1, 0, out _, out _); }) / 50;
        PNGridWorldSnapshot snapshot = null; string text = null; PNGridWorldSnapshot parsed = null; var fresh = new PNGridWorldData(descriptor, Palette);
        double build = Ms(() => snapshot = PNGridWorldSnapshot.Build(data, descriptor, null, null)), write = Ms(() => text = snapshot.ToJson().ToString(Newtonsoft.Json.Formatting.None));
        double parse = Ms(() => parsed = PNGridWorldSnapshot.Parse(Newtonsoft.Json.Linq.JToken.Parse(text), descriptor)), apply = Ms(() => parsed.ApplyAll(fresh)); long after = Memory();
        bool same = true; for (int z = 0; z < near && same; z++) for (int x = 0; x < near; x++) if (fresh.GroundAt(x, z) != data.GroundAt(x, z) || fresh.IsSolid(x, z) != data.IsSolid(x, z)) { same = false; break; }
        GC.KeepAlive(data);
        return side + " cells: make " + make.ToString("F0") + " ms, " + ((made - before) / 1048576.0).ToString("F1") + " MB, after 4000 edits " + ((edited - before) / 1048576.0).ToString("F1") + " MB; a wall " + (solid / 2).ToString("F1") + " us, a ground " + (ground / 2).ToString("F1") +
            " us, 1M reads " + read.ToString("F1") + " ms, flat " + flat.ToString("F3") + " ms, a client looked over " + collect.ToString("F3") + " ms; save: encode " + build.ToString("F0") + " ms, text " + write.ToString("F0") + " ms " + text.Length / 1024 + " KB, parse " + parse.ToString("F0") +
            " ms, restore " + apply.ToString("F0") + " ms, same " + same + "; different blobs " + snapshot.Blobs.Select(Convert.ToBase64String).Distinct().Count() + " of " + snapshot.Blobs.Count + " (" + sum + ", " + (after - edited) / 1048576 + ")";
    }
}
#endif
