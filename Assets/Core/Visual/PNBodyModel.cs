using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

// EN: The 3D model of a body that moves (Docs/Entity3DPlan.md 5.3): geometry as PNModelData, plus bones, weights and motions, read from a glTF file by PNGltf.ReadBody (pure C#, checked by the smoke suite).
//     Game coordinates as PNModelData: x right, y up, z away from the camera; the model's forward (glTF +Z) faces -z. The file's own skeleton is kept: bones in an order where a parent always comes first, each with
//     its rest translation, rotation (x, y, z, w) and scale; `Bind` takes a vertex of the file into the bone (glTF's inverse bind matrix; column-major). A mesh without a skin hangs on its own node as on one bone.
//     Motions: translation, rotation and scale of a bone, glTF's three interpolations. Morph targets, a second skin and more than four weights a vertex are not read (the last two are refused, with the reason).
// VI: Mẫu 3D của một thân có cử động: lưới, xương, trọng số, động tác, đọc từ glTF. Tọa độ của game; xương cha luôn đứng trước con.
public static class PNBodyLimits
{
    public const int MaxVertices = 12000, MaxBones = 64, MaxClips = 32, MaxKeyNumbers = 400000;
    public const float MaxClipSeconds = 120;
}

public sealed class PNBodyBone
{
    public string Name; public int Parent = -1;
    public readonly float[] Rest = { 0, 0, 0, 0, 0, 0, 1, 1, 1, 1 };   // translation, rotation, scale
    public float[] Bind;
}

public enum PNBodyChannelKind { Translation = 0, Rotation = 3, Scale = 7 }   // where its numbers lie in a bone's ten
public enum PNBodyCurve { Linear, Step, Cubic }

public sealed class PNBodyChannel
{
    public int Bone; public PNBodyChannelKind Kind; public PNBodyCurve Curve; public float[] Times; public float[] Values;   // cubic: in-tangent, value, out-tangent per key
    public int Width => Kind == PNBodyChannelKind.Rotation ? 4 : 3;

    // Writes the value at `time` into the bone's numbers; before the first key the first value, after the last the last.
    public void Sample(float time, float[] pose)
    {
        int w = Width, at = Bone * PNBodyModel.Stride + (int)Kind, keys = Times.Length, cubic = Curve == PNBodyCurve.Cubic ? 1 : 0, per = cubic == 1 ? 3 * w : w;
        if (keys == 1 || time <= Times[0]) { Array.Copy(Values, cubic * w, pose, at, w); return; }
        if (time >= Times[keys - 1]) { Array.Copy(Values, (keys - 1) * per + cubic * w, pose, at, w); return; }
        int lo = 0, hi = keys - 1; while (hi - lo > 1) { int mid = (lo + hi) / 2; if (Times[mid] <= time) lo = mid; else hi = mid; }
        int a = lo * per, b = hi * per; if (Curve == PNBodyCurve.Step) { Array.Copy(Values, a, pose, at, w); return; }
        float span = Times[hi] - Times[lo], k = span > 0 ? (time - Times[lo]) / span : 1;
        if (cubic == 1)
        {
            float k2 = k * k, k3 = k2 * k, h0 = 2 * k3 - 3 * k2 + 1, h1 = (k3 - 2 * k2 + k) * span, h2 = 3 * k2 - 2 * k3, h3 = (k3 - k2) * span;
            for (int i = 0; i < w; i++) pose[at + i] = h0 * Values[a + w + i] + h1 * Values[a + 2 * w + i] + h2 * Values[b + w + i] + h3 * Values[b + i];
            if (w == 4) PNBodyModel.Normalize(pose, at);
        }
        else if (w == 4) PNBodyModel.Slerp(Values, a, Values, b, k, pose, at);
        else for (int i = 0; i < w; i++) pose[at + i] = Values[a + i] + (Values[b + i] - Values[a + i]) * k;
    }
}

public sealed class PNBodyClip { public string Name; public float Duration; public readonly List<PNBodyChannel> Channels = new List<PNBodyChannel>(); }

