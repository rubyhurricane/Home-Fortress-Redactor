// TrunkBuilder.cs
// Builds a TRUNK — a solid cylinder standing on the floor. Three clicks:
//   centre on the floor -> radius on the floor -> height straight up.
// Floor rays and the vertical height line are ColumnBuilder's; BoxBuildState.Radial
// turns the corner-based box into a centre-based cylinder. Placed trunks stay on the
// floor and never tilt, like cabinets.
//
// Activates for IsParallelepiped + IsColumn blocks with Shape == Cylinder.

using UnityEngine;
using VRMP.Build.Parallelepiped;

namespace VRMP.Build.Shapes
{
    public class TrunkBuilder : ColumnBuilder
    {
        protected override bool IsActive()
        {
            if (!InBuildMode()) return false;
            var block = CurrentBlock();
            return block != null && block.IsParallelepiped && block.IsColumn && !block.IsWall &&
                   block.Shape == BlockShape.Cylinder;
        }

        protected override void ConfigureState(BoxBuildState state)
        {
            base.ConfigureState(state);   // FlatBase
            state.Radial = true;
        }

        protected override BlockShape PreviewShape => BlockShape.Cylinder;

        protected override void OnBlockPlaced(GameObject placed, BlockDefinition block)
        {
            base.OnBlockPlaced(placed, block);   // stays on the floor, upright
            ShapeMesh.Make(placed, BlockShape.Cylinder, 0f, collider: true);
        }
    }
}
