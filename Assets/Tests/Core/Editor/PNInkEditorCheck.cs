using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: The ink editor (Docs/InkPlan.md IK3a), Edit Mode, nothing of the project is written: what the panel shows is the game's picture (a tile against the middle of a whole game screen, the puppet page against
//     the session's own, a tried ink against the same ink registered by a mod), only what wears the ink changes, a save reads back (on a copy of the base pack and on a mod), and nothing is left behind.
//     `PNInkEditorCheck.Run(directory)` from RunCommand; queue it with EditorApplication.delayCall, it takes a while.
// VI: Kiểm bảng chỉnh mực: hình trong bảng là hình của game, chỉ thứ mặc bộ mực đó đổi, lưu rồi nạp lại đúng số, không để lại gì.
public static class PNInkEditorCheck
{
    private static int checks; private static StringBuilder report;
    private static void Check(bool ok, string what) { checks++; if (!ok) throw new Exception("Ink editor: " + what + "\n" + report); }
    private static RenderTexture Target(int w, int h) { var t = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave }; t.Create(); return t; }
    private static Color32[] Read(RenderTexture t, string save = null)
    {
        var active = RenderTexture.active; RenderTexture.active = t; var image = new Texture2D(t.width, t.height, TextureFormat.RGB24, false); image.ReadPixels(new Rect(0, 0, t.width, t.height), 0, 0); image.Apply(); RenderTexture.active = active;
        if (save != null) File.WriteAllBytes(save, image.EncodeToPNG()); var pixels = image.GetPixels32(); UnityEngine.Object.DestroyImmediate(image); return pixels;
    }
    private static (int Differ, int Step) Compare(Color32[] a, Color32[] b)
    {
        int differ = 0, step = 0; for (int i = 0; i < a.Length; i++) { int d = Math.Max(Math.Abs(a[i].r - b[i].r), Math.Max(Math.Abs(a[i].g - b[i].g), Math.Abs(a[i].b - b[i].b))); if (d > 0) differ++; if (d > step) step = d; } return (differ, step);
    }
    private static Color32[] Middle(Color32[] screen, int width, int height, int w, int h) { var cut = new Color32[w * h]; int x0 = (width - w) / 2, y0 = (height - h) / 2; for (int y = 0; y < h; y++) Array.Copy(screen, (y0 + y) * width + x0, cut, y * w, w); return cut; }
    private static void Save(Color32[] pixels, int w, int h, string path) { var image = new Texture2D(w, h, TextureFormat.RGB24, false); image.SetPixels32(pixels); image.Apply(); File.WriteAllBytes(path, image.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(image); }
    private static void CopyFolder(string from, string to) { foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) { if (f.EndsWith(".meta")) continue; var target = to + f.Substring(from.Length); Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(f, target, true); } }
    private static string Hash(string path) { using (var sha = System.Security.Cryptography.SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path))); }

    public static string Run(string directory)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) throw new InvalidOperationException("Idle Edit Mode required.");
        if (Resources.FindObjectsOfTypeAll<PNInkEditorWindow>().Length > 0) throw new InvalidOperationException("Close the Ink Editor window first: it shares the pictures this check loads and drops.");
        var said = new List<string>(); void Hear(string text, string trace, LogType type) { if (type != LogType.Log) said.Add(text); }
        Application.logMessageReceived += Hear; try { return Checked(directory, said); } finally { Application.logMessageReceived -= Hear; }
    }
    private static string Checked(string directory, List<string> said)
    {
        checks = 0; report = new StringBuilder(); Directory.CreateDirectory(directory); var active = SceneManager.GetActiveScene(); bool dirty = active.isDirty; int roots = active.rootCount, pagesBefore = PNVisualPage.All.Count;
        string scratch = Path.Combine(directory, "scratch"), copy = Path.Combine(scratch, "BaseContent"), mods = Path.Combine(scratch, "Mods"); if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        CopyFolder(PNInkEditorContent.BaseFolder, copy); Directory.CreateDirectory(Path.Combine(mods, "ink_mod"));
        File.WriteAllText(Path.Combine(mods, "ink_mod", "manifest.json"), "{\"schemaVersion\":1,\"namespace\":\"ink_mod\",\"version\":\"1.0.0\",\"dependencies\":{\"project_n\":\"" + Version(copy) + "\"}}");
        File.WriteAllText(Path.Combine(mods, "ink_mod", "ink.json"), "{\n  \"schemaVersion\": 1,\n  \"stage\": \"release\",\n  \"overrides\": [ { \"registry\": \"inks\", \"id\": \"base:ink.puppet\", \"implementationId\": \"ink_mod:ink.mine\", \"version\": \"1.0.0\" } ],\n  \"extensions\": { \"project_n\": { \"inks\": [ { \"id\": \"ink_mod:ink.mine\", \"outline\": 1.2, \"hatch\": 0.2, \"color\": \"#203a70\" } ] } }\n}\n");
        string real = PNInkFile.Find(PNInkEditorContent.BaseFolder).First().Path, realHash = Hash(real);
        PNInkStage stage = null, second = null; RenderTexture small = null, again = null, screen = null; PNInkEditorWindow window = null;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); var content = PNInkEditorContent.Load(null, copy, mods); report.AppendLine("content " + clock.ElapsedMilliseconds + " ms, inks " + content.Inks.Count); var hub = content.Hub;
            Check(content.Inks.Select(x => x.Id).Distinct().Count() == content.Inks.Count && PNInkIds.Base.All(id => content.Inks.Any(x => x.Id == id.ToString())), "the base pack's inks are found in its files");
            PNInkDefinition Ink(string id) => hub.Inks().Get(EveId.Parse(id)); var puppetInk = Ink("project_n:ink.puppet");
            PNInkDefinition With(PNInkDefinition from, string number, double value) { var json = new Newtonsoft.Json.Linq.JObject { ["color"] = PNInkFile.Colour(from) }; for (int i = 0; i < PNInkDefinition.Numbers.Length; i++) json[PNInkDefinition.Numbers[i]] = from.Values[i]; json[number] = value; return new PNInkDefinition(from.Id, json); }
            const int w = 360, h = 300; small = Target(w, h); again = Target(w, h);
            foreach (PNInkScreen kind in Enum.GetValues(typeof(PNInkScreen)))
            {
                stage?.Dispose(); stage = new PNInkStage(content, kind);
                stage.ShowGround(PNInkStage.Grounds(hub).First(x => x.Id.Path == "stone")); stage.ShowPuppet(PNInkStage.Puppets(hub).First(x => x.Id.Path == "gura")); stage.ShowPicture(PNInkStage.Pictures(hub).First(x => x.Id.Path == "crate_picture")); stage.ShowModel(PNInkStage.Models(hub).First(x => x.Id.Path == "crate_model"));
                Check(stage.Problem == "", "the samples can be placed: " + stage.Problem); int tall = PNInkStage.ScreenHeight(kind), wide = tall * 16 / 9; if (screen != null) { screen.Release(); UnityEngine.Object.DestroyImmediate(screen); } screen = Target(wide, tall);
                var saved = new PNInkSide(hub, null);
                foreach (PNInkTile tile in Enum.GetValues(typeof(PNInkTile)))
                {
                    stage.Render(tile, saved, 0, small); double first = stage.LastMilliseconds; var a = Read(small, Path.Combine(directory, kind + "_" + tile + ".png")); stage.Render(tile, saved, 0, again); Check(Compare(a, Read(again)).Differ == 0, kind + " " + tile + " is the same twice");
                    stage.Render(tile, saved, 0, screen); var whole = Middle(Read(screen), wide, tall, w, h); Save(whole, w, h, Path.Combine(directory, kind + "_" + tile + "_screen.png")); 
                    // without the outermost 8 pixels: the ink of the models reads its neighbours, and a tile has none past its edge
                    var gap = Compare(Middle(a, w, h, w - 16, h - 16), Middle(whole, w, h, w - 16, h - 16)); report.AppendLine(kind + " " + tile + ": first " + first.ToString("F0") + " ms; tile against the middle of the screen: " + gap.Differ + " pixels differ, largest step " + gap.Step);
                    Check(a.Select(c => (c.r << 16) | (c.g << 8) | c.b).Distinct().Take(50).Count() == 50, kind + " " + tile + " shows something"); Check(gap.Differ <= w * h / 50 && gap.Step <= 4, kind + " " + tile + " is a cut of the game's screen");
                }
                if (kind == PNInkScreen.Pc4K) continue;
                // an ink changes what wears it, at once and only that
                var thick = With(puppetInk, "outline", 1.4); var edited = new PNInkSide(hub, thick);
                foreach (PNInkTile tile in Enum.GetValues(typeof(PNInkTile)))
                {
                    bool wears = stage.Worn(tile).Any(edited.Wears); stage.Render(tile, saved, 0, small); var a = Read(small); stage.Render(tile, edited, 1, again); double cost = stage.LastMilliseconds; int differ = Compare(a, Read(again, Path.Combine(directory, kind + "_" + tile + "_thick.png"))).Differ;
                    report.AppendLine(kind + " " + tile + " with a thicker puppet ink: " + differ + " pixels, " + cost.ToString("F0") + " ms"); Check(wears == (tile == PNInkTile.Puppet) && (differ > 0) == wears, kind + " " + tile + ": only the puppet wears ink.puppet");
                    var everywhere = new PNInkSide(hub, thick, stage.Subjects(tile)); stage.Render(tile, everywhere, 1, again); Check(Compare(a, Read(again)).Differ > 0, kind + " " + tile + ": tried on it, it changes too"); stage.Render(tile, saved, 0, again); Check(Compare(a, Read(again)).Differ == 0, kind + " " + tile + ": the saved side comes back exactly");
                }
                stage.Live = true; stage.Render(PNInkTile.Puppet, saved, 0, small); stage.Render(PNInkTile.Puppet, edited, 1, again); Check(Compare(Read(small), Read(again, Path.Combine(directory, kind + "_live_thick.png"))).Differ > 0, "live ink follows too"); stage.Live = false;
            }

            // a camera left current by the Editor (the Scene view's) must not distort the ground masks
            stage.Dispose(); stage = new PNInkStage(content, PNInkScreen.Pc1080); stage.ShowGround(PNInkStage.Grounds(hub).First(x => x.Id.Path == "stone")); stage.Render(PNInkTile.Ground, new PNInkSide(hub, null), 0, small); var calm = Read(small);
            var leftover = new GameObject("leftover camera") { hideFlags = HideFlags.HideAndDontSave }.AddComponent<Camera>(); leftover.enabled = false; leftover.rect = new Rect(0, 0, 1, .7f); var currentCamera = Camera.current;
            try { Camera.SetupCurrent(leftover); stage.ShowGround(PNInkStage.Grounds(hub).First(x => x.Id.Path == "sand")); stage.ShowGround(PNInkStage.Grounds(hub).First(x => x.Id.Path == "stone")); Camera.SetupCurrent(leftover); stage.Render(PNInkTile.Ground, new PNInkSide(hub, null), 0, again); }
            finally { Camera.SetupCurrent(currentCamera); UnityEngine.Object.DestroyImmediate(leftover.gameObject); }
            Check(Compare(calm, Read(again)).Differ == 0, "the ground does not depend on the current camera");

            // the saved puppet is drawn from the page a session would make
            stage.Dispose(); stage = new PNInkStage(content, PNInkScreen.Pc1080); stage.ShowGround(PNInkStage.Grounds(hub).First(x => x.Id.Path == "stone"));
            foreach (var body in PNInkStage.Puppets(hub))
            {
                stage.ShowPuppet(body); stage.Render(PNInkTile.Puppet, new PNInkSide(hub, null), 0, small); int size = PNVisualPage.SizeOverride; PNVisualPage.SizeOverride = 2; var own = PNVisualRuntime.PageFor(hub, body, false); PNVisualPage.SizeOverride = size;
                var mine = PNVisualPage.All.First(p => ReferenceEquals(p.Appearance, body) && !ReferenceEquals(p, own)); Check(Compare(Read(own.Texture), Read(mine.Texture)).Step <= 1, body.Id + ": the same page as the session's");
            }

            // tried on = registered: the mod's own ink, tried on the base puppet, gives the picture a session with the mod draws
            var modded = PNInkEditorContent.Load("ink_mod", copy, mods); Check(modded.Inks.Count == 1 && modded.Inks[0].Id == "ink_mod:ink.mine", "a mod offers its own inks"); var mineInk = modded.Hub.Inks().Get(EveId.Parse("ink_mod:ink.mine"));
            var asBase = new PNInkDefinition(puppetInk.Id, (Newtonsoft.Json.Linq.JObject)modded.Inks[0].Json.DeepClone());
            stage.ShowPuppet(PNInkStage.Puppets(hub).First(x => x.Id.Path == "gura")); stage.Render(PNInkTile.Puppet, new PNInkSide(hub, asBase), 1, small); var tried = Read(small); stage.Dispose(); stage = null;
            second = new PNInkStage(modded, PNInkScreen.Pc1080); second.ShowGround(PNInkStage.Grounds(modded.Hub).First(x => x.Id.Path == "stone")); second.ShowPuppet(PNInkStage.Puppets(modded.Hub).First(x => x.Id.Path == "gura")); second.Render(PNInkTile.Puppet, new PNInkSide(modded.Hub, null), 0, small);
            Check(Compare(tried, Read(small)).Differ == 0, "an ink being tried looks as it does once a pack registers it"); Check(new PNInkSide(modded.Hub, mineInk).Wears(PNInkIds.Puppet) && !new PNInkSide(modded.Hub, modded.Hub.Inks().Get(PNInkIds.Puppet)).Wears(PNInkIds.Puppet), "puppets wear the pack's replacement, not the ink it replaced"); second.Dispose(); second = null;

            // saving: only the changed values, read back exactly
            foreach (var found in content.Inks.Concat(modded.Inks))
            {
                var definition = new PNInkDefinition(EveId.Parse(found.Id), found.Json); var numbers = definition.Values.ToArray(); string before = File.ReadAllText(found.Path);
                Check(!PNInkFile.Save(found.Path, found.Id, numbers, PNInkFile.Colour(definition)) && File.ReadAllText(found.Path) == before, found.Id + ": saving nothing writes nothing");
                int drawn = Array.IndexOf(PNInkDefinition.Numbers, "drawn"), hatch = Array.IndexOf(PNInkDefinition.Numbers, "hatch"); numbers[drawn] = .6543; numbers[hatch] = .15; Check(PNInkFile.Save(found.Path, found.Id, numbers, "#0a0b0c", before), found.Id + ": saved");
                var read = PNInkFile.Find(Path.GetDirectoryName(found.Path)).First(x => x.Id == found.Id); var back = new PNInkDefinition(EveId.Parse(found.Id), read.Json); Check(back.Values.SequenceEqual(numbers) && PNInkFile.Colour(back) == "#0a0b0c", found.Id + ": reads back");
                try { PNInkFile.Save(found.Path, found.Id, definition.Values, PNInkFile.Colour(definition), before); Check(false, "a file changed on disk is not overwritten"); } catch (IOException) { checks++; }
                Check(PNInkFile.Save(found.Path, found.Id, definition.Values, PNInkFile.Colour(definition)), found.Id + ": put back"); if (found.Json.ContainsKey("drawn") && found.Json.ContainsKey("color")) Check(File.ReadAllText(found.Path).Length == before.Length && new PNInkDefinition(EveId.Parse(found.Id), PNInkFile.Find(Path.GetDirectoryName(found.Path)).First(x => x.Id == found.Id).Json).Values.SequenceEqual(definition.Values), found.Id + ": as it was");
            }
            Check(PNInkEditorContent.Load(null, copy, mods).Hub.Inks().Snapshot().Count == hub.Inks().Snapshot().Count, "the copied pack still loads");

            // the window itself, on the real pack, without saving
            window = ScriptableObject.CreateInstance<PNInkEditorWindow>(); Check(window.LoadContent(""), "the window loads the base content: " + window.Problem); report.AppendLine("window loads in " + window.LoadMilliseconds.ToString("F0") + " ms");
            window.ZoomTo(1); window.Resize(w, h); Check(window.Saved.Id.ToString() == "project_n:ink.puppet" && window.Kind == PNInkTile.Puppet && !window.TryingOn, "it opens on the puppets' ink"); while (window.Step()) { }
            Check(!window.hasUnsavedChanges && window.Problem == "", "an untouched ink has nothing to save " + window.Problem); var was = Read(window.PictureOf(true)); Check(Compare(was, Read(window.PictureOf(false))).Differ == 0, "untouched, both sides are the same picture");
            clock.Restart(); window.Set("outline", 1.3); int steps = 0; while (window.Step()) steps++; report.AppendLine("one slider step, " + window.Shown.Count + " puppets: " + steps + " picture, " + clock.Elapsed.TotalMilliseconds.ToString("F0") + " ms");
            Check(steps == 1 && window.hasUnsavedChanges && Compare(was, Read(window.PictureOf(true))).Differ > 0 && Compare(was, Read(window.PictureOf(false))).Differ == 0, "a slider redraws the edited side only");
            // an edit stays while another ink is open; each ink opens on what wears it; the saved side never changes
            foreach (var found in window.Inks.ToList())
            {
                Check(window.SelectInk(found.Id) && !window.TryingOn && window.hasUnsavedChanges, found.Id + " opens on what wears it"); while (window.Step()) { }
                foreach (PNInkTile tile in Enum.GetValues(typeof(PNInkTile)))
                {
                    window.Revert(); window.ShowKind(tile); while (window.Step()) { } var asIs = Read(window.PictureOf(false)); window.Set("loose", 1); window.Set("outline", 1.5); while (window.Step()) { }
                    Check(window.Problem == "" && Compare(asIs, Read(window.PictureOf(false))).Differ == 0 && Compare(asIs, Read(window.PictureOf(true))).Differ > 0, found.Id + " on " + tile + (window.TryingOn ? " (tried on)" : "") + " " + window.Problem);
                }
            }
            foreach (var found in window.Inks.ToList()) { window.SelectInk(found.Id); Check(window.Edited.Value("loose") == 1, found.Id + " kept its edit"); window.Revert(); }
            window.SelectInk("project_n:ink.puppet"); window.ShowKind(PNInkTile.Puppet); while (window.Step()) { } Check(!window.hasUnsavedChanges && Compare(was, Read(window.PictureOf(true))).Differ == 0, "revert");
            window.ZoomTo(2); window.GamePixels(true); while (window.Step()) { } Check(window.PictureOf(true).width == w / 2, "the game's pixels are enlarged"); window.GamePixels(false); window.ZoomTo(6); window.PanTo(new Vector2(.3f, .2f)); while (window.Step()) { }
            Check(window.PictureOf(true).width == w && Compare(was, Read(window.PictureOf(true), Path.Combine(directory, "close_up.png"))).Differ > 0, "a close-up is drawn again"); window.PanTo(Vector2.zero); window.ZoomTo(1); while (window.Step()) { } Check(Compare(was, Read(window.PictureOf(true))).Differ == 0, "and back to the game's size");
            foreach (PNInkTile tile in Enum.GetValues(typeof(PNInkTile)))
            {
                window.ShowKind(tile); var many = (tile == PNInkTile.Puppet ? PNInkStage.Puppets(hub).Select(x => x.Id.ToString()) : tile == PNInkTile.Ground ? PNInkStage.Grounds(hub).Select(x => x.Id.ToString()) : (tile == PNInkTile.Picture ? PNInkStage.Pictures(hub) : PNInkStage.Models(hub)).Select(x => x.Id.ToString())).Take(PNInkStage.MostShown(tile)).ToList();
                window.Show(many); window.Resize(1600, 800); while (window.Step()) { } Check(window.Problem == "" && window.Stage.Problem == "" && window.Shown.SequenceEqual(many), "a row of " + tile + ": " + window.Problem + window.Stage.Problem); Read(window.PictureOf(false), Path.Combine(directory, "row_" + tile + ".png"));
            }
            // nothing of one kind stays in the pictures of another (the ink of the models is drawn on the screen)
            window.SelectInk("project_n:ink.puppet"); window.Resize(900, 700); var alone = new Dictionary<PNInkTile, Color32[]>();
            foreach (var tile in new[] { PNInkTile.Model, PNInkTile.Puppet, PNInkTile.Ground, PNInkTile.Picture }) { window.LoadContent(""); window.ZoomTo(1); window.ShowKind(tile); while (window.Step()) { } alone[tile] = Read(window.PictureOf(false)); }
            foreach (var before in alone.Keys.ToList()) foreach (var tile in alone.Keys.ToList()) { window.ShowKind(before); while (window.Step()) { } window.ShowKind(tile); while (window.Step()) { } Check(Compare(alone[tile], Read(window.PictureOf(false))).Differ == 0, tile + " after " + before + " is as without it"); }
            window.SelectInk("project_n:ink.puppet"); window.ShowKind(PNInkTile.Puppet); window.Show(new[] { "project_n:gura" }); window.Resize(w, h);
            foreach (var state in PNInkStage.States(hub, PNInkStage.Puppets(hub).First(x => x.Id.Path == "gura"))) { window.Pose(state, .3f); while (window.Step()) { } }
            // Save of the window itself, on the copies: the base pack (an ink among others) and the mod
            PNInkEditorContent.BaseFolderOverride = copy; PNInkEditorContent.ModsFolderOverride = mods;
            foreach (var (mod, ink) in new[] { ("", "project_n:ink.ground_light"), ("ink_mod", "ink_mod:ink.mine") })
            {
                Check(window.LoadContent(mod) && window.SelectInk(ink), "the window opens " + ink + ": " + window.Problem); var file = window.Inks.First(x => x.Id == ink).Path; var before = File.ReadAllText(file); double wobble = window.Saved.Value("wobble");
                window.Set("wobble", 1.11); window.SetColour(new Color32(1, 2, 3, 255)); Check(File.ReadAllText(file) == before, ink + ": nothing is written before Save"); Check(window.Save() && !window.hasUnsavedChanges && window.Problem == "", ink + ": saved by the window " + window.Problem);
                Check(window.Saved.Value("wobble") == 1.11 && PNInkFile.Colour(window.Saved) == "#010203" && window.Saved.Id.ToString() == ink && File.ReadAllText(file) != before, ink + ": the window shows what it saved"); while (window.Step()) { }
                window.Set("wobble", wobble); Check(window.Save() && window.Saved.Value("wobble") == wobble, ink + ": and back");
            }
            PNInkEditorContent.BaseFolderOverride = PNInkEditorContent.ModsFolderOverride = null;
            // closed from inside an editor update, its own update still comes once: it must not load everything again
            var late = (Action)Delegate.CreateDelegate(typeof(Action), window, "Pump"); UnityEngine.Object.DestroyImmediate(window); late(); Check(window.Stage == null, "a closed window loads nothing"); window = null;
        }
        finally
        {
            PNInkEditorContent.BaseFolderOverride = PNInkEditorContent.ModsFolderOverride = null; PNInks.TryOn = null; stage?.Dispose(); second?.Dispose(); if (window != null) UnityEngine.Object.DestroyImmediate(window); foreach (var t in new[] { small, again, screen }) if (t != null) { t.Release(); UnityEngine.Object.DestroyImmediate(t); }
            PNVisualRuntime.Release(); if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
        var left = Resources.FindObjectsOfTypeAll<GameObject>().Where(g => g.name.StartsWith("PN ink editor") || g.name == "PN Grid World" || g.name == "PN Placeable Looks").Select(g => g.name).ToList();
        Check(left.Count == 0 && PNVisualPage.All.Count <= pagesBefore && PNInks.TryOn == null, "nothing is left: " + string.Join(", ", left) + ", pages " + PNVisualPage.All.Count); Check(active.isDirty == dirty && active.rootCount == roots, "the open scene is untouched"); Check(Hash(real) == realHash, "the project's inks were not written");
        Check(said.Count == 0, said.Count + " errors or warnings were logged, the first: " + said.FirstOrDefault());
        return "PASS " + checks + " ink editor checks\n" + report;
    }
    private static string Version(string pack) => (string)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(pack, "manifest.json")))["version"];
}
