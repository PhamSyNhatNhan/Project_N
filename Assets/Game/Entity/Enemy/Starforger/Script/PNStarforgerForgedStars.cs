#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// The gold four-point star with its soft glow: the picture of a star summon, of a star forged for the struck-stars skill and of the one that was hit. Camera-facing; the owner places it every frame.
public sealed class PNStarforgerStarBody : IDisposable
{
    private readonly GameObject node; private readonly Transform parent; private readonly Material starMaterial, glowMaterial, rimMaterial; private readonly Mesh mesh, quad; private readonly Transform star, glow, rim; private bool disposed;
    // `queue`: draws the star after the energy meshes (they are at 3010 and 3012); left out it keeps the shader's own place. `rimmed`: a dark amber edge under the light, so a star that hurts reads on a pale floor too.
    public PNStarforgerStarBody(Transform owner, int layer, int queue = -1, bool rimmed = false)
    {
        node = new GameObject("Star body"); node.layer = layer; node.transform.SetParent(owner, false); parent = node.transform;
        var shader = Resources.Load<Shader>("PNStarweaverEffects"); if (shader == null) throw new InvalidOperationException("Missing star VFX shader.");
        starMaterial = new Material(shader) { name = "Starforger star", hideFlags = HideFlags.HideAndDontSave }; starMaterial.SetFloat("_Mode", 0); starMaterial.SetFloat("_DstBlend", 1); starMaterial.SetColor("_Tint", new Color(1.5f, 1.15f, .45f));
        glowMaterial = new Material(shader) { name = "Starforger star glow", hideFlags = HideFlags.HideAndDontSave }; glowMaterial.SetFloat("_Mode", 5); glowMaterial.SetFloat("_DstBlend", 1); glowMaterial.SetColor("_Tint", new Color(1.2f, .8f, .25f));
        glowMaterial.SetTexture("_MainTex", Resources.Load<Texture2D>("StarweaverVfx/Glow"));
        // a four-point star in the XY plane: outer points on the axes, inner points on the diagonals
        var vertices = new Vector3[9]; var colors = new Color[9]; var triangles = new int[24]; vertices[8] = Vector3.zero; colors[8] = new Color(1, 1, .85f);
        for (int i = 0; i < 8; i++) { float a = i * Mathf.PI / 4f, r = i % 2 == 0 ? .5f : .17f; vertices[i] = new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, 0); colors[i] = i % 2 == 0 ? new Color(1, .85f, .4f) : new Color(.9f, .6f, .2f); }
        for (int i = 0; i < 8; i++) { triangles[i * 3] = 8; triangles[i * 3 + 1] = i; triangles[i * 3 + 2] = (i + 1) % 8; }
        mesh = new Mesh { name = "Starforger star", hideFlags = HideFlags.HideAndDontSave }; mesh.vertices = vertices; mesh.colors = colors; mesh.triangles = triangles; mesh.RecalculateBounds();
        int place = queue >= 0 ? queue : 3000; if (queue >= 0 || rimmed) { glowMaterial.renderQueue = place; starMaterial.renderQueue = place + 2; }
        quad = Quad(); star = Draw("Star", mesh, starMaterial, layer); glow = Draw("Star glow", quad, glowMaterial, layer);
        if (rimmed) { rimMaterial = new Material(shader) { name = "Starforger star rim", hideFlags = HideFlags.HideAndDontSave, renderQueue = place + 1 }; rimMaterial.SetFloat("_Mode", 0); rimMaterial.SetFloat("_DstBlend", 10); rimMaterial.SetColor("_Tint", new Color(.42f, .17f, .05f)); rim = Draw("Star rim", mesh, rimMaterial, layer); }
    }
    public void Show(bool visible) { if (!disposed && node.activeSelf != visible) node.SetActive(visible); }
    // `stretch`: how much longer the star is along its own first ray (a star that was just hit).
    public void Place(Camera camera, Vector3 at, float size, float spin, float glowSize, float glowOpacity, float stretch = 0f)
    {
        if (disposed) return; var shape = new Vector2(1f + stretch, 1f / (1f + stretch * .6f));
        star.SetPositionAndRotation(at,camera.transform.rotation*Quaternion.Euler(0,0,spin));star.localScale=new Vector3(size*shape.x,size*shape.y,1);
        if(rim!=null){rim.SetPositionAndRotation(at+camera.transform.forward*.004f,star.rotation);rim.localScale=new Vector3(size*1.25f*shape.x,size*1.25f*shape.y,1);}
        glow.SetPositionAndRotation(at+camera.transform.forward*.01f,camera.transform.rotation);glow.localScale=Vector3.one*glowSize;
        glowMaterial.SetFloat("_Opacity",glowOpacity);
    }
    private Mesh Quad()
    {
        var q = new Mesh { name = "Starforger glow quad", hideFlags = HideFlags.HideAndDontSave };
        q.vertices = new[] { new Vector3(-.5f, -.5f, 0), new Vector3(.5f, -.5f, 0), new Vector3(.5f, .5f, 0), new Vector3(-.5f, .5f, 0) }; q.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
        q.triangles = new[] { 0, 1, 2, 0, 2, 3 }; var c = new Color[4]; for (int i = 0; i < 4; i++) c[i] = Color.white; q.colors = c; q.RecalculateBounds(); return q;
    }
    private Transform Draw(string label, Mesh m, Material material, int layer)
    {
        var go = new GameObject(label); go.layer = layer; go.transform.SetParent(parent, false); go.AddComponent<MeshFilter>().sharedMesh = m;
        var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; return go.transform;
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        foreach (var o in new UnityEngine.Object[] { node, starMaterial, glowMaterial, rimMaterial, mesh, quad }) if (o != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
    }
}

