// ButtonToggleOrtho.cs
// The ORTHO button. What it does depends on where the player is, because in room
// positioning the snapping toggle is meaningless — there is nothing to snap yet, the
// room itself is being placed — while aligning the grid to the room is exactly what you
// want to do at that moment.
//
//   Main              -> toggle ORTHO snapping on/off.
//   RoomPositioning   -> enter OrthoSetup (place/rotate the grid).
//   OrthoSetup        -> back to RoomPositioning, but ONLY if that is where we came from;
//                        entered from Main it returns to Main.
//
// The return path is remembered rather than assumed. Hard-coding "OrthoSetup goes back to
// RoomPositioning" would strand a player who reached OrthoSetup from Main in a mode they
// never asked for, and this button is the only way out of OrthoSetup — a wrong guess is
// not a cosmetic bug, it is a trap.
//
// The grid ON/OFF indicator is handled inside OrthoAxes itself.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Ortho
{
    //[RequireComponent(typeof(Button))]
    public class ButtonToggleOrtho : MonoBehaviour
    {
        //private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        // Where OrthoSetup was entered from, so leaving it returns there. Static because
        // the button lives on the local player prefab and may be respawned between the
        // press that enters the mode and the press that leaves it.
        private static InteractionMode _orthoSetupReturnMode = InteractionMode.Main;

        public void Toggle()
        {
            if (InputGate.Blocked) return;

            var mgr = GameContext.Get<InteractionModeManager>();

            // No mode machine: fall back to the plain snapping toggle rather than doing
            // nothing, so the button still works in a scene without one.
            if (mgr == null)
            {
                ToggleSnapping();
                return;
            }

            switch (mgr.Current)
            {
                case InteractionMode.RoomPositioning:
                    _orthoSetupReturnMode = InteractionMode.RoomPositioning;
                    mgr.EnterOrthoSetup();
                    Debug.Log("[VRMP] Ortho button: room positioning -> ortho setup");
                    break;

                case InteractionMode.OrthoSetup:
                    if (_orthoSetupReturnMode == InteractionMode.RoomPositioning)
                    {
                        mgr.EnterRoomPositioning();
                        Debug.Log("[VRMP] Ortho button: ortho setup -> room positioning");
                    }
                    else
                    {
                        mgr.EnterMain();
                        Debug.Log("[VRMP] Ortho button: ortho setup -> main");
                    }
                    _orthoSetupReturnMode = InteractionMode.Main;
                    break;

                default:
                    ToggleSnapping();
                    break;
            }

            // The still-held trigger that pressed this button must not act on the world.
            // SetMode gates too, so the mode branches gate twice — harmless, it just
            // re-arms the same lockout, and one call here covers every path.
            InputGate.Trigger();
        }

        // Through the rules engine so conflicting tools are switched off with it, and so
        // a gate can refuse the toggle outright.
        private static void ToggleSnapping()
        {
            bool now = ToolModeRules.Toggle(ToolModeId.Ortho);
            Debug.Log($"[VRMP] Ortho now {(now ? "ON" : "OFF")}");
        }
    }
}
