// NavShaderRegistrar.cs
// Keeps the navigation shaders in Graphics ▸ Always Included Shaders.
//
// WHY THIS EXISTS RATHER THAN A LINE IN A README.
// The navigation shaders are found by Shader.Find at runtime and referenced by nothing
// in any scene, so a player build strips them. In the Editor Shader.Find searches the
// whole project and succeeds regardless — which is exactly how this reaches a headset: it
// works every single time you test it, and the build is missing it.
//
// It already happened once on this feature. The device log read "Shader 'VRMP/NavPoints'
// not found" and the grid generated perfectly while drawing nothing. That is a full
// build-and-headset round trip spent on a checkbox, which is what this automates.
//
// RUNS ON LOAD, not only from the menu. A shader added later — NavRays was — would
// otherwise sit unregistered until someone remembered the menu item existed.

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Navigation.EditorTools
{
    [InitializeOnLoad]
    internal static class NavShaderRegistrar
    {
        private static readonly string[] ShaderNames =
        {
            "VRMP/NavPoints",   // the grid itself
            "VRMP/NavLinks",    // the connections between points
            "VRMP/NavRays",     // the raycast diagnostic
        };

        static NavShaderRegistrar()
        {
            // Deferred: on a domain reload the asset database may not be ready, and
            // Shader.Find would return null for shaders that exist perfectly well.
            EditorApplication.delayCall += () => Register(quiet: true);
        }

        [MenuItem("Tools/VRMP/Navigation: Register Shaders")]
        private static void RegisterFromMenu() => Register(quiet: false);

        private static void Register(bool quiet)
        {
            var settings = AssetDatabase.LoadAssetAtPath<GraphicsSettings>(
                "ProjectSettings/GraphicsSettings.asset");

            if (settings == null)
            {
                if (!quiet)
                    Debug.LogWarning("[Nav] Could not open GraphicsSettings.asset.");
                return;
            }

            var so = new SerializedObject(settings);
            var list = so.FindProperty("m_AlwaysIncludedShaders");

            if (list == null || !list.isArray)
            {
                if (!quiet)
                    Debug.LogWarning("[Nav] Always Included Shaders list not found.");
                return;
            }

            // What is already there, so an existing entry is never duplicated.
            var present = new HashSet<Object>();
            for (int i = 0; i < list.arraySize; i++)
            {
                var o = list.GetArrayElementAtIndex(i).objectReferenceValue;
                if (o != null) present.Add(o);
            }

            var added = new List<string>();

            foreach (var name in ShaderNames)
            {
                var shader = Shader.Find(name);
                if (shader == null)
                {
                    // Not an error while quiet: a shader may legitimately not be imported
                    // yet during the reload this runs on.
                    if (!quiet)
                        Debug.LogError($"[Nav] Shader '{name}' not found in the project.");
                    continue;
                }

                if (present.Contains(shader)) continue;

                int idx = list.arraySize;
                list.InsertArrayElementAtIndex(idx);
                list.GetArrayElementAtIndex(idx).objectReferenceValue = shader;
                added.Add(name);
            }

            if (added.Count == 0)
            {
                if (!quiet)
                    Debug.Log("[Nav] Every navigation shader is already in Always " +
                              "Included Shaders.");
                return;
            }

            so.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();

            Debug.Log($"[Nav] Added {string.Join(", ", added)} to Always Included " +
                      "Shaders. Without this they render in the Editor and are missing " +
                      "in a player build.");
        }
    }
}
