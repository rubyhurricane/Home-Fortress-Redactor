// PanelSpriteKit.cs
// What the hand-menu panel sprite bakers share: the palette, signed-distance drawing,
// compositing, and writing the result out as a sliced sprite sheet. Each panel keeps
// its own baker and its own file (FloorPanelSpriteBaker -> palet_UI_FLOOR.png,
// NavPanelSpriteBaker -> palet_UI_NAV.png); only the drawing kit lives here.
//
// SEPARATE FILES, NOT NEW CELLS IN palet_UI_ATLAS.png. That atlas is hand-made
// (palet.psd); writing into it from code would fight the next export from the PSD.
// The baked sprites follow its look instead — outline icons in pink with purple
// hatching inside and the orange hatch strip underneath — and use only the game's
// palette:
//
//   white #F9F9F9   pink #EECBE6   purple #8D5FB9   navy #211E49   orange #D84213
//
// GENERATED, SO THEY CAN BE CHANGED. Every shape is a signed-distance function
// rendered with one pixel of antialiasing, so a tweak in a baker and a re-bake
// replaces its file in place. Sprite IDs are kept across bakes, so the panels'
// Image references survive. A file may since have been retouched by hand, so a
// re-bake over an existing file asks first.
//
// Icons are drawn at 128 px, twice the atlas's, because the panels are read in a
// headset at arm's length where 64 px icons go soft.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.U2D.Sprites;
using UnityEngine;

namespace VRMP.Build.EditorTools
{
    public static class PanelSpriteKit
    {
        // The palette (white is used by the panels' texts, not by the sprites).
        // Sprites are sRGB like the palette, so the values go in as-is.
        public static readonly Color Pink = Hex(0xEECBE6);
        public static readonly Color Purple = Hex(0x8D5FB9);
        public static readonly Color Navy = Hex(0x211E49);
        public static readonly Color Orange = Hex(0xD84213);

        public static readonly Color Clear = new Color(0f, 0f, 0f, 0f);

        // Stroke widths, in pixels of a 128 px icon.
        public const float Outline = 5f;
        public const float Thin = 3f;

        public struct Region
        {
            public string Name;
            public RectInt Rect;
            public Vector4 Border;   // left, bottom, right, top — for 9-slicing
            public Func<Vector2, Color> Shade;
        }

        /// <summary>Render <paramref name="regions"/> into a width x height PNG at
        /// <paramref name="outputPath"/> and import it as a sheet of named sprites.
        /// Returns false if the user kept the existing file.</summary>
        public static bool Bake(string outputPath, int width, int height, Region[] regions,
                                bool askBeforeOverwrite = true)
        {
            // A BAKED FILE MAY HAVE BEEN FINISHED BY HAND SINCE. palet_UI_FLOOR.png was:
            // its icons were retouched in an image editor after the bake, and a re-bake
            // replaces the whole file, edits and all.
            if (askBeforeOverwrite && File.Exists(outputPath) &&
                !EditorUtility.DisplayDialog(
                    "Re-bake panel sprites",
                    $"{outputPath} already exists and may have been edited by hand since " +
                    "it was baked. Re-baking replaces the whole file.",
                    "Replace", "Keep"))
                return false;

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.SetPixels32(Render(width, height, regions));
            tex.Apply();
            File.WriteAllBytes(outputPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(outputPath, ImportAssetOptions.ForceUpdate);
            ConfigureImporter(outputPath, regions);
            return true;
        }

        /// <summary>The pixels <see cref="Bake"/> would write, without writing them.</summary>
        public static Color32[] Render(int width, int height, Region[] regions)
        {
            var pixels = new Color32[width * height];   // transparent black

            foreach (var r in regions)
            {
                for (int y = 0; y < r.Rect.height; y++)
                for (int x = 0; x < r.Rect.width; x++)
                {
                    var c = r.Shade(new Vector2(x + 0.5f, y + 0.5f));
                    pixels[(r.Rect.y + y) * width + r.Rect.x + x] = c;
                }
            }
            return pixels;
        }

        // --- Importer ---------------------------------------------------------------

        private static void ConfigureImporter(string path, Region[] regions)
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Multiple;
            importer.spritePixelsPerUnit = 100f;   // same as palet_UI_ATLAS
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = false;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();

            // SPRITE RECTS THROUGH THE DATA PROVIDER: TextureImporter.spritesheet is
            // obsolete in Unity 6. Existing IDs are reused by name so a re-bake does
            // not break the panels' references to these sprites.
            var factory = new SpriteDataProviderFactories();
            factory.Init();
            var provider = factory.GetSpriteEditorDataProviderFromObject(importer);
            provider.InitSpriteEditorDataProvider();

            var oldIds = new Dictionary<string, GUID>();
            foreach (var old in provider.GetSpriteRects()) oldIds[old.name] = old.spriteID;

            var rects = new List<SpriteRect>();
            var pairs = new List<SpriteNameFileIdPair>();
            foreach (var r in regions)
            {
                var id = oldIds.TryGetValue(r.Name, out var existing) ? existing : GUID.Generate();
                rects.Add(new SpriteRect
                {
                    name = r.Name,
                    spriteID = id,
                    rect = new Rect(r.Rect.x, r.Rect.y, r.Rect.width, r.Rect.height),
                    border = r.Border,
                    alignment = SpriteAlignment.Center,
                    pivot = new Vector2(0.5f, 0.5f),
                });
                pairs.Add(new SpriteNameFileIdPair(r.Name, id));
            }

            provider.SetSpriteRects(rects.ToArray());
            provider.GetDataProvider<ISpriteNameFileIdDataProvider>()?.SetNameFileIdPairs(pairs);
            provider.Apply();
            importer.SaveAndReimport();
        }

