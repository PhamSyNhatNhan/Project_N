#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

// EN: Tools/Project N/Generate Placeable Placeholders (Docs/PlaceablePlan.md 6, PL4): writes the placeholder pictures (PNPlaceablePlaceholderArt) as PNG files into a folder the user picks.
//     It never writes into BaseContent by itself: exporting into the game waits for the user's approval of the look (the GS4 rule).
// VI: Ghi ảnh tạm của vật đặt ra PNG vào thư mục người dùng chọn; không tự ghi vào BaseContent.
public static class PNPlaceablePlaceholderTool
{
    [MenuItem("Tools/Project N/Generate Placeable Placeholders")]
    public static void GenerateMenu()
    {
        var folder = EditorUtility.OpenFolderPanel("Folder for the placeable placeholders", Application.dataPath + "/..", "");
        if (string.IsNullOrEmpty(folder)) return;
        int written = PNPlaceablePlaceholderArt.WriteAll(folder, t => t.EncodeToPNG());
        AssetDatabase.Refresh();
        Debug.Log("Placeable placeholders: " + written + " pictures written under " + folder + "/things.");
    }
}
#endif
