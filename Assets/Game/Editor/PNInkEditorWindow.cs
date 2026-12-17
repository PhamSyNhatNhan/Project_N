#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEngine;

// EN: Tools/Project N/Ink Editor (Docs/InkPlan.md 3.6, IK3a, IK3b): the numbers, the colour and the pattern of the registered inks, and the numbers of the pack's own patterns. Left: the inks of a pack. Middle: what wears the chosen one, as it is saved against as it is being
//     edited (one picture with a line to drag, or two side by side). Right: the numbers. The pictures come from PNInkStage (the game's own code and camera); the saved side is always the game as it is.
//     Nothing reaches the content until Save, which rewrites only the changed values in each ink's own file (PNInkFile); importing a
//     pattern picture is the one thing that writes at once (the picture and its entry; no ink names it until Save). Edit Mode only; Play Mode lets everything go and the window comes back after it.
//     This file holds the state and the pictures, PNInkEditorWindowUi.cs the controls.
// VI: Bảng chỉnh mực: trái là các bộ mực của gói, giữa là thứ mặc bộ mực đó (bản đang lưu so với bản đang chỉnh), phải là các số. Bản đang lưu luôn là hình thật trong game. Chỉ ghi ra nội dung khi bấm Save.
public sealed partial class PNInkEditorWindow : EditorWindow
{
    // What is being edited of one ink (or of one pattern, which has no `pattern`); `was` = the saved numbers when it was read, to know an edit from a file that changed meanwhile.
    [Serializable] private sealed class Draft
    {
        public string id; public double[] numbers, was; public Color32 colour, wasColour; public string pattern = "", wasPattern = "";
        public bool Changed => !numbers.SequenceEqual(was) || !colour.Equals(wasColour) || pattern != wasPattern;
        public void Revert() { numbers = (double[])was.Clone(); colour = wasColour; pattern = wasPattern; }
        // an edit that was open before the content was read again stays
        public void Keep(Draft from) { if (from?.numbers == null || from.was == null || from.numbers.Length != was.Length || from.was.Length != was.Length || !from.Changed) return; numbers = from.numbers; colour = from.colour; pattern = from.pattern; }
    }
    private static readonly int[] Zooms = { 1, 2, 3, 4, 6, 8 };

    [SerializeField] private string mod = "", inkId = "";
    [SerializeField] private List<Draft> drafts = new List<Draft>(), patterns = new List<Draft>();
    [SerializeField] private PNInkScreen screen; [SerializeField] private PNInkTile kind = PNInkTile.Puppet;
    [SerializeField] private bool live, partShadow = true, sideBySide, gamePixels; [SerializeField] private int zoom = 2; [SerializeField] private Vector2 pan; [SerializeField] private float split = .5f;
    [SerializeField] private List<string> puppets = new List<string>(), grounds = new List<string>(), things = new List<string>(), models = new List<string>(); [SerializeField] private string state = "idle"; [SerializeField] private float time = .4f;

    private PNInkEditorContent content; private PNInkStage stage; private Draft draft; private PNInkDefinition saved; private PNInkSide savedSide, draftSide;
    private readonly RenderTexture[] pictures = new RenderTexture[2]; private readonly bool[] dirty = new bool[2]; private Vector2Int size; private string problem = "";
    private string error = "", note = ""; private bool failed, open; private double loadMilliseconds;

    // ---- for scripted checks ----
    public PNInkStage Stage => stage;
    public PNInkDefinition Saved => saved;
    public PNInkDefinition Edited => draftSide?.Edited;
    public PNInkTile Kind => kind;
    public IReadOnlyList<PNInkFile.Entry> Inks => content?.Inks;
    public IReadOnlyList<string> Shown => List(kind);
    public string Pattern => draft?.pattern;
    public PNInkPatternDefinition EditedPattern => draftSide?.Pattern;
    public RenderTexture PictureOf(bool edited) => pictures[edited ? 1 : 0];
    public string Problem => error.Length > 0 ? error : problem;
    public double LoadMilliseconds => loadMilliseconds;
    public bool TryingOn => !WornBy(kind);         // the game does not put this ink on what is shown; the edited side does

