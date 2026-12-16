#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// EN: PL10 (Docs/PlaceablePlan.md 3.12): the map tool's six new parts, as faces for the pure core (PNGridMapThings.cs, PNMapStepList.cs, PNPlaceAim.Thing):
//     1 placing things: the palette shows the things' own pictures, filtered by kind, tier and tag and searched by name; the Thing tool aims like the game's hand (PNPlaceAim.Thing: the same rules,
//       origin, turn and style), shows the ghost white or red with the reason by the pointer, puts small things and decor at a free position in metres (snapped to 12.5 cm, Shift = free), R turns,
//       T picks the next style; Select picks a thing or a decor, dragging it moves it, Ctrl+drag copies it, each one undo step; a decor's card sets its lift, direction and style.
//     4 the generator steps as a list built from the steps' declarations (add, remove, move, switch off), "Another seed"; the steps every world runs after the map is built are edited the same way,
//       saved in the map block and shown only as a preview layer.
//     5 the issue list in the dock (things that lost what holds them, steps that fall short, spawn points in walls); a click goes there.
//     2 the decor brush (density, weighted list, spacing, lift; Shift erases). 3 ambience zones (rect, circle, void band; kind and density), played in Edit Mode on the canvas. 6 layers in View.
// VI: Sáu phần mới của công cụ map (PL10), chỉ là mặt cho lõi thuần: đặt vật (bảng có hình, lọc, tìm; hình xem trước chung với trò chơi; đặt tự do; chọn, kéo di chuyển, Ctrl kéo sao chép),
//     danh sách bước sinh map, bảng lỗi, cọ rải đồ trang trí, vùng không khí chạy thử trong Edit Mode, ẩn hiện theo lớp.
public sealed partial class PNGridMapEditorWindow
{
    // ---- state ----
    public readonly PNThingFilter ThingFilter = new PNThingFilter();
    public int ThingStyle; public int DecorLift;   // the style and lift (cm) of what the Thing tool puts down
    public bool ShowGround = true, ShowDecor = true, ShowAmbience = true, ShowAfterPreview;
    public long AfterSeed = 1;
    public float AmbienceDensity = 10f, AmbienceBand = 3f; public int AmbienceKindIndex, AmbienceShape;   // 0 rect, 1 circle
    public readonly PNDecorBrush DecorBrush = new PNDecorBrush(7);
    public bool AmbiencePlaying;
    private PNMapStepList genList, afterList; private string genFrom, afterFrom;
    private List<PNGridDecor> afterPreview = new List<PNGridDecor>();
    private PNGridDecor selDecor;
    private double mouseX = -1, mouseZ = -1; private bool mouseShift;
    private bool movingSel, copyingSel; private double lastDabX = double.NaN, lastDabZ; private object dabStroke = new object();
    private readonly Dictionary<string, Texture2D> thingThumbs = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
    private double ambienceStart;
    private string issuesKey = "";

    private Func<string, PNMapStepDefinition> StepLookup => hub == null ? null : PNMapSteps.Of(hub);
    private PNPlaceableDefinition ChosenThing => things.Length == 0 ? null : things[Mathf.Clamp(ThingIndex, 0, things.Length - 1)];

    // ---- pointer in metres ----
    private bool ToMetres(Vector2 m, out double x, out double z)
    {
        var d = Doc.Data; double cx = (m.x - pan.x) / zoom, cz = d.Depth - (m.y - pan.y) / zoom;
        x = cx * d.CellSize; z = cz * d.CellSize;
        return cx >= 0 && cz >= 0 && cx < d.Width && cz < d.Depth;
    }
    private Vector2 MetresToScreen(double x, double z) => ToScreen((float)(x / Doc.Data.CellSize), (float)(z / Doc.Data.CellSize));
    private float MetresToPixels(double metres) => (float)(metres / Doc.Data.CellSize * zoom);

    // Points the tool at (x, z) metres as the mouse would (scripts and the review use it to show the ghost or a move without a real pointer).
    public void PointAt(double x, double z, bool shift = false) { mouseX = x; mouseZ = z; mouseShift = shift; Redraw(); }
    // Scripts' text forms: the steps after the build (a JSON array) and one ambience zone (a JSON object), each one undo step.
    public bool SetAfterStepsJson(string json) { if (hub == null && !LoadContent()) return false; return Try(() => Doc.SetAfterSteps(JArray.Parse(json), StepLookup)); }
    public bool AddAmbienceJson(string json) => Try(() => Doc.AddAmbience(new PNAmbienceZone(JObject.Parse(json), false)));
    // Opens a map of the session registry (a built-in or content map) as a new unsaved document, built the way a world builds it (its steps after the build included). For looking at a registered map.
    public bool OpenRegistered(string mapId, int cells = 128, float cell = .5f, long seed = 1)
    {
        if (hub == null && !LoadContent()) return false;
        try
        {
            var entry = PNGridMaps.Find(hub, mapId) ?? throw new ArgumentException("No registered map " + mapId + ".");
            var descriptor = new PNGridWorldDescriptor(cells, cells, cell, mapId, seed);
            var snapshot = entry.Build(descriptor, groundNames, walkable, Resolve, groundContent);
            Doc = PNGridMapDoc.FromSnapshot(snapshot, walkable, Resolve, groundContent, descriptor);
            FilePath = null; Issues.Clear(); Dirty(); fitPending = true; ClearSelection(); Status = "Opened registered map " + mapId + "."; return true;
        }
        catch (Exception error) { Status = error.Message; return false; }
    }
    // For the review: where (x, z) metres lie in the window, and a mouse event sent to the window like a real one (the canvas reads it in its own handler).
    public Vector2 WindowPointOf(double x, double z) => flatBox.LocalToWorld(MetresToScreen(x, z));
    public void SendMouse(EventType type, Vector2 windowPoint, EventModifiers modifiers = EventModifiers.None, int button = 0)
    {
        var e = new Event { type = type, mousePosition = windowPoint, button = button, modifiers = modifiers, clickCount = 1 };
        SendEvent(e);
    }
    public void ShowMapDialog(bool open = true) { if (open) OpenMapDialog(false); else CloseMapDialog(); }
    // For the review: shows more things in the palette beside the registered ones (they cannot be placed: the document does not know them).
    public void AddThings(IEnumerable<PNPlaceableDefinition> more)
    { things = more.Concat(things).ToArray(); thingNames = things.Select(x => x.Id.ToString()).ToArray(); foreach (var n in thingNames) offered.Add(n); PaletteTab = 1; bodyKey = ""; RefreshUi(); }
    public void ChooseThing(string id) { int at = Array.IndexOf(thingNames, id); if (at >= 0) { ThingIndex = at; ThingStyle = 0; Current = Tool.Place; optionsKey = ""; bodyKey = ""; } }

