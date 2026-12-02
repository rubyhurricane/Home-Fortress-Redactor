// TableBuilder.cs
// Builds TABLES — pedestal (one round leg in the centre) and four-leg — on the floor.
// The first three clicks are exactly the cabinet's (ColumnBuilder): corner, length,
// width on the floor, then height straight up. A 4th click (BoxBuildState.ExtraStage)
// sets the legs:
//   pedestal : the leg DIAMETER — twice the distance from the table's centre to where
//              the hand ray crosses the plane of the table top;
//   four-leg : the leg INSET — how far that point sits in from the nearest edge.
// The same ShapeMeshBuilder clamps both the preview and the placed table, so they agree.
//
// Activates for IsParallelepiped + IsColumn blocks whose Shape is a table.

using UnityEngine;
using VRMP.Build.Parallelepiped;

namespace VRMP.Build.Shapes
{
    public class TableBuilder : ColumnBuilder
    {
        protected override bool IsActive()
        {
            if (!InBuildMode()) return false;
            var block = CurrentBlock();
            return block != null && block.IsParallelepiped && block.IsColumn && !block.IsWall &&
                   IsTable(block.Shape);
        }

        public static bool IsTable(BlockShape s) =>
            s == BlockShape.PedestalTable || s == BlockShape.FourLegTable;

        protected override void ConfigureState(BoxBuildState state)
        {
            base.ConfigureState(state);   // FlatBase
            state.ExtraStage = true;
        }

        protected override void UpdateExtraStage(BoxBuildState state)
        {
            var hand = VRMP.Build.HandRay.Transform(BuildHand);
            if (hand == null) return;

            // The plane of the table top. Height is signed (a table built downward has
            // its top at the origin), so take the higher face of the box.
            float planeY = state.Center.y + Mathf.Abs(state.Height) * 0.5f;

            // No crossing this frame (aiming level or away): hold the last value.
            Vector3 d = hand.forward;
            if (Mathf.Abs(d.y) < 1e-4f) return;
            float t = (planeY - hand.position.y) / d.y;
            if (t < 0f) return;
            Vector3 hit = hand.position + d * t;

            // Into the table's footprint frame: Dir2 = width, Dir1 = length.
            Vector3 rel = hit - state.Center;
            float x = Mathf.Abs(Vector3.Dot(rel, state.Dir2));
            float z = Mathf.Abs(Vector3.Dot(rel, state.Dir1));
            float w = state.Width, l = state.Length;

            float value = CurrentShape() == BlockShape.PedestalTable
                ? ShapeMeshBuilder.PedestalDiameter(2f * Mathf.Sqrt(x * x + z * z), w, l)
                : ShapeMeshBuilder.LegInset(Mathf.Min(w * 0.5f - x, l * 0.5f - z), w, l);

            state.SetExtra(value);
            VRMP.Build.HandCursorTarget.Report(BuildHand, hit);
        }

        protected override BlockShape PreviewShape => CurrentShape();

        // Before the 4th stage the parameter is unchosen: 0 = proportional pedestal leg,
        // legs flush with the corners.
        protected override float PreviewParam =>
            _state.Stage == BoxStage.Extra ? _state.Extra : 0f;

        protected override void OnBlockPlaced(GameObject placed, BlockDefinition block)
        {
            base.OnBlockPlaced(placed, block);   // stays on the floor, upright
            ShapeMesh.Make(placed, block.Shape, _state.Extra, collider: true);
            ShapeDataTag.Ensure(placed);         // carries the leg parameter into saves
        }

        private BlockShape CurrentShape()
        {
            var block = CurrentBlock();
            return block != null ? block.Shape : BlockShape.Box;
        }
    }
}
