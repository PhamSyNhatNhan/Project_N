#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// One cast owns every drawable. Action age drives both shader flow and star particles.
[DefaultExecutionOrder(250)]
public sealed class PNStarkeeperSweepVisual : MonoBehaviour, IPNCameraFacing, IDisposable
{
    private const int Segments = 40, ParticleCount = 64, LayerCount = 5;
    private sealed class Stroke
    {
        public float Birth = -1; public Vector3 Origin, Aim, StartDirection, LastDirection, Normal; public int Index;
        public Vector3 InnerAnchor; public float SweepAngle; public bool Tracking; public int ShedCount;
        public readonly Mesh[] Meshes = new Mesh[LayerCount];
        public readonly Material[] Materials = new Material[LayerCount];
        public readonly Vector3[][] Vertices = { new Vector3[(Segments + 1) * 2], new Vector3[(Segments + 1) * 2], new Vector3[(Segments + 1) * 2], new Vector3[(Segments + 1) * 2], new Vector3[(Segments + 1) * 2] };
        public readonly Color[][] Colors = { new Color[(Segments + 1) * 2], new Color[(Segments + 1) * 2], new Color[(Segments + 1) * 2], new Color[(Segments + 1) * 2], new Color[(Segments + 1) * 2] };
    }
    private struct Spark { public float Birth, Life, Size; public Vector3 Origin, Velocity; }
    private readonly List<Material> materials = new List<Material>();
    private readonly List<Mesh> meshes = new List<Mesh>();
    private readonly Stroke[] strokes = { new Stroke(), new Stroke() };
    private readonly Spark[] sparks = new Spark[ParticleCount];
    private readonly Vector3[] particleVertices = new Vector3[ParticleCount * 4];
    private readonly Color[] particleColors = new Color[ParticleCount * 4];
    private Transform source, spear, glow; private PNStarkeeperPresentation presentation;
    private LineRenderer edge; private Mesh particleMesh; private Material glowMaterial, edgeMaterial;
    private PNStarkeeperWeaponGlow fullWeaponGlow;
    private Camera preview; private float age, windup, gap, radius, angle; private Vector3 aim;
    private int nextSpark; private bool disposed;
    // The thrust of the Sidus form, built only when the skill has one: the same slash pulled out straight. The bright rim of the sweeps runs down the middle, to the end of the hit, and their torn veil hangs
    // back from it on both sides, inside the hit's width; same five layers, same life, same way of breaking up. One mesh, drawn once per layer. Where the point has passed it leaves gusts: small rings of the
    // same slash around the line, each narrower than the last. Violet slivers and a few gold stars are torn off along the way, none at the point; the slivers follow the thrust's age alone.
    private const int ThrustRows = 5, Gusts = 3, GustSegments = 32, Slivers = 34, ThrustStars = 6, ThrustSide = (Segments + 1) * ThrustRows, GustSide = (GustSegments + 1) * ThrustRows; private const float Rim = .956f, ThrustReach = .085f;     // where the shader draws the rim across a slash; seconds until the point is at the end
    private float thrustLength, thrustWidth, thrustBirth = -1f, thrustDrawn = -1f; private Vector3 thrustView; private MeshRenderer sliverRenderer; private int thrustShed; private Vector3 thrustOrigin, thrustWay;
    private Mesh sliverMesh; private readonly Vector3[] sliverPoints = new Vector3[Slivers * 4]; private readonly Color[] sliverColours = new Color[Slivers * 4];
    private Mesh thrustMesh; private Vector3[] thrustPoints; private Color[] thrustColours; private MeshRenderer thrustRenderer; private readonly Material[] thrustMaterials = new Material[LayerCount];
    public float VisualAge => age;
    public static PNStarkeeperSweepVisual Create(Transform source, PNStarkeeperPresentation presentation,
        float windup, float gap, float radius, float angle, Vector3 aim, Camera preview = null, float thrustLength = 0f, float thrustWidth = 0f)
    {
        var root = new GameObject("Starkeeper Quet Sao VFX"); SceneManager.MoveGameObjectToScene(root, source.gameObject.scene);
        var v = root.AddComponent<PNStarkeeperSweepVisual>();
        v.source = source; v.presentation = presentation; v.spear = source.Find("Star spear");
        v.windup = windup; v.gap = gap; v.radius = radius; v.angle = angle; v.aim = aim; v.preview = preview; v.thrustLength = thrustLength; v.thrustWidth = thrustWidth;
        try
        {
            v.Build(); v.SetTime(0);
            var identity = source.GetComponent<EveEngine.EveEntityIdentity>();
            if (identity != null) PNWorldPresentationRegistration.Register(identity.World, root);
            return v;
        }
        catch { v.Dispose(); throw; }
    }
    private Material Make(int mode, string texture, Color tint, bool additive = false)
    {
        var shader = Resources.Load<Shader>("PNStarweaverEffects");
        if (shader == null) throw new InvalidOperationException("Star effect shader is missing.");
        var m = new Material(shader) { name = "Starkeeper sweep " + mode, hideFlags = HideFlags.HideAndDontSave };
        materials.Add(m); m.SetFloat("_Mode", mode); m.SetFloat("_DstBlend", additive ? 1 : 10);
        m.SetColor("_Tint", tint); m.SetTexture("_NoiseTex", Resources.Load<Texture2D>("StarweaverVfx/Noise"));
        if (texture != null) m.SetTexture("_MainTex", Resources.Load<Texture2D>("StarweaverVfx/" + texture));
        return m;
    }
    private Mesh Mesh(string name, int vertices, int[] triangles, Vector2[] uv)
    {
        var mesh = new Mesh { name = "Starkeeper sweep " + name, hideFlags = HideFlags.HideAndDontSave };
        mesh.MarkDynamic(); mesh.vertices = new Vector3[vertices]; mesh.uv = uv; mesh.triangles = triangles; meshes.Add(mesh); return mesh;
    }
    private Transform Draw(string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name); go.layer = source.gameObject.layer; go.transform.SetParent(transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh; var renderer = go.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; renderer.receiveShadows = false; return go.transform;
    }
    private void Build()
    {
        var slashMask = Resources.Load<Texture2D>("StarkeeperVfx/SlashMask");
        var slashDissolve = Resources.Load<Texture2D>("StarkeeperVfx/SlashDissolve");
        var flow = Resources.Load<Texture2D>("StarkeeperVfx/SlashFlow");
        var grain = Resources.Load<Texture2D>("StarkeeperVfx/SlashGrain");
        if (slashMask == null || slashDissolve == null || flow == null || grain == null) throw new InvalidOperationException("Starkeeper slash masks are missing.");
        glowMaterial = Make(5, "Glow", new Color(.65f, .2f, 1.2f, 1), true);
        edgeMaterial = Make(5, "Ribbon", new Color(.95f, .2f, 1.5f, 1), true);
        if(spear!=null) fullWeaponGlow=new PNStarkeeperWeaponGlow(transform,spear,"Starkeeper sweep ");
        var stars = Make(1, null, new Color(1.35f, .88f, .25f, 1), true);
        var uv = new Vector2[(Segments + 1) * 2]; var triangles = new int[Segments * 6];
        for (int i = 0; i <= Segments; i++)
        {
            uv[i * 2] = new Vector2(i / (float)Segments, 0); uv[i * 2 + 1] = new Vector2(i / (float)Segments, 1);
            if (i == Segments) continue; int k = i * 2, t = i * 6;
            triangles[t] = k; triangles[t + 1] = k + 1; triangles[t + 2] = k + 2;
            triangles[t + 3] = k + 1; triangles[t + 4] = k + 3; triangles[t + 5] = k + 2;
        }
        Material SlashMaterial(int i)
        {
            var material = Make(14, null, Color.white, i == 2 || i == 3);
            material.renderQueue = 3000 + (i == 4 ? 0 : i + 1);
            material.SetTexture("_SlashFlowTex", flow); material.SetTexture("_SlashGrainTex", grain);
            material.SetTexture("_MainTex", slashMask); material.SetTexture("_SlashDissolveTex", slashDissolve); material.SetFloat("_SlashLayer", i);
            return material;
        }
        foreach (var stroke in strokes) for (int i = 0; i < LayerCount; i++)
        {
            var material = stroke.Materials[i] = SlashMaterial(i);
            stroke.Meshes[i] = Mesh("ribbon", uv.Length, triangles, uv);
            Draw("Retained slash " + i, stroke.Meshes[i], material);
        }
        if (thrustLength > 0f) BuildThrust(SlashMaterial);
        var quadUV = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }; var quadTriangles = new[] { 0, 1, 2, 0, 2, 3 };
        var quad = Mesh("glow quad", 4, quadTriangles, quadUV);
        quad.vertices = new[] { new Vector3(-.5f,-.5f,0), new Vector3(.5f,-.5f,0), new Vector3(.5f,.5f,0), new Vector3(-.5f,.5f,0) };
        quad.colors = new[] { Color.white, Color.white, Color.white, Color.white }; quad.RecalculateBounds();
        glow = Draw("Spear charge", quad, glowMaterial);
        var line = new GameObject("Spear gold edge"); line.layer = source.gameObject.layer; line.transform.SetParent(transform, false);
        edge = line.AddComponent<LineRenderer>(); edge.sharedMaterial = edgeMaterial; edge.useWorldSpace = true; edge.positionCount = 2; edge.widthMultiplier = .009f;
        var puv = new Vector2[ParticleCount * 4]; var pt = new int[ParticleCount * 6];
        for (int i = 0; i < ParticleCount; i++)
        {
            sparks[i].Birth = -10;
            for (int j = 0; j < 4; j++) puv[i * 4 + j] = quadUV[j];
            for (int j = 0; j < 6; j++) pt[i * 6 + j] = i * 4 + quadTriangles[j];
        }
        particleMesh = Mesh("star particles", puv.Length, pt, puv); Draw("Gold star particles", particleMesh, stars);
        if (Application.isPlaying) PNCameraFacingSystem.Register(this);
    }
    public void SetTime(float seconds)
    {
        if (disposed) return; age = seconds;
        foreach (var m in materials) m.SetFloat("_FxTime", age);
        Align();
    }
    public void Emit(int index, Vector3 position, Vector3 direction)
    {
        if (disposed || index < 0 || index > 1) return;
        var s = strokes[index]; if (s.Birth >= 0) return;
        presentation?.TickWeapon(0);
        s.Birth = age; s.Origin = position + Vector3.up * .3f; s.InnerAnchor = spear != null ? spear.position : s.Origin;
        s.Aim = direction.normalized; s.Index = index; s.Tracking = true;
        s.Normal = Vector3.up;
        float sign = index == 0 ? 1 : -1;
        s.StartDirection = s.LastDirection = Quaternion.AngleAxis(-sign * angle * .5f, s.Normal) * s.Aim;
        aim = direction;
        for (int i = 0; i < 4; i++)
        {
            var ray = Quaternion.AngleAxis(i * 30 - 45, s.Normal) * s.StartDirection;
            AddSpark(presentation != null ? presentation.TipPosition : s.Origin + s.StartDirection * .28f, ray * (.35f + (i % 3) * .1f), .2f, .02f + (i % 3) * .008f);
        }
        Align();
    }
    public void EmitThrust(Vector3 position, Vector3 direction)
    {
        if (disposed || thrustMesh == null || thrustBirth >= 0f) return;
        presentation?.TickWeapon(0);
        thrustBirth = age; thrustOrigin = position + Vector3.up * .3f; thrustWay = direction.normalized; aim = direction;
        var across = Vector3.Cross(Vector3.up, thrustWay); var tip = presentation != null ? presentation.TipPosition : thrustOrigin + thrustWay * .5f;
        for (int i = 0; i < 4; i++) AddSpark(tip, (thrustWay * .8f + across * ((i - 1.5f) * .5f)).normalized * (.7f + (i % 3) * .2f), .22f, .03f + (i % 3) * .01f);
        Align();
    }
    private void BuildThrust(Func<int, Material> slash)
    {
        const int Side = ThrustSide; var uv = new Vector2[Side * 2 + GustSide * Gusts]; var triangles = new int[Segments * (ThrustRows - 1) * 12 + Gusts * GustSegments * (ThrustRows - 1) * 6]; int n = 0;
        for (int half = 0; half < 2; half++) for (int c = 0; c <= Segments; c++) for (int r = 0; r < ThrustRows; r++)
        {   // the two sides read different parts of the masks, so they are no mirror of each other; a little coarser than a sweep, for the camera sees this width at a slant
            float u = c / (float)Segments, off = r / (ThrustRows - 1f); uv[half * Side + c * ThrustRows + r] = new Vector2(half == 0 ? u : .10f + u * .87f, Rim - off * thrustWidth * .5f / radius * .72f);
            if (c == Segments || r == ThrustRows - 1) continue; int a = half * Side + c * ThrustRows + r, b = a + ThrustRows;
            triangles[n++] = a; triangles[n++] = b; triangles[n++] = a + 1; triangles[n++] = a + 1; triangles[n++] = b; triangles[n++] = b + 1;
        }
        for (int g = 0; g < Gusts; g++) for (int c = 0; c <= GustSegments; c++) for (int r = 0; r < ThrustRows; r++)
        {
            int a = Side * 2 + g * GustSide + c * ThrustRows + r, b = a + ThrustRows; uv[a] = new Vector2(.12f + g * .11f + Mathf.Abs(2f * c / GustSegments - 1f) * .55f, Mathf.Lerp(1f, .82f, r / (ThrustRows - 1f)));      // there and back again: a ring has no seam
            if (c == GustSegments || r == ThrustRows - 1) continue;
            triangles[n++] = a; triangles[n++] = b; triangles[n++] = a + 1; triangles[n++] = a + 1; triangles[n++] = b; triangles[n++] = b + 1;
        }
        var shards = new int[Slivers * 6]; for (int i = 0; i < Slivers; i++) { int a = i * 4, k = i * 6; shards[k] = a; shards[k + 1] = a + 1; shards[k + 2] = a + 2; shards[k + 3] = a; shards[k + 4] = a + 2; shards[k + 5] = a + 3; }
        var glow = Make(0, null, new Color(.80f, .30f, 1.15f, 1), true); glow.renderQueue = 3006; sliverMesh = Mesh("thrust slivers", Slivers * 4, shards, new Vector2[Slivers * 4]); sliverRenderer = Draw("Thrust slivers", sliverMesh, glow).GetComponent<MeshRenderer>(); sliverRenderer.enabled = false;
        thrustPoints = new Vector3[uv.Length]; thrustColours = new Color[uv.Length]; thrustMesh = Mesh("thrust", uv.Length, triangles, uv);
        for (int i = 0; i < LayerCount; i++) thrustMaterials[i] = slash(i);
        thrustRenderer = Draw("Retained thrust", thrustMesh, thrustMaterials[0]).GetComponent<MeshRenderer>(); thrustRenderer.sharedMaterials = thrustMaterials; thrustRenderer.enabled = false;
    }
    // A steady number in 0..1 for the k-th property of the i-th piece: every machine and every replay draws the same thrust.
    private static float Any(int i, int k) => Mathf.Repeat(Mathf.Sin(i * 12.9898f + k * 78.233f + 1.7f) * 43758.547f, 1f);
    // When the point passes a part of its way, in seconds of the thrust.
    private static float Passes(float part) => ThrustReach * (1f - Mathf.Pow(1f - part, 1f / 3f));
    private const float SliversEnd = .5f;      // the last sliver leaves at .06 s and lives .42 s at most
    private void RenderSlivers(float elapsed, Vector3 across, Vector3 view)
    {
        for (int i = 0; i < Slivers; i++)
        {
            float part = i < 7 ? .06f : Mathf.Lerp(.10f, .97f, Mathf.Clamp01((i - 7 + Any(i, 0) * 4f - 1.5f) / (Slivers - 7f))), t = elapsed - Passes(part), life = .20f + .22f * Any(i, 1), u = t / life, large = Mathf.Pow(Any(i, 7), 2.2f), flank = Any(i, 12) < .5f ? 1f : -1f;
            bool on = u >= 0f && u < 1f; var at = thrustOrigin;
            if (on)
            {   // torn off outward and forward, braked by the air, sinking a little
                var throwing = thrustWay * (i < 7 ? 2.2f + 2.4f * Any(i, 2) : .7f + 1.7f * Any(i, 2)) + across * (flank * (.35f + 1.05f * Any(i, 3))) + Vector3.up * (.55f * Any(i, 4) - .12f); float gone = (1f - Mathf.Exp(-6f * t)) / 6f;
                at += thrustWay * Mathf.Lerp(.3f, thrustLength, part) + across * (flank * thrustWidth * .5f * .35f * Any(i, 5)) + throwing * gone;
                var along = throwing.normalized; var width = Vector3.Cross(view, along).normalized * ((.006f + .013f * large) * (1f - u * u)); along *= (.022f + .095f * large) * (1f - .7f * u);
                sliverPoints[i * 4] = at - along; sliverPoints[i * 4 + 1] = at - width; sliverPoints[i * 4 + 2] = at + along; sliverPoints[i * 4 + 3] = at + width;
            }
            else for (int j = 0; j < 4; j++) sliverPoints[i * 4 + j] = at;
            for (int j = 0; j < 4; j++) sliverColours[i * 4 + j] = new Color(1f, 1f, 1f, on ? 1f - u * u : 0f);
        }
        sliverMesh.vertices = sliverPoints; sliverMesh.colors = sliverColours; sliverMesh.RecalculateBounds();
    }
    private void RenderThrust(Camera camera)
    {
        if (thrustMesh == null) return; float elapsed = age - thrustBirth; bool flying = thrustBirth >= 0f && elapsed >= 0f, active = flying && elapsed < .36f; thrustRenderer.enabled = active; sliverRenderer.enabled = flying && elapsed < SliversEnd;
        // Align comes several times a frame (the view's clock, LateUpdate, the camera): the shapes follow the age and the view alone, so the same pair is built once.
        var view = camera.transform.forward; if (!sliverRenderer.enabled || (thrustDrawn == elapsed && thrustView == view)) return; thrustDrawn = elapsed; thrustView = view;
        var across = Vector3.Cross(Vector3.up, thrustWay); RenderSlivers(elapsed, across, view); if (!active) return;
        float progress = Mathf.Clamp01(elapsed / ThrustReach), head = Mathf.Lerp(.3f, thrustLength, 1f - Mathf.Pow(1f - progress, 3f)), wide = thrustWidth * .5f;
        while (thrustShed < ThrustStars && elapsed >= Passes(.18f + thrustShed * .11f))
        {   // along the way only: a star at the point, over the gusts, made it look like a decorated fir (user, 2026-12-27)
            int k = thrustShed++; float flank = Any(k, 13) < .5f ? 1f : -1f;
            AddSpark(thrustOrigin + thrustWay * (thrustLength * (.18f + k * .11f)) + across * (flank * wide * .3f), thrustWay * .5f + across * (flank * (.3f + .35f * Any(k, 8))) + Vector3.up * (.3f * Any(k, 9)), .24f + .14f * Any(k, 10), .03f + .03f * Any(k, 11));
        }
        for (int half = 0, i = 0; half < 2; half++) for (int c = 0; c <= Segments; c++)
        {
            float u = c / (float)Segments, taper = Mathf.Pow(1f - u, .38f), body = Mathf.SmoothStep(0f, 1f, u / .30f), start = Mathf.SmoothStep(0f, 1f, u / .10f); var line = thrustOrigin + thrustWay * Mathf.Lerp(.3f, head, u);
            for (int r = 0; r < ThrustRows; r++, i++)
            {   // the veil hangs back the further out it is, and thins to nothing at the edge of the hit
                float off = r / (ThrustRows - 1f); thrustPoints[i] = line + across * ((half == 0 ? 1f : -1f) * wide * off * taper * Mathf.Lerp(.25f, 1f, body)) - thrustWay * (off * .42f * Mathf.Min(1f, u * 3f));
                thrustColours[i] = new Color(1f, 1f, 1f, start * (1f - off * off * off * off));
            }
        }
        // Rings around the line, closed all the way (half rings looked wrong to the user, 2026-12-27). A ring square to the thrust would be a stroke when the thrust runs across the picture and a full circle
        // when it runs away from the camera, so its tilt is given in the picture: always the same narrow ellipse across the line, the near half brighter. They stay narrower than the hit: a player who stepped
        // aside is not touched by one.
        const float Open = .36f; var side = Vector3.Cross(view, thrustWay).normalized; var lean = Vector3.Cross(side, view) * Open + view * Mathf.Sqrt(1f - Open * Open);
        for (int g = 0, i = ThrustSide * 2; g < Gusts; g++)
        {
            float part = .34f + g * .25f, t = elapsed - Passes(part), open = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / .14f), 3f), arm = wide * (.78f - g * .16f) * Mathf.Lerp(.3f, 1f, open), shown = Mathf.Clamp01(t / .015f) * (1f - Mathf.SmoothStep(0f, 1f, (t - .09f) / .17f));
            var middle = thrustOrigin + thrustWay * (Mathf.Lerp(.3f, thrustLength, part) + .10f * open);
            for (int c = 0; c <= GustSegments; c++)
            {
                float turn = c / (float)GustSegments * Mathf.PI * 2f, front = -Mathf.Sin(turn); var spoke = side * Mathf.Cos(turn) + lean * Mathf.Sin(turn);
                for (int r = 0; r < ThrustRows; r++, i++)
                {   // the rim lies on the ring, the veil hangs inward and back
                    float off = r / (ThrustRows - 1f) - .25f; thrustPoints[i] = middle + spoke * (arm * (1f - off * .26f)) - thrustWay * (Mathf.Max(0f, off) * arm * .30f);
                    thrustColours[i] = new Color(1f, 1f, 1f, shown * Mathf.Lerp(.45f, 1f, .5f + .5f * front));
                }
            }
        }
        foreach (var material in thrustMaterials) material.SetFloat("_SlashPhase", Mathf.Clamp01(elapsed / .36f));
        thrustMesh.vertices = thrustPoints; thrustMesh.colors = thrustColours; thrustMesh.RecalculateBounds();
    }
    public void Hit(Vector3 point)
    {
        if (disposed) return;
        for (int i = 0; i < 6; i++)
        {
            float a = i * 2.399963f;
            AddSpark(point + Vector3.up * .24f, new Vector3(Mathf.Cos(a), .4f, Mathf.Sin(a)) * .7f, .2f, i == 0 ? .13f : .035f);
        }
    }
    private void AddSpark(Vector3 origin, Vector3 velocity, float life, float size)
    { sparks[nextSpark] = new Spark { Birth = age, Life = life, Size = size, Origin = origin, Velocity = velocity }; nextSpark = (nextSpark + 1) % ParticleCount; }
    private void RenderStroke(Stroke s)
    {
        float elapsed = age - s.Birth; bool active = s.Birth >= 0 && elapsed >= 0 && elapsed < .36f;
        if (s.Tracking && elapsed >= 0)
        {
            // Same planar sector, origin, radius and direction as the registered damage cast.
            if(spear != null) s.InnerAnchor = spear.position;
            float progress = Mathf.Clamp01(elapsed / .12f);
            s.SweepAngle = (s.Index == 0 ? 1 : -1) * angle * (1-Mathf.Pow(1-progress,3));
            if (progress >= 1) s.Tracking = false;
        }
        // Emit only once per Action-age threshold; held time cannot shed additional particles.
        while (active && s.ShedCount < 4 && elapsed >= .025f + s.ShedCount * .025f)
        {
            int k = s.ShedCount++;
            var ray = Quaternion.AngleAxis(s.SweepAngle * (.68f + k * .07f), s.Normal) * s.StartDirection;
            float outer = radius;
            var tangent = Vector3.Cross(s.Normal, ray) * (s.SweepAngle < 0 ? -1 : 1);
            AddSpark(s.Origin + ray * outer, ray * (.18f + k * .06f) + tangent * .34f,
                .18f + k * .025f, k == 1 ? .032f : .019f);
        }
        for (int layer = 0; layer < LayerCount; layer++)
        {
            s.Materials[layer].SetFloat("_SlashPhase", Mathf.Clamp01(elapsed / .36f));
            float outer = radius;
            // All layers keep the registered outer radius; cosmetic echo is inset.
            if (layer == 4) outer *= .94f;
            float inner = .035f; // Tight attachment around the animated shaft; outer arc still matches damage.
            for (int i = 0; i <= Segments; i++)
            {
                float u = i / (float)Segments;
                var ray = Quaternion.AngleAxis((layer == 4 ? u * .94f + .03f : u) * s.SweepAngle, s.Normal) * s.StartDirection;
                var centre = s.Origin - s.Normal * (layer * .0015f);
                s.Vertices[layer][i * 2] = s.InnerAnchor - s.Normal * (layer * .0015f) + ray * inner;
                s.Vertices[layer][i * 2 + 1] = centre + ray * outer;
                s.Colors[layer][i * 2] = s.Colors[layer][i * 2 + 1] = new Color(1, 1, 1, active ? 1 : 0);
            }
            s.Meshes[layer].vertices = s.Vertices[layer]; s.Meshes[layer].colors = s.Colors[layer]; s.Meshes[layer].RecalculateBounds();
        }
    }
    public bool Align()
    {
        if (disposed || source == null) return false;
        var camera = PNCameraFacing.ResolveCamera(preview, Application.isPlaying); if (camera == null) return false;
        foreach (var stroke in strokes) RenderStroke(stroke);
        RenderThrust(camera);
        var right = camera.transform.right; var up = camera.transform.up;
        var tip = presentation != null ? presentation.TipPosition : source.position + Vector3.up * .3f;
        float charge = age < windup ? Mathf.Clamp01(age / windup) : 0;
        float flash = 0; foreach (var s in strokes) if (s.Birth >= 0 && age >= s.Birth) flash = Mathf.Max(flash, Mathf.Clamp01(1 - (age - s.Birth) / .1f));
        float slashGlow=0;
        foreach(var s in strokes) if(s.Birth>=0 && age>=s.Birth) slashGlow=Mathf.Max(slashGlow,Mathf.Clamp01(1-(age-s.Birth)/.18f));
        if(thrustBirth>=0f && age>=thrustBirth) slashGlow=Mathf.Max(slashGlow,Mathf.Clamp01(1-(age-thrustBirth-.1f)/.2f));
        fullWeaponGlow?.Set(slashGlow,age,camera);
        glow.SetPositionAndRotation(tip, Quaternion.LookRotation(camera.transform.forward, up)); glow.localScale = Vector3.one * (.04f + charge * .07f + flash * .08f);
        glowMaterial.SetFloat("_Opacity", charge * .5f + flash * .8f);
        edge.SetPosition(0, spear != null ? spear.TransformPoint(new Vector3(0, .06f, 0)) : tip - aim * .16f); edge.SetPosition(1, tip);
        edgeMaterial.SetFloat("_Opacity", charge * .7f + flash); edge.enabled = charge > 0 || flash > 0;
        for (int i = 0; i < ParticleCount; i++)
        {
            var spark = sparks[i]; float t = age - spark.Birth; float alpha = t >= 0 && t < spark.Life ? 1 - t / spark.Life : 0;
            Vector3 point = spark.Origin + spark.Velocity * t; float size = spark.Size * Mathf.Sqrt(alpha);
            if (i < 8 && age < windup)
            {
                float p = Mathf.Repeat(age * 2.2f + i / 8f, 1), a = i * 2.399963f;
                point = tip + (right * Mathf.Cos(a) + up * Mathf.Sin(a)) * ((1 - p) * .12f);
                alpha = Mathf.Sin(p * Mathf.PI) * charge; size = .018f * alpha;
            }
            for (int j = 0; j < 4; j++)
            {
                float x = j == 0 || j == 3 ? -.5f : .5f, y = j < 2 ? -.5f : .5f;
                particleVertices[i * 4 + j] = point + (right * x + up * y) * size; particleColors[i * 4 + j] = new Color(1, 1, 1, alpha);
            }
        }
        particleMesh.vertices = particleVertices; particleMesh.colors = particleColors; particleMesh.RecalculateBounds(); return true;
    }
    private void LateUpdate() { if (source == null || !source.gameObject.activeInHierarchy) Dispose(); else Align(); }
    private void Release()
    {
        if (disposed) return; disposed = true; PNCameraFacingSystem.Unregister(this);
        fullWeaponGlow?.Dispose();fullWeaponGlow=null;
        foreach (var m in materials) DestroyResource(m); foreach (var m in meshes) DestroyResource(m); materials.Clear(); meshes.Clear();
    }
    public void Dispose() { if (disposed) return; Release(); gameObject.SetActive(false); DestroyResource(gameObject); }
    private void OnDestroy() { Release(); }
    private static void DestroyResource(UnityEngine.Object value) { if (value == null) return; if (Application.isPlaying) Destroy(value); else DestroyImmediate(value); }
}
#endif
