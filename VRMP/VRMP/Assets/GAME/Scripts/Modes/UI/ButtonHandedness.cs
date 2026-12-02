// ButtonHandedness.cs
// One half of the «Правша | Лівша» pair in the start menu. Tapping it switches the hands
// (Core/Handedness); the half that matches the current choice wears the orange selected
// frame (ISelectedState + SelectedOutline), so the pair reads as a two-way switch.

using UnityEngine;
using UnityEngine.UI;
using VRMP.Core;

namespace VRMP.Modes
{
    [RequireComponent(typeof(Button))]
    public class ButtonHandedness : MonoBehaviour, ISelectedState
    {
        [Tooltip("On: this half chooses left-handed play. Off: right-handed.")]
        [SerializeField] private bool _leftHanded;

        public bool IsSelected => Handedness.LeftHanded == _leftHanded;

        private void Awake() => GetComponent<Button>().onClick.AddListener(Choose);

        private void Choose()
        {
            if (InputGate.Blocked) return;
            Handedness.Set(_leftHanded);
        }
    }
}
