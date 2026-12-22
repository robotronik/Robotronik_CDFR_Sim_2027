using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Drives the Unity scene from the Action Simulator embedded as a native
/// plugin (libsim_embed.so, built with ./build.sh lib in the simulator).
///
/// The host steps the simulation in FixedUpdate at 50 Hz on the main thread,
/// then reads the robot, opponent, stones, path and obstacles through the C API.
/// Table coordinates are millimetres with X forward and Y left, heading in
/// degrees counter-clockwise. In Unity those map to X and Z (1 mm = 1 m /
/// 1000) and a Y rotation of -heading: the robot and stone prefabs have their
/// forward along local +X.
/// </summary>
public class SimSync : MonoBehaviour
{
    private const float OpponentUnknownX = 2000f;
    private const int StoneBufferSize = 256;
    private const int PathBufferSize = 256;
    private const int ObstacleCornerBufferSize = 16;
    private const string OverlayLayerName = "Overlay";

    [Header("Robot and opponent")]
    [SerializeField] private Transform robot;
    [SerializeField] private Transform opponent;
    [SerializeField] private string robot_name = "Robot";
    [SerializeField] private string opponent_name = "RCVA (1)";

    [Header("Game elements")]
    [Tooltip("Quarry stones ordered as quarry * 3 + level (3 levels per quarry).")]
    [SerializeField] private Transform[] quarry_stones = new Transform[0];
    [Tooltip("Additional stones (castles, table) used by the object pool.")]
    [SerializeField] private Transform[] extra_stones = new Transform[0];
    [Tooltip("Optional existing transforms used for loose stones; more are instantiated from the prefab.")]
    [SerializeField] private Transform[] loose_stones = new Transform[0];
    [SerializeField] private GameObject loose_stone_prefab;
    [SerializeField] private Transform loose_stone_root;

    [Header("Pathfinding visualisation")]
    [SerializeField] private LineRenderer path_line;
    [SerializeField] private Transform path_root;
    [SerializeField] private Material line_material;
    [SerializeField] private bool draw_obstacles = true;
    [SerializeField] private float line_height = 0.02f;
    [SerializeField] private float path_width = 0.025f;
    [SerializeField] private float obstacle_width = 0.01f;

    [Header("Coordinate mapping")]
    [SerializeField] private float position_scale = 0.001f; // millimetres -> metres
    [SerializeField] private float heading_offset = 0f;     // Unity yaw = heading_offset - table heading
    [SerializeField] private float stone_heading_offset = 0f;
    [SerializeField] private float stone_base_height = 0.055f;
    [SerializeField] private float stone_height_step = 0.11f;

    private readonly List<Transform> stone_pool = new List<Transform>();
    private readonly Dictionary<StoneKey, Transform> stone_bindings = new Dictionary<StoneKey, Transform>();
    private readonly HashSet<StoneKey> seen_stone_keys = new HashSet<StoneKey>();
    private readonly List<StoneKey> stale_stone_keys = new List<StoneKey>();
    private readonly List<Transform> free_stones = new List<Transform>();
    private readonly List<LineRenderer> obstacle_lines = new List<LineRenderer>();
    private Transform obstacle_root;
    private int overlay_layer = -1;
    private Material runtime_material;
    private bool control_taken;
    private bool opponent_manual;
    private int last_color_team = -1;
    private Rigidbody robot_body;
    private Rigidbody opponent_body;
    private Robot opponent_driver;
    private Transform robot_blue_tag;
    private Transform robot_yellow_tag;
    private Transform opponent_blue_tag;
    private Transform opponent_yellow_tag;
    private bool native_created;
    private bool native_failed;
    private bool has_logged_missing_library;
    private SimNative.SimRobotInfo info;
    private readonly SimNative.SimStone[] stone_buffer = new SimNative.SimStone[StoneBufferSize];
    private readonly SimNative.SimPathPoint[] path_buffer = new SimNative.SimPathPoint[PathBufferSize];
    private readonly SimNative.SimVec2[] corner_buffer = new SimNative.SimVec2[ObstacleCornerBufferSize];

    // Suction cup triggers are disabled while the embedded simulator owns the stones.
    private SuctionCup[] suction_cups;
    private Collider[] suction_cup_colliders;
    private bool[] suction_cup_was_enabled;
    private bool[] suction_collider_was_enabled;
    private bool suction_cups_disabled;
    private Robot[] drive_scripts;
    private bool[] drive_script_was_enabled;
    private bool drive_scripts_disabled;

