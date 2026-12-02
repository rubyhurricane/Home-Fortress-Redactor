// ShapeBlocksSetup.cs
// Editor menu tool: wires the shaped buildables into the project in one go —
// Tools > HomeFortress > Setup Shape Blocks. Repeatable: everything it adds is looked
// up first and skipped when already there, so running it again only fixes what is
// missing (and re-applies names).
//
//   1. icons      — bakes palet_UI_SHAPES.png if it does not exist yet (ShapeIconBaker);
//   2. blocks     — BlockDefinitions for the pedestal table, four-leg table, trunk and
//                   cup, on the same cube prefab as the cabinet, and in BlockCatalog
//                   (the loader resolves ids through it — a block missing there can be
//                   built but never loaded back);
//   3. names      — the Ukrainian names of the existing ones: wall, cabinet (the old
//                   "column"), box (the old "prllppd"), window, door. IDS ARE NEVER
//                   TOUCHED: they are what saved rooms refer to;
//   4. builders   — TableBuilder / TrunkBuilder / CupBuilder on "- Scripts -.prefab",
//                   next to the existing builders, with their settings (hand, preview
//                   material, floor mask) copied from the ColumnBuilder / box builder;
//   5. menu       — a button per new block in the "меблі" grid of the MEIN panel, cloned
//                   from the cabinet button's look, plus labels on all of
//                   "меблі" / "Фасад", plus the selected frame (SelectedOutlineSetup).
//
// Prefabs are edited through PrefabUtility only — never as text (GUIDs).

using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Build.Openings;
using VRMP.Build.Parallelepiped;
using VRMP.Build.Shapes;

namespace VRMP.Build.EditorTools
{
    public static class ShapeBlocksSetup
    {
        private const string CatalogPath = "Assets/GAME/Settings/BuildingMenu/BlockCatalog.asset";
        private const string DefsDir = "Assets/GAME/Settings/BuildingMenu/sample";
        private const string ScriptsPrefab = "Assets/GAME/prefabs/- Scripts -.prefab";
        private const string MenuPrefab = "Assets/GAME/prefabs/Player/- [ Canvas ] MEIN -.prefab";
        private const string ButtonPrefab = "Assets/GAME/prefabs/Player/Button Build.prefab";

        private const string FurnitureGrid = "меблі";
        private const string FacadeGrid = "Фасад";

        private struct NewBlock
        {
            public string Id, Asset, Name, Label, Icon;
            public bool OnFloor;
            public BlockShape Shape;
        }

        private static readonly NewBlock[] NewBlocks =
        {
            new NewBlock { Id = "tablePedestal", Asset = "[Block]-Table Pedestal", Name = "Стіл на ніжці",
                           Label = "Стіл\nна ніжці", Icon = ShapeIconBaker.TablePedestal,
                           OnFloor = true, Shape = BlockShape.PedestalTable },
            new NewBlock { Id = "tableFourLeg", Asset = "[Block]-Table FourLeg", Name = "Стіл на 4 ніжках",
                           Label = "Стіл\n4 ніжки", Icon = ShapeIconBaker.TableFourLeg,
                           OnFloor = true, Shape = BlockShape.FourLegTable },
            new NewBlock { Id = "trunk", Asset = "[Block]-Trunk", Name = "Стовбур",
                           Label = "Стовбур", Icon = ShapeIconBaker.Trunk,
                           OnFloor = true, Shape = BlockShape.Cylinder },
            new NewBlock { Id = "cup", Asset = "[Block]-Cup", Name = "Чашка",
                           Label = "Чашка", Icon = ShapeIconBaker.Cup,
                           OnFloor = false, Shape = BlockShape.Cylinder },
        };

        // Existing blocks / openings by id -> their name (also the button label).
        private static readonly Dictionary<string, string> Renames = new()
        {
            { "wall", "Стіна" },
            { "column", "Тумба" },
            { "prllppd", "Ящик" },
            { "window", "Вікно" },
            { "door", "Двері" },
        };

