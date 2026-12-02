// ButtonShowHidden.cs
// Wrist-palette button: "Show hidden" — clears the hidden flag from every object hidden
// with A. A plain button, NOT a toggle: it only ever shows; hiding is A's job.
// Works in every mode (it never hides anything, so no mode can be hurt by it).
// Greyed out while nothing is hidden.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Core.Undo;

namespace VRMP.Build.Hide
{
    [RequireComponent(typeof(Button))]
    public class ButtonShowHidden : MonoBehaviour
    {
        private Button _button;

        private void Awake()
        {
            _button = GetComponent<Button>();
            _button.onClick.AddListener(ShowAll);
        }

        private void Update()
        {
            if (_button != null) _button.interactable = HiddenObjects.Count > 0;
        }

        public void ShowAll()
        {
            if (InputGate.Blocked) return;
            if (HiddenObjects.Count == 0) return;

            var cmd = new ShowAllHiddenCommand();
            var undo = GameContext.Get<UndoManager>();
            if (undo != null) undo.Execute(cmd); else cmd.Execute();

            Debug.Log($"[VRMP] Showed {cmd.Count} hidden object(s) (undoable).");
            InputGate.Trigger();
        }
    }
}
