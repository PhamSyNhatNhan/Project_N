// MEASUREMENT ONLY (Docs/PlaceablePlan.md 3.7, PL4): the GPU-instancing way of drawing placeable pictures, to compare with the chunk meshes of PN/PlaceableLook. Same picture math (stand up to the
// pitch, bob, alpha cut), per-instance data instead of per-vertex: a unit quad mesh (uv 0..1) and four vectors per instance. Not used by the game.
Shader "Hidden/PN/PlaceableLookInstancedProbe"
{
    Properties { _Cutoff ("Alpha cut", Range(0, 1)) = .5 }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite On
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/Game/GridWorld/Looks/Resources/PNPlaceablePages.hlsl"
            CBUFFER_START(UnityPerMaterial) float _Cutoff; CBUFFER_END
            float4 _PNLookFacing;
            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Anchor)   // xyz anchor, w phase
                UNITY_DEFINE_INSTANCED_PROP(float4, _Rect)     // the picture's only tile: its number, its width and height in baked pixels, 1 = mirrored
                UNITY_DEFINE_INSTANCED_PROP(float4, _Size)     // width, height, bob amplitude, bob period
            UNITY_INSTANCING_BUFFER_END(Props)
            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 uv : TEXCOORD0; };
            Varyings vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float4 anchor = UNITY_ACCESS_INSTANCED_PROP(Props, _Anchor), rect = UNITY_ACCESS_INSTANCED_PROP(Props, _Rect), size = UNITY_ACCESS_INSTANCED_PROP(Props, _Size);
                float c = _PNLookFacing.x, s = _PNLookFacing.y; if (c == 0 && s == 0) c = 1;
                float bob = size.w > 0 ? size.z * sin(6.2831853 * (_PNLookFacing.z / size.w + anchor.w)) : 0;
                float3 position = anchor.xyz + float3((input.uv.x - .5) * size.x, bob, 0) + float3(0, c, s) * input.uv.y * size.y;
                Varyings o; o.positionCS = TransformWorldToHClip(position); if (!PlaceableTile(rect.x, float2(rect.w > .5 ? 1 - input.uv.x : input.uv.x, input.uv.y) * rect.yz, o.uv)) o.positionCS = float4(2, 2, 2, 1); return o;
            }
            half4 frag(Varyings input) : SV_Target { half4 c = PlaceablePixel(input.uv); clip(c.a - _Cutoff); c.a = 1; return c; }
            ENDHLSL
        }
    }
}
