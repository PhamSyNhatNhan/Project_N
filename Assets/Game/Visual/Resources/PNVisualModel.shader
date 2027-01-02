// A 3D body that moves (PNModelActor, Docs/Entity3DPlan.md 5.4), with the ink and the paper of the puppets worked out on the body itself (PNSolidInk.hlsl). Skinned mesh: TANGENT = the way each corner is pushed out for the contour (smoothed over
// split edges; Unity turns it with the bones, a UV it would not), UV1 = the place at rest in metres, COLOR = the paint of its material, its alpha the number of that material / 4 (glows are per material).
// The marks lie on the picture like a puppet's, held by one bone (_Anchor), so they go along with a hop. Depth: the whole body writes the depth of its FOOT, squeezed to a sliver so that it still covers itself: a flat puppet before it covers
// all of it, one behind it is covered by all of it (its true depth cut through puppets standing near). Stencil bit 128: shadows lying on the ground are drawn later and do not fall on the body.
// Two renderers, two lit passes (UniversalForward, Universal2D): without one of them the body is invisible there, and nothing says so.
Shader "PN/VisualModel"
{
    Properties
    {
        [NoScaleOffset] _MainTex("Picture over the paint",2D)="white" {}
        _Ink("Contour width, m",Float)=.0026 _Fade("Shown, 0 to 1",Float)=1 _Foot("Foot, world",Vector)=(0,0,0,0) _Anchor("What the marks lie with, world",Vector)=(0,0,0,0)
        _Size("Live size of the body",Float)=1 _Height("Standing height, m",Float)=1 _Flash("Toward white",Float)=0 _Grey("Without colour",Float)=0 _Dissolve("Gone, 0 to 1",Float)=0
        _PaperStrength("Paper grain",Float)=.025 _PaperScale("Paper fibre scale",Float)=3 _OutlineWidth("",Float)=.85 _OutlineColor("Ink",Color)=(.16,.12,.20,1) _SketchStrength("",Float)=.12 _DrawnAmount("",Float)=.7 _DryInk("",Float)=.35
        _HatchStrength("",Float)=.38 _HatchCoverage("",Float)=1 _PigmentStrength("",Float)=.135 _LineWobble("",Float)=.35 _LooseOutline("",Float)=.32 _DryFiber("",Float)=.12 _InkScale("",Float)=1
        [NoScaleOffset] _PNInkPatterns("Ink pattern pictures",2DArray)="" {}
        _HatchPattern("",Vector)=(0,.8,.6,30) _HatchShape("",Vector)=(.018,.12,3,1) _HatchColour("",Vector)=(0,0,0,0) _HatchCross("",Vector)=(0,0,0,0) _Pressure("",Float)=0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-20" "RenderPipeline"="UniversalPipeline" }
        ZWrite On Blend Off
        Stencil { Ref 128 WriteMask 128 Comp Always Pass Replace }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "PNSolidInkNumbers.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        CBUFFER_START(UnityPerMaterial)
        float _Ink, _Fade, _Size, _Height, _Flash, _Grey, _Dissolve; float4 _Foot, _Anchor; float4 _GlowSet[4], _GlowKey[4], _GlowColour[4], _GlowCore[4]; PN_SOLID_INK_NUMBERS
        CBUFFER_END
        #include "PNSolidInk.hlsl"
        struct A { float3 p:POSITION; float3 n:NORMAL; float4 t:TANGENT; float4 c:COLOR; float2 uv:TEXCOORD0; float3 rest:TEXCOORD1; };
        struct V { float4 p:SV_POSITION; float3 n:TEXCOORD0; float4 art:TEXCOORD1; float4 c:COLOR; float high:TEXCOORD2; };     // art: the place on the picture in metres of the body at its own size; high: 0 at the feet, 1 at the top, as it stands at rest
        float4 standing(float3 w) { float4 o = TransformWorldToHClip(w), f = TransformWorldToHClip(_Foot.xyz); float foot = f.z / f.w; o.z = (foot + (o.z / o.w - foot) * .04) * o.w; return o; }
        V body(A i) { V o; float3 w = TransformObjectToWorld(i.p); o.p = standing(w); o.n = TransformObjectToWorldNormal(i.n); o.c = i.c; o.art = float4((TransformWorldToView(w).xy - TransformWorldToView(_Anchor.xyz).xy) / _Size, i.uv); o.high = saturate(i.rest.y / _Height); return o; }
        V hull(A i)
        {
            V o = body(i); float3 w = TransformObjectToWorld(i.p), d = TransformObjectToWorldDir(i.t.xyz); float2 at = float2(i.rest.x + i.rest.z * .7, i.rest.y); float pixels = _ScreenParams.y * .5 * abs(UNITY_MATRIX_P[1][1]) / max(o.p.w, 1e-4);
            o.p = standing(w + d * max(_Ink * _Size * lerp(.45, 1.6, PNInkNoise(at * 130 + 5)), lerp(.6, 1.1, PNInkNoise(at * 100 + 21)) / pixels)); return o;      // a stroke that swells and thins, never thinner than a screen pixel or so
        }
        // What the puppets do to a body as a whole (PNVisualActor.shader), with the same numbers: a hit flash, no colour, breaking into pieces from the top down with a bright edge, lights on its paint.
        static const float3 DissolveEdge = float3(.74, .82, 1);
        float keep(V i)
        {
            if (_Dissolve <= 0) return 0; float2 xy = i.art.xy; float n = .55 * (PNInkNoise(xy * 26) * .7 + PNInkNoise(xy * 71 + 7) * .3), left = (1 - _Dissolve) - .45 * i.high;
            clip(left - n); return 1 - smoothstep(0, .07, left - n);
        }
        float3 whole(float3 rgb, float edge) { rgb = lerp(rgb, dot(rgb, float3(.299,.587,.114)).xxx, _Grey); rgb = lerp(rgb, 1, _Flash); return lerp(rgb, DissolveEdge, edge); }
        float3 light(float3 rgb, V i, float face)
        {
            int k = clamp((int)round(i.c.a * 4), 0, 3); float4 set = _GlowSet[k]; if (set.x <= 0) return rgb;
            float high = max(rgb.r, max(rgb.g, rgb.b)), takes = smoothstep(.006, .03, high);      // never the black ink
            if (set.w > .5) { float3 key = _GlowKey[k].rgb; takes *= 1 - smoothstep(set.z * .7, set.z * 1.3, distance(rgb / max(high, .001), key / max(max(key.r, max(key.g, key.b)), .001))); }
            return lerp(rgb, lerp(_GlowColour[k].rgb, _GlowCore[k].rgb, smoothstep(.40, .95, face)), takes * set.x);
        }
        half4 ink(V i) : SV_Target
        {
            PNSolidThin(i.p.xy, _Fade); float edge = keep(i); int k = clamp((int)round(i.c.a * 4), 0, 3); float3 rgb = PNSolidLine().rgb;
            rgb = lerp(rgb, lerp(_GlowColour[k].rgb, _GlowCore[k].rgb, .3), _GlowSet[k].y * _GlowSet[k].x * .8); return half4(whole(rgb, edge), 1);      // the light spills over the line around it
        }
        half4 paint(V i) : SV_Target
        {
            PNSolidThin(i.p.xy, _Fade); float edge = keep(i); float2 art = i.art.xy * ArtPerMetre, dx = ddx(art), dy = ddy(art);
            float3 rgb = PNSolidMarks(i.c.rgb * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.art.zw).rgb * PNSolidTone(i.n, PNSolidEdge(art), .02, .12), art, dx, dy).rgb;
            return half4(whole(light(rgb, i, abs(dot(normalize(i.n), UNITY_MATRIX_V[2].xyz))), edge), 1);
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
