// Draggable.cs
// Base class for anything the player can grab and move with a hand.
//
// A grab manipulator (GrabHand) calls BeginDrag/UpdateDrag/EndDrag and passes the
// hand transform.
//
// TWO GRABS, ONE FEEL.
// Both grabs hold the object rigidly, as though it were parented to the hand:
//   - near / attached (BeginAttachedDrag): the hand is on the object; it follows the
//     hand's position and rotation 1:1.
//   - far (BeginDrag): the object is held out along the hand's ray. It follows the
//     hand's rotation the same way — orbiting and turning with the wrist — but the
//     DISTANCE along the ray stays reelable with the stick. That distance is the
//     only degree of freedom the far grab adds; everything else matches the near grab.
// The far grab used to keep its sideways offset in WORLD space, so a held object slid
// rather than swung when the wrist turned, and never rotated at all. Storing the offset
// and rotation in the hand's frame is what makes the two feel like the same gesture.
//
// Subclasses override ConstrainTarget() to restrict movement (e.g. floor = Y only).
// Types that must not tilt say so via KeepsUpright and never take the hand's full
// rotation, while still getting the rigid positional behaviour (walls, floor). Those that
// also say TurnsWithHandYaw (furniture on the floor) take the VERTICAL part of the hand's
// turn only — the in-hand feel without a tilt. Walls keep their own rotation.

using UnityEngine;

namespace VRMP.Build
{
    [RequireComponent(typeof(Collider))]
    public class Draggable : MonoBehaviour
    {
        [Header("Drag")]
        [Tooltip("If false, this object ignores grab attempts.")]
        [SerializeField] protected bool _draggable = true;

        [Header("Reeling (stick distance control)")]
        [Tooltip("Min/max distance the object can be reeled along the hand ray.")]
        [SerializeField] private float _minDistance = 0.2f;
        [SerializeField] private float _maxDistance = 30f;

        public bool IsBeingDragged { get; private set; }

        // Far grab, carried in HAND SPACE so it behaves like a child of the hand — the
        // same feel as the near/attached grab, only held out at a distance.
        //
        //   _distance   : how far along the hand's forward ray the object sits. This is
        //                 the one part that is NOT rigid — the stick reels it in and out.
        //   _sideLocal  : the sideways offset, stored in the hand's local frame rather
        //                 than in world space. This is what makes the object ORBIT with
        //                 the wrist instead of sliding: a world-space side offset stayed
        //                 pointing the same way no matter how the hand turned.
        //   _grabLocalRot: the object's rotation relative to the hand at grab time, so
        //                 turning the wrist turns the object with it.
        private float _distance;
        private Vector3 _sideLocal;
        private Quaternion _grabLocalRot;
        private Transform _hand;

        // Hand rotation as of the previous frame, for TurnsWithHandYaw types: they turn by
        // the vertical part of each frame's CHANGE in hand rotation (see ApplyHandYaw).
        private Quaternion _prevHandRot;

        // Pose captured at grab start, used to build an undoable MoveCommand on release.
        private Vector3 _startPos;
        private Quaternion _startRot;

        // Attached (near) grab: the object is rigidly bound to the hand — it follows
        // the hand's position AND rotation via a fixed local offset.
        private bool _attachedGrab;
        private Vector3 _attachLocalPos;
        private Quaternion _attachLocalRot;

        // Constrained grab: object has pins, so dragging ROTATES it about the pinned
        // point(s). Rotation is INCREMENTAL from the hand direction captured at grab
        // time, so it never jumps when you take hold.
        private bool _constrainedGrab;
        private Pin.PinState _pinForDrag;
        private Vector3 _grabStartHandDir;   // pin->hand direction at grab time (1-pin case)
        private float _grabStartAngle;       // hand angle about the pin axis (2-pin case)

        // Set for the drag that carries a freshly made clone (GrabHand.StartDuplicateDrag):
        // its release records a CREATION, not a move. Cleared by EndDrag.
        private bool _freshCopy;

        public bool CanDrag => _draggable && !IsBeingDragged;

        /// <summary>
        /// This drag carries an object that did not exist before it — a trigger-drag
        /// clone. Its release is recorded as "created" so one undo removes it.
        /// Call right after BeginDrag.
        /// </summary>
        public void MarkFreshCopy() => _freshCopy = true;

