// LitRadialMaterialFixer.cs
// One-shot repair for VRMP/LitRadial materials whose keywords were never written.
//
// WHY THIS IS NEEDED ONCE
// LitRadialShaderGUI originally shipped without a ValidateMaterial override. Unity's
// ShaderGUI.ValidateMaterial is virtual-and-empty, so that compiled cleanly and then
// silently produced broken materials: the Surface Type dropdown wrote _Surface = 1 and
// _ZWrite = 0 as plain float values, but the KEYWORD that selects the transparent shader
// variant (_SURFACE_TYPE_TRANSPARENT) was never set, and the render queue was left at
// -1 (From Shader). The material therefore compiled as opaque, ignored its alpha, and
// the radial disc never appeared.
//
// The GUI now implements ValidateMaterial, which fixes this for any material touched
// from the Inspector afterwards. But a material already saved in that state stays broken
// until something re-validates it — reopening the Inspector is not guaranteed to. This
// menu item walks every LitRadial material in the project and re-runs validation.
//
// Safe to run repeatedly, and safe to delete once the affected materials are fixed.
//
//   Menu: Tools ▸ VRMP ▸ Fix LitRadial Materials

using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEngine;

namespace VRMP.Build.EditorTools
{
    internal static class LitRadialMaterialFixer
    {
        private const string ShaderName = "VRMP/LitRadial";

        [MenuItem("Tools/VRMP/Fix LitRadial Materials")]
        private static void FixAll()
        {
            var shader = Shader.Find(ShaderName);
            if (shader == null)
            {
                Debug.LogError($"[LitRadial] Shader '{ShaderName}' not found. " +
                               "Has it compiled? Check the Console for shader errors.");
                return;
            }

            string[] guids = AssetDatabase.FindAssets("t:Material");
            int fixedCount = 0;

            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null || mat.shader != shader) continue;

                Undo.RecordObject(mat, "Fix LitRadial Material");

                // The same call the GUI now makes. It writes the surface keywords, the
                // blend state and the render queue from the material's own _Surface /
                // _Blend / _AlphaClip values — so whatever was chosen in the dropdown
                // finally takes effect.
                BaseShaderGUI.SetMaterialKeywords(mat);

                EditorUtility.SetDirty(mat);
                fixedCount++;

                Debug.Log($"[LitRadial] Revalidated '{mat.name}' — " +
                          $"transparent={mat.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT")}, " +
                          $"renderQueue={mat.renderQueue}", mat);
            }

            if (fixedCount == 0)
            {
                Debug.Log($"[LitRadial] No materials using '{ShaderName}' found.");
                return;
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[LitRadial] Revalidated {fixedCount} material(s).");
        }
    }
}
