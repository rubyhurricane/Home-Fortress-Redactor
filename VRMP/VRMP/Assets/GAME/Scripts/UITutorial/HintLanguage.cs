// HintLanguage.cs
// Which language the controller hints are shown in. Not a localization system — just
// the two columns of ControlHints. Remembered between sessions in PlayerPrefs.

using System;
using UnityEngine;

namespace VRMP.UI
{
    public enum HintLang
    {
        Uk = 0,
        En = 1,
    }

    public static class HintLanguage
    {
        private const string PrefKey = "VRMP.HintLanguage";

        private static bool _loaded;
        private static HintLang _current = HintLang.Uk;

        /// <summary>Raised after the language changes.</summary>
        public static event Action<HintLang> Changed;

        public static HintLang Current
        {
            get
            {
                if (!_loaded) Load();
                return _current;
            }
            set
            {
                if (!_loaded) Load();
                if (_current == value) return;
                _current = value;
                try { PlayerPrefs.SetInt(PrefKey, (int)value); PlayerPrefs.Save(); }
                catch (Exception e) { Debug.LogWarning($"[VRMP] HintLanguage: could not save ({e.Message})"); }
                Changed?.Invoke(value);
            }
        }

        public static void Toggle() => Current = Current == HintLang.Uk ? HintLang.En : HintLang.Uk;

        private static void Load()
        {
            _loaded = true;
            try { _current = (HintLang)PlayerPrefs.GetInt(PrefKey, (int)HintLang.Uk); }
            catch (Exception) { _current = HintLang.Uk; }
            if (_current != HintLang.Uk && _current != HintLang.En) _current = HintLang.Uk;
        }

        // Domain reload safety: re-read the pref when entering Play in the editor.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnLoad()
        {
            _loaded = false;
            Changed = null;
        }
    }
}
