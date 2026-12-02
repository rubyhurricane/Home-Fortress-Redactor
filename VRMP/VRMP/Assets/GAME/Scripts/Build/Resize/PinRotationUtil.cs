// PinRotationUtil.cs
// Pin-constrained rotation, shared by the resize arrows.
//
// Draggable implements the same maths privately (UpdateConstrainedDrag /
// ApplyRotationAbout / HandAngleAboutAxis); this is that behaviour in reusable form, so
// the arrows rotate the way a pinned grab does.
//
// An arrow drag is a POINTING gesture, not a carrying one: the hand slides along the
// arrow to set a length, and the object swings to follow where the end is taken. It is
// deliberately NOT rigid the way a grab is — the wrist's own orientation is ignored, so
// that resizing cannot tip an object over as a side effect of how you happen to be
// holding the controller.
//
// Rotation while dragging an arrow:
//   0 pins  -> free rotation about the arrow's anchor (the opposite face's centre)
//   1 pin   -> free rotation about that pin
//   2 pins  -> about the axis through both
//   3+ pins -> no rotation
//
// Objects that must never tilt (walls, anything Draggable.KeepsUpright) come in with
// yawOnly and turn about world up instead — that restriction belongs to THEM, not to
// unpinned objects in general. Forcing yaw on everything locked plain cubes to a single
// axis, which is a bug, not a safety rail.
//
// Rotation is ABSOLUTE, not incremental: every frame the point on the object that was
// grabbed is turned to face the hand point again, starting from the object's CURRENT pose.
// Taking hold never snaps the object because at grab time the grabbed point IS the hand
// point (zero rotation). An earlier version rotated by the change in hand direction since
// last frame; any offset between the grabbed point and the hand became a fixed angle that
// was never corrected, so the error grew with distance — walk 3-4 m away and the object
// was visibly somewhere else than the hand.

using UnityEngine;
using VRMP.Build.Pin;

namespace VRMP.Build.Resize
{
    public class ConstrainedRotator
    {
        private enum Mode { None, AboutPoint, AboutAxis, Yaw }

        // Below this distance from the pivot, a direction is too unstable to align to —
        // a hand point passing next to the pivot would otherwise flip the object.
        private const float MinArm = 0.1f;

        private Mode _mode;
        private PinState _pin;      // null => rotate about the supplied fallback pivot

        /// <summary>Choose the rotation the object is allowed. <paramref name="fallbackPivot"/>
        /// is the pivot when the object has no pins (the arrow's anchor point) and is only
        /// used here to validate a 2-pin axis. Set <paramref name="yawOnly"/> for
        /// floor-anchored objects that must never tilt — they turn about world up instead
        /// of following the hand freely.</summary>
        public static ConstrainedRotator Begin(PinState pin, Vector3 fallbackPivot, bool yawOnly = false)
        {
            var r = new ConstrainedRotator();
            int count = pin != null ? pin.PinnedCount : 0;

            if (pin != null && pin.FullyPinned) { r._mode = Mode.None; return r; }

            if (yawOnly)
            {
                r._pin = count >= 1 ? pin : null;

                // 3+ pins never rotate. With 2 pins the only legal rotation is about the
                // axis through them — which tilts the object unless that axis is already
                // vertical, so anything else is refused rather than breaking uprightness.
                if (count >= 3) { r._mode = Mode.None; return r; }
                if (count == 2)
                {
                    Vector3 axis = pin.PinnedWorld(1) - pin.PinnedWorld(0);
                    if (axis.sqrMagnitude < 1e-8f ||
                        Mathf.Abs(Vector3.Dot(axis.normalized, Vector3.up)) < 0.999f)
                    { r._mode = Mode.None; return r; }
                }

                r._mode = Mode.Yaw;
                return r;
            }

            if (count >= 3)
            {
                r._mode = Mode.None;
            }
            else if (count == 2)
            {
                r._mode = Mode.AboutAxis;
                r._pin = pin;
            }
            else
            {
                // 1 pin: free rotation about that pin — a pin is an explicit request to
                // rotate about that point, so a pinned object really does tumble.
                //
                // NO PINS — an ordinary free object (a cube). It may tilt on any axis, so
                // it rotates freely about the arrow's anchor. Restricting this to yaw is
                // the right rule for a WALL, but a wall already gets it from the yawOnly
                // branch above via Draggable.KeepsUpright; doing it here too locked every
                // free object to a single axis.
                r._mode = Mode.AboutPoint;
                r._pin = count == 1 ? pin : null;
            }

            return r;
        }

