// GrabHand.cs
// The grab manipulator for one hand. On Grip press it finds a Draggable, then drives
// its BeginDrag/UpdateDrag/EndDrag. Grip release drops it.
//
// TOUCH FIRST, THEN RAY.
// The hand is always tested against what it is physically touching before any ray is
// cast. Ray-first is wrong whenever the hand is inside or against an object: the ray
// starts within that object's collider, misses it, and hits whatever is behind —
// so reaching into a box to grab it would grab the wall beyond it instead.
// Touching something is an unambiguous statement of intent; the ray is only the
// fallback for objects out of arm's reach.
//
// Put one per hand. It reads:
//   - hand pose from XRRigReference (by HandSide)
//   - grip value from a ControllerInputListener (assign or auto-find by hand)

using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;

namespace VRMP.Build
{
    // The old GrabMode enum (Raycast | DirectTouch) is gone: touch and ray are no longer
    // alternatives, they are tried in order. Its serialized "_mode" value is left behind
    // in the player prefab and is simply ignored.

    public class GrabHand : MonoBehaviour
    {
        [Header("Hand")]
        [SerializeField] private HandSide _hand = HandSide.Right;

        [Tooltip("Grip value source. Leave empty to auto-find the listener for this hand.")]
        [SerializeField] private ControllerInputListener _listener;

        [Header("Grab")]
        [Tooltip("Press threshold for grip (0..1).")]
        [SerializeField] private float _gripThreshold = 0.5f;
        [SerializeField] private LayerMask _grabMask = ~0;

        [Tooltip("Reach of the touch test around the hand. Anything overlapping this is " +
                 "grabbed directly, before any ray is considered.")]
        [SerializeField] private float _touchRadius = 0.08f;

        [Tooltip("Ray range for objects too far to touch. Set 0 to disable far grabbing.")]
        [SerializeField] private float _maxDistance = 20f;

        [Header("Near (in-hand) grab")]
        [Tooltip("If the hand is within this distance of the object when grabbing, the " +
                 "object attaches rigidly to the hand (position + rotation follow it).")]
        [SerializeField] private float _nearGrabRadius = 0.15f;

        [Header("Reeling / rotation (stick of this same hand)")]
        [Tooltip("Meters per second of reeling at full stick Y.")]
        [SerializeField] private float _reelSpeed = 2f;
        [Tooltip("Degrees per second of yaw at full stick X.")]
        [SerializeField] private float _rotateSpeed = 90f;
        [SerializeField] private float _reelDeadzone = 0.15f;

        private Transform _handTransform;
        private Draggable _held;
        private bool _wasPressed;

        // Trigger-hold duplicate gesture: once the trigger has been held for a moment AND
        // the hand has moved past a threshold, duplicate a target and drag the copy.
        //
        // TIME + DISTANCE, not distance alone. With distance only, the flick of a hand
        // that comes with an ordinary click (pick / select) was enough to make a copy.
        // Requiring a short hold first means a click stays a click; a clone needs the
        // player to deliberately hold, then pull.
        [Header("Duplicate on trigger-drag")]
        [SerializeField] private float _triggerThreshold = 0.5f;
        [Tooltip("Hand movement (m) while holding the trigger before a duplicate-drag starts.")]
        [SerializeField] private float _dragMoveThreshold = 0.03f;
        [Tooltip("Seconds the trigger must be held before hand movement can start a " +
                 "duplicate-drag (both this AND Drag Move Threshold must be met). " +
                 "0 = no wait. Leave NEGATIVE for the default (0.3 s).")]
        // -1 sentinel: GrabHand is already serialized in the player prefab, so a new field
        // arrives as 0 there — which would read as "no wait" and silently change nothing.
        [SerializeField] private float _dragHoldTime = -1f;

        private float DragHoldTime => _dragHoldTime < 0f ? 0.3f : _dragHoldTime;

        // CLONE LOCK AFTER A MODE CHANGE. The trigger that pressed a mode / tool button is
        // usually still held as the hand swings back over the room, and that same press
        // used to turn into a copy of whatever the ray landed on. Any change of the
        // interaction mode (panel modes, Pause) or of a tool mode (PIN, GROUP, ORTHO…)
        // locks the START of a clone for this long; a press that began during the lock
        // never clones, even after it ends. A copy already being dragged is not dropped.
        [Tooltip("Seconds after any mode change (panel mode, Pause, PIN/GROUP/ORTHO…) during " +
                 "which a trigger press cannot start a duplicate-drag. 0 = no lock. Leave " +
                 "NEGATIVE for the default (2 s).")]
        // -1 sentinel, same reason as _dragHoldTime.
        [SerializeField] private float _modeChangeCloneLock = -1f;

