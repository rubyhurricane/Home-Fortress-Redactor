// CurrentRoomLabel.cs
// The open room's name on the hand menu, top-left above the main panel, so the player
// always knows which room they are editing. Empty until a room is opened (the start
// menu names it there instead).
//
// Lives under [ main ] Buttons, which the hand menu hides in the start menu — the start
// menu has its own "Кімната: …" line.
//
// Bound late through GameContext like the other hand-menu UI: the menu is spawned on the
// hand and may wake before SaveSession has registered.

using TMPro;
using UnityEngine;
using VRMP.Build.Save;
using VRMP.Core;

namespace VRMP.Modes
{
    [RequireComponent(typeof(TMP_Text))]
    public class CurrentRoomLabel : MonoBehaviour
    {
        private TMP_Text _text;
        private SaveSession _session;

        private void Awake()
        {
            _text = GetComponent<TMP_Text>();

            // The name is typed by the player; it must never be read as markup.
            _text.richText = false;
        }

        private void OnEnable()
        {
            TryBind();
            Refresh();
        }

        private void OnDisable()
        {
            if (_session != null) _session.Changed -= Refresh;
            _session = null;
        }

        private void Update()
        {
            if (_session == null) TryBind();
        }

        private void TryBind()
        {
            if (_session != null) return;

            _session = GameContext.Get<SaveSession>();
            if (_session == null) return;

            _session.Changed += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            if (_text == null) return;
            _text.text = _session != null && _session.HasRoom ? _session.CurrentName : "";
        }
    }
}
