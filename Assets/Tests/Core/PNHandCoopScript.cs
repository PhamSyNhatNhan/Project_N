#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;
using MouseButton = UnityEngine.InputSystem.LowLevel.MouseButton;

// EN: What the co-op checks of a sandbox body's hands share (PNHandControlsCoopChecks, PNHandPlaceCoopChecks): several real Player processes that talk through small files, a simulated mouse and keyboard on the
//     machine that plays, the way into the lobby, into the sandbox world and back. A check says what each role does; it writes <role>.txt with its verdicts and quits.
// VI: Phần chung của các bài kiểm chơi chung về tay cầm: nhiều bản game thật nói với nhau bằng tệp nhỏ, chuột và bàn phím giả, đường vào sảnh, vào sandbox và về.
public abstract class PNHandCoopScript : MonoBehaviour
{
    protected string folder, role; protected int passes, fails; protected Guid gridId;
    protected readonly List<string> log = new List<string>(); private static readonly List<string> errors = new List<string>();
    protected Keyboard keyboard; protected Mouse mouse; protected Vector2 pointer; protected bool left, right;
    // `--pn-hand-finger`: this machine plays on a simulated phone. The same script then works with one finger: a press of the first hand button touches the scene where the pointer is (or, inside the move zone,
    // chooses the place there and taps the button), the other buttons are tapped or pulled, a number key becomes a tap on the quick slot.
    protected static readonly bool Finger = Environment.GetCommandLineArgs().Contains("--pn-hand-finger");
    private Touchscreen screen; private PNUiRuntime ui; private bool touching;
    protected static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    protected bool Has(string name) => File.Exists(Path.Combine(folder, name));
    protected string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
    protected void Mark(string name, string body = "ok") { var path = Path.Combine(folder, name); File.WriteAllText(path + ".pending", body); File.Move(path + ".pending", path); }
    protected static PNNetworkManager Manager => NetworkManager.singleton as PNNetworkManager;
    protected static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    protected static EveId Id(string path) => EveId.Parse("project_n:" + path);
    protected void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }
    protected void Say(string text) { log.Add(text); Debug.Log(GetType().Name + " " + role + " " + text); }

    // The folder the processes share, and which of them this one is.
    protected abstract string FolderArg { get; }
    protected abstract string RoleArg { get; }
    // Where a client looks for the host.
    protected virtual string Address => "127.0.0.1";
    protected abstract IEnumerator Script(string role);
    private IEnumerator Start()
    {
        folder = Arg(FolderArg); role = Arg(RoleArg) ?? "c1"; Directory.CreateDirectory(folder); Application.runInBackground = true;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus; PNBagView.IgnoreFocus = true;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile_" + role)));
        var stack = new Stack<IEnumerator>(); stack.Push(Script(role));
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Verdict("exception", false, error + " | session " + EveRegistrySession.State + " " + EveRegistrySession.LastError + " | room " + RoomEnd); break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        if (RoomEnd != null) Say("the room said: " + RoomEnd);
        lock (errors) Verdict("no Error or Exception in the log", errors.Count == 0, errors.Count + " " + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
        File.WriteAllText(Path.Combine(folder, role + ".txt"), string.Join("\n", log)); Application.Quit(fails == 0 ? 0 : 1);
    }
    // Why the room ended, as its manager put it: the manager is gone right after.
    protected static string RoomEnd { get; private set; }
    private void LateUpdate() { if (Manager != null && Manager.LastFailure != null) RoomEnd = Manager.LastFailure; }
    protected IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds; while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        Say("TIMEOUT waiting for " + what + (Manager != null ? " (" + Manager.LastFailure + ")" : ""));
    }
    protected static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }
    protected static IEnumerator Seconds(float s) { float until = Time.realtimeSinceStartup + s; while (Time.realtimeSinceStartup < until) yield return null; }

    protected void Hands()
    {
        PNReviewInput.Silence();
        if (Finger) { ui = FindAnyObjectByType<PNUiRuntime>(); ui.ShowMobileControls = true; screen = InputSystem.AddDevice<Touchscreen>(); }
        else { keyboard = InputSystem.AddDevice<Keyboard>(); mouse = InputSystem.AddDevice<Mouse>(); keyboard.MakeCurrent(); mouse.MakeCurrent(); }
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsInactive.Exclude)) foreach (var name in new[] { "pn-lobby-action", "pn-lobby-team" }) document.rootVisualElement.Q(name)?.RemoveFromHierarchy();
    }
    private void Touch(Vector2 at, UnityEngine.InputSystem.TouchPhase phase) => InputSystem.QueueStateEvent(screen, new TouchState { touchId = 7, phase = phase, position = at });
    private Vector2 On(string name) { var c = ui.HudRoot.Q(name).worldBound.center; float unit = Screen.width / ui.HudRoot.resolvedStyle.width; return new Vector2(c.x * unit, Screen.height - c.y * unit); }
    private bool InZone(Vector2 at) { float unit = Screen.width / ui.HudRoot.resolvedStyle.width; return ui.HudRoot.Q("mobile-move-zone").worldBound.Contains(new Vector2(at.x, Screen.height - at.y) / unit); }
    // What takes a finger that comes down there: the scene, or a part of the interface (the move zone walks, the quick bar chooses).
    private string Under(Vector2 at) { float unit = Screen.width / ui.HudRoot.resolvedStyle.width; var e = ui.HudRoot.panel.Pick(new Vector2(at.x, Screen.height - at.y) / unit); while (e != null && string.IsNullOrEmpty(e.name)) e = e.parent; return e == null ? "nothing" : e.name; }
    // A finger belongs to what it came down on: a sweep begins at its first place that lies on the scene and goes round from there. `point` puts the pointer on place i.
    protected int SweepStart(int count, Action<int> point)
    {
        if (!Finger) return 0;
        var under = new List<string>(); int start = -1; for (int i = 0; i < count; i++) { point(i); under.Add(Under(pointer)); if (start < 0 && under[i] == "mobile-scene") start = i; }
        Say("the sweep begins at place " + start + "; under the places: " + string.Join(" ", under)); return Mathf.Max(0, start);
    }
    private IEnumerator Tap(Vector2 at, float held) { Touch(at, UnityEngine.InputSystem.TouchPhase.Began); yield return Seconds(held); Touch(at, UnityEngine.InputSystem.TouchPhase.Ended); yield return Frames(3); }
    protected void Rat()
    {
        if (Finger) { if (left || touching) Touch(pointer, !touching ? UnityEngine.InputSystem.TouchPhase.Began : left ? UnityEngine.InputSystem.TouchPhase.Moved : UnityEngine.InputSystem.TouchPhase.Ended); touching = left; return; }
        var state = new MouseState { position = pointer }; if (left) state = state.WithButton(MouseButton.Left); if (right) state = state.WithButton(MouseButton.Right); InputSystem.QueueStateEvent(mouse, state);
    }
    protected void Keys(params Key[] keys) { if (!Finger) InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys)); }
    // Walks that way until told otherwise (zero = stands): W A S D, or a second finger in the move zone.
    private bool walking; private Vector2 walkFrom, walkTo;
    protected void Walk(Vector2 way)
    {
        if (!Finger) { var keys = new List<Key>(); if (way.x > .3f) keys.Add(Key.D); if (way.x < -.3f) keys.Add(Key.A); if (way.y > .3f) keys.Add(Key.W); if (way.y < -.3f) keys.Add(Key.S); Keys(keys.ToArray()); return; }
        void Second(Vector2 at, UnityEngine.InputSystem.TouchPhase phase) => InputSystem.QueueStateEvent(screen, new TouchState { touchId = 8, phase = phase, position = at });
        float unit = Screen.width / ui.HudRoot.resolvedStyle.width;
        if (way == Vector2.zero) { if (walking) Second(walkFrom, UnityEngine.InputSystem.TouchPhase.Ended); walking = false; return; }
        // The stick takes the place it is first touched at as its middle: the finger comes down in one frame and moves in a later one.
        if (!walking) { walkFrom = On("mobile-move-zone"); Second(walkFrom, UnityEngine.InputSystem.TouchPhase.Began); walking = true; walkTo = walkFrom + way.normalized * 60 * unit; StartCoroutine(Later()); return; }
        walkTo = walkFrom + way.normalized * 60 * unit; Second(walkTo, UnityEngine.InputSystem.TouchPhase.Moved);
        IEnumerator Later() { yield return Frames(3); if (walking) Second(walkTo, UnityEngine.InputSystem.TouchPhase.Moved); }
    }
    // One press of hand button `hand` (1 to 5): left, right, E, Q, V.
    protected IEnumerator Press(int hand, float held = .05f)
    {
        if (Finger)
        {
            if (hand == 1 && !InZone(pointer)) { yield return Tap(pointer, held); yield break; }
            if (hand == 1) yield return Tap(pointer, .04f);
            if (hand != 2) { yield return Tap(On("mobile-hand-" + hand), held); yield break; }
            // Pulled the way the pointer lies from the middle of the screen, where the body stands.
            var from = On("mobile-hand-2"); var way = (pointer - new Vector2(Screen.width, Screen.height) / 2f).normalized * 60f * Screen.width / ui.HudRoot.resolvedStyle.width;
            Touch(from, UnityEngine.InputSystem.TouchPhase.Began); yield return Frames(2); Touch(from + way, UnityEngine.InputSystem.TouchPhase.Moved); yield return Seconds(held); Touch(from + way, UnityEngine.InputSystem.TouchPhase.Ended); yield return Frames(3); yield break;
        }
        void Set(bool down) { if (hand == 1) { left = down; Rat(); } else if (hand == 2) { right = down; Rat(); } else if (down) Keys(hand == 3 ? Key.E : hand == 4 ? Key.Q : Key.V); else Keys(); }
        Set(true); yield return Seconds(held); Set(false); yield return Frames(2);
    }
    protected IEnumerator Slot(int digit)
    {
        if (Finger)
        {
            var name = "quick-" + (digit - 1); if (ui.HudRoot.Q(name).resolvedStyle.display == DisplayStyle.None) { yield return Tap(On("quick-page"), .04f); yield return Frames(2); }
            yield return Tap(On(name), .04f); yield break;
        }
        Keys(Key.Digit1 + (digit - 1)); yield return Frames(3); Keys(); yield return Frames(2);
    }

    protected static EveEntityLoader Body(EveWorldContext world, long owner) => EveRegistrySession.Context.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == owner && (world == null || ReferenceEquals(x.LoadContext.Identity.World, world)));
    // The Abilities of its character's own skills that a body has: all of them in a run, none in a sandbox.
    protected static string OwnAbilities(EveEntityLoader body)
    {
        if (body == null) return "no body";
        var has = body.GetComponent<PNAbilityManager>().Abilities; return lobbyAbilities.Count(x => has.Defines(x)) + " of " + lobbyAbilities.Count;
    }
    // Asked in the lobby, of the body that still plays by its character's skills.
    protected static void RememberAbilities(EveEntityLoader body) { lobbyAbilities.Clear(); if (body != null) lobbyAbilities.AddRange(body.GetComponent<PNAbilityManager>().Abilities.Definitions.Select(x => x.Id)); }
    private static readonly List<EveId> lobbyAbilities = new List<EveId>();
    protected static bool AllOwn(string count) { var p = count.Split(' '); return p.Length == 3 && p[0] == p[2] && p[0] != "0"; }
    protected static string Working(PNSandboxSkill hand) => hand == null ? "no sandbox body" : string.Join(",", hand.Slots.Where(hand.HasWork).Select(x => x.Path));
    protected static string State(PNSandboxSkill hand) => hand == null ? "no sandbox body" : "holds " + (hand.Hold?.Item.Path ?? "nothing") + ", in " + hand.Entered + " out " + hand.Exited + " " + hand.LastExit + ", work on " + Working(hand);

    protected EveWorldContext Copy() => EveRegistrySession.IsReady ? EveRegistrySession.Context.Worlds.Snapshot().FirstOrDefault(x => x.InstanceId == gridId) : null;
    protected IEnumerator Join()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        yield return Wait("the turn to join", () => Has(role == "late" ? "c1-lobby" : "host-lobby"), 240); PNGameFlow.StartRoguelite(PNFlowMode.Join, Address);
        bool In() => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && Manager != null && Manager.ClientInputReady;
        yield return Wait("lobby", In, 120); Verdict("in the lobby", In()); EveEntityLoader mine = null; yield return Wait("own body in the lobby", () => (mine = Body(null, EveRegistrySession.Context.LocalOwnerId ?? -1)) != null, 30); RememberAbilities(mine); Mark(role + "-lobby", PNPlayerProfileService.PlayerId);
        yield return Wait("grid", () => Has("grid"), 120); gridId = Guid.Parse(Read("grid")); yield return Wait("the world's copy", () => Manager.ClientWorldReady(gridId), 300); Verdict("the world's copy is ready", Manager.ClientWorldReady(gridId)); Mark(role + "-ready");
    }
    protected IEnumerator Bring(EveWorldContext world, long owner, string slot, string entry, Action<PNWorldTransferReceipt> done)
    {
        EveEntityLoader body = null; yield return Wait("the player of " + owner, () => (body = Body(null, owner)) != null, 60); if (body == null) yield break;
        PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            // A rebuilt body is told which character its owner picked, as a run does; without it the spawn point's own character is built and the old body's state does not fit.
            var picked = template == null ? null : new Dictionary<long, string> { { owner, body.LoadContext.Identity.CharacterId.ToString() } };
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body }, world, slot, entry, template, characters: picked));
            yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State != PNWorldTransferState.Completed) Say("transfer " + receipt.State + ": " + receipt.Error);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        yield return Wait("the body in the world", () => Body(world, owner) != null, 30); done(receipt);
    }

    // Errors of the whole run count, from before the first scene on.
    protected static void Listen()
        => Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition + " @ " + (stack ?? "").Split('\n').FirstOrDefault(x => x.Contains("PN"))); };
    protected static void Make<T>() where T : PNHandCoopScript { var go = new GameObject(typeof(T).Name); DontDestroyOnLoad(go); go.AddComponent<T>(); }
}
#endif
