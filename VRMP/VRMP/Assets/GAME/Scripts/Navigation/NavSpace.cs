// NavSpace.cs
// The coordinate frame both navigation grids live in: WORLD PIVOT space, not world space.
//
// ⚠ WHY. Room Setup moves and yaws WorldPivot to line the virtual room up with the real one,
// and does it again every session. Blocks, the floor and the ceiling are saved and kept
// relative to the pivot, so they follow. The navigation grids used to hold WORLD positions,
// so they did not:
//   - after loading a room, the navigation sat wherever the room had been when it was saved;
//   - after repositioning the room, it stayed where the room used to be.
// A lattice cannot be re-expressed in a yawed frame without resampling it (cells land between
// cells), so the fix is not to convert the grid but to never leave the pivot's frame.
//
// THE RULE. Everything inside the grids — cells, heights, fills, brushes, paths, flow fields,
// island labels, the save files — is pivot-local. World space appears only at the edges:
//   - the samplers convert their rays to world and their hits back (NavSampler, AirSampler);
//   - aims and seeds come in from the hands and the head (ToLocal);
//   - overlays draw with the pivot's matrix, and agents move in world (ToWorld).
//
// The pivot only ever translates, yaws and (in the dollhouse view) scales uniformly, so
// "down" in pivot space is still down in the world. Distances inside the grid are in
// pivot units; Scale converts a local length to world (1 outside the dollhouse view).
//
// No pivot in the scene (an editor test bench) means identity: world IS pivot space.

using UnityEngine;
using VRMP.Build;

namespace VRMP.Navigation
{
    public static class NavSpace
    {
        // Resolved once per frame: the samplers call this thousands of times per fill, and
        // the pivot cannot change identity mid-frame.
        private static Transform _root;
        private static int _rootFrame = -1;

        /// <summary>The pivot transform, or null (identity).</summary>
        public static Transform Root
        {
            get
            {
                if (_rootFrame != Time.frameCount || (_root == null && !ReferenceEquals(_root, null)))
                {
                    _root = WorldPivot.Root;
                    _rootFrame = Time.frameCount;
                }
                return _root;
            }
        }

        public static Vector3 ToLocal(Vector3 world)
        {
            var r = Root;
            return r != null ? r.InverseTransformPoint(world) : world;
        }

        public static Vector3 ToWorld(Vector3 local)
        {
            var r = Root;
            return r != null ? r.TransformPoint(local) : local;
        }

        /// <summary>A direction into pivot space — rotation only, length kept.</summary>
        public static Vector3 DirToLocal(Vector3 world)
        {
            var r = Root;
            return r != null ? Quaternion.Inverse(r.rotation) * world : world;
        }

        /// <summary>A direction into world space — rotation only, length kept.</summary>
        public static Vector3 DirToWorld(Vector3 local)
        {
            var r = Root;
            return r != null ? r.rotation * local : local;
        }

        /// <summary>World metres per pivot metre (uniform; 1 outside the dollhouse view).</summary>
        public static float Scale
        {
            get
            {
                var r = Root;
                return r != null ? Mathf.Max(1e-4f, r.lossyScale.y) : 1f;
            }
        }

        public static Quaternion Rotation
        {
            get
            {
                var r = Root;
                return r != null ? r.rotation : Quaternion.identity;
            }
        }

        public static Matrix4x4 LocalToWorld
        {
            get
            {
                var r = Root;
                return r != null ? r.localToWorldMatrix : Matrix4x4.identity;
            }
        }

        /// <summary>Shader property the overlays set — see NavPoints/NavLinks.shader.</summary>
        public static readonly int NavToWorldId = Shader.PropertyToID("_NavToWorld");

        /// <summary>
        /// A world-space box enclosing a pivot-space one. For DrawMeshInstancedProcedural's
        /// culling bounds, which must be in world: local bounds under a moved room cull the
        /// overlay away at some head angles.
        /// </summary>
        public static Bounds BoundsToWorld(Bounds local)
        {
            var r = Root;
            if (r == null) return local;

            var c = local.center;
            var e = local.extents;
            var b = new Bounds(r.TransformPoint(c), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                var corner = c + new Vector3((i & 1) != 0 ? e.x : -e.x,
                                             (i & 2) != 0 ? e.y : -e.y,
                                             (i & 4) != 0 ? e.z : -e.z);
                b.Encapsulate(r.TransformPoint(corner));
            }
            return b;
        }
    }
}
