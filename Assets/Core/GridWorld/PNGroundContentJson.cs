using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: JSON of ground shapes, shaping rules, materials and inks inside `extensions.project_n` (Docs/GroundSurfacePlan.md section 4, GS1):
//     "groundShapes":     [ { "id", "factoryId", "size": [sx, sz] (default [1,1]), "variants" (default 1), "params", "description" } ]
//     "groundShapeRules": [ { "id", "factoryId", "params", "description" } ]
//     "groundInks":       [ { "id", "description", "color", the ink numbers of PNInkNumbersDefinition.Numbers } ]
//     "placeableInks":    [ the same fields ]   (Docs/PlaceablePlan.md 3.15, PL4b: the inks placeable pictures are baked with; a look names one in `ink`)
//     "placementTags":    [ { "id", "description" } ]   (Docs/PlaceablePlan.md PL1: tags placeables and grounds provide and placement rules ask for)
//     "grounds":          [ { "id", "extends", "terrain", "mapColor", "indestructible", "allowedBelow", "shapes", "rules", "order", "look", "description", "visible" } ]
//     Factories are registered in code (a pack's factoryId names one). Parsed into pending dictionaries without touching the hub, checked with the batch, committed atomically; ids belong to the pack.
//     A material with `extends` starts from its parent's effective fields (parent in this batch or already registered, at most PNGroundLimits.MaxExtendsDepth deep). Checks that need every registry
//     (rules, inks, allowed shapes, allowedBelow) run after sealing in PNGroundValidation, for code and JSON definitions alike.
// VI: JSON hình nền, luật tự bo, vật liệu và mực nền. Factory đăng ký bằng mã. Parse vào từ điển chờ, kiểm cùng batch, commit nguyên tử.
public sealed partial class PNBuffContentBatch
{
    public static readonly string[] GroundFields = { "groundShapes", "groundShapeRules", "grounds", "groundInks", "placeableInks", "placementTags", "ambience" };
    private readonly Dictionary<EveId, PNAmbienceDefinition> ambienceKinds = new Dictionary<EveId, PNAmbienceDefinition>();
    private readonly Dictionary<EveId, PNGroundShapeDefinition> groundShapes = new Dictionary<EveId, PNGroundShapeDefinition>();
    private readonly Dictionary<EveId, PNGroundShapeRulesDefinition> groundRules = new Dictionary<EveId, PNGroundShapeRulesDefinition>();
    private readonly Dictionary<EveId, PNGroundInkDefinition> groundInks = new Dictionary<EveId, PNGroundInkDefinition>();
    private readonly Dictionary<EveId, PNPlaceableInkDefinition> placeableInks = new Dictionary<EveId, PNPlaceableInkDefinition>();
    private readonly Dictionary<EveId, PNPlacementTagDefinition> placementTags = new Dictionary<EveId, PNPlacementTagDefinition>();
    private readonly Dictionary<EveId, PNGroundDefinition> groundMaterials = new Dictionary<EveId, PNGroundDefinition>();
    private readonly Dictionary<EveId, (JObject entry, EveContentExtensionDocument document)> pendingGrounds = new Dictionary<EveId, (JObject, EveContentExtensionDocument)>();

    private IEnumerable<EveIIdentified> GroundDefinitions => groundShapes.Values.Cast<EveIIdentified>().Concat(groundRules.Values).Concat(groundInks.Values).Concat(placeableInks.Values).Concat(placementTags.Values).Concat(groundMaterials.Values).Concat(ambienceKinds.Values);

    private void CommitGrounds()
    {
        foreach (var x in groundShapes.Values) hub.GroundShapes().Register(x);
        foreach (var x in groundRules.Values) hub.GroundShapeRules().Register(x);
        foreach (var x in groundInks.Values) hub.GroundInks().Register(x);
        foreach (var x in placeableInks.Values) hub.PlaceableInks().Register(x);
        foreach (var x in placementTags.Values) hub.PlacementTags().Register(x);
        foreach (var x in groundMaterials.Values) hub.Grounds().Register(x);
        foreach (var x in ambienceKinds.Values) hub.Ambience().Register(x);
    }

    private static string GroundText(JObject obj, string field) => obj[field] == null ? "" : obj[field].Type == JTokenType.String ? (string)obj[field] : throw new FormatException(field + " is a string.");

