#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

// Opt-in Player harness for the graphics level of the settings and the rows it covers (Docs/PlaceablePagesPlan.md 18.6), on a PC and on a phone alike:
//   -pn-graphics-review=<output folder> -pn-settings-fixture=<isolated root>
// Title: every level sets its rows, a row changed by hand makes it Custom, nothing is applied before Save. Hall: the loaded world makes its ground and pictures again at the new sharpness and memory. On a
// phone also the scene's resolution, with a picture at each. On a PC a run at the end: the rows are locked there (a phone skips it: a run would write over the player's saved one).
public sealed class PNGraphicsLevelPlayReview : MonoBehaviour
{
    private string output; private int checks, errors, shot;
    private readonly List<string> trace = new List<string>();
    private static bool Phone => Application.isMobilePlatform;
    private static string Arg(string name) => Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(name, StringComparison.Ordinal))?.Substring(name.Length);
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Install() { string path = Arg("-pn-graphics-review="); if (path == null) return; var go = new GameObject("Graphics Level Review"); DontDestroyOnLoad(go); go.AddComponent<PNGraphicsLevelPlayReview>().output = path; }
    private void OnEnable() => Application.logMessageReceived += Log;
    private void OnDisable() => Application.logMessageReceived -= Log;
    private void Log(string c, string s, LogType t) { if (t == LogType.Error || t == LogType.Exception || t == LogType.Assert) { errors++; trace.Add(t + ": " + c); } }
    private void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; trace.Add("PASS " + label); }
    private static void Press(VisualElement root, string name) { var button = root.Q<Button>(name) ?? throw new Exception("Missing " + name); using (var e = NavigationSubmitEvent.GetPooled()) { e.target = button; button.SendEvent(e); } }
    private IEnumerator Until(Func<bool> condition, string label, float seconds = 100) { float end = Time.realtimeSinceStartup + seconds; while (!condition()) { if (Time.realtimeSinceStartup > end) throw new TimeoutException(label); yield return null; } Check(true, label); }
    private IEnumerator Shot(string label) { yield return new WaitForEndOfFrame(); var tex = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, (shot++).ToString("00") + "_" + label + ".png"), tex.EncodeToPNG()); Destroy(tex); }
    private static IEnumerator Wait(float seconds) { yield return new WaitForSecondsRealtime(seconds); }
    private static IEnumerator Pick(VisualElement root, string row, string option)
    { Press(root, "pn-settings-" + row + "-trigger"); yield return Wait(.35f); Press(root, "pn-settings-" + row + "-option-" + option); yield return Wait(.3f); }
    private static bool Chosen(VisualElement root, string row, string option) => root.Q<Button>("pn-settings-" + row + "-option-" + option)?.ClassListContains("pn-settings-option-selected") == true;
    private static string Shown(VisualElement root, string row) => root.Q("pn-settings-" + row + "-trigger").Q<Label>().text;
    private static float SceneScale => UniversalRenderPipeline.asset.renderScale;
    private static bool HasMemory => PNPictureBudget.MostHere > PNPictureMemory.Low;
    private static PNGroundDetail OwnGround => PNGroundDetails.Effective(PNGroundDetail.Device, Phone, SystemInfo.systemMemorySize);

    private IEnumerator Start()
    {
        Directory.CreateDirectory(output); Application.runInBackground = true; Exception failure = null;
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0) { object next; try { if (!stack.Peek().MoveNext()) { stack.Pop(); continue; } next = stack.Peek().Current; if (next is IEnumerator nested) { stack.Push(nested); continue; } } catch (Exception e) { failure = e; break; } yield return next; }
        if (failure == null && errors > 0) failure = new Exception(errors + " errors in the log");
        if (failure != null) trace.Add("FAIL " + failure);
        trace.Insert(0, "RESULT " + (failure == null ? "PASS " : "FAIL ") + checks + " checks, errors=" + errors + ", " + Screen.width + "x" + Screen.height + ", " + SystemInfo.systemMemorySize + " MB memory, " + SystemInfo.graphicsMemorySize + " MB card, own " + PNPictureBudget.OwnHere + ", most " + PNPictureBudget.MostHere);
        File.WriteAllText(Path.Combine(output, "result.txt"), string.Join("\n", trace));
        Application.Quit(failure == null ? 0 : 1);
    }

    private IEnumerator Save(VisualElement root) { Press(root, "pn-settings-save"); yield return Wait(.5f); }
    private static PNUserSettings Disk() => new PNSettingsStore(Path.GetDirectoryName(PNSettingsService.FilePath)).Load().Value;

    private IEnumerator Run()
    {
        Check(Arg("-pn-settings-fixture=") != null, "isolated settings root");
        UIDocument title = null;
        yield return Until(() => { title = FindObjectsByType<UIDocument>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault(d => d.rootVisualElement.Q("pn-title-start") != null); return title != null && PNLocalization.IsReady; }, "localized Title");
        var root = title.rootVisualElement; yield return Wait(.6f); Press(root, "pn-title-settings"); yield return Wait(1.5f);
        root.Q<ScrollView>("pn-settings-rows").ScrollTo(root.Q("pn-settings-section-graphics")); yield return Wait(.4f);
        Check(root.Q("pn-settings-section-graphics") != null && root.Q("pn-settings-graphics-level-row") != null && root.Q("pn-settings-ground-detail-row") != null, "the graphics section with the level on top");
        Check((root.Q("pn-settings-picture-memory-row") != null) == HasMemory && (root.Q("pn-settings-render-scale-row") != null) == Phone && (root.Q("pn-settings-resolution-row") == null) == Phone, "a memory row where there is a choice, the scene's resolution only on a phone, the window's only on a PC");
        Check(Chosen(root, "graphics-level", "auto") && Chosen(root, "ground-detail", "device") && root.Q("pn-settings-graphics-level-option-custom") == null, "a new player starts at the automatic level");
        Check(PNSettingsService.GroundPixelsPerMetre == PNGroundDetails.PixelsPerMetre(OwnGround, false, 0), "the ground of this machine by itself: " + OwnGround + ", shown as " + Shown(root, "ground-detail"));
        yield return Shot("automatic");
        Press(root, "pn-settings-graphics-level-trigger"); yield return Wait(.4f); yield return Shot("levels"); Press(root, "pn-settings-graphics-level-option-low"); yield return Wait(.3f);
        Check(Chosen(root, "graphics-level", "low") && Chosen(root, "ground-detail", "low") && (!HasMemory || Chosen(root, "picture-memory", "low")), "the low level sets the rows below it");
        Check(PNSettingsService.Current.GroundDetail == PNGroundDetail.Device && PNPictureBudget.Chosen == PNPictureMemory.Device, "nothing is applied before Save"); yield return Shot("low");
        yield return Save(root);
        Check(Disk().GroundDetail == PNGroundDetail.Low && Disk().PictureMemory == PNPictureMemory.Low && PNSettingsService.GroundPixelsPerMetre == 16 && PNPictureBudget.Chosen == PNPictureMemory.Low, "Save stores and applies it");
        if (Phone) Check(Mathf.Abs(SceneScale - PNSettingsService.Current.RenderScale / 100f) < .001f && PNSettingsService.Current.RenderScale > 0, "the scene is drawn at " + SceneScale); else Check(SceneScale == 1 && PNSettingsService.Current.RenderScale == 0, "a PC keeps the full scene");
        yield return Pick(root, "ground-detail", "medium");
        Check(Chosen(root, "graphics-level", "custom") && root.Q("pn-settings-graphics-level-option-custom") != null, "a row changed by hand makes it Custom"); yield return Shot("custom");
        yield return Pick(root, "graphics-level", "custom"); Check(Chosen(root, "ground-detail", "medium"), "picking Custom changes nothing");
        yield return Pick(root, "graphics-level", "high"); Check(Chosen(root, "ground-detail", "high") && root.Q("pn-settings-graphics-level-option-custom") == null, "the high level");
        if (HasMemory) { Check(Chosen(root, "picture-memory", PNPictureMemories.Id(PNPictureBudget.MostHere)), "with the most memory this machine bears"); Press(root, "pn-settings-picture-memory-trigger"); yield return Wait(.4f); yield return Shot("memory"); Press(root, "pn-settings-picture-memory-trigger"); yield return Wait(.3f); }
        yield return Pick(root, "graphics-level", "auto"); yield return Save(root); Check(PNGraphicsLevels.Of(Disk(), Phone) == PNGraphicsLevel.Automatic, "and back to automatic");
        Press(root, "pn-menu-back"); yield return Wait(1.3f); Press(root, "pn-title-start");
        yield return Until(() => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Hall && PNGroundView.Live.Count > 0, "the Hall"); yield return Wait(2);

        var ui = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>(); int own = PNGroundDetails.PixelsPerMetre(OwnGround, false, 0);
        Check(PNGroundView.Live.All(v => v.PixelsPerMetre == own && v.MemoryBudget == PNPictureBudget.Here(PNPictureMemory.Device).GroundBytes), "its ground at this machine's own level (" + own + " px/m)"); yield return Shot("hall_automatic");
        foreach (var level in new[] { PNGraphicsLevel.Low, PNGraphicsLevel.High, PNGraphicsLevel.Automatic })
        {
            Press(ui.HudRoot, "toggle-pause"); yield return Wait(1.2f); Press(ui.HudRoot, "pause-settings"); yield return Wait(1.5f);
            Check(ui.HudRoot.Q("pn-settings-graphics-level-trigger").enabledSelf, "the level can be changed in the Hall"); yield return Pick(ui.HudRoot, "graphics-level", PNGraphicsLevels.Id(level)); yield return Save(ui.HudRoot);
            var budget = PNPictureBudget.Here(PNSettingsService.Current.PictureMemory); int ppm = PNSettingsService.GroundPixelsPerMetre;
            yield return Until(() => !PNGroundDetailApply.Busy && PNGroundView.Live.All(v => !v.Suspended && v.PixelsPerMetre == ppm && v.Resident > 0 && v.MemoryBudget == budget.GroundBytes), level + ": the Hall's ground again at " + ppm + " px/m, at most " + (budget.GroundBytes >> 20) + " MB", 60);
            Check(PNPlaceableLooks.Tiles == null || PNPlaceableLooks.Tiles.MaxPages == budget.Pages && PNPlaceableLooks.Low == (ppm == 16), level + ": the pictures of things may take " + budget.Megabytes + " MB");
            Press(ui.HudRoot, "pn-menu-close"); yield return Wait(2.2f); Check(!ui.MenuOpen, "back in the Hall"); yield return Shot("hall_" + PNGraphicsLevels.Id(level));
        }
        if (Phone)
        {
            int width = Screen.width;
            foreach (int scale in PNRenderScales.Offered)
            {
                Press(ui.HudRoot, "toggle-pause"); yield return Wait(1.2f); Press(ui.HudRoot, "pause-settings"); yield return Wait(1.5f); var changed = PNGroundView.Live.Select(v => v.Resident).Sum();
                yield return Pick(ui.HudRoot, "render-scale", PNRenderScales.Id(scale)); yield return Shot("scale_row_" + scale); yield return Save(ui.HudRoot);
                Check(Mathf.Abs(SceneScale - scale / 100f) < .001f && Screen.width == width && !PNGroundDetailApply.Busy && changed > 0, "the scene at " + scale + "%, the screen as it was, no picture made again");
                Press(ui.HudRoot, "pn-menu-close"); yield return Wait(2.2f); yield return Shot("hall_scale_" + scale);
            }
        }
        else
        {
            PNGameFlow.StartRoguelite(PNFlowMode.Offline); yield return Until(() => EveRegistrySession.IsReady && PNGameFlow.Phase == PNFlowPhase.Run && !PNGameFlow.Busy, "a run");
            ui = PNGameBootstrap.Runtime.GetComponent<PNUiRuntime>(); yield return Wait(1.5f); Press(ui.HudRoot, "toggle-pause"); yield return Wait(1.2f); Press(ui.HudRoot, "pause-settings"); yield return Wait(1.5f);
            Check(new[] { "graphics-level", "ground-detail", "paper-shadow", "ink" }.Concat(HasMemory ? new[] { "picture-memory" } : new string[0]).All(row => !ui.HudRoot.Q("pn-settings-" + row + "-trigger").enabledSelf) && ui.HudRoot.Q("pn-settings-fps-trigger").enabledSelf, "in a run the graphics rows are locked");
            ui.HudRoot.Q<ScrollView>("pn-settings-rows").ScrollTo(ui.HudRoot.Q("pn-settings-section-graphics")); yield return Wait(.4f); yield return Shot("run_locked");
            var before = PNSettingsService.Current; PNSettingsService.Apply(PNGraphicsLevels.Apply(before, PNGraphicsLevel.Low, false)); Check(PNSettingsService.Current.GroundDetail == before.GroundDetail && PNSettingsService.Current.PictureMemory == before.PictureMemory, "and the service keeps them");
        }
    }
}
#endif
