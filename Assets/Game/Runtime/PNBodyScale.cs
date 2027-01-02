#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: The live size of a body: the tag `project_n:body_scale` (1 = the character's own size) read like the other size tags, so any modifier (a Buff, equipment, a mod) may change it at any moment. The factory puts it
//     on every body: players, monsters, summons. It sizes the capsule (what is hit, what collides, how wide a path the body needs) and the picture together, both about the FEET, so the body keeps standing where it stands.
//     The object's own transform is never scaled: what else hangs under a body (warnings, zones, slashes) is drawn at the size of its hit, which has its own tag (melee_scale, area_scale...). Weapons read the size from the
//     puppet (`actor.transform.localScale`).
//     The authority reads the tag from the stat; another machine reads the factor the authority sends (PNSkillScaleState). Every machine glides by itself: up over GrowSeconds with a small overshoot, down over ShrinkSeconds.
//     The first value a machine learns is taken at once (a late guest, a body made big). A dead body keeps its size. Technical bounds: Min..Max.
//     `summon_scale` is another thing: how big a summon is MADE (PNSummon / PNScaleView scale its transform once). The two multiply.
// VI: Cỡ sống của thân: tag `project_n:body_scale`, đổi được bất cứ lúc nào qua modify. To/nhỏ cả capsule (vùng trúng, va chạm, bề ngang đường đi) lẫn hình, quanh BÀN CHÂN. Không scale transform gốc: vùng cảnh báo, vùng
//     hồi... treo dưới thân vẫn đúng cỡ đòn của nó. Máy chủ đọc từ stat, máy khác đọc hệ số máy chủ gửi. Giá trị đầu tiên nhận ngay, sau đó mới chạy dần. Chết thì giữ cỡ.
[DefaultExecutionOrder(-40), DisallowMultipleComponent]
public sealed class PNBodyScale : MonoBehaviour
{
    public const float Min = .25f, Max = 4f, GrowSeconds = .45f, ShrinkSeconds = .35f;
    private const float Overshoot = 1.4f, SampleSeconds = .05f, Same = 1e-4f;

    private struct Picture { public Transform Node; public Vector3 Scale, Position; public bool Anchored; }

    private EveEntityLoader loader; private PNStat stat; private PNSkillScaleState factors; private EveTimeScale clock; private PNVisualBody visualBody; private CapsuleCollider capsule;
    private PNCombatSourceSnapshot read; private float readValue = 1f, wait;
    private bool looked, started, moving, written; private float from = 1f, elapsed;
    private float baseHeight, baseRadius, setHeight, setRadius, setFor = 1f; private Vector3 baseCenter, setCenter;
    private IPNBodyPicture sized; private readonly List<Picture> pictures = new List<Picture>(); private bool picturesLooked;

    // The size drawn and collided with now, and the size it is going to.
    public float Shown { get; private set; } = 1f;
    public float Target { get; private set; } = 1f;

    // A picture or a check without a loaded stat gives the factor itself (null: the stat, or the authority's image).
    public System.Func<double> Source { get; set; }

    public static PNBodyScale Ensure(GameObject root) => root.TryGetComponent<PNBodyScale>(out var own) ? own : root.AddComponent<PNBodyScale>();
    // The size of a body now; 1 for anything without this component.
    public static float Of(Component body) => body != null && body.TryGetComponent<PNBodyScale>(out var own) ? own.Shown : 1f;

    private void Update() => Tick(clock != null ? clock.DeltaTime : Time.deltaTime);
    private void OnDisable() => Clear();
    private void OnDestroy() => Clear();

    // One step (Update calls it every frame; a fixture without a player loop calls it by hand).
    public void Tick(float dt)
    {
        if (!looked)
        {
            looked = true; loader = GetComponent<EveEntityLoader>(); stat = GetComponent<PNStat>(); factors = GetComponent<PNSkillScaleState>(); clock = GetComponent<EveTimeScale>();
            visualBody = GetComponent<PNVisualBody>(); capsule = GetComponent<CapsuleCollider>();
        }
        dt = Mathf.Max(0f, dt); wait -= dt;
        if ((!started || wait <= 0f) && Read(out float wanted))
        {
            wait = SampleSeconds;
            if (!started) { started = true; moving = false; Target = Shown = wanted; }
            else if (Mathf.Abs(wanted - Target) > Same) { from = Shown; Target = wanted; elapsed = 0f; moving = true; }
        }
        if (moving)
        {
            elapsed += dt; bool grows = Target > from; float t = elapsed / (grows ? GrowSeconds : ShrinkSeconds);
            if (t >= 1f) { Shown = Target; moving = false; } else Shown = from + (Target - from) * (grows ? Back(t) : t * t * (3f - 2f * t));
        }
        Apply();
    }

