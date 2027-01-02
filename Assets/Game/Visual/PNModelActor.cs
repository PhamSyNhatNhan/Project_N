#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// EN: One 3D body on the screen (Docs/Entity3DPlan.md 5.1), the counterpart of the puppet PNVisualActor: presentation only, it is told a state, an age, a way to look (IPNBodyPicture; PNVisualBody tells it). This object's origin is the feet. It leans
//     back with the camera as far as its definition says (`lean`), turns round its own upright axis, plays its bones on the entity's clock and draws itself and its slanted shadow. A state the model does not have: `run` is `walk`, `dead` and
//     `stun` stand still, any other leaves what is shown. `hurt` is played over what the body does and gives it back.
// VI: Một thân 3D trên màn hình, chỉ là hình, PNVisualBody điều khiển qua IPNBodyPicture. Gốc là bàn chân. Ngả theo máy quay, xoay quanh trục đứng, phát xương theo đồng hồ của entity, tự vẽ bóng nghiêng.
[ExecuteAlways]
[DisallowMultipleComponent]
public sealed class PNModelActor : MonoBehaviour, IPNCameraFacing, IPNBodyPicture
{
    private static int Id(string name) => Shader.PropertyToID(name);
    private static readonly int InkId = Id("_Ink"), FootId = Id("_Foot"), AnchorId = Id("_Anchor"), FadeId = Id("_Fade"), SizeId = Id("_Size"), HeightId = Id("_Height"), FlashId = Id("_Flash"), GreyId = Id("_Grey"), DissolveId = Id("_Dissolve"), RightId = Id("_Right"), UpId = Id("_Up"), OriginId = Id("_Origin"), LayId = Id("_Lay"), StrengthId = Id("_Strength"), SetId = Id("_GlowSet"), KeyId = Id("_GlowKey"), ColourId = Id("_GlowColour"), CoreId = Id("_GlowCore");
    private static int count;
    private PNVisualModelDefinition definition; private PNBodyModels.Loaded loaded; private PNBodyAnimator animator; private EveTimeScale clock; private EveRegistryHub hubUsed; private Transform turn, model; private Transform[] bones; private SkinnedMeshRenderer skin; private Material[] own; private Material shade;
    private readonly List<PNBodyGlow> glows = new List<PNBodyGlow>(); private readonly Vector4[] glowSet = new Vector4[4], glowKey = new Vector4[4], glowColour = new Vector4[4], glowCore = new Vector4[4];
    private float yaw, wantedYaw, fade = 1, flash, grey, dissolve, speed, nudge; private bool dirty = true, placed, told, casts; private Vector3 last, ground; private float castStrength; private string under = ""; private EveId wornInk;
    public PNVisualModelDefinition Definition => definition;
    public PNBodyAnimator Animator => animator;
    public SkinnedMeshRenderer Renderer => skin;
    public bool Broken => loaded != null && loaded.Broken;
    public Camera ViewCamera { get; set; }
    public EveId WornInk => wornInk;
    public float CapsuleHeight => definition == null ? 0 : definition.CapsuleHeight;
    public float CapsuleRadius => definition == null ? 0 : definition.CapsuleRadius;
    public float BodyTopLocal => definition == null ? 0 : definition.Height;
    public int SortingLayer => skin != null ? skin.sortingLayerID : 0;
    public int SortingOrder => skin != null ? skin.sortingOrder : 0;
    public bool IsDriven => animator != null && animator.Driven;
    public float Fade => fade;
    public float Flash => flash;
    public float Grey => grey;
    public float Dissolve => dissolve;
    public int GlowCount => glows.Count;
    // The height its shadow lies at: the ground it was told of, else its own feet.
    public float GroundY => told ? ground.y : transform.position.y;

