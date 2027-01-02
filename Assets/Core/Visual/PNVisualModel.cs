using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: A 3D body declared in content (Docs/Entity3DPlan.md 5.2): `extensions.project_n.visualModels`. The counterpart of a puppet's appearance; an id belongs to one of the two, never to both.
//       { "id", "description", "model": a .glb or .gltf path in the pack ("ns:path" names another pack), "height": metres of the standing model (its rest pose, feet on the ground),
//         "capsule": { "height", "radius" } metres, "ink": an ink id (the puppets' own), "outline": metres of the contour (.0026), "lean": 1 leans back with the camera as a puppet does, 0 stands upright (1),
//         "turn": degrees a second it turns round (540), "anchor": the bone the ink marks lie with ("" = the first bone),
//         "states": { name: { "clip": a motion of the file, "loop" (true), "speed" (1), "stride": metres of ground in one round of a walking motion (0 = by time), "blend": seconds (.12), "clock": "time" or "run" } },
//         "sockets": { name: { "bone", "at": [x, y, z] in the file's units along the bone's own axes, z away from the camera } } }
//     States are named as the puppets' are (idle, walk, run, hurt, dead, stun, recover, and those of skills); only idle is required. What the file must hold (motions, bones) is checked by Check once the file is read.
// VI: Thân 3D khai bằng JSON, cùng vai trò với appearance của con rối; một mã chỉ thuộc một trong hai loại. Bắt buộc có trạng thái idle.
public sealed class PNVisualModelState
{
    public string Clip { get; } public bool Loop { get; } public float Speed { get; } public float Stride { get; } public float Blend { get; } public bool WholeRun { get; }
    public PNVisualModelState(string clip, bool loop, float speed, float stride, float blend, bool wholeRun)
    {
        if (string.IsNullOrEmpty(clip) || clip.Length > 128) throw new FormatException("a model state names a motion of its file."); Clip = clip; Loop = loop; WholeRun = wholeRun;
        Speed = PNVisualLimits.InRange(speed, .01f, 20, "model state speed"); Stride = PNVisualLimits.InRange(stride, 0, 50, "model state stride"); Blend = PNVisualLimits.InRange(blend, 0, PNVisualLimits.MaxBlend, "model state blend");
    }
}

public sealed class PNVisualModelSocket { public string Bone { get; } public float X { get; } public float Y { get; } public float Z { get; } public PNVisualModelSocket(string bone, float x, float y, float z) { Bone = bone; X = x; Y = y; Z = z; } }

public sealed class PNVisualModelDefinition : EveIIdentified
{
    public const int MaxRegistry = 512, MaxStates = 64, MaxSockets = 32; public const float MaxHeight = 12;
    public EveId Id { get; } public string Description { get; } public PNLookModel Model { get; } public float Height { get; } public float CapsuleHeight { get; } public float CapsuleRadius { get; }
    public EveId Ink { get; } public float Outline { get; } public float Lean { get; } public float Turn { get; } public string Anchor { get; }
    public IReadOnlyDictionary<string, PNVisualModelState> States { get; } public IReadOnlyDictionary<string, PNVisualModelSocket> Sockets { get; }
    public PNVisualModelDefinition(EveId id, string description, PNLookModel model, float height, float capsuleHeight, float capsuleRadius, EveId ink, float outline, float lean, float turn, string anchor, IDictionary<string, PNVisualModelState> states, IDictionary<string, PNVisualModelSocket> sockets)
    {
        if (!id.IsValid) throw new FormatException("a visual model needs an id."); if (model.IsBundle) throw new FormatException("visual model " + id + ": a body with bones is read from a glTF file, not from a Unity bundle.");
        if (!ink.IsValid) throw new FormatException("visual model " + id + " needs an ink."); Id = id; Description = description ?? ""; Model = model; Ink = ink; Anchor = anchor ?? "";
        Height = PNVisualLimits.InRange(height, .05f, MaxHeight, "model height"); CapsuleHeight = PNVisualLimits.InRange(capsuleHeight, .05f, MaxHeight, "model capsule height"); CapsuleRadius = PNVisualLimits.InRange(capsuleRadius, .02f, MaxHeight, "model capsule radius");
        Outline = PNVisualLimits.InRange(outline, 0, .05f, "model outline"); Lean = PNVisualLimits.InRange(lean, 0, 1, "model lean"); Turn = PNVisualLimits.InRange(turn, 1, 7200, "model turn");
        States = new Dictionary<string, PNVisualModelState>(states ?? throw new FormatException("visual model " + id + " needs states."), StringComparer.Ordinal); Sockets = new Dictionary<string, PNVisualModelSocket>(sockets ?? new Dictionary<string, PNVisualModelSocket>(), StringComparer.Ordinal);
        if (!States.ContainsKey("idle")) throw new FormatException("visual model " + id + " needs the state idle."); if (States.Count > MaxStates || Sockets.Count > MaxSockets) throw new FormatException("visual model " + id + " has more than " + MaxStates + " states or " + MaxSockets + " sockets.");
        foreach (var name in States.Keys.Concat(Sockets.Keys)) PNVisualLimits.Name(name, "model state or socket");
    }
    public PNVisualModelState Find(string state) => States.TryGetValue(state ?? "", out var found) || state == "run" && States.TryGetValue("walk", out found) ? found : null;
    // What only the file can tell. Throws with the name that is missing.
    public void Check(PNBodyModel model)
    {
        foreach (var pair in States) if (model.Clip(pair.Value.Clip) == null) throw new FormatException("visual model " + Id + " state " + pair.Key + ": the file has no motion " + pair.Value.Clip + " (it has " + string.Join(", ", model.Clips.Select(x => x.Name)) + ").");
        foreach (var bone in Sockets.Select(x => x.Value.Bone).Concat(Anchor.Length > 0 ? new[] { Anchor } : Array.Empty<string>())) if (model.BoneIndex(bone) < 0) throw new FormatException("visual model " + Id + ": the file has no bone " + bone + ".");
    }
}

