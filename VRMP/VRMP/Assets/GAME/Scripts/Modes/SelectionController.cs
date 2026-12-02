// SelectionController.cs
// Handles selecting objects for editing — as a standalone system, NOT a mode.
// Runs in Main mode alongside dragging: you can select/re-select an object with
// the trigger while still being able to grab and drag things.
//
// Trigger (by ray) on a Selectable selects it. Selecting a new one replaces the
// current selection (single-select for now; the internal list is ready for
// multi-select later). Hover highlighting is driven here too.
//
// Registers in GameContext so other systems (an edit panel, etc.) can read the
// current selection via GameContext.Get<SelectionController>().

using System.Collections.Generic;
using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;
using VRMP.Core;

namespace VRMP.Modes
{
    public class SelectionController : MonoBehaviour
    {
        [Header("Hand used for selecting (trigger by ray)")]
        [SerializeField] private HandSide _selectHand = HandSide.Right;
        [SerializeField] private ControllerInputListener _selectListener;

        [Header("Selection ray")]
        [SerializeField] private LayerMask _selectMask = ~0;
        [SerializeField] private float _maxDistance = 20f;
        [SerializeField] private float _triggerThreshold = 0.5f;

        // Multi-select ready, but currently only ever holds one.
        private readonly List<Selectable> _selected = new();
        private Selectable _hovered;
        private Transform _hand;
        private bool _triggerWasPressed;

        [Tooltip("Hand movement (m) above which a trigger hold counts as a drag, not a click.")]
        [SerializeField] private float _clickMoveThreshold = 0.03f;
        private Vector3 _pressStartPos;
        private bool _pressMoved;

        // Latched on the press: true when the opening tool owns this click.
        private bool _claimedByOpening;

        // The right trigger is shared with opening-marking. One rule, asked in one place:
        // a click that lands on a WALL while a window/door is armed marks a corner;
        // anything else (a block, an opening marker, empty space) is an ordinary
        // selection. That is what lets the player pick a marker to edit without losing
        // the opening they have armed.
        private bool OpeningClaimsPress()
        {
            var opening = GameContext.Get<VRMP.Build.Openings.OpeningController>();
            return opening != null && opening.WouldMarkCorner();
        }

        /// <summary>The primary (most recent) selected object, or null.</summary>
        public Selectable Primary => _selected.Count > 0 ? _selected[_selected.Count - 1] : null;
        public IReadOnlyList<Selectable> Selected => _selected;
        /// <summary>The Selectable currently under the selection ray, or null.</summary>
        public Selectable Hovered => _hovered;

        private void OnEnable()  => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        private void Update()
        {
            ResolveRefs();
            var mgr = GameContext.Get<InteractionModeManager>();
            if (_selectListener == null || _hand == null) return;

            // The ray stands down, hover included. WHY it stands down decides what happens
            // to the trigger edge, so the two cases are handled apart:
            //
            //  Reach  — hand is inside an object. A ray starting in a collider misses it
            //           and reports whatever is behind, so the highlight would point at
            //           the wrong thing. The edge is CLEARED: this is a fresh grip intent.
            //  MenuUI — the trigger that clicked a menu button is usually still held as
            //           the hand swings off the panel, so the edge is deliberately KEPT;
            //           clearing it would make that same press select whatever the ray
            //           landed on next.
            var block = VRMP.Build.HandRay.BlockReason(_selectHand);
            if (block != VRMP.Build.RayBlockReason.None)
            {
                UpdateHover(null);
                if (block != VRMP.Build.RayBlockReason.MenuUI) _triggerWasPressed = false;
                return;
            }

            // Selection is a Main-mode activity (Pause suppresses it).
            bool inMain = mgr == null || mgr.Current == InteractionMode.Main;
            if (!inMain) { UpdateHover(null); return; }

            // HOVER IS NOT GATED BY PERMISSION — only the click is.
            // Permission says "the trigger belongs to something else right now" (the PIN
            // tool, the opening tool, a resize arrow under the ray). That is a reason not
            // to *select*, but the highlight is the player's cursor: dropping it makes
            // objects look dead while B/Y still deletes them, because that acts on its own
            // ray. Keep the two in agreement.
            UpdateHover(RaycastSelectable());

            bool maySelect =
                VRMP.Core.InteractionPermissions.Allows(VRMP.Core.InteractionAction.SelectForEdit);
            if (!maySelect) { _triggerWasPressed = false; return; }

            // A SHORT CLICK (trigger down then up without moving the hand past a
            // threshold) selects for Edit. A moving hold is a drag/duplicate gesture,
            // handled by GrabHand — so we ignore it here.
            bool pressed = _selectListener.Trigger >= _triggerThreshold;

            if (pressed && !_triggerWasPressed)
            {
                _pressStartPos = _hand.position;   // trigger went down
                _pressMoved = false;

                // This press belongs to opening-marking (a window is armed and the ray is
                // on a wall), so it must not also select. Decided HERE, on the press, not
                // on release: by release the corner is already placed and the ray may have
                // moved off the wall, which would let the selection sneak through.
                _claimedByOpening = OpeningClaimsPress();
            }
            else if (pressed)
            {
                if ((_hand.position - _pressStartPos).sqrMagnitude > _clickMoveThreshold * _clickMoveThreshold)
                    _pressMoved = true;            // moved -> it's a drag, not a click
            }
            else if (!pressed && _triggerWasPressed)
            {
                // Released: select only if it was a click (no movement), not mid-manip,
                // and inputs aren't gated by a recent action.
                var manip = GameContext.Get<SelectionManipulator>();
                bool manipulating = manip != null && manip.IsManipulating;
                if (!_claimedByOpening && !_pressMoved && _hovered != null &&
                    !manipulating && !VRMP.Core.InputGate.Blocked)
                {
                    SelectObject(_hovered);
                    VRMP.Core.InputGate.Trigger(); // 0.2s lockout after a click
                }
            }

            _triggerWasPressed = pressed;
        }