    [MenuItem("Tools/Project N/Ink Editor")]
    public static PNInkEditorWindow Open() { var window = GetWindow<PNInkEditorWindow>("Ink Editor"); window.minSize = new Vector2(820, 480); return window; }

    private void OnEnable()
    {
        open = true; saveChangesMessage = "Inks were changed and not saved.";
        EditorApplication.update += Pump; EditorApplication.playModeStateChanged += OnPlayMode; Undo.undoRedoPerformed += OnUndo;
    }
    private void OnDisable() { open = false; EditorApplication.update -= Pump; EditorApplication.playModeStateChanged -= OnPlayMode; Undo.undoRedoPerformed -= OnUndo; Drop(); }
    private void OnPlayMode(PlayModeStateChange change) { if (change == PlayModeStateChange.ExitingEditMode) Drop(); RebuildUi(); }
    private void OnUndo()
    {
        if (content == null) return; draft = drafts.FirstOrDefault(x => x.id == inkId) ?? drafts[0];
        if (draft.id != inkId || saved.Id.ToString() != inkId) SelectInk(draft.id); else { MakeSides(); RebuildUi(); }
    }
    private void Drop()
    {
        stage?.Dispose(); stage = null; content = null; draft = null; saved = null; savedSide = draftSide = null;
        for (int i = 0; i < 2; i++) { if (pictures[i] != null) { pictures[i].Release(); DestroyImmediate(pictures[i]); } pictures[i] = null; }
    }

    // ---- content ----
    public bool LoadContent(string modFolder)
    {
        modFolder = modFolder ?? ""; Drop(); var clock = System.Diagnostics.Stopwatch.StartNew(); if (modFolder != mod) { drafts.Clear(); patterns.Clear(); inkId = ""; mod = modFolder; }
        try
        {
            failed = false; error = ""; content = PNInkEditorContent.Load(mod);
            if (content.Inks.Count == 0) { failed = true; error = "This pack declares no ink."; content = null; drafts.Clear(); hasUnsavedChanges = false; return false; }
            drafts = content.Inks.Select(x =>
            {
                var ink = content.Hub.Inks().Get(EveId.Parse(x.Id)); var now = new Draft { id = x.Id, was = ink.Values.Select(PNInkFile.Round).ToArray(), wasColour = new Color32(ink.InkRed, ink.InkGreen, ink.InkBlue, ink.InkAlpha), wasPattern = ink.Pattern.ToString() }; now.Revert();
                now.Keep(drafts.FirstOrDefault(d => d.id == x.Id)); if (!content.Hub.InkPatterns().TryGet(EveId.Parse(now.pattern), out _)) now.pattern = now.wasPattern; return now;
            }).ToList();
            patterns = content.Patterns.Select(x =>
            {
                var p = content.Hub.InkPatterns().Get(EveId.Parse(x.Id)); var now = new Draft { id = x.Id, was = p.Values.Select(PNInkFile.Round).ToArray(), wasColour = new Color32(p.Red, p.Green, p.Blue, 255) }; now.Revert(); now.Keep(patterns.FirstOrDefault(d => d.id == x.Id)); return now;
            }).ToList();
            stage = new PNInkStage(content, screen) { Live = live, PartShadow = partShadow }; stage.Pose(state, time);
            string last = inkId; inkId = ""; if (!SelectInk(last)) SelectInk(drafts[0].id); loadMilliseconds = clock.Elapsed.TotalMilliseconds; return true;
        }
        catch (Exception why) { failed = true; error = "The content cannot be loaded: " + why.Message; Debug.LogException(why); stage?.Dispose(); stage = null; content = null; return false; }
        finally { RebuildUi(); }
    }
    private PNInkDefinition Definition(Draft from)
    {
        var json = new Newtonsoft.Json.Linq.JObject { ["id"] = from.id, ["pattern"] = from.pattern, ["color"] = PNGroundColor.Format(from.colour.r, from.colour.g, from.colour.b, from.colour.a) }; for (int i = 0; i < from.numbers.Length; i++) json[PNInkDefinition.Numbers[i]] = from.numbers[i];
        return new PNInkDefinition(EveId.Parse(from.id), json);
    }
    // The pattern the ink being edited names, when it is one of this pack's: its numbers can be edited too.
    private Draft PatternDraft => draft == null ? null : patterns.FirstOrDefault(x => x.id == draft.pattern);
    private PNInkPatternDefinition Registered(string pattern) => content.Hub.InkPatterns().Get(EveId.Parse(pattern));
    private PNInkPatternDefinition PatternDefinition(Draft from)
    {
        if (from == null || !from.Changed) return null; var was = Registered(from.id);
        var json = new Newtonsoft.Json.Linq.JObject { ["id"] = from.id, ["kind"] = was.IsLines ? "lines" : "image", ["color"] = PNGroundColor.Format(from.colour.r, from.colour.g, from.colour.b, 255) };
        if (!was.IsLines) { json["image"] = was.Image.ToString(); if (was.LightImage.HasValue) json["lightImage"] = was.LightImage.Value.ToString(); }
        for (int i = 0; i < from.numbers.Length; i++) PNInkPatternDefinition.Put(json, was.Numbers[i], from.numbers[i]); return new PNInkPatternDefinition(was.Id, json);
    }
    private void MakeSides()
    {
        savedSide = new PNInkSide(content.Hub, null); draftSide = new PNInkSide(content.Hub, Definition(draft), TryingOn ? stage.Subjects(kind).ToArray() : null, PatternDefinition(PatternDraft));
        hasUnsavedChanges = drafts.Concat(patterns).Any(x => x.Changed); dirty[1] = true;
    }
    private void Redraw() { dirty[0] = dirty[1] = true; }

