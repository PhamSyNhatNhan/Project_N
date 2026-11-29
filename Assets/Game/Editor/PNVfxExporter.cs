#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

// EN: Packs a VFX (prefab or material) made with a local-only authoring tool into one self-contained folder under Resources/PNVfx. Every asset it takes from the tool or from the authoring area
//     (Assets/VFX) is copied and the references are repointed; the one shared shader stays in PNVfx/_AllIn1. Exporting the same name again keeps the GUIDs. Names no type of the tool, so it
//     compiles on a machine without it.
// VI: Dong goi VFX thanh mot thu muc doc lap trong Resources/PNVfx: chep thu muon cua cong cu / vung dung, doi tham chieu, giu GUID khi xuat lai.
public static class PNVfxExporter
{
    public const string ToolRoot = "Assets/Pack/AllIn1VfxToolkit/";
    public const string AuthoringRoot = "Assets/VFX/";
    public const string OutputRoot = "Assets/Resources/PNVfx/";
    public const string SharedRoot = OutputRoot + "_AllIn1/";

    private static bool MustCopy(string path) =>
        path.StartsWith(ToolRoot, StringComparison.Ordinal) || path.StartsWith(AuthoringRoot, StringComparison.Ordinal);

    // The assets `path` still takes from the tool or the authoring area (itself excluded).
    public static string[] Outside(string path) =>
        AssetDatabase.GetDependencies(path, true).Where(p => p != path && MustCopy(p)).OrderBy(p => p, StringComparer.Ordinal).ToArray();

