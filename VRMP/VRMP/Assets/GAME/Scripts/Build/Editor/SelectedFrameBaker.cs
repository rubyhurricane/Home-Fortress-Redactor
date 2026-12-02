// SelectedFrameBaker.cs
// Bakes the orange "selected" frames into Assets/GAME/Pallet/palet_UI_SELECTED.png: one
// frame per button background in palet_UI_ATLAS.png, named selected_<background>.
//
// TRACED, NOT DRAWN. Each frame is the outline of its background's own alpha — the
// hand-painted rounded rectangles in the atlas — so it hugs the exact corner the artist
// drew instead of approximating it with a generic rounded box. A frame is the background
// rect plus Pad on every side, with the background's 9-slice borders plus Pad, so a
// frame sliced at the button's own pixels-per-unit multiplier and stretched Pad outside
// the button (SelectedOutlineSetup does both) lines up with it at every size.
//
// The ring: solid palette orange Ring px wide outside the edge, reaching Overlap px under
// it so no seam shows against the background's antialiased rim, then a soft glow — at arm's
// length in a headset a hard thin line alone is easy to miss.
//
// Re-bake after the atlas changes: Tools > HomeFortress > Bake Selected Frames. The
// frames' sprite IDs are kept, so buttons already wearing them keep their references.

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Build.EditorTools
{
    public static class SelectedFrameBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_SELECTED.png";
        private const string SourcePath = "Assets/GAME/Pallet/palet_UI_ATLAS.png";

        private const int Size = 512;

        /// <summary>Room round each background for the frame, in atlas pixels.</summary>
        public const int Pad = 12;

        private const float Ring = 6f;      // solid outline outside the edge
        private const float Overlap = 1.5f; // and under it
        private const float Glow = 5f;      // soft fall-off beyond the ring
        private const float GlowAlpha = 0.4f;

        // The atlas's button backgrounds: the wide ones (1-3) and the tall tile (5).
        private static readonly string[] Sources =
            { "palet_UI_ATLAS_1", "palet_UI_ATLAS_2", "palet_UI_ATLAS_3", "palet_UI_ATLAS_5" };

        /// <summary>The frame sprite's name for a button background sprite.</summary>
        public static string FrameName(string background) => "selected_" + background;

        [MenuItem("Tools/HomeFortress/Bake Selected Frames")]
        public static void Bake()
        {
            var regions = Regions();
            if (regions == null) return;
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[SelectedFrameBaker] Baked {regions.Length} frames into {OutputPath}.");
        }

        private static Region[] Regions()
        {
            var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            atlas.LoadImage(File.ReadAllBytes(SourcePath));   // the importer copy is not readable
            Color32[] px = atlas.GetPixels32();
            int aw = atlas.width;
            Object.DestroyImmediate(atlas);

            var sprites = new Dictionary<string, Sprite>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(SourcePath))
                if (o is Sprite s) sprites[s.name] = s;

            var regions = new List<Region>();
            int x = 0, y = 0, rowHeight = 0;

            foreach (string name in Sources)
            {
                if (!sprites.TryGetValue(name, out var sprite))
                {
                    Debug.LogError($"[SelectedFrameBaker] {SourcePath} has no sprite '{name}'.");
                    return null;
                }

                var r = sprite.rect;
                int w = (int)r.width, h = (int)r.height;
                int fw = w + Pad * 2, fh = h + Pad * 2;

                // Shelf packing, left to right, bottom to top.
                if (x + fw > Size) { x = 0; y += rowHeight + 4; rowHeight = 0; }
                if (y + fh > Size)
                {
                    Debug.LogError("[SelectedFrameBaker] The frames no longer fit in " +
                                   $"{Size}x{Size}; raise Size.");
                    return null;
                }

                var colours = Trace(px, aw, (int)r.x, (int)r.y, w, h);
                Vector4 b = sprite.border;
                regions.Add(new Region
                {
                    Name = FrameName(name),
                    Rect = new RectInt(x, y, fw, fh),
                    Border = new Vector4(b.x + Pad, b.y + Pad, b.z + Pad, b.w + Pad),
                    Shade = p => colours[(int)p.y * fw + (int)p.x],
                });

                x += fw + 4;
                rowHeight = Mathf.Max(rowHeight, fh);
            }

            return regions.ToArray();
        }

        /// <summary>
        /// The frame for one background: its alpha edge found by brute-force distance —
        /// a few hundred pixels across at most, baked once — then shaded as ring + glow.
        /// </summary>
        private static Color[] Trace(Color32[] px, int atlasWidth, int sx, int sy, int w, int h)
        {
            int fw = w + Pad * 2, fh = h + Pad * 2;

            bool Inside(int fx, int fy)
            {
                int ax = fx - Pad, ay = fy - Pad;
                if (ax < 0 || ay < 0 || ax >= w || ay >= h) return false;
                return px[(sy + ay) * atlasWidth + sx + ax].a >= 128;
            }

            var mask = new bool[fw * fh];
            for (int fy = 0; fy < fh; fy++)
            for (int fx = 0; fx < fw; fx++)
                mask[fy * fw + fx] = Inside(fx, fy);

            int reach = Pad + 1;
            var colours = new Color[fw * fh];

            for (int fy = 0; fy < fh; fy++)
            for (int fx = 0; fx < fw; fx++)
            {
                bool inside = mask[fy * fw + fx];

                // Distance to the nearest pixel on the other side of the edge, centre to
                // centre; the edge itself lies half a pixel short of that.
                float best = float.MaxValue;
                int r = inside ? Mathf.CeilToInt(Overlap) + 2 : reach;
                for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    // Beyond the frame's own rect is outside the background too — counting
                    // it as "other" drew a ring round the sprite's border.
                    int nx = fx + dx, ny = fy + dy;
                    bool neighbourInside = nx >= 0 && ny >= 0 && nx < fw && ny < fh && mask[ny * fw + nx];
                    if (neighbourInside == inside) continue;
                    best = Mathf.Min(best, dx * dx + dy * dy);
                }

                float d = best == float.MaxValue ? r + 1 : Mathf.Sqrt(best) - 0.5f;
                float sd = inside ? -d : d;   // positive outside the background

                float ring = Cov(Mathf.Max(sd - Ring, -Overlap - sd));
                float glow = sd > Ring ? GlowAlpha * (1f - Mathf.Clamp01((sd - Ring) / Glow)) : 0f;
                colours[fy * fw + fx] = WithAlpha(Orange, Mathf.Max(ring, glow));
            }

            return colours;
        }
    }
}
