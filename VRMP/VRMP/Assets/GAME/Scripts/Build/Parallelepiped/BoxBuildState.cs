// BoxBuildState.cs
// The geometry state machine for building a parallelepiped in 3 stages by pointing
// with a laser. Pure logic — no input, no MonoBehaviour. A driver feeds it the
// current laser point each frame and calls Confirm()/Cancel().
//
//   Origin  : first point placed (P0).
//   Length  : drag P0->P1 in any direction -> the first edge (dir1, length L).
//   Width   : drag a point; component perpendicular to dir1 gives dir2 + width W
//             (the base rectangle, a plane).
//   Height  : drag along dir3 = dir1 x dir2 (perpendicular to the plane) -> H.
//   Done    : a full box (origin, dir1*L, dir2*W, dir3*H).
//
// Ortho mode snaps dir1 (and thus the whole frame) to world axes.
//
// Two optional variations on the same machine:
//   ExtraStage : after Height one more confirm (tables: leg diameter / leg inset). The
//                driver owns what the stage measures and feeds it through SetExtra.
//   Radial     : a cylinder. Origin is the CENTRE of the base, the Length stage measures
//                the RADIUS, Width is skipped (the footprint is 2r x 2r), and Height grows
//                along Dir3 from the base centre. SetAxis lets a free cylinder (cup) aim
//                Dir3 at a point instead of growing straight up.