public sealed class PNBodyModel
{
    public const int Stride = 10;              // numbers of one bone in a pose: translation 3, rotation 4, scale 3
    public PNModelData Mesh;
    public int[] VertexBones;                  // four a vertex
    public float[] VertexWeights;              // four a vertex, together 1, the greatest first
    public PNBodyBone[] Bones;
    public readonly List<PNBodyClip> Clips = new List<PNBodyClip>();
    public int BoneIndex(string name) { for (int i = 0; i < Bones.Length; i++) if (Bones[i].Name == name) return i; return -1; }
    public PNBodyClip Clip(string name) => Clips.FirstOrDefault(x => x.Name == name);
    public float[] RestPose() { var pose = new float[Bones.Length * Stride]; for (int i = 0; i < Bones.Length; i++) Array.Copy(Bones[i].Rest, 0, pose, i * Stride, Stride); return pose; }

    // The matrix (column-major 4 x 4) of every bone in the model's space for a pose.
    public double[][] World(float[] pose)
    {
        var world = new double[Bones.Length][];
        for (int i = 0; i < Bones.Length; i++) { var local = Matrix(pose, i * Stride); world[i] = Bones[i].Parent < 0 ? local : PNGltf.Multiply(world[Bones[i].Parent], local); }
        return world;
    }
    // Every vertex where a pose puts it (x, y, z): what the card draws, for the checks and the size of the standing model.
    public float[] Posed(float[] pose)
    {
        var world = World(pose); var skin = new double[Bones.Length][]; for (int i = 0; i < skin.Length; i++) skin[i] = PNGltf.Multiply(world[i], Bones[i].Bind.Select(x => (double)x).ToArray());
        var p = Mesh.Positions; var result = new float[p.Length];
        for (int v = 0; v < Mesh.VertexCount; v++)
        {
            double x = 0, y = 0, z = 0;
            for (int k = 0; k < 4; k++) { double w = VertexWeights[v * 4 + k]; if (w <= 0) continue; var q = PNGltf.Transform(skin[VertexBones[v * 4 + k]], p[v * 3], p[v * 3 + 1], p[v * 3 + 2], 1); x += q.X * w; y += q.Y * w; z += q.Z * w; }
            result[v * 3] = (float)x; result[v * 3 + 1] = (float)y; result[v * 3 + 2] = (float)z;
        }
        return result;
    }
    private static double[] Matrix(float[] p, int o) => PNGltf.Compose(new double[] { p[o], p[o + 1], p[o + 2] }, new double[] { p[o + 3], p[o + 4], p[o + 5], p[o + 6] }, new double[] { p[o + 7], p[o + 8], p[o + 9] });

    public static void Normalize(float[] q, int o)
    {
        double l = Math.Sqrt((double)q[o] * q[o] + (double)q[o + 1] * q[o + 1] + (double)q[o + 2] * q[o + 2] + (double)q[o + 3] * q[o + 3]);
        if (l < 1e-9) { q[o] = q[o + 1] = q[o + 2] = 0; q[o + 3] = 1; return; } for (int i = 0; i < 4; i++) q[o + i] = (float)(q[o + i] / l);
    }
    // The shorter way round between two rotations. `to` may be `a`'s own array.
    public static void Slerp(float[] a, int i, float[] b, int j, float k, float[] to, int at)
    {
        double dot = 0; for (int n = 0; n < 4; n++) dot += (double)a[i + n] * b[j + n]; double sign = dot < 0 ? -1 : 1; dot = Math.Min(1, Math.Abs(dot)); double wa = 1 - k, wb = k;
        if (dot < .9995) { double angle = Math.Acos(dot), s = Math.Sin(angle); wa = Math.Sin((1 - k) * angle) / s; wb = Math.Sin(k * angle) / s; }
        for (int n = 0; n < 4; n++) to[at + n] = (float)(a[i + n] * wa + b[j + n] * wb * sign); Normalize(to, at);
    }
    // Goes from one pose to another: `to` += (from - to) * (1 - k), rotations the short way.
    public static void Blend(float[] from, float[] to, float k)
    {
        for (int o = 0; o < to.Length; o += Stride) { for (int i = 0; i < Stride; i++) if (i < 3 || i > 6) to[o + i] = from[o + i] + (to[o + i] - from[o + i]) * k; Slerp(from, o + 3, to, o + 3, k, to, o + 3); }
    }
}