    // ---- what is shown ----
    private bool IsIt(EveId worn) { var inks = content.Hub.Inks(); return worn.IsValid && inks.TryGet(worn, out _) && inks.GetEffective(worn).Id.ToString() == inkId; }
    // Everything a tile can show, as (id, wears the chosen ink). The sample things stand for what the base content does not have yet.
    private IEnumerable<(string Id, bool Wears)> Choices(PNInkTile tile)
    {
        var hub = content.Hub;
        switch (tile)
        {
            case PNInkTile.Puppet: return PNInkStage.Puppets(hub).Select(x => (x.Id.ToString(), IsIt(x.Ink)));
            case PNInkTile.Ground: return PNInkStage.Grounds(hub).Select(x => (x.Id.ToString(), IsIt(x.Look.Ink)));
            default: return (tile == PNInkTile.Picture ? PNInkStage.Pictures(hub) : PNInkStage.Models(hub)).Select(x => (x.Id.ToString(), IsIt(x.Settings.Look.Ink)));
        }
    }
    private List<string> List(PNInkTile tile) => tile == PNInkTile.Puppet ? puppets : tile == PNInkTile.Ground ? grounds : tile == PNInkTile.Picture ? things : models;
    private static string[] Preferred(PNInkTile tile)
        => tile == PNInkTile.Puppet ? new[] { "project_n:gura", "project_n:starreaper" } : tile == PNInkTile.Ground ? new[] { "project_n:grass", "project_n:stone", "project_n:sand", "project_n:path", "project_n:soil" } : tile == PNInkTile.Picture ? new[] { "project_n:placeable_test_berry_bush", "project_n:placeable_test_chair", "ink_sample:crate_picture" } : new[] { "ink_sample:crate_model" };
    private bool WornBy(PNInkTile tile) { if (content == null) return false; var list = List(tile); return Choices(tile).Any(x => x.Wears && list.Contains(x.Id)); }

