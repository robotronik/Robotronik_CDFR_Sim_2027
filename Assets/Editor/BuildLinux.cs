using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Batch-mode Linux player build entry point:
/// Unity -batchmode -nographics -quit -projectPath ... -executeMethod BuildLinux.Build
/// Set UNITY_BUILD_PATH to override the output executable path.
/// </summary>
public static class BuildLinux
{
    private const string DefaultOutput =
        "/home/ludovic/Nextcloud2/Projects/Unity/UnityBuilds/RobotronikSim2027/RobotronikSim2027_Linux/sim.x86_64";

    public static void Build()
    {
        string output = Environment.GetEnvironmentVariable("UNITY_BUILD_PATH");
        if (string.IsNullOrEmpty(output))
        {
            output = DefaultOutput;
        }

        string[] scenes = EditorBuildSettings.scenes
            .Where(scene => scene.enabled)
            .Select(scene => scene.path)
            .ToArray();

        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = output,
            target = BuildTarget.StandaloneLinux64,
            options = BuildOptions.None,
        };

        BuildReport report = BuildPipeline.BuildPlayer(options);
        Debug.Log($"BuildLinux: {report.summary.result} -> {output}");
        if (report.summary.result != BuildResult.Succeeded)
        {
            EditorApplication.Exit(1);
        }
    }
}
