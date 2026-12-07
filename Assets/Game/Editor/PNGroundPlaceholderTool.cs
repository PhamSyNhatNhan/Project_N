#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

// EN: Tools/Project N/Generate Ground Placeholders (Docs/GroundSurfacePlan.md 4.5): writes the placeholder surface pictures (PNGroundPlaceholderArt, fixed seeds) as PNG files into the base pack,
//     at the paths the base materials name (BaseContent/world/ground/*.png). The user approved the GS4 look and assigned the export on 2026-12-07. A file the recipe makes byte for byte is left alone.
// VI: Sinh ảnh tạm của bộ vật liệu gốc ra PNG trong BaseContent/world/ground (người dùng đã duyệt hình GS4 và giao xuất 2026-12-07).
public static class PNGroundPlaceholderTool
{
    public static string BaseContent => Path.Combine(Application.streamingAssetsPath, "BaseContent");

    [MenuItem("Tools/Project N/Generate Ground Placeholders")]
    public static void GenerateMenu()
    {
        int written = Generate(BaseContent);
        AssetDatabase.Refresh();
        Debug.Log("Ground placeholders: " + written + " pictures written under " + BaseContent + " (" + PNGroundPlaceholderArt.Base.Length + " recipes).");
    }

    // Writes every base recipe under `root` at its pack path (e.g. root/world/ground/grass.png). Returns how many files were written (unchanged files are skipped).
    public static int Generate(string root)
    {
        int written = 0;
        foreach (var recipe in PNGroundPlaceholderArt.Base)
        {
            var bytes = PNGroundPlaceholderArt.Render(recipe);
            var texture = new Texture2D(PNGroundPlaceholderArt.Size, PNGroundPlaceholderArt.Size, TextureFormat.RGBA32, false);
            try
            {
                texture.LoadRawTextureData(bytes); texture.Apply(false);
                var path = Path.Combine(root, recipe.Image.Replace('/', Path.DirectorySeparatorChar));
                var png = texture.EncodeToPNG();
                if (File.Exists(path) && SameBytes(File.ReadAllBytes(path), png)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, png); written++;
            }
            finally { Object.DestroyImmediate(texture); }
        }
        return written;
    }

    private static bool SameBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
#endif
