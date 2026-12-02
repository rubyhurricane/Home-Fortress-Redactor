// InputGate.cs
// A global short input lockout. After a click / selection / mode change, call
// Block(seconds) to ignore button presses for a moment — prevents accidental
// double-activation and lets a mode settle before the next input.
//
// Consumers check GameContext.Get<InputGate>()?.IsBlocked before acting on a button.
// It's a plain static-backed service registered in GameContext; put one in the scene.
//
// TWO KINDS OF LOCKOUT
//   Block(seconds) — the original: a short fuse that expires on its own.
//   Hold(reason)   — open-ended, released by the caller. For waiting on work whose
//                    duration is not known in advance, like a navmesh bake.
//
// A hold could not be expressed as a Block: picking a duration for something that
// finishes when it finishes means either unblocking early (input lands mid-operation)
// or late (the player sits at a dead menu). Both were observed with the navmesh bake,
// which ranges from a few milliseconds to seconds depending on room size and voxel size.
//
// HOLDS ARE COUNTED, NOT A BOOLEAN. Two systems can hold at once, and the input must
// stay shut until BOTH release — a bool would let whichever finished first reopen it.
// Holds are also keyed by reason so a leaked one can be named rather than guessed at:
// a stuck gate is a soft-locked game, and "input is dead" carries no clue on its own.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core
{
    public class InputGate : MonoBehaviour
    {
        [Tooltip("Default lockout applied by Block() with no argument.")]
        [SerializeField] private float _defaultDuration = 0.2f;

        [Tooltip("Seconds after which an open-ended Hold is force-released and logged " +
                 "as an error. A safety net, not a mechanism: a hold that hits this " +
                 "is a bug, but a soft-locked headset is worse than a wrong navmesh. " +
                 "0 disables the net.")]
        [SerializeField] private float _holdTimeout = 30f;

        private float _unblockAt;

        // Reason -> when it was taken. A dictionary rather than a counter so a leak
        // can be reported by name.
        private readonly Dictionary<string, float> _holds = new();

        /// <summary>True while inputs should be ignored.</summary>
        public bool IsBlocked => _holds.Count > 0 || Time.unscaledTime < _unblockAt;

        /// <summary>True while something is holding the gate open-endedly. Lets UI say
        /// "working" rather than simply going dead.</summary>
        public bool IsHeld => _holds.Count > 0;

        /// <summary>Why the gate is held, for a status label. Empty when it is not.</summary>
        public string HoldReason
        {
            get
            {
                foreach (var kv in _holds) return kv.Key;
                return string.Empty;
            }
        }

        private void OnEnable()  => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        /// <summary>Start a lockout for the given seconds (or the default).</summary>
        public void Block(float seconds = -1f)
        {
            float d = seconds > 0f ? seconds : _defaultDuration;
            float until = Time.unscaledTime + d;
            if (until > _unblockAt) _unblockAt = until;
        }

        /// <summary>
        /// Hold the gate open-endedly until <see cref="Release"/> is called with the
        /// same reason. Re-taking a hold that is already up refreshes its timestamp
        /// rather than nesting, so a caller that cannot tell whether it already holds
        /// one stays correct.
        /// </summary>
        public void Hold(string reason)
        {
            if (string.IsNullOrEmpty(reason)) reason = "unnamed";
            _holds[reason] = Time.unscaledTime;
        }

        /// <summary>Release a hold. Safe to call when none is up.</summary>
        public void Release(string reason)
        {
            if (string.IsNullOrEmpty(reason)) reason = "unnamed";
            if (!_holds.Remove(reason)) return;

            // The still-held trigger that was pressed before the wait must not act the
            // instant the gate reopens — the same bleed every mode button guards against.
            Block();
        }

        private void Update()
        {
            if (_holdTimeout <= 0f || _holds.Count == 0) return;

            // Force-release a hold that outlived its timeout. Collected first because
            // removing from a dictionary while enumerating it throws.
            _expired.Clear();
            float now = Time.unscaledTime;

            foreach (var kv in _holds)
                if (now - kv.Value > _holdTimeout) _expired.Add(kv.Key);

            for (int i = 0; i < _expired.Count; i++)
            {
                Debug.LogError($"[VRMP] InputGate: hold '{_expired[i]}' exceeded " +
                               $"{_holdTimeout:F0} s and was force-released. Something " +
                               "took a hold and never gave it back — input would have " +
                               "stayed dead.", this);
                _holds.Remove(_expired[i]);
            }

            if (_expired.Count > 0) Block();
        }

        private readonly List<string> _expired = new();

        // Convenience: check + optionally re-arm from anywhere.
        public static bool Blocked =>
            GameContext.Get<InputGate>() is { IsBlocked: true };

        public static void Trigger(float seconds = -1f) =>
            GameContext.Get<InputGate>()?.Block(seconds);

        /// <summary>True while an open-ended hold is up (as opposed to a short fuse).</summary>
        public static bool Held =>
            GameContext.Get<InputGate>() is { IsHeld: true };

        public static void TakeHold(string reason) =>
            GameContext.Get<InputGate>()?.Hold(reason);

        public static void ReleaseHold(string reason) =>
            GameContext.Get<InputGate>()?.Release(reason);
    }
}
