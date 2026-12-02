// MenuManager.cs
// Shows the menu panel that matches the current interaction mode and hides the rest.
//
// Fill the _menus list with one entry per mode (mode -> panel GameObject).
// When the mode changes, only the matching panel is active.
//
// It also drives Animator bool parameters per mode (_animations), so a panel can slide or
// fade instead of popping. Each entry names one Animator + one bool; on a mode change every
// entry is written — the ones whose mode matches get `value`, the rest get the opposite.
// That way one "IsOpen" bool per menu opens the active panel and closes all the others
// without needing a second entry for the off case.
//
// _hideInModes switches whole parts of the menu off in some modes — the start menu
// (Pause) is a panel of its own, and the hand menu's build buttons, undo and grouping
// would only be clutter beside it.
//
// Robust to runtime spawning: if the InteractionModeManager isn't ready yet
// (e.g. this menu lives on a spawned prefab), it keeps trying until it binds.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Modes
{
    public class MenuManager : MonoBehaviour
    {
        [Serializable]
        public struct MenuEntry
        {
            public InteractionMode mode;
            public GameObject panel;
        }

        [Serializable]
        public struct HiddenEntry
        {
            public InteractionMode mode;
            public List<GameObject> objects;
        }

        [Serializable]
        public class MenuAnimationEntry
        {
            public InteractionMode mode;

            public Animator animator;
            public string paramBoolName = "";

            [Tooltip("Value written while this entry's mode is current. The opposite is " +
                     "written while it is not.")]
            public bool value = true;

            // Hashes beat strings in Animator.SetBool, and this is resolved once instead of
            // on every mode change.
            [NonSerialized] public int hash;
            [NonSerialized] public bool valid;
        }

        [Tooltip("One panel per mode. Modes without an entry simply show nothing.")]
        [SerializeField] private List<MenuEntry> _menus = new();

        [Tooltip("Objects switched off while the mode is current, and back on otherwise. " +
                 "For parts of the menu that are not one mode's panel.")]
        [SerializeField] private List<HiddenEntry> _hideInModes = new();

        [Tooltip("Animator bools driven by the current mode. Optional — leave empty for " +
                 "plain SetActive menus.")]
        [SerializeField] private List<MenuAnimationEntry> _animations = new();

        [Tooltip("ON: panels listed in _animations are left active so their close " +
                 "animation can actually play — the Animator alone hides them. " +
                 "OFF: SetActive still hides them the instant the mode changes, which " +
                 "cuts any close animation short.")]
        [SerializeField] private bool _animatedPanelsStayActive;

        private InteractionModeManager _mgr;

        private void Awake()
        {
            ResolveAnimations();
        }

        private void OnEnable()
        {
            TryBind();
        }

        // Validate once at startup: a typo in paramBoolName is otherwise silent (Animator
        // logs nothing for an unknown bool), and the menu would just never animate.
        private void ResolveAnimations()
        {
            foreach (var a in _animations)
            {
                if (a == null) continue;

                a.valid = false;

                if (a.animator == null || string.IsNullOrEmpty(a.paramBoolName))
                {
                    Debug.LogError($"[VRMP] MenuManager on '{name}': animation entry for " +
                                   $"{a.mode} has no animator or no parameter name.", this);
                    continue;
                }

                a.hash = Animator.StringToHash(a.paramBoolName);
                a.valid = HasBool(a.animator, a.hash);

                if (!a.valid)
                    Debug.LogError($"[VRMP] MenuManager on '{name}': animator " +
                                   $"'{a.animator.name}' has no bool '{a.paramBoolName}'.", this);
            }
        }

        private static bool HasBool(Animator animator, int hash)
        {
            // No Animator.HasParameter(hash) exists, so scan. Only runs at startup.
            // A controller-less Animator reports zero parameters rather than throwing.
            if (animator.runtimeAnimatorController == null) return false;

            foreach (var p in animator.parameters)
                if (p.type == AnimatorControllerParameterType.Bool && p.nameHash == hash)
                    return true;

            return false;
        }

        private void Update()
        {
            if (_mgr == null) TryBind();
        }

        private void OnDisable()
        {
            if (_mgr != null)
                _mgr.OnModeChanged -= ShowFor;
            _mgr = null;
        }

        private void TryBind()
        {
            var mgr = VRMP.Core.GameContext.Get<InteractionModeManager>();
            if (mgr == null || mgr == _mgr) return;

            _mgr = mgr;
            _mgr.OnModeChanged += ShowFor;
            ShowFor(_mgr.Current); // sync immediately
            
        }

        private void ShowFor(InteractionMode mode)
        {
            foreach (var entry in _menus)
            {
                if (entry.panel == null) continue;

                bool show = entry.mode == mode;

                // An animated panel that gets SetActive(false) can never play its close
                // animation — it stops existing on the same frame. Leave it on and let the
                // Animator do the hiding.
                if (!show && _animatedPanelsStayActive && IsAnimated(entry.mode))
                {
                    entry.panel.SetActive(true);
                    continue;
                }

                entry.panel.SetActive(show);
            }

            // Hide first, then show: an object listed under several modes stays hidden in
            // any of them.
            foreach (var entry in _hideInModes)
            {
                if (entry.objects == null || entry.mode == mode) continue;
                foreach (var go in entry.objects)
                    if (go != null) go.SetActive(true);
            }
            foreach (var entry in _hideInModes)
            {
                if (entry.objects == null || entry.mode != mode) continue;
                foreach (var go in entry.objects)
                    if (go != null) go.SetActive(false);
            }

            foreach (var a in _animations)
            {
                if (a == null || !a.valid) continue;

                // Matching mode gets `value`; every other entry gets the opposite, so one
                // bool per menu is enough to open one panel and close the rest.
                a.animator.SetBool(a.hash, a.mode == mode ? a.value : !a.value);
            }
        }

        private bool IsAnimated(InteractionMode mode)
        {
            foreach (var a in _animations)
                if (a != null && a.valid && a.mode == mode) return true;

            return false;
        }
    }
}
