// OpeningMenuButton.cs
// A palette button that picks one opening type (window / door). This is click ONE of
// the three-click flow: the player's very next trigger pull on a wall places the first
// corner.
//
// Goes through BuildManager, exactly like BlockMenuButton — an opening is an ordinary
// palette item, so choosing one also clears any armed block and vice versa.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Build.Openings
{
    [RequireComponent(typeof(Button))]
    public class OpeningMenuButton : MonoBehaviour, ISelectedState
    {
        [SerializeField] private OpeningDefinition _opening;

        [Header("Optional UI")]
        [SerializeField] private Image _iconImage;

        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(Choose);

            if (_iconImage != null && _opening != null && _opening.Icon != null)
                _iconImage.sprite = _opening.Icon;
        }

        /// <summary>Lit while this opening is the one armed (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var build = GameContext.Get<BuildManager>();
                return build != null && _opening != null && build.CurrentOpening == _opening;
            }
        }

        public void Choose()
        {
            if (InputGate.Blocked) return; // debounce rapid menu clicks

            if (_opening == null)
            {
                Debug.LogWarning($"[VRMP] OpeningMenuButton on '{name}': no OpeningDefinition assigned");
                return;
            }

            // Spawned on the local player prefab, so resolve via the context, not the scene.
            var build = GameContext.Get<BuildManager>();
            if (build == null)
            {
                Debug.LogWarning("[VRMP] OpeningMenuButton: no BuildManager registered");
                return;
            }

            build.SelectOpening(_opening);
            Debug.Log($"[VRMP] Armed opening: {_opening.DisplayName} ({_opening.Kind})");
            InputGate.Trigger();
        }
    }
}
