// XRRigReference.cs
// A scene-level pointer to the local player's XR rig transforms (head + hands).
// The networked avatar reads from this to know where the local player is looking/reaching.
//
// Does NOT depend on Photon Fusion — compiles immediately.
//
// Put this on your XR Origin in 1_Game.unity and drag in:
//   Head      = Main Camera transform
//   LeftHand  = Left Controller transform
//   RightHand = Right Controller transform

using UnityEngine;

namespace VRMP.Net
{
    public class XRRigReference : MonoBehaviour
    {
        public static XRRigReference Instance { get; private set; }

        [SerializeField] private Transform _head;
        [SerializeField] private Transform _leftHand;
        [SerializeField] private Transform _rightHand;

        public Transform Head => _head;
        // LeftHand / RightHand are the ROLES — menu hand and working hand. A left-handed
        // player has them swapped (Core/Handedness): "Left Controller" then follows the
        // right controller. Gameplay wants the roles; anything that must match the body —
        // the avatar's hands — uses the Physical* ones below.
        public Transform LeftHand => _leftHand;
        public Transform RightHand => _rightHand;

        /// <summary>The transform tracking the physical left controller.</summary>
        public Transform PhysicalLeftHand => VRMP.Core.Handedness.LeftHanded ? _rightHand : _leftHand;

        /// <summary>The transform tracking the physical right controller.</summary>
        public Transform PhysicalRightHand => VRMP.Core.Handedness.LeftHanded ? _leftHand : _rightHand;

        /// <summary>
        /// A hand transform as the physical hand of the same side: swaps the two controllers
        /// for a left-handed player, passes anything else through.
        /// </summary>
        public Transform Physical(Transform hand)
        {
            if (!VRMP.Core.Handedness.LeftHanded) return hand;
            if (hand == _leftHand) return _rightHand;
            if (hand == _rightHand) return _leftHand;
            return hand;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("[VRMP] Multiple XRRigReference in scene; keeping the first.");
                return;
            }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }
    }
}