        // Order of the furniture grid, by block id.
        private static readonly string[] FurnitureOrder =
            { "prllppd", "column", "tablePedestal", "tableFourLeg", "trunk", "cup" };

        [MenuItem("Tools/HomeFortress/Setup Shape Blocks")]
        public static void Run()
        {
            if (!File.Exists(ShapeIconBaker.OutputPath)) ShapeIconBaker.Bake(askBeforeOverwrite: false);
            var icons = LoadSprites(ShapeIconBaker.OutputPath);

            var catalog = AssetDatabase.LoadAssetAtPath<BlockCatalog>(CatalogPath);
            if (catalog == null) { Debug.LogError($"[ShapeBlocksSetup] No catalog at {CatalogPath}."); return; }

            var cabinet = FindBlock(catalog, "column");
            if (cabinet == null || cabinet.Prefab == null)
            {
                Debug.LogError("[ShapeBlocksSetup] The 'column' block (cabinet) is missing — its prefab is the base.");
                return;
            }

            // 2. Blocks.
            var created = new List<BlockDefinition>();
            foreach (var nb in NewBlocks)
            {
                var def = FindBlock(catalog, nb.Id);
                if (def == null)
                {
                    def = ScriptableObject.CreateInstance<BlockDefinition>();
                    AssetDatabase.CreateAsset(def, $"{DefsDir}/{nb.Asset}.asset");
                }
                def.Id = nb.Id;
                def.DisplayName = nb.Name;
                def.Prefab = cabinet.Prefab;
                def.IsParallelepiped = true;
                def.IsColumn = nb.OnFloor;
                def.IsWall = false;
                def.Shape = nb.Shape;
                if (icons.TryGetValue(nb.Icon, out var icon)) def.Icon = icon;
                EditorUtility.SetDirty(def);

                if (!catalog.Blocks.Contains(def)) { catalog.Blocks.Add(def); EditorUtility.SetDirty(catalog); }
                created.Add(def);
            }

            // 3. Names of the existing ones.
            foreach (var b in catalog.Blocks)
                if (b != null && Renames.TryGetValue(b.Id, out var n) && b.DisplayName != n)
                { b.DisplayName = n; EditorUtility.SetDirty(b); }
            foreach (var guid in AssetDatabase.FindAssets("t:OpeningDefinition"))
            {
                var o = AssetDatabase.LoadAssetAtPath<OpeningDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (o != null && Renames.TryGetValue(o.Id, out var n) && o.DisplayName != n)
                { o.DisplayName = n; EditorUtility.SetDirty(o); }
            }
            AssetDatabase.SaveAssets();

            // 4. Builders.
            int builders = SetupBuilders();

            // 5. Menu.
            int buttons = SetupMenu(catalog);

            Debug.Log($"[ShapeBlocksSetup] {created.Count} block(s) in the catalog, " +
                      $"{builders} builder(s) added, {buttons} button(s) added.");
        }

        // --- Builders -------------------------------------------------------------------

