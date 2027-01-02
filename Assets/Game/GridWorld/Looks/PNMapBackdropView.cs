#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// EN: Draws a map's backdrop (PNMapBackdrop) on this machine: one quad over the whole screen behind everything, one lying on the floor for the openings, and one mesh for every piece (PNMapBackdropPiece). Presentation only. The pictures are shared between
//     worlds and let go with the last one that shows them (a room change builds the new world before the old one goes, so they are read once per run).
// VI: Vẽ cảnh ngoài sàn của map trên máy này. Ảnh dùng chung giữa các thế giới, thả khi thế giới cuối cùng đóng.
public sealed class PNMapBackdropView : MonoBehaviour
{
    // The floor is drawn by its sorting order, below everything else: the sky goes one under it, the openings with it but after it (a later queue), the cracks of dug ground over both.
    private const int SkyOrder = PNGridWorldHost.GroundSortingOrder - 1, OpeningsOrder = PNGridWorldHost.GroundSortingOrder, SkyQueue = 3000, OpeningsQueue = 3001, PieceQueue = 3002;
    private const int StandOrder = -1;   // before the characters (order 0), which test the depth a solid piece wrote
    private const float Lift = .003f;
    private sealed class Shared { public Texture2D Texture; public int Uses; }
    private static readonly Dictionary<string, Shared> pictures = new Dictionary<string, Shared>(StringComparer.Ordinal);
    private static readonly int Clock = Shader.PropertyToID("_Clock"), AboutId = Shader.PropertyToID("_About");

    private PNMapBackdrop backdrop;                       // null: the pieces of a placed thing
    private IReadOnlyList<PNMapBackdropPiece> pieces;
    private readonly Queue<(PNLookPicture picture, bool wraps)> waiting = new Queue<(PNLookPicture, bool)>();
    private readonly List<string> held = new List<string>();
    private readonly List<Material> materials = new List<Material>();
    private readonly List<Mesh> meshes = new List<Mesh>();
    private readonly List<(Transform holder, PNMapBackdropPiece piece)> turning = new List<(Transform, PNMapBackdropPiece)>();
    private readonly List<(Transform holder, Material material, PNMapBackdropPiece piece)> moving = new List<(Transform, Material, PNMapBackdropPiece)>();
    private bool disposed, failed;

    public bool Shown => materials.Count > 0;
    public static int PicturesHeld => pictures.Count;

    public static PNMapBackdropView Create(Transform parent, PNMapBackdrop backdrop)
    {
        var go = new GameObject("Backdrop"); go.transform.SetParent(parent, false); var view = go.AddComponent<PNMapBackdropView>();
        view.backdrop = backdrop ?? throw new ArgumentNullException(nameof(backdrop)); view.pieces = backdrop.Pieces;
        view.waiting.Enqueue((backdrop.Sky, true)); view.waiting.Enqueue((backdrop.Stars, true)); if (backdrop.Openings.HasValue) view.waiting.Enqueue((backdrop.Openings.Value, false));
        view.Ask(); return view;
    }
    private void Ask() { foreach (var piece in pieces) { var entry = (piece.Image, false); if (!waiting.Contains(entry)) waiting.Enqueue(entry); } }

    // The pieces of a placed thing (PNPlaceableSettings.Pieces), counted from its middle. It reads one picture a frame by itself and then shows them all.
    public static PNMapBackdropView CreateThing(Transform parent, IReadOnlyList<PNMapBackdropPiece> pieces)
    {
        var go = new GameObject("Pieces"); go.transform.SetParent(parent, false); var view = go.AddComponent<PNMapBackdropView>(); view.pieces = pieces ?? throw new ArgumentNullException(nameof(pieces)); view.Ask(); return view;
    }