public static partial class PNGltf
{
    // A moving body. Same file rules as Read (limits, no required extension, files only inside the pack).
    public static PNBodyModel ReadBody(byte[] file, Func<string, byte[]> readRelative, string what)
    {
        var (json, bin) = Open(file, what); var (nodes, roots) = Nodes(json, what); var c = new Context { Json = json, Bin = bin, ReadRelative = readRelative, What = what };
        var parent = new Dictionary<int, int>(); var order = new List<int>();
        void Walk(int index, int from, int depth)
        {
            if (index < 0 || index >= nodes.Count) throw new FormatException(what + " names a node it does not have.");
            if (depth > PNModelLimits.MaxDepth || parent.ContainsKey(index)) throw new FormatException(what + " has nodes nested too deep or repeated.");
            parent[index] = from; order.Add(index); foreach (var child in nodes[index]["children"] as JArray ?? new JArray()) Walk((int)child, index, depth + 1);
        }
        foreach (int root in roots) Walk(root, -1, 0);

        // the skeleton: the joints of the one skin, the nodes of meshes without a skin, and everything above them
        var skins = json["skins"] as JArray ?? new JArray(); var drawn = order.Where(i => nodes[i]["mesh"] != null).ToList(); var used = drawn.Where(i => nodes[i]["skin"] != null).Select(i => (int)nodes[i]["skin"]).Distinct().ToList();
        if (used.Count > 1) throw new FormatException(what + " has more than one skin; join its meshes on one skeleton.");
        var joints = Array.Empty<int>(); float[] binds = null;
        if (used.Count == 1)
        {
            if (used[0] < 0 || used[0] >= skins.Count) throw new FormatException(what + " names a skin it does not have."); var skin = (JObject)skins[used[0]];
            joints = (skin["joints"] as JArray ?? new JArray()).Select(x => (int)x).ToArray(); if (joints.Length == 0 || joints.Distinct().Count() != joints.Length) throw new FormatException(what + " has a skin without joints, or one named twice.");
            if (joints.Any(j => !parent.ContainsKey(j))) throw new FormatException(what + " has a joint outside its scene.");
            if (skin["inverseBindMatrices"] != null) { binds = Accessor(c, (int)skin["inverseBindMatrices"], 16); if (binds.Length < joints.Length * 16) throw new FormatException(what + " has fewer bind matrices than joints."); }
        }
        var needed = new HashSet<int>(); foreach (int i in joints.Concat(drawn.Where(i => nodes[i]["skin"] == null))) for (int n = i; n >= 0 && needed.Add(n); n = parent[n]) { }
        var boneNodes = order.Where(needed.Contains).ToList(); if (boneNodes.Count > PNBodyLimits.MaxBones) throw new FormatException(what + " has " + boneNodes.Count + " bones, more than " + PNBodyLimits.MaxBones + ".");
        var boneOf = new Dictionary<int, int>(); var bones = new List<PNBodyBone>();
        foreach (int n in boneNodes)
        {
            var node = (JObject)nodes[n]; var bone = new PNBodyBone { Name = (string)node["name"] ?? "node" + n, Parent = parent[n] < 0 ? -1 : boneOf[parent[n]], Bind = Turned(Identity()) };
            if (bones.Any(x => x.Name == bone.Name)) throw new FormatException(what + " has two bones named " + bone.Name + "."); Rest(node, bone.Rest, what); boneOf[n] = bones.Count; bones.Add(bone);
        }
        for (int j = 0; j < joints.Length; j++) if (binds != null) bones[boneOf[joints[j]]].Bind = Turned(binds.Skip(j * 16).Take(16).Select(x => (double)x).ToArray());

        // the meshes, as they are in the file: a skinned mesh stands where its bones put it, its node says nothing (glTF's rule)
        var positions = new List<float>(); var normals = new List<float>(); var uvs = new List<float>(); var vertexBones = new List<int>(); var weights = new List<float>(); bool missingNormals = false, anyUvs = false; var byMaterial = new SortedDictionary<int, List<int>>(); var meshes = json["meshes"] as JArray ?? new JArray();
        foreach (int n in drawn)
        {
            int m = (int)nodes[n]["mesh"]; bool skinned = nodes[n]["skin"] != null; if (m < 0 || m >= meshes.Count) throw new FormatException(what + " names a mesh it does not have.");
            if (!skinned && joints.Contains(n)) throw new FormatException(what + " hangs a mesh on a joint itself; give the mesh its own node under it.");
            foreach (JObject primitive in meshes[m]["primitives"] as JArray ?? new JArray())
            {
                if (primitive["mode"] != null && (int)primitive["mode"] != 4) throw new FormatException(what + " has a primitive that is not triangles.");
                var a = primitive["attributes"] as JObject; if (a?["POSITION"] == null) throw new FormatException(what + " has a primitive without positions.");
                if (a["JOINTS_1"] != null) throw new FormatException(what + " has more than four weights a vertex; export with at most four.");
                var p = Accessor(c, (int)a["POSITION"], 3); int count = p.Length / 3, start = positions.Count / 3; if (start + count > PNBodyLimits.MaxVertices) throw new FormatException(what + " has more than " + PNBodyLimits.MaxVertices + " vertices.");
                var nn = a["NORMAL"] != null ? Accessor(c, (int)a["NORMAL"], 3) : null; var t = a["TEXCOORD_0"] != null ? Accessor(c, (int)a["TEXCOORD_0"], 2) : null; float[] js = null, ws = null;
                if (skinned) { if (a["JOINTS_0"] == null || a["WEIGHTS_0"] == null) throw new FormatException(what + " has a skinned mesh without joints or weights."); js = Accessor(c, (int)a["JOINTS_0"], 4); ws = Accessor(c, (int)a["WEIGHTS_0"], 4); }
                if (nn != null && nn.Length != p.Length || t != null && t.Length / 2 != count || js != null && (js.Length != count * 4 || ws.Length != count * 4)) throw new FormatException(what + " has attributes of different lengths.");
                missingNormals |= nn == null; anyUvs |= t != null;
                for (int i = 0; i < count; i++)
                {
                    positions.Add(p[i * 3]); positions.Add(p[i * 3 + 1]); positions.Add(-p[i * 3 + 2]); normals.Add(nn != null ? nn[i * 3] : 0); normals.Add(nn != null ? nn[i * 3 + 1] : 0); normals.Add(nn != null ? -nn[i * 3 + 2] : 0);
                    uvs.Add(t != null ? t[i * 2] : 0); uvs.Add(t != null ? 1 - t[i * 2 + 1] : 0);
                    if (js == null) { vertexBones.AddRange(new[] { boneOf[n], 0, 0, 0 }); weights.AddRange(new[] { 1f, 0, 0, 0 }); continue; }
                    var four = Enumerable.Range(0, 4).Select(k => (Joint: (int)js[i * 4 + k], Weight: ws[i * 4 + k])).OrderByDescending(x => x.Weight).ToArray(); float sum = four.Sum(x => x.Weight);
                    if (!(sum > 1e-5f) || float.IsInfinity(sum) || four.Any(x => x.Weight < 0 || x.Weight > 0 && x.Joint >= joints.Length)) throw new FormatException(what + " has a vertex that hangs on no bone, or on one it does not have.");
                    foreach (var x in four) { vertexBones.Add(x.Weight > 0 ? boneOf[joints[x.Joint]] : 0); weights.Add(x.Weight / sum); }
                }
                var indices = primitive["indices"] != null ? Accessor(c, (int)primitive["indices"], 1).Select(x => (int)x).ToArray() : Enumerable.Range(0, count).ToArray(); if (indices.Length % 3 != 0) throw new FormatException(what + " has a triangle list whose length is not a multiple of 3.");
                int material = primitive["material"] != null ? (int)primitive["material"] : -1; if (!byMaterial.TryGetValue(material, out var list)) byMaterial[material] = list = new List<int>();
                for (int i = 0; i < indices.Length; i += 3) { for (int k = 0; k < 3; k++) if (indices[i + k] < 0 || indices[i + k] >= count) throw new FormatException(what + " has an index outside its vertices."); list.Add(start + indices[i]); list.Add(start + indices[i + 2]); list.Add(start + indices[i + 1]); }
            }
        }
        var mesh = new PNModelData { Positions = positions.ToArray(), Normals = missingNormals ? null : normals.ToArray(), Uvs = anyUvs ? uvs.ToArray() : null }; var materials = json["materials"] as JArray ?? new JArray();
        foreach (var pair in byMaterial) { mesh.Parts.Add(new PNModelPart { Material = mesh.Materials.Count, Indices = pair.Value.ToArray() }); mesh.Materials.Add(Material(c, pair.Key, materials, what)); }
        mesh.Check(what);
        var body = new PNBodyModel { Mesh = mesh, Bones = bones.ToArray(), VertexBones = vertexBones.ToArray(), VertexWeights = weights.ToArray() };
        Motions(c, body, boneOf, what); return body;
    }

