// The land on the horizon around a map (OsmMapGenerator.EmitHorizon: Boulder's Front Range): its colour by height from a
// strip texture (left half the open land of each belt of height, right half its woods), mixed in patches of woods and
// open land by a noise over the ground (two scales, the finer one only within 12 km, so nothing shimmers far off), more
// woods and then bare rock the steeper the slope (the Flatirons' slabs), lit by the sun and the sky, and faded into the scene's haze colour by its own aerial perspective, which
// clears far more slowly than the scene's fog (exponential squared, half at 3 km: mountains 20-80 km away vanished in
// it). No shadows. URP, forward.
Shader "CoupledSim/HorizonLand"
{
    Properties
    {
        _BaseMap ("Colour by height (v): open land (u < 0.5) and woods", 2D) = "white" {}
        _HazeDistance ("Haze: distance over which 63% of the colour goes (m)", Float) = 40000
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _HazeDistance;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normalWS : TEXCOORD1; float3 positionWS : TEXCOORD2; };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = v.uv;
                return o;
            }

            // value noise over the ground (a hash without sin: steady at 80 km from the origin)
            float Hash(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }
            float Noise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(c), Hash(c + float2(1, 0)), f.x), lerp(Hash(c + float2(0, 1)), Hash(c + float2(1, 1)), f.x), f.y);
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                float d = distance(i.positionWS, _WorldSpaceCameraPos);
                float2 w = i.positionWS.xz;
                float fine = saturate(1.0 - d / 12000.0);
                // patches of woods and open land, a few hundred metres across; more woods on the slopes
                float patches = Noise(w / 900.0) * 0.65 + (Noise(w / 260.0 + 17.3) - 0.5) * 0.35 * fine + 0.175;
                float steep = saturate((0.97 - n.y) / 0.15);
                float woods = saturate((patches - 0.4) * 2.5 + steep * 0.7);
                half3 open = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, float2(0.25, i.uv.y)).rgb;
                half3 trees = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, float2(0.75, i.uv.y)).rgb;
                half3 albedo = lerp(open, trees, woods);
                // bare rock on the steepest faces
                float rock = saturate((0.86 - n.y) / 0.1) * (0.6 + 0.4 * Noise(w / 180.0 + 3.7));
                albedo = lerp(albedo, half3(0.5, 0.43, 0.36), rock * 0.85);
                // and a mottle near by
                albedo *= 0.92 + 0.16 * lerp(0.5, Noise(w / 70.0 + 5.1), fine);
                Light sun = GetMainLight();
                half3 c = albedo * (sun.color * saturate(dot(n, sun.direction)) + SampleSH(n));
                float haze = 1.0 - exp(-d / max(1.0, _HazeDistance));
                c = lerp(c, unity_FogColor.rgb, haze);
                return half4(c, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings vert(Attributes v) { Varyings o; o.positionCS = TransformObjectToHClip(v.positionOS.xyz); return o; }
            half frag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
