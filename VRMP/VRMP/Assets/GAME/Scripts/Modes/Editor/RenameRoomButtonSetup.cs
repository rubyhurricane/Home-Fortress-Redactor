// RenameRoomButtonSetup.cs
// Puts the pencil (RenameRoomButton) left of the open room's name on the hand menu:
// [ Hend menu ] Left/…/[ main ] Buttons/Button Rename Room, beside Room Name. The label
// moves right and narrows to make room.
//
// From code, not by hand, because the button is an added object on a nested prefab
// instance (MEIN inside the hand menu) — the same kind of override Room Name is — and
// prefab YAML is never edited by hand here.
//
// The plate and its colours are copied from the neighbouring UNDO button, so nothing
// hard-codes the atlas's GUIDs. The pencil sprite is drawn with PanelSpriteKit into
// palet_UI_RENAME.png, once: an existing file is left alone, since panel sprites get
// retouched by hand after baking. Delete the file to have it drawn again.
//
// Idempotent: running it again updates the button in place.
// Run via menu: Tools > HomeFortress > Add Rename Room Button.

using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Build;
using VRMP.Build.EditorTools;
using VRMP.Build.Save;
using static VRMP.Build.EditorTools.PanelSpriteKit;

namespace VRMP.Modes.EditorTools
{
    public static class RenameRoomButtonSetup
    {
        private const string HandMenuPath = "Assets/GAME/prefabs/Player/[ Hend menu ] Left.prefab";
        private const string IconPath = "Assets/GAME/Pallet/palet_UI_RENAME.png";
        private const string IconName = "rename";
        private const string ButtonName = "Button Rename Room";
        private const float Stroke = PanelSpriteKit.Outline;   // UnityEngine.UI has an Outline too

        // MEIN's canvas is 800 px wide, centred: its left edge is x = -400. Room Name used
        // to start at -390 (pivot on its left edge) and run 575 px.
        private static readonly Vector2 ButtonPos = new(-360f, 449f);
        private static readonly Vector2 ButtonSize = new(60f, 60f);
        private const float LabelLeft = -320f;
        private const float LabelWidth = 505f;