    // Gives the body its own size back (disabled, returned to its pool). The next Tick starts again with the value it finds.
    public void Clear()
    {
        Shown = Target = 1f; Apply();
        looked = started = moving = false; wait = elapsed = 0f; read = null; readValue = 1f; from = 1f;
        sized = null; pictures.Clear(); picturesLooked = false;
    }

    // False while the size is not known (not loaded, held, dead, no image from the authority yet): the body keeps the size it has.
    private bool Read(out float value)
    {
        value = 1f; if (Source != null) { value = Bound(Source()); return true; }
        var context = loader != null ? loader.LoadContext : null; if (context == null) return false;
        double factor;
        if (context.Session.HasAuthority)
        {
            if (!context.CanSimulate || stat == null || !stat.IsReady || stat.IsDead) return false;
            var source = stat.CaptureCombatSource();   // the same object until a stat changes
            if (ReferenceEquals(source, read)) { value = readValue; return true; }
            read = source; factor = source.Calculate(1d, PNContentIds.BodyScale);
        }
        else if (factors == null || !factors.TryReadScale(PNContentIds.BodyScale, out factor)) return false;
        value = readValue = Bound(factor);
        return true;
    }
    private static float Bound(double factor) => double.IsNaN(factor) || factor <= 0d ? 1f : Mathf.Clamp((float)factor, Min, Max);

    private static float Back(float t) { t -= 1f; return 1f + (Overshoot + 1f) * t * t * t + Overshoot * t * t; }

    private void Apply()
    {
        bool own = Mathf.Abs(Shown - 1f) <= Same;
        if (own && !written) return;
        WriteCapsule(own); WritePictures(own);
        setFor = Shown; written = !own;
    }

    // The capsule is read again whenever something else wrote it (a puppet's build): that is the body's own size then.
    private void WriteCapsule(bool own)
    {
        if (capsule == null) return;
        bool mine = written && Near(capsule.height, setHeight) && Near(capsule.radius, setRadius) && (capsule.center - setCenter).sqrMagnitude < 1e-10f;
        if (!mine) { if (own) return; baseHeight = capsule.height; baseRadius = capsule.radius; baseCenter = capsule.center; }
        else if (!own && Mathf.Abs(setFor - Shown) < 1e-6f) return;
        float s = own ? 1f : Shown; setHeight = baseHeight * s; setRadius = baseRadius * s; setCenter = own ? baseCenter : baseCenter + Vector3.up * (HalfHeight * (s - 1f));
        capsule.height = setHeight; capsule.radius = setRadius; capsule.center = setCenter;
    }
    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 1e-5f;
    private float HalfHeight => capsule.direction == 1 ? Mathf.Max(baseHeight * .5f, baseRadius) : baseRadius;   // from the capsule's centre down to its lowest point

    // The drawn body (a puppet or a 3D body) turns about its feet, so its scale is enough. A body without one: its sprite (which its camera facing keeps on its foot anchor) or placeholder mesh.
    private void WritePictures(bool own)
    {
        var actor = visualBody != null ? visualBody.Picture : null;
        if (PNBodyPictures.Alive(actor)) { if (!ReferenceEquals(actor, sized) || !Near(actor.transform.localScale.x, Shown)) { sized = actor; actor.transform.localScale = Vector3.one * (own ? 1f : Shown); } return; }
        if (!picturesLooked)
        {
            picturesLooked = true; pictures.Clear();
            foreach (Transform child in transform)
                if (child.TryGetComponent<Renderer>(out var renderer) && (renderer is SpriteRenderer || renderer is MeshRenderer) && !child.TryGetComponent<PNGroundShadow>(out _) && !child.TryGetComponent<IPNSceneEntityVisual>(out _))
                    pictures.Add(new Picture { Node = child, Scale = child.localScale, Position = child.localPosition, Anchored = child.TryGetComponent<PNCameraFacingTarget>(out _) });
        }
        var feet = capsule != null ? baseCenter + Vector3.down * HalfHeight : Vector3.zero;
        foreach (var picture in pictures)
        {
            if (picture.Node == null) continue;
            picture.Node.localScale = picture.Scale * (own ? 1f : Shown);
            if (!picture.Anchored) picture.Node.localPosition = own ? picture.Position : feet + (picture.Position - feet) * Shown;
        }
    }
}
#endif
