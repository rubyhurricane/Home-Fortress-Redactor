// StartMenuBuilder.cs
// Builds the start menu prefab, Assets/GAME/prefabs/Player/[ Start Menu ].prefab, from
// code: the panel, its three pages (main buttons, save cards, naming keyboard), one card
// template and one key template, all wired to StartMenuController and its helpers.
//
// Written as a builder rather than assembled by hand so the layout can be changed in one
// place and rebuilt. Once the prefab has been touched up in the Editor, rebuilding it
// throws those edits away — the menu item asks before overwriting.
//
// Sprites: the atlas's own plates for buttons (palet_UI_ATLAS_2, _1 for Вихід, _3 for a
// greyed button) and cards (the tall _5, which already has a traced selected frame),
// everything else from palet_UI_START.png (StartMenuSpriteBaker).
//
// The menu lives on the left-hand menu, as a canvas beside MEIN under
// [ Hend menu ] Left/ROTATION_PIVOT/pivot (a nested instance of this prefab). Its scale makes
// its 900 px height as tall as MEIN's 800 px panel, so the two read as one menu.
//
// Run via menu: Tools > HomeFortress > Build Start Menu Prefab.

using System;
using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VRMP.Build;
using VRMP.Build.EditorTools;
using VRMP.Build.Save;

namespace VRMP.Modes.EditorTools
{
    public static class StartMenuBuilder
    {
        public const string PrefabPath = "Assets/GAME/prefabs/Player/[ Start Menu ].prefab";

        private const string AtlasPath = "Assets/GAME/Pallet/palet_UI_ATLAS.png";
        private const string PanelPath = "Assets/GAME/Pallet/palet_panel.png";
        private const string FontGuid = "8f586378b4e144a9851e7b34d9b748ee"; // LiberationSans SDF

        private static readonly Vector2 CanvasSize = new(1400, 900);

        // MEIN is 800 px at 0.0002 per pixel; this canvas's 900 px get the same height.
        public const float HandScale = 0.0002f * 800f / 900f;

        private static readonly Color White = PanelSpriteKit.Hex(0xF9F9F9);
        private static readonly Color Pink = PanelSpriteKit.Pink;
        private static readonly Color Navy = PanelSpriteKit.Navy;

        private static Dictionary<string, Sprite> _sprites;
        private static TMP_FontAsset _font;

        [MenuItem("Tools/HomeFortress/Build Start Menu Prefab")]
        public static void BuildMenu() => Build(askBeforeOverwrite: true);

        public static bool Build(bool askBeforeOverwrite)
        {
            if (askBeforeOverwrite && AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null &&
                !EditorUtility.DisplayDialog("Build Start Menu Prefab",
                    $"{PrefabPath} exists. Rebuilding replaces it, including any edits made to it " +
                    "in the Editor. Rebuild?", "Rebuild", "Keep"))
                return false;

            LoadAssets();

            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = BuildRoot();
                SceneManager.MoveGameObjectToScene(root, scene);
                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath, out bool ok);
                UnityEngine.Object.DestroyImmediate(root);
                if (ok) Debug.Log($"[StartMenuBuilder] Built {PrefabPath}.");
                return ok;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        /// <summary>
        /// The «Правша | Лівша» switch in the main page's bottom-left corner: two plates,
        /// the current one framed. Public so it can be added to an existing prefab in place.
        /// </summary>
        public static GameObject AddHandedness(RectTransform mainPage)
        {
            if (_sprites == null) LoadAssets();

            var root = Corner(Node("Handedness", mainPage), 0, 0, 226, 112, 340, 130);
            Text(Top(Node("Caption", root), 0, -16, 340, 30), "Провідна рука", 22, Pink);

            HandButton(root, "Button Right-handed", "Правша", -84, leftHanded: false);
            HandButton(root, "Button Left-handed", "Лівша", 84, leftHanded: true);

            SelectedOutlineSetup.Setup(root.gameObject, undo: false);
            return root.gameObject;
        }