    private static void Motions(Context c, PNBodyModel body, Dictionary<int, int> boneOf, string what)
    {
        var animations = c.Json["animations"] as JArray ?? new JArray(); if (animations.Count > PNBodyLimits.MaxClips) throw new FormatException(what + " has more than " + PNBodyLimits.MaxClips + " motions."); long numbers = 0;
        for (int n = 0; n < animations.Count; n++)
        {
            var source = (JObject)animations[n]; var clip = new PNBodyClip { Name = (string)source["name"] ?? "motion" + n }; var samplers = source["samplers"] as JArray ?? new JArray(); if (body.Clip(clip.Name) != null) throw new FormatException(what + " has two motions named " + clip.Name + ".");
            foreach (var token in source["channels"] as JArray ?? new JArray())
            {
                var target = token["target"]; string path = (string)target?["path"]; if (target?["node"] == null || !boneOf.TryGetValue((int)target["node"], out int bone)) continue;   // moves something that is not drawn
                PNBodyChannelKind kind; if (path == "translation") kind = PNBodyChannelKind.Translation; else if (path == "rotation") kind = PNBodyChannelKind.Rotation; else if (path == "scale") kind = PNBodyChannelKind.Scale; else continue;   // morph weights
                int s = token["sampler"] != null ? (int)token["sampler"] : -1; if (s < 0 || s >= samplers.Count) throw new FormatException(what + " motion " + clip.Name + " names a sampler it does not have."); var sampler = (JObject)samplers[s];
                string how = (string)sampler["interpolation"] ?? "LINEAR"; var channel = new PNBodyChannel { Bone = bone, Kind = kind, Curve = how == "LINEAR" ? PNBodyCurve.Linear : how == "STEP" ? PNBodyCurve.Step : how == "CUBICSPLINE" ? PNBodyCurve.Cubic : throw new FormatException(what + " motion " + clip.Name + " has an unknown interpolation " + how + ".") };
                if (clip.Channels.Any(x => x.Bone == bone && x.Kind == kind)) throw new FormatException(what + " motion " + clip.Name + " moves " + body.Bones[bone].Name + " twice in the same way.");
                channel.Times = Accessor(c, (int)sampler["input"], 1); channel.Values = Accessor(c, (int)sampler["output"], channel.Width); numbers += channel.Times.Length + channel.Values.Length;
                if (numbers > PNBodyLimits.MaxKeyNumbers) throw new FormatException(what + " has too many motion keys; export with fewer samples.");
                if (channel.Times.Length == 0 || channel.Values.Length != channel.Times.Length * channel.Width * (channel.Curve == PNBodyCurve.Cubic ? 3 : 1)) throw new FormatException(what + " motion " + clip.Name + " has keys and values of different lengths.");
                for (int i = 0; i < channel.Times.Length; i++) if (!(channel.Times[i] >= 0 && channel.Times[i] <= PNBodyLimits.MaxClipSeconds) || i > 0 && !(channel.Times[i] > channel.Times[i - 1])) throw new FormatException(what + " motion " + clip.Name + " has key times that do not rise, or pass " + PNBodyLimits.MaxClipSeconds + " s.");
                foreach (float v in channel.Values) if (float.IsNaN(v) || float.IsInfinity(v)) throw new FormatException(what + " motion " + clip.Name + " has a value that is not a number.");
                for (int i = 0; i < channel.Values.Length; i += channel.Width) { if (kind == PNBodyChannelKind.Translation) channel.Values[i + 2] = -channel.Values[i + 2]; else if (kind == PNBodyChannelKind.Rotation) { channel.Values[i] = -channel.Values[i]; channel.Values[i + 1] = -channel.Values[i + 1]; } }
                if (kind == PNBodyChannelKind.Rotation && channel.Curve != PNBodyCurve.Cubic) for (int i = 0; i < channel.Values.Length; i += 4) PNBodyModel.Normalize(channel.Values, i);
                clip.Duration = Math.Max(clip.Duration, channel.Times[channel.Times.Length - 1]); clip.Channels.Add(channel);
            }
            if (clip.Channels.Count > 0) body.Clips.Add(clip);
        }
    }

