// RoomPanelSpriteBaker.cs
// Bakes the room-positioning panel's sprites into their own file,
// Assets/GAME/Pallet/palet_UI_ROOM.png: four step pictures for the panel's step-by-step
// hint, and the divider that heads them. The number badge and row plate are the
// ceiling hint's (palet_UI_CEILING.png) — the two hints are one design.
//
// The mode has no panel buttons: the whole job is two grips, the trigger and B, done
// on the room itself. So, like the ceiling panel, it carries a tutorial instead, and
// these are its pictures. The same room box appears in all four, with the REAL room's
// floor as a dashed outline — the thing the model is being lined up with:
//
//   1. both grips: move and turn the room freely, to roughly over the real one;
//   2. trigger: an axis at a corner that already matches;
//   3. both grips again: now the room only spins round that axis;
//   4. one grip at the axis: raise or lower the room onto the real floor.
//
// Same kit and look as the other panels (PanelSpriteKit); no orange strip underneath,
// like the retouched floor icons. Re-bake after a tweak with
// Tools > HomeFortress > Bake Room Panel Sprites; the panel's references survive.

using UnityEditor;
using UnityEngine;
using VRMP.Build.EditorTools;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Modes.EditorTools
{
    public static class RoomPanelSpriteBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_ROOM.png";

        private const int Size = 512;

        [MenuItem("Tools/HomeFortress/Bake Room Panel Sprites")]
        public static void Bake()
        {
            var regions = Regions();
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[RoomPanelSpriteBaker] Baked {regions.Length} sprites into {OutputPath}.");
        }

        private static Region[] Regions() => new[]
        {
            new Region { Name = "room_step_move", Rect = new RectInt(0, 384, 128, 128), Shade = CentredY(StepMove) },
            new Region { Name = "room_step_axis", Rect = new RectInt(128, 384, 128, 128), Shade = CentredY(StepAxis) },
            new Region { Name = "room_step_spin", Rect = new RectInt(256, 384, 128, 128), Shade = CentredY(StepSpin) },
            new Region { Name = "room_step_height", Rect = new RectInt(384, 384, 128, 128), Shade = CentredY(StepHeight) },
            new Region { Name = "room_section_divider", Rect = new RectInt(8, 216, 384, 32),
                         Border = new Vector4(62, 0, 62, 0), Shade = Divider },
        };

        // --- The room and the real room --------------------------------------------------

        // Smaller than the ceiling's room: these pictures need space round it for hands,
        // the axis and the arcs.
        private const float S = 0.8f;
        private const float Drop = 22f * S;   // wall height at this scale, as RoomWalls draws it

        // Where the room stands in steps 2-4; the axis goes at its front-right corner.
        private static readonly Vector2 Box = V(18, 42);

        // How far the real room is turned from the model in steps 2-3, in plan.
        private const float Turn = 20f;

        private static Vector2 Floor(Vector2 origin, float u, float v) => RoomPoint(origin, S, u, v) + V(0, -Drop);

        /// <summary>
        /// The real room's floor: a dashed outline, turned by <paramref name="degrees"/> in
        /// plan about (pu, pv) and lowered by <paramref name="lower"/> px.
        /// </summary>
        private static Color RealFloor(Color c, Vector2 p, Vector2 origin, float degrees = 0f,
                                       float pu = 0.5f, float pv = 0.5f, float lower = 0f)
        {
            float r = degrees * Mathf.Deg2Rad, cos = Mathf.Cos(r), sin = Mathf.Sin(r);
            var q = new Vector2[4];
            float[] us = { 0f, 1f, 1f, 0f }, vs = { 0f, 0f, 1f, 1f };
            for (int i = 0; i < 4; i++)
            {
                float du = us[i] - pu, dv = vs[i] - pv;
                q[i] = Floor(origin, pu + du * cos - dv * sin, pv + du * sin + dv * cos) + V(0, -lower);
            }
            for (int i = 0; i < 4; i++) c = Dashed(c, p, q[i], q[(i + 1) % 4], 2f, 4f);
            return c;
        }

        // The axis marker: a vertical pole with a ring at its foot.
        private static Color Pole(Color c, Vector2 p, Vector2 foot, float height)
        {
            Vector2 top = foot + V(0, height);
            float pole = Mathf.Min(SdSegment(p, foot, top) - 2f, SdCircle(p, top, 4.5f));
            float ring = Mathf.Abs(SdEllipse(p, foot, V(9, 3.5f))) - 1.25f;
            return Haloed(c, Mathf.Min(pole, ring));
        }

        // --- Steps (128 x 128, y up) ----------------------------------------------------

        // 1. Both grips: the room follows the midpoint of the hands and turns with them.
        //    It is off the real room, which waits dashed below-left.
        private static Color StepMove(Vector2 p)
        {
            Vector2 real = V(10, 52), room = V(30, 66);

            var c = RealFloor(Clear, p, real);
            c = RoomWalls(c, p, room, S);

            c = Hand(c, p, RoomPoint(room, S, 0f, 0f) + V(-8, -6));
            c = Hand(c, p, RoomPoint(room, S, 1f, 0.5f) + V(8, -10));

            // Turning, as an arc over the room.
            return ArcArrow(c, p, RoomPoint(room, S, 0.5f, 0.5f) + V(0, 22), V(30, 8), 20f, 160f);
        }

        // 2. Trigger: an axis where the ray lands, at a corner that already matches.
        //    The real room shares that corner but is still turned.
        private static Color StepAxis(Vector2 p)
        {
            Vector2 corner = Floor(Box, 1f, 0f);

            // The real floor over the box rather than under it: under, the box hid the
            // very turn this step is about.
            var c = RoomWalls(Clear, p, Box, S);
            c = RealFloor(c, p, Box, degrees: Turn, pu: 1f, pv: 0f);
            c = Pole(c, p, corner, 66f);

            Vector2 hand = corner + V(34, -18);
            c = Haloed(c, Mathf.Min(SdSegment(p, hand, corner + V(4, -1)) - 1.5f, SdCircle(p, hand, 4.5f)));
            return Target(c, p, corner, 11f);
        }

        // 3. Both grips with the axis: the room only spins round it, so the matched
        //    corner stays put.
        private static Color StepSpin(Vector2 p)
        {
            Vector2 corner = Floor(Box, 1f, 0f);

            var c = RoomWalls(Clear, p, Box, S);
            c = RealFloor(c, p, Box, degrees: Turn, pu: 1f, pv: 0f);
            c = Pole(c, p, corner, 66f);
            return ArcArrow(c, p, corner + V(0, 40), V(17, 6), 40f, 320f);
        }

        // 4. One grip at the axis: the room rises or sinks onto the real floor.
        private static Color StepHeight(Vector2 p)
        {
            Vector2 corner = Floor(Box, 1f, 0f);

            var c = RealFloor(Clear, p, Box, lower: 14f);
            c = RoomWalls(c, p, Box, S);
            c = Pole(c, p, corner, 66f);
            c = Hand(c, p, corner + V(0, 44));

            // Up and down, beside the axis.
            float x = corner.x + 22f;
            float arrow = Mathf.Min(SdSegment(p, V(x, corner.y + 8), V(x, corner.y + 52)) - Thin * 0.5f,
                          Mathf.Min(SdPolygon(p, new[] { V(x, corner.y + 66), V(x - 8, corner.y + 50), V(x + 8, corner.y + 50) }),
                                    SdPolygon(p, new[] { V(x, corner.y - 6), V(x + 8, corner.y + 10), V(x - 8, corner.y + 10) })));
            return Haloed(c, arrow);
        }

        // --- Section divider (384 x 32, 9-sliced horizontally) ---------------------------

        // The other panels' divider, with a small axis at each end of the rule.
        private static Color Divider(Vector2 p)
        {
            var c = Clear;

            c = Over(c, Purple, Cov(SdSegment(p, V(60, 16), V(324, 16)) - 1.5f));

            float Axis(float x) => Mathf.Min(SdSegment(p, V(x, 7), V(x, 21)) - 1.5f, SdCircle(p, V(x, 24), 3f));
            c = Over(c, Pink, Cov(Mathf.Min(Axis(48), Axis(336))));

            var left = new[] { V(4, 9), V(30, 9), V(36, 23), V(10, 23) };
            var right = new[] { V(348, 9), V(374, 9), V(380, 23), V(354, 23) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            return Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), ends)));
        }
    }
}
