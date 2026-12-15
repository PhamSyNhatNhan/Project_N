#if UNITY_5_3_OR_NEWER
using UnityEngine;

// EN: The drawn shadows (Docs/PlaceablePlan.md 10.12-10.13; they replace the PL4d real-shadow trial, which the user dropped after the frames). Global look settings shared by placed things and
//     puppets, not content: a day-night clock will drive Direction / Tint / Strength later. Only drawing: every machine draws its own, nothing is sent. Everything lies on the ground and
//     multiplies its colour toward `Tint`, after the ground surface and rugs, before the puppets (queue Transparent - 2), without depth:
//       - the slanted shadow: the thing's own silhouette laid down on the ground from its foot and leaned by `Direction` (metres along the ground per metre of height: x right, z away from the
//         camera). A picture's is its picture's alpha (PN/PlaceableLook `_Shade` 1), a model's the model flattened (Hidden/PN/PlaceableModelShade), a puppet's its own mesh drawn again through a
//         flattening matrix (Hidden/PN/VisualShade, from PNGroundShadow). Each screen pixel is shadowed once (stencil bit `StencilBit`), so overlapping shadows do not stack;
//       - the foot patch: a soft ellipse at the foot (`_Shade` 2, the model foot quad; a puppet keeps its PNGroundShadow ellipse only while it has no slanted shadow), darker toward the middle;
//         it stacks with the shadow. OFF unless a look asks with `shadow.foot` (plan 10.29).
//     A thing on a top or hanging has neither; a lifted, bobbing or jumping one's shadow moves away with its height. A look's `shadow` and a body's `shadow` scale or switch them per thing.
// VI: Bóng vẽ dùng chung cho vật đặt và con rối: bóng nghiêng (hình ép dẹt xuống nền từ chân, xô theo Direction) và vệt chân. Nhân màu nền về Tint; mỗi điểm ảnh chỉ đổ bóng một lần.
public static class PNDrawnShadows
{
    public const int StencilBit = 128;
    private static readonly int ShadeId = Shader.PropertyToID("_PNShade"), TintId = Shader.PropertyToID("_PNShadeTint");
    private static int frameSet = -1;

    public static bool Enabled = true;
    // puppets cast a slanted shadow too (their foot patch is the PNGroundShadow ellipse, kept either way)
    public static bool Puppets = true;
    // metres along the ground per metre of height (x right, z away from the camera)
    public static Vector2 Direction = new Vector2(.42f, .55f);
    public static Color Tint = new Color(.50f, .53f, .68f, 1f);
    public static float Strength = .6f, FootStrength = .6f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { Enabled = true; Puppets = true; Direction = new Vector2(.42f, .55f); Tint = new Color(.50f, .53f, .68f, 1f); Strength = .6f; FootStrength = .6f; frameSet = -1; }

    // Once per frame, from whoever draws first (PNPlaceableLookView.SetGlobals, PNGroundShadow); `force` sets them again in the same frame (a check that changed a setting).
    public static void SetGlobals(bool force = false)
    {
        if (!force && frameSet == Time.frameCount && Application.isPlaying) return;
        frameSet = Time.frameCount;
        Shader.SetGlobalVector(ShadeId, new Vector4(Direction.x, Direction.y, Enabled ? Strength : 0f, Enabled ? FootStrength : 0f));
        Shader.SetGlobalVector(TintId, Tint.linear);
    }
}
#endif
