// SelectionManipulator.cs
// In Main mode, the thumbsticks manipulate the selected object (Primary) wherever the
// laser points (no hover check). Not while a hand holds it, not for a ceiling, not
// while StickManipulate is forbidden. A hand that is dragging keeps its stick for the
// held object (drag has priority via GrabHand).
//
//   Left stick:  X -> yaw rotate,  Y -> uniform scale (walls: height)
//   Right stick: X -> yaw rotate,  Y -> move toward/away from the player's head
//
// (Height-adjust for ground-anchored objects is planned for later.)
//
// Standalone system in the scene. Resolves everything via GameContext / rig.

using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;
using VRMP.Build;
using VRMP.Core;

namespace VRMP.Modes
{
    public class SelectionManipulator : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private float _deadzone = 0.15f;

        [Header("Speeds")]
        [SerializeField] private float _rotateSpeed = 90f;   // deg/sec at full X
        [SerializeField] private float _scaleSpeed = 1f;     // scale/sec at full left-Y
        [SerializeField] private float _moveSpeed = 2f;      // m/sec at full right-Y
        [SerializeField] private float _minScale = VRMP.Build.Resize.ResizeProfile.DefaultMinSize;
        [SerializeField] private float _maxScale = 10f;
        [SerializeField] private float _minHeadDistance = 0.3f;

        [Header("Wall height snap")]
        [Tooltip("A wall's top is pulled onto the top of a joined wall when the wanted height " +
                 "comes within this many metres of it. Kept small: several joined walls can " +
                 "have nearly equal tops, and each must stay reachable.")]
        [SerializeField] private float _heightSnapCapture = 0.03f;
        [Tooltip("Once pulled onto a neighbour's top the wall stays there until the wanted " +
                 "height is this far away. Larger than Capture, or the snap would be " +
                 "crossed too fast to feel.")]
        [SerializeField] private float _heightSnapHold = 0.05f;

        // Both are read through these: a field added after the scene was saved arrives as 0
        // there, which would silently turn the snap off.
        private float SnapCapture => _heightSnapCapture > 0.001f ? _heightSnapCapture : 0.03f;
        private float SnapHold => Mathf.Max(SnapCapture, _heightSnapHold > 0.001f ? _heightSnapHold : 0.05f);

        private GrabHand[] _grabHands;

        /// <summary>True while the stick is actively manipulating the selection
        /// (selection must not change during this).</summary>
        public bool IsManipulating { get; private set; }

        private void OnEnable()  => GameContext.Register(this);
        private void OnDisable()
        {
            GameContext.Unregister(this);
            _snapMarker.Dispose();
        }