        /// <summary>
        /// The «Ручні | Автосейви» switch in the load page's bottom-right corner, across from
        /// «Назад»: two plates, the listed kind framed. Public so it can be added to an
        /// existing prefab in place (AddSaveKindToggleToPrefab).
        /// </summary>
        public static GameObject AddSaveKindToggle(RectTransform slotsPage, SaveSlotPage page)
        {
            if (_sprites == null) LoadAssets();

            // Mirrors «Назад»: its outer edge sits as far from the panel's right side as
            // Назад's does from the left.
            var root = Corner(Node(SaveKindToggleName, slotsPage), 1, 0, -226, 112, 380, 76);
            KindButton(root, page, "Button Manual", "Ручні", -95, SaveKind.Manual);
            KindButton(root, page, "Button Autosave", "Автосейви", 95, SaveKind.Auto);

            SelectedOutlineSetup.Setup(root.gameObject, undo: false);
            return root.gameObject;
        }

        private const string SaveKindToggleName = "Save Kind";

        private static void KindButton(RectTransform parent, SaveSlotPage page, string name, string label, float x,
                                       SaveKind kind)
        {
            var rt = Corner(Node(name, parent), 0.5f, 0.5f, x, 0, 182, 68);
            var button = PlateButton(rt, label, "palet_UI_ATLAS_2");
            button.GetComponentInChildren<TMP_Text>().fontSize = 26;
            var kindButton = rt.gameObject.AddComponent<SaveKindButton>();
            var so = new SerializedObject(kindButton);
            so.FindProperty("_kind").intValue = (int)kind;
            so.FindProperty("_page").objectReferenceValue = page;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>
        /// Puts the «Ручні | Автосейви» switch into the existing prefab without rebuilding it
        /// — a rebuild regenerates every fileID and drops edits made in the Editor.
        /// Idempotent: an existing switch is replaced.
        /// </summary>
        [MenuItem("Tools/HomeFortress/Add Save Kind Toggle")]
        public static void AddSaveKindToggleToPrefab()
        {
            LoadAssets();

            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                var page = root.GetComponentInChildren<SaveSlotPage>(true);
                if (page == null)
                {
                    Debug.LogError($"[StartMenuBuilder] No SaveSlotPage in {PrefabPath}.");
                    return;
                }

                var slotsPage = (RectTransform)page.transform;
                var old = slotsPage.Find(SaveKindToggleName);
                if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);

                AddSaveKindToggle(slotsPage, page);

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath, out bool ok);
                if (ok) Debug.Log($"[StartMenuBuilder] Save kind toggle added to {PrefabPath}.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static void HandButton(RectTransform parent, string name, string label, float x, bool leftHanded)
        {
            var rt = Corner(Node(name, parent), 0.5f, 0f, x, 38, 160, 68);
            var button = PlateButton(rt, label, "palet_UI_ATLAS_2");
            button.GetComponentInChildren<TMP_Text>().fontSize = 26;
            var hand = rt.gameObject.AddComponent<ButtonHandedness>();
            var so = new SerializedObject(hand);
            so.FindProperty("_leftHanded").boolValue = leftHanded;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void LoadAssets()
        {
            _sprites = new Dictionary<string, Sprite>();
            foreach (string path in new[] { AtlasPath, PanelPath, StartMenuSpriteBaker.OutputPath })
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (o is Sprite s) _sprites[s.name] = s;

            _font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(AssetDatabase.GUIDToAssetPath(FontGuid));
            if (_font == null) throw new InvalidOperationException("LiberationSans SDF not found.");
        }

        private static Sprite S(string name) =>
            _sprites.TryGetValue(name, out var s) ? s
                : throw new InvalidOperationException($"Sprite '{name}' not found — bake palet_UI_START.png first.");

        // --- The menu ------------------------------------------------------------------

        private static GameObject BuildRoot()
        {
            var root = new GameObject("[ Start Menu ]", typeof(RectTransform), typeof(Canvas),
                                      typeof(CanvasScaler), typeof(GraphicRaycaster));
            var rt = (RectTransform)root.transform;
            rt.sizeDelta = CanvasSize;
            rt.localScale = Vector3.one * HandScale;

            root.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 1f;
            scaler.referencePixelsPerUnit = 100f;

            var controller = root.AddComponent<StartMenuController>();

            var panel = Stretch(Node("Panel", root.transform));
            Img(Stretch(Node("Background", panel.transform)).gameObject, S("palet_panel"), sliced: false, raycast: true);
            Img(Stretch(Node("Frame", panel.transform), 6, 6, 6, 6).gameObject, S("start_frame"), sliced: true);

            Text(Top(Node("Title", panel.transform), 0, -62, 1200, 70), "HOME FORTRESS", 52, Pink,
                 FontStyles.Bold).characterSpacing = 8;
            var roomLabel = Text(Top(Node("Room", panel.transform), 0, -114, 1200, 40),
                                 "Відкрий збережену кімнату або створи нову", 26, White);
            Img(Top(Node("Divider", panel.transform), 0, -150, 820, 26).gameObject, S("start_divider"), sliced: true);
            var status = Text(Bottom(Node("Status", panel.transform), 0, 44, 1200, 40), "", 24, Pink, FontStyles.Italic);

            // Main page.
            var main = Stretch(Node("Main Page", panel.transform));
            var column = Top(Node("Buttons", main.transform), 0, -196, 580, 560, pivotY: 1f);
            var vlg = column.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 16;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = false;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var play = MenuButton(column, "Button Play", "Почати гру", "start_icon_play", greyable: true);
            var load = MenuButton(column, "Button Load", "Завантажити", "start_icon_load");
            var newRoom = MenuButton(column, "Button New Room", "Нова кімната", "start_icon_edit");
            var cont = MenuButton(column, "Button Continue", "Продовжити", "start_icon_continue", greyable: true);
            // childControlHeight is off, so the gap's own height is what the layout uses.
            var gap = Node("Gap", column);
            gap.sizeDelta = new Vector2(0, 6);
            gap.gameObject.AddComponent<LayoutElement>().preferredHeight = 6;
            var quit = MenuButton(column, "Button Quit", "Вихід", "start_icon_exit", plate: "palet_UI_ATLAS_1");

            AddHandedness(main);

            // Save cards page.
            var slotsPage = Stretch(Node("Slots Page", panel.transform));
            var slots = slotsPage.gameObject.AddComponent<SaveSlotPage>();

            var grid = Top(Node("Grid", slotsPage.transform), 0, -180, 1296, 520, pivotY: 1f);
            var glg = grid.gameObject.AddComponent<GridLayoutGroup>();
            glg.cellSize = new Vector2(200, 250);
            glg.spacing = new Vector2(19, 20);
            glg.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            glg.constraintCount = 6;
            glg.childAlignment = TextAnchor.UpperCenter;

            var card = Card(grid);

            var previous = IconButton(Bottom(Node("Previous", slotsPage.transform), -120, 112, 76, 76), "start_arrow_left");
            var pageLabel = Text(Bottom(Node("Page", slotsPage.transform), 0, 112, 160, 50), "1 / 10", 30, Pink, FontStyles.Bold);
            var next = IconButton(Bottom(Node("Next", slotsPage.transform), 120, 112, 76, 76), "start_arrow_right");

            var back = PlateButton(Corner(Node("Button Back", slotsPage.transform), 0, 0, 160, 112, 250, 76),
                                   "Назад", "palet_UI_ATLAS_2");
            AddSaveKindToggle(slotsPage, slots);

            Wire(slots, ("_template", card), ("_grid", grid), ("_previous", previous), ("_next", next),
                 ("_pageLabel", pageLabel));

            // Naming page.
            var namePage = Stretch(Node("Name Page", panel.transform));
            var prompt = Text(Top(Node("Prompt", namePage.transform), 0, -205, 1000, 50), "Як назвемо кімнату?", 32, White);
            var field = Top(Node("Field", namePage.transform), 0, -282, 780, 86);
            Img(field.gameObject, S("start_key"), sliced: true);
            var fieldText = Text(Stretch(Node("Text", field.transform), 28, 0, 28, 0), "", 40, White,
                                 FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
            var keyboard = Keyboard(namePage, fieldText);

            namePage.gameObject.SetActive(false);
            slotsPage.gameObject.SetActive(false);

            // Hidden by default: StartMenuController shows it in Pause anyway, and in Prefab
            // Mode a visible panel covers MEIN. Never hide the ROOT instead — the controller
            // on it has to wake to listen for the mode, or the menu never appears.
            panel.gameObject.SetActive(false);

            Wire(controller, ("_panel", panel.gameObject), ("_mainPage", main.gameObject),
                 ("_slotsPage", slotsPage.gameObject), ("_namePage", namePage.gameObject),
                 ("_play", play), ("_load", load), ("_newRoom", newRoom), ("_continue", cont), ("_quit", quit),
                 ("_slots", slots), ("_keyboard", keyboard), ("_slotsBack", back), ("_namePrompt", prompt),
                 ("_roomLabel", roomLabel), ("_status", status));

            return root;
        }

        // A tall card: picture, name, date, an АВТОСЕЙВ mark in the autosave list; "+" when
        // empty; a cross. SaveSlotCard adds the CanvasGroup that dims a room without a save
        // of the listed kind.
        private static SaveSlotCard Card(RectTransform grid)
        {
            var go = Node("Card Template", grid).gameObject;
            var image = Img(go, S("palet_UI_ATLAS_5"), sliced: true, raycast: true);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            go.AddComponent<UIButtonHighlight>();
            var card = go.AddComponent<SaveSlotCard>();

            var saved = Stretch(Node("Saved", go.transform));
            var frame = Top(Node("Picture Frame", saved.transform), 0, -14, 176, 110, pivotY: 1f);
            Img(frame.gameObject, S("start_picture_frame"), sliced: true);
            var picture = Stretch(Node("Picture", frame.transform), 3, 3, 3, 3).gameObject.AddComponent<RawImage>();
            picture.raycastTarget = false;
            var noPicture = Centre(Node("No Picture", frame.transform), 0, 0, 84, 84);
            Img(noPicture.gameObject, S("start_no_picture"), sliced: false);

            var name = Text(Top(Node("Name", saved.transform), 0, -134, 182, 30, pivotY: 1f), "Кімната", 21,
                            White, FontStyles.Bold);
            name.overflowMode = TextOverflowModes.Ellipsis;
            var date = Text(Top(Node("Date", saved.transform), 0, -166, 182, 24, pivotY: 1f), "01.01.2026  12:00",
                            16, Pink);
            date.alpha = 0.85f;

            // Just a small word in the corner, no plate: only autosaves are marked at all.
            var autoMark = Corner(Node("Autosave Mark", saved.transform), 1, 0, -12, 10, 140, 20);
            autoMark.pivot = new Vector2(1f, 0f);
            Text(autoMark, "АВТОСЕЙВ", 12, Pink, FontStyles.Bold, TextAlignmentOptions.BottomRight).alpha = 0.85f;

            var empty = Stretch(Node("Empty", go.transform));
            var plus = Img(Centre(Node("Plus", empty.transform), 0, 22, 110, 110).gameObject, S("start_new_room"),
                           sliced: false);
            plus.color = new Color(1f, 1f, 1f, 0.85f);
            Text(Centre(Node("Label", empty.transform), 0, -62, 182, 30), "Нова кімната", 19, Pink);
            empty.gameObject.SetActive(false);

            // Over the picture until the second tap. Drawn under the cross, which stays live.
            var confirm = Top(Node("Confirm", go.transform), 0, -14, 176, 110, pivotY: 1f);
            var confirmBack = Img(confirm.gameObject, S("start_key"), sliced: true);
            confirmBack.color = new Color(Navy.r, Navy.g, Navy.b, 0.92f);
            Text(Stretch(Node("Text", confirm.transform), 8, 8, 8, 8), "Видалити?\n<size=15>хрестик ще раз</size>",
                 20, Pink, FontStyles.Bold);
            confirm.gameObject.SetActive(false);

            // 5 units towards the viewer: the hand ray takes the nearest button, and on the
            // card's own plane the card and the cross would tie.
            var deleteRt = Corner(Node("Delete", go.transform), 1, 1, -16, -16, 46, 46);
            deleteRt.anchoredPosition3D = new Vector3(-16, -16, -5);
            var delete = IconButton(deleteRt, "start_cross");

            Wire(card, ("_button", button), ("_saved", saved.gameObject), ("_picture", picture),
                 ("_noPicture", noPicture.gameObject), ("_name", name), ("_date", date), ("_autoMark", autoMark.gameObject),
                 ("_empty", empty.gameObject), ("_delete", delete),
                 ("_confirm", confirm.gameObject));

            SelectedOutlineSetup.Setup(go, undo: false);

            // The page makes twelve copies; the template itself stays out of the grid.
            go.SetActive(false);
            return card;
        }

        private static VirtualKeyboard Keyboard(RectTransform page, TMP_Text field)
        {
            var root = Top(Node("Keyboard", page.transform), 0, -350, 1200, 410, pivotY: 1f);
            var vlg = root.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 10;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = false;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var rows = new RectTransform[4];
            for (int i = 0; i < rows.Length; i++) rows[i] = Row(root, $"Row {i + 1}");
            var special = Row(root, "Row Special");

            var template = Key(root, "Key Template", "а", 84);
            template.gameObject.SetActive(false);

            var shift = Key(special, "Key Shift", "▲", 130);
            var language = Key(special, "Key Language", "ENG", 130);
            var space = Key(special, "Key Space", "пробіл", 380);
            var backspace = Key(special, "Key Backspace", "Стерти", 150);
            var cancel = Key(special, "Key Cancel", "Скасувати", 190);
            var ok = PlateButton(Node("Key OK", special), "Готово", "palet_UI_ATLAS_2");
            ((RectTransform)ok.transform).sizeDelta = new Vector2(190, 72);

            var keyboard = root.gameObject.AddComponent<VirtualKeyboard>();
            Wire(keyboard, ("_keyTemplate", template), ("_shift", shift), ("_language", language),
                 ("_space", space), ("_backspace", backspace), ("_ok", ok), ("_cancel", cancel), ("_field", field));

            var so = new SerializedObject(keyboard);
            var array = so.FindProperty("_rows");
            array.arraySize = rows.Length;
            for (int i = 0; i < rows.Length; i++) array.GetArrayElementAtIndex(i).objectReferenceValue = rows[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            return keyboard;
        }

        private static RectTransform Row(RectTransform parent, string name)
        {
            var row = Node(name, parent);
            row.sizeDelta = new Vector2(0, 72);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = false;
            hlg.childControlHeight = false;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = 72;
            return row;
        }

        private static Button Key(RectTransform parent, string name, string label, float width)
        {
            var rt = Node(name, parent);
            rt.sizeDelta = new Vector2(width, 72);
            var image = Img(rt.gameObject, S("start_key"), sliced: true, raycast: true);
            var button = rt.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            rt.gameObject.AddComponent<UIButtonHighlight>();
            Text(Stretch(Node("Label", rt)), label, label.Length > 1 ? 26 : 32, White);
            return button;
        }

        // --- Buttons -------------------------------------------------------------------

        // A main-menu row: atlas plate, icon on the left, label. Greyable ones swap to the
        // grey plate while not interactable (ButtonInteractableSpriteSwap).
        private static Button MenuButton(RectTransform parent, string name, string label, string icon,
                                         bool greyable = false, string plate = "palet_UI_ATLAS_2")
        {
            var rt = Node(name, parent);
            rt.sizeDelta = new Vector2(0, 88);
            rt.gameObject.AddComponent<LayoutElement>().preferredHeight = 88;

            var button = PlateButton(rt, null, plate);

            Img(Corner(Node("Icon", rt), 0, 0.5f, 60, 0, 66, 66).gameObject, S(icon), sliced: false);
            Text(Stretch(Node("Label", rt), 116, 0, 24, 0), label, 34, White, FontStyles.Bold,
                 TextAlignmentOptions.MidlineLeft);

            if (greyable)
            {
                var swap = rt.gameObject.AddComponent<ButtonInteractableSpriteSwap>();
                Wire(swap, ("_enabledSprite", S(plate)), ("_disabledSprite", S("palet_UI_ATLAS_3")));
            }

            return button;
        }

        private static Button PlateButton(RectTransform rt, string label, string plate)
        {
            var image = Img(rt.gameObject, S(plate), sliced: true, raycast: true);
            image.pixelsPerUnitMultiplier = 1.5f;
            var button = rt.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            rt.gameObject.AddComponent<UIButtonHighlight>();
            if (label != null) Text(Stretch(Node("Label", rt)), label, 30, White, FontStyles.Bold);
            return button;
        }

        private static Button IconButton(RectTransform rt, string sprite)
        {
            var image = Img(rt.gameObject, S(sprite), sliced: false, raycast: true);
            var button = rt.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            rt.gameObject.AddComponent<UIButtonHighlight>();
            return button;
        }

        // --- Small builders ------------------------------------------------------------

        private static RectTransform Node(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }

        private static RectTransform Stretch(RectTransform rt, float left = 0, float bottom = 0,
                                             float right = 0, float top = 0)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
            return rt;
        }

        private static RectTransform Corner(RectTransform rt, float ax, float ay, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(ax, ay);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        private static RectTransform Top(RectTransform rt, float x, float y, float w, float h, float pivotY = 0.5f)
        {
            Corner(rt, 0.5f, 1f, x, y, w, h);
            rt.pivot = new Vector2(0.5f, pivotY);
            return rt;
        }

        private static RectTransform Bottom(RectTransform rt, float x, float y, float w, float h, float pivotY = 0.5f)
        {
            Corner(rt, 0.5f, 0f, x, y, w, h);
            rt.pivot = new Vector2(0.5f, pivotY);
            return rt;
        }

        private static RectTransform Centre(RectTransform rt, float x, float y, float w, float h) =>
            Corner(rt, 0.5f, 0.5f, x, y, w, h);

        private static Image Img(GameObject go, Sprite sprite, bool sliced, bool raycast = false)
        {
            if (go.GetComponent<CanvasRenderer>() == null) go.AddComponent<CanvasRenderer>();
            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.type = sliced ? Image.Type.Sliced : Image.Type.Simple;
            image.preserveAspect = !sliced && sprite != null && sprite.border == Vector4.zero &&
                                   sprite.name.StartsWith("start_");
            image.raycastTarget = raycast;
            return image;
        }

        private static TextMeshProUGUI Text(RectTransform rt, string text, float size, Color color,
                                            FontStyles style = FontStyles.Normal,
                                            TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = _font;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.color = color;
            tmp.fontStyle = style;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.richText = true;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static void Wire(UnityEngine.Object target, params (string field, UnityEngine.Object value)[] refs)
        {
            var so = new SerializedObject(target);
            foreach (var (field, value) in refs)
            {
                var prop = so.FindProperty(field);
                if (prop == null) throw new InvalidOperationException($"{target.GetType().Name} has no field {field}.");
                prop.objectReferenceValue = value;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
