#if UNITY_5_3_OR_NEWER
using UnityEngine;

// EN: The soft shadow on the ground under a body's feet. It is NOT the paper shadow between rig parts (PNVisualPaperSettings). It replaces PNCharacterShadow, which only shadowed what one ground collider
//     (named by the spawn point) was under: a grid world has no such collider (chunk colliders are rebuilt), so the shadow went out as soon as the body left the spawn cell.
//     Ground: a collider the owner binds (BindGround, the Hall's scene floor; a trigger is ignored) is tried first; when it is not hit, or none is bound, a ray goes down through the PHYSICS SCENE of the body, against the ground layer
//     (13: scene floors and grid chunks), triggers ignored. The shadow shrinks and fades with the height of the capsule's bottom over the ground, so a body in the air needs no setting.
//     `PNGroundShadow.Ensure` gives every spawned character one (size from the capsule) unless its prefab has a shadow already or its `body.shadow` is false; `body.shadow` scale/opacity multiply the result.
//     Serialized names match PNCharacterShadow, so the prefabs that had it keep their values. The sprite is one shared soft ellipse.
//     Drawn shadows (PNDrawnShadows, Docs/PlaceablePlan.md 10.13-10.14): when `PNDrawnShadows.Puppets` is on and the body has a PNVisualActor, its mesh is drawn once more through a matrix that
//     lays it on the found ground from the feet, leaned by the light (Hidden/PN/VisualShade): its slanted shadow, following every pose, and the soft ellipse is NOT drawn (the user found two
//     shadows odd, 10.14). A body without an actor (an old sprite body), or with puppet shadows off, keeps the ellipse. Both are off with `body.shadow` false or Suppressed; `opacity` scales
//     both; the slanted one moves away with the feet's height (a jump). `Visible` = a shadow of either kind shows.
// VI: Bóng mềm dưới chân (không phải bóng giấy giữa các lớp). Tự dò mặt đất bằng tia trong physics scene của thân (layer 13); collider gắn sẵn (Hall) được thử trước. Thu nhỏ và mờ dần theo độ cao.
[ExecuteAlways]
[RequireComponent(typeof(SpriteRenderer))]
public sealed class PNGroundShadow : MonoBehaviour, IPNSceneEntityVisual
{
    public const int GroundMask = 1 << PNGridWorldHost.GroundLayer;
    public const float WidthPerRadius = 4.7f, LengthPerWidth = .54f, RayHeight = 1f, RayLength = 10f;

    [SerializeField] private Transform target;
    [SerializeField] private Collider ground;
    [SerializeField, Min(0.01f)] private float width = 0.52f;
    [SerializeField, Min(0.01f)] private float length = 0.28f;
    [SerializeField, Min(0f)] private float footOffset = 0.14f;
    [SerializeField, Min(0f)] private float surfaceOffset = 0.012f;
    [SerializeField] private Color shadowColor = new Color(0.08f, 0.12f, 0.11f, 0.34f);

    private SpriteRenderer shadowRenderer;
    private CapsuleCollider capsule;
    private bool bodyEnabled = true;
    private float scaleMultiplier = 1f, opacityMultiplier = 1f;
    private bool suppressed;
    // the slanted shadow (PNDrawnShadows): the ground found this frame under the drawn feet, the body's puppet
    private bool hasGround, shown; private Vector3 groundPoint;
    private PNVisualActor actor; private bool actorLooked;
    private static Material slantedMaterial; private static MaterialPropertyBlock slantedBlock;
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex"), StrengthId = Shader.PropertyToID("_Strength");
    private static readonly System.Collections.Generic.List<PNGroundShadow> live = new System.Collections.Generic.List<PNGroundShadow>();

    public void BindGround(Collider value) { ground = value; UpdateShadow(); }
    public bool Visible => shown;
    // true when the slanted shadow is drawn instead of the ellipse
    public bool Slanted => shown && SlantedOn();
    // Local presentation only: set while an effect has taken the body out of sight, cleared by the same effect.
    public bool Suppressed { get => suppressed; set { if (suppressed == value) return; suppressed = value; UpdateShadow(); } }

    // Applies a body's `shadow` setting (on/off, scale, opacity) to this shadow.
    public void Apply(PNBodyShadow setting)
    {
        setting = setting ?? PNBodyShadow.Default;
        bodyEnabled = setting.Enabled; scaleMultiplier = setting.Scale; opacityMultiplier = setting.Opacity;
        UpdateShadow();
    }