        /// <summary>Centre an icon vertically in its <paramref name="cell"/>-pixel cell,
        /// measured from what it actually draws. Whole pixels, so the antialiasing is
        /// unchanged.</summary>
        /// <remarks>For icons without the atlas's bottom strip: without it the drawings
        /// no longer stand on a common baseline, and each reaches a different height.</remarks>
        public static Func<Vector2, Color> CentredY(Func<Vector2, Color> shade, int cell = 128)
        {
            int lo = int.MaxValue, hi = int.MinValue;
            for (int y = 0; y < cell; y++)
            for (int x = 0; x < cell; x++)
            {
                if (shade(new Vector2(x + 0.5f, y + 0.5f)).a <= 0f) continue;
                lo = Mathf.Min(lo, y);
                hi = Mathf.Max(hi, y);
            }
            if (lo > hi) return shade;

            float shift = Mathf.Round((lo + hi + 1) * 0.5f - cell * 0.5f);
            return p => shade(p + new Vector2(0f, shift));
        }

        // --- The atlas's look (128 x 128 icons, y up) ---------------------------------

        /// <summary>The atlas's signature: an orange hatched strip under every icon.</summary>
        public static Color HatchStrip(Color c, Vector2 p)
        {
            var strip = new[] { V(22, 8), V(100, 8), V(106, 20), V(28, 20) };
            return Over(c, Orange, Cov(Max(Stripes(p, 7f, 3f, rising: true), SdPolygon(p, strip))));
        }

        /// <summary>Purple hatching clipped to a shape, over a faint purple wash,
        /// outlined in pink.</summary>
        public static Color HatchedShape(Color c, Vector2 p, Vector2[] shape, float outline) =>
            Hatched(c, p, SdPolygon(p, shape), outline, Purple);

        /// <summary><see cref="HatchedShape"/> for any signed distance, in any hatch colour.</summary>
        public static Color Hatched(Color c, Vector2 p, float sd, float outline, Color hatch)
        {
            c = Over(c, WithAlpha(hatch, 0.25f), Cov(sd));
            c = Over(c, hatch, Cov(Max(Stripes(p, 8f, 3.5f, rising: true), sd)));
            return Over(c, Pink, Cov(Mathf.Abs(sd) - outline * 0.5f));
        }

        // --- Strokes for pictures drawn over hatching -----------------------------------

        /// <summary>Pink over a navy halo. Anything drawn across hatching needs the halo,
        /// or it merges into the stripes.</summary>
        public static Color Haloed(Color c, float sd)
        {
            c = Over(c, WithAlpha(Navy, 0.9f), Cov(sd - 1.5f));
            return Over(c, Pink, Cov(sd));
        }

        /// <summary>A hollow pink ring: the point being aimed at, pressed next, or dragged.</summary>
        public static Color Target(Color c, Vector2 p, Vector2 at, float radius) =>
            Over(c, Pink, Cov(Mathf.Abs(SdCircle(p, at, radius)) - 1.25f));

        /// <summary>A haloed segment, broken into dashes <paramref name="dash"/> px long.</summary>
        public static Color Dashed(Color c, Vector2 p, Vector2 a, Vector2 b, float width, float dash)
        {
            Vector2 ab = b - a;
            float along = Vector2.Dot(p - a, ab) / ab.magnitude;
            float on = Mathf.Repeat(along, dash * 2f) < dash ? 1f : 0f;
            float d = SdSegment(p, a, b) - width * 0.5f;
            c = Over(c, WithAlpha(Navy, 0.9f), Cov(d - 1.5f) * on);
            return Over(c, Pink, Cov(d) * on);
        }

