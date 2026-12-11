#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// EN: Placeholder 3D models for placeables (Docs/PlaceablePlan.md 3.16, PL4c): a crate and a conveyor segment, written as glTF (.glb, PNGltfWriter) and, in the Editor, built into a Unity asset
//     bundle with the same meshes (so both sources are checked with the same shapes). Real models are the user's work; nothing here goes into BaseContent unless the user approves.
// VI: Mô hình tạm (thùng, đoạn băng chuyền) dạng glTF và gói Unity để kiểm cả hai nguồn. Không xuất vào BaseContent khi chưa được duyệt.
public static class PNPlaceablePlaceholderModels
{
    public sealed class Piece { public float[] Positions, Normals, Uvs; public int[] Indices; public Color Colour = Color.white; public Texture2D Texture; public string Name; }

    public static Texture2D Planks()
    {
        const int n = 128; var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "crate_planks" };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            bool frame = x < 10 || x >= n - 10 || y < 10 || y >= n - 10, gap = !frame && (y % 30) < 3, brace = !frame && Mathf.Abs(x - y) < 7;
            float grain = .9f + .1f * Mathf.Sin(x * .9f + Mathf.Sin(y * .13f) * 3f);
            var c = frame || brace ? new Color(.55f, .36f, .2f) : new Color(.78f, .58f, .36f);
            if (gap) c = new Color(.3f, .2f, .12f);
            c *= grain; c.a = 1; px[y * n + x] = c;
        }
        t.SetPixels32(px); t.Apply(); return t;
    }

    public static Texture2D Belt()
    {
        const int n = 128; var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "conveyor_belt" };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            bool slat = (x % 16) < 3;
            var c = slat ? new Color(.18f, .18f, .2f) : new Color(.33f, .34f, .37f);
            c.a = 1; px[y * n + x] = c;
        }
        t.SetPixels32(px); t.Apply(); return t;
    }

    private static Piece Box(string name, float w, float h, float d, float x, float y0, float z, Color colour, Texture2D texture)
    {
        var b = PNGltfWriter.Box(w, h, d, y0);
        for (int i = 0; i < b.Positions.Length; i += 3) { b.Positions[i] += x; b.Positions[i + 2] += z; }
        return new Piece { Name = name, Positions = b.Positions, Normals = b.Normals, Uvs = b.Uvs, Indices = b.Indices, Colour = colour, Texture = texture };
    }

    // name -> parts (game coordinates, bottom at 0, forward toward -z)
    public static Dictionary<string, List<Piece>> All()
    {
        var planks = Planks(); var belt = Belt();
        return new Dictionary<string, List<Piece>>
        {
            ["crate"] = new List<Piece> { Box("crate", .9f, .9f, .9f, 0, 0, 0, Color.white, planks) },
            ["conveyor"] = new List<Piece>
            {
                Box("belt", 1f, .12f, .7f, 0, .3f, 0, Color.white, belt),
                // rails and a front marker block (so the direction can be seen): one untextured material
                Box("rail_l", 1f, .45f, .08f, 0, 0, -.39f, new Color(.42f, .55f, .7f), null),
                Box("rail_r", 1f, .45f, .08f, 0, 0, .39f, new Color(.42f, .55f, .7f), null),
                Box("arrow", .16f, .1f, .16f, .3f, .42f, 0, new Color(.9f, .75f, .25f), null),
            },
        };
    }

    // Merges the pieces of one colour/texture into parts.
    private static (float[] P, float[] N, float[] T, List<(Piece Look, List<int> Indices)> Parts) Merge(List<Piece> pieces)
    {
        var p = new List<float>(); var n = new List<float>(); var t = new List<float>(); var parts = new List<(Piece, List<int>)>();
        foreach (var piece in pieces)
        {
            int start = p.Count / 3; p.AddRange(piece.Positions); n.AddRange(piece.Normals); t.AddRange(piece.Uvs);
            var part = parts.Find(x => x.Item1.Texture == piece.Texture && x.Item1.Colour == piece.Colour);
            if (part.Item1 == null) { part = (piece, new List<int>()); parts.Add(part); }
            foreach (var i in piece.Indices) part.Item2.Add(start + i);
        }
        return (p.ToArray(), n.ToArray(), t.ToArray(), parts);
    }

    // Writes models/<name>.glb under `root`; returns how many.
    public static int WriteGlb(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "models")); int count = 0;
        foreach (var pair in All())
        {
            var m = Merge(pair.Value);
            var parts = new List<PNGltfWriter.Part>();
            foreach (var (look, indices) in m.Parts) parts.Add(new PNGltfWriter.Part { R = look.Colour.r, G = look.Colour.g, B = look.Colour.b, A = 1, Png = look.Texture != null ? look.Texture.EncodeToPNG() : null, Indices = indices.ToArray() });
            File.WriteAllBytes(Path.Combine(root, "models", pair.Key + ".glb"), PNGltfWriter.Glb(m.P, m.N, m.T, parts)); count++;
        }
        return count;
    }

    public const string BundleName = "pl4c_models";
