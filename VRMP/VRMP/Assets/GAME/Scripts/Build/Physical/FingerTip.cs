// FingerTip.cs
// The collider on the tip of the index finger — the thing that presses physical buttons.
//
// WHY A COMPONENT AND NOT JUST A COLLIDER
// A bare collider on the fingertip would work for OnTriggerEnter, but a physical button
// cannot be driven by enter/exit events: the button needs to know HOW FAR the finger has
// gone into it, every frame, to sink its cap by that much. That is a distance query
// against a point, not a collision. So the fingertip's real job is to publish its world
// position and radius, and PhysicalButton reads them.
//
// The collider is still there and still on its own layer, because it is what makes the
// finger a physical object for anything else that wants one (and it gives the button a
// cheap broad-phase: only tips that actually overlap get the per-frame distance test).
// It is a TRIGGER collider — a solid one would push the whole hand rig around and fight
// the tracked pose.
//
// WHICH HAND
// Taken from the HandPoseAnimator/GrabHand convention: a HandSide field, so a press can
// be attributed to a hand and routed through the same InputGate/HandUI arbitration as
// every other intent in this game. See HandUI.cs for why that matters.
//
// SETUP (Editor — see also FingerTipSetup in Editor/)
//   1. Under the hand rig, find Index_Distal.R (and .L).
//   2. Add an empty child "FingerTip", nudge it to the actual pad of the fingertip.
//   3. Add this component; it adds a SphereCollider itself (trigger, _radius).
//   4. Put it on the "FingerTip" layer, and clear that layer's collision matrix row —
//      the tip must not collide with the world, only be found by buttons.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build.Physical
{
    [RequireComponent(typeof(SphereCollider))]
    public class FingerTip : MonoBehaviour
    {
        [Tooltip("Which hand this tip belongs to. A press is attributed to this hand, so " +
                 "it can be gated exactly like a trigger pull.")]
        [SerializeField] private HandSide _hand = HandSide.Right;

        [Tooltip("Radius of the tip, in meters. About the real width of a fingertip pad — " +
                 "1.0 cm. Buttons treat the tip as a sphere of this size, so a bigger value " +
                 "makes buttons trip slightly earlier.")]
        [SerializeField] private float _radius = 0.01f;

        // Every live tip. Buttons iterate this instead of doing a physics overlap query
        // per button per frame: there are at most two tips and potentially many buttons,
        // so the cheap direction is for the buttons to ask the tips.
        private static readonly List<FingerTip> _all = new();

        /// <summary>All fingertips currently in the scene. Do not mutate.</summary>
        public static IReadOnlyList<FingerTip> All => _all;

        /// <summary>
        /// The ROLE of the hand this tip is on (menu hand / working hand), which is what the
        /// press is gated and attributed by. _hand is the physical side of the finger bone;
        /// a left-handed player swaps the two (Core/Handedness).
        /// </summary>
        public HandSide Hand => VRMP.Core.Handedness.Logical(_hand);

        /// <summary>Tip radius in meters — buttons use it to offset their press test.</summary>
        public float Radius => _radius;

        /// <summary>Current world position of the tip.</summary>
        public Vector3 Position => transform.position;

        private SphereCollider _collider;

        private void Awake()
        {
            _collider = GetComponent<SphereCollider>();
            _collider.isTrigger = true;     // never push the hand rig around
            _collider.radius = _radius;
            _collider.center = Vector3.zero;
        }

        private void OnEnable() => _all.Add(this);

        // Removed on disable as well as destroy: a hand hidden mid-press must stop being
        // a presser immediately, or its button stays held down by a tip that isn't there.
        private void OnDisable() => _all.Remove(this);

        private void OnValidate()
        {
            if (_radius < 0.001f) _radius = 0.001f;

            var sc = GetComponent<SphereCollider>();
            if (sc != null) sc.radius = _radius;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.25f, 0.65f, 1f, 0.6f);
            Gizmos.DrawWireSphere(transform.position, _radius);
        }
    }
}
