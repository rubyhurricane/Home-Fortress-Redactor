// BlockMenuButton.cs
// A build-menu button that selects one block. Hook its UI Button OnClick to Choose(),
// or it auto-wires to a Button on the same object.
//
// Assign the BlockDefinition and the BuildManager (auto-found if left empty).

using UnityEngine;
using UnityEngine.UI;

namespace VRMP.Build
{
    [RequireComponent(typeof(Button))]
    public class BlockMenuButton : MonoBehaviour, VRMP.Core.ISelectedState
    {
        [SerializeField] private BlockDefinition _block;
        [SerializeField] private BuildManager _buildManager;

        [Header("Optional UI")]
        [SerializeField] private Image _iconImage;

        /// <summary>Input lockout applied after picking a block, in seconds.</summary>
        private const float SelectLockout = 0.1f;

        private void Awake()
        {
            GetComponent<Button>().onClick.AddListener(Choose);

            if (_iconImage != null && _block != null && _block.Icon != null)
                _iconImage.sprite = _block.Icon;
        }

        /// <summary>Lit while this block is the one being built (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var manager = _buildManager != null ? _buildManager : VRMP.Core.GameContext.Get<BuildManager>();
                return manager != null && _block != null && manager.CurrentBlock == _block;
            }
        }

        public void Choose()
        {
            if (VRMP.Core.InputGate.Blocked) return; // debounce rapid menu clicks

            // Spawned on the local player prefab, so resolve via the context, not the scene.
            var manager = _buildManager != null ? _buildManager : VRMP.Core.GameContext.Get<BuildManager>();
            if (manager != null && _block != null)
            {
                manager.SelectBlock(_block);

                // Short lockout after choosing. The trigger pull that picked this block is
                // still held as the hand swings off the menu, and without a pause the very
                // same press places a block the moment the ray clears the panel.
                VRMP.Core.InputGate.Trigger(SelectLockout);
            }
        }
    }
}