        private float ModeChangeCloneLock =>
            _modeChangeCloneLock < 0f ? 2f : _modeChangeCloneLock;

        private float _cloneLockUntil;
        private int _modeSignature;
        private bool _modeSignatureValid; // first frame only records, never locks

        private bool _triggerWasPressed;
        private bool _triggerClaimed; // this press marks an opening corner, not a duplicate
        private Vector3 _triggerStartPos;
        private float _triggerStartTime;
        private Draggable _duplicated; // the copy currently dragged by trigger

        // What the trigger was aimed at when it went DOWN. The copy is made only after
        // the hold time and _dragMoveThreshold of hand travel, and re-aiming then was a miss waiting to
        // happen on small objects: 3 cm of hand travel slides a ray clean off a 5 cm
        // block across the room, or pulls the hand out of touch range of a cup.
        private Draggable _dupSource;
        private Vector3 _dupGrabPoint;
        private bool _dupByRay;

        // Far-grab anchor: the point the ray hit, kept in the held object's own frame so
        // it rides along as the object moves. Published to HandHoldTarget so the visible
        // ray can bend to it. Null for touch / in-hand grabs, which have no gap to draw.
        private Transform _anchorObject;
        private Vector3 _anchorLocal;

        /// <summary>Which hand this manipulator represents.</summary>
        public HandSide Hand => _hand;
        /// <summary>True while this hand is actively dragging something.</summary>
        public bool IsHolding => _held != null || _duplicated != null;

        /// <summary>
        /// Is this hand dragging a trigger-made duplicate right now? The trigger is shared
        /// with picking (the GROUP tool), and a press that started a duplicate belongs to
        /// the duplicate.
        /// </summary>
        public bool IsDuplicating => _duplicated != null;

        /// <summary>Read-only: does this hand's stick reel / yaw what it holds? (hints)</summary>
        public bool StickReels
        {
            get
            {
                var active = _duplicated != null ? _duplicated : _held;
                return active != null && active.StickAdjustable;
            }
        }

        /// <summary>
        /// What this hand could grab by touch right now, or null — the very object that
        /// makes HandReach mute this hand's ray.
        ///
        /// Exposed because muting the ray leaves ray-driven systems with no target at all,
        /// which reads to the player as "the button did nothing" while the object is
        /// literally under their fingers. A consumer that must still name a target (B/Y
        /// delete) asks here once the ray has stood down for Reach.
        /// </summary>
        public Draggable TouchTarget => FindByTouch(out _);

        /// <summary>The transform this hand is currently dragging (or null).</summary>
        public Transform HeldTransform =>
            _duplicated != null ? _duplicated.transform
            : _held != null ? _held.transform
            : null;

        private void Update()
        {
            ResolveRefs();
            if (_handTransform == null || _listener == null) return;

            // Dragging is only allowed in Main mode. If a mode manager is registered and
            // we're not in Main (RoomPositioning / Build / Pause), drop anything held and
            // skip. No manager yet = allow (nothing to gate against).
            var mgr = VRMP.Core.GameContext.Get<VRMP.Modes.InteractionModeManager>();

            // Before the Main gate, so a change seen while outside Main still locks.
            TrackModeChanges(mgr);

            if (mgr != null && mgr.Current != VRMP.Modes.InteractionMode.Main)
            {
                if (_held != null) Release();
                EndDuplicate();
                _wasPressed = false;

                // Keep following the trigger while away. Otherwise a trigger still held on
                // the way back into Main (the one that pressed the mode button) reads as a
                // fresh press there — and a fresh press latches a clone target.
                _triggerWasPressed = _listener.Trigger >= _triggerThreshold;
                return;
            }

            MainDragUpdate();
        }

