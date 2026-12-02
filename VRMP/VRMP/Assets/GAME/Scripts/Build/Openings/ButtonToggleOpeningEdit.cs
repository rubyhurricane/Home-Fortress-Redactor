// ButtonToggleOpeningEdit.cs
// UI button that shows/hides the selectable opening markers, so existing windows and
// doors can be picked, resized or deleted.
//
// Same pattern as ButtonToggleMagnet.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build.Openings
{
    //[RequireComponent(typeof(Button))]
    public class ButtonToggleOpeningEdit : MonoBehaviour
    {
        //private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        public void Toggle()
        {
            if (InputGate.Blocked) return;

            // Through the rules engine so conflicting tools are switched off with it.
            bool now = ToolModeRules.Toggle(ToolModeId.OpeningEdit);
            Debug.Log($"[VRMP] Opening edit now {(now ? "ON" : "OFF")}");
            InputGate.Trigger();
        }
    }
}
