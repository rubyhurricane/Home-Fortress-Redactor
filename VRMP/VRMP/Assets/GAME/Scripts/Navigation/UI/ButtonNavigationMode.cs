// ButtonNavigationMode.cs
// Toggles navigation mode. Attach to the "Button ROOM LAYOUT Навігація" in the main
// canvas prefab and leave its onClick list EMPTY — the listener is wired here in Awake,
// matching how every other mode button in this project works, and avoiding a
// GUID-fragile inspector reference.
//
// A byte-for-byte analogue of ButtonFloorMode and ButtonCeilingMode: the gate check and
// the trigger afterwards are what stop the still-held press that clicked this button
// from immediately acting on the world.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Navigation
{
    [RequireComponent(typeof(Button))]
    public class ButtonNavigationMode : MonoBehaviour, ISelectedState
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(ToggleNavigation);

        /// <summary>Lit while navigation mode is the current mode (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                return mgr != null && mgr.Current == InteractionMode.Navigation;
            }
        }

        public void ToggleNavigation()
        {
            if (InputGate.Blocked) return;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null)
            {
                Debug.LogWarning("[VRMP] ButtonNavigationMode: no InteractionModeManager registered.");
                return;
            }

            mgr.ToggleNavigation();

            // Consume the press so it cannot also register as a probe.
            InputGate.Trigger();
        }
    }
}
