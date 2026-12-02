// ButtonPause.cs
// UI button that opens the pause menu — the start menu (StartMenuController). It is the
// МЕНЮ button on the hand menu.
//
// Pause used to be opened with the Secondary (B/Y) button from Main, but that button is
// now the contextual cancel/delete (see CancelOrDeleteController), so pause moved here.
// Toggles, so the same button also closes the menu.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Modes;

namespace VRMP.Core
{
    [RequireComponent(typeof(Button))]
    public class ButtonPause : MonoBehaviour
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(TogglePause);

        public void TogglePause()
        {
            if (InputGate.Blocked) return; // debounce rapid menu clicks

            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null) { Debug.LogWarning("[VRMP] ButtonPause: no InteractionModeManager"); return; }

            if (mgr.Current == InteractionMode.Pause) mgr.EnterMain();
            else mgr.EnterPause();

            InputGate.Trigger();
        }
    }
}
