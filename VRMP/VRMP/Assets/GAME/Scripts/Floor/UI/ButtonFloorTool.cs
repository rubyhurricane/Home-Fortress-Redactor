// ButtonFloorTool.cs / ButtonFloorStorey.cs
// The floor mode's own panel buttons. Same self-wiring + InputGate discipline as
// ButtonFloorMode.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Floor
{
    /// <summary>Selects one floor tool. Set <see cref="_tool"/> in the inspector.</summary>
    [RequireComponent(typeof(Button))]
    public class ButtonFloorTool : MonoBehaviour, ISelectedState
    {
        [SerializeField] private FloorTool _tool = FloorTool.Brush;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Select);

        /// <summary>Lit while this is the floor tool in use (SelectedOutline).</summary>
        public bool IsSelected
        {
            get
            {
                var ctrl = GameContext.Get<FloorController>();
                return ctrl != null && ctrl.CurrentTool == _tool;
            }
        }

        public void Select()
        {
            if (InputGate.Blocked) return;

            var ctrl = GameContext.Get<FloorController>();
            if (ctrl == null) return;

            ctrl.SetTool(_tool);
            InputGate.Trigger();
        }
    }
}