        /// <summary>Read-only: would the stick reel / yaw this drag? Not for in-hand or
        /// pin-constrained grabs (see AdjustDistance / RotateYaw). Controller hints.</summary>
        public bool StickAdjustable => IsBeingDragged && !_attachedGrab && !_constrainedGrab;

        /// <summary>Whether this object may be grabbed in attached (in-hand) mode.
        /// Floor-anchored types (walls, floor) override this to false.</summary>
        public virtual bool SupportsAttachedGrab => true;

        /// <summary>Called by the manipulator when a hand grabs this object.</summary>
        public virtual void BeginDrag(Transform hand)
        {
            if (!_draggable) return;
            _hand = hand;
            _attachedGrab = false;

            // Decompose the hand->object offset along/perpendicular to the hand ray, then
            // store the perpendicular part in the HAND'S frame so it rotates with the hand.
            Vector3 offset = transform.position - hand.position;
            _distance = Vector3.Dot(offset, hand.forward);
            Vector3 sideWorld = offset - hand.forward * _distance;
            _sideLocal = Quaternion.Inverse(hand.rotation) * sideWorld;

            // Rotation relative to the hand, so the object turns with the wrist. Captured
            // even for KeepsUpright types — cheap, and it keeps the field meaningful if
            // the upright rule is ever relaxed. UpdateDrag decides whether to apply it.
            _grabLocalRot = Quaternion.Inverse(hand.rotation) * transform.rotation;
            _prevHandRot = hand.rotation;

            _startPos = transform.position;
            _startRot = transform.rotation;
            IsBeingDragged = true;
            OnGrabbed();
        }

        /// <summary>
        /// Near grab: bind the object rigidly to the hand (position + rotation follow
        /// the hand 1:1 with the offset captured now).
        /// </summary>
        public void BeginAttachedDrag(Transform hand)
        {
            if (!_draggable) return;
            _hand = hand;
            _attachedGrab = true;

            _attachLocalPos = hand.InverseTransformPoint(transform.position);
            _attachLocalRot = Quaternion.Inverse(hand.rotation) * transform.rotation;

            _startPos = transform.position;
            _startRot = transform.rotation;
            IsBeingDragged = true;
            OnGrabbed();
        }

        /// <summary>
        /// Constrained grab (object has pins): dragging rotates the object so the grab
        /// point tracks the hand while the pinned point(s) stay fixed.
        ///   1 pin  -> free rotation about the pin.
        ///   2 pins -> rotation about the axis through both pins.
        ///   3+ pins-> locked (no grab; caller checks CanDrag/pins first).
        /// grabWorld = the point on the object that was grabbed (ray hit or hand).
        /// </summary>
        public void BeginConstrainedDrag(Transform hand, Vector3 grabWorld, Pin.PinState pin)
        {
            if (!_draggable) return;
            _hand = hand;
            _constrainedGrab = true;
            _pinForDrag = pin;

            // Capture the hand's direction relative to the pin NOW, so we rotate by the
            // CHANGE in hand direction — no initial snap.
            if (pin.PinnedCount == 1)
            {
                Vector3 dir = hand.position - pin.PinnedWorld(0);
                _grabStartHandDir = dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector3.forward;
            }
            else if (pin.PinnedCount >= 2)
            {
                Vector3 a = pin.PinnedWorld(0), b = pin.PinnedWorld(1);
                Vector3 axis = (b - a).sqrMagnitude > 1e-8f ? (b - a).normalized : Vector3.up;
                _grabStartAngle = HandAngleAboutAxis(hand.position, a, axis);
            }

            _startPos = transform.position;
            _startRot = transform.rotation;
            IsBeingDragged = true;
            OnGrabbed();
        }

        private static float HandAngleAboutAxis(Vector3 hand, Vector3 axisPoint, Vector3 axis)
        {
            Vector3 flat = Vector3.ProjectOnPlane(hand - axisPoint, axis);
            if (flat.sqrMagnitude < 1e-8f) return 0f;
            // Reference direction perpendicular to the axis for a stable 0.
            Vector3 refDir = Vector3.ProjectOnPlane(Vector3.right, axis);
            if (refDir.sqrMagnitude < 1e-6f) refDir = Vector3.ProjectOnPlane(Vector3.forward, axis);
            return Vector3.SignedAngle(refDir, flat, axis);
        }

