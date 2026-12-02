// NavPanelSpriteBaker.cs
// Bakes the navigation panel's sprites into their own file,
// Assets/GAME/Pallet/palet_UI_NAV.png: six button icons and the divider that heads
// the brush section.
//
// The floor panel's twin — same kit (PanelSpriteKit), same atlas look, same palette.
// What is navigation's own is the motif: the grid the mode builds is points on the
// ground, so most icons stand on one oblique slab with its 3 x 3 nodes, and the
// divider ends in nodes instead of the floor's diamonds.
//
// Matched to the floor icons as they were FINISHED, not as they were baked: those
// were retouched by hand afterwards, and the retouch dropped the orange strip from
// under every icon — so these have none. Orange is kept for what it now means on
// that panel: removal (Clear's cross) and the costly ground of the Hard brush.
//
// There is no title plate here either: the floor panel's plate is switched off in
// the canvas, and the two titles are meant to look alike.
//
// Re-bake after a tweak with Tools > HomeFortress > Bake Navigation Panel Sprites;
// the panel's references survive.

using UnityEditor;
using UnityEngine;
using VRMP.Build.EditorTools;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Navigation.EditorTools
{
    public static class NavPanelSpriteBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_NAV.png";

        private const int Size = 512;

        [MenuItem("Tools/HomeFortress/Bake Navigation Panel Sprites")]
        public static void Bake()
        {
            var regions = Regions();
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[NavPanelSpriteBaker] Baked {regions.Length} sprites into {OutputPath}.");
        }

        /// <summary>The layer button's two states, in a file of their own so baking them
        /// never rewrites palet_UI_NAV.png (which may be retouched by hand by now).</summary>
        public const string LayerOutputPath = "Assets/GAME/Pallet/palet_UI_NAV_LAYER.png";

        [MenuItem("Tools/HomeFortress/Bake Navigation Layer Sprites")]
        public static void BakeLayer()
        {
            var regions = LayerRegions();
            if (!PanelSpriteKit.Bake(LayerOutputPath, 256, 128, regions)) return;
            Debug.Log($"[NavPanelSpriteBaker] Baked {regions.Length} sprites into {LayerOutputPath}.");
        }

        public static Region[] LayerRegions() => new[]
        {
            new Region { Name = "nav_icon_layer_ground", Rect = new RectInt(0, 0, 128, 128),
                         Shade = CentredY(p => IconLayer(p, NavLayer.Ground)) },
            new Region { Name = "nav_icon_layer_air", Rect = new RectInt(128, 0, 128, 128),
                         Shade = CentredY(p => IconLayer(p, NavLayer.Air)) },
        };

        private static Region[] Regions() => new[]
        {
            new Region { Name = "nav_icon_bake", Rect = new RectInt(0, 384, 128, 128), Shade = CentredY(IconBake) },
            new Region { Name = "nav_icon_clear", Rect = new RectInt(128, 384, 128, 128), Shade = CentredY(IconClear) },
            new Region { Name = "nav_icon_overlay", Rect = new RectInt(256, 384, 128, 128), Shade = CentredY(IconOverlay) },
            new Region { Name = "nav_icon_normal", Rect = new RectInt(384, 384, 128, 128), Shade = CentredY(p => IconCost(p, hard: false)) },
            new Region { Name = "nav_icon_hard", Rect = new RectInt(0, 256, 128, 128), Shade = CentredY(p => IconCost(p, hard: true)) },
            new Region { Name = "nav_icon_layer", Rect = new RectInt(128, 256, 128, 128), Shade = CentredY(IconLayer) },
            new Region { Name = "nav_section_divider", Rect = new RectInt(8, 216, 384, 32),
                         Border = new Vector4(62, 0, 62, 0), Shade = Divider },
        };

        // --- The ground grid (128 x 128 icons, y up) ------------------------------------

        // One oblique slab, in the same view as the floor icons' storeys, deep enough
        // that its 3 x 3 nodes stay apart at the 80 px the panel shows them.
        private static readonly Vector2[] Slab = { V(16, 28), V(92, 28), V(116, 74), V(40, 74) };

        private static readonly float[] GridSteps = { 0.2f, 0.5f, 0.8f };

        private static Vector2 OnSlab(float u, float v) => Slab[0] + u * (Slab[1] - Slab[0]) + v * (Slab[3] - Slab[0]);

        private static Vector2 SlabCentre => OnSlab(0.5f, 0.5f);

        private static Color Nodes(Color c, Vector2 p)
        {
            float d = float.MaxValue;
            foreach (float u in GridSteps)
            foreach (float v in GridSteps)
                d = Mathf.Min(d, SdCircle(p, OnSlab(u, v), 4f));

            // A navy halo, so the dots read on the hatching rather than merging into it.
            c = Over(c, WithAlpha(Navy, 0.9f), Cov(d - 1.5f));
            return Over(c, Pink, Cov(d));
        }

        // Rebake: the first ray drops under the player, and the fill spreads from there.
        private static Color IconBake(Vector2 p)
        {
            var c = Clear;
            c = HatchedShape(c, p, Slab, Outline);

            Vector2 centre = SlabCentre;

            // The spread, as a dashed ring on the ground around the first hit.
            Vector2 radii = V(28, 12);
            Vector2 q = new Vector2((p.x - centre.x) / radii.x, (p.y - centre.y) / radii.y);
            float dash = Mathf.Repeat(Mathf.Atan2(q.y, q.x) / (2f * Mathf.PI) * 12f, 1f) < 0.6f ? 1f : 0f;
            float ring = Mathf.Abs(SdEllipse(p, centre, radii)) - Thin * 0.5f;
            c = Over(c, WithAlpha(Navy, 0.9f), Cov(ring - 1.5f) * dash);
            c = Over(c, Pink, Cov(ring) * dash);

            float hit = SdCircle(p, centre, 6f);
            c = Over(c, WithAlpha(Navy, 0.9f), Cov(hit - 1.5f));
            c = Over(c, Pink, Cov(hit));

            return Arrow(c, p, V(centre.x, 120), centre + V(0, 9), 12f);
        }

        // Clear: the grid, struck out in the orange that means "goes away".
        private static Color IconClear(Vector2 p)
        {
            var c = Clear;

            float slab = SdPolygon(p, Slab);
            c = Over(c, WithAlpha(Purple, 0.25f), Cov(slab));
            c = Over(c, Pink, Cov(Mathf.Abs(slab) - Thin * 0.5f));
            c = Nodes(c, p);

            Vector2 o = SlabCentre;
            float cross = Mathf.Min(SdSegment(p, o + V(-24, -24), o + V(24, 24)),
                                    SdSegment(p, o + V(-24, 24), o + V(24, -24)));
            c = Over(c, Navy, Cov(cross - 7.5f));
            return Over(c, Orange, Cov(cross - 5f));
        }

        // ToggleOverlay: an eye over a strip of linked nodes — show or hide the grid.
        private static Color IconOverlay(Vector2 p)
        {
            var c = Clear;

            float link = SdSegment(p, V(28, 34), V(100, 34)) - 1.5f;
            c = Over(c, Purple, Cov(link));
            float nodes = float.MaxValue;
            for (int i = 0; i < 4; i++) nodes = Mathf.Min(nodes, SdCircle(p, V(28 + 24 * i, 34), 4.5f));
            c = Over(c, Pink, Cov(nodes));

            // The eye: an almond cut from two circles (half-width 46, half-height 22).
            Vector2 eye = V(64, 78);
            const float halfW = 46f, halfH = 22f;
            float r = (halfW * halfW + halfH * halfH) / (2f * halfH);
            float almond = Mathf.Max(SdCircle(p, eye - V(0, r - halfH), r),
                                     SdCircle(p, eye + V(0, r - halfH), r));
            c = Over(c, WithAlpha(Purple, 0.25f), Cov(almond));
            c = Over(c, Pink, Cov(Mathf.Abs(almond) - Outline * 0.5f));

            float iris = SdCircle(p, eye, 14f);
            c = Hatched(c, p, iris, Thin, Purple);
            return Over(c, Pink, Cov(SdCircle(p, eye, 6f)));
        }

        // NORMAL / Hard: the two brushes differ only in the cost they write, so the
        // icons differ in the same way — one pip or three, and the hard ground hatched
        // in orange.
        private static Color IconCost(Vector2 p, bool hard)
        {
            var c = Clear;
            c = Hatched(c, p, SdPolygon(p, Slab), Outline, hard ? Orange : Purple);
            c = Nodes(c, p);

            Vector2[] Pip(float x) => new[] { V(x, 86), V(x + 10, 98), V(x, 110), V(x - 10, 98) };
            float pips = hard
                ? Mathf.Min(SdPolygon(p, Pip(42)), Mathf.Min(SdPolygon(p, Pip(66)), SdPolygon(p, Pip(90))))
                : SdPolygon(p, Pip(66));
            return Over(c, Pink, Cov(pips));
        }

        // Ground / Air: a slab of ground, a cloud above it, and the switch between them.
        // lit == null is the neutral icon; Ground / Air are the button's two states
        // (NavLayerButtonView): the grid being edited is hatched in orange with its
        // arrowhead, the other half fades back.
        private static Color IconLayer(Vector2 p) => IconLayer(p, null);

        private static Color IconLayer(Vector2 p, NavLayer? lit)
        {
            bool ground = lit == NavLayer.Ground, air = lit == NavLayer.Air;
            float Fade(bool on) => lit == null || on ? 1f : DimAlpha;

            var c = Clear;
            c = Over(c, LayerSlab(p, ground), Fade(ground));
            c = Over(c, LayerCloud(p, air), Fade(air));

            // Two-headed arrow at the side: one button flips between the two grids.
            float shaft = SdSegment(p, V(112, 44), V(112, 92)) - Outline * 0.5f;
            float up = SdPolygon(p, new[] { V(112, 110), V(103, 92), V(121, 92) });
            float down = SdPolygon(p, new[] { V(112, 26), V(121, 44), V(103, 44) });

            c = Over(c, Pink, Cov(shaft) * (lit == null ? 1f : DimAlpha));
            c = Over(c, air ? Orange : Pink, Cov(up) * Fade(air));
            return Over(c, ground ? Orange : Pink, Cov(down) * Fade(ground));
        }

        // How far the grid NOT being edited fades back.
        private const float DimAlpha = 0.3f;

        private static Color LayerSlab(Vector2 p, bool lit)
        {
            var slab = new[] { V(22, 30), V(76, 30), V(94, 54), V(40, 54) };
            return lit ? Hatched(Clear, p, SdPolygon(p, slab), Outline, Orange)
                       : HatchedShape(Clear, p, slab, Outline);
        }

        private static Color LayerCloud(Vector2 p, bool lit)
        {
            // The cloud: three puffs on a flat base, cut level underneath.
            float puffs = Mathf.Min(SdCircle(p, V(42, 86), 13f),
                          Mathf.Min(SdCircle(p, V(60, 95), 17f), SdCircle(p, V(78, 86), 13f)));
            float cloud = Mathf.Max(Mathf.Min(puffs, SdBox(p, V(60, 82), V(20, 6))), 76f - p.y);

            // Its nodes: the flying grid's columns, in a row.
            float nodes = Mathf.Min(SdCircle(p, V(46, 86), 3.5f),
                          Mathf.Min(SdCircle(p, V(60, 86), 3.5f), SdCircle(p, V(74, 86), 3.5f)));

            var c = Clear;
            if (lit)
            {
                // Hatched like the lit slab; the nodes need a halo to read on the stripes.
                c = Hatched(c, p, cloud, Outline, Orange);
                return Haloed(c, nodes);
            }

            c = Over(c, WithAlpha(Purple, 0.25f), Cov(cloud));
            c = Over(c, Pink, Cov(Mathf.Abs(cloud) - Outline * 0.5f));
            return Over(c, Pink, Cov(nodes));
        }

        // --- Section divider (384 x 32, 9-sliced horizontally) ---------------------------

        // The floor divider's layout, with a node at each end of the rule.
        private static Color Divider(Vector2 p)
        {
            var c = Clear;

            c = Over(c, Purple, Cov(SdSegment(p, V(57, 16), V(327, 16)) - 1.5f));

            float rings = Mathf.Min(Mathf.Abs(SdCircle(p, V(48, 16), 7f)),
                                    Mathf.Abs(SdCircle(p, V(336, 16), 7f))) - 1.5f;
            float dots = Mathf.Min(SdCircle(p, V(48, 16), 2.5f), SdCircle(p, V(336, 16), 2.5f));
            c = Over(c, Pink, Cov(Mathf.Min(rings, dots)));

            var left = new[] { V(4, 9), V(30, 9), V(36, 23), V(10, 23) };
            var right = new[] { V(348, 9), V(374, 9), V(380, 23), V(354, 23) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            return Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), ends)));
        }
    }
}