    private void Awake()
    {
        // Run the simulation and the visualisation at the simulator's 50 Hz.
        Time.fixedDeltaTime = 0.02f;
        ResolveLinks();
        PrepareVisualisation();
        BuildStonePool();
    }

    private void OnEnable()
    {
        ReleaseControl();
        ResolveLinks();
        PrepareVisualisation();
        BuildStonePool();
        native_failed = false;
        if (!native_created)
        {
            try
            {
                if (SimNative.sim_embed_create() == 0)
                {
                    Debug.LogWarning("SimSync: embedded simulator failed to start.", this);
                    native_failed = true;
                    return;
                }
                native_created = true;
            }
            catch (Exception exception)
            {
                native_failed = true;
                if (!has_logged_missing_library)
                {
                    has_logged_missing_library = true;
                    Debug.LogWarning(
                        "SimSync: libsim_embed not found; leaving the scene under manual control. " +
                        "Build it with ./build.sh lib in CDFR2027-Action-Simulator. " +
                        $"({exception.GetType().Name}: {exception.Message})",
                        this);
                }
                return;
            }
        }

        TakeControl();
        if (SimNative.sim_embed_get_info(out info) != 0)
        {
            last_color_team = info.color_team;
            if (opponent_manual && opponent != null)
            {
                if (info.opponent_x < OpponentUnknownX)
                {
                    SetOpponentPose(
                        (float)info.opponent_x,
                        (float)info.opponent_y,
                        (float)info.opponent_a);
                }
                if (!opponent.gameObject.activeSelf)
                {
                    opponent.gameObject.SetActive(true);
                }
            }
            ApplyCurrentState();
        }
    }

    private void OnDisable()
    {
        ReleaseControl();
        if (!native_created)
        {
            return;
        }
        native_created = false;
        try
        {
            SimNative.sim_embed_destroy();
        }
        catch (Exception)
        {
            // The library may already be gone during editor shutdown.
        }
    }

    private void OnDestroy()
    {
        OnDisable();
    }

    private void FixedUpdate()
    {
        if (!native_created || native_failed)
        {
            return;
        }
        try
        {
            // A script reload during Play Mode restores the backup scene, which
            // can re-enable the suction cup components after TakeControl ran.
            EnsureSuctionCupsDisabled();
            if (SimNative.sim_embed_get_info(out info) != 0)
            {
                HandleOpponentSideSwitch();
                if (opponent_manual)
                {
                    PushOpponentToSim();
                }
                PushLooseStonesToSim();
            }
            SimNative.sim_embed_step();
            if (SimNative.sim_embed_get_info(out info) != 0)
            {
                ApplyCurrentState();
            }
        }
        catch (Exception exception)
        {
            native_failed = true;
            Debug.LogWarning($"SimSync: embedded simulator call failed: {exception.Message}", this);
        }
    }

    private void BuildStonePool()
    {
        AddStones(quarry_stones);
        AddStones(extra_stones);
        AddStones(loose_stones);
    }

    private void AddStones(Transform[] stones)
    {
        if (stones == null)
        {
            return;
        }
        foreach (Transform stone in stones)
        {
            if (stone != null && HasActiveParent(stone) && !stone_pool.Contains(stone))
            {
                stone_pool.Add(stone);
            }
        }
    }

    // Scene stones parked under inactive parents (the decorative Castle groups)
    // cannot be shown by just toggling the stone itself, so leave them out of
    // the pool; the prefab fallback supplies any extra instances instead.
    private static bool HasActiveParent(Transform target)
    {
        for (Transform parent = target.parent; parent != null; parent = parent.parent)
        {
            if (!parent.gameObject.activeSelf)
            {
                return false;
            }
        }
        return true;
    }