        private void MainDragUpdate()
        {
            PublishReach();

            // Duplicate-drag runs only when permitted (e.g. the PIN tool forbids it).
            if (VRMP.Core.InteractionPermissions.Allows(VRMP.Core.InteractionAction.Duplicate))
                HandleTriggerDuplicate();
            else
            {
                // Keep the edge tracking honest while forbidden: a press that BEGAN under
                // a builder or an arrow drag is claimed, so it never turns into a clone
                // mid-hold once the permission comes back.
                //
                // The latched target is deliberately KEPT while a press is held. A block
                // that arrives MID-hold (the ray sliding across the selected object's
                // resize arrow as the hand pulls) used to wipe it, and the clone then
                // started from whatever the ray was on by then — a different object.
                // Now the clone simply starts from the original target once the block
                // passes. Every new press latches afresh, and release clears it below.
                bool trig = _listener.Trigger >= _triggerThreshold;
                if (trig && !_triggerWasPressed) _triggerClaimed = true;
                if (!trig) _dupSource = null;

                // The permission gates STARTING a clone, never finishing one. Something can
                // claim Duplicate mid-drag — the ray crossing the copy's own resize arrow,
                // which travel with it — and the release used to be skipped then: the copy
                // stayed glued to the hand and its creation never reached the undo history.
                if (!trig) EndDuplicate();

                _triggerWasPressed = trig;
            }

            // Grip-dragging runs only when permitted — the resize arrows claim the grip
            // while the laser is on one, so it resizes instead of grabbing the object.
            bool pressed = _listener.Grip >= _gripThreshold
                && VRMP.Core.InteractionPermissions.Allows(VRMP.Core.InteractionAction.Drag);

            if (pressed && !_wasPressed) TryGrab();
            else if (!pressed && _wasPressed) Release();

            // Stick controls apply to whatever this hand is currently dragging.
            var active = _duplicated != null ? _duplicated : _held;
            if (active == null) _rotateTicker.Reset();
            if (active != null)
            {
                Vector2 stick = _listener.Thumbstick;

                // Only one action at a time: use the dominant stick axis.
                if (Mathf.Abs(stick.y) >= Mathf.Abs(stick.x))
                {
                    if (Mathf.Abs(stick.y) > _reelDeadzone)
                        active.AdjustDistance(stick.y * _reelSpeed * Time.deltaTime);
                }
                else
                {
                    if (Mathf.Abs(stick.x) > _reelDeadzone)
                    {
                        // Measured around RotateYaw: attached / constrained grabs ignore
                        // the stick, and those must stay silent.
                        Quaternion before = active.transform.rotation;
                        active.RotateYaw(stick.x * _rotateSpeed * Time.deltaTime);
                        _rotateTicker.Add(before, active.transform);
                    }
                }

                active.UpdateDrag();

                // After UpdateDrag, so the published point is where the object is now.
                if (_anchorObject != null && _anchorObject == active.transform)
                    HandHoldTarget.Report(_hand, _anchorObject.TransformPoint(_anchorLocal));
            }

            _wasPressed = pressed;
        }

        // Trigger held long enough + hand moved past threshold -> duplicate a target and
        // drag the copy. Source: the grip-held object if any, otherwise the raycast/touch
        // target latched on the press.
        private void HandleTriggerDuplicate()
        {
            bool trig = _listener.Trigger >= _triggerThreshold;

            if (trig && !_triggerWasPressed)
            {
                _triggerStartPos = _handTransform.position; // trigger down
                _triggerStartTime = Time.time;

                // One press, one intent: a press that marks a window/door corner keeps
                // owning the hold, so stretching the opening never clones the wall.
                var openings = VRMP.Core.GameContext.Get<VRMP.Build.Openings.OpeningController>();
                _triggerClaimed = openings != null && openings.Hand == _hand && openings.ClaimsPress;

                // Latch the target now, while the aim is still the player's intent.
                _dupSource = _held != null ? null : FindDuplicateTarget(out _dupGrabPoint, out _dupByRay);

                // A press that BEGINS inside the post-mode-change lock never clones, even
                // once the lock has run out mid-hold.
                if (Time.time < _cloneLockUntil) _triggerClaimed = true;
            }

            // Start the duplicate-drag once the trigger has been held long enough AND the
            // hand has moved enough. Both are checked every frame and the distance is from
            // the press point, so the order does not matter: an early pull starts the copy
            // the moment the hold time is up, a still hand starts it as soon as it moves.
            if (trig && _duplicated == null && !_triggerClaimed &&
                Time.time - _triggerStartTime >= DragHoldTime &&
                (_handTransform.position - _triggerStartPos).sqrMagnitude >
                _dragMoveThreshold * _dragMoveThreshold)
            {
                StartDuplicateDrag();
            }

            // Release ends the duplicate drag.
            if (!trig) EndDuplicate();

            if (!trig) _dupSource = null;

            _triggerWasPressed = trig;
        }

