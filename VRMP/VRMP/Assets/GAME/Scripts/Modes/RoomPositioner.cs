// RoomPositioner.cs
// Positioning of the whole room (World Pivot). Active only in RoomPositioning mode.
//
// EVERYTHING IS TWO-HANDED. The axis does not add a gesture, it CHANGES what the
// two-handed grab means — so there is only ever one way to grab, and the axis alone
// says what that grab does:
//
//   No axis  -> free placement. Midpoint drives translation (3D), the horizontal angle
//               between the hands drives yaw. No scaling. This is the original feel.
//   Axis set -> pure turntable. The same two-handed grab ONLY spins the room around the
//               axis; it cannot be dragged off it. Useful for lining a room up with a
//               real wall without nudging the alignment you already have.
//
// TRIGGER places / moves the vertical axis marker at the ray hit.
// SECONDARY (B/Y) — the same button that deletes elsewhere — removes the axis, and the
//   grab goes back to free placement. No need to aim at the axis to remove it: the room
//   only ever has one, so there is nothing to disambiguate.
//
// Height calibration: grab with ONE grip while the hand is close to the axis (within the
//   grab radius) to raise/lower the world on Y only (1:1 with the hand). This is the ONLY
//   single-handed gesture left; one-handed rotation around the axis is gone, folded into
//   the two-handed grab above.
//
// Standalone system. Registers in GameContext. Assign World Pivot + axis prefab.

using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;
using VRMP.Core;
using VRMP.Build;

namespace VRMP.Modes
{
    public class RoomPositioner : MonoBehaviour
    {
        [Header("Target")]
        [Tooltip("The world pivot transform moved/rotated by two-handed grab.")]
        [SerializeField] private Transform _worldPivot;

        [Header("Input")]
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private float _gripThreshold = 0.5f;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Header("Two-handed move multipliers")]
        [Tooltip("Multiplier on the two-handed translation (1 = hands move the room 1:1).")]
        [SerializeField] private float _moveMultiplier = 1f;
        [Tooltip("Extra multiplier applied to the VERTICAL component on top of the move multiplier.")]
        [SerializeField] private float _verticalMoveMultiplier = 1f;

        [Header("Axis (turntable pivot for the two-handed grab)")]
        [Tooltip("Marker prefab spawned/moved to the placed axis position.")]
        [SerializeField] private GameObject _axisPrefab;
        [Tooltip("Layers the axis-placement ray can hit.")]
        [SerializeField] private LayerMask _axisSurfaceMask = ~0;
        [SerializeField] private float _axisMaxDistance = 20f;

        [Header("Axis removal")]
        [Tooltip("Hand whose Secondary (B/Y) button removes the placed axis. Same button " +
                 "that deletes objects in Main mode; no need to aim at the axis.")]
        [SerializeField] private HandSide _removeAxisHand = HandSide.Right;

        [Header("Height calibration (grab near the axis)")]
        [Tooltip("If a hand is within this distance of the axis, grip calibrates height (Y) instead of rotating.")]
        [SerializeField] private float _heightGrabRadius = 0.25f;
        [Tooltip("Pulse amplitude of the axis marker when a hand is close enough to grab height.")]
        [SerializeField] private float _pulseAmplitude = 0.2f;
        [SerializeField] private float _pulseSpeed = 6f;

        [Header("Axis dimming (while two-handed grab)")]
        [Tooltip("Material swapped onto the axis marker while both hands drag the room " +
                 "(grey / semi-transparent). Leave empty to hide the marker instead.")]
        [SerializeField] private Material _axisDimMaterial;

        private bool _grabbing;
        // Reference frame captured when the two-handed grab starts.
        private Vector3 _startMid;      // midpoint between hands at grab start
        private float _startYaw;        // hand-vector yaw at grab start (degrees)
        private Vector3 _pivotStartPos; // world pivot pose at grab start
        private Quaternion _pivotStartRot;

        // --- Axis (turntable pivot for the two-handed grab) ---
        private GameObject _axisInstance;   // spawned marker; also means "axis is set"

