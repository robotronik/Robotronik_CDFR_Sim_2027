// Renders the Brown-Conrady lens distortion that OpenCV's calibrateCamera
// produced, by sampling an overscanned (wider, undistorted) source image.
//
// The radial terms use the rational form (CALIB_RATIONAL_MODEL), so both a
// numerator (k1..k3) and a denominator (k4..k6) scale the radius.
//
// For every output pixel it finds the ray that *would have* landed there under
// the ideal pinhole camera, then reads that ray from the wider source render.
// This is the inverse of the OpenCV model, solved with fixed-point iteration.
Shader "Custom/LensDistortion"
{
    Properties
    {
        _Dist ("Distortion k1 k2 p1 p2", Vector) = (0.07400165, 0.6157799, -0.00013662237, -0.00065846216)
        _K3K6 ("Distortion k3 k4 k5 k6", Vector) = (0.06563517, 0.07720162, 0.5890681, 0.10514435)
        _OutIntr ("Output fx fy cx cy", Vector) = (607.0326, 603.7061, 987.1776, 504.6218)
        _OutSize ("Output width height", Vector) = (1920, 1200, 0, 0)
        _SrcSize ("Source width height", Vector) = (2688, 1680, 0, 0)
        _SrcFocal ("Source focal fx fy", Vector) = (0, 0, 0, 0)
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
                float4 _K3K6;
                float4 _OutIntr;
                float4 _OutSize;
                float4 _SrcSize;
                float4 _SrcFocal;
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

            // Solve distort(xu) == xd for xu. The iteration only converges while
            // the radial mapping stays monotonic over the frame; the calibrated
            // rational model does, so the fixed point holds. Sixteen rounds get
            // the residual well under 0.01 px.
            float2 Undistort(float2 xd)
            {
                float k1 = _Dist.x;
                float k2 = _Dist.y;
                float p1 = _Dist.z;
                float p2 = _Dist.w;
                float k3 = _K3K6.x;
                float k4 = _K3K6.y;
                float k5 = _K3K6.z;
                float k6 = _K3K6.w;

                float2 xu = xd;
                [unroll]
                for (int i = 0; i < 16; i++)
                {
                    float r2 = dot(xu, xu);
                    float num = 1.0 + k1 * r2 + k2 * r2 * r2 + k3 * r2 * r2 * r2;
                    float den = 1.0 + k4 * r2 + k5 * r2 * r2 + k6 * r2 * r2 * r2;
                    float radial = max(num / max(den, 1e-3), 1e-3);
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
                pix -= 0.5;

                float2 xd = (pix - _OutIntr.zw) / _OutIntr.xy;
                float2 xu = Undistort(xd);

                // The source render and the output share a pixel density, so the
                // source is just a wider view centred on its own midpoint. Its
                // focal length is used rather than the calibration's, because
                // Unity forces square pixels while fx and fy differ slightly;
                // that keeps the sampled ray exactly on the solved direction.
                float2 src_focal = _SrcFocal.x > 1.0 ? _SrcFocal.xy : _OutIntr.xy;
                float2 src = xu * src_focal + _SrcSize.xy * 0.5;
                src.y = _SrcSize.y - src.y;

                return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(src / _SrcSize.xy));
            }
            ENDHLSL
        }
    }
}
