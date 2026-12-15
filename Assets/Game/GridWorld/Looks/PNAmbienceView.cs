#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using EveEngine;
using UnityEngine;

// EN: Draws a grid world's ambience (Docs/PlaceablePlan.md 3.10, PL8) on every machine by itself; nothing is sent and nothing here reads or writes play state.
//     Zones come from the map's meta (world metres), from placed things whose definition has `ambience` (around the thing, while it stands) and from running areas of this world whose
//     definition has `ambience` (around the area, the copies of a client included). Each zone is a PNAmbienceField: the pieces are a pure function of seed, index and time, so a `sync` kind
//     (world seed, host clock) shows the same moment on every machine; any other kind takes a seed of this machine. Conditions are asked once a second.
//     Pieces per zone = density x area x the graphics scale (ground sharpness: 64 px/m = 1, 32 = 0.7, 16 = 0.45); all zones together at most 1500 on a PC and 400 on a phone, scaled evenly
//     beyond that; a zone whose box is outside the camera's view is skipped. One camera-facing quad per piece, one mesh per picture rebuilt every frame (a MeshRenderer at the origin), All In 1 material (alpha blend).
// VI: Ve khong khi cua the gioi luoi tren moi may, tu ve, khong gui gi. Vung tu map, vat dat va vung chien dau. Tran manh theo nen tang; bo vung ngoai man hinh.
public sealed class PNAmbienceView : MonoBehaviour
{
    public const double RefreshSeconds = .25, ConditionSeconds = 1;
    // Reviews: the camera to draw for when the scene has no view camera.
    public static Camera CameraOverride { get; set; }
    // Reviews and checks: what the last frame drew.
    public int PiecesDrawn { get; private set; }
    public int ZonesShown { get; private set; }
    public int ZonesKnown => sources.Count;
    // Seconds to add to the clock (reviews look at one moment twice).
    public double TimeShift { get; set; }

    private sealed class Source
    {
        public PNAmbienceField Field;
        public PNAmbienceRegion Region;
        public bool Holds = true;
        public bool Seen;
        public double NextCondition;
    }
    private sealed class Batch
    {
        public Material Material;
        public Mesh Mesh;
        public GameObject Holder;   // a MeshRenderer at the world's origin, so every camera (a review's Camera.Render too) sees it
        public readonly List<Vector3> Vertices = new List<Vector3>();
        public readonly List<Color32> Colours = new List<Color32>();
        public readonly List<Vector2> Uvs = new List<Vector2>();
        public readonly List<int> Triangles = new List<int>();
    }

    private EveWorldContext world;
    private PNGridWorldController controller;
    private PNGridWorldData data;
    private EveRegistryHub registry;
    private readonly Dictionary<string, Source> sources = new Dictionary<string, Source>(StringComparer.Ordinal);
    private readonly Dictionary<string, Batch> batches = new Dictionary<string, Batch>(StringComparer.Ordinal);
    private readonly System.Random local = new System.Random();
    private PNAmbiencePiece[] pieces = new PNAmbiencePiece[PNAmbienceLimits.MaxPiecesPerZone];
    private readonly Plane[] planes = new Plane[6];
    private double nextRefresh;
    private PNAreaManager areas;
    private double nextAreaLookup;
    private bool disposed;

    public static PNAmbienceView Create(Transform parent, EveWorldContext world, PNGridWorldController controller)
    {
        var go = new GameObject("Ambience"); go.transform.SetParent(parent, false);
        var view = go.AddComponent<PNAmbienceView>();
        view.world = world; view.controller = controller; view.data = controller.Data; view.registry = world.Session.Registry;
        return view;
    }

    private static int Cap => Application.isMobilePlatform ? PNAmbienceLimits.PhonePieces : PNAmbienceLimits.PcPieces;
    private static double GraphicsScale
    {
        get
        {
            int ppm; try { ppm = PNSettingsService.GroundPixelsPerMetre; } catch (Exception) { ppm = Application.isMobilePlatform ? 16 : 64; }
            return ppm >= 64 ? 1 : ppm >= 32 ? .7 : .45;
        }
    }

