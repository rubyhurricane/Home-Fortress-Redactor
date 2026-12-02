// ColumnBuilder.cs
// A ParallelepipedBuilder for COLUMNS: the base is anchored to the ground. Stages 0-2
// (origin, length, width) get their point by RAYCASTING the floor — the ray must hit
// the required layer, otherwise TryGetBuildPoint returns false (base class then hides
// the cursor and blocks the trigger). The Height stage follows the aim up a vertical
// line through the base corner (TryGetHeightPoint), so columns grow straight up.
//
// Activates for blocks flagged IsParallelepiped AND IsColumn with Shape == Box — the
// CABINET (тумба). Placed cabinets stay on the floor and never tilt (DraggableGrounded).
// Tables and trunks are subclasses (TableBuilder, TrunkBuilder).

using UnityEngine;

namespace VRMP.Build.Parallelepiped
{
    public class ColumnBuilder : ParallelepipedBuilder
    {
        [Header("Column floor raycast (stages 0-2)")]
        [Tooltip("Layers the base ray must hit (the floor). Misses hide the cursor.")]
        [SerializeField] private LayerMask _floorMask = ~0;
        [SerializeField] private float _rayDistance = 20f;

        /// <summary>
        /// Layers the base ray may hit. Subclasses narrow it: the serialized mask arrives
        /// from the scene as ~0, which lets the ray land on furniture and other walls.
        /// </summary>
        protected virtual LayerMask FloorMask => _floorMask;

        /// <summary>The collider the last build ray hit, or null after a miss.</summary>
        protected Collider LastFloorCollider { get; private set; }

        // Active for column-flagged plain boxes (walls are handled by WallBuilder,
        // tables and trunks by their own subclasses).
        protected override bool IsActive()
        {
            if (!InBuildMode()) return false;
            var block = CurrentBlock();
            return block != null && block.IsParallelepiped && block.IsColumn && !block.IsWall &&
                   block.Shape == BlockShape.Box;
        }

        // Floor-standing: keep it on the floor and upright after placement too. Without
        // this a cabinet was an ordinary box the moment it was built — it could be lifted
        // off the floor and tilted, which is exactly what a cabinet is not.
        // (WallBuilder overrides this without calling base: walls get DraggableWall.)
        protected override void OnBlockPlaced(GameObject placed, BlockDefinition block)
        {
            DraggableGrounded.Ensure(placed, DraggableGrounded.DefaultFloorMask);
        }

        // Floor-anchored: keep the base flat so uneven hit points can't tilt it.
        protected override void ConfigureState(BoxBuildState state)
        {
            state.FlatBase = true;
        }

        // Point comes from the floor hit; miss => no point (base hides & blocks).
        // Through HandRay so the muting rules apply here too, and so this shares the
        // frame's cast with anything else probing the floor mask.
        protected override bool TryGetBuildPoint(out Vector3 point)
        {
            var probe = VRMP.Build.HandRay.Cast(BuildHand, FloorMask, _rayDistance);
            LastFloorCollider = probe.Usable ? probe.Collider : null;
            if (probe.Usable)
            {
                point = probe.Hit.point; // on the floor
                return true;
            }
            point = default;
            return false;
        }

        // Height: a floor hit never rises, so instead take the point on the VERTICAL line
        // through the base's far corner (where the hand was aiming when Width was
        // confirmed) that the hand ray passes closest to. Independent of how far away the
        // player stands or which side they are on, and it starts on the floor, so the
        // stage opens at zero.
        protected override bool TryGetHeightPoint(out Vector3 point)
        {
            point = default;
            var hand = VRMP.Build.HandRay.Transform(BuildHand);
            if (hand == null) return false;

            Vector3 a = _state.HeightAnchor; // far corner, or a rim point for a cylinder
            Vector3 up = Vector3.up;
            Vector3 d = hand.forward;
            Vector3 w = hand.position - a;

            float b = Vector3.Dot(d, up);
            float denom = 1f - b * b;
            if (denom < 1e-4f) return false;            // aiming straight up/down: parallel

            float wu = Vector3.Dot(up, w);
            float t = (b * wu - Vector3.Dot(d, w)) / denom;
            if (t < 0f) return false;                   // aiming away from the column

            point = a + up * (wu + b * t);
            return true;
        }
    }
}