        [MenuItem("Tools/HomeFortress/Add Rename Room Button")]
        public static void Setup()
        {
            var icon = EnsureIcon();

            var root = PrefabUtility.LoadPrefabContents(HandMenuPath);
            try
            {
                var label = FindDeep(root.transform, "Room Name") as RectTransform;
                var undo = FindDeep(root.transform, "Button UNDO");
                if (label == null || undo == null)
                {
                    Debug.LogError($"[RenameRoomButtonSetup] Room Name or Button UNDO not found in {HandMenuPath}.");
                    return;
                }

                var parent = label.parent;
                var existing = parent.Find(ButtonName);
                var go = existing != null
                    ? existing.gameObject
                    : new GameObject(ButtonName, typeof(RectTransform));
                go.transform.SetParent(parent, false);
                go.layer = label.gameObject.layer;
                go.transform.SetSiblingIndex(label.GetSiblingIndex());

                var rt = (RectTransform)go.transform;
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = ButtonPos;
                rt.sizeDelta = ButtonSize;
                rt.localRotation = Quaternion.identity;
                rt.localScale = Vector3.one;

                // Plate: the UNDO button's look.
                var plate = GetOrAdd<Image>(go);
                var undoPlate = undo.GetComponent<Image>();
                if (undoPlate != null)
                {
                    plate.sprite = undoPlate.sprite;
                    plate.type = undoPlate.type;
                    plate.pixelsPerUnitMultiplier = undoPlate.pixelsPerUnitMultiplier;
                    plate.color = undoPlate.color;
                }
                plate.raycastTarget = true;

                var button = GetOrAdd<Button>(go);
                var undoButton = undo.GetComponent<Button>();
                if (undoButton != null)
                {
                    button.transition = undoButton.transition;
                    button.colors = undoButton.colors;
                    button.navigation = undoButton.navigation;
                }
                button.targetGraphic = plate;

                var undoHighlight = undo.GetComponent<UIButtonHighlight>();
                if (undoHighlight != null)
                    EditorUtility.CopySerialized(undoHighlight, GetOrAdd<UIButtonHighlight>(go));

                GetOrAdd<CanvasGroup>(go);
                GetOrAdd<RenameRoomButton>(go);

                // The pencil.
                var iconT = go.transform.Find("Icon");
                var iconGo = iconT != null ? iconT.gameObject : new GameObject("Icon", typeof(RectTransform));
                iconGo.transform.SetParent(go.transform, false);
                iconGo.layer = go.layer;
                var irt = (RectTransform)iconGo.transform;
                irt.anchorMin = Vector2.zero;
                irt.anchorMax = Vector2.one;
                irt.offsetMin = new Vector2(8f, 8f);
                irt.offsetMax = new Vector2(-8f, -8f);
                var iconImage = GetOrAdd<Image>(iconGo);
                iconImage.sprite = icon;
                iconImage.preserveAspect = true;
                iconImage.raycastTarget = false;

                // The label moves right of the pencil.
                label.anchoredPosition = new Vector2(LabelLeft, label.anchoredPosition.y);
                label.sizeDelta = new Vector2(LabelWidth, label.sizeDelta.y);

                PrefabUtility.SaveAsPrefabAsset(root, HandMenuPath, out bool ok);
                if (ok) Debug.Log($"[RenameRoomButtonSetup] {ButtonName} set up in {HandMenuPath}.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        // --- Icon --------------------------------------------------------------------

        private static Sprite EnsureIcon()
        {
            if (!System.IO.File.Exists(IconPath))
            {
                Bake(IconPath, 128, 128, new[]
                {
                    new Region { Name = IconName, Rect = new RectInt(0, 0, 128, 128), Shade = Pencil },
                }, askBeforeOverwrite: false);
            }

            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(IconPath))
                if (o is Sprite s && s.name == IconName) return s;
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(IconPath))
                if (o is Sprite s) return s;

            Debug.LogWarning($"[RenameRoomButtonSetup] No sprite in {IconPath}.");
            return null;
        }

        // A pencil at 45°, point down-left: graphite, wooden cone, hatched body, ferrule,
        // eraser. The atlas's look — pink outline, purple hatching, navy fill.
        private static Color Pencil(Vector2 p)
        {
            Vector2 tip = V(22f, 22f);
            Vector2 d = new Vector2(1f, 1f).normalized;
            Vector2 n = new Vector2(-1f, 1f).normalized;
            const float half = 14f;
            Vector2 P(float t, float s) => tip + d * t + n * s;

            Vector2[] Band(float t0, float t1) => new[] { P(t0, -half), P(t1, -half), P(t1, half), P(t0, half) };

            var c = Clear;

            // Cone (wood) with the graphite point.
            float cone = SdPolygon(p, new[] { P(0f, 0f), P(24f, -half), P(24f, half) });
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(cone));
            c = Over(c, Pink, Cov(Mathf.Abs(cone) - Stroke * 0.5f));
            c = Over(c, Pink, Cov(SdPolygon(p, new[] { P(0f, 0f), P(9f, -half * 0.375f), P(9f, half * 0.375f) })));

            // Body.
            c = HatchedShape(c, p, Band(24f, 80f), Stroke);

            // Ferrule.
            float ferrule = SdPolygon(p, Band(80f, 89f));
            c = Over(c, WithAlpha(Navy, 0.85f), Cov(ferrule));
            c = Over(c, Pink, Cov(Mathf.Abs(ferrule) - Stroke * 0.5f));

            // Eraser: solid, rounded end.
            float eraser = Mathf.Min(SdPolygon(p, Band(89f, 98f)), SdCircle(p, P(98f, 0f), half));
            eraser = Mathf.Max(eraser, SdPolygon(p, Band(89f, 112f)));
            c = Over(c, Pink, Cov(eraser + Stroke * 0.5f));
            return c;
        }

        // --- Helpers -----------------------------------------------------------------

        private static T GetOrAdd<T>(GameObject go) where T : Component =>
            go.TryGetComponent<T>(out var c) ? c : go.AddComponent<T>();

        private static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var hit = FindDeep(t.GetChild(i), name);
                if (hit != null) return hit;
            }
            return null;
        }
    }
}
