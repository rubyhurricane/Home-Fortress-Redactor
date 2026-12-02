// ButtonCeilingAction.cs
// The buttons inside the ceiling panel: close the contour, or throw it away.
//
// Both are also reachable from the controller — A/X builds the mesh from the contour,
// and B/Y cancels it — but a menu button is what makes the actions discoverable. (Closing
// by tapping the first bead again is deliberately gone: at a room corner two walls put
// beads at almost the same place, and which one the ray finds is luck.)
//
// One class with a serialized enum rather than two classes, matching ButtonFloorTool and
// ButtonFloorStorey. The enum is serialized as an int into the canvas prefab, so it is
// APPEND ONLY, for the same reason FloorTool is.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Ceiling
{
    [RequireComponent(typeof(Button))]
    public class ButtonCeilingAction : MonoBehaviour
    {
        public enum Action
        {
            Close = 0,    // finish the ring and build the panel
            Cancel = 1,   // discard the ring in progress
        }

        [SerializeField] private Action _action = Action.Close;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Run);

        public void Run()
        {
            if (InputGate.Blocked) return;

            var ctrl = GameContext.Get<CeilingController>();
            if (ctrl == null)
            {
                Debug.LogWarning("[VRMP] ButtonCeilingAction: no CeilingController registered.");
                return;
            }

            switch (_action)
            {
                case Action.Close:  ctrl.CloseContour(); break;
                case Action.Cancel: ctrl.CancelContour(); break;
            }

            // Consume the press so the still-held trigger cannot also act on the world.
            InputGate.Trigger();
        }
    }
}
