Shader "Hidden/MOSAIC/SceneBrightnessFade"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "SceneBrightness"
            ZWrite Off
            ZTest Always
            Cull Off
            // The source texture is sampled in the fragment shader and the
            // result replaces the target. This avoids an extra fixed-function
            // multiply when the pass is executed through URP Blitter.
            Blend One Zero
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragBrightness
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _SceneBrightness;
            CBUFFER_END

            half4 FragBrightness(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half4 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord);
                color.rgb *= _SceneBrightness;
                return color;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
