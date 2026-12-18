using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// Pulls the live robot state from the robot program's REST API (or from the
/// CDFR2027 Action Simulator, which serves the same API) and applies it to the
/// Unity scene: robot pose, opponent, game elements and the planned path.
///
/// Table coordinates are millimetres with X forward and Y left, heading in
/// degrees counter-clockwise. In Unity those map to X and Z (1 mm = 1 m /
/// 1000) and a Y rotation of -heading: the robot and stone prefabs have their
/// forward along local +X.
/// </summary>
public class RestApiSync : MonoBehaviour
{
    [Serializable]
    public class Vec2
    {
        public float x;
        public float y;
    }

    [Serializable]
    public class Pose
    {
        public float x;
        public float y;
        public float a;
    }

    [Serializable]
    public class RobotInfo
    {
        public int state;
        public int colorTeam;
        public bool mastStatus;
        public int calibrationAge;
    }

    [Serializable]
    public class Quarry
    {
        public float x;
        public float y;
        public float a;
        public int nb;
        public bool taken;
    }

    [Serializable]
    public class LooseStone
    {
        public float x;
        public float y;
        public float a;
        public int level;
        public bool vertical;
        public bool carrying;
    }

    [Serializable]
    public class TableState
    {
        public Pose opponentPos;
        public float startTime;
        public Quarry[] quarry;
        public LooseStone[] looseStones;
    }

    [Serializable]
    public class PathPoint
    {
        public float x;
        public float y;
        public float a;
    }

    [Serializable]
    public class PathObstacle
    {
        public string kind;
        public Vec2[] corners;
    }

    [Serializable]
    public class Pathfinding
    {
        public bool found;
        public float length_mm;
        public PathPoint[] path;
        public Vec2[] robot;
        public PathObstacle[] obstacles;
    }

    [Serializable]
    public class GlobalState
    {
        public int status;
        public RobotInfo robot;
        public TableState table;
        public Pose pos;
        public Pose target_pos;
        public Pathfinding pathfinding;
    }

    [Serializable]
    public class ObjectPose
    {
        public float x;
        public float y;
        public float z;
        public float roll;
        public float pitch;
        public float yaw;
    }

    [Serializable]
    public class ObjectsResponse
    {
        public ObjectPose[] objects;
    }

    // Mirrors StoneObject from the robot's structs.hpp.
    [Serializable]
    public class StonePose
    {
        public float x;
        public float y;
        public float a;
        public int heightLevel;
        public bool vertical;
        public bool carrying;
    }

    [Serializable]
    public class StonesResponse
    {
        public StonePose[] stones;
    }

    [Header("REST API")]
    [SerializeField] private string base_url = "http://localhost:8080";
    [SerializeField] private float poll_interval = 0.1f;
    [SerializeField] private float request_timeout = 2f;

    public string BaseUrl => base_url;

    [Header("Robot and opponent")]
    [SerializeField] private Transform robot;
    [SerializeField] private Transform opponent;
    [SerializeField] private string robot_name = "Robot";
    [SerializeField] private string opponent_name = "RCVA (1)";

    [Header("Game elements")]
    [Tooltip("Quarry stones ordered as quarry * 3 + level (3 levels per quarry).")]
    [SerializeField] private Transform[] quarry_stones = new Transform[0];
    [Tooltip("Additional stones (castles, table) used by the /objects pool.")]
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
    [Tooltip("Make synced bodies kinematic once the API answers, so Unity physics cannot fight the API positions. Without communication the scene is left untouched.")]
    [SerializeField] private bool freeze_physics = true;

    [Header("Robot smoothing")]
    [Tooltip("Extrapolate the robot pose every frame from the API velocity between polls.")]
    [SerializeField] private bool extrapolate_robot = true;
    [Tooltip("Seconds without an API pose before extrapolation stops.")]
    [SerializeField] private float robot_stale_timeout = 0.75f;
    [SerializeField] private float robot_max_speed = 3f;
    [SerializeField] private float robot_max_angular_speed = 720f;

