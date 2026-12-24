#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: Draws the placed things that have a `look` in one grid world (Docs/PlaceablePlan.md 3.7, PL4). Static things are GATHERED: one mesh per 32 x 32-cell chunk (a quad per TILE of a
//     thing's picture, PNPlaceableLooks: a thing of a metre or so is one, a building many, all sharing the thing's anchor; PN/PlaceableLook stands it up toward the camera, bobs it and cuts its alpha), rebuilt only when a thing of that chunk comes or goes. A thing that takes a hit leaves its
//     chunk mesh for a short shake in the LOOSE mesh (rebuilt every frame, a handful of things) and goes back. Lying-flat things (rugs) have their own see-through mesh per chunk, drawn before the
//     puppets. The followed character's screen rectangle and distance go to the shader each frame (the dot-grid fade); the camera pitch too. Every machine draws its own copy; nothing is sent.
//     Which way was chosen and why (chunk meshes, not GPU instancing): Docs/PlaceablePlan.md 10.4.
//     A mesh's bounds hold just what its quads can reach (standing, bobbing, casting their shadow), so a chunk off the screen is not drawn.
//     PL7: the map's decor (PNGridWorldData.DecorOf, no id) goes into the same chunk meshes, rebuilt when the chunk's decor changes; a decor whose look is a 3D model goes to the model view (10.32).
//     TW3 (Docs/ToolWorkPlan.md 5): a half worked thing shows cracks (PNWorkShare.Crack: in its picture's or model's own drawing; over a thing without a look, on a card of its own), and
//     `Outline` draws the edge of the one thing this machine's tool points at.
// VI: Vẽ vật đặt có `look` trong một world lưới: tĩnh gom một lưới mỗi chunk, vật bị đánh tách ra vẽ riêng một lúc; thảm vẽ trong suốt trước con rối. Mỗi máy tự vẽ.
public sealed class PNPlaceableLookView : MonoBehaviour
{
    public const float ShakeSeconds = .3f, ShakeMetres = .05f;
    private static readonly int FacingId = Shader.PropertyToID("_PNLookFacing"), FadeId = Shader.PropertyToID("_PNLookFade"), FadeDepthId = Shader.PropertyToID("_PNLookFadeDepth");
    private static Material solidMaterial, flatMaterial, fringeMaterial, shadowMaterial, footMaterial, ghostMaterial, ghostFlatMaterial;
    private static readonly int GhostTintId = Shader.PropertyToID("_GhostTint");
    private static int frameSet = -1;

    private PNGridWorldData data;
    private PNGridPlacements placements;
    private Func<string, PNPlaceableDefinition> resolveDecor;
    private readonly HashSet<string> decorWarned = new HashSet<string>(StringComparer.Ordinal);
    public int DecorDrawn { get; private set; }
    private Transform root;
    private readonly Dictionary<int, Chunk> chunks = new Dictionary<int, Chunk>();
    private readonly Dictionary<int, int> chunkOf = new Dictionary<int, int>();
    private readonly HashSet<int> dirty = new HashSet<int>();
    private readonly Dictionary<int, float> loose = new Dictionary<int, float>();   // id -> time the shake ends
    private Mesh looseMesh; private GameObject looseObject;
    // PL5: the hand's preview, one see-through picture (its own mesh and material, never in a chunk).
    private Mesh ghostMesh; private GameObject ghostObject; private MeshRenderer ghostRenderer;
    // TW3: the cracks shown per half worked thing, the cards over those without a look, and the thing outlined this frame.
    private readonly Dictionary<int, int> cracked = new Dictionary<int, int>();
    private readonly HashSet<int> cards = new HashSet<int>();
    private bool cardsDirty; private Mesh cardMesh, outlineMesh; private GameObject cardObject, outlineObject; private MeshRenderer outlineRenderer;
    private static Material cardMaterial; private static readonly Material[] outlineMaterials = new Material[2], outlineFlatMaterials = new Material[2];   // the mark, then the edge
    private int outlined; private Color outlineColour;
    public int CardCount => cards.Count;
    public int CrackOf(int id) => cracked.TryGetValue(id, out var stage) ? stage : 0;
    internal static float CrackSeed(PNPlacedObject placed) => Mathf.Repeat(placed.Id * .61803f, 1f) * 8f;
    private bool disposed;
    // PL4c: the things whose look is a 3D model (instanced, same events and fade).
    public PNPlaceableModelView Models { get; private set; }

    private sealed class Chunk { public readonly SortedSet<int> Ids = new SortedSet<int>(); public Mesh Solid, Flat; public GameObject SolidObject, FlatObject; public Reach SolidReach = Reach.None, FlatReach = Reach.None; public readonly List<PNLookShown> Shown = new List<PNLookShown>(); public int[] Kinds = Array.Empty<int>();   // the pictures of Shown, each once
        // The box of all of it, shadows included: a look round asks every chunk of the world for it, and asking the meshes takes far longer.
        public Vector3 Min { get; private set; } public Vector3 Max { get; private set; }
        public void Measure()
        {
            Min = Vector3.positiveInfinity; Max = Vector3.negativeInfinity;
            foreach (var reach in new[] { SolidReach, FlatReach }) if (reach.Min.x <= reach.Max.x) { var box = reach.Box(); Min = Vector3.Min(Min, box.min); Max = Vector3.Max(Max, box.max); }
        }
    }

    public int ChunkMeshes => chunks.Values.Count(c => c.Solid != null && c.Solid.vertexCount > 0) + chunks.Values.Count(c => c.Flat != null && c.Flat.vertexCount > 0);
    public int Drawn { get; private set; }
    public int Rebuilds { get; private set; }
    public double RebuildMilliseconds { get; private set; }
    public int LooseCount => loose.Count;
    public bool Shows(int id) => chunkOf.ContainsKey(id) || Models != null && Models.Shows(id);
    public bool IsLoose(int id) => loose.ContainsKey(id);

