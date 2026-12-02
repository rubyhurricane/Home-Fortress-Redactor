// FloorPanelSpriteBaker.cs
// Bakes the floor-mode panel's sprites into their own file,
// Assets/GAME/Pallet/palet_UI_FLOOR.png: five button icons, the plate behind the
// mode title, and the divider that heads the storey section.
//
// The palette, the drawing primitives and the importer setup are shared with the
// other panels' bakers — see PanelSpriteKit for why these are generated files
// beside palet_UI_ATLAS.png rather than cells in it. Re-bake after a tweak with
// Tools > HomeFortress > Bake Floor Panel Sprites; the panel's references survive.
//
// ⚠ THE FILE NO LONGER MATCHES THIS CODE. palet_UI_FLOOR.png was retouched by hand
// after its last bake: the orange strips under the icons are gone, the Void icon's
// cut corner is filled with orange hatching, and the Add icon's slab has an orange
// glow. A re-bake discards all of that — carry the edits over into the shapes below
// first, or edit the PNG instead.

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRMP.Build.EditorTools;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Floor.EditorTools
{
    public static class FloorPanelSpriteBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_FLOOR.png";

        private const int Size = 512;

        [MenuItem("Tools/HomeFortress/Bake Floor Panel Sprites")]
        public static void Bake()
        {
            var regions = Regions();
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[FloorPanelSpriteBaker] Baked {regions.Length} sprites into {OutputPath}.");
        }

        private static Region[] Regions() => new[]
        {
            new Region { Name = "floor_icon_brush", Rect = new RectInt(0, 384, 128, 128), Shade = IconBrush },
            new Region { Name = "floor_icon_void", Rect = new RectInt(128, 384, 128, 128), Shade = IconVoid },
            new Region { Name = "floor_icon_up", Rect = new RectInt(256, 384, 128, 128), Shade = p => IconStorey(p, up: true) },
            new Region { Name = "floor_icon_down", Rect = new RectInt(384, 384, 128, 128), Shade = p => IconStorey(p, up: false) },
            new Region { Name = "floor_icon_add", Rect = new RectInt(0, 256, 128, 128), Shade = IconAdd },
            new Region { Name = "floor_title_plate", Rect = new RectInt(136, 296, 256, 80),
                         Border = new Vector4(30, 22, 30, 22), Shade = TitlePlate },
            new Region { Name = "floor_section_divider", Rect = new RectInt(8, 216, 384, 32),
                         Border = new Vector4(62, 0, 62, 0), Shade = Divider },
        };

        // --- Icons (128 x 128, y up) --------------------------------------------------

        private static Color IconBrush(Vector2 p)
        {
            var c = HatchStrip(Clear, p);

            // A mound on its base line: the ground the grip pulls up.
            var mound = new List<Vector2> { V(20, 30) };
            for (float x = 20; x <= 108.01f; x += 4f)
                mound.Add(V(x, 30 + 32f * Mathf.Exp(-Mathf.Pow((x - 64f) / 20f, 2f))));
            mound.Add(V(108, 30));
            c = HatchedShape(c, p, mound.ToArray(), Outline);

            // Up-and-down arrow: height follows the hand.
            c = Over(c, Pink, Cov(SdSegment(p, V(64, 84), V(64, 104)) - Outline * 0.5f));
            c = Over(c, Pink, Cov(SdPolygon(p, new[] { V(64, 122), V(51, 104), V(77, 104) })));
            c = Over(c, Pink, Cov(SdPolygon(p, new[] { V(64, 68), V(77, 86), V(51, 86) })));
            return c;
        }

        private static Color IconVoid(Vector2 p)
        {
            var c = HatchStrip(Clear, p);

            // A tile with its corner cut away...
            var tile = new[] { V(24, 28), V(104, 28), V(104, 68), V(64, 68), V(64, 108), V(24, 108) };
            c = HatchedShape(c, p, tile, Outline);

            // ...and the cut corner as a dashed orange outline: the floor that goes,
            // or comes back — the colour the Void preview uses for removal.
            float box = Mathf.Abs(SdBox(p, V(84, 88), V(20, 20))) - Thin * 0.5f;
            float dash = (Mathf.Repeat(p.x + p.y, 12f) < 6f) ? 1f : 0f;
            c = Over(c, Orange, Cov(box) * dash);
            return c;
        }

        // Two storeys stacked, the target one hatched, with an arrow at the side.
        private static Color IconStorey(Vector2 p, bool up)
        {
            var c = HatchStrip(Clear, p);

            Vector2[] Slab(float y) => new[] { V(32, y), V(90, y), V(108, y + 18), V(50, y + 18) };
            var lower = Slab(34);
            var upper = Slab(68);

            var target = up ? upper : lower;
            var other = up ? lower : upper;

            c = Over(c, Pink, Cov(Mathf.Abs(SdPolygon(p, other)) - Thin * 0.5f));
            c = HatchedShape(c, p, target, Outline);

            if (up)
            {
                c = Over(c, Pink, Cov(SdSegment(p, V(16, 40), V(16, 98)) - Outline * 0.5f));
                c = Over(c, Pink, Cov(SdPolygon(p, new[] { V(16, 118), V(4, 98), V(28, 98) })));
            }
            else
            {
                c = Over(c, Pink, Cov(SdSegment(p, V(16, 112), V(16, 54)) - Outline * 0.5f));
                c = Over(c, Pink, Cov(SdPolygon(p, new[] { V(16, 32), V(28, 52), V(4, 52) })));
            }
            return c;
        }

        // A new slab, with a plus above it: floor added under the player.
        private static Color IconAdd(Vector2 p)
        {
            var c = HatchStrip(Clear, p);
            c = HatchedShape(c, p, new[] { V(22, 30), V(86, 30), V(106, 52), V(42, 52) }, Outline);

            float plus = Mathf.Min(SdSegment(p, V(44, 88), V(84, 88)), SdSegment(p, V(64, 68), V(64, 108)));
            c = Over(c, Pink, Cov(plus - 4.5f));
            return c;
        }

        // --- Title plate (256 x 80, 9-sliced) ------------------------------------------

        private static Color TitlePlate(Vector2 p)
        {
            var c = Clear;
            float sd = SdRoundBox(p, V(128, 40), V(124, 36), 18f);

            c = Over(c, WithAlpha(Navy, 0.94f), Cov(sd));

            // Orange hatching at both ends, inside the borders so slicing never
            // stretches it.
            var left = new[] { V(10, 18), V(24, 18), V(24, 62), V(10, 62) };
            var right = new[] { V(232, 18), V(246, 18), V(246, 62), V(232, 62) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            c = Over(c, Orange, Cov(Max(Max(Stripes(p, 6f, 2.5f, rising: true), ends), sd + 3f)));

            // Inner purple line, then the pink rim.
            c = Over(c, Purple, Cov(Mathf.Abs(SdRoundBox(p, V(128, 40), V(116, 28), 12f)) - 1f));
            c = Over(c, Pink, Cov(Mathf.Abs(sd) - 1.5f));
            return c;
        }

        // --- Section divider (384 x 32, 9-sliced horizontally) ---------------------------

        private static Color Divider(Vector2 p)
        {
            var c = Clear;

            // The rule itself, purple, running between the two pink diamonds.
            c = Over(c, Purple, Cov(SdSegment(p, V(52, 16), V(332, 16)) - 1.5f));

            Vector2[] Diamond(float x) => new[] { V(x, 7), V(x + 9, 16), V(x, 25), V(x - 9, 16) };
            c = Over(c, Pink, Cov(Mathf.Min(SdPolygon(p, Diamond(48)), SdPolygon(p, Diamond(336)))));

            // Orange hatch blocks at the ends, like the strip under the icons.
            var left = new[] { V(4, 9), V(30, 9), V(36, 23), V(10, 23) };
            var right = new[] { V(348, 9), V(374, 9), V(380, 23), V(354, 23) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            c = Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), ends)));
            return c;
        }
    }
}
