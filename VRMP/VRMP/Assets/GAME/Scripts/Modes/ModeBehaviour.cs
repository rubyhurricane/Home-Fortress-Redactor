// ModeBehaviour.cs
// Base component that is active only in selected interaction modes.
//
// Pick which modes this behaviour should be active in (the _activeModes mask),
// add it next to (or as a base of) a system you want gated by mode. When the mode
// changes, OnModeEntered/OnModeExited fire and IsActiveInCurrentMode updates.
//
// Subclass it, or use it standalone to enable/disable target components/objects.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Modes
{
    public class ModeBehaviour : MonoBehaviour
    {
        [Header("Active in which modes")]
        [SerializeField] private List<InteractionMode> _activeModes = new() { InteractionMode.Main };

        [Header("Optional: objects to toggle with this behaviour's active state")]
        [SerializeField] private List<GameObject> _toggleObjects = new();

        public bool IsActiveInCurrentMode { get; private set; }

        private InteractionModeManager _mgr;

        protected virtual void OnEnable()
        {
            TryBind();
        }

        protected virtual void Update()
        {
            // Manager may register after us (spawn order); keep trying until bound.
            if (_mgr == null) TryBind();
        }

        private void TryBind()
        {
            var mgr = VRMP.Core.GameContext.Get<InteractionModeManager>();
            if (mgr == null || mgr == _mgr) return;

            _mgr = mgr;
            _mgr.OnModeChanged += HandleModeChanged;
            HandleModeChanged(_mgr.Current);
        }

        protected virtual void OnDisable()
        {
            if (_mgr != null)
                _mgr.OnModeChanged -= HandleModeChanged;
            _mgr = null;
        }

        private void HandleModeChanged(InteractionMode mode)
        {
            bool nowActive = _activeModes.Contains(mode);
            if (nowActive == IsActiveInCurrentMode) return;

            IsActiveInCurrentMode = nowActive;

            foreach (var go in _toggleObjects)
                if (go != null) go.SetActive(nowActive);

            if (nowActive) OnModeEntered(mode);
            else OnModeExited(mode);
        }

        // Hooks for subclasses.
        protected virtual void OnModeEntered(InteractionMode mode) { }
        protected virtual void OnModeExited(InteractionMode mode) { }
    }
}
