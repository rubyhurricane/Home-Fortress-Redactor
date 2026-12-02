// WallColliderBuilder.cs
// The seam where a wall's COLLIDER is kept in step with its cut mesh.
//
// A wall with holes keeps a solid BoxCollider only until the cut is finished. After that
// the box is a lie: you could not walk or reach through a doorway, and every ray aimed at
// a window would stop on invisible glass. So once a wall has openings we disable the box
// and drive a MeshCollider from WallOpenings.GeneratedMesh; when the last hole goes away
// (undo, delete) the box comes back and the MeshCollider is removed.
//
// WHY THE BOX IS DISABLED, NOT DESTROYED
// It carries authored size/centre from the prefab that nothing else reproduces, and the
// wall goes back to using it whenever it becomes solid again. Destroying and re-adding
// would lose that and churn the physics scene on every undo.
//
// WHY THIS IS SAFE FOR THE OPENING TOOL
// Cutting picks its FIRST corner off a real collider hit (OpeningController.TryPickWall),
// and every corner after that is projected onto the wall's face PLANE
// (TryProjectOntoWall). Refresh() only ever runs at the end of a rebuild — never between
// two corners of one cut — so the solid face is always there while it is being aimed at.
// A MeshCollider generated from a holed mesh still reports hits on the remaining wall, so
// later cuts on the same wall keep working; the ray simply passes through the holes,
// which is the intent.
//
// The generated mesh is a closed manifold (outer shell + jambs, no open edges), which is
// what MeshCollider requires.
//
// WHEN IT RUNS. Cooking costs milliseconds, so WallOpenings calls this at once only for
// discrete changes (a cut, an undo, a load). During a drag — the wall being resized, or an
// opening's edit marker — it is called once the drag settles, not on every frame of it.
// Such a deferred call never changes whether the wall has holes, so it only ever
// re-cooks the MeshCollider and keeps the boxes off; it never re-enables anything.

using UnityEngine;

namespace VRMP.Build.Openings
{
    public static class WallColliderBuilder
    {
        /// <summary>
        /// Called after every mesh rebuild. Swaps the wall between a solid BoxCollider
        /// (no holes) and a MeshCollider built from the cut mesh (one or more holes).
        /// </summary>
        public static void Refresh(WallOpenings wall)
        {
            if (wall == null) return;

            // The MeshCollider goes beside the mesh it describes: on a wall whose mesh
            // sits on a child, a collider on the root would be posed by the wrong
            // transform.
            var host = wall.MeshHost;
            if (host == null) return;

            var mesh = wall.GeneratedMesh;

            // ⚠ The box is NOT necessarily on the mesh host. On [ B ] Cube and
            // [ B ] Cube 1x1x1 the BoxCollider sits on the ROOT while the MeshFilter is on
            // a child called "Cube". Looking for it only on the host found nothing, so the
            // root's box stayed enabled and went on sealing every hole — holes rendered
            // but stopped every ray. Collect boxes from the whole wall, not just the host.
            var boxes = wall.GetComponentsInChildren<BoxCollider>(true);

            // No holes (or nothing generated yet): plain solid wall.
            if (!wall.HasOpenings || mesh == null)
            {
                var stale = host.GetComponent<MeshCollider>();
                if (stale != null)
                {
                    // Disable before destroying so it leaves the physics scene this frame,
                    // the same order the frame/preview code uses — a collider destroyed
                    // mid-frame can still answer one more raycast.
                    stale.enabled = false;
                    Object.Destroy(stale);
                }

                SetBoxesEnabled(boxes, true);
                return;
            }

            // Holed: any box would seal the openings it is meant to expose.
            SetBoxesEnabled(boxes, false);

            var mc = host.GetComponent<MeshCollider>();
            if (mc == null) mc = host.AddComponent<MeshCollider>();

            // Reassign even when it looks unchanged: Rebuild() writes new geometry into the
            // SAME Mesh instance, and MeshCollider caches its cooked data until sharedMesh
            // is set again. Skipping this leaves the collider on the previous hole layout.
            mc.sharedMesh = null;
            mc.sharedMesh = mesh;

            // Walls are static scenery; a convex hull would fill the holes straight back in.
            mc.convex = false;
        }

        /// <summary>
        /// Enable/disable the wall's OWN box colliders.
        ///
        /// Frames and edit markers are spawned as children of the wall and carry their own
        /// colliders; those belong to them, not to the wall's shell, and toggling them here
        /// would fight the systems that own them. OpeningDecoration is the single place
        /// that knows how to tell the two apart.
        /// </summary>
        private static void SetBoxesEnabled(BoxCollider[] boxes, bool enabled)
        {
            for (int i = 0; i < boxes.Length; i++)
            {
                var b = boxes[i];
                if (b == null || OpeningDecoration.IsDecoration(b)) continue;
                if (b.enabled != enabled) b.enabled = enabled;
            }
        }
    }
}
