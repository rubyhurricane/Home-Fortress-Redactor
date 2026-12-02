// ModeTransitionController.cs
// Drives transitions between interaction modes based on the Secondary (B/Y) button.
//
// Transition rules:
//   Pause + Y/B  -> one page back in the start menu; from its main page, back to the
//                   open room (StartMenuController.Back). With no room open, nothing.
//
// Almost nothing is a mode any more. Selecting for edit, and now BUILDING, are both
// sub-states of Main: building is simply "BuildManager.CurrentBlock != null", which is
// why you can pick a different block, or grab an existing object, without leaving
// anything first. In Main the Secondary button is the contextual cancel/delete
// (see CancelOrDeleteController) — that is what stops a build. Pause is opened from a
// UI button on the hand menu (ButtonPause).

using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Modes
{
    public class ModeTransitionController : MonoBehaviour
    {
        [Header("Hand whose Secondary (B/Y) button drives transitions")]
        [SerializeField] private HandSide _hand = HandSide.Right;
        [SerializeField] private ControllerInputListener _listener;

        private bool _subscribed;

        private void OnEnable()
        {
            VRMP.Core.GameContext.Register(this);

            ResolveRefs();
            Subscribe();
        }

        private void OnDisable()
        {
            VRMP.Core.GameContext.Unregister(this);

            if (_subscribed && _listener != null)
                _listener.OnButtonChanged -= HandleButton;
            _subscribed = false;
        }

        private void Update()
        {
            if (_listener == null) { ResolveRefs(); Subscribe(); }
        }

        private void Subscribe()
        {
            if (_subscribed || _listener == null) return;
            _listener.OnButtonChanged += HandleButton;
            _subscribed = true;
        }

        // Secondary button = B (right) / Y (left).
        private void HandleButton(string name, bool pressed)
        {
            if (!pressed || name != "Secondary") return;
            if (VRMP.Core.InputGate.Blocked) return; // ignore during the post-action lockout

            var mgr = VRMP.Core.GameContext.Get<InteractionModeManager>();
            if (mgr == null) return;

            switch (mgr.Current)
            {
                // Main is intentionally absent: there the button cancels or deletes
                // (CancelOrDeleteController). Pause has its own UI button.

                case InteractionMode.Pause:
                    // Pause is the start menu now, and at startup there is no room to
                    // go back to — the menu decides whether "back" leaves it.
                    var menu = VRMP.Core.GameContext.Get<StartMenuController>();
                    if (menu != null) menu.Back();
                    else mgr.EnterMain();
                    break;
            }
        }

        private void ResolveRefs()
        {
            if (_listener != null) return;
            _listener = ControllerInputListener.For(_hand);
        }
    }
}
