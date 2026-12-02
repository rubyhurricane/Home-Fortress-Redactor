// MeshVertexUtil.cs
// Extracts the UNIQUE vertex positions of an object's meshes (local to its root).
//
// Meshes duplicate corner vertices (a cube has 24 for its 8 corners), so positions are
// merged by distance. That merge is also what makes the tool usable on a GROUP: several
// blocks butted together produce clusters of near-coincident corners — two cubes sharing
// a face give 8 pairs a fraction of a millimetre apart, and a group of ten blocks can
// produce eighty markers where the player sees a dozen usable corners.
//
// MERGING TAKES THE MIDPOINT, NOT THE FIRST VERTEX.
// Keeping the first would put the pin on whichever mesh happened to be enumerated first,
// so the marker for a shared corner would sit slightly inside one of the two blocks and
// jitter to the other whenever the child order changed. The centroid of the cluster is
// the point the player is actually aiming at, and it does not depend on iteration order.
//
// THE THRESHOLD IS A WORLD DISTANCE, AND IS MEASURED IN WORLD SPACE.
// Points are STORED in root-local space (that is where a pin has to live, so it follows
// the object), but they are COMPARED after transforming back to world.
//
// Converting the threshold into local units instead — dividing by the root's scale — is
// wrong on anything scaled non-uniformly, and a wall is the extreme case. A 4 x 2.5 x
// 0.15 m wall built from a unit cube gets one scalar threshold for all three axes: sized
// for the 4 m length it means 50 mm along X but 1.9 mm along Z, so the two corners across
// the wall's THICKNESS — which the player sees as touching — are never merged. There is
// no single scalar that is 50 mm along every axis of a non-uniform scale; only measuring
// in world space is.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Pin
{
    public static class MeshVertexUtil
    {
        /// <summary>
        /// Default minimum separation between two pin points, in METRES of world space.
        /// Below this they are one point. Chosen to be far above mesh-seam duplication
        /// (microns) and below the smallest gap a player can aim between in VR.
        /// </summary>
        public const float DefaultMinSeparation = 0.05f;

        public static List<Vector3> UniqueLocalVertices(Transform root) =>
            UniqueLocalVertices(root, DefaultMinSeparation);

        /// <summary>
        /// Unique vertex positions of everything under <paramref name="root"/>, in its
        /// local space, with points closer than <paramref name="minSeparation"/> METRES
        /// collapsed to their midpoint.
        /// </summary>
        public static List<Vector3> UniqueLocalVertices(Transform root, float minSeparation)
        {
            var result = new List<Vector3>();

            // A WALL is pinned by its end FACES, not its corners — see WallPinPoints for
            // why. Handled here so every caller (the marker display and the pin toggle
            // both go through this) sees the same two points and cannot disagree about
            // what a wall offers.
            //
            // Only a wall that is ITSELF the target: a wall inside a group is one of
            // several meshes making up a larger shape, and there the group's corners are
            // what the player is aiming at.
            var wall = WallPinPoints.WallOf(root);
            if (wall != null)
            {
                WallPinPoints.FillLocalPoints(wall, result);
                return result;
            }

            // Clusters are accumulated in WORLD space, where the threshold is a real
            // distance on every axis, and converted back to root-local on the way out.
            var world = new List<Vector3>();

            // How many raw vertices landed in each cluster, so a running mean can be kept
            // without holding every contributing point.
            var counts = new List<int>();

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;

                // Frames and edit markers in openings aren't part of the wall — pinning
                // their vertices would show markers on decoration.
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(mf)) continue;

                // In builds, meshes imported with Read/Write DISABLED (the default)
                // return no vertices. Fall back to the mesh bounds' 8 corners — for
                // box-shaped blocks that's exactly the corner set anyway.
                if (!mesh.isReadable)
                {
                    AddBoundsCorners(mf, mesh, world, counts, minSeparation);
                    continue;
                }

                foreach (var v in mesh.vertices)
                    AddMerged(world, counts, mf.transform.TransformPoint(v), minSeparation);
            }

            for (int i = 0; i < world.Count; i++)
                result.Add(root.InverseTransformPoint(world[i]));

            return result;
        }

        private static void AddBoundsCorners(MeshFilter mf, Mesh mesh,
                                             List<Vector3> into, List<int> counts,
                                             float minSeparation)
        {
            Bounds b = mesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0 ? b.min.x : b.max.x,
                    (i & 2) == 0 ? b.min.y : b.max.y,
                    (i & 4) == 0 ? b.min.z : b.max.z);

                AddMerged(into, counts, mf.transform.TransformPoint(corner), minSeparation);
            }
        }

        /// <summary>
        /// Fold one WORLD-space vertex into the cluster list: join the nearest cluster
        /// within the threshold (moving it to the new running mean), or start a new one.
        /// </summary>
        private static void AddMerged(List<Vector3> list, List<int> counts,
                                      Vector3 world, float minSeparation)
        {
            float threshold = Mathf.Max(minSeparation, 1e-4f);
            float thresholdSqr = threshold * threshold;

            // NEAREST cluster, not the first within range. With a threshold large enough
            // to span real geometry, a vertex can be in range of two clusters at once;
            // taking the first would depend on enumeration order and could chain distant
            // points together one hop at a time.
            int best = -1;
            float bestSqr = thresholdSqr;

            for (int i = 0; i < list.Count; i++)
            {
                float d = (list[i] - world).sqrMagnitude;
                if (d < bestSqr) { bestSqr = d; best = i; }
            }

            if (best < 0)
            {
                list.Add(world);
                counts.Add(1);
                return;
            }

            // Running mean, so the marker ends up between the vertices that formed it.
            int n = counts[best] + 1;
            list[best] += (world - list[best]) / n;
            counts[best] = n;
        }
    }
}
