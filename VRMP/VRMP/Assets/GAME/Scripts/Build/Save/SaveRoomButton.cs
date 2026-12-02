// SaveRoomButton.cs
// The SAVE button on the hand menu: writes the open room as its manual save. A room's
// manual save and autosave are separate files, so the autosave never overwrites this one;
// «Продовжити» opens the newest manual save. Does nothing before a room is opened.
//
// WHAT THE PLAYER GETS: a click the moment the button is pressed, the yellow press flash,
// then — one frame later — the save itself and a second sound that says it is done (or
// the refusal sound when nothing could be saved: no room open, the dollhouse view on).
// The save waits that frame because the capture and the picture stall the frame for a
// moment; done in the click itself, the stall would land before the flash and the click
// were ever seen or heard. The button's colour goes back by itself (UIButtonHighlight).

using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Build.Fx;

namespace VRMP.Build.Save
{
    [RequireComponent(typeof(Button))]
    public class SaveRoomButton : MonoBehaviour
    {
        private Coroutine _pending;

        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(SaveRoom);
        }

        private void OnDisable() => _pending = null;   // its coroutine stops with us

        public void SaveRoom()
        {
            // A second press while the first is still waiting for its frame: one save.
            if (_pending != null) return;

            ActionSfx.SavePress(transform.position);

            if (isActiveAndEnabled)
                _pending = StartCoroutine(SaveNextFrame());
            else
                Save();
        }

        private IEnumerator SaveNextFrame()
        {
            yield return null;
            _pending = null;
            Save();
        }

        private void Save()
        {
            // Spawned on the local player prefab, so resolve via the context, not the scene.
            var session = VRMP.Core.GameContext.Get<SaveSession>();
            if (session == null)
            {
                Debug.LogWarning("[VRMP] SaveRoomButton: no SaveSession registered.");
                ActionSfx.Invalid(transform.position);
            }
            else if (session.SaveCurrent(SaveKind.Manual, withThumb: true))
            {
                ActionSfx.Saved(transform.position);
            }
            else
            {
                Debug.Log("[VRMP] SaveRoomButton: nothing saved (no room open, or the dollhouse view is on).");
                ActionSfx.Invalid(transform.position);
            }
        }
    }
}
