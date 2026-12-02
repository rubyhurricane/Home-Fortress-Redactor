// CeilingPanelSpriteBaker.cs
// Bakes the ceiling panel's sprites into their own file,
// Assets/GAME/Pallet/palet_UI_CEILING.png: four step pictures for the panel's
// step-by-step hint, the number badge and row plate the steps sit on, and the
// divider that heads them.
//
// The ceiling panel has no buttons worth the name — the whole mode is trigger, A and
// B on the wall tops — so instead of icons it carries a tutorial, and these are its
// pictures: aim at a wall top, tap the beads round the room, build, then drag a
// vertex for a slope. The room pictures share one oblique view so the three of them
// read as the same room going through the steps.
//
// Same kit and look as the floor and navigation panels (PanelSpriteKit); like the
// navigation icons, these follow the floor icons as they were retouched — no orange
// strip underneath.
//
// Re-bake after a tweak with Tools > HomeFortress > Bake Ceiling Panel Sprites; the
// panel's references survive.

using UnityEditor;
using UnityEngine;
using VRMP.Build.EditorTools;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Ceiling.EditorTools
{
    public static class CeilingPanelSpriteBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_CEILING.png";

        private const int Size = 512;

        [MenuItem("Tools/HomeFortress/Bake Ceiling Panel Sprites")]
        public static void Bake()
        {
            var regions = Regions();
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[CeilingPanelSpriteBaker] Baked {regions.Length} sprites into {OutputPath}.");
        }

        private static Region[] Regions() => new[]
        {
            new Region { Name = "ceiling_step_aim", Rect = new RectInt(0, 384, 128, 128), Shade = CentredY(StepAim) },
            new Region { Name = "ceiling_step_points", Rect = new RectInt(128, 384, 128, 128), Shade = CentredY(StepPoints) },
            new Region { Name = "ceiling_step_build", Rect = new RectInt(256, 384, 128, 128), Shade = CentredY(StepBuild) },
            new Region { Name = "ceiling_step_slope", Rect = new RectInt(384, 384, 128, 128), Shade = CentredY(StepSlope) },
            new Region { Name = "ceiling_step_badge", Rect = new RectInt(0, 304, 64, 64), Shade = Badge },
            new Region { Name = "ceiling_step_plate", Rect = new RectInt(80, 304, 192, 64),
                         Border = new Vector4(24, 24, 24, 24), Shade = Plate },
            new Region { Name = "ceiling_section_divider", Rect = new RectInt(8, 216, 384, 32),
                         Border = new Vector4(62, 0, 62, 0), Shade = Divider },
        };

        // --- Shared strokes ---------------------------------------------------------------

        private static Color Bead(Color c, Vector2 p, Vector2 at) => Haloed(c, SdCircle(p, at, 5.5f));

        // A small arrowhead halfway along a leg, pointing the way the contour goes.
        private static float Chevron(Vector2 p, Vector2 from, Vector2 to)
        {
            Vector2 dir = (to - from).normalized;
            Vector2 side = new Vector2(-dir.y, dir.x);
            Vector2 m = (from + to) * 0.5f;
            return SdPolygon(p, new[] { m + dir * 7f, m - dir * 5f + side * 6f, m - dir * 5f - side * 6f });
        }

        // --- The room (steps 2-4), one oblique view -------------------------------------

        // u runs along the front wall, v into the room.
        private static Vector2 Room(float u, float v) => RoomPoint(V(16, 28), 1f, u, v);

        // Where a wall top's beads sit: the room's corners, on the ring's centre line.
        // Order is the order the player taps them in.
        private static readonly Vector2[] Corners =
            { Room(0.04f, 0.06f), Room(0.96f, 0.06f), Room(0.96f, 0.94f), Room(0.04f, 0.94f) };

        private static Vector2 Centroid(Vector2[] ring)
        {
            Vector2 sum = Vector2.zero;
            foreach (var v in ring) sum += v;
            return sum / ring.Length;
        }

        // The room box from the kit, where the beads above sit on its wall tops.
        private static Color Walls(Color c, Vector2 p) => RoomWalls(c, p, V(16, 28));

        // A built panel: hatched, with the fan from its centroid that the mesh really is.
        private static Color Panel(Color c, Vector2 p, Vector2[] ring)
        {
            c = Hatched(c, p, SdPolygon(p, ring), Thin, Purple);
            Vector2 centre = Centroid(ring);
            float spokes = float.MaxValue;
            foreach (var v in ring) spokes = Mathf.Min(spokes, SdSegment(p, centre, v));
            return Haloed(c, spokes - 1f);
        }

        // --- Steps (128 x 128, y up) ----------------------------------------------------

        // 1. Aim at the top of a wall: its two beads, and the ray onto one of them.
        private static Color StepAim(Vector2 p)
        {
            var front = new[] { V(18, 30), V(82, 30), V(82, 70), V(18, 70) };
            var side = new[] { V(82, 30), V(98, 46), V(98, 86), V(82, 70) };
            var top = new[] { V(18, 70), V(82, 70), V(98, 86), V(34, 86) };

            var c = Hatched(Clear, p, SdPolygon(p, front), Thin, Purple);

            float s = SdPolygon(p, side);
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(s));
            c = Over(c, WithAlpha(Purple, 0.35f), Cov(s));
            c = Over(c, Pink, Cov(Mathf.Abs(s) - Thin * 0.5f));

            float t = SdPolygon(p, top);
            c = Over(c, WithAlpha(Purple, 0.35f), Cov(t));
            c = Over(c, Pink, Cov(Mathf.Abs(t) - Thin * 0.5f));

            // The ray comes up from the hand: the wall top is above it.
            Vector2 hand = V(120, 12), near = V(28, 78), far = V(88, 78);
            c = Haloed(c, Mathf.Min(SdSegment(p, hand, far) - 1.5f, SdCircle(p, hand, 4.5f)));

            c = Bead(c, p, near);
            c = Bead(c, p, far);
            return Target(c, p, far, 10f);
        }

        // 2. Tap the beads round the room in order; the next one is still hollow.
        private static Color StepPoints(Vector2 p)
        {
            var c = Walls(Clear, p);

            float path = Mathf.Min(SdSegment(p, Corners[0], Corners[1]),
                                   SdSegment(p, Corners[1], Corners[2])) - 1.5f;
            path = Mathf.Min(path, Mathf.Min(Chevron(p, Corners[0], Corners[1]),
                                             Chevron(p, Corners[1], Corners[2])));
            c = Haloed(c, path);
            c = Dashed(c, p, Corners[2], Corners[3], 3f, 5f);

            for (int i = 0; i < 3; i++) c = Bead(c, p, Corners[i]);
            return Target(c, p, Corners[3], 6f);
        }

        // 3. A builds the panel across the contour.
        private static Color StepBuild(Vector2 p)
        {
            var c = Walls(Clear, p);
            c = Panel(c, p, Corners);
            foreach (var v in Corners) c = Bead(c, p, v);
            return c;
        }

        // 4. Drag a vertex up for a slope. The centroid takes the average height, so
        //    one raised corner gives a hip, which is what the fan shows.
        private static Color StepSlope(Vector2 p)
        {
            var c = Walls(Clear, p);

            Vector2 lifted = Corners[3] + V(0, 30);
            var roof = new[] { Corners[0], Corners[1], Corners[2], lifted };
            c = Panel(c, p, roof);

            // Where the corner was: a dashed drop back to the wall top.
            c = Dashed(c, p, Corners[3], lifted, 2f, 4f);

            for (int i = 0; i < 3; i++) c = Bead(c, p, roof[i]);
            c = Bead(c, p, lifted);
            c = Target(c, p, lifted, 10f);

            // Up and down, beside it: the hand's height is the vertex's height.
            float arrow = Mathf.Min(SdSegment(p, V(16, 86), V(16, 108)) - Thin * 0.5f,
                          Mathf.Min(SdPolygon(p, new[] { V(16, 122), V(8, 106), V(24, 106) }),
                                    SdPolygon(p, new[] { V(16, 72), V(24, 88), V(8, 88) })));
            return Over(c, Pink, Cov(arrow));
        }

        // --- Row furniture --------------------------------------------------------------

        // 64 x 64: the circle the step number sits in.
        private static Color Badge(Vector2 p)
        {
            float d = SdCircle(p, V(32, 32), 27f);
            var c = Over(Clear, WithAlpha(Navy, 0.95f), Cov(d));
            c = Over(c, Purple, Cov(Mathf.Abs(SdCircle(p, V(32, 32), 22f)) - 0.75f));
            return Over(c, Pink, Cov(Mathf.Abs(d) - 1.5f));
        }

        // 192 x 64, 9-sliced: a quiet plate per step, so four rows read as four steps.
        private static Color Plate(Vector2 p)
        {
            float d = SdRoundBox(p, V(96, 32), V(93, 29), 14f);
            var c = Over(Clear, WithAlpha(Navy, 0.6f), Cov(d));
            return Over(c, WithAlpha(Purple, 0.9f), Cov(Mathf.Abs(d) - 0.75f));
        }

        // --- Section divider (384 x 32, 9-sliced horizontally) ---------------------------

        // The other panels' divider, with a small roof at each end of the rule.
        private static Color Divider(Vector2 p)
        {
            var c = Clear;

            c = Over(c, Purple, Cov(SdSegment(p, V(60, 16), V(324, 16)) - 1.5f));

            Vector2[] Roof(float x) => new[] { V(x - 10, 10), V(x + 10, 10), V(x, 22) };
            float roofs = Mathf.Min(Mathf.Abs(SdPolygon(p, Roof(48))),
                                    Mathf.Abs(SdPolygon(p, Roof(336)))) - 1.5f;
            c = Over(c, Pink, Cov(roofs));

            var left = new[] { V(4, 9), V(30, 9), V(36, 23), V(10, 23) };
            var right = new[] { V(348, 9), V(374, 9), V(380, 23), V(354, 23) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            return Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), ends)));
        }
    }
}
