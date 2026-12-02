using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;

namespace VRMP.UI
{
    /// <summary>
    /// Розкладка панелей підказок у [TUTORIAL]: ліва, права і doble (жест двома руками).
    /// Панель doble вмикається лише в контекстах, де є жест двома руками
    /// (ControlHints.HasTwoHanded з урахуванням умов). Позиціонування — пізніше.
    /// </summary>
    public class HintsLayoutController : MonoBehaviour
    {
        [Header("Hint Controllers")]
        [SerializeField] private List<HintControllerEntry> hintControllers;

        [Tooltip("Панель жесту двома руками. Порожньо — береться запис з controllerId \"doble\" " +
                 "або контролер, у назві обʼєкта якого є \"doble\".")]
        [SerializeField] private GameObject _twoHandedPanel;

        private ControlContextResolver _resolver;

        private void OnEnable()
        {
            if (_twoHandedPanel == null) _twoHandedPanel = FindTwoHandedPanel();
            TrySubscribe();
        }

        private void OnDisable()
        {
            if (_resolver != null) _resolver.Changed -= SetContext;
            _resolver = null;
        }

        private void Update()
        {
            if (_resolver == null) TrySubscribe();
        }

        private void TrySubscribe()
        {
            _resolver = GameContext.Get<ControlContextResolver>();
            if (_resolver == null) return;
            _resolver.Changed += SetContext;
            SetContext(_resolver.Current);
        }

        public void SetContext(ControlState state)
        {
            if (_twoHandedPanel != null)
                _twoHandedPanel.SetActive(ControlHints.HasTwoHanded(state));
        }

        private GameObject FindTwoHandedPanel()
        {
            if (hintControllers == null) return null;
            foreach (var e in hintControllers)
            {
                if (e == null) continue;
                bool byId = !string.IsNullOrEmpty(e.controllerId) &&
                            e.controllerId.ToLowerInvariant().Contains("doble");
                var go = e.uiRoot != null ? e.uiRoot.gameObject
                       : e.controller != null ? e.controller.gameObject : null;
                if (go == null) continue;
                if (byId || go.name.ToLowerInvariant().Contains("doble")) return go;
            }
            return null;
        }

        private void ApplyPosition(HintControllerEntry entry, Vector2 position)
        {
            // entry.uiRoot.anchoredPosition = position;
        }
    }

    [System.Serializable]
    public class HintControllerEntry
    {
        public string controllerId;         // напр. "Left", "Right", "doble"
        public InputHintsController controller;
        public RectTransform uiRoot;        // той UI-елемент, що треба переміщати
    }
}
