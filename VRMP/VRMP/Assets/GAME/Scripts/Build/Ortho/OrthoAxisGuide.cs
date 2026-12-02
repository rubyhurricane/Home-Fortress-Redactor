// OrthoAxisGuide.cs
// The ORTHO move guide: while a drag is held to one axis of the ORTHO frame, a thin
// dash-dot line — a drafting centre line — runs along that axis through the point the
// object was grabbed from. Purely visual; Draggable decides the axis and calls Show/Hide.
//
// One line per owner, since each hand can drag its own object. Lines are root objects
// (not under the world pivot — they are world-space anyway, like the hand rays), pooled
// and reused rather than created per drag.
//
// "Infinite" is a long segment (Reach each way) whose shader fades it out with distance
// from the grab point, so neither end is ever seen. The pattern and the fade are in
// metres along the line, in Resources/OrthoAxisGuide.shader.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Build.Ortho
{
    public static class OrthoAxisGuide
    {
        private const string ShaderResource = "OrthoAxisGuide";
        private const string ShaderName = "VRMP/OrthoAxisGuide";

        /// <summary>Half length of the drawn segment, metres. The shader has faded the
        /// line out long before this.</summary>
        public const float Reach = 100f;

        private const float LineWidth = 0.0025f;

        // Under the menus (at 0), like the hand ray while it is in the world.
        private const int SortingOrder = -1;

        private static readonly int LengthId = Shader.PropertyToID("_Length");

        private static readonly Dictionary<Object, LineRenderer> _lines = new();
        private static readonly Stack<LineRenderer> _free = new();
        private static Material _material;
        private static bool _materialFailed;

        /// <summary>Show (or move) <paramref name="owner"/>'s guide: the line through
        /// <paramref name="through"/> along <paramref name="axis"/>.</summary>
        public static void Show(Object owner, Vector3 through, Vector3 axis)
        {
            if (owner == null || axis.sqrMagnitude < 1e-8f) return;

            if (!_lines.TryGetValue(owner, out var line) || line == null)
            {
                line = Take();
                if (line == null) return;
                _lines[owner] = line;
            }

            axis.Normalize();
            line.SetPosition(0, through - axis * Reach);
            line.SetPosition(1, through + axis * Reach);
            line.enabled = true;
        }

        /// <summary>Hide <paramref name="owner"/>'s guide, if it has one.</summary>
        public static void Hide(Object owner)
        {
            if (owner == null || !_lines.TryGetValue(owner, out var line)) return;
            _lines.Remove(owner);
            if (line == null) return;
            line.enabled = false;
            _free.Push(line);
        }

        /// <summary>Read-only, for tests: the line currently shown for
        /// <paramref name="owner"/>, or null.</summary>
        public static LineRenderer LineOf(Object owner) =>
            owner != null && _lines.TryGetValue(owner, out var line) && line != null && line.enabled
                ? line : null;

        /// <summary>Destroy every guide line (tests; nothing at runtime needs it).</summary>
        public static void DestroyAll()
        {
            foreach (var line in _lines.Values) DestroyLine(line);
            foreach (var line in _free) DestroyLine(line);
            _lines.Clear();
            _free.Clear();
        }

        private static void DestroyLine(LineRenderer line)
        {
            if (line == null) return;
            if (Application.isPlaying) Object.Destroy(line.gameObject);
            else Object.DestroyImmediate(line.gameObject);
        }

        private static LineRenderer Take()
        {
            while (_free.Count > 0)
            {
                var pooled = _free.Pop();
                if (pooled != null) return pooled;   // a scene reload may have destroyed it
            }

            var mat = GetMaterial();
            if (mat == null) return null;

            var go = new GameObject("ORTHO axis guide") { hideFlags = HideFlags.DontSave };
            var line = go.AddComponent<LineRenderer>();
            line.enabled = false;
            line.positionCount = 2;
            line.sharedMaterial = mat;
            line.widthMultiplier = LineWidth;
            line.widthCurve = AnimationCurve.Constant(0f, 1f, 1f);
            line.numCapVertices = 0;
            line.numCornerVertices = 0;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;   // uv.x 0..1 end to end
            line.sortingOrder = SortingOrder;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.lightProbeUsage = LightProbeUsage.Off;
            line.reflectionProbeUsage = ReflectionProbeUsage.Off;
            line.allowOcclusionWhenDynamic = false;
            line.useWorldSpace = true;
            line.startColor = line.endColor = Color.white;   // the tint is the material's
            return line;
        }

        private static Material GetMaterial()
        {
            if (_material != null) return _material;
            if (_materialFailed) return null;

            // Resources, like the hand ray: no scene references this shader, so a player
            // build would otherwise strip it.
            var sh = Resources.Load<Shader>(ShaderResource);
            if (sh == null) sh = Shader.Find(ShaderName);
            if (sh == null)
            {
                _materialFailed = true;
                Debug.LogError($"[OrthoAxisGuide] Shader '{ShaderName}' not found " +
                               $"(expected at a Resources/{ShaderResource}.shader). " +
                               "The ORTHO axis guide will not be drawn.");
                return null;
            }

            _material = new Material(sh) { name = "OrthoAxisGuide (runtime)" };
            _material.hideFlags = HideFlags.HideAndDontSave;
            _material.SetFloat(LengthId, Reach * 2f);
            return _material;
        }
    }
}
