// A solid thing a puppet wears (PNVisualWornView), with the ink and the paper of its wearer: the marks are the puppets' own (PNInkCore.hlsl, the numbers of the wearer's ink, PNInkBake.ApplyLive), lying on each piece in its own metres.
// Two tones of flat paint, the light one with a painted highlight; the contour is a dark hull pushed out of the same mesh (UV1 = the way each corner is pushed), as uneven as the hand. UV2 = radius of a plain disc in metres (0 = none), half the width of the piece in metres.
// From afar a ring or a hand is thinner than a pixel and would break into dots: its paint is then kept about a pixel and a half wide, a little uneven, and the ink lies round that.
// Drawn just before the puppets, with depth: its own pieces cover each other and a puppet in front covers it. `_Fade` below 1 thins it out in dots.
Shader "PN/VisualWorn"
{
    Properties
    {
        _Ink("Contour width, m",Float)=.0017 _Fade("Shown, 0 to 1",Float)=1
        _PaperStrength("Paper grain",Float)=.025 _PaperScale("Paper fibre scale",Float)=3 _OutlineWidth("",Float)=.85 _OutlineColor("Ink",Color)=(.16,.12,.20,1) _SketchStrength("",Float)=.12 _DrawnAmount("",Float)=.7 _DryInk("",Float)=.35
        _HatchStrength("",Float)=.38 _HatchCoverage("",Float)=1 _PigmentStrength("",Float)=.135 _LineWobble("",Float)=.35 _LooseOutline("",Float)=.32 _DryFiber("",Float)=.12 _InkScale("",Float)=1
        [NoScaleOffset] _PNInkPatterns("Ink pattern pictures",2DArray)="" {}
        _HatchPattern("",Vector)=(0,.8,.6,30) _HatchShape("",Vector)=(.018,.12,3,1) _HatchColour("",Vector)=(0,0,0,0) _HatchCross("",Vector)=(0,0,0,0) _Pressure("",Float)=0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-20" "RenderPipeline"="UniversalPipeline" }
        ZWrite On Blend Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "PNSolidInkNumbers.hlsl"
        CBUFFER_START(UnityPerMaterial)
        float _Ink, _Fade; PN_SOLID_INK_NUMBERS
        CBUFFER_END
        #include "PNSolidInk.hlsl"
        struct A { float3 p:POSITION; float3 n:NORMAL; float4 c:COLOR; float3 o:TEXCOORD1; float2 d:TEXCOORD2; };
        struct V { float4 p:SV_POSITION; float3 n:TEXCOORD0; float4 l:TEXCOORD1; float4 c:COLOR; };
        // the hand that led the line: every piece strays by a millimetre or two of the thing, a ring is no longer a perfect circle
        float3 led(float3 p) { float2 a = p.xy * 21; return p + float3(PNInkNoise(a + 3) - .5, PNInkNoise(a + 47) - .5, 0) * .0062; }
        float metre(float3 p) { return _ScreenParams.y * .5 * abs(UNITY_MATRIX_P[1][1]) / max(TransformObjectToHClip(p).w, 1e-4) * length(UNITY_MATRIX_M._m00_m10_m20); }      // pixels in a metre here
        float grown(A i, float pixels) { return max(0, lerp(.55, .95, PNInkNoise(i.p.xy * 34 + 9)) / pixels - i.d.y); }                                                         // how much a thin piece is widened
        V body(A i) { V o; o.l = float4(i.p, i.d.x); o.p = TransformObjectToHClip(led(i.p) + i.o * grown(i, metre(i.p))); o.n = TransformObjectToWorldNormal(i.n); o.c = i.c; return o; }
        V hull(A i)
        {
            V o = body(i); float pixels = metre(i.p), stroke = _Ink * lerp(.55, 1.55, PNInkNoise(i.p.xy * ArtPerMetre / 40 + 5));
            o.p = TransformObjectToHClip(led(i.p) + i.o * (grown(i, pixels) + max(stroke, lerp(.55, 1.05, PNInkNoise(i.p.xy * 27 + 21)) / pixels))); return o;
        }
        half4 ink(V i) : SV_Target { PNSolidThin(i.p.xy, _Fade); return PNSolidLine(); }
        half4 paint(V i) : SV_Target
        {
            PNSolidThin(i.p.xy, _Fade);
            float2 art = i.l.xy * ArtPerMetre, dx = ddx(art), dy = ddy(art); float edge = PNSolidEdge(art);
            // the brush: where the light tone ends and where the highlight lies has the ragged border of a stroke, not a smooth ramp
            float2 d = normalize(i.l.xy + 1e-5); float sheen = i.l.w > 0 ? .5 + .5*i.l.y/i.l.w + .25*i.l.x/i.l.w : pow(abs(dot(d, normalize(float2(-.62,.78)))), 3);
            return PNSolidMarks(i.c.rgb * PNSolidTone(i.n, edge, .12, .20) * lerp(.74, 1.04, smoothstep(.44,.56,sheen + edge*.34)), art, dx, dy);
        }
        ENDHLSL
        Pass { Name "Ink" Tags { "LightMode"="SRPDefaultUnlit" } Cull Front
            HLSLPROGRAM
            #pragma vertex hull
            #pragma fragment ink
            ENDHLSL }
        Pass { Name "Forward" Tags { "LightMode"="UniversalForward" } Cull Back
            HLSLPROGRAM
            #pragma vertex body
            #pragma fragment paint
            ENDHLSL }
        Pass { Name "Flat renderer" Tags { "LightMode"="Universal2D" } Cull Back
            HLSLPROGRAM
            #pragma vertex body
            #pragma fragment paint
            ENDHLSL }
    }
}
