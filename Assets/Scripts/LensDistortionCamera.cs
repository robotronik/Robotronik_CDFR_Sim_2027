using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Puts real Brown-Conrady lens distortion in front of a camera, matching the
/// coefficients OpenCV's calibrateCamera produces.
///
/// Barrel distortion samples content from outside the ideal pinhole frustum, so
/// the scene cannot be rendered at the output resolution alone: the camera
/// renders a wider, proportionally larger image, and <see cref="Distort"/>
/// resamples it into the output texture through the lens material.
///
/// The projection is widened rather than the field of view, so the camera's
/// "Field of View" property (and anything reading it, such as the capture
/// script's metadata) keeps reporting the real lens's nominal value. It must
/// still match the intrinsics, because the projection comes from it: vertical
/// FOV = 2 * atan(output height / 2 / fy).
/// </summary>
[RequireComponent(typeof(Camera))]
public class LensDistortionCamera : MonoBehaviour
{
    [Header("Wiring")]
    [Tooltip("The distorted image is written here; point the capture script at the same texture.")]
    [SerializeField] private RenderTexture output_texture;

    [Tooltip("Material using the Custom/LensDistortion shader.")]
    [SerializeField] private Material lens_material;

    [Header("Render")]
    [Tooltip("How much wider the source render is. Must exceed the largest source radius the distortion asks for (~1.37 for these coefficients).")]
    [Range(1.0f, 2.0f)]
    [SerializeField] private float overscan = 1.4f;

    [Tooltip("MSAA samples for the overscanned source render. Global MSAA settings do not apply to this intermediate texture.")]
    [Range(1, 8)]
    [SerializeField] private int source_msaa = 4;

    // Intrinsics from the CDFR2027-Mat-Vision dataset pilot-2026-12-10
    // (intrinsics.json, CALIB_RATIONAL_MODEL, rms 0.30 px).
    [Header("OpenCV intrinsics (output image, pixels)")]
    [SerializeField] private float fx = 607.0326f;
    [SerializeField] private float fy = 603.7061f;
    [SerializeField] private float cx = 987.1776f;
    [SerializeField] private float cy = 504.6218f;

    [Tooltip("k1, k2, p1, p2")]
    [SerializeField] private Vector4 k12p12 = new Vector4(0.07400165f, 0.6157799f, -0.00013662237f, -0.00065846216f);

    [Tooltip("k3, k4, k5, k6 (rational denominator, as fitted by OpenCV's CALIB_RATIONAL_MODEL)")]
    [SerializeField] private Vector4 k3456 = new Vector4(0.06563517f, 0.07720162f, 0.5890681f, 0.10514435f);

    private Camera cam;
    private RenderTexture source;
    private Matrix4x4 base_projection;
    private Vector2 source_focal;

    private void OnEnable()
    {
        cam = GetComponent<Camera>();

        if (output_texture == null || lens_material == null)
        {
            Debug.LogWarning("LensDistortionCamera: assign an output texture and a lens material.", this);
            enabled = false;
            return;
        }

        source = new RenderTexture(
            Mathf.RoundToInt(output_texture.width * overscan),
            Mathf.RoundToInt(output_texture.height * overscan),
            24,
            output_texture.format)
        {
            name = "LensDistortionSource",
            antiAliasing = Mathf.Max(1, source_msaa),
        };
        source.Create();
        cam.targetTexture = source;

        // Captured after the target is set, because the target drives the aspect
        // ratio the projection was built for.
        base_projection = cam.projectionMatrix;

        // The projection's focal length in output pixels. Unity's perspective
        // matrix is square-pixel, so it comes from a single term; it is not the
        // calibrated fx/fy, which differ slightly.
        source_focal = new Vector2(
            0.5f * output_texture.width * base_projection.m00,
            0.5f * output_texture.height * base_projection.m11);

        RenderPipelineManager.beginCameraRendering += WidenProjection;
        RenderPipelineManager.endCameraRendering += Distort;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= WidenProjection;
        RenderPipelineManager.endCameraRendering -= Distort;

        if (cam != null)
        {
            cam.ResetProjectionMatrix();
        }

        if (source != null)
        {
            source.Release();
            Destroy(source);
            source = null;
        }
    }

    /// <summary>
    /// Divides the projection's x/y scale by the overscan factor, which widens
    /// the frustum while leaving the focal length in pixels unchanged.
    /// </summary>
    private void WidenProjection(ScriptableRenderContext context, Camera camera)
    {
        if (camera != cam)
        {
            return;
        }

        float scale = 1f / overscan;
        cam.projectionMatrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f)) * base_projection;

        // Re-assert the wide target every frame: if the Camera component still
        // lists the output texture as its target, the scene would be rendered
        // into the capture image (undistorted) behind our blit.
        if (cam.targetTexture != source)
        {
            cam.targetTexture = source;
        }
    }

    private void Distort(ScriptableRenderContext context, Camera camera)
    {
        if (camera != cam)
        {
            return;
        }

        cam.ResetProjectionMatrix();

        lens_material.SetTexture("_MainTex", source);
        lens_material.SetVector("_Dist", k12p12);
        lens_material.SetVector("_K3K6", k3456);
        lens_material.SetVector("_OutIntr", new Vector4(fx, fy, cx, cy));
        lens_material.SetVector("_OutSize", new Vector4(output_texture.width, output_texture.height, 0f, 0f));
        lens_material.SetVector("_SrcSize", new Vector4(source.width, source.height, 0f, 0f));
        lens_material.SetVector("_SrcFocal", new Vector4(source_focal.x, source_focal.y, 0f, 0f));

        Graphics.Blit(source, output_texture, lens_material);
    }
}
