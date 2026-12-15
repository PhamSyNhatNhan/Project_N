#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

// EN: The content people play, built in the Editor before every Player build (Docs/ContentStagePlan.md 2.4, layer 2): the game's modules and base pack with test content OFF. Released content
//     that needs a test entry fails here and stops the build. A release Player also refuses a scene whose entry marker names a world that exists only as test content (the arena shell ErMode).
// VI: Dựng thử nội dung người chơi sẽ dùng trước mỗi lần build, với đồ thử TẮT. Đồ thật cần tới đồ thử thì lỗi và dừng build. Bản phát hành cũng từ chối cảnh mà điểm vào gọi một
//     thế giới chỉ có ở đồ thử (cảnh vỏ ErMode).
public sealed class PNReleaseContentCheck : IPreprocessBuildWithReport, IProcessSceneWithReport
{
    public const string TestScenes = "Assets/Game/Scenes/Test/";
    private static EveRegistryHub release;
    public int callbackOrder => -1000;

    public static EveRegistryHub BuildRelease()
    {
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "NoReleaseMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        return new EveContentBootstrap().Build(EveGameRuntime.GameModules(), documents, null, EveGameRuntime.TestContentOff);
    }

    [MenuItem("Tools/Project N/Check Release Content")]
    private static void Check()
    {
        var hub = BuildRelease();
        Debug.Log("Release content builds: " + hub.Snapshot().Values.Sum(x => x.Definitions.Count()) + " entries, no test content needed.");
    }

    public void OnPreprocessBuild(BuildReport report)
    {
        try { release = BuildRelease(); }
        catch (Exception error) { throw new BuildFailedException("The release content does not build without test content: " + error.Message); }
    }

    // Also runs when a scene enters Play (no report): nothing to check there.
    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null || (report.summary.options & BuildOptions.Development) != 0) return;
        foreach (var marker in scene.GetRootGameObjects().SelectMany(x => x.GetComponentsInChildren<PNEntrySceneMarker>(true)))
        {
            if (string.IsNullOrWhiteSpace(marker.WorldDefinition)) continue;
            if (!(release ?? (release = BuildRelease())).Get<PNWorldDefinition>().TryGet(EveId.Parse(marker.WorldDefinition), out _))
                throw new BuildFailedException("Scene " + scene.path + " starts the world " + marker.WorldDefinition + ", which is not in a release build. Leave the scene out, or make a development build.");
        }
    }

    // The Build window: a release build leaves the test scenes out by itself. Build scripts name their own scenes.
    [InitializeOnLoadMethod]
    private static void KeepTestScenesOut() => BuildPlayerWindow.RegisterBuildPlayerHandler(options =>
    {
        if ((options.options & BuildOptions.Development) == 0) options.scenes = options.scenes.Where(x => !x.StartsWith(TestScenes, StringComparison.Ordinal)).ToArray();
        BuildPlayerWindow.DefaultBuildMethods.BuildPlayer(options);
    });
}
#endif
