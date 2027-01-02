using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// EN: The 3D model of a placeable look (Docs/PlaceablePlan.md 3.16, PL4c) in one form shared by both sources: a glTF file (read here, pure C#, checked by the smoke suite) and a Unity asset bundle
//     (copied into this form by the game). Game coordinates: x right, y up, z AWAY from the camera; the model's forward is turned toward the camera (glTF z is negated, so its +Z forward faces -z).
//     Limits checked at load for both sources (PNModelLimits): vertices, materials, picture size, file size. A model past a limit is refused with a clear message; the game draws the marker.
//     Only geometry, base colour and the base colour picture are taken: no animation, skin, morph, camera, light or extension (a file that REQUIRES an extension is refused).
// VI: Mô hình 3D của vật đặt (PL4c) ở một dạng chung cho glTF và gói Unity; giới hạn kiểm khi nạp; chỉ lấy lưới, màu gốc và ảnh màu.
public static class PNModelLimits
{
    public const int MaxVertices = 20000, MaxMaterials = 4, MaxPicture = 2048, MaxNodes = 256, MaxDepth = 32;
    public const long MaxFileBytes = 32L << 20;
}

public sealed class PNModelMaterial
{
    public float R = 1, G = 1, B = 1, A = 1;
    // The base colour picture (PNG or JPEG bytes) of a glTF material; null without one. A bundle material carries its texture object on the game side instead.
    public byte[] Image;
    // Alpha cut (glTF MASK or BLEND); an OPAQUE material ignores alpha.
    public bool Cutout;
    public string Name = "";
}

public sealed class PNModelPart
{
    public int Material;
    public int[] Indices;   // triangles, clockwise seen from outside in game coordinates (Unity's front face)
}

public sealed class PNModelData
{
    public float[] Positions;   // x, y, z per vertex
    public float[] Normals;     // x, y, z per vertex, or null (the game computes them)
    public float[] Uvs;         // u, v per vertex (v up, glTF's v turned over), or null
    public readonly List<PNModelPart> Parts = new List<PNModelPart>();
    public readonly List<PNModelMaterial> Materials = new List<PNModelMaterial>();
    public int VertexCount => Positions == null ? 0 : Positions.Length / 3;

    // The box around the vertices (min x, y, z, max x, y, z).
    public (float X0, float Y0, float Z0, float X1, float Y1, float Z1) Bounds()
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
        for (int i = 0; i < VertexCount; i++)
        {
            float x = Positions[i * 3], y = Positions[i * 3 + 1], z = Positions[i * 3 + 2];
            if (x < x0) x0 = x; if (y < y0) y0 = y; if (z < z0) z0 = z; if (x > x1) x1 = x; if (y > y1) y1 = y; if (z > z1) z1 = z;
        }
        return VertexCount == 0 ? (0, 0, 0, 0, 0, 0) : (x0, y0, z0, x1, y1, z1);
    }

    // The uniform scale that fits the model into a look's size (w: its wider ground extent, h: its height) and the point it is scaled around (its bottom centre).
    public static float FitScale((float X0, float Y0, float Z0, float X1, float Y1, float Z1) b, double width, double height)
    {
        double ground = Math.Max(b.X1 - b.X0, b.Z1 - b.Z0), tall = b.Y1 - b.Y0;
        double s = double.MaxValue;
        if (ground > 1e-6) s = Math.Min(s, width / ground);
        if (tall > 1e-6) s = Math.Min(s, height / tall);
        return s == double.MaxValue ? 1f : (float)s;
    }

    // Throws when the model passes a limit or is empty (both sources; a bundle's textures are checked by the game).
    public void Check(string what)
    {
        if (VertexCount == 0 || Parts.Count == 0 || Parts.All(p => p.Indices.Length == 0)) throw new FormatException(what + " has no triangles.");
        if (VertexCount > PNModelLimits.MaxVertices) throw new FormatException(what + " has " + VertexCount + " vertices, more than " + PNModelLimits.MaxVertices + ".");
        if (Materials.Count > PNModelLimits.MaxMaterials) throw new FormatException(what + " has " + Materials.Count + " materials, more than " + PNModelLimits.MaxMaterials + ".");
        foreach (var part in Parts) foreach (var i in part.Indices) if (i < 0 || i >= VertexCount) throw new FormatException(what + " has an index outside its vertices.");
        for (int i = 0; i < Positions.Length; i++) if (float.IsNaN(Positions[i]) || float.IsInfinity(Positions[i])) throw new FormatException(what + " has a position that is not a number.");
    }
}

