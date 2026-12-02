// OpeningPlacementState.cs
// The two-corner state machine behind the 3-click flow. Pure logic, no MonoBehaviour —
// same split as BoxBuildState, so the rules can be reasoned about (and tested) without
// a headset.
//
// The three clicks of the spec map to:
//   1. palette  -> OpeningController.SelectOpening (not this class)
//   2. corner A -> Begin(wall, point)
//   3. corner B -> Confirm()
//
// The wall is LOCKED at click 2. From then on the second corner is resolved against
// that wall's face plane, so sweeping the ray past its end — or across a neighbouring
// wall — still produces a sane rectangle instead of jumping to a different surface.

using UnityEngine;

namespace VRMP.Build.Openings
{
    public enum OpeningStage
    {
        Idle,         // nothing picked yet
        FirstCorner,  // corner A placed, dragging corner B
    }

    public class OpeningPlacementState
    {
        public OpeningStage Stage { get; private set; } = OpeningStage.Idle;

        /// <summary>The wall being cut. Locked when the first corner lands.</summary>
        public WallOpenings Wall { get; private set; }

        /// <summary>First corner, normalized (z, y) on the wall face.</summary>
        public Vector2 CornerA { get; private set; }

        /// <summary>Live second corner, normalized (z, y).</summary>
        public Vector2 CornerB { get; private set; }

        public OpeningKind Kind { get; private set; }
        public string DefId { get; private set; }
        public bool WantsFrame { get; private set; }

        public bool Active => Stage != OpeningStage.Idle && Wall != null;

        /// <summary>Place the first corner and lock onto a wall.</summary>
        public void Begin(WallOpenings wall, Vector2 corner, OpeningKind kind, string defId, bool frame)
        {
            Wall = wall;
            CornerA = corner;
            CornerB = corner;
            Kind = kind;
            DefId = defId;
            WantsFrame = frame;
            Stage = OpeningStage.FirstCorner;
        }

        /// <summary>Move the live second corner.</summary>
        public void UpdatePoint(Vector2 corner)
        {
            if (Stage == OpeningStage.FirstCorner) CornerB = corner;
        }

        public void Cancel()
        {
            Stage = OpeningStage.Idle;
            Wall = null;
        }

        /// <summary>
        /// The rectangle described by the two corners, in the wall's current dimensions.
        /// Valid only while Active.
        /// </summary>
        public OpeningRect ToRect()
        {
            if (Wall == null) return default;

            return OpeningRect.FromCorners(
                CornerA, CornerB, Kind, DefId, WantsFrame,
                Wall.LengthMetres, Wall.HeightMetres);
        }
    }
}
