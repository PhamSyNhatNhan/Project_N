#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEngine;

// EN: Tools/Project N/Ground Frame Sheets (Docs/GroundSurfacePlan.md 5.4, GS6): the template sheet an artist draws `frames` on. For each visible base material it writes, into a chosen folder,
//     `<name>_template.png` (one cell per frame key: the shape's silhouette, red bars on exposed sides, green bars on joined sides, the cell's index), `<name>_frames.json` (the `frames` array, rects
//     top-left origin, ready for `look.drawn.frames`) and `<name>_legend.txt`. A mod artist uses the same layout for a mod material (PNGroundDrawnArt.Layout). Writes nothing into the base pack.
// VI: Sinh tờ mẫu cho họa sĩ vẽ frame của chế độ `drawn` (ảnh mẫu, JSON frames, chú giải) ra thư mục được chọn.
public static class PNGroundFrameSheetTool
{
    public const int PixelsPerMetre = 64;

    [MenuItem("Tools/Project N/Ground Frame Sheets")]
    public static void Menu()
    {
        string dir = EditorUtility.SaveFolderPanel("Ground frame sheets", "", "");
        if (string.IsNullOrEmpty(dir)) return;
        Debug.Log("Ground frame sheets: " + Write(dir, PixelsPerMetre, 0) + " sheets written under " + dir);
    }

    // Writes one sheet per visible base material; returns how many.
    public static int Write(string dir, int pixelsPerMetre, double margin)
    {
        Directory.CreateDirectory(dir);
        var documents = new PNGameContentSource(Path.Combine(Application.streamingAssetsPath, "BaseContent"), Path.Combine(Application.persistentDataPath, "NoProbeMods"), Array.Empty<string>()).ReadDocuments().ToArray();
        var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, documents, null, EveGameRuntime.TestContentOn);
        var registered = PNGroundValidation.RegisteredShapes(hub).ToList();
        int written = 0;
        foreach (var material in hub.Get<PNGroundDefinition>().Snapshot().Values.Where(x => x.Visible).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal))
        {
            var keys = PNGroundDrawnGeometry.RequiredKeys(material, registered);
            if (keys.Count == 0) continue;
            var sheet = PNGroundDrawnArt.Layout(keys, id => registered.FirstOrDefault(x => x.id == id).shape, pixelsPerMetre, margin);
            string name = material.Id.Namespace + "_" + material.Id.Path.Replace('/', '_').Replace('.', '_');
            SavePng(Path.Combine(dir, name + "_template.png"), PNGroundDrawnArt.Template(sheet), sheet.Width, sheet.Height);
            File.WriteAllText(Path.Combine(dir, name + "_frames.json"), sheet.Frames().ToString());
            File.WriteAllText(Path.Combine(dir, name + "_legend.txt"), sheet.Legend());
            written++;
        }
        return written;
    }

    public static void SavePng(string path, byte[] rgba, int width, int height)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
        try { texture.LoadRawTextureData(rgba); texture.Apply(false); File.WriteAllBytes(path, texture.EncodeToPNG()); }
        finally { UnityEngine.Object.DestroyImmediate(texture); }
    }
}
#endif
