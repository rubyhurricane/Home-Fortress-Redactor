// GroupController.cs
// The GROUP tool mode. While Active:
//   - the right-hand laser hovers selectable objects;
//   - trigger on one adds it to the pending set, trigger again removes it;
//   - the set IS the ordinary multi-selection, so the objects light up in the normal
//     "selected" material and nothing needs a fourth highlight state.
// MERGE and UNGROUP then act on that set from the wrist palette.
//
// The tool itself is the "shift": there is no separate held modifier. Press the physical
// GROUP button (exactly like ORTO) and every trigger click toggles membership; press it
// again and clicking goes back to ordinary single selection.
//
// The world stays usable while Active: objects can still be grabbed, dragged and
// duplicated. Only the trigger CLICK changes meaning — see Forbids. Leaving the mode
// clears the pending set, so a half-finished pick never leaks into Main.
//
// WHAT MAY BE GROUPED is inspector data (_forbidden), not a hardcoded type test: the
// rule "no walls" is a decision about this tool, not a law of the codebase, and it was
// asked for as a setting. Adding a new kind of veto is one enum value and one switch case.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Modes;
using VRMP.Net;

namespace VRMP.Build.Group
{
    /// <summary>A kind of object that may not be put in a group.</summary>
    public enum GroupableVeto
    {
        Wall,           // VRMP.Build.Parallelepiped.WallTag
        Floor,          // VRMP.Build.DraggableFloor
        OpeningMarker,  // VRMP.Build.Openings.OpeningMarker — a view of a hole, not a block

        // An existing group. NOT in the default list: picking a group merges INTO it
        // (MergeGroupCommand flattens it), which is how objects are added to a group and
        // how two groups are joined. List it to forbid that and keep groups final.
        GroupRoot,
    }

    public class GroupController : MonoBehaviour, IInteractionBlocker, IToolMode
    {
        [Header("Ray (right hand)")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;
        [Tooltip("Set this to the SAME layers as SelectionController's select mask. A " +
                 "narrower mask makes picking miss things the highlight is offering.")]
        [SerializeField] private LayerMask _mask = ~0;
        [SerializeField] private float _maxDistance = 20f;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Header("What may be grouped")]
        [Tooltip("An object of any of these kinds is refused. Walls are excluded by " +
                 "listing Wall here — remove it and walls become groupable.")]
        [SerializeField]
        private GroupableVeto[] _forbidden =
        {
            GroupableVeto.Wall,
            GroupableVeto.Floor,
            GroupableVeto.OpeningMarker,
        };

        [Tooltip("Safety cap on how many objects one group may hold. Not meant as a " +
                 "gameplay limit — it is here so a runaway pick cannot build a group of " +
                 "hundreds that the save and the resize bounds then have to carry.")]
        [SerializeField] private int _maxGroupSize = 99;

        [Header("Options")]
        [Tooltip("A block duplicated while this mode is on joins the pending set by " +
                 "itself, so a row can be duplicated straight into a group without " +
                 "clicking each copy. " +
                 "UNDER EVALUATION — flip it here and try both ways. If it turns out to " +
                 "be wanted mid-session rather than set once, it earns a palette toggle; " +
                 "if one setting is simply better, this becomes that setting and the " +
                 "field goes away.")]
        [SerializeField] private bool _autoPickDuplicates = true;

        /// <summary>
        /// Does a freshly duplicated object join the pending set on its own?
        ///
        /// Only meaningful while this mode is active — outside it, duplication follows the
        /// ordinary rule of replacing the selection with the copy.
        ///
        /// Inspector-only for now, deliberately: it is being tried both ways before
        /// deciding whether it deserves a button in the palette. Settable so a debug view
        /// or a future toggle can flip it without this changing shape.
        /// </summary>
        public bool AutoPickDuplicates
        {
            get => _autoPickDuplicates;
            set => _autoPickDuplicates = value;
        }


        public bool Active { get; private set; }

        // --- IToolMode: the shared "is this tool on?" view (see IToolMode.cs). ---
        public ToolModeId ModeId => ToolModeId.Group;
        public bool IsModeActive => Active;
        public void SetModeActive(bool on) => SetActive(on);   // also clears the pending set

        // --- IInteractionBlocker ---
        //
        // This mode is MULTI-SELECT WITH TYPE RULES, not a lockdown. The world stays
        // usable: grip-drag and trigger-drag duplication keep working, because being
        // unable to nudge a block into place while assembling a group is worse than any
        // ambiguity it creates.
        //
        // Only the TRIGGER CLICK is taken over, and only to mean "pick" instead of
        // "select". SpawnBlock goes with it: placing a new block is the other thing a
        // trigger click does, and the two cannot share one press.
        //
        // The reason Drag/Duplicate were once blocked here — that Primary is only the
        // LAST entry of a multi-selection, so grip and stick would act on it — is handled
        // where it actually arises instead: GrabHand no longer rewrites the selection
        // while this mode is on, and StickManipulate stays blocked because it has no
        // target of its own and would silently transform that last-picked entry.
        public bool IsBlocking => Active;
        public bool Forbids(InteractionAction action) =>
            action == InteractionAction.SpawnBlock     ||
            action == InteractionAction.SelectForEdit  ||
            action == InteractionAction.StickManipulate;

