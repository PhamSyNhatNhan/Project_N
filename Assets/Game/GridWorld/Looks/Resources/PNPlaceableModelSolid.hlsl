// EN: How the 3D models of placed things are made to sit beside drawn pictures (Docs/PlaceablePlan.md 10.31; PNPlaceableModelInk.Flatness, Tones, CreaseWidth; 0 = off). Evaluated every
//     frame from the real model, so a thing that turns or a camera that moves stays right.
//     _PNModelSolid.x: how much of the perspective INSIDE one thing is removed (1 = its parallel edges stay parallel; the distance between things keeps its perspective);
//     _PNModelSolid.y: strength of the flat face tones (top lightest, then the sides toward the light of PNDrawnShadows, then the sides away from it);
//     _PNModelSolid.z: width of the line where two faces meet, in reference pixels (drawn by the Ink pass).
// VI: Giúp mô hình 3D hợp với hình vẽ: bớt phối cảnh trong từng vật, bậc sáng phẳng theo mặt, nét ở nếp gấp. Bằng 0 là tắt.
#ifndef PN_PLACEABLE_MODEL_SOLID
#define PN_PLACEABLE_MODEL_SOLID
float4 _PNModelSolid;
float4 _PNShade;   // PNDrawnShadows: x, y = where a shadow goes per metre of height (world x, z)

// The clip position of a point of a thing whose foot is `origin` (world). The point is projected as if it stood nearer the foot's depth; its own depth stays in z, so hiding is unchanged.
// `keep` (0..1, per thing): how much of its perspective this thing keeps (its look's `perspective`); things joined end to end (a conveyor) keep it, or their joints open away from the middle of the screen.
float4 SolidClip(float3 world, float3 origin, float keep)
{
    float4 clip = TransformWorldToHClip(world);
    float amount = _PNModelSolid.x * (1 - keep);
    if (amount <= 0 || unity_OrthoParams.w > .5) return clip;
    float3 view = TransformWorldToView(world); float foot = TransformWorldToView(origin).z;
    if (foot > -.5 || view.z > -.3) return clip;   // too near the camera to flatten
    float z = lerp(view.z, foot, amount);
    float4 flat = mul(UNITY_MATRIX_P, float4(view.xy, z, 1));
    flat.z = clip.z / clip.w * flat.w;
    return flat;
}
// The eye depth the depth buffer holds at this fragment (a flattened thing's interpolated one is a few centimetres off).
float SolidEye(float4 positionCS, float eye) { return _PNModelSolid.x > 0 && unity_OrthoParams.w < .5 ? LinearEyeDepth(positionCS.z, _ZBufferParams) : eye; }

half3 SolidTone(float3 normal)
{
    if (_PNModelSolid.y <= 0) return 1;
    float lit = dot(normalize(normal), normalize(float3(-_PNShade.x, 1, -_PNShade.y)));
    // three flat steps; the steps are soft enough that a turning face slides from one to the next instead of flicking
    half3 tone = lerp(half3(.50, .50, .62), half3(.76, .75, .83), smoothstep(-.12, .12, lit));
    tone = lerp(tone, half3(1.04, 1.03, 1), smoothstep(.58, .74, lit));
    return lerp(1, tone, _PNModelSolid.y);
}
#endif
