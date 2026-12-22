Shader "Project_N/VFX/GuraWater"
{
    Properties
    {
        _Trail ("Namu water edge", 2D) = "white" {}
        _Caustics ("Namu water ridges", 2D) = "white" {}
        [HideInInspector] _SharkAlbedo ("Shark markings", 2D) = "white" {}
        [HideInInspector] _SharkFlowAge ("Shark flow age", Float) = 0
        [HideInInspector] _SharkFlowDirection ("Shark flow direction", Vector) = (0, 0, 1, 0)
        [HideInInspector] _SharkFlowAcross ("Shark right direction", Vector) = (1, 0, 0, 0)
        [HideInInspector] _SharkFlowOrigin ("Shark flow origin and inverse radius", Vector) = (0, 0, 0, 1)
        [HideInInspector] _Solid ("Use solid shading", Float) = 0
        [HideInInspector] _Opacity ("Opacity", Float) = 1
        [HideInInspector] _Waterline ("Clip below this world height", Float) = -10000
        [HideInInspector] _DepthWrite ("Write Depth", Float) = 0
        [HideInInspector] _WaterSkin ("Water body", Float) = 0
        [HideInInspector] _DepthOnly ("Depth only copy", Float) = 0
        [HideInInspector] _Fin ("A lone fin", Float) = 0
        [HideInInspector] _Form ("How much of the shark has dissolved into being", Float) = 1
        [HideInInspector] _Bent ("Body bent along a curve", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+20" "RenderType"="Transparent" }
        Cull Off
        ZWrite [_DepthWrite]
        Blend SrcAlpha OneMinusSrcAlpha

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_Trail);
        SAMPLER(sampler_Trail);
        TEXTURE2D(_Caustics);
        SAMPLER(sampler_Caustics);
        TEXTURE2D(_SharkAlbedo);
        SAMPLER(sampler_SharkAlbedo);

        CBUFFER_START(UnityPerMaterial)
        float _Solid;
        float _Opacity;
        float _Waterline;
        float _WaterSkin;
        float _DepthOnly;
        float _Fin;
        float _Form;
        float _Bent;
        float _SharkFlowAge;
        float4 _SharkFlowDirection;
        float4 _SharkFlowAcross;
        float4 _SharkFlowOrigin;
        CBUFFER_END

        // The bent water shark (PNGuraSharkBend): the curve of one draw, from its property block. The count is the same as in the C#.
        #define BEND_STATIONS 64
        float4 _BendAt[BEND_STATIONS];
        float4 _BendTurn[BEND_STATIONS];
        float4 _BendShape;      // where the first station lies behind the head, stations per metre, metres per model unit, how wide the jaws are
        float4 _BendAnchor;     // the model's point that stands on the curve at the head

        float3 Turned(float4 q, float3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

        float Spot(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
        float Blotch(float2 p)
        {
            float2 cell = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(Spot(cell), Spot(cell + float2(1, 0)), f.x), lerp(Spot(cell + float2(0, 1)), Spot(cell + float2(1, 1)), f.x), f.y);
        }

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;
            half4 color : COLOR;
            float3 normalOS : NORMAL;
            float3 opened : TEXCOORD1;
            float3 openedNormal : TEXCOORD2;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            half4 color : COLOR;
            half3 normalWS : TEXCOORD1;
            float y : TEXCOORD2;
            float3 positionWS : TEXCOORD3;
        };

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.uv = input.uv;
            output.color = input.color;
            if (_Bent > .5)
            {
                // Every vertex goes to the curve at its own distance behind the head.
                float3 p = input.positionOS.xyz + input.opened * _BendShape.w;
                float3 n = input.normalOS + input.openedNormal * _BendShape.w;
                float station = clamp(((_BendAnchor.z - p.z) * _BendShape.z - _BendShape.x) * _BendShape.y, 0.0, BEND_STATIONS - 1.001);
                int i = (int)station;
                float f = station - i;
                float4 q = normalize(lerp(_BendTurn[i], _BendTurn[i + 1], f));
                output.positionWS = lerp(_BendAt[i].xyz, _BendAt[i + 1].xyz, f)
                    + Turned(q, float3(1, 0, 0)) * ((p.x - _BendAnchor.x) * _BendShape.z) + Turned(q, float3(0, 1, 0)) * ((p.y - _BendAnchor.y) * _BendShape.z);
                output.normalWS = normalize(Turned(q, n));
                output.positionCS = TransformWorldToHClip(output.positionWS);
            }
            else
            {
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            }
            // A body of water has no still outline: swells run down the water shark.
            if (_WaterSkin > 1.5)
            {
                float3 p = output.positionWS;
                float swell = sin(p.y * 9.0 + _SharkFlowAge * 17.0 + p.x * 5.0) * .62 + sin(p.y * 19.0 + _SharkFlowAge * 23.0 - p.z * 13.0) * .38;
                output.positionWS += output.normalWS * swell * .042;
                output.positionCS = TransformWorldToHClip(output.positionWS);
            }
            output.y = output.positionWS.y;
            return output;
        }

        half4 Frag(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
        {
            if (_Solid > .5)
            {
                clip(input.y - _Waterline);
                half3 normal = normalize(input.normalWS);
                half light = .48 + .52 * abs(dot(normal, normalize(half3(.36, .84, -.40))));
                // The water shark: one see-through skin, the nearest one only (a depth copy is drawn first), so nothing inside it shows.
                if (_WaterSkin > 1.5)
                {
                    // A shark still forming dissolves into being in many places at once; the edge of what is made is foam.
                    float made = 1.0;
                    if (_Form < .999)
                    {
                        // Soft round patches (value noise): pools of water growing together, not cracks.
                        float grain = Blotch(input.uv * 9.0 + float2(_SharkFlowAge * .25, 0.0)) * .68
                            + Blotch(input.uv * 23.0 + float2(0.0, _SharkFlowAge * .6)) * .32;
                        made = _Form * 1.12 - saturate((grain - .2) * 1.65) - .02;
                        clip(made);
                    }
                    if (_DepthOnly > .5) return half4(0, 0, 0, 0);
                    float rise = input.y - _Waterline;
                    half foam = 1.0 - smoothstep(.02, .20, rise * (1.0 + _Fin * 4.0));
                    half3 mouth = half3(.004, .040, .15);
                    // The dark of the inside shows only through the open mouth (by the head) or the cut at the water. Elsewhere a back face is a thin
                    // fin seen from behind: it is shaded like the rest, or it would read as a hole in the body.
                    if (IS_FRONT_VFACE(face, 1.0, -1.0) < 0 && _Fin < .5)
                    {
                        float3 from = (input.positionWS - _SharkFlowOrigin.xyz) * _SharkFlowOrigin.w;
                        if (dot(from, from) < 2.4 || foam > 0.0) return half4(lerp(mouth, half3(.62, .96, 1.0), foam), .93);
                        normal = -normal;
                    }
                    half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                    half fresnel = 1.0 - saturate(abs(dot(normal, view)));
                    float3 local = (input.positionWS - _SharkFlowOrigin.xyz) * _SharkFlowOrigin.w;
                    float along = dot(local, _SharkFlowDirection.xyz);
                    float across = dot(local, _SharkFlowAcross.xyz);
                    float side = dot(local, cross(_SharkFlowDirection.xyz, _SharkFlowAcross.xyz));
                    // Water pouring off the body: streams stretched along it, running from the nose down.
                    float2 flow = float2(along * .52 + _SharkFlowAge * 1.55, across * 1.05 + side * .62);
                    half warp = SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, flow * .55).g - .45;
                    half lines = smoothstep(.30, .68, SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, flow * .74 + warp * .30).b);
                    half fine = smoothstep(.42, .80, SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics,
                        flow * 1.9 + float2(_SharkFlowAge * .9, .31) - warp * .2).b);
                    half3 marking = SAMPLE_TEXTURE2D(_SharkAlbedo, sampler_SharkAlbedo, input.uv).rgb;
                    half luminance = dot(marking, half3(.299,.587,.114));
                    half belly = smoothstep(.04, .42, luminance);
                    half lit = saturate(dot(normal, normalize(half3(-.31,.82,-.47))));
                    half3 body = lerp(half3(.004, .115, .40), half3(.015, .39, .72), saturate(lit * .75 + along * .18 + warp));
                    body = lerp(body, half3(.20, .72, .92), belly * .62);
                    body = lerp(body, half3(.50, .93, 1.0), saturate(lines * .85 + fine * .34));
                    half glint = pow(saturate(dot(normal, normalize(normalize(half3(-.31,.82,-.47)) + view))), 38.0);
                    half edge = smoothstep(.48, .78, fresnel + warp * .45);
                    body = lerp(body, half3(.62, .97, 1.0), smoothstep(.18, .62, fresnel) * .55);
                    body = lerp(body, half3(.95, 1.0, 1.0), saturate(edge + glint));
                    body = lerp(body, lerp(half3(.06, .55, .92), half3(.62, .96, 1.0), saturate(lines + fine * .5 + rise * 1.6)), _Fin * .62);
                    half alpha = saturate(.80 + belly * .06 + lines * .26 + edge + glint + smoothstep(.2, .7, fresnel) * .2);
                    // Mouth, gums and teeth have their own places in the atlas; the eye is a light in the water.
                    // float, not half: with half the compiler fails on the product of these step() masks for Android, and the shader is lost there.
                    float cavity = 1.0 - step(1.0, length((input.uv - float2(.654, .264)) / float2(.066, .100)));
                    float mouthPart = step(.900, input.uv.x) * step(input.uv.x, .960) * step(.936, input.uv.y);
                    float tooth = mouthPart * step(.36, luminance) * step(marking.r - marking.g, .12);
                    float inside = saturate(cavity + mouthPart) * (1.0 - _Fin);
                    body = lerp(body, mouth, inside);
                    body = lerp(body, half3(.94, 1.0, 1.0), tooth);
                    alpha = lerp(alpha, .94, inside);
                    alpha = lerp(alpha, 1.0, tooth);
                    float eye = length((input.uv - float2(.896, .654)) / float2(.0060, .0092));
                    half socket = 1.0 - smoothstep(1.35, 1.9, eye);
                    half shine = 1.0 - smoothstep(.75, 1.0, eye);
                    body = lerp(body, mouth, socket);
                    body = lerp(body, half3(.86, 1.0, 1.0), shine);
                    alpha = lerp(alpha, 1.0, socket);
                    body = lerp(body, half3(.88, 1.0, 1.0), saturate(foam + step(.74, warp + .45) * (1.0 - smoothstep(.1, .55, rise * (1.0 + _Fin * 4.0)))));
                    alpha = saturate(alpha + foam);
                    half front = _Form < .999 ? 1.0 - smoothstep(.0, .075, made) : 0.0;
                    body = lerp(body, half3(.62, .97, 1.0), front);
                    alpha = saturate(alpha + front * .6);
                    return half4(body, _Opacity * alpha);
                }
                if (_WaterSkin > .5)
                {
                    clip(IS_FRONT_VFACE(face, 1.0, -1.0));
                    half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                    half rim = pow(1.0 - saturate(abs(dot(normal, view))), 2.2);
                    half pattern = SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, input.positionWS.xz * .76 + input.y * float2(.29,-.19)).g;
                    half detail = smoothstep(.30,.78,pattern) * .27;
                    half clarity = saturate(input.color.a);
                    half3 skin = lerp(input.color.rgb * (.76 + light * .32), half3(.40,.89,.98), (rim * .48 + detail) * (1.1 - clarity * .52));
                    return half4(skin, _Opacity * saturate(clarity * (.79 + rim * .25)));
                }
                return half4(input.color.rgb * light, _Opacity);
            }
            if (input.uv.y > 1.5) return input.color;
            half4 mask = SAMPLE_TEXTURE2D(_Trail,sampler_Trail, float2(input.uv.x, lerp(.22, .82, input.uv.y)));
            half3 ridges = SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, input.uv * float2(1.87, .94)).rgb;
            half foam = saturate(.12 + ridges.b * .34 + smoothstep(.60, .94, input.uv.y) * .46);
            half coverage = lerp(.30, 1.0, mask.a * mask.r) * lerp(.71, 1, ridges.g);
            return half4(lerp(input.color.rgb * .85, half3(.73, .97, 1), foam * .78), input.color.a * coverage);
        }
        ENDHLSL

        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode"="Universal2D" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
    }
}
