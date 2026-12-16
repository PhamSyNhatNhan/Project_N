#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: Draws the placed things that have a `look` in one grid world (Docs/PlaceablePlan.md 3.7, PL4). Static things are GATHERED: one mesh per 32 x 32-cell chunk (a quad per thing, four vertices
//     sharing its anchor; PN/PlaceableLook stands it up toward the camera, bobs it and cuts its alpha), rebuilt only when a thing of that chunk comes or goes. A thing that takes a hit leaves its
//     chunk mesh for a short shake in the LOOSE mesh (rebuilt every frame, a handful of things) and goes back. Lying-flat things (rugs) have their own see-through mesh per chunk, drawn before the
//     puppets. The followed character's screen rectangle and distance go to the shader each frame (the dot-grid fade); the camera pitch too. Every machine draws its own copy; nothing is sent.
//     Which way was chosen and why (chunk meshes, not GPU instancing): Docs/PlaceablePlan.md 10.4.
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
    private static Material cardMaterial, outlineMaterial, outlineFlatMaterial;
    private int outlined; private Color outlineColour;
    public int CardCount => cards.Count;
    public int CrackOf(int id) => cracked.TryGetValue(id, out var stage) ? stage : 0;
    internal static float CrackSeed(PNPlacedObject placed) => Mathf.Repeat(placed.Id * .61803f, 1f) * 8f;
    private bool disposed;
    // PL4c: the things whose look is a 3D model (instanced, same events and fade).
    public PNPlaceableModelView Models { get; private set; }

    private sealed class Chunk { public readonly SortedSet<int> Ids = new SortedSet<int>(); public Mesh Solid, Flat; public GameObject SolidObject, FlatObject; }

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
        PNPlaceableLooks.Changed += view.OnAtlas;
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

    private void OnAtlas() { chunkOf.Clear(); foreach (var c in chunks.Values) { c.Ids.Clear(); } cracked.Clear(); cards.Clear(); cardsDirty = true; foreach (var p in placements.All) { OnAdded(p); OnReworked(p); } foreach (var k in chunks.Keys) dirty.Add(k); }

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
        outlineMaterial = GhostMaterial(shader, "PN Placeable Look (outline)", false); outlineFlatMaterial = GhostMaterial(shader, "PN Placeable Look (outline, flat)", true);
        outlineMaterial.SetFloat("_Ghost", 2); outlineFlatMaterial.SetFloat("_Ghost", 2);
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
    // null hides it. False when nothing could be shown (no picture, the atlas or the model not ready). A 3D model: PNPlaceableModelView.ShowGhost.
    public bool ShowGhost(PNPlacedObject candidate, Color tint)
    {
        var look = candidate?.Definition.Settings.Look;
        if (disposed) return false;
        if (look?.IsModel == true) { if (ghostObject != null) ghostObject.SetActive(false); return Models.ShowGhost(candidate, tint); }
        Models.HideGhost();
        if (look == null) { if (ghostObject != null) ghostObject.SetActive(false); return false; }
        EnsureMaterials(); if (ghostMaterial == null || PNPlaceableLooks.Atlas == null) { if (ghostObject != null) ghostObject.SetActive(false); return false; }
        Clear(); AddQuad(candidate, Vector3.zero);
        if (positions.Count == 0) { if (ghostObject != null) ghostObject.SetActive(false); return false; }
        if (ghostMesh == null) ghostMesh = new Mesh { name = "looks preview", hideFlags = HideFlags.HideAndDontSave };
        Fill(ghostMesh, new Bounds(new Vector3(data.Width * data.CellSize * .5f, 0, data.Depth * data.CellSize * .5f), new Vector3(data.Width * data.CellSize + 40, 80, data.Depth * data.CellSize + 40)));
        if (ghostObject == null)
        {
            ghostObject = new GameObject("looks preview"); ghostObject.transform.SetParent(root, false);
            ghostObject.AddComponent<MeshFilter>().sharedMesh = ghostMesh;
            ghostRenderer = ghostObject.AddComponent<MeshRenderer>(); ghostRenderer.shadowCastingMode = ShadowCastingMode.Off; ghostRenderer.receiveShadows = false;
        }
        var material = look.Flat ? ghostFlatMaterial : ghostMaterial; material.mainTexture = PNPlaceableLooks.Atlas;
        ghostRenderer.sharedMaterial = material; ghostRenderer.sortingOrder = 20;
        var block = new MaterialPropertyBlock(); block.SetColor(GhostTintId, tint); ghostRenderer.SetPropertyBlock(block);
        ghostObject.SetActive(true);
        return true;
    }
    // ---- what a tool points at, and the cracks of things without a look (Docs/ToolWorkPlan.md 5, TW3) ----
    // How wide the outline is: metres in a picture's plane, pixels (on a screen 1080 high) around a model.
    public const float OutlineMetres = .016f, OutlinePixels = 4f;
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
        EnsureMaterials(); if (outlineMaterial == null || PNPlaceableLooks.Atlas == null) return;
        Clear(); AddQuad(placed, Shake(placed.Id)); if (positions.Count != 4) { HideOutline(); return; }
        // eight copies of the quad, each a little aside; a copy's corner carries the picture's own uv at that spot and its rectangle, so the shader leaves the picture itself out
        var a = corners[0]; var c = corners[2]; var u0 = uvs[0]; var u1 = uvs[2];
        var perMetre = new Vector2((u1.x - u0.x) / (c.x - a.x), (u1.y - u0.y) / (c.y - a.y));
        var rect = new Vector4(Mathf.Min(u0.x, u1.x), Mathf.Min(u0.y, u1.y), Mathf.Max(u0.x, u1.x), Mathf.Max(u0.y, u1.y));
        var p = positions.ToArray(); var u = uvs.ToArray(); var k = corners.ToArray(); var e = extras.ToArray(); Clear();
        for (int i = 0; i < 8; i++)
        {
            float turn = i * Mathf.PI * .25f; var shift = new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * OutlineMetres; int b = positions.Count;
            for (int j = 0; j < 4; j++)
            {
                positions.Add(p[j]); uvs.Add(u[j]); corners.Add(k[j] + new Vector4(shift.x, shift.y)); extras.Add(e[j]); feet.Add(rect);
                shades.Add(new Vector4(0, 0, u[j].x + shift.x * perMetre.x, u[j].y + shift.y * perMetre.y));
            }
            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1); indices.Add(b); indices.Add(b + 3); indices.Add(b + 2);
        }
        if (outlineMesh == null) outlineMesh = new Mesh { name = "looks outline", hideFlags = HideFlags.HideAndDontSave };
        Fill(outlineMesh, WorldBounds());
        if (outlineObject == null) { outlineObject = Holder("looks outline", outlineMesh, outlineMaterial); outlineRenderer = outlineObject.GetComponent<MeshRenderer>(); outlineRenderer.sortingOrder = 20; }
        var material = look.Flat ? outlineFlatMaterial : outlineMaterial; material.mainTexture = PNPlaceableLooks.Atlas; outlineRenderer.sharedMaterial = material;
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
            void Corner(float x, float y) { positions.Add(anchor); uvs.Add(Vector4.zero); corners.Add(new Vector4(x, y, 0, 0)); extras.Add(new Vector4(0, 0, half, h)); feet.Add(Vector4.zero); shades.Add(shade); }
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
    private static readonly List<Vector3> positions = new List<Vector3>();
    private static readonly List<Vector4> uvs = new List<Vector4>();
    private static readonly List<Vector4> corners = new List<Vector4>(), extras = new List<Vector4>(), feet = new List<Vector4>(), shades = new List<Vector4>();
    private static readonly List<int> indices = new List<int>();
    private static void Clear() { positions.Clear(); uvs.Clear(); corners.Clear(); extras.Clear(); feet.Clear(); shades.Clear(); indices.Clear(); }

    private void AddQuad(PNPlacedObject placed, Vector3 shake)
    {
        var support = SupportOf(placed); var quad = PNLookPlacement.Quad(placed, data.CellSize, support);
        if (!PNPlaceableLooks.TryGet(placed.Definition.Settings.Look, quad.Picture, out var uv, out var grow)) return;
        float u0 = quad.Mirror ? uv.xMax : uv.xMin, u1 = quad.Mirror ? uv.xMin : uv.xMax, hw = quad.Width * .5f, h = quad.Height;
        // PL4b: the baked copy carries an ink border; the quad grows by the same share so the picture keeps its size and place (`size` is the picture without the border).
        float gx = hw * (1 + 2 * grow.x), gy0 = -h * grow.y, gy1 = h * (1 + grow.y);
        var anchor = new Vector3(quad.X, data.Height(Mathf.Clamp(placed.X, 0, data.Width - 1), Mathf.Clamp(placed.Z, 0, data.Depth - 1)) + quad.Y, quad.Z) + shake;
        var extra = new Vector4(quad.Phase, quad.SupportZ - quad.Z, hw, h); float onTop = support != null ? 1f : 0f;
        var foot = FootOf(placed, quad.X, quad.Z, support != null);
        var look = placed.Definition.Settings.Look; var shade = new Vector4((float)look.ShadowCast, (float)look.ShadowFoot, PNWorkShare.Crack(placed.WorkShare), CrackSeed(placed));   // the look's `shadow` multipliers; the cracks
        int b = positions.Count;
        void Corner(float x, float y, float u, float v) { positions.Add(anchor); uvs.Add(new Vector4(u, v, quad.Y, onTop)); corners.Add(new Vector4(x, y, quad.BobAmplitude, quad.BobPeriod)); extras.Add(extra); feet.Add(foot); shades.Add(shade); }
        Corner(-gx, gy0, u0, uv.yMin); Corner(gx, gy0, u1, uv.yMin); Corner(gx, gy1, u1, uv.yMax); Corner(-gx, gy1, u0, uv.yMax);
        indices.Add(b); indices.Add(b + 2); indices.Add(b + 1); indices.Add(b); indices.Add(b + 3); indices.Add(b + 2);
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

    private void Fill(Mesh mesh, Bounds bounds)
    {
        mesh.Clear();
        if (positions.Count == 0) return;
        mesh.indexFormat = positions.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(positions); mesh.SetUVs(0, uvs); mesh.SetUVs(1, corners); mesh.SetUVs(2, extras); mesh.SetUVs(3, feet); mesh.SetUVs(4, shades); mesh.SetTriangles(indices, 0, false);
        mesh.bounds = bounds;   // the shader moves the corners: a generous box instead of the anchors' own
    }

    private Bounds ChunkBounds(int index)
    {
        float size = PNGridWorldLimits.ChunkCells * data.CellSize; int cx = index % data.ChunksX, cz = index / data.ChunksX;
        float reach = (float)PNLookLimits.MaxSize + 1f;
        return new Bounds(new Vector3((cx + .5f) * size, reach * .5f, (cz + .5f) * size), new Vector3(size + reach * 2, reach * 2 + 64f, size + reach * 2));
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
        solidMaterial.mainTexture = PNPlaceableLooks.Atlas; flatMaterial.mainTexture = PNPlaceableLooks.Atlas; fringeMaterial.mainTexture = PNPlaceableLooks.Atlas; shadowMaterial.mainTexture = PNPlaceableLooks.Atlas; footMaterial.mainTexture = PNPlaceableLooks.Atlas;   // one atlas per content session, shared by every world (SRP batcher friendly)
        var bounds = ChunkBounds(index); decorCounted = 0;
        foreach (var flat in new[] { false, true })
        {
            Clear();
            foreach (var id in chunk.Ids)
            {
                if (loose.ContainsKey(id)) continue;
                var placed = placements.Get(id); if (placed == null || placed.Definition.Settings.Look.Flat != flat) continue;
                AddQuad(placed, Vector3.zero);
            }
            AddDecor(index, flat);
            ref Mesh mesh = ref flat ? ref chunk.Flat : ref chunk.Solid;
            ref GameObject holder = ref flat ? ref chunk.FlatObject : ref chunk.SolidObject;
            if (positions.Count == 0) { if (holder != null) holder.SetActive(false); if (mesh != null) mesh.Clear(); continue; }
            if (mesh == null) mesh = new Mesh { name = (flat ? "looks flat " : "looks ") + index, hideFlags = HideFlags.HideAndDontSave };
            Fill(mesh, bounds);
            if (holder == null) { holder = Holder((flat ? "looks flat " : "looks ") + index, mesh, flat ? flatMaterial : solidMaterial); if (flat) holder.GetComponent<MeshRenderer>().sortingOrder = PNGridWorldHost.GroundSortingOrder + 1; }   // transparents sort by order before queue: after the ground (-100), before puppets (0)
            else holder.SetActive(true);
            if (!flat) SetFoot(holder);
        }
        decorPerChunk[index] = decorCounted;
        Rebuilds++;
    }

    private void RebuildLoose()
    {
        if (loose.Count == 0 || !loose.Keys.Any(chunkOf.ContainsKey)) { if (looseObject != null) looseObject.SetActive(false); return; }
        EnsureMaterials(); if (solidMaterial == null) return;
        Clear();
        foreach (var pair in loose)
        {
            var placed = placements.Get(pair.Key); if (placed == null || !chunkOf.ContainsKey(pair.Key)) continue;
            AddQuad(placed, Shake(placed.Id));
        }
        if (looseMesh == null) looseMesh = new Mesh { name = "looks loose", hideFlags = HideFlags.HideAndDontSave };
        Fill(looseMesh, new Bounds(new Vector3(data.Width * data.CellSize * .5f, 0, data.Depth * data.CellSize * .5f), new Vector3(data.Width * data.CellSize + 40, 80, data.Depth * data.CellSize + 40)));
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
        Models.Draw();
        DrawOutline();
        DecorDrawn = decorPerChunk.Values.Sum() + Models.DecorDrawn;
        Drawn = chunkOf.Count + Models.Drawn;
    }

    private void RebuildDirty()
    {
        if (dirty.Count == 0) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var index in dirty) Rebuild(index);
        dirty.Clear();
        RebuildMilliseconds = clock.Elapsed.TotalMilliseconds;
    }

    // One picture by hand in Edit Mode, where LateUpdate does not run: what changed is built and the models are queued for `camera`; nothing fades and nothing bobs.
    public void DrawFor(Camera camera)
    {
        if (disposed || placements == null) return;
        RebuildDirty();
        float pitch = PNCameraFacing.PitchDegrees(camera.transform.forward.x, camera.transform.forward.y, camera.transform.forward.z);
        Shader.SetGlobalVector(FacingId, new Vector4(Mathf.Cos(pitch * Mathf.Deg2Rad), Mathf.Sin(pitch * Mathf.Deg2Rad), 0f, 0f)); Shader.SetGlobalVector(FadeDepthId, Vector4.zero);
        PNDrawnShadows.SetGlobals(true); frameSet = -1;
        Models.Draw(camera);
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
        PNPlaceableLooks.Changed -= OnAtlas;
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
