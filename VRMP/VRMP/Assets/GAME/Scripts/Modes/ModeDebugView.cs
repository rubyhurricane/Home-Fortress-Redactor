// ModeDebugView.cs
// Simple view that shows the current interaction mode as text (Main/Build/Pause).
// Updates whenever the mode changes.
//
// Put on a debug canvas; assign a TMP_Text.

using UnityEngine;
using TMPro;

namespace VRMP.Modes
{
    public class ModeDebugView : MonoBehaviour
    {
        [SerializeField] private TMP_Text _text;
        [Tooltip("Prefix shown before the mode name.")]
        [SerializeField] private string _label = "Mode: ";

        private InteractionModeManager _mgr;

        private void OnEnable()
        {
            // This view often lives on a prefab spawned at runtime, so the manager
            // may not exist yet. Try now; if absent, Update() keeps trying.
            TryBind();
            if (_mgr == null)
                SetText("Mode: waiting for manager…");
        }

        private void Update()
        {
            if (_mgr == null)
                TryBind();
        }

        private void TryBind()
        {
            var mgr = VRMP.Core.GameContext.Get<InteractionModeManager>();
            if (mgr == null || mgr == _mgr) return;

            _mgr = mgr;
            _mgr.OnModeChanged += Show;
            Show(_mgr.Current); // sync immediately
        }

        private void OnDisable()
        {
            if (_mgr != null)
                _mgr.OnModeChanged -= Show;
            _mgr = null;
        }

        private void Show(InteractionMode mode) => SetText(_label + mode);

        private void SetText(string s)
        {
            if (_text != null) _text.text = s;
        }
    }
}
