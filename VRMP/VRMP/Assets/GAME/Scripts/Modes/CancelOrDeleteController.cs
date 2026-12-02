// CancelOrDeleteController.cs
// The contextual Secondary (B/Y) button: CANCEL or DELETE, depending on what is going
// on right now. One button, three meanings, checked strictly in this order:
//
//   1. An action is half-finished  -> cancel it (the tool itself does this).
//   2. A block is chosen           -> stop building (put the block back).
//   3. Something is selected       -> deselect (leave "edit"). Never deletes.
//   4. Clean hand, ray on object   -> delete that object (undoable).
//
// The ordering is what makes it feel safe: you can never delete something by accident
// while placing a wall, because building consumes the press first — and never while
// editing, because leaving edit consumes it. One press does ONE thing.
//
// (For a while a selected press let the ray decide: on something deletable it exited
// edit AND deleted, in one press. That was two actions on one button, and the delete
// was the one the player did not mean. Exit has priority now.)
//
// Pause is NOT opened from this button any more; it has its own UI button (ButtonPause).
// ModeTransitionController still uses Secondary for Build->Main and Pause->Main, which
// do not collide: in Build the builder owns the cancel, and in Pause there is nothing to
// delete.

using UnityEngine;
using VRMP.Build.Commands;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.DebugTools;
using VRMP.Net;