    public static string Export(string source, string name)
    {
        if (string.IsNullOrEmpty(source) || !(source.EndsWith(".prefab") || source.EndsWith(".mat")))
            throw new ArgumentException("Source must be a prefab or a material.");
        if (name == null || !Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9_]*$"))
            throw new ArgumentException("Name: letters, digits and _ only, not starting with _.");
        if (EditorSettings.serializationMode != SerializationMode.ForceText)
            throw new InvalidOperationException("Asset serialization must be Force Text.");
        string folder = OutputRoot + name;
        if (source.StartsWith(folder + "/", StringComparison.Ordinal))
            throw new ArgumentException("The source is already inside the output folder.");
        AssetDatabase.SaveAssets();

        var copies = AssetDatabase.GetDependencies(source, true)
            .Where(p => p == source || MustCopy(p)).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        var blocked = new List<string>();
        foreach (string path in copies)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension == ".cs" || extension == ".dll") blocked.Add(path + "  (script of the tool: remove the component)");
            else if (extension == ".shader" || extension == ".shadergraph") blocked.Add(path + "  (shader of the tool: use AllIn1Vfx/AllIn1VfxURP)");
        }
        if (blocked.Count > 0) throw new InvalidOperationException("Cannot export:\n" + string.Join("\n", blocked));

        Directory.CreateDirectory(folder);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<string, string>();
        var guids = new Dictionary<string, string>();
        // The root first, so it always gets the plain name.
        foreach (string path in copies.OrderBy(p => p == source ? 0 : 1))
        {
            string extension = Path.GetExtension(path);
            string stem = path == source ? name : Path.GetFileNameWithoutExtension(path);
            string file = stem + extension;
            for (int i = 2; !taken.Add(file); i++) file = stem + "_" + i + extension;
            string target = folder + "/" + file;
            targets[path] = target;
            string kept = File.Exists(target + ".meta") ? GuidOf(target + ".meta") : null;
            guids[AssetDatabase.AssetPathToGUID(path)] = kept ?? Guid.NewGuid().ToString("N");
        }

        foreach (var pair in targets)
        {
            byte[] bytes = File.ReadAllBytes(pair.Key);
            if (IsYaml(bytes)) File.WriteAllText(pair.Value, Repoint(File.ReadAllText(pair.Key), guids), new UTF8Encoding(false));
            else File.WriteAllBytes(pair.Value, bytes);
            File.WriteAllText(pair.Value + ".meta", Repoint(File.ReadAllText(pair.Key + ".meta"), guids), new UTF8Encoding(false));
        }
        AssetDatabase.Refresh();
        // Old packs carry importer settings of an older format; saving them again keeps the GUIDs and stops the upgrade warnings.
        AssetDatabase.ForceReserializeAssets(targets.Values, ForceReserializeAssetsOptions.ReserializeAssetsAndMetadata);
        string root = targets[source];
        AssetDatabase.ImportAsset(root, ImportAssetOptions.ForceUpdate);

        var left = Outside(root).Where(p => !p.StartsWith(folder + "/", StringComparison.Ordinal)).ToArray();
        if (left.Length > 0) throw new InvalidOperationException("Still outside the folder:\n" + string.Join("\n", left));
        var stale = Directory.GetFiles(folder).Select(p => p.Replace('\\', '/'))
            .Where(p => !p.EndsWith(".meta") && !targets.ContainsValue(p)).ToArray();

        var report = new StringBuilder($"Exported {root} ({targets.Count} files)\n");
        foreach (var pair in targets.OrderBy(p => p.Value, StringComparer.Ordinal)) report.AppendLine($"  {pair.Value}  <-  {pair.Key}");
        foreach (string path in AssetDatabase.GetDependencies(root, true).Where(p => !p.StartsWith(folder + "/", StringComparison.Ordinal)))
            report.AppendLine("  shared: " + path);
        foreach (string path in stale) report.AppendLine("  not part of this export (left alone): " + path);
        return report.ToString();
    }

    private static bool IsYaml(byte[] bytes) => bytes.Length > 5 && bytes[0] == '%' && bytes[1] == 'Y' && bytes[2] == 'A' && bytes[3] == 'M' && bytes[4] == 'L';

    private static string GuidOf(string meta)
    {
        var match = Regex.Match(File.ReadAllText(meta), "^guid: ([0-9a-f]{32})", RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string Repoint(string text, Dictionary<string, string> guids) =>
        Regex.Replace(text, "(?<=guid: )[0-9a-f]{32}", m => guids.TryGetValue(m.Value, out string next) ? next : m.Value);

    [MenuItem("Assets/PN VFX/Export self-contained...")]
    private static void ExportSelected() => PNVfxExportWindow.Open(AssetDatabase.GetAssetPath(Selection.activeObject));

    [MenuItem("Assets/PN VFX/Export self-contained...", true)]
    [MenuItem("Assets/PN VFX/Check tool references", true)]
    private static bool Selected()
    {
        string path = Selection.activeObject != null ? AssetDatabase.GetAssetPath(Selection.activeObject) : "";
        return path.EndsWith(".prefab") || path.EndsWith(".mat");
    }

    [MenuItem("Assets/PN VFX/Check tool references")]
    private static void CheckSelected()
    {
        string path = AssetDatabase.GetAssetPath(Selection.activeObject);
        var tool = Outside(path).Where(p => p.StartsWith(ToolRoot, StringComparison.Ordinal)).ToArray();
        if (tool.Length == 0) Debug.Log(path + ": no reference to the tool folder.", Selection.activeObject);
        else Debug.LogWarning(path + " takes " + tool.Length + " assets from the tool folder:\n" + string.Join("\n", tool), Selection.activeObject);
    }
}

public sealed class PNVfxExportWindow : EditorWindow
{
    private string source, effectName;

    public static void Open(string source)
    {
        var window = GetWindow<PNVfxExportWindow>(true, "Export VFX");
        window.source = source;
        window.effectName = Path.GetFileNameWithoutExtension(source);
        window.minSize = new Vector2(420f, 100f);
    }

    private void OnGUI()
    {
        EditorGUILayout.LabelField("Source", source);
        effectName = EditorGUILayout.TextField("Folder name", effectName);
        EditorGUILayout.LabelField("Output", PNVfxExporter.OutputRoot + effectName);
        if (!GUILayout.Button("Export")) return;
        try { Debug.Log(PNVfxExporter.Export(source, effectName)); Close(); }
        catch (Exception error) { EditorUtility.DisplayDialog("Export VFX", error.Message, "OK"); }
    }
}
#endif
