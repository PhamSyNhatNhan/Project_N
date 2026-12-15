#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: The 3D models of the placeables of one content session (Docs/PlaceablePlan.md 3.16, PL4c), loaded under the loading cover like the picture atlas (Prepare, a few milliseconds per call):
//     every model a registered `look.models` names, from a glTF file of its pack (PNGltf) or an asset of a Unity bundle of the session (PNWorldBundleService; only meshes, base colours and base
//     colour textures are taken, shaders and scripts are ignored). Both are copied into one form (PNModelData), checked against PNModelLimits, and made into a Mesh with a smoothed normal in
//     uv3 (the outline pass pushes along it, so split edges do not open) and one material per part (shader PN/PlaceableModel).
//     Ink, "bake what can be baked": the look's placeable ink is baked into a copy of each base colour texture (paper, wash, dry ink; no contour: a texture has no silhouette; PL4c2: no hatching, which the shader draws at one screen angle);
//     the rest is drawn live (PL4c2: the 2D ink bake and a thin contour on the screen, by PNPlaceableModelInk). `"ink": null` draws neither.
//     An entry is a model WITH its ink. A model that cannot be read or passes a limit is said once and the things that show it are drawn as the placeholder marker.
//     Nothing here is sent or saved; every machine loads its own copy.
// VI: Mô hình 3D của vật đặt cho một phiên nội dung: đọc glTF hoặc gói Unity, kiểm giới hạn, dựng lưới và vật liệu; nướng mực vào ảnh màu, phần còn lại vẽ trực tiếp. Hỏng thì vẽ khối đánh dấu.
public static class PNPlaceableModels
{
    public sealed class Model
    {
        public Mesh Mesh;
        public Material[] Materials;
        public Vector3 BottomCentre;   // of the model as read (object space)
        public (float X0, float Y0, float Z0, float X1, float Y1, float Z1) Bounds;
        public readonly List<Texture2D> Textures = new List<Texture2D>();
    }
    private sealed class Entry { public PNLookModel Source; public EveId Ink; public bool Hatch; public string Key; public PNWorldBundleLease Lease; }