    // The clock a synced kind is drawn with (the host's when the timeline is ready, else this machine's); read by the coop check.
    public double SyncedClock => Now(true);

    private double Now(bool sync)
    {
        if (sync)
        {
            try { var sample = PNTimeService.For(world.Session).Sample(); if (sample.Ready) return sample.Host + TimeShift; } catch (InvalidOperationException) { }
        }
        return Time.unscaledTimeAsDouble + TimeShift;
    }

    // ---- the zones ----
    public void Refresh()
    {
        if (disposed || data == null) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        double width = data.Width * data.CellSize, depth = data.Depth * data.CellSize;
        var meta = controller != null ? controller.Meta : null;
        if (meta != null)
            for (int i = 0; i < meta.Ambience.Count; i++) Keep("map:" + i, meta.Ambience[i], 0, i, PNAmbienceRegion.Of(meta.Ambience[i], width, depth), seen);
        if (controller != null && controller.Placements != null)
            foreach (var placed in controller.Placements.All)
            {
                var zones = placed.Definition.Settings.Ambience;
                if (zones.Count == 0) continue;
                Centre(placed, out double cx, out double cz);
                for (int i = 0; i < zones.Count; i++) Keep("thing:" + placed.Id + ":" + i, zones[i], placed.Id, i, PNAmbienceRegion.Of(zones[i], width, depth, cx, cz), seen);
            }
        var manager = Areas();
        if (manager != null)
            foreach (var area in manager.Snapshot())
            {
                if (!area.IsRunning || area.World != world) continue;
                PNAreaDefinition definition;
                try { definition = registry.Instances().GetEffectiveKind<PNAreaDefinition>(area.Id); } catch (Exception) { continue; }
                if (definition == null || definition.Ambience.Count == 0) continue;
                // The same area has another handle on each machine: its synced seed comes from where it stands (to the decimetre).
                long place = (long)Math.Round(area.Position.x * 10) * 1000003L + (long)Math.Round(area.Position.z * 10);
                var at = area.Position - transform.parent.position;
                for (int i = 0; i < definition.Ambience.Count; i++)
                    Keep("area:" + area.Handle.InstanceId + ":" + i, definition.Ambience[i], place, i, PNAmbienceRegion.Of(definition.Ambience[i], width, depth, at.x, at.z), seen);
            }
        var gone = new List<string>();
        foreach (var key in sources.Keys) if (!seen.Contains(key)) gone.Add(key);
        foreach (var key in gone) sources.Remove(key);
    }

    private void Keep(string key, PNAmbienceZone zone, long owner, int index, PNAmbienceRegion region, HashSet<string> seen)
    {
        if (!sources.TryGetValue(key, out var source) || !ReferenceEquals(source.Field.Zone, zone))
        {
            if (!registry.Ambience().TryGet(EveId.Parse(zone.Kind), out var kind)) { Warn("Ambience zone names " + zone.Kind + ", which is not registered; it is not drawn."); return; }
            ulong seed = kind.Sync ? PNAmbienceField.SyncedSeed(data.Seed, owner, index, zone.Kind) : ((ulong)(uint)local.Next() << 32) | (uint)local.Next();
            sources[key] = source = new Source { Field = new PNAmbienceField(kind, zone, seed) };
        }
        source.Region = region; seen.Add(key);
    }

    private void Centre(PNPlacedObject placed, out double x, out double z)
    {
        if (placed.Fine.HasValue)
        {
            double perTick = data.CellSize * data.GroundFactor / PNGroundLimits.Lattice;
            x = placed.Fine.Value.X * perTick; z = placed.Fine.Value.Z * perTick; return;
        }
        x = (placed.X + placed.CellsX / 2.0) * data.CellSize; z = (placed.Z + placed.CellsZ / 2.0) * data.CellSize;
    }

    private PNAreaManager Areas()
    {
        if (areas != null) return areas;
        if (Time.unscaledTimeAsDouble < nextAreaLookup) return null;
        nextAreaLookup = Time.unscaledTimeAsDouble + 2;
        try { areas = PNAreaManager.Resolve(world.Session, gameObject.scene); } catch (InvalidOperationException) { areas = null; }
        return areas;
    }

