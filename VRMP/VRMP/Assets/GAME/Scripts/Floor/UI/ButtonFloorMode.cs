// ButtonFloorMode.cs
// Toggles floor-sculpting mode. Attach to the existing "Button ROOM LAYOUT
// Підлога" in the main canvas prefab and leave its onClick list EMPTY — the
// listener is wired here in Awake, matching how every other mode button in this
// project works, and avoiding a GUID-fragile inspector reference.
//
// Modelled on ButtonPause rather than ButtonRoomPositioning: the gate check and
// the trigger afterwards are what stop the still-held press that clicked this
// button from immediately acting on the world.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Floor
{
    [RequireComponent(typeof(Button))]
    public class ButtonFloorMode : MonoBehaviour, ISelectedState
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(ToggleFloor);

        /// <summary>Lit while floor mode is the current mode (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                return mgr != null && mgr.Current == InteractionMode.Floor;
            }
        }

        public void ToggleFloor()
        {
            if (InputGate.Blocked) return;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null)
            {
                Debug.LogWarning("[VRMP] ButtonFloorMode: no InteractionModeManager registered.");
                return;
            }

            mgr.ToggleFloor();

            // Consume the press so it cannot also register as a sculpting action.
            InputGate.Trigger();
        }
    }
}
