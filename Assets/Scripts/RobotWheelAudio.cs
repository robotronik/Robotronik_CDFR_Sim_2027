using UnityEngine;

/// <summary>
/// Per-wheel drive sound and visual spin for the three-omniwheel robot.
/// Wheel linear speed is computed from the robot's Rigidbody velocity and
/// angular velocity using the DriveControl geometry constants:
///   DISTANCE_WHEEL = 160 mm (centre to wheel), DIAMETER_WHEEL = 60 mm,
///   wheel mounting angles A = 180 deg, B = -60 deg, C = +60 deg.
/// The same per-wheel speed drives both the wheel mesh rotation and the motor
/// sample playback (pitch and volume), so each wheel pitches on its own.
/// The sound is a seamless loop extracted from the recorded robot motor.
/// </summary>
[DisallowMultipleComponent]
public class RobotWheelAudio : MonoBehaviour
{
    [Header("Drive geometry (DriveControl config.h)")]
    [Tooltip("Wheel mounting angle in the robot frame (deg): 180 = A, -60 = B, +60 = C.")]
    [SerializeField] private float wheel_angle_deg = 180f;
    [Tooltip("Distance from the robot centre to the wheel contact (m). DISTANCE_WHEEL = 160 mm.")]
    [SerializeField] private float distance_from_center = 0.16f;
    [Tooltip("Wheel diameter (m). DIAMETER_WHEEL = 60 mm.")]
    [SerializeField] private float wheel_diameter = 0.06f;

    [Header("Visual spin")]
    [Tooltip("Wheel mesh transforms rotated by the computed wheel speed, including the duplicate chassis mesh.")]
    [SerializeField] private Transform[] spin_transforms = new Transform[0];
    [Tooltip("Outward radial spin axis in the wheel mesh local space.")]
    [SerializeField] private Vector3 spin_axis_local = Vector3.right;

    [Header("Sound")]
    [Tooltip("Seamless motor loop extracted from the recorded robot (left channel, 1.20-2.00 s).")]
    [SerializeField] private AudioClip motor_clip;
    [SerializeField, Range(0f, 1f)] private float volume = 0.35f;
    [Tooltip("Per-wheel linear speed that maps to full motor load (m/s).")]
    [SerializeField] private float reference_wheel_speed = 1f;
    [SerializeField] private float reference_wheel_acceleration = 4f;
    [SerializeField] private float playback_rate_low = 0.45f;
    [SerializeField] private float playback_rate_high = 1.55f;
    [SerializeField] private float load_exponent = 0.85f;
    [SerializeField] private float acceleration_gain = 0.15f;
    [Tooltip("Small per-wheel motor/gearbox pitch offset so equal-speed wheels stay distinguishable.")]
    [SerializeField] private float rate_trim = 1f;

    [Header("Spatialization")]
    [SerializeField, Range(0f, 1f)] private float spatial_blend = 1f;
    [SerializeField] private float min_distance = 1f;
    [SerializeField] private float max_distance = 15f;

    private Rigidbody robot_body;
    private AudioSource source;

    private float previous_wheel_speed;
    private bool has_previous_speed;

    /// <summary>Signed wheel surface speed in m/s along the wheel tangent.</summary>
    public float WheelSpeed { get; private set; }

    /// <summary>
    /// Projects the robot velocity at the wheel onto the wheel tangent and adds
    /// the rotation contribution: v = -v_forward*sin(a) + v_left*cos(a) + R*omega.
    /// </summary>
    public static float ComputeWheelLinearSpeed(
        float local_forward_velocity,
        float local_left_velocity,
        float table_ccw_angular_velocity,
        float angle_deg,
        float distance)
    {
        float angle = angle_deg * Mathf.Deg2Rad;
        return -local_forward_velocity * Mathf.Sin(angle)
            + local_left_velocity * Mathf.Cos(angle)
            + distance * table_ccw_angular_velocity;
    }

    private void Awake()
    {
        robot_body = GetComponentInParent<Rigidbody>();

        source = GetComponent<AudioSource>();
        if (source == null)
        {
            source = gameObject.AddComponent<AudioSource>();
        }

        source.playOnAwake = false;
        source.loop = true;
        source.spatialBlend = Mathf.Clamp01(spatial_blend);
        source.dopplerLevel = 0f;
        source.minDistance = Mathf.Max(0.05f, min_distance);
        source.maxDistance = Mathf.Max(source.minDistance, max_distance);
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.volume = 0f;
        source.pitch = Mathf.Max(0.01f, playback_rate_low * rate_trim);

        if (source.clip == null)
        {
            source.clip = motor_clip;
            if (source.clip == null)
            {
                source.clip = Resources.Load<AudioClip>("motor_ref_loop");
            }
        }
        if (source.clip == null)
        {
            Debug.LogWarning("RobotWheelAudio: no motor clip assigned.", this);
        }
    }

    private void OnEnable()
    {
        if (source != null && source.clip != null)
        {
            source.Play();
        }
    }

    private void OnDisable()
    {
        if (source != null)
        {
            source.Stop();
        }
    }

    private void Update()
    {
        if (robot_body == null)
        {
            return;
        }

        float frame_dt = Time.deltaTime;
        if (frame_dt <= 1e-6f)
        {
            return;
        }

        // Robot local frame: +X forward, +Z left (table Y), +Y up.
        Vector3 local_velocity = robot_body.transform.InverseTransformDirection(robot_body.linearVelocity);
        float omega_table = -robot_body.angularVelocity.y;

        float wheel_speed = ComputeWheelLinearSpeed(
            local_velocity.x,
            local_velocity.z,
            omega_table,
            wheel_angle_deg,
            distance_from_center);
        WheelSpeed = wheel_speed;

        float wheel_radius = Mathf.Max(0.001f, wheel_diameter * 0.5f);
        float spin_rate = wheel_speed / wheel_radius;
        float spin_delta_deg = spin_rate * Mathf.Rad2Deg * frame_dt;
        if (spin_transforms != null && spin_delta_deg != 0f)
        {
            for (int i = 0; i < spin_transforms.Length; i++)
            {
                Transform spin_transform = spin_transforms[i];
                if (spin_transform != null)
                {
                    spin_transform.Rotate(spin_axis_local, spin_delta_deg, Space.Self);
                }
            }
        }

        if (!has_previous_speed)
        {
            previous_wheel_speed = wheel_speed;
            has_previous_speed = true;
        }

        float wheel_accel = (wheel_speed - previous_wheel_speed) / frame_dt;
        previous_wheel_speed = wheel_speed;

        float load = Mathf.Clamp01(Mathf.Abs(wheel_speed) / Mathf.Max(0.001f, reference_wheel_speed));
        float accel = Mathf.Clamp01(Mathf.Abs(wheel_accel) / Mathf.Max(0.001f, reference_wheel_acceleration));

        float rate = playback_rate_low
            * Mathf.Pow(Mathf.Max(0.01f, playback_rate_high) / Mathf.Max(0.01f, playback_rate_low), load)
            * rate_trim;
        float envelope = 0.965f * Mathf.Pow(load, load_exponent) + acceleration_gain * accel;
        float target_volume = Mathf.Clamp01(envelope * volume);

        if (source != null)
        {
            float pitch_blend = 1f - Mathf.Exp(-frame_dt / 0.035f);
            float volume_blend = 1f - Mathf.Exp(-frame_dt / 0.025f);
            source.pitch = Mathf.Lerp(source.pitch, Mathf.Max(0.01f, rate), pitch_blend);
            source.volume = Mathf.Lerp(source.volume, target_volume, volume_blend);
        }
    }
}
