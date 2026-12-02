// ButtonAnimatorInt.cs
// Listens to a UI button and writes an int parameter on an Animator — the usual way to
// pick which sub-menu an Animator shows.
//
// One of these per sub-menu button, each with its own _value: the Animator switches to
// whichever state matches the number that was last written.
//
// Unlike MenuManager's bools, nothing here is driven by InteractionMode: this is a plain
// button -> Animator wire, for sub-menus that are not modes. (Sub-menus are sub-states of
// Main, not new InteractionModes — see CLAUDE.md.)
//
// InputGate is respected exactly as the other wrist-palette buttons do it, so the trigger
// pull that opened a menu cannot immediately click through to another one.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build
{
    [RequireComponent(typeof(Button))]
    public class ButtonAnimatorInt : MonoBehaviour, ISelectedState
    {
        [Tooltip("Animator to write to.")]
        [SerializeField] private Animator _animator;

        [Tooltip("Int parameter name in the Animator controller.")]
        [SerializeField] private string _paramIntName = "";

        [Tooltip("The value this button writes.")]
        [SerializeField] private int _value;

        [Tooltip("Log the value on every click. Handy while wiring the controller up.")]
        [SerializeField] private bool _log;

        private Button _button;

        // Hashes beat strings in Animator.SetInteger, and this is resolved once.
        private int _hash;
        private bool _valid;

        private void Awake()
        {
            _button = GetComponent<Button>();
            _button.onClick.AddListener(Apply);

            ResolveParameter();
        }

        // Validate at startup: an Animator silently ignores an unknown parameter, so a typo
        // would just make the button do nothing with no clue why.
        private void ResolveParameter()
        {
            _valid = false;

            if (_animator == null || string.IsNullOrEmpty(_paramIntName))
            {
                Debug.LogError($"[VRMP] ButtonAnimatorInt on '{name}': " +
                               "no animator or no parameter name assigned.", this);
                return;
            }

            if (_animator.runtimeAnimatorController == null)
            {
                Debug.LogError($"[VRMP] ButtonAnimatorInt on '{name}': animator " +
                               $"'{_animator.name}' has no controller.", this);
                return;
            }

            _hash = Animator.StringToHash(_paramIntName);

            foreach (var p in _animator.parameters)
            {
                if (p.type == AnimatorControllerParameterType.Int && p.nameHash == _hash)
                {
                    _valid = true;
                    break;
                }
            }

            if (!_valid)
                Debug.LogError($"[VRMP] ButtonAnimatorInt on '{name}': animator " +
                               $"'{_animator.name}' has no int parameter " +
                               $"'{_paramIntName}'.", this);
        }

        /// <summary>
        /// Lit while the Animator shows this button's sub-menu (SelectedOutline). The
        /// parameter is read back rather than remembered, so the tab the menu opens on is
        /// lit before anything has been clicked.
        /// </summary>
        public bool IsSelected
        {
            get
            {
                return _valid && _animator != null && _animator.isActiveAndEnabled &&
                       _animator.GetInteger(_hash) == _value;
            }
        }

        /// <summary>Writes the parameter. Also callable from an onClick slot in the inspector.</summary>
        public void Apply()
        {
            if (InputGate.Blocked) return;
            if (!_valid) return;

            _animator.SetInteger(_hash, _value);

            if (_log) Debug.Log($"[VRMP] ButtonAnimatorInt '{name}': {_paramIntName} = {_value}");

            InputGate.Trigger();
        }
    }
}
