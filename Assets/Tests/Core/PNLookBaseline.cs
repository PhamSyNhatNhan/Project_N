#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// EN: The frames a change to the drawing of placeable PICTURES is compared with (Docs/PlaceablePagesPlan.md PP2), beside PNInkBaseline. Edit Mode, from RunCommand, nothing saved, the open scene is not
//     touched (a preview scene of its own):
//     `Pictures(dir)` every picture of every look as it is kept, baked with its ink, one PNG each;
//     `Frames(dir)`   the review things on a plain floor from four cameras: standing, lying, on a table, mirrored, turned four ways, hanging, cracked, the hand's preview, the outline of a tool;
//     `Draws(count)`  how many meshes the camera of the game meets in a world of `count` things, and how long one 1080p frame of them takes.
//     `Edges(dir)`    nothing vanishes at the edge of the screen: frames of a slowly moving camera, drawn with the meshes' own boxes and with boxes that hold everything, must be the same;
//     `Near(dir)`     frames drawn from only the tiles the look round of that camera asked for (PNLookSight) against frames with every tile: the same;
//     `Seams(dir)`    the 16 m building put together from its tiles against the same picture baked in one piece.
//     PNInkBaseline.Compare(a, b) compares two folders.
// VI: Ảnh mốc của hình vật đặt 2D: từng ảnh đã nướng, khung hình ở bốn khoảng cách, và số lưới máy quay phải vẽ.
public static class PNLookBaseline
{
    private const int Wide = 1920, High = 1080;
    private static void Idle() { if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required."); }

    private sealed class AnyRule : IPNPlacementRule { public void Validate(Newtonsoft.Json.Linq.JObject args, PNContentReferenceContext references) { } public string Check(in PNPlacementQuery query, Newtonsoft.Json.Linq.JObject args) => null; }

    // The looks of the base content and of the review, loaded at the High sharpness; put back at the end.
    public static T With<T>(string directory, Func<EveRegistryHub, T> work, int detail = 64)
    {
        Idle(); Directory.CreateDirectory(directory); string pack = Path.Combine(directory, "pack"); int before = PNPlaceableLooks.DetailOverride;
        try
        {
            PNPlaceablePlaceholderArt.WriteAll(pack, t => t.EncodeToPNG()); PNPlaceableLookReviewContent.WriteExtra(pack); var hub = PNInkBaseline.Hub(true); PNVisualPacks.Set("review", pack);
            PNPlaceableLooks.Invalidate(); PNPlaceableLooks.DetailOverride = detail;
            for (int i = 0; i < 5000 && !PNPlaceableLooks.Prepare(hub, 50); i++) { }
            if (!PNPlaceableLooks.Ready) throw new InvalidOperationException("the review pictures are not ready");
            return work(hub);
        }
        finally { PNPlaceableLooks.DetailOverride = before; PNPlaceableLooks.Invalidate(); PNVisualPacks.Clear(); PNInkBake.Release(); }
    }

    // ---- the pictures as they are kept ----
    public static string Pictures(string directory, int detail = 64) => With(directory, hub => SavePictures(hub, directory), detail);
    public static string SavePictures(EveRegistryHub hub, string directory)
    {
        var report = new StringBuilder(); int n = 0; Directory.CreateDirectory(Path.Combine(directory, "blurry"));
        foreach (var definition in PNPlaceableLooks.Definitions(hub))
        {
            var look = definition.Settings.Look; int i = 0;
            foreach (var picture in look.AllPictures())
            {
                string name = definition.Id.ToString().Replace(':', '.') + "_" + i++;
                if (!PNPlaceableLooks.TryGet(look, picture, out int index)) { report.AppendLine(name + " broken"); continue; }
                foreach (bool blurry in new[] { false, true })
                {
                    var image = PNPlaceableLooks.ReadBack(index, blurry); File.WriteAllBytes(Path.Combine(directory, (blurry ? "blurry/" : "") + name + ".png"), image.EncodeToPNG());
                    if (!blurry) report.AppendLine(name + " " + image.width + " x " + image.height + ", " + PNPlaceableLooks.Tiles.Tiling(index).Count + " tiles"); UnityEngine.Object.DestroyImmediate(image);
                }
                n++;
            }
        }
        File.WriteAllText(Path.Combine(directory, "report.txt"), report.ToString()); return n + " pictures, " + PNPlaceableLooks.BakedTiles + " tiles baked in " + PNPlaceableLooks.BakeMilliseconds.ToString("F0") + " ms (load " + PNPlaceableLooks.LoadMilliseconds.ToString("F0") + " ms), " + PNPlaceableLooks.Tiles.Pages + " pages";
    }

    // ---- the things in a world ----
    private sealed class Stage : IDisposable
    {
        public readonly Scene Scene = EditorSceneManager.NewPreviewScene(); public readonly Camera Camera; public readonly PNGridPlacements Things; public readonly PNPlaceableLookView View; public readonly GameObject Root; public readonly PNGridWorldData Data; private readonly EveRegistryHub hub;
        public Stage(EveRegistryHub hub, int cells)
        {
            this.hub = hub; var data = Data = new PNGridWorldData(new PNGridWorldDescriptor(cells, cells, .5f, "project_n:look_baseline", 7), new[] { "project_n:grass" });
            Things = new PNGridPlacements(data, new PNGridEditor(data), i => true) { Content = new PNPlacementContent(id => new AnyRule(), id => Array.Empty<EveId>()) };
            Root = new GameObject("look baseline things"); SceneManager.MoveGameObjectToScene(Root, Scene); View = PNPlaceableLookView.Create(Root.transform, data, Things);
            var go = new GameObject("look baseline camera"); SceneManager.MoveGameObjectToScene(go, Scene); Camera = go.AddComponent<Camera>(); Camera.enabled = false; Camera.scene = Scene;
            Camera.clearFlags = CameraClearFlags.SolidColor; Camera.backgroundColor = new Color(.62f, .68f, .5f); Camera.fieldOfView = 38; Camera.nearClipPlane = .1f; Camera.farClipPlane = 200; Camera.aspect = (float)Wide / High; go.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
        }
        public PNPlaceableDefinition Def(string name) => hub.Instances().GetEffectiveKind<PNPlaceableDefinition>(EveId.Parse("review:look_" + name));
        public PNPlacedObject Put(string name, int x, int z, int direction = 0, int style = 0) => Things.TryPlace(Def(name), x, z, direction, null, style, out var placed, out var why) ? placed : throw new InvalidOperationException(name + ": " + why);
        public PNPlacedObject Small(string name, float x, float z, int style = 0) => Things.TryPlaceSmall(Def(name), PNPlacementFine.Ticks(x), PNPlacementFine.Ticks(z), 0, null, style, out var placed, out var why) ? placed : throw new InvalidOperationException(name + ": " + why);
        public void Aim(Vector3 at, float pitch, float distance) { Camera.transform.rotation = Quaternion.Euler(pitch, 0, 0); Camera.transform.position = at - Camera.transform.forward * distance; }
        public void Render(RenderTexture target) { View.DrawFor(Camera); Camera.targetTexture = target; Camera.Render(); Camera.targetTexture = null; }
        public Texture2D Shot()
        {
            var target = new RenderTexture(Wide, High, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); var previous = RenderTexture.active;
            try
            {
                Render(target); RenderTexture.active = target; var image = new Texture2D(Wide, High, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, Wide, High), 0, 0); image.Apply(); return image;
            }
            finally { RenderTexture.active = previous; target.Release(); UnityEngine.Object.DestroyImmediate(target); }
        }
        public void Dispose() { View.Dispose(); EditorSceneManager.ClosePreviewScene(Scene); }
    }