// Reads a glTF 2.0 file (.glb, or .gltf with embedded or relative buffers and images) into PNModelData. `readRelative` reads a file next to it (a buffer or image uri), inside the same pack.
public static partial class PNGltf
{
    private const uint Magic = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    public static PNModelData Read(byte[] file, Func<string, byte[]> readRelative, string what) { var (json, bin) = Open(file, what); return Build(json, bin, readRelative, what); }

    private static (JObject Json, byte[] Bin) Open(byte[] file, string what)
    {
        if (file == null) throw new ArgumentNullException(nameof(file));
        if (file.LongLength > PNModelLimits.MaxFileBytes) throw new FormatException(what + " is larger than " + (PNModelLimits.MaxFileBytes >> 20) + " MB.");
        JObject json; byte[] bin = null;
        if (file.Length >= 12 && BitConverter.ToUInt32(file, 0) == Magic)
        {
            if (BitConverter.ToUInt32(file, 4) != 2) throw new FormatException(what + " is not glTF 2.");
            int at = 12; json = null;
            while (at + 8 <= file.Length)
            {
                int length = BitConverter.ToInt32(file, at); uint type = BitConverter.ToUInt32(file, at + 4); at += 8;
                if (length < 0 || at + length > file.Length) throw new FormatException(what + " has a broken chunk.");
                if (type == ChunkJson && json == null) json = Parse(Encoding.UTF8.GetString(file, at, length), what);
                else if (type == ChunkBin && bin == null) { bin = new byte[length]; Buffer.BlockCopy(file, at, bin, 0, length); }
                at += length;
            }
            if (json == null) throw new FormatException(what + " has no JSON chunk.");
        }
        else json = Parse(Encoding.UTF8.GetString(file), what);
        return (json, bin);
    }