#if UNITY_EDITOR
    // Builds the same models into a Unity asset bundle (prefabs "crate" and "conveyor", URP Lit materials, readable meshes) in `outputDirectory`, StandaloneWindows64. Uses a temporary folder
    // under Assets that is deleted afterwards. The bundle's meshes are authored in Unity's frame: forward +Z, so the game coordinates are turned half a turn (the loader turns them back).
    public static string BuildBundle(string outputDirectory)
    {
        const string temp = "Assets/__PNPlaceholderModelBundle";
        UnityEditor.AssetDatabase.DeleteAsset(temp); UnityEditor.AssetDatabase.CreateFolder("Assets", "__PNPlaceholderModelBundle");
        try
        {
            var names = new List<string>();
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            foreach (var pair in All())
            {
                var m = Merge(pair.Value);
                var vertices = new Vector3[m.P.Length / 3]; var normals = new Vector3[vertices.Length]; var uv = new Vector2[vertices.Length];
                for (int i = 0; i < vertices.Length; i++) { vertices[i] = new Vector3(-m.P[i * 3], m.P[i * 3 + 1], -m.P[i * 3 + 2]); normals[i] = new Vector3(-m.N[i * 3], m.N[i * 3 + 1], -m.N[i * 3 + 2]); uv[i] = new Vector2(m.T[i * 2], m.T[i * 2 + 1]); }
                var mesh = new Mesh { name = pair.Key, vertices = vertices, normals = normals, uv = uv, subMeshCount = m.Parts.Count };
                for (int s = 0; s < m.Parts.Count; s++) mesh.SetTriangles(m.Parts[s].Indices, s);
                UnityEditor.AssetDatabase.CreateAsset(mesh, temp + "/" + pair.Key + ".asset");
                var materials = new Material[m.Parts.Count];
                for (int s = 0; s < m.Parts.Count; s++)
                {
                    var look = m.Parts[s].Look;
                    var material = new Material(lit) { name = pair.Key + "_" + s }; material.SetColor("_BaseColor", look.Colour);
                    if (look.Texture != null)
                    {
                        var copy = Object.Instantiate(look.Texture); copy.name = look.Texture.name;
                        UnityEditor.AssetDatabase.CreateAsset(copy, temp + "/" + pair.Key + "_" + s + "_tex.asset");
                        material.SetTexture("_BaseMap", copy);
                    }
                    UnityEditor.AssetDatabase.CreateAsset(material, temp + "/" + pair.Key + "_" + s + ".mat"); materials[s] = material;
                }
                var go = new GameObject(pair.Key);
                go.AddComponent<MeshFilter>().sharedMesh = mesh; go.AddComponent<MeshRenderer>().sharedMaterials = materials;
                var path = temp + "/" + pair.Key + ".prefab";
                UnityEditor.PrefabUtility.SaveAsPrefabAsset(go, path); Object.DestroyImmediate(go);
                names.Add(path);
            }
            Directory.CreateDirectory(outputDirectory);
            var build = new UnityEditor.AssetBundleBuild { assetBundleName = BundleName, assetNames = names.ToArray(), addressableNames = new[] { "crate", "conveyor" } };
            UnityEditor.BuildPipeline.BuildAssetBundles(outputDirectory, new[] { build }, UnityEditor.BuildAssetBundleOptions.None, UnityEditor.BuildTarget.StandaloneWindows64);
            return Path.Combine(outputDirectory, BundleName);
        }
        finally { UnityEditor.AssetDatabase.DeleteAsset(temp); }
    }
#endif
}
#endif