    // Finds the shadow of a spawned body or makes one (a child "Ground Shadow", size from the capsule), then applies its setting. A body whose prefab carries another IPNSceneEntityVisual (the old ErMode shadow) keeps that one and gets no setting.
    public static PNGroundShadow Ensure(GameObject root, PNBodyShadow setting)
    {
        var own = root.GetComponentInChildren<PNGroundShadow>(true);
        if (own == null)
        {
            foreach (var visual in root.GetComponentsInChildren<MonoBehaviour>(true)) if (visual is IPNSceneEntityVisual) return null;   // an older shadow the prefab carries (the ErMode one)
            var child = new GameObject("Ground Shadow"); child.transform.SetParent(root.transform, false);
            child.AddComponent<SpriteRenderer>();
            own = child.AddComponent<PNGroundShadow>();
            own.target = root.transform;
            var body = root.GetComponent<CapsuleCollider>();
            if (body != null) { own.width = Mathf.Max(.1f, body.radius * WidthPerRadius); own.length = own.width * LengthPerWidth; }
        }
        own.Apply(setting);
        return own;
    }

    private void OnEnable()
    {
        if (!live.Contains(this)) live.Add(this);
        shadowRenderer = GetComponent<SpriteRenderer>();
        shadowRenderer.sprite = SharedSprite();
        UpdateShadow();
    }

    private void OnDisable() { live.Remove(this); hasGround = shown = false; if (shadowRenderer != null) shadowRenderer.enabled = false; }
    private void LateUpdate() { UpdateShadow(); DrawSlanted(); }

    // Puppet shadows are on and this body has a drawable puppet with an atlas.
    private bool SlantedOn()
    {
        if (!PNDrawnShadows.Enabled || !PNDrawnShadows.Puppets) return false;
        if (!actorLooked || !ReferenceEquals(actor, null) && actor == null) { actor = target != null ? target.GetComponentInChildren<PNVisualActor>() : null; actorLooked = true; }   // once (again only when it was destroyed)
        if (actor == null || actor.Mesh == null || actor.Renderer == null || !actor.Renderer.enabled || !actor.gameObject.activeInHierarchy) return false;
        var material = actor.Renderer.sharedMaterial;
        return material != null && material.GetTexture(MainTexId) != null;
    }

    // Draws the slanted shadow of every live body for one camera: a check that renders a camera by hand (draws queued in LateUpdate do not reach a manual Render).
    public static void DrawSlantedAll(Camera camera) { foreach (var shadow in live) if (shadow != null) shadow.DrawSlanted(camera); }

