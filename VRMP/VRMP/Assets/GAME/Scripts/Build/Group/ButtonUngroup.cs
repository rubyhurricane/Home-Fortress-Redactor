// ButtonUngroup.cs
// Wrist-palette button: break the selected group back into loose objects.
//
// Works on whatever the selection resolves to, which for any member of a group is the
// group root (see GroupRoot) — so the player can point at any block of the group and
// ungroup from there.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.Modes;

namespace VRMP.Build.Group
{
    [RequireComponent(typeof(Button))]
    public class ButtonUngroup : MonoBehaviour
    {
        private Button _button;

        private void Awake()
        {
            _button = GetComponent<Button>();
            _button.onClick.AddListener(Ungroup);
        }

        private void Update()
        {
            if (_button != null) _button.interactable = FindRoot() != null;
        }

        private static GroupRootTag FindRoot()
        {
            var sel = GameContext.Get<SelectionController>();
            var primary = sel != null ? sel.Primary : null;
            if (primary == null) return null;

            var root = GroupRoot.Of(primary.transform);
            return root != null ? root.GetComponent<GroupRootTag>() : null;
        }

        public void Ungroup()
        {
            if (InputGate.Blocked) return;

            var root = FindRoot();
            if (root == null)
            {
                Debug.Log("[VRMP] Ungroup: select a group first.");
                return;
            }

            var cmd = new UngroupCommand(root);
            if (!cmd.IsValid)
            {
                Debug.Log("[VRMP] Ungroup: the group has no members left.");
                return;
            }

            // The root is destroyed by Execute, so the selection must let go of it first
            // or SelectionController would be left holding a dead Selectable.
            GameContext.Get<SelectionController>()?.ClearSelection();

            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            Debug.Log($"[VRMP] Ungrouped {cmd.MemberCount} objects.");
            InputGate.Trigger();
        }
    }
}
