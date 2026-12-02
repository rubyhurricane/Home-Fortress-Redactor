// ButtonPinMode.cs
// UI button that toggles the PIN (fixation) tool mode. Same pattern as the other
// menu buttons (clicked by the hand laser + trigger via HandUIClicker).

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build.Pin
{
    //[RequireComponent(typeof(Button))]
    public class ButtonPinMode : MonoBehaviour
    {
       //private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        public void Toggle()
        {
            if (InputGate.Blocked) { Debug.Log("[VRMP] ButtonPinMode: blocked by InputGate"); return; }

            // Through the rules engine, not pin.Toggle(), so switching PIN on evicts
            // whatever conflicts with it. Falls back to a plain toggle when no
            // ToolModeRules is in the scene.
            bool now = ToolModeRules.Toggle(ToolModeId.Pin);
            Debug.Log($"[VRMP] ButtonPinMode: pin mode now {(now ? "ON" : "OFF")}");
            InputGate.Trigger();
        }
    }
}
