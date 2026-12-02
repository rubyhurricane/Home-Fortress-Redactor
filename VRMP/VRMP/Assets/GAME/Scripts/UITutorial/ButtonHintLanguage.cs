// ButtonHintLanguage.cs
// UI button that switches the controller hints between Ukrainian and English.
// Optional label shows the language you would switch TO.

using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.UI
{
    [RequireComponent(typeof(Button))]
    public class ButtonHintLanguage : MonoBehaviour
    {
        [SerializeField] private TMP_Text _label;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Toggle);

        private void OnEnable()
        {
            HintLanguage.Changed += OnChanged;
            OnChanged(HintLanguage.Current);
        }

        private void OnDisable() => HintLanguage.Changed -= OnChanged;

        public void Toggle()
        {
            if (InputGate.Blocked) return; // debounce rapid menu clicks
            HintLanguage.Toggle();
            InputGate.Trigger();
        }

        private void OnChanged(HintLang lang)
        {
            if (_label != null) _label.text = lang == HintLang.Uk ? "EN" : "UA";
        }
    }
}
