#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

// EN: Play test from the map tool (Docs/GroundSurfacePlan.md 10.8). The open map (saved or not) is checked, written to `Library/PNGridMapEditor/playtest.json` (the map file itself
//     is never touched) and named for the content session (PNMapPlaytest); Play starts in the test arena's shell scene (`playModeStartScene`, so no open scene is changed or saved)
//     and that shell starts the play test world. "Play from here" (right click a cell) moves the player spawn of the copy to that cell. When Play ends the name and the start scene
//     are cleared and the tool still has the map (kept over the script reload like any reload).
// VI: Chơi thử từ công cụ: kiểm bản đồ, ghi bản tạm vào Library (không đụng file gốc), báo tên cho phiên nội dung; Play bắt đầu ở cảnh vỏ đấu trường (không đổi/lưu cảnh đang mở),
//     cảnh vỏ dựng world chơi thử. "Chơi từ đây" dời điểm xuất phát của bản tạm tới ô đó. Hết Play thì xoá tên và cảnh khởi đầu.
public sealed partial class PNGridMapEditorWindow
{
    private Button playButton;
    private bool rightClick; private Vector2 rightAt;
    public const string PlaytestShell = "Assets/Game/Scenes/Test/ErMode/ErMode.unity";

    private static string PlaytestPath() => Path.GetFullPath(Path.Combine("Library", "PNGridMapEditor", "playtest.json"));

    // The menu of a right-clicked cell.
    private void CellMenu(int x, int z)
    {
        var menu = new GenericMenu();
        if (Doc != null && !EditorApplication.isPlayingOrWillChangePlaymode) menu.AddItem(new GUIContent("Play from here"), false, () => StartPlaytest(x, z));
        else menu.AddDisabledItem(new GUIContent("Play from here"));
        AddCellMenuItems(menu, x, z);
        menu.ShowAsContext();
    }
    partial void AddCellMenuItems(GenericMenu menu, int x, int z);

    // x < 0: from the map's own player spawn.
    public bool StartPlaytest(int x, int z)
    {
        if (Doc == null) { Status = "Open or make a map first."; RefreshUi(); return false; }
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Status = "Stop the current play first."; RefreshUi(); return false; }
        // The arena shell starts a world that is test content.
        if (!EveGameRuntime.EditorLoadsTestContent) { Status = "Play test: turn on Tools/Project N/Test Content/Load In Play first."; RefreshUi(); return false; }
        bool fromHere = x >= 0;
        if (fromHere && (!Doc.Data.InBounds(x, z) || Doc.Data.IsSolid(x, z))) { Status = "Cell (" + x + "," + z + ") is a wall: choose a cell to stand on."; RefreshUi(); return false; }
        Validate();
        var errors = Issues.Where(i => i.Level == PNMapIssueLevel.Error && !(fromHere && i.Code == "no-player-spawn")).ToList();
        if (errors.Count > 0) { Status = "Play test: fix " + errors.Count + " error(s) first."; OpenMapDialog(false); RefreshUi(); return false; }
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(PlaytestShell) == null) { Status = "The play test shell scene " + PlaytestShell + " is missing."; RefreshUi(); return false; }
        try
        {
            var snapshot = Doc.ToSnapshot();
            if (fromHere)
            {
                var meta = Doc.Meta.Clone();
                var spawn = meta.Spawns.FirstOrDefault(s => s.Kind == PNGridMapMeta.PlayerKind && s.Name == PNGridWorldProvider.PlayerSpawnEntry)
                    ?? meta.Spawns.FirstOrDefault(s => s.Kind == PNGridMapMeta.PlayerKind);
                if (spawn == null) meta.Spawns.Add(spawn = new PNMapSpawn { Name = PNGridWorldProvider.PlayerSpawnEntry, Kind = PNGridMapMeta.PlayerKind });
                spawn.X = x; spawn.Z = z;
                snapshot = PNGridWorldSnapshot.Build(Doc.Data, Doc.Descriptor, snapshot.Placed, null, meta);
            }
            var path = PlaytestPath(); Directory.CreateDirectory(Path.GetDirectoryName(path));
            PNGridMaps.WriteFile(path, snapshot);
            PNGridMapPlaytestHook.Begin(path);
            Status = "Play test" + (fromHere ? " from (" + x + "," + z + ")" : "") + ": starting Play in the arena shell with this map.";
            RefreshUi();
            return true;
        }
        catch (Exception error) { PNGridMapPlaytestHook.End(); Status = "Play test: " + error.Message; Debug.LogException(error); RefreshUi(); return false; }
    }
}

// Clears the play test when Play ends (also when the map tool is closed meanwhile).
[InitializeOnLoad]
public static class PNGridMapPlaytestHook
{
    private const string StartSceneKey = "ProjectN.MapPlaytest.StartScene";
    static PNGridMapPlaytestHook()
    {
        EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.EnteredEditMode) End(); };
        // A play test left over (Unity closed during Play): nothing should start it again.
        if (!EditorApplication.isPlayingOrWillChangePlaymode && PNMapPlaytest.File != null) EditorApplication.delayCall += End;
    }

    public static void Begin(string path)
    {
        PNMapPlaytest.File = path;
        SessionState.SetString(StartSceneKey, EditorSceneManager.playModeStartScene == null ? "" : AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
        SessionState.SetBool(StartSceneKey + ".Set", true);
        EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(PNGridMapEditorWindow.PlaytestShell);
        EditorApplication.EnterPlaymode();
    }

    public static void End()
    {
        PNMapPlaytest.File = null;
        if (!SessionState.GetBool(StartSceneKey + ".Set", false)) return;
        var before = SessionState.GetString(StartSceneKey, "");
        EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(before) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(before);
        SessionState.EraseBool(StartSceneKey + ".Set"); SessionState.EraseString(StartSceneKey);
    }
}
#endif
