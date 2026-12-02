// HideController.cs
// Primary button (A on the right controller) hides the object the ray is on.
//
// WHAT A HIDES, in this order:
//   1. Ray on an object that is part of the selection -> the whole selection.
//   2. Ray on any other object                        -> just that object.
//   3. Ray on nothing                                 -> the selection, if there is one.
// "Object" means a Selectable, resolved up to its group root — exactly what the hover
// highlight offers and what B/Y deletes, so the three always agree on the target.
//
// WHERE IT WORKS: everywhere except the modes and tools listed in the inspector.
// The defaults block Floor and Ceiling, because FloorController / CeilingController
// poll PrimaryButton for their own actions (A cuts holes in the floor, builds the
// ceiling mesh) — the same press must not do both — and Pause. The GROUP tool is
// blocked because hiding its pending picks would leave it merging objects the player
// can no longer see. Everything else (Main, positioning, ortho setup, navigation,
// other tools) can hide.
//
// Also drives HiddenObjects.Enforce once a frame (see that file for why).
//
// SELF-BOOTSTRAPPING: if the scene has no HideController, one is created after the
// scene loads with the default rules, so the mechanic works without scene wiring. To
// change the rules from the inspector, add the component to the scene yourself.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.Core.Undo;
using VRMP.DebugTools;
using VRMP.Modes;

namespace VRMP.Build.Hide
{
    public class HideController : MonoBehaviour
    {
        [Header("Hand whose Primary (A/X) button hides")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;

        [Header("Ray")]
        [Tooltip("Same layers as SelectionController's Select Mask, so A hides what the " +
                 "highlight shows. Room geometry lives on FromHendsRay, not Default.")]
        [SerializeField] private LayerMask _mask = ~0;
        [SerializeField] private float _maxDistance = 20f;

        [Header("Where hiding is NOT allowed")]
        [Tooltip("Modes in which A does not hide. Floor, Ceiling and Navigation use A " +
                 "themselves (Navigation: A erases navigation points).")]
        [SerializeField] private List<InteractionMode> _blockedModes = new()
        {
            InteractionMode.Pause,
            InteractionMode.Floor,
            InteractionMode.Ceiling,
            InteractionMode.Navigation,
        };

        [Tooltip("Tools during which A does not hide, whatever the mode.")]
        [SerializeField] private List<ToolModeId> _blockedTools = new()
        {
            ToolModeId.Group,
        };

        private bool _subscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindAnyObjectByType<HideController>(FindObjectsInactive.Include) != null) return;
            new GameObject(nameof(HideController)).AddComponent<HideController>();
        }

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
            // The listener lives on the local player prefab, which may spawn after us.
            if (_listener == null) { _subscribed = false; ResolveRefs(); Subscribe(); }
        }

        private void LateUpdate() => HiddenObjects.Enforce();

        private void Subscribe()
        {
            if (_subscribed || _listener == null) return;
            _listener.OnButtonChanged += HandleButton;
            _subscribed = true;
        }

        private void HandleButton(string name, bool pressed)
        {
            if (!pressed || name != "Primary") return;
            TryHide();
        }

        /// <summary>Is hiding allowed right now (mode, tools)? Ignores the input gate.</summary>
        public bool Allowed
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                if (mgr != null && _blockedModes.Contains(mgr.Current)) return false;

                foreach (var t in _blockedTools)
                    if (ToolModes.IsActive(t)) return false;

                return true;
            }
        }

        /// <summary>Hide what A is aimed at (see header). Returns true if anything was hidden.</summary>
        public bool TryHide()
        {
            if (InputGate.Blocked || !Allowed) return false;

            // Not mid-gesture: hiding a held or resized object would strand the
            // manipulator on something without colliders.
            if (Busy()) return false;

            var selection = GameContext.Get<SelectionController>();
            var target = ResolveTarget(selection);

            var roots = new List<GameObject>();
            bool targetSelected = target != null && selection != null && selection.IsSelected(target);

            if (target != null && !targetSelected)
            {
                roots.Add(target.gameObject);
            }
            else if (selection != null)
            {
                foreach (var s in selection.Selected)
                    if (s != null && !roots.Contains(s.gameObject)) roots.Add(s.gameObject);
            }

            if (roots.Count == 0) return false;

            // Drop hidden objects from the selection FIRST: the selection drives resize
            // arrows and the manipulator, which must let go before their target
            // disappears — and it puts the material back to Normal, so the object
            // reappears un-highlighted.
            if (selection != null)
                foreach (var r in roots)
                {
                    var sel = r.GetComponent<Selectable>();
                    if (sel != null && selection.IsSelected(sel)) selection.RemoveFromSelection(sel);
                }

            var cmd = new HideObjectsCommand(roots);
            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            InputGate.Trigger();
            Debug.Log($"[VRMP] Hid {cmd.Count} object(s) (undoable).");
            return true;
        }

        /// <summary>
        /// The object under the ray, or null. Same three sources as B/Y deletion
        /// (CancelOrDeleteController.ResolveTarget), so A and B always mean the same thing:
        /// the selection's hover, our own ray (hover only runs in Main, A works in other
        /// modes too), and — when the hand is close enough to mute its ray — what it touches.
        /// </summary>
        private Selectable ResolveTarget(SelectionController selection)
        {
            if (selection != null && selection.Hovered != null)
                return selection.Hovered;

            var byRay = GroupRoot(HandRay.Cast(_hand, _mask, _maxDistance).Get<Selectable>());
            if (byRay != null) return byRay;

            if (HandRay.BlockReason(_hand) != RayBlockReason.Reach) return null;

            foreach (var g in FindObjectsByType<GrabHand>(FindObjectsSortMode.None))
            {
                if (g.Hand != _hand) continue;
                var touched = g.TouchTarget;
                if (touched == null) continue;
                return GroupRoot(touched.GetComponentInParent<Selectable>());
            }

            return null;
        }

        private static Selectable GroupRoot(Selectable s) =>
            VRMP.Build.Group.GroupRoot.ResolveSelectable(s);

        private static bool Busy()
        {
            var manip = GameContext.Get<SelectionManipulator>();
            if (manip != null && manip.IsManipulating) return true;

            var resize = GameContext.Get<VRMP.Build.Resize.ResizeController>();
            if (resize != null && resize.IsDragging) return true;

            foreach (var g in FindObjectsByType<GrabHand>(FindObjectsSortMode.None))
                if (g.IsHolding) return true;

            return false;
        }

        private void ResolveRefs()
        {
            if (_listener != null) return;
            _listener = ControllerInputListener.For(_hand);
        }
    }
}