        /// <summary>Read-only: is the vertical axis set? (controller hints)</summary>
        public bool HasAxis => _axisInstance != null;
        private bool _prevTriggerL, _prevTriggerR;
        private Vector3 _axisBaseScale = Vector3.one;

        // Which kind of two-handed grab is in progress. Captured at grab START and held
        // for the whole gesture: placing or removing the axis mid-drag must not silently
        // swap the room from spinning to sliding under the player's hands.
        private bool _grabIsTurntable;
        private Vector3 _grabAxisPoint;     // axis position captured at grab start

        // Secondary-button subscription (axis removal). The listener is remembered so the
        // unsubscribe always hits the same object ResolveRefs may have since replaced.
        private bool _removeSubscribed;
        private ControllerInputListener _subscribedListener;

        // Set while the mode is inactive; makes the first active frame arm the trigger
        // edges from the CURRENT trigger state instead of firing on a still-held press
        // (the very press that clicked the menu button that entered this mode).
        private bool _armTriggerEdges = true;

        // Original renderer materials of the axis marker, cached so the dim swap
        // (during a two-handed grab) can be reverted exactly.
        private Renderer[] _axisRenderers;
        private Material[][] _axisOriginalMaterials;
        private bool _axisDimmed;

        // --- Height calibration ---
        private bool _calibratingHeight;
        private HandSide _heightHand;
        private float _heightStartHandY;    // hand Y at grab start
        private float _pivotStartY;         // world pivot Y at grab start

        private void OnEnable()
        {
            GameContext.Register(this);
            ResolveRefs();
            SubscribeRemoveAxis();
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            UnsubscribeRemoveAxis();

            // The marker is spawned parentless, so nothing else would ever clean it up:
            // if this component goes away, Update stops running and the axis would be
            // stranded in the scene for good.
            if (_axisInstance != null) RemoveAxis();
        }

        // --- Secondary (B/Y) = remove the axis -----------------------------------
        // The same button that deletes objects in Main mode. It is free here:
        // CancelOrDeleteController bails out of every mode but Main, and
        // ModeTransitionController only handles Pause, so nothing else claims it in
        // RoomPositioning.
        private void SubscribeRemoveAxis()
        {
            var listener = _removeAxisHand == HandSide.Left ? _leftListener : _rightListener;
            if (_removeSubscribed || listener == null) return;
            listener.OnButtonChanged += HandleRemoveAxisButton;
            _subscribedListener = listener;
            _removeSubscribed = true;
        }

        private void UnsubscribeRemoveAxis()
        {
            if (_removeSubscribed && _subscribedListener != null)
                _subscribedListener.OnButtonChanged -= HandleRemoveAxisButton;
            _subscribedListener = null;
            _removeSubscribed = false;
        }

        private void HandleRemoveAxisButton(string name, bool pressed)
        {
            if (!pressed || name != "Secondary") return;
            if (InputGate.Blocked) return;

            // Only in our own mode — the listener keeps firing everywhere else, and in
            // Main this press belongs to CancelOrDeleteController.
            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null || mgr.Current != InteractionMode.RoomPositioning) return;

            if (_axisInstance == null) return;