    // The puppet's mesh laid on the ground: object x along the ground (the actor's own x axis, flattened), object y = height leaned by PNDrawnShadows.Direction, from the ground under the feet
    // plus the feet's own height over it. The mesh origin is the feet (PNVisualActor.Bind). `camera` null: every camera.
    public void DrawSlanted(Camera camera = null)
    {
        if (!shown || !SlantedOn()) return;
        var atlas = actor.Renderer.sharedMaterial.GetTexture(MainTexId);
        if (slantedMaterial == null)
        {
            var shader = Shader.Find("Hidden/PN/VisualShade"); if (shader == null) return;
            slantedMaterial = new Material(shader) { name = "PN Visual Shade", hideFlags = HideFlags.HideAndDontSave };
            slantedBlock = new MaterialPropertyBlock();
        }
        PNDrawnShadows.SetGlobals();
        var t = actor.transform;
        Vector3 right = t.TransformVector(Vector3.right); right.y = 0f;
        float up = t.TransformVector(Vector3.up).magnitude;
        var lean = new Vector3(PNDrawnShadows.Direction.x, 0f, PNDrawnShadows.Direction.y) * up;
        Vector3 feet = t.position;
        float above = Mathf.Max(0f, feet.y - groundPoint.y);
        var origin = new Vector3(feet.x, groundPoint.y + .02f, feet.z) + lean / Mathf.Max(up, 1e-4f) * above;
        var matrix = new Matrix4x4(new Vector4(right.x, 0, right.z, 0), new Vector4(lean.x, 0, lean.z, 0), new Vector4(0, 1e-3f, 0, 0), new Vector4(origin.x, origin.y, origin.z, 1));
        slantedBlock.SetTexture(MainTexId, atlas); slantedBlock.SetFloat(StrengthId, opacityMultiplier);
        var reach = actor.CapsuleHeight * 2f + 2f;
        var rp = new RenderParams(slantedMaterial) { worldBounds = new Bounds(origin, new Vector3(reach * 2, 1f, reach * 2)), matProps = slantedBlock, layer = actor.gameObject.layer, camera = camera,
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
        for (int s = 0; s < actor.Mesh.subMeshCount; s++) Graphics.RenderMesh(rp, actor.Mesh, s, matrix);
    }

    private bool FindGround(Vector3 origin, out Vector3 point, out Vector3 normal)
    {
        point = default; normal = Vector3.up;
        // A bound trigger (a spawn pad) is not a floor: its top is above the ground the body stands on.
        if (ground != null && !ground.isTrigger && ground.Raycast(new Ray(origin, Vector3.down), out var bound, RayLength)) { point = bound.point; normal = bound.normal; return true; }
        if (!gameObject.scene.IsValid()) return false;   // a hidden, unsaved body (the ink editor): only its bound ground
        if (!gameObject.scene.GetPhysicsScene().Raycast(origin, Vector3.down, out var hit, RayLength, GroundMask, QueryTriggerInteraction.Ignore)) return false;
        point = hit.point; normal = hit.normal; return true;
    }

    private PNBodyScale bodySize; private bool sizeLooked;   // a body that grows (body_scale) casts a wider shadow
    private void UpdateShadow()
    {
        if (shadowRenderer == null) return;
        hasGround = shown = false;
        if (target == null || !bodyEnabled || suppressed) { shadowRenderer.enabled = false; return; }
        if (capsule == null) capsule = target.GetComponent<CapsuleCollider>();
        Vector3 drawn = target.position + PNPhysicsPose.OffsetOf(target);
        Vector3 origin = drawn + Vector3.up * RayHeight;
        if (!FindGround(origin, out var point, out var normal)) { shadowRenderer.enabled = false; return; }
        hasGround = true; groundPoint = point;

        float bottom = capsule != null ? capsule.bounds.min.y : target.position.y - footOffset;
        float height = Mathf.Max(0f, bottom - point.y);
        if (!sizeLooked) { sizeLooked = true; bodySize = target.GetComponent<PNBodyScale>(); }
        float size = 1f / (1f + height * 0.4f) * scaleMultiplier * (bodySize != null ? bodySize.Shown : 1f);
        float opacity = 1f / (1f + height * 0.8f) * opacityMultiplier;
        var flat = Quaternion.FromToRotation(Vector3.forward, normal);
        // While a cinematic with AllowYaw is live, turn the ellipse about the ground normal so its long axis stays across the camera view.
        var service = Application.isPlaying ? PNViewCamera.Service : null;
        if (service != null && service.Orientation.YawOverridden) flat = Quaternion.AngleAxis(service.Orientation.Yaw, normal) * flat;
        transform.SetPositionAndRotation(point + normal * surfaceOffset, flat);
        transform.localScale = new Vector3(width * size, length * size, 1f);
        shadowRenderer.color = new Color(shadowColor.r, shadowColor.g, shadowColor.b, shadowColor.a * opacity);
        shadowRenderer.sortingOrder = 0;
        shown = true;
        shadowRenderer.enabled = !SlantedOn();   // the slanted shadow replaces the ellipse
    }

    // One soft ellipse for every shadow (a texture per body would cost a Texture2D each).
    private static Sprite shared;
    private static Sprite SharedSprite()
    {
        if (shared != null) return shared;
        const int resolution = 64;
        var texture = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "PN Ground Shadow" };
        for (int y = 0; y < resolution; y++)
            for (int x = 0; x < resolution; x++)
            {
                float u = (x + 0.5f) / resolution * 2f - 1f, v = (y + 0.5f) / resolution * 2f - 1f;
                float edge = Mathf.Clamp01((1f - Mathf.Sqrt(u * u + v * v)) * 2.2f);
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, edge * edge * (3f - 2f * edge)));
            }
        texture.Apply();
        shared = Sprite.Create(texture, new Rect(0, 0, resolution, resolution), new Vector2(0.5f, 0.5f), resolution);
        shared.hideFlags = HideFlags.HideAndDontSave; shared.name = "PN Ground Shadow";
        return shared;
    }
}
#endif