    public static string Frames(string directory, int detail = 64) => With(directory, hub =>
    {
        using (var stage = new Stage(hub, 64))
        {
            stage.Put("rug", 24, 27); stage.Put("table", 29, 28); stage.Put("table", 33, 28, 0, 1); stage.Small("cup", 14.7f, 14.2f); stage.Small("candle", 15.2f, 14.2f);
            stage.Put("tree", 26, 33); stage.Put("rock", 37, 30); stage.Put("rock", 39, 30, 1); stage.Put("rock_plain", 41, 30); stage.Put("rock_half", 38, 33); stage.Put("crate", 29, 32); stage.Put("crate_hatch", 31, 32); var cracked = stage.Put("crate", 33, 32);
            stage.Put("wall", 35, 33); stage.Put("frame", 35, 33, 2); for (int i = 0; i < 4; i++) stage.Put("chair", 29 + i * 2, 25, i); stage.Put("stone", 39, 26); stage.Small("pebble", 11.5f, 13f); stage.Small("pebble", 12.3f, 12.7f);
            typeof(PNPlacedObject).GetField("told", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(cracked, (byte?)60);   // half worked: deep cracks, and no shake (it needs frames)
            foreach (var (name, pitch, distance) in new[] { ("near", 38f, 6.5f), ("play", 50f, 10f), ("high", 65f, 14f), ("far", 50f, 25f) })
            {
                stage.Aim(new Vector3(16f, .3f, 14.8f), pitch, distance); Save(stage.Shot(), directory, "scene_" + name);
            }
            stage.Aim(new Vector3(16f, .3f, 14.8f), 50, 8);
            stage.View.ShowGhost(PNPlacedObject.Preview(stage.Def("tree"), 35, 27, 0, 0), new Color(1, 1, 1, .6f)); Save(stage.Shot(), directory, "scene_preview"); stage.View.ShowGhost(null, default);
            foreach (var thing in stage.Things.All.Where(x => x.Definition.Settings.Look != null && (x.Definition.Id.ToString().EndsWith("_table") || x.Definition.Id.ToString().EndsWith("_tree") || x.Definition.Id.ToString().EndsWith("_rug") || x.Definition.Id.ToString().EndsWith("_cup"))).ToList())
            {
                if (thing.Definition.Id.ToString().EndsWith("_table") && thing.Style == 1) continue;
                stage.View.Outline(thing.Id, new Color(1, .8f, .2f)); Save(stage.Shot(), directory, "outline" + thing.Definition.Id.ToString().Substring("review:look".Length));
            }
            return "frames in " + directory;
        }
    }, detail);
    private static void Save(Texture2D image, string directory, string name) { File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(image); }

    // ---- the boxes of the meshes ----
    public static string Edges(string directory, int rounds = 160) => With(directory, hub =>
    {
        using (var stage = new Stage(hub, 192))
        {
            var random = new System.Random(11); var names = new[] { "tree", "rock", "crate", "chair", "table", "stone", "rock_half", "rug", "building" };
            for (int i = 0; i < 140; i++)
            {
                int x = random.Next(4, 180), z = random.Next(4, 180); if (!stage.Things.TryPlace(stage.Def(names[random.Next(names.Length)]), x, z, random.Next(4), null, 0, out var placed, out _)) continue;
                if (placed.Definition.Id.ToString().EndsWith("_table")) stage.Things.TryPlaceSmall(stage.Def("candle"), PNPlacementFine.CellCentre(x, stage.Data.GroundFactor), PNPlacementFine.CellCentre(z, stage.Data.GroundFactor), 0, null, 0, out _, out _);
            }
            int differ = 0, culled = 0, met = 0, worst = 0;
            for (int round = 0; round < rounds; round++)
            {
                float pitch = 20 + (float)random.NextDouble() * 65, distance = 4 + (float)random.NextDouble() * 10; stage.Aim(new Vector3(8 + (float)random.NextDouble() * 80, 0, 8 + (float)random.NextDouble() * 80), pitch, distance);
                var own = stage.Shot(); var planes = GeometryUtility.CalculateFrustumPlanes(stage.Camera); var boxes = new Dictionary<Mesh, Bounds>();
                foreach (var f in stage.Root.GetComponentsInChildren<MeshFilter>()) { if (f.sharedMesh == null || boxes.ContainsKey(f.sharedMesh)) continue; if (GeometryUtility.TestPlanesAABB(planes, f.GetComponent<MeshRenderer>().bounds)) met++; else culled++; boxes[f.sharedMesh] = f.sharedMesh.bounds; f.sharedMesh.bounds = new Bounds(f.sharedMesh.bounds.center, Vector3.one * 2000); }   // the same middle: shadows that overlap are drawn in the order of their distance
                var all = stage.Shot(); foreach (var pair in boxes) pair.Key.bounds = pair.Value;
                var a = own.GetPixels32(); var b = all.GetPixels32(); int pixels = 0; for (int i = 0; i < a.Length; i++) if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b) pixels++;
                if (pixels > 0) { differ++; if (pixels > worst) { worst = pixels; Save(own, directory, "edge_own"); Save(all, directory, "edge_all"); own = all = null; File.WriteAllText(Path.Combine(directory, "edge.txt"), "pitch " + pitch + ", distance " + distance + ", " + pixels + " pixels"); } }
                if (own != null) { UnityEngine.Object.DestroyImmediate(own); UnityEngine.Object.DestroyImmediate(all); }
            }
            return (differ == 0 ? "PASS " : "FAIL ") + rounds + " frames, " + differ + " differ (worst " + worst + " pixels); " + met + " meshes met, " + culled + " left out";
        }
    });

