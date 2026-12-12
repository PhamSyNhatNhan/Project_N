using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using Mirror;
using ProjectN.Coop;
using UnityEngine;

// EN: A real Player review of the test_star room (Docs/PlaceablePlan.md PL11, 10.22). Active only with `--pn-teststar-review=<folder> --pn-auto-start=hall`; windowed. The host goes into the world
//     `project_n:map_test_star_room`, checks that the scattered stones are in the world and drawn, that the petal zone is known and draws pieces, and saves frames from a camera of its own (wide, a stone
//     close up twice a moment apart to see it bob, the petals over the floor). The frames are what the plan asks to look at; nothing here judges the picture.
// VI: Kiểm phòng test_star trong Player thật: đá rải có trong thế giới và được vẽ, vùng cánh hoa có mảnh, và chụp khung hình.
public sealed class PNTestStarPlayReview : MonoBehaviour
{
    private string folder;
    private int passes, fails;
    private readonly List<string> log = new List<string>();
    private static readonly List<string> errors = new List<string>();
    private static PNGameSession Game => PNGameBootstrap.Runtime.GetComponent<PNGameSession>();
    private static string Arg(string prefix) => Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?.Substring(prefix.Length);
    private void Say(string text) { log.Add(text); Debug.Log("TestStarReview " + text); }
    private void Verdict(string name, bool ok, string detail = null) { if (ok) passes++; else fails++; Say((ok ? "PASS " : "FAIL ") + name + (detail != null ? "  [" + detail + "]" : "")); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Early()
    {
        if (Arg("--pn-teststar-review=") == null) return;
        Application.logMessageReceived += (condition, stack, type) => { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) lock (errors) errors.Add(type + ": " + condition); };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (Arg("--pn-teststar-review=") == null) return;
        var go = new GameObject("PNTestStarPlayReview"); DontDestroyOnLoad(go); go.AddComponent<PNTestStarPlayReview>();
    }

