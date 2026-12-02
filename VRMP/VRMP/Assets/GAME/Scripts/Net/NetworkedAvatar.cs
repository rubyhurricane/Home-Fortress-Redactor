// NetworkedAvatar.cs
// A minimal networked MR avatar: head + two hands.
//
// The local player (input authority) reads poses from its XR rig (set via XRRigReference)
// and writes them into [Networked] properties. Remote clients read those properties and
// smoothly move the visible head/hand transforms.
//
// REQUIRES Photon Fusion 2.
//
// This goes on the AVATAR PREFAB (the thing spawned per player), not on the rig itself.
// Assign the visible head/hand transforms (child meshes of the prefab) in the inspector.

using UnityEngine;
using Fusion;

namespace VRMP.Net
{
    public class NetworkedAvatar : NetworkBehaviour
    {
        [Header("Visible avatar parts (children of this prefab)")]
        [SerializeField] private Transform _headVisual;
        [SerializeField] private Transform _leftHandVisual;
        [SerializeField] private Transform _rightHandVisual;

        [Header("Smoothing for remote avatars")]
        [SerializeField] private float _interpolation = 20f;

        // Networked transforms. Fusion replicates these to every client.
        [Networked] private Vector3 HeadPos { get; set; }
        [Networked] private Quaternion HeadRot { get; set; }
        [Networked] private Vector3 LeftPos { get; set; }
        [Networked] private Quaternion LeftRot { get; set; }
        [Networked] private Vector3 RightPos { get; set; }
        [Networked] private Quaternion RightRot { get; set; }

        private XRRigReference _rig;

        public override void Spawned()
        {
            // Only the local owner hides its own head (you don't want to see your own head from inside).
            if (HasInputAuthority)
            {
                _rig = XRRigReference.Instance;
                if (_rig == null)
                    Debug.LogError("[VRMP] No XRRigReference found in scene. Add it to your XR Origin.");

                if (_headVisual != null)
                    SetLayerRecursive(_headVisual.gameObject, LayerMask.NameToLayer("Default"));
            }
        }

        public override void FixedUpdateNetwork()
        {
            // Local owner pushes its rig poses into the networked state.
            if (HasInputAuthority && _rig != null)
            {
                if (_rig.Head != null)      { HeadPos  = _rig.Head.position;      HeadRot  = _rig.Head.rotation; }
                // Physical hands: the avatar's left hand is the player's left hand, whichever
                // role it plays (Core/Handedness).
                var left = _rig.PhysicalLeftHand;
                var right = _rig.PhysicalRightHand;
                if (left != null)  { LeftPos  = left.position;  LeftRot  = left.rotation; }
                if (right != null) { RightPos = right.position; RightRot = right.rotation; }
            }
        }

        public override void Render()
        {
            // Everyone (including owner) applies networked state to the visible meshes,
            // with smoothing for remote players.
            float t = HasInputAuthority ? 1f : Time.deltaTime * _interpolation;

            Apply(_headVisual,      HeadPos,  HeadRot,  t);
            Apply(_leftHandVisual,  LeftPos,  LeftRot,  t);
            Apply(_rightHandVisual, RightPos, RightRot, t);
        }

        private static void Apply(Transform target, Vector3 pos, Quaternion rot, float t)
        {
            if (target == null) return;
            target.position = Vector3.Lerp(target.position, pos, t);
            target.rotation = Quaternion.Slerp(target.rotation, rot, t);
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform)
                SetLayerRecursive(child.gameObject, layer);
        }
    }
}