// JSON; the rules are those of the other Visual JSON (unknown fields refused, limits refused, never clamped).
public sealed partial class PNBuffContentBatch
{
    private readonly Dictionary<EveId, PNVisualModelDefinition> visualModels = new Dictionary<EveId, PNVisualModelDefinition>();
    private IEnumerable<EveIIdentified> VisualModelDefinitions => visualModels.Values;
    private void CommitVisualModels() { foreach (var d in visualModels.Values) hub.GetOrCreate<PNVisualModelDefinition>().Register(d); }
    private void ParseVisualModels(JObject root, EveContentExtensionDocument document)
    {
        foreach (var token in Array(root["visualModels"]))
        {
            var registry = hub.GetOrCreate<PNVisualModelDefinition>(); var made = ParseModel(Object(token), document); AddVisual(visualModels, made, registry); Reference(made.Ink, document, hub.Inks()); if (Object(token)["ink"] != null) checks.Add(() => { if (!inks.ContainsKey(made.Ink) && !PNInks.TryFind(hub, made.Ink, out _)) throw new FormatException("visual model " + made.Id + " uses unknown ink " + made.Ink); });
            if (visualModels.Count + registry.Snapshot().Count > PNVisualModelDefinition.MaxRegistry) throw new FormatException("Too many visual models (" + PNVisualModelDefinition.MaxRegistry + ").");
        }
    }
    // One id, one body: asked when everything of the batch is read, from either side.
    private void CheckBodyIds()
    {
        foreach (var id in visualModels.Keys) if (FindVisual(visualAppearances, id) != null) throw new FormatException(id + " is both a visual appearance and a visual model.");
        var models = hub.GetOrCreate<PNVisualModelDefinition>(); foreach (var id in visualAppearances.Keys) if (models.TryGet(id, out _)) throw new FormatException(id + " is both a visual appearance and a visual model.");
    }
    private static PNVisualModelDefinition ParseModel(JObject obj, EveContentExtensionDocument document)
    {
        Fields(obj, "id", "description", "model", "height", "capsule", "ink", "outline", "lean", "turn", "anchor", "states", "sockets"); var id = Owned(String(obj, "id"), document); var capsule = Object(obj["capsule"]); Fields(capsule, "height", "radius");
        var states = new Dictionary<string, PNVisualModelState>(StringComparer.Ordinal); var sockets = new Dictionary<string, PNVisualModelSocket>(StringComparer.Ordinal);
        foreach (var p in Object(obj["states"]).Properties())
        {
            var s = Object(p.Value); Fields(s, "clip", "loop", "speed", "stride", "blend", "clock"); string clock = s["clock"] == null ? "time" : String(s, "clock"); if (clock != "time" && clock != "run") throw new FormatException("a model state's clock is time or run.");
            states.Add(p.Name, new PNVisualModelState(String(s, "clip"), Flag(s, "loop", true), Float(s, "speed", 1), Float(s, "stride", 0), Float(s, "blend", .12f), clock == "run"));
        }
        if (obj["sockets"] != null) foreach (var p in Object(obj["sockets"]).Properties())
        {
            var s = Object(p.Value); Fields(s, "bone", "at"); var at = s["at"] == null ? new float[3] : Array(s["at"]).Select(x => PNVisualLimits.InRange(Num(x, "model socket"), -1000, 1000, "model socket")).ToArray(); if (at.Length != 3) throw new FormatException("a model socket's place is three numbers.");
            sockets.Add(p.Name, new PNVisualModelSocket(String(s, "bone"), at[0], at[1], at[2]));
        }
        return new PNVisualModelDefinition(id, obj["description"] == null ? "" : String(obj, "description"), PNLookModel.Parse(obj["model"], document.ContentNamespace), Float(obj, "height"), Float(capsule, "height"), Float(capsule, "radius"),
            obj["ink"] == null ? EveId.Parse("project_n:ink.puppet") : EveId.Parse(String(obj, "ink")), Float(obj, "outline", .0026f), Float(obj, "lean", 1), Float(obj, "turn", 540), obj["anchor"] == null ? "" : String(obj, "anchor"), states, sockets);
    }
}