        [Tooltip("Hand movement (m) above which a trigger hold counts as a duplicate-drag " +
                 "rather than a pick. Same meaning as SelectionController's threshold.")]
        [SerializeField] private float _clickMoveThreshold = 0.03f;

        private Transform _handT;
        private bool _prevTrigger;
        private Vector3 _pressStartPos;
        private bool _pressMoved;

        private void OnEnable()
        {
            GameContext.Register(this);
            InteractionPermissions.Register(this);
            ToolModes.Register(this);
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            InteractionPermissions.Unregister(this);
            ToolModes.Unregister(this);
        }

        public void Toggle() => SetActive(!Active);

        public void SetActive(bool on)
        {
            if (Active == on) return;
            Active = on;

            if (on)
            {
                // A selection made in Main comes in with the mode, and it never went
                // through TogglePick — so nothing has checked it against the rules. A wall
                // selected before entering would sit in the pending set looking exactly
                // like a legitimate pick and merge like one. Filter it here: entering the
                // mode is the moment the rules start applying, so it is the moment they
                // have to be applied to what is already there.
                DropIneligible();
            }
            else
            {
                // Clearing on the way OUT: a set left standing would be picked up by MERGE
                // after the player has moved on, and the objects would sit there wearing
                // the selected material with no mode to explain it. ToolModeRules and
                // ToolModeButtonGate force this tool off from outside, so this is the only
                // place that cleanup can live.
                GameContext.Get<SelectionController>()?.ClearSelection();
                _prevTrigger = false;
            }
        }

        /// <summary>
        /// Drop anything from the current selection that this mode would not let the
        /// player pick, and anything over the size cap.
        /// </summary>
        private void DropIneligible()
        {
            var sel = GameContext.Get<SelectionController>();
            if (sel == null) return;

            // Copied out first: RemoveFromSelection mutates the list being read.
            var current = new List<Selectable>(sel.Selected);

            int kept = 0;

            for (int i = 0; i < current.Count; i++)
            {
                var s = current[i];
                if (s == null) continue;

                if (IsForbidden(s.transform, out var why))
                {
                    Debug.Log($"[VRMP] Group: dropped '{s.name}' from the selection ({why}).");
                    sel.RemoveFromSelection(s);
                    continue;
                }

                // The cap is normally enforced per pick; a selection carried in from Main
                // never met it, so apply it here too rather than letting the mode start in
                // a state its own rules would have refused.
                int cost = BlockCount(s.transform);
                if (kept + cost > _maxGroupSize)
                {
                    Debug.Log($"[VRMP] Group: dropped '{s.name}' — limit of " +
                              $"{_maxGroupSize} objects.");
                    sel.RemoveFromSelection(s);
                    continue;
                }

                kept += cost;
            }
        }

        /// <summary>The objects picked so far, in pick order.</summary>
        public IReadOnlyList<Selectable> Pending
        {
            get
            {
                var sel = GameContext.Get<SelectionController>();
                return sel != null ? sel.Selected : System.Array.Empty<Selectable>();
            }
        }

        private void Update()
        {
            if (!Active) return;

            ResolveRefs();
            if (_handT == null || _listener == null) return;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr != null && mgr.Current != InteractionMode.Main) return;

            bool trig = _listener.Trigger >= _triggerThreshold;

            // Ray muted (hand inside an object, or aimed at the menu). _prevTrigger is
            // still updated: a trigger held down while clicking a palette button would
            // otherwise read as a fresh press the instant the ray clears the panel, and
            // pick whatever it landed on. Same lesson as SelectionController's MenuUI case.
            var probe = VRMP.Build.HandRay.Cast(_hand, _mask, _maxDistance);
            if (probe.Blocked) { _prevTrigger = trig; return; }

            // A SHORT CLICK picks; a MOVING HOLD is GrabHand's duplicate-drag gesture and
            // must not also pick. The trigger is shared, and the only thing telling the
            // two apart is whether the hand travelled — the same rule SelectionController
            // uses for select-vs-drag, with the same threshold meaning.
            if (trig && !_prevTrigger)
            {
                _pressStartPos = _handT.position;   // trigger down
                _pressMoved = false;
            }
            else if (trig)
            {
                if ((_handT.position - _pressStartPos).sqrMagnitude >
                    _clickMoveThreshold * _clickMoveThreshold)
                    _pressMoved = true;
            }
            else if (_prevTrigger)
            {
                // Released. Pick only if the hand stayed put and nothing else claimed the
                // press (a duplicate-drag in progress owns it).
                bool duplicating = IsDuplicating();

                if (!_pressMoved && !duplicating && !InputGate.Blocked)
                {
                    // Resolved to the group, like every other pointing system: clicking a
                    // block already in a group picks THE WHOLE GROUP, so merging adds to
                    // it. Picking the bare member would quietly pull that one block out of
                    // its group, which is not what pointing at it looks like it does.
                    var hit = GroupRoot.ResolveSelectable(probe.Get<Selectable>());
                    if (hit != null)
                    {
                        TogglePick(hit);
                        InputGate.Trigger();
                    }
                }
            }

