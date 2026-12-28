Shader "PN/StarreaperWeapon"
{
    Properties { _VeinTex("Veins that light up on the black blade",2D)="black"{} _Tint("Tint",Color)=(1,1,1,1) _Specular("Soft specular",Range(0,1))=.16 _Night("Black with lit edges",Range(0,1))=0 _ChargeGlow("Charge glow",Float)=0 _HotGlow("Hot glow, where the vertex alpha is 1",Color)=(0,0,0,0) }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        struct A { float4 positionOS:POSITION;float3 normalOS:NORMAL;half4 color:COLOR;float2 uv:TEXCOORD0; };
        struct V { float4 positionCS:SV_POSITION;float3 positionWS:TEXCOORD0;float3 normalWS:TEXCOORD1;float2 at:TEXCOORD2;float across:TEXCOORD3;half4 color:COLOR; };
        sampler2D _VeinTex;
        CBUFFER_START(UnityPerMaterial)
        float4 _Tint,_HotGlow;float _Specular,_ChargeGlow,_Night;
        CBUFFER_END
        V vert(A i){V o;o.positionWS=TransformObjectToWorld(i.positionOS.xyz);o.positionCS=TransformWorldToHClip(o.positionWS);o.normalWS=TransformObjectToWorldNormal(i.normalOS);o.color=i.color;o.at=i.positionOS.xy;o.across=i.uv.x;return o;}
        half4 frag(V i):SV_Target
        {
            float3 n=normalize(i.normalWS),view=GetWorldSpaceNormalizeViewDir(i.positionWS);
            Light key=GetMainLight();float power=max(key.color.r,max(key.color.g,key.color.b));
            float3 l=dot(key.direction,key.direction)>.01&&power>.01?normalize(key.direction):normalize(float3(-.45,.7,-.65));
            float diffuse=saturate(dot(n,l)),spec=pow(saturate(dot(n,SafeNormalize(l+view))),36)*_Specular;
            // The scythe: black steel, violet only along its edges.
            float edge=i.across<-.5?.45*smoothstep(.57,.70,max(i.color.r,max(i.color.g,i.color.b))):saturate(1-smoothstep(.05,.22,i.across)+.75*smoothstep(.86,.98,i.across));i.color.rgb=lerp(i.color.rgb,i.color.rgb*float3(.12,.10,.17)+edge*float3(.30,.065,.66),_Night);
            // While it shines, veins run through the black: the body stays black, the light is in them and in the edges.
            float m=tex2D(_VeinTex,i.at*float2(2.6,3.4)+float2(.13,.41)).r;float vein=pow(saturate(1-abs(m*2-1)),5)*_Night*saturate(_ChargeGlow);
            float shade=.32+.72*diffuse;float rim=pow(1-abs(dot(n,view)),2);return half4(i.color.rgb*_Tint.rgb*shade+spec*float3(.85,.68,1)*lerp(1,.35,_Night)+_ChargeGlow*float3(.38,.065,.85)*(.35+rim*.65)*lerp(1,.06+1.5*edge,_Night)+vein*_ChargeGlow*float3(.52,.13,1.18)+_HotGlow.rgb*i.color.a*(.55+.45*shade),1);
        }
        ENDHLSL
        Pass { Name "Forward" Tags { "LightMode"="UniversalForward" } ZWrite On Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDHLSL
        }
        Pass { Name "TwoD" Tags { "LightMode"="Universal2D" } ZWrite On Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDHLSL
        }
    }
}
