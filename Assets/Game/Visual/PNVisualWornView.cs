#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: Draws the solid things a puppet wears (PNVisualWornDefinition) as children of its PNVisualActor: behind the billboard in depth, turned the way the wearer faces, arriving a little late when it turns or runs. One mesh per group of a
//     thing, shared by every puppet that wears it, with the paper and the marks of the wearer's own ink. The actor advances it on its own clock; nothing is sent, nothing touches gameplay.
// VI: Vẽ món đồ 3D con rối đeo: nằm sau thân, quay theo hướng mặt, đến trễ một chút khi quay người hay chạy. Lưới dùng chung cho mọi con đeo cùng món.
public sealed class PNVisualWornView
{
    private sealed class Shared { public Mesh[] Meshes; public Material Ink; public int Uses; }
    private static readonly Dictionary<(PNVisualWornDefinition thing, PNInkDefinition ink), Shared> shared = new Dictionary<(PNVisualWornDefinition, PNInkDefinition), Shared>();
    private static readonly int InkId = Shader.PropertyToID("_Ink"), FadeId = Shader.PropertyToID("_Fade");
    private static bool warned;
    public static int SharedCount => shared.Count;

    private readonly PNVisualActor actor; private readonly PNVisualWornDefinition thing; private readonly (PNVisualWornDefinition, PNInkDefinition) key; private Shared held; private readonly GameObject root; private readonly Transform[] groups; private readonly MeshRenderer[] renderers;
    private MaterialPropertyBlock block; private float yaw, speed, shown = 1; private double time; private Vector3 hang, last; private bool placed;
    public PNVisualWornDefinition Definition => thing;
    public Transform Root => root.transform;

    private PNVisualWornView(PNVisualActor actor, PNVisualWornDefinition thing, PNInkDefinition ink, EveRegistryHub hub, Shader shader)
    {
        this.actor = actor; this.thing = thing; key = (thing, ink);
        if (!shared.TryGetValue(key, out held) || held.Ink == null)
        {
            held = new Shared { Ink = new Material(shader) { name = "PN worn " + thing.Id, hideFlags = HideFlags.HideAndDontSave }, Meshes = thing.Groups.Select((g, i) => Solid.Of(g, thing.Size, "PN worn " + thing.Id + " " + i)).ToArray() };
            PNInkBake.ApplyLive(held.Ink, PNInkBake.PresetOf(hub, ink), (float)ink.Value("scale")); held.Ink.SetFloat(InkId, thing.Ink); shared[key] = held;
        }
        held.Uses++; root = new GameObject("worn " + thing.Id) { layer = actor.gameObject.layer, hideFlags = actor.gameObject.hideFlags }; root.transform.SetParent(actor.transform, false); groups = new Transform[held.Meshes.Length]; renderers = new MeshRenderer[groups.Length];
        for (int i = 0; i < groups.Length; i++)
        {
            var part = new GameObject("group " + i) { layer = root.layer, hideFlags = root.hideFlags }; part.transform.SetParent(root.transform, false); part.AddComponent<MeshFilter>().sharedMesh = held.Meshes[i]; var r = part.AddComponent<MeshRenderer>(); r.sharedMaterial = held.Ink;
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off; r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion; groups[i] = part.transform; renderers[i] = r; part.transform.localRotation = Quaternion.Euler(0, 0, -thing.Groups[i].DegreesAt(0));
        }
    }

    // Everything the appearance wears, or null.
    public static PNVisualWornView[] Wear(PNVisualActor actor, EveRegistryHub hub, PNVisualAppearanceDefinition appearance)
    {
        if (appearance.Worn.Count == 0) return null; var shader = Resources.Load<Shader>("PNVisualWorn");
        if (shader == null) { if (!warned) { warned = true; Debug.LogWarning("PN/VisualWorn is missing; nothing worn is drawn."); } return null; }
        var ink = PNInks.Of(hub, appearance); return appearance.Worn.Select(id => new PNVisualWornView(actor, hub.Get<PNVisualWornDefinition>().Get(id), ink, hub, shader)).ToArray();
    }