        private void StartDuplicateDrag()
        {
            // Source = grip-held object, else what the trigger was aimed at when it went
            // down (latched in HandleTriggerDuplicate) — and NOTHING else.
            //
            // There used to be a fallback to "whatever is touched / pointed at now". By
            // the time a clone starts the hand has held for the hold time and travelled
            // past the move threshold, so "now" is no longer what the player aimed at:
            // a press begun on one object (or on empty space) cloned another. No target
            // at the press, or one deleted / grabbed mid-press, means no clone.
            bool byRay = false;
            Vector3 grabPoint = default;
            Draggable source = null;
            if (_held != null) source = _held;
            else if (_dupSource != null && _dupSource.CanDrag)
            {
                source = _dupSource;
                grabPoint = _dupGrabPoint;
                byRay = _dupByRay;
            }
            _dupSource = null;
            if (source == null)
            {
                _triggerClaimed = true; // this press is spent; do not retry every frame
                return;
            }

            // Where the copy is held, for the bent ray. Taken from the source before the
            // grip hold is dropped below; the copy is spawned at the source's exact pose,
            // so the same world point lands on the same spot of it.
            bool farHold;
            if (source == _held)
            {
                farHold = _anchorObject == source.transform;
                if (farHold) grabPoint = _anchorObject.TransformPoint(_anchorLocal);
            }
            else
            {
                farHold = byRay && !IsHandNear(source);
            }

            // A group duplicates whole. `source` is already the group's ROOT (both of
            // GrabHand's target searches resolve through GroupRoot), so the Instantiate
            // below deep-copies the members with it and nothing extra is needed here —
            // except giving the copy its own identity, which happens after the clone.
            bool isGroup = source.GetComponent<VRMP.Build.Group.GroupRootTag>() != null;

            // Drop the grip hold; the trigger now owns the duplicate.
            if (_held == source) Release();

            // Parent the copy under the world pivot so it belongs to the room.
            var copy = Instantiate(source.gameObject,
                source.transform.position, source.transform.rotation, VRMP.Build.WorldPivot.Root);

            // A copied group must not share the original's id. Reidentify also re-stamps
            // every member and rebuilds the root's member list, which Instantiate cannot
            // carry across because it is not serialized. It clears the members' pins and
            // wall joints too — the loop below only ever sees the ROOT, one level up from
            // the actual blocks.
            if (isGroup)
            {
                // The copy is scaled by its own root, so it must keep that scale rather
                // than inherit the pivot's — Instantiate with a parent preserves world
                // scale, which is what we want, so nothing to do but re-identify.
                VRMP.Build.Group.GroupFactory.Reidentify(copy);
            }

            // A fresh duplicate must not inherit the source's pins.
            var copiedPin = copy.GetComponent<VRMP.Build.Pin.PinState>();
            if (copiedPin != null) Destroy(copiedPin);

            // Nor its joints — a copy stands somewhere else, and inheriting the ids would
            // register it as a co-member of joints it is nowhere near, so dragging the
            // original would stretch the copy across the room. Clear the fields rather
            // than destroying the component: it is a PlacedBlockTag, and destroying it
            // would take the copy's BlockId with it.
            var copiedData = copy.GetComponent<VRMP.Build.Parallelepiped.WallDataTag>();
            if (copiedData != null)
            {
                copiedData.WallUid = 0;
                copiedData.JointA = 0;
                copiedData.JointB = 0;
            }

            _duplicated = copy.GetComponent<Draggable>();
            if (_duplicated == null) { Destroy(copy); return; }

            // Still at the source's exact pose, so the puff outlines what was copied.
            VRMP.Build.Fx.BlockFx.PlayClone(copy);

            _duplicated.BeginDrag(_handTransform);
            _duplicated.MarkFreshCopy();
            SetAnchor(farHold ? copy.transform : null, grabPoint);

            // The new object becomes the current Edit selection.
            //
            // While the GROUP tool is running this is refused (SelectExternally will not
            // replace a multi-selection it does not own), so the copy is offered to that
            // tool instead. It takes it only if the tool's Auto Pick Duplicates option is
            // set, and only if the copy passes the same rules a hand-made pick would.
            var sel = VRMP.Core.GameContext.Get<VRMP.Modes.SelectionController>();
            var selectable = copy.GetComponent<VRMP.Modes.Selectable>();
            if (sel != null && selectable != null)
            {
                sel.SelectExternally(selectable);
                VRMP.Build.Group.GroupController.OfferDuplicate(selectable);
            }
        }