        /// <summary>
        /// Turn the object so <paramref name="grabWorld"/> (the grabbed point on it, where it
        /// is NOW) faces <paramref name="targetWorld"/> (the hand point), within the allowed
        /// rotation. <paramref name="fallbackPivot"/> must be re-supplied every frame because
        /// the anchor point moves as the object scales.
        /// </summary>
        public void Align(Transform t, Vector3 grabWorld, Vector3 targetWorld, Vector3 fallbackPivot)
        {
            if (t == null) return;

            switch (_mode)
            {
                case Mode.AboutPoint:
                {
                    Vector3 pivot = _pin != null ? _pin.PinnedWorld(0) : fallbackPivot;
                    Vector3 from = grabWorld - pivot;
                    Vector3 to = targetWorld - pivot;
                    if (from.sqrMagnitude < MinArm * MinArm || to.sqrMagnitude < MinArm * MinArm)
                        return;

                    RotateAbout(t, pivot, Quaternion.FromToRotation(from, to));
                    break;
                }

                case Mode.Yaw:
                {
                    // Turn about world up only — the object stays vertical.
                    Vector3 pivot = _pin != null && _pin.PinnedCount >= 1
                        ? _pin.PinnedWorld(0)
                        : fallbackPivot;
                    AlignAboutAxis(t, pivot, Vector3.up, grabWorld, targetWorld);
                    break;
                }

                case Mode.AboutAxis:
                {
                    if (_pin == null || _pin.PinnedCount < 2) return;
                    Vector3 a = _pin.PinnedWorld(0), b = _pin.PinnedWorld(1);
                    Vector3 axis = b - a;
                    if (axis.sqrMagnitude < 1e-8f) return;
                    AlignAboutAxis(t, a, axis.normalized, grabWorld, targetWorld);
                    break;
                }
            }
        }

        // Rotate about an axis so the grabbed point's angle matches the target's.
        private static void AlignAboutAxis(Transform t, Vector3 axisPoint, Vector3 axis,
                                           Vector3 grabWorld, Vector3 targetWorld)
        {
            // Measured in the plane perpendicular to the axis: a point near the axis line
            // has no stable angle, whatever its distance along the axis.
            if (Vector3.ProjectOnPlane(grabWorld - axisPoint, axis).sqrMagnitude < MinArm * MinArm ||
                Vector3.ProjectOnPlane(targetWorld - axisPoint, axis).sqrMagnitude < MinArm * MinArm)
                return;

            float turn = Mathf.DeltaAngle(HandAngleAboutAxis(grabWorld, axisPoint, axis),
                                          HandAngleAboutAxis(targetWorld, axisPoint, axis));
            RotateAbout(t, axisPoint, Quaternion.AngleAxis(turn, axis));
        }

        /// <summary>Rotate a transform about an arbitrary world pivot.</summary>
        public static void RotateAbout(Transform t, Vector3 pivot, Quaternion delta)
        {
            t.position = delta * (t.position - pivot) + pivot;
            t.rotation = delta * t.rotation;
        }

        /// <summary>Signed angle of a point around an axis, measured from a stable
        /// reference direction perpendicular to that axis.</summary>
        public static float HandAngleAboutAxis(Vector3 point, Vector3 axisPoint, Vector3 axis)
        {
            Vector3 flat = Vector3.ProjectOnPlane(point - axisPoint, axis);
            if (flat.sqrMagnitude < 1e-8f) return 0f;

            Vector3 refDir = Vector3.ProjectOnPlane(Vector3.right, axis);
            if (refDir.sqrMagnitude < 1e-6f) refDir = Vector3.ProjectOnPlane(Vector3.forward, axis);
            return Vector3.SignedAngle(refDir, flat, axis);
        }
    }
}
