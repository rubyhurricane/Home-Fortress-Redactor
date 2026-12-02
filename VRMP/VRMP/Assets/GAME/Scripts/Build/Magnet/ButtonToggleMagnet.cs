// ButtonToggleMagnet.cs
// UI button that toggles MAGNET snapping on/off. Mirrors ButtonToggleOrtho.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build.Magnet
{
    [RequireComponent(typeof(Button))]
    public class ButtonToggleMagnet : MonoBehaviour
    {
        private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        public void Toggle()
        {
            if (InputGate.Blocked) return;

            // Through the rules engine so conflicting tools are switched off with it.
            bool now = ToolModeRules.Toggle(ToolModeId.Magnet);
            Debug.Log($"[VRMP] Magnet now {(now ? "ON" : "OFF")}");
            InputGate.Trigger();
        }
    }
}
