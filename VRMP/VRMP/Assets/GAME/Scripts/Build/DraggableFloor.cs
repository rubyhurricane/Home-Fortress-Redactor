// DraggableFloor.cs
// A Draggable that can only move vertically (up/down). Used to raise/lower the floor.
//
// Inherits all grab handling from Draggable; only overrides how the target position
// is constrained — X and Z are locked to their start values, Y is clamped to a range.

using UnityEngine;

namespace VRMP.Build
{
    public class DraggableFloor : Draggable
    {
        // The floor moves on a fixed vertical rail: never grab it rigidly in-hand.
        public override bool SupportsAttachedGrab => false;

        [Header("Vertical limits (world Y)")]
        [SerializeField] private float _minY = 0f;
        [SerializeField] private float _maxY = 3f;

        private Vector3 _lockedXZ;

        private void Awake()
        {
            // Remember the X/Z the floor should stay at.
            _lockedXZ = transform.position;
        }

        public override void BeginDrag(Transform hand)
        {
            // Refresh the locked X/Z in case the floor was repositioned in the editor.
            _lockedXZ = transform.position;
            base.BeginDrag(hand);
        }

        // Only the Y component of the desired position is honored; X/Z stay locked.
        protected override Vector3 ConstrainTarget(Vector3 desired)
        {
            float y = Mathf.Clamp(desired.y, _minY, _maxY);
            return new Vector3(_lockedXZ.x, y, _lockedXZ.z);
        }
    }
}
