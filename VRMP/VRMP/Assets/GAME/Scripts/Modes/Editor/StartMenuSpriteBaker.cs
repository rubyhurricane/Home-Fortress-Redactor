// StartMenuSpriteBaker.cs
// Bakes the start menu's sprites into their own file, Assets/GAME/Pallet/palet_UI_START.png:
// an icon per main-menu button, the save card furniture (the "+" of an empty slot, the
// stand-in for a save without a picture, the frame round a picture, the delete cross),
// the page arrows, a keyboard key, the panel's frame and the divider under its title.
// The two badge pills are still baked but no longer shown: an autosave is marked with
// plain small text, and a manual save is not marked at all.
//
// The big shapes are not here: menu buttons and cards use the atlas's own plates
// (palet_UI_ATLAS_2 / _1 / _3 and the tall _5), so the menu matches the hand menu and
// the cards get the orange "selected" frame already traced for _5.
//
// Same kit and look as the other panels (PanelSpriteKit), following the retouched icons:
// no orange strip underneath. Re-bake after a tweak with
// Tools > HomeFortress > Bake Start Menu Sprites; the menu's references survive.

using UnityEditor;
using UnityEngine;
using VRMP.Build.EditorTools;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Modes.EditorTools
{
    public static class StartMenuSpriteBaker
    {
        public const string OutputPath = "Assets/GAME/Pallet/palet_UI_START.png";

        private const int Size = 512;

        [MenuItem("Tools/HomeFortress/Bake Start Menu Sprites")]
        public static void Bake()
        {
            var regions = Regions();
            if (!PanelSpriteKit.Bake(OutputPath, Size, Size, regions)) return;
            Debug.Log($"[StartMenuSpriteBaker] Baked {regions.Length} sprites into {OutputPath}.");
        }

        private static Region[] Regions() => new[]
        {
            new Region { Name = "start_icon_play", Rect = new RectInt(0, 384, 128, 128), Shade = CentredY(IconPlay) },
            new Region { Name = "start_icon_load", Rect = new RectInt(128, 384, 128, 128), Shade = CentredY(IconLoad) },
            new Region { Name = "start_icon_edit", Rect = new RectInt(256, 384, 128, 128), Shade = CentredY(IconEdit) },
            new Region { Name = "start_icon_continue", Rect = new RectInt(384, 384, 128, 128), Shade = CentredY(IconContinue) },
            new Region { Name = "start_icon_exit", Rect = new RectInt(0, 256, 128, 128), Shade = CentredY(IconExit) },
            new Region { Name = "start_new_room", Rect = new RectInt(128, 256, 128, 128), Shade = CentredY(NewRoom) },
            new Region { Name = "start_no_picture", Rect = new RectInt(256, 256, 128, 128), Shade = CentredY(NoPicture) },
            new Region { Name = "start_frame", Rect = new RectInt(384, 256, 128, 128),
                         Border = new Vector4(44, 44, 44, 44), Shade = Frame },
            new Region { Name = "start_arrow_left", Rect = new RectInt(0, 184, 64, 64), Shade = p => PageArrow(p, -1f) },
            new Region { Name = "start_arrow_right", Rect = new RectInt(64, 184, 64, 64), Shade = p => PageArrow(p, +1f) },
            new Region { Name = "start_cross", Rect = new RectInt(128, 184, 64, 64), Shade = Cross },
            new Region { Name = "start_key", Rect = new RectInt(192, 184, 64, 64),
                         Border = new Vector4(20, 20, 20, 20), Shade = Key },
            new Region { Name = "start_picture_frame", Rect = new RectInt(256, 184, 64, 64),
                         Border = new Vector4(16, 16, 16, 16), Shade = PictureFrame },
            new Region { Name = "start_badge_auto", Rect = new RectInt(320, 200, 96, 32),
                         Border = new Vector4(16, 0, 16, 0), Shade = p => Badge(p, Purple) },
            new Region { Name = "start_badge_manual", Rect = new RectInt(416, 200, 96, 32),
                         Border = new Vector4(16, 0, 16, 0), Shade = p => Badge(p, Orange) },
            new Region { Name = "start_divider", Rect = new RectInt(8, 136, 384, 32),
                         Border = new Vector4(62, 0, 62, 0), Shade = Divider },
        };

        // --- Shared shapes ---------------------------------------------------------------

        private static Vector2[] Rect(float x0, float y0, float x1, float y1) =>
            new[] { V(x0, y0), V(x1, y0), V(x1, y1), V(x0, y1) };

        // A save card in miniature: a tall plate with a picture window and a name line.
        private static Color MiniCard(Color c, Vector2 p, Vector2 min, Vector2 size, bool front)
        {
            var plate = Rect(min.x, min.y, min.x + size.x, min.y + size.y);
            if (!front)
            {
                float d = SdPolygon(p, plate);
                c = Over(c, WithAlpha(Navy, 0.9f), Cov(d));
                return Over(c, Pink, Cov(Mathf.Abs(d) - Thin * 0.5f));
            }

            c = HatchedShape(c, p, plate, Thin);

            float window = SdPolygon(p, Rect(min.x + 7, min.y + size.y * 0.42f, min.x + size.x - 7, min.y + size.y - 7));
            c = Over(c, WithAlpha(Navy, 0.95f), Cov(window));
            c = Over(c, Pink, Cov(Mathf.Abs(window) - 1.25f));

            float line = SdSegment(p, V(min.x + 9, min.y + size.y * 0.26f), V(min.x + size.x - 14, min.y + size.y * 0.26f)) - 2f;
            return Haloed(c, line);
        }

        // A door: a hatched leaf in a pink frame.
        private static Color Door(Color c, Vector2 p, float x0, float x1)
        {
            c = HatchedShape(c, p, Rect(x0, 22, x1, 104), Thin);
            float knob = SdCircle(p, V(x1 - 8, 62), 3.5f);
            return Haloed(c, knob);
        }

        private static float Plus(Vector2 p, Vector2 at, float arm, float half) =>
            Mathf.Min(SdBox(p, at, V(arm, half)), SdBox(p, at, V(half, arm)));

        // --- Main menu icons (128 x 128, y up) -------------------------------------------

        // Почати гру: the play triangle.
        private static Color IconPlay(Vector2 p) =>
            HatchedShape(Clear, p, new[] { V(36, 22), V(104, 64), V(36, 106) }, Outline);

        // Завантажити: a stack of save cards.
        private static Color IconLoad(Vector2 p)
        {
            var c = MiniCard(Clear, p, V(52, 38), V(50, 70), front: false);
            c = MiniCard(c, p, V(40, 30), V(50, 70), front: false);
            return MiniCard(c, p, V(28, 22), V(50, 70), front: true);
        }

        // Нова кімната: a room with a plus.
        private static Color IconEdit(Vector2 p)
        {
            var c = RoomWalls(Clear, p, V(12, 40), 0.9f);
            return Haloed(c, Plus(p, V(100, 96), 15f, 3.5f));
        }

        // Продовжити: an arrow going in through a door.
        private static Color IconContinue(Vector2 p)
        {
            var c = Door(Clear, p, 66, 104);
            return Arrow(c, p, V(16, 62), V(80, 62), 12f);
        }

        // Вихід: an arrow coming out of a door.
        private static Color IconExit(Vector2 p)
        {
            var c = Door(Clear, p, 22, 60);
            return Arrow(c, p, V(48, 62), V(112, 62), 12f);
        }

        // --- Card furniture --------------------------------------------------------------

        // The empty slot: a dashed outline with a plus — a room not made yet.
        private static Color NewRoom(Vector2 p)
        {
            var c = Clear;
            var r = Rect(24, 24, 104, 104);
            for (int i = 0; i < 4; i++) c = Dashed(c, p, r[i], r[(i + 1) % 4], 2.5f, 7f);
            return Haloed(c, Plus(p, V(64, 64), 22f, 4f));
        }

        // A saved room without a picture (one copied from before slots existed).
        private static Color NoPicture(Vector2 p)
        {
            var c = RoomWalls(Clear, p, V(16, 46), 1f);
            return WithAlpha(c, c.a * 0.55f);
        }

        // 9-sliced round the whole panel: a pink rule with hatched orange corners.
        private static Color Frame(Vector2 p)
        {
            float d = SdRoundBox(p, V(64, 64), V(58, 58), 22f);
            var c = Over(Clear, Pink, Cov(Mathf.Abs(d) - 1.25f));

            // Hatched wedges in two opposite corners, kept to a band just inside the rule.
            float corners = Mathf.Min(SdPolygon(p, new[] { V(8, 92), V(30, 92), V(42, 120), V(20, 120) }),
                                      SdPolygon(p, new[] { V(86, 8), V(108, 8), V(120, 36), V(98, 36) }));
            corners = Mathf.Max(corners, d - 1f);
            return Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), Mathf.Max(corners, -d - 14f))));
        }

        // 64 x 64: ◀ / ▶ in the step badge's circle.
        private static Color PageArrow(Vector2 p, float dir)
        {
            float d = SdCircle(p, V(32, 32), 27f);
            var c = Over(Clear, WithAlpha(Navy, 0.95f), Cov(d));
            c = Over(c, Pink, Cov(Mathf.Abs(d) - 1.5f));

            Vector2 tip = V(32 + 9f * dir, 32), top = V(32 - 6f * dir, 46), bottom = V(32 - 6f * dir, 18);
            float chevron = Mathf.Min(SdSegment(p, top, tip), SdSegment(p, tip, bottom)) - 3f;
            return Over(c, Pink, Cov(chevron));
        }

        // 64 x 64: delete, a cross in a smaller circle.
        private static Color Cross(Vector2 p)
        {
            float d = SdCircle(p, V(32, 32), 20f);
            var c = Over(Clear, WithAlpha(Navy, 0.95f), Cov(d));
            c = Over(c, Pink, Cov(Mathf.Abs(d) - 1.25f));
            float x = Mathf.Min(SdSegment(p, V(25, 25), V(39, 39)), SdSegment(p, V(25, 39), V(39, 25))) - 2f;
            return Over(c, Pink, Cov(x));
        }

        // 64 x 64, 9-sliced: a keyboard key.
        private static Color Key(Vector2 p)
        {
            float d = SdRoundBox(p, V(32, 32), V(29, 29), 12f);
            var c = Over(Clear, WithAlpha(Navy, 0.85f), Cov(d));
            c = Over(c, WithAlpha(Purple, 0.25f), Cov(d));
            return Over(c, Purple, Cov(Mathf.Abs(d) - 1f));
        }

        // 64 x 64, 9-sliced: the thin pink rule round a card's picture.
        private static Color PictureFrame(Vector2 p) =>
            Over(Clear, Pink, Cov(Mathf.Abs(SdRoundBox(p, V(32, 32), V(30, 30), 8f)) - 1f));

        // 96 x 32, 9-sliced horizontally: the AUTO / MANUAL pill.
        private static Color Badge(Vector2 p, Color fill)
        {
            float d = SdRoundBox(p, V(48, 16), V(45, 13), 13f);
            var c = Over(Clear, fill, Cov(d));
            return Over(c, Pink, Cov(Mathf.Abs(d) - 1.25f));
        }

        // --- Divider (384 x 32, 9-sliced horizontally) -----------------------------------

        // The other panels' divider, with a small save card at each end of the rule.
        private static Color Divider(Vector2 p)
        {
            var c = Clear;

            c = Over(c, Purple, Cov(SdSegment(p, V(60, 16), V(324, 16)) - 1.5f));

            float Card(float x) => Mathf.Min(Mathf.Abs(SdBox(p, V(x, 16), V(6, 9))) - 1.25f,
                                             SdSegment(p, V(x - 3, 11), V(x + 3, 11)) - 1f);
            c = Over(c, Pink, Cov(Mathf.Min(Card(48), Card(336))));

            var left = new[] { V(4, 9), V(30, 9), V(36, 23), V(10, 23) };
            var right = new[] { V(348, 9), V(374, 9), V(380, 23), V(354, 23) };
            float ends = Mathf.Min(SdPolygon(p, left), SdPolygon(p, right));
            return Over(c, Orange, Cov(Max(Stripes(p, 6f, 2.5f, rising: true), ends)));
        }
    }
}