        /// <summary>A haloed arrow from <paramref name="tail"/> to <paramref name="tip"/>.</summary>
        public static Color Arrow(Color c, Vector2 p, Vector2 tail, Vector2 tip, float head)
        {
            Vector2 dir = (tip - tail).normalized;
            Vector2 side = new Vector2(-dir.y, dir.x) * head * 0.75f;
            Vector2 baseCentre = tip - dir * head * 1.3f;
            float arrow = Mathf.Min(SdSegment(p, tail, baseCentre) - Outline * 0.5f,
                                    SdPolygon(p, new[] { tip, baseCentre - side, baseCentre + side }));

            // Haloed like the nodes: the head lands on the hatching and vanished into it.
            c = Over(c, WithAlpha(Navy, 0.9f), Cov(arrow - 1.5f));
            return Over(c, Pink, Cov(arrow));
        }

        /// <summary>A hand gripping: a haloed ring with a dot.</summary>
        public static Color Hand(Color c, Vector2 p, Vector2 at) =>
            Haloed(c, Mathf.Min(Mathf.Abs(SdCircle(p, at, 7f)) - 1.5f, SdCircle(p, at, 3f)));

        /// <summary>A haloed elliptical arc from <paramref name="from"/> to
        /// <paramref name="to"/> degrees (anticlockwise), with an arrowhead at the end.</summary>
        public static Color ArcArrow(Color c, Vector2 p, Vector2 centre, Vector2 radii, float from, float to)
        {
            float a0 = from * Mathf.Deg2Rad, a1 = to * Mathf.Deg2Rad;
            Vector2 q = new Vector2((p.x - centre.x) / radii.x, (p.y - centre.y) / radii.y);
            float along = Mathf.Repeat(Mathf.Atan2(q.y, q.x) - a0, 2f * Mathf.PI);
            float arc = along <= a1 - a0 ? Mathf.Abs(SdEllipse(p, centre, radii)) - 1.75f : float.MaxValue;

            Vector2 end = centre + new Vector2(radii.x * Mathf.Cos(a1), radii.y * Mathf.Sin(a1));
            Vector2 t = new Vector2(-radii.x * Mathf.Sin(a1), radii.y * Mathf.Cos(a1)).normalized;
            Vector2 n = new Vector2(-t.y, t.x);
            float head = SdPolygon(p, new[] { end + t * 8f, end - t * 4f + n * 6.5f, end - t * 4f - n * 6.5f });

            return Haloed(c, Mathf.Min(arc, head));
        }

        // --- A room, in the oblique view the step pictures share --------------------------

        // u runs along the front wall, v into the room; at scale 1 a room is 80 px wide.
        private static readonly Vector2 RoomAlong = new Vector2(80, 0);
        private static readonly Vector2 RoomInto = new Vector2(22, 50);
        private const float RoomDrop = 22f;

        public static Vector2 RoomPoint(Vector2 origin, float scale, float u, float v) =>
            origin + u * (scale * RoomAlong) + v * (scale * RoomInto);

        public static Vector2[] RoomQuad(Vector2 origin, float scale, float u0, float u1, float v0, float v1) =>
            new[]
            {
                RoomPoint(origin, scale, u0, v0), RoomPoint(origin, scale, u1, v0),
                RoomPoint(origin, scale, u1, v1), RoomPoint(origin, scale, u0, v1),
            };

        /// <summary>
        /// A room box: the front and right walls' faces, the front hatched, and the tops of
        /// all four walls as a ring. <paramref name="origin"/> is the front-left corner of
        /// the wall tops. Without the faces the ring read as a flat frame, not as walls.
        /// </summary>
        public static Color RoomWalls(Color c, Vector2 p, Vector2 origin, float scale = 1f)
        {
            Vector2 down = new Vector2(0, -RoomDrop * scale);
            Vector2 a = RoomPoint(origin, scale, 0f, 0f), b = RoomPoint(origin, scale, 1f, 0f);
            Vector2 d = RoomPoint(origin, scale, 1f, 1f);

            c = Hatched(c, p, SdPolygon(p, new[] { a + down, b + down, b, a }), Thin, Purple);

            float side = SdPolygon(p, new[] { b + down, d + down, d, b });
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(side));
            c = Over(c, WithAlpha(Purple, 0.35f), Cov(side));
            c = Over(c, Pink, Cov(Mathf.Abs(side) - Thin * 0.5f));