    private static JObject Parse(string text, string what)
    {
        try { using (var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 64 }) return JObject.Load(reader); }
        catch (JsonException error) { throw new FormatException(what + " is not valid glTF JSON: " + error.Message); }
    }

    private sealed class Context
    {
        public JObject Json; public byte[] Bin; public Func<string, byte[]> ReadRelative; public string What;
        public readonly Dictionary<int, byte[]> Buffers = new Dictionary<int, byte[]>();
        public long Read;
    }

    // What every glTF file must be, its nodes, and the nodes its scene starts from.
    private static (JArray Nodes, IEnumerable<int> Roots) Nodes(JObject json, string what)
    {
        var asset = json["asset"] as JObject;
        if (asset == null || !((string)asset["version"] ?? "").StartsWith("2")) throw new FormatException(what + " is not glTF 2.");
        if (json["extensionsRequired"] is JArray required && required.Count > 0) throw new FormatException(what + " requires an extension (" + string.Join(", ", required.Select(x => (string)x)) + "); export without it.");
        var nodes = json["nodes"] as JArray ?? new JArray();
        if (nodes.Count > PNModelLimits.MaxNodes) throw new FormatException(what + " has more than " + PNModelLimits.MaxNodes + " nodes.");
        // the roots: the default scene's (or the first scene's), else every node no other node names as a child
        IEnumerable<int> roots;
        var scenes = json["scenes"] as JArray;
        if (scenes != null && scenes.Count > 0)
        {
            int index = json["scene"] != null ? (int)json["scene"] : 0;
            if (index < 0 || index >= scenes.Count) throw new FormatException(what + " names a scene it does not have.");
            roots = ((scenes[index] as JObject)?["nodes"] as JArray ?? new JArray()).Select(x => (int)x).ToList();
        }
        else
        {
            var children = new HashSet<int>(nodes.SelectMany(n => (n["children"] as JArray ?? new JArray()).Select(x => (int)x)));
            roots = Enumerable.Range(0, nodes.Count).Where(i => !children.Contains(i)).ToList();
        }
        return (nodes, roots);
    }

    private static PNModelData Build(JObject json, byte[] bin, Func<string, byte[]> readRelative, string what)
    {
        var (nodes, roots) = Nodes(json, what); var c = new Context { Json = json, Bin = bin, ReadRelative = readRelative, What = what };
        var positions = new List<float>(); var normals = new List<float>(); var uvs = new List<float>();
        bool anyNormals = false, anyUvs = false, missingNormals = false;
        var byMaterial = new Dictionary<int, List<int>>();   // glTF material index (-1: none) -> indices
        int visits = 0;
        void Visit(int index, double[] parent, int depth)
        {
            if (index < 0 || index >= nodes.Count) throw new FormatException(what + " names a node it does not have.");
            if (depth > PNModelLimits.MaxDepth || ++visits > PNModelLimits.MaxNodes * 4) throw new FormatException(what + " has nodes nested too deep or repeated.");
            var node = (JObject)nodes[index];
            var matrix = Multiply(parent, Local(node, what));
            if (node["mesh"] != null)
            {
                var meshes = json["meshes"] as JArray; int m = (int)node["mesh"];
                if (meshes == null || m < 0 || m >= meshes.Count) throw new FormatException(what + " names a mesh it does not have.");
                foreach (JObject primitive in (meshes[m]["primitives"] as JArray ?? new JArray()))
                {
                    int mode = primitive["mode"] != null ? (int)primitive["mode"] : 4;
                    if (mode != 4) throw new FormatException(what + " has a primitive that is not triangles (mode " + mode + ").");
                    if (primitive["targets"] != null) { }   // morph targets are ignored
                    var attributes = primitive["attributes"] as JObject ?? throw new FormatException(what + " has a primitive without attributes.");
                    if (attributes["POSITION"] == null) throw new FormatException(what + " has a primitive without positions.");
                    var p = Accessor(c, (int)attributes["POSITION"], 3);
                    int count = p.Length / 3, start = positions.Count / 3;
                    if (start + count > PNModelLimits.MaxVertices) throw new FormatException(what + " has more than " + PNModelLimits.MaxVertices + " vertices.");
                    var n = attributes["NORMAL"] != null ? Accessor(c, (int)attributes["NORMAL"], 3) : null;
                    var t = attributes["TEXCOORD_0"] != null ? Accessor(c, (int)attributes["TEXCOORD_0"], 2) : null;
                    if (n != null && n.Length != p.Length || t != null && t.Length / 2 != count) throw new FormatException(what + " has attributes of different lengths.");
                    var normalMatrix = NormalMatrix(matrix);
                    for (int i = 0; i < count; i++)
                    {
                        var v = Transform(matrix, p[i * 3], p[i * 3 + 1], p[i * 3 + 2], 1);
                        positions.Add((float)v.X); positions.Add((float)v.Y); positions.Add(-(float)v.Z);   // glTF +Z forward turned toward the camera (-z)
                        if (n != null)
                        {
                            var w = Transform(normalMatrix, n[i * 3], n[i * 3 + 1], n[i * 3 + 2], 0);
                            double l = Math.Sqrt(w.X * w.X + w.Y * w.Y + w.Z * w.Z); if (l < 1e-9) l = 1;
                            normals.Add((float)(w.X / l)); normals.Add((float)(w.Y / l)); normals.Add(-(float)(w.Z / l));
                        }
                        else { normals.Add(0); normals.Add(0); normals.Add(0); }
                        if (t != null) { uvs.Add(t[i * 2]); uvs.Add(1 - t[i * 2 + 1]); } else { uvs.Add(0); uvs.Add(0); }
                    }
                    if (n != null) anyNormals = true; else missingNormals = true;
                    if (t != null) anyUvs = true;
                    int[] indices;
                    if (primitive["indices"] != null)
                    {
                        var raw = Accessor(c, (int)primitive["indices"], 1);
                        indices = raw.Select(x => (int)x).ToArray();
                    }
                    else indices = Enumerable.Range(0, count).ToArray();
                    if (indices.Length % 3 != 0) throw new FormatException(what + " has a triangle list whose length is not a multiple of 3.");
                    bool mirrored = Determinant(matrix) < 0;
                    int material = primitive["material"] != null ? (int)primitive["material"] : -1;
                    if (!byMaterial.TryGetValue(material, out var list)) byMaterial[material] = list = new List<int>();
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        int a = indices[i], b = indices[i + 1], d = indices[i + 2];
                        if (a < 0 || b < 0 || d < 0 || a >= count || b >= count || d >= count) throw new FormatException(what + " has an index outside its vertices.");
                        // glTF is counter-clockwise front; negating z turns it over once, a mirrored node once more
                        if (mirrored) { list.Add(start + a); list.Add(start + b); list.Add(start + d); }
                        else { list.Add(start + a); list.Add(start + d); list.Add(start + b); }
                    }
                }
            }
            foreach (var child in node["children"] as JArray ?? new JArray()) Visit((int)child, matrix, depth + 1);
        }
        foreach (var root in roots) Visit(root, Identity(), 0);
        var data = new PNModelData
        {
            Positions = positions.ToArray(),
            Normals = anyNormals && !missingNormals ? normals.ToArray() : null,
            Uvs = anyUvs ? uvs.ToArray() : null,
        };
        var materialsJson = json["materials"] as JArray ?? new JArray();
        foreach (var pair in byMaterial.OrderBy(p => p.Key))
        {
            data.Parts.Add(new PNModelPart { Material = data.Materials.Count, Indices = pair.Value.ToArray() });
            data.Materials.Add(Material(c, pair.Key, materialsJson, what));
            if (data.Materials.Count > PNModelLimits.MaxMaterials) throw new FormatException(what + " has more than " + PNModelLimits.MaxMaterials + " materials.");
        }
        data.Check(what);
        return data;
    }

    private static PNModelMaterial Material(Context c, int index, JArray materials, string what)
    {
        var result = new PNModelMaterial();
        if (index < 0) return result;
        if (index >= materials.Count) throw new FormatException(what + " names a material it does not have.");
        var m = (JObject)materials[index];
        result.Name = (string)m["name"] ?? "";
        var mode = (string)m["alphaMode"] ?? "OPAQUE";
        result.Cutout = mode == "MASK" || mode == "BLEND";
        var pbr = m["pbrMetallicRoughness"] as JObject;
        if (pbr?["baseColorFactor"] is JArray factor && factor.Count == 4)
        { result.R = (float)factor[0]; result.G = (float)factor[1]; result.B = (float)factor[2]; result.A = (float)factor[3]; }
        if (pbr?["baseColorTexture"] is JObject texture)
        {
            if (texture["texCoord"] != null && (int)texture["texCoord"] != 0) throw new FormatException(what + " uses a second UV set for its base colour; only the first is read.");
            var textures = c.Json["textures"] as JArray; int t = (int)texture["index"];
            if (textures == null || t < 0 || t >= textures.Count || textures[t]["source"] == null) throw new FormatException(what + " names a texture it does not have.");
            var images = c.Json["images"] as JArray; int i = (int)textures[t]["source"];
            if (images == null || i < 0 || i >= images.Count) throw new FormatException(what + " names an image it does not have.");
            result.Image = Image(c, (JObject)images[i], what);
        }
        return result;
    }

    private static byte[] Image(Context c, JObject image, string what)
    {
        byte[] bytes;
        if (image["bufferView"] != null) bytes = View(c, (int)image["bufferView"]);
        else bytes = Uri(c, (string)image["uri"] ?? throw new FormatException(what + " has an image without data."));
        bool png = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        bool jpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8;
        if (!png && !jpeg) throw new FormatException(what + " has an image that is not PNG or JPEG.");
        if (png && bytes.Length > 24)
        {
            int w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19], h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            if (w > PNModelLimits.MaxPicture || h > PNModelLimits.MaxPicture) throw new FormatException(what + " has a picture of " + w + " x " + h + ", larger than " + PNModelLimits.MaxPicture + ".");
        }
        return bytes;
    }

    private static byte[] Uri(Context c, string uri)
    {
        if (uri.StartsWith("data:", StringComparison.Ordinal))
        {
            int comma = uri.IndexOf(','); if (comma < 0 || !uri.Substring(0, comma).EndsWith(";base64", StringComparison.Ordinal)) throw new FormatException(c.What + " has a data uri that is not base64.");
            if ((long)(uri.Length - comma) * 3 / 4 > PNModelLimits.MaxFileBytes) throw new FormatException(c.What + " has embedded data larger than " + (PNModelLimits.MaxFileBytes >> 20) + " MB.");
            return Convert.FromBase64String(uri.Substring(comma + 1));
        }
        var relative = System.Uri.UnescapeDataString(uri);
        if (relative.Contains(":") || relative.StartsWith("/") || relative.StartsWith("\\") || relative.Split('/', '\\').Any(p => p == ".." || p.Length == 0)) throw new FormatException(c.What + " names a file outside its folder: " + uri);
        if (c.ReadRelative == null) throw new FormatException(c.What + " names a file but has no folder to read it from: " + uri);
        var bytes = c.ReadRelative(relative) ?? throw new FormatException(c.What + " names a missing file: " + uri);
        c.Read += bytes.LongLength; if (c.Read > PNModelLimits.MaxFileBytes) throw new FormatException(c.What + " and its files are larger than " + (PNModelLimits.MaxFileBytes >> 20) + " MB.");
        return bytes;
    }

    private static byte[] BufferData(Context c, int index)
    {
        if (c.Buffers.TryGetValue(index, out var cached)) return cached;
        var buffers = c.Json["buffers"] as JArray;
        if (buffers == null || index < 0 || index >= buffers.Count) throw new FormatException(c.What + " names a buffer it does not have.");
        var buffer = (JObject)buffers[index];
        byte[] data = buffer["uri"] == null ? (index == 0 && c.Bin != null ? c.Bin : throw new FormatException(c.What + " has a buffer without data.")) : Uri(c, (string)buffer["uri"]);
        long declared = buffer["byteLength"] != null ? (long)buffer["byteLength"] : data.LongLength;
        if (declared > data.LongLength) throw new FormatException(c.What + " has a buffer shorter than it says.");
        c.Buffers[index] = data; return data;
    }

    private static byte[] View(Context c, int index)
    {
        var (data, offset, length, _) = ViewRange(c, index);
        var result = new byte[length]; Buffer.BlockCopy(data, offset, result, 0, length); return result;
    }

    private static (byte[] Data, int Offset, int Length, int Stride) ViewRange(Context c, int index)
    {
        var views = c.Json["bufferViews"] as JArray;
        if (views == null || index < 0 || index >= views.Count) throw new FormatException(c.What + " names a buffer view it does not have.");
        var view = (JObject)views[index];
        var data = BufferData(c, (int)view["buffer"]);
        long offset = view["byteOffset"] != null ? (long)view["byteOffset"] : 0, length = (long)view["byteLength"];
        if (offset < 0 || length < 0 || offset + length > data.LongLength) throw new FormatException(c.What + " has a buffer view outside its buffer.");
        int stride = view["byteStride"] != null ? (int)view["byteStride"] : 0;
        return (data, (int)offset, (int)length, stride);
    }

    // The values of an accessor as floats (components per element: 1 to 4, or 16); normalized integers are scaled to 0..1.
    private static float[] Accessor(Context c, int index, int components)
    {
        var accessors = c.Json["accessors"] as JArray;
        if (accessors == null || index < 0 || index >= accessors.Count) throw new FormatException(c.What + " names an accessor it does not have.");
        var a = (JObject)accessors[index];
        if (a["sparse"] != null) throw new FormatException(c.What + " has a sparse accessor; export without it.");
        if (a["bufferView"] == null) throw new FormatException(c.What + " has an accessor without data.");
        string type = (string)a["type"];
        int want = type == "SCALAR" ? 1 : type == "VEC2" ? 2 : type == "VEC3" ? 3 : type == "VEC4" ? 4 : type == "MAT4" ? 16 : -1;
        if (want != components) throw new FormatException(c.What + " has an accessor of type " + type + " where " + components + " components are expected.");
        int componentType = (int)a["componentType"], count = (int)a["count"];
        bool normalized = a["normalized"] != null && (bool)a["normalized"];
        int size = componentType == 5126 || componentType == 5125 ? 4 : componentType == 5123 || componentType == 5122 ? 2 : componentType == 5121 || componentType == 5120 ? 1 : throw new FormatException(c.What + " has an unknown component type " + componentType + ".");
        if (count < 0 || count > PNModelLimits.MaxVertices * 64) throw new FormatException(c.What + " has an accessor with too many elements.");
        var (data, viewOffset, viewLength, stride) = ViewRange(c, (int)a["bufferView"]);
        int offset = viewOffset + (a["byteOffset"] != null ? (int)a["byteOffset"] : 0);
        int element = size * components; if (stride == 0) stride = element;
        if (count > 0 && (long)offset + (long)stride * (count - 1) + element > (long)viewOffset + viewLength) throw new FormatException(c.What + " has an accessor outside its buffer view.");
        var result = new float[count * components];
        for (int i = 0; i < count; i++)
            for (int k = 0; k < components; k++)
            {
                int at = offset + i * stride + k * size; float v;
                switch (componentType)
                {
                    case 5126: v = BitConverter.ToSingle(data, at); break;
                    case 5125: v = BitConverter.ToUInt32(data, at); break;
                    case 5123: v = BitConverter.ToUInt16(data, at); if (normalized) v /= 65535f; break;
                    case 5122: v = BitConverter.ToInt16(data, at); if (normalized) v = Math.Max(v / 32767f, -1f); break;
                    case 5121: v = data[at]; if (normalized) v /= 255f; break;
                    default: v = (sbyte)data[at]; if (normalized) v = Math.Max(v / 127f, -1f); break;
                }
                result[i * components + k] = v;
            }
        return result;
    }

    // ---- matrices (column-major 4 x 4 as glTF) ----
    private static double[] Identity() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
    private static double[] Local(JObject node, string what)
    {
        if (node["matrix"] is JArray m) { if (m.Count != 16) throw new FormatException(what + " has a node matrix that is not 16 numbers."); return m.Select(x => (double)x).ToArray(); }
        double[] t = node["translation"] is JArray ta && ta.Count == 3 ? ta.Select(x => (double)x).ToArray() : new double[] { 0, 0, 0 };
        double[] r = node["rotation"] is JArray ra && ra.Count == 4 ? ra.Select(x => (double)x).ToArray() : new double[] { 0, 0, 0, 1 };
        double[] s = node["scale"] is JArray sa && sa.Count == 3 ? sa.Select(x => (double)x).ToArray() : new double[] { 1, 1, 1 };
        return Compose(t, r, s);
    }
    internal static double[] Compose(double[] t, double[] r, double[] s)
    {
        double x = r[0], y = r[1], z = r[2], w = r[3];
        double[] rot = { 1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w), 0, 2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w), 0, 2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y), 0, 0, 0, 0, 1 };
        var result = new double[16];
        for (int col = 0; col < 3; col++) for (int row = 0; row < 3; row++) result[col * 4 + row] = rot[col * 4 + row] * s[col];
        result[12] = t[0]; result[13] = t[1]; result[14] = t[2]; result[15] = 1;
        return result;
    }
    internal static double[] Multiply(double[] a, double[] b)
    {
        var r = new double[16];
        for (int col = 0; col < 4; col++) for (int row = 0; row < 4; row++) { double v = 0; for (int k = 0; k < 4; k++) v += a[k * 4 + row] * b[col * 4 + k]; r[col * 4 + row] = v; }
        return r;
    }
    internal static (double X, double Y, double Z) Transform(double[] m, double x, double y, double z, double w)
        => (m[0] * x + m[4] * y + m[8] * z + m[12] * w, m[1] * x + m[5] * y + m[9] * z + m[13] * w, m[2] * x + m[6] * y + m[10] * z + m[14] * w);
    private static double Determinant(double[] m)
        => m[0] * (m[5] * m[10] - m[9] * m[6]) - m[4] * (m[1] * m[10] - m[9] * m[2]) + m[8] * (m[1] * m[6] - m[5] * m[2]);
    // The inverse transpose of the 3 x 3 part (normals under non-uniform scale), as a 4 x 4 with no translation.
    private static double[] NormalMatrix(double[] m)
    {
        double a = m[0], b = m[4], c = m[8], d = m[1], e = m[5], f = m[9], g = m[2], h = m[6], i = m[10];
        double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g); if (Math.Abs(det) < 1e-12) det = 1e-12;
        // inverse (row-major) then transposed, written column-major
        double i00 = (e * i - f * h) / det, i01 = (c * h - b * i) / det, i02 = (b * f - c * e) / det;
        double i10 = (f * g - d * i) / det, i11 = (a * i - c * g) / det, i12 = (c * d - a * f) / det;
        double i20 = (d * h - e * g) / det, i21 = (b * g - a * h) / det, i22 = (a * e - b * d) / det;
        // transpose of inverse: row r col c = inv[c][r]; column-major index col*4+row
        return new double[] { i00, i01, i02, 0, i10, i11, i12, 0, i20, i21, i22, 0, 0, 0, 0, 1 };
    }
}

