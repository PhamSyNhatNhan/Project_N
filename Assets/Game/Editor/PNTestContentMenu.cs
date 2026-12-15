#if UNITY_EDITOR
using UnityEditor;

// EN: The Editor's two test content switches (Docs/ContentStagePlan.md 2.1 and 3.4). "Load" off plays with the content of a released game; "Offer" on also shows test entries in the game's lists.
//     Both apply from the next Play. Tools (the map editor) and checks always load the test content and are not affected.
// VI: Hai công tắc nội dung thử của Editor. Tắt "Load" thì chơi với nội dung như bản phát hành; bật "Offer" thì danh sách trong game chào cả đồ thử. Có tác dụng từ lần Play sau;
//     công cụ và bài kiểm luôn nạp đồ thử nên không bị ảnh hưởng.
public static class PNTestContentMenu
{
    private const string Load = "Tools/Project N/Test Content/Load In Play", Offer = "Tools/Project N/Test Content/Offer In Game Lists";

    [MenuItem(Load, priority = 20)]
    private static void ToggleLoad() => EveGameRuntime.EditorLoadsTestContent = !EveGameRuntime.EditorLoadsTestContent;
    [MenuItem(Load, true)]
    private static bool ShowLoad() { Menu.SetChecked(Load, EveGameRuntime.EditorLoadsTestContent); return !EditorApplication.isPlayingOrWillChangePlaymode; }

    [MenuItem(Offer, priority = 21)]
    private static void ToggleOffer() => EveGameRuntime.EditorListsTestContent = !EveGameRuntime.EditorListsTestContent;
    [MenuItem(Offer, true)]
    private static bool ShowOffer() { Menu.SetChecked(Offer, EveGameRuntime.EditorListsTestContent); return !EditorApplication.isPlayingOrWillChangePlaymode && EveGameRuntime.EditorLoadsTestContent; }
}
#endif