    // A node's own place as translation, rotation, scale, in game coordinates.
    private static void Rest(JObject node, float[] rest, string what)
    {
        double[] t = { 0, 0, 0 }, q = { 0, 0, 0, 1 }, s = { 1, 1, 1 };
        if (node["matrix"] != null)
        {
            var m = Local(node, what); if (Determinant(m) <= 1e-12) throw new FormatException(what + " has a mirrored or flat bone.");
            for (int k = 0; k < 3; k++) { t[k] = m[12 + k]; s[k] = Math.Sqrt(m[k * 4] * m[k * 4] + m[k * 4 + 1] * m[k * 4 + 1] + m[k * 4 + 2] * m[k * 4 + 2]); }
            double R(int row, int col) => m[col * 4 + row] / s[col]; double trace = R(0, 0) + R(1, 1) + R(2, 2);
            if (trace > 0) { double f = Math.Sqrt(trace + 1) * 2; q[3] = f / 4; q[0] = (R(2, 1) - R(1, 2)) / f; q[1] = (R(0, 2) - R(2, 0)) / f; q[2] = (R(1, 0) - R(0, 1)) / f; }
            else { int i = R(0, 0) > R(1, 1) && R(0, 0) > R(2, 2) ? 0 : R(1, 1) > R(2, 2) ? 1 : 2, j = (i + 1) % 3, k = (i + 2) % 3; double f = Math.Sqrt(1 + R(i, i) - R(j, j) - R(k, k)) * 2; q[i] = f / 4; q[j] = (R(i, j) + R(j, i)) / f; q[k] = (R(i, k) + R(k, i)) / f; q[3] = (R(k, j) - R(j, k)) / f; }
        }
        else
        {
            void Take(string field, double[] to) { if (!(node[field] is JArray v)) return; if (v.Count != to.Length) throw new FormatException(what + " has a node " + field + " of the wrong length."); for (int k = 0; k < to.Length; k++) to[k] = (double)v[k]; }
            Take("translation", t); Take("rotation", q); Take("scale", s); if (s[0] * s[1] * s[2] <= 0) throw new FormatException(what + " has a mirrored or flat bone.");
        }
        float[] all = { (float)t[0], (float)t[1], -(float)t[2], -(float)q[0], -(float)q[1], (float)q[2], (float)q[3], (float)s[0], (float)s[1], (float)s[2] };
        foreach (float v in all) if (float.IsNaN(v) || float.IsInfinity(v)) throw new FormatException(what + " has a bone place that is not a number."); Array.Copy(all, rest, all.Length); PNBodyModel.Normalize(rest, 3);
    }
    // A matrix of the file as a matrix of the game (z turned over on both sides).
    private static float[] Turned(double[] m) { var r = new float[16]; for (int col = 0; col < 4; col++) for (int row = 0; row < 4; row++) r[col * 4 + row] = (float)(col == 2 != (row == 2) ? -m[col * 4 + row] : m[col * 4 + row]); return r; }
}
