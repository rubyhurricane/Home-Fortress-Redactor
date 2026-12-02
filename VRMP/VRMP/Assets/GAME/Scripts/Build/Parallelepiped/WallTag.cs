// WallTag.cs
// Marks a placed wall so the edit manipulator adjusts its HEIGHT (not uniform scale)
// and keeps it anchored to the floor. Added by WallBuilder to each placed wall.
//
// The wall's local Y is its height (see BoxBuildState.Size). Changing height keeps
// the bottom fixed: the object moves up by half the height delta as it grows.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public class WallTag : MonoBehaviour
    {
        [Tooltip("Min/max wall height (world units).")]
        [SerializeField] private float _minHeight = 0.1f;
        [SerializeField] private float _maxHeight = 10f;

        // --- Registry ----------------------------------------------------------------
        // The MAGNET module needs every placed wall every frame, and FindObjectsOfType
        // is far too slow for that. Walls enrol themselves instead, in the style of
        // InteractionPermissions' blocker list.

        private static readonly List<WallTag> _all = new();

        /// <summary>Every wall currently in the scene.</summary>
        public static IReadOnlyList<WallTag> All => _all;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry() => _all.Clear();

        private void OnEnable() { if (!_all.Contains(this)) _all.Add(this); }
        private void OnDisable() => _all.Remove(this);

        // --- Endpoints ---------------------------------------------------------------
        // The wall's length runs along local Z (BoxBuildState.Size), and the pivot is the
        // box centre, so the two ends are the centres of the end faces.

        private bool _hasBounds;
        private Bounds _bounds;

        /// <summary>
        /// Root-local, unscaled mesh bounds. Computed once and cached: the scale changes
        /// but the mesh normally does not, and TransformPoint accounts for that. Beware —
        /// ResizeGeometry.LocalBounds walks every child MeshFilter, so this must not be
        /// recomputed per frame.
        ///
        /// Cutting an opening DOES replace the mesh, so WallOpenings calls
        /// InvalidateBounds() after every rebuild.
        /// </summary>
        public Bounds LocalBounds
        {
            get
            {
                if (!_hasBounds)
                {
                    using var guard = VRMP.Core.RecursionGuard.Enter("WallTag.LocalBounds");
                    if (guard.TooDeep) return _bounds;

                    _bounds = VRMP.Build.Resize.ResizeGeometry.LocalBounds(transform);
                    _hasBounds = true;
                }
                return _bounds;
            }
        }

        /// <summary>
        /// Drop the cached bounds so the next read recomputes them. Call after anything
        /// that swaps this wall's mesh (see WallOpenings.Rebuild).
        /// </summary>
        public void InvalidateBounds() => _hasBounds = false;

        /// <summary>World position of one end of the wall's centreline.</summary>
        public Vector3 EndA => EndPoint(-1f);

        /// <summary>World position of the other end.</summary>
        public Vector3 EndB => EndPoint(+1f);

        private Vector3 EndPoint(float sign)
        {
            Bounds b = LocalBounds;
            // TransformPoint (not position ± rotation*forward*scale) so the world pivot
            // parent and any off-centre bounds are both handled.
            return transform.TransformPoint(b.center + new Vector3(0f, 0f, sign * b.extents.z));
        }

        // --- Vertical span -------------------------------------------------------------
        //
        // A joint is a vertical LINE where two walls meet, not a point. EndA/EndB sit at
        // the centre of an end face, so their Y is the wall's MID-HEIGHT — which moves
        // whenever the wall's height changes, even though the wall has not gone anywhere
        // horizontally. Judging a joint by those points alone made raising a wall look
        // like pulling it off its neighbour.
        //
        // So the vertical test asks a different question: do the two walls OVERLAP in
        // world Y at all? That keeps a short wall joined to a tall one, while still
        // refusing to join a ground-floor wall to one on the storey above it.

        /// <summary>World Y of this wall's underside.</summary>
        public float BottomY => FaceY(-1f);

        /// <summary>World Y of this wall's top.</summary>
        public float TopY => FaceY(+1f);

        private float FaceY(float sign)
        {
            Bounds b = LocalBounds;
            // Through the same transform EndPoint uses, so the two always agree about
            // where this wall actually is. Walls are KeepsUpright (yaw only), so local up
            // maps to world up and this is a plain Y read.
            return transform.TransformPoint(
                b.center + new Vector3(0f, sign * b.extents.y, 0f)).y;
        }

        /// <summary>Change the wall height by delta, keeping the base on the floor.</summary>
        public void ChangeHeight(float delta)
        {
            var scale = transform.localScale;
            float oldH = scale.y;
            float newH = Mathf.Clamp(oldH + delta, _minHeight, _maxHeight);
            float applied = newH - oldH;
            if (Mathf.Abs(applied) < 1e-6f) return;

            scale.y = newH;
            transform.localScale = scale;

            // Grow upward: move up by half the height change so the bottom stays put.
            // Local Y (up) maps to the wall's height axis (Dir3 = world up), so world-up move.
            transform.position += Vector3.up * (applied * 0.5f);
        }
    }
}