// The stars of one struck-stars cast, placed by the cast's age: each is born from a tap on the anvil, waits in a fan behind the back, drops in front of the hammer and trembles just before its hit, and is gone in a flash when it is hit (the projectile takes over).
public sealed class PNStarforgerForgedStars : IDisposable
{
    private const float Born = .26f, Size = .27f, Fan = .43f, SkipGrace = .12f;
    private readonly GameObject root; private readonly PNStarreaperEnergyMesh fx; private readonly PNStarforgerStarBody[] stars; private readonly Vector3[] from, burst; private readonly bool[] born;
    private readonly float forge, interval, ready, reach, height; private Vector3 body, anvil, facing; private readonly Vector3[] early, final; private readonly float[] lockedAt; private float age; private bool disposed;
    public PNStarforgerForgedStars(Transform owner, int count, float forgeSeconds, float every, float readySeconds, float reachMetres, float heightMetres, Vector3 facingWay)
    {
        forge = forgeSeconds; interval = every; ready = readySeconds; reach = reachMetres; height = heightMetres; facing = facingWay;
        root = new GameObject("Starforger forged stars"); root.layer = owner.gameObject.layer; root.transform.SetParent(owner, false);
        stars = new PNStarforgerStarBody[count]; from = new Vector3[count]; burst = new Vector3[count]; born = new bool[count]; early = new Vector3[count]; final = new Vector3[count]; lockedAt = new float[count];
        try { fx = new PNStarreaperEnergyMesh(root.transform, "Starforger forged stars"); for (int i = 0; i < count; i++) { stars[i] = new PNStarforgerStarBody(root.transform, root.layer, -1, true); stars[i].Show(false); lockedAt[i] = -1f; } }
        catch { Dispose(); throw; }
        PNViewCamera.Updated += OnView;
    }
    public float BornAt(int star) => forge * (star + 1) / stars.Length;
    public float StruckAt(int star) => forge + interval * (star + 1);
    public bool Aimed(int star) => early[star] != Vector3.zero;
    // Where a star goes: known when it comes forward, final once it is locked.
    public void Aim(int star, Vector3 way, bool locked, float seconds)
    {
        if (star < 0 || star >= stars.Length || way.sqrMagnitude < 1e-8f) return;
        if (early[star] == Vector3.zero) early[star] = way;
        if (locked) { final[star] = way; lockedAt[star] = seconds; } else early[star] = way;
    }
    public Vector3 Way(int star, float seconds)
        => final[star] == Vector3.zero ? early[star] : Vector3.Slerp(early[star], final[star], Mathf.Clamp01((seconds - lockedAt[star]) / .07f)).normalized;
    // The place in front of the body where a star is hit; the projectile starts there.
    public Vector3 StrikePoint(int star, float seconds) => body + Way(star, seconds) * reach + Vector3.up * height;
    public void Hide(bool hidden) { if (!disposed) root.SetActive(!hidden); }
    public void Advance(float seconds, Vector3 bodyAt, Vector3 anvilAt) { if (disposed) return; age = seconds; body = bodyAt; anvil = anvilAt; }                  // drawn once a frame, when the camera has its place
    private void OnView() { Render(PNViewCamera.Current); }
    public void Render(Camera camera)
    {
        if (disposed || camera == null || !root.activeInHierarchy) return;
        var right = camera.transform.right; var up = camera.transform.up; var front = -camera.transform.forward * .006f; fx.Begin(age);
        for (int i = 0; i < stars.Length; i++)
        {
            float birth = BornAt(i), hit = StruckAt(i), after = age - hit; bool struck = after >= 0f && final[i] != Vector3.zero;
            if (age < birth || struck || after > SkipGrace)
            {
                stars[i].Show(false);
                if (struck && after < PNStarforgerBlowFx.GrainSeconds) { if (burst[i] == Vector3.zero) burst[i] = StrikePoint(i, hit); PNStarforgerBlowFx.Flash(fx, camera, burst[i] - final[i] * .08f, final[i], after, i == stars.Length - 1 ? 1.25f : 1f, 1f); }
                continue;
            }
            if (!born[i]) { born[i] = true; from[i] = anvil; }
            float turn = (140f + 64f * (stars.Length > 1 ? i / (stars.Length - 1f) : .5f) + Mathf.Sin(age * 2.6f + i * 2.1f) * 4f) * Mathf.Deg2Rad;      // the fan stays on the side away from the blow
            var wait = body + Vector3.up * .31f + right * (Mathf.Cos(turn) * Fan * (Vector3.Dot(facing, right) < 0f ? -1f : 1f)) + up * (Mathf.Sin(turn) * Fan);
            float arrive = Mathf.SmoothStep(0, 1, (age - birth) / Born); var at = Vector3.Lerp(from[i], wait, arrive) + Vector3.up * (Mathf.Sin(arrive * Mathf.PI) * .12f);
            float come = Aimed(i) ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(hit - ready, hit - ready * .30f, age)) : 0f;
            // over the head and down in front of the hammer; there it trembles until the blow
            if (come > 0f) { float shiver = Mathf.Clamp01(Mathf.InverseLerp(hit - .13f, hit - .06f, age)) * .009f; at = Vector3.Lerp(at, StrikePoint(i, age), come) + up * (Mathf.Sin(come * Mathf.PI) * .20f + Mathf.Sin(age * 151f) * shiver) + right * (Mathf.Sin(age * 113f + 1f) * shiver); }
            float fade = after > 0f ? 1f - after / SkipGrace : 1f, flare = 1f - Mathf.Clamp01((age - birth) / .3f), size = Size * arrive * fade * (1f + .30f * come);
            stars[i].Show(true); stars[i].Place(camera, at, size, Mathf.Sin(age * 2.1f + i) * 10f + come * 45f, (.42f + .22f * flare + .20f * come) * arrive * fade, (.28f + .5f * flare + .35f * come) * fade);
            // the flash of its birth and a few embers that trail behind while it moves
            if (flare > 0f) fx.Quad(true, at + front, right, up, .46f, .36f, new Color(3f, 2.1f, .8f, Mathf.Exp(-(age - birth) * 26f)), 2);
            for (int k = 0; k < 4; k++)
            {
                float u = Mathf.Repeat(age * 1.9f + k * .618034f + i * .37f, 1f), a = k * 2.39996f + i; var spot = at + right * (Mathf.Cos(a) * .10f) + up * (Mathf.Sin(a) * .08f - u * .16f);
                fx.Quad(true, spot + front, right, up, .030f, .030f, new Color(1.9f, 1.2f, .4f, Mathf.Sin(u * Mathf.PI) * arrive * fade), 3);
            }
        }
        fx.End();
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; PNViewCamera.Updated -= OnView; fx?.Dispose(); foreach (var star in stars) star?.Dispose();
        if (root != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); }
    }
}