    public bool SelectInk(string id)
    {
        var next = content == null ? null : drafts.FirstOrDefault(x => x.id == id); if (next == null) return false;
        draft = next; inkId = id; saved = content.Hub.Inks().Get(EveId.Parse(id));
        // stay on what is shown when something of that kind wears the ink, else go to the first kind that does
        var kinds = new[] { kind, PNInkTile.Puppet, PNInkTile.Picture, PNInkTile.Model, PNInkTile.Ground }; int at = Array.FindIndex(kinds, k => Choices(k).Any(x => x.Wears)); ShowKind(at >= 0 ? kinds[at] : Temporary.Any() ? PNInkTile.Puppet : kind); return true;
    }
    // The ink changes that put the chosen ink on a puppet for a while (`visualInkSwaps`): then the saved side is the puppet in its own ink, the edited side the puppet changed.
    public IEnumerable<string> Temporary => content == null ? Enumerable.Empty<string>() : content.Hub.VisualInkSwaps().Snapshot().Values.Where(x => x.Ink.ToString() == inkId).Select(x => x.Id.ToString());
    public void ShowKind(PNInkTile tile)
    {
        if (tile != kind) pan = Vector2.zero; kind = tile; var list = List(tile); var all = Choices(tile).ToList(); list.RemoveAll(id => all.All(x => x.Id != id)); bool some = all.Any(x => x.Wears);
        if (list.Count == 0 || some && !all.Any(x => x.Wears && list.Contains(x.Id)))
        {
            var fit = all.Where(x => !some || x.Wears).Select(x => x.Id).ToList(); list.Clear(); list.AddRange(Preferred(tile).Where(fit.Contains).Take(tile == PNInkTile.Picture ? 3 : 2)); if (list.Count == 0) list.AddRange(fit.Take(1));
        }
        Arrange(); RebuildUi();
    }
    // The row of things of the shown kind, in this order.
    public void Show(IEnumerable<string> ids) { var next = ids.Distinct().Take(PNInkStage.MostShown(kind)).ToList(); if (next.Count == 0) return; var list = List(kind); list.Clear(); list.AddRange(next); Arrange(); RebuildUi(); }
    private void Arrange()
    {
        var hub = content.Hub; var list = List(kind); problem = "";
        try
        {
            List<T> Of<T>(IEnumerable<T> all) where T : class, EveIIdentified { var by = all.ToDictionary(x => x.Id.ToString(), StringComparer.Ordinal); return list.Where(by.ContainsKey).Select(x => by[x]).ToList(); }
            if (!stage.HasWorld && kind != PNInkTile.Ground) stage.ShowGrounds(PNInkStage.Grounds(hub).Where(x => x.Id.Path == "stone").Concat(PNInkStage.Grounds(hub)).Take(1));
            if (kind == PNInkTile.Puppet) stage.ShowPuppets(Of(PNInkStage.Puppets(hub))); else if (kind == PNInkTile.Ground) stage.ShowGrounds(Of(PNInkStage.Grounds(hub))); else stage.ShowThings(kind, Of(kind == PNInkTile.Picture ? PNInkStage.Pictures(hub) : PNInkStage.Models(hub)));
        }
        catch (Exception why) { problem = why.Message; }
        MakeSides(); Redraw();
    }

