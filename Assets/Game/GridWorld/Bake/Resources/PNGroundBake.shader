// The ground bake (Docs/GroundSurfacePlan.md 5.1-5.5, GS4 draft): builds the picture of one chunk (plus a border of ground cells) layer by layer, GPU to GPU. A custom shader, not VFX: All In 1 cannot
// compose per-chunk polygon masks (the VFX default rule does not apply). Driven by PNGroundBaker; the ink of a layer is Hidden/PN/VisualInkBake (PNInkBake.BakeInto), run between passes 2 and 3.
//   0 Mask       the material's polygons of one layer index, as triangles in canvas space (GL.LoadOrtho), value 1.
//   1 Blur       one direction of a separable gaussian over the mask (_Sigma texels).
//   2 Layer      the edge from the blurred mask (an approximate signed distance: sigma * inverse normal CDF of the blur), moved by overlap and world noise, softened; the surface blend
//                (exponential race of world noise fields by weight, softmax by surfaceBlend, pins), surfaces tiled in world space, slow colour variation, tint. Straight colour + coverage.
//   3 Composite  the paper shadow of the layer (offset, blurred alpha) darkens what is under it, then the layer goes over (straight alpha).
//   4 Drawn      (GS6) hand-drawn art from _Art on quads in canvas space (frames, edge strips, corners), times the vertex alpha, premultiplied over what is in the target.
//   5 Over       (GS6) the premultiplied drawn art (_Drawn) over a straight layer (_MainTex), straight result.
Shader "Hidden/PN/GroundBake"
{
    Properties
    {
        _MainTex ("Input", 2D) = "black" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // 0 Mask
        Pass
        {
            Blend One One
            BlendOp Max
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            float4 frag() : SV_Target { return float4(1, 1, 1, 1); }
            ENDCG
        }

        // 1 Blur (one direction)
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "../../../Visual/Resources/PNBakeVertex.hlsl"
            sampler2D _MainTex; float4 _MainTex_TexelSize;
            float2 _Direction; float _Sigma;
            float4 frag(PNBakeVarying i) : SV_Target
            {
                if (_Sigma < .01) return tex2Dlod(_MainTex, float4(i.uv, 0, 0));
                const int taps = 24;
                float reach = 3 * _Sigma, sum = 0, total = 0;
                for (int k = -taps; k <= taps; k++)
                {
                    float x = reach * k / taps, w = exp(-.5 * x * x / (_Sigma * _Sigma));
                    sum += tex2Dlod(_MainTex, float4(i.uv + _Direction * _MainTex_TexelSize.xy * x, 0, 0)).r * w; total += w;
                }
                float v = min(sum / total, 1);
                return float4(v, v, v, 1);
            }
            ENDCG
        }

        // 2 Layer
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment frag
            #pragma target 3.5
            #pragma require 2darray
            #include "UnityCG.cginc"
            #include "../../../Visual/Resources/PNBakeVertex.hlsl"
            sampler2D _MainTex; float4 _MainTex_TexelSize;
            UNITY_DECLARE_TEX2DARRAY(_Surfaces);
            sampler2D _Pins; float4 _Pins_TexelSize;
            float _Sigma, _Px, _Overlap, _Noise, _NoiseScale, _Soften, _Patch, _Blend, _Seed, _SurfaceCount, _Tile, _Variation;
            float4 _Canvas;          // origin x, z (m), size x, z (m)
            float4 _PinsCanvas;      // pins origin x, z (m), ground cell size (m), unused
            float _Weights[8];
            float4 _Tint;

            float hash(float2 p, float seed) { p = frac(p * float2(.1031, .1030) + seed * .0973); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x); }
            float vnoise(float2 p, float seed)
            {
                float2 c = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
                return lerp(lerp(hash(c, seed), hash(c + float2(1, 0), seed), f.x), lerp(hash(c + float2(0, 1), seed), hash(c + 1, seed), f.x), f.y);
            }
            float fbm(float2 p, float seed) { return vnoise(p, seed) * .55 + vnoise(p * 2.03 + 17.1, seed + 1) * .3 + vnoise(p * 4.07 + 41.7, seed + 2) * .15; }
            // Inverse error function (M. Giles, single precision).
            float erfinv(float x)
            {
                float w = -log((1 - x) * (1 + x)), p;
                if (w < 5)
                {
                    w -= 2.5; p = 2.81022636e-08; p = 3.43273939e-07 + p * w; p = -3.5233877e-06 + p * w; p = -4.39150654e-06 + p * w; p = 0.00021858087 + p * w;
                    p = -0.00125372503 + p * w; p = -0.00417768164 + p * w; p = 0.246640727 + p * w; p = 1.50140941 + p * w;
                }
                else
                {
                    w = sqrt(w) - 3; p = -0.000200214257; p = 0.000100950558 + p * w; p = 0.00134934322 + p * w; p = -0.00367342844 + p * w; p = 0.00573950773 + p * w;
                    p = -0.0076224613 + p * w; p = 0.00943887047 + p * w; p = 1.00167406 + p * w; p = 2.83297682 + p * w;
                }
                return p * x;
            }
            // How much ground cells pinned to surface i pull this point (bilinear between the four nearest cell centres).
            float pinPull(float2 world, int i)
            {
                float2 cell = (world - _PinsCanvas.xy) / _PinsCanvas.z - .5, c0 = floor(cell), f = cell - c0;
                float pull = 0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float2 o = float2(k & 1, k >> 1);
                    float v = tex2Dlod(_Pins, float4((c0 + o + .5) * _Pins_TexelSize.xy, 0, 0)).r * 255;
                    float w = (o.x > 0 ? f.x : 1 - f.x) * (o.y > 0 ? f.y : 1 - f.y);
                    pull += abs(v - (i + 1)) < .5 ? w : 0;
                }
                return pull;
            }
            float4 frag(PNBakeVarying input) : SV_Target
            {
                float2 uv = input.uv;
                float2 world = _Canvas.xy + uv * _Canvas.zw;
                float2 tileUv = world / _Tile, tileDx = ddx(tileUv), tileDy = ddy(tileUv);   // before any branch or loop
                float b = tex2Dlod(_MainTex, float4(uv, 0, 0)).r;
                float coverage;
                if (_Sigma < .01) coverage = b;
                else
                {
                    float d = _Sigma * 1.41421356 * erfinv(clamp(2 * b - 1, -.999, .999)) / _Px;   // metres, positive inside
                    float n = fbm(world / _NoiseScale, _Seed + 5) * 2 - 1;
                    float soft = max(_Soften, .75 / _Px);
                    coverage = saturate(.5 + (d + _Overlap + _Noise * n) / soft);
                }
                if (coverage <= 0) return float4(0, 0, 0, 0);

                // Surface blend: an exponential race (score log(u)/w picks surface i with probability w_i) softened into a softmax; pins pull their cells.
                int count = (int)_SurfaceCount;
                float scores[8]; float best = -1e9;
                [loop] for (int i = 0; i < count; i++)
                {
                    float u = saturate(.5 + (fbm(world / _Patch + float2(i * 37.17, i * 11.31), _Seed + 13 + i * 7) - .5) * 1.9);
                    float s = log(max(u, 1e-4)) / max(_Weights[i], 1e-4) + pinPull(world, i) * 60;
                    scores[i] = s; best = max(best, s);
                }
                float t = max(_Blend, .02) * .8, sum = 0; float3 rgb = 0;
                [loop] for (int j = 0; j < count; j++)
                {
                    float p = exp((scores[j] - best) / t);
                    rgb += _Surfaces.SampleGrad(sampler_Surfaces, float3(tileUv, j), tileDx, tileDy).rgb * p; sum += p;
                }
                rgb /= sum;
                rgb *= 1 + (vnoise(world / 23, _Seed + 101) - .5) * _Variation;
                rgb *= _Tint.rgb;
                return float4(rgb, coverage);
            }
            ENDCG
        }

        // 3 Composite with the paper shadow
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "../../../Visual/Resources/PNBakeVertex.hlsl"
            sampler2D _MainTex; float4 _MainTex_TexelSize;
            sampler2D _Layer;
            float2 _ShadowOffset;    // uv
            float _ShadowBlur;       // uv radius
            float _ShadowStrength;
            float4 frag(PNBakeVarying i) : SV_Target
            {
                float4 under = tex2Dlod(_MainTex, float4(i.uv, 0, 0));
                float4 layer = tex2Dlod(_Layer, float4(i.uv, 0, 0));
                float2 at = i.uv - _ShadowOffset;
                float shadow = 0;
                [unroll] for (int k = 0; k < 9; k++)
                {
                    float2 o = float2((k % 3) - 1, (k / 3) - 1) * _ShadowBlur;
                    shadow += tex2Dlod(_Layer, float4(at + o, 0, 0)).a;
                }
                shadow /= 9;
                under.rgb *= 1 - _ShadowStrength * shadow * (1 - layer.a);
                float a = layer.a + under.a * (1 - layer.a);
                float3 rgb = a > 1e-5 ? (layer.rgb * layer.a + under.rgb * under.a * (1 - layer.a)) / a : 0;
                return float4(rgb, a);
            }
            ENDCG
        }

        // 4 Drawn (premultiplied over)
        Pass
        {
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _Art;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.uv; o.color = v.color; return o; }
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_Art, i.uv);
                float a = c.a * i.color.a;
                return float4(c.rgb * a, a);
            }
            ENDCG
        }

        // 5 Over (premultiplied drawn over a straight layer, straight result)
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "../../../Visual/Resources/PNBakeVertex.hlsl"
            sampler2D _MainTex; sampler2D _Drawn;
            float4 frag(PNBakeVarying i) : SV_Target
            {
                float4 l = tex2Dlod(_MainTex, float4(i.uv, 0, 0));
                float4 d = tex2Dlod(_Drawn, float4(i.uv, 0, 0));
                float a = d.a + l.a * (1 - d.a);
                float3 rgb = a > 1e-5 ? (d.rgb + l.rgb * l.a * (1 - d.a)) / a : 0;
                return float4(rgb, a);
            }
            ENDCG
        }
    }
}
