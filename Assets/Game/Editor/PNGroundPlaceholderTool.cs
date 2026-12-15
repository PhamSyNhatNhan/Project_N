#if UNITY_EDITOR
using System.IO;
using System.Linq;
using EveEngine;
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
        return written + GenerateDrawn(root);
    }

    // GS6 drawn materials (approved draft, exported 2026-12-07): the flagstone frame atlas (shapes square + diag_*, three copies of the plain square, the layout PNGroundDrawnArt.Layout gives
    // their required keys, so the `frames` list in grounds.json matches DrawnFlagstoneFrames()) and the meadow stroke pictures.
    public const int DrawnPixelsPerMetre = 64;
    public const double MeadowStrokeWidth = .5, MeadowStrokeTile = 4;

    public static PNGroundDrawnArt.Sheet FlagstoneSheet()
    {
        var keys = new System.Collections.Generic.List<(string, int, int)>();
        var registered = PNGroundValidation.RegisteredShapes(BaseHub()).ToList();
        var probe = PNGroundDefinition.Parse(EveId.Parse("project_n:flagstone_probe"), new Newtonsoft.Json.Linq.JObject
        {
            ["terrain"] = "project_n:land", ["mapColor"] = "#909088", ["shapes"] = new Newtonsoft.Json.Linq.JArray("project_n:shape.square", "project_n:shape.diag_*"),
            ["look"] = new Newtonsoft.Json.Linq.JObject { ["mode"] = "drawn", ["surfaces"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["image"] = "world/ground/stone.png", ["weight"] = 1 }),
                ["drawn"] = new Newtonsoft.Json.Linq.JObject { ["kind"] = "frames", ["atlas"] = "world/ground/flagstone_atlas.png", ["frames"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["shape"] = "project_n:shape.square", ["exposed"] = "", ["variant"] = 0, ["rect"] = new Newtonsoft.Json.Linq.JArray(0, 0, 128, 128) }) } }
        }, default);
        keys.AddRange(PNGroundDrawnGeometry.RequiredKeys(probe, registered));
        return PNGroundDrawnArt.Layout(keys, id => registered.FirstOrDefault(x => x.id == id).shape, DrawnPixelsPerMetre, 0, k => k.Item1 == "project_n:shape.square" && k.Item2 == 0 ? 2 : 0);
    }

    public static Newtonsoft.Json.Linq.JArray DrawnFlagstoneFrames() => FlagstoneSheet().Frames();
    public static string DrawnFlagstoneFramesJson() => DrawnFlagstoneFrames().ToString();

    private static EveRegistryHub BaseHub()
    {
        var documents = new PNGameContentSource(BaseContent, Path.Combine(Application.persistentDataPath, "NoProbeMods"), System.Array.Empty<string>()).ReadDocuments().ToArray();
        return new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, documents, null, EveGameRuntime.TestContentOn);
    }

    public static int GenerateDrawn(string root)
    {
        var sheet = FlagstoneSheet();
        int written = 0;
        written += Save(root, "world/ground/flagstone_atlas.png", PNGroundDrawnArt.FlagstoneAtlas(sheet), sheet.Width, sheet.Height);
        var straight = PNGroundDrawnArt.StrokeStraight(DrawnPixelsPerMetre, MeadowStrokeWidth, MeadowStrokeTile, out int sw, out int sh);
        written += Save(root, "world/ground/meadow_straight.png", straight, sw, sh);
        written += Save(root, "world/ground/meadow_convex.png", PNGroundDrawnArt.StrokeCorner(DrawnPixelsPerMetre, MeadowStrokeWidth, true, out int cs), cs, cs);
        written += Save(root, "world/ground/meadow_concave.png", PNGroundDrawnArt.StrokeCorner(DrawnPixelsPerMetre, MeadowStrokeWidth, false, out _), cs, cs);
        return written;
    }

    private static int Save(string root, string image, byte[] rgba, int width, int height)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
        try
        {
            texture.LoadRawTextureData(rgba); texture.Apply(false);
            var path = Path.Combine(root, image.Replace('/', Path.DirectorySeparatorChar));
            var png = texture.EncodeToPNG();
            if (File.Exists(path) && SameBytes(File.ReadAllBytes(path), png)) return 0;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, png); return 1;
        }
        finally { Object.DestroyImmediate(texture); }
    }

    private static bool SameBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
#endif