    private void ResolveLinks()
    {
        if (robot == null && !string.IsNullOrEmpty(robot_name))
        {
            GameObject found = GameObject.Find(robot_name);
            if (found != null)
            {
                robot = found.transform;
            }
        }
        if (opponent == null && !string.IsNullOrEmpty(opponent_name))
        {
            GameObject found = GameObject.Find(opponent_name);
            if (found == null)
            {
                found = GameObject.Find("RCVA");
            }
            if (found != null)
            {
                opponent = found.transform;
            }
        }
        if (robot != null)
        {
            robot_body = robot.GetComponent<Rigidbody>();
            if (robot_body == null)
            {
                robot_body = robot.GetComponentInChildren<Rigidbody>(true);
            }
        }
        if (opponent != null)
        {
            opponent_driver = opponent.GetComponentInChildren<Robot>(true);
            opponent_body = opponent.GetComponent<Rigidbody>();
            if (opponent_body == null)
            {
                opponent_body = opponent.GetComponentInChildren<Rigidbody>(true);
            }
            opponent_manual = opponent_driver != null && opponent_driver.enabled;
        }

        robot_blue_tag = FindDescendant(robot, "BlueTag");
        robot_yellow_tag = FindDescendant(robot, "YellowTag");
        opponent_blue_tag = FindDescendant(opponent, "BlueTag");
        opponent_yellow_tag = FindDescendant(opponent, "YellowTag");
    }

    private static Transform FindDescendant(Transform root, string object_name)
    {
        if (root == null)
        {
            return null;
        }
        foreach (Transform candidate in root.GetComponentsInChildren<Transform>(true))
        {
            if (candidate != root && candidate.name == object_name)
            {
                return candidate;
            }
        }
        return null;
    }

    private void PrepareVisualisation()
    {
        Transform parent = path_root != null ? path_root : transform;

        if (path_line == null)
        {
            path_line = CreateLine("PathLine", parent);
        }
        path_line.gameObject.layer = ResolveOverlayLayer();
        path_line.useWorldSpace = true;

        if (draw_obstacles)
        {
            if (obstacle_root == null)
            {
                obstacle_root = path_root != null ? path_root : transform;
            }
        }
    }

    private Material GetLineMaterial()
    {
        if (line_material != null)
        {
            return line_material;
        }
        if (runtime_material != null)
        {
            return runtime_material;
        }

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            shader = Shader.Find("Universal Render Pipeline/Unlit");
        }
        if (shader == null)
        {
            shader = Shader.Find("Unlit/Color");
        }
        if (shader == null)
        {
            return null;
        }

