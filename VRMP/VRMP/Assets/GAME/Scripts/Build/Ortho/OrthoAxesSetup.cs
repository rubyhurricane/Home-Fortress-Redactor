// OrthoAxesSetup.cs
// Two-handed positioning of the ORTHO axis frame (OrthoAxes), active only in the
// OrthoSetup mode. Grab the air with both grips: the midpoint moves the axis center,
// the horizontal angle between hands yaws the frame. Same feel as RoomPositioner,
// but it moves the ortho axes (center + yaw) instead of the world pivot.

using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Ortho
{
    public class OrthoAxesSetup : MonoBehaviour
    {
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private float _gripThreshold = 0.5f;

        private OrthoAxes _axes;
        private bool _grabbing;
        private Vector3 _startMid;
        private float _startYaw;
        private Vector3 _axesStartPos;
        private Quaternion _axesStartRot;

        // Leave nothing behind: a grid forced visible by this component must not outlive
        // it, or ORTHO reads as ON from across the room with no way to clear it.
        private void OnDisable()
        {
            if (_axes != null) _axes.ForceGridVisible = false;
            _grabbing = false;
        }

        private void Update()
        {
            ResolveRefs();

            var mgr = GameContext.Get<InteractionModeManager>();
            bool active = mgr != null && mgr.Current == InteractionMode.OrthoSetup;

            // The grid is what the player is aiming, so it must be visible for the whole
            // of this mode — including when ORTHO snapping is off, or a gate has forced
            // it off. Driven every frame rather than on entering/leaving the mode: this
            // component may be disabled or spawned mid-mode, and a grid left forced on
            // would then never be cleared.
            if (_axes != null) _axes.ForceGridVisible = active;

            if (!active || _axes == null || !HandsReady())
            {
                _grabbing = false;
                return;
            }

            bool bothHeld = _leftListener.Grip >= _gripThreshold &&
                            _rightListener.Grip >= _gripThreshold;

            if (bothHeld && !_grabbing) BeginGrab();
            else if (!bothHeld && _grabbing) _grabbing = false;

            if (_grabbing) UpdateGrab();
        }

        private void BeginGrab()
        {
            _grabbing = true;
            _startMid = Midpoint();
            _startYaw = HandYaw();
            _axesStartPos = _axes.transform.position;
            _axesStartRot = _axes.transform.rotation;
        }

        private void UpdateGrab()
        {
            float yawDelta = Mathf.DeltaAngle(_startYaw, HandYaw());
            var yawRot = Quaternion.AngleAxis(yawDelta, Vector3.up);

            Vector3 mid = Midpoint();

            _axes.transform.rotation = yawRot * _axesStartRot;

            Vector3 rotatedFromStart = yawRot * (_axesStartPos - _startMid) + _startMid;
            _axes.transform.position = rotatedFromStart + (mid - _startMid);
        }

        private Vector3 Midpoint() => (Left.position + Right.position) * 0.5f;

        private float HandYaw()
        {
            Vector3 dir = Right.position - Left.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return 0f;
            return Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        }

        private Transform Left  => XRRigReference.Instance.LeftHand;
        private Transform Right => XRRigReference.Instance.RightHand;

        private bool HandsReady() =>
            XRRigReference.Instance != null &&
            XRRigReference.Instance.LeftHand != null &&
            XRRigReference.Instance.RightHand != null;

        private void ResolveRefs()
        {
            if (_axes == null) _axes = GameContext.Get<OrthoAxes>();
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);
        }
    }
}
