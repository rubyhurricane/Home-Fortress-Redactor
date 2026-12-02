// CupBuilder.cs
// Builds a CUP — a solid cylinder at any position and angle. Three clicks, with the
// free build point of the box tool (hand + 0.5 m, no raycast):
//   centre of the base -> radius -> top centre.
// The top follows the aimed point, so the axis tilts toward it (FreeAxisHeight): that
// third click is what sets the angle. Once placed it is an ordinary free object.
//
// Activates for IsParallelepiped blocks with Shape == Cylinder that are NOT columns.

using UnityEngine;
using VRMP.Build.Parallelepiped;

namespace VRMP.Build.Shapes
{
    public class CupBuilder : ParallelepipedBuilder
    {
        protected override bool IsActive()
        {
            if (!InBuildMode()) return false;
            var block = CurrentBlock();
            return block != null && block.IsParallelepiped && !block.IsColumn && !block.IsWall &&
                   block.Shape == BlockShape.Cylinder;
        }

        protected override void ConfigureState(BoxBuildState state)
        {
            state.Radial = true;
        }

        protected override bool FreeAxisHeight => true;

        protected override BlockShape PreviewShape => BlockShape.Cylinder;

        protected override void OnBlockPlaced(GameObject placed, BlockDefinition block)
        {
            ShapeMesh.Make(placed, BlockShape.Cylinder, 0f, collider: true);
        }
    }
}