    // ---- what a camera needs (PP3) ----
    public static string Near(string directory, int rounds = 60) => With(directory, hub =>
    {
        using (var stage = new Stage(hub, 192))
        {
            var random = new System.Random(23); var names = new[] { "tree", "rock", "crate", "chair", "table", "stone", "rock_half", "rug", "building" };
            for (int i = 0; i < 160; i++)
            {
                int x = random.Next(4, 180), z = random.Next(4, 180); if (!stage.Things.TryPlace(stage.Def(names[random.Next(names.Length)]), x, z, random.Next(4), null, 0, out var placed, out _)) continue;
                if (placed.Definition.Id.ToString().EndsWith("_table")) stage.Things.TryPlaceSmall(stage.Def("candle"), PNPlacementFine.CellCentre(x, stage.Data.GroundFactor), PNPlacementFine.CellCentre(z, stage.Data.GroundFactor), 0, null, 0, out _, out _);
            }
            var poses = new List<(Vector3 At, float Pitch, float Distance)>(); for (int i = 0; i < rounds; i++) poses.Add((new Vector3(8 + (float)random.NextDouble() * 80, 0, 8 + (float)random.NextDouble() * 80), 20 + (float)random.NextDouble() * 65, 4 + (float)random.NextDouble() * 10));
            // without shadows the frames must be the same; with them the edge of the shadow of something beside the screen is a little softer (it is drawn from the blurry copy)
            var report = new StringBuilder(); bool good = true;
            try
            {
                foreach (bool shadows in new[] { false, true })
                {
                    PNDrawnShadows.Enabled = shadows; PNPlaceableLooks.EyeView = null; PNPlaceableLooks.EyeCamera = null; PNPlaceableLooks.Keep(); for (int i = 0; i < 3000 && PNPlaceableLooks.Tiles.Waiting > 0; i++) { PNPlaceableLooks.Keep(); System.Threading.Thread.Sleep(1); }
                    var whole = new List<Color32[]>(); foreach (var pose in poses) { stage.Aim(pose.At, pose.Pitch, pose.Distance); var shot = stage.Shot(); whole.Add(shot.GetPixels32()); UnityEngine.Object.DestroyImmediate(shot); }
                    int differ = 0, worst = 0, unsettled = 0, soft = 0, part = 0; long most = 0; var steps = new int[256]; double slowest = 0, looks = 0; PNPlaceableLooks.EyeView = stage.View; PNPlaceableLooks.EyeCamera = stage.Camera;
                    for (int round = 0; round < rounds; round++)
                    {
                        // every other frame is reached by a small step, so its look goes over only a part of the things (PNPlaceableLooks.ShowAgain)
                        var pose = poses[round]; if (round % 2 == 1) { double turn = round; stage.Aim(pose.At + new Vector3((float)Math.Cos(turn), 0, (float)Math.Sin(turn)) * 1.85f, pose.Pitch, pose.Distance); stage.View.DrawFor(stage.Camera); }
                        stage.Aim(pose.At, pose.Pitch, pose.Distance); stage.View.DrawFor(stage.Camera); if (PNPlaceableLooks.Partial) part++; looks += PNPlaceableLooks.LookMilliseconds; slowest = Math.Max(slowest, PNPlaceableLooks.LookMilliseconds);
                        PNPlaceableLooks.Tiles.Clear();   // only what this look asked for may be there
                        for (int i = 0; i < 3000 && !PNPlaceableLooks.Settled(null); i++) { PNPlaceableLooks.Keep(); System.Threading.Thread.Sleep(1); }
                        if (!PNPlaceableLooks.Settled(null)) unsettled++; PNPlaceableLooks.CountView(out _, out int blurry, out int blank); soft += blurry + blank; most = Math.Max(most, PNPlaceableLooks.Tiles.Kept);
                        var own = stage.Shot(); var a = own.GetPixels32(); var b = whole[round]; int pixels = 0, far = 0;
                        for (int i = 0; i < a.Length; i++) { int d = Math.Max(Math.Max(Math.Abs(a[i].r - b[i].r), Math.Abs(a[i].g - b[i].g)), Math.Abs(a[i].b - b[i].b)); if (d > 1) pixels++; if (d > 40) far++; steps[Math.Min(d, 255)]++; }
                        if (pixels > (shadows ? a.Length / 300 : 100) || far > 0) differ++;   // a row of pixels where the card changes over to the next smaller level may fall either way
                        if (pixels > worst) { worst = pixels; string name = shadows ? "near_shadows" : "near"; Save(own, directory, name + "_own"); own = null; var all = new Texture2D(Wide, High, TextureFormat.RGB24, false); all.SetPixels32(b); all.Apply(); Save(all, directory, name + "_all"); File.WriteAllText(Path.Combine(directory, name + ".txt"), "pitch " + pose.Pitch + ", distance " + pose.Distance + ", at " + pose.At); }
                        if (own != null) UnityEngine.Object.DestroyImmediate(own);
                    }
                    good &= differ == 0 && unsettled == 0 && soft == 0 && part == rounds / 2;
                    report.Append((shadows ? "; with shadows " : "without shadows ") + differ + " of " + rounds + " frames differ (worst " + worst + " pixels; off by more than 1, 8, 40: " + steps.Skip(2).Sum() + ", " + steps.Skip(9).Sum() + ", " + steps.Skip(41).Sum() + "), " + unsettled + " never settled, " + soft + " tiles not sharp, " + part + " after a look at only what is close, at most " + most + " of " + PNPlaceableLooks.Tiles.Numbers + " tiles kept, a look round " + (looks / rounds).ToString("F2") + " ms, at most " + slowest.ToString("F2"));
                }
            }
            finally { PNPlaceableLooks.EyeView = null; PNPlaceableLooks.EyeCamera = null; PNDrawnShadows.Enabled = true; }
            return (good ? "PASS " : "FAIL ") + report;
        }
    });