// EN: The picture of one struck-stars run (Docs/StarSidusSkillsPlan.md 4.2), placed by the run's age on every machine: the body, the hammer on the anvil and then against each star, the stars. The Action presents where each
//     star goes (`aim`: star, x, z, 1 once locked); a star nobody aimed fades at its moment. The struck star itself is the projectile.
// VI: Hình của một lần đập sao theo tuổi của run: thân, búa gõ đe rồi đập từng sao, ba sao. Action cho biết hướng từng sao (`aim`); sao bị đập là đạn.
public sealed class PNStarforgerStrikeView : IPNActionView, IPNActionViewState
{
    public const string AimFact = "aim";
    private const string OwnState = "strike_stars", OtherState = "cast_star";                    // a puppet without the skill's own motion taps with the star's
    private readonly PNSkill skill; private readonly int count; private readonly float forge, interval, recovery;
    private PNStarforgerPresentation presentation; private PNVisualBody body; private PNStarforgerForgedStars stars; private string state = OwnState; private bool lead = true, ended;
    public bool HasTail => false;
    public bool Lead { set { lead = value; } }
    public bool Ended => ended;
    public PNStarforgerForgedStars Stars => stars;

    public static IPNActionView Create(PNActionViewBuild build) => new PNStarforgerStrikeView(build);
    private PNStarforgerStrikeView(PNActionViewBuild build)
    {
        skill = build.Skill; var p = (JObject)build.Data.Action.Perform; float Number(string key) => p[key].Value<float>();
        forge = Number("forge"); interval = Number("interval"); recovery = Number("recovery"); count = p["stars"].Value<int>();
        try
        {
            body = skill.GetComponent<PNVisualBody>(); var d = build.Direction; d.y = 0; Face(d);
            presentation = skill.GetComponent<PNStarforgerPresentation>(); presentation?.BeginStrike(forge, count, interval, recovery);
            stars = new PNStarforgerForgedStars(skill.transform, count, forge, interval, Number("ready"), Number("reach"), Number("height"), d);
        }
        catch { Release(); throw; }
    }
    private void Face(Vector3 direction)
    {
        var actor = body != null ? body.Actor : null; var camera = PNViewCamera.Current; if (!lead || actor == null || direction.sqrMagnitude < 1e-8f) return;
        actor.SetFacingLeft(Vector3.Dot(direction, camera != null ? camera.transform.right : Vector3.right) < 0);
    }
    public void Advance(double age, double rate, bool seeking)
    {
        if (ended) return; float t = (float)age; stars?.Hide(false);
        if (lead)
        {
            if (body != null && (state != OwnState || !body.PlayActionAt(OwnState, age, forge + interval * count + recovery, seeking)))
            {
                state = OtherState; float beat = t < forge ? forge / count : interval, local = t < forge ? Mathf.Repeat(t, beat) : Mathf.Min(t - forge - interval * Mathf.Min(count - 1, Mathf.Floor((t - forge) / interval)), interval + recovery);
                body.PlayActionAt(OtherState, local, beat * 1.25f, seeking);
            }
            for (int i = 0; i < count; i++) if (stars.Aimed(i)) presentation?.SetStrike(i, stars.StrikePoint(i, t), stars.Way(i, t));
            presentation?.SetAge(t);
        }
        stars?.Advance(t, skill.transform.position, presentation != null ? presentation.ForgePosition : skill.transform.position + Vector3.up * .2f);
    }
    // The latest aim stays true for the rest of the run, for a machine that begins to show it late.
    public bool IsState(string factKey) => factKey == AimFact;
    public void Fact(string key, double[] values, double age)
    {
        if (ended || key != AimFact || values == null || values.Length < 4 || values[0] < 0 || values[0] >= count) return;
        var way = new Vector3((float)values[1], 0f, (float)values[2]); if (way.sqrMagnitude < 1e-8f) return; way.Normalize();
        stars?.Aim((int)values[0], way, values[3] > .5, (float)age); Face(way);
    }
    public void Result(in PNActionViewResult result) { }
    public void Hide() { if (!ended) stars?.Hide(true); }
    public void End(PNActionViewEnd kind) { if (ended) return; ended = true; Release(); }
    private void Release()
    {
        stars?.Dispose(); stars = null;
        presentation?.EndPose(); presentation = null;
        body?.EndAction(); body = null;
    }
}

