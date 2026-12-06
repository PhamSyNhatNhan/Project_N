using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;
using MouseButton = UnityEngine.InputSystem.LowLevel.MouseButton;

// EN: Opt-in Player review of the menu flow (Docs/ModeMenuPlan.md M3-M7): opens the real screens with fixture modes and characters on an offline
//     session and writes PNG frames (opening, settled, turning, setup, character screen, closing) plus frame times. Not production code;
//     enabled only by -pn-menu-visual-review (+ -pn-menu-visual-output=<directory>). Run the exe in a window (no -batchmode).
// VI: Review Player tùy chọn cho menu: mở các màn thật với chế độ / nhân vật giả và ghi ảnh PNG cùng thời gian khung.
public sealed class PNMenuVisualReview : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (!Environment.GetCommandLineArgs().Contains("-pn-menu-visual-review")) return;
        var host = new GameObject("PNMenuVisualReview"); DontDestroyOnLoad(host); host.AddComponent<PNMenuVisualReview>();
    }
    private static string Arg(string name) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(name, StringComparison.Ordinal))?.Substring(name.Length);
    private readonly List<string> trace = new List<string>();

    private IEnumerator Start()
    {
        string output = Arg("-pn-menu-visual-output=") ?? "MenuVisual"; Directory.CreateDirectory(output);
        Exception failure = null;
        yield return Run(output, e => failure = e);
        File.WriteAllText(Path.Combine(output, "result.txt"), (failure == null ? "ok" : failure.ToString()) + Environment.NewLine + string.Join(Environment.NewLine, trace));
        Application.Quit(failure == null ? 0 : 1);
    }

    private static PNListedMode Mode(string id, string name, int[] accent, int order) =>
        new PNListedMode(EveId.Parse(id), new PNModeListing(name, "", accent, "", order, new[] { new PNModeStartOption("solo", "Chơi đơn", PNModeStart.Offline), new PNModeStartOption("host", "Tạo phòng LAN", PNModeStart.Host), new PNModeStartOption("join", "Vào phòng LAN", PNModeStart.Join) }));

    private static PNPlayableEntry Character(string id, string name, string description, int[] accent, params double[] stats)
    {
        string[] ids = { "health", "attack_power", "defense", "attack_speed", "crit_rate", "crit_damage", "cooldown_reduction", "move_speed" };
        var list = new List<EveInitialStat>(); for (int i = 0; i < ids.Length; i++) list.Add(new EveInitialStat(EveId.Parse("base:" + ids[i]), stats[i]));
        var data = new JObject { ["playable"] = new JObject { ["name"] = name, ["description"] = description, ["accent"] = new JArray(accent), ["availability"] = "default" } };
        return new PNPlayableEntry(id, PNPlayableSettings.Parse(data), new EveCharacterDefinition(EveId.Parse(id), list, null, "", data));
    }

    private IEnumerator Run(string output, Action<Exception> fail)
    {
        var runtime = PNGameBootstrap.Runtime;
        for (float until = Time.realtimeSinceStartup + 20f; runtime == null && Time.realtimeSinceStartup < until; runtime = PNGameBootstrap.Runtime) yield return null;
        if (runtime == null) { fail(new InvalidOperationException("No game runtime.")); yield break; }
        // The game's own boot may already be loading content and opening the Hall's session: give it time and use that session.
        for (float until = Time.realtimeSinceStartup + 30f; !EveRegistrySession.IsReady && Time.realtimeSinceStartup < until;) yield return null;
        if (!EveRegistrySession.IsReady)
        {
            try { runtime.UnloadContent(); } catch (Exception e) { fail(e); yield break; }
            for (int i = 0; i < 300 && EveRegistrySession.State == EveSessionState.Stopping; i++) yield return null;
            try { runtime.EnsureContentLoaded(); runtime.BeginSession(EveSessionRole.Offline); } catch (Exception e) { fail(e); yield break; }
        }
        for (int i = 0; i < 600 && !EveRegistrySession.IsReady; i++) yield return null;
        if (!EveRegistrySession.IsReady) { fail(new InvalidOperationException("Session not ready.")); yield break; }
        PNUiRuntime ui = null;
        for (int i = 0; i < 300; i++) { ui = runtime.GetComponent<PNUiRuntime>(); if (ui != null && ui.MenuFlow != null) break; yield return null; }
        if (ui == null || ui.MenuFlow == null) { fail(new InvalidOperationException("No UI runtime.")); yield break; }
        Time.captureFramerate = 0;
        var camera = new GameObject("review camera").AddComponent<Camera>(); camera.tag = "MainCamera"; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.2f, .25f, .3f);
        for (int i = 0; i < 20; i++) yield return null;
        var flow = ui.MenuFlow; int shot = 0;
        // Waits in real time (the menu runs on unscaled delta time): n "frames" = n / 60 seconds.
        IEnumerator Frames(int count) { float until = Time.realtimeSinceStartup + count / 60f; while (Time.realtimeSinceStartup < until) yield return null; }
        IEnumerator Shot(string label)
        {
            yield return new WaitForEndOfFrame();
            var screen = ScreenCapture.CaptureScreenshotAsTexture(); File.WriteAllBytes(Path.Combine(output, (shot++).ToString("00") + "_" + label + ".png"), screen.EncodeToPNG()); Destroy(screen);
            trace.Add(label + ": " + flow.DebugState + " dt=" + Time.unscaledDeltaTime.ToString("0.0000") + " depth=" + flow.Depth + " open=" + flow.IsOpen + " timeScale=" + Time.timeScale);
        }
        IEnumerator Cost(string label, int frames)
        {
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
            for (int i = 0; i < 10; i++) yield return null;
            float total = 0f, worst = 0f; for (int i = 0; i < frames; i++) { yield return null; float dt = Time.unscaledDeltaTime; total += dt; if (dt > worst) worst = dt; }
            trace.Add("cost " + label + ": avg " + (total / frames * 1000f).ToString("0.00") + " ms, worst " + (worst * 1000f).ToString("0.00") + " ms");
            Time.captureFramerate = 0;
        }

        // -pn-menu-visual-character: only the real characters' Stats / Skills pages (Docs/CharacterScreenPlan.md C3-C6).
        bool pagesOnly = Environment.GetCommandLineArgs().Contains("-pn-menu-visual-character");
        if (!pagesOnly) {
        var modes = new List<PNListedMode>
        {
            Mode("fixture:rogue", "Roguelite", new[] { 231, 185, 143 }, 0), Mode("fixture:arena", "Đấu trường", new[] { 157, 182, 201 }, 1), Mode("fixture:sand", "Thử nghiệm", new[] { 170, 190, 170 }, 2),
            Mode("fixture:mods", "Mod khác", new[] { 176, 168, 206 }, 3), Mode("fixture:daily", "Thử thách", new[] { 150, 176, 196 }, 4), Mode("fixture:survive", "Sinh tồn", new[] { 170, 196, 170 }, 5),
        };
        PNModeScreen ring = null; PNListedMode picked = null;
        ring = new PNModeScreen(modes, m => picked = m);
        if (!flow.Open(ring)) { fail(new InvalidOperationException("Flow refused to open.")); yield break; }
        yield return Frames(10); yield return Shot("ring_opening_a");
        yield return Frames(20); yield return Shot("ring_opening_b");
        yield return Frames(110); yield return Shot("ring_settled");
        yield return Cost("ring (6 gates)", 120);
        ring.Turn(2); yield return Frames(6); yield return Shot("ring_turning"); yield return Frames(60); yield return Shot("ring_after_turn");

        var mapRuns = EveRegistrySession.Current.RogueliteRuns().Snapshot().Values.Where(x => !x.Hidden).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
        var mapRing = new PNRunMapScreen(mapRuns, "", new Color(.7f, .75f, .85f), r => { });
        flow.Push(mapRing); yield return Frames(120); yield return Shot("map_ring_a"); mapRing.Turn(1); yield return Frames(80); yield return Shot("map_ring_b"); flow.RequestBack();
        yield return Frames(30);

        flow.Push(new PNSetupScreen(modes[0], (m, s) => { }));
        yield return Frames(40); yield return Shot("setup_entering"); yield return Frames(80); yield return Shot("setup");

        var characters = new List<PNPlayableEntry>
        {
            Character("fixture:eve", "Eve", "Kiếm sĩ nhanh nhẹn, lướt qua kẻ địch và tung loạt đạn tự dẫn.", new[] { 231, 185, 143 }, 100, 10, 5, 100, 20, 150, 0, 3),
            Character("fixture:vex", "Vex", "Nhân vật do mod thêm vào. Chịu đòn tốt, tầm đánh ngắn.", new[] { 157, 182, 201 }, 140, 8, 9, 90, 10, 150, 0, 2.6),
            Character("fixture:mira", "Mira", "Pháp sư tầm xa, đòn chậm nhưng mạnh.", new[] { 176, 168, 206 }, 80, 14, 3, 85, 15, 170, 10, 2.8),
            Character("fixture:ren", "Ren", "Sát thủ, đòn chí mạng cao.", new[] { 200, 150, 150 }, 90, 11, 4, 115, 35, 190, 0, 3.4),
            Character("fixture:kai", "Kai", "Chiến binh giáp nặng.", new[] { 170, 190, 170 }, 160, 7, 12, 80, 5, 140, 0, 2.4),
            Character("fixture:zoe", "Zoe", "Hỗ trợ, hồi chiêu nhanh.", new[] { 220, 196, 150 }, 95, 8, 5, 100, 10, 150, 25, 3.1),
            Character("fixture:lux", "Lux", "Xạ thủ linh hoạt.", new[] { 150, 196, 196 }, 85, 12, 4, 110, 25, 160, 5, 3.2),
        };
        PNCharacterScreen character = null;
        character = new PNCharacterScreen(characters, "fixture:eve", EveRegistrySession.Current, e => trace.Add("continue " + e.Id));
        flow.Push(character);
        yield return Frames(40); yield return Shot("character_entering"); yield return Frames(120); yield return Shot("character_eve");
        yield return Cost("character screen", 120);
        character.Select(2, true); yield return Frames(8); yield return Shot("character_switching"); yield return Frames(12); yield return Shot("character_switching_star"); yield return Frames(60); yield return Shot("character_mira");
        }
        if (pagesOnly) yield return TopRow(ui, Frames, Shot);
        yield return Pages(flow, pagesOnly, Frames, Shot, fail);

        flow.Close(); yield return Frames(12); yield return Shot("closing_a"); yield return Frames(24); yield return Shot("closing_b");
        for (int i = 0; i < 90 && flow.IsOpen; i++) yield return null;
        trace.Add("closed=" + !flow.IsOpen + " timeScale=" + Time.timeScale + " lock=" + flow.InputLocked);
        Destroy(camera.gameObject);
    }

    // EN: The Hall's top-right row (pause, Character, Mode): a mouse over each button grows it and pushes the ones to its left;
    //     a finger's press only shrinks it (cancelled, so nothing opens). Each button's bounds and scale go into the trace.
    // VI: Hàng nút góc phải ở Hall: hover chuột phóng to + đẩy nút bên trái; ngón tay chỉ nhấn (huỷ, không mở gì).
    private IEnumerator TopRow(PNUiRuntime ui, Func<int, IEnumerator> frames, Func<string, IEnumerator> shot)
    {
        var root = ui.HudRoot; if (root == null) { trace.Add("FAIL row: no HUD root"); yield break; }
        var mode = root.Q("pn-mode-toggle"); var character = root.Q("toggle-character"); var pause = root.Q("toggle-pause");
        for (int i = 0; i < 600 && (mode == null || mode.resolvedStyle.display != DisplayStyle.Flex || mode.worldBound.width < 1); i++) yield return null;
        if (mode == null || character == null || pause == null || mode.resolvedStyle.display != DisplayStyle.Flex) { trace.Add("FAIL row: the Hall row is not on screen (phase " + PNGameFlow.Phase + ")"); yield break; }
        var previous = InputSystem.settings; var previousFlags = previous.hideFlags;
        if (previousFlags == HideFlags.HideAndDontSave) previous.hideFlags = HideFlags.DontSave;
        var settings = Instantiate(previous); settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; InputSystem.settings = settings;
        var mouse = InputSystem.AddDevice<Mouse>("PNRowReviewMouse"); var touch = InputSystem.AddDevice<Touchscreen>("PNRowReviewTouch");
        Vector2 Screen(Vector2 p) { var size = root.panel.visualTree.layout.size; return new Vector2(p.x * UnityEngine.Screen.width / size.x, UnityEngine.Screen.height - p.y * UnityEngine.Screen.height / size.y); }
        string Box(string n, VisualElement e) { var b = e.worldBound; return n + " x " + b.xMin.ToString("0.0") + "-" + b.xMax.ToString("0.0") + " w " + b.width.ToString("0.0") + " scale " + e.resolvedStyle.scale.value.x.ToString("0.000"); }
        void Trace(string what) => trace.Add("row " + what + ": " + Box("mode", mode) + " | " + Box("character", character) + " | " + Box("pause", pause));
        IEnumerator Move(Vector2 p) { InputSystem.QueueStateEvent(mouse, new MouseState { position = Screen(p) }); yield return new WaitForSecondsRealtime(.06f); }
        yield return frames(150); Trace("rest"); yield return shot("hall_row");
        yield return Move(character.worldBound.center); yield return frames(30); Trace("hover character"); yield return shot("hall_row_hover_character");
        yield return Move(mode.worldBound.center); yield return frames(30); Trace("hover mode"); yield return shot("hall_row_hover_mode");
        yield return Move(pause.worldBound.center); yield return frames(30); Trace("hover pause"); yield return shot("hall_row_hover_pause");
        yield return Move(new Vector2(root.layout.width * .4f, root.layout.height * .6f)); yield return frames(30); Trace("mouse away");
        var at = Screen(character.worldBound.center);
        InputSystem.QueueStateEvent(touch, new TouchState { touchId = 7, phase = UnityEngine.InputSystem.TouchPhase.Began, position = at }); yield return new WaitForSecondsRealtime(.2f);
        Trace("finger press character"); yield return shot("hall_row_press_touch");
        // The finger slides off before lifting, so the press does not count as a click.
        var off = Screen(new Vector2(root.layout.width * .4f, root.layout.height * .6f));
        InputSystem.QueueStateEvent(touch, new TouchState { touchId = 7, phase = UnityEngine.InputSystem.TouchPhase.Moved, position = off }); yield return new WaitForSecondsRealtime(.1f);
        InputSystem.QueueStateEvent(touch, new TouchState { touchId = 7, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = off }); yield return frames(20);
        Trace("finger slid off");
        InputSystem.RemoveDevice(mouse); InputSystem.RemoveDevice(touch); InputSystem.settings = previous; previous.hideFlags = previousFlags; Destroy(settings);
    }

    // EN: The real characters with a skill page (Gura, Eve 2): both tabs, every slot, and a keyword tip opened and closed by mouse and by a finger
    //     (Input System devices, as the pause review does). Writes the gap between each slot icon and the text panel into the trace.
    // VI: Nhân vật thật có trang skill: hai tab, mọi ô, ô giải thích mở/đóng bằng chuột và ngón tay giả lập; ghi khoảng cách icon - khung.
    private IEnumerator Pages(PNMenuFlow flow, bool open, Func<int, IEnumerator> frames, Func<string, IEnumerator> shot, Action<Exception> fail)
    {
        var hub = EveRegistrySession.Current; var real = new List<PNPlayableEntry>();
        foreach (var id in new[] { "project_n:gura", "project_n:eve_2" })
        {
            var def = hub.Characters.Get(EveId.Parse(id)); real.Add(new PNPlayableEntry(id, PNPlayableSettings.Parse(def.Data), def));
        }
        var pages = new PNCharacterScreen(real, "project_n:gura", hub, e => trace.Add("continue " + e.Id));
        if (open) { if (!flow.Open(pages)) { fail(new InvalidOperationException("Flow refused to open.")); yield break; } } else flow.Push(pages);
        var previous = InputSystem.settings; var previousFlags = previous.hideFlags;
        if (previousFlags == HideFlags.HideAndDontSave) previous.hideFlags = HideFlags.DontSave;
        var settings = Instantiate(previous); settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; InputSystem.settings = settings;
        var mouse = InputSystem.AddDevice<Mouse>("PNCharacterReviewMouse"); var touch = InputSystem.AddDevice<Touchscreen>("PNCharacterReviewTouch");
        Vector2 Screen(Vector2 p) { var size = pages.Root.panel.visualTree.layout.size; return new Vector2(p.x * UnityEngine.Screen.width / size.x, UnityEngine.Screen.height - p.y * UnityEngine.Screen.height / size.y); }
        IEnumerator Click(Vector2 p)
        {
            var at = Screen(p);
            InputSystem.QueueStateEvent(mouse, new MouseState { position = at }); yield return new WaitForSecondsRealtime(.06f);
            InputSystem.QueueStateEvent(mouse, new MouseState { position = at }.WithButton(MouseButton.Left)); yield return new WaitForSecondsRealtime(.06f);
            InputSystem.QueueStateEvent(mouse, new MouseState { position = at }); yield return new WaitForSecondsRealtime(.35f);
        }
        int finger = 1;
        IEnumerator Tap(Vector2 p)
        {
            var at = Screen(p); int id = finger++;
            InputSystem.QueueStateEvent(touch, new TouchState { touchId = id, phase = UnityEngine.InputSystem.TouchPhase.Began, position = at }); yield return new WaitForSecondsRealtime(.08f);
            InputSystem.QueueStateEvent(touch, new TouchState { touchId = id, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = at }); yield return new WaitForSecondsRealtime(.35f);
        }
        string Short(string slot) => slot.Substring(slot.IndexOf(':') + 1).Replace("slot_", "");
        void Gaps(string label)
        {
            var panel = pages.PanelBounds; float worst = float.MaxValue;
            foreach (var r in pages.SlotBounds) { float dx = Mathf.Max(0, Mathf.Max(panel.xMin - r.xMax, r.xMin - panel.xMax)), dy = Mathf.Max(0, Mathf.Max(panel.yMin - r.yMax, r.yMin - panel.yMax)); worst = Mathf.Min(worst, Mathf.Sqrt(dx * dx + dy * dy)); }
            trace.Add("gap " + label + ": phone=" + pages.Phone + " icon-panel=" + worst.ToString("0.0") + " panel-bottom-to-continue=" + (pages.ContinueBounds.yMin - panel.yMax).ToString("0.0") + " stage=" + pages.Root.layout.size);
        }
        yield return frames(130); yield return shot("gura_stats");
        pages.SelectTab(PNCharacterScreen.SkillsTab); yield return frames(10); yield return shot("gura_skills_entering"); yield return frames(80);
        Gaps("gura");
        foreach (var slot in pages.Slots) { pages.SelectSlot(slot); yield return frames(70); yield return shot("gura_" + Short(slot)); }
        pages.SelectSlot("project_n:slot_attack"); yield return frames(60);
        if (!pages.FirstKeyword(out var word)) trace.Add("FAIL no keyword on screen");
        else
        {
            var picked = pages.Root.panel.Pick(word); trace.Add("keyword at " + word + " picks " + (picked == null ? "null" : picked.name + " " + picked.GetType().Name) + " " + pages.PressDebug);
            yield return Click(word); trace.Add("mouse tap opens: " + pages.OpenKeyword + " " + pages.PressDebug); yield return frames(15); yield return shot("gura_tip_mouse");
            yield return Click(word); trace.Add("mouse tap again closes: " + (pages.OpenKeyword == null));
            yield return Tap(word); trace.Add("finger tap opens: " + pages.OpenKeyword + " " + pages.PressDebug); yield return frames(15); yield return shot("gura_tip_touch");
            var empty = pages.Root.layout.size; yield return Tap(new Vector2(empty.x * .3f, empty.y * .9f)); trace.Add("finger tap elsewhere closes: " + (pages.OpenKeyword == null));
            yield return Tap(word); bool reopened = pages.OpenKeyword != null; pages.SelectSlot("project_n:slot_skill"); yield return frames(4);
            trace.Add("slot change closes: " + (reopened && pages.OpenKeyword == null));
        }
        // Stacked tip (Docs/SkillGlossaryPlan.md G5): the tide area, then its Buff and its trait below it, a repeat flashes.
        pages.SelectSlot("project_n:slot_burst"); yield return frames(60);
        Vector2 at = default; bool found = false;
        for (int k = 0; k < 4 && !(found = pages.PanelLink("project_n:gura_burst_area", out at)); k++) yield return frames(10);
        if (!found) trace.Add("FAIL no area link on screen");
        else
        {
            yield return Click(at); yield return frames(20); trace.Add("area link opens: " + string.Join(" | ", pages.OpenTips));
            // A quick press with three shots while the second section opens by height (0.29 s): the box grows, nothing jumps.
            if (pages.TipLink(0, "project_n:gura_blessing", out var blessing))
            {
                var openAt = Screen(blessing);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = openAt }); yield return new WaitForSecondsRealtime(.06f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = openAt }.WithButton(MouseButton.Left)); yield return new WaitForSecondsRealtime(.06f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = openAt }); yield return null;
                yield return shot("gura_tip_open_a"); trace.Add("second section opening (offset, content, view): " + pages.TipScroll);
                yield return null; yield return shot("gura_tip_open_b"); yield return null; yield return shot("gura_tip_open_c");
                yield return frames(30);
            }
            trace.Add("Buff link adds a section: " + string.Join(" | ", pages.OpenTips)); yield return shot("gura_tip_stack_2");
            if (pages.TipLink(0, "project_n:solizeitastronhringur", out var trait)) { yield return Tap(trait); yield return frames(30); }
            trace.Add("trait link in section 1 replaces below it: " + string.Join(" | ", pages.OpenTips));
            if (pages.TipLink(1, "project_n:hit_area", out var area)) { yield return Tap(area); yield return frames(30); }
            trace.Add("hit kind link adds a third, the first folds: " + string.Join(" | ", pages.OpenTips) + " folded=" + pages.FoldedTips); yield return shot("gura_tip_stack_3");
            // Above the last two, sections fold to their title; tapping a folded title goes back to it (the ones below close).
            // A quick press with a shot in the middle of the fold-back (0.29 s): the first section opens while the ones below collapse.
            if (pages.TipTitle(0, out var title))
            {
                var titleAt = Screen(title);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = titleAt }); yield return new WaitForSecondsRealtime(.06f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = titleAt }.WithButton(MouseButton.Left)); yield return new WaitForSecondsRealtime(.06f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = titleAt }); yield return frames(4);
                trace.Add("fold-back in motion: " + string.Join(" | ", pages.OpenTips) + " folded=" + pages.FoldedTips); yield return shot("gura_tip_fold_mid");
                yield return frames(40);
            }
            trace.Add("a folded title goes back to its section: " + string.Join(" | ", pages.OpenTips) + " folded=" + pages.FoldedTips); yield return shot("gura_tip_fold_back");
            if (pages.TipLink(0, "project_n:hit_area", out var areaLink)) { yield return Tap(areaLink); yield return frames(30); }
            trace.Add("hit kind link in section 0 adds a second: " + string.Join(" | ", pages.OpenTips));
            // Mouse wheel over the tip: the stack scrolls (offset, content, view before and after).
            if (pages.TipTitle(1, out var over))
            {
                trace.Add("tip fits (offset, content, view): " + pages.TipScroll); yield return shot("gura_tip_fits");
                // A lower limit makes the same stack taller than the box, so the wheel has room to move it.
                pages.TipLimit = 150f; yield return frames(10);
                // The ScrollView keeps an offset that sat at its end at the new end (here the bottom), so the wheel goes over the second title, which stays in view.
                pages.TipTitle(1, out var top); var wheelAt = Screen(top); var start = pages.TipScroll;
                for (int k = 0; k < 3; k++) { InputSystem.QueueStateEvent(mouse, new MouseState { position = wheelAt, scroll = new Vector2(0, 120) }); yield return frames(2); InputSystem.QueueStateEvent(mouse, new MouseState { position = wheelAt }); yield return frames(2); }
                var up = pages.TipScroll;
                for (int k = 0; k < 3; k++) { InputSystem.QueueStateEvent(mouse, new MouseState { position = wheelAt, scroll = new Vector2(0, -120) }); yield return frames(2); InputSystem.QueueStateEvent(mouse, new MouseState { position = wheelAt }); yield return frames(2); }
                trace.Add("wheel over the tip (offset, content, view): start " + start + " up " + up + " down " + pages.TipScroll);
                yield return frames(3); yield return shot("gura_tip_thumb_shown"); yield return frames(100); yield return shot("gura_tip_thumb_hidden");
                pages.TipLimit = 0f; yield return frames(10);
            }
            int before = pages.OpenTips.Count;
            // A short press shot right after it: the flash lasts 0.6 s, longer than Click's own wait would leave.
            if (pages.TipLink(0, "project_n:hit_area", out var again))
            {
                var flashAt = Screen(again);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = flashAt }); yield return new WaitForSecondsRealtime(.06f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = flashAt }.WithButton(MouseButton.Left)); yield return new WaitForSecondsRealtime(.06f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = flashAt }); yield return frames(4);
            }
            trace.Add("a link already in the chain flashes, count stays: " + (pages.OpenTips.Count == before) + " flashes=" + pages.Flashes + " at " + again + " " + string.Join(" | ", pages.OpenTips)); yield return shot("gura_tip_flash");
            if (pages.TipLink(0, "project_n:gura_blessing", out var back)) { yield return Click(back); yield return frames(30); }
            trace.Add("Buff link in section 0 replaces the one below: " + string.Join(" | ", pages.OpenTips));
            if (pages.TipLink(1, "project_n:stat_tier", out var kind)) { yield return Click(kind); yield return frames(30); }
            trace.Add("tier link in the Buff adds a third: " + string.Join(" | ", pages.OpenTips) + " folded=" + pages.FoldedTips); yield return shot("gura_tip_stack_buff");
            var corner = pages.Root.layout.size; yield return Tap(new Vector2(corner.x * .3f, corner.y * .9f)); trace.Add("tap outside closes the stack: " + (pages.OpenTips.Count == 0));
        }
        pages.Select(1, true); yield return frames(80); yield return shot("eve2_skills_" + Short(pages.SelectedSlot ?? "none")); Gaps("eve2");
        foreach (var slot in pages.Slots) { pages.SelectSlot(slot); yield return frames(60); yield return shot("eve2_" + Short(slot)); }
        pages.SelectTab(PNCharacterScreen.StatsTab); yield return frames(80); yield return shot("eve2_stats");
        InputSystem.RemoveDevice(mouse); InputSystem.RemoveDevice(touch); InputSystem.settings = previous; previous.hideFlags = previousFlags; Destroy(settings);
    }
}