    public static string Seams(string directory) => With(directory, hub =>
    {
        var look = PNPlaceableLooks.Definitions(hub).First(x => x.Id.ToString() == "review:look_building").Settings.Look; var picture = look.AllPictures().First(); if (!PNPlaceableLooks.TryGet(look, picture, out int index)) throw new InvalidOperationException("the building is not loaded");
        var tiling = PNPlaceableLooks.Tiles.Tiling(index); var tiled = PNPlaceableLooks.ReadBack(index); PNInks.TryFind(hub, look.Ink, out var ink); var preset = PNInkBake.PresetOf(hub, ink); if (!look.Hatch) preset.Hatch = 0;
        var source = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { filterMode = FilterMode.Point }; source.LoadImage(PNVisualPacks.Read(picture.Pack, picture.Path));
        var whole = PNInkBake.Window(source, 0, 0, tiling.Width, tiling.Height, tiling.Border, 1 << Mathf.Max(0, tiling.Doublings), preset, PNInkBake.ReferenceScale * (float)tiling.Density / PNPlaceableLooks.PuppetPixelsPerMetre * (float)ink.Value("scale"));
        var previous = RenderTexture.active; RenderTexture.active = whole; var one = new Texture2D(tiling.Width, tiling.Height, TextureFormat.RGBA32, false); one.ReadPixels(new Rect(0, 0, one.width, one.height), 0, 0); one.Apply(); RenderTexture.active = previous; RenderTexture.ReleaseTemporary(whole);
        var a = one.GetPixels32(); var b = tiled.GetPixels32(); int differ = 0, step = 0, more = 0; for (int i = 0; i < a.Length; i++) { if (a[i].a == 0 && b[i].a == 0) continue; int d = Math.Max(Math.Max(Math.Abs(a[i].r - b[i].r), Math.Abs(a[i].g - b[i].g)), Math.Max(Math.Abs(a[i].b - b[i].b), Math.Abs(a[i].a - b[i].a))); if (d > 0) { differ++; step = Math.Max(step, d); if (d > 1) more++; } }
        Save(one, directory, "building_whole"); Save(tiled, directory, "building_tiles"); UnityEngine.Object.DestroyImmediate(source);
        return (more <= a.Length / 100000 ? "PASS " : "FAIL ") + tiling.Width + " x " + tiling.Height + " in " + tiling.Count + " tiles against one piece: " + differ + " pixels differ, " + more + " by more than one step (at most " + step + ")";
    });

