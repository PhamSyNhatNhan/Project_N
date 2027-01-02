#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The 3D bodies of a content session (`visualModels`), read under the loading cover (Prepare, a prewarm entry) or when the first body asks: one mesh and its materials for every body of a kind. Parts painted in one colour are joined into one
//     piece with the colour in the corners (one draw); a part with a picture stays its own. The mesh ends with one more piece, all of it, for the slanted shadow. A model that cannot be read is said once and stands as a plain block,
//     so what it belongs to still spawns.
// VI: Thân 3D của phiên nội dung: đọc dưới màn chờ, một lưới dùng chung cho mỗi loại. Mẫu hỏng thì báo một lần và thay bằng khối trơn, entity vẫn được tạo.
public static class PNBodyModels
{
    public sealed class Loaded
    {
        public PNBodyModel Model; public Mesh Mesh; public Material[] Paint; public Material Shade; public float Scale, Bottom; public int Anchor; public bool Broken;
        public readonly List<Texture2D> Pictures = new List<Texture2D>();
    }
    private static readonly Dictionary<PNVisualModelDefinition, Loaded> loaded = new Dictionary<PNVisualModelDefinition, Loaded>(); private static readonly HashSet<EveId> said = new HashSet<EveId>(); private static EveRegistryHub session;
    private static readonly int InkId = Shader.PropertyToID("_Ink"), MainTexId = Shader.PropertyToID("_MainTex");
    public static int Count => loaded.Count;
    public static double LoadMilliseconds { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset() { Release(); said.Clear(); }
    public static void Release()
    {
        foreach (var x in loaded.Values) { Free(x.Mesh); Free(x.Shade); foreach (var m in x.Paint) Free(m); foreach (var t in x.Pictures) Free(t); }
        loaded.Clear(); session = null; LoadMilliseconds = 0;
    }
    private static void Free(UnityEngine.Object o) { if (o != null) UnityEngine.Object.DestroyImmediate(o); }

    // One body at least per call, more while the budget lasts. True when all are there.
    public static bool Prepare(EveRegistryHub hub, double budgetMs)
    {
        if (!hub.Snapshot().ContainsKey(typeof(PNVisualModelDefinition))) return true; var clock = System.Diagnostics.Stopwatch.StartNew(); Adopt(hub);
        foreach (var definition in hub.Get<PNVisualModelDefinition>().Snapshot().Values.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal)) { if (loaded.ContainsKey(definition)) continue; Of(hub, definition); if (clock.Elapsed.TotalMilliseconds >= budgetMs) return false; }
        return true;
    }
    private static void Adopt(EveRegistryHub hub) { if (ReferenceEquals(session, hub)) return; Release(); session = hub; }

    public static Loaded Of(EveRegistryHub hub, PNVisualModelDefinition definition)
    {
        Adopt(hub); if (loaded.TryGetValue(definition, out var found) && found.Mesh != null) return found; var clock = System.Diagnostics.Stopwatch.StartNew(); Loaded made;
        try { var source = definition.Model; int cut = source.Path.LastIndexOf('/'); string folder = cut < 0 ? "" : source.Path.Substring(0, cut + 1); var model = PNGltf.ReadBody(PNVisualPacks.Read(source.Pack, source.Path), x => PNVisualPacks.Read(source.Pack, folder + x), source.ToString()); definition.Check(model); made = Make(hub, definition, model); int open = OpenEdges(model.Mesh); if (open > 0 && said.Add(definition.Id)) Debug.LogWarning("3D body " + definition.Id + ": its mesh is open along " + open + " edges, the ink contour may show gaps there."); }
        catch (Exception error) { if (said.Add(definition.Id)) Debug.LogError("3D body " + definition.Id + " cannot be used (" + error.Message + "); a plain block stands for it."); made = Make(hub, definition, Block(definition)); made.Broken = true; }
        loaded[definition] = made; LoadMilliseconds += clock.Elapsed.TotalMilliseconds; return made;
    }

