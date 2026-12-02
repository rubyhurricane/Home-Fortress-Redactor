// ButtonNavTool.cs
// Selects one navigation brush. Set the tool in the inspector.
//
// A clone of ButtonFloorTool, deliberately: same self-wiring in Awake, same InputGate
// discipline, same "leave the onClick list EMPTY" rule. Two buttons in the panel, one per
// brush, and the enum is serialized as an int so it is append-only.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Navigation
{
    [RequireComponent(typeof(Button))]
    public class ButtonNavTool : MonoBehaviour, ISelectedState
    {
        [SerializeField] private NavTool _tool = NavTool.PaintNormal;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Select);

        /// <summary>Lit while this is the brush in use (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var ctrl = GameContext.Get<NavigationController>();
                return ctrl != null && ctrl.CurrentTool == _tool;
            }
        }

        public void Select()
        {
            if (InputGate.Blocked) return;

            var ctrl = GameContext.Get<NavigationController>();
            if (ctrl == null)
            {
                Debug.LogWarning("[VRMP] ButtonNavTool: no NavigationController registered.");
                return;
            }

            ctrl.SetTool(_tool);

            // Consume the press so the still-held trigger cannot also paint.
            InputGate.Trigger();
        }
    }
}