    // ---- how much is drawn ----
    public static string Draws(string directory, int count = 4000) => With(directory, hub =>
    {
        using (var stage = new Stage(hub, 512))
        {
            var random = new System.Random(5); var names = new[] { "tree", "rock", "crate", "chair", "table", "stone", "rock_half" }; int placed = 0;
            for (int i = 0; placed < count && i < count * 4; i++) if (stage.Things.TryPlace(stage.Def(names[random.Next(names.Length)]), random.Next(4, 500), random.Next(4, 500), random.Next(4), null, 0, out _, out _)) placed++;
            var report = new StringBuilder(placed + " things in 256 x 256 m\n"); var target = new RenderTexture(Wide, High, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); target.Create(); var one = new Texture2D(1, 1, TextureFormat.RGB24, false);
            try
            {
                foreach (var (pitch, distance) in new[] { (50f, 14f), (38f, 10f), (50f, 25f) })
                {
                    int meshes = 0, draws = 0; double cpu = 0, whole = 0; const int Rounds = 60;
                    for (int round = -5; round < Rounds; round++)
                    {
                        stage.Aim(new Vector3(70 + Mathf.Max(0, round) * 1.9f, 0, 128), pitch, distance); if (round == -5) stage.Render(target);
                        var planes = GeometryUtility.CalculateFrustumPlanes(stage.Camera);
                        if (round >= 0) foreach (var r in stage.Root.GetComponentsInChildren<MeshRenderer>()) if (GeometryUtility.TestPlanesAABB(planes, r.bounds)) { meshes++; draws += r.sharedMaterials.Length; }
                        var clock = System.Diagnostics.Stopwatch.StartNew(); stage.Render(target); double sent = clock.Elapsed.TotalMilliseconds;
                        var previous = RenderTexture.active; RenderTexture.active = target; one.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); RenderTexture.active = previous; if (round >= 0) { cpu += sent; whole += clock.Elapsed.TotalMilliseconds; }
                    }
                    report.AppendLine("pitch " + pitch + ", " + distance + " m: " + (meshes / (float)Rounds).ToString("F1") + " meshes met, " + (draws / (float)Rounds).ToString("F1") + " draws; render call " + (cpu / Rounds).ToString("F2") + " ms, until the card is done " + (whole / Rounds).ToString("F2") + " ms");
                }
            }
            finally { target.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(one); }
            File.WriteAllText(Path.Combine(directory, "draws.txt"), report.ToString()); return report.ToString();
        }
    });
}
#endif
