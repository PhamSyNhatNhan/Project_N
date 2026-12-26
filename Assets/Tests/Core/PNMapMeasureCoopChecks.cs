#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Profiling;

// EN: What a large map costs while it is played (Docs/WorldNavigationPlan.md, step WN6): `--pn-map-measure=<folder> --pn-map-role=<host|c1> --pn-map-cells=<cells a side> --pn-map-things=<number> --pn-auto-start=hall
//     --pn-content-test` in a Development build, on a PC or a phone. The host makes a world of noise ground, water and that many placed things (PNGameplayContentModule registers it for this flag, with the same numbers on every machine), goes there alone or, with `--pn-map-guests=1`,
//     with c1 (`--pn-map-address=<ip>`, otherwise this machine). Everybody stands, runs, then fights 24 real monsters for `--pn-map-fight=<seconds>` (40). Written per part: frame times, the slowest frames and what happened in them, the
//     work of the main thread, the card, the path search, memory, chunks and pictures. At the end the world is saved while the fight goes on, read again, and 300 path questions are timed one by one.
//     `--pn-map-quick` leaves out the run, the save and the path questions; `--pn-map-bullets=<n>` keeps that many real enemy projectiles flying at the players during the fight; `--pn-map-profile` records five seconds of it, with
//     `--pn-map-stacks` also where every piece of garbage is made.
//     Numbers, not verdicts: only errors, a fall, missing monsters or a failed save fail the check. `--pn-map-no-limit` lifts the size limit of phones for this check.
// VI: Đo một map lớn khi chơi thật: đứng, chạy, đánh 24 quái, lưu và đọc lại; ghi thời gian khung, khung chậm nhất, tìm đường, bộ nhớ, số khu. Chạy một mình hoặc hai máy, trên PC hay điện thoại.
public sealed class PNMapMeasureCoopChecks : PNHandCoopScript
{
    protected override string FolderArg => "--pn-map-measure=";
    protected override string RoleArg => "--pn-map-role=";
    protected override string Address => Arg("--pn-map-address=") ?? base.Address;
    protected override IEnumerator Script(string role) => role == "host" ? Host() : Client();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early() { if (Arg("--pn-map-measure=") == null) return; Listen(); if (Environment.GetCommandLineArgs().Contains("--pn-map-no-limit")) PNGridPhoneLimits.Simulated = false; }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install() { if (Arg("--pn-map-measure=") != null) Make<PNMapMeasureCoopChecks>(); }

    private static int Monsters => (int)Number("--pn-map-monsters=", 24);
    private static readonly string[] Kinds = { "starkeeper", "starreaper", "starchanter", "starherald", "starforger", "starweaver" };
    private static readonly EveId World = EveId.Parse("project_n:check_measure_grid");
    private static int Number(string flag, int otherwise) => int.TryParse(Arg(flag), out int n) ? n : otherwise;
    private static string N(double v, string form = "0.0") => v.ToString(form, CultureInfo.InvariantCulture);
    private static bool Pair => Arg("--pn-map-guests=") == "1";
    private static bool Flag(string name) => Environment.GetCommandLineArgs().Contains(name);
    private static int Bullets => Number("--pn-map-bullets=", 0);

    private EveWorldContext world; private PNGridWorldController controller; private PNGridWorldHost host; private PNGroundView ground; private EveEntityLoader mine; private float lowest; private string lowestWho = "nobody"; private bool fighting; private int died, spawned;