        private void TryGrab()
        {
            Draggable found = FindGrabTarget(out Vector3 grabPoint, out bool byRay);
            if (found != null && found.CanDrag)
            {
                // Far = reached by the ray and not right at the hand: the grabs whose ray
                // bends to the object. Only steers the visual — the attach rule below is
                // unchanged and still asks IsHandNear alone.
                bool near = IsHandNear(found);
                bool far = byRay && !near;

                var pinState = found.GetComponent<VRMP.Build.Pin.PinState>();

                if (pinState != null && pinState.HasAnyPin)
                {
                    // Pinned object: dragging ROTATES about the pins. 3+ pins = locked.
                    if (!pinState.CanRotate) return;
                    _held = found;
                    _held.BeginConstrainedDrag(_handTransform, grabPoint, pinState);
                }
                else
                {
                    _held = found;

                    // Near grab (hand at the object) -> rigid in-hand attachment;
                    // far grab (by ray) -> the usual reeling/stick mechanics.
                    if (found.SupportsAttachedGrab && near)
                        _held.BeginAttachedDrag(_handTransform);
                    else
                        _held.BeginDrag(_handTransform);
                }

                SetAnchor(far ? found.transform : null, grabPoint);

                // The grabbed object becomes the current selection — resolved to the
                // group, so grabbing one member selects the whole group rather than
                // leaving the highlight on a single block of it.
                var sel = VRMP.Core.GameContext.Get<VRMP.Modes.SelectionController>();
                var selectable = VRMP.Build.Group.GroupRoot.ResolveSelectable(
                    found.GetComponent<VRMP.Modes.Selectable>());
                if (sel != null && selectable != null)
                    sel.SelectExternally(selectable);
            }
        }

        private readonly Collider[] _nearBuf = new Collider[32];

