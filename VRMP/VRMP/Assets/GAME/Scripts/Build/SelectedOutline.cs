// SelectedOutline.cs
// Shows an orange frame round a button while what it selects is current: the active
// mode, the sub-menu tab on show, the floor brush, the block being built. The frame is a
// child Image with its own sprite — palet_UI_SELECTED.png, one frame per button
// background, traced from that background's own edge so it hugs the shape — switched on
// and off. The button's own Image and colours are left alone.
//
// NOT UNITY'S SELECTED STATE. Selectable's colour transitions tint the whole button, and
// on these painted backgrounds a tint reads as a dirty wash, not as "chosen". On top of
// that UIButtonHighlight already owns the ColorBlock for hover and press. A frame is a
// separate signal that cannot fight either of them.
//
// POLLED, like ToolModeIndicator: what is "current" changes from buttons, from controller
// input and from undo alike, and no single event covers all of them. A few bool reads per
// VISIBLE button per frame (a hidden panel's buttons do not update), and SetActive only
// on a change.
//
// The frame child and this component are added by Tools > HomeFortress > Setup Selected
// Outlines (SelectedOutlineSetup), which also sizes the frame to the button's 9-slice.
// The button's script supplies the answer through ISelectedState.

using UnityEngine;
using VRMP.Core;

namespace VRMP.Build
{
    [DisallowMultipleComponent]
    public class SelectedOutline : MonoBehaviour
    {
        [Tooltip("The frame shown while selected: a child Image with a selected_* sprite " +
                 "from palet_UI_SELECTED.png.")]
        [SerializeField] private GameObject _frame;

        private ISelectedState _state;

        // Nullable so the first evaluation after enabling always counts as a change: a
        // panel reopened on a different choice must not show the old frame for a frame.
        private bool? _shown;

        private void Awake()
        {
            _state = GetComponent<ISelectedState>();
            if (_state == null)
                Debug.LogWarning($"[VRMP] SelectedOutline on '{name}': the button has no " +
                                 "ISelectedState, so its frame never shows.", this);
        }

        private void OnEnable()
        {
            _shown = null;
            Refresh();
        }

        private void Update() => Refresh();

        private void Refresh()
        {
            if (_frame == null || _state == null) return;

            bool on = _state.IsSelected;
            if (_shown == on) return;

            _shown = on;
            _frame.SetActive(on);
        }
    }
}
