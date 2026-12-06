Shader "Radiation/Particle Instanced"
{
    Properties
    {
        _ParticleColor ("Particle Opacity", Color) = (1,1,1,1)
        [Toggle] _UseVertexColor ("Use Trail Color", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options forcemaxcount:128 assumeuniformscaling
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            UNITY_INSTANCING_BUFFER_START(ParticleProps)
                UNITY_DEFINE_INSTANCED_PROP(float4, _ParticleColor)
            UNITY_INSTANCING_BUFFER_END(ParticleProps)

            struct Attributes { float4 positionOS : POSITION; float4 vertexColor : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; half4 color : COLOR0; };
            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.color = UNITY_ACCESS_INSTANCED_PROP(ParticleProps, _ParticleColor) * input.vertexColor;
                return output;
            }
            half4 Frag(Varyings input) : SV_Target { return input.color; }
            ENDHLSL
        }
    }
}
