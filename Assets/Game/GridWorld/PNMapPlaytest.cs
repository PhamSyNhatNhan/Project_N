#if UNITY_EDITOR
using System.IO;
using EveEngine;

// EN: Play test of the map open in the map tool (Docs/GroundSurfacePlan.md 10.8), editor only. The tool writes the map (saved or not) to a temporary file and names it in the
//     editor session; while that name is set, the content session registers the file (in its own map registry) as the map `editor:map_playtest` and the world `project_n:map_playtest` (the same provider and
//     policy as the test arena), and the entry shell starts that world instead of the one its marker names. The tool clears the name when Play ends. Nothing is exported: a Player
//     build never compiles this file. The world goes through the ordinary world path, so the host plays it alone or friends join it like any world (their content must match).
// VI: Chơi thử bản đồ đang mở trong công cụ, chỉ trong trình biên tập: công cụ ghi bản tạm và đặt tên file vào phiên trình biên tập; khi tên còn đó, phiên nội dung đăng ký file thành map
//     `editor:map_playtest` và world `project_n:map_playtest` (cùng provider/chính sách với đấu trường thử), cảnh vỏ khởi động world này thay cho world của marker. Hết Play thì công cụ xoá tên.
public static class PNMapPlaytest
{
    public const string SessionKey = "ProjectN.MapPlaytest.File", MapId = "editor:map_playtest";
    public static readonly EveId WorldId = EveId.Parse("project_n:map_playtest");

    // The temporary map file of the play test, or null when no play test was asked for.
    public static string File
    {
        get { var path = UnityEditor.SessionState.GetString(SessionKey, ""); return string.IsNullOrEmpty(path) || !System.IO.File.Exists(path) ? null : path; }
        set { if (string.IsNullOrEmpty(value)) UnityEditor.SessionState.EraseString(SessionKey); else UnityEditor.SessionState.SetString(SessionKey, value); }
    }

    // The world the entry shell starts instead of its marker's, or null.
    public static string WorldOverride => File != null && UnityEngine.Application.isPlaying ? WorldId.ToString() : null;

    // From PNGameplayContentModule: the map and its world, while a play test is asked for.
    public static void Register(EveRegistryHub hub, EveRegistry<PNWorldDefinition> worlds, PNCameraViewLayer view)
    {
        var path = File; if (path == null || !UnityEngine.Application.isPlaying) return;
        var snapshot = PNGridMaps.ReadFile(path);
        hub.GridMaps().Register(PNGridMapDefinition.File(MapId, snapshot));   // PL9a: into this session's registry; the next session starts empty, nothing to remove
        var shape = snapshot.Descriptor;
        var descriptor = new PNGridWorldDescriptor(shape.Width, shape.Depth, shape.CellSize, MapId, shape.Seed);
        worlds.Register(new PNWorldDefinition(WorldId, PNWorldDefinition.HashContent(WorldId + "/" + new FileInfo(path).Length + "/" + System.IO.File.GetLastWriteTimeUtc(path).Ticks), typeof(PNGridWorldProvider), () => new PNGridWorldProvider(descriptor),
            new PNWorldPolicy(PNEmptyWorldPolicy.Continue, null, null, null, default(EveId), new[] { PNGridIds.GridWorldFeature, PNRunFeatures.RunWorld }), view));
    }
}
#endif
