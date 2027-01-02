#if UNITY_5_3_OR_NEWER
using UnityEngine;

// The puppet as the picture of a body (IPNBodyPicture): the members the puppet does not already have under the same name.
public sealed partial class PNVisualActor : IPNBodyPicture
{
    private static Material castMaterial; private static MaterialPropertyBlock castBlock; private PNCameraFacingTarget foot;
    private static readonly int CastTexId = Shader.PropertyToID("_MainTex"), CastStrengthId = Shader.PropertyToID("_Strength");
    public int SortingLayer => meshRenderer != null ? meshRenderer.sortingLayerID : 0;
    public int SortingOrder => meshRenderer != null ? meshRenderer.sortingOrder : 0;
    public void FaceMove(Vector3 step) { if (Mathf.Abs(step.x) > 1e-4f) SetFacingLeft(step.x < 0f); }
    // An aim straight toward or away from the camera leaves the puppet as it faces.
    public void FaceAim(Vector3 direction, Vector3 cameraRight) { float horizontal = Vector3.Dot(direction, cameraRight); if (Mathf.Abs(horizontal) > .01f) SetFacingLeft(horizontal < 0f); }
    // The camera facing re-places the puppet from its foot anchor after the camera moved, so the anchor is what carries the offset.
    public void PlaceFoot(Vector3 local) { if (foot == null) foot = GetComponent<PNCameraFacingTarget>(); if (foot != null) foot.FootAnchor = local; transform.localPosition = local; }
    public PNVisualReflectionCapture Reflect(Camera camera) => PNVisualReflectionCapture.Capture(this, camera);
    public bool CanCast
    {
        get { if (mesh == null || meshRenderer == null || !meshRenderer.enabled || !gameObject.activeInHierarchy) return false; var material = meshRenderer.sharedMaterial; return material != null && material.GetTexture(CastTexId) != null; }
    }
    // The puppet's mesh laid on the ground: object x along the ground (the actor's own x axis, flattened), object y = height leaned by PNDrawnShadows.Direction, from the ground under the feet
    // plus the feet's own height over it. The mesh origin is the feet.
    public void Cast(bool on, Vector3 ground, float strength, Camera camera)
    {
        if (!on) return;
        if (castMaterial == null)
        {
            var shader = Shader.Find("Hidden/PN/VisualShade"); if (shader == null) return;
            castMaterial = new Material(shader) { name = "PN Visual Shade", hideFlags = HideFlags.HideAndDontSave }; castBlock = new MaterialPropertyBlock();
        }
        PNDrawnShadows.SetGlobals(); var t = transform; Vector3 right = t.TransformVector(Vector3.right); right.y = 0f; float up = t.TransformVector(Vector3.up).magnitude;
        var lean = new Vector3(PNDrawnShadows.Direction.x, 0f, PNDrawnShadows.Direction.y) * up; Vector3 feet = t.position; float above = Mathf.Max(0f, feet.y - ground.y);
        var origin = new Vector3(feet.x, ground.y + .02f, feet.z) + lean / Mathf.Max(up, 1e-4f) * above;
        var matrix = new Matrix4x4(new Vector4(right.x, 0, right.z, 0), new Vector4(lean.x, 0, lean.z, 0), new Vector4(0, 1e-3f, 0, 0), new Vector4(origin.x, origin.y, origin.z, 1));
        castBlock.SetTexture(CastTexId, meshRenderer.sharedMaterial.GetTexture(CastTexId)); castBlock.SetFloat(CastStrengthId, strength); var reach = CapsuleHeight * 2f + 2f;
        var rp = new RenderParams(castMaterial) { worldBounds = new Bounds(origin, new Vector3(reach * 2, 1f, reach * 2)), matProps = castBlock, layer = gameObject.layer, camera = camera,
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
        for (int s = 0; s < mesh.subMeshCount; s++) Graphics.RenderMesh(rp, mesh, s, matrix);
    }
}
#endif