    public void Bind(PNVisualModelDefinition value, EveRegistryHub hub)
    {
        if (value == null) throw new ArgumentNullException(nameof(value)); Drop(); loaded = PNBodyModels.Of(hub, value); definition = value; hubUsed = hub; animator = new PNBodyAnimator(value, loaded.Model); clock = GetComponentInParent<EveTimeScale>();
        Transform Node(string name, Transform parent) { var t = new GameObject(name) { hideFlags = gameObject.hideFlags, layer = gameObject.layer }.transform; t.SetParent(parent, false); return t; }
        turn = Node("turn", transform); model = Node("model", turn); model.localScale = Vector3.one * loaded.Scale; model.localPosition = Vector3.down * loaded.Bottom * loaded.Scale; bones = new Transform[loaded.Model.Bones.Length];
        for (int i = 0; i < bones.Length; i++) { var b = loaded.Model.Bones[i]; bones[i] = Node(b.Name, b.Parent < 0 ? model : bones[b.Parent]); }
        skin = Node("skin", model).gameObject.AddComponent<SkinnedMeshRenderer>(); skin.sharedMesh = loaded.Mesh; skin.bones = bones; skin.rootBone = model; skin.quality = SkinQuality.Bone4; var box = loaded.Mesh.bounds; box.Expand(box.size.magnitude * .8f); skin.localBounds = box;      // room for a hop or an outstretched limb
        skin.shadowCastingMode = ShadowCastingMode.Off; skin.receiveShadows = false; skin.lightProbeUsage = LightProbeUsage.Off; skin.reflectionProbeUsage = ReflectionProbeUsage.Off; skin.skinnedMotionVectors = false; skin.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion; skin.forceMatrixRecalculationPerRender = !Application.isPlaying;
        own = new Material[loaded.Paint.Length + 1]; for (int i = 0; i < loaded.Paint.Length; i++) { own[i] = new Material(loaded.Paint[i]) { hideFlags = HideFlags.HideAndDontSave }; own[i].SetFloat(HeightId, value.Height); } own[loaded.Paint.Length] = shade = new Material(loaded.Shade) { hideFlags = HideFlags.HideAndDontSave }; skin.sharedMaterials = own;
        nudge = (count++ & 15) * .0005f;      // two bodies on one spot do not fight for the same depth
        fade = 1; flash = grey = dissolve = speed = 0; dirty = true; told = casts = placed = false; under = ""; wornInk = default; animator.Play("idle"); if (Application.isPlaying) PNCameraFacingSystem.Register(this); Tick(0); Align();
    }

    public bool Play(string state, bool restart = false)
    {
        if (animator == null) return false;
        if (animator.State == "hurt" && state != "hurt" && !animator.Finished && !restart && definition.Find(state) != null) { under = state; return true; }     // shown when the blow is over
        if (state == "hurt" && definition.Find("hurt") != null) { if (animator.State != "hurt") under = animator.Driven ? "" : animator.State; } else under = "";
        if (animator.Play(state, restart)) return true;
        if (state == "dead" || state == "stun") animator.Play("idle"); return false;
    }
    public void DriveAction(double age, double duration) => animator?.Drive(age, duration);
    public void ReleaseAction() => animator?.Release();
    public void SetFade(float value) => Set(ref fade, value);
    public void SetFlash(float value) => Set(ref flash, value);
    public void SetGrey(float value) => Set(ref grey, value);
    public void SetDissolve(float value) => Set(ref dissolve, value);
    private void Set(ref float field, float value) { value = Mathf.Clamp01(value); if (value == field) return; field = value; dirty = true; }
    // Another ink for as long as it is asked for; an invalid id gives back its own. At once: the marks are worked out on the body, there is no page to make.
    public void SetInk(EveId ink)
    {
        if (ink == wornInk || own == null) return; wornInk = ink; if (!ink.IsValid || !PNInks.TryFind(hubUsed, ink, out var found)) found = PNInks.TryFind(hubUsed, definition.Ink, out var mine) ? mine : PNInks.Puppet(hubUsed);
        var preset = PNInkBake.PresetOf(hubUsed, found); for (int i = 0; i < own.Length - 1; i++) PNInkBake.ApplyLive(own[i], preset, (float)found.Value("scale"));
    }
    // `Parts` of a glow are names of the model's materials; null = the whole body.
    public int AddGlow(in PNVisualGlow value)
    {
        if (own == null) return 0; var entry = new PNBodyGlow(value); if (value.Parts != null) { entry.Slots = new bool[4]; for (int i = 0; i < loaded.Model.Mesh.Materials.Count && i < 4; i++) entry.Slots[i] = value.Parts.Contains(loaded.Model.Mesh.Materials[i].Name); }
        glows.Add(entry); entry.Settle(0f); dirty = true; return entry.Id;
    }
    public void RemoveGlow(int handle, bool now = false) { if (PNBodyGlow.Remove(glows, handle, now)) dirty = true; }

