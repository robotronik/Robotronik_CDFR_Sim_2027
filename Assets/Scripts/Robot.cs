using UnityEngine;
using UnityEngine.InputSystem;

[System.Serializable]
public struct Pos
{
    public float pos_x; // mm
    public float pos_y; // mm
    public float pos_a; // degs
}

public class Robot : MonoBehaviour
{
    [SerializeField] private Lidar lidar;

    [Header("Controls")]
    [SerializeField] private float movement_speed = 2f;         // m/s
    [SerializeField] private float movement_acceleration = 10f;  // m/s^2
    [SerializeField] private float rotation_speed = 90f;         // deg/s
    [SerializeField] private float rotation_acceleration = 360f; // deg/s^2

    private Rigidbody rb;

    private InputAction move_action;
    private InputAction rotate_action;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
    }

    private void Start()
    {
        // Project-wide actions can end up disabled in a player build (they are
        // meant to be auto-enabled during Input System startup). Enable them
        // explicitly here so the drive also works in the built executable.
        if (InputSystem.actions != null)
        {
            InputSystem.actions.Enable();
            move_action = InputSystem.actions.FindAction("Player/Move");
            rotate_action = InputSystem.actions.FindAction("Player/Rotate");
        }
        move_action?.Enable();
        rotate_action?.Enable();
    }

    private void FixedUpdate()
    {
        HandleControls();
    }

    private void Update()
    {
        if (lidar != null)
        {
            lidar.UpdateLidar();
        }
    }

    /// <summary>
    /// Drives the robot's Rigidbody with WASD (Player/Move) and Q/E
    /// (Player/Rotate) by accelerating towards a target velocity rather than
    /// setting it, so speed builds up and bleeds off at a finite rate.
    /// </summary>
    private void HandleControls()
    {
        if (rb == null)
        {
            return;
        }

        KeepUpright();

        Vector2 move = move_action != null ? move_action.ReadValue<Vector2>() : Vector2.zero;
        Vector3 target_velocity = new Vector3(-move.y, 0f, move.x) * movement_speed;
        Vector3 planar_velocity = new Vector3(rb.linearVelocity.x, 0f, rb.linearVelocity.z);

        // The acceleration needed to hit the target velocity this step is
        // (target - current) / dt; clamp its magnitude to the robot's drive
        // limit so it cannot change speed instantaneously.
        Vector3 desired_acceleration = (target_velocity - planar_velocity) / Time.fixedDeltaTime;
        Vector3 acceleration = Vector3.ClampMagnitude(desired_acceleration, movement_acceleration);
        rb.AddForce(acceleration, ForceMode.Acceleration);

        float turn = rotate_action != null ? rotate_action.ReadValue<float>() : 0f;
        float target_angular_velocity = turn * rotation_speed * Mathf.Deg2Rad;
        float angular_acceleration_limit = rotation_acceleration * Mathf.Deg2Rad;

        float desired_angular_acceleration =
            (target_angular_velocity - rb.angularVelocity.y) / Time.fixedDeltaTime;
        float angular_acceleration =
            Mathf.Clamp(desired_angular_acceleration, -angular_acceleration_limit, angular_acceleration_limit);
        rb.AddTorque(Vector3.up * angular_acceleration, ForceMode.Acceleration);
    }

    /// <summary>
    /// Cancels any pitch/roll so the robot only yaws about world Y.
    ///
    /// Rigidbody rotation constraints are applied in the body's inertia space
    /// (relative to Rigidbody.inertiaTensorRotation), not world space. This
    /// robot's inertia tensor is implicit and derived from its compound mesh
    /// colliders, so its inertia frame is tilted relative to the world and
    /// FreezeRotationX/Z does not correspond to the world axes. A world-up
    /// torque can therefore still tip the body, so the orientation and angular
    /// velocity are projected back onto the yaw axis here.
    /// </summary>
    private void KeepUpright()
    {
        rb.rotation = Quaternion.Euler(0f, rb.rotation.eulerAngles.y, 0f);
        rb.angularVelocity = new Vector3(0f, rb.angularVelocity.y, 0f);
    }
}
