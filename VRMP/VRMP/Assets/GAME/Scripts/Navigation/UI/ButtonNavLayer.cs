// ButtonNavLayer.cs
// Switches navigation mode between the ground grid and the flying grid. Every other panel
// button (bake, clear, show/hide, the two brushes) then acts on the chosen grid.
//
// Same self-wiring as ButtonNavTool: leave the Button's onClick list EMPTY.
// Toggle on: one button flips between the two. Toggle off: the button selects _layer, for
// a panel that prefers two separate buttons.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Navigation
{
    [RequireComponent(typeof(Button))]
    public class ButtonNavLayer : MonoBehaviour
    {
        [SerializeField] private bool _toggle = true;
        [SerializeField] private NavLayer _layer = NavLayer.Air;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Select);

        public void Select()
        {
            if (InputGate.Blocked) return;

            var ctrl = GameContext.Get<NavigationController>();
            if (ctrl == null)
            {
                Debug.LogWarning("[VRMP] ButtonNavLayer: no NavigationController registered.");
                return;
            }

            if (_toggle) ctrl.ToggleLayer();
            else ctrl.SetLayer(_layer);

            InputGate.Trigger();
        }
    }
}
