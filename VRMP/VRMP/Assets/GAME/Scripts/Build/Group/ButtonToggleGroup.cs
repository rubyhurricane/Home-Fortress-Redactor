// ButtonToggleGroup.cs
// UI button that toggles the GROUP tool on/off. Mirrors ButtonToggleMagnet.
//
// The physical in-game GROUP button drives this one through a PhysicalButtonRelay, so
// both surfaces run the same code path — including the InputGate debounce.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build.Group
{
    //[RequireComponent(typeof(Button))]
    public class ButtonToggleGroup : MonoBehaviour
    {
       // private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        public void Toggle()
        {
            if (InputGate.Blocked) return;

            // Through the rules engine so conflicting tools are switched off with it —
            // PIN and the opening tool both claim the same trigger.
            bool now = ToolModeRules.Toggle(ToolModeId.Group);
            Debug.Log($"[VRMP] Group mode now {(now ? "ON" : "OFF")}");
            InputGate.Trigger();
        }
    }
}