        /// <summary>
        /// Reel the held object closer/farther along the hand ray.
        /// Positive delta pushes away, negative pulls toward the hand.
        /// </summary>
        public void AdjustDistance(float delta)
        {
            // Attached / constrained grabs are fully hand-driven — no stick reeling.
            if (!IsBeingDragged || _attachedGrab || _constrainedGrab) return;
            _distance = Mathf.Clamp(_distance + delta, _minDistance, _maxDistance);
        }

        /// <summary>
        /// Rotate the held object around the world vertical (Y) axis by degrees.
        /// </summary>
        public virtual void RotateYaw(float degrees)
        {
            // Attached / constrained grabs are fully hand-driven — no stick yaw
            // (world-Y yaw would fight the pin-constrained rotation).
            if (!IsBeingDragged || _attachedGrab || _constrainedGrab) return;

            transform.Rotate(Vector3.up, degrees, Space.World);

            // A far grab re-derives rotation from the hand every frame, so a direct
            // transform.Rotate would be overwritten on the very next UpdateDrag and the
            // stick would appear dead. Fold the yaw back into the stored hand-relative
            // rotation so it persists for the rest of the drag.
            //
            // Skipped for KeepsUpright types: they don't take the rigid rotation at all,
            // so the transform.Rotate above is already their final answer. That holds for
            // the hand-yaw ones too — ApplyHandYaw adds each frame's turn on top of the
            // current rotation instead of rebuilding it, so it cannot undo the stick.
            if (_hand != null && !KeepsUpright)
                _grabLocalRot = Quaternion.Inverse(_hand.rotation) * transform.rotation;
        }

        /// <summary>Called every frame while held.</summary>
        public virtual void UpdateDrag()
        {
            if (!IsBeingDragged || _hand == null) return;

            if (_attachedGrab)
            {
                // Rigidly follow the hand: position AND rotation via the stored offset.
                // ORTHO holds the position to one axis here too — a small object (a cup)
                // is almost always grabbed by hand, and used to slip the constraint.
                Vector3 attachedPos = ApplyOrtho(_hand.TransformPoint(_attachLocalPos));

                // ORTHO moves, it does not turn: the object keeps its angle and only
                // slides along the axis. The hand-relative rotation is re-based every
                // frame, so switching ORTHO off mid-drag resumes from the current angle
                // instead of snapping to whatever the wrist did meanwhile.
                if (OrthoActive())
                {
                    transform.position = attachedPos;
                    _attachLocalRot = Quaternion.Inverse(_hand.rotation) * transform.rotation;
                }
                else
                {
                    transform.SetPositionAndRotation(attachedPos, _hand.rotation * _attachLocalRot);
                }
                return;
            }

            if (_constrainedGrab)
            {
                UpdateConstrainedDrag();
                return;
            }

            // FAR GRAB — rigid, like a child of the hand, but held out at a distance.
            //
            // Position and rotation are both rebuilt from the hand's CURRENT frame, so the
            // object orbits and turns with the wrist exactly as a near grab does. The only
            // thing that is not fixed is _distance, which the stick reels.
            Vector3 target = _hand.position
                           + _hand.forward * _distance
                           + _hand.rotation * _sideLocal;

            // Rotation first: a subclass's ConstrainTarget may depend on the current pose
            // (DraggableWall derives its floor offset from localScale.y along world up),
            // so the object must already be in its final orientation before we constrain.
            //
            // KeepsUpright types (walls, and anything floor-anchored) are exempt — they
            // must never tilt, so they keep the rigid POSITION behaviour and their own
            // rotation. That is what preserves the wall's upright/floor-seated rule while
            // ordinary blocks gain the in-hand feel.
            //
            // ORTHO freezes the wrist rotation too (same re-basing as the near grab). The
            // stick's RotateYaw still works: it writes the transform directly, and this
            // branch no longer overwrites it.
            //
            // Furniture on the floor (TurnsWithHandYaw) is KeepsUpright but still turns
            // with the hand — about the vertical only, so it never tilts. Walls do not.
            if (!KeepsUpright)
            {
                if (OrthoActive())
                    _grabLocalRot = Quaternion.Inverse(_hand.rotation) * transform.rotation;
                else
                    transform.rotation = _hand.rotation * _grabLocalRot;
            }
            else if (TurnsWithHandYaw)
            {
                ApplyHandYaw();
            }

            // Let subclasses constrain it (base = no constraint).
            target = ConstrainTarget(target);

            // ORTHO last, so it wins for all draggables.
            transform.position = ApplyOrtho(target);
        }