    private static EveRegistryHub hub;
    private static readonly List<Entry> pending = new List<Entry>();
    private static readonly Dictionary<string, Model> models = new Dictionary<string, Model>(StringComparer.Ordinal);
    private static readonly HashSet<string> broken = new HashSet<string>(StringComparer.Ordinal);
    private static readonly HashSet<string> warned = new HashSet<string>(StringComparer.Ordinal);
    private static int next;
    private static bool ready;
    private static Shader shader;
    public static bool Ready => ready;
    public static int Count => models.Count;
    public static int BrokenCount => broken.Count;
    public static double LoadMilliseconds { get; private set; }
    public static long MeshBytes { get; private set; }
    public static long TextureBytes { get; private set; }
    public static event Action Changed;
    // A test may serve bundles itself (bundle id -> loaded AssetBundle); the session's PNWorldBundleService otherwise.
    public static Func<string, AssetBundle> BundleOverride;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Release(); hub = null; warned.Clear(); Changed = null; BundleOverride = null; }

    public static string Key(PNPlaceableLook look, PNLookModel model) => model + "|" + (look != null && look.Ink.IsValid ? look.Ink + (look.Hatch ? "|hatch" : "") : "");

    public static IEnumerable<PNPlaceableDefinition> Definitions(EveRegistryHub registry)
        => registry.Instances().Snapshot().Values.OfType<PNPlaceableDefinition>().Where(x => x.Settings.Look != null && x.Settings.Look.IsModel).OrderBy(x => x.Id.ToString(), StringComparer.Ordinal);

    // Loads the models of `registry`, about `budgetMs` per call (one model at least, or a bundle step). `bundles`: the session's bundle service (null when it has none). True when done.
    public static bool Prepare(EveRegistryHub registry, PNWorldBundleService bundles, double budgetMs)
    {
        if (registry == null) throw new ArgumentNullException(nameof(registry));
        if (!ReferenceEquals(hub, registry))
        {
            Release(); hub = registry;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in Definitions(registry))
            {
                var look = definition.Settings.Look;
                foreach (var model in look.Models)
                {
                    var key = Key(look, model);
                    if (seen.Add(key)) pending.Add(new Entry { Source = model, Ink = look.Ink, Hatch = look.Hatch, Key = key });
                }
            }
        }
        if (ready) return true;
        var clock = System.Diagnostics.Stopwatch.StartNew(); int done = 0;
        while (next < pending.Count && (done == 0 || clock.Elapsed.TotalMilliseconds < budgetMs))
        {
            var entry = pending[next];
            try
            {
                PNModelData data; Texture[] textures;
                if (entry.Source.IsBundle)
                {
                    var bundle = Bundle(entry, bundles);
                    if (bundle == null) { LoadMilliseconds += clock.Elapsed.TotalMilliseconds; return false; }   // still loading
                    (data, textures) = FromBundle(bundle, entry.Source);
                }
                else
                {
                    var source = entry.Source;
                    var file = PNVisualPacks.Read(source.Pack, source.Path);
                    string folder = source.Path.Contains("/") ? source.Path.Substring(0, source.Path.LastIndexOf('/') + 1) : "";
                    data = PNGltf.Read(file, relative => PNVisualPacks.Read(source.Pack, folder + relative), source.ToString());
                    textures = null;
                }
                models[entry.Key] = Make(entry, data, textures, registry);
            }
            catch (Exception error)
            {
                broken.Add(entry.Key);
                if (warned.Add(entry.Key)) Debug.LogWarning("Placeable model " + entry.Source + " cannot be used (" + error.Message + "); the things that show it are drawn as markers.");
            }
            finally
            {
                if (pending.Count > next && pending[next] == entry && (models.ContainsKey(entry.Key) || broken.Contains(entry.Key))) { entry.Lease?.Dispose(); entry.Lease = null; next++; done++; }
            }
        }
        LoadMilliseconds += clock.Elapsed.TotalMilliseconds;
        if (next < pending.Count) return false;
        ready = true;
        try { Changed?.Invoke(); } catch (Exception error) { Debug.LogException(error); }
        return true;
    }

    // The bundle of an entry once loaded; null while it loads.
    private static AssetBundle Bundle(Entry entry, PNWorldBundleService bundles)
    {
        if (BundleOverride != null) return BundleOverride(entry.Source.Bundle) ?? throw new InvalidOperationException("bundle " + entry.Source.Bundle + " is not available");
        if (bundles == null) throw new InvalidOperationException("this session has no asset bundles (bundles are PC content packs only)");
        if (entry.Lease == null) entry.Lease = bundles.Acquire(entry.Source.Bundle);
        return entry.Lease.Ready ? entry.Lease.Bundle : null;
    }

    // A prefab (every MeshFilter under it, placed as in the prefab) or a Mesh; mesh data must be readable (Read/Write on at import). Unity's forward (+Z) is turned toward the camera.
    private static (PNModelData, Texture[]) FromBundle(AssetBundle bundle, PNLookModel source)
    {
        string what = source.ToString();
        var asset = bundle.LoadAsset(source.Asset);
        if (asset == null) throw new InvalidOperationException(what + " is not in the bundle");
        var pieces = new List<(Mesh Mesh, Material[] Materials, Matrix4x4 Matrix)>();
        if (asset is GameObject go)
        {
            var root = go.transform.worldToLocalMatrix;
            foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                var renderer = filter.GetComponent<MeshRenderer>();
                pieces.Add((filter.sharedMesh, renderer != null ? renderer.sharedMaterials : new Material[0], root * filter.transform.localToWorldMatrix));
            }
        }
        else if (asset is Mesh mesh) pieces.Add((mesh, new Material[0], Matrix4x4.identity));
        else throw new InvalidOperationException(what + " is a " + asset.GetType().Name + ", not a prefab or mesh");
        if (pieces.Count == 0) throw new InvalidOperationException(what + " has no mesh");
        var turn = Matrix4x4.Rotate(Quaternion.Euler(0, 180, 0));
        var data = new PNModelData();
        var positions = new List<float>(); var normals = new List<float>(); var uvs = new List<float>();
        var byMaterial = new Dictionary<Material, List<int>>(); var order = new List<Material>(); var noMaterial = new List<int>();
        foreach (var (mesh, materials, local) in pieces)
        {
            if (!mesh.isReadable) throw new InvalidOperationException(what + ": mesh " + mesh.name + " is not readable (turn Read/Write on before building the bundle)");
            if (positions.Count / 3 + mesh.vertexCount > PNModelLimits.MaxVertices) throw new FormatException(what + " has more than " + PNModelLimits.MaxVertices + " vertices.");
            var m = turn * local; var nm = m.inverse.transpose; bool mirrored = m.determinant < 0;
            int start = positions.Count / 3;
            var v = mesh.vertices; var n = mesh.normals; var t = mesh.uv;
            for (int i = 0; i < v.Length; i++)
            {
                var p = m.MultiplyPoint3x4(v[i]); positions.Add(p.x); positions.Add(p.y); positions.Add(p.z);
                var q = n.Length == v.Length ? nm.MultiplyVector(n[i]).normalized : Vector3.zero; normals.Add(q.x); normals.Add(q.y); normals.Add(q.z);
                var w = t.Length == v.Length ? t[i] : Vector2.zero; uvs.Add(w.x); uvs.Add(w.y);
            }
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) throw new FormatException(what + " has a part that is not triangles.");
                var material = s < materials.Length ? materials[s] : null;
                List<int> list;
                if (material == null) list = noMaterial;
                else if (!byMaterial.TryGetValue(material, out list)) { byMaterial[material] = list = new List<int>(); order.Add(material); }
                var tri = mesh.GetTriangles(s);
                for (int i = 0; i < tri.Length; i += 3)
                {
                    if (mirrored) { list.Add(start + tri[i]); list.Add(start + tri[i + 2]); list.Add(start + tri[i + 1]); }
                    else { list.Add(start + tri[i]); list.Add(start + tri[i + 1]); list.Add(start + tri[i + 2]); }
                }
            }
        }
        data.Positions = positions.ToArray(); data.Normals = normals.ToArray(); data.Uvs = uvs.ToArray();
        var textures = new List<Texture>();
        foreach (var material in order)
        {
            var colour = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
            var texture = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
            if (texture != null && (texture.width > PNModelLimits.MaxPicture || texture.height > PNModelLimits.MaxPicture)) throw new FormatException(what + " has a texture of " + texture.width + " x " + texture.height + ", larger than " + PNModelLimits.MaxPicture + ".");
            bool cutout = material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") > .5f || material.renderQueue >= (int)RenderQueue.AlphaTest && material.renderQueue < (int)RenderQueue.GeometryLast;
            data.Parts.Add(new PNModelPart { Material = data.Materials.Count, Indices = byMaterial[material].ToArray() });
            data.Materials.Add(new PNModelMaterial { R = colour.r, G = colour.g, B = colour.b, A = colour.a, Cutout = cutout, Name = material.name });
            textures.Add(texture);
        }
        if (noMaterial.Count > 0) { data.Parts.Add(new PNModelPart { Material = data.Materials.Count, Indices = noMaterial.ToArray() }); data.Materials.Add(new PNModelMaterial()); textures.Add(null); }
        data.Check(what);
        return (data, textures.ToArray());
    }

    private static Model Make(Entry entry, PNModelData data, Texture[] bundleTextures, EveRegistryHub registry)
    {
        if (shader == null) shader = Shader.Find("PN/PlaceableModel");
        if (shader == null) throw new InvalidOperationException("shader PN/PlaceableModel is missing");
        var result = new Model { Bounds = data.Bounds() };
        var b = result.Bounds;
        result.BottomCentre = new Vector3((b.X0 + b.X1) * .5f, b.Y0, (b.Z0 + b.Z1) * .5f);
        int count = data.VertexCount;
        var vertices = new Vector3[count]; for (int i = 0; i < count; i++) vertices[i] = new Vector3(data.Positions[i * 3], data.Positions[i * 3 + 1], data.Positions[i * 3 + 2]);
        var mesh = new Mesh { name = "model " + entry.Source, hideFlags = HideFlags.HideAndDontSave, indexFormat = count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        mesh.vertices = vertices;
        if (data.Uvs != null) { var uv = new Vector2[count]; for (int i = 0; i < count; i++) uv[i] = new Vector2(data.Uvs[i * 2], data.Uvs[i * 2 + 1]); mesh.uv = uv; }
        mesh.subMeshCount = data.Parts.Count;
        for (int s = 0; s < data.Parts.Count; s++) mesh.SetTriangles(data.Parts[s].Indices, s, false);
        bool given = data.Normals != null && Enumerable.Range(0, count).All(i => data.Normals[i * 3] != 0 || data.Normals[i * 3 + 1] != 0 || data.Normals[i * 3 + 2] != 0);
        if (given) { var normals = new Vector3[count]; for (int i = 0; i < count; i++) normals[i] = new Vector3(data.Normals[i * 3], data.Normals[i * 3 + 1], data.Normals[i * 3 + 2]); mesh.normals = normals; }
        else mesh.RecalculateNormals();
        mesh.RecalculateBounds(); mesh.UploadMeshData(true);
        MeshBytes += (long)count * (12 + 12 + 8 + 12) + data.Parts.Sum(p => (long)p.Indices.Length) * (count > 65000 ? 4 : 2);
        result.Mesh = mesh;

        PNPlaceableInkDefinition ink = null;
        if (entry.Ink.IsValid && !registry.PlaceableInks().TryGet(entry.Ink, out ink) && warned.Add("ink|" + entry.Ink))
            Debug.LogWarning("Placeable ink " + entry.Ink + " is not registered; models that name it are drawn without ink.");
        float extent = Mathf.Max(b.X1 - b.X0, b.Y1 - b.Y0, b.Z1 - b.Z0, .01f);
        result.Materials = new Material[data.Parts.Count];
        for (int s = 0; s < data.Parts.Count; s++)
        {
            var source = data.Materials[data.Parts[s].Material];
            var material = new Material(shader) { name = "PN Placeable Model " + source.Name, hideFlags = HideFlags.HideAndDontSave, enableInstancing = true, renderQueue = (int)RenderQueue.AlphaTest };
            material.SetColor("_BaseColor", new Color(source.R, source.G, source.B, source.A));
            material.SetFloat("_Cutoff", source.Cutout ? .5f : 0f);
            Texture2D texture = null;
            if (source.Image != null)
            {
                var read = new Texture2D(2, 2, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    if (!read.LoadImage(source.Image, false)) throw new FormatException("a texture is not a readable PNG or JPEG");
                    if (read.width > PNModelLimits.MaxPicture || read.height > PNModelLimits.MaxPicture) throw new FormatException("a texture is larger than " + PNModelLimits.MaxPicture);
                    texture = Copy(read, ink, extent);
                }
                finally { UnityEngine.Object.DestroyImmediate(read); }
            }
            else if (bundleTextures != null && bundleTextures[s] != null) texture = Copy(bundleTextures[s], ink, extent);
            if (texture != null) { result.Textures.Add(texture); material.SetTexture("_MainTex", texture); TextureBytes += (long)texture.width * texture.height * 4 * 4 / 3; }
            // PL4c2 B: the whole ink is the 2D bake run on the screen (PNPlaceableModelInk); the material only names the ink's row in its table (0 = no ink)
            material.SetFloat("_InkIndex", ink != null ? PNPlaceableModelInk.IndexOf(entry.Ink.ToString(), ink, entry.Hatch) : 0);
            result.Materials[s] = material;
        }
        return result;
    }

    // A copy of `source` (any texture, readable or not, from a pack or a bundle), mipmapped, repeating. PL4c2 B: no ink is baked into it any more (the screen ink does paper, wash,
    // dry ink, hatching if the look asks for it, and the contour); `ink` and `extentMetres` are kept for the call sites.
    private static Texture2D Copy(Texture source, PNPlaceableInkDefinition ink, float extentMetres)
    {
        int w = source.width, h = source.height;
        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); var previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(w, h, TextureFormat.RGBA32, true, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, name = "PN Placeable Model Texture" };
            copy.ReadPixels(new Rect(0, 0, w, h), 0, 0); copy.Apply(true, true);
            return copy;
        }
        finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(rt); }
    }

    public static bool TryGet(PNPlaceableLook look, PNLookModel model, out Model result)
    {
        result = null;
        return look != null && models.TryGetValue(Key(look, model), out result);
    }

    // True when every model of a definition's look loaded (otherwise it is drawn as the marker).
    public static bool Drawable(PNPlaceableDefinition definition)
    {
        var look = definition?.Settings.Look;
        if (look == null || !look.IsModel || !ready) return false;
        foreach (var model in look.Models) if (!models.ContainsKey(Key(look, model))) return false;
        return true;
    }

    // A tool's small picture of a pack's model (glTF; null for a bundle's model, which the Editor does not load): `size` pixels square, seen like the game's camera sees it (parallel, pitch 50),
    // turned by `turns` quarters, its flat face tones but no ink. The session's loaded models are not touched. The caller owns the texture.
    public static Texture2D Picture(PNLookModel source, int turns, int size)
    {
        if (source.IsBundle) return null;
        string folder = source.Path.Contains("/") ? source.Path.Substring(0, source.Path.LastIndexOf('/') + 1) : "";
        long meshBytes = MeshBytes, textureBytes = TextureBytes;
        var model = Make(new Entry { Source = source }, PNGltf.Read(PNVisualPacks.Read(source.Pack, source.Path), relative => PNVisualPacks.Read(source.Pack, folder + relative), source.ToString()), null, null);
        MeshBytes = meshBytes; TextureBytes = textureBytes;
        int solid = Shader.PropertyToID("_PNModelSolid"), shade = Shader.PropertyToID("_PNShade"), fade = Shader.PropertyToID("_PNLookFadeDepth");
        Vector4 solidWas = Shader.GetGlobalVector(solid), shadeWas = Shader.GetGlobalVector(shade), fadeWas = Shader.GetGlobalVector(fade);
        var previous = RenderTexture.active; var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, 4); var commands = new CommandBuffer { name = "PN model picture" };
        try
        {
            var turn = Quaternion.Euler(0, 90f * turns, 0); var tilt = Quaternion.Euler(50, 0, 0); var b = model.Bounds; var middle = new Vector3(b.X0 + b.X1, b.Y0 + b.Y1, b.Z0 + b.Z1) * .5f;
            var box = new Bounds(); // of the turned model, as the tilted camera sees it
            for (int i = 0; i < 8; i++) box.Encapsulate(Quaternion.Inverse(tilt) * (turn * (new Vector3((i & 1) == 0 ? b.X0 : b.X1, (i & 2) == 0 ? b.Y0 : b.Y1, (i & 4) == 0 ? b.Z0 : b.Z1) - middle)));
            float half = Mathf.Max(box.extents.x, box.extents.y, .01f) * 1.04f, reach = box.extents.z + 1f;
            var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.TRS(tilt * new Vector3(0, 0, -reach), tilt, Vector3.one).inverse;
            commands.SetRenderTarget(target); commands.ClearRenderTarget(true, true, Color.clear);
            commands.SetViewProjectionMatrices(view, Matrix4x4.Ortho(-half, half, -half, half, 0, reach * 2));
            commands.SetGlobalVector(solid, new Vector4(0, 1, 0, 0)); commands.SetGlobalVector(shade, new Vector4(PNDrawnShadows.Direction.x, PNDrawnShadows.Direction.y, 0, 0)); commands.SetGlobalVector(fade, Vector4.zero);
            for (int s = 0; s < model.Materials.Length; s++) commands.DrawMesh(model.Mesh, Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-middle), model.Materials[s], s, model.Materials[s].FindPass("Model"));
            Graphics.ExecuteCommandBuffer(commands);
            var plain = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                Graphics.Blit(target, plain); RenderTexture.active = plain;
                var picture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, name = "picture of " + source };
                picture.ReadPixels(new Rect(0, 0, size, size), 0, 0); picture.Apply(false, false); return picture;
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(plain); }
        }
        finally
        {
            RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); commands.Release(); Free(model);
            Shader.SetGlobalVector(solid, solidWas); Shader.SetGlobalVector(shade, shadeWas); Shader.SetGlobalVector(fade, fadeWas);
        }
    }

    public static void Invalidate() { Release(); hub = null; }

    private static void Free(Model model)
    {
        if (model.Mesh != null) UnityEngine.Object.DestroyImmediate(model.Mesh);
        foreach (var m in model.Materials ?? new Material[0]) if (m != null) UnityEngine.Object.DestroyImmediate(m);
        foreach (var t in model.Textures) if (t != null) UnityEngine.Object.DestroyImmediate(t);
    }

    public static void Release()
    {
        PNPlaceableModelInk.ResetInks();
        foreach (var entry in pending) { try { entry.Lease?.Dispose(); } catch (Exception error) { Debug.LogWarning("Placeable model bundle release: " + error.Message); } entry.Lease = null; }
        foreach (var model in models.Values) Free(model);
        models.Clear(); broken.Clear(); pending.Clear(); next = 0; ready = false; LoadMilliseconds = 0; MeshBytes = 0; TextureBytes = 0;
    }
}
#endif
