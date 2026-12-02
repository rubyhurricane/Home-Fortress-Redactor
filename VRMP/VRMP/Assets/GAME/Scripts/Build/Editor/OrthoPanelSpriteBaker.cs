// OrthoPanelSpriteBaker.cs
// Bakes the ORTHO setup panel's sprites into their own file,
// Assets/GAME/Pallet/palet_UI_ORTHO.png: four step pictures for the panel's step-by-step
// hint, and the divider that heads them. The number badge and row plate are the ceiling
// hint's (palet_UI_CEILING.png), like the room hint's — one design for all three.
//
// The mode has no panel buttons either: two grips move and turn the grid, and the ORTO
// button on the left controller leaves. The pictures, on the same room box as the room
// hint, with the grid as lines on its floor and its two axes in pink:
//
//   1. both grips: the grid follows the midpoint of the hands;
//   2. turning the hands turns it, until its lines run along the walls;
//   3. what it is for: with ORTO on, things slide only along those axes;
//   4. the ORTO button again to go back.
//
// Same kit and look as the other panels (PanelSpriteKit). Re-bake after a tweak with
// Tools > HomeFortress > Bake Ortho Panel Sprites; the panel's references survive.

using UnityEditor;
using UnityEngine;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Build.EditorTools
{
    public static class OrthoPanelSpriteBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_ORTHO.png";

        private const int Size = 512;

        [MenuItem("Tools/HomeFortress/Bake Ortho Panel Sprites")]
        public static void Bake()
        {
            var regions = Regions();
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[OrthoPanelSpriteBaker] Baked {regions.Length} sprites into {OutputPath}.");
        }

        private static Region[] Regions() => new[]
        {
            new Region { Name = "ortho_step_move", Rect = new RectInt(0, 384, 128, 128), Shade = CentredY(StepMove) },
            new Region { Name = "ortho_step_turn", Rect = new RectInt(128, 384, 128, 128), Shade = CentredY(StepTurn) },
            new Region { Name = "ortho_step_snap", Rect = new RectInt(256, 384, 128, 128), Shade = CentredY(StepSnap) },
            new Region { Name = "ortho_step_exit", Rect = new RectInt(384, 384, 128, 128), Shade = CentredY(StepExit) },
            new Region { Name = "ortho_section_divider", Rect = new RectInt(8, 216, 384, 32),
                         Border = new Vector4(62, 0, 62, 0), Shade = Divider },
        };

        // --- The room and the grid on its floor -------------------------------------------

        // The room hint's scale and placement, so the two panels show the same room.
        private const float S = 0.8f;
        private const float Drop = 22f * S;
        private static readonly Vector2 Box = V(18, 42);

        private static Vector2 Floor(Vector2 origin, float u, float v) => RoomPoint(origin, S, u, v) + V(0, -Drop);

        /// <summary>
        /// The ORTHO grid on the floor, as wide as the room: purple lines, the two axes
        /// through its centre in pink. Turned by <paramref name="degrees"/> in plan.
        /// </summary>
        private static Color Grid(Color c, Vector2 p, Vector2 origin, float degrees = 0f)
        {
            float r = degrees * Mathf.Deg2Rad, cos = Mathf.Cos(r), sin = Mathf.Sin(r);
            Vector2 At(float u, float v)
            {
                float du = u - 0.5f, dv = v - 0.5f;
                return Floor(origin, 0.5f + du * cos - dv * sin, 0.5f + du * sin + dv * cos);
            }

            float lines = float.MaxValue;
            for (int k = 0; k <= 4; k++)
            {
                if (k == 2) continue;
                float t = k / 4f;
                lines = Mathf.Min(lines, Mathf.Min(SdSegment(p, At(t, 0f), At(t, 1f)),
                                                   SdSegment(p, At(0f, t), At(1f, t))));
            }
            c = Over(c, Purple, Cov(lines - 0.9f));

            float axes = Mathf.Min(SdSegment(p, At(0.5f, -0.12f), At(0.5f, 1.12f)),
                                   SdSegment(p, At(-0.12f, 0.5f), At(1.12f, 0.5f))) - 1.4f;
            axes = Mathf.Min(axes, SdCircle(p, At(0.5f, 0.5f), 3.5f));
            return Haloed(c, axes);
        }

        private static Color DoubleArrow(Color c, Vector2 p, Vector2 a, Vector2 b, float head)
        {
            Vector2 dir = (b - a).normalized, side = new Vector2(-dir.y, dir.x) * head * 0.75f;
            Vector2 baseA = a + dir * head * 1.3f, baseB = b - dir * head * 1.3f;
            float arrow = Mathf.Min(SdSegment(p, baseA, baseB) - Thin * 0.5f,
                          Mathf.Min(SdPolygon(p, new[] { a, baseA + side, baseA - side }),
                                    SdPolygon(p, new[] { b, baseB - side, baseB + side })));
            return Haloed(c, arrow);
        }

        // A small block standing on the grid, in the room's oblique view.
        private static Color Cube(Color c, Vector2 p, Vector2 foot, float s)
        {
            Vector2 into = V(0.275f * s, 0.625f * s);
            Vector2 a = foot, b = foot + V(s, 0), up = V(0, s);

            c = Hatched(c, p, SdPolygon(p, new[] { a, b, b + up, a + up }), Thin, Purple);

            float side = SdPolygon(p, new[] { b, b + into, b + into + up, b + up });
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(side));
            c = Over(c, WithAlpha(Purple, 0.35f), Cov(side));
            c = Over(c, Pink, Cov(Mathf.Abs(side) - Thin * 0.5f));

            float top = SdPolygon(p, new[] { a + up, b + up, b + up + into, a + up + into });
            c = Over(c, WithAlpha(Purple, 0.45f), Cov(top));
            return Over(c, Pink, Cov(Mathf.Abs(top) - Thin * 0.5f));
        }

        // --- Steps (128 x 128, y up) ----------------------------------------------------

        // 1. Both grips: the grid follows the midpoint of the hands, towards the room —
        //    shown only as its dashed floor: a whole room box under the grid's lines
        //    turned them into one purple tangle.
        private static Color StepMove(Vector2 p)
        {
            Vector2 grid = Box + V(-6, -20);

            var c = Clear;
            var room = new[] { Floor(Box, 0f, 0f), Floor(Box, 1f, 0f), Floor(Box, 1f, 1f), Floor(Box, 0f, 1f) };
            for (int i = 0; i < 4; i++) c = Dashed(c, p, room[i], room[(i + 1) % 4], 2f, 4f);
            c = Grid(c, p, grid);
            c = Hand(c, p, Floor(grid, -0.14f, 0.5f));
            c = Hand(c, p, Floor(grid, 1.14f, 0.5f));
            return Arrow(c, p, Floor(grid, 0.5f, 0.5f) + V(6, -10), Floor(grid, 0.5f, 0.5f) + V(26, 8), 7f);
        }

        // 2. Turning the hands turns the grid, until its lines run along the walls.
        private static Color StepTurn(Vector2 p)
        {
            var c = RoomWalls(Clear, p, Box, S);
            c = Grid(c, p, Box, degrees: 22f);
            return ArcArrow(c, p, Floor(Box, 0.5f, 0.5f), V(42, 14), 200f, 340f);
        }

        // 3. With ORTO on, a block slides only along the grid's axes.
        private static Color StepSnap(Vector2 p)
        {
            var c = Grid(Clear, p, Box);
            c = Cube(c, p, Floor(Box, 0.36f, 0.3f), 20f);
            return DoubleArrow(c, p, Floor(Box, -0.08f, 0.1f), Floor(Box, 1.08f, 0.1f), 7f);
        }

        // 4. The ORTO button on the left controller — press it again to go back.
        private static Color StepExit(Vector2 p)
        {
            Vector2 centre = V(56, 62);

            float housing = SdCircle(p, centre, 27f);
            var c = Over(Clear, WithAlpha(Navy, 0.95f), Cov(housing));
            c = Over(c, Pink, Cov(Mathf.Abs(housing) - 1.5f));

            float cap = SdCircle(p, centre, 18f);
            c = Hatched(c, p, cap, Thin, Purple);

            // A small grid on the cap: this is the grid's button.
            float glyph = float.MaxValue;
            foreach (float o in new[] { -6f, 6f })
            {
                glyph = Mathf.Min(glyph, SdSegment(p, centre + V(o, -14), centre + V(o, 14)));
                glyph = Mathf.Min(glyph, SdSegment(p, centre + V(-14, o), centre + V(14, o)));
            }
            c = Haloed(c, Mathf.Max(glyph - 1.2f, SdCircle(p, centre, 13f)));

            return ArcArrow(c, p, centre, V(40, 40), 110f, 340f);
        }

        // --- Section divider (384 x 32, 9-sliced horizontally) ---------------------------

        // The other panels' divider, with a little grid square at each end of the rule.
        private static Color Divider(Vector2 p)
        {
            var c = Clear;

            c = Over(c, Purple, Cov(SdSegment(p, V(60, 16), V(324, 16)) - 1.5f));

            float Square(float x) => Mathf.Min(Mathf.Abs(SdBox(p, V(x, 16), V(7, 7))) - 1.25f,
                                     Mathf.Min(SdSegment(p, V(x, 9), V(x, 23)), SdSegment(p, V(x - 7, 16), V(x + 7, 16))) - 1f);
            c = Over(c, Pink, Cov(Mathf.Min(Square(48), Square(336))));

            var left = new[] { V(4, 9), V(30, 9), V(36, 23), V(10, 23) };
            var right = new[] { V(348, 9), V(374, 9), V(380, 23), V(354, 23) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            return Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), ends)));
        }
    }
}
