// HandUISpawner.cs
// Spawns local UI prefabs and parents each to a chosen hand (Left/Right) so they
// follow the controller. Placement/offset is baked into each prefab (attached with
// zero local position/rotation).
//
// This is LOCAL-ONLY UI (menus, wrist displays) — not networked. Put it in the
// scene or on the local player object. Hands come from XRRigReference.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public class HandUISpawner : MonoBehaviour
    {
        [System.Serializable]
        public struct HandUIEntry
        {
            public GameObject prefab;
            public HandSide hand;
        }

        [Tooltip("UI prefabs to attach to hands. Offset is baked into each prefab.")]
        [SerializeField] private List<HandUIEntry> _uiPrefabs = new();

        private bool _spawned;

        private void Update()
        {
            // Wait until the rig (hands) is available, then spawn once.
            if (_spawned) return;
            if (XRRigReference.Instance == null) return;
            if (XRRigReference.Instance.LeftHand == null || XRRigReference.Instance.RightHand == null) return;

            SpawnAll();
            _spawned = true;
        }

        private void SpawnAll()
        {
            var rig = XRRigReference.Instance;
            foreach (var entry in _uiPrefabs)
            {
                if (entry.prefab == null) continue;

                Transform hand = entry.hand == HandSide.Left ? rig.LeftHand : rig.RightHand;
                if (hand == null) continue;

                var instance = Instantiate(entry.prefab, hand);
                // Attach with the prefab's baked-in local transform (zero offset).
                instance.transform.localPosition = Vector3.zero;
                instance.transform.localRotation = Quaternion.identity;
            }
        }
    }
}
