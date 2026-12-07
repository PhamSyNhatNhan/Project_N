#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: The ground of the 3D view (Docs/GroundSurfacePlan.md 10.8): the same baked chunk pictures as the 2D "Baked ground" view (the game's PNGroundBaker, shapes, surfaces and ink included),
//     laid on the cells at their heights, one sub-mesh per chunk. A chunk whose picture is not baked yet shows the flat ground colour until it is. Hidden layers and grounds are left out
//     the same way as in 2D. Walls, things and spawn points stay in the plain mesh. Steps between
//     cells of different heights get side faces (a darker ground colour); while pictures are missing the view says how many chunks are baked.
// VI: Nền của khung 3D: dùng đúng ảnh chunk đã nướng như chế độ "Baked ground" của 2D (hình, bề mặt, mực), trải lên các ô theo độ cao, mỗi chunk một sub-mesh; chunk chưa nướng thì tạm
//     tô màu phẳng. Lớp/vật liệu đang ẩn cũng bị bỏ như ở 2D. Tường, vật đặt, điểm spawn vẫn ở mesh thường.
public sealed partial class PNGridMapEditorWindow
{
    private Mesh groundFlat, groundTex, groundSides; private Material groundMaterial; private MaterialPropertyBlock groundBlock;
    private string groundBake3D = "";   // "Baking the ground: 12 / 64 chunks" while pictures are missing
    private readonly List<(int cx, int cz)> groundChunks3D = new List<(int cx, int cz)>();