        runtime_material = new Material(shader);
        runtime_material.name = "SimSyncLine";
        return runtime_material;
    }

    // Debug lines live on the Overlay layer: the onboard camera excludes that
    // layer (its culling mask is set in the scene) while the main view sees it.
    private int ResolveOverlayLayer()
    {
        if (overlay_layer < 0)
        {
            overlay_layer = LayerMask.NameToLayer(OverlayLayerName);
            if (overlay_layer < 0)
            {
                Debug.LogWarning(
                    $"SimSync: layer '{OverlayLayerName}' not found; debug lines stay on Default.",
                    this);
                overlay_layer = 0;
            }
        }
        return overlay_layer;
    }

    private LineRenderer CreateLine(string line_name, Transform parent)
    {
        GameObject go = new GameObject(line_name);
        go.layer = ResolveOverlayLayer();
        go.transform.SetParent(parent, false);
        LineRenderer line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.alignment = LineAlignment.View;
        line.numCornerVertices = 2;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        Material material = GetLineMaterial();
        if (material != null)
        {
            line.sharedMaterial = material;
        }
        line.enabled = false;
        return line;
    }

    private void TakeControl()
    {
        if (control_taken)
        {
            return;
        }
        control_taken = true;

        // The simulator owns the stones, so the trigger-based fake grabs must
        // not erase them behind its back.
        DisableSuctionCups();
        DisableDriveScript();

        // The robot keeps an active Rigidbody so it collides with loose stones
        // (and the manually driven opponent) instead of being kinematic.
        PrepareRobotBody();
        if (opponent_manual)
        {
            PrepareOpponentBody();
        }
        else
        {
            FreezeBody(opponent != null ? opponent.gameObject : null);
        }
        ResetStoneAssignments();
    }

    private void CacheSuctionCups()
    {
        if (suction_cups != null && suction_cups.Length > 0 && suction_cup_colliders != null)
        {
            bool valid = true;
            for (int i = 0; i < suction_cups.Length; i++)
            {
                if (suction_cups[i] == null)
                {
                    valid = false;
                    break;
                }
            }
            if (valid)
            {
                return;
            }
        }

        // Prefer the robot hierarchy, but fall back to a scene lookup so a
        // missing/stale robot reference cannot leave the cups armed.
        SuctionCup[] found = null;
        if (robot != null)
        {
            found = robot.GetComponentsInChildren<SuctionCup>(true);
        }
        if (found == null || found.Length == 0)
        {
            found = FindObjectsByType<SuctionCup>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        }
        suction_cups = found ?? new SuctionCup[0];

        suction_cup_was_enabled = new bool[suction_cups.Length];
        List<Collider> colliders = new List<Collider>();
        for (int i = 0; i < suction_cups.Length; i++)
        {
            suction_cup_was_enabled[i] = suction_cups[i] != null && suction_cups[i].enabled;
            if (suction_cups[i] != null)
            {
                colliders.AddRange(suction_cups[i].GetComponents<Collider>());
            }
        }

        suction_cup_colliders = colliders.ToArray();
        suction_collider_was_enabled = new bool[suction_cup_colliders.Length];
        for (int i = 0; i < suction_cup_colliders.Length; i++)
        {
            suction_collider_was_enabled[i] = suction_cup_colliders[i] != null &&
                                              suction_cup_colliders[i].enabled;
        }
    }

    private void DisableSuctionCups()
    {
        CacheSuctionCups();
        if (suction_cups_disabled)
        {
            return;
        }
        EnsureSuctionCupsDisabled();
    }

    // Idempotent: also called every tick so the cups stay off even if a script
    // reload restores the pre-Play component state behind TakeControl's back.
    private void EnsureSuctionCupsDisabled()
    {
        CacheSuctionCups();
        if (suction_cups == null)
        {
            return;
        }
        suction_cups_disabled = true;

        for (int i = 0; i < suction_cups.Length; i++)
        {
            SuctionCup cup = suction_cups[i];
            if (cup == null)
            {
                continue;
            }
            // Hide any fake-grab stone even if the component itself was already
            // disabled (a held child can survive a scene backup restore).
            cup.Release();
            if (cup.enabled)
            {
                cup.enabled = false;
            }
        }
        if (suction_cup_colliders == null)
        {
            return;
        }
        for (int i = 0; i < suction_cup_colliders.Length; i++)
        {
            Collider cup_collider = suction_cup_colliders[i];
            if (cup_collider != null && cup_collider.enabled)
            {
                cup_collider.enabled = false;
            }
        }
    }

    private void EnableSuctionCups()
    {
        if (!suction_cups_disabled || suction_cups == null)
        {
            return;
        }
        suction_cups_disabled = false;

        for (int i = 0; i < suction_cups.Length; i++)
        {
            if (suction_cups[i] != null)
            {
                suction_cups[i].enabled = suction_cup_was_enabled[i];
            }
        }
        for (int i = 0; i < suction_cup_colliders.Length; i++)
        {
            if (suction_cup_colliders[i] != null)
            {
                suction_cup_colliders[i].enabled = suction_collider_was_enabled[i];
            }
        }
    }

    // Undo the scene ownership changes so the next Play session starts from
    // the serialized state. This also drops cached component arrays: with
    // Enter Play Mode reloads disabled they would otherwise keep referencing
    // destroyed objects and skip disabling the new suction cups.
    private void ReleaseControl()
    {
        if (!control_taken)
        {
            return;
        }
        control_taken = false;
        EnableSuctionCups();
        EnableDriveScript();

        suction_cups = null;
        suction_cup_colliders = null;
        suction_cup_was_enabled = null;
        suction_collider_was_enabled = null;
        drive_scripts = null;
        drive_script_was_enabled = null;
        ClearStoneBindings();
        obstacle_lines.Clear();
        obstacle_root = null;
        runtime_material = null;
    }

    private void DisableDriveScript()
    {
        if (robot == null || drive_scripts_disabled)
        {
            return;
        }
        drive_scripts_disabled = true;

        // Robot.cs drives the Rigidbody from input and re-applies its rotation
        // every FixedUpdate; once the simulator owns the robot it must not run.
        drive_scripts = robot.GetComponentsInChildren<Robot>(true);
        drive_script_was_enabled = new bool[drive_scripts.Length];
        for (int i = 0; i < drive_scripts.Length; i++)
        {
            drive_script_was_enabled[i] = drive_scripts[i] != null && drive_scripts[i].enabled;
            if (drive_scripts[i] != null)
            {
                drive_scripts[i].enabled = false;
            }
        }
    }

    private void EnableDriveScript()
    {
        if (!drive_scripts_disabled || drive_scripts == null)
        {
            drive_scripts_disabled = false;
            return;
        }
        drive_scripts_disabled = false;
        for (int i = 0; i < drive_scripts.Length; i++)
        {
            if (drive_scripts[i] != null && drive_script_was_enabled != null &&
                i < drive_script_was_enabled.Length)
            {
                drive_scripts[i].enabled = drive_script_was_enabled[i];
            }
        }
    }

    private void PrepareRobotBody()
    {
        if (robot == null)
        {
            return;
        }
        if (robot_body == null)
        {
            robot_body = robot.GetComponent<Rigidbody>();
        }
        if (robot_body == null)
        {
            return;
        }
        robot_body.isKinematic = false;
        robot_body.useGravity = false;
        robot_body.constraints = RigidbodyConstraints.FreezePositionY |
                                 RigidbodyConstraints.FreezeRotationX |
                                 RigidbodyConstraints.FreezeRotationZ;
        robot_body.interpolation = RigidbodyInterpolation.None;
    }

    private void PrepareOpponentBody()
    {
        if (opponent == null)
        {
            return;
        }
        if (!opponent.gameObject.activeSelf)
        {
            opponent.gameObject.SetActive(true);
        }
        foreach (Rigidbody body in opponent.GetComponentsInChildren<Rigidbody>(true))
        {
            body.useGravity = false;
            body.isKinematic = false;
            body.constraints = RigidbodyConstraints.FreezePositionY |
                               RigidbodyConstraints.FreezeRotationX |
                               RigidbodyConstraints.FreezeRotationZ;
            body.interpolation = RigidbodyInterpolation.None;
        }
    }

    private void FreezeBody(GameObject target)
    {
        if (target == null)
        {
            return;
        }
        foreach (Rigidbody body in target.GetComponentsInChildren<Rigidbody>(true))
        {
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.isKinematic = true;
            body.useGravity = false;
            // The scene's constraints are expressed in the tilted inertia frame,
            // so clear them: a kinematic body should take the sim pose verbatim.
            body.constraints = RigidbodyConstraints.None;
            body.interpolation = RigidbodyInterpolation.None;
        }
    }

    private static void SetWorldPose(Transform target, Vector3 position, Quaternion rotation)
    {
        if (target == null)
        {
            return;
        }

        Rigidbody body = target.GetComponent<Rigidbody>();
        if (body != null)
        {
            body.position = position;
            body.rotation = rotation;
        }
        target.position = position;
        target.rotation = rotation;
    }

    private void ApplyCurrentState()
    {
        ApplyTeamTags(info.color_team);

        if (robot != null)
        {
            SetWorldPose(
                robot,
                ToWorld((float)info.robot_x, (float)info.robot_y, robot.position.y),
                HeadingToRotation((float)info.robot_a, heading_offset));
            if (robot_body != null && !robot_body.isKinematic)
            {
                robot_body.linearVelocity = new Vector3(
                    (float)info.vel_x * position_scale,
                    0f,
                    (float)info.vel_y * position_scale);
                robot_body.angularVelocity = new Vector3(
                    0f,
                    -(float)info.vel_a * Mathf.Deg2Rad,
                    0f);
            }
        }

        if (!opponent_manual)
        {
            ApplyOpponent((float)info.opponent_x, (float)info.opponent_y, (float)info.opponent_a);
        }

        int stone_count = SimNative.sim_embed_get_stones(stone_buffer, stone_buffer.Length);
        ApplyStones(stone_count);

        int path_count = SimNative.sim_embed_get_path(
            path_buffer,
            path_buffer.Length,
            out int found,
            out double _);
        ApplyPath(path_count, found != 0);

        if (draw_obstacles)
        {
            ApplyObstacles(SimNative.sim_embed_obstacle_count());
        }
    }

    private void ApplyOpponent(float x, float y, float a)
    {
        if (opponent == null)
        {
            return;
        }

        // The robot reports OPPONENT_POS_UNKNOWN (x = 3000) until the opponent
        // is seen; keep the model hidden rather than parking it off the table.
        bool visible = x < OpponentUnknownX;
        if (opponent.gameObject.activeSelf != visible)
        {
            opponent.gameObject.SetActive(visible);
        }
        if (!visible)
        {
            return;
        }

        SetOpponentPose(x, y, a);
    }

    private void SetOpponentPose(float x, float y, float a)
    {
        if (opponent == null)
        {
            return;
        }
        SetWorldPose(
            opponent,
            ToWorld(x, y, opponent.position.y),
            HeadingToRotation(a, heading_offset));
    }

    // Each robot carries both tag meshes so the team side can be swapped by
    // toggling the active child; the opponent always shows the opposite colour.
    private void ApplyTeamTags(int color)
    {
        if (color != 1 && color != 2)
        {
            return;
        }
        bool blue = color == 1;
        SetTagActive(robot_blue_tag, blue);
        SetTagActive(robot_yellow_tag, !blue);
        SetTagActive(opponent_blue_tag, !blue);
        SetTagActive(opponent_yellow_tag, blue);
    }

    private static void SetTagActive(Transform tag, bool active)
    {
        if (tag != null && tag.gameObject.activeSelf != active)
        {
            tag.gameObject.SetActive(active);
        }
    }

    private void HandleOpponentSideSwitch()
    {
        int color = info.color_team;
        bool switched = last_color_team >= 1 && color >= 1 && color != last_color_team;
        last_color_team = color;
        if (!switched || !opponent_manual || opponent == null)
        {
            return;
        }

        // Team toggle restarted the match on the other side; move the manually
        // driven opponent to the mirrored starting zone as well.
        float x = (float)info.opponent_x;
        float y = (float)info.opponent_y;
        float a = (float)info.opponent_a;
        if (x >= OpponentUnknownX)
        {
            if (color == 2)
            {
                x = 0f;
                y = 1250f;
                a = -90f;
            }
            else
            {
                x = 0f;
                y = -1250f;
                a = 90f;
            }
        }
        SetOpponentPose(x, y, a);
        if (opponent_body != null)
        {
            opponent_body.linearVelocity = Vector3.zero;
            opponent_body.angularVelocity = Vector3.zero;
        }
    }

    private void PushOpponentToSim()
    {
        if (opponent == null || Mathf.Abs(position_scale) < 1e-9f)
        {
            return;
        }
        Vector3 position = opponent_body != null ? opponent_body.position : opponent.position;
        float yaw = opponent_body != null
            ? opponent_body.rotation.eulerAngles.y
            : opponent.eulerAngles.y;
        float x_mm = position.x / position_scale;
        float y_mm = position.z / position_scale;
        float a_deg = Mathf.DeltaAngle(0f, heading_offset - yaw);
        SimNative.sim_embed_set_opponent(x_mm, y_mm, a_deg);
    }

    private static bool IsLooseStoneKind(int kind)
    {
        // 1 = loose on table, 2 = wall zone, 3 = tower zone. Quarry stones and
        // stones carried by the robot stay pose-driven by the simulator.
        return kind == 1 || kind == 2 || kind == 3;
    }

    // Stones are matched by their container identity (kind, zone, slot) so the
    // snapshot ordering can change when a stone is picked up or built without
    // swapping the physics objects. Loose stones are owned by Unity physics;
    // their poses are pushed back to the simulator before each tick.
    private void ApplyStones(int count)
    {
        int available = Mathf.Min(count, stone_buffer.Length);
        seen_stone_keys.Clear();
        for (int i = 0; i < available; i++)
        {
            SimNative.SimStone pose = stone_buffer[i];
            seen_stone_keys.Add(new StoneKey(pose.kind, pose.zone, pose.slot));
        }

        // Free transforms whose stone disappeared before binding new keys, so
        // picked-up stones hand their existing objects to carried/built stones
        // instead of growing the pool.
        ReleaseStaleStoneBindings();

        for (int i = 0; i < available; i++)
        {
            SimNative.SimStone pose = stone_buffer[i];
            StoneKey key = new StoneKey(pose.kind, pose.zone, pose.slot);

            if (!stone_bindings.TryGetValue(key, out Transform stone) || stone == null)
            {
                stone = AcquirePoolStone();
                if (stone == null)
                {
                    continue;
                }
                stone_bindings[key] = stone;
                ConfigureStoneBody(stone, IsLooseStoneKind(pose.kind));
                PlaceStoneFromSim(stone, pose);
                continue;
            }

            if (!stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(true);
            }
            if (!IsLooseStoneKind(pose.kind))
            {
                PlaceStoneFromSim(stone, pose);
            }
        }
    }

    private void PlaceStoneFromSim(Transform stone, SimNative.SimStone pose)
    {
        float height = (pose.vertical != 0 ? 0.160f : stone_base_height) +
                       pose.heightLevel * stone_height_step;
        Quaternion heading = HeadingToRotation((float)pose.a, stone_heading_offset);
        if (pose.vertical != 0)
        {
            // Stone stands on its long edge: tilt its +Z length axis to +Y
            // before applying the table heading.
            heading = heading * Quaternion.Euler(90f, 0f, 0f);
        }
        SetWorldPose(stone, ToWorld((float)pose.x, (float)pose.y, height), heading);
    }

    private void ConfigureStoneBody(Transform stone, bool loose)
    {
        if (stone == null)
        {
            return;
        }
        if (!stone.gameObject.activeSelf)
        {
            stone.gameObject.SetActive(true);
        }
        Rigidbody body = stone.GetComponent<Rigidbody>();
        if (!loose)
        {
            FreezeBody(stone.gameObject);
            return;
        }
        if (body == null)
        {
            return;
        }
        body.isKinematic = false;
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.useGravity = true;
        body.constraints = RigidbodyConstraints.None;
        body.interpolation = RigidbodyInterpolation.None;
        body.WakeUp();
    }

    private Transform AcquirePoolStone()
    {
        while (free_stones.Count > 0)
        {
            int last = free_stones.Count - 1;
            Transform stone = free_stones[last];
            free_stones.RemoveAt(last);
            if (stone != null)
            {
                return stone;
            }
        }
        Transform created = CreateStoneInstance($"SimStone ({stone_pool.Count})");
        if (created != null)
        {
            stone_pool.Add(created);
        }
        return created;
    }

    private void ReleaseStaleStoneBindings()
    {
        stale_stone_keys.Clear();
        foreach (StoneKey key in stone_bindings.Keys)
        {
            if (!seen_stone_keys.Contains(key))
            {
                stale_stone_keys.Add(key);
            }
        }
        foreach (StoneKey key in stale_stone_keys)
        {
            Transform stone = stone_bindings[key];
            stone_bindings.Remove(key);
            if (stone == null)
            {
                continue;
            }
            if (stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(false);
            }
            FreezeBody(stone.gameObject);
            free_stones.Add(stone);
        }
    }

    private void ResetStoneAssignments()
    {
        ClearStoneBindings();
        foreach (Transform stone in stone_pool)
        {
            if (stone == null)
            {
                continue;
            }
            if (stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(false);
            }
            FreezeBody(stone.gameObject);
            free_stones.Add(stone);
        }
    }

    private void ClearStoneBindings()
    {
        stone_bindings.Clear();
        seen_stone_keys.Clear();
        stale_stone_keys.Clear();
        free_stones.Clear();
    }

    private void PushLooseStonesToSim()
    {
        if (Mathf.Abs(position_scale) < 1e-9f)
        {
            return;
        }
        foreach (KeyValuePair<StoneKey, Transform> pair in stone_bindings)
        {
            StoneKey key = pair.Key;
            if (!IsLooseStoneKind(key.kind))
            {
                continue;
            }
            Transform stone = pair.Value;
            if (stone == null || !stone.gameObject.activeInHierarchy)
            {
                continue;
            }
            Vector3 position = stone.position;
            Rigidbody body = stone.GetComponent<Rigidbody>();
            if (body != null)
            {
                position = body.position;
            }

            // Recover the table heading from the stone's local +X axis projected
            // on the table plane; this also works when a stone stands upright.
            Vector3 right = stone.right;
            right.y = 0f;
            float yaw = 0f;
            if (right.sqrMagnitude > 1e-6f)
            {
                yaw = Mathf.Atan2(-right.z, right.x) * Mathf.Rad2Deg;
            }
            else
            {
                Vector3 forward = stone.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude > 1e-6f)
                {
                    yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
                }
            }

            float x_mm = position.x / position_scale;
            float y_mm = position.z / position_scale;
            float a_deg = Mathf.DeltaAngle(0f, heading_offset - yaw);
            SimNative.sim_embed_set_stone(key.kind, key.zone, key.slot, x_mm, y_mm, a_deg);
        }
    }

    private Transform CreateStoneInstance(string stone_name)
    {
        Transform parent = loose_stone_root != null ? loose_stone_root : transform;
        GameObject instance;

        if (loose_stone_prefab != null)
        {
            instance = Instantiate(loose_stone_prefab, parent, false);
        }
        else
        {
            // Fallback so the script still shows stones without a prefab.
            instance = GameObject.CreatePrimitive(PrimitiveType.Cube);
            instance.transform.SetParent(parent, false);
            instance.transform.localScale = new Vector3(0.11f, 0.11f, 0.32f);
        }

        instance.name = stone_name;
        FreezeBody(instance);
        return instance.transform;
    }

    private void ApplyPath(int count, bool found)
    {
        if (path_line == null)
        {
            return;
        }

        int available = Mathf.Min(count, path_buffer.Length);
        if (available <= 0)
        {
            path_line.positionCount = 0;
            path_line.enabled = false;
            return;
        }

        path_line.enabled = true;
        path_line.widthMultiplier = path_width;
        path_line.loop = false;
        path_line.positionCount = available;
        for (int i = 0; i < available; i++)
        {
            path_line.SetPosition(i, ToWorld((float)path_buffer[i].x, (float)path_buffer[i].y, line_height));
        }

        Color color = found
            ? new Color(0.12f, 0.39f, 1f, 0.9f)
            : new Color(0.59f, 0.59f, 0.59f, 0.9f);
        path_line.startColor = color;
        path_line.endColor = color;
    }

    private void ApplyObstacles(int count)
    {
        for (int i = 0; i < count; i++)
        {
            int corner_count = SimNative.sim_embed_get_obstacle(
                i,
                out int kind,
                corner_buffer,
                corner_buffer.Length);
            int available = Mathf.Min(corner_count, corner_buffer.Length);
            if (available <= 0)
            {
                continue;
            }

            LineRenderer line = EnsureObstacleLine(i);
            if (line == null)
            {
                continue;
            }
            if (!line.enabled)
            {
                line.enabled = true;
            }
            line.widthMultiplier = obstacle_width;
            line.loop = true;
            line.positionCount = available;
            for (int c = 0; c < available; c++)
            {
                line.SetPosition(
                    c,
                    ToWorld((float)corner_buffer[c].x, (float)corner_buffer[c].y, line_height));
            }
            Color color = ObstacleColor(kind);
            line.startColor = color;
            line.endColor = color;
        }

        for (int i = count; i < obstacle_lines.Count; i++)
        {
            LineRenderer line = obstacle_lines[i];
            if (line != null && line.enabled)
            {
                line.enabled = false;
            }
        }
    }

    private LineRenderer EnsureObstacleLine(int index)
    {
        while (obstacle_lines.Count <= index)
        {
            LineRenderer line = CreateLine($"Obstacle ({obstacle_lines.Count})", obstacle_root);
            if (line == null)
            {
                return null;
            }
            obstacle_lines.Add(line);
        }
        if (obstacle_lines[index] == null)
        {
            obstacle_lines[index] = CreateLine($"Obstacle ({index})", obstacle_root);
        }
        return obstacle_lines[index];
    }

    private static Color ObstacleColor(int kind)
    {
        switch (kind)
        {
            case 0: return new Color(0.31f, 0.90f, 0.47f, 0.95f); // quarry
            case 1: return new Color(0.98f, 0.82f, 0.20f, 0.95f); // loose
            case 2: return new Color(0.82f, 0.47f, 0.16f, 0.95f); // wall
            case 3: return new Color(0.67f, 0.39f, 0.82f, 0.95f); // tower
            case 4: return new Color(0.55f, 0.55f, 0.55f, 0.70f); // corner
            case 5: return new Color(1f, 0f, 0f, 0.95f);          // opponent
            default: return new Color(1f, 0f, 0f, 0.95f);
        }
    }

    private Vector3 ToWorld(float x_mm, float y_mm, float height)
    {
        return new Vector3(x_mm * position_scale, height, y_mm * position_scale);
    }

    private static Quaternion HeadingToRotation(float heading_deg, float offset_deg)
    {
        return Quaternion.Euler(0f, offset_deg - heading_deg, 0f);
    }

    private struct StoneKey : IEquatable<StoneKey>
    {
        public readonly int kind;
        public readonly int zone;
        public readonly int slot;

        public StoneKey(int kind, int zone, int slot)
        {
            this.kind = kind;
            this.zone = zone;
            this.slot = slot;
        }

        public bool Equals(StoneKey other)
        {
            return kind == other.kind && zone == other.zone && slot == other.slot;
        }

        public override bool Equals(object obj)
        {
            return obj is StoneKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = kind;
                hash = hash * 397 + zone;
                hash = hash * 397 + slot;
                return hash;
            }
        }
    }
}