    private IEnumerator Start()
    {
        folder = Arg("--pn-teststar-review="); Directory.CreateDirectory(folder); Application.runInBackground = true;
        PNPlayerProfileService.Load(new PNProfileStore(Path.Combine(folder, "profile")));
        var stack = new Stack<IEnumerator>(); stack.Push(Run());
        while (stack.Count > 0)
        {
            var top = stack.Peek(); bool more;
            try { more = top.MoveNext(); } catch (Exception error) { Say("FAIL exception " + error); fails++; break; }
            if (!more) { stack.Pop(); continue; }
            if (top.Current is IEnumerator inner) stack.Push(inner); else yield return top.Current;
        }
        lock (errors) Verdict("no Error or Exception entries in the whole log", errors.Count == 0, errors.Count + " first=" + string.Join(" || ", errors.Take(3).Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        Say((fails == 0 ? "RESULT PASS " : "RESULT FAIL ") + passes + " passed, " + fails + " failed");
        File.WriteAllText(Path.Combine(folder, "result.txt"), string.Join("\n", log));
        Application.Quit(fails == 0 ? 0 : 1);
    }

    private IEnumerator Wait(string what, Func<bool> condition, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until) { if (condition()) yield break; yield return null; }
        Say("TIMEOUT waiting for " + what);
    }

    private IEnumerator Shot(Camera camera, string name)
    {
        yield return new WaitForSeconds(.3f); yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, name + ".png"));
        yield return new WaitForSeconds(.5f);
    }

    private IEnumerator Run()
    {
        yield return Wait("hall", () => PNGameFlow.Phase == PNFlowPhase.Hall && !PNGameFlow.Busy && EveRegistrySession.IsReady, 120);
        PNGameFlow.StartRoguelite(PNFlowMode.Host);
        var manager = (PNNetworkManager)null;
        yield return Wait("lobby", () => PNGameFlow.Phase == PNFlowPhase.Lobby && !PNGameFlow.Busy && EveRegistrySession.IsReady && (manager = NetworkManager.singleton as PNNetworkManager) != null && manager.IsPlaying, 120);
        if (manager == null) { Verdict("the host is up", false); yield break; }

        var worldId = EveId.Parse(PNRoomMaps.TestStarWorldId);
        var grid = manager.Worlds.Create(worldId);
        yield return Wait("grid ready", () => grid.State == EveWorldState.Ready, 60);
        Verdict("the test_star world is ready", grid.State == EveWorldState.Ready, grid.State.ToString());
        var session = EveRegistrySession.Context;
        EveEntityLoader body = null;
        yield return Wait("lobby body", () => (body = session.Entities.Snapshot().FirstOrDefault(x => x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == 0)) != null, 60);
        if (body == null) { Verdict("the host has a body", false); yield break; }
        var entry = manager.Worlds.Get(grid).Slots[0].Roots[0].GetComponentsInChildren<PNPlayerSpawnPoint>(true).Single(x => x.SpawnEntry == PNGridWorldProvider.PlayerSpawnEntry);
        entry.Character = body.LoadContext.Identity.CharacterId.IsValid ? body.LoadContext.Identity.CharacterId.ToString() : body.GetComponent<PNStat>().CharacterId.ToString();
        entry.Prefab = body.GetComponent<PNFactoryEntity>()?.Prototype;
        PNWorldTransferReceipt receipt = null;
        foreach (var template in new[] { null, PNRunDirector.PlayerRole })
        {
            receipt = Game.Transfers.Request(new PNWorldTransferRequest(Guid.NewGuid(), new[] { body }, grid, "main", PNGridWorldProvider.PlayerSpawnEntry, template));
            yield return Wait("transfer", () => receipt.IsTerminal && !receipt.CleanupPending, 120);
            if (receipt.State == PNWorldTransferState.Completed || receipt.Error == null || !receipt.Error.ToString().Contains("explicit replacement")) break;
        }
        Verdict("the player is in the test_star world", receipt.State == PNWorldTransferState.Completed, receipt.State + " " + receipt.Error);
        yield return new WaitForSeconds(3f);

        var controller = PNGridWorldController.Find(grid);
        var data = controller.Data;
        var stones = data.AllDecor.Where(d => d.Definition == "project_n:placeable_test_star_stone").ToList();
        Verdict("the scattered stones are in the world", stones.Count > 10, stones.Count.ToString());
                Verdict("none lies on the floor of the room (12..36 m)", stones.All(d => { double mx = PNPlacementFine.Metres(d.Px), mz = PNPlacementFine.Metres(d.Pz); return !(mx > 12 && mx < 36 && mz > 12 && mz < 36); }));
        Verdict("the world carries the map's steps result as decor only (no extra things)", controller.Placements.All.Count() == 7, controller.Placements.All.Count().ToString());
        Verdict("the stones are drawn", controller.Looks != null && controller.Looks.DecorDrawn >= 1, controller.Looks?.DecorDrawn.ToString());
        Verdict("the petal zone is known", controller.Ambience != null && controller.Ambience.ZonesKnown == 1, controller.Ambience?.ZonesKnown.ToString());

        // a camera of our own, like the game's (the 3D renderer), over the room
        float size = data.CellSize; var origin = controller.Host.transform.position;
        Vector3 Cell(double x, double z) => origin + new Vector3((float)x, 0, (float)z);   // metres from the world's corner
        var cameraObject = new GameObject("Test Star Review Camera");
        var camera = cameraObject.AddComponent<Camera>(); camera.fieldOfView = 30; camera.nearClipPlane = .3f; camera.farClipPlane = 300; camera.depth = 500;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.05f, .05f, .08f);
        cameraObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>().SetRenderer(1);
        void Aim(Vector3 centre, float pitch, float distance) { cameraObject.transform.rotation = Quaternion.Euler(pitch, 0, 0); cameraObject.transform.position = centre - cameraObject.transform.forward * distance; }

        Aim(Cell(24, 24), 55, 70); yield return Shot(camera, "teststar_wide");
        Verdict("the petals are drawn over the floor", controller.Ambience != null && controller.Ambience.PiecesDrawn > 0, controller.Ambience?.PiecesDrawn + " pieces, " + controller.Ambience?.ZonesShown + " zones shown");
        Aim(Cell(24, 24), 50, 18); yield return Shot(camera, "teststar_petals");
        if (stones.Count > 0)
        {
            var s = stones[0]; double sx = PNPlacementFine.Metres(s.Px), sz = PNPlacementFine.Metres(s.Pz);
            Aim(Cell(sx, sz) + new Vector3(0, .6f, 0), 25, 6); yield return Shot(camera, "teststar_stone_a");
            yield return new WaitForSeconds(1.0f); yield return Shot(camera, "teststar_stone_b");
        }
        Destroy(cameraObject);
    }
}