    // ---- drawing ----
    private void LateUpdate()
    {
        if (disposed || world == null || data == null) return;
        double now = Time.unscaledTimeAsDouble;
        if (now >= nextRefresh) { nextRefresh = now + RefreshSeconds; Refresh(); }
        foreach (var b in batches.Values) { if (b == null) continue; b.Vertices.Clear(); b.Colours.Clear(); b.Uvs.Clear(); b.Triangles.Clear(); }
        PiecesDrawn = 0; ZonesShown = 0;
        var camera = CameraOverride != null ? CameraOverride : PNViewCamera.Current;
        if (camera == null || sources.Count == 0) { Draw(); return; }
        GeometryUtility.CalculateFrustumPlanes(camera, planes);
        var origin = transform.parent.position;
        double scale = GraphicsScale; int total = 0;
        foreach (var s in sources.Values)
        {
            if (now >= s.NextCondition) { s.NextCondition = now + ConditionSeconds; s.Holds = Holds(s); }
            var r = s.Region;
            double lo = s.Field.Zone.DepthMin ?? s.Field.Kind.DepthMin, hi = s.Field.Zone.DepthMax ?? s.Field.Kind.DepthMax;
            var box = new Bounds(); box.SetMinMax(origin + new Vector3((float)r.X0 - 2, (float)lo - 2, (float)r.Z0 - 2), origin + new Vector3((float)r.X1 + 2, (float)hi + 2, (float)r.Z1 + 2));
            s.Seen = s.Holds && GeometryUtility.TestPlanesAABB(planes, box);
            if (s.Seen) total += s.Field.Wanted(r, scale);
        }
        double fit = total > Cap ? (double)Cap / total : 1;
        var right = camera.transform.right; var up = camera.transform.up;
        foreach (var s in sources.Values)
        {
            if (!s.Seen) continue;
            int count = (int)Math.Floor(s.Field.Wanted(s.Region, scale) * fit);
            if (count <= 0) continue;
            ZonesShown++;
            int made = s.Field.Sample(s.Region, Now(s.Field.Kind.Sync), count, pieces);
            var kind = s.Field.Kind;
            for (int i = 0; i < made; i++)
            {
                var p = pieces[i];
                if (p.Alpha <= .004f) continue;
                var batch = BatchOf(kind.Pictures[p.Picture]);
                if (batch == null) continue;
                float half = p.Size * .5f, a = p.Angle * Mathf.Deg2Rad, c = Mathf.Cos(a), sn = Mathf.Sin(a);
                Vector3 rx = (right * c + up * sn) * half, ry = (up * c - right * sn) * half;
                var centre = origin + new Vector3(p.X, p.Y, p.Z);
                int v = batch.Vertices.Count;
                batch.Vertices.Add(centre - rx - ry); batch.Vertices.Add(centre + rx - ry); batch.Vertices.Add(centre + rx + ry); batch.Vertices.Add(centre - rx + ry);
                var colour = new Color32(kind.Red, kind.Green, kind.Blue, (byte)Mathf.Clamp(Mathf.RoundToInt(p.Alpha * 255), 0, 255));
                for (int k = 0; k < 4; k++) batch.Colours.Add(colour);
                batch.Uvs.Add(new Vector2(0, 0)); batch.Uvs.Add(new Vector2(1, 0)); batch.Uvs.Add(new Vector2(1, 1)); batch.Uvs.Add(new Vector2(0, 1));
                batch.Triangles.Add(v); batch.Triangles.Add(v + 2); batch.Triangles.Add(v + 1); batch.Triangles.Add(v); batch.Triangles.Add(v + 3); batch.Triangles.Add(v + 2);
                PiecesDrawn++;
            }
        }
        Draw();
    }

    private bool Holds(Source s)
    {
        var zone = s.Field.Zone;
        if (!zone.ConditionRule.HasValue) return true;
        if (!registry.AmbienceConditions().TryGet(zone.ConditionRule.Value, out var rule)) return false;
        double cx = (s.Region.X0 + s.Region.X1) / 2, cz = (s.Region.Z0 + s.Region.Z1) / 2;
        return rule.Condition.Holds(new PNAmbienceQuery(data, cx, cz), zone.ConditionArgs);
    }

