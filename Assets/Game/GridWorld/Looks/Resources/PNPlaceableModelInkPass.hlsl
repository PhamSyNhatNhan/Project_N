// EN: The fragment of the "Ink" and "InkRim" passes of Hidden/PN/PlaceableModelInk (PL4c2 B): the 2D ink bake (PNInkCore.hlsl) run per screen pixel over the coarse picture of the models.
//     Included by both passes; PN_INK_RIM selects the smoothed-rim pass.
// VI: Phần tô của hai lượt mực mô hình (khối đặc và mép mịn).
#ifndef PN_PLACEABLE_MODEL_INK_PASS
#define PN_PLACEABLE_MODEL_INK_PASS
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
TEXTURE2D(_PNModelPicture); SAMPLER(sampler_linear_clamp);
TEXTURE2D_FLOAT(_PNModelPictureOwner);
float4 _PNInkTable[128];          // per ink i: rows 4i..4i+3 = (paper, paperScale, outline, sketch), (drawn, dryInk, hatch, hatchCoverage), (pigment, wobble, loose, dryFiber), (ink rgb, scale)
float _PNModelInkPixels;          // screen pixels per reference pixel at eye depth 1
float _PNInkReferenceScale;       // art pixels per screen pixel at the reference zoom (PNInkBake.ReferenceScale)
float4 PNInkSample(float2 uv)
{
    float4 c = SAMPLE_TEXTURE2D_LOD(_PNModelPicture, sampler_linear_clamp, uv, 0);
    c.a *= step(0, uv.x) * step(0, uv.y) * step(uv.x, 1) * step(uv.y, 1);
    return c;
}
#include "../../../Visual/Resources/PNInkCore.hlsl"
// the device depth of an eye depth (inverse of LinearEyeDepth; orthographic: linear between the planes)
float DeviceDepth(float eye)
{
    if (unity_OrthoParams.w > .5)
    {
        float linear01 = saturate((eye - _ProjectionParams.y) / (_ProjectionParams.z - _ProjectionParams.y));
        #if UNITY_REVERSED_Z
        return 1 - linear01;
        #else
        return linear01;
        #endif
    }
    return (1 / eye - _ZBufferParams.w) / _ZBufferParams.z;
}
#ifdef PN_INK_RIM
half4 frag(Varyings input) : SV_Target
{
    float outDepth = 0;
#else
half4 frag(Varyings input, out float outDepth : SV_Depth) : SV_Target
{
    outDepth = 0;
#endif
    float2 uv = input.texcoord;
    float4 owner = LOAD_TEXTURE2D(_PNModelPictureOwner, min(int2(uv * _PNModelPictureSize.xy), int2(_PNModelPictureSize.xy) - 1));
    int code = (int)round(owner.w);
    int ink = code >> 1; bool faded = (code & 1) != 0;
    if (ink <= 0 || ink >= 32) discard;
    float depth = max(owner.z, .01);
    int2 pixel = int2(uv * _PNModelMaskSize.xy);
    float scene = LinearEyeDepth(LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r, _ZBufferParams);
    // something stands in front (a picture, a wall): hidden. Outside the owner's own silhouette (its drawn band) the ground just in front of the thing's foot is nearer than the
    // thing by a few centimetres; the band is drawn over it there, as a picture's drawn edge runs along its foot too (BandReach metres of slack)
    float4 here = LOAD_TEXTURE2D(_PNModelMaskA, pixel); half4 hereInk = LOAD_TEXTURE2D(_PNModelMaskC, pixel);
    bool ownPixel = here.x > .5 && hereInk.x > .5 && abs(here.y - owner.z) < .05;
    const float BandReach = .3;
    if (scene < depth - (ownPixel ? .05 : BandReach)) discard;
    if (faded && fmod(pixel.x + pixel.y, 2) < 1) discard;   // the pictures' dot grid
    float4 r0 = _PNInkTable[ink * 4], r1 = _PNInkTable[ink * 4 + 1], r2 = _PNInkTable[ink * 4 + 2], r3 = _PNInkTable[ink * 4 + 3];
    // the art coordinate: exact where an inked model covers this pixel, else interpolated between the picture texels of the same owner
    float2 art;
    if (ownPixel) art = here.zw;   // the owner itself covers this pixel (not a band over a farther model)
    else
    {
        float2 t = uv * _PNModelPictureSize.xy - .5; int2 t0 = int2(floor(t)); float2 f = t - t0;
        float2 sum = 0; float weight = 0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            int2 o = int2(k & 1, k >> 1);
            float4 n = LOAD_TEXTURE2D(_PNModelPictureOwner, clamp(t0 + o, 0, int2(_PNModelPictureSize.xy) - 1));
            if (abs(n.w - owner.w) > .5 || abs(n.z - owner.z) > .5) continue;
            float w = (o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y) + 1e-4;
            sum += n.xy * w; weight += w;
        }
        art = weight > 0 ? sum / weight : owner.xy;
    }
    PNInkParams p;
    p.Paper = r0.x; p.PaperScale = r0.y; p.Outline = r0.z; p.Sketch = r0.w;
    p.Drawn = r1.x; p.DryInk = r1.y; p.Hatch = r1.z; p.HatchCoverage = r1.w;
    p.Pigment = r2.x; p.Wobble = r2.y; p.Loose = r2.z; p.DryFiber = r2.w;
    p.AaScale = .75; p.OutlineColor = float4(r3.rgb, 1);
    float pixelsPerReference = _PNModelInkPixels / depth;                    // screen pixels per reference pixel at this depth
    float2 dx = float2(pixelsPerReference * r3.w / _PNModelMaskSize.x, 0), dy = float2(0, pixelsPerReference * r3.w / _PNModelMaskSize.y);
    float footprint = _PNInkReferenceScale / pixelsPerReference;             // art pixels per screen pixel (6.17 at the reference zoom)
    float4 marked = PNInkShade(uv, dx, dy, art, footprint, _PNModelPictureSize.zw * 10, p);
    // drawn like a picture: cut at .5, smoothed over one screen pixel
    float slope = max(fwidth(marked.a), 1e-4);
    float alpha = saturate((marked.a - .5) / slope + .5);
    // two passes. Before the transparents: the solid part of the model's own silhouette, writing its depth. After the transparents (over the ground surface, which is drawn
    // in the Transparent queue without depth and a little above the ground's depth, so it would cover anything drawn earlier): the drawn band outside the silhouette and the
    // smoothed rim, blended, writing no depth (a rim with depth leaves a light line)
    #ifdef PN_INK_RIM
    if (alpha <= .02 || (ownPixel && alpha >= .99)) discard;
    return half4(marked.rgb * alpha, alpha);
    #else
    if (!ownPixel || alpha < .99) discard;
    outDepth = DeviceDepth(depth);
    return half4(marked.rgb, 1);
    #endif
}
#endif
