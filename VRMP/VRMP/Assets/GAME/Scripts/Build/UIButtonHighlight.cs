// UIButtonHighlight.cs
// Makes a UI button's states obvious in VR: BLUE on hover, YELLOW while pressed,
// back to its own original colour otherwise.
//
// Unity's stock ColorBlock defaults are useless in a headset — highlighted is 0.96 grey
// against a normal of 1.0, a difference you cannot see at arm's length through a lens.
// This component overwrites the button's ColorBlock at startup, keeping whatever normal
// colour that button was authored with so each icon keeps its own look.
//
// It drives Button.colors rather than poking the Image directly, so the existing
// hover/press events from HandUIClicker keep working exactly as they do for a mouse.
//
// The press flash is held for a moment (see _pressHoldSeconds): HandUIClicker sends
// pointerDown and pointerUp in the SAME frame, so without that the yellow would last one
// frame and never be seen.
//
// THE BUTTON LETS GO AFTER THE FLASH. Selectable.OnPointerDown makes the pressed button
// the EventSystem's selected object, and Unity ranks Selected above Highlighted and
// Normal — so a clicked button used to stay lit until something else was clicked, and
// read as "still pressed". There is no keyboard/gamepad navigation in this game, so
// nothing needs that selection: once the flash ends the button is deselected and falls
// back to blue (ray still on it) or its own colour. The orange "this is the current
// choice" frame is a different thing (ISelectedState + SelectedOutline) and is untouched.

using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VRMP.Build
{
    [RequireComponent(typeof(Button))]
    public class UIButtonHighlight : MonoBehaviour,
        IPointerDownHandler, IPointerEnterHandler, IPointerExitHandler
    {
        [Tooltip("Colour while the ray is on the button.")]
        [SerializeField] private Color _hoverColor = new(0.25f, 0.65f, 1f, 1f);   // blue

        [Tooltip("Colour while the button is being pressed.")]
        [SerializeField] private Color _pressedColor = new(1f, 0.85f, 0.15f, 1f); // yellow

        [Tooltip("Keep the pressed colour visible for at least this long. The hand " +
                 "clicker presses and releases in one frame, so 0 would never be seen.")]
        [SerializeField] private float _pressHoldSeconds = 0.18f;

        [Tooltip("Instant colour changes; stock Unity fades over 0.1s which reads as mush in VR.")]
        [SerializeField] private float _fadeDuration = 0f;

        private Button _button;
        private Color _originalNormal;
        private Coroutine _flash;

        private void Awake()
        {
            _button = GetComponent<Button>();

            // Keep the button's authored colour as "normal" — buttons in this project are
            // individually tinted, and forcing them all to white would flatten the menu.
            _originalNormal = _button.colors.normalColor;

            ApplyColors();
        }

        private void OnEnable()
        {
            // A rebuild (or someone editing colours at runtime) shouldn't lose our scheme.
            if (_button != null) ApplyColors();
        }

        private void ApplyColors()
        {
            var c = _button.colors;
            c.normalColor = _originalNormal;
            c.highlightedColor = _hoverColor;
            c.pressedColor = _pressedColor;
            // A pressed button is Selected for exactly the flash's length (Release() ends it),
            // and Selectable repaints Selected on pointerUp — in the same frame as the press.
            // Selected in the hover blue would paint over the yellow flash at once.
            c.selectedColor = _pressedColor;
            c.fadeDuration = _fadeDuration;
            _button.colors = c;

            // ColorTint is what makes any of this visible; SpriteSwap/None would ignore it.
            _button.transition = Selectable.Transition.ColorTint;
        }

        // Track hover ourselves: Selectable.currentSelectionState is protected, and after
        // the press flash we need to know whether to return to blue or to the base colour.
        private bool _hovering;

        public void OnPointerEnter(PointerEventData eventData) => _hovering = true;
        public void OnPointerExit(PointerEventData eventData) => _hovering = false;

        // Hold the pressed colour long enough to register, then settle back to
        // hover/normal.
        public void OnPointerDown(PointerEventData eventData)
        {
            if (!isActiveAndEnabled) return;
            if (_flash != null) StopCoroutine(_flash);
            _flash = StartCoroutine(FlashPressed());
        }

        private IEnumerator FlashPressed()
        {
            var img = _button.targetGraphic;

            if (img != null && _pressHoldSeconds > 0f)
            {
                img.canvasRenderer.SetColor(_pressedColor);
                yield return new WaitForSeconds(_pressHoldSeconds);
            }
            else
            {
                // Still wait a frame: the Selectable selects itself in this same
                // pointerDown, after or before us depending on component order.
                yield return null;
            }

            Release();

            if (img != null)
                img.canvasRenderer.SetColor(_hovering ? _hoverColor : _originalNormal);

            _flash = null;
        }

        // Drop the EventSystem selection the press gave this button (see the header), so
        // its state goes back to Highlighted/Normal instead of staying Selected.
        private void Release()
        {
            var es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject == gameObject && !es.alreadySelecting)
                es.SetSelectedGameObject(null);
        }

        private void OnDisable()
        {
            // A button hidden mid-flash (the click opened another page) must not stay
            // selected either, or it comes back lit.
            if (_flash != null)
            {
                StopCoroutine(_flash);
                _flash = null;
            }
            Release();
        }
    }
}
