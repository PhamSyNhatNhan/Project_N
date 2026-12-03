#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Wires the menu screens to the game (Docs/ModeMenuPlan.md): the Hall flow (mode -> setup -> [rooms] -> character -> start through
//     PNGameFlow) and the lobby's character change. It is the only place that knows the order of the screens and talks to the profile.
//     The menu closes before the game starts, so the scene change never runs under a held input lock.
// VI: Nối các màn menu với game: luồng ở Hall (chế độ -> thiết lập -> [phòng] -> nhân vật -> bắt đầu) và đổi nhân vật trong sảnh.
internal sealed class PNMenuController
{
    private readonly PNUiRuntime owner;
    public PNMenuController(PNUiRuntime owner) { this.owner = owner; }

    private PNMenuFlow Flow => owner.MenuFlow;
    private static IPNLobbyDriver Driver => PNGameBootstrap.LobbyDriver;
    private static bool Mobile => PNMobilePlatform.IsMobile(PNMobilePlatform.UsesSimulatedScreen);

    public bool IsOpen => Flow != null && Flow.IsOpen;

    // Opens the whole flow from the Hall.
    public bool OpenHall()
    {
        if (Flow == null || Flow.IsOpen || !EveRegistrySession.IsReady) return false;
        var modes = PNModeCatalog.Listed(EveRegistrySession.Current, Mobile);
        if (modes.Count == 0) return false;
        return Flow.Open(new PNModeScreen(modes, PickMode));
    }

    // Opens straight on the character screen to change the character (the lobby); back / close just closes it.
    public bool OpenCharacterChange()
    {
        if (Flow == null || Flow.IsOpen || !EveRegistrySession.IsReady) return false;
        return Flow.Open(CharacterScreen(entry =>
        {
            PNPlayerProfileService.SetLastCharacter(entry.Id);
            Driver?.SetCharacter(entry.Id);
            Flow.Close();
        }));
    }

    // Opens the character screen from the Hall. Temporary, for quick tests: Continue keeps the pick as the profile's last character and reloads
    // the Hall, which spawns it. Later the Hall has its own character and this Continue goes away.
    public bool OpenHallCharacter()
    {
        if (Flow == null || Flow.IsOpen || !EveRegistrySession.IsReady) return false;
        return Flow.Open(CharacterScreen(entry =>
        {
            PNPlayerProfileService.SetLastCharacter(entry.Id);
            var flow = Flow;
            Action begin = null;
            // The reload ends the current session, so like Launch it starts on the next frame after the flow closed.
            begin = () => { flow.Closed -= begin; owner.StartCoroutine(ReturnNextFrame()); };
            flow.Closed += begin;
            flow.Close();
        }));
    }

    private static System.Collections.IEnumerator ReturnNextFrame()
    {
        yield return null;
        PNGameFlow.ReturnToHall();
    }

    private void PickMode(PNListedMode mode) => Flow.Push(new PNSetupScreen(mode, StartChosen));

    private void StartChosen(PNListedMode mode, PNModeStartOption start)
    {
        if (start.Start == PNModeStart.Join)
        {
            var a = mode.Listing.AccentRgb;
            Flow.Push(new PNRoomScreen(Driver, new Color(a[0] / 255f, a[1] / 255f, a[2] / 255f, 1f), address => Flow.Push(CharacterScreen(entry => Launch(mode, start.Start, address, entry, null)))));
            return;
        }
        if (mode.Id.ToString() == RogueliteMode) { BeginRoguelite(mode, start); return; }
        Flow.Push(CharacterScreen(entry => Launch(mode, start.Start, null, entry, null)));
    }

    // ---- the roguelite: a saved run first, else the map (Docs/RunSavePlan.md 4, 5.8) ----
    private const string RogueliteMode = "project_n:roguelite";
    private static Color TintOf(PNListedMode mode) { var a = mode.Listing.AccentRgb; return new Color(a[0] / 255f, a[1] / 255f, a[2] / 255f, 1f); }

    private void BeginRoguelite(PNListedMode mode, PNModeStartOption start)
    {
        var tint = TintOf(mode);
        var load = PNRunSaveService.Peek();
        if (load.Save != null)
        {
            var save = load.Save;
            var problem = PNRunSaveService.Check(save, EveRegistrySession.Current);
            Flow.Push(new PNResumeScreen(problem, tint, () => ContinueSaved(mode, start, save), () => SumUp(save)));
            return;
        }
        ChooseMap(mode, start, tint);
    }

    private void ChooseMap(PNListedMode mode, PNModeStartOption start, Color tint)
    {
        var runs = EveRegistrySession.Current.RogueliteRuns().Snapshot().Values.Where(x => !x.Hidden).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
        if (runs.Count == 0) { Debug.LogWarning("There is no map to play."); return; }
        Flow.Push(new PNRunMapScreen(runs, PNPlayerProfileService.LastRun, tint, run =>
        {
            PNPlayerProfileService.SetLastRun(run.Id.ToString());
            Flow.Push(CharacterScreen(entry => Launch(mode, start.Start, null, entry, PNRunRequest.New(run.Id))));
        }));
    }

    // Continue: the people are the saved seats, so there is no character to pick; the profile's last character is set to the seat's so the lobby shows it.
    private void ContinueSaved(PNListedMode mode, PNModeStartOption start, PNRunSave save)
    {
        PNPlayerProfileService.SetLastCharacter(PNRunSaveService.SeatOf(save, PNPlayerProfileService.PlayerId).Character.ToString());
        Launch(mode, start.Start, null, null, PNRunRequest.Continue(save));
    }

    // Sum up now: the saved run ends as it stands, its summary is shown (the end screen, in the Hall) and the slot is free.
    private void SumUp(PNRunSave save)
    {
        PNRunSaveService.Delete();
        Flow.Close();
        PNRunSummary.ShowRetired(save);
    }

    private PNCharacterScreen CharacterScreen(Action<PNPlayableEntry> onContinue)
    {
        var profile = PNPlayerProfileService.Current;
        var entries = PNPlayableCatalog.Playable(EveRegistrySession.Current.Characters.Snapshot().Values, profile, PNPlayerProfileService.AllowForbidden);
        return new PNCharacterScreen(entries, profile.LastCharacter, EveRegistrySession.Current, onContinue);
    }

    private void Launch(PNListedMode mode, PNModeStart start, string address, PNPlayableEntry entry, PNRunRequest run)
    {
        if (entry != null) PNPlayerProfileService.SetLastCharacter(entry.Id);
        PNGameFlow.NextRun = run;
        PNGameFlow.PrepareStart(mode.Id.ToString(), start == PNModeStart.Offline);
        var role = start == PNModeStart.Offline ? PNFlowMode.Offline : start == PNModeStart.Host ? PNFlowMode.Host : PNFlowMode.Join;
        var flow = Flow;
        Action begin = null;
        // The game start ends the current session synchronously (it unbinds this UI), so it must not run inside the flow's own Tick:
        // start it on the next frame, from a coroutine of the UI runtime (which outlives the session).
        begin = () => { flow.Closed -= begin; owner.StartCoroutine(StartNextFrame(mode.Id.ToString(), role, address)); };
        flow.Closed += begin;
        flow.Close();
    }

    private static System.Collections.IEnumerator StartNextFrame(string modeId, PNFlowMode role, string address)
    {
        yield return null;
        PNGameFlow.StartMode(modeId, role, address);
    }
}
#endif