    private void BuildGround3D(int x0, int z0, int x1, int z1, Color32[] palette)
    {
        var d = Doc.Data; float cell = d.CellSize; int chunk = PNGridWorldLimits.ChunkCells;
        var vertices = new List<Vector3>(); var uvs = new List<Vector2>(); var colors = new List<Color32>(); var subs = new List<List<int>>();
        // Where a ground cell is higher than its neighbour, a side face down to the neighbour (a darker ground colour), so a step shows no gap.
        var sideVertices = new List<Vector3>(); var sideColors = new List<Color32>(); var sideTriangles = new List<int>();
        void Side(Vector3 a, Vector3 b, float low, Color32 c)
        {
            int i = sideVertices.Count; sideVertices.Add(new Vector3(a.x, low, a.z)); sideVertices.Add(a); sideVertices.Add(b); sideVertices.Add(new Vector3(b.x, low, b.z));
            for (int k = 0; k < 4; k++) sideColors.Add(c);
            sideTriangles.Add(i); sideTriangles.Add(i + 1); sideTriangles.Add(i + 2); sideTriangles.Add(i); sideTriangles.Add(i + 2); sideTriangles.Add(i + 3);
        }
        groundChunks3D.Clear();
        for (int cz = z0 / chunk; cz <= (z1 - 1) / chunk; cz++) for (int cx = x0 / chunk; cx <= (x1 - 1) / chunk; cx++)
        {
            var triangles = new List<int>();
            int ax = Math.Max(x0, cx * chunk), bx = Math.Min(x1, (cx + 1) * chunk), az = Math.Max(z0, cz * chunk), bz = Math.Min(z1, (cz + 1) * chunk);
            for (int z = az; z < bz; z++) for (int x = ax; x < bx; x++)
            {
                if (d.IsSolid(x, z)) continue;
                int g = Math.Min(VisibleGroundAt(x, z), palette.Length - 1);
                if (!IsVisibleGround(g)) continue;
                float h = d.Height(x, z); var c = GameLook ? palette[g] : (Color32)((Color)palette[g]).linear;
                int i = vertices.Count;
                vertices.Add(new Vector3(x * cell, h, z * cell)); vertices.Add(new Vector3(x * cell, h, (z + 1) * cell)); vertices.Add(new Vector3((x + 1) * cell, h, (z + 1) * cell)); vertices.Add(new Vector3((x + 1) * cell, h, z * cell));
                float u0 = (x - cx * chunk) / (float)chunk, u1 = (x + 1 - cx * chunk) / (float)chunk, v0 = (z - cz * chunk) / (float)chunk, v1 = (z + 1 - cz * chunk) / (float)chunk;
                uvs.Add(new Vector2(u0, v0)); uvs.Add(new Vector2(u0, v1)); uvs.Add(new Vector2(u1, v1)); uvs.Add(new Vector2(u1, v0));
                colors.Add(c); colors.Add(c); colors.Add(c); colors.Add(c);
                var dark = new Color32((byte)(c.r * .62f), (byte)(c.g * .62f), (byte)(c.b * .62f), 255);
                float Low(int nx, int nz) => nx < 0 || nz < 0 || nx >= d.Width || nz >= d.Depth || d.IsSolid(nx, nz) ? h : d.Height(nx, nz);
                float l;
                if ((l = Low(x - 1, z)) < h) Side(new Vector3(x * cell, h, (z + 1) * cell), new Vector3(x * cell, h, z * cell), l, dark);
                if ((l = Low(x + 1, z)) < h) Side(new Vector3((x + 1) * cell, h, z * cell), new Vector3((x + 1) * cell, h, (z + 1) * cell), l, dark);
                if ((l = Low(x, z - 1)) < h) Side(new Vector3(x * cell, h, z * cell), new Vector3((x + 1) * cell, h, z * cell), l, dark);
                if ((l = Low(x, z + 1)) < h) Side(new Vector3((x + 1) * cell, h, (z + 1) * cell), new Vector3(x * cell, h, (z + 1) * cell), l, dark);
                triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2); triangles.Add(i); triangles.Add(i + 2); triangles.Add(i + 3);
            }
            if (triangles.Count == 0) continue;
            subs.Add(triangles); groundChunks3D.Add((cx, cz));
        }
        if (groundFlat == null) groundFlat = new Mesh { name = "map tool 3D ground (flat)", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
        if (groundTex == null) groundTex = new Mesh { name = "map tool 3D ground (baked)", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
        if (groundSides == null) groundSides = new Mesh { name = "map tool 3D ground (steps)", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
        groundSides.Clear(); groundSides.SetVertices(sideVertices); groundSides.SetColors(sideColors); groundSides.SetTriangles(sideTriangles, 0, false); groundSides.RecalculateBounds();
        var white = Enumerable.Repeat(new Color32(255, 255, 255, 255), colors.Count).ToList();
        foreach (var (m, cs) in new[] { (groundFlat, colors), (groundTex, white) })
        {
            m.Clear(); m.SetVertices(vertices); m.SetUVs(0, uvs); m.SetColors(cs); m.subMeshCount = subs.Count;
            for (int i = 0; i < subs.Count; i++) m.SetTriangles(subs[i], i, false);
            m.RecalculateBounds();
        }
    }

    // Each chunk with its baked picture (baked a few at a time, nearest the camera target first), else the flat colours.
    private void DrawGround3D(Material plain)
    {
        if (groundSides != null && groundSides.vertexCount > 0) preview.DrawMesh(groundSides, Matrix4x4.identity, plain, 0);
        if (groundFlat == null || groundChunks3D.Count == 0) { groundBake3D = ""; return; }
        bool more = false;
        try
        {
            if (groundPreview == null) groundPreview = new PNGridMapGroundPreview(hub, BaseContentFolder());
            int chunk = PNGridWorldLimits.ChunkCells; var centre = new Vector2(target.x / Doc.Data.CellSize / chunk - .5f, target.z / Doc.Data.CellSize / chunk - .5f);
            var wanted = groundChunks3D.OrderBy(c => (new Vector2(c.cx, c.cz) - centre).sqrMagnitude).Take(PNGridMapGroundPreview.MaxPictures).ToList();
            more = groundPreview.Update(Doc.Data, Doc.Meta.SurfaceWeights, BakedInk, wanted, BakeFilter(), BakeFilterKey());
        }
        catch (Exception error) { Status = "3D ground: " + error.Message; Debug.LogException(error); }
        if (groundMaterial == null)
        {
            var shader = Shader.Find("Sprites/Default");
            if (shader != null) groundMaterial = new Material(shader) { name = "map tool 3D ground", hideFlags = HideFlags.HideAndDontSave };
        }
        if (groundBlock == null) groundBlock = new MaterialPropertyBlock();
        int ready = 0;
        for (int i = 0; i < groundChunks3D.Count; i++)
        {
            var picture = groundPreview?.Picture(groundChunks3D[i].cx, groundChunks3D[i].cz);
            if (picture != null) ready++;
            if (picture != null && groundMaterial != null) { groundBlock.SetTexture("_MainTex", picture); preview.DrawMesh(groundTex, Matrix4x4.identity, groundMaterial, i, groundBlock); }
            else preview.DrawMesh(groundFlat, Matrix4x4.identity, plain, i);
        }
        groundBake3D = ready < groundChunks3D.Count ? "Baking the ground: " + ready + " / " + groundChunks3D.Count + " chunks" + (groundChunks3D.Count > PNGridMapGroundPreview.MaxPictures ? " (the nearest " + PNGridMapGroundPreview.MaxPictures + " get pictures)" : "") : "";
        if (more) rootVisualElement.schedule.Execute(Redraw);
    }
}
#endif
