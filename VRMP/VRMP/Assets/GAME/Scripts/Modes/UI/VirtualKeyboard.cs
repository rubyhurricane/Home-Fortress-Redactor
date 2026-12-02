// VirtualKeyboard.cs
// An on-panel keyboard for naming a room: Ukrainian and English layouts, digits, shift,
// space, backspace, OK and cancel. Keys are ordinary UI Buttons, so the hand ray clicks
// them through HandUIClicker like any other menu button.
//
// OUR OWN, NOT THE SYSTEM'S. Quest and PICO each have a system keyboard, reached through
// their own SDKs, and OpenXR offers none — the one APK for both vendors cannot rely on
// either. A TMP_InputField would also try to raise that system keyboard on focus, so the
// field here is plain text with a drawn caret.
//
// THE DEFAULT NAME IS PRE-FILLED and shown dimmed: OK takes it as it is, the first key
// typed replaces it, and backspace clears it. Most rooms will keep "Кімната N".
//
// The first letter is capitalised automatically; shift capitalises the next one only.

using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Modes
{
    public class VirtualKeyboard : MonoBehaviour
    {
        [Tooltip("One key, as all character keys look. Hidden; keys are copies.")]
        [SerializeField] private Button _keyTemplate;
        [Tooltip("One HorizontalLayoutGroup per row of character keys, top to bottom.")]
        [SerializeField] private RectTransform[] _rows;

        [Header("Special keys")]
        [SerializeField] private Button _shift;
        [SerializeField] private Button _language;
        [SerializeField] private Button _space;
        [SerializeField] private Button _backspace;
        [SerializeField] private Button _ok;
        [SerializeField] private Button _cancel;

        [Header("Field")]
        [SerializeField] private TMP_Text _field;
        [SerializeField] private int _maxLength = 24;
        [SerializeField] private float _caretBlink = 0.5f;

        public event Action<string> Submitted;
        public event Action Cancelled;

        // ʼ is the Ukrainian apostrophe (U+02BC), the one that belongs inside a word.
        private static readonly string[] Ukrainian =
        {
            "1234567890",
            "йцукенгшщзхї",
            "фівапролджє",
            "ґячсмитьбюʼ",
        };

        private static readonly string[] English =
        {
            "1234567890",
            "qwertyuiop",
            "asdfghjkl",
            "zxcvbnm-_",
        };

        private readonly List<(Button key, TMP_Text label, char c)> _keys = new();
        private bool _english;
        private bool _shifted;
        private bool _placeholder;
        private string _text = "";
        private string _shown;

        private void Awake()
        {
            _keyTemplate.gameObject.SetActive(false);

            _shift.onClick.AddListener(() => { _shifted = !_shifted; Relabel(); });
            _language.onClick.AddListener(() => { _english = !_english; BuildKeys(); });
            _space.onClick.AddListener(() => Type(' '));
            _backspace.onClick.AddListener(Backspace);
            _ok.onClick.AddListener(() => Submitted?.Invoke(Result()));
            _cancel.onClick.AddListener(() => Cancelled?.Invoke());
        }

        private void Update() => Redraw();

        /// <summary>
        /// Start naming. asPlaceholder: the text is a dimmed default the first key replaces
        /// (a new room); otherwise it is ordinary text to edit letter by letter (a rename).
        /// </summary>
        public void Begin(string text, bool asPlaceholder = true)
        {
            _text = text ?? "";
            if (_text.Length > _maxLength) _text = _text.Substring(0, _maxLength);
            _placeholder = asPlaceholder && _text.Length > 0;
            _shifted = asPlaceholder || _text.Length == 0;
            if (_keys.Count == 0) BuildKeys();
            else Relabel();
            Redraw();
        }

        private string Result()
        {
            string s = _text.Trim();
            return s.Length > 0 ? s : null;
        }

        private void Type(char c)
        {
            if (_placeholder) { _text = ""; _placeholder = false; }
            if (_text.Length >= _maxLength) return;
            if (c == ' ' && (_text.Length == 0 || _text[_text.Length - 1] == ' ')) return;

            _text += _shifted ? char.ToUpperInvariant(c) : c;

            if (_shifted) { _shifted = false; Relabel(); }
        }

        private void Backspace()
        {
            if (_placeholder) { _text = ""; _placeholder = false; }
            else if (_text.Length > 0) _text = _text.Substring(0, _text.Length - 1);

            if (_text.Length == 0 && !_shifted) { _shifted = true; Relabel(); }
        }

        // Rebuilt on a layout switch: the two layouts have rows of different lengths.
        private void BuildKeys()
        {
            foreach (var k in _keys) Destroy(k.key.gameObject);
            _keys.Clear();

            var layout = _english ? English : Ukrainian;
            for (int r = 0; r < _rows.Length && r < layout.Length; r++)
                foreach (char c in layout[r])
                {
                    var key = Instantiate(_keyTemplate, _rows[r]);
                    key.name = $"Key {c}";
                    key.gameObject.SetActive(true);
                    var label = key.GetComponentInChildren<TMP_Text>(true);
                    char typed = c;
                    key.onClick.AddListener(() => Type(typed));
                    _keys.Add((key, label, c));
                }

            var languageLabel = _language.GetComponentInChildren<TMP_Text>(true);
            if (languageLabel != null) languageLabel.text = _english ? "УКР" : "ENG";

            Relabel();
        }

        private void Relabel()
        {
            foreach (var (_, label, c) in _keys)
                if (label != null) label.text = (_shifted ? char.ToUpperInvariant(c) : c).ToString();

            var shiftLabel = _shift.GetComponentInChildren<TMP_Text>(true);
            if (shiftLabel != null) shiftLabel.color = _shifted ? new Color32(0xD8, 0x42, 0x13, 0xFF) : Color.white;
        }

        private void Redraw()
        {
            if (_field == null) return;

            bool caretOn = _caretBlink <= 0f || Mathf.Repeat(Time.unscaledTime, _caretBlink * 2f) < _caretBlink;
            string caret = caretOn ? "<color=#D84213>|</color>" : "<alpha=#00>|";
            string body = _placeholder ? $"<alpha=#80>{Escape(_text)}<alpha=#FF>" : Escape(_text);
            string shown = body + caret;

            // Assigning the same string still makes TMP rebuild its mesh.
            if (shown != _shown) _field.text = _shown = shown;
        }

        // Rich text is on for the caret, so a typed '<' must not open a tag. The keys
        // cannot type one today; this keeps it true if a layout ever can.
        private static string Escape(string s) => s.Replace("<", "<noparse><</noparse>");
    }
}