// The struck star as a projectile: movement, prepared damage and admission stay in the directional implementation.
public sealed class PNStarforgerIngotProjectile : PNDirectionalProjectile
{
    public const float BurstSize = 1.7f;
    private PNStarforgerIngotVisual visual;
    public override void OnPoolCreated() { base.OnPoolCreated(); visual = PNStarforgerIngotVisual.Create(this); }
    protected override void OnStart(PNProjectileSpawn spawn) { base.OnStart(spawn); visual?.Begin(spawn.Position, (float)Launch.ScaleFactor, LifeHint); }
    protected override void OnImpact(PNImpact impact)
    {
        if (impact.Kind != PNImpactKind.Target && impact.Kind != PNImpactKind.Wall) return;
        var left = PNStarforgerBoltImpact.Create(gameObject.scene, World, impact.Point, (float)Launch.ScaleFactor * BurstSize); visual?.LeaveTail(left, impact.Point, Forward, Age);
        base.OnImpact(impact);
    }
    protected override void Cleanup() { try { visual?.End(); } finally { base.Cleanup(); } }
    public override void DisposePooledResources() { visual?.Dispose(); visual = null; base.DisposePooledResources(); }
}

// A turning gold star with the tail of a comet. Just after the hit it is drawn out along its way.
public sealed class PNStarforgerIngotVisual : MonoBehaviour
{
    private const float Size = .36f;
    private PNStarreaperEnergyMesh mesh; private PNStarforgerStarBody star; private PNProjectileInstance owner; private bool running, disposed; private float scale = 1f, life; private Vector3 from;
    public static PNStarforgerIngotVisual Create(Component owner)
    {
        var go = new GameObject("Starforger struck star visual"); go.layer = PNLayers.Projectile; go.transform.SetParent(owner.transform, false);
        var v = go.AddComponent<PNStarforgerIngotVisual>(); v.owner = owner as PNProjectileInstance;
        try { v.mesh = new PNStarreaperEnergyMesh(go.transform, "Starforger struck star"); v.star = new PNStarforgerStarBody(go.transform, go.layer, 3013, true); v.star.Show(false); return v; } catch { v.Dispose(); throw; }
    }
    public void Begin(Vector3 start, float size, float seconds) { if (disposed) return; End(); from = start; scale = size; life = seconds; running = true; star.Show(true); PNViewCamera.Updated += OnView; OnView(); }
    private void OnView() { if (owner != null && owner.IsRunning) Render(owner.Position, owner.Forward, owner.Age, PNViewCamera.Current); }
    public void Render(Vector3 position, Vector3 heading, float age, Camera camera)
    {
        if (!running || disposed || camera == null) return;
        // it dies away over the last moment of a flight that met nothing
        float left = life > 0f ? Mathf.Clamp01((life - age) / .12f) : 1f, size = scale * left; if (size < .02f) { mesh.Clear(); star.Show(false); return; }
        var way = heading.normalized; Vector3 right = camera.transform.right, up = camera.transform.up; float angle = Mathf.Atan2(Vector3.Dot(way, up), Vector3.Dot(way, right)) * Mathf.Rad2Deg, turned = Mathf.Max(0f, age - .05f);
        mesh.Begin(age); PNStarforgerComet.Draw(mesh, camera, position, way, Vector3.Distance(position, from), age, size, 0f, 1f); mesh.End();
        star.Show(true); star.Place(camera, position - camera.transform.forward * .02f, Size * size, angle - 540f * turned, .54f * size, .34f, .85f * Mathf.Exp(-age * 15f));
    }
    // The star met something: its tail stays with the contact and fades there.
    public void LeaveTail(PNStarforgerBoltImpact contact, Vector3 at, Vector3 way, float age) { if (running && contact != null) contact.KeepTail(way.normalized, Vector3.Distance(at, from), Mathf.Max(age, .001f), scale); }
    public void End() { if (!running) return; running = false; PNViewCamera.Updated -= OnView; mesh?.Clear(); star?.Show(false); }
    public void Dispose() { if (disposed) return; End(); disposed = true; mesh?.Dispose(); mesh = null; star?.Dispose(); star = null; }
    private void OnDisable() { End(); }
    private void OnDestroy() { Dispose(); }
}
#endif