    // The way it looks along the ground; it turns there at its own pace, or at once.
    public void Face(Vector3 way, bool atOnce = false) { way.y = 0; if (way.sqrMagnitude < 1e-8f) return; wantedYaw = Mathf.Atan2(-way.x, -way.z) * Mathf.Rad2Deg; if (atOnce) yaw = wantedYaw; }
    public void FaceMove(Vector3 step) { step.y = 0; if (step.sqrMagnitude > 1e-8f) Face(step); }
    public void FaceAim(Vector3 direction, Vector3 cameraRight) => Face(direction);
    public void PlaceFoot(Vector3 local) => transform.localPosition = local;
    public bool TryGetSocketWorld(string name, out Vector3 world)
    { world = default; if (definition == null || !definition.Sockets.TryGetValue(name, out var s)) return false; int i = loaded.Model.BoneIndex(s.Bone); if (i < 0) return false; world = bones[i].TransformPoint(new Vector3(s.X, s.Y, s.Z)); return true; }
    public bool TryGetWorldBounds(out Bounds bounds) { bounds = default; if (skin == null) return false; bounds = skin.bounds; return true; }
    public float ClockDelta() => clock != null ? clock.DeltaTime : Time.deltaTime;

    public void Tick(float dt, bool writeMesh = true)
    {
        if (animator == null) return; var at = transform.position; if (dt > 0)
        {
            // Positions arrive in steps (physics, a replica), so the pace of the feet is smoothed.
            var step = placed ? at - last : Vector3.zero; step.y = 0; speed = Mathf.Lerp(speed, step.sqrMagnitude > 4 ? 0 : step.magnitude / dt, 1 - Mathf.Exp(-18 * dt)); animator.GroundSpeed = speed / Mathf.Max(.01f, transform.lossyScale.y); last = at; placed = true; yaw = Mathf.MoveTowardsAngle(yaw, wantedYaw, definition.Turn * dt);
            if (PNBodyGlow.Advance(glows, dt)) dirty = true;
        }
        animator.Advance(dt); if (animator.State == "hurt" && animator.Finished && !animator.Driven) { var back = under.Length > 0 ? under : "idle"; under = ""; animator.Play(back); }
        animator.Evaluate(); var pose = animator.Pose; turn.localRotation = Quaternion.Euler(0, yaw, 0);
        for (int i = 0, o = 0; i < bones.Length; i++, o += PNBodyModel.Stride) { bones[i].SetLocalPositionAndRotation(new Vector3(pose[o], pose[o + 1], pose[o + 2]), new Quaternion(pose[o + 3], pose[o + 4], pose[o + 5], pose[o + 6])); bones[i].localScale = new Vector3(pose[o + 7], pose[o + 8], pose[o + 9]); }
    }
    private void LateUpdate() { if (Application.isPlaying && animator != null) Tick(ClockDelta()); }