        // Replace current selection with this object (single-select for now).
        private void SelectObject(Selectable target)
        {
            if (target == null || Primary == target) return; // already selected: no-op

            ClearSelection();

            // The hovered object need not be the target: a duplicate is selected while the
            // ray still rests on its SOURCE. Forgetting _hovered without un-hovering it
            // orphans the flag — UpdateHover only clears what _hovered points at, so the
            // source stayed lit once the ray moved on to the copy.
            if (_hovered != null && _hovered != target) _hovered.SetHovered(false);
            target.SetHovered(false);
            _hovered = null;

            _selected.Add(target);
            target.Select();
        }

        public void ClearSelection()
        {
            foreach (var s in _selected)
                if (s != null) s.Deselect();
            _selected.Clear();
        }

        // --- Multi-select -------------------------------------------------------------
        //
        // For a tool that builds up a set of objects rather than picking one (the GROUP
        // tool). Ordinary trigger-clicking still REPLACES the selection — SelectObject is
        // untouched — so nothing else in the game changes behaviour.
        //
        // Beware while a multi-selection is live: Primary is the LAST entry, and systems
        // that act on Primary (ResizeController, SelectionManipulator) would act on
        // whichever member was clicked most recently. The group tool blocks Drag and
        // StickManipulate through InteractionPermissions and ResizeController stands down
        // for it explicitly; a future multi-select tool has to do the same.

        /// <summary>Add to the selection without clearing it.</summary>
        public void AddToSelection(Selectable target)
        {
            if (target == null || _selected.Contains(target)) return;

            // Hand the object over from hover to selection, exactly as SelectObject does —
            // otherwise UpdateHover later reads it as still-hovered and clears the
            // highlight of an object that is in fact selected.
            if (_hovered == target) { target.SetHovered(false); _hovered = null; }

            _selected.Add(target);
            target.Select();
        }

        /// <summary>Remove one object from the selection, leaving the rest.</summary>
        public void RemoveFromSelection(Selectable target)
        {
            if (target == null || !_selected.Remove(target)) return;
            target.Deselect();
        }

        /// <summary>Add if absent, remove if present. Returns true if it is now selected.</summary>
        public bool ToggleSelection(Selectable target)
        {
            if (target == null) return false;

            if (_selected.Contains(target)) { RemoveFromSelection(target); return false; }

            AddToSelection(target);
            return true;
        }

        public bool IsSelected(Selectable target) =>
            target != null && _selected.Contains(target);

        /// <summary>Select an object from another system (e.g. a freshly duplicated block).</summary>
        public void SelectExternally(Selectable target)
        {
            if (target == null) return;

            // A multi-selection belongs to whoever is building it. SelectObject REPLACES
            // the selection, so grabbing or duplicating a block mid-way through assembling
            // a group would silently throw the whole pending set away — the player watches
            // their picks vanish because they nudged something into place.
            //
            // The grab still happens; it just does not also re-point the selection. The
            // owning tool decides what is selected while it is running.
            if (MultiSelectOwned) return;

            SelectObject(target);
        }

        /// <summary>
        /// Is a tool currently building a multi-selection that must not be replaced?
        ///
        /// Asked of the tool registry rather than tracked here, so the selection has no
        /// opinion about which tools exist. A tool that builds a set of objects (the GROUP
        /// tool) sets this simply by being active.
        /// </summary>
        public static bool MultiSelectOwned =>
            VRMP.Core.ToolModes.IsActive(VRMP.Core.ToolModeId.Group);

        // Callers reach here only after the BlockReason gate above, so this shares the
        // frame's cached cast rather than issuing a second one.
        // Resolved through GroupRoot: HandRayResult.Get<T> is GetComponentInParent<T>,
        // which stops at the FIRST Selectable above the collider — a group MEMBER. Clicking
        // any member means the whole group, so the walk continues up to the root. Doing it
        // here fixes hover, click-select and (via CancelOrDeleteController's use of Hovered)
        // deletion, all at once.
        private Selectable RaycastSelectable()
        {
            var cast = VRMP.Build.HandRay.Cast(_selectHand, _selectMask, _maxDistance);
            _hoverPoint = cast.HasHit ? cast.Hit.point : Vector3.zero;
            return VRMP.Build.Group.GroupRoot.ResolveSelectable(cast.Get<Selectable>());
        }

        // Where the selection ray met the hovered object (valid while Hovered != null).
        private Vector3 _hoverPoint;

        /// <summary>The hand whose ray drives hover and click-select.</summary>
        public HandSide SelectHand => _selectHand;

        /// <summary>
        /// The highlighted object and where the ray touches it, or false if nothing is
        /// highlighted. GrabHand clones THIS on a trigger-drag, so what lights up is what
        /// gets copied — its own ray uses a different mask and could disagree.
        /// </summary>
        public bool TryGetHover(out Selectable hovered, out Vector3 point)
        {
            hovered = _hovered;
            point = _hoverPoint;
            return hovered != null;
        }

        private void UpdateHover(Selectable target)
        {
            if (_hovered == target) return;

            if (_hovered != null && !_selected.Contains(_hovered))
                _hovered.SetHovered(false);

            _hovered = target;

            if (_hovered != null && !_selected.Contains(_hovered))
                _hovered.SetHovered(true);
        }

        private void ResolveRefs()
        {
            if (_hand == null && XRRigReference.Instance != null)
                _hand = _selectHand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_selectListener == null)
                _selectListener = ControllerInputListener.For(_selectHand);
        }
    }
}