        private void Update()
        {
            ResolveRefs();

            // Both sticks back at rest: the next refused push may sound again.
            if (!PastDeadzone(_leftListener) && !PastDeadzone(_rightListener))
                _denyLatched = false;

            // Only in Main mode.
            var mgr = GameContext.Get<InteractionModeManager>();
            bool inMain = mgr == null || mgr.Current == InteractionMode.Main;

            // The snap marker belongs to the selected wall and to Main mode, and goes the
            // moment either is gone — checked first, before the early returns below.
            var selNow = GameContext.Get<SelectionController>();
            var primaryNow = selNow != null ? selNow.Primary : null;
            _snapMarker.Tick(Time.deltaTime, inMain && primaryNow != null ? primaryNow.transform : null);

            if (!inMain) { EndManipulation(); return; }

            // Suspended while something else owns the sticks (e.g. a resize arrow is
            // being hovered or dragged) — otherwise resizing with an arrow and rotating/
            // scaling with the stick fought each other on the same transform.
            if (!VRMP.Core.InteractionPermissions.Allows(VRMP.Core.InteractionAction.StickManipulate))
            { EndManipulation(); return; }

            var sel = GameContext.Get<SelectionController>();
            var primary = sel != null ? sel.Primary : null;

            if (primary == null) { EndManipulation(); return; }

            Transform target = primary.transform;

            // If the selected object is CURRENTLY being dragged by a hand, the drag owns
            // it fully — sticks must not also transform it (that fought the constrained
            // rotation and made the object drift). Only reeling/yaw inside GrabHand apply.
            // DraggableWall.OnGrabbed runs the same joint check, so handing over mid-way
            // loses nothing.
            if (IsHeldByAnyHand(target)) { EndManipulation(); return; }

            // A CEILING IS NOT MOVED BY ITS TRANSFORM. It hangs from the walls: its
            // transform is held at identity and every vertex is re-derived from a wall top
            // each frame, so a stick move or rotation written here would be silently
            // erased by the next follow pass — leaving the sticks apparently dead on an
            // object that is visibly selected. Selecting a ceiling is for seeing and
            // deleting it; its shape follows the walls, and its vertices are edited in
            // ceiling mode.
            if (target.GetComponent<VRMP.Ceiling.CeilingSurface>() != null)
            {
                if ((!HandIsDragging(HandSide.Left) && PastDeadzone(_leftListener)) ||
                    (!HandIsDragging(HandSide.Right) && PastDeadzone(_rightListener)))
                    Deny(target);
                EndManipulation();
                return;
            }

            // Rule: a hand that is grip-dragging keeps its stick for reeling (in GrabHand);
            // the OTHER hand's stick resizes the selected object.
            bool leftUsed = false, rightUsed = false;

            // Snapshot BEFORE the first change. ApplyLeft/ApplyRight write the transform
            // immediately, so waiting for IsManipulating (set below) would take the snapshot
            // after the gesture's first frame of movement and lose it from the undo step.
            BeginGestureIfNeeded(target);

            if (!HandIsDragging(HandSide.Left) && _leftListener != null)
                leftUsed = ApplyLeft(target, _leftListener.Thumbstick);

            if (!HandIsDragging(HandSide.Right) && _rightListener != null)
                rightUsed = ApplyRight(target, _rightListener.Thumbstick);

            // Tell SelectionController not to change the selection while we're resizing.
            IsManipulating = leftUsed || rightUsed;

            // Rotating a wall with the stick swings its ends off their joints exactly as
            // pulling an end arrow does, so it must break the same connections. Evaluated
            // when the gesture ENDS, not per frame: mid-rotation the wall is still moving,
            // and judging it there would cut a joint the player is only sweeping past.
            TrackManipulation(target);
        }

        // Rotate ticks for stick yaw; reset with each gesture so every turn starts counting
        // from where the stick began.
        private readonly VRMP.Build.Fx.RotateTicker _rotateTicker = new();

        // One "refused" sound per push: a pinned object held against the stick would
        // otherwise repeat it every frame. Cleared in Update once both sticks are at rest.
        private bool _denyLatched;

        private void Deny(Transform target)
        {
            if (_denyLatched || target == null) return;
            _denyLatched = true;
            VRMP.Build.Fx.ActionSfx.Invalid(target.position);
        }

        // The object the stick was manipulating last frame, so the end of the gesture can
        // be detected without every caller having to report it.
        private Transform _manipulated;

        // One stick gesture = one undo step. Without it the stick changes were invisible to
        // Undo (it undid the step BEFORE them) and to autosave, which keys on
        // UndoManager.Revision.
        private readonly ManipulationRecorder _recorder = new();

        /// <summary>Open a recording the moment a stick leaves its dead zone on a free hand.</summary>
        private void BeginGestureIfNeeded(Transform target)
        {
            if (_recorder.Active) return;

            bool wants =
                (!HandIsDragging(HandSide.Left) && PastDeadzone(_leftListener)) ||
                (!HandIsDragging(HandSide.Right) && PastDeadzone(_rightListener));
            if (wants) _recorder.Begin(target);
        }

        private bool PastDeadzone(ControllerInputListener l)
        {
            if (l == null) return false;
            Vector2 st = l.Thumbstick;
            return Mathf.Abs(st.x) > _deadzone || Mathf.Abs(st.y) > _deadzone;
        }

        private void TrackManipulation(Transform target)
        {
            if (IsManipulating) { _manipulated = target; return; }
            EndManipulation();
        }

