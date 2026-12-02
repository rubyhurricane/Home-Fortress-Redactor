// ButtonInteractableSprite.cs
// Shows/hides a highlight sprite in step with this button's interactable flag.
//
// uGUI has no event for Selectable.interactable — nothing fires when it flips, and the
// setter can be poked by anyone (ButtonMergeGroup and ButtonUngroup drive theirs from
// Update, ToolModeButtonGate stomps whole panels at once). So this polls the flag and
// reacts on change; the work only happens on the frames where it actually changed.
//
// IsInteractable() is used rather than the raw `interactable` field so a button that is
// dimmed by a parent CanvasGroup counts as off too — that is what the player sees.

using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Build
{
    [RequireComponent(typeof(Button))]
    public class ButtonInteractableSprite : MonoBehaviour
    {
        [Tooltip("Highlight object toggled with the button's interactable state.")]
        [SerializeField] private GameObject _highlight;

        [Tooltip("ON: highlight is shown while the button IS interactable. " +
                 "OFF: shown while it is NOT (a 'disabled' marker).")]
        [SerializeField] private bool _showWhenInteractable = true;

        private Button _button;

        // Not a bool: the first Update must apply the state whatever it is, and there is no
        // "unset" bool value to force that.
        private bool? _last;

        private void Awake() => _button = GetComponent<Button>();

        private void OnEnable()
        {
            // Re-apply: the button may have changed while this object was hidden.
            _last = null;

            // A missing highlight is a wiring mistake, not a state to cope with: say so
            // loudly here rather than letting Update fail silently or spam the log.
            if (_highlight == null)
                Debug.LogError($"[VRMP] ButtonInteractableSprite on '{name}': no highlight assigned.", this);
        }

        private void Update()
        {
            bool on = _button.IsInteractable();
            if (_last == on) return;

            _last = on;
            _highlight.SetActive(on == _showWhenInteractable);
        }
    }
}
