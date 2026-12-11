// Renders the Brown-Conrady lens distortion that OpenCV's calibrateCamera
// produced, by sampling an overscanned (wider, undistorted) source image.
//
// For every output pixel it finds the ray that *would have* landed there under
// the ideal pinhole camera, then reads that ray from the wider source render.
// This is the inverse of the OpenCV model, solved with fixed-point iteration.
Shader "Custom/LensDistortion"
{
    Properties
    {
        _Dist ("Distortion k1 k2 p1 p2", Vector) = (-0.1159, 0.0176, 0.0012, -0.0002)
        _K3 ("k3", Float) = 0.0
        _OutIntr ("Output fx fy cx cy", Vector) = (631.57, 630.68, 952.97, 592.46)
        _OutSize ("Output width height", Vector) = (1920, 1200, 0, 0)
        _SrcSize ("Source width height", Vector) = (2688, 1680, 0, 0)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        ZTest Always
        ZWrite Off
        Cull Off
        Blend Off

        Pass
        {
            Name "LensDistortion"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _Dist;
                float  _K3;
                float4 _OutIntr;
                float4 _OutSize;
                float4 _SrcSize;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            // Graphics.Blit hands us a unit quad: POSITION and TEXCOORD0 both
            // span 0..1 with the origin at the bottom-left. Driving the clip
            // position from the UV keeps the sample and the pixel in lockstep
            // and guarantees the quad covers the whole target.
            Varyings vert(Attributes i)
            {
                Varyings o;
                o.uv = i.uv;
                o.positionCS = float4(i.uv * 2.0 - 1.0, 0.0, 1.0);
                return o;
            }

            // Solve distort(xu) == xd for xu. The model only extends past the
            // frame if k3 is left at 0: a fitted k3 bends the polynomial back on
            // itself near the corners, leaving those pixels no preimage, so the
            // loop would diverge. Sixteen rounds get the residual under 0.01 px.
            float2 Undistort(float2 xd)
            {
                float k1 = _Dist.x;
                float k2 = _Dist.y;
                float p1 = _Dist.z;
                float p2 = _Dist.w;

                float2 xu = xd;
                [unroll]
                for (int i = 0; i < 16; i++)
                {
                    float r2 = dot(xu, xu);
                    float radial = max(1.0 + k1 * r2 + k2 * r2 * r2 + _K3 * r2 * r2 * r2, 1e-3);
                    float2 tang = float2(
                        2.0 * p1 * xu.x * xu.y + p2 * (r2 + 2.0 * xu.x * xu.x),
                        p1 * (r2 + 2.0 * xu.y * xu.y) + 2.0 * p2 * xu.x * xu.y);
                    xu = (xd - tang) / radial;
                }
                return xu;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // OpenCV measures pixels from the top-left; screen UVs from the
                // bottom-left, hence the y flip on the way in and out.
                float2 pix = i.uv * _OutSize.xy;
                pix.y = _OutSize.y - pix.y;

                float2 xd = (pix - _OutIntr.zw) / _OutIntr.xy;
                float2 xu = Undistort(xd);

                // Same focal length and pixel density in both images, so the
                // source is just a wider view centred on its own midpoint.
                float2 src = xu * _OutIntr.xy + _SrcSize.xy * 0.5;
                src.y = _SrcSize.y - src.y;

                return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(src / _SrcSize.xy));
            }
            ENDHLSL
        }
    }
}
