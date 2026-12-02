// AndroidToolchainSetup.cs
// Points this editor at a working Android toolchain (JDK / SDK / NDK) so
// File > Build Settings > Build works from the GUI.
//
// Why this is needed
// ------------------
// The Android modules are installed *per editor version*. On this machine Unity Hub
// installed them into a different editor than the one the project uses, so a GUI build
// fails with "UnityException: JDK not found". Reinstalling ~5 GB of modules into the
// right editor also works — this tool is the zero-download alternative: it borrows the
// toolchain from whichever installed editor actually has a complete one.
//
// Unity 6 requires JDK 17 and NDK r27; the JDK 11 / NDK 23 that ship with 2022.3 are
// too old, so the tool checks versions rather than picking the first hit.
//
// Menu: VRMP > Android Toolchain > ...
//
// These paths are EditorPrefs — per machine, not in git. Anyone who clones the project
// runs this once (or installs the modules properly).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace VRMP.Build.EditorTools
{
    public static class AndroidToolchainSetup
    {
        private const int MinJdkMajor = 17;
        private const int MinNdkMajor = 27;

        private sealed class Toolchain
        {
            public string Editor;
            public string Jdk, Sdk, Ndk;
            public string JdkVersion, NdkVersion;
            public bool Complete => Jdk != null && Sdk != null && Ndk != null;
            public bool VersionsOk =>
                Major(JdkVersion) >= MinJdkMajor && Major(NdkVersion) >= MinNdkMajor;
        }

        [MenuItem("VRMP/Android Toolchain/Fix build (auto-detect JDK, SDK, NDK)", priority = 200)]
        public static void Fix()
        {
            var candidates = FindToolchains();
            if (candidates.Count == 0)
            {
                EditorUtility.DisplayDialog("Android Toolchain",
                    "No Unity editor with a complete Android toolchain (JDK + SDK + NDK) was found.\n\n" +
                    "Install the Android modules via Unity Hub:\n" +
                    "Installs > (this editor) > gear > Add modules >\n" +
                    "  Android Build Support, OpenJDK, Android SDK & NDK Tools",
                    "OK");
                return;
            }

            // Prefer a toolchain new enough for Unity 6; fall back to the newest found.
            Toolchain best = candidates.FirstOrDefault(c => c.VersionsOk) ?? candidates[0];

            if (!best.VersionsOk)
            {
                bool go = EditorUtility.DisplayDialog("Android Toolchain",
                    $"Only an older toolchain was found (editor {best.Editor}):\n" +
                    $"  JDK {Or(best.JdkVersion, "-")}  NDK {Or(best.NdkVersion, "-")}\n\n" +
                    $"Unity 6 expects JDK {MinJdkMajor}+ and NDK r{MinNdkMajor}+. The build may fail.\n\n" +
                    "Use it anyway?", "Use anyway", "Cancel");
                if (!go) return;
            }

            Apply(best);

            Debug.Log($"[VRMP] Android toolchain set from editor {best.Editor}:\n" +
                      $"  JDK ({best.JdkVersion}): {best.Jdk}\n" +
                      $"  SDK: {best.Sdk}\n" +
                      $"  NDK ({best.NdkVersion}): {best.Ndk}\n" +
                      "File > Build Settings > Build should now work.");

            EditorUtility.DisplayDialog("Android Toolchain",
                $"Toolchain configured from editor {best.Editor}.\n\n" +
                $"JDK {best.JdkVersion}\nNDK r{best.NdkVersion}\n\n" +
                "You can now build from File > Build Settings.", "OK");
        }

        [MenuItem("VRMP/Android Toolchain/Show current status", priority = 201)]
        public static void ShowStatus()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Configured paths (EditorPrefs):");
            foreach (var (label, key) in PathPrefs())
                sb.AppendLine($"  {label}: {Or(EditorPrefs.GetString(key, null), "<using editor default>")}");

            sb.AppendLine();
            sb.AppendLine("Editors with Android tooling:");
            var found = FindToolchains();
            if (found.Count == 0)
                sb.AppendLine("  none with a complete JDK + SDK + NDK");
            else
                foreach (var c in found)
                    sb.AppendLine($"  {c.Editor}: JDK {Or(c.JdkVersion, "-")}, NDK {Or(c.NdkVersion, "-")}" +
                                  (c.VersionsOk ? "  (ok for Unity 6)" : "  (too old for Unity 6)"));

            Debug.Log("[VRMP] Android toolchain status:\n" + sb);
        }

        [MenuItem("VRMP/Android Toolchain/Reset to editor defaults", priority = 202)]
        public static void Reset()
        {
            foreach (var (_, key) in PathPrefs())
                EditorPrefs.DeleteKey(key);
            foreach (var key in EmbeddedFlagPrefs())
                EditorPrefs.DeleteKey(key);
            Debug.Log("[VRMP] Android toolchain paths cleared — back to this editor's bundled modules.");
        }

        // --- discovery ---------------------------------------------------------

        private static List<Toolchain> FindToolchains()
        {
            var results = new List<Toolchain>();
            foreach (string editorDir in EditorInstallRoots())
            {
                string ap = Path.Combine(editorDir, "Editor", "Data", "PlaybackEngines", "AndroidPlayer");
                if (!Directory.Exists(ap)) continue;

                var tc = new Toolchain
                {
                    Editor = Path.GetFileName(editorDir),
                    Jdk = DirOrNull(Path.Combine(ap, "OpenJDK")),
                    Sdk = DirOrNull(Path.Combine(ap, "SDK")),
                    Ndk = DirOrNull(Path.Combine(ap, "NDK")),
                };
                tc.JdkVersion = ReadJdkVersion(tc.Jdk);
                tc.NdkVersion = ReadNdkVersion(tc.Ndk);
                if (tc.Complete) results.Add(tc);
            }

            // Newest editor first, so a fallback pick is the most recent one.
            results.Sort((a, b) => string.Compare(b.Editor, a.Editor, StringComparison.Ordinal));
            return results;
        }

        private static IEnumerable<string> EditorInstallRoots()
        {
            // The editor currently running is the most likely place to already be correct.
            string self = Path.GetDirectoryName(Path.GetDirectoryName(EditorApplication.applicationPath));
            var roots = new List<string>();

            string hub = self != null ? Path.GetDirectoryName(self) : null;
            if (hub != null && Directory.Exists(hub))
                roots.AddRange(Directory.GetDirectories(hub));
            else if (self != null)
                roots.Add(self);

            return roots.Where(Directory.Exists);
        }

        private static string ReadJdkVersion(string jdkDir)
        {
            if (jdkDir == null) return null;
            string release = Path.Combine(jdkDir, "release");
            if (!File.Exists(release)) return null;
            foreach (string line in File.ReadLines(release))
                if (line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                    return line.Substring("JAVA_VERSION=".Length).Trim('"', ' ');
            return null;
        }

        private static string ReadNdkVersion(string ndkDir)
        {
            if (ndkDir == null) return null;
            string props = Path.Combine(ndkDir, "source.properties");
            if (!File.Exists(props)) return null;
            foreach (string line in File.ReadLines(props))
                if (line.StartsWith("Pkg.Revision", StringComparison.Ordinal))
                {
                    int eq = line.IndexOf('=');
                    if (eq >= 0) return line.Substring(eq + 1).Trim();
                }
            return null;
        }

        // --- applying ----------------------------------------------------------

        private static void Apply(Toolchain tc)
        {
            // Preferred: the public API, when this Unity version exposes it.
            if (TryApplyViaApi(tc)) return;

            // Fallback: the EditorPrefs keys the External Tools page writes.
            var prefs = PathPrefs();
            EditorPrefs.SetString(prefs[0].key, tc.Jdk);
            EditorPrefs.SetString(prefs[1].key, tc.Sdk);
            EditorPrefs.SetString(prefs[2].key, tc.Ndk);
            foreach (string flag in EmbeddedFlagPrefs())
                EditorPrefs.SetBool(flag, false);
        }

        private static bool TryApplyViaApi(Toolchain tc)
        {
            // UnityEditor.Android.AndroidExternalToolsSettings exists in recent versions but
            // lives in an editor extension assembly, so reach it by reflection rather than
            // taking a hard reference that might not resolve.
            Type t = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("UnityEditor.Android.AndroidExternalToolsSettings", false))
                .FirstOrDefault(x => x != null);
            if (t == null) return false;

            bool any = false;
            any |= SetProp(t, "jdkRootPath", tc.Jdk);
            any |= SetProp(t, "sdkRootPath", tc.Sdk);
            any |= SetProp(t, "ndkRootPath", tc.Ndk);
            return any;
        }

        private static bool SetProp(Type t, string name, string value)
        {
            PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (p == null || !p.CanWrite) return false;
            p.SetValue(null, value);
            return true;
        }

        private static (string label, string key)[] PathPrefs() => new[]
        {
            ("JDK", "JdkPath"),
            ("SDK", "AndroidSdkRoot"),
            ("NDK", "AndroidNdkRootR23B"),
        };

        private static string[] EmbeddedFlagPrefs() => new[]
        {
            "JdkUseEmbedded", "SdkUseEmbedded", "NdkUseEmbedded",
        };

        // --- small helpers -----------------------------------------------------

        private static string DirOrNull(string p) => Directory.Exists(p) ? p : null;
        private static string Or(string s, string fallback) => string.IsNullOrEmpty(s) ? fallback : s;

        private static int Major(string version)
        {
            if (string.IsNullOrEmpty(version)) return -1;
            string head = version.Split('.', '-', ' ')[0];
            return int.TryParse(head, out int n) ? n : -1;
        }
    }
}
