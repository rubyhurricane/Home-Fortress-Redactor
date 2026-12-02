// SelectionOutline.cs
// Gives placed objects their outline: every highlight state (Normal / Hovered / Selected)
// draws the object's edges, in a palette colour and width per state (OutlineSettings).
// Selectable calls this from ApplyState; nothing else needs to know.
//
// THE DOLLHOUSE'S OUTLINE, IN EVERY MODE. PassthroughWindowDecorEdges is the room's own
// film shader plus edges, so an outlined object keeps exactly its film and only gains
// lines. For each state material we make ONE shared copy with that shader swapped in and
// the state's look set on it — shared by every object in that state, so there is no copy
// per renderer (and nothing to leak).
//
// Per renderer, only what differs goes into a MaterialPropertyBlock: the mesh's own box
// (_BoxMin/_BoxMax — the edge test runs in object space against it) and whether edges are
// on at all. Materials on any other shader (opening markers, URP Lit) are left alone.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Build;

namespace VRMP.Modes
{
    public static class SelectionOutline
    {
        // Film shaders whose materials can take the edges shader in their place (it is a
        // superset of them, so _OverlayTex / _OverlayColor / _OverlayAlpha carry over).
        private static readonly string[] Outlinable =
        {
            "VRMP/PassthroughWindowDecor",
            "VRMP/PassthroughWindowDecorRadial",
            OutlineSettings.ShaderName,
        };

        private static readonly int EdgeColorId   = Shader.PropertyToID("_EdgeColor");
        private static readonly int EdgeAlphaId   = Shader.PropertyToID("_EdgeAlpha");
        private static readonly int EdgePixelsId  = Shader.PropertyToID("_EdgePixels");
        private static readonly int CornerGapId   = Shader.PropertyToID("_CornerGap");
        private static readonly int CornerFadeId  = Shader.PropertyToID("_CornerFade");
        private static readonly int EdgeEnabledId = Shader.PropertyToID("_EdgeEnabled");
        private static readonly int BoxMinId      = Shader.PropertyToID("_BoxMin");
        private static readonly int BoxMaxId      = Shader.PropertyToID("_BoxMax");

        private static readonly Dictionary<(Material, Selectable.HighlightState), Material> _copies = new();
        private static MaterialPropertyBlock _mpb;

        static SelectionOutline() => OutlineSettings.Changed += RefreshLooks;

        /// <summary>True for a material this outline can draw on.</summary>
        public static bool CanOutline(Material m)
        {
            if (m == null || m.shader == null) return false;
            string name = m.shader.name;
            foreach (var s in Outlinable) if (name == s) return true;
            return false;
        }

        /// <summary>True for a material that is one of our outline copies.</summary>
        public static bool IsOutlineMaterial(Material m) =>
            m != null && m.shader != null && m.shader.name == OutlineSettings.ShaderName;

        /// <summary>
        /// The outlined version of <paramref name="stateMat"/> for <paramref name="state"/>,
        /// or the material itself when it cannot be outlined.
        /// </summary>
        public static Material For(Material stateMat, Selectable.HighlightState state)
        {
            if (!CanOutline(stateMat)) return stateMat;

            var key = (stateMat, state);
            if (_copies.TryGetValue(key, out var copy) && copy != null) return copy;

            var shader = OutlineSettings.Instance.ResolveShader();
            if (shader == null) return stateMat;

            copy = new Material(stateMat)
            {
                name = $"{stateMat.name} (Outline {state})",
                shader = shader,
                hideFlags = HideFlags.DontSave,
            };
            copy.renderQueue = stateMat.renderQueue;
            ApplyLook(copy, state);
            _copies[key] = copy;
            return copy;
        }

        /// <summary>
        /// The state material an outline copy was made from, or <paramref name="m"/>
        /// itself when it is not one of ours. The dollhouse view uses it to draw its own,
        /// solid edges from the original film instead of the selection look.
        /// </summary>
        public static Material OriginalOf(Material m)
        {
            if (m == null) return null;
            foreach (var kv in _copies)
                if (kv.Value == m) return kv.Key.Item1;
            return m;
        }

        /// <summary>
        /// Per-renderer half: the mesh's box and the on/off switch, in the renderer's
        /// property block (whatever else the block holds is kept).
        /// </summary>
        public static void ApplyBlock(Renderer r, bool enabled)
        {
            if (r == null) return;
            _mpb ??= new MaterialPropertyBlock();

            r.GetPropertyBlock(_mpb);
            var mf = r.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh != null)
            {
                // Generated meshes (walls, shapes) are built in the same box as the
                // prefab's cube, so their bounds hold however often they are rebuilt.
                _mpb.SetVector(BoxMinId, mesh.bounds.min);
                _mpb.SetVector(BoxMaxId, mesh.bounds.max);
            }
            _mpb.SetFloat(EdgeEnabledId, enabled && mesh != null ? 1f : 0f);
            r.SetPropertyBlock(_mpb);
        }

        private static void ApplyLook(Material m, Selectable.HighlightState state)
        {
            var s = OutlineSettings.Instance;
            var look = state switch
            {
                Selectable.HighlightState.Selected => s.Selected,
                Selectable.HighlightState.Hovered  => s.Hovered,
                _                                  => s.Normal,
            };

            // Alpha 1 on the colour is the shader's "use this colour" switch; opacity is
            // _EdgeAlpha.
            var c = look.Color; c.a = 1f;
            m.SetColor(EdgeColorId, c);
            m.SetFloat(EdgeAlphaId, look.Alpha);
            m.SetFloat(EdgePixelsId, look.Pixels);
            m.SetFloat(CornerGapId, s.CornerGap);
            m.SetFloat(CornerFadeId, s.CornerFade);
        }

        // The settings asset was edited: the shared copies pick the new look up at once.
        private static void RefreshLooks()
        {
            foreach (var kv in _copies)
                if (kv.Value != null) ApplyLook(kv.Value, kv.Key.Item2);
        }
    }
}
