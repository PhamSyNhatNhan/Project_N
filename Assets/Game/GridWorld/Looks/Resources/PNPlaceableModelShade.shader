// The drawn shadows of the 3D models of placed things (Docs/PlaceablePlan.md 10.12, PNDrawnShadows; the pictures' own are PN/PlaceableLook _Shade 1 and 2). Drawn instanced by PNPlaceableModelView
// with the same matrices and _Bob as the models, after the ground surface, multiplying the colour toward _PNShadeTint, no depth write:
//   _Mode 1: the model flattened onto the plane of its ground (_ShadeAt.x, world y), each point moved along _PNShade.xy by its height (a planar shadow); stencil bit: once per pixel;
//   _Mode 2: the foot patch, a quad (object x, z in -1..1) placed by its own matrix over the footprint; soft ellipse, fades with the thing's lift (_ShadeAt.z).
// _ShadeAt: x = ground height, y = slanted shadow multiplier, z = lift, w = foot patch multiplier (the look's `shadow`; 0 = none, also on a top or hanging). A custom shader, not VFX.
Shader "Hidden/PN/PlaceableModelShade"
{
    Properties
    {
        _Mode ("1 slanted shadow, 2 foot patch", Float) = 1
        _StencilRef ("Stencil bit", Float) = 0
        _StencilComp ("Stencil compare", Float) = 8
        _StencilPass ("Stencil pass", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent-1" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off
        Blend DstColor Zero
        Stencil { Ref [_StencilRef] ReadMask [_StencilRef] WriteMask [_StencilRef] Comp [_StencilComp] Pass [_StencilPass] }
        Pass
        {
            Name "Shade"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "PNPlaceableModelSolid.hlsl"
            CBUFFER_START(UnityPerMaterial)
            float _Mode;
            CBUFFER_END
            UNITY_INSTANCING_BUFFER_START(PerThing)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Bob)
                UNITY_DEFINE_INSTANCED_PROP(float4, _ShadeAt)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Thing)
            UNITY_INSTANCING_BUFFER_END(PerThing)
            float4 _PNLookFacing;   // z = display time
            float4 _ShadeBottom;    // the model's bottom centre (object space)
            float4 _PNShadeTint;

            struct Attributes { float3 position : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 shade : TEXCOORD0; };

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0; UNITY_SETUP_INSTANCE_ID(input);
                float4 at = UNITY_ACCESS_INSTANCED_PROP(PerThing, _ShadeAt);
                float4 bob = UNITY_ACCESS_INSTANCED_PROP(PerThing, _Bob);
                float lift = at.z + (bob.y > 0 ? bob.x * sin(6.2831853 * (_PNLookFacing.z / bob.y + bob.z)) : 0);
                float3 world = TransformObjectToWorld(input.position);
                if (_Mode < 1.5)
                {
                    if (bob.y > 0) world.y += lift - at.z;
                    float height = max(0, world.y - at.x);
                    world = float3(world.x + _PNShade.x * height, at.x + .02, world.z + _PNShade.y * height);
                    o.shade = float3(0, 0, _PNShade.z * at.y);
                }
                else
                {
                    o.shade = float3(input.position.xz, _PNShade.w * at.w / (1 + max(0, lift) * 2.5));
                }
                o.positionCS = o.shade.z <= 0 ? float4(2, 2, 2, 1) : (_Mode < 1.5 ? SolidClip(world, TransformObjectToWorld(_ShadeBottom.xyz), UNITY_ACCESS_INSTANCED_PROP(PerThing, _Thing).y) : TransformWorldToHClip(world));   // none: outside the clip box
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float amount = input.shade.z;
                if (_Mode > 1.5) amount *= 1 - smoothstep(.35, 1, length(input.shade.xy));
                if (amount <= .004) discard;
                return half4(lerp(1, _PNShadeTint.rgb, amount), 1);
            }
            ENDHLSL
        }
    }
}
