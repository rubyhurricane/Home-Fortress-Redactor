// Handedness.cs
// Right- or left-handed play. Left-handed mirrors every binding and moves the hand menu
// and the physical-button palette to the right hand.
//
// LOGICAL HANDS, NOT 44 FILES. Everywhere in the game HandSide already means a ROLE:
// Left = the menu hand, Right = the working hand (ray, clicks, building). Only two places
// tie a role to a physical controller:
//   - the ActionBasedController on "Left Controller" / "Right Controller": its tracking
//     actions decide which controller that transform follows — and with it
//     XRRigReference.LeftHand, everything parented to it (hand menu, palette) and the rays;
//   - the two ControllerInputListeners: their action references decide which controller's
//     trigger, grip, buttons and stick a role reads.
// Left-handed swaps both pairs. "Left Controller" then rides in the right hand and the
// Left listener reads the right controller, so every consumer — cached references and
// parented objects included — mirrors with no change of its own.
//
// WHAT MUST STAY PHYSICAL is handled where it lives: the avatar's hands
// (XRRigReference.Physical*), finger poses (HandPoseAnimator), fingertips, haptics and the
// controller pictures of the hints.
//
// The palette is mirrored across the controller's local X on top of the move: it sits on
// the outer side of the hand, and the right hand's outer side is the other way.
//
// Remembered in PlayerPrefs. Applied in Start, after XRRigReference has woken.
//
// SELF-BOOTSTRAPPING, like ControlContextResolver: no scene object to wire; one is made
// after the scene loads if the scene has none.

using System;
using UnityEngine;
using UnityEngine.InputSystem;
using VRMP.DebugTools;

namespace VRMP.Core
{
    [DefaultExecutionOrder(-1000)]
    public class Handedness : MonoBehaviour
    {
        private const string PrefsKey = "VRMP.LeftHanded";

        [Tooltip("The physical-button palette under Left Controller, mirrored to the outer " +
                 "side of the right hand when left-handed. Optional: found by name if empty.")]
        [SerializeField] private Transform _palette;
        [SerializeField] private string _paletteName = "PHX_Buttons_Pivot";

        /// <summary>True while playing left-handed.</summary>
        public static bool LeftHanded { get; private set; }

        /// <summary>Fired after the hands were swapped either way.</summary>
        public static event Action Changed;

        /// <summary>The physical controller that plays a logical role.</summary>
        public static HandSide Physical(HandSide logical) => LeftHanded ? Other(logical) : logical;

        /// <summary>The logical role a physical controller plays.</summary>
        public static HandSide Logical(HandSide physical) => LeftHanded ? Other(physical) : physical;

        private static HandSide Other(HandSide h) => h == HandSide.Left ? HandSide.Right : HandSide.Left;

        // What is currently swapped in the scene, as opposed to what is wanted.
        private bool _applied;
        private bool _started;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindAnyObjectByType<Handedness>() != null) return;
            new GameObject("Handedness").AddComponent<Handedness>();
        }

        private void Awake()
        {
            GameContext.Register(this);
            LeftHanded = PlayerPrefs.GetInt(PrefsKey, 0) == 1;
        }

        private void OnDestroy() => GameContext.Unregister(this);

        private void Start()
        {
            _started = true;
            Apply();
        }

        /// <summary>Switch hands. Saved for the next session.</summary>
        public static void Set(bool leftHanded)
        {
            if (leftHanded == LeftHanded) return;

            LeftHanded = leftHanded;
            PlayerPrefs.SetInt(PrefsKey, leftHanded ? 1 : 0);
            PlayerPrefs.Save();

            var service = GameContext.Get<Handedness>();
            if (service != null && service._started) service.Apply();

            // The trigger that pressed the button is now on the other hand's listener.
            InputGate.Trigger();
            Changed?.Invoke();
        }

        private void Apply()
        {
            if (_applied == LeftHanded) return;

            var rig = VRMP.Net.XRRigReference.Instance;
            if (rig == null || rig.LeftHand == null || rig.RightHand == null)
            {
                Debug.LogWarning("[VRMP] Handedness: no XR rig to swap.");
                return;
            }

            SwapControllers(rig.LeftHand.gameObject, rig.RightHand.gameObject);
            SwapListeners();
            MirrorPalette(rig.LeftHand);

            _applied = LeftHanded;
            Debug.Log($"[VRMP] Handedness: {(LeftHanded ? "left" : "right")}-handed.");
        }

#pragma warning disable CS0618 // ActionBasedController is deprecated in XRI 3, but it is what the rig uses.
        private static void SwapControllers(GameObject left, GameObject right)
        {
            var a = left.GetComponent<UnityEngine.XR.Interaction.Toolkit.ActionBasedController>();
            var b = right.GetComponent<UnityEngine.XR.Interaction.Toolkit.ActionBasedController>();
            if (a == null || b == null)
            {
                Debug.LogWarning("[VRMP] Handedness: a controller has no ActionBasedController.");
                return;
            }

            // Every action of the controller, tracking included: a half swap would track one
            // hand and select with the other.
            foreach (var p in typeof(UnityEngine.XR.Interaction.Toolkit.ActionBasedController).GetProperties())
            {
                if (p.PropertyType != typeof(InputActionProperty) || !p.CanRead || !p.CanWrite) continue;
                var va = p.GetValue(a);
                p.SetValue(a, p.GetValue(b));
                p.SetValue(b, va);
            }
        }
#pragma warning restore CS0618

        private static void SwapListeners()
        {
            var left = ControllerInputListener.For(HandSide.Left);
            var right = ControllerInputListener.For(HandSide.Right);

            if (left == null || right == null)
            {
                Debug.LogWarning("[VRMP] Handedness: expected one input listener per hand.");
                return;
            }

            left.SwapActionsWith(right);
        }

        // A reflection across the controller's local X: position x, rotation (x,-y,-z,w),
        // scale x. Applying it twice restores the original exactly.
        private void MirrorPalette(Transform leftController)
        {
            if (_palette == null) _palette = leftController.Find(_paletteName);
            if (_palette == null) return;

            var p = _palette.localPosition;
            _palette.localPosition = new Vector3(-p.x, p.y, p.z);

            var q = _palette.localRotation;
            _palette.localRotation = new Quaternion(q.x, -q.y, -q.z, q.w);

            var s = _palette.localScale;
            _palette.localScale = new Vector3(-s.x, s.y, s.z);
        }
    }
}
