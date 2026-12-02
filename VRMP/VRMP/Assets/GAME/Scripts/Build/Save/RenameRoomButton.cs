// RenameRoomButton.cs
// The pencil left of the open room's name on the hand menu: opens the start menu's
// keyboard with the current name to edit (StartMenuController.OpenRename). OK writes the
// same slot under the new name — the card is renamed, never copied.
//
// Shown only in Main with a room open. It sits under [ main ] Buttons, which the hand menu
// already hides in Pause; the CanvasGroup covers the rest (no room yet, other modes).
//
// Bound late through GameContext like CurrentRoomLabel: the hand menu is spawned on the
// player and may wake before the services register.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build.Save
{
    [RequireComponent(typeof(Button))]
    [RequireComponent(typeof(CanvasGroup))]
    public class RenameRoomButton : MonoBehaviour
    {
        private CanvasGroup _group;
        private Button _button;
        private SaveSession _session;
        private InteractionModeManager _mgr;

        private void Awake()
        {
            _group = GetComponent<CanvasGroup>();
            _button = GetComponent<Button>();
            _button.onClick.AddListener(Rename);
        }

        private void OnEnable()
        {
            TryBind();
            Refresh();
        }

        private void OnDisable()
        {
            if (_session != null) _session.Changed -= Refresh;
            if (_mgr != null) _mgr.OnModeChanged -= OnModeChanged;
            _session = null;
            _mgr = null;
        }

        private void Update()
        {
            if (_session == null || _mgr == null) TryBind();
        }

        private void TryBind()
        {
            if (_session == null)
            {
                _session = GameContext.Get<SaveSession>();
                if (_session != null) { _session.Changed += Refresh; Refresh(); }
            }

            if (_mgr == null)
            {
                _mgr = GameContext.Get<InteractionModeManager>();
                if (_mgr != null) { _mgr.OnModeChanged += OnModeChanged; Refresh(); }
            }
        }

        private void OnModeChanged(InteractionMode _) => Refresh();

        private bool Available =>
            _session != null && _session.HasRoom &&
            _mgr != null && _mgr.Current == InteractionMode.Main;

        private void Refresh()
        {
            if (_group == null) return;
            bool on = Available;
            _group.alpha = on ? 1f : 0f;
            _group.interactable = on;
            _group.blocksRaycasts = on;

            // HandUIClicker reads Selectable.interactable itself, not the CanvasGroup.
            if (_button != null) _button.interactable = on;
        }

        public void Rename()
        {
            if (InputGate.Blocked || !Available) return;

            var menu = GameContext.Get<StartMenuController>();
            if (menu != null)
                menu.OpenRename();
            else
                Debug.LogWarning("[VRMP] RenameRoomButton: no StartMenuController registered.");
        }
    }
}
