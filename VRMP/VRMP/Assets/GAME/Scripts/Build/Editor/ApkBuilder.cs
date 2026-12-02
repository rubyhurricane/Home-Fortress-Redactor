// ApkBuilder.cs
// Batchmode entry point so an Android APK can be built from the command line:
//
//   Unity.exe -batchmode -quit -projectPath <proj> \
//             -executeMethod VRMP.Build.EditorTools.ApkBuilder.BuildAndroid \
//             -buildOut <path-to-apk> -logFile <log>
//
// There was no CLI build path in this project before (CLAUDE.md notes builds were
// Editor-driven only). This does not replace File > Build Settings; it just makes the
// same build reproducible from a script.

using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace VRMP.Build.EditorTools
{
    public static class ApkBuilder
    {
        public static void BuildAndroid()
        {
            string outPath = ArgValue("-buildOut") ?? "Builds/vrmp.apk";
            if (!Path.IsPathRooted(outPath))
                outPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), outPath));

            Directory.CreateDirectory(Path.GetDirectoryName(outPath));

            string[] scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled)
                .Select(s => s.path)
                .ToArray();

            if (scenes.Length == 0)
                Fail("No enabled scenes in EditorBuildSettings — nothing to build.");

            Debug.Log($"[VRMP] Building Android APK -> {outPath}");
            Debug.Log($"[VRMP] Scenes ({scenes.Length}): {string.Join(", ", scenes)}");

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.None,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary s = report.summary;

            Debug.Log($"[VRMP] Build result: {s.result}  " +
                      $"errors={s.totalErrors} warnings={s.totalWarnings}  " +
                      $"size={s.totalSize / (1024 * 1024)} MB  time={s.totalTime}");

            if (s.result != BuildResult.Succeeded)
                Fail($"Build did not succeed: {s.result} ({s.totalErrors} errors)");

            Debug.Log($"[VRMP] BUILD OK: {outPath}");
            EditorApplication.Exit(0);
        }

        private static string ArgValue(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            return (i >= 0 && i + 1 < args.Length) ? args[i + 1] : null;
        }

        private static void Fail(string message)
        {
            Debug.LogError($"[VRMP] {message}");
            EditorApplication.Exit(1);
        }
    }
}