        /// <summary>
        /// Close off a stick gesture: the wall has settled, so joints it no longer reaches
        /// are genuinely broken. Same rule and threshold as the resize arrow.
        ///
        /// Called from every exit path, not just the normal one — leaving Main mode,
        /// losing the selection or handing the object to a grabbing hand all end the
        /// gesture just as truly, and an early return that skipped this would strand
        /// _manipulated and check it against the wrong object later.
        /// </summary>
        private void EndManipulation()
        {
            IsManipulating = false;
            _rotateTicker.Reset();

            // The height gesture is over: the next one starts from the wall's real top.
            _rawWall = null;
            _heightSnap.Reset();

            if (_manipulated != null)
            {
                var data = _manipulated.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
                if (data != null)
                    VRMP.Build.Parallelepiped.WallJointRegistry.BreakSeparated(data);

                _manipulated = null;
            }

            // AFTER the joints are judged: the recorded "after" has to include any connection
            // that was just cut, or Undo could not put it back. Also runs when the stick was
            // pushed but nothing moved (a pin forbade it) — Commit records nothing then.
            _recorder.Commit();
        }

        // Returns true if the stick actually did something (past the deadzone).
        private bool ApplyLeft(Transform target, Vector2 stick)
        {
            var pin = target.GetComponent<VRMP.Build.Pin.PinState>();

            // One action at a time: dominant axis.
            if (Mathf.Abs(stick.x) >= Mathf.Abs(stick.y))
            {
                if (Mathf.Abs(stick.x) <= _deadzone) return false;

                float deg = stick.x * _rotateSpeed * Time.deltaTime;
                Quaternion before = target.rotation;
                if (pin != null)
                {
                    if (!pin.CanRotate) { Deny(target); return false; }
                    pin.RotateConstrained(deg); // around pinned point / axis of 2 points
                }
                else
                {
                    target.Rotate(Vector3.up, deg, Space.World);
                }
                _rotateTicker.Add(before, target);
                PropagateJoints(target);
                return true;
            }

            if (Mathf.Abs(stick.y) <= _deadzone) return false;

            // Walls: left-Y changes HEIGHT (floor-anchored). Others: uniform scale.
            var wall = target.GetComponent<VRMP.Build.Parallelepiped.WallTag>();
            if (wall != null)
            {
                StepWallHeight(wall, stick.y * _scaleSpeed * Time.deltaTime);
                PropagateJoints(target);
                return true;
            }

            float factor = 1f + stick.y * _scaleSpeed * Time.deltaTime;

            // Pinned (1 point): scale FROM the pinned point; 2 points: scaling blocked.
            if (pin != null)
            {
                if (!pin.CanScale) { Deny(target); return false; }
                return pin.ScaleConstrained(factor, _minScale, _maxScale);
            }

            // Uniform scaling that PRESERVES proportions.
            Vector3 s = target.localScale * factor;
            float max = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            if (max > _maxScale) s *= _maxScale / max;
            float min = Mathf.Min(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            if (min < _minScale && min > 1e-6f) s *= _minScale / min;
            target.localScale = s;
            return true;
        }

        // --- Wall height with snapping --------------------------------------------------------
        // What the stick WANTS (the raw top) is accumulated here, apart from the height that is
        // shown: the snap pulls the shown top onto a neighbour's, and feeding that back into the
        // raw value would eat the stick's motion and make the wall impossible to pull off it.
        private readonly VRMP.Build.Parallelepiped.WallHeightSnap _heightSnap = new();
        private VRMP.Build.Parallelepiped.WallTag _rawWall;
        private float _rawTop;

        private void StepWallHeight(VRMP.Build.Parallelepiped.WallTag wall, float delta)
        {
            // ChangeHeight works in LOCAL scale units; tops are world metres. k converts.
            float local = wall.transform.localScale.y;
            float h = wall.TopY - wall.BottomY;
            if (local < 1e-6f || h < 1e-6f) { wall.ChangeHeight(delta); return; }
            float k = h / local;

            if (_rawWall != wall)
            {
                _rawWall = wall;
                _rawTop = wall.TopY;
                _heightSnap.Reset();
            }
            _rawTop += delta * k;

            float target = _rawTop;
            bool captured = false;
            var data = wall.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (data != null)
                target = _heightSnap.Resolve(data, _rawTop, SnapCapture, SnapHold, out captured);

            wall.ChangeHeight((target - wall.TopY) / k);

            // Stopped short (min/max height): do not let the wanted top run on past the limit,
            // or the stick would have to be pulled all the way back before the wall moved.
            if (Mathf.Abs(wall.TopY - target) > 1e-3f)
            {
                _rawTop = wall.TopY;
                _heightSnap.Reset();
            }
            else if (captured)
            {
                // One tick when a neighbour's top is taken.
                VRMP.Build.Physical.HandHaptics.Play(HandSide.Left, 0.25f, 0.03f);
            }

            // Show where it latched on while it holds; start fading the moment it lets go.
            if (data != null && _heightSnap.Holding && _heightSnap.HeldWall != null)
                _snapMarker.Show(data, _heightSnap.HeldWall, _heightSnap.HeldEnd, _heightSnap.Held, captured);
            else
                _snapMarker.Release();
        }

        // The "latched here" bead and level lines. Lingers after the stick stops; Update
        // hides it at once when the selection moves off the wall it belongs to.
        private readonly VRMP.Build.Parallelepiped.WallHeightSnapMarker _snapMarker = new();

        private bool ApplyRight(Transform target, Vector2 stick)
        {
            var pin = target.GetComponent<VRMP.Build.Pin.PinState>();

            if (Mathf.Abs(stick.x) >= Mathf.Abs(stick.y))
            {
                if (Mathf.Abs(stick.x) <= _deadzone) return false;

                float deg = stick.x * _rotateSpeed * Time.deltaTime;
                Quaternion before = target.rotation;
                if (pin != null)
                {
                    if (!pin.CanRotate) { Deny(target); return false; }
                    pin.RotateConstrained(deg);
                }
                else
                {
                    target.Rotate(Vector3.up, deg, Space.World);
                }
                _rotateTicker.Add(before, target);
                PropagateJoints(target);
                return true;
            }

            if (Mathf.Abs(stick.y) <= _deadzone) return false;

            // Any pin forbids translation.
            if (pin != null && !pin.CanTranslate) { Deny(target); return false; }

            return MoveAlongHeadLine(target, stick.y * _moveSpeed * Time.deltaTime);
        }

        /// <summary>
        /// Push/pull the object along the line from the player's head.
        ///
        /// The head line is not horizontal, so this move has a vertical component — which
        /// is why the object's OWN positional rule has to be re-applied afterwards. A wall
        /// is floor-anchored (DraggableWall.ConstrainTarget); writing target.position raw
        /// here let it sail off the ground, while the very same wall dragged by hand stayed
        /// seated. Constrain, then commit: never assign the unconstrained position first,
        /// or a wall visibly bobs for a frame.
        /// </summary>
        private bool MoveAlongHeadLine(Transform target, float delta)
        {
            var head = XRRigReference.Instance != null ? XRRigReference.Instance.Head : null;
            if (head == null) return false;

            Vector3 toObj = target.position - head.position;
            float dist = toObj.magnitude;
            if (dist < 1e-4f) return false;

            Vector3 dir = toObj / dist;
            float newDist = Mathf.Max(_minHeadDistance, dist + delta);

            target.position = ConstrainFor(target, head.position + dir * newDist);
            PropagateJoints(target);
            return true;
        }

        /// <summary>
        /// Run <paramref name="desired"/> through the object's own drag constraint, so a
        /// stick move obeys exactly the rule a hand drag obeys. Objects with no Draggable,
        /// and unconstrained ones, pass through untouched.
        /// </summary>
        private static Vector3 ConstrainFor(Transform target, Vector3 desired)
        {
            var draggable = target.GetComponent<Draggable>();
            return draggable != null ? draggable.ApplyPositionConstraint(desired) : desired;
        }

        /// <summary>
        /// Pull joined neighbours back onto their shared joints, as DraggableWall.UpdateDrag
        /// does after a hand drag. A stick move/rotate carries a wall's ends just as a hand
        /// does, so leaving this out tore joints apart on the stick path only.
        /// </summary>
        private static void PropagateJoints(Transform target)
        {
            var data = target.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (data != null) VRMP.Build.Parallelepiped.WallJointSolver.PropagateFrom(data);
        }

        private bool HandIsDragging(HandSide hand)
        {
            if (_grabHands == null) return false;
            foreach (var g in _grabHands)
                if (g != null && g.Hand == hand && g.IsHolding) return true;
            return false;
        }

        // Is this transform currently held by any GrabHand?
        private bool IsHeldByAnyHand(Transform t)
        {
            if (_grabHands == null) return false;
            foreach (var g in _grabHands)
                if (g != null && g.HeldTransform == t) return true;
            return false;
        }

        private void ResolveRefs()
        {
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);

            if (_grabHands == null || _grabHands.Length == 0)
                _grabHands = FindObjectsByType<GrabHand>(FindObjectsSortMode.None);
        }
    }
}