    // ---- part 1: the Thing tool ----
    private PNAimedThing AimAtMouse()
    {
        var definition = ChosenThing;
        if (Doc == null || definition == null || mouseX < 0) return default;
        if (!PNPlaceTurns.Allows(definition.Settings, ThingDirection)) ThingDirection = 0;
        int styles = PNPlaceTurns.Styles(definition.Settings); if (ThingStyle >= styles) ThingStyle = 0;
        return PNPlaceAim.Thing(Doc.Data, Doc.Placements, definition, mouseX, mouseZ, ThingDirection, ThingStyle, mouseShift);
    }
    // A decor is allowed anywhere inside the world (it takes no room).
    private static bool AimAllowed(PNPlaceableDefinition definition, in PNAimedThing aim)
        => aim.Kind != PNAimKind.None && (aim.Check.Ok || definition.Settings.Decor && aim.Check.Code == PNPlacementReasons.WorldFull);

    private void PlaceAimedThing()
    {
        var definition = ChosenThing; if (definition == null) return;
        var aim = AimAtMouse(); if (aim.Kind == PNAimKind.None) { Status = "No wall face near the pointer to hang it on."; return; }
        if (!AimAllowed(definition, aim)) { Status = "Refused: " + (aim.Check.Detail ?? aim.Check.Code); return; }
        string id = definition.Id.ToString();
        if (definition.Settings.Decor) Try(() => Doc.PlaceDecor(id, aim.Fine.Value.X, aim.Fine.Value.Z, aim.Direction, aim.Style, DecorLift));
        else if (aim.Fine.HasValue) Try(() => Doc.PlaceSmall(id, aim.Fine.Value.X, aim.Fine.Value.Z, aim.Direction, aim.Style));
        else Try(() => Doc.Place(id, aim.X, aim.Z, aim.Direction, aim.Style));
        // like the game's hand (decision 12): another random style after each placement
        int styles = PNPlaceTurns.Styles(definition.Settings); if (styles > 1) ThingStyle = UnityEngine.Random.Range(0, styles);
        optionsKey = "";
    }

    private void NextThingStyle() { var d = ChosenThing; if (d == null) return; ThingStyle = (ThingStyle + 1) % PNPlaceTurns.Styles(d.Settings); optionsKey = ""; cardKey = ""; Redraw(); }
    private void TurnThing() { var d = ChosenThing; ThingDirection = d == null ? (ThingDirection + 1) & 3 : PNPlaceTurns.Next(d.Settings, ThingDirection); optionsKey = ""; cardKey = ""; Redraw(); }

