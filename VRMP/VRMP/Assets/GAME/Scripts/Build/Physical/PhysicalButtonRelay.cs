// PhysicalButtonRelay.cs
// Makes a PhysicalButton fire an existing UI Button's onClick.
//
// WHY THIS EXISTS
// Every action in this game is already wired to a UnityEngine.UI.Button: ButtonPause,
// SaveRoomButton, ButtonToggleMagnet, LoadRoomButton, the block menu, and so on — each
// one does `GetComponent<Button>().onClick.AddListener(...)` in its own Awake. Making
// those actions pressable by hand should not mean rewriting any of them, and definitely
// not duplicating their logic into UnityEvents in the inspector where it would drift out
// of sync with the code.
//
// So a physical button can simply point at the flat UI button it stands for, and the
// press invokes that button's onClick. All existing behaviour — including the InputGate
// debounce those handlers do themselves — runs unchanged.
//
// Put this next to a PhysicalButton and assign Target.

using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VRMP.Build.Physical
{
    [RequireComponent(typeof(PhysicalButton))]
    public class PhysicalButtonRelay : MonoBehaviour
    {
        [Tooltip("The UI Button whose action this physical button performs. Its onClick " +
                 "listeners run exactly as if the button had been clicked with the ray.")]
        [SerializeField] private Button _target;

        [Tooltip("Also send pointerDown/up/click, so UIButtonHighlight and anything else " +
                 "listening for pointer events on the target reacts as usual. Turn off if " +
                 "the flat button is hidden and its highlight would be wasted work.")]
        [SerializeField] private bool _sendPointerEvents = true;

        private PhysicalButton _button;

        private void Awake()
        {
            _button = GetComponent<PhysicalButton>();
            _button.Pressed += OnPressed;
        }

        // Unsubscribe on destroy: PhysicalButton holds the delegate, and a relay destroyed
        // with its menu would otherwise keep a dead component alive through that reference.
        private void OnDestroy()
        {
            if (_button != null) _button.Pressed -= OnPressed;
        }

        private void OnPressed(DebugTools.HandSide hand)
        {
            if (_target == null)
            {
                Debug.LogWarning($"[VRMP] PhysicalButtonRelay on '{name}': no target Button " +
                                 "assigned, press does nothing.", this);
                return;
            }

            // An uninteractable target is a disabled action — respect it, exactly as the
            // ray clicker does.
            if (!_target.interactable || !_target.gameObject.activeInHierarchy)
            {
                VRMP.Build.Fx.ActionSfx.Invalid(transform.position);
                return;
            }

            if (_sendPointerEvents && EventSystem.current != null)
            {
                var data = new PointerEventData(EventSystem.current);
                var go = _target.gameObject;
                ExecuteEvents.Execute(go, data, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(go, data, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(go, data, ExecuteEvents.pointerClickHandler);
                return;     // pointerClick already raises onClick; invoking again double-fires
            }

            _target.onClick.Invoke();
        }
    }
}