// Writes a small glTF 2.0 binary (.glb): one mesh, one primitive per material, positions, normals, uvs, base colour and an optional PNG. For the placeholder models and the smoke suite;
// takes GAME coordinates (z away from the camera) and writes glTF ones, so PNGltf.Read gives back what was written.
public static class PNGltfWriter
{
    public sealed class Part { public float R = 1, G = 1, B = 1, A = 1; public byte[] Png; public int[] Indices; public bool Cutout; }

    public static byte[] Glb(float[] positions, float[] normals, float[] uvs, IList<Part> parts)
    {
        var bin = new MemoryStream(); var writer = new BinaryWriter(bin);
        var views = new JArray(); var accessors = new JArray();
        int count = positions.Length / 3;
        void Align() { while (bin.Length % 4 != 0) writer.Write((byte)0); }
        int AddView(Action write, int? target = null)
        {
            Align(); long start = bin.Length; write(); long length = bin.Length - start;
            var view = new JObject { ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = length }; if (target != null) view["target"] = target.Value;
            views.Add(view); return views.Count - 1;
        }
        int AddAccessor(int view, int componentType, int elements, string type, JArray min = null, JArray max = null)
        {
            var a = new JObject { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = elements, ["type"] = type };
            if (min != null) { a["min"] = min; a["max"] = max; }
            accessors.Add(a); return accessors.Count - 1;
        }
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            float x = positions[i * 3], y = positions[i * 3 + 1], z = -positions[i * 3 + 2];
            minX = Math.Min(minX, x); minY = Math.Min(minY, y); minZ = Math.Min(minZ, z); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); maxZ = Math.Max(maxZ, z);
        }
        int pv = AddView(() => { for (int i = 0; i < count; i++) { writer.Write(positions[i * 3]); writer.Write(positions[i * 3 + 1]); writer.Write(-positions[i * 3 + 2]); } }, 34962);
        int pa = AddAccessor(pv, 5126, count, "VEC3", new JArray(minX, minY, minZ), new JArray(maxX, maxY, maxZ));
        int na = -1, ta = -1;
        if (normals != null) { int nv = AddView(() => { for (int i = 0; i < count; i++) { writer.Write(normals[i * 3]); writer.Write(normals[i * 3 + 1]); writer.Write(-normals[i * 3 + 2]); } }, 34962); na = AddAccessor(nv, 5126, count, "VEC3"); }
        if (uvs != null) { int tv = AddView(() => { for (int i = 0; i < count; i++) { writer.Write(uvs[i * 2]); writer.Write(1 - uvs[i * 2 + 1]); } }, 34962); ta = AddAccessor(tv, 5126, count, "VEC2"); }
        var primitives = new JArray(); var materials = new JArray(); var images = new JArray(); var textures = new JArray();
        foreach (var part in parts)
        {
            // game triangles are clockwise from outside after z is negated back: write them turned over (counter-clockwise, glTF's front)
            int iv = AddView(() => { for (int i = 0; i < part.Indices.Length; i += 3) { writer.Write((uint)part.Indices[i]); writer.Write((uint)part.Indices[i + 2]); writer.Write((uint)part.Indices[i + 1]); } }, 34963);
            int ia = AddAccessor(iv, 5125, part.Indices.Length, "SCALAR");
            var pbr = new JObject { ["baseColorFactor"] = new JArray(part.R, part.G, part.B, part.A), ["metallicFactor"] = 0, ["roughnessFactor"] = 1 };
            if (part.Png != null)
            {
                int imageView = AddView(() => writer.Write(part.Png));
                images.Add(new JObject { ["bufferView"] = imageView, ["mimeType"] = "image/png" });
                textures.Add(new JObject { ["source"] = images.Count - 1 });
                pbr["baseColorTexture"] = new JObject { ["index"] = textures.Count - 1 };
            }
            var material = new JObject { ["pbrMetallicRoughness"] = pbr };
            if (part.Cutout) material["alphaMode"] = "MASK";
            materials.Add(material);
            var attributes = new JObject { ["POSITION"] = pa }; if (na >= 0) attributes["NORMAL"] = na; if (ta >= 0) attributes["TEXCOORD_0"] = ta;
            primitives.Add(new JObject { ["attributes"] = attributes, ["indices"] = ia, ["material"] = materials.Count - 1 });
        }
        Align();
        var json = new JObject
        {
            ["asset"] = new JObject { ["version"] = "2.0", ["generator"] = "Project_N PNGltfWriter" },
            ["scene"] = 0, ["scenes"] = new JArray(new JObject { ["nodes"] = new JArray(0) }),
            ["nodes"] = new JArray(new JObject { ["mesh"] = 0 }),
            ["meshes"] = new JArray(new JObject { ["primitives"] = primitives }),
            ["materials"] = materials, ["accessors"] = accessors, ["bufferViews"] = views,
            ["buffers"] = new JArray(new JObject { ["byteLength"] = bin.Length }),
        };
        if (images.Count > 0) { json["images"] = images; json["textures"] = textures; }
        var jsonBytes = Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
        int jsonPadded = (jsonBytes.Length + 3) / 4 * 4; int binLength = (int)bin.Length;
        var output = new MemoryStream(); var o = new BinaryWriter(output);
        o.Write(0x46546C67u); o.Write(2u); o.Write((uint)(12 + 8 + jsonPadded + 8 + binLength));
        o.Write((uint)jsonPadded); o.Write(0x4E4F534Au); o.Write(jsonBytes); for (int i = jsonBytes.Length; i < jsonPadded; i++) o.Write((byte)0x20);
        o.Write((uint)binLength); o.Write(0x004E4942u); o.Write(bin.ToArray());
        return output.ToArray();
    }

    // A box (game coordinates: centred on x and z, bottom at y 0) with its own normals per face and uvs 0..1 per face; triangles clockwise from outside (Unity front).
    public static (float[] Positions, float[] Normals, float[] Uvs, int[] Indices) Box(float width, float height, float depth, float y0 = 0)
    {
        var p = new List<float>(); var n = new List<float>(); var t = new List<float>(); var idx = new List<int>();
        float hx = width / 2, hz = depth / 2, y1 = y0 + height;
        void Face(float[] a, float[] b, float[] c, float[] d, float nx, float ny, float nz)
        {
            int s = p.Count / 3;
            foreach (var (v, u, w) in new[] { (a, 0f, 0f), (b, 1f, 0f), (c, 1f, 1f), (d, 0f, 1f) }) { p.AddRange(v); n.Add(nx); n.Add(ny); n.Add(nz); t.Add(u); t.Add(w); }
            idx.AddRange(new[] { s, s + 2, s + 1, s, s + 3, s + 2 });
        }
        // each face's corners counter-clockwise seen from outside in a right-handed view... listed so that (s, s+2, s+1) is clockwise from outside in Unity's left-handed frame
        Face(new[] { -hx, y0, -hz }, new[] { hx, y0, -hz }, new[] { hx, y1, -hz }, new[] { -hx, y1, -hz }, 0, 0, -1);   // near (toward the camera)
        Face(new[] { hx, y0, hz }, new[] { -hx, y0, hz }, new[] { -hx, y1, hz }, new[] { hx, y1, hz }, 0, 0, 1);       // far
        Face(new[] { -hx, y0, hz }, new[] { -hx, y0, -hz }, new[] { -hx, y1, -hz }, new[] { -hx, y1, hz }, -1, 0, 0);  // left
        Face(new[] { hx, y0, -hz }, new[] { hx, y0, hz }, new[] { hx, y1, hz }, new[] { hx, y1, -hz }, 1, 0, 0);       // right
        Face(new[] { -hx, y1, -hz }, new[] { hx, y1, -hz }, new[] { hx, y1, hz }, new[] { -hx, y1, hz }, 0, 1, 0);     // top
        Face(new[] { -hx, y0, hz }, new[] { hx, y0, hz }, new[] { hx, y0, -hz }, new[] { -hx, y0, -hz }, 0, -1, 0);    // bottom
        return (p.ToArray(), n.ToArray(), t.ToArray(), idx.ToArray());
    }
}