        /// <summary>
        /// Is the hand within the near-grab radius of the object's colliders?
        ///
        /// Asked of the physics engine with an overlap sphere, NOT Collider.ClosestPoint.
        /// ClosestPoint only works on box / sphere / capsule / convex-mesh colliders; on a
        /// NON-convex MeshCollider it hands back the query point itself, i.e. distance 0.
        /// Every placed shape (cup, tables, trunk — ShapeMesh) and every wall with an
        /// opening carries exactly such a collider, so they all read as "in the hand"
        /// from across the room: a cup taken by the ray was attached rigidly to the hand
        /// and the stick could neither reel nor turn it, and the bent ray never showed.
        /// An overlap tests the real triangles, and resolving each hit through GroupRoot
        /// makes a group's members count for the group.
        /// </summary>
        private bool IsHandNear(Draggable d)
        {
            if (d == null) return false;
            int n = Physics.OverlapSphereNonAlloc(_handTransform.position, _nearGrabRadius,
                                                  _nearBuf, _grabMask,
                                                  QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _nearBuf[i];
                if (c == null || !c.enabled) continue;
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(c)) continue;
                if (VRMP.Build.Group.GroupRoot.ResolveDraggable(
                        c.GetComponentInParent<Draggable>()) == d)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Squared distance from a point to a collider, for RANKING colliders already known
        /// to touch the hand. Non-convex meshes fall back to their bounds — ClosestPoint
        /// would return the point itself (see IsHandNear) and so beat everything, e.g. the
        /// table winning over the cup actually under the fingers.
        /// </summary>
        private static float SqrDistance(Collider c, Vector3 p)
        {
            Vector3 q = c is MeshCollider mc && !mc.convex
                ? c.bounds.ClosestPoint(p)
                : c.ClosestPoint(p);
            return (q - p).sqrMagnitude;
        }

        // Rotate ticks for the held object's stick yaw; restarts with every new hold.
        private readonly VRMP.Build.Fx.RotateTicker _rotateTicker = new();

        private void Release()
        {
            if (_held != null)
            {
                _held.EndDrag();
                _held = null;
            }
        }

        /// <summary>Put down the trigger-made copy, if any. Its EndDrag records the clone.</summary>
        private void EndDuplicate()
        {
            if (_duplicated == null) return;
            var copy = _duplicated;
            _duplicated = null;
            copy.EndDrag();
        }

        // A hand switched off mid-gesture (player despawned, scene change) must not leave
        // an object hanging in the air with its undo entry never written.
        private void OnDisable()
        {
            Release();
            EndDuplicate();
        }

        /// <summary>
        /// Tell everyone else whether this hand is within touching distance of something
        /// grabbable, so their rays can stand down while it is.
        ///
        /// Runs EVERY frame, not just when the grip is pressed: the point is to suppress
        /// rays before the player acts, otherwise a trigger click with the hand inside a
        /// box still selects whatever the ray found behind it.
        ///
        /// A hand that is already holding something also counts — its ray must not start
        /// picking things while an object is in it.
        /// </summary>
        private void PublishReach()
        {
            if (IsHolding)
            {
                HandReach.ReportTouching(_hand);

                // A hand carrying something must not spring open into a pointing finger
                // because it drifted past the button palette — the object would look
                // dropped while it is still held. Put it down, then press.
                VRMP.Build.Physical.HandPointing.ReportBusy(_hand);
                return;
            }

            var touched = FindByTouch(out _);

            // The FLOOR is a Draggable too, and the player is permanently standing next to
            // it — treating that as "touching something" would mute every ray in the game
            // for good, including the build ray that aims AT the floor. Only real objects
            // suppress a ray.
            if (touched != null && !(touched is DraggableFloor))
                HandReach.ReportTouching(_hand);
        }

        /// <summary>
        /// Find something to grab: whatever the hand is TOUCHING first, and only if it is
        /// touching nothing, whatever the ray points at.
        ///
        /// The order matters. A ray originating inside a collider does not hit it, so
        /// with ray-first a hand placed on (or reached into) an object would grab the
        /// thing behind it instead of the obvious one under the fingers.
        /// </summary>
        private Draggable FindGrabTarget(out Vector3 grabPoint, out bool byRay)
        {
            byRay = false;
            var touched = FindByTouch(out grabPoint);
            if (touched != null) return touched;

            if (_maxDistance <= 0f) return null;
            byRay = true;
            return FindByRaycast(out grabPoint);
        }

        /// <summary>
        /// What a trigger-drag on this hand clones: what the hand TOUCHES first, then —
        /// on the selection hand — what is HIGHLIGHTED, and only then this script's own
        /// ray.
        ///
        /// The highlight comes before our ray because the player clones what lights up.
        /// The two rays used to disagree: the highlight casts with the selection mask,
        /// this one with the grab mask, and on a small object far away the trigger-pull
        /// itself nudges the wrist enough for one of them to slip off. The object glowed,
        /// the trigger was pulled, and nothing was copied. Same rule as B/Y delete
        /// (CancelOrDeleteController.ResolveTarget): highlight and action agree.
        /// </summary>
        private Draggable FindDuplicateTarget(out Vector3 grabPoint, out bool byRay)
        {
            byRay = false;
            var touched = FindByTouch(out grabPoint);
            if (touched != null) return touched;

            var sel = VRMP.Core.GameContext.Get<VRMP.Modes.SelectionController>();
            if (sel != null && sel.SelectHand == _hand &&
                sel.TryGetHover(out var hovered, out var hoverPoint))
            {
                // Something IS highlighted: it is the answer, even when it cannot be
                // cloned (a window marker, the floor). Falling through to our own ray
                // here used to copy whatever that ray — on a different mask — hit BEHIND
                // the highlighted thing.
                var d = HoveredDraggable(hovered);
                byRay = d != null;
                if (d != null) grabPoint = hoverPoint;
                return d;
            }

            if (_maxDistance <= 0f) return null;
            byRay = true;
            return FindByRaycast(out grabPoint);
        }

        // The Draggable behind a highlighted Selectable, or null when it is not something
        // a clone may copy. Mirrors FindByRaycast's filters, since the highlight sees more
        // layers than the grab ray: no opening markers / frames (their parent is the WALL,
        // which must not be cloned by aiming at a window), no floor, nothing disabled.
        private static Draggable HoveredDraggable(VRMP.Modes.Selectable hovered)
        {
            if (hovered == null) return null;
            if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(hovered)) return null;

            var d = VRMP.Build.Group.GroupRoot.ResolveDraggable(
                hovered.GetComponentInParent<Draggable>());
            if (d == null || !d.isActiveAndEnabled || d is DraggableFloor) return null;
            return d;
        }

