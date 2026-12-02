// MainTabButton.cs
// A tab of Main's build panel: "Реальні" / "Віртуальні Ігрові" in the hand menu's left
// column. Shows its own sub-menu of objects under [ main ] ROOM LAYOUT and hides the others.
//
// EVERY CHILD OF THE TAB'S PARENT IS A TAB. Selecting one switches its siblings off, so
// nothing but sub-menus ([реальні], [віртуальні], [ігрові]) belongs under that parent. The
// tab on show is simply whichever child is active: the prefab's state is the start state.
//
// WHY NOT THE ANIMATOR. These used to be ButtonAnimatorInt writing "buildbuttons" into the
// MEIN Animator, whose clips switched the sub-menus by PATH. Renaming "-- MAIN" to
// "[ MAIN ]" left every curve pointing at nothing, silently: the buttons still lit up, the
// panel never changed. An object reference survives a rename.
//
// The column is visible in every mode, so a click elsewhere returns to Main first (Main is
// every mode's plain exit), and the tab is lit only in Main — beside Floor or Navigation
// it would be a second lit button for a panel nobody can see.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Build
{
    [RequireComponent(typeof(Button))]
    public class MainTabButton : MonoBehaviour, ISelectedState
    {
        [Tooltip("This tab's sub-menu. Its siblings under the same parent are the other tabs.")]
        [SerializeField] private GameObject _tab;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Select);

        /// <summary>Lit while Main shows this tab (SelectedOutline).</summary>
        public bool IsSelected => _tab != null && _tab.activeSelf && CurrentMode() == InteractionMode.Main;

        public void Select()
        {
            if (InputGate.Blocked) return;

            if (_tab == null)
            {
                Debug.LogWarning($"[VRMP] MainTabButton on '{name}': no tab assigned.", this);
                return;
            }

            if (CurrentMode() != InteractionMode.Main)
                GameContext.Get<InteractionModeManager>()?.EnterMain();

            Transform parent = _tab.transform.parent;
            if (parent == null) _tab.SetActive(true);
            else
                foreach (Transform t in parent)
                    t.gameObject.SetActive(t.gameObject == _tab);

            // Consume the press so the still-held trigger cannot also build.
            InputGate.Trigger();
        }

        // No manager (a scene without the mode machine) counts as Main.
        private static InteractionMode CurrentMode()
        {
            var mgr = GameContext.Get<InteractionModeManager>();
            return mgr != null ? mgr.Current : InteractionMode.Main;
        }
    }
}
