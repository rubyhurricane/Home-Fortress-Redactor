// ButtonDollhouseView.cs
// Toggles the view-only dollhouse. Attach to a button on the hand palette and leave its
// onClick list EMPTY — the listener is wired here in Awake, like every other mode button.
//
// Same shape as ButtonFloorMode: the gate check and the trigger afterwards stop the
// still-held press that clicked this button from acting on the world.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Modes
{
    [RequireComponent(typeof(Button))]
    public class ButtonDollhouseView : MonoBehaviour, ISelectedState
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(ToggleDollhouse);

        /// <summary>Lit while the dollhouse view is the current mode (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var mgr = GameContext.Get<InteractionModeManager>();
                return mgr != null && mgr.Current == InteractionMode.DollhouseView;
            }
        }

        public void ToggleDollhouse()
        {
            if (InputGate.Blocked) return;

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null)
            {
                Debug.LogWarning("[VRMP] ButtonDollhouseView: no InteractionModeManager registered.");
                return;
            }

            // Entering an empty room would only show nothing; leaving is always allowed.
            if (mgr.Current != InteractionMode.DollhouseView)
            {
                var view = GameContext.Get<DollhouseViewController>();
                if (view == null)
                {
                    Debug.LogWarning("[VRMP] ButtonDollhouseView: no DollhouseViewController in the scene.");
                    return;
                }
                if (!view.HasHouse())
                {
                    Debug.Log("[VRMP] Dollhouse: nothing built yet.");
                    return;
                }
            }

            mgr.ToggleDollhouseView();
            InputGate.Trigger();
        }
    }
}
