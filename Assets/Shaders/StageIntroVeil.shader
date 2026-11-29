Shader "ShadowShift/Stage Intro Veil"
{
    Properties
    {
        _Color ("Veil Color", Color) = (0.02, 0.02, 0.06, 1)
        [HideInInspector] _StencilComp ("Stencil Comparison", Float) = 6
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "Universal2D" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            Stencil
            {
                Ref 1
                ReadMask 255
                Comp [_StencilComp]
            }

            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END

            float4 Vertex(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            half4 Fragment() : SV_Target
            {
                return _Color;
            }
            ENDHLSL
        }
    }
}