    private void ParseGrounds(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["groundShapes"]))
        {
            var obj = Object(token); Fields(obj, "id", "factoryId", "size", "variants", "params", "description");
            var id = Owned(String(obj, "id"), document);
            if (groundShapes.ContainsKey(id) || hub.GroundShapes().TryGet(id, out _)) throw new FormatException("Duplicate ground shape " + id);
            var factoryId = EveId.Parse(String(obj, "factoryId")); Reference(factoryId, document, hub.GroundShapeFactories());
            if (!hub.GroundShapeFactories().TryGet(factoryId, out var factory)) throw new FormatException("Ground shape " + id + " uses unknown factory " + factoryId);
            int sx = 1, sz = 1;
            if (obj["size"] != null)
            {
                var size = obj["size"] as JArray;
                if (size == null || size.Count != 2 || size.Any(x => x.Type != JTokenType.Integer)) throw new FormatException("Ground shape " + id + ": size is [x, z] in ground cells.");
                sx = checked((int)(long)size[0]); sz = checked((int)(long)size[1]);
            }
            int variants = obj["variants"] == null ? 1 : Integer(obj, "variants");
            if (obj["params"] != null && !(obj["params"] is JObject)) throw new FormatException("Ground shape " + id + ": params is an object.");
            groundShapes.Add(id, new PNGroundShapeDefinition(id, factory, sx, sz, variants, obj["params"] as JObject, GroundText(obj, "description")));
        }
        foreach (var token in Array(root["groundShapeRules"]))
        {
            var obj = Object(token); Fields(obj, "id", "factoryId", "params", "description");
            var id = Owned(String(obj, "id"), document);
            if (groundRules.ContainsKey(id) || hub.GroundShapeRules().TryGet(id, out _)) throw new FormatException("Duplicate ground shape rules " + id);
            var factoryId = EveId.Parse(String(obj, "factoryId")); Reference(factoryId, document, hub.GroundShapeRuleFactories());
            if (!hub.GroundShapeRuleFactories().TryGet(factoryId, out var factory)) throw new FormatException("Ground shape rules " + id + " use unknown factory " + factoryId);
            if (obj["params"] != null && !(obj["params"] is JObject)) throw new FormatException("Ground shape rules " + id + ": params is an object.");
            var definition = new PNGroundShapeRulesDefinition(id, factory, obj["params"] as JObject, GroundText(obj, "description"));
            groundRules.Add(id, definition);
            foreach (var shape in definition.Rules.Shapes) Reference(shape, document, hub.GroundShapes());
        }
        foreach (var token in Array(root["placementTags"]))
        {
            var obj = Object(token); Fields(obj, "id", "description");
            var id = Owned(String(obj, "id"), document);
            if (placementTags.ContainsKey(id) || hub.PlacementTags().TryGet(id, out _)) throw new FormatException("Duplicate placement tag " + id);
            try { placementTags.Add(id, new PNPlacementTagDefinition(id, GroundText(obj, "description"))); }
            catch (ArgumentException error) { throw new FormatException("Placement tag " + id + ": " + error.Message); }
        }
        // PL8: ambience kinds (`ambience`: PNAmbienceDefinition's fields; pictures read from the kind's pack).
        foreach (var token in Array(root["ambience"]))
        {
            var obj = Object(token); var id = Owned(String(obj, "id"), document);
            if (ambienceKinds.ContainsKey(id) || hub.Ambience().TryGet(id, out _)) throw new FormatException("Duplicate ambience " + id);
            var data = (JObject)obj.DeepClone(); data.Remove("id");
            ambienceKinds.Add(id, new PNAmbienceDefinition(id, data));
        }
        foreach (var token in Array(root["groundInks"]))
        {
            var obj = Object(token); var id = Owned(String(obj, "id"), document);
            if (groundInks.ContainsKey(id) || hub.GroundInks().TryGet(id, out _)) throw new FormatException("Duplicate ground ink " + id);
            groundInks.Add(id, new PNGroundInkDefinition(id, obj));
        }
        foreach (var token in Array(root["placeableInks"]))
        {
            var obj = Object(token); var id = Owned(String(obj, "id"), document);
            if (placeableInks.ContainsKey(id) || hub.PlaceableInks().TryGet(id, out _)) throw new FormatException("Duplicate placeable ink " + id);
            placeableInks.Add(id, new PNPlaceableInkDefinition(id, obj));
        }
        foreach (var token in Array(root["grounds"]))
        {
            var obj = Object(token); Fields(obj, PNGroundDefinition.Fields.Append("extends").Distinct().ToArray());
            var id = Owned(String(obj, "id"), document);
            if (pendingGrounds.ContainsKey(id) || hub.Grounds().TryGet(id, out _)) throw new FormatException("Duplicate ground " + id);
            pendingGrounds.Add(id, (obj, document));
        }
    }

    // After every document: resolve `extends` chains and build the materials.
    private void ResolveGrounds()
    {
        // Each effective material with the length of its extends chain (a registered parent counts its own chain, which is 0 for base grounds and kept on the definition).
        var effective = new Dictionary<EveId, (JObject json, int depth)>(); var visiting = new HashSet<EveId>();
        (JObject json, int depth) Effective(EveId id)
        {
            if (effective.TryGetValue(id, out var done)) return done;
            if (!pendingGrounds.TryGetValue(id, out var pending))
            {
                if (hub.Grounds().TryGet(id, out var registered)) return (registered.ToJson(), registered.ExtendsDepth);
                throw new FormatException("A ground extends unknown ground " + id + ".");
            }
            if (!visiting.Add(id)) throw new FormatException("Ground " + id + ": extends loops.");
            var entry = pending.entry; (JObject json, int depth) result;
            if (entry["extends"] != null && entry["extends"].Type != JTokenType.Null)
            {
                var parent = EveId.Parse(String(entry, "extends")); Reference(parent, pending.document, hub.Grounds());
                if (parent == id) throw new FormatException("Ground " + id + " extends itself.");
                var from = Effective(parent);
                result = (PNGroundDefinition.Merge(from.json, entry), from.depth + 1);
                if (result.depth > PNGroundLimits.MaxExtendsDepth) throw new FormatException("Ground " + id + ": extends is at most " + PNGroundLimits.MaxExtendsDepth + " deep.");
            }
            else result = (PNGroundDefinition.Merge(new JObject(), entry), 0);
            visiting.Remove(id);
            effective[id] = result;
            return result;
        }
        // The pack whose folder holds the pictures of one `look` block: the nearest material of the extends chain that writes it (a registered parent already knows).
        string PicturePack(EveId id, string block)
        {
            while (pendingGrounds.TryGetValue(id, out var pending))
            {
                if (pending.entry["look"] is JObject look && look[block] != null) return id.Namespace;
                if (pending.entry["extends"] == null || pending.entry["extends"].Type == JTokenType.Null) return id.Namespace;
                id = EveId.Parse(String(pending.entry, "extends"));
            }
            if (!hub.Grounds().TryGet(id, out var registered)) return id.Namespace;
            return block == "surfaces" ? registered.SurfacePack : registered.DrawnPack;
        }
        foreach (var pair in pendingGrounds)
        {
            var (json, depth) = Effective(pair.Key);
            var entry = pair.Value.entry; var document = pair.Value.document;
            var extends = entry["extends"] != null && entry["extends"].Type != JTokenType.Null ? EveId.Parse(String(entry, "extends")) : default;
            var definition = PNGroundDefinition.Parse(pair.Key, json, extends, depth);
            definition.SurfacePack = PicturePack(pair.Key, "surfaces"); definition.DrawnPack = PicturePack(pair.Key, "drawn");
            Reference(definition.Terrain, document, hub.Terrains());
            if (definition.Rules.IsValid) Reference(definition.Rules, document, hub.GroundShapeRules());
            if (definition.Look != null && definition.Look.Ink.IsValid) Reference(definition.Look.Ink, document, hub.GroundInks());
            foreach (var below in definition.AllowedBelow) Reference(below, document, hub.Grounds());
            groundMaterials.Add(pair.Key, definition);
        }
    }
}

