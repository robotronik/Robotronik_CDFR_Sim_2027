Shader "Custom/RedactBlur"
{
    Properties
    {
        _BlurRadius ("Blur Radius (screen height fraction)", Range(0, 0.1)) = 0.02
        [Toggle] _Pixelate ("Pixelate Instead of Blur", Float) = 0
        _PixelSize ("Pixel Block Size (px)", Range(2, 128)) = 32
        _Feather ("Edge Feather", Range(0.01, 1)) = 0.35
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _BlurRadius;
                float _Pixelate;
                float _PixelSize;
                float _Feather;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float3 viewDirWS  : TEXCOORD1;
            };

            Varyings vert(Attributes i)
            {
                Varyings o;
                float3 posWS = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS   = TransformObjectToWorldNormal(i.normalOS);
                o.viewDirWS  = GetWorldSpaceViewDir(posWS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(i.positionCS);
                float3 col = 0;

                if (_Pixelate > 0.5)
                {
                    float2 cells = _ScreenParams.xy / _PixelSize;
                    col = SampleSceneColor((floor(uv * cells) + 0.5) / cells);
                }
                else
                {
                    float aspect = _ScreenParams.x / _ScreenParams.y;
                    float2 r = float2(_BlurRadius / aspect, _BlurRadius);
                    float wsum = 0;
                    for (int x = -3; x <= 3; x++)
                    for (int y = -3; y <= 3; y++)
                    {
                        float2 o = float2(x, y) / 3.0;
                        float w = exp(-dot(o, o) * 2.0);
                        col += SampleSceneColor(uv + o * r) * w;
                        wsum += w;
                    }
                    col /= wsum;
                }

                // Soft edge so it doesn't look like a hard circle
                float f = saturate(dot(normalize(i.normalWS), normalize(i.viewDirWS)) / _Feather);
                return half4(col, f);
            }
            ENDHLSL
        }
    }
}