namespace VRMP.Modes
{
    public class CancelOrDeleteController : MonoBehaviour
    {
        [Header("Hand whose Secondary (B/Y) button is used")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;

        [Header("Delete ray")]
        [Tooltip("Fallback only — normally the hover from SelectionController is used, so " +
                 "the two always agree. Set this to the SAME layers as that controller's " +
                 "Select Mask; a narrower mask here makes deletion miss things the " +
                 "highlight offered (and a wider one deletes things it never showed).")]
        [SerializeField] private LayerMask _deleteMask = ~0;
        [SerializeField] private float _maxDistance = 20f;

        [Tooltip("Only objects carrying PlacedBlockTag can be deleted, so the floor and " +
                 "scene fixtures are safe.")]
        [SerializeField] private bool _requirePlacedTag = true;

        private Transform _handT;
        private bool _subscribed;

        private void OnEnable()
        {
            GameContext.Register(this);
            ResolveRefs();
            Subscribe();
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            if (_subscribed && _listener != null) _listener.OnButtonChanged -= HandleButton;
            _subscribed = false;
        }

        private void Update()
        {
            if (_listener == null || _handT == null) { ResolveRefs(); Subscribe(); }
        }

        private void Subscribe()
        {
            if (_subscribed || _listener == null) return;
            _listener.OnButtonChanged += HandleButton;
            _subscribed = true;
        }

        private void HandleButton(string name, bool pressed)
        {
            if (!pressed || name != "Secondary") return;
            if (InputGate.Blocked) return;

            // ONE PRESS SHOULD UNDO ONE INTENT, not one internal state.
            //
            // This used to unwind the states one per press — cancel the half-drawn box,
            // press again to put the block back, press again to drop the selection — up to
            // three clicks to get back to a clean hand. The states are independent, not a
            // stack, so the presses in between were pure ceremony. Everything that belongs
            // to "I'm in the middle of something" now clears together.

            // --- 1. Half-finished action? The tool that owns it cancels it itself
            // (ParallelepipedBuilder / OpeningController subscribe to the same button),
            // so all we do is stay out of the way. That is a full cancel now, not one
            // stage, so the press is genuinely spent.
            if (AnyPendingAction()) return;

            var mgr = GameContext.Get<InteractionModeManager>();

            // Outside Main this button belongs to ModeTransitionController (Pause -> Main).
            if (mgr != null && mgr.Current != InteractionMode.Main) return;

            var build = GameContext.Get<VRMP.Build.BuildManager>();
            var selection = GameContext.Get<SelectionController>();

            bool building = build != null && build.IsBuilding;
            bool selected = selection != null && selection.Primary != null;

            // The PIN tool has NO branch of its own: it follows the same chain. It once
            // never deleted ("the ray is aimed at the thing being pinned"), but PIN is
            // pick-first now — while there is a pin target, step 3 below only drops it, so
            // deleting still takes a second press from a clean hand, exactly as in Main.
            // A block chosen before PIN was switched on stays chosen (building is only
            // suspended), so step 2 puts it back first — the same as under GROUP.

            // --- 2. Building: the press is spent putting the block back (and dropping any
            // selection with it). Deleting mid-build would be a surprise while a block is
            // still in hand, so building always wins the press.
            if (building)
            {
                build.ClearBlock();
                if (selected) selection.ClearSelection();

                InputGate.Trigger();
                Debug.Log(selected ? "[VRMP] Stopped building and cleared selection."
                                   : "[VRMP] Stopped building.");
                return;
            }

            // --- 3. Editing: EXIT WINS. One press, one intent.
            // This used to let the ray decide — aimed at something deletable, one press
            // exited edit AND deleted it. In the headset that read as two actions on one
            // button: the player meant "I'm done editing", glanced off the object, and
            // something under the ray vanished with it. Leaving edit is the safe meaning,
            // so while anything is selected (or a GROUP set is being picked) the press
            // only clears it. Deleting is the next press, from a clean hand (step 4).
            if (selected)
            {
                selection.ClearSelection();
                InputGate.Trigger();
                Debug.Log("[VRMP] Selection cleared (exited edit).");
                return;
            }

            // --- 4. Hand is clean: delete what the ray is on.
            TryDeleteHovered(selection);
        }

        // True if any tool is mid-action and will consume this press itself.
        private bool AnyPendingAction()
        {
            var opening = GameContext.Get<VRMP.Build.Openings.OpeningController>();
            if (opening != null && opening.HasPendingAction) return true;

            // Builders are subclasses registered by concrete type, so ask the scene.
            foreach (var b in FindObjectsByType<VRMP.Build.Parallelepiped.ParallelepipedBuilder>(
                         FindObjectsSortMode.None))
                if (b.HasPendingAction) return true;

            // A resize arrow being dragged, or an object held in hand, also counts —
            // deleting mid-gesture would strand the manipulator.
            var resize = GameContext.Get<VRMP.Build.Resize.ResizeController>();
            if (resize != null && resize.IsDragging) return true;

            foreach (var g in FindObjectsByType<VRMP.Build.GrabHand>(FindObjectsSortMode.None))
                if (g.IsHolding) return true;

            return false;
        }

        /// <summary>
        /// Deletes whatever the ray is on. Returns true only if something was actually
        /// deleted — the caller uses that to decide whether the press still has to do
        /// something else (exit edit) or is already spent.
        /// </summary>
        private bool TryDeleteHovered(SelectionController selection)
        {
            if (_handT == null) return false;

            GameObject target = ResolveTarget(selection);
            if (target == null) return false;

            // An opening marker must be handled BEFORE the placed-block check: it is a
            // child of its wall, so GetComponentInParent would find the WALL's tag and
            // delete the entire wall instead of the window in it.
            var marker = target.GetComponent<VRMP.Build.Openings.OpeningMarker>();
            if (marker != null)
            {
                if (!marker.IsValid) return false;

                // Every branch measures for the puff BEFORE deleting: a deactivated object
                // has no visible bounds left to size it by.
                VRMP.Build.Fx.BlockFx.PlayDelete(marker.gameObject);
                var removeCmd = new VRMP.Build.Commands.RemoveOpeningCommand(marker.Wall, marker.Uid);
                var undoMgr = GameContext.Get<UndoManager>();
                if (undoMgr != null) undoMgr.Execute(removeCmd); else removeCmd.Execute();

                InputGate.Trigger();
                Debug.Log("[VRMP] Deleted opening (undoable).");
                return true;
            }

            // A GROUP ROOT must be handled BEFORE the placed-block check, and for the same
            // reason the opening marker above is: the root deliberately carries no
            // PlacedBlockTag (it is not a catalog block, see GroupFactory), so the check
            // below would reject it and the whole group would be undeletable.
            var groupRoot = target.GetComponent<VRMP.Build.Group.GroupRootTag>();
            if (groupRoot != null)
            {
                VRMP.Build.Fx.BlockFx.PlayDelete(groupRoot.gameObject);
                var groupCmd = new VRMP.Build.Group.DeleteGroupCommand(groupRoot);
                var groupUndo = GameContext.Get<UndoManager>();
                if (groupUndo != null) groupUndo.Execute(groupCmd); else groupCmd.Execute();

                InputGate.Trigger();
                Debug.Log($"[VRMP] Deleted group '{target.name}' (undoable).");
                return true;
            }

            // A CEILING PANEL, for the third time the same reason: it carries no
            // PlacedBlockTag (it is not a catalog block — it has no prefab and must not
            // appear in the build menu), so the check below would refuse it and a ceiling
            // selected in Main mode would be undeletable there.
            //
            // Its own command, not DeleteBlockCommand: a panel is owned by CeilingSystem
            // rather than by the room's block sweep, and deleting it has to leave the
            // system's list consistent.
            var ceiling = target.GetComponentInParent<VRMP.Ceiling.CeilingSurface>();
            if (ceiling != null)
            {
                VRMP.Build.Fx.BlockFx.PlayDelete(ceiling.gameObject);
                var ceilCmd = new VRMP.Ceiling.Commands.DeleteCeilingCommand(ceiling);
                var ceilUndo = GameContext.Get<UndoManager>();
                if (ceilUndo != null) ceilUndo.Execute(ceilCmd); else ceilCmd.Execute();

                InputGate.Trigger();
                Debug.Log($"[VRMP] Deleted ceiling {ceiling.SurfaceUid} (undoable).");
                return true;
            }

            if (_requirePlacedTag && target.GetComponentInParent<VRMP.Build.PlacedBlockTag>() == null)
            {
                Debug.Log($"[VRMP] '{target.name}' is not a placed block — not deleted.");
                return false;
            }

            // Delete the whole placed object, not the child collider that was hit.
            var tag = target.GetComponentInParent<VRMP.Build.PlacedBlockTag>();
            GameObject root = tag != null ? tag.gameObject : target;

            VRMP.Build.Fx.BlockFx.PlayDelete(root);
            var cmd = new DeleteBlockCommand(root);
            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            InputGate.Trigger();
            Debug.Log($"[VRMP] Deleted '{root.name}' (undoable).");
            return true;
        }

        /// <summary>
        /// What this press is aimed at, or null for "nowhere".
        ///
        /// THREE SOURCES, AND THE THIRD IS THE ONE THAT MATTERS.
        /// Hover and our own ray both die the moment HandReach mutes the hand — and it
        /// mutes it precisely when the hand is close enough to touch something. That is
        /// the normal way to handle a SMALL object: you walk up to it and point from
        /// arm's length. Walls are big and aimed at from across the room, so their hover
        /// survives; everything else lost its target and the press fell through to a bare
        /// "exit edit", which is exactly the two-press bug this was meant to remove.
        ///
        /// So when the ray has stood down for Reach, ask what the hand is touching — the
        /// very object that muted it. Deliberately NOT done for MenuUI: there the player
        /// is pointing at a panel, and whatever the hand happens to be near is not what
        /// they mean.
        /// </summary>
        private GameObject ResolveTarget(SelectionController selection)
        {
            // 1. The selection system's own hover, so highlight and deletion always agree.
            if (selection != null && selection.Hovered != null)
                return selection.Hovered.gameObject;

            // 2. Our own ray (fallback when SelectionController is absent).
            var byRay = RaycastTarget();
            if (byRay != null) return byRay;

            // 3. Ray muted by touch: the thing under the fingers IS the target.
            if (VRMP.Build.HandRay.BlockReason(_hand) != VRMP.Build.RayBlockReason.Reach)
                return null;

            foreach (var g in FindObjectsByType<VRMP.Build.GrabHand>(FindObjectsSortMode.None))
            {
                if (g.Hand != _hand) continue;

                var touched = g.TouchTarget;
                if (touched == null) continue;

                // Same rule as the ray: only things the highlight would have offered —
                // including resolving a group member up to its root, so touching one block
                // of a group deletes the group, exactly as pointing at it does.
                var sel = VRMP.Build.Group.GroupRoot.ResolveSelectable(
                    touched.GetComponentInParent<Selectable>());
                return sel != null ? sel.gameObject : null;
            }

            return null;
        }

        private GameObject RaycastTarget()
        {
            // HandRay stands the ray down when this hand is touching something or aiming
            // at the menu — deleting off either would hit the wrong thing.
            //
            // Only Selectables, so this can never delete something the highlight never
            // offered. Returning the raw collider here made objects without a Selectable
            // deletable while staying visibly dead — the player gets no warning that the
            // thing under the ray is a target.
            // Resolved to the group, like the hover path above: B/Y on one member of a
            // group deletes the group, whichever of the three target sources found it.
            var sel = VRMP.Build.Group.GroupRoot.ResolveSelectable(
                VRMP.Build.HandRay.Cast(_hand, _deleteMask, _maxDistance)
                                  .Get<Selectable>());
            return sel != null ? sel.gameObject : null;
        }

        private void ResolveRefs()
        {
            if (_handT == null && XRRigReference.Instance != null)
                _handT = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
                _listener = ControllerInputListener.For(_hand);
        }
    }
}
