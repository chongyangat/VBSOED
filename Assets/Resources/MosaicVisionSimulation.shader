// VARID-inspired Gaussian/Laplacian/field-warp concepts, mobile three-band rewrite.
// JFA nearest-neighbour fill intentionally replaces VARID's 16-step mean diffusion.
// This Source Code Form is subject to the Mozilla Public License, v. 2.0.
// Obtain a copy at https://mozilla.org/MPL/2.0/.
Shader "Hidden/MOSAIC/VisionSimulation"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off
        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        TEXTURE2D(_VisionField);
        TEXTURE2D_X(_VisionGaussian1);
        TEXTURE2D_X(_VisionGaussian2);
        TEXTURE2D_X(_VisionFillTex);
        // Globals are command-buffer values, because Gaussian/JFA steps differ
        // between draws using the same material in the same command buffer.
        float4 _VisionGaussianStep;
        float4 _VisionSeedStep;
        CBUFFER_START(UnityPerMaterial)
            float4 _VisionCenter;
            float4x4 _VisionInverseProjection;
            float4x4 _VisionProjection;
            float4 _VisionSourceSize;
            float4 _VisionFillSize;
            float4 _VisionEffects; // blur / largest sigma, signed warp radians, fill, pyramid enabled
            float4 _VisionLosses;  // low / middle / high frequency losses
            float _VisionFieldMode; // uniform full field avoids angular lookups
        CBUFFER_END

        float3 ViewRay(float2 uv)
        {
            float4 view = mul(_VisionInverseProjection, ComputeClipSpacePosition(uv, 0.5));
            return normalize(view.xyz / view.w);
        }

        float2 FieldFromRay(float3 ray)
        {
            if (_VisionFieldMode > 0.5) return float2(1, 0);
            float angle01 = acos(clamp(dot(ray, _VisionCenter.xyz), -1.0, 1.0)) / PI;
            return SAMPLE_TEXTURE2D_LOD(_VisionField, sampler_LinearClamp,
                float2(angle01 * (1023.0 / 1024.0) + (0.5 / 1024.0), 0.5), 0).rg;
        }

        float FieldAt(float2 uv) { return FieldFromRay(ViewRay(uv)).r; }

        float2 ViewUV(float3 ray)
        {
            float4 clip = mul(_VisionProjection, float4(ray, 0));
            float2 ndc = clip.xy / max(clip.w, 0.00001);
            #if UNITY_UV_STARTS_AT_TOP
                ndc.y = -ndc.y;
            #endif
            return ndc * 0.5 + 0.5;
        }

        half4 Source(float2 uv)
        {
            return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, saturate(uv), 0);
        }

        half4 Gaussian(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float2 step = _VisionGaussianStep.xy;
            // Separable [1 2 1]^2 Gaussian kernel evaluated in one bounded pass.
            half4 result = Source(uv) * 0.25h;
            result += (Source(uv + float2(step.x, 0)) + Source(uv - float2(step.x, 0))
                + Source(uv + float2(0, step.y)) + Source(uv - float2(0, step.y))) * 0.125h;
            result += (Source(uv + step) + Source(uv - step)
                + Source(uv + float2(step.x, -step.y)) + Source(uv + float2(-step.x, step.y))) * 0.0625h;
            return result;
        }

        half4 FillSeed(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            // Store coordinates only. No concealed scene pixels enter the fill texture.
            float2 uv = (floor(saturate(input.texcoord) * _VisionSourceSize.xy) + 0.5) * _VisionSourceSize.zw;
            uv = clamp(uv, _VisionSourceSize.zw * 0.5, 1 - _VisionSourceSize.zw * 0.5);
            return FieldAt(uv) < 0.001 ? half4(uv, 1, 0) : half4(0, 0, 0, 0);
        }

        half4 FillPropagate(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float4 best = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, uv, 0);
            float bestDistance = best.b > 0.5 ? dot((best.rg - uv) * _VisionSourceSize.xy,
                (best.rg - uv) * _VisionSourceSize.xy) : 1.0e20;
            [unroll] for (int y = -1; y <= 1; y++)
            {
                [unroll] for (int x = -1; x <= 1; x++)
                {
                    float2 sampleUV = uv + float2(x, y) * _VisionSeedStep.xy;
                    if (any(sampleUV < 0) || any(sampleUV > 1)) continue;
                    float4 seed = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, sampleUV, 0);
                    float2 delta = (seed.rg - uv) * _VisionSourceSize.xy;
                    float distance = dot(delta, delta);
                    if (seed.b > 0.5 && distance < bestDistance)
                    { best = seed; bestDistance = distance; }
                }
            }
            return best;
        }

        half3 NeighbourColor(float2 seedUV)
        {
            float4 seed = SAMPLE_TEXTURE2D_X_LOD(_VisionFillTex, sampler_PointClamp, seedUV, 0);
            // Interpolate gathered COLORS, not UVs: interpolating two exterior
            // seed coordinates could sample the hidden interior between them.
            return seed.b > 0.5
                ? SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, seed.rg, 0).rgb
                : half3(0.5, 0.5, 0.5);
        }

        half4 FillApply(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            half4 original = Source(uv);
            // Missing seed is a visible neutral fallback, NEVER the hidden original.
            float2 pixel = uv * _VisionFillSize.xy - 0.5;
            float2 baseUV = (floor(pixel) + 0.5) * _VisionFillSize.zw;
            float2 blend = frac(pixel);
            half3 fill = lerp(lerp(NeighbourColor(baseUV),
                NeighbourColor(baseUV + float2(_VisionFillSize.z, 0)), blend.x),
                lerp(NeighbourColor(baseUV + float2(0, _VisionFillSize.w)),
                NeighbourColor(baseUV + _VisionFillSize.zw), blend.x), blend.y);
            original.rgb = lerp(original.rgb, fill, FieldAt(uv) * _VisionEffects.z);
            return original; // preserve scene alpha for compositor/passthrough boundaries
        }

        half4 Composite(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            float3 ray = _VisionFieldMode > 0.5 ? _VisionCenter.xyz : ViewRay(uv);
            float2 field = FieldFromRay(ray);
            float2 sourceUV = uv;
            if (abs(_VisionEffects.y) > 0.000001 && abs(field.g) > 0.00001)
            {
                float3 tangent = _VisionCenter.xyz - dot(_VisionCenter.xyz, ray) * ray;
                tangent *= rsqrt(max(dot(tangent, tangent), 0.000001));
                float angle = _VisionEffects.y * field.g;
                sourceUV = saturate(ViewUV(ray * cos(angle) + tangent * sin(angle)));
            }
            half4 original = Source(sourceUV);
            half3 result = original.rgb;
            if (_VisionEffects.w > 0.5)
            {
                half3 g1 = SAMPLE_TEXTURE2D_X_LOD(_VisionGaussian1, sampler_LinearClamp, sourceUV, 0).rgb;
                half3 g2 = SAMPLE_TEXTURE2D_X_LOD(_VisionGaussian2, sampler_LinearClamp, sourceUV, 0).rgb;
                float contrastField = abs(_VisionEffects.y) > 0.000001 ? FieldAt(sourceUV) : field.r;
                half3 retention = 1 - saturate(_VisionLosses.xyz * contrastField);
                float blur = saturate(_VisionEffects.x * field.r);
                // Interpolate Gaussian variance, rather than treating sigma as a
                // linear mix weight. G1 sigma is 0.35 of the largest level sigma.
                float variance = blur * blur;
                float highRetention = 1 - saturate(variance / 0.1225);
                float midRetention = 1 - saturate((variance - 0.1225) / 0.8775);
                // Three Laplacian bands: scene-G1, G1-G2 and G2-neutral.
                // At zero loss and zero blur this algebra reconstructs the input.
                result = 0.5h + (g2 - 0.5h) * retention.x
                    + (g1 - g2) * retention.y * midRetention
                    + (original.rgb - g1) * retention.z * highRetention;
            }
            // Keep the original destination alpha even when scene color is warped.
            return half4(result, Source(uv).a);
        }
        ENDHLSL

        Pass
        {
            Name "AngularGaussian"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Gaussian
            ENDHLSL
        }
        Pass
        {
            Name "NeighbourSeed"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FillSeed
            ENDHLSL
        }
        Pass
        {
            Name "JumpFloodNeighbour"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FillPropagate
            ENDHLSL
        }
        Pass
        {
            Name "NeighbourFillApply"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FillApply
            ENDHLSL
        }
        Pass
        {
            Name "ThreeBandBlurWarpComposite"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Composite
            ENDHLSL
        }
    }
    Fallback Off
}