    private const float OpponentUnknownX = 2000f;

    private readonly List<Transform> loose_pool = new List<Transform>();
    private readonly List<Transform> stone_pool = new List<Transform>();
    private readonly List<LineRenderer> obstacle_lines = new List<LineRenderer>();
    private Transform obstacle_root;
    private Material runtime_material;
    private bool connected;
    private bool has_logged_error;
    private bool control_taken;
    private bool has_logged_objects_error;

    // Suction cup triggers are disabled while the API owns the stones.
    private SuctionCup[] suction_cups;
    private Collider[] suction_cup_colliders;
    private bool[] suction_cup_was_enabled;
    private bool[] suction_collider_was_enabled;
    private bool suction_cups_disabled;

    // Background polling thread: it only performs HTTP requests and hands raw
    // JSON strings to the main thread through this lock.
    private readonly object snapshot_lock = new object();
    private Thread poll_thread;
    private volatile bool poll_running;
    private long snapshot_seq;
    private long consumed_seq;
    private string pending_global_json;
    private string pending_stones_json;
    private string pending_objects_json;
    private bool pending_failed;
    private string pending_error;
    private bool pending_objects_failed;

    // Per-frame robot dead-reckoning from the last two API poses.
    private bool have_robot_pose;
    private Vector3 last_robot_api_pos;
    private float last_robot_api_yaw;
    private float last_robot_sample_time;
    private float last_robot_pose_time;
    private Vector3 robot_render_position;
    private float robot_render_yaw;
    private Vector3 robot_linear_velocity;
    private float robot_angular_velocity;
    private int last_robot_pose_frame = -1;

    private void Awake()
    {
        ResolveLinks();
        PrepareVisualisation();
        BuildStonePool();
    }

    private void BuildStonePool()
    {
        AddStones(quarry_stones);
        AddStones(extra_stones);
        AddStones(loose_stones);

        if (loose_stones != null)
        {
            foreach (Transform stone in loose_stones)
            {
                if (stone != null)
                {
                    loose_pool.Add(stone);
                }
            }
        }
    }

    private void AddStones(Transform[] stones)
    {
        if (stones == null)
        {
            return;
        }
        foreach (Transform stone in stones)
        {
            if (stone != null && !stone_pool.Contains(stone))
            {
                stone_pool.Add(stone);
            }
        }
    }

    private void OnEnable()
    {
        if (poll_thread != null && poll_thread.IsAlive)
        {
            return;
        }
        poll_running = true;
        poll_thread = new Thread(PollThread)
        {
            IsBackground = true,
            Name = "RestApiSyncPoll",
        };
        poll_thread.Start();
    }

    private void OnDisable()
    {
        poll_running = false;
        if (poll_thread != null)
        {
            poll_thread.Join(150);
            poll_thread = null;
        }
    }

    private void Update()
    {
        ConsumePendingSnapshot();
        UpdateRobotExtrapolation();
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
    }

    private void PrepareVisualisation()
    {
        Transform parent = path_root != null ? path_root : transform;

        if (path_line == null)
        {
            path_line = CreateLine("PathLine", parent);
        }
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
        runtime_material.name = "RestApiSyncLine";
        return runtime_material;
    }

    private LineRenderer CreateLine(string line_name, Transform parent)
    {
        GameObject go = new GameObject(line_name);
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

        // The API owns the stones from now on, so the trigger-based fake grabs
        // must not erase them behind its back.
        DisableSuctionCups();
        DisableDriveScript();

        if (!freeze_physics)
        {
            return;
        }

        FreezeBody(robot != null ? robot.gameObject : null);
        FreezeBody(opponent != null ? opponent.gameObject : null);
        foreach (Transform stone in stone_pool)
        {
            if (stone != null)
            {
                FreezeBody(stone.gameObject);
            }
        }
    }