// The checks that need every registry (run from PNContentModule.ValidateContent after sealing, so code and JSON definitions are checked alike).
public static class PNGroundValidation
{
    public static void Validate(EveRegistryHub hub)
    {
        var shapes = hub.GroundShapes(); var rules = hub.GroundShapeRules(); var inks = hub.GroundInks(); var grounds = hub.Grounds();
        if (!shapes.TryGet(PNGridIds.SquareShape, out var square) || !square.Geometry.IsFull(0)) throw new FormatException("The full square " + PNGridIds.SquareShape + " must be registered.");
        var shapeIds = shapes.Snapshot().Keys.Select(x => x.ToString()).ToArray();
        foreach (var definition in rules.Snapshot().Values)
            foreach (var shape in definition.Rules.Shapes)
                if (!shapes.TryGet(shape, out _)) throw new FormatException("Rules " + definition.Id + " give unregistered shape " + shape + ".");
        foreach (var ground in grounds.Snapshot().Values)
        {
            string what = "Ground " + ground.Id;
            if (ground.Extends.IsValid && !grounds.TryGet(ground.Extends, out _)) throw new FormatException(what + " extends unregistered ground " + ground.Extends + ".");
            if (ground.Rules.IsValid)
            {
                if (!rules.TryGet(ground.Rules, out var rule)) throw new FormatException(what + " uses unregistered rules " + ground.Rules + ".");
                foreach (var shape in rule.Rules.Shapes) if (!ground.AllowsShape(shape.ToString())) throw new FormatException(what + ": its rules " + ground.Rules + " give shape " + shape + ", which it does not allow.");
            }
            if (ground.Look != null && ground.Look.Ink.IsValid && !inks.TryGet(ground.Look.Ink, out _)) throw new FormatException(what + " uses unregistered ink " + ground.Look.Ink + ".");
            foreach (var tag in ground.Provides) if (!hub.PlacementTags().TryGet(tag, out _)) throw new FormatException(what + " provides unregistered placement tag " + tag + ".");
            foreach (var below in ground.AllowedBelow) if (!grounds.TryGet(below, out _)) throw new FormatException(what + " allows unregistered ground " + below + " below it.");
            foreach (var pattern in ground.Shapes) if (!shapeIds.Any(id => PNGroundDefinition.Matches(pattern, id))) throw new FormatException(what + ": shape pattern " + pattern + " matches no registered shape.");
            ValidateDrawn(ground, shapes, what);
        }
    }