        // --- Clone lock after a mode change ----------------------------------------
        //
        // Polled, not subscribed: the interaction mode has an event, but tool modes do not
        // share one — they toggle from menu buttons, physical buttons and ToolModeRules.
        // ToolModes already lists them all, so one signature catches every path.

        private void TrackModeChanges(VRMP.Modes.InteractionModeManager mgr)
        {
            // No manager yet (first frames): nothing to compare against, and recording a
            // placeholder would read its arrival as a "mode change" and lock at startup.
            if (mgr == null) return;

            int sig = (int)mgr.Current;
            var modes = VRMP.Core.ToolModes.All;
            for (int i = 0; i < modes.Count; i++)
            {
                var m = modes[i];
                if (m != null && m.IsModeActive) sig ^= 1 << (8 + (int)m.ModeId);
            }

            if (!_modeSignatureValid)
            {
                _modeSignature = sig;
                _modeSignatureValid = true;
                return;
            }
            if (sig == _modeSignature) return;
            _modeSignature = sig;

            _cloneLockUntil = Time.time + ModeChangeCloneLock;
            _dupSource = null;

            // The press in progress (usually the very one that clicked the button) is dead
            // for cloning, however long it is still held.
            if (_listener.Trigger >= _triggerThreshold) _triggerClaimed = true;
        }

        /// <summary>Remember (or forget, with null) the far-grab point on the held object.</summary>
        private void SetAnchor(Transform obj, Vector3 worldPoint)
        {
            _anchorObject = obj;
            _anchorLocal = obj != null ? obj.InverseTransformPoint(worldPoint) : Vector3.zero;
        }

        // NOT routed through HandRay.Cast, deliberately. This runs only when FindByTouch
        // found nothing, so the Reach rule is already satisfied by construction — but
        // HandRay would ALSO apply the menu-UI rule, and whether pointing at the menu
        // should block a grip-grab is a behaviour question, not a deduplication one.
        // Left as-is so this refactor changes no behaviour; revisit deliberately.
        private Draggable FindByRaycast(out Vector3 grabPoint)
        {
            var handT = VRMP.Build.HandRay.Transform(_hand) ?? _handTransform;
            var ray = new Ray(handT.position, handT.forward);
            if (Physics.Raycast(ray, out var hit, _maxDistance, _grabMask, QueryTriggerInteraction.Ignore))
            {
                grabPoint = hit.point;

                // An opening marker is a child of its wall, so GetComponentInParent would
                // walk straight past it and hand back the WALL's Draggable — grabbing a
                // window would drag the whole wall. Markers are not grabbable at all.
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(hit.collider)) return null;

                // Resolved to the group: a hit on one member drags the whole group.
                // GetComponentInParent alone is NOT enough — it returns the member's own
                // Draggable even though that component is disabled (its includeInactive
                // flag is about GameObjects, not Behaviours). See GroupRoot's header.
                return VRMP.Build.Group.GroupRoot.ResolveDraggable(
                    hit.collider.GetComponentInParent<Draggable>());
            }
            grabPoint = _handTransform.position;
            return null;
        }

        private Draggable FindByTouch(out Vector3 grabPoint)
        {
            // Reachable from outside now (TouchTarget), so it can run before the first
            // ResolveRefs rather than only from Update.
            if (_handTransform == null)
            {
                grabPoint = Vector3.zero;
                return null;
            }

            grabPoint = _handTransform.position; // touch grab: the hand itself
            var hits = Physics.OverlapSphere(_handTransform.position, _touchRadius, _grabMask, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            Draggable bestD = null;
            foreach (var c in hits)
            {
                if (VRMP.Build.Openings.OpeningDecoration.IsDecoration(c)) continue; // see FindByRaycast

                var d = VRMP.Build.Group.GroupRoot.ResolveDraggable(
                    c.GetComponentInParent<Draggable>());   // see FindByRaycast
                if (d == null || !d.CanDrag) continue;
                float dist = SqrDistance(c, _handTransform.position);
                if (dist < best) { best = dist; bestD = d; }
            }
            return bestD;
        }

        private void ResolveRefs()
        {
            if (_handTransform == null && XRRigReference.Instance != null)
                _handTransform = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
            {
                _listener = ControllerInputListener.For(_hand);
            }
        }
    }
}