    private void WriteLook()
    {
        dirty = false; for (int k = 0; k < 4; k++)
        {
            PNBodyGlow best = null; foreach (var g in glows) if (g.Strength > 0f && (g.Slots == null || g.Slots[k]) && (best == null || g.Glow.Priority >= best.Glow.Priority)) best = g;
            glowSet[k] = best != null ? best.Settings : Vector4.zero; if (best != null) { glowKey[k] = best.Key; glowColour[k] = best.Colour; glowCore[k] = best.Core; }
        }
        for (int i = 0; i < own.Length - 1; i++) { var m = own[i]; m.SetFloat(FadeId, fade); m.SetFloat(FlashId, flash); m.SetFloat(GreyId, grey); m.SetFloat(DissolveId, dissolve); m.SetVectorArray(SetId, glowSet); m.SetVectorArray(KeyId, glowKey); m.SetVectorArray(ColourId, glowColour); m.SetVectorArray(CoreId, glowCore); }
    }
    // After the camera moved: lean with it, then tell the shaders where the feet are and where the shadow lies.
    public bool Align()
    {
        if (skin == null) return false; var camera = PNCameraFacing.ResolveCamera(ViewCamera, Application.isPlaying); if (camera == null) return false; var f = camera.transform.forward; var service = Application.isPlaying ? PNViewCamera.Service : null;
        transform.rotation = PNCameraFacing.Rotation(PNCameraFacing.PitchDegrees(f.x, f.y, f.z) * definition.Lean, service != null ? PNCameraFacing.YawDegrees(service.Orientation, PNFacingMode.PitchYaw) : 0);
        if (dirty) WriteLook(); float size = Mathf.Max(.01f, transform.lossyScale.y); Vector3 foot = transform.position; Vector4 drawn = foot - f * nudge, anchor = bones[loaded.Anchor].position; skin.enabled = fade > .01f && dissolve < .999f;
        for (int i = 0; i < own.Length - 1; i++) { own[i].SetVector(FootId, drawn); own[i].SetVector(AnchorId, anchor); own[i].SetFloat(SizeId, size); }
        // A body with a ground shadow (PNGroundShadow) is told where it lies or that there is none; a bare one (a preview) stands on the ground.
        PNDrawnShadows.SetGlobals(); float level = told ? ground.y : foot.y, above = Mathf.Max(0, foot.y - level); var lay = PNDrawnShadows.Direction; var right = transform.right; right.y = 0;
        shade.SetVector(FootId, foot); shade.SetVector(RightId, right.normalized); shade.SetVector(UpId, transform.up); shade.SetVector(LayId, lay); shade.SetVector(OriginId, new Vector4(foot.x + lay.x * above, level + .02f, foot.z + lay.y * above, 0)); shade.SetFloat(StrengthId, (told ? casts ? castStrength : 0 : 1) * fade * (1 - dissolve)); return true;
    }
    public bool CanCast => skin != null && gameObject.activeInHierarchy;      // faded away it still answers for its shadow, which is then none
    public void Cast(bool on, Vector3 at, float strength, Camera camera) { told = true; casts = on; ground = at; castStrength = strength; }

    public PNVisualReflectionCapture Reflect(Camera camera)
    {
        if (skin == null || camera == null || fade <= .01f) return null; Tick(0); Align(); var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            skin.BakeMesh(baked, true); var at = skin.transform.localToWorldMatrix; var points = baked.vertices; for (int i = 0; i < points.Length; i++) points[i] = at.MultiplyPoint3x4(points[i]);
            return PNVisualReflectionCapture.Take(points, camera, 24, commands => { commands.SetInvertCulling(SystemInfo.graphicsUVStartsAtTop); for (int pass = 0; pass < 2; pass++) for (int i = 0; i < own.Length - 1; i++) commands.DrawMesh(baked, at, own[i], i, pass); commands.SetInvertCulling(false); });      // the contour, then the paint; the snapshot is taken upside up, which turns the faces over where textures start at the top
        }
        finally { Kill(baked); }
    }

    private void OnEnable() { if (skin != null && Application.isPlaying) PNCameraFacingSystem.Register(this); }
    private void OnDisable() => PNCameraFacingSystem.Unregister(this);
    private void OnDestroy() => Drop();
    private void Drop()
    {
        PNCameraFacingSystem.Unregister(this); if (own != null) foreach (var m in own) Kill(m); own = null; shade = null; glows.Clear(); if (turn != null) Kill(turn.gameObject); turn = model = null; skin = null; bones = null; animator = null; definition = null; loaded = null; hubUsed = null;
    }
    private static void Kill(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
}
#endif
