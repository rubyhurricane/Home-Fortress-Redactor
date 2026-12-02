// FaceCamera.cs
// Smoothly rotates this transform so it faces the local player's eyes.
// Put it on any pivot you want to "face the user" — a hand-held panel, a label, a marker.
//
// The full target is "square-on to the eyes": plane perpendicular to the eye → pivot
// line, up matching the head's up. That target is split into three angles in Unity's
// Euler order, and each is scaled by its own weight before being recombined:
//   Y (yaw)   — turn toward the eyes around world up.
//   X (pitch) — tilt up/down toward the eyes.
//   Z (roll)  — follow the head's sideways tilt.
// Weight 1 = full angle, 0 = ignore that axis, negative = turn the opposite way.
// The weights scale the TARGET angle, not the turn speed.
// A second set of weights adds the head's own rotation (pitch, yaw, roll) on top.
//
// Uses XRRigReference.Head when present (the local rig's Main Camera = centre eye), and
// falls back to Camera.main so it still works in a plain scene / the Editor.

using UnityEngine;
using VRMP.Net;

namespace VRMP.Core
{
    public class FaceCamera : MonoBehaviour
    {
        private static readonly Vector3 DefaultWeights = new Vector3(0.1f, 1f, 0.1f);

        [Tooltip("Share of the target angle per axis. X = pitch toward the eyes, " +
                 "Y = yaw toward the eyes, Z = roll with the head. " +
                 "1 = full, 0 = ignore, negative = reverse. " +
                 "Yaw below 1 blends from the parent's heading (e.g. the hand).")]
        [SerializeField] private Vector3 _axisWeights = DefaultWeights;

        [Tooltip("Head's own rotation added on top, per axis. X = head pitch (looking up/down), " +
                 "Y = head yaw away from the panel, Z = head roll. " +
                 "0 = ignore, negative = reverse. If an axis turns the wrong way, flip its sign.")]
        [SerializeField] private Vector3 _headWeights = Vector3.zero;

        [Tooltip("Degrees per second the pivot turns toward its target. 0 = snap instantly.")]
        [SerializeField] private float _turnSpeed = 180f;

        [Tooltip("Face away from the camera instead of toward it (for text/quads whose front is -Z).")]
        [SerializeField] private bool _flip = false;

        // An older saved copy of this component has no _axisWeights and would load them as
        // (0,0,0) — no yaw at all. 0 is also a legitimate weight, so a clamp can't tell the
        // two apart; this flag (true on a new component, missing = false on an old one) can.
        [SerializeField, HideInInspector] private bool _weightsSet = true;

        private Transform _target;

        private Transform Target
        {
            get
            {
                if (_target != null) return _target;

                var rig = XRRigReference.Instance;
                if (rig != null && rig.Head != null) _target = rig.Head;
                else if (Camera.main != null) _target = Camera.main.transform;

                return _target;
            }
        }

        private void Awake()      => EnsureWeights();
        private void OnValidate() => EnsureWeights();

        private void EnsureWeights()
        {
            if (_weightsSet) return;
            _axisWeights = DefaultWeights;
            _weightsSet = true;
        }

        private void LateUpdate()
        {
            var target = Target;
            if (target == null) return;

            Vector3 dir = target.position - transform.position;
            if (_flip) dir = -dir;

            Vector3 flat = new Vector3(dir.x, 0f, dir.z);
            if (flat.sqrMagnitude < 1e-6f) return;   // eyes straight above/below: no heading

            // Full square-on target, split into yaw → pitch → roll.
            float yaw   = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Atan2(dir.y, flat.magnitude) * Mathf.Rad2Deg;
            Quaternion noRoll = Quaternion.Euler(pitch, yaw, 0f);
            Quaternion full   = Quaternion.LookRotation(dir, target.up);
            float roll = Mathf.DeltaAngle(0f, (Quaternion.Inverse(noRoll) * full).eulerAngles.z);

            float baseYaw = ParentYaw();
            float weightedYaw = baseYaw + Mathf.DeltaAngle(baseYaw, yaw) * _axisWeights.y;

            // Head's own rotation. Yaw is measured from the eye → panel line, so it is 0
            // while the player looks straight at the panel and grows as they look away.
            Vector3 head = HeadAngles(target, transform.position - target.position);

            Quaternion desired = Quaternion.Euler(
                pitch * _axisWeights.x + head.x * _headWeights.x,
                weightedYaw            + head.y * _headWeights.y,
                roll  * _axisWeights.z + head.z * _headWeights.z);

            if (_turnSpeed <= 0f)
                transform.rotation = desired;
            else
                transform.rotation = Quaternion.RotateTowards(
                    transform.rotation, desired, _turnSpeed * Time.deltaTime);
        }

        // Head rotation as (pitch, yaw, roll) in Unity's Euler order, each in -180..180.
        // Yaw is relative to the horizontal heading of headToPanel; pitch and roll are
        // relative to level.
        private static Vector3 HeadAngles(Transform head, Vector3 headToPanel)
        {
            Vector3 fwd  = head.forward;
            Vector3 flat = new Vector3(fwd.x, 0f, fwd.z);
            if (flat.sqrMagnitude < 1e-6f) return Vector3.zero;   // looking straight up/down

            float yaw   = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Atan2(fwd.y, flat.magnitude) * Mathf.Rad2Deg;
            float roll  = Mathf.DeltaAngle(0f,
                (Quaternion.Inverse(Quaternion.Euler(pitch, yaw, 0f)) * head.rotation).eulerAngles.z);

            float lineYaw = Mathf.Atan2(headToPanel.x, headToPanel.z) * Mathf.Rad2Deg;
            return new Vector3(pitch, Mathf.DeltaAngle(lineYaw, yaw), roll);
        }

        // Heading the yaw weight blends from: the parent's (e.g. the hand's) forward on the
        // horizontal plane, or world forward when there is no usable parent.
        private float ParentYaw()
        {
            var parent = transform.parent;
            if (parent == null) return 0f;

            Vector3 f = parent.forward;
            f.y = 0f;
            return f.sqrMagnitude < 1e-6f ? 0f : Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }
    }
}
