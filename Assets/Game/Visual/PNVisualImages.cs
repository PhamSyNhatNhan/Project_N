#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using EveEngine;
using UnityEngine;

// EN: Where the PNG of a Visual part is read from: the folder of the pack that owns the part (its id's namespace), the path relative to it. The runtime publishes the packs when
//     content is published; tests and tools may set a folder by hand. A path that leaves the pack folder is refused.
// VI: Nơi đọc PNG của part: thư mục của pack sở hữu part (namespace của id). Đường dẫn ra ngoài thư mục pack bị từ chối.
public static class PNVisualPacks
{
    private static readonly Dictionary<string, string> directories = new Dictionary<string, string>(StringComparer.Ordinal);
    public static int Count => directories.Count;
    public static void Clear() => directories.Clear();
    public static void Set(string contentNamespace, string directory)
    {
        if (string.IsNullOrEmpty(contentNamespace)) throw new ArgumentException("namespace required", nameof(contentNamespace));
        if (string.IsNullOrEmpty(directory)) throw new ArgumentException("directory required", nameof(directory));
        directories[contentNamespace] = Path.GetFullPath(directory);
    }
    public static void Publish(IEnumerable<EveContentPack> packs)
    {
        directories.Clear();
        if (packs == null) return;
        foreach (var pack in packs) if (pack != null && !string.IsNullOrEmpty(pack.Namespace) && !string.IsNullOrEmpty(pack.Directory)) directories[pack.Namespace] = Path.GetFullPath(pack.Directory);
    }
    public static bool TryResolve(string contentNamespace, string relative, out string fullPath)
    {
        fullPath = null;
        if (contentNamespace == null || relative == null || !directories.TryGetValue(contentNamespace, out var root)) return false;
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        fullPath = full; return true;
    }
    public static byte[] Read(string contentNamespace, string relative)
    {
        if (!TryResolve(contentNamespace, relative, out var path)) throw new FileNotFoundException("Visual image outside its pack or the pack is unknown: " + contentNamespace + ":" + relative);
        if (!File.Exists(path)) throw new FileNotFoundException("Visual image missing: " + contentNamespace + ":" + relative);
        return File.ReadAllBytes(path);
    }
    // Width and height from the PNG header, without decoding the picture.
    public static Vector2Int ReadSize(string contentNamespace, string relative)
    {
        if (!TryResolve(contentNamespace, relative, out var path)) throw new FileNotFoundException("Visual image outside its pack or the pack is unknown: " + contentNamespace + ":" + relative);
        if (!File.Exists(path)) throw new FileNotFoundException("Visual image missing: " + contentNamespace + ":" + relative);
        var head = new byte[24]; int read = 0;
        using (var stream = File.OpenRead(path)) while (read < head.Length) { int n = stream.Read(head, read, head.Length - read); if (n <= 0) break; read += n; }
        int Int(int at) => head[at] << 24 | head[at + 1] << 16 | head[at + 2] << 8 | head[at + 3];
        if (read < head.Length || Int(0) != unchecked((int)0x89504E47) || Int(4) != 0x0D0A1A0A || Int(12) != 0x49484452 || Int(16) <= 0 || Int(20) <= 0)
            throw new InvalidDataException("Not a readable PNG: " + contentNamespace + ":" + relative);
        return new Vector2Int(Int(16), Int(20));
    }
}
#endif
