// ControllerDebugDisplay.cs
// Shows live input data for ONE chosen hand on a debug canvas (TextMeshPro).
//
// Put this on the debug canvas attached to a hand. Assign:
//   - the ControllerInputListener for the hand you want to show
//   - a TMP_Text to write into
//
// It both subscribes to the listener's events (to log the latest change) and
// polls live values each frame (so the panel always reflects current state).

using UnityEngine;
using TMPro;

namespace VRMP.DebugTools
{
    public class ControllerDebugDisplay : MonoBehaviour
    {
        [Header("Which hand to show")]
        [Tooltip("The display auto-finds the ControllerInputListener with this hand.")]
        [SerializeField] private HandSide _hand = HandSide.Right;

        [Header("Source (optional)")]
        [Tooltip("Leave empty to auto-find the listener matching Hand in the scene.")]
        [SerializeField] private ControllerInputListener _listener;

        [Header("Output")]
        [SerializeField] private TMP_Text _text;

        private string _lastEvent = "-";

        private void OnEnable()
        {
            ResolveListener();
            if (_listener == null)
            {
                Debug.LogWarning($"[VRMP] ControllerDebugDisplay: no listener for {_hand} hand found.", this);
                return;
            }
            _listener.OnButtonChanged    += HandleButton;
            _listener.OnTriggerChanged   += HandleTrigger;
            _listener.OnGripChanged      += HandleGrip;
            _listener.OnThumbstickChanged += HandleThumbstick;
        }

        // Auto-find the listener whose Hand matches, unless one is assigned manually.
        private void ResolveListener()
        {
            if (_listener != null) return;

            _listener = ControllerInputListener.For(_hand);
        }

        private void OnDisable()
        {
            if (_listener == null) return;
            _listener.OnButtonChanged    -= HandleButton;
            _listener.OnTriggerChanged   -= HandleTrigger;
            _listener.OnGripChanged      -= HandleGrip;
            _listener.OnThumbstickChanged -= HandleThumbstick;
        }

        private void HandleButton(string name, bool pressed) => _lastEvent = $"{name}: {(pressed ? "DOWN" : "up")}";
        private void HandleTrigger(float v)   => _lastEvent = $"Trigger: {v:0.00}";
        private void HandleGrip(float v)      => _lastEvent = $"Grip: {v:0.00}";
        private void HandleThumbstick(Vector2 v) => _lastEvent = $"Stick: ({v.x:0.00}, {v.y:0.00})";

        private void Update()
        {
            if (_listener == null || _text == null) return;

            _text.text =
                $"<b>{_listener.Hand} Controller</b>\n" +
                $"Trigger : {_listener.Trigger:0.00}\n" +
                $"Grip    : {_listener.Grip:0.00}\n" +
                $"Stick   : ({_listener.Thumbstick.x:0.00}, {_listener.Thumbstick.y:0.00}) {(_listener.ThumbstickClick ? "[click]" : "")}\n" +
                $"Primary : {(_listener.PrimaryButton ? "X" : "-")}   " +
                $"Secondary: {(_listener.SecondaryButton ? "X" : "-")}\n" +
                $"Menu    : {(_listener.MenuButton ? "X" : "-")}\n" +
                $"Last    : {_lastEvent}";
        }
    }
}