        private static int SetupBuilders()
        {
            var root = PrefabUtility.LoadPrefabContents(ScriptsPrefab);
            int added = 0;
            try
            {
                var column = FindExact<ColumnBuilder>(root);
                var box = FindExact<ParallelepipedBuilder>(root);
                if (column == null || box == null)
                {
                    Debug.LogError("[ShapeBlocksSetup] '- Scripts -' has no ColumnBuilder / ParallelepipedBuilder to copy settings from.");
                    return 0;
                }

                added += AddBuilder<TableBuilder>(column.gameObject, column);
                added += AddBuilder<TrunkBuilder>(column.gameObject, column);
                added += AddBuilder<CupBuilder>(box.gameObject, box);

                if (added > 0) PrefabUtility.SaveAsPrefabAsset(root, ScriptsPrefab);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            return added;
        }

        private static T FindExact<T>(GameObject root) where T : Component
        {
            foreach (var c in root.GetComponentsInChildren<T>(true))
                if (c.GetType() == typeof(T)) return c;
            return null;
        }

        private static int AddBuilder<T>(GameObject host, Component template) where T : Component
        {
            if (FindExact<T>(host.transform.root.gameObject) != null) return 0;
            var added = host.AddComponent<T>();
            CopyMatching(template, added);
            return 1;
        }

        // Copy every serialized field the two share by name (the subclass has them all).
        private static void CopyMatching(Component from, Component to)
        {
            var src = new SerializedObject(from);
            var dst = new SerializedObject(to);
            var it = src.GetIterator();
            if (!it.NextVisible(true)) return;
            do
            {
                if (it.name == "m_Script") continue;
                if (dst.FindProperty(it.propertyPath) != null) dst.CopyFromSerializedProperty(it);
            } while (it.NextVisible(false));
            dst.ApplyModifiedPropertiesWithoutUndo();
        }

        // --- Menu -----------------------------------------------------------------------

        private static int SetupMenu(BlockCatalog catalog)
        {
            var buttonAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ButtonPrefab);
            var root = PrefabUtility.LoadPrefabContents(MenuPrefab);
            int added = 0;
            try
            {
                var furniture = FindChild(root.transform, FurnitureGrid);
                var facade = FindChild(root.transform, FacadeGrid);
                if (furniture == null || facade == null || buttonAsset == null)
                {
                    Debug.LogError("[ShapeBlocksSetup] MEIN has no 'меблі' / 'Фасад' grid, or the Button Build prefab is missing.");
                    return 0;
                }

                // The cabinet's button is the look to clone.
                BlockMenuButton look = null;
                foreach (var b in furniture.GetComponentsInChildren<BlockMenuButton>(true))
                    if (BlockOf(b) != null && BlockOf(b).Id == "column") { look = b; break; }

                foreach (var nb in NewBlocks)
                {
                    var def = FindBlock(catalog, nb.Id);
                    if (def == null || HasButton(furniture, def)) continue;

                    var go = (GameObject)PrefabUtility.InstantiatePrefab(buttonAsset, furniture);
                    go.name = $"Button Build {nb.Id}";
                    if (look != null) CopyLook(look.gameObject, go);

                    var so = new SerializedObject(go.GetComponent<BlockMenuButton>());
                    so.FindProperty("_block").objectReferenceValue = def;
                    var icon = FindChild(go.transform, "ICON");
                    if (icon != null && icon.TryGetComponent<Image>(out var img))
                    {
                        so.FindProperty("_iconImage").objectReferenceValue = img;
                        img.sprite = def.Icon;
                    }
                    so.ApplyModifiedPropertiesWithoutUndo();
                    added++;
                }

                // Labels, from the definitions' names.
                foreach (var b in furniture.GetComponentsInChildren<BlockMenuButton>(true)) Label(b.gameObject, BlockOf(b));
                foreach (var b in facade.GetComponentsInChildren<BlockMenuButton>(true)) Label(b.gameObject, BlockOf(b));
                foreach (var o in facade.GetComponentsInChildren<OpeningMenuButton>(true))
                {
                    var def = new SerializedObject(o).FindProperty("_opening").objectReferenceValue as OpeningDefinition;
                    if (def != null) SetLabel(o.gameObject, def.DisplayName);
                }

                // Furniture order.
                int index = 0;
                foreach (var id in FurnitureOrder)
                    foreach (var b in furniture.GetComponentsInChildren<BlockMenuButton>(true))
                        if (BlockOf(b) != null && BlockOf(b).Id == id) b.transform.SetSiblingIndex(index++);

                SelectedOutlineSetup.Setup(root, undo: false);
                PrefabUtility.SaveAsPrefabAsset(root, MenuPrefab);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            return added;
        }

        // Same components, same values, on the button and on its same-named children —
        // so a new button wears whatever the cabinet's button carries (UIButtonHighlight
        // is added on the instances, not in the prefab). The selected frame is left to
        // SelectedOutlineSetup, which sizes it per button.
        private static void CopyLook(GameObject from, GameObject to)
        {
            CopyComponents(from, to, from, to);
            foreach (Transform child in from.transform)
            {
                if (child.name == "Selected Frame") continue;
                var twin = to.transform.Find(child.name);
                if (twin != null) CopyComponents(child.gameObject, twin.gameObject, from, to);
            }
        }

        private static void CopyComponents(GameObject from, GameObject to, GameObject fromRoot, GameObject toRoot)
        {
            foreach (var src in from.GetComponents<Component>())
            {
                if (src is Transform || src is BlockMenuButton) continue;
                if (src.GetType().Name == "SelectedOutline") continue;

                var dst = to.GetComponent(src.GetType());
                if (dst == null) dst = to.AddComponent(src.GetType());
                if (dst == null) continue;
                EditorUtility.CopySerialized(src, dst);
                Retarget(dst, fromRoot, toRoot);
            }
        }

        // CopySerialized copies references verbatim, so the new button's Button would
        // still drive the CABINET's image (targetGraphic) and call the cabinet's
        // listeners. Point every reference into the source button at the same object in
        // the new one, by path and component type.
        private static void Retarget(Component dst, GameObject fromRoot, GameObject toRoot)
        {
            var so = new SerializedObject(dst);
            var it = so.GetIterator();
            bool changed = false;
            while (it.Next(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                var target = it.objectReferenceValue;
                Transform t = target is Component c ? c.transform : target is GameObject g ? g.transform : null;
                if (t == null || (t != fromRoot.transform && !t.IsChildOf(fromRoot.transform))) continue;

                string path = t == fromRoot.transform ? "" : AnimationUtility.CalculateTransformPath(t, fromRoot.transform);
                var twin = path == "" ? toRoot.transform : toRoot.transform.Find(path);
                Object mapped = null;
                if (twin != null)
                    mapped = target is GameObject ? twin.gameObject : (Object)twin.GetComponent(target.GetType());
                it.objectReferenceValue = mapped;
                changed = true;
            }
            if (changed) so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void Label(GameObject button, BlockDefinition def)
        {
            if (def == null) return;
            string text = def.DisplayName;
            foreach (var nb in NewBlocks) if (nb.Id == def.Id) text = nb.Label;
            SetLabel(button, text);
        }

        private static void SetLabel(GameObject button, string text)
        {
            var tmp = button.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null && tmp.text != text) { tmp.text = text; EditorUtility.SetDirty(tmp); }
        }

        private static bool HasButton(Transform grid, BlockDefinition def)
        {
            foreach (var b in grid.GetComponentsInChildren<BlockMenuButton>(true))
                if (BlockOf(b) == def) return true;
            return false;
        }

        private static BlockDefinition BlockOf(BlockMenuButton b) =>
            new SerializedObject(b).FindProperty("_block").objectReferenceValue as BlockDefinition;

        // --- Lookups --------------------------------------------------------------------

        private static BlockDefinition FindBlock(BlockCatalog catalog, string id)
        {
            foreach (var b in catalog.Blocks) if (b != null && b.Id == id) return b;
            foreach (var guid in AssetDatabase.FindAssets("t:BlockDefinition", new[] { DefsDir }))
            {
                var b = AssetDatabase.LoadAssetAtPath<BlockDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (b != null && b.Id == id) return b;
            }
            return null;
        }

        private static Dictionary<string, Sprite> LoadSprites(string path)
        {
            var map = new Dictionary<string, Sprite>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
                if (o is Sprite s) map[s.name] = s;
            return map;
        }

        private static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }
    }
}
