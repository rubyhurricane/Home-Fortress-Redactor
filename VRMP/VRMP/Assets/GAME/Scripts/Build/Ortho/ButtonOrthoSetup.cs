// ButtonOrthoSetup.cs
// UI button that toggles the OrthoSetup mode (position/rotate the ortho axis frame).

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Ortho
{
    [RequireComponent(typeof(Button))]
    public class ButtonOrthoSetup : MonoBehaviour
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        // Enter OrthoSetup, or return to Main if already in it.
        public void Toggle()
        {
            if (InputGate.Blocked) return;
            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null) return;

            if (mgr.Current == InteractionMode.OrthoSetup) mgr.EnterMain();
            else mgr.EnterOrthoSetup();
        }
    }
}
