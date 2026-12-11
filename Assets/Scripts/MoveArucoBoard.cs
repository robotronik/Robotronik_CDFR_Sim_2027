using UnityEngine;

/// <summary>
/// Teleports the board to a random pose every frame, inside a box centred on
/// its starting position, so a calibration run sees it from many locations and
/// angles.
///
/// Rotation is bounded on purpose: every frame is the starting rotation plus at
/// most max_tilt about a random axis, so the board never turns edge-on or away
/// from the camera and stays detectable.
///
/// The board must be kinematic (or have no Rigidbody). A dynamic body driven
/// by its transform each frame fights the physics solver and jitters.
/// </summary>
public class MoveArucoBoard : MonoBehaviour
{
    [Tooltip("Box size in metres. Set an axis to 0 to keep the board fixed along it.")]
    [SerializeField] private Vector3 area_size = new Vector3(2f, 0f, 2f);

    [Tooltip("Offset of the box centre from the board's starting position.")]
    [SerializeField] private Vector3 area_center_offset = Vector3.zero;

    [Tooltip("Max rotation in degrees away from the starting orientation. 0 keeps it fixed.")]
    [SerializeField] private float max_tilt = 25f;

    [Tooltip("Fixed seed for a reproducible run. 0 picks a new sequence each play.")]
    [SerializeField] private int random_seed = 0;

    private Vector3 center;
    private Quaternion start_rotation;
    private System.Random rng;

    private void Awake()
    {
        center = transform.position + area_center_offset;
        start_rotation = transform.rotation;
        rng = random_seed != 0 ? new System.Random(random_seed) : new System.Random();
    }

    private void Update()
    {
        Vector3 half = area_size * 0.5f;
        transform.position = center + new Vector3(
            NextFloat(-half.x, half.x),
            NextFloat(-half.y, half.y),
            NextFloat(-half.z, half.z));

        // Rotate by at most max_tilt about a random local axis. Any rotation by
        // theta moves the board's normal by at most theta, so the board keeps
        // facing roughly the same way and never turns edge-on.
        Quaternion delta = Quaternion.AngleAxis(NextFloat(-max_tilt, max_tilt), RandomUnitVector());
        transform.rotation = start_rotation * delta;
    }

    private Vector3 RandomUnitVector()
    {
        // Marsaglia: uniform points on the unit sphere.
        float z = NextFloat(-1f, 1f);
        float angle = NextFloat(0f, Mathf.PI * 2f);
        float radius = Mathf.Sqrt(1f - z * z);
        return new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), z);
    }

    private float NextFloat(float min, float max)
    {
        return min + (float)rng.NextDouble() * (max - min);
    }
}
