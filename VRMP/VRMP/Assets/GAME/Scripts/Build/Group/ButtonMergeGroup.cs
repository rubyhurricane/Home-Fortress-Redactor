// ButtonMergeGroup.cs
// Wrist-palette button: merge the picked objects into one group.
//
// Acts on the current multi-selection, which the GROUP tool builds up. Needs at least two
// objects — a group of one is indistinguishable from an ordinary block and would only
// confuse the player into thinking nothing happened.
//
// The button greys itself out while the merge is not possible, rather than failing on the
// press. ToolModeButtonGate is not the right tool for this: it drives visibility from
// MODE state, while this depends on how many objects are picked right now.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.Modes;

namespace VRMP.Build.Group
{
    [RequireComponent(typeof(Button))]
    public class ButtonMergeGroup : MonoBehaviour
    {
        private Button _button;
        private SelectionController selectionController;
        private GroupController groupController;

        private bool inited = false;

        private void Awake()
        {
            _button = GetComponent<Button>();
            _button.onClick.AddListener(Merge);
        }

        private void Update()
        {
            if (inited == false)
            {
                TryInit();                
            }

            if (inited == true)
            {
                _button.interactable = CanMerge();
            }
        }

        private void TryInit()
        {
            selectionController = GameContext.Get<SelectionController>();
            groupController = GameContext.Get<GroupController>();
            _button = GetComponent<Button>();

            if (selectionController == null) 
                return;

            if (groupController == null)
                return ;
            if (_button ==null )
                return ;

            inited = true;
        }

        // Must agree with the check in Merge(), or the button offers itself and then
        // refuses — worse than being greyed out, because the player has no idea why.
        private bool CanMerge()
        {           
            int groupable = 0;
            for (int i = 0; i < selectionController.Selected.Count; i++)
            {
                var s = selectionController.Selected[i];
                if (s == null) continue;
                if (groupController.IsForbidden(s.transform, out _)) continue;
                if (++groupable >= 2) return true;
            }

            return false;
        }

        public void Merge()
        {
            if (InputGate.Blocked) return;

            var sel = GameContext.Get<SelectionController>();
            if (sel == null) return;

            if (sel.Selected.Count < 2)
            {
                Debug.Log("[VRMP] Merge: pick at least two objects first.");
                return;
            }

            // Copied out before anything runs: Execute clears the selection below, and the
            // command must not be reading a list that is being emptied underneath it.
            //
            // Re-checked against the rules on the way past, not trusted from the pick.
            // The pending set is only as old as the last click, but an object can BECOME
            // ungroupable in between — WallBuilder.MakeWall runs at runtime — and the
            // forbidden list is inspector data that can change in play mode. The rule is
            // enforced where the group is actually built, not only where it is offered.
            var group = GameContext.Get<GroupController>();
            var members = new List<Transform>(sel.Selected.Count);

            for (int i = 0; i < sel.Selected.Count; i++)
            {
                var s = sel.Selected[i];
                if (s == null) continue;

                if (group != null && group.IsForbidden(s.transform, out var why))
                {
                    Debug.Log($"[VRMP] Merge: skipped '{s.name}' ({why}).");
                    continue;
                }

                members.Add(s.transform);
            }

            if (members.Count < 2)
            {
                Debug.Log("[VRMP] Merge: fewer than two groupable objects in the selection.");
                return;
            }

            var cmd = new MergeGroupCommand(members);
            if (!cmd.IsValid)
            {
                Debug.Log("[VRMP] Merge: not enough live objects to group.");
                return;
            }

            // Execute, not Record: the merge has not happened yet.
            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            // The picked members are gone from the selection as individuals — the group is
            // the selectable thing now. Selecting the root leaves the player pointing at
            // what they just made, with its arrows already up.
            sel.ClearSelection();

            var root = cmd.Root;
            // Fully qualified: UnityEngine.UI.Selectable is also in scope here.
            var rootSel = root != null ? root.GetComponent<VRMP.Modes.Selectable>() : null;

            // AddToSelection, not SelectExternally: the group tool is still on, and
            // SelectExternally deliberately refuses to touch a multi-selection it does not
            // own. The list was just emptied above, so adding IS setting it — and it says
            // what is meant, which is "the new group is now the pick".
            if (rootSel != null) sel.AddToSelection(rootSel);

            Debug.Log($"[VRMP] Merged {cmd.MemberCount} objects into a group.");
            InputGate.Trigger();
        }
    }
}