            // The ring's inner edge in purple, not pink: in pink the two outlines
            // doubled every line drawn along them.
            float outer = SdPolygon(p, RoomQuad(origin, scale, 0f, 1f, 0f, 1f));
            float inner = SdPolygon(p, RoomQuad(origin, scale, 0.08f, 0.92f, 0.12f, 0.88f));
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(Mathf.Max(outer, -inner)));
            c = Over(c, WithAlpha(Purple, 0.45f), Cov(Mathf.Max(outer, -inner)));
            c = Over(c, Purple, Cov(Mathf.Abs(inner) - 0.75f));
            return Over(c, Pink, Cov(Mathf.Abs(outer) - Thin * 0.5f));
        }

        // --- Signed distances (pixels; negative inside) ----------------------------------

        public static float SdSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 pa = p - a, ba = b - a;
            float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Vector2.Dot(ba, ba));
            return (pa - ba * h).magnitude;
        }

        public static float SdCircle(Vector2 p, Vector2 centre, float radius) =>
            (p - centre).magnitude - radius;

        /// <summary>First-order distance to an ellipse — exact enough for a stroke a few
        /// pixels wide, and unlike scaling a circle it keeps that stroke even all round.</summary>
        public static float SdEllipse(Vector2 p, Vector2 centre, Vector2 radii)
        {
            Vector2 q = new Vector2((p.x - centre.x) / radii.x, (p.y - centre.y) / radii.y);
            float k = q.magnitude;
            float g = new Vector2(q.x / radii.x, q.y / radii.y).magnitude;
            return g > 1e-6f ? k * (k - 1f) / g : -Mathf.Min(radii.x, radii.y);
        }

        public static float SdBox(Vector2 p, Vector2 centre, Vector2 half)
        {
            Vector2 d = new Vector2(Mathf.Abs(p.x - centre.x), Mathf.Abs(p.y - centre.y)) - half;
            return new Vector2(Mathf.Max(d.x, 0f), Mathf.Max(d.y, 0f)).magnitude + Mathf.Min(Mathf.Max(d.x, d.y), 0f);
        }

        public static float SdRoundBox(Vector2 p, Vector2 centre, Vector2 half, float radius) =>
            SdBox(p, centre, half - new Vector2(radius, radius)) - radius;

        /// <summary>Exact distance to a closed polygon (Inigo Quilez's formulation).</summary>
        public static float SdPolygon(Vector2 p, Vector2[] v)
        {
            float d = Vector2.Dot(p - v[0], p - v[0]);
            float s = 1f;
            for (int i = 0, j = v.Length - 1; i < v.Length; j = i, i++)
            {
                Vector2 e = v[j] - v[i];
                Vector2 w = p - v[i];
                Vector2 b = w - e * Mathf.Clamp01(Vector2.Dot(w, e) / Vector2.Dot(e, e));
                d = Mathf.Min(d, Vector2.Dot(b, b));

                bool c1 = p.y >= v[i].y, c2 = p.y < v[j].y, c3 = e.x * w.y > e.y * w.x;
                if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) s = -s;
            }
            return s * Mathf.Sqrt(d);
        }

        /// <summary>Diagonal stripes: negative inside a stripe. "Rising" runs like "/".</summary>
        public static float Stripes(Vector2 p, float period, float width, bool rising)
        {
            float s = (rising ? p.x - p.y : p.x + p.y) * 0.70710678f;
            float t = Mathf.Repeat(s, period);
            return Mathf.Abs(t - period * 0.5f) - width * 0.5f;
        }

        // --- Compositing -----------------------------------------------------------------

        public static float Cov(float sd) => Mathf.Clamp01(0.5f - sd);

        public static float Max(float a, float b) => Mathf.Max(a, b);

        /// <summary>Straight-alpha "over": <paramref name="src"/> at coverage
        /// <paramref name="cov"/> on top of <paramref name="dst"/>.</summary>
        public static Color Over(Color dst, Color src, float cov)
        {
            float a = src.a * cov;
            if (a <= 0f) return dst;
            float outA = a + dst.a * (1f - a);
            Color rgb = (src * a + dst * (dst.a * (1f - a))) / outA;
            rgb.a = outA;
            return rgb;
        }

        public static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);

        public static Vector2 V(float x, float y) => new Vector2(x, y);

        public static Color Hex(int rgb) =>
            new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
    }
}