    private void CacheSuctionCups()
    {
        if (robot == null || suction_cups != null)
        {
            return;
        }

        suction_cups = robot.GetComponentsInChildren<SuctionCup>(true);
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
        if (robot == null)
        {
            return;
        }
        CacheSuctionCups();
        if (suction_cups_disabled)
        {
            return;
        }
        suction_cups_disabled = true;

        for (int i = 0; i < suction_cups.Length; i++)
        {
            if (suction_cups[i] != null)
            {
                suction_cups[i].Release();
                suction_cups[i].enabled = false;
            }
        }
        for (int i = 0; i < suction_cup_colliders.Length; i++)
        {
            if (suction_cup_colliders[i] != null)
            {
                suction_cup_colliders[i].enabled = false;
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

    private void DisableDriveScript()
    {
        if (robot == null)
        {
            return;
        }

        // Robot.cs drives the Rigidbody from input and re-applies its rotation
        // every FixedUpdate; once the API owns the robot it must not run.
        foreach (Robot drive in robot.GetComponentsInChildren<Robot>(true))
        {
            drive.enabled = false;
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
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.isKinematic = true;
            body.useGravity = false;
            // The scene's constraints are expressed in the tilted inertia frame,
            // so clear them: a kinematic body should take the API pose verbatim.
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

        // Move the Rigidbody as well as the Transform so physics and scripts
        // reading Rigidbody.rotation see the new pose immediately.
        Rigidbody body = target.GetComponent<Rigidbody>();
        if (body != null)
        {
            body.position = position;
            body.rotation = rotation;
        }
        target.position = position;
        target.rotation = rotation;
    }

    // Runs on a worker thread: only HTTP + string handling, no Unity API.
    private void PollThread()
    {
        string root = string.IsNullOrEmpty(base_url) ? "" : base_url.TrimEnd('/');
        int timeout_ms = Math.Max(200, (int)(request_timeout * 1000f));
        int interval_ms = Math.Max(10, (int)(poll_interval * 1000f));

        while (poll_running)
        {
            DateTime start = DateTime.UtcNow;
            string error = null;
            string global_json = HttpGet(root + "/get_global", timeout_ms, out error);

            string stones_json = null;
            string objects_json = null;
            bool objects_failed = false;
            if (global_json != null)
            {
                stones_json = HttpGet(root + "/stones", timeout_ms, out error);
                objects_failed = stones_json == null;
                if (objects_failed)
                {
                    objects_json = HttpGet(root + "/objects", timeout_ms, out error);
                    objects_failed = objects_json == null;
                }
            }

            lock (snapshot_lock)
            {
                pending_global_json = global_json;
                pending_stones_json = stones_json;
                pending_objects_json = objects_json;
                pending_failed = global_json == null;
                pending_error = error;
                pending_objects_failed = objects_failed;
                snapshot_seq++;
            }

            int elapsed_ms = (int)(DateTime.UtcNow - start).TotalMilliseconds;
            int remaining_ms = interval_ms - elapsed_ms;
            while (poll_running && remaining_ms > 0)
            {
                int chunk = Math.Min(remaining_ms, 50);
                Thread.Sleep(chunk);
                remaining_ms -= chunk;
            }
        }
    }

    private static string HttpGet(string url, int timeout_ms, out string error)
    {
        error = null;
        try
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeout_ms;
            request.ReadWriteTimeout = timeout_ms;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            {
                int status = (int)response.StatusCode;
                if (status < 200 || status >= 300)
                {
                    error = $"HTTP {status}";
                    return null;
                }
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return null;
        }
    }

    // Main-thread side of the poll thread: parse and apply the newest snapshot.
    private void ConsumePendingSnapshot()
    {
        string global_json;
        string stones_json;
        string objects_json;
        bool failed;
        string error;
        bool objects_failed;

        lock (snapshot_lock)
        {
            if (snapshot_seq == consumed_seq)
            {
                return;
            }
            consumed_seq = snapshot_seq;
            global_json = pending_global_json;
            stones_json = pending_stones_json;
            objects_json = pending_objects_json;
            failed = pending_failed;
            error = pending_error;
            objects_failed = pending_objects_failed;
        }

        if (failed)
        {
            if (connected || !has_logged_error)
            {
                connected = false;
                has_logged_error = true;
                EnableSuctionCups();
                Debug.LogWarning($"RestApiSync: request to {base_url} failed: {error}", this);
            }
            return;
        }

        GlobalState state = null;
        try
        {
            state = JsonUtility.FromJson<GlobalState>(global_json);
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"RestApiSync: invalid JSON from /get_global: {exception.Message}", this);
        }
        if (state == null)
        {
            return;
        }

        StonesResponse stones = null;
        if (stones_json != null)
        {
            try
            {
                stones = JsonUtility.FromJson<StonesResponse>(stones_json);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"RestApiSync: invalid JSON from /stones: {exception.Message}", this);
            }
        }

        ObjectsResponse objects = null;
        if (stones == null && objects_json != null)
        {
            try
            {
                objects = JsonUtility.FromJson<ObjectsResponse>(objects_json);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"RestApiSync: invalid JSON from /objects: {exception.Message}", this);
            }
        }

        if (objects_failed && !has_logged_objects_error)
        {
            has_logged_objects_error = true;
            Debug.LogWarning(
                $"RestApiSync: /stones and /objects unavailable, falling back to table stones: {error}",
                this);
        }

        ApplyState(state, stones, stones != null, objects, objects != null);

        if (!connected)
        {
            connected = true;
            has_logged_error = false;
            DisableSuctionCups();
            Debug.Log($"RestApiSync: connected to {base_url}", this);
        }
    }

    private void ApplyState(
        GlobalState state,
        StonesResponse stones,
        bool have_stones,
        ObjectsResponse objects,
        bool have_objects)
    {
        // Only take ownership of the scene once the simulator answers: without
        // communication the scene is left untouched (manual driving).
        TakeControl();

        if (state.pos != null && robot != null)
        {
            ApplyRobotPose(state.pos);
        }

        if (have_stones)
        {
            ApplyStones(stones);
        }
        else if (have_objects)
        {
            ApplyObjects(objects);
        }

        if (state.table != null)
        {
            ApplyOpponent(state.table.opponentPos);
            if (!have_stones && !have_objects)
            {
                ApplyQuarries(state.table.quarry);
                ApplyLooseStones(state.table.looseStones);
            }
        }

        if (state.pathfinding != null)
        {
            ApplyPath(state.pathfinding);
            if (draw_obstacles)
            {
                ApplyObstacles(state.pathfinding.obstacles);
            }
        }
    }

    private void ApplyRobotPose(Pose pose)
    {
        Vector3 api_position = ToWorld(pose.x, pose.y, robot.position.y);
        float api_yaw = heading_offset - pose.a;
        float now = Time.time;

        if (have_robot_pose)
        {
            float dt = now - last_robot_sample_time;
            if (dt > 1e-4f)
            {
                Vector3 measured_velocity = (api_position - last_robot_api_pos) / dt;
                measured_velocity.y = 0f;
                robot_linear_velocity = Vector3.ClampMagnitude(measured_velocity, robot_max_speed);

                float measured_angular = Mathf.DeltaAngle(last_robot_api_yaw, api_yaw) / dt;
                robot_angular_velocity = Mathf.Clamp(
                    measured_angular, -robot_max_angular_speed, robot_max_angular_speed);
            }
        }

        last_robot_api_pos = api_position;
        last_robot_api_yaw = api_yaw;
        last_robot_sample_time = now;
        last_robot_pose_time = now;
        have_robot_pose = true;

        robot_render_position = api_position;
        robot_render_yaw = api_yaw;
        last_robot_pose_frame = Time.frameCount;
        SetWorldPose(robot, robot_render_position, Quaternion.Euler(0f, robot_render_yaw, 0f));
    }

    // Advance the robot from the last API velocity every frame, so the 10 Hz
    // polling does not show up as stepped motion.
    private void UpdateRobotExtrapolation()
    {
        if (!extrapolate_robot || !have_robot_pose || robot == null || !connected)
        {
            return;
        }
        if (last_robot_pose_frame == Time.frameCount)
        {
            return;
        }

        float dt = Time.deltaTime;
        if (Time.time - last_robot_pose_time <= robot_stale_timeout && dt > 0f)
        {
            robot_render_position += robot_linear_velocity * dt;
            robot_render_yaw = Mathf.Repeat(robot_render_yaw + robot_angular_velocity * dt + 180f, 360f) - 180f;
        }
        SetWorldPose(robot, robot_render_position, Quaternion.Euler(0f, robot_render_yaw, 0f));
    }

    private void ApplyOpponent(Pose opponent_pose)
    {
        if (opponent == null)
        {
            return;
        }

        // The robot reports OPPONENT_POS_UNKNOWN (x = 3000) until the opponent
        // is seen; keep the model hidden rather than parking it off the table.
        bool visible = opponent_pose != null && opponent_pose.x < OpponentUnknownX;
        if (opponent.gameObject.activeSelf != visible)
        {
            opponent.gameObject.SetActive(visible);
        }
        if (!visible)
        {
            return;
        }

        SetWorldPose(
            opponent,
            ToWorld(opponent_pose.x, opponent_pose.y, opponent.position.y),
            HeadingToRotation(opponent_pose.a, heading_offset));
    }

    private void ApplyQuarries(Quarry[] quarries)
    {
        if (quarries == null || quarry_stones == null)
        {
            return;
        }

        int count = Mathf.Min(quarries.Length, quarry_stones.Length / 3);
        for (int i = 0; i < count; i++)
        {
            int remaining = Mathf.Clamp(quarries[i].nb, 0, 3);
            for (int level = 0; level < 3; level++)
            {
                Transform stone = quarry_stones[i * 3 + level];
                if (stone == null)
                {
                    continue;
                }
                bool visible = level < remaining;
                if (stone.gameObject.activeSelf != visible)
                {
                    stone.gameObject.SetActive(visible);
                }
            }
        }
    }

    private void ApplyLooseStones(LooseStone[] stones)
    {
        int count = stones != null ? stones.Length : 0;
        for (int i = 0; i < count; i++)
        {
            Transform stone = EnsureLooseStone(i);
            if (stone == null)
            {
                continue;
            }
            if (!stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(true);
            }
            float height = stone_base_height + stones[i].level * stone_height_step;
            SetWorldPose(
                stone,
                ToWorld(stones[i].x, stones[i].y, height),
                HeadingToRotation(stones[i].a, stone_heading_offset));
        }

        for (int i = count; i < loose_pool.Count; i++)
        {
            Transform stone = loose_pool[i];
            if (stone != null && stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(false);
            }
        }
    }

    // Full StoneObject list from /stones: every stone in the simulation, with
    // heightLevel, vertical and carrying as defined in structs.hpp.
    private void ApplyStones(StonesResponse response)
    {
        StonePose[] stones = response != null ? response.stones : null;
        int count = stones != null ? stones.Length : 0;
        for (int i = 0; i < count; i++)
        {
            Transform stone = EnsurePoolStone(i);
            if (stone == null)
            {
                continue;
            }
            if (!stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(true);
            }

            StonePose pose = stones[i];
            float height_mm = (pose.vertical ? 160f : 55f) + pose.heightLevel * 110f;
            Quaternion heading = HeadingToRotation(pose.a, stone_heading_offset);
            if (pose.vertical)
            {
                // Stone stands on its long edge: tilt its +Z length axis to +Y
                // before applying the table heading.
                heading = heading * Quaternion.Euler(90f, 0f, 0f);
            }
            SetWorldPose(stone, ToWorld(pose.x, pose.y, height_mm * position_scale), heading);
        }

        DeactivateStonesFrom(count);
    }

    // GameElement list from /objects: fallback when /stones is unavailable.
    private void ApplyObjects(ObjectsResponse response)
    {
        ObjectPose[] objects = response != null ? response.objects : null;
        int count = objects != null ? objects.Length : 0;
        for (int i = 0; i < count; i++)
        {
            Transform stone = EnsurePoolStone(i);
            if (stone == null)
            {
                continue;
            }
            if (!stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(true);
            }

            ObjectPose pose = objects[i];
            SetWorldPose(
                stone,
                ToWorld(pose.x, pose.y, pose.z * position_scale),
                HeadingToRotation(pose.yaw, stone_heading_offset));
        }

        DeactivateStonesFrom(count);
    }

    private void DeactivateStonesFrom(int count)
    {
        for (int i = count; i < stone_pool.Count; i++)
        {
            Transform stone = stone_pool[i];
            if (stone != null && stone.gameObject.activeSelf)
            {
                stone.gameObject.SetActive(false);
            }
        }
    }

    private Transform EnsurePoolStone(int index)
    {
        while (stone_pool.Count <= index)
        {
            Transform created = CreateStoneInstance($"SimStone ({stone_pool.Count})");
            if (created == null)
            {
                return null;
            }
            stone_pool.Add(created);
        }

        Transform stone = stone_pool[index];
        if (stone == null)
        {
            stone = CreateStoneInstance($"SimStone ({index})");
            stone_pool[index] = stone;
        }
        return stone;
    }

    private Transform EnsureLooseStone(int index)
    {
        while (loose_pool.Count <= index)
        {
            Transform created = CreateStoneInstance($"LooseStone ({loose_pool.Count})");
            if (created == null)
            {
                return null;
            }
            loose_pool.Add(created);
        }

        // A stone may have been erased by a suction cup grabbing it.
        Transform stone = loose_pool[index];
        if (stone == null)
        {
            stone = CreateStoneInstance($"LooseStone ({index})");
            loose_pool[index] = stone;
        }
        return stone;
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
        if (freeze_physics)
        {
            FreezeBody(instance);
        }
        return instance.transform;
    }

    private void ApplyPath(Pathfinding pathfinding)
    {
        if (path_line == null)
        {
            return;
        }

        PathPoint[] path = pathfinding.path;
        if (path == null || path.Length == 0)
        {
            path_line.positionCount = 0;
            path_line.enabled = false;
            return;
        }

        path_line.enabled = true;
        path_line.widthMultiplier = path_width;
        path_line.loop = false;
        path_line.positionCount = path.Length;
        for (int i = 0; i < path.Length; i++)
        {
            path_line.SetPosition(i, ToWorld(path[i].x, path[i].y, line_height));
        }

        Color color = pathfinding.found
            ? new Color(0.12f, 0.39f, 1f, 0.9f)
            : new Color(0.59f, 0.59f, 0.59f, 0.9f);
        path_line.startColor = color;
        path_line.endColor = color;
    }

    private void ApplyObstacles(PathObstacle[] obstacles)
    {
        int count = obstacles != null ? obstacles.Length : 0;
        for (int i = 0; i < count; i++)
        {
            PathObstacle obstacle = obstacles[i];
            if (obstacle == null || obstacle.corners == null || obstacle.corners.Length == 0)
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
            line.positionCount = obstacle.corners.Length;
            for (int c = 0; c < obstacle.corners.Length; c++)
            {
                Vec2 corner = obstacle.corners[c];
                line.SetPosition(c, ToWorld(corner.x, corner.y, line_height));
            }
            Color color = ObstacleColor(obstacle.kind);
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
        return obstacle_lines[index];
    }

    private static Color ObstacleColor(string kind)
    {
        switch (kind)
        {
            case "quarry": return new Color(0.31f, 0.90f, 0.47f, 0.95f);
            case "loose": return new Color(0.98f, 0.82f, 0.20f, 0.95f);
            case "opponent": return new Color(1f, 0f, 0f, 0.95f);
            case "corner": return new Color(0.55f, 0.55f, 0.55f, 0.70f);
            case "wall": return new Color(0.82f, 0.47f, 0.16f, 0.95f);
            case "tower": return new Color(0.67f, 0.39f, 0.82f, 0.95f);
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
}
