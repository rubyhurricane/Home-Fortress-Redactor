// ButtonInteractableSpriteSwap.cs
// Swaps this button's own sprite in step with its interactable flag.
//
// The sibling of ButtonInteractableSprite: same polling, but instead of toggling a
// separate highlight object it re-points the button's Image at one of two sprites.
//
// WHY NOT Selectable.Transition.SpriteSwap
//   Unity's built-in SpriteSwap has a Disabled Sprite slot that does exactly this, but
//   UIButtonHighlight forces transition = ColorTint on the buttons in this project (VR
//   needs the strong hover/press tints), and a Selectable only runs one transition mode.
//   Setting the sprite directly sidesteps that: the ColorTint keeps working on top.
//
// IsInteractable() is used rather than the raw `interactable` field so a button that is
// dimmed by a parent CanvasGroup counts as off too — that is what the player sees.

using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Build
{
    [RequireComponent(typeof(Button))]
    public class ButtonInteractableSpriteSwap : MonoBehaviour
    {
        [Tooltip("Sprite shown while the button IS interactable.")]
        [SerializeField] private Sprite _enabledSprite;

        [Tooltip("Sprite shown while the button is NOT interactable.")]
        [SerializeField] private Sprite _disabledSprite;

        private Button _button;
        private Image _image;

        // Not a bool: the first Update must apply the state whatever it is, and there is no
        // "unset" bool value to force that.
        private bool? _last;

        private void Awake()
        {
            _button = GetComponent<Button>();

            // targetGraphic, not GetComponent<Image>: the button's visual is often a child
            // (icon inside a frame), and targetGraphic is the one Unity itself tints.
            _image = _button.targetGraphic as Image;
        }

        private void OnEnable()
        {
            // Re-apply: the button may have changed while this object was hidden.
            _last = null;

            // Missing wiring is a setup mistake, not a state to cope with: say so loudly
            // here rather than letting Update fail silently or spam the log.
            if (_image == null)
                Debug.LogError($"[VRMP] ButtonInteractableSpriteSwap on '{name}': " +
                               "the button's Target Graphic is not an Image.", this);
            else if (_enabledSprite == null || _disabledSprite == null)
                Debug.LogError($"[VRMP] ButtonInteractableSpriteSwap on '{name}': " +
                               "both sprites must be assigned.", this);
        }

        private void Update()
        {
            bool on = _button.IsInteractable();
            if (_last == on) return;

            _last = on;
            _image.sprite = on ? _enabledSprite : _disabledSprite;
        }
    }
}