    public void Advance(float dt, bool draw)
    {
        time += dt; bool left = actor.Animator.FacingLeft; var at = actor.transform.position;
        if (dt > 0f) { var step = placed ? at - last : Vector3.zero; last = at; float now = step.sqrMagnitude > 9f ? 0f : Mathf.Clamp(actor.transform.InverseTransformDirection(step).x / dt, -3f, 3f), ease = 1f - Mathf.Exp(-dt * 7f); yaw = placed ? Mathf.Lerp(yaw, left ? 1f : -1f, ease) : left ? 1f : -1f; speed = Mathf.Lerp(speed, now, ease); }
        if (!draw && placed || !actor.TryGetSocketLocal(thing.Socket, out var socket)) return;
        if (!placed) { yaw = left ? 1f : -1f; last = at; } hang = placed ? Vector3.Lerp(hang, socket, 1f - Mathf.Exp(-dt * 12f)) : socket; placed = true;
        float t = (float)(time % 3600), sway = thing.Sway;
        root.transform.localRotation = Quaternion.Euler(0, 0, -thing.Roll * yaw + sway * (Mathf.Sin(t * .9f) * 1.5f - speed * 4f)) * Quaternion.Euler(thing.Pitch, -thing.Yaw * yaw + sway * speed * 5f, 0);
        root.transform.localPosition = hang + new Vector3(thing.OffsetBack * yaw - sway * speed * .03f, thing.OffsetUp + sway * .008f * Mathf.Sin(t * 1.6f), thing.OffsetBehind);
        for (int i = 0; i < groups.Length; i++) if (thing.Groups[i].Turn != 0) groups[i].localRotation = Quaternion.Euler(0, 0, -thing.Groups[i].DegreesAt(time));
        float fade = actor.Shown; if (fade == shown) return; shown = fade; block ??= new MaterialPropertyBlock(); block.SetFloat(FadeId, fade);
        foreach (var r in renderers) { r.enabled = fade > .01f; r.SetPropertyBlock(fade < 1f ? block : null); }
    }