    // `resolveDecor`: the placeable definition of a decor id (null = the map's decor is not drawn).
    public static PNPlaceableLookView Create(Transform worldRoot, PNGridWorldData data, PNGridPlacements placements, Func<string, PNPlaceableDefinition> resolveDecor = null)
    {
        var go = new GameObject("PN Placeable Looks");
        go.transform.SetParent(worldRoot, false);
        var view = go.AddComponent<PNPlaceableLookView>();
        view.data = data; view.placements = placements; view.root = go.transform; view.resolveDecor = resolveDecor;
        placements.Added += view.OnAdded; placements.Removed += view.OnRemoved; placements.Hit += view.OnHit; placements.Reworked += view.OnReworked;
        data.DecorChanged += view.OnDecor;
        for (int i = 0; i < data.ChunkCount; i++) if (data.DecorOf(i).Count > 0) view.OnDecor(i);
        PNPlaceableLooks.Changed += view.OnPictures;
        view.Models = new PNPlaceableModelView(data, placements, go.transform, view.SupportOf);
        PNPlaceableModels.Changed += view.Models.Reload;
        foreach (var placed in placements.All) { view.OnAdded(placed); view.OnReworked(placed); }
        return view;
    }

    // True when the thing is drawn as a picture (it has a look and its pictures loaded); the controller then gives it no placeholder marker.
    public static bool Draws(PNPlacedObject placed)
    {
        var look = placed?.Definition.Settings.Look;
        return look != null && (look.IsModel ? PNPlaceableModels.Drawable(placed.Definition) : PNPlaceableLooks.Drawable(placed.Definition));
    }

    private void OnPictures() { chunkOf.Clear(); foreach (var c in chunks.Values) { c.Ids.Clear(); } cracked.Clear(); cards.Clear(); cardsDirty = true; foreach (var p in placements.All) { OnAdded(p); OnReworked(p); } foreach (var k in chunks.Keys) dirty.Add(k); }

    private int ChunkIndex(PNPlacedObject placed)
    {
        var point = PNLookPlacement.DefaultPoint(placed, data.CellSize);
        int x = Mathf.Clamp(Mathf.FloorToInt(point.X / data.CellSize), 0, data.Width - 1), z = Mathf.Clamp(Mathf.FloorToInt(point.Z / data.CellSize), 0, data.Depth - 1);
        return z / PNGridWorldLimits.ChunkCells * data.ChunksX + x / PNGridWorldLimits.ChunkCells;
    }

    private void OnAdded(PNPlacedObject placed)
    {
        if (placed.Definition.Settings.Look?.IsModel == true) { Models.Added(placed); return; }
        if (!Draws(placed)) return;
        int index = ChunkIndex(placed);
        if (!chunks.TryGetValue(index, out var chunk)) chunks[index] = chunk = new Chunk();
        chunk.Ids.Add(placed.Id); chunkOf[placed.Id] = index; dirty.Add(index);
        // a thing on a top follows its support's height: the chunk of whatever stands under it changes too (same cells, usually the same chunk)
        MarkAround(placed);
    }
    private void OnRemoved(PNPlacedObject placed)
    {
        Models.Removed(placed);
        loose.Remove(placed.Id); cracked.Remove(placed.Id); if (cards.Remove(placed.Id)) cardsDirty = true; if (outlined == placed.Id) outlined = 0;
        if (chunkOf.TryGetValue(placed.Id, out var index)) { chunkOf.Remove(placed.Id); if (chunks.TryGetValue(index, out var chunk)) chunk.Ids.Remove(placed.Id); dirty.Add(index); }
        MarkAround(placed);
    }
    private void MarkAround(PNPlacedObject placed)
    {
        int c = PNGridWorldLimits.ChunkCells;
        for (int z = placed.Z / c; z <= (placed.Z + placed.CellsZ - 1) / c; z++) for (int x = placed.X / c; x <= (placed.X + placed.CellsX - 1) / c; x++)
        { int k = z * data.ChunksX + x; if (chunks.ContainsKey(k)) dirty.Add(k); }
    }
    private void OnDecor(int index)
    {
        if (!chunks.ContainsKey(index)) chunks[index] = new Chunk();
        dirty.Add(index);
    }
    // The decor of a chunk, as preview things (id -1) the quads are built from; an unknown id is warned once and skipped.
    private void AddDecor(int index, bool flat)
    {
        if (resolveDecor == null) return;
        var decorModels = new List<(PNPlacedObject, float)>();
        foreach (var d in data.DecorOf(index))
        {
            var definition = resolveDecor(d.Definition);
            if (definition?.Settings.Small == null || !definition.Settings.Decor) { if (decorWarned.Add(d.Definition)) Debug.LogWarning("Decor " + d.Definition + " is not a registered decor placeable; it is not drawn."); continue; }
            var look = definition.Settings.Look;
            // 10.32: a decor with a model look goes to the model view, once per rebuild of the chunk
            if (look != null && look.IsModel) { if (!flat) decorModels.Add((PNPlacedObject.PreviewSmall(definition, d.Px, d.Pz, d.Direction, data.GroundFactor, d.Style), d.LiftMetres)); continue; }
            if (look == null || look.Flat != flat || !PNPlaceableLooks.Drawable(definition)) continue;
            AddQuad(PNPlacedObject.PreviewSmall(definition, d.Px, d.Pz, d.Direction, data.GroundFactor, d.Style), new Vector3(0f, d.LiftMetres, 0f));
            decorCounted++;
        }
        if (!flat) Models.SetDecor(index, decorModels);
    }
    private int decorCounted;
    private readonly Dictionary<int, int> decorPerChunk = new Dictionary<int, int>();

    private void OnHit(PNPlacedObject placed)
    {
        Models.Hit(placed);
        if (cards.Contains(placed.Id)) { loose[placed.Id] = Time.time + ShakeSeconds; cardsDirty = true; return; }
        if (!chunkOf.TryGetValue(placed.Id, out var index)) return;
        bool was = loose.ContainsKey(placed.Id);
        loose[placed.Id] = Time.time + ShakeSeconds;
        if (!was) dirty.Add(index);   // leaves the static mesh while it shakes
    }

    // TW3: the work left changed. Only another stage of the cracks is drawn anew.
    private void OnReworked(PNPlacedObject placed)
    {
        int stage = PNWorkShare.Crack(placed.WorkShare); if (stage == CrackOf(placed.Id)) return;
        if (stage == 0) cracked.Remove(placed.Id); else cracked[placed.Id] = stage;
        if (chunkOf.TryGetValue(placed.Id, out var index)) { dirty.Add(index); return; }
        if (Models.Shows(placed.Id)) { Models.Cracked(placed); return; }
        if (stage == 0) cards.Remove(placed.Id); else cards.Add(placed.Id);
        cardsDirty = true;
    }