    // The thing's own picture (its first one of `style`), read from its pack, or a small picture of its 3D model (turned like the thing when its look turns); null for a bundle's model or a file
    // that cannot be read.
    private Texture2D ThingThumb(PNPlaceableDefinition definition, int style = 0, int direction = 0)
    {
        var look = definition?.Settings.Look;
        if (look != null && look.IsModel) return ModelThumb(look.ModelOf(style), look.Rotate == PNLookRotate.Four ? direction & 3 : 0);
        if (look == null || look.Styles.Count == 0) return null;
        var pictures = look.Styles[((style % look.Styles.Count) + look.Styles.Count) % look.Styles.Count]; if (pictures.Count == 0) return null;
        var picture = pictures[0]; string key = picture.ToString();
        if (thingThumbs.TryGetValue(key, out var texture)) return texture;
        try
        {
            FindPack(picture.Pack, picture.Path);
            var bytes = PNVisualPacks.Read(picture.Pack, picture.Path);
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, name = "Map tool " + key, filterMode = FilterMode.Bilinear };
            if (bytes == null || !texture.LoadImage(bytes, false)) { DestroyImmediate(texture); texture = null; }
        }
        catch (Exception) { texture = null; }
        thingThumbs[key] = texture; return texture;
    }
    // the Editor publishes no packs: the base pack is read from StreamingAssets (a mod pack's things show as footprints here)
    private static void FindPack(string pack, string path)
    { if (!PNVisualPacks.TryResolve(pack, path, out _) && pack == "project_n") PNVisualPacks.Set("project_n", System.IO.Path.Combine(Application.streamingAssetsPath, "BaseContent")); }
    private Texture2D ModelThumb(PNLookModel model, int turns)
    {
        string key = "model " + model + " " + turns; if (thingThumbs.TryGetValue(key, out var texture)) return texture;
        try { if (!model.IsBundle) FindPack(model.Pack, model.Path); texture = PNPlaceableModels.Picture(model, turns, 128); }
        catch (Exception error) { texture = null; Debug.LogWarning("Map tool: no picture of the model " + model + " (" + error.Message + ")."); }
        thingThumbs[key] = texture; return texture;
    }
    private void FreeThingThumbs() { foreach (var t in thingThumbs.Values) if (t != null) DestroyImmediate(t); thingThumbs.Clear(); }

    // The palette's Things tab head: what kind, which tier, which tag (the search box above filters by name).
    private void ThingFilterBar(VisualElement c)
    {
        var kinds = Row(); kinds.style.flexWrap = Wrap.Wrap; c.Add(kinds);
        foreach (var (label, kind) in new[] { ("All", PNThingFilter.Kinds.All), ("Things", PNThingFilter.Kinds.Things), ("Decor", PNThingFilter.Kinds.Decor) })
        { var k = kind; var chip = Chip(label, () => { ThingFilter.Kind = k; paletteKey = ""; RefreshUi(); }, ThingFilter.Kind == k); chip.style.fontSize = 11; kinds.Add(chip); }
        var tiers = new List<string> { "any tier" }; tiers.AddRange(Enum.GetNames(typeof(PNPlaceTier)).Select(n => n.ToLowerInvariant()));
        var tier = new DropdownField(tiers, ThingFilter.Tier.HasValue ? (int)ThingFilter.Tier.Value + 1 : 0); Skin(tier); tier.style.marginTop = 2;
        tier.RegisterValueChangedCallback(e => { int i = tiers.IndexOf(e.newValue); ThingFilter.Tier = i <= 0 ? (PNPlaceTier?)null : (PNPlaceTier)(i - 1); paletteKey = ""; RefreshUi(); });
        c.Add(tier);
        var tags = new List<string> { "any tag" }; tags.AddRange(things.Where(x => offered.Contains(x.Id.ToString())).SelectMany(PNThingFilter.Tags).Distinct().OrderBy(x => x, StringComparer.Ordinal));
        var tag = new DropdownField(tags, Math.Max(0, tags.IndexOf(ThingFilter.Tag))); Skin(tag);
        tag.RegisterValueChangedCallback(e => { ThingFilter.Tag = e.newValue == "any tag" ? "" : e.newValue; paletteKey = ""; RefreshUi(); });
        c.Add(tag);
    }

    // A tile's picture: the thing's own picture when it has one, else its footprint.
    private VisualElement ThingTile(PNPlaceableDefinition def, int size)
    {
        var texture = ThingThumb(def);
        if (texture == null) return ThingPicture(def, size);
        var tile = new VisualElement { pickingMode = PickingMode.Ignore }; tile.style.width = size; tile.style.height = size; tile.style.backgroundColor = FieldColor; Radius(tile.style, 5);
        var image = new Image { image = texture, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore }; image.style.flexGrow = 1; image.style.marginLeft = 3; image.style.marginRight = 3; image.style.marginTop = 3; image.style.marginBottom = 3;
        tile.Add(image);
        if (def.Settings.Decor) { var dot = new VisualElement { pickingMode = PickingMode.Ignore }; var s = dot.style; s.position = Position.Absolute; s.right = 3; s.top = 3; s.width = 6; s.height = 6; Radius(s, 3); s.backgroundColor = new Color(.43f, .78f, .69f); tile.Add(dot); }
        return tile;
    }

    // ---- part 1: select, move, copy ----
    private bool SelectDecorAt(int x, int z)
    {
        var decor = Doc.DecorAt(x, z); if (!decor.HasValue) return false;
        selKind = "decor"; selDecor = decor.Value; selName = decor.Value.Definition; selA = decor.Value.Px; selB = decor.Value.Pz; selC = decor.Value.Direction; selD = decor.Value.Lift; cardKey = "";
        return true;
    }

    private bool OnSelected(double x, double z)
    {
        if (selKind == "thing") { var t = Doc.Placements.At(selA, selB); if (t == null) return false; var r = t.Region; double s = Doc.Data.CellSize; return x >= r.X0 * s && x < (r.X1 + 1) * s && z >= r.Z0 * s && z < (r.Z1 + 1) * s; }
        if (selKind == "decor") { double dx = PNPlacementFine.Metres(selDecor.Px) - x, dz = PNPlacementFine.Metres(selDecor.Pz) - z; return dx * dx + dz * dz <= .5 * .5 || Doc.DecorAt((int)(x / Doc.Data.CellSize), (int)(z / Doc.Data.CellSize))?.Equals(selDecor) == true; }
        return false;
    }

    // The drop of a move (or of a copy, Ctrl): the thing's spot under the pointer, by the same aim as placing.
    private void DropSelection(bool copy)
    {
        if (selKind == "thing")
        {
            var t = Doc.Placements.At(selA, selB); if (t == null) return;
            var aim = PNPlaceAim.Thing(Doc.Data, Doc.Placements, t.Definition, mouseX, mouseZ, t.Direction, t.Style, mouseShift);
            if (aim.Kind == PNAimKind.None) return;
            if (copy) { if (Try(() => Doc.CopyThing(t.Id, aim.Fine?.X ?? aim.X, aim.Fine?.Z ?? aim.Z))) Status = "Copied " + t.Definition.Id + "."; }
            else if (Try(() => { var moved = aim.Fine.HasValue ? Doc.MoveSmall(t.Id, aim.Fine.Value.X, aim.Fine.Value.Z, aim.Direction) : Doc.MoveThing(t.Id, aim.X, aim.Z, aim.Direction); selA = moved.X; selB = moved.Z; }))
                Status = "Moved " + t.Definition.Id + ".";
        }
        else if (selKind == "decor")
        {
            var fine = PNPlaceAim.Fine(mouseX, mouseZ, !mouseShift);
            if (copy) Try(() => Doc.PlaceDecor(selDecor.Definition, fine.X, fine.Z, selDecor.Direction, selDecor.Style, selDecor.Lift));
            else if (Try(() => { selDecor = Doc.MoveDecor(selDecor, fine.X, fine.Z, selDecor.Direction, selDecor.Style, selDecor.Lift); selA = selDecor.Px; selB = selDecor.Pz; })) Status = "Moved " + selDecor.Definition + ".";
        }
        cardKey = "";
    }

    private void DecorCard(VisualElement c)
    {
        var def = Resolve(selDecor.Definition);
        var head = Row(); c.Add(head); if (def != null) { var pic = ThingTile(def, 44); pic.style.marginRight = 8; head.Add(pic); }
        var col = new VisualElement(); col.style.flexGrow = 1; head.Add(col);
        col.Add(Text(ThingShort(selDecor.Definition), bold: true));
        col.Add(Text("decor at (" + PNPlacementFine.Metres(selDecor.Px).ToString("0.00") + ", " + PNPlacementFine.Metres(selDecor.Pz).ToString("0.00") + ") m. Drag it to move, Ctrl+drag to copy.", true));
        void Apply(int dir, int style, int lift) => Try(() => { selDecor = Doc.MoveDecor(selDecor, selDecor.Px, selDecor.Pz, dir, style, lift); selC = selDecor.Direction; selD = selDecor.Lift; cardKey = ""; });
        var dirs = Row(); dirs.style.marginTop = 4; c.Add(dirs); dirs.Add(Text("Direction ", true));
        for (int d = 0; d < 4; d++) { int dir = d; dirs.Add(Chip(dir.ToString(), () => Apply(dir, selDecor.Style, selDecor.Lift), selDecor.Direction == dir)); }
        int styles = def == null ? 1 : PNPlaceTurns.Styles(def.Settings);
        if (styles > 1) { var st = Row(); c.Add(st); st.Add(Text("Style ", true)); for (int s = 0; s < styles; s++) { int style = s; st.Add(Chip(style.ToString(), () => Apply(selDecor.Direction, style, selDecor.Lift), selDecor.Style == style)); } }
        var lift = new SliderInt("Lift (cm)", -200, 400) { value = selDecor.Lift, showInputField = true }; Skin(lift); c.Add(lift);
        lift.RegisterCallback<PointerCaptureOutEvent>(e => Apply(selDecor.Direction, selDecor.Style, lift.value));
        lift.RegisterCallback<FocusOutEvent>(e => { if (lift.value != selDecor.Lift) Apply(selDecor.Direction, selDecor.Style, lift.value); });
    }

    // ---- part 2: the decor brush ----
    private void DecorBrushCard(VisualElement c)
    {
        c.Add(Text("Decor brush", bold: true));
        c.Add(Text("Drag to strew the decor below by their weights; Shift erases. Each stroke is one undo step; every piece is saved on its own.", true));
        FloatRow(c, "Radius (m)", (float)DecorBrush.Radius, .2f, 12f, v => DecorBrush.Radius = v);
        FloatRow(c, "Density (per 100 m²)", (float)DecorBrush.Density, 1f, 400f, v => DecorBrush.Density = v);
        FloatRow(c, "Spacing (m)", (float)DecorBrush.Spacing, 0f, 4f, v => DecorBrush.Spacing = v);
        var lifts = Row(); c.Add(lifts);
        var lo = new IntegerField("Lift from (cm)") { value = DecorBrush.LiftMin }; Skin(lo); lo.RegisterValueChangedCallback(e => DecorBrush.LiftMin = e.newValue); c.Add(lo);
        var hi = new IntegerField("Lift to (cm)") { value = DecorBrush.LiftMax }; Skin(hi); hi.RegisterValueChangedCallback(e => DecorBrush.LiftMax = e.newValue); c.Add(hi);
        var turn = new Toggle("Random direction") { value = DecorBrush.Turn }; turn.Query<Label>().ForEach(l => l.style.color = TextColor); turn.RegisterValueChangedCallback(e => DecorBrush.Turn = e.newValue); c.Add(turn);
        var decor = things.Where(t => t.Settings.Decor && offered.Contains(t.Id.ToString())).ToList();
        if (decor.Count == 0) { c.Add(Text("No decor is registered.", true)); return; }
        var title = Text("Weights", bold: true); title.style.marginTop = 6; c.Add(title);
        foreach (var d in decor)
        {
            string id = d.Id.ToString(); int at = DecorBrush.Things.FindIndex(t => t.Id == id); double w = at >= 0 ? DecorBrush.Things[at].Weight : 0;
            var row = Row(); row.style.marginBottom = 2; c.Add(row); var pic = ThingTile(d, 28); pic.style.marginRight = 6; row.Add(pic);
            var field = new FloatField(ThingShort(id) + (testIds.Contains(id) ? " (test)" : "")) { value = (float)w }; Skin(field); field.style.flexGrow = 1; row.Add(field);
            field.RegisterValueChangedCallback(e => { int i = DecorBrush.Things.FindIndex(t => t.Id == id); if (i >= 0) DecorBrush.Things.RemoveAt(i); if (e.newValue > 0) DecorBrush.Things.Add((id, e.newValue)); });
        }
    }

    private void FloatRow(VisualElement c, string label, float value, float min, float max, Action<float> set)
    { var s = new Slider(label, min, max) { value = value, showInputField = true }; Skin(s); s.RegisterValueChangedCallback(e => set(e.newValue)); c.Add(s); }

    private void Dab(bool erase)
    {
        if (double.IsNaN(lastDabX) || Math.Abs(mouseX - lastDabX) + Math.Abs(mouseZ - lastDabZ) >= DecorBrush.Radius * .5)
        {
            lastDabX = mouseX; lastDabZ = mouseZ;
            if (erase) { int n = 0; Try(() => Doc.InStroke(dabStroke, () => n = DecorBrush.Erase(Doc, mouseX, mouseZ))); if (n > 0) Status = "Erased " + n + " decor."; }
            else
            {
                if (!DecorBrush.Things.Any(t => t.Weight > 0)) { Status = "Give a decor a weight in the card first."; return; }
                int n = 0; Try(() => Doc.InStroke(dabStroke, () => n = DecorBrush.Dab(Doc, mouseX, mouseZ).Count)); if (n > 0) Status = "Strewed " + n + " decor.";
            }
        }
    }

    // ---- part 3: ambience zones ----
    private List<string> AmbienceKinds() => hub == null ? new List<string>() : Offer<PNAmbienceDefinition>(PNContentLists.MapAmbience).ToList();
    private string Labelled(string id) => testIds.Contains(id) ? id + " (test)" : id;

    private void AmbienceCard(VisualElement c)
    {
        c.Add(Text("Ambience", bold: true));
        var kinds = AmbienceKinds();
        if (kinds.Count == 0) { c.Add(Text("No ambience kind is registered.", true)); return; }
        AmbienceKindIndex = Mathf.Clamp(AmbienceKindIndex, 0, kinds.Count - 1);
        var kind = new DropdownField("Kind", kinds, AmbienceKindIndex, Labelled, Labelled); Skin(kind); kind.RegisterValueChangedCallback(e => AmbienceKindIndex = kinds.IndexOf(e.newValue)); c.Add(kind);
        var shapes = Row(); c.Add(shapes); shapes.Add(Text("Drag a ", true));
        shapes.Add(Chip("rect", () => { AmbienceShape = 0; cardKey = ""; RefreshUi(); }, AmbienceShape == 0)); shapes.Add(Chip("circle", () => { AmbienceShape = 1; cardKey = ""; RefreshUi(); }, AmbienceShape == 1));
        FloatRow(c, "Density (per 100 m²)", AmbienceDensity, 0f, (float)PNAmbienceLimits.MaxDensity, v => AmbienceDensity = v);
        var band = Row(); band.style.marginTop = 4; c.Add(band);
        var bandField = new FloatField("Void band (m)") { value = AmbienceBand }; Skin(bandField); bandField.style.flexGrow = 1; bandField.RegisterValueChangedCallback(e => AmbienceBand = e.newValue); band.Add(bandField);
        band.Add(Chip("Add band", () => AddAmbienceZone(new JObject { ["shape"] = "void_band", ["band"] = AmbienceBand })));
        var play = Chip(AmbiencePlaying ? "Stop" : "Play here (Edit Mode)", () => { AmbiencePlaying = !AmbiencePlaying; ambienceStart = EditorApplication.timeSinceStartup; cardKey = ""; RefreshUi(); Redraw(); }, AmbiencePlaying);
        play.style.marginTop = 6; c.Add(play);
        if (Doc == null) return;
        var title = Text("Zones of the map", bold: true); title.style.marginTop = 8; c.Add(title);
        if (Doc.Meta.Ambience.Count == 0) c.Add(Text("None yet.", true));
        for (int i = 0; i < Doc.Meta.Ambience.Count; i++)
        {
            int at = i; var z = Doc.Meta.Ambience[i]; var row = Row(); c.Add(row);
            string where = z.Shape == PNAmbienceShape.Rect ? "rect " + z.X0.ToString("0.#") + "," + z.Z0.ToString("0.#") + " to " + z.X1.ToString("0.#") + "," + z.Z1.ToString("0.#") : z.Shape == PNAmbienceShape.Circle ? "circle r " + z.Radius.ToString("0.#") : z.Shape == PNAmbienceShape.VoidBand ? "void band " + z.Band.ToString("0.#") + " m" : "whole room";
            var l = Text(ThingShort(z.Kind) + "  " + where + "  · " + z.Density.ToString("0.#"), true); l.style.flexGrow = 1; row.Add(l);
            row.Add(Chip("✕", () => { Try(() => Doc.RemoveAmbience(at)); cardKey = ""; }));
        }
    }

    // Adds a zone of the chosen kind and density: from a dragged region (rect or circle) or the fields given.
    private void AddAmbienceZone(PNGridRegion region)
    {
        double s = Doc.Data.CellSize, x0 = region.X0 * s, z0 = region.Z0 * s, x1 = (region.X1 + 1) * s, z1 = (region.Z1 + 1) * s;
        if (AmbienceShape == 1) AddAmbienceZone(new JObject { ["shape"] = "circle", ["circle"] = new JArray(Math.Round((x0 + x1) / 2, 2), Math.Round((z0 + z1) / 2, 2), Math.Round(Math.Max(x1 - x0, z1 - z0) / 2, 2)) });
        else AddAmbienceZone(new JObject { ["shape"] = "rect", ["rect"] = new JArray(x0, z0, x1, z1) });
    }
    private void AddAmbienceZone(JObject shape)
    {
        var kinds = AmbienceKinds(); if (kinds.Count == 0) { Status = "No ambience kind is registered."; return; }
        shape["kind"] = kinds[Mathf.Clamp(AmbienceKindIndex, 0, kinds.Count - 1)]; shape["density"] = Math.Round(AmbienceDensity, 2);
        if (Try(() => { var zone = new PNAmbienceZone(shape, false); zone.ValidateReferences(hub); Doc.AddAmbience(zone); })) { Status = "Ambience zone added."; cardKey = ""; }
    }

    private void DrawAmbience()
    {
        double w = Doc.Data.Width * Doc.Data.CellSize, dpt = Doc.Data.Depth * Doc.Data.CellSize;
        for (int i = 0; i < Doc.Meta.Ambience.Count; i++)
        {
            var zone = Doc.Meta.Ambience[i]; Handles.color = new Color(1f, .62f, .84f, .9f);
            switch (zone.Shape)
            {
                case PNAmbienceShape.Rect: { var a = MetresToScreen(zone.X0, zone.Z1); var b = MetresToScreen(zone.X1, zone.Z0); Handles.DrawSolidRectangleWithOutline(Rect.MinMaxRect(a.x, a.y, b.x, b.y), new Color(1f, .62f, .84f, .06f), Handles.color); break; }
                case PNAmbienceShape.Circle: Handles.DrawWireDisc(MetresToScreen(zone.X0, zone.Z0), Vector3.forward, MetresToPixels(zone.Radius)); break;
                case PNAmbienceShape.VoidBand: { var a = MetresToScreen(-zone.Band, dpt + zone.Band); var b = MetresToScreen(w + zone.Band, -zone.Band); Handles.DrawSolidRectangleWithOutline(Rect.MinMaxRect(a.x, a.y, b.x, b.y), Color.clear, Handles.color); break; }
            }
            if (!AmbiencePlaying || hub == null || !EveId.TryParse(zone.Kind, out var kindId) || !hub.Ambience().TryGet(kindId, out var kind)) continue;
            var region = PNAmbienceRegion.Of(zone, w, dpt); var field = new PNAmbienceField(kind, zone, (ulong)(i + 1) * 0x9E3779B97F4A7C15UL);
            int count = Math.Min(field.Wanted(region, 1), 600); var pieces = new PNAmbiencePiece[count];
            field.Sample(region, EditorApplication.timeSinceStartup - ambienceStart, count, pieces);
            var colour = new Color(kind.Red / 255f, kind.Green / 255f, kind.Blue / 255f, 1f);
            foreach (var p in pieces)
            {
                var at = MetresToScreen(p.X, p.Z); float r = Mathf.Max(1.5f, MetresToPixels(p.Size) * .5f);
                EditorGUI.DrawRect(new Rect(at.x - r, at.y - r, r * 2, r * 2), new Color(colour.r, colour.g, colour.b, Mathf.Clamp01(p.Alpha) * .9f));
            }
        }
    }

    // ---- part 4: the generator steps and the steps after the build ----
    private PNMapStepList GenList
    {
        get
        {
            if (genList == null || genFrom != Chain)
            {
                try { genList = PNMapStepList.FromTool(JArray.Parse(Chain)); } catch (Exception) { genList = new PNMapStepList(); }
                genFrom = Chain;
            }
            return genList;
        }
    }
    private void SaveGenList() { Chain = GenList.ToolJson().ToString(); genFrom = Chain; dialogKey = ""; }

    private PNMapStepList AfterList
    {
        get
        {
            string now = Doc == null ? "" : Doc.Meta.Steps.ToString(Newtonsoft.Json.Formatting.None);
            if (afterList == null || afterFrom != now) { afterList = PNMapStepList.From(Doc == null ? new JArray() : Doc.Meta.Steps); afterFrom = now; }
            return afterList;
        }
    }
    private void SaveAfterList()
    {
        var list = afterList; if (list == null || Doc == null) return;
        if (Try(() => Doc.SetAfterSteps(list.Chain(), StepLookup))) { afterFrom = Doc.Meta.Steps.ToString(Newtonsoft.Json.Formatting.None); afterList = list; if (ShowAfterPreview) RefreshAfterPreview(); }
        dialogKey = "";
    }

    public void RefreshAfterPreview()
    {
        afterPreview = new List<PNGridDecor>();
        if (Doc == null || hub == null) return;
        try { afterPreview = Doc.PreviewAfterSteps(StepLookup, AfterSeed); Status = "Preview of the steps after the build: " + afterPreview.Count + " decor for world seed " + AfterSeed + "."; }
        catch (Exception error) { Status = "Steps after the build: " + error.Message; }
        Redraw();
    }

    private void StepsBody(VisualElement c, Action<string> H)
    {
        H("Generator (when the map is made)");
        var seedRow = Row(); c.Add(seedRow);
        var seed = new LongField("Seed") { value = Seed }; Skin(seed); seed.style.flexGrow = 1; seed.RegisterValueChangedCallback(e => Seed = e.newValue); seedRow.Add(seed);
        StepListEditor(c, GenList, SaveGenList);
        var run = Row(); run.style.marginTop = 4; c.Add(run);
        run.Add(Chip("Run generator", () => RunGenerator()));
        run.Add(Chip("Another seed", () => { if (Doc != null && Doc.UndoCount > 0 && Doc.LastUndoName == "generate") Doc.Undo(); Seed = UnityEngine.Random.Range(1, int.MaxValue); RunGenerator(); dialogKey = ""; }));

        H("Steps every world runs after the map is built");
        c.Add(Text("Saved in the map block; they run on the host with the world's seed and may only put down decor. Here they are only a preview layer.", true));
        if (Doc == null) { c.Add(Text("No map.", true)); return; }
        StepListEditor(c, AfterList, SaveAfterList);
        var prow = Row(); prow.style.marginTop = 4; c.Add(prow);
        var aseed = new LongField("World seed") { value = AfterSeed }; Skin(aseed); aseed.style.flexGrow = 1; aseed.RegisterValueChangedCallback(e => AfterSeed = e.newValue); prow.Add(aseed);
        var prow2 = Row(); c.Add(prow2);
        prow2.Add(Chip(ShowAfterPreview ? "Hide preview" : "Show preview", () => { ShowAfterPreview = !ShowAfterPreview; if (ShowAfterPreview) RefreshAfterPreview(); dialogKey = ""; Redraw(); }, ShowAfterPreview));
        prow2.Add(Chip("Another seed", () => { AfterSeed = UnityEngine.Random.Range(1, int.MaxValue); ShowAfterPreview = true; RefreshAfterPreview(); dialogKey = ""; }));
    }

    // One list: a row per step (switch, id, up, down, remove; its problem in red) with a box per declared field; "+ step" adds one.
    private void StepListEditor(VisualElement c, PNMapStepList list, Action save)
    {
        var lookup = StepLookup;
        for (int i = 0; i < list.Entries.Count; i++)
        {
            int at = i; var entry = list.Entries[i];
            var box = new VisualElement(); var bs = box.style; bs.marginTop = 4; bs.paddingLeft = 6; bs.paddingRight = 6; bs.paddingTop = 4; bs.paddingBottom = 4; Radius(bs, 5); bs.backgroundColor = new Color(1, 1, 1, .04f); c.Add(box);
            var head = Row(); box.Add(head);
            var on = new Toggle { value = entry.Enabled, tooltip = "Switched off: left out of the chain (kept here)" }; on.RegisterValueChangedCallback(e => { entry.Enabled = e.newValue; save(); }); head.Add(on);
            var name = Text(entry.Step ?? "?", bold: true); name.style.flexGrow = 1; if (!entry.Enabled) name.style.color = DimColor; head.Add(name);
            head.Add(Chip("▲", () => { if (list.Move(at, at - 1)) save(); })); head.Add(Chip("▼", () => { if (list.Move(at, at + 1)) save(); })); head.Add(Chip("✕", () => { list.Remove(at); save(); }));
            PNMapStepDefinition definition = null;
            try { definition = lookup?.Invoke(entry.Step); } catch (Exception) { }
            if (definition != null)
                foreach (var field in definition.Fields)
                {
                    var f = field;
                    var text = new TextField(f.Name + (f.Required ? " *" : "")) { value = PNMapStepList.Show(entry, f), isDelayed = true };
                    text.tooltip = f.Description + "\n" + f.Type + (f.Min.HasValue || f.Max.HasValue ? ", " + f.Min + " to " + f.Max : "") + (f.Default != null ? ", default " + f.Default.ToString(Newtonsoft.Json.Formatting.None) : "") + (f.Type == PNMapStepFieldType.IdList || f.Type == PNMapStepFieldType.NumberList ? " (comma separated)" : "");
                    Skin(text); text.RegisterValueChangedCallback(e => { try { PNMapStepList.SetField(entry, f, e.newValue); save(); } catch (Exception error) { Status = f.Name + ": " + error.Message; } });
                    box.Add(text);
                }
            string problem = lookup == null ? null : PNMapStepList.Problem(entry, lookup);
            if (problem != null) { var p = Text(problem); p.style.color = new Color(1f, .5f, .45f); p.style.fontSize = 11; box.Add(p); }
        }
        if (hub == null) return;
        var ids = Offer<PNMapStepDefinition>(PNContentLists.MapSteps).ToList();
        var add = Row(); add.style.marginTop = 4; c.Add(add);
        var pick = new DropdownField(ids, 0, Labelled, Labelled); Skin(pick); pick.style.flexGrow = 1; add.Add(pick);
        add.Add(Chip("+ step", () => { if (hub.MapSteps().TryGet(EveId.Parse(pick.value), out var d)) { list.Add(d); save(); } }));
    }

    // ---- part 5: the issue list in the dock ----
    private void IssuesList(VisualElement c)
    {
        var row = Row(); c.Add(row);
        row.Add(Chip("Check again", () => { Validate(); paletteKey = ""; RefreshUi(); }));
        if (Doc == null) { c.Add(Text("No map.", true)); return; }
        if (Issues.Count == 0) { c.Add(Text("No issues. (Checked: spawn points and groups on open ground, gates reachable, things on their cells and held by what they need, the steps after the build.)", true)); return; }
        foreach (var issue in Issues)
        {
            var iss = issue; var b = new Button(() => { if (iss.X >= 0) JumpTo(iss.X, iss.Z); }) { tooltip = iss.X >= 0 ? "Go to cell (" + iss.X + ", " + iss.Z + ")" : "" };
            b.text = (iss.Level == PNMapIssueLevel.Error ? "● " : "○ ") + iss.Message + (iss.X >= 0 ? "  ›" : "");
            var s = b.style; s.whiteSpace = WhiteSpace.Normal; s.unityTextAlign = TextAnchor.MiddleLeft; s.backgroundColor = Color.clear; Border(s, 0, Color.clear); s.marginLeft = 0; s.marginRight = 0; s.paddingLeft = 2;
            s.color = iss.Level == PNMapIssueLevel.Error ? new Color(1f, .55f, .5f) : new Color(1f, .82f, .45f); s.fontSize = 12; c.Add(b);
        }
    }
    // Checks again when the map changed and the list is open (at most every refresh).
    private void KeepIssuesFresh()
    {
        if (Doc == null || PaletteTab != 2) return;
        string key = Doc.GetHashCode() + "|" + Doc.Revision + "," + Doc.RedoCount;
        if (key == issuesKey) return;
        issuesKey = key; Validate(); paletteKey = "";
    }

    // ---- the canvas: pointer, ghost, decor, previews ----
    // Called by Handle after zoom and pan: true when this part took the event.
    private bool HandleExtras(Rect area, Event e)
    {
        var m = e.mousePosition; bool inside = new Rect(0, 0, area.width, area.height).Contains(m);
        mouseShift = e.shift;
        if (Doc != null && (e.type == EventType.MouseMove || e.type == EventType.MouseDrag || e.type == EventType.MouseDown || e.type == EventType.MouseUp))
        { if (!ToMetres(m, out mouseX, out mouseZ)) { mouseX = mouseZ = -1; } }
        if (!inside || e.button != 0 || e.alt || spaceHeld || Pasting || Doc == null) return false;
        if (Current == Tool.DecorBrush)
        {
            if (e.type == EventType.MouseDown && mouseX >= 0) { lastDabX = double.NaN; dabStroke = new object(); Dab(e.shift); e.Use(); Redraw(); return true; }
            if (e.type == EventType.MouseDrag && mouseX >= 0) { Dab(e.shift); e.Use(); Redraw(); return true; }
            if (e.type == EventType.MouseUp) { lastDabX = double.NaN; e.Use(); return true; }
            return false;
        }
        if (Current == Tool.Place)
        {
            if (e.type == EventType.MouseDown && mouseX >= 0) { PlaceAimedThing(); e.Use(); Redraw(); return true; }
            if (e.type == EventType.MouseUp || e.type == EventType.MouseDrag) { e.Use(); Redraw(); return true; }
            return false;
        }
        if (Current == Tool.Inspect)
        {
            if (e.type == EventType.MouseDown && mouseX >= 0 && (selKind == "thing" || selKind == "decor") && OnSelected(mouseX, mouseZ)) { movingSel = true; copyingSel = e.control || e.command; e.Use(); return true; }
            if (movingSel && e.type == EventType.MouseDrag) { e.Use(); Redraw(); return true; }
            if (movingSel && e.type == EventType.MouseUp)
            {
                movingSel = false;
                // a click without moving keeps the selection where it is
                bool moved = selKind == "thing" ? !OnSelected(mouseX, mouseZ) || mouseShift : Math.Abs(PNPlacementFine.Metres(selDecor.Px) - mouseX) + Math.Abs(PNPlacementFine.Metres(selDecor.Pz) - mouseZ) > .05;
                if (moved || copyingSel) DropSelection(copyingSel || e.control || e.command);
                e.Use(); Redraw(); return true;
            }
        }
        return false;
    }

    private void DrawExtras()
    {
        if (Doc == null) return;
        if (ShowDecor && zoom >= 3) foreach (var d in Doc.Data.AllDecor) DecorMark(d, new Color(.43f, .85f, .74f, .95f), false);
        if (ShowAfterPreview) foreach (var d in afterPreview) DecorMark(d, new Color(1f, .7f, .3f, .95f), true);
        if (ShowAmbience) DrawAmbience();
        if (selKind == "decor") { var p = MetresToScreen(PNPlacementFine.Metres(selDecor.Px), PNPlacementFine.Metres(selDecor.Pz)); Handles.color = Color.white; Handles.DrawWireDisc(p, Vector3.forward, Mathf.Max(6, zoom * .6f)); }
        if (Current == Tool.Place && mouseX >= 0 && !dragging) DrawGhost();
        if (Current == Tool.Inspect && movingSel && mouseX >= 0) DrawMoveGhost();
        if (Current == Tool.DecorBrush && mouseX >= 0) { Handles.color = mouseShift ? new Color(1f, .45f, .4f) : new Color(.5f, .95f, .8f); Handles.DrawWireDisc(MetresToScreen(mouseX, mouseZ), Vector3.forward, MetresToPixels(DecorBrush.Radius)); }
        if (AmbiencePlaying) Repaint();
    }

    private void DecorMark(PNGridDecor d, Color colour, bool hollow)
    {
        var p = MetresToScreen(PNPlacementFine.Metres(d.Px), PNPlacementFine.Metres(d.Pz)); float r = Mathf.Clamp(zoom * .35f, 2f, 9f);
        var def = Resolve(d.Definition); var tex = zoom >= 10 && !hollow ? ThingThumb(def, d.Style, d.Direction) : null;
        if (tex != null) { float s = Mathf.Max(r * 2.4f, (float)(def.Settings.Small != null ? MetresToPixels(def.Settings.Small.Width) : r * 2)); GUI.DrawTexture(new Rect(p.x - s / 2, p.y - s / 2, s, s), tex, ScaleMode.ScaleToFit); return; }
        Handles.color = colour;
        if (hollow) Handles.DrawWireDisc(p, Vector3.forward, r); else Handles.DrawSolidDisc(p, Vector3.forward, r);
    }

    private void DrawAimed(PNPlaceableDefinition definition, in PNAimedThing aim, bool allowed, string reason)
    {
        if (aim.Kind == PNAimKind.None) return;
        Color edge = allowed ? new Color(1, 1, 1, .95f) : new Color(1f, .42f, .38f, .95f);
        Rect r;
        if (aim.Fine.HasValue && definition.Settings.Small != null)
        {
            var shape = PNPlacementFine.Shape(definition.Settings.Small, aim.Fine.Value.X, aim.Fine.Value.Z, aim.Direction, Doc.Data.GroundFactor);
            double u = PNPlacementFine.CellUnits;
            var a = ToScreen((float)(shape.X0 / u), (float)(shape.Z1 / u)); var b = ToScreen((float)(shape.X1 / u), (float)(shape.Z0 / u)); r = Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }
        else r = RegionRect(aim.Region);
        var tex = ThingThumb(definition, aim.Style, aim.Direction);
        if (tex != null) { var old = GUI.color; GUI.color = allowed ? new Color(1, 1, 1, .62f) : new Color(1f, .42f, .38f, .62f); GUI.DrawTexture(r, tex, ScaleMode.ScaleToFit); GUI.color = old; }
        Handles.DrawSolidRectangleWithOutline(r, new Color(edge.r, edge.g, edge.b, tex == null ? .18f : 0), edge);
        if (!allowed && !string.IsNullOrEmpty(reason))
        {
            var m = Event.current.mousePosition; var content = new GUIContent(reason); var style = EditorStyles.whiteMiniLabel; var size = style.CalcSize(content);
            GUI.Label(new Rect(m.x + 14, m.y + 8, size.x + 4, size.y), content, style);
        }
    }

    private void DrawGhost()
    {
        var definition = ChosenThing; if (definition == null) return;
        var aim = AimAtMouse();
        DrawAimed(definition, aim, AimAllowed(definition, aim), aim.Check.Detail ?? aim.Check.Code);
    }

    private void DrawMoveGhost()
    {
        if (selKind == "thing")
        {
            var t = Doc.Placements.At(selA, selB); if (t == null) return;
            // the check would refuse the thing's own spot while it stands there; the move takes it away first (PNGridMapDoc.Move), so only the outline is drawn here
            var aim = PNPlaceAim.Thing(Doc.Data, Doc.Placements, t.Definition, mouseX, mouseZ, t.Direction, t.Style, mouseShift);
            DrawAimed(t.Definition, aim, true, null);
        }
        else if (selKind == "decor")
        {
            var fine = PNPlaceAim.Fine(mouseX, mouseZ, !mouseShift); var p = MetresToScreen(PNPlacementFine.Metres(fine.X), PNPlacementFine.Metres(fine.Z));
            Handles.color = Color.white; Handles.DrawWireDisc(p, Vector3.forward, Mathf.Max(6, zoom * .6f));
        }
    }
}
#endif