        // Past this hand travel from the grab point the ORTHO guide line appears. Below
        // it the dominant axis is tremor, and the line would flick between axes.
        private const float GuideShowDistance = 0.01f;
        private bool _guideShown;

        /// <summary>
        /// ORTHO: restrict movement to a single axis of the custom frame, relative to the
        /// grab-start position, and show that axis as a dash-dot line while it holds.
        /// Shared by the far and the in-hand grab.
        /// </summary>
        private Vector3 ApplyOrtho(Vector3 target)
        {
            var ortho = VRMP.Core.GameContext.Get<VRMP.Build.Ortho.OrthoAxes>();
            if (ortho == null || !ortho.OrthoEnabled)
            {
                HideGuide();
                return target;
            }

            Vector3 delta = target - _startPos;
            if (_guideShown || delta.sqrMagnitude > GuideShowDistance * GuideShowDistance)
            {
                _guideShown = true;
                VRMP.Build.Ortho.OrthoAxisGuide.Show(this, _startPos, ortho.DominantAxis(delta));
            }
            return ortho.SnapPosition(_startPos, target);
        }

        /// <summary>ORTHO is on: a held object only moves along an axis, never turns with the hand.</summary>
        private static bool OrthoActive()
        {
            var ortho = VRMP.Core.GameContext.Get<VRMP.Build.Ortho.OrthoAxes>();
            return ortho != null && ortho.OrthoEnabled;
        }

        /// <summary>
        /// Turn a TurnsWithHandYaw object by the VERTICAL part of this frame's hand turn.
        ///
        /// INCREMENTAL, NOT ABSOLUTE. The rigid far grab rebuilds rotation from the hand's
        /// absolute rotation (_grabLocalRot), but "the hand's angle about the vertical" has
        /// no stable value for every pose: the twist of a rotation about world up is taken
        /// from its quaternion's y and w, and both go to zero when the back of the hand
        /// faces down (palm up) — the angle would spin wildly there. A single frame's
        /// change is tiny, so its twist is always well defined, whatever the pose. It also
        /// covers a hand pointing straight down at the object: turning the wrist about the
        /// ray then IS a turn about the vertical.
        ///
        /// Adding to the current rotation (rather than rebuilding it) is also why nothing
        /// else needs re-basing: the stick's RotateYaw survives, and ORTHO simply skips
        /// the frame's turn, so switching it off mid-drag resumes from the current angle.
        /// </summary>
        private void ApplyHandYaw()
        {
            Quaternion delta = _hand.rotation * Quaternion.Inverse(_prevHandRot);
            _prevHandRot = _hand.rotation;

            if (OrthoActive()) return;   // ORTHO moves, it does not turn

            float yaw = TwistAboutUpDegrees(delta);
            if (Mathf.Abs(yaw) < 1e-4f) return;
            transform.rotation = Quaternion.AngleAxis(yaw, Vector3.up) * transform.rotation;
        }

        /// <summary>
        /// Swing-twist: the angle (degrees, -180..180) of <paramref name="q"/>'s twist about
        /// world up — the part of the rotation that turns around the vertical. Only the
        /// quaternion's y and w carry it; when both vanish (a pure 180° flip about a
        /// horizontal axis) there is no twist to speak of and the answer is 0.
        /// </summary>
        private static float TwistAboutUpDegrees(Quaternion q)
        {
            float y = q.y, w = q.w;
            if (y * y + w * w < 1e-10f) return 0f;
            float deg = 2f * Mathf.Atan2(y, w) * Mathf.Rad2Deg;
            return Mathf.DeltaAngle(0f, deg);
        }

        private void HideGuide()
        {
            if (!_guideShown) return;
            _guideShown = false;
            VRMP.Build.Ortho.OrthoAxisGuide.Hide(this);
        }

        // Deleted or deactivated mid-drag (undo, a mode switch): take the guide along.
        private void OnDisable() => HideGuide();