using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    // Runtime-only (never serialized), so Extra can sit before Done: ordered comparisons
    // such as Stage >= Width keep their meaning.
    public enum BoxStage { Idle, Origin, Length, Width, Height, Extra, Done }

    public class BoxBuildState
    {
        public BoxStage Stage { get; private set; } = BoxStage.Idle;
        public bool Ortho { get; set; }

        // When true, the width stage rotates the whole rectangle around the ORIGIN
        // (start point) following the hand. When false, the first line is fixed and
        // width just extends sideways from it.
        public bool RotateAroundOrigin { get; set; } = true;

        // When true, the base (length line + width) is forced flat on the horizontal
        // plane — used by floor-anchored columns so uneven hit points can't tilt it.
        public bool FlatBase { get; set; }

        // When > 0, the Width stage is SKIPPED: confirming the length jumps straight to
        // Height with this fixed width (walls). Width direction = horizontal
        // perpendicular to the line.
        public float FixedWidth { get; set; } = 0f;

        // When > 0, the Height stage is ALSO skipped: confirming the length finishes the
        // box immediately with this fixed height, growing UP from the base (origin at
        // the floor). Used by one-step walls.
        public float FixedHeight { get; set; } = 0f;

        // When true, confirming Height enters the Extra stage instead of finishing.
        public bool ExtraStage { get; set; }

        // When true, the shape is a cylinder — see the file header.
        public bool Radial { get; set; }

        public Vector3 Origin { get; private set; }
        public Vector3 Dir1 { get; private set; } = Vector3.forward; // length axis
        public Vector3 Dir2 { get; private set; } = Vector3.right;   // width axis
        public Vector3 Dir3 { get; private set; } = Vector3.up;      // height axis
        public float Length { get; private set; }
        public float Width { get; private set; }
        public float Height { get; private set; }

        /// <summary>Radial only: the base radius. Length and Width both hold 2r, so
        /// Size needs no special case.</summary>
        public float Radius { get; private set; }

        /// <summary>The value the Extra stage settled on (metres, meaning is the
        /// driver's). Reset by Begin.</summary>
        public float Extra { get; private set; }

        // The width stage rotates the whole base rectangle about the line's midpoint,
        // so we pin that point when entering the Width stage.
        private Vector3 _rotationPivot;

        // Start a new box: first point becomes the origin, begin the Length stage.
        public void Begin(Vector3 firstPoint)
        {
            Origin = firstPoint;
            Length = Width = Height = Radius = Extra = 0f;
            if (Radial) Dir3 = Vector3.up; // a previous cup may have left it tilted
            Stage = BoxStage.Length;
        }

        /// <summary>
        /// Re-place the origin mid-build. The MAGNET uses this to hold a snapped START
        /// on a neighbour's endpoint: Origin is a CORNER, offset from the wall's
        /// centreline by Dir2 * (Width/2), and that offset swings as the wall turns —
        /// so the origin has to be re-derived as Dir2 changes.
        /// Safe at any time: UpdateLength recomputes Dir1/Length from Origin each frame.
        /// </summary>
        public void SetOrigin(Vector3 origin) => Origin = origin;

        // Feed the current laser point; updates the in-progress dimension.
        public void UpdatePoint(Vector3 p)
        {
            switch (Stage)
            {
                case BoxStage.Length: UpdateLength(p); break;
                case BoxStage.Width:  UpdateWidth(p);  break;
                // Height is set by the driver via SetHeight(...): it projects its own height
                // point onto Dir3 (a column's floor ray has no vertical extent).
            }
        }

        /// <summary>
        /// Set the height directly — signed distance along Dir3, which was fixed when the
        /// Width stage was confirmed (base plane can't change during Height).
        /// </summary>
        public void SetHeight(float height)
        {
            if (Stage != BoxStage.Height) return;
            Height = height;           // signed: build up or down
        }

        /// <summary>
        /// Radial, free axis (cup): the top centre follows <paramref name="top"/>, so the
        /// axis tilts toward it and the height is the distance to it. The base stays put.
        /// </summary>
        public void SetAxis(Vector3 top)
        {
            if (Stage != BoxStage.Height || !Radial) return;
            Vector3 v = top - Origin;
            // ORTHO: the axis runs along one frame axis, the way a box edge does, and the
            // height is the aimed point's projection onto it.
            if (Ortho) v = SnapToAxis(v);
            float m = v.magnitude;
            if (m < 1e-3f) return;

            Dir3 = v / m;
            Height = m;

            // Keep Dir1 perpendicular to the new axis; fall back to any perpendicular.
            // Under ORTHO it also snaps, so the cylinder's frame (and its resize arrows)
            // sits square to the grid. Dir3 is a frame axis then, so the snap lands on
            // one of the other two.
            Vector3 d1 = Dir1 - Vector3.Dot(Dir1, Dir3) * Dir3;
            if (Ortho && d1.sqrMagnitude > 1e-6f)
            {
                d1 = SnapToAxis(d1);
                d1 -= Vector3.Dot(d1, Dir3) * Dir3;
            }
            if (d1.sqrMagnitude < 1e-6f) d1 = Vector3.Cross(Dir3, Vector3.right);
            if (d1.sqrMagnitude < 1e-6f) d1 = Vector3.Cross(Dir3, Vector3.forward);
            Dir1 = d1.normalized;
            Dir2 = Vector3.Cross(Dir3, Dir1);
        }

        /// <summary>Set the Extra stage's value (the driver clamps it).</summary>
        public void SetExtra(float value)
        {
            if (Stage != BoxStage.Extra) return;
            Extra = value;
        }

        /// <summary>
        /// A point on the base rim/corner the Height stage can measure against: the far
        /// corner of a box, or a point on a cylinder's rim. Floor-anchored builders take
        /// the vertical line through it.
        /// </summary>
        public Vector3 HeightAnchor => Radial
            ? Origin + Dir1 * Radius
            : Origin + Dir1 * Length + Dir2 * Width;

        // dir1 x dir2 gives the plane normal, but its sign depends on the build order.
        // Force it to point up (world +Y) so vertical hand motion isn't inverted.
        private Vector3 UpwardNormal()
        {
            Vector3 n = Vector3.Cross(Dir1, Dir2).normalized;
            if (Vector3.Dot(n, Vector3.up) < 0f) n = -n;
            return n;
        }

        private void UpdateLength(Vector3 p)
        {
            if (Radial) { UpdateRadius(p); return; }

            Vector3 v = p - Origin;
            if (FlatBase) v.y = 0f; // keep the line flat on the floor for columns
            if (Ortho) v = SnapToAxis(v);
            Length = v.magnitude;
            if (Length > 1e-4f) Dir1 = v / Length;

            // Preview fixed dimensions during the Length stage (walls: show the wall
            // with its full thickness/height while drawing the line).
            if (FixedWidth > 0f)
            {
                Width = FixedWidth;
                Dir2 = Vector3.Cross(Vector3.up, Dir1).normalized;
                if (Dir2.sqrMagnitude < 1e-6f) Dir2 = Vector3.right;
            }
            if (FixedHeight > 0f)
            {
                Dir3 = UpwardNormal();
                Height = FixedHeight;
            }
        }

        // Radial Length stage: the distance from the centre is the radius. A circle has no
        // direction, so ORTHO leaves the radius alone — it only squares the base's turn
        // (Dir1) to the frame. The base is horizontal until SetAxis.
        private void UpdateRadius(Vector3 p)
        {
            Vector3 v = p - Origin;
            if (FlatBase) v.y = 0f;
            Radius = v.magnitude;
            Length = Width = Radius * 2f;

            Dir3 = Vector3.up;
            Vector3 flat = new Vector3(v.x, 0f, v.z);
            if (Ortho && flat.sqrMagnitude > 1e-8f) flat = SnapToAxis(flat);
            if (flat.sqrMagnitude > 1e-8f) Dir1 = flat.normalized;
            else if (Mathf.Abs(Dir1.y) > 0.99f) Dir1 = Vector3.forward;
            Dir2 = Vector3.Cross(Dir3, Dir1);
        }

        private void UpdateWidth(Vector3 p)
        {
            if (RotateAroundOrigin)
                UpdateWidthRotating(p);
            else
                UpdateWidthFixed(p);
        }

        // Rotating mode: the rectangle turns about the ORIGIN (start point) toward the
        // hand. Hand direction from the origin (horizontal) becomes the width axis; the
        // length axis stays perpendicular to it in-plane, so the first line rotates too.
        private void UpdateWidthRotating(Vector3 p)
        {
            Vector3 toHand = p - _rotationPivot; // pivot == Origin
            toHand.y = 0f;
            if (Ortho) toHand = SnapToAxis(toHand);

            Width = toHand.magnitude;
            if (Width > 1e-4f)
            {
                Dir2 = toHand / Width;                            // width points at the hand
                Dir1 = Vector3.Cross(Vector3.up, Dir2).normalized; // length ⟂ width, in-plane
                // Origin is the pivot; nothing to re-derive (no jump).
            }
        }

        // Fixed mode: the first line stays put; width extends perpendicular to it,
        // Fixed mode: the first line stays put; width extends perpendicular to it.
        // FlatBase (columns) constrains everything to the horizontal plane; otherwise
        // the width is a free 3D perpendicular to the line.
        private void UpdateWidthFixed(Vector3 p)
        {
            Vector3 v = p - Origin;
            if (FlatBase) v.y = 0f; // columns: measure width on the floor plane

            Vector3 perp = v - Vector3.Dot(v, Dir1) * Dir1;
            if (Ortho) perp = SnapToAxis(perp);
            perp -= Vector3.Dot(perp, Dir1) * Dir1;
            if (FlatBase) perp.y = 0f;

            Width = perp.magnitude;
            if (Width > 1e-4f) Dir2 = perp / Width;
        }


        // Confirm the current stage; advance. Returns true if the box is complete.
        public bool Confirm()
        {
            switch (Stage)
            {
                case BoxStage.Length:
                    if (Radial)
                    {
                        // The footprint is already 2r x 2r: no Width stage.
                        Stage = BoxStage.Height;
                        break;
                    }
                    if (FixedWidth > 0f)
                    {
                        // Fixed thickness: skip the Width stage. Width direction is the
                        // horizontal perpendicular to the line.
                        Width = FixedWidth;
                        Dir2 = Vector3.Cross(Vector3.up, Dir1).normalized;
                        if (Dir2.sqrMagnitude < 1e-6f) Dir2 = Vector3.right; // vertical line fallback
                        Dir3 = UpwardNormal();

                        if (FixedHeight > 0f)
                        {
                            // One-step wall: fixed height too -> finish immediately.
                            Height = FixedHeight;
                            Stage = BoxStage.Done;
                            return true;
                        }
                        Stage = BoxStage.Height;
                    }
                    else
                    {
                        // Pin the origin (start point) as the rotation pivot for width.
                        _rotationPivot = Origin;
                        Stage = BoxStage.Width;
                    }
                    break;
                case BoxStage.Width:
                    Dir3 = UpwardNormal();
                    Stage = BoxStage.Height;
                    break;
                case BoxStage.Height:
                    if (ExtraStage) { Stage = BoxStage.Extra; break; }
                    Stage = BoxStage.Done;
                    return true;
                case BoxStage.Extra: Stage = BoxStage.Done; return true;
            }
            return false;
        }

        // Cancel one stage (step back). Returns true if fully cancelled (back to Idle).
        public bool Cancel()
        {
            switch (Stage)
            {
                case BoxStage.Length: Stage = BoxStage.Idle; return true;
                case BoxStage.Width:  Stage = BoxStage.Length; break;
                // With a fixed width the Width stage was skipped — step back to Length.
                case BoxStage.Height: Stage = FixedWidth > 0f || Radial ? BoxStage.Length : BoxStage.Width; break;
                case BoxStage.Extra:  Stage = BoxStage.Height; break;
                case BoxStage.Done:   Stage = ExtraStage ? BoxStage.Extra : BoxStage.Height; break;
            }
            return false;
        }

        public void Reset() => Stage = BoxStage.Idle;

        // World-space center of the box as currently defined.
        // Radial: Origin is the base centre, so only the height offsets it.
        public Vector3 Center => Radial
            ? Origin + Dir3 * (Height * 0.5f)
            : Origin + Dir1 * (Length * 0.5f) + Dir2 * (Width * 0.5f) + Dir3 * (Height * 0.5f);

        // The box's local axes map to world dirs as:
        //   local X (right)   -> Dir2 (width)
        //   local Y (up)      -> Dir3 (height)
        //   local Z (forward) -> Dir1 (length)
        // Size must match that mapping exactly, or the cube grows on the wrong axis.
        public Vector3 Size => new Vector3(Width, Mathf.Abs(Height), Length);

        // Build the rotation from the actual frame axes so Size lines up AND the
        // preview follows the direction being dragged.
        //   forward (local Z) = Dir1 (length)
        //   right   (local X) = Dir2 (width)  — once width is being dragged
        //   up      (local Y) = Dir3 (height)
        public Quaternion Rotation
        {
            get
            {
                if (Length <= 1e-4f) return Quaternion.identity;

                // Radial: the axis is Dir3 and Dir1 is kept perpendicular to it.
                if (Radial) return Quaternion.LookRotation(Dir1, Dir3);

                Vector3 fwd = Dir1;

                // Once we have a width direction, use it so the plane rotates toward
                // where you're dragging the second edge. up = fwd x right.
                if (Stage >= BoxStage.Width && Width > 1e-4f)
                {
                    Vector3 right = Dir2;
                    Vector3 up = Vector3.Cross(fwd, right).normalized;

                    // The sign of fwd x right depends on which SIDE of the first line the
                    // width was dragged to — the other side turned the box upside down.
                    // A plain box is symmetric and hid it; a table (top at local +Y) was
                    // built legs up. Same rule as UpwardNormal, so local Y follows Dir3;
                    // local X becomes -Dir2, which the symmetric Size does not notice.
                    if (Vector3.Dot(up, Vector3.up) < 0f) up = -up;

                    if (up.sqrMagnitude > 1e-6f)
                        return Quaternion.LookRotation(fwd, up);
                }

                // Before width exists: orient along the line with a stable up.
                Vector3 worldUp = Mathf.Abs(Vector3.Dot(fwd, Vector3.up)) > 0.99f
                    ? Vector3.forward : Vector3.up;
                Vector3 fallbackUp = worldUp - Vector3.Dot(worldUp, fwd) * fwd;
                return Quaternion.LookRotation(fwd,
                    fallbackUp.sqrMagnitude > 1e-6f ? fallbackUp.normalized : Vector3.up);
            }
        }

        // Ortho frame axes (default = world). Set from OrthoAxes so snapping aligns to
        // the custom (rotated) frame instead of world X/Y/Z.
        public Vector3 OrthoAxisX { get; set; } = Vector3.right;
        public Vector3 OrthoAxisY { get; set; } = Vector3.up;
        public Vector3 OrthoAxisZ { get; set; } = Vector3.forward;

        // Project v onto whichever ortho-frame axis it aligns with most.
        private Vector3 SnapToAxis(Vector3 v)
        {
            float dx = Vector3.Dot(v, OrthoAxisX);
            float dy = Vector3.Dot(v, OrthoAxisY);
            float dz = Vector3.Dot(v, OrthoAxisZ);
            float ax = Mathf.Abs(dx), ay = Mathf.Abs(dy), az = Mathf.Abs(dz);
            if (ax >= ay && ax >= az) return OrthoAxisX * dx;
            if (ay >= ax && ay >= az) return OrthoAxisY * dy;
            return OrthoAxisZ * dz;
        }
    }
}