    private static PNBodyModel Block(PNVisualModelDefinition definition)
    {
        var box = PNGltfWriter.Box(definition.CapsuleRadius * 2, definition.Height, definition.CapsuleRadius * 2); var data = new PNModelData { Positions = box.Positions, Normals = box.Normals, Uvs = box.Uvs }; data.Parts.Add(new PNModelPart { Indices = box.Indices }); data.Materials.Add(new PNModelMaterial { R = .5f, G = .5f, B = .55f }); int n = data.VertexCount;
        var body = new PNBodyModel { Mesh = data, Bones = new[] { new PNBodyBone { Name = "block", Bind = new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 } } }, VertexBones = new int[n * 4], VertexWeights = Enumerable.Range(0, n * 4).Select(i => i % 4 == 0 ? 1f : 0f).ToArray() };
        foreach (var clip in definition.States.Values.Select(x => x.Clip).Distinct()) body.Clips.Add(new PNBodyClip { Name = clip }); return body;
    }

    private static Loaded Make(EveRegistryHub hub, PNVisualModelDefinition definition, PNBodyModel model)
    {
        var result = new Loaded { Model = model }; var data = model.Mesh; int count = data.VertexCount; var rest = model.Posed(model.RestPose()); float low = float.MaxValue, high = float.MinValue; for (int i = 0; i < count; i++) { low = Mathf.Min(low, rest[i * 3 + 1]); high = Mathf.Max(high, rest[i * 3 + 1]); }
        result.Scale = high - low > 1e-5f ? definition.Height / (high - low) : 1; result.Bottom = low;
        Vector3 At(float[] a, int i) => new Vector3(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
        var points = new Vector3[count]; var paint = new Color[count]; var uv = new Vector2[count]; var places = new List<Vector3>(count); var weights = new BoneWeight[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = At(data.Positions, i); paint[i] = Color.white; if (data.Uvs != null) uv[i] = new Vector2(data.Uvs[i * 2], data.Uvs[i * 2 + 1]); places.Add(new Vector3(rest[i * 3], rest[i * 3 + 1] - low, rest[i * 3 + 2]) * result.Scale); int k = i * 4; var b = model.VertexBones; var w = model.VertexWeights;
            weights[i] = new BoneWeight { boneIndex0 = b[k], boneIndex1 = b[k + 1], boneIndex2 = b[k + 2], boneIndex3 = b[k + 3], weight0 = w[k], weight1 = w[k + 1], weight2 = w[k + 2], weight3 = w[k + 3] };
        }
        var plain = new List<int>(); var pieces = new List<(int[] Triangles, Texture2D Picture)>(); var shared = data.Parts.SelectMany(p => p.Indices.Distinct()).GroupBy(x => x).Any(g => g.Count() > 1);
        void Number(PNModelPart part) { foreach (int i in part.Indices) paint[i].a = part.Material / 4f; }      // which material a corner belongs to: a glow names materials
        foreach (var part in data.Parts)
        {
            var m = data.Materials[part.Material]; var colour = new Color(m.R, m.G, m.B); if (m.Image == null && !shared) { foreach (int i in part.Indices) paint[i] = colour; Number(part); plain.AddRange(part.Indices); continue; }
            Texture2D picture = null; if (m.Image != null) { picture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = definition.Id + " " + m.Name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, anisoLevel = 2 }; result.Pictures.Add(picture); if (!picture.LoadImage(m.Image, true)) throw new FormatException(definition.Id + " has a picture that cannot be read."); }
            foreach (int i in part.Indices) paint[i] = colour; Number(part); pieces.Add((part.Indices, picture));
        }
        if (plain.Count > 0) pieces.Insert(0, (plain.ToArray(), null));
        var mesh = new Mesh { name = "PN body " + definition.Id, hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt16 }; mesh.SetVertices(points); mesh.subMeshCount = pieces.Count + 1; for (int i = 0; i < pieces.Count; i++) mesh.SetTriangles(pieces[i].Triangles, i); mesh.SetTriangles(data.Parts.SelectMany(p => p.Indices).ToArray(), pieces.Count);
        if (data.Normals != null) mesh.SetNormals(Enumerable.Range(0, count).Select(i => At(data.Normals, i)).ToArray()); else mesh.RecalculateNormals();
        mesh.SetTangents(Pushes(points, mesh.normals, data)); mesh.SetColors(paint); mesh.SetUVs(0, uv); mesh.SetUVs(1, places); mesh.boneWeights = weights; mesh.bindposes = model.Bones.Select(b => { var m = new Matrix4x4(); for (int i = 0; i < 16; i++) m[i] = b.Bind[i]; return m; }).ToArray(); mesh.RecalculateBounds(); mesh.UploadMeshData(false); result.Mesh = mesh;
        var ink = PNInks.TryFind(hub, definition.Ink, out var own) ? own : PNInks.Puppet(hub); var preset = PNInkBake.PresetOf(hub, ink); var shader = Resources.Load<Shader>("PNVisualModel"); var shade = Resources.Load<Shader>("PNVisualModelShade"); if (shader == null || shade == null) throw new InvalidOperationException("The shaders of 3D bodies are missing.");
        result.Paint = pieces.Select(p => { var m = new Material(shader) { name = mesh.name, hideFlags = HideFlags.HideAndDontSave }; PNInkBake.ApplyLive(m, preset, (float)ink.Value("scale")); m.SetFloat(InkId, definition.Outline); if (p.Picture != null) m.SetTexture(MainTexId, p.Picture); return m; }).ToArray(); result.Shade = new Material(shade) { name = mesh.name + " shade", hideFlags = HideFlags.HideAndDontSave };
        int anchor = definition.Anchor.Length > 0 ? model.BoneIndex(definition.Anchor) : 0; result.Anchor = Mathf.Max(0, anchor); return result;
    }
    // Edges that only one triangle has, corners on one spot taken as one.
    private static int OpenEdges(PNModelData data)
    {
        float size = 1e-5f; foreach (float v in data.Positions) size = Mathf.Max(size, Mathf.Abs(v)); float grid = 20000 / size; var ids = new Dictionary<Vector3Int, int>(); var at = new int[data.VertexCount];
        for (int i = 0; i < at.Length; i++) { var key = Vector3Int.RoundToInt(new Vector3(data.Positions[i * 3], data.Positions[i * 3 + 1], data.Positions[i * 3 + 2]) * grid); if (!ids.TryGetValue(key, out at[i])) ids[key] = at[i] = ids.Count; }
        var edges = new Dictionary<long, int>(); foreach (var part in data.Parts) for (int i = 0; i < part.Indices.Length; i += 3)
        {
            int a = at[part.Indices[i]], b = at[part.Indices[i + 1]], c = at[part.Indices[i + 2]]; if (a == b || b == c || a == c) continue;
            foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) }) { long key = (long)Math.Min(p, q) << 32 | (uint)Math.Max(p, q); edges.TryGetValue(key, out int n); edges[key] = n + 1; }
        }
        return edges.Count(x => x.Value == 1);
    }
    // The way every corner goes out for the contour: the corners that lie on one spot go together, or a hard edge would open.
    private static Vector4[] Pushes(Vector3[] points, Vector3[] normals, PNModelData data)
    {
        var sum = new Dictionary<Vector3Int, Vector3>(); float size = 1e-5f; foreach (var p in points) size = Mathf.Max(size, Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z)); float grid = 20000 / size; Vector3Int Key(Vector3 p) => Vector3Int.RoundToInt(p * grid);
        foreach (var part in data.Parts) for (int i = 0; i < part.Indices.Length; i += 3) for (int k = 0; k < 3; k++)
        {
            Vector3 a = points[part.Indices[i + k]], b = points[part.Indices[i + (k + 1) % 3]] - a, c = points[part.Indices[i + (k + 2) % 3]] - a; var n = Vector3.Cross(b, c); if (n.sqrMagnitude < 1e-20f) continue;
            sum.TryGetValue(Key(a), out var s); sum[Key(a)] = s + n.normalized * Vector3.Angle(b, c);
        }
        return points.Select((p, i) => { var n = sum.TryGetValue(Key(p), out var s) && s.sqrMagnitude > 1e-6f ? s.normalized : normals[i]; return new Vector4(n.x, n.y, n.z, 1); }).ToArray();
    }
}
#endif
