using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

// EN: Where the files that ship in StreamingAssets (BaseContent, GraphicsStates, and on a phone LookCuts: large pictures cut by the build) can be read as ordinary files. On a PC that is StreamingAssets itself. On Android it lies inside the APK, which
//     File and Directory cannot open, so the first call after an install or an update copies these folders beside the player's data, once; every later start finds the copy and reads nothing.
//     Runtime code asks for `Root`, never for Application.streamingAssetsPath.
// VI: Nơi đọc được các tệp đi kèm bản cài (BaseContent, GraphicsStates) như tệp thường. PC đọc thẳng StreamingAssets. Trên Android chúng nằm trong gói cài nên lần chạy đầu sau khi cài hoặc cập nhật
//     chép ra một lần cạnh dữ liệu người chơi; các lần sau dùng lại. Mã lúc chạy hỏi `Root`, không dùng Application.streamingAssetsPath.
public static class PNPackagedFiles
{
    private const string FolderName = "Packaged";
    public const string CutsFolder = "LookCuts";   // written by PNLookCutBuild, for phones only
    private static readonly string[] Folders = { "BaseContent/", "GraphicsStates/", CutsFolder + "/" };
#if UNITY_5_3_OR_NEWER
    private static string root;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { root = null; }

    public static string Root => root ?? (root = Prepare(Application.streamingAssetsPath, Application.persistentDataPath, Application.buildGUID));
#else
    public static string Root => Application.streamingAssetsPath;
#endif

    // `packaged` is a plain folder, or `jar:file://<archive>!/<folder>` on Android. `build` names the copy: another build never reads this one's files.
    public static string Prepare(string packaged, string dataDirectory, string build)
    {
        const string scheme = "jar:file://"; int cut = packaged.IndexOf("!/", StringComparison.Ordinal);
        if (!packaged.StartsWith(scheme, StringComparison.Ordinal) || cut < 0) return packaged;
        string archive = Uri.UnescapeDataString(packaged.Substring(scheme.Length, cut - scheme.Length)), inside = packaged.Substring(cut + 2).TrimEnd('/') + "/";
        string parent = Path.Combine(dataDirectory, FolderName), target = Path.Combine(parent, build + "-" + new FileInfo(archive).Length);
        if (Directory.Exists(target)) return target;
        // The copy gets its name only when it is whole, so a start that was cut short is done again.
        var clock = System.Diagnostics.Stopwatch.StartNew(); if (Directory.Exists(parent)) Directory.Delete(parent, true);
        string part = target + ".part"; int files = 0;
        using (var zip = ZipFile.OpenRead(archive))
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || !entry.FullName.StartsWith(inside, StringComparison.Ordinal)) continue;
                string name = entry.FullName.Substring(inside.Length); if (!Array.Exists(Folders, x => name.StartsWith(x, StringComparison.Ordinal))) continue;
                string file = Path.Combine(part, name); Directory.CreateDirectory(Path.GetDirectoryName(file)); entry.ExtractToFile(file, true); files++;
            }
        if (files == 0) throw new InvalidDataException("No packaged content in " + archive);
        Directory.Move(part, target);
#if UNITY_5_3_OR_NEWER
        Debug.Log("Packaged files copied: " + files + " files in " + clock.ElapsedMilliseconds + " ms");
#endif
        return target;
    }
}
