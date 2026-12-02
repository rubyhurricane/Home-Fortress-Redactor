// HandHaptics.cs
// A short buzz in one controller. Used to give a physical button the click you cannot
// feel through empty air.
//
// WHY NOT THROUGH ControllerInputListener
// That component reads input through InputActionReferences (the XRI action maps), and
// the Input System's output/haptic path would need a matching haptic action wired per
// hand in the asset — one more thing to forget in the inspector, on two hands, for a
// feature that is pure feedback. UnityEngine.XR.InputDevices asks the XR subsystem
// directly by characteristic, so it works on Quest and PICO with no per-scene wiring,
// which is what this project needs from a cross-vendor build (see CLAUDE.md).
//
// Devices are cached and re-fetched only when the cached one goes invalid (controller
// asleep, battery pull, hot reconnect), because InputDevices.GetDevicesWithCharacteristics
// allocates a list every call and this runs on button presses.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using VRMP.DebugTools;

namespace VRMP.Build.Physical
{
    public static class HandHaptics
    {
        private static InputDevice _left, _right;
        private static readonly List<InputDevice> _scratch = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _left = default;
            _right = default;
        }

        /// <summary>
        /// Buzz one controller. Silently does nothing if that controller has no haptics
        /// or is not connected — feedback is never worth an exception.
        /// </summary>
        public static void Play(HandSide hand, float amplitude, float duration)
        {
            if (amplitude <= 0f || duration <= 0f) return;

            // hand is a role (menu / working); the buzz goes to the controller playing it.
            var device = Resolve(VRMP.Core.Handedness.Physical(hand));
            if (!device.isValid) return;

            if (device.TryGetHapticCapabilities(out var caps) && caps.supportsImpulse)
                device.SendHapticImpulse(0u, Mathf.Clamp01(amplitude), duration);
        }

        private static InputDevice Resolve(HandSide hand)
        {
            ref InputDevice cached = ref (hand == HandSide.Left ? ref _left : ref _right);
            if (cached.isValid) return cached;

            var characteristics = InputDeviceCharacteristics.HeldInHand |
                                  InputDeviceCharacteristics.Controller |
                                  (hand == HandSide.Left
                                      ? InputDeviceCharacteristics.Left
                                      : InputDeviceCharacteristics.Right);

            _scratch.Clear();
            InputDevices.GetDevicesWithCharacteristics(characteristics, _scratch);
            if (_scratch.Count > 0) cached = _scratch[0];

            return cached;
        }
    }
}