    // ---- what the controls (and the checks) call ----
    public void Set(string number, double value)
    {
        int i = Array.IndexOf(PNInkDefinition.Numbers, number); if (i < 0) throw new ArgumentException("Unknown ink number " + number); bool scale = number == "scale" || number == "paperScale";
        value = PNInkFile.Round(Math.Min(PNInkDefinition.Most(number), Math.Max(scale ? .0001 : 0, value))); if (double.IsNaN(value) || draft.numbers[i] == value) return; Undo.RecordObject(this, "Change ink"); draft.numbers[i] = value; Changed();
    }
    public void SetPattern(string id)
    {
        if (!content.Hub.InkPatterns().TryGet(EveId.Parse(id), out _)) throw new ArgumentException("Unknown ink pattern " + id); if (draft.pattern == id) return; Undo.RecordObject(this, "Change ink pattern"); draft.pattern = id; Changed(); RebuildUi();
    }
    // A number of the pattern the ink names; only a pattern of this pack can be edited.
    public void SetOfPattern(string number, double value)
    {
        var p = PatternDraft; if (p == null) throw new InvalidOperationException("This pattern is not one of the pack's."); var names = Registered(p.id).Numbers.ToArray(); int i = Array.IndexOf(names, number); if (i < 0) throw new ArgumentException("This pattern has no " + number);
        var (_, min, max) = PNInkPatternDefinition.Range(number, Registered(p.id).IsLines); if (double.IsNaN(value)) return; value = PNInkFile.Round(Math.Min(max, Math.Max(min, value))); if (number == "light") value = Math.Round(value);
        int cross = Array.IndexOf(names, "cross"); bool single = cross >= 0 && p.numbers[cross] <= 0;
        if (number == "crossAngle" && single) { SyncUi(); return; }       // no second layer, so it has no angle
        if (p.numbers[i] == value) return; Undo.RecordObject(this, "Change ink pattern"); p.numbers[i] = value; if (i == cross && value <= 0) p.numbers[Array.IndexOf(names, "crossAngle")] = PNInkPatternDefinition.Range("crossAngle", true).Default; Changed();
    }
    public void SetPatternColour(Color32 value) { var p = PatternDraft; value.a = 255; if (p == null || p.colour.Equals(value)) return; Undo.RecordObject(this, "Change ink pattern colour"); p.colour = value; Changed(); }
    // What is wrong with a picture as a pattern: `refused` = it cannot be one; a text without it = it can, but its border will show.
    public static string Judge(byte[] png, out bool refused)
    {
        try { var ink = PNInkPatternImages.Read(png, out int side); refused = ink.All(x => x < 8); if (refused) return "The picture has no ink: black is ink, white or clear is paper."; double seam = PNInkPatternDefinition.Seam(ink, side); return seam > PNInkPatternDefinition.VisibleSeam ? "The picture does not join itself: its borders will show as lines (the step over the border is " + seam.ToString("F1") + " times the strongest inside)." : ""; }
        catch (Exception why) { refused = true; return "This picture cannot be a pattern: " + why.Message + "."; }
    }
    // Copies a picture into the pack (patterns/), adds its entry to the file of the chosen ink and puts it on that ink, not saved yet. False, with the reason in Problem, when it cannot be one.
    public bool ImportPattern(string path, bool withSeam = false)
    {
        if (content == null || draft == null) return false; note = "";
        try
        {
            var png = File.ReadAllBytes(path); var wrong = Judge(png, out bool refused); if (refused || wrong.Length > 0 && !withSeam) { error = "Not imported. " + wrong; SyncUi(); return false; }
            string name = new string(Path.GetFileNameWithoutExtension(path).ToLowerInvariant().Select(c => c < 128 && char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_'); if (name.Length == 0) name = "picture"; if (name.Length > 40) name = name.Substring(0, 40);
            string pack = EveId.Parse(draft.id).Namespace, folder = Path.Combine(content.PackFolder, "patterns"), free = name; for (int i = 2; File.Exists(Path.Combine(folder, free + ".png")) || content.Hub.InkPatterns().TryGet(EveId.Parse(pack + ":pattern." + free), out _); i++) free = name + "_" + i;
            string id = pack + ":pattern." + free, picture = Path.Combine(folder, free + ".png"), file = content.Inks.First(x => x.Id == draft.id).Path;
            Directory.CreateDirectory(folder); File.WriteAllBytes(picture, png);
            try { PNInkFile.Change(file, text => PNInkFile.AddPattern(text, id, new Newtonsoft.Json.Linq.JObject { ["kind"] = "image", ["image"] = "patterns/" + free + ".png", ["size"] = .12 })); } catch { File.Delete(picture); throw; }
            if (!LoadContent(mod)) return false; SetPattern(id); note = "Imported as " + id + "." + (wrong.Length > 0 ? "\n" + wrong : "") + "\nSave puts it on this ink."; SyncUi(); return true;
        }
        catch (Exception why) { error = "Not imported: " + why.Message; Debug.LogException(why); SyncUi(); return false; }
    }
    public void SetColour(Color32 value) { if (draft.colour.Equals(value)) return; Undo.RecordObject(this, "Change ink colour"); draft.colour = value; Changed(); }
    public void Revert() { Undo.RecordObject(this, "Revert ink"); PatternDraft?.Revert(); draft.Revert(); PatternDraft?.Revert(); Changed(); RebuildUi(); }
    private void Changed() { note = error = ""; MakeSides(); SyncUi(); }
    public void ZoomTo(int value) { value = Math.Max(1, Math.Min(8, value)); if (value == zoom) return; zoom = value; Redraw(); SyncUi(); }
    public void PanTo(Vector2 metres) { pan = new Vector2(Mathf.Clamp(metres.x, -6, 6), Mathf.Clamp(metres.y, -6, 6)); Redraw(); RepaintCanvas(); }
    public void Look(PNInkScreen toScreen, bool liveInk)
    {
        bool rebuild = toScreen != screen; screen = toScreen; live = liveInk; if (stage == null) return;
        if (rebuild) { stage.Dispose(); stage = new PNInkStage(content, screen) { Live = live, PartShadow = partShadow }; stage.Pose(state, time); Arrange(); } else { stage.Live = live; Redraw(); }
        SyncUi();
    }
    public void PartShadow(bool value) { partShadow = value; if (stage != null) stage.PartShadow = value; Redraw(); SyncUi(); }
    public void GamePixels(bool value) { gamePixels = value; Redraw(); SyncUi(); }
    public void SideBySide(bool value) { sideBySide = value; Redraw(); SyncUi(); }
    public void Pose(string toState, float toTime) { state = toState; time = toTime; stage?.Pose(state, time); Redraw(); RepaintCanvas(); }
    public override void SaveChanges() { if (Save()) base.SaveChanges(); }
    public override void DiscardChanges() { foreach (var d in drafts.Concat(patterns)) d.Revert(); if (content != null) { Changed(); RebuildUi(); } base.DiscardChanges(); }
    // Writes every changed ink of the pack.
    public bool Save()
    {
        if (content == null || draft == null) return false;
        try
        {
            var files = new List<string>(); void Wrote(string path) { if (!files.Contains(Path.GetFileName(path))) files.Add(Path.GetFileName(path)); }
            foreach (var p in patterns.Where(x => x.Changed)) { var path = content.Patterns.First(x => x.Id == p.id).Path; if (PNInkFile.Change(path, text => PNInkFile.RewritePattern(text, p.id, p.numbers, PNGroundColor.Format(p.colour.r, p.colour.g, p.colour.b, 255)))) Wrote(path); }
            foreach (var d in drafts.Where(x => x.Changed)) { var path = content.Inks.First(x => x.Id == d.id).Path; if (PNInkFile.Save(path, d.id, d.numbers, PNInkFile.Colour(Definition(d)), null, d.pattern)) Wrote(path); }
            if (!LoadContent(mod)) return false; if (hasUnsavedChanges) throw new InvalidOperationException("the file does not read back as it was edited");
            note = files.Count == 0 ? "Nothing to save." : "Saved to " + string.Join(", ", files) + "." + (mod.Length == 0 ? "\nThe base content changed: raise RulesVersion and shoot the reference pictures again (PNInkBaseline) before it ships." : ""); return true;
        }
        catch (Exception why) { note = ""; error = "Not saved: " + why.Message; Debug.LogException(why); RebuildUi(); return false; }
    }

    // ---- the pictures ----
    // The ink drawn every frame has widths in screen pixels, so drawing it from closer would show thinner lines than the game: its pixels are enlarged instead.
    private bool Enlarge => gamePixels || live && kind == PNInkTile.Puppet;
    // The room for one picture, in screen pixels.
    public void Resize(int width, int height) { var next = new Vector2Int(width, height); if (size == next) return; size = next; Redraw(); }
    // Draws one waiting picture; false when nothing waits.
    public bool Step()
    {
        if (stage == null || problem.Length > 0 || size.x < 16 || size.y < 16) return false;
        for (int side = 1; side >= 0; side--)      // the edited one first: it is what the hand is waiting for
        {
            if (!dirty[side]) continue; dirty[side] = false; int by = Enlarge ? zoom : 1, w = (size.x + by - 1) / by, h = (size.y + by - 1) / by; var target = pictures[side];
            if (target == null || target.width != w || target.height != h)
            {
                if (target != null) { target.Release(); DestroyImmediate(target); }
                pictures[side] = target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, name = "ink editor" }; target.Create();
            }
            try { stage.Render(kind, side == 1 ? draftSide : savedSide, side, target, Enlarge ? 1 : zoom, pan); }
            catch (Exception why) { problem = why.Message; }
            RepaintCanvas(); return true;
        }
        return false;
    }
    private static bool Blocked => EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating;
    private void Pump()
    {
        if (!open || Blocked) return;      // closed from inside an editor update: this call was already on its way, and loading now would leave a hidden world behind
        if (content == null) { if (!failed) LoadContent(mod); return; }
        for (int i = 0; i < 2; i++) if (pictures[i] != null && !pictures[i].IsCreated()) dirty[i] = true;     // the card lost it
        var clock = System.Diagnostics.Stopwatch.StartNew(); while (clock.Elapsed.TotalMilliseconds < 25 && Step()) { }
    }
}
#endif
