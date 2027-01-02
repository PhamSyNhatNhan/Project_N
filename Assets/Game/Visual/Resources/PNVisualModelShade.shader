// The slanted shadow of a 3D body (PNModelActor): its moving mesh once more, laid on the ground from its feet and leaned by the light, as PN/VisualShade does for a puppet (same globals, same colour, same stencil bit: once per pixel, shared with every
// drawn shadow). _Right and _Up: the body's own axes (the way it leans); _Origin: where its feet throw their shadow; _Lay: metres along the ground for a metre of height (x, z).
Shader "Hidden/PN/VisualModelShade"
{
    Properties { _Strength("Strength multiplier",Float)=1 _Foot("",Vector)=(0,0,0,0) _Right("",Vector)=(1,0,0,0) _Up("",Vector)=(0,1,0,0) _Origin("",Vector)=(0,0,0,0) _Lay("",Vector)=(.42,.55,0,0) }
    SubShader
    {
        Tags { "Queue"="Transparent-1" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off Blend DstColor Zero
        Stencil { Ref 128 ReadMask 128 WriteMask 128 Comp NotEqual Pass Replace }
        Pass
        {
            Name "Shade" Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
            float _Strength; float4 _Foot, _Right, _Up, _Origin, _Lay;
            CBUFFER_END
            float4 _PNShade, _PNShadeTint;
            float4 vert(float3 p:POSITION) : SV_POSITION { float3 d = TransformObjectToWorld(p) - _Foot.xyz; float h = max(0, dot(d, _Up.xyz)); return TransformWorldToHClip(_Origin.xyz + _Right.xyz * dot(d, _Right.xyz) + float3(_Lay.x, 0, _Lay.y) * h); }
            half4 frag() : SV_Target { return half4(lerp(1, _PNShadeTint.rgb, _PNShade.z * _Strength), 1); }
            ENDHLSL
        }
    }
}