    private void Draw()
    {
        foreach (var b in batches.Values)
        {
            if (b == null) continue;
            b.Mesh.Clear();
            bool any = b.Vertices.Count > 0;
            if (b.Holder.activeSelf != any) b.Holder.SetActive(any);
            if (!any) continue;
            b.Holder.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            b.Mesh.SetVertices(b.Vertices); b.Mesh.SetColors(b.Colours); b.Mesh.SetUVs(0, b.Uvs); b.Mesh.SetTriangles(b.Triangles, 0, false);
            b.Mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e5f);
        }
    }

    private Batch BatchOf(PNLookPicture picture)
    {
        string key = picture.ToString();
        if (batches.TryGetValue(key, out var batch)) return batch;
        var texture = PNAmbienceLooks.Texture(picture);
        var material = texture == null ? null : PNAmbienceLooks.MaterialFor(texture);
        if (material == null) { batches[key] = null; return null; }
        batch = new Batch { Material = material, Mesh = new Mesh { name = "Ambience " + key, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 } };
        batch.Mesh.MarkDynamic();
        batch.Holder = new GameObject("Ambience " + key); batch.Holder.transform.SetParent(transform, false); batch.Holder.layer = gameObject.layer;
        batch.Holder.AddComponent<MeshFilter>().sharedMesh = batch.Mesh;
        var renderer = batch.Holder.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; renderer.receiveShadows = false;
        renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        batches[key] = batch; return batch;
    }

    private static readonly HashSet<string> warned = new HashSet<string>(StringComparer.Ordinal);
    internal static void Warn(string text) { if (warned.Add(text)) Debug.LogWarning(text); }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var b in batches.Values) if (b != null) { if (b.Holder != null) DestroyImmediate(b.Holder); if (b.Mesh != null) DestroyImmediate(b.Mesh); }
        batches.Clear(); sources.Clear(); areas = null;
    }
    private void OnDestroy() => Dispose();
}

// The pictures of ambience kinds, loaded once per process from the pack that names them (like placeable pictures), with one All In 1 material per picture.
public static class PNAmbienceLooks
{
    private static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
    private static readonly Dictionary<Texture2D, Material> materials = new Dictionary<Texture2D, Material>();
    private static Shader shader;

    // Reviews: a picture given directly instead of read from its pack.
    public static void Provide(PNLookPicture picture, Texture2D texture) { textures[picture.ToString()] = texture; }

    public static Texture2D Texture(PNLookPicture picture)
    {
        string key = picture.ToString();
        if (textures.TryGetValue(key, out var texture)) return texture;
        try
        {
            var bytes = PNVisualPacks.Read(picture.Pack, picture.Path);
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "Ambience " + key, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            if (!texture.LoadImage(bytes, false)) throw new InvalidDataException("not a readable PNG");
        }
        catch (Exception error) when (error is IOException || error is InvalidDataException || error is InvalidOperationException || error is ArgumentException || error is UnauthorizedAccessException)
        {
            PNAmbienceView.Warn("Ambience picture " + key + " could not be read (" + error.Message + "); its pieces are not drawn.");
            texture = null;
        }
        textures[key] = texture; return texture;
    }

    public static Material MaterialFor(Texture2D texture)
    {
        if (materials.TryGetValue(texture, out var material)) return material;
        if (shader == null) shader = Shader.Find("AllIn1Vfx/AllIn1VfxURP");
        if (shader == null) { PNAmbienceView.Warn("The All In 1 shader is missing; ambience is not drawn."); return null; }
        material = new Material(shader) { name = "Ambience " + texture.name, renderQueue = 3002 };   // after the ground surface and the smoothed edges of placeable pictures (Transparent + 1, no depth), which would otherwise lay over a piece passing in front; the hand's preview stays last (+3)
        material.SetTexture("_MainTex", texture);
        material.SetFloat("_SrcMode", 5); material.SetFloat("_DstMode", 10);   // alpha blend
        material.SetFloat("_ZWrite", 0); material.SetFloat("_ZTestMode", 4); material.SetFloat("_CullingOption", 0);
        material.SetColor("_Color", Color.white);
        materials[texture] = material; return material;
    }
}
#endif