        // Rotate the object by the CHANGE in hand direction since grab (no initial jump).
        private void UpdateConstrainedDrag()
        {
            if (_pinForDrag == null || _pinForDrag.PinnedCount == 0) return;

            if (_pinForDrag.PinnedCount == 1)
            {
                // Rotate about the pin by the angular change of the pin->hand direction.
                Vector3 pivot = _pinForDrag.PinnedWorld(0);
                Vector3 nowDir = _hand.position - pivot;
                if (nowDir.sqrMagnitude < 1e-8f) return;
                nowDir.Normalize();

                Quaternion delta = Quaternion.FromToRotation(_grabStartHandDir, nowDir);
                ApplyRotationAbout(pivot, delta);

                _grabStartHandDir = nowDir; // carry forward -> incremental, no snap
            }
            else
            {
                // Rotate about the pin axis by the change in the hand's angle around it.
                Vector3 a = _pinForDrag.PinnedWorld(0), b = _pinForDrag.PinnedWorld(1);
                Vector3 axis = b - a;
                if (axis.sqrMagnitude < 1e-8f) return;
                axis.Normalize();

                float nowAngle = HandAngleAboutAxis(_hand.position, a, axis);
                float deltaAngle = Mathf.DeltaAngle(_grabStartAngle, nowAngle);
                ApplyRotationAbout(a, Quaternion.AngleAxis(deltaAngle, axis));

                _grabStartAngle = nowAngle; // incremental
            }
        }

        private void ApplyRotationAbout(Vector3 pivot, Quaternion delta)
        {
            transform.position = delta * (transform.position - pivot) + pivot;
            transform.rotation = delta * transform.rotation;
        }

        /// <summary>Called by the manipulator when the hand releases.</summary>
        public virtual void EndDrag()
        {
            if (!IsBeingDragged) return;
            IsBeingDragged = false;
            _attachedGrab = false;
            _constrainedGrab = false;
            _pinForDrag = null;
            _hand = null;
            HideGuide();

            // A trigger-drag clone did not MOVE, it came into being: the undo entry has to
            // take it away again. Recording only the move (as before) sent an undone clone
            // back onto its original, where it sat hidden inside it — and got saved.
            if (_freshCopy)
            {
                _freshCopy = false;
                var root = GetComponent<Group.GroupRootTag>();
                RecordUndo(root != null
                    ? new VRMP.Core.Undo.InverseCommand(new Group.DeleteGroupCommand(root))
                    : new Commands.SpawnedBlockCommand(gameObject));
            }
            // Record the move for undo, but only if the object actually moved.
            else if (transform.position != _startPos || transform.rotation != _startRot)
            {
                var cmd = new Commands.MoveCommand(
                    transform, _startPos, _startRot, transform.position, transform.rotation);
                // Already in the new pose, so record without re-running Execute.
                RecordUndo(cmd);
            }

            OnReleased();
        }

        /// <summary>
        /// Where a finished drag's undo entry goes. Overridable so a subclass whose drag
        /// also changed OTHER objects (a jointed wall stretching its neighbours) can wrap
        /// this in a composite instead of recording the move alone.
        /// </summary>
        protected virtual void RecordUndo(VRMP.Core.Undo.IUndoableCommand command)
        {
            if (command == null) return;
            VRMP.Core.GameContext.Get<VRMP.Core.Undo.UndoManager>()?.Record(command);
        }

        /// <summary>
        /// Override to restrict where the object can go. Base allows full 3D movement.
        /// </summary>
        protected virtual Vector3 ConstrainTarget(Vector3 desired) => desired;

        /// <summary>
        /// Re-apply this type's positional constraint OUTSIDE of a drag. The resize
        /// arrows call this after scaling/rotating so floor-anchored types (walls) end
        /// up back on the floor — the same rule the drag itself obeys.
        /// </summary>
        public Vector3 ApplyPositionConstraint(Vector3 desired) => ConstrainTarget(desired);

        /// <summary>
        /// True for types that must never tilt — floor-anchored things like walls.
        /// The resize arrows restrict rotation to yaw for these.
        /// </summary>
        public virtual bool KeepsUpright => false;

        /// <summary>
        /// For KeepsUpright types: does a hand grab still turn the object with the hand,
        /// about the vertical only? True for furniture on the floor (tables, trunk,
        /// cabinet); walls keep it off and are turned by the stick alone. Ignored for
        /// types that are not KeepsUpright — they take the hand's full rotation.
        /// </summary>
        protected virtual bool TurnsWithHandYaw => false;

        // Hooks for subclasses / feedback (highlight, sound, etc.).
        protected virtual void OnGrabbed() { }
        protected virtual void OnReleased() { }
    }
}
