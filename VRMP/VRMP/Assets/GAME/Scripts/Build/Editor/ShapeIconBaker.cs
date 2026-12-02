// ShapeIconBaker.cs
// Bakes the build-menu icons for the shaped blocks into their own file,
// Assets/GAME/Pallet/palet_UI_SHAPES.png: pedestal table, four-leg table, trunk, cup.
// The atlas's look (PanelSpriteKit): pink outline, purple hatching, the orange hatched
// strip underneath — so they sit beside the hand-made atlas icons on the same panel.
//
// A NEW FILE ON PURPOSE. The other panel sheets have been retouched by hand since they
// were baked; this baker never touches them. Re-bake after a tweak with
// Tools > HomeFortress > Bake Shape Icons — sprite IDs survive, so the BlockDefinition
// Icon references do too.

using UnityEditor;
using UnityEngine;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Build.EditorTools
{
    public static class ShapeIconBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_SHAPES.png";

        public const string TablePedestal = "shape_table_pedestal";
        public const string TableFourLeg = "shape_table_fourleg";
        public const string Trunk = "shape_trunk";
        public const string Cup = "shape_cup";

        [MenuItem("Tools/HomeFortress/Bake Shape Icons")]
        public static void BakeMenu() => Bake(askBeforeOverwrite: true);

        public static bool Bake(bool askBeforeOverwrite)
        {
            var regions = new[]
            {
                new Region { Name = TablePedestal, Rect = new RectInt(0, 0, 128, 128), Shade = PedestalIcon },
                new Region { Name = TableFourLeg, Rect = new RectInt(128, 0, 128, 128), Shade = FourLegIcon },
                new Region { Name = Trunk, Rect = new RectInt(256, 0, 128, 128), Shade = TrunkIcon },
                new Region { Name = Cup, Rect = new RectInt(384, 0, 128, 128), Shade = CupIcon },
            };
            if (!PanelSpriteKit.Bake(OutputPath, 512, 128, regions, askBeforeOverwrite)) return false;
            Debug.Log($"[ShapeIconBaker] Baked {regions.Length} icons into {OutputPath}.");
            return true;
        }

        // --- Icons (128 x 128, y up; the strip occupies y 8..20) ------------------------

        private static float Union(float a, float b) => Mathf.Min(a, b);

        private static Color PedestalIcon(Vector2 p)
        {
            var c = HatchStrip(Clear, p);
            float top = SdRoundBox(p, V(64, 92), V(46, 6), 2f);
            float leg = SdBox(p, V(64, 59), V(7, 27));
            float foot = SdRoundBox(p, V(64, 30), V(24, 4), 2f);
            c = Hatched(c, p, Union(leg, foot), Thin, Purple);
            return Hatched(c, p, top, Outline, Purple);
        }

        private static Color FourLegIcon(Vector2 p)
        {
            var c = HatchStrip(Clear, p);
            float top = SdRoundBox(p, V(64, 92), V(46, 6), 2f);
            float legs = Union(SdBox(p, V(30, 57), V(5, 29)), SdBox(p, V(98, 57), V(5, 29)));
            // The back legs, half hidden behind: thinner, pink only.
            float back = Union(SdBox(p, V(44, 62), V(3, 24)), SdBox(p, V(84, 62), V(3, 24)));
            c = Over(c, WithAlpha(Purple, 0.5f), Cov(back));
            c = Hatched(c, p, legs, Thin, Purple);
            return Hatched(c, p, top, Outline, Purple);
        }

        // An upright cylinder: body with a rounded bottom, and the top ellipse over it.
        private static Color Cylinder(Color c, Vector2 p, Vector2 baseCentre, float r, float h, float squash)
        {
            float body = Union(SdBox(p, baseCentre + V(0, h * 0.5f), V(r, h * 0.5f)),
                               SdEllipse(p, baseCentre, V(r, r * squash)));
            c = Hatched(c, p, body, Outline, Purple);

            float lid = SdEllipse(p, baseCentre + V(0, h), V(r, r * squash));
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(lid));
            c = Over(c, WithAlpha(Purple, 0.45f), Cov(lid));
            return Over(c, Pink, Cov(Mathf.Abs(lid) - Outline * 0.5f));
        }

        private static Color TrunkIcon(Vector2 p) =>
            Cylinder(HatchStrip(Clear, p), p, V(64, 32), 26f, 64f, 0.32f);

        // A small cylinder turned off the vertical: free position, free angle.
        private static Color CupIcon(Vector2 p)
        {
            var c = HatchStrip(Clear, p);
            Vector2 pivot = V(64, 62);
            float a = -24f * Mathf.Deg2Rad, cos = Mathf.Cos(a), sin = Mathf.Sin(a);
            Vector2 d = p - pivot;
            Vector2 q = pivot + new Vector2(d.x * cos - d.y * sin, d.x * sin + d.y * cos);
            return Cylinder(c, q, V(64, 40), 20f, 42f, 0.35f);
        }
    }
}
