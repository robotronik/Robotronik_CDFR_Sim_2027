using System.Runtime.InteropServices;

/// <summary>
/// P/Invoke bindings for the embedded Action Simulator shared library
/// (libsim_embed.so, built with `./build.sh lib` in CDFR2027-Action-Simulator).
/// Struct layouts mirror src/sim/sim_embed.h.
/// </summary>
public static class SimNative
{
    private const string LibName = "sim_embed";

    [StructLayout(LayoutKind.Sequential)]
    public struct SimVec2
    {
        public double x;
        public double y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimPathPoint
    {
        public double x;
        public double y;
        public double a;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimStone
    {
        public double x;
        public double y;
        public double a;
        public int heightLevel;
        public int vertical;
        public int carrying;
        public int kind;
        public int zone;
        public int slot;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimRobotInfo
    {
        public double robot_x;
        public double robot_y;
        public double robot_a;
        public double target_x;
        public double target_y;
        public double target_a;
        public double vel_x;
        public double vel_y;
        public double vel_a;
        public double opponent_x;
        public double opponent_y;
        public double opponent_a;
        public double elapsed_ms;
        public int state;
        public int color_team;
        public int mast_status;
        public int calibration_age;
        public int mode;
        public int tick;
        public int finished;
    }

    [DllImport(LibName)] public static extern int sim_embed_create();
    [DllImport(LibName)] public static extern void sim_embed_destroy();
    [DllImport(LibName)] public static extern int sim_embed_create_ok();
    [DllImport(LibName)] public static extern int sim_embed_step();

    [DllImport(LibName)] public static extern int sim_embed_start();
    [DllImport(LibName)] public static extern int sim_embed_pause();
    [DllImport(LibName)] public static extern int sim_embed_stop();
    [DllImport(LibName)] public static extern int sim_embed_reset();
    [DllImport(LibName)] public static extern int sim_embed_set_mode(int mode);
    [DllImport(LibName)] public static extern int sim_embed_get_mode();
    [DllImport(LibName)] public static extern int sim_embed_set_robot_pose(double x, double y, double a);
    [DllImport(LibName)] public static extern int sim_embed_set_opponent(double x, double y, double a);
    [DllImport(LibName)] public static extern int sim_embed_set_robot_color(int color);
    [DllImport(LibName)] public static extern int sim_embed_set_stone(
        int kind,
        int zone,
        int slot,
        double x,
        double y,
        double a);

    [DllImport(LibName)] public static extern int sim_embed_get_info(out SimRobotInfo info);
    [DllImport(LibName)] public static extern int sim_embed_get_stones([Out] SimStone[] stones, int capacity);
    [DllImport(LibName)] public static extern int sim_embed_get_path(
        [Out] SimPathPoint[] points,
        int capacity,
        out int found,
        out double length_mm);
    [DllImport(LibName)] public static extern int sim_embed_obstacle_count();
    [DllImport(LibName)] public static extern int sim_embed_get_obstacle(
        int index,
        out int kind,
        [Out] SimVec2[] corners,
        int max_corners);
}
