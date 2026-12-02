// ButtonCeilingMode.cs
// Toggles ceiling mode. Attach to the "Button ROOM LAYOUT Стеля" in the main canvas
// prefab and leave its onClick list EMPTY — the listener is wired here in Awake, matching
// how every other mode button in this project works, and avoiding a GUID-fragile
// inspector reference.
//
// A byte-for-byte analogue of ButtonFloorMode: the gate check and the trigger afterwards
// are what stop the still-held press that clicked this button from immediately acting on
// the world.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Ceiling
{
    [RequireComponent(typeof(Button))]
    public class ButtonCeilingMode : MonoBehaviour, ISelectedState
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(ToggleCeiling);

        /// <summary>Lit while ceiling mode is the current mode (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                return mgr != null && mgr.Current == InteractionMode.Ceiling;
            }
        }

        public void ToggleCeiling()
        {
            if (InputGate.Blocked) return;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null)
            {
                Debug.LogWarning("[VRMP] ButtonCeilingMode: no InteractionModeManager registered.");
                return;
            }

            mgr.ToggleCeiling();

            // Consume the press so it cannot also register as a contour point.
            InputGate.Trigger();
        }
    }
}