            RemoveAxis();
            InputGate.Trigger();
            Debug.Log("[VRMP] Axis removed — two-handed grab is free placement again.");
        }

        // Drop the marker and every cached reference to it, so a later axis starts clean
        // instead of restoring materials onto a destroyed object.
        private void RemoveAxis()
        {
            // Restore first: if the axis is removed mid-grab, the renderers are dimmed and
            // the cached originals are about to go with them.
            SetAxisDimmed(false);

            Destroy(_axisInstance);
            _axisInstance = null;
            _axisRenderers = null;
            _axisOriginalMaterials = null;
            _axisDimmed = false;

            // An in-flight grab keeps its captured gesture (see BeginGrab): the room must
            // not jump from spinning to sliding under hands that never let go.
        }

        private void Update()
        {
            ResolveRefs();
            // The listeners often appear only after this component is enabled (they live
            // on the spawned local-player prefab), so OnEnable's attempt can miss.
            SubscribeRemoveAxis();

            var mgr = GameContext.Get<InteractionModeManager>();
            bool inMode = mgr != null && mgr.Current == InteractionMode.RoomPositioning;
            bool active = inMode && _worldPivot != null && HandsReady();
            if (!active)
            {
                _grabbing = false;
                _calibratingHeight = false;
                // Re-arm so re-entering the mode never treats a still-held trigger as a press.
                _armTriggerEdges = true;

                // LEAVING THE MODE DESTROYS THE AXIS. It is a tool of this mode only — a
                // marker with no meaning in Main, where it would just sit in the room as
                // scenery the player cannot select or delete (nothing outside this script
                // owns it).
                //
                // Deliberately keyed on the MODE, not on `active`: a dropped hand or a
                // null pivot also lands here, and those are transient. Destroying the
                // player's placed axis because tracking blinked would be its own bug.
                if (!inMode)
                {
                    if (_axisInstance != null) RemoveAxis();
                    return;
                }

                // Still in the mode, just not interactable this frame: leave the axis be,
                // only reset how it looks.
                if (_axisInstance != null) _axisInstance.transform.localScale = _axisBaseScale;
                SetAxisDimmed(false);
                return;
            }

            // Trigger (edge) on either hand places / moves the axis at the ray hit.
            HandleAxisPlacement();

            bool leftHeld  = _leftListener.Grip >= _gripThreshold;
            bool rightHeld = _rightListener.Grip >= _gripThreshold;
            bool bothHeld  = leftHeld && rightHeld;
            bool oneHeld   = leftHeld ^ rightHeld; // exactly one

            // --- Two-handed: the one gesture. The axis decides what it means. ---
            if (bothHeld)
            {
                _calibratingHeight = false;
                if (!_grabbing) BeginGrab();

                if (_grabIsTurntable) UpdateTurntable();
                else                  UpdateGrab();

                // Dim the axis for the duration of the grab. It is a reference mark, not a
                // handle — leaving it lit reads as "you are dragging this", which is what
                // confused players when both hands were busy elsewhere.
                SetAxisDimmed(true);
                if (_axisInstance != null) _axisInstance.transform.localScale = _axisBaseScale;
                return;
            }
            _grabbing = false;
            SetAxisDimmed(false);

            // --- Single-handed: height calibration only. ---
            // One-handed rotation around the axis is gone; the two-handed grab above owns
            // it now. So a single grip near the axis can mean only one thing, and a single
            // grip anywhere else means nothing at all.
            if (oneHeld && _axisInstance != null)
            {
                var hand = leftHeld ? HandSide.Left : HandSide.Right;
                Transform handT = hand == HandSide.Left ? LeftHand : RightHand;
                bool nearAxis = HorizontalDistanceToAxis(handT) <= _heightGrabRadius;

                if (nearAxis || _calibratingHeight)
                {
                    if (!_calibratingHeight || _heightHand != hand) BeginHeightCalibrate(hand);
                    UpdateHeightCalibrate();
                }
                else
                {
                    _calibratingHeight = false;
                }
            }
            else
            {
                _calibratingHeight = false;
            }

            UpdateAxisPulse();
        }

        // Pulse the axis marker while a free hand is close enough to grab height.
        private void UpdateAxisPulse()
        {
            if (_axisInstance == null) return;

            bool anyHandClose =
                HorizontalDistanceToAxis(LeftHand)  <= _heightGrabRadius ||
                HorizontalDistanceToAxis(RightHand) <= _heightGrabRadius;

            float scale = 1f;
            if (anyHandClose || _calibratingHeight)
                scale = 1f + Mathf.Sin(Time.time * _pulseSpeed) * _pulseAmplitude;

            _axisInstance.transform.localScale = _axisBaseScale * scale;
        }

        // One hand ray, one intent: mute this system's ray when the hand is already
        // grabbing by touch or pointing at menu UI.
        private static bool RayBlocked(HandSide hand) =>
            HandReach.RayBlocked(hand) || HandUI.RayBlocked(hand);

        // --- Axis dim / restore -------------------------------------------------
        // During a two-handed drag the axis is not what the player is dragging by,
        // so it is greyed out (or hidden if no dim material is assigned) and restored
        // exactly as it was on release.
        private void SetAxisDimmed(bool dim)
        {
            if (_axisInstance == null)
            {
                _axisDimmed = false;
                return;
            }
            if (dim == _axisDimmed) return;
            _axisDimmed = dim;

            if (_axisDimMaterial == null)
            {
                // No dim material assigned -> just switch the renderers off/on.
                if (_axisRenderers != null)
                    foreach (var r in _axisRenderers)
                        if (r != null) r.enabled = !dim;
                return;
            }

            if (_axisRenderers == null) return;

            for (int i = 0; i < _axisRenderers.Length; i++)
            {
                var r = _axisRenderers[i];
                if (r == null) continue;

                if (dim)
                {
                    // One dim material per submesh, so multi-material markers stay intact.
                    var dimmed = new Material[r.sharedMaterials.Length];
                    for (int m = 0; m < dimmed.Length; m++) dimmed[m] = _axisDimMaterial;
                    r.sharedMaterials = dimmed;
                }
                else
                {
                    r.sharedMaterials = _axisOriginalMaterials[i];
                }
            }
        }

        // Cache the marker's renderers and their original materials after spawning.
        private void CacheAxisVisuals()
        {
            _axisRenderers = _axisInstance.GetComponentsInChildren<Renderer>(true);
            _axisOriginalMaterials = new Material[_axisRenderers.Length][];
            for (int i = 0; i < _axisRenderers.Length; i++)
                _axisOriginalMaterials[i] = _axisRenderers[i].sharedMaterials;
            _axisDimmed = false;
        }

        private float HorizontalDistanceToAxis(Transform hand)
        {
            Vector3 d = hand.position - _axisInstance.transform.position;
            d.y = 0f;
            return d.magnitude;
        }

        // --- Height calibration (Y only, 1:1 with the hand) ---
        private void BeginHeightCalibrate(HandSide hand)
        {
            _calibratingHeight = true;
            _heightHand = hand;
            Transform handT = hand == HandSide.Left ? LeftHand : RightHand;
            _heightStartHandY = handT.position.y;
            _pivotStartY = _worldPivot.position.y;
        }

        private void UpdateHeightCalibrate()
        {
            Transform handT = _heightHand == HandSide.Left ? LeftHand : RightHand;
            float dy = handT.position.y - _heightStartHandY;
            var p = _worldPivot.position;
            _worldPivot.position = new Vector3(p.x, _pivotStartY + dy, p.z);
        }

        // Place or move the axis marker at the ray hit point of whichever hand pressed trigger.
        private void HandleAxisPlacement()
        {
            bool lTrig = _leftListener.Trigger >= _triggerThreshold;
            bool rTrig = _rightListener.Trigger >= _triggerThreshold;

            // First active frame after entering the mode: adopt the current trigger state
            // as the baseline. Without this, the still-held trigger that clicked the menu
            // button reads as a fresh press and spawns the axis the instant the mode opens.
            if (_armTriggerEdges)
            {
                _armTriggerEdges = false;
                _prevTriggerL = lTrig;
                _prevTriggerR = rTrig;
                return;
            }

            // Same reason, for the gate the menu click raises: don't act on the world
            // while the click that opened this mode is still settling.
            if (InputGate.Blocked)
            {
                _prevTriggerL = lTrig;
                _prevTriggerR = rTrig;
                return;
            }

            // Never place the axis with a hand whose ray belongs to something else
            // (touching a grabbable, or pointing at menu UI).
            if (lTrig && !_prevTriggerL && !RayBlocked(HandSide.Left)) TryPlaceAxis(LeftHand);
            else if (rTrig && !_prevTriggerR && !RayBlocked(HandSide.Right)) TryPlaceAxis(RightHand);

            _prevTriggerL = lTrig;
            _prevTriggerR = rTrig;
        }

        private void TryPlaceAxis(Transform hand)
        {
            var ray = new Ray(hand.position, hand.forward);
            if (!Physics.Raycast(ray, out var hit, _axisMaxDistance, _axisSurfaceMask, QueryTriggerInteraction.Ignore))
                return;

            if (_axisInstance == null && _axisPrefab != null)
            {
                _axisInstance = Instantiate(_axisPrefab);
                _axisBaseScale = _axisInstance.transform.localScale; // for pulse
                CacheAxisVisuals();                                  // for dim/restore
            }

            if (_axisInstance != null)
                _axisInstance.transform.position = hit.point; // vertical (Y) axis at this point
        }

        // --- Two-handed turntable: spin the room around the placed axis ---
        // Driven by the yaw of the hand MIDPOINT about the axis, not by the angle between
        // the hands. The midpoint is what the player feels themselves moving when they
        // sweep both hands sideways; using the inter-hand angle instead would make the
        // room lurch whenever one hand drifted, and would fight the free-grab muscle
        // memory where that same angle means "turn in place".
        //
        // Position is locked to the turntable: the room's offset from the axis is rigidly
        // carried around by the same rotation, so the alignment the player already has
        // survives the spin. That is the point of setting an axis at all.
        private void UpdateTurntable()
        {
            float yawDelta = Mathf.DeltaAngle(_startYaw, MidpointYawAroundAxis(_grabAxisPoint));
            var yawRot = Quaternion.AngleAxis(yawDelta, Vector3.up);

            _worldPivot.rotation = yawRot * _pivotStartRot;
            _worldPivot.position = yawRot * (_pivotStartPos - _grabAxisPoint) + _grabAxisPoint;
        }

        // Yaw of the hand midpoint relative to the axis point, on the horizontal plane.
        private float MidpointYawAroundAxis(Vector3 axisPoint)
        {
            Vector3 dir = HandMidpoint() - axisPoint;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return 0f;
            return Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        }

        private void BeginGrab()
        {
            _grabbing = true;

            // Lock in which gesture this is, and the axis it turns about, for the whole
            // grab. Both are read once here and never re-read mid-drag.
            _grabIsTurntable = _axisInstance != null;
            _grabAxisPoint = _grabIsTurntable ? _axisInstance.transform.position : Vector3.zero;

            _startMid = HandMidpoint();
            _startYaw = _grabIsTurntable ? MidpointYawAroundAxis(_grabAxisPoint) : HandYaw();
            _pivotStartPos = _worldPivot.position;
            _pivotStartRot = _worldPivot.rotation;
        }

        private void UpdateGrab()
        {
            // Yaw delta (rotate the room around the CURRENT hand midpoint on Y).
            float yawDelta = Mathf.DeltaAngle(_startYaw, HandYaw());
            var yawRot = Quaternion.AngleAxis(yawDelta, Vector3.up);

            Vector3 mid = HandMidpoint();

            // Rotation about the start midpoint, then translation by midpoint delta.
            _worldPivot.rotation = yawRot * _pivotStartRot;

            Vector3 rotatedFromStart = yawRot * (_pivotStartPos - _startMid) + _startMid;

            // Full 3D translation (vertical INCLUDED) with adjustable multipliers:
            // horizontal scaled by _moveMultiplier, vertical additionally by
            // _verticalMoveMultiplier.
            Vector3 delta = mid - _startMid;
            Vector3 translation = new Vector3(
                delta.x * _moveMultiplier,
                delta.y * _moveMultiplier * _verticalMoveMultiplier,
                delta.z * _moveMultiplier);

            _worldPivot.position = rotatedFromStart + translation;
        }

        private Vector3 HandMidpoint() =>
            (LeftHand.position + RightHand.position) * 0.5f;

        // Yaw of the vector from left to right hand, projected onto the horizontal plane.
        private float HandYaw()
        {
            Vector3 dir = RightHand.position - LeftHand.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return 0f;
            return Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        }

        private Transform LeftHand => XRRigReference.Instance.LeftHand;
        private Transform RightHand => XRRigReference.Instance.RightHand;

        private bool HandsReady() =>
            XRRigReference.Instance != null &&
            XRRigReference.Instance.LeftHand != null &&
            XRRigReference.Instance.RightHand != null;

        private void ResolveRefs()
        {
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);
        }
    }
}
