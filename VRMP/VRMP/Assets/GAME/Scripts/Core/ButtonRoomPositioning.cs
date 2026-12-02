// ButtonRoomPositioning.cs
// The "Вирівнювання" button in the hand menu's left column: toggles room positioning,
// switching from any other mode through Main (InteractionModeManager.SwitchPanelMode).
//
// Lit through the whole alignment, OrthoSetup included — the ORTHO button in this panel
// steps into the grid setup and back, and the column must not go dark in between.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Save
{
    [RequireComponent(typeof(Button))]
    public class ButtonRoomPositioning : MonoBehaviour, ISelectedState
    {
        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(RoomPositioning);
        }

        /// <summary>Lit while room or grid alignment is the current mode (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                return mgr != null && (mgr.Current == InteractionMode.RoomPositioning ||
                                       mgr.Current == InteractionMode.OrthoSetup);
            }
        }

        // Resolved via GameContext so it works from the spawned local-player UI.
        public void RoomPositioning()
        {
            if (InputGate.Blocked) return;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null)
            {
                Debug.LogWarning("[VRMP] ButtonRoomPositioning: no InteractionModeManager registered.");
                return;
            }

            mgr.ToggleRoomPositioning();

            // Consume the press so the still-held trigger cannot grab the room at once.
            InputGate.Trigger();
        }
    }
}