    public void Dispose()
    {
        if (held == null) return; var mine = held; held = null; if (root != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); }
        if (--mine.Uses > 0 || !shared.TryGetValue(key, out var found) || !ReferenceEquals(found, mine)) return; shared.Remove(key); Free(mine);
    }
    // Editor: lets go of everything that is left (HideAndDontSave things outlive a reload).
    public static void Release() { foreach (var s in shared.Values) Free(s); shared.Clear(); }
    private static void Free(Shared s) { foreach (var m in s.Meshes) if (m != null) UnityEngine.Object.DestroyImmediate(m); if (s.Ink != null) UnityEngine.Object.DestroyImmediate(s.Ink); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset() { shared.Clear(); warned = false; }

    // A solid built of flat rings and plates in the thing's own plane (units; the eye looks along +z), all in one mesh. Every corner also carries the way it is pushed out for the ink.
    private sealed class Solid
    {
        private readonly List<Vector3> at = new List<Vector3>(), normal = new List<Vector3>(), push = new List<Vector3>(); private readonly List<Color> paint = new List<Color>(); private readonly List<Vector2> disc = new List<Vector2>(); private readonly List<int> tris = new List<int>(); private float plain, thin;
        public static Mesh Of(PNVisualWornGroup group, float size, string name)
        {
            var s = new Solid(); foreach (var p in group.Parts)
            {
                var c = new Color(p.Color.R, p.Color.G, p.Color.B).linear; s.plain = p.Shape == PNVisualWornShape.Ring && p.Inner == 0 ? p.Outer * size : 0; s.thin = size * .5f * (p.Shape != PNVisualWornShape.Ring ? p.Width : p.Inner == 0 ? p.Outer * 2 : p.Outer - p.Inner);
                if (p.Shape == PNVisualWornShape.Ring) { s.Ring(p.Inner, p.Outer, p.Front, p.Back, c, p.Steps); continue; }
                float half = p.Width * .5f; if (p.Shape == PNVisualWornShape.Dart) s.Plate(p.Angle, p.Front, p.Back, c, new Vector2(0, p.Outer), new Vector2(half, p.Waist), new Vector2(0, p.Inner), new Vector2(-half, p.Waist));
                else s.Plate(p.Angle, p.Front, p.Back, c, new Vector2(p.Across - half, p.Outer), new Vector2(p.Across + half, p.Outer), new Vector2(p.Across + half, p.Inner), new Vector2(p.Across - half, p.Inner));
            }
            var m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave, indexFormat = s.at.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 }; m.SetVertices(s.at.Select(v => v * size).ToList()); m.SetNormals(s.normal); m.SetUVs(1, s.push); m.SetUVs(2, s.disc); m.SetColors(s.paint); m.SetTriangles(s.tris, 0); m.RecalculateBounds(); m.UploadMeshData(true); return m;
        }
        private void Face(Color c, Vector3 n, params (Vector3 p, Vector3 o)[] q)
        {
            int b = at.Count; foreach (var v in q) { at.Add(v.p); normal.Add(n); push.Add(v.o); paint.Add(c); disc.Add(new Vector2(plain, thin)); }
            for (int i = 1; i + 1 < q.Length; i++) { bool right = Vector3.Dot(Vector3.Cross(q[i].p - q[0].p, q[i + 1].p - q[0].p), n) > 0; tris.Add(b); tris.Add(b + (right ? i : i + 1)); tris.Add(b + (right ? i + 1 : i)); }
        }
        private void Ring(float inner, float outer, float front, float back, Color c, int steps)
        {
            float open = inner > 0 ? 1 : 0; Vector3 f = Vector3.back, z0 = Vector3.forward * front, z1 = Vector3.forward * back; Vector3 D(int k) { float a = 2 * Mathf.PI * k / steps; return new Vector3(Mathf.Sin(a), Mathf.Cos(a), 0); }
            for (int i = 0; i < steps; i++)
            {
                Vector3 a0 = D(i), a1 = D(i + 1), side = (a0 + a1).normalized;
                Face(c, f, (a0 * inner + z0, f - a0 * open), (a0 * outer + z0, f + a0), (a1 * outer + z0, f + a1), (a1 * inner + z0, f - a1 * open)); Face(c, -f, (a0 * inner + z1, -f - a0 * open), (a0 * outer + z1, a0 - f), (a1 * outer + z1, a1 - f), (a1 * inner + z1, -f - a1 * open));
                Face(c, side, (a0 * outer + z0, f + a0), (a0 * outer + z1, a0 - f), (a1 * outer + z1, a1 - f), (a1 * outer + z0, f + a1)); if (inner > 0) Face(c, -side, (a0 * inner + z0, f - a0), (a0 * inner + z1, -f - a0), (a1 * inner + z1, -f - a1), (a1 * inner + z0, f - a1));
            }
        }
        // A convex plate, its corners clockwise as seen from the front, turned clockwise round the middle.
        private void Plate(float degrees, float front, float back, Color c, params Vector2[] corners)
        {
            var turn = Quaternion.Euler(0, 0, -degrees); int n = corners.Length; var p = corners.Select(v => turn * (Vector3)v).ToArray(); var side = new Vector3[n]; var o = new Vector3[n]; Vector3 z0 = Vector3.forward * front, z1 = Vector3.forward * back, f = Vector3.back, mid = p.Aggregate(Vector3.zero, (a, b) => a + b) / n;
            for (int i = 0; i < n; i++) { var e = p[(i + 1) % n] - p[i]; side[i] = new Vector3(-e.y, e.x, 0).normalized; if (Vector3.Dot(side[i], p[i] - mid) < 0) side[i] = -side[i]; }
            for (int i = 0; i < n; i++) { var s = (side[i] + side[(i + n - 1) % n]).normalized; o[i] = s / Mathf.Max(.45f, Vector3.Dot(s, side[i])); }
            Face(c, f, Enumerable.Range(0, n).Select(i => (p[i] + z0, f + o[i])).ToArray()); Face(c, -f, Enumerable.Range(0, n).Select(i => (p[i] + z1, o[i] - f)).ToArray());
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; Face(c, side[i], (p[i] + z0, f + o[i]), (p[i] + z1, o[i] - f), (p[j] + z1, o[j] - f), (p[j] + z0, f + o[j])); }
        }
    }
}
#endif