    // ---------------------------------------------------------------------------------------------- measuring
    private sealed class Part
    {
        public string Name; public float Began; public readonly List<double> Frame = new List<double>(), Main = new List<double>(), Card = new List<double>(), Navigation = new List<double>(), Keeper = new List<double>(); public readonly List<(double Ms, string What)> Slow = new List<(double, string)>();
        public int Garbage, Chunks, Pictures, Tiles, Blank, Blurry, Bare; public long Managed, Used, Flying; public int Held, Bodies, Looks, MostFlying;
    }
    private Part part; private ProfilerRecorder navigation, used, collected; private readonly FrameTiming[] timing = new FrameTiming[1]; private int garbage, chunks, pictures, tiles; private double navigationBefore, keeperBefore; private bool resting;
    private void Begin(string name) { part = new Part { Name = name, Began = Time.realtimeSinceStartup }; garbage = GC.CollectionCount(0); chunks = host.ChunksBuilt; pictures = ground != null ? ground.Bakes : 0; tiles = PNPlaceableLooks.BakedTiles; resting = true; }
    private void Update()
    {
        if (role != "host") Waiting();
        if (part == null || host == null) return; FrameTimingManager.CaptureFrameTimings(); if (resting) { resting = false; return; }   // the first frame still holds what came before
        double ms = Time.unscaledDeltaTime * 1000; part.Frame.Add(ms); int g = GC.CollectionCount(0) - garbage, c = host.ChunksBuilt - chunks, p = ground != null ? ground.Bakes - pictures : 0, t = PNPlaceableLooks.BakedTiles - tiles; garbage += g; chunks += c; pictures += p; tiles += t; part.Garbage += g; part.Chunks += c; part.Pictures += p; part.Tiles += t;
        double main = 0; if (FrameTimingManager.GetLatestTimings(1, timing) > 0) { main = timing[0].cpuMainThreadFrameTime - timing[0].cpuMainThreadPresentWaitTime; if (main > 0 && main < 1000) part.Main.Add(main); if (timing[0].gpuFrameTime > 0 && timing[0].gpuFrameTime < 1000) part.Card.Add(timing[0].gpuFrameTime); }
        double n = navigation.Valid ? navigation.LastValue / 1e6 : 0; part.Navigation.Add(n); var keeper = PNGridFloorKeeper.Of(host); double k = keeper != null ? keeper.LastMilliseconds : 0; part.Keeper.Add(k);
        if (ms > 33.4 && part.Slow.Count < 4000) part.Slow.Add((ms, N(ms) + " ms at " + N(Time.realtimeSinceStartup - part.Began) + " s (path " + N(n, "0.00") + ", floors " + N(k) + (g > 0 ? ", " + g + " collections" : "") + (c > 0 ? ", " + c + " chunks" : "") + (p > 0 ? ", " + p + " ground pictures" : "") + (t > 0 ? ", " + t + " tiles" : "") + ")"));
        PNPlaceableLooks.CountView(out _, out int blurry, out int blank); if (blank > 0) part.Blank++; if (blurry > 0) part.Blurry++; if (host.MissingChunks > 0) part.Bare++;
        if (Time.frameCount % 30 == 0) { part.Managed = Math.Max(part.Managed, GC.GetTotalMemory(false)); part.Used = Math.Max(part.Used, used.Valid ? used.LastValue : 0); part.Held = Math.Max(part.Held, host.HeldChunks.Count); part.Bodies = Math.Max(part.Bodies, Beasts().Count()); if (Bullets > 0) { int flying = PNProjectileManager.Resolve(EveRegistrySession.Context, world.PhysicsOwner)?.ActiveCount ?? 0; part.Flying += flying; part.Looks++; part.MostFlying = Math.Max(part.MostFlying, flying); } }
    }
    // What waits on a guest before it is applied (the room closes when it passes PNNetworkProfile.PendingBytes): the most, and every tenth of a second over 2 MB in <role>-queue.log.
    private long queued; private float queueSaid; private static readonly System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    private void Waiting()
    {
        var manager = Manager; if (manager == null || host == null) return; long bytes = manager.PendingBuffBytes; queued = Math.Max(queued, bytes); if (bytes < 2 << 20 || Time.realtimeSinceStartup - queueSaid < .1f) return; queueSaid = Time.realtimeSinceStartup;
        int whole = 0, bodies = 0; long real = 0; var rates = new SortedSet<string>();
        foreach (System.Collections.DictionaryEntry pair in (System.Collections.IDictionary)manager.GetType().GetField("bindings", Hidden).GetValue(manager))
        {
            var buffs = pair.Value.GetType().GetField("Buffs", Hidden)?.GetValue(pair.Value) ?? pair.Value.GetType().GetProperty("Buffs", Hidden)?.GetValue(pair.Value); if (buffs == null) continue; bodies++;
            foreach (ProjectN.Coop.PNBuffBaselineAssembly record in (System.Collections.IEnumerable)(buffs.GetType().GetField("Records", Hidden)?.GetValue(buffs) ?? buffs.GetType().GetProperty("Records", Hidden).GetValue(buffs))) { real += record.Header.Total; if (record.Header.Kind == 0) { whole++; rates.Add(N(record.Header.Rate, "0.00")); } }
        }
        File.AppendAllText(Path.Combine(folder, role + "-queue.log"), N(Time.realtimeSinceStartup - (part?.Began ?? 0), "0.00") + " s of " + (part?.Name ?? "-") + ": " + Mb(bytes) + " charged, " + manager.PendingBuffEvents + " records over " + bodies + " bodies, " + whole + " whole states (rates " + string.Join(" ", rates) + "), " + N(real / 1024.0) + " KB really\n");
    }
    private static double At(List<double> sorted, double share) => sorted.Count == 0 ? 0 : sorted[(int)((sorted.Count - 1) * share)];
    private static string Spread(List<double> v, string form = "0.0") { if (v.Count == 0) return "none"; v.Sort(); return "median " + N(At(v, .5), form) + ", 99 % " + N(At(v, .99), form) + ", most " + N(v[v.Count - 1], form); }
    private void End()
    {
        var p = part; part = null; double seconds = Time.realtimeSinceStartup - p.Began; int count = p.Frame.Count, over33 = p.Frame.Count(x => x > 33.4), over50 = p.Frame.Count(x => x > 50), over100 = p.Frame.Count(x => x > 100);
        Say("== " + p.Name + ": " + N(seconds, "0") + " s, " + N(count / seconds) + " frames a second; frame ms " + Spread(p.Frame) + "; over 33 ms " + over33 + ", over 50 " + over50 + ", over 100 " + over100 + " of " + count);
        Say("   main thread ms " + Spread(p.Main) + "; card ms " + Spread(p.Card) + "; path search ms a frame average " + N(p.Navigation.DefaultIfEmpty().Average(), "0.000") + ", " + Spread(p.Navigation, "0.00") + "; floors ms " + Spread(p.Keeper));
        Say("   " + p.Chunks + " chunks built, at most " + p.Held + " held, " + p.Pictures + " ground pictures, " + p.Tiles + " thing tiles, " + p.Garbage + " collections; frames with a missing chunk " + p.Bare + ", with a blurry thing " + p.Blurry + ", with a blank one " + p.Blank + "; at most " + p.Bodies + " monsters; memory: scripts " + Mb(p.Managed) + ", the whole game " + Mb(p.Used));
        if (p.MostFlying > 0) Say("   projectiles flying: " + N(p.Flying / (double)Math.Max(1, p.Looks), "0") + " on average, " + p.MostFlying + " at most");
        if (role != "host") { Say("   waiting before it is applied: at most " + Mb(queued)); queued = 0; }
        if (p.Slow.Count > 0) Say("   slowest: " + string.Join("; ", p.Slow.OrderByDescending(x => x.Ms).Take(6).Select(x => x.What)));
        File.AppendAllText(Path.Combine(folder, role + "-parts.log"), string.Join("\n", log) + "\n\n");   // what is known so far, should the run be cut short
    }
    private static string Mb(long bytes) => N(bytes / 1048576.0) + " MB";
    private string Memory()
    {
        GC.Collect(); return "scripts " + Mb(GC.GetTotalMemory(true)) + ", Unity " + Mb(Profiler.GetTotalAllocatedMemoryLong()) + " of " + Mb(Profiler.GetTotalReservedMemoryLong()) + ", card " + Mb(Profiler.GetAllocatedMemoryForGraphicsDriver()) + ", the whole game " + (used.Valid ? Mb(used.LastValue) : "?");
    }
    private void OnDestroy() { navigation.Dispose(); used.Dispose(); collected.Dispose(); }
    private void Record() { navigation = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "Project N Navigation", 1); used = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory", 1); collected = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Reserved Memory", 1); }

    private void Look(EveWorldContext value)
    {
        world = value; controller = PNGridWorldController.Find(world); host = controller.Host; ground = PNGroundView.Live.FirstOrDefault(x => x.Host == host); lowest = 0; StartCoroutine(Sample());
        var budget = PNSettingsService.PictureBudget;
        Say(SystemInfo.deviceModel + ", " + SystemInfo.graphicsDeviceName + ", " + SystemInfo.systemMemorySize + " MB, card " + SystemInfo.graphicsMemorySize + " MB, " + Screen.width + " x " + Screen.height + ", at most " + Application.targetFrameRate + " frames a second, sync " + QualitySettings.vSyncCount + "; picture memory: " + budget.Name + ", " + budget.Megabytes + " MB of things, " + (budget.GroundBytes >> 20) + " MB of ground");
    }
    private IEnumerator Sample()
    {
        var step = new WaitForFixedUpdate();
        while (host != null)
        {
            yield return step; if (host == null) yield break;
            foreach (var loader in EveRegistrySession.Context.Entities.Snapshot(world)) { var body = loader == null ? null : loader.GetComponent<Rigidbody>(); if (body == null || body.isKinematic) continue; float y = body.position.y - host.transform.position.y; if (y < lowest) { lowest = y; lowestWho = loader.name + " at " + (body.position - host.transform.position).ToString("0.0"); } }
        }
    }
    private void Totals()
    {
        var keeper = PNGridFloorKeeper.Of(host); Verdict("nobody fell", lowest > -.25f, lowestWho + " " + N(lowest, "0.000") + (keeper != null ? ", net " + keeper.Caught : ""));
        Say("pictures of things " + Mb(PNPlaceableLooks.PageBytes) + " (" + PNPlaceableLooks.Describe() + "); ground pictures " + (ground != null ? ground.Resident + " of " + Mb(ground.BytesPerChunk) + " each" : "none") + "; chunks held " + host.HeldChunks.Count + " of " + host.Data.ChunkCount);
    }

    // ---------------------------------------------------------------------------------------------- playing
    private IEnumerable<EveEntityLoader> Beasts() => EveRegistrySession.Context.Entities.Snapshot(world).Where(x => x != null && x.IsReady && x.GetComponent<PNEnemyMove>() != null && x.GetComponent<PNStat>()?.IsDead == false);
    private Vector3 Of(EveEntityLoader body) => body.GetComponent<Rigidbody>().position - host.transform.position;
    // Runs away from where it is, one way after the other, each for 2 to 4 seconds; turns round near an edge.
    private IEnumerator Run(float seconds)
    {
        var random = new System.Random(5 + role.Length); float until = Time.realtimeSinceStartup + seconds; float side = host.Data.Width * host.Data.CellSize; var from = Of(mine); float walked = 0; var last = from; float sx = 1, sz = role == "host" ? 1 : -1;
        while (Time.realtimeSinceStartup < until && mine != null)
        {
            var at = Of(mine); if (at.x < 40) sx = 1; if (at.x > side - 40) sx = -1; if (at.z < 40) sz = 1; if (at.z > side - 40) sz = -1; var way = new Vector2(sx, sz); if (random.Next(2) == 0) way = random.Next(2) == 0 ? new Vector2(way.x, 0) : new Vector2(0, way.y); Walk(way);
            float turn = Math.Min(until, Time.realtimeSinceStartup + 2 + (float)random.NextDouble() * 2); while (Time.realtimeSinceStartup < turn) { yield return null; if (mine == null) break; walked += Vector3.Distance(Of(mine), last); last = Of(mine); }
        }
        Walk(Vector2.zero); if (mine != null) Say("   ran " + N(walked, "0") + " m, " + N((Of(mine) - from).magnitude, "0") + " m from where it began");
    }
    // Strikes the nearest monster and keeps moving; the host keeps every player alive and 24 monsters around them.
    private IEnumerator Fight(float seconds)
    {
        var random = new System.Random(9); float until = Time.realtimeSinceStartup + seconds, turn = 0; int strikes = 0; if (Environment.GetCommandLineArgs().Contains("--pn-map-profile") && !recorded) { recorded = true; Census("early"); StartCoroutine(Record5("fight.raw")); }
        while (Time.realtimeSinceStartup < until && mine != null && EveRegistrySession.IsReady)
        {
            if (Time.realtimeSinceStartup > turn) { turn = Time.realtimeSinceStartup + .8f + (float)random.NextDouble(); double a = random.NextDouble() * Math.PI * 2; var way = new Vector2((float)Math.Cos(a), (float)Math.Sin(a)); Walk(random.Next(4) == 0 ? Vector2.zero : way); }
            var here = mine.transform.position; var near = Beasts().OrderBy(x => (x.transform.position - here).sqrMagnitude).FirstOrDefault(); var eye = PNViewCamera.Current;
            if (near != null && eye != null) { var at = eye.WorldToScreenPoint(near.transform.position + Vector3.up * .3f); pointer = new Vector2(Mathf.Clamp(at.x, 4, Screen.width - 4), Mathf.Clamp(at.y, 4, Screen.height - 4)); Rat(); yield return Press(1); strikes++; }
            yield return Seconds(.25f);
        }
        Walk(Vector2.zero); Say("   struck " + strikes + " times" + (role == "host" ? "; " + spawned + " monsters came, " + died + " died" : ""));
    }
    // `--pn-map-profile`: five seconds of the first fight in Unity's profiler, for the Editor to read (fight.raw), and of the last one after a long fight (late.raw), with a count of what lives then.
    private bool recorded;
    private IEnumerator Record5(string file) { yield return Seconds(4); Profiler.enableAllocationCallstacks = Flag("--pn-map-stacks"); Profiler.logFile = Path.Combine(folder, role == "host" ? file : role + "-" + file); Profiler.enableBinaryLog = true; Profiler.enabled = true; yield return Seconds(5); Profiler.enabled = false; Profiler.enableBinaryLog = false; Profiler.logFile = ""; Say("   (recorded with the profiler meanwhile)"); }
    // Everything that lives, by type, the most common first: two of these tell what grows during a fight (census-early.txt, census-late.txt).
    private void Census(string when)
    {
        var counts = Resources.FindObjectsOfTypeAll<UnityEngine.Object>().GroupBy(x => x.GetType().Name).ToDictionary(x => x.Key, x => x.Count());
        foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>().GroupBy(x => "object '" + System.Text.RegularExpressions.Regex.Replace(x.name, "[0-9]+", "#") + "'" + (x.activeInHierarchy ? "" : " (off)"))) if (g.Count() > 3) counts[g.Key] = g.Count();
        File.WriteAllLines(Path.Combine(folder, (role == "host" ? "" : role + "-") + "census-" + when + ".txt"), counts.OrderByDescending(x => x.Value).Select(x => x.Value + "\t" + x.Key));
    }
    private IEnumerator Keep(List<EveEntityLoader> players)
    {
        var session = EveRegistrySession.Context; var lease = PNWorldNavigation.Find(world); var random = new System.Random(31); int kind = 0, waiting = 0; var alive = new HashSet<EveEntityLoader>();
        while (fighting && world.CanExecute)
        {
            players.RemoveAll(x => x == null || !x.IsReady); if (players.Count == 0) yield break;
            foreach (var body in players) { var stat = body.GetComponent<PNStat>(); if (stat != null && stat.IsReady && !stat.IsDead) stat.SetCurrent(PNContentIds.Health, stat.GetMax(PNContentIds.Health)); }
            var now = new HashSet<EveEntityLoader>(Beasts()); died += alive.Count(x => !now.Contains(x)); alive = now;
            if (now.Count + waiting < Monsters)
            {
                var about = players[kind % players.Count]; if (about == null) { yield return null; continue; }
                double a = random.NextDouble() * Math.PI * 2, r = 5 + random.NextDouble() * 7; var at = about.transform.position + new Vector3((float)(Math.Cos(a) * r), 0, (float)(Math.Sin(a) * r)); at.y = host.transform.position.y;
                if (lease.TryProject(at, 1.5f, out var stands))
                {
                    var request = new PNEntityRequest { Entity = "project_n:enemy", Template = "project_n:enemy", Character = "project_n:" + Kinds[kind % Kinds.Length], World = world, WorldIncarnation = world.Incarnation, ContentSlot = PNGridWorldController.SlotId, SceneKey = "mapmeasure:beast" + kind, EntityKey = "", Position = stands + Vector3.up * .02f };
                    kind++; waiting++; PNEntityHosts.For(session).TrySpawn(request, null, _ => { waiting--; spawned++; }, error => { waiting--; Debug.LogException(error); });
                }
            }
            yield return Seconds(.1f);
        }
    }
    // Keeps `--pn-map-bullets` real enemy projectiles in the air: two in ten follow a player, all start 4 to 9 m from one and fly at them, and a hit is a real hit.
    private static readonly EveId[] Shots = { Id("starforger_bolt"), Id("starweaver_bolt"), Id("starforger_bolt"), PNProjectileGameplayContent.Homing, Id("starweaver_bolt") };
    private IEnumerator Storm(List<EveEntityLoader> players)
    {
        var session = EveRegistrySession.Context; var manager = PNProjectileManager.Resolve(session, world.PhysicsOwner); var random = new System.Random(57); var magic = EveId.Parse("base:magic"); int shot = 0; PNCombatSource source = null; PNPreparedDamage damage = null; float next = 0;
        while (fighting && world.CanExecute)
        {
            if (Time.time >= next) { next = Time.time + 1; var shooter = Beasts().FirstOrDefault(); source = shooter == null ? null : PNCombatSource.Capture(shooter.GetComponent<PNStat>()); damage = source?.Snapshot.PrepareDamage(1d, false, null, magic); }
            if (source != null && players.Count > 0)
                for (int left = Math.Min(24, Bullets - manager.ActiveCount); left > 0; left--)
                {
                    var target = players[shot % players.Count]; if (target == null) break; double a = random.NextDouble() * Math.PI * 2, r = 4 + random.NextDouble() * 5, aside = (random.NextDouble() - .5) * .9; var at = target.transform.position + new Vector3((float)(Math.Cos(a) * r), .35f, (float)(Math.Sin(a) * r));
                    manager.Create(new PNProjectileLaunch(Shots[shot % Shots.Length], null, source, PNTargetLayers.Of(PNLayers.Player), damage), new PNProjectileSpawn(world.PhysicsOwner, at, new Vector3(-(float)Math.Cos(a + aside), 0, -(float)Math.Sin(a + aside)))); shot++;
                }
            yield return null;
        }
    }
    private IEnumerator Clear()
    {
        fighting = false; yield return Seconds(.3f);
        foreach (var beast in Beasts().ToArray()) { var stat = beast.GetComponent<PNStat>(); stat.SetCurrent(PNContentIds.Health, 1); stat.ReceiveDamage(PNCombatSource.Capture(mine.GetComponent<PNStat>()).Snapshot.CreateDamage(1e12, false, 0, PNContentIds.True)); }
        yield return Seconds(2);
    }
    // 300 questions as monsters ask them, one a frame: how long one takes on this machine (in play they run beside the main thread).
    private IEnumerator Paths()
    {
        var source = PNWorldNavigation.Find(world).Source; var tables = new PNGridPathTables(source); var search = new PNGridPathSearch(); var random = new System.Random(77); var clock = new System.Diagnostics.Stopwatch(); var here = mine.transform.position;
        foreach (var (name, reach) in new[] { ("within 12 m", 12f), ("30 to 60 m away", 60f), ("120 m away", 120f) })
        {
            var took = new List<double>(); var made = new List<double>(); int found = 0, near = 0;
            for (int i = 0; i < 100; i++)
            {
                double a = random.NextDouble() * Math.PI * 2, r = reach < 20 ? 3 + random.NextDouble() * 9 : reach * (.5 + random.NextDouble() * .5); float x = Mathf.Clamp(here.x + (float)(Math.Cos(a) * r), source.OriginX + 1, source.OriginX + source.Width * source.CellSize - 1), z = Mathf.Clamp(here.z + (float)(Math.Sin(a) * r), source.OriginZ + 1, source.OriginZ + source.Depth * source.CellSize - 1);
                int Cell(float at, float origin, int count) => Mathf.Clamp((int)((at - origin) / source.CellSize), 0, count - 1);
                clock.Restart(); var region = PNGridPathPlan.Window(source.Width, source.Depth, Cell(here.x, source.OriginX, source.Width), Cell(here.z, source.OriginZ, source.Depth), Cell(x, source.OriginX, source.Width), Cell(z, source.OriginZ, source.Depth), false, out bool stage, out _); var window = tables.Take(region); made.Add(clock.Elapsed.TotalMilliseconds);
                clock.Restart(); var result = search.Run(new PNGridPathQuery { Window = window, StartX = here.x, StartZ = here.z, GoalX = x, GoalZ = z, Mask = source.GroundMask, Nearest = true, Stage = stage }); took.Add(clock.Elapsed.TotalMilliseconds); if (result.Found) found++; else if (result.Short) near++; yield return null;
            }
            Say("one path search, goal " + name + ": ms " + Spread(took, "0.00") + " (" + found + " found, " + near + " to the nearest place); reading its cells " + Spread(made, "0.00"));
        }
        Say("path tables: " + tables.Kept + " made for those, 1 KB each at most; the world has " + ((source.Width + 31) / 32) * ((source.Depth + 31) / 32) + ", at most " + PNGridPathTables.MaximumKept + " are kept");
    }

    // ---------------------------------------------------------------------------------------------- roles
    private IEnumerator Host()
    {
        Record(); yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120); PNGameFlow.StartRoguelite(PNFlowMode.Host);
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.IsPlaying, 120); Mark("host-lobby");
        if (Pair) { yield return Wait("c1 in the lobby", () => Has("c1-lobby"), 240); if (!Has("c1-lobby")) { Verdict("c1 joined", false); yield break; } }
        yield return Seconds(1); Say("before the world: " + Memory()); double began = Time.realtimeSinceStartupAsDouble; double longest = 0; var grid = Manager.Worlds.Create(World); gridId = grid.InstanceId;
        while (grid.State != EveWorldState.Ready && grid.State != EveWorldState.Failed && Time.realtimeSinceStartupAsDouble - began < 400) { yield return null; longest = Math.Max(longest, Time.unscaledDeltaTime); }
        if (grid.State != EveWorldState.Ready) { Verdict("the world is made", false, (grid.Failure ?? grid.FirstFailure)?.ToString()); yield break; }
        double took = Time.realtimeSinceStartupAsDouble - began; Look(grid); var placed = controller.Placements; Verdict("the world is made", placed.Count > 0, host.Data.Width + " cells a side (" + host.Data.Width * host.Data.CellSize + " m), " + placed.Count + " things, in " + N(took, "0.00") + " s, longest frame " + N(longest * 1000, "0") + " ms"); Say("with the world: " + Memory()); Mark("grid", gridId.ToString());
        PNWorldTransferReceipt receipt = null; long c1 = -1;
        if (Pair)
        {
            var peer = NetworkServer.connections.Values.FirstOrDefault(c => c.authenticationData is PNPeer p && p.Owner > 0 && !(c is LocalConnectionToClient)); if (peer == null) { Verdict("c1 is connected", false); yield break; } c1 = ((PNPeer)peer.authenticationData).Owner;
            began = Time.realtimeSinceStartupAsDouble; Manager.SubscribeWorld(peer, grid); yield return Wait("c1's copy", () => Has("c1-ready"), 300); if (!Has("c1-ready")) { Verdict("c1 has the world", false); yield break; } Say("c1 had the world after " + N(Time.realtimeSinceStartupAsDouble - began, "0.0") + " s");
            yield return Bring(grid, c1, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r);
        }
        yield return Bring(grid, 0, "main", PNGridWorldProvider.PlayerSpawnEntry, r => receipt = r); mine = Body(grid, 0); Verdict("the player stands in it", mine != null, receipt?.State + " " + receipt?.Error); if (mine == null) yield break;
        var players = new List<EveEntityLoader> { mine }; if (Pair) players.Add(Body(grid, c1)); Verdict("everybody is there", players.All(x => x != null)); var containers = PNContainerService.Of(EveRegistrySession.Context);
        foreach (var (id, i) in (Pair ? new[] { PNPlayerProfileService.PlayerId, Read("c1-lobby") } : new[] { PNPlayerProfileService.PlayerId }).Select((x, i) => (x, i))) { var bag = PNContainerService.BagOf(id, grid); yield return Wait("the bag of player " + i, () => containers.World.TryGet(bag, out _), 60); var given = containers.World.Apply(new PNItemTransaction(new PNItemOp[] { new PNItemAdd(bag, PNItems.Create(EveRegistrySession.Context.Registry, Id("practice_blade"), 1), 0) })); Verdict("player " + i + " has a sword", given.Ok, "" + given.Refusal); }
        // a start in the middle of the map, where there is room every way
        float middle = host.Data.Width * host.Data.CellSize * .5f; var lease = PNWorldNavigation.Find(grid);
        for (int i = 0; i < players.Count; i++) if (lease.TryProject(host.transform.position + new Vector3(middle + i * 4, 0, middle), 12, out var spot)) players[i].GetComponent<PNMove>().RelocateToPoint(new Vector2(spot.x, spot.z));
        Hands(); yield return Seconds(6); Mark("stand");

        bool quick = Flag("--pn-map-quick"); Begin("standing"); yield return Seconds(quick ? 2 : 8); End(); Mark("run"); Begin("running"); yield return Run(quick ? 2 : 20); End();
        Say("before the fight: " + Memory()); fighting = true; StartCoroutine(Keep(players)); if (Bullets > 0) StartCoroutine(Storm(players)); yield return Wait("the monsters", () => Beasts().Count() >= Monsters - 2, 40); int came = Beasts().Count(); Verdict("24 monsters are there", came >= Monsters - 4, came.ToString()); Mark("fight");
        float fight = Number("--pn-map-fight=", 40); for (float left = fight; left > 0; left -= 120) { Begin("fighting " + came + " monsters" + (fight > 120 ? ", from " + N((fight - left) / 60, "0") + " min" : "")); yield return Fight(Math.Min(left, 120)); End(); }
        if (Environment.GetCommandLineArgs().Contains("--pn-map-profile") && fight > 100) { Census("late"); StartCoroutine(Record5("late.raw")); yield return Fight(10); }
        Say("after the fight: " + Memory());
        if (quick) { yield return Clear(); Mark("calm"); Totals(); Mark("end"); if (Pair) yield return Wait("c1 is done", () => Has("c1.txt"), 60); yield break; }

        // the whole world is written while the fight goes on, then read again and made a second time from what was written
        var saves = PNGridWorldSaveService.Find(grid); var store = new PNWorldFileStore(Path.Combine(folder, "store")); saves.Interval = float.MaxValue; saves.Configure(store, "measure"); began = Time.realtimeSinceStartupAsDouble; Begin("fighting while the world is saved"); bool asked = saves.SaveNow(); yield return Fight(4); yield return Wait("the save", () => !saves.Busy, 120); took = Time.realtimeSinceStartupAsDouble - began; End();
        Verdict("the world is saved", asked && saves.Saves == 1 && saves.LastError == null, N(saves.LastBytes / 1048576.0, "0.00") + " MB, " + N(took) + " s (4 at least), longest update " + N(saves.LongestUpdateMilliseconds) + " ms " + saves.LastError);
        yield return Clear(); Mark("calm"); yield return Paths(); Totals(); Mark("end"); if (Pair) yield return Wait("c1 is done", () => Has("c1.txt"), 60);
        saves.FlushOnDispose = false; began = Time.realtimeSinceStartupAsDouble; var read = PNGridWorldSaves.ReadAsync(store, "measure", EveRegistrySession.Context.Compatibility); while (!read.IsCompleted) yield return null; if (read.IsFaulted) throw read.Exception.GetBaseException(); double reading = Time.realtimeSinceStartupAsDouble - began;
        longest = 0; var again = PNGridWorldSaves.Restore((PNWorldRuntime)Manager.Worlds, EveRegistrySession.Context, read.Result); while (again.State != EveWorldState.Ready && again.State != EveWorldState.Failed && Time.realtimeSinceStartupAsDouble - began < 200) { yield return null; longest = Math.Max(longest, Time.unscaledDeltaTime); }
        Verdict("the saved world opens again", again.State == EveWorldState.Ready && PNGridWorldController.Find(again).Placements.Count == placed.Count, "read in " + N(reading, "0.00") + " s, open after " + N(Time.realtimeSinceStartupAsDouble - began, "0.00") + " s, longest frame " + N(longest * 1000, "0") + " ms" + (again.State == EveWorldState.Ready ? "" : " " + (again.Failure ?? again.FirstFailure)));
    }

    private IEnumerator Client()
    {
        Record(); yield return Join(); if (Copy() == null) yield break; Say("with the world's copy: " + Memory()); yield return Wait("own body", () => (mine = Body(Copy(), EveRegistrySession.Context.LocalOwnerId ?? -1)) != null, 120); Verdict("c1 stands in the world", mine != null); if (mine == null) yield break;
        Look(Copy()); Hands(); yield return Wait("the start", () => Has("stand"), 60); Begin("standing"); yield return Wait("the run", () => Has("run"), 30); End(); Begin("running"); yield return Run(Flag("--pn-map-quick") ? 2 : 20); End();
        yield return Wait("the fight", () => Has("fight"), 90); int came = Beasts().Count(); Verdict("c1 sees the monsters", came > 0, came.ToString()); float fight = Number("--pn-map-fight=", 40);
        for (float left = fight; left > 0; left -= 120) { Begin("fighting beside the host" + (fight > 120 ? ", from " + N((fight - left) / 60, "0") + " min" : "")); yield return Fight(Math.Min(left, 120)); End(); }
        Say("after the fight: " + Memory()); yield return Wait("the end", () => Has("end"), 120); Totals();
    }
}
#endif
