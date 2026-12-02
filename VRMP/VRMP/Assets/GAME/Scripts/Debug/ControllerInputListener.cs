// ControllerInputListener.cs
// Listens to one controller's XRI input actions and exposes both live values
// and C# events for each manipulation (buttons, thumbstick, trigger, grip).
//
// Put ONE of these per hand in the scene. Assign the InputActionReferences from
// "XRI Default Input Actions" for the hand you want (XRI LeftHand* or XRI RightHand*).
//
// A separate display script (ControllerDebugDisplay) subscribes to this to show data.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRMP.DebugTools
{
    public enum HandSide { Left, Right }

    public class ControllerInputListener : MonoBehaviour
    {
        [Header("Which hand this listener represents")]
        [SerializeField] private HandSide _hand = HandSide.Right;

        [Header("Input Action References (from XRI Default Input Actions)")]
        [Tooltip("Axis (0..1) — trigger / Activate Value")]
        [SerializeField] private InputActionReference _trigger;
        [Tooltip("Axis (0..1) — grip / Select Value")]
        [SerializeField] private InputActionReference _grip;
        [Tooltip("Vector2 — thumbstick (Move / Turn / Primary2DAxis)")]
        [SerializeField] private InputActionReference _thumbstick;
        [Tooltip("Button — thumbstick click")]
        [SerializeField] private InputActionReference _thumbstickClick;
        [Tooltip("Button — primary (A / X)")]
        [SerializeField] private InputActionReference _primaryButton;
        [Tooltip("Button — secondary (B / Y)")]
        [SerializeField] private InputActionReference _secondaryButton;
        [Tooltip("Button — menu")]
        [SerializeField] private InputActionReference _menuButton;

        public HandSide Hand => _hand;

        // --- Live values (the display can poll these) ---
        public float Trigger { get; private set; }
        public float Grip { get; private set; }
        public Vector2 Thumbstick { get; private set; }
        public bool ThumbstickClick { get; private set; }
        public bool PrimaryButton { get; private set; }
        public bool SecondaryButton { get; private set; }
        public bool MenuButton { get; private set; }

        // --- Events (the display can subscribe instead of polling) ---
        public event Action<float> OnTriggerChanged;
        public event Action<float> OnGripChanged;
        public event Action<Vector2> OnThumbstickChanged;
        /// <summary>(buttonName, isPressed) for any button-type input.</summary>
        public event Action<string, bool> OnButtonChanged;

        // --- Lookup ---------------------------------------------------------------------
        // Every input consumer used to find its listener with its own FindObjectsByType
        // scan — 23 copies of the same loop, each re-scanning the whole scene every frame
        // until the local player prefab (which carries the listeners) had spawned.
        // Listeners enrol here instead, and For() is the one way to find them.

        private static readonly List<ControllerInputListener> _all = new(2);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry() => _all.Clear();

        /// <summary>
        /// The enabled listener for this hand ROLE, or null while the player rig has not
        /// spawned yet — callers keep asking until it has. Safe to cache: Core/Handedness
        /// swaps the listeners' ACTIONS for a left-handed player, never their Hand, so the
        /// listener found for a role stays the one for that role.
        /// </summary>
        public static ControllerInputListener For(HandSide hand)
        {
            for (int i = 0; i < _all.Count; i++)
                if (_all[i] != null && _all[i].Hand == hand) return _all[i];
            return null;
        }

        private void OnEnable()
        {
            if (!_all.Contains(this)) _all.Add(this);
            EnableAll(true);
        }

        private void OnDisable()
        {
            _all.Remove(this);
            EnableAll(false);
        }

        private void EnableAll(bool enable)
        {
            foreach (var r in AllRefs())
            {
                if (r == null || r.action == null) continue;
                if (enable) r.action.Enable();
                else r.action.Disable();
            }
        }

        private void Update()
        {
            // Axes
            Trigger = ReadFloat(_trigger, Trigger, OnTriggerChanged);
            Grip    = ReadFloat(_grip,    Grip,    OnGripChanged);

            // Thumbstick (Vector2)
            if (_thumbstick != null && _thumbstick.action != null)
            {
                var v = _thumbstick.action.ReadValue<Vector2>();
                if (v != Thumbstick) { Thumbstick = v; OnThumbstickChanged?.Invoke(v); }
            }

            // Buttons
            ThumbstickClick = ReadButton(_thumbstickClick, "Thumbstick", ThumbstickClick);
            PrimaryButton   = ReadButton(_primaryButton,   "Primary",   PrimaryButton);
            SecondaryButton = ReadButton(_secondaryButton, "Secondary", SecondaryButton);
            MenuButton      = ReadButton(_menuButton,      "Menu",      MenuButton);
        }

        private float ReadFloat(InputActionReference r, float prev, Action<float> evt)
        {
            if (r == null || r.action == null) return prev;
            float v = r.action.ReadValue<float>();
            if (!Mathf.Approximately(v, prev)) evt?.Invoke(v);
            return v;
        }

        private bool ReadButton(InputActionReference r, string name, bool prev)
        {
            if (r == null || r.action == null) return prev;
            bool v = r.action.IsPressed();
            if (v != prev) OnButtonChanged?.Invoke(name, v);
            return v;
        }

        /// <summary>
        /// Exchange controllers with the other listener: from now on this one reads what the
        /// other did. Handedness calls it so the Left listener — the menu-hand role — reads
        /// the right controller of a left-handed player. Live values are cleared without
        /// events; nothing that was held stays reported as held on the wrong hand.
        /// </summary>
        public void SwapActionsWith(ControllerInputListener other)
        {
            if (other == null || other == this) return;

            (_trigger, other._trigger) = (other._trigger, _trigger);
            (_grip, other._grip) = (other._grip, _grip);
            (_thumbstick, other._thumbstick) = (other._thumbstick, _thumbstick);
            (_thumbstickClick, other._thumbstickClick) = (other._thumbstickClick, _thumbstickClick);
            (_primaryButton, other._primaryButton) = (other._primaryButton, _primaryButton);
            (_secondaryButton, other._secondaryButton) = (other._secondaryButton, _secondaryButton);
            (_menuButton, other._menuButton) = (other._menuButton, _menuButton);

            ResetValues();
            other.ResetValues();
        }

        private void ResetValues()
        {
            Trigger = Grip = 0f;
            Thumbstick = Vector2.zero;
            ThumbstickClick = PrimaryButton = SecondaryButton = MenuButton = false;
        }

        private InputActionReference[] AllRefs() => new[]
        {
            _trigger, _grip, _thumbstick, _thumbstickClick,
            _primaryButton, _secondaryButton, _menuButton
        };
    }
}
