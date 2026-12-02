// PhysicalButtonToolLatch.cs
// Keeps a PhysicalButton's latch showing whether a tool is switched on.
//
// This is the intended shape of a latching button, and the reason PhysicalButton refuses
// to latch itself: the cap follows the TOOL, not the press. Press the button, the tool
// toggles (via the relay to its existing UI Button), the tool's own state changes, and
// the cap follows on the next frame. If the tool refuses to turn on, the cap comes back
// up on its own — no special case needed. If the tool is turned off from somewhere else
// entirely (a mode change, a keyboard shortcut, another player), the cap still follows.
//
// A self-latching button would get all of those wrong, and would be wrong in the most
// annoying way: the button says the magnet is on, the magnet says it is off, and nothing
// in the scene tells you which one lied.
//
// SETUP
// On the same object as a PhysicalButton (usually alongside a PhysicalButtonRelay that
// points at the tool's existing UI Button). Pick the tool from the dropdown.

using UnityEngine;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Physical
{
    [RequireComponent(typeof(PhysicalButton))]
    public class PhysicalButtonToolLatch : MonoBehaviour
    {
        [Tooltip("Which tool's on/off state this button displays. The tool registers " +
                 "itself in ToolModes; see IToolMode.cs.")]
        [SerializeField] private ToolModeId _tool = ToolModeId.Magnet;

        [Tooltip("Also stay latched while the mode machine is in one of these modes.\n\n" +
                 "For a button whose meaning changes with context: the ORTHO button " +
                 "toggles snapping in Main, but ENTERS ortho setup from room positioning. " +
                 "While it is in that mode the cap must show that mode, not the snapping " +
                 "state — otherwise pressing it appears to do nothing.")]
        [SerializeField] private InteractionMode[] _alsoLatchedInModes;

        private PhysicalButton _button;

        private void Awake() => _button = GetComponent<PhysicalButton>();

        private bool InLatchedMode()
        {
            if (_alsoLatchedInModes == null || _alsoLatchedInModes.Length == 0) return false;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null) return false;

            for (int i = 0; i < _alsoLatchedInModes.Length; i++)
                if (mgr.Current == _alsoLatchedInModes[i]) return true;

            return false;
        }

        // Polled rather than event-driven: ToolModes is a plain registry with no change
        // notification, and the tools deliberately keep their own toggle vocabulary
        // (MagnetEnabled, OrthoEnabled, ...) rather than a shared event. Polling one bool
        // per button per frame is nothing, and it cannot miss a change made by code that
        // forgot to raise an event — which is exactly the failure this component exists
        // to prevent. SetLatched ignores same-value calls, so this is free when idle.
        //
        // Update, not LateUpdate: PhysicalButton moves the cap in LateUpdate, and the
        // relative order of two LateUpdates on the same object is undefined. Setting the
        // latch a phase earlier means the cap is always drawn at the depth this frame's
        // tool state calls for, instead of lagging it by a frame half the time.
        private void Update() =>
            _button.SetLatched(ToolModes.IsActive(_tool) || InLatchedMode());
    }
}