            _prevTrigger = trig;
        }

        /// <summary>
        /// Put a freshly duplicated object into the pending set, if auto-pick is on.
        ///
        /// Routed through the same rules as a manual pick rather than added directly: a
        /// duplicate of a forbidden object is still forbidden, and the size cap still
        /// applies. Silent when it refuses — the copy was made either way, and the player
        /// did not ask for it to be picked, so a refusal is not a failure to report.
        /// </summary>
        public static void OfferDuplicate(Selectable copy)
        {
            if (copy == null) return;

            var g = GameContext.Get<GroupController>();
            if (g == null || !g.Active || !g._autoPickDuplicates) return;

            var sel = GameContext.Get<SelectionController>();
            if (sel == null || sel.IsSelected(copy)) return;

            if (g.IsForbidden(copy.transform, out _)) return;

            if (PickedBlockCount(sel.Selected) + BlockCount(copy.transform) > g._maxGroupSize)
                return;

            sel.AddToSelection(copy);
        }

        /// <summary>Add this object to the pending set, or take it back out.</summary>
        public void TogglePick(Selectable target)
        {
            if (target == null) return;

            var sel = GameContext.Get<SelectionController>();
            if (sel == null) return;

            // Already picked: always allow removal, no rules to check.
            if (sel.IsSelected(target)) { sel.RemoveFromSelection(target); return; }

            if (IsForbidden(target.transform, out var why))
            {
                Debug.Log($"[VRMP] Group: '{target.name}' cannot be grouped ({why}).");
                return;
            }

            // Count BLOCKS, not picks. A picked group contributes all of its members to
            // the merge, so counting picks would let a handful of groups blow past the cap
            // by a wide margin.
            int have = PickedBlockCount(sel.Selected);
            int adding = BlockCount(target.transform);

            if (have + adding > _maxGroupSize)
            {
                Debug.Log($"[VRMP] Group: limit of {_maxGroupSize} objects reached " +
                          $"({have} picked, '{target.name}' would add {adding}).");
                return;
            }

            sel.AddToSelection(target);
        }

        /// <summary>How many blocks this pick contributes: a group's members, or 1.</summary>
        private static int BlockCount(Transform t)
        {
            if (t == null) return 0;

            var root = t.GetComponent<GroupRootTag>();
            if (root == null) return 1;

            root.Compact();
            return Mathf.Max(1, root.Members.Count);
        }

        private static int PickedBlockCount(IReadOnlyList<Selectable> picked)
        {
            int n = 0;
            for (int i = 0; i < picked.Count; i++)
                if (picked[i] != null) n += BlockCount(picked[i].transform);
            return n;
        }

        /// <summary>
        /// Is this object of a kind the inspector forbids grouping?
        ///
        /// A PURE PREDICATE — it must not log. It is polled every frame by
        /// ButtonMergeGroup to decide whether the MERGE button is interactable, so a
        /// Debug.Log in here floods the console. The callers that act on a refusal
        /// (TogglePick, DropIneligible, the merge itself) log once, where it means
        /// something.
        /// </summary>
        public bool IsForbidden(Transform t, out GroupableVeto reason)
        {
            reason = default;
            if (t == null) return true;

            for (int i = 0; i < _forbidden.Length; i++)
            {
                bool hit = _forbidden[i] switch
                {
                    // The same test ResizeProfile.ShapeFor uses, so "is it a wall?" has
                    // one answer across the codebase.
                    GroupableVeto.Wall =>
                        t.GetComponent<VRMP.Build.Parallelepiped.WallTag>() != null,

                    GroupableVeto.Floor =>
                        t.GetComponent<VRMP.Build.DraggableFloor>() != null,

                    GroupableVeto.OpeningMarker =>
                        t.GetComponent<VRMP.Build.Openings.OpeningMarker>() != null,

                    GroupableVeto.GroupRoot =>
                        GroupRoot.IsGrouped(t),

                    _ => false,
                };

                if (hit) { reason = _forbidden[i]; return true; }
            }

            // A GROUP is groupable even though it carries no PlacedBlockTag of its own:
            // the merge flattens it and takes its MEMBERS, each of which has one. Checked
            // before the tag test below, which would otherwise reject every group and undo
            // the whole point of allowing this.
            if (t.GetComponent<GroupRootTag>() != null) return false;

            // Only PLACED blocks can be grouped: membership is saved on PlacedBlockTag, so
            // an object without one would be silently dropped from the group by the first
            // save. Refusing it now is the honest version of the same outcome.
            if (t.GetComponent<PlacedBlockTag>() == null)
            {
                reason = GroupableVeto.OpeningMarker;   // closest "not a groupable thing"
                return true;
            }

            return false;
        }

        // Is a hand mid-way through a trigger-drag duplication? That press belongs to it.
        private static bool IsDuplicating()
        {
            foreach (var g in FindObjectsByType<VRMP.Build.GrabHand>(FindObjectsSortMode.None))
                if (g.IsDuplicating) return true;
            return false;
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
