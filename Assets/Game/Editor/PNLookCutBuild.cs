#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

// EN: A build for a phone brings the large pictures of its placeables cut already (PNLookCut; Docs/PlaceablePagesPlan.md PP4): cutting a 16 m building takes a phone seconds, and with no mods there (project rule) every
//     picture is known when the game is built. The files go into StreamingAssets/LookCuts of the BUILD, never of the project; PNPackagedFiles copies them out of the APK with the rest and PNPlaceableLookReader opens
//     them before its own folder. Kept in Library/PNLookCuts between builds, so only a new or changed picture is cut again. A PC build has none: a PC cuts by itself, as it must for mods.
// VI: Dựng bản cho điện thoại thì cắt sẵn ảnh to của vật đặt và gửi kèm trong bản dựng (không ghi vào dự án). PC tự cắt lúc chạy vì còn có mod.
public sealed class PNLookCutBuild : BuildPlayerProcessor
{
    public static string Folder => Path.GetFullPath("Library/PNLookCuts");
    public override int callbackOrder => 0;

    public override void PrepareForBuild(BuildPlayerContext context)
    {
        var options = context.BuildPlayerOptions; if (options.target != BuildTarget.Android && options.target != BuildTarget.iOS) return;
        bool test = (options.options & BuildOptions.Development) != 0; int count = Cut(Pictures(test), Folder);
        Debug.Log("Pictures of placeables cut for the build: " + count + " (" + (count == 0 ? 0 : new DirectoryInfo(Folder).GetFiles("*.cut").Sum(x => x.Length) / 1024) + " KB)");
        if (count > 0) context.AddAdditionalPathToStreamingAssets(Folder, PNPackagedFiles.CutsFolder);
    }

    // The files of every picture a placeable of the base content shows (a phone has no other pack); `test`: with the test content, which a development build can turn on.
    public static IEnumerable<string> Pictures(bool test)
    {
        string root = Path.Combine(Application.streamingAssetsPath, "BaseContent");
        var documents = new PNGameContentSource(root, Path.Combine(Application.persistentDataPath, "NoReleaseMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(EveGameRuntime.GameModules(), documents, null, test ? EveGameRuntime.TestContentOn : EveGameRuntime.TestContentOff);
        return PNPlaceableLooks.Definitions(hub).SelectMany(x => x.Settings.Look.AllPictures()).Where(x => x.Pack == EveGameRuntime.ContentNamespace).Select(x => Path.GetFullPath(Path.Combine(root, x.Path))).Distinct().ToArray();
    }

    // Leaves exactly the cut copies of the large ones of `pictures` in `folder`; how many there are. A picture that cannot be read is left out with a warning: the game says so too and shows the marker.
    public static int Cut(IEnumerable<string> pictures, string folder)
    {
        Directory.CreateDirectory(folder); var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var cache = new PNLookCutCache(folder, long.MaxValue / 2);
        foreach (string file in pictures)
            try
            {
                int side; using (var png = new PNPng(file)) side = Math.Max(png.Width, png.Height); if (side <= PNPlaceableLookReader.LargeSide) continue;
                cache.Open(file).Dispose(); wanted.Add(PNLookCutCache.NameOf(file));
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException) { Debug.LogWarning("The picture " + file + " cannot be cut for the build: " + error.Message); }
        foreach (string old in Directory.GetFiles(folder, "*.cut").Concat(Directory.GetFiles(folder, "*.tmp"))) if (!wanted.Contains(Path.GetFileName(old))) File.Delete(old);
        return wanted.Count;
    }
}
#endif
