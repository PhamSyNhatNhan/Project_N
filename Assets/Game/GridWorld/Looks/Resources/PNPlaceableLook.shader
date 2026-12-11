// The 2D pictures of placed things (Docs/PlaceablePlan.md 3.6-3.7, PL4). One quad per thing; the four corners of a quad share its anchor (POSITION, object space = the grid world's local metres)
// and carry their offset in the picture plane, so the shader stands the picture up toward the camera (the PNCameraFacing pitch, global _PNLookFacing), bobs it, and stands a thing on a top
// in its support's picture plane at the height of the top, just nearer the camera (so a cup sits on the drawn table top at every pitch). Alpha cut (no sorting, no second pass): the depth buffer orders things by
// where they really are, like a 3D game. A thing whose screen rectangle covers the followed character and that stands nearer the camera than it is cut by a dot grid (_PNLookFade*).
// _Flat (rugs): the picture lies on the ground, see-through, no depth write, sorting order just after the ground (-99), before the puppets.
// A custom shader, not VFX (the All In 1 default for VFX does not apply): it draws world things with depth.
Shader "PN/PlaceableLook"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
        _Cutoff ("Alpha cut", Range(0, 1)) = .5
        [Toggle(_PN_LOOK_FLAT)] _Flat ("Lies flat", Float) = 0
        _SrcBlend ("Src blend", Float) = 1
        _DstBlend ("Dst blend", Float) = 0
        _ZWrite ("Depth write", Float) = 1
        _Fringe ("Edge pass (1: only the smoothed edge, after the ground)", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite [_ZWrite]
        Blend [_SrcBlend] [_DstBlend]
        Pass
        {
            Name "Look"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _PN_LOOK_FLAT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            float _Cutoff;
            float _Fringe;
            CBUFFER_END
            // x = cos(pitch), y = sin(pitch), z = display time (seconds), w unused
            float4 _PNLookFacing;
            // the followed character's rectangle in normalized device coordinates (x0, y0, x1, y1)
            float4 _PNLookFade;
            // x = its distance along the view direction, y = 1 when fading is on
            float4 _PNLookFadeDepth;

            struct Attributes
            {
                float3 anchor : POSITION;      // the anchor (bottom centre of the picture) in the world's local metres
                float4 uv : TEXCOORD0;         // xy: atlas; z: height of the anchor above the ground under it (a thing on a top: the support's top plus its lift); w: 1 on a top
                float4 corner : TEXCOORD1;     // x, y: offset in the picture plane (metres); z: bob amplitude; w: bob period
                float4 extra : TEXCOORD2;      // x: bob phase 0..1; y: support picture depth - anchor depth (on a top); z: half width; w: height
            };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float fade : TEXCOORD1; float4 screen : TEXCOORD2; };

            Varyings vert(Attributes input)
            {
                Varyings o;
                float c = _PNLookFacing.x, s = _PNLookFacing.y;
                if (c == 0 && s == 0) c = 1;   // not set yet: stand straight up
                float3 anchor = TransformObjectToWorld(input.anchor);
                float bob = input.corner.w > 0 ? input.corner.z * sin(6.2831853 * (_PNLookFacing.z / input.corner.w + input.extra.x)) : 0;
                float3 forward = float3(0, -s, c);   // the view direction with no yaw (the paper-sprite look turns only with the pitch)
                #if defined(_PN_LOOK_FLAT)
                float3 position = anchor + float3(input.corner.x, .002, input.corner.y);
                float3 top = anchor + float3(input.extra.z, 0, input.extra.w);
                #else
                float3 up = float3(0, c, s);
                if (input.uv.w > .5)
                {
                    // On a top: stand in the support's picture plane at the height of its top (where the top is drawn in its picture, whatever the pitch), a little nearer the camera than it.
                    float3 support = float3(anchor.x, anchor.y - input.uv.z, anchor.z + input.extra.y);
                    anchor = support + up * input.uv.z - forward * .02;
                }
                anchor.y += bob;
                float3 position = anchor + float3(input.corner.x, 0, 0) + up * input.corner.y;
                float3 top = anchor + float3(input.extra.z, 0, 0) + up * input.extra.w;
                #endif
                o.positionCS = TransformWorldToHClip(position);
                o.uv = input.uv.xy;
                o.screen = ComputeScreenPos(o.positionCS);
                // Fade: the thing's rectangle on screen (its anchor's left foot to its top right) against the character's; only a thing nearer the camera than the character.
                o.fade = 0;
                if (_PNLookFadeDepth.y > .5)
                {
                    float4 a = TransformWorldToHClip(anchor - float3(input.extra.z, 0, 0));
                    float4 b = TransformWorldToHClip(top);
                    float2 p0 = a.xy / a.w, p1 = b.xy / b.w;
                    p0.y *= _ProjectionParams.x; p1.y *= _ProjectionParams.x;   // a flipped projection (drawing into a texture) turns y over; the character's rectangle is not flipped
                    float2 lo = min(p0, p1), hi = max(p0, p1);
                    float depth = -TransformWorldToView(anchor).z;   // distance along the camera's forward, as the C# side measures the character
                    bool overlaps = lo.x < _PNLookFade.z && hi.x > _PNLookFade.x && lo.y < _PNLookFade.w && hi.y > _PNLookFade.y;
                    if (overlaps && depth < _PNLookFadeDepth.x - .05) o.fade = 1;
                }
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 colour = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                #if defined(_PN_LOOK_FLAT)
                if (colour.a <= .01) discard;
                #else
                // a smoothed cut (PL4c2 follow-up): instead of a hard step at _Cutoff, the edge fades over about one screen pixel (the slope of the alpha on the screen). Two materials
                // on the same mesh: the core (soft = 1) is opaque and writes depth as before; the edge (0 < soft < 1) is drawn by the fringe material after the ground surface (which is in the
                // transparent queue), blended, without depth, so it mixes with the ground actually under it. Without it the cut traces the texels of a coarse picture in steps.
                float slope = max(fwidth(colour.a), 1e-4);
                float soft = saturate((colour.a - _Cutoff) / slope + .5);
                if (_Fringe > .5) { if (soft <= .02 || soft >= .98) discard; colour.a = soft; }
                else { clip(soft - .98); colour.a = 1; }
                #endif
                if (input.fade > .5)
                {
                    // a dot grid: every other pixel on a 2 x 2 checker (half the picture shows, the character shows through the rest)
                    float2 pixel = floor(input.screen.xy / input.screen.w * _ScreenParams.xy);
                    if (fmod(pixel.x + pixel.y, 2) < 1) discard;
                }
                return colour;
            }
            ENDHLSL
        }
    }
}
