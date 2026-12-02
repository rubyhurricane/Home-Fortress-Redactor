// ResizeGeometry.cs
// Turns an object's mesh bounds + its ResizeProfile into the set of arrow handles.
//
// Everything here is in the ROOT'S LOCAL, UNSCALED space: the same space
// PinState stores pinned vertices in, and the space that root localScale
// multiplies. That is what makes the pin permission test a plain coordinate
// comparison (see PinState.AllowsAxisResize).
//
// Bounds are COMPUTED, never assumed to be +/-0.5 — [ B ] Cube Portall carries
// renderers on both the root and a child, and its child is an FBX mesh at
// localScale 1.05.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Resize
{
    /// <summary>One arrow: which axis it scales, which way it points, and which point
    /// must stay welded in place while it is dragged.</summary>
    public struct ResizeHandleDef
    {
        public int Axis;                 // 0=X, 1=Y, 2=Z
        public float Sign;               // +1 / -1 — outward direction along Axis
        public Vector3 FaceLocal;        // local point the arrow sits at
        public float AnchorLocal;        // coordinate along Axis of the anchored side
        public Vector3 AnchorPointLocal; // local point held fixed during the drag
        public bool CoupledRadius;       // cylinder: scales X and Z together

        /// <summary>Local distance from the anchor to the dragged face. World size
        /// along the axis is localScale[Axis] * HalfSpan.</summary>
        public float HalfSpan;
    }

    public static class ResizeGeometry
    {
        /// <summary>
        /// Bounds of every mesh under <paramref name="root"/>, expressed in the root's
        /// own local space with the root's scale divided out.
        ///
        /// Uses mesh.bounds rather than mesh.vertices deliberately: bounds are always
        /// available, including for meshes imported with Read/Write disabled (the
        /// default), which is the case MeshVertexUtil has to work around.
        /// </summary>
        public static Bounds LocalBounds(Transform root)
        {
            using var guard = VRMP.Core.RecursionGuard.Enter("ResizeGeometry.LocalBounds");
            if (guard.TooDeep) return new Bounds(Vector3.zero, Vector3.one);

            bool any = false;
            var result = new Bounds();

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;

                // Frames and edit markers sitting in an opening are decoration, not part
                // of the wall's shape — counting them would enlarge these bounds and push
                // WallTag.EndA/EndB (and so the magnet) off the real wall ends. Markers
                // make this acute: they deliberately stick out past the wall faces.
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(mf)) continue;

                Bounds mb = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(
                        (i & 1) == 0 ? mb.min.x : mb.max.x,
                        (i & 2) == 0 ? mb.min.y : mb.max.y,
                        (i & 4) == 0 ? mb.min.z : mb.max.z);

                    // Child -> world -> root local. The root's own scale cancels out,
                    // leaving unscaled local units.
                    Vector3 local = root.InverseTransformPoint(mf.transform.TransformPoint(corner));

                    if (!any) { result = new Bounds(local, Vector3.zero); any = true; }
                    else result.Encapsulate(local);
                }
            }

            // No mesh at all (shouldn't happen for buildables) — fall back to a unit cube.
            if (!any) result = new Bounds(Vector3.zero, Vector3.one);
            return result;
        }

        /// <summary>Build the handle set for a shape. Clears <paramref name="into"/> first.</summary>
        public static void BuildHandles(ResizeShape shape, ResizeProfile profile,
                                        Bounds b, List<ResizeHandleDef> into)
        {
            into.Clear();

            switch (shape)
            {
                case ResizeShape.Wall:
                    // Length only (local Z). Thickness is fixed, height is WallTag's.
                    AddFace(into, b, 2, +1f);
                    AddFace(into, b, 2, -1f);
                    break;

                case ResizeShape.Cylinder:
                    // The two axis ends behave like box faces...
                    AddFace(into, b, 1, +1f);
                    AddFace(into, b, 1, -1f);
                    // ...and the four side handles all drive the radius, anchored on
                    // the centre line rather than on the opposite face.
                    AddRadius(into, b, 0, +1f);
                    AddRadius(into, b, 0, -1f);
                    AddRadius(into, b, 2, +1f);
                    AddRadius(into, b, 2, -1f);
                    break;

                default: // Box
                    for (int axis = 0; axis < 3; axis++)
                        for (int s = 0; s < 2; s++)
                        {
                            float sign = s == 0 ? +1f : -1f;
                            if (profile != null && !profile.FaceEnabled(axis, sign)) continue;
                            AddFace(into, b, axis, sign);
                        }
                    break;
            }
        }

        // A normal face handle: the OPPOSITE face is the anchor.
        private static void AddFace(List<ResizeHandleDef> into, Bounds b, int axis, float sign)
        {
            float face = b.center[axis] + sign * b.extents[axis];
            float anchor = b.center[axis] - sign * b.extents[axis];

            Vector3 faceLocal = b.center;   faceLocal[axis] = face;
            Vector3 anchorPoint = b.center; anchorPoint[axis] = anchor;

            into.Add(new ResizeHandleDef
            {
                Axis = axis,
                Sign = sign,
                FaceLocal = faceLocal,
                AnchorLocal = anchor,
                AnchorPointLocal = anchorPoint,
                CoupledRadius = false,
                HalfSpan = Mathf.Max(1e-4f, Mathf.Abs(face - anchor)),
            });
        }

        // A radius handle: the CENTRE LINE is the anchor, and X/Z scale together.
        private static void AddRadius(List<ResizeHandleDef> into, Bounds b, int axis, float sign)
        {
            float face = b.center[axis] + sign * b.extents[axis];
            float anchor = b.center[axis];

            Vector3 faceLocal = b.center; faceLocal[axis] = face;

            into.Add(new ResizeHandleDef
            {
                Axis = axis,
                Sign = sign,
                FaceLocal = faceLocal,
                AnchorLocal = anchor,
                AnchorPointLocal = b.center, // the whole centre line is preserved
                CoupledRadius = true,
                HalfSpan = Mathf.Max(1e-4f, Mathf.Abs(face - anchor)),
            });
        }
    }
}