    // The thing a top thing stands on (its support), or null.
    private PNPlacedObject SupportOf(PNPlacedObject placed)
    {
        if (placed.Definition.Settings.Tier != PNPlaceTier.Top) return null;
        int x = placed.X, z = placed.Z;
        if (placed.IsSmall)
        {
            float unit = data.CellSize / PNPlacementFine.CellUnits;
            x = Mathf.Clamp(Mathf.FloorToInt(placed.Shape.X * unit / data.CellSize), 0, data.Width - 1); z = Mathf.Clamp(Mathf.FloorToInt(placed.Shape.Z * unit / data.CellSize), 0, data.Depth - 1);
        }
        return placements.AtTier(x, z, PNPlaceTier.Stand);
    }

    private static void EnsureMaterials()
    {
        if (solidMaterial != null) return;
        var shader = Shader.Find("PN/PlaceableLook");
        if (shader == null) { Debug.LogWarning("PN/PlaceableLook is missing; placeable pictures are not drawn."); return; }
        solidMaterial = new Material(shader) { name = "PN Placeable Look", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.AlphaTest };
        flatMaterial = new Material(shader) { name = "PN Placeable Look (flat)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent - 1 };
        flatMaterial.EnableKeyword("_PN_LOOK_FLAT"); flatMaterial.SetFloat("_Flat", 1);
        // the smoothed edge of the solid pictures: the same meshes again, after the ground surface and the drawn shadows, blended, no depth (PN/PlaceableLook _Fringe); BEFORE the characters and effects
        // (queue Transparent), which write no depth: after them it drew a thin broken line across whatever stood in front of the picture
        fringeMaterial = new Material(shader) { name = "PN Placeable Look (edge)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent - 1 };
        fringeMaterial.SetFloat("_Fringe", 1); fringeMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); fringeMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha); fringeMaterial.SetFloat("_ZWrite", 0);
        flatMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); flatMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha); flatMaterial.SetFloat("_ZWrite", 0);
        // the drawn shadows (PNDrawnShadows): the same meshes again, lying on the ground after the ground surface and the rugs, before the puppets; multiplied into the colour, no depth.
        // The slanted shadow marks the stencil bit and skips pixels already marked (overlapping shadows do not stack); the foot patch stacks.
        shadowMaterial = ShadeMaterial(shader, "PN Placeable Look (shadow)", 1); footMaterial = ShadeMaterial(shader, "PN Placeable Look (foot)", 2);
        shadowMaterial.SetFloat("_StencilRef", PNDrawnShadows.StencilBit); shadowMaterial.SetFloat("_StencilComp", (float)CompareFunction.NotEqual); shadowMaterial.SetFloat("_StencilPass", (float)StencilOp.Replace);
        // the hand's preview (PL5): the picture blended with a tint, no depth write, after everything in the transparent queue
        for (int flat = 0; flat < 2; flat++)
        {
            // the picture marks a stencil bit, then its edge is drawn where the bit is not set: the bit and the order of the models' outline (only one thing is outlined at a time)
            var mark = GhostMaterial(shader, "PN Placeable Look (outline mark)", flat == 1); var edge = GhostMaterial(shader, "PN Placeable Look (outline)", flat == 1); (flat == 1 ? outlineFlatMaterials : outlineMaterials)[0] = mark; (flat == 1 ? outlineFlatMaterials : outlineMaterials)[1] = edge;
            foreach (var m in new[] { mark, edge }) { m.SetFloat("_Ghost", 2); m.SetFloat("_StencilRef", OutlineStencilBit); }
            mark.renderQueue = (int)RenderQueue.Transparent + 4; mark.SetFloat("_ColorMask", 0); mark.SetFloat("_StencilPass", (float)StencilOp.Replace);
            edge.renderQueue = (int)RenderQueue.Transparent + 5; edge.SetFloat("_StencilComp", (float)CompareFunction.NotEqual);
        }
        // the cracks over a thing without a look: after the ground, under the characters (which write no depth), over the block they are drawn for
        cardMaterial = GhostMaterial(shader, "PN Placeable Look (cracks)", false); cardMaterial.SetFloat("_Ghost", 3); cardMaterial.renderQueue = (int)RenderQueue.Transparent - 1;
        ghostMaterial = GhostMaterial(shader, "PN Placeable Look (preview)", false); ghostFlatMaterial = GhostMaterial(shader, "PN Placeable Look (preview, flat)", true);
    }
    private static Material GhostMaterial(Shader shader, string name, bool flat)
    {
        var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent + 3 };   // after ambience (+2)
        if (flat) { m.EnableKeyword("_PN_LOOK_FLAT"); m.SetFloat("_Flat", 1); }
        m.SetFloat("_Ghost", 1); m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha); m.SetFloat("_ZWrite", 0); m.SetFloat("_ZTest", (float)CompareFunction.Always);   // drawn over what stands in front, so a refused spot stays readable
        return m;
    }

    // ---- the hand's preview (Docs/PlaceablePlan.md 3.5, PL5) ----
    // Shows `candidate` (a PNPlacedObject.Preview, never placed) see-through with `tint` where it would stand, the same quad a placed one gets (on a top: in its support's picture plane).
    // null hides it. False when nothing could be shown (no picture, the pictures or the model not ready). A 3D model: PNPlaceableModelView.ShowGhost.
    public bool ShowGhost(PNPlacedObject candidate, Color tint)
    {
        var look = candidate?.Definition.Settings.Look;
        if (disposed) return false;
        if (look?.IsModel == true) { if (ghostObject != null) ghostObject.SetActive(false); return Models.ShowGhost(candidate, tint); }
        Models.HideGhost();
        if (look == null) { if (ghostObject != null) ghostObject.SetActive(false); return false; }
        EnsureMaterials(); if (ghostMaterial == null || !PNPlaceableLooks.Ready) { if (ghostObject != null) ghostObject.SetActive(false); return false; }
        Clear(); AddQuad(candidate, Vector3.zero);
        if (positions.Count == 0) { if (ghostObject != null) ghostObject.SetActive(false); return false; }
        { var g = shown[0]; if (ghostObject == null || !ghostObject.activeSelf || g.Picture != ghostSeen.Picture || Mathf.Abs(g.X - ghostSeen.X) + Mathf.Abs(g.Z - ghostSeen.Z) > LookStep) { ghostSeen = g; lookDue = true; } }
        if (ghostMesh == null) ghostMesh = new Mesh { name = "looks preview", hideFlags = HideFlags.HideAndDontSave };
        Fill(ghostMesh, reach.Box());
        if (ghostObject == null)
        {
            ghostObject = new GameObject("looks preview"); ghostObject.transform.SetParent(root, false);
            ghostObject.AddComponent<MeshFilter>().sharedMesh = ghostMesh;
            ghostRenderer = ghostObject.AddComponent<MeshRenderer>(); ghostRenderer.shadowCastingMode = ShadowCastingMode.Off; ghostRenderer.receiveShadows = false;
        }
        ghostRenderer.sharedMaterial = look.Flat ? ghostFlatMaterial : ghostMaterial; ghostRenderer.sortingOrder = 20;
        var block = new MaterialPropertyBlock(); block.SetColor(GhostTintId, tint); ghostRenderer.SetPropertyBlock(block);
        ghostObject.SetActive(true);
        return true;
    }
    // ---- what a tool points at, and the cracks of things without a look (Docs/ToolWorkPlan.md 5, TW3) ----
    // How wide the outline is: metres in a picture's plane, pixels (on a screen 1080 high) around a model.
    public const float OutlineMetres = .016f, OutlinePixels = 4f; private const int OutlineStencilBit = 64;   // PNPlaceableModelOutline's
    // Outlines a placed thing from now on (0 = none). False when there is nothing to outline (it has no look): the caller frames its cells instead.
    public bool Outline(int id, Color colour)
    {
        outlined = id; outlineColour = colour; var placed = id > 0 && !disposed ? placements.Get(id) : null;
        if (placed == null) { outlined = 0; HideOutline(); return false; }
        return Draws(placed);
    }
    public int Outlined => outlined;
    private void HideOutline() { if (outlineObject != null) outlineObject.SetActive(false); }
    private void DrawOutline()
    {
        var placed = outlined > 0 ? placements.Get(outlined) : null; var look = placed?.Definition.Settings.Look;
        if (look == null) { HideOutline(); return; }
        if (look.IsModel) { HideOutline(); Models.DrawOutline(placed, outlineColour, OutlinePixels); return; }
        EnsureMaterials(); if (outlineMaterials[0] == null || !PNPlaceableLooks.Ready) return;
        Clear(); AddQuad(placed, Shake(placed.Id)); int own = positions.Count, ownIndices = indices.Count; if (own == 0) { HideOutline(); return; }
        // the picture itself (the mark), then eight copies of it, each a little aside (the edge): two parts of one mesh, one material each
        for (int i = 0; i < 8; i++)
        {
            float turn = i * Mathf.PI * .25f; var shift = new Vector4(Mathf.Cos(turn), Mathf.Sin(turn)) * OutlineMetres; int b = positions.Count;
            for (int j = 0; j < own; j++) { positions.Add(positions[j]); uvs.Add(uvs[j]); corners.Add(corners[j] + shift); extras.Add(extras[j]); feet.Add(feet[j]); shades.Add(shades[j]); numbers.Add(numbers[j]); }
            for (int j = 0; j < ownIndices; j++) indices.Add(indices[j] + b);
        }
        if (outlineMesh == null) outlineMesh = new Mesh { name = "looks outline", hideFlags = HideFlags.HideAndDontSave };
        var box = reach.Box(); box.Expand(OutlineMetres * 2); Fill(outlineMesh, box, ownIndices);
        var materials = look.Flat ? outlineFlatMaterials : outlineMaterials;
        if (outlineObject == null) { outlineObject = Holder("looks outline", outlineMesh, materials[0]); outlineRenderer = outlineObject.GetComponent<MeshRenderer>(); outlineRenderer.sortingOrder = 20; }
        outlineRenderer.sharedMaterials = materials;
        var block = new MaterialPropertyBlock(); block.SetColor(GhostTintId, outlineColour); outlineRenderer.SetPropertyBlock(block);
        outlineObject.SetActive(true);
    }
    private Bounds WorldBounds() => new Bounds(new Vector3(data.Width * data.CellSize * .5f, 0, data.Depth * data.CellSize * .5f), new Vector3(data.Width * data.CellSize + 40, 80, data.Depth * data.CellSize + 40));
    private Vector3 Shake(int id)
    {
        if (!loose.TryGetValue(id, out var end)) return Vector3.zero;
        return new Vector3(Mathf.Sin(Time.time * 70f + id) * ShakeMetres * Mathf.Max(0f, end - Time.time) / ShakeSeconds, 0f, 0f);
    }

    // The near face of the block (or of the marker box) a thing without a look is shown as, standing in the picture plane.
    private void RebuildCards()
    {
        cardsDirty = cards.Any(loose.ContainsKey);
        if (cards.Count == 0) { if (cardObject != null) cardObject.SetActive(false); return; }
        EnsureMaterials(); if (cardMaterial == null) return;
        Clear(); var camera = PNViewCamera.Current; float seen = camera == null ? 1f : Mathf.Clamp(new Vector2(camera.transform.forward.x, camera.transform.forward.z).magnitude, .2f, 1f);
        foreach (var id in cards)
        {
            var placed = placements.Get(id); if (placed == null) continue;
            var area = placed.Area(data.CellSize); var st = placed.Definition.Settings; bool box = st.Interactable != null; float share = st.BlocksPath ? 1f : box ? .6f : .8f, half = area.SizeX * share * .5f, h = (st.BlocksPath || box ? PNToolTargeting.TallOf(placed) : .3f) * seen;   // as PNGridWorldController draws it
            var anchor = new Vector3(area.X, data.Height(Mathf.Clamp(placed.X, 0, data.Width - 1), Mathf.Clamp(placed.Z, 0, data.Depth - 1)), area.Z - area.SizeZ * share * .5f) + Shake(id);
            var shade = new Vector4(0, 0, CrackOf(id), CrackSeed(placed)); int b = positions.Count;
            void Corner(float x, float y) { positions.Add(anchor); uvs.Add(Vector4.zero); corners.Add(new Vector4(x, y, 0, 0)); extras.Add(new Vector4(0, 0, half, h)); feet.Add(Vector4.zero); shades.Add(shade); numbers.Add(Vector3.zero); }
            Corner(-half, 0); Corner(half, 0); Corner(half, h); Corner(-half, h);
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1); indices.Add(b); indices.Add(b + 3); indices.Add(b + 2);
        }
        if (cardMesh == null) cardMesh = new Mesh { name = "looks cracks", hideFlags = HideFlags.HideAndDontSave };
        Fill(cardMesh, WorldBounds());
        if (cardObject == null) cardObject = Holder("looks cracks", cardMesh, cardMaterial);
        cardObject.SetActive(true);
    }

    internal static Material ShadeMaterial(Shader shader, string name, int mode)
    {
        var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent - 2 };
        if (m.HasProperty("_Shade")) m.SetFloat("_Shade", mode);
        m.SetFloat("_SrcBlend", (float)BlendMode.DstColor); m.SetFloat("_DstBlend", (float)BlendMode.Zero); m.SetFloat("_ZWrite", 0);
        return m;
    }

    // TW4: the same crack pattern lying on the ground (PNGroundCrackView).
    internal static Material GroundCracks()
    {
        EnsureMaterials(); if (flatMaterial == null) return null;
        var m = new Material(flatMaterial) { name = "PN Ground Cracks", hideFlags = HideFlags.HideAndDontSave }; m.SetFloat("_Ghost", 3); return m;
    }

    // ---- building ----
    private static readonly List<Vector3> positions = new List<Vector3>(), numbers = new List<Vector3>();
    private static readonly List<Vector4> uvs = new List<Vector4>();
    private static readonly List<Vector4> corners = new List<Vector4>(), extras = new List<Vector4>(), feet = new List<Vector4>(), shades = new List<Vector4>();
    private static readonly List<int> indices = new List<int>();
    private static Reach reach;
    private static readonly List<PNLookShown> shown = new List<PNLookShown>();   // the things of the mesh being built, for the look round (LookRound)
    private static void Clear() { shown.Clear(); positions.Clear(); uvs.Clear(); corners.Clear(); extras.Clear(); feet.Clear(); shades.Clear(); numbers.Clear(); indices.Clear(); reach = Reach.None; }

    // How far the quads of a mesh go once the shader stands them up: the box of the pictures at any pitch of the camera, and the highest one, whose shadow goes furthest.
    private struct Reach
    {
        public Vector3 Min, Max; public float Tall;
        public static Reach None => new Reach { Min = Vector3.positiveInfinity, Max = Vector3.negativeInfinity };
        // A standing picture leans back by as much as the camera looks down, so its height counts upwards and away from the camera alike. `depth`: how much further back a thing on a top is drawn.
        public void Add(Vector3 anchor, float left, float right, float bottom, float top, float bob, float above, float depth, bool flat, Vector4 foot, float footShare)
        {
            if (flat) { Take(anchor + new Vector3(left, 0, bottom)); Take(anchor + new Vector3(right, .01f, top)); return; }
            float ground = anchor.y - above, high = above + top + bob, low = Mathf.Min(0, bottom) - bob; if (footShare <= 0) foot.z = 0; float spread = foot.z * (1 + (above + bob) * .4f);
            Take(new Vector3(anchor.x + Mathf.Min(left, foot.x - spread), Mathf.Min(ground, anchor.y + low), anchor.z + Mathf.Min(0, depth) + low - (spread > 0 ? foot.w * 2 : 0)));
            Take(new Vector3(anchor.x + Mathf.Max(right, foot.x + spread), ground + high + .05f, anchor.z + Mathf.Max(0, depth) + high));
            Tall = Mathf.Max(Tall, high);
        }
        private void Take(Vector3 p) { Min = Vector3.Min(Min, p); Max = Vector3.Max(Max, p); }
        public Bounds Box()
        {
            var lean = PNDrawnShadows.Direction * Tall; var b = new Bounds();
            b.SetMinMax(Min + new Vector3(Mathf.Min(0, lean.x), 0, Mathf.Min(0, lean.y)), Max + new Vector3(Mathf.Max(0, lean.x), 0, Mathf.Max(0, lean.y))); b.Expand(.1f); return b;
        }
    }

    private void AddQuad(PNPlacedObject placed, Vector3 shake)
    {
        var support = SupportOf(placed); var quad = PNLookPlacement.Quad(placed, data.CellSize, support); var look = placed.Definition.Settings.Look;
        if (!PNPlaceableLooks.TryGet(look, quad.Picture, out int picture)) return;
        var tiles = PNPlaceableLooks.Tiles; var tiling = tiles.Tiling(picture);
        // `size` is the picture without its ink border; a baked pixel is as large in the border as in the picture
        float px = quad.Width / (tiling.Width - 2 * tiling.Border), py = quad.Height / (tiling.Height - 2 * tiling.Border), side = quad.Mirror ? -1 : 1;
        float X(int pixel) => side * (pixel - tiling.Width * .5f) * px; float Y(int pixel) => (pixel - tiling.Border) * py;
        var anchor = new Vector3(quad.X, data.Height(Mathf.Clamp(placed.X, 0, data.Width - 1), Mathf.Clamp(placed.Z, 0, data.Depth - 1)) + quad.Y, quad.Z) + shake;
        var extra = new Vector4(quad.Phase, quad.SupportZ - quad.Z, quad.Width * .5f, quad.Height); float onTop = support != null ? 1f : 0f;
        var foot = FootOf(placed, quad.X, quad.Z, support != null);
        var shade = new Vector4((float)look.ShadowCast, (float)look.ShadowFoot, PNWorkShare.Crack(placed.WorkShare), CrackSeed(placed));   // the look's `shadow` multipliers; the cracks
        for (int i = 0; i < tiling.Count; i++)
        {
            int number = tiles.SharpNumber(picture, i); if (tiles.IsEmpty(number)) continue;
            var tile = tiling.Tile(i); int b = positions.Count;
            void Corner(int right, int up)
            {
                positions.Add(anchor); uvs.Add(new Vector4(right * tile.Width, up * tile.Height, quad.Y, onTop)); corners.Add(new Vector4(X(tile.X + right * tile.Width), Y(tile.Y + up * tile.Height), quad.BobAmplitude, quad.BobPeriod));
                extras.Add(extra); feet.Add(foot); shades.Add(shade); numbers.Add(new Vector3(number, right * 2 - 1, up * 2 - 1));
            }
            Corner(0, 0); Corner(1, 0); Corner(1, 1); Corner(0, 1);
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1); indices.Add(b); indices.Add(b + 3); indices.Add(b + 2);
            shade.y = 0;   // one foot patch, however many tiles
        }
        float half = tiling.Width * .5f * px;
        shown.Add(new PNLookShown { Picture = picture, X = anchor.x, Y = anchor.y, Z = anchor.z, Width = quad.Width, Height = quad.Height, Lift = quad.Y, Depth = extra.y, Bob = Mathf.Abs(quad.BobAmplitude), OnTop = support != null, Flat = look.Flat, Mirror = quad.Mirror, Casts = !look.Flat && foot.z > 0 && shade.x > 0 });
        reach.Add(anchor, -half, half, Y(0), Y(tiling.Height), Mathf.Abs(quad.BobAmplitude), quad.Y, support != null ? extra.y : 0, look.Flat, foot, (float)look.ShadowFoot);
    }

    // The foot patch of the drawn shadow, from the anchor (x, z): across the footprint's width (a little wider), centred on the drawn foot line (a picture stands at the near edge of its
    // footprint, so a patch over the footprint would be hidden behind it), reaching a little in front; zero (no shadow) for a hanging thing or a flat one. A thing on a top casts
    // onto the ground like a lifted thing and has no foot patch (the shader drops it).
    internal Vector4 FootOf(PNPlacedObject placed, float x, float z, bool onTop)
    {
        var settings = placed.Definition.Settings;
        if (settings.Tier == PNPlaceTier.Hang || settings.Look == null || settings.Look.Flat) return Vector4.zero;
        var area = placed.Area(data.CellSize);
        return new Vector4(area.X - x, -.03f, area.SizeX * .5f * 1.1f, Mathf.Min(area.SizeZ * .5f, .3f));
    }

    // `first`: the indices of the first of two parts (0 = one part).
    private void Fill(Mesh mesh, Bounds bounds, int first = 0)
    {
        mesh.Clear();
        if (positions.Count == 0) return;
        mesh.indexFormat = positions.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(positions); mesh.SetUVs(0, uvs); mesh.SetUVs(1, corners); mesh.SetUVs(2, extras); mesh.SetUVs(3, feet); mesh.SetUVs(4, shades); mesh.SetUVs(5, numbers);
        if (first == 0) mesh.SetTriangles(indices, 0, false); else { mesh.subMeshCount = 2; mesh.SetTriangles(indices, 0, first, 0, false); mesh.SetTriangles(indices, first, indices.Count - first, 1, false); }
        mesh.bounds = bounds;   // the shader moves the corners: not the anchors' own box
    }

    private GameObject Holder(string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name); go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>(); renderer.sharedMaterials = material == solidMaterial && fringeMaterial != null ? new[] { material, fringeMaterial, shadowMaterial } : new[] { material }; renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
        return go;
    }

    // The foot patch is one more draw of the whole mesh: only where a gathered thing asks for one (look `shadow.foot`, default none; plan 10.29).
    private static void SetFoot(GameObject holder)
    {
        bool foot = false; foreach (var s in shades) if (s.y > 0) { foot = true; break; }
        var renderer = holder.GetComponent<MeshRenderer>();
        if (footMaterial == null || renderer.sharedMaterials.Length == (foot ? 4 : 3)) return;
        renderer.sharedMaterials = foot ? new[] { solidMaterial, fringeMaterial, shadowMaterial, footMaterial } : new[] { solidMaterial, fringeMaterial, shadowMaterial };
    }

    private void Rebuild(int index)
    {
        if (!chunks.TryGetValue(index, out var chunk)) return;
        EnsureMaterials(); if (solidMaterial == null) return;
        decorCounted = 0; chunk.Shown.Clear(); lookDue = true;
        foreach (var flat in new[] { false, true })
        {
            Clear();
            foreach (var id in chunk.Ids)
            {
                if (loose.ContainsKey(id)) continue;
                var placed = placements.Get(id); if (placed == null || placed.Definition.Settings.Look.Flat != flat) continue;
                AddQuad(placed, Vector3.zero);
            }
            AddDecor(index, flat); chunk.Shown.AddRange(shown);
            ref Mesh mesh = ref flat ? ref chunk.Flat : ref chunk.Solid;
            ref GameObject holder = ref flat ? ref chunk.FlatObject : ref chunk.SolidObject;
            if (flat) chunk.FlatReach = reach; else chunk.SolidReach = reach;
            if (positions.Count == 0) { if (holder != null) holder.SetActive(false); if (mesh != null) mesh.Clear(); continue; }
            if (mesh == null) mesh = new Mesh { name = (flat ? "looks flat " : "looks ") + index, hideFlags = HideFlags.HideAndDontSave };
            Fill(mesh, reach.Box());
            if (holder == null) { holder = Holder((flat ? "looks flat " : "looks ") + index, mesh, flat ? flatMaterial : solidMaterial); if (flat) holder.GetComponent<MeshRenderer>().sortingOrder = PNGridWorldHost.GroundSortingOrder + 1; }   // transparents sort by order before queue: after the ground (-100), before puppets (0)
            else holder.SetActive(true);
            if (!flat) SetFoot(holder);
        }
        chunk.Measure(); decorPerChunk[index] = decorCounted; var pictures = chunk.Shown.Select(x => x.Picture).Distinct().OrderBy(x => x).ToArray(); if (!pictures.SequenceEqual(chunk.Kinds)) { chunk.Kinds = pictures; kindsDue = true; }
        Rebuilds++;
    }

    private void RebuildLoose()
    {
        looseShown.Clear();
        if (loose.Count == 0 || !loose.Keys.Any(chunkOf.ContainsKey)) { if (looseObject != null) looseObject.SetActive(false); return; }
        EnsureMaterials(); if (solidMaterial == null) return;
        Clear();
        foreach (var pair in loose)
        {
            var placed = placements.Get(pair.Key); if (placed == null || !chunkOf.ContainsKey(pair.Key)) continue;
            AddQuad(placed, Shake(placed.Id));
        }
        looseShown.AddRange(shown);
        if (looseMesh == null) looseMesh = new Mesh { name = "looks loose", hideFlags = HideFlags.HideAndDontSave };
        Fill(looseMesh, reach.Box());
        if (looseObject == null) looseObject = Holder("looks loose", looseMesh, solidMaterial);
        SetFoot(looseObject); looseObject.SetActive(true);
    }

    private void LateUpdate()
    {
        if (disposed || placements == null) return;
        SetGlobals();
        // shakes that ended go back to their chunk
        if (loose.Count > 0)
            foreach (var id in loose.Where(p => p.Value <= Time.time).Select(p => p.Key).ToList()) { loose.Remove(id); if (chunkOf.TryGetValue(id, out var index)) dirty.Add(index); }
        RebuildDirty();
        RebuildLoose();
        if (cardsDirty) RebuildCards();
        LookRound();
        Models.Draw();
        DrawOutline();
        DecorDrawn = decorPerChunk.Values.Sum() + Models.DecorDrawn;
        Drawn = chunkOf.Count + Models.Drawn;
    }

    // ---- what the camera sees (Docs/PlaceablePagesPlan.md 4.4, PP3) ----
    // Tells PNPlaceableLooks which pictures lie on and around the screen, when this is the world this machine looks at. Not every frame: when the camera moved half a metre, turned by a degree or zoomed,
    // when what stands here changed, or the quick bar did. The margins (PNPlaceableLooks.SharpMargin) are wider than what is missed in between.
    private const float LookStep = .5f, LookTurn = .99985f, LookZoom = .02f;
    private static readonly PNLookSight sight = new PNLookSight(); private static int keptFrame = -1;
    private readonly List<PNLookShown> looseShown = new List<PNLookShown>(); private PNLookShown ghostSeen;
    private readonly List<PNPlaceableDefinition> carried = new List<PNPlaceableDefinition>(); private ulong carriedAt;
    private struct Eye { public Vector3 At, Forward, Up, Lens; }
    private bool lookDue = true; private Eye looked, lookedAll;   // the last look, and the last one that went over every thing near the view
    private static Vector3 Lens(Camera camera) => new Vector3(camera.orthographic ? camera.orthographicSize : Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad), camera.aspect, camera.orthographic ? 1 : 0);
    private static bool SeesTheSame(Camera camera, in Eye eye, float step)
    {
        var at = camera.transform; var lens = Lens(camera);
        return (at.position - eye.At).sqrMagnitude <= step * step && Vector3.Dot(at.forward, eye.Forward) >= LookTurn && Vector3.Dot(at.up, eye.Up) >= LookTurn
            && Mathf.Abs(lens.x - eye.Lens.x) <= eye.Lens.x * LookZoom && Mathf.Abs(lens.y - eye.Lens.y) <= eye.Lens.y * LookZoom && lens.z == eye.Lens.z;
    }
    // The last look still holds: nothing changed here, and the camera has not moved since.
    internal bool IsLookCurrent(Camera camera) => !lookDue && dirty.Count == 0 && camera != null && SeesTheSame(camera, looked, LookStep);
    private void LookRound()
    {
        if (PNPlaceableLooks.Watches(this, out var camera))
        {
            if (PNCarriedPlaceables.Changed(PNLocalWorldContext.Current?.World, ref carriedAt, carried)) lookDue = true;
            bool all = NeedsAll(camera); if (all || !SeesTheSame(camera, looked, LookStep)) Look(camera, all);
        }
        else if (!PNPlaceableLooks.Everything) return;
        if (keptFrame == Time.frameCount) return;
        keptFrame = Time.frameCount; PNPlaceableLooks.Keep();
    }
    private bool NeedsAll(Camera camera) => lookDue || PNPlaceableLooks.Stale || !PNPlaceableLooks.IsWatched(this) || !SeesTheSame(camera, lookedAll, PNPlaceableLooks.FarStep - .1f);
    // Which kinds stand in this world, the nearest first: their blurry copies stay on the card (PNPlaceableLooks.Live).
    private const float KindsStep = 16; private bool kindsDue = true; private Vector2 kindsFrom; private static readonly Dictionary<int, float> kindsAway = new Dictionary<int, float>(); private static readonly List<(int Picture, float Away)> kindsNear = new List<(int, float)>();
    private void TellKinds()
    {
        kindsDue = false; kindsFrom = new Vector2(sight.FocusX, sight.FocusZ); kindsAway.Clear();
        foreach (var chunk in chunks.Values)
        {
            if (chunk.Kinds.Length == 0) continue; float x = Mathf.Max(0, Mathf.Max(chunk.Min.x - kindsFrom.x, kindsFrom.x - chunk.Max.x)), z = Mathf.Max(0, Mathf.Max(chunk.Min.z - kindsFrom.y, kindsFrom.y - chunk.Max.z)), away = x * x + z * z;
            foreach (int kind in chunk.Kinds) if (!kindsAway.TryGetValue(kind, out float known) || away < known) kindsAway[kind] = away;
        }
        kindsNear.Clear(); foreach (var pair in kindsAway) kindsNear.Add((pair.Key, pair.Value)); kindsNear.Sort((a, b) => { int c = a.Away.CompareTo(b.Away); return c != 0 ? c : a.Picture.CompareTo(b.Picture); });
        PNPlaceableLooks.Live(kindsNear);
    }
    private void Look(Camera camera, bool all)
    {
        var at = camera.transform; lookDue = false; looked = new Eye { At = at.position, Forward = at.forward, Up = at.up, Lens = Lens(camera) }; if (all) lookedAll = looked;
        Vector3 p = root.InverseTransformPoint(looked.At), f = root.InverseTransformDirection(looked.Forward), u = root.InverseTransformDirection(looked.Up), lens = looked.Lens;
        float pitch = PNCameraFacing.PitchDegrees(looked.Forward.x, looked.Forward.y, looked.Forward.z) * Mathf.Deg2Rad;
        sight.Set(p.x, p.y, p.z, f.x, f.y, f.z, u.x, u.y, u.z, lens.x, lens.y, camera.nearClipPlane, camera.farClipPlane, Mathf.Cos(pitch), Mathf.Sin(pitch), camera.orthographic);
        sight.LeanX = PNDrawnShadows.Direction.x; sight.LeanZ = PNDrawnShadows.Direction.y; bool fresh = !PNPlaceableLooks.IsWatched(this); PNPlaceableLooks.BeginLook(this, sight, all);
        if (all && (kindsDue || fresh || !(PNPlaceableLooks.DistantKinds == 0 && PNPlaceableLooks.ResidentsReady) && (new Vector2(sight.FocusX, sight.FocusZ) - kindsFrom).sqrMagnitude > KindsStep * KindsStep)) TellKinds();   // with every kind's copy there, which is nearer does not matter
        if (all) PNPlaceableLooks.Measure();
        if (!all) PNPlaceableLooks.ShowAgain();
        else foreach (var chunk in chunks.Values)
        {
            if (chunk.Shown.Count == 0 || sight.Outside(chunk.Min.x, chunk.Min.y, chunk.Min.z, chunk.Max.x, chunk.Max.y, chunk.Max.z) > PNPlaceableLooks.Reach) continue;
            foreach (var thing in chunk.Shown) PNPlaceableLooks.Show(thing);
        }
        if (all) foreach (var thing in looseShown) PNPlaceableLooks.Show(thing);
        if (all && ghostObject != null && ghostObject.activeSelf) PNPlaceableLooks.Show(ghostSeen);
        foreach (var definition in carried) PNPlaceableLooks.Carry(definition);
        PNPlaceableLooks.EndLook();
    }

    private Vector2 lean;
    private void RebuildDirty()
    {
        // the shadows lean another way now: they reach elsewhere, the meshes stay as they are
        if (lean != PNDrawnShadows.Direction) { lean = PNDrawnShadows.Direction; foreach (var chunk in chunks.Values) if (chunk.Solid != null && chunk.Solid.vertexCount > 0) { chunk.Solid.bounds = chunk.SolidReach.Box(); chunk.Measure(); } lookDue = true; }
        if (dirty.Count == 0) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var index in dirty) Rebuild(index);
        dirty.Clear();
        RebuildMilliseconds = clock.Elapsed.TotalMilliseconds;
    }

    // One picture by hand in Edit Mode, where LateUpdate does not run: what changed is built, the models are queued for `camera`, a picture's outline is shown; nothing fades and nothing bobs.
    public void DrawFor(Camera camera)
    {
        if (disposed || placements == null) return;
        RebuildDirty(); if (PNPlaceableLooks.Watches(this, out _)) Look(camera, NeedsAll(camera)); PNPlaceableLooks.Keep(); RebuildDirty();
        float pitch = PNCameraFacing.PitchDegrees(camera.transform.forward.x, camera.transform.forward.y, camera.transform.forward.z);
        Shader.SetGlobalVector(FacingId, new Vector4(Mathf.Cos(pitch * Mathf.Deg2Rad), Mathf.Sin(pitch * Mathf.Deg2Rad), 0f, 0f)); Shader.SetGlobalVector(FadeDepthId, Vector4.zero);
        PNDrawnShadows.SetGlobals(true); frameSet = -1;
        Models.Draw(camera);
        if (outlined > 0) DrawOutline(); else HideOutline();
    }

    // Whom things fade for when no local actor is followed (a tool's view, the checks); null = the local world context's actor.
    public static Transform FadeTarget { get; set; }

    // The camera pitch, the display clock and the followed character's rectangle, once per frame for every view.
    private static void SetGlobals()
    {
        if (frameSet == Time.frameCount) return;
        frameSet = Time.frameCount;
        var camera = PNViewCamera.Current;
        float pitch = camera != null ? PNCameraFacing.PitchDegrees(camera.transform.forward.x, camera.transform.forward.y, camera.transform.forward.z) : 0f;
        Shader.SetGlobalVector(FacingId, new Vector4(Mathf.Cos(pitch * Mathf.Deg2Rad), Mathf.Sin(pitch * Mathf.Deg2Rad), Time.time, 0f));
        PNDrawnShadows.SetGlobals();
        Transform followed = FadeTarget != null ? FadeTarget : PNLocalWorldContext.Current?.Actor != null ? PNLocalWorldContext.Current.Actor.transform : null;
        if (camera == null || followed == null) { Shader.SetGlobalVector(FadeDepthId, Vector4.zero); return; }
        var foot = followed.position;
        if (!FadeRect(camera, foot, out var rect, out float depth)) { Shader.SetGlobalVector(FadeDepthId, Vector4.zero); return; }
        Shader.SetGlobalVector(FadeId, rect);
        Shader.SetGlobalVector(FadeDepthId, new Vector4(depth, 1f, 0f, 0f));
    }

    // The character as a 0.8 x 1.8 m box standing at its foot, in normalized device coordinates, and its distance along the camera's forward.
    public const float FadeWidth = .8f, FadeHeight = 1.8f;
    public static bool FadeRect(Camera camera, Vector3 foot, out Vector4 rect, out float depth)
    {
        rect = default; depth = Vector3.Dot(foot - camera.transform.position, camera.transform.forward);
        if (depth <= camera.nearClipPlane) return false;
        var a = camera.WorldToViewportPoint(foot - Vector3.right * FadeWidth * .5f); var b = camera.WorldToViewportPoint(foot + Vector3.right * FadeWidth * .5f + Vector3.up * FadeHeight);
        float x0 = Mathf.Min(a.x, b.x) * 2 - 1, x1 = Mathf.Max(a.x, b.x) * 2 - 1, y0 = Mathf.Min(a.y, b.y) * 2 - 1, y1 = Mathf.Max(a.y, b.y) * 2 - 1;
        rect = new Vector4(x0, y0, x1, y1); return true;
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (placements != null) { placements.Added -= OnAdded; placements.Removed -= OnRemoved; placements.Hit -= OnHit; placements.Reworked -= OnReworked; }
        if (data != null) data.DecorChanged -= OnDecor;
        PNPlaceableLooks.Changed -= OnPictures;
        if (Models != null) { PNPlaceableModels.Changed -= Models.Reload; Models.Dispose(); }
        foreach (var chunk in chunks.Values)
        {
            if (chunk.Solid != null) DestroyImmediate(chunk.Solid); if (chunk.Flat != null) DestroyImmediate(chunk.Flat);
            if (chunk.SolidObject != null) DestroyImmediate(chunk.SolidObject); if (chunk.FlatObject != null) DestroyImmediate(chunk.FlatObject);
        }
        chunks.Clear(); chunkOf.Clear(); dirty.Clear(); loose.Clear();
        if (looseMesh != null) DestroyImmediate(looseMesh); if (looseObject != null) DestroyImmediate(looseObject);
        cracked.Clear(); cards.Clear(); outlined = 0;
        if (cardMesh != null) DestroyImmediate(cardMesh); if (cardObject != null) DestroyImmediate(cardObject);
        if (outlineMesh != null) DestroyImmediate(outlineMesh); if (outlineObject != null) DestroyImmediate(outlineObject);
        if (ghostMesh != null) DestroyImmediate(ghostMesh); if (ghostObject != null) DestroyImmediate(ghostObject);
    }
    private void OnDestroy() => Dispose();
}
#endif
