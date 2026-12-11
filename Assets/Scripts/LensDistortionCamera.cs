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
/// script's metadata) keeps reporting the real lens's nominal value.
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
    [Tooltip("How much wider the source render is. Must exceed the largest source radius the distortion asks for (~1.35 for k1 = -0.116).")]
    [Range(1.0f, 2.0f)]
    [SerializeField] private float overscan = 1.4f;

    [Header("OpenCV intrinsics (output image, pixels)")]
    [SerializeField] private float fx = 631.57f;
    [SerializeField] private float fy = 630.68f;
    [SerializeField] private float cx = 952.97f;
    [SerializeField] private float cy = 592.46f;

    [Tooltip("k1, k2, p1, p2")]
    [SerializeField] private Vector4 k12p12 = new Vector4(-0.1159f, 0.0176f, 0.0012f, -0.0002f);

    [Tooltip("Leave at 0. The fitted k3 (+-0.0013) folds the polynomial back near the frame corners, " +
             "so those pixels have no preimage and the render cannot be filled.")]
    [SerializeField] private float k3 = 0f;

    private Camera cam;
    private RenderTexture source;
    private Matrix4x4 base_projection;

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
        };
        source.Create();
        cam.targetTexture = source;

        // Captured after the target is set, because the target drives the aspect
        // ratio the projection was built for.
        base_projection = cam.projectionMatrix;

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
        lens_material.SetFloat("_K3", k3);
        lens_material.SetVector("_OutIntr", new Vector4(fx, fy, cx, cy));
        lens_material.SetVector("_OutSize", new Vector4(output_texture.width, output_texture.height, 0f, 0f));
        lens_material.SetVector("_SrcSize", new Vector4(source.width, source.height, 0f, 0f));

        Graphics.Blit(source, output_texture, lens_material);
    }
}
