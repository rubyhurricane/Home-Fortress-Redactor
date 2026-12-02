// OutlineSettings.cs
// Editable tuning for the selection outline (SelectionOutline): one colour, opacity and
// line width per highlight state, plus how the edges fade into the corners.
//
// An asset rather than inspector fields for the same reason as RadialHighlightSettings:
// the outline is applied from code by every Selectable, so there is no single component
// to select. Loaded by name from Resources; when the asset is missing these defaults
// apply, so a fresh clone still gets outlines.
//
// Colours are the game palette (#F9F9F9 #EECBE6 #8D5FB9 #211E49 #D84213) and reach the
// shader as a plain Color — never [HDR], which is stored linear and renders pale.
//
// ⚠ Values changed in PLAY MODE persist (ScriptableObject asset): tune in play, keep it.

using UnityEngine;

namespace VRMP.Build
{
    [CreateAssetMenu(menuName = "VRMP/Outline Settings", fileName = "OutlineSettings")]
    public class OutlineSettings : ScriptableObject
    {
        /// <summary>Path inside a Resources folder, without extension.</summary>
        public const string ResourcePath = "OutlineSettings";

        public const string ShaderName = "VRMP/PassthroughWindowDecorEdges";

        [System.Serializable]
        public struct StateLook
        {
            [Tooltip("Edge colour — a palette colour.")]
            public Color Color;
            [Range(0f, 1f)] public float Alpha;
            [Tooltip("Line width in screen pixels.")]
            [Range(0.25f, 6f)] public float Pixels;
        }

        [Tooltip("The edges shader. Referenced here so it is always in the build.")]
        public Shader EdgeShader;

        [Header("States")]
        public StateLook Normal   = new() { Color = Hex(0xF9F9F9), Alpha = 0.45f, Pixels = 1.5f };
        public StateLook Hovered  = new() { Color = Hex(0x8D5FB9), Alpha = 0.95f, Pixels = 2.5f };
        public StateLook Selected = new() { Color = Hex(0xD84213), Alpha = 1f,    Pixels = 3f };

        [Header("Corners")]
        [Tooltip("Metres at each end of an edge left fully clear.")]
        [Range(0f, 0.2f)] public float CornerGap = 0.02f;
        [Tooltip("Metres over which an edge fades in after the gap.")]
        [Range(0f, 1f)] public float CornerFade = 0.2f;

        private static OutlineSettings _cached;
        private static bool _looked;

        /// <summary>The settings asset, or a default instance when none exists. Never null.</summary>
        public static OutlineSettings Instance
        {
            get
            {
                if (_cached != null) return _cached;

                if (!_looked)
                {
                    _looked = true;
                    _cached = Resources.Load<OutlineSettings>(ResourcePath);
                    if (_cached == null)
                        Debug.Log($"[Outline] no '{ResourcePath}' asset in a Resources folder; " +
                                  "using built-in defaults.");
                }

                if (_cached == null)
                {
                    _cached = CreateInstance<OutlineSettings>();
                    _cached.hideFlags = HideFlags.HideAndDontSave;
                }
                return _cached;
            }
        }

        /// <summary>The shader to outline with: the asset's reference, else by name (the
        /// dollhouse view references it from the scene, so it is in the build either way).</summary>
        public Shader ResolveShader() => EdgeShader != null ? EdgeShader : Shader.Find(ShaderName);

        // Editing the asset re-applies the looks (SelectionOutline rebuilds its copies).
        private void OnValidate() => Changed?.Invoke();

        public static event System.Action Changed;

        private static Color Hex(int rgb) =>
            new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
    }
}
