// UndoButton.cs / RedoButton.cs
// UI buttons that undo / redo the last action. Resolve UndoManager via GameContext
// (works from spawned local-player UI).

using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Core.Undo
{
    [RequireComponent(typeof(Button))]
    public class UndoButton : MonoBehaviour
    {
        [Tooltip("If true this is a Redo button; otherwise Undo.")]
        [SerializeField] private bool _isRedo = false;

        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(Trigger);
        }

        public void Trigger()
        {
            // Every other menu button gates on this; without it a single VR ray click can
            // register more than once and undo several steps at a time.
            if (InputGate.Blocked) return;

            // View-only mode, and MoveCommand replays WORLD poses — undoing under the
            // shrunk dollhouse pivot would drop blocks at full size outside the model.
            if (VRMP.Modes.DollhouseViewController.IsActive) return;

            var mgr = GameContext.Get<UndoManager>();
            if (mgr == null)
            {
                Debug.LogWarning("[VRMP] UndoButton: no UndoManager registered.");
                return;
            }

            if (_isRedo) mgr.Redo();
            else mgr.Undo();

            InputGate.Trigger();
        }
    }
}
