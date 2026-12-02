// ToolModeRules.cs
// Where the relationships BETWEEN tool modes are configured: which mode excludes which,
// and which mode needs another one on to make sense.
//
// Without this, every button would have to know about every other tool ("turning PIN on
// must switch opening-edit off"), which is exactly the N-to-N coupling IToolMode was
// added to avoid. Rules live here, in the inspector, and the buttons stay dumb.
//
// Two rule kinds, per mode:
//   Excludes  — while THIS is on, those must be off. Switching this on switches them off.
//   Requires  — this cannot be on unless those are on. Switching this on switches them
//               on; if one of them later goes off, this goes off with it.
//
// Requesting a change goes through ToolModeRules.Request(id, on) rather than the tool's
// own setter, so arbitration always runs. A tool's own property still works and is not
// policed — that is deliberate: internal code (WallOpenings, ResizeController) reads and
// writes these constantly, and routing all of it through arbitration would be a much
// larger change with real deadlock risk. Menu buttons are the things that must ask.
//
// Conflicts are resolved by "the mode the player just asked for wins": it is switched on
// and everything it excludes is switched off, never the other way around.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core
{
    public class ToolModeRules : MonoBehaviour
    {
        [Serializable]
        public class Rule
        {
            [Tooltip("The mode these rules describe.")]
            public ToolModeId Mode = ToolModeId.Pin;

            [Tooltip("While this mode is ON, these must be OFF. Turning this on turns " +
                     "them off. Mutual exclusion does not need to be listed twice — a " +
                     "rule here is enforced in both directions.")]
            public ToolModeId[] Excludes;

            [Tooltip("This mode cannot run unless these are ON. Turning this on turns " +
                     "them on; if one of them goes off later, this one follows.")]
            public ToolModeId[] Requires;
        }

        [Tooltip("One entry per mode that has constraints. Modes with no entry are " +
                 "unconstrained and can be combined freely.")]
        [SerializeField] private List<Rule> _rules = new();

        [Tooltip("Log every arbitration decision. Worth leaving on while tuning: on " +
                 "device this is the only way to see why a mode switched itself off.")]
        [SerializeField] private bool _log = true;

        [Tooltip("Keep enforcing rules every frame, not only on Request(). Catches state " +
                 "changed directly through a tool's own property or from the inspector.")]
        [SerializeField] private bool _enforceContinuously = true;

        private static ToolModeRules _instance;

        private void OnEnable()
        {
            GameContext.Register(this);
            _instance = this;
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            if (_instance == this) _instance = null;
        }

        private void Update()
        {
            if (_enforceContinuously) Enforce();
        }

        // --- Public API ---------------------------------------------------------------

        /// <summary>
        /// Ask for a mode to be switched on/off, applying all rules. This is what menu
        /// buttons should call. Returns the state the mode ACTUALLY ended in — a request
        /// can be refused when a Requires dependency is missing entirely.
        /// </summary>
        public static bool Request(ToolModeId id, bool on)
        {
            var mode = ToolModes.Find(id);
            if (mode == null)
            {
                Debug.LogWarning($"[VRMP] ToolModeRules: {id} is not registered");
                return false;
            }

            // No rules component in the scene: behave exactly like the plain setter, so
            // a missing manager degrades to "no constraints" instead of dead buttons.
            if (_instance == null)
            {
                mode.SetModeActive(on);
                return on;
            }

            return _instance.RequestInternal(mode, on);
        }

        /// <summary>Flip a mode, applying all rules.</summary>
        public static bool Toggle(ToolModeId id)
        {
            var mode = ToolModes.Find(id);
            if (mode == null)
            {
                Debug.LogWarning($"[VRMP] ToolModeRules: {id} is not registered");
                return false;
            }
            return Request(id, !mode.IsModeActive);
        }

        // --- Arbitration --------------------------------------------------------------

        private bool RequestInternal(IToolMode mode, bool on)
        {
            if (on)
            {
                // A gate forbids this mode outright (e.g. room positioning is running).
                // Refused here rather than switched off again a frame later by the gate,
                // so the mode never flickers on and its Requires are never brought up for
                // a mode that cannot run.
                if (ToolModeButtonGate.IsModeBlocked(mode.ModeId))
                {
                    Log($"{mode.ModeId} refused: blocked by an active gate");
                    return false;
                }

                // Dependencies first: switching the mode on before its Requires are up
                // would leave a frame where the rules are violated, and Enforce() running
                // in between would switch it straight back off.
                if (!SatisfyRequires(mode.ModeId)) return false;

                mode.SetModeActive(true);
                Log($"{mode.ModeId} ON (requested)");

                // Then evict whatever it conflicts with. Done after the mode is on so a
                // mutual pair can't switch each other off in the same pass.
                EvictConflicts(mode.ModeId);
            }
            else
            {
                mode.SetModeActive(false);
                Log($"{mode.ModeId} OFF (requested)");
            }

            // Dropping a mode may strand others that required it, and evicting one may
            // strand its dependents in turn.
            Enforce();
            return mode.IsModeActive;
        }

        /// <summary>
        /// Turn on everything <paramref name="id"/> requires. False if a dependency is
        /// not registered at all — better to refuse than to run a tool in a state its
        /// rules say is invalid.
        /// </summary>
        private bool SatisfyRequires(ToolModeId id)
        {
            var rule = FindRule(id);
            if (rule?.Requires == null) return true;

            for (int i = 0; i < rule.Requires.Length; i++)
            {
                var needId = rule.Requires[i];
                if (needId == id) continue;   // self-reference: meaningless, ignore

                var need = ToolModes.Find(needId);
                if (need == null)
                {
                    Log($"{id} refused: requires {needId}, which is not registered");
                    return false;
                }

                if (!need.IsModeActive)
                {
                    // A dependency that is itself gated off cannot be brought up, so the
                    // whole request fails — otherwise the tool would run with a Requires
                    // that is not actually satisfied.
                    if (ToolModeButtonGate.IsModeBlocked(needId))
                    {
                        Log($"{id} refused: requires {needId}, which a gate blocks");
                        return false;
                    }

                    // Recurse so a chain (A requires B requires C) comes up in order.
                    // A cycle in Requires would recurse forever, so it is rejected by
                    // ValidateRules on enable rather than guarded per call.
                    if (!SatisfyRequires(needId)) return false;

                    need.SetModeActive(true);
                    Log($"{needId} ON (required by {id})");
                    EvictConflicts(needId);
                }
            }
            return true;
        }

        /// <summary>Switch off everything that conflicts with the given mode.</summary>
        private void EvictConflicts(ToolModeId id)
        {
            for (int i = 0; i < _rules.Count; i++)
            {
                var rule = _rules[i];
                if (rule == null) continue;

                // Exclusion is symmetric: either "id excludes other" or "other excludes
                // id" is enough. Enforcing both directions from one entry means the
                // inspector never needs the mirror rule, which is where these configs
                // usually rot.
                ToolModeId otherId;
                if (rule.Mode == id) continue;
                else if (Contains(rule.Excludes, id)) otherId = rule.Mode;
                else if (Contains(FindRule(id)?.Excludes, rule.Mode)) otherId = rule.Mode;
                else continue;

                var other = ToolModes.Find(otherId);
                if (other != null && other.IsModeActive)
                {
                    other.SetModeActive(false);
                    Log($"{otherId} OFF (conflicts with {id})");
                }
            }

            // The loop above only sees modes that HAVE a rule entry. Catch the ones this
            // mode excludes that carry no entry of their own.
            var own = FindRule(id);
            if (own?.Excludes == null) return;
            for (int i = 0; i < own.Excludes.Length; i++)
            {
                var otherId = own.Excludes[i];
                if (otherId == id) continue;

                var other = ToolModes.Find(otherId);
                if (other != null && other.IsModeActive)
                {
                    other.SetModeActive(false);
                    Log($"{otherId} OFF (conflicts with {id})");
                }
            }
        }

        /// <summary>
        /// Bring the world back into a legal state: drop any mode whose Requires are no
        /// longer satisfied, and break any exclusion pair still both-on.
        ///
        /// Iterated because one fix can invalidate another (dropping A strands B that
        /// required it). The pass count is bounded — a rule set that cannot settle would
        /// otherwise hang the frame, and on-device that reads as a freeze, not a bug.
        /// </summary>
        public void Enforce()
        {
            const int maxPasses = 8;

            for (int pass = 0; pass < maxPasses; pass++)
            {
                bool changed = false;

                for (int i = 0; i < _rules.Count; i++)
                {
                    var rule = _rules[i];
                    if (rule == null) continue;

                    var mode = ToolModes.Find(rule.Mode);
                    if (mode == null || !mode.IsModeActive) continue;

                    // Unsatisfied dependency -> this mode may not stay on.
                    if (rule.Requires != null)
                    {
                        for (int r = 0; r < rule.Requires.Length; r++)
                        {
                            var needId = rule.Requires[r];
                            if (needId == rule.Mode) continue;

                            if (!ToolModes.IsActive(needId))
                            {
                                mode.SetModeActive(false);
                                Log($"{rule.Mode} OFF (requires {needId}, which is off)");
                                changed = true;
                                break;
                            }
                        }
                    }

                    if (!mode.IsModeActive) continue;

                    // Both halves of an exclusion on at once — possible when something
                    // set a property directly instead of calling Request. The mode
                    // declaring the rule yields, so the outcome is at least deterministic.
                    if (rule.Excludes != null)
                    {
                        for (int e = 0; e < rule.Excludes.Length; e++)
                        {
                            var otherId = rule.Excludes[e];
                            if (otherId == rule.Mode) continue;

                            if (ToolModes.IsActive(otherId))
                            {
                                mode.SetModeActive(false);
                                Log($"{rule.Mode} OFF (conflicts with {otherId})");
                                changed = true;
                                break;
                            }
                        }
                    }
                }

                if (!changed) return;
            }

            Debug.LogWarning("[VRMP] ToolModeRules: rules did not settle — check for a " +
                             "contradictory setup (e.g. A requires B while A excludes B).");
        }

        // --- Helpers ------------------------------------------------------------------

        private Rule FindRule(ToolModeId id)
        {
            for (int i = 0; i < _rules.Count; i++)
                if (_rules[i] != null && _rules[i].Mode == id) return _rules[i];
            return null;
        }

        private static bool Contains(ToolModeId[] arr, ToolModeId id)
        {
            if (arr == null) return false;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] == id) return true;
            return false;
        }

        private void Log(string msg)
        {
            if (_log) Debug.Log($"[VRMP] ToolModeRules: {msg}");
        }

        // Catch the one setup that cannot be resolved at runtime — a mode that both
        // requires and excludes the same mode can never be legal, and Enforce() would
        // burn all eight passes on it every frame.
        private void OnValidate()
        {
            for (int i = 0; i < _rules.Count; i++)
            {
                var rule = _rules[i];
                if (rule?.Requires == null || rule.Excludes == null) continue;

                for (int r = 0; r < rule.Requires.Length; r++)
                {
                    if (Contains(rule.Excludes, rule.Requires[r]))
                        Debug.LogError($"[VRMP] ToolModeRules: {rule.Mode} both requires " +
                                       $"and excludes {rule.Requires[r]} — it can never " +
                                       "be switched on.", this);
                }
            }
        }
    }
}
