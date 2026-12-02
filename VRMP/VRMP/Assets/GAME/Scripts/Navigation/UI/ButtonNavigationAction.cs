// ButtonNavigationAction.cs
// The buttons inside the navigation panel.
//
// One class with a serialized enum rather than one class per action, matching
// ButtonFloorTool and ButtonCeilingAction. The enum is serialized as an int into the
// canvas prefab, so it is APPEND ONLY — and specifically, `[ Nav Button ].prefab` already
// holds `_action: 0`, so keeping Rebake at 0 makes that existing button the bake button
// with no prefab edit at all.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Navigation
{
    [RequireComponent(typeof(Button))]
    public class ButtonNavigationAction : MonoBehaviour
    {
        public enum Action
        {
            /// <summary>Grow the grid outward from under the player. Kept at 0 because a
            /// prefab already serialises it — see the header.</summary>
            Rebake = 0,

            Clear = 1,
            ToggleOverlay = 2,

            /// <summary>Stop a fill in progress, keeping what it has found. Appended.</summary>
            CancelBake = 3,
        }

        [SerializeField] private Action _action = Action.Rebake;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Run);

        public void Run()
        {
            if (InputGate.Blocked) return;

            var ctrl = GameContext.Get<NavigationController>();
            if (ctrl == null)
            {
                Debug.LogWarning("[VRMP] ButtonNavigationAction: no NavigationController registered.");
                return;
            }

            // While a fill runs — ground OR air — only Cancel does anything. The fill
            // deliberately does NOT hold the input gate (that would make this very button
            // unpressable), so the exclusion has to be here instead.
            if (ctrl.AnyFilling && _action != Action.CancelBake)
            {
                Debug.Log("[VRMP] Navigation: filling — only «скасувати» is available.");
                return;
            }

            switch (_action)
            {
                case Action.Rebake: ctrl.BeginFill(); break;
                case Action.Clear: ctrl.ClearGrid(); break;
                case Action.ToggleOverlay: ctrl.ToggleOverlay(); break;
                case Action.CancelBake: ctrl.CancelFill(); break;
            }

            // Consume the press so the still-held trigger cannot also paint.
            InputGate.Trigger();
        }
    }
}