    // Reads one picture; true once everything is there. A picture that cannot be read leaves the map without a backdrop (said once), never without the map.
    public bool Work()
    {
        if (disposed) return true;
        if (waiting.Count > 0)
        {
            var (picture, wraps) = waiting.Dequeue(); string key = picture.ToString();
            try { Hold(key, picture, wraps); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is InvalidOperationException || error is ArgumentException || error is UnauthorizedAccessException)
            { PNAmbienceView.Warn("Backdrop picture " + key + " could not be read (" + error.Message + "); it is not drawn."); waiting.Clear(); Let(); failed = true; return true; }
            if (waiting.Count > 0) return false;
        }
        if (!Shown && !failed) Build();
        return true;
    }

    private void Hold(string key, PNLookPicture picture, bool wraps)
    {
        if (!pictures.TryGetValue(key, out var shared))
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "Backdrop " + key, hideFlags = HideFlags.HideAndDontSave, wrapMode = wraps ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = wraps ? 1 : 4 };
            if (!texture.LoadImage(PNVisualPacks.Read(picture.Pack, picture.Path), true)) { DestroyImmediate(texture); throw new InvalidDataException("not a readable PNG"); }
            pictures[key] = shared = new Shared { Texture = texture };
        }
        shared.Uses++; held.Add(key);
    }

    private void Let()
    {
        foreach (var key in held) if (pictures.TryGetValue(key, out var shared) && --shared.Uses <= 0) { pictures.Remove(key); DestroyImmediate(shared.Texture); }
        held.Clear();
    }

    private void Build()
    {
        if (backdrop == null)
        {
            var own = Shader.Find("PN/MapBackdropPiece"); if (own == null) { failed = true; PNAmbienceView.Warn("The shader PN/MapBackdropPiece is missing; a thing is not drawn."); return; }
            for (int i = 0; i < pieces.Count; i++) Hang(pieces[i], own, i); At(Time.time); return;
        }
        string name = backdrop.Turning ? "PN/MapBackdropTurning" : "PN/MapBackdrop"; var shader = Shader.Find(name); var hung = Shader.Find("PN/MapBackdropPiece");
        if (shader == null || hung == null) { PNAmbienceView.Warn("The shader " + (shader == null ? name : "PN/MapBackdropPiece") + " is missing; the map has no backdrop."); return; }
        Quad("sky", shader, 0, SkyQueue, SkyOrder, new[] { new Vector3(-1, -1), new Vector3(1, -1), new Vector3(1, 1), new Vector3(-1, 1) }, new Bounds(Vector3.zero, Vector3.one * 1e5f));
        for (int i = 0; i < backdrop.Pieces.Count; i++) Hang(backdrop.Pieces[i], hung, i);
        if (!backdrop.Openings.HasValue) return;
        float x0 = (float)backdrop.X0, z0 = (float)backdrop.Z0, x1 = (float)backdrop.X1, z1 = (float)backdrop.Z1;
        if (backdrop.Turning) shader = Shader.Find("PN/MapBackdrop");
        if (shader != null) Quad("openings", shader, 1, OpeningsQueue, OpeningsOrder, new[] { new Vector3(x0, Lift, z0), new Vector3(x1, Lift, z0), new Vector3(x1, Lift, z1), new Vector3(x0, Lift, z1) }, null);
    }

    private void Quad(string part, Shader shader, float rift, int queue, int order, Vector3[] corners, Bounds? bounds)
    {
        var material = new Material(shader) { name = "Backdrop " + part, hideFlags = HideFlags.HideAndDontSave, renderQueue = queue };
        material.SetTexture("_Nebula", pictures[backdrop.Sky.ToString()].Texture); material.SetTexture("_Stars", pictures[backdrop.Stars.ToString()].Texture);
        if (backdrop.Openings.HasValue) material.SetTexture("_Mask", pictures[backdrop.Openings.Value.ToString()].Texture);
        if (shader.name == "PN/MapBackdrop") material.SetFloat("_Rift", rift); else material.SetVector(AboutId, About()); materials.Add(material);
        var mesh = new Mesh { name = "Backdrop " + part, hideFlags = HideFlags.HideAndDontSave, vertices = corners, uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, triangles = new[] { 0, 2, 1, 0, 3, 2 } };
        if (bounds.HasValue) mesh.bounds = bounds.Value; else mesh.RecalculateBounds();
        meshes.Add(mesh);
        Show(part, mesh, material, order);
    }

    private Transform Show(string part, Mesh mesh, Material material, int order)
    {
        var holder = new GameObject("Backdrop " + part); holder.transform.SetParent(transform, false); holder.layer = gameObject.layer; holder.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = holder.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material; renderer.sortingOrder = order; renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; renderer.lightProbeUsage = LightProbeUsage.Off; renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return holder.transform;
    }

    // The middle of the scene and the floor's height in the scene's own metres (a world may stand away from the origin), and the clear circle.
    private Vector4 About() { if (backdrop == null) return new Vector4(0, 0, 1, 0); var p = transform.TransformPoint(new Vector3((float)backdrop.MiddleX, 0, (float)backdrop.MiddleZ)); return new Vector4(p.x, p.z, backdrop.HasMiddle ? (float)backdrop.Clear : 1, p.y); }

    private void Hang(PNMapBackdropPiece piece, Shader shader, int index)
    {
        bool ring = piece.Kind == PNBackdropPieceKind.Ring, facing = piece.Kind == PNBackdropPieceKind.Facing || piece.FacesCamera, floor = piece.Layer == PNBackdropLayer.Floor, stand = piece.Layer == PNBackdropLayer.Stand; string name = "piece " + index;
        var material = new Material(shader) { name = "Backdrop " + name, hideFlags = HideFlags.HideAndDontSave, renderQueue = PieceQueue + (stand ? 2 * Mathf.Min(900, Mathf.RoundToInt(Mathf.Max(0, (float)piece.Y) * 200)) : index) }; materials.Add(material);   // among the things the lower one first (by half centimetres), so what lies on a counter comes after it whoever placed it
        material.SetTexture("_Picture", pictures[piece.Image.ToString()].Texture); material.SetColor("_Tint", new Color32((byte)(piece.Tint >> 24), (byte)(piece.Tint >> 16), (byte)(piece.Tint >> 8), (byte)piece.Tint)); material.SetFloat("_Light", piece.Light ? 1 : 0);
        material.SetFloat("_Facing", !facing ? 0 : ring ? 2 : 1); material.SetFloat("_Beyond", (float)piece.Beyond); material.SetVector(AboutId, About()); material.SetFloat("_Pearl", piece.Pearl ? 1 : 0); material.SetFloat("_Veil", piece.Veil ? 1 : 0); if (stand) material.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
        var points = new List<Vector3>(); var along = new List<Vector3>(); var uv = new List<Vector2>(); var off = new List<Vector2>(); var triangles = new List<int>(); float width = (float)piece.Width, height = (float)piece.Height;
        if (ring)
        {
            pictures[piece.Image.ToString()].Texture.wrapModeU = TextureWrapMode.Repeat;      // its two ends meet
            // Every repeat has its own corners, so a strip starts anew without a seam; straight steps of at most 2 degrees
            int steps = Mathf.Max(1, Mathf.CeilToInt(180f / piece.Repeats)); float radius = (float)piece.Radius, tilt = (float)piece.Tilt, half = width * .5f;
            for (int s = 0; s < piece.Repeats; s++) for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps, a = (s + u) / piece.Repeats * 2 * Mathf.PI; var way = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)); var at = way * radius + Vector3.up * (tilt * way.z); var next = new Vector3(way.z, -tilt / radius * way.x, -way.x).normalized;
                for (int k = 0; k < 2; k++) { float across = k == 0 ? -half : half; points.Add(facing ? at : at + way * across); along.Add(next); uv.Add(new Vector2(u, k)); off.Add(new Vector2(across, 0)); }
                if (i < steps) { int n = points.Count - 2; triangles.AddRange(new[] { n, n + 1, n + 2, n + 2, n + 1, n + 3 }); }
            }
        }
        else if (piece.Kind == PNBackdropPieceKind.Wall)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt((float)(piece.ArcTo - piece.ArcFrom) / 3));
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps, a = Mathf.Lerp((float)piece.ArcFrom, (float)piece.ArcTo, u) * Mathf.Deg2Rad; var way = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
                for (int k = 0; k < 2; k++) { points.Add(way * (float)(k == 0 ? piece.Foot : piece.Radius) + Vector3.up * (k * height)); along.Add(way); uv.Add(new Vector2(u, k)); off.Add(Vector2.zero); }
                if (i < steps) { int n = points.Count - 2; triangles.AddRange(new[] { n, n + 1, n + 2, n + 2, n + 1, n + 3 }); }
            }
        }
        else
        {
            for (int k = 0; k < 4; k++) { float x = (k % 2 - (facing ? (float)piece.PivotX : .5f)) * width, y = (k / 2 - (facing ? (float)piece.PivotY : .5f)) * height; points.Add(facing ? Vector3.zero : new Vector3(x, 0, y)); along.Add(Vector3.right); uv.Add(new Vector2(k % 2, k / 2)); off.Add(new Vector2(x, y)); }
            triangles.AddRange(new[] { 0, 2, 1, 1, 2, 3 });
        }
        var mesh = new Mesh { name = "Backdrop " + name, hideFlags = HideFlags.HideAndDontSave }; mesh.SetVertices(points); mesh.SetNormals(along); mesh.SetUVs(0, uv); mesh.SetUVs(1, off); mesh.SetTriangles(triangles, 0); mesh.RecalculateBounds();
        if (facing) { var bounds = mesh.bounds; bounds.Expand(2 * Mathf.Max(width, height)); mesh.bounds = bounds; }
        meshes.Add(mesh);
        var holder = Show(name, mesh, material, stand ? StandOrder : floor ? (backdrop == null ? OpeningsOrder + 1 : OpeningsOrder) : SkyOrder);
        if (piece.Solid)
        {
            var depth = new Material(material) { name = material.name + " depth", hideFlags = HideFlags.HideAndDontSave, renderQueue = material.renderQueue + 1 }; depth.SetFloat("_ColorMask", 0); depth.SetFloat("_ZWrite", 1); depth.SetFloat("_Cut", .5f); depth.SetVector("_Foot", transform.position); materials.Add(depth);
            var twin = Show(name + " depth", mesh, depth, StandOrder); twin.SetParent(holder, false);
        }
        if (piece.Moves) moving.Add((holder, material, piece));
        holder.localPosition = new Vector3((float)piece.X, (float)piece.Y, (float)piece.Z); if (piece.Turns) turning.Add((holder, piece));
    }

    private void Update() { if (backdrop == null && !Shown && !failed) Work(); At(Time.time); }
    // Reviews: the moment to draw, in seconds.
    public void At(double seconds) { float clock = (float)(seconds * (backdrop?.Drift ?? 1)); foreach (var m in materials) if (m.HasProperty(Clock)) m.SetFloat(Clock, clock); foreach (var (holder, piece) in turning) holder.localRotation = Quaternion.Euler(0, (float)piece.DegreesAt(seconds), 0);
        foreach (var (holder, material, piece) in moving)
        {
            float up = (float)piece.Bob.At(seconds); if (piece.Rise.On) { float u = (float)piece.Rise.Share(seconds); up += u * (float)piece.Rise.Size; material.SetFloat("_Fade", Mathf.Sin(u * Mathf.PI)); }
            holder.localPosition = new Vector3((float)piece.X, (float)piece.Y + up, (float)piece.Z); if (piece.Swing.On) material.SetFloat("_Swing", (float)piece.Swing.At(seconds) * Mathf.Deg2Rad);
        }
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var m in materials) DestroyImmediate(m); foreach (var m in meshes) DestroyImmediate(m);
        materials.Clear(); meshes.Clear(); turning.Clear(); moving.Clear(); waiting.Clear(); Let();
    }
    private void OnDestroy() => Dispose();
}
#endif