    // A `frames` material (GS6): every frame names a registered shape the material allows, a variant it has, sides that variant touches and a surface the material lists. Missing frames are not an
    // error here (a mod's material falls back to `baked` for those cells); the base content is held to a full set by the smoke tests (MissingFrames).
    public static void ValidateDrawn(PNGroundDefinition ground, EveRegistry<PNGroundShapeDefinition> shapes, string what)
    {
        var drawn = ground.Look?.Drawn;
        if (drawn == null || drawn.Kind != PNGroundDrawn.Frames) return;
        foreach (var frame in drawn.FrameList)
        {
            string at = what + " frame " + frame.Shape + " [" + PNGroundSides.Format(frame.Exposed) + "] v" + frame.Variant;
            if (!EveId.TryParse(frame.Shape, out var id) || !shapes.TryGet(id, out var shape)) throw new FormatException(at + ": the shape is not registered.");
            if (!ground.AllowsShape(frame.Shape)) throw new FormatException(at + ": the material does not allow this shape.");
            if (frame.Variant >= shape.Geometry.Variants) throw new FormatException(at + ": the shape has " + shape.Geometry.Variants + " variants.");
            int touched = PNGroundDrawnGeometry.TouchedSides(shape.Geometry, frame.Variant);
            if ((frame.Exposed & ~touched) != 0) throw new FormatException(at + ": the shape does not touch side(s) " + PNGroundSides.Format(frame.Exposed & ~touched) + ", so the frame is never used.");
            if (frame.Surface > ground.Look.Surfaces.Count) throw new FormatException(at + ": surface " + frame.Surface + " is not listed (the material has " + ground.Look.Surfaces.Count + ").");
        }
    }

    // The registered shapes, for PNGroundDrawnGeometry.RequiredKeys / MissingFrames.
    public static IEnumerable<(string id, PNGroundShape shape)> RegisteredShapes(EveRegistryHub hub) => hub.GroundShapes().Snapshot().Select(x => (x.Key.ToString(), x.Value.Geometry));

    // The shapes a world can use, for a palette: the registered shape geometry by id (null when unknown).
    public static PNGroundShape Shape(EveRegistryHub hub, string id) => EveId.TryParse(id, out var parsed) && hub.GroundShapes().TryGet(parsed, out var definition) ? definition.Geometry : null;
}
