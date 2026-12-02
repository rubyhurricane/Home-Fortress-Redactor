// ToolModeButtonGate.cs
// Greys buttons out while a state makes them meaningless — "in room positioning, only
// ORTHO is available".
//
// WHY interactable AND NOT SetActive
// ToolModeIndicator already switches GameObjects on and off, and it would be the obvious
// tool for this. It is the wrong one: a button that vanishes takes its slot in the layout
// with it, so the whole menu reflows and every remaining button lands somewhere new — in
// VR, where the player is aiming a hand at a remembered position, that is worse than a
// dead button. A greyed button stays put and says "not now" instead of "gone".
//
// It also costs nothing to enforce, because both input paths already honour it:
//   - HandUIClicker skips a Selectable whose interactable is false (the ray),
//   - PhysicalButtonRelay refuses to fire at a non-interactable target (the finger).
// So setting one bool closes both doors, and no button script needs to know about this.
//
// TWO AXES, ONE RULE
// A gate can key on either kind of state, because the two are unrelated:
//   - InteractionMode  — the mode machine (Main, RoomPositioning, OrthoSetup, Pause);
//   - ToolModeId       — the toggleable tools (Ortho, Pin, Magnet, OpeningEdit).
// Room positioning is an InteractionMode, so it is NOT in ToolModeId and deliberately
// was not added there: tool modes combine freely and are owned by their tool, while
// interaction modes are exclusive and owned by the mode machine. Collapsing them would
// mean one of the two loses its rules.
//
// SETUP for "only ORTHO during room positioning": one gate, When Mode = RoomPositioning,
// Effect = DisableAll, and put the ortho button in Except.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Modes;

namespace VRMP.Core
{
    // VRMP.Modes (imported for InteractionMode) has its own Selectable — the gameplay
    // marker component used by SelectionController, unrelated to the UI one. Both names
    // are in scope here, so the UI type is spelled out via an alias.
    using UISelectable = UnityEngine.UI.Selectable;
    using Phys = VRMP.Build.Physical.PhysicalButton;

    public class ToolModeButtonGate : MonoBehaviour
    {
        public enum Trigger
        {
            [Tooltip("Active while the mode machine is in When Mode.")]
            InteractionMode,
            [Tooltip("Active while the tool in When Tool is switched ON.")]
            ToolActive,
            [Tooltip("Active while the tool in When Tool is switched OFF.")]
            ToolInactive,
        }

        public enum Effect
        {
            [Tooltip("Disable the listed buttons, leave the rest alone.")]
            DisableListed,
            [Tooltip("Disable every button under Root except the ones in Except. " +
                     "This is the 'only X is available' case.")]
            DisableAll,
        }

        [Serializable]
        public class Gate
        {
            [Tooltip("What switches this gate on.")]
            public Trigger When = Trigger.InteractionMode;

            [Tooltip("Used when When = InteractionMode.")]
            public InteractionMode WhenMode = Modes.InteractionMode.RoomPositioning;

            [Tooltip("Used when When = ToolActive / ToolInactive.")]
            public ToolModeId WhenTool = ToolModeId.Ortho;

            [Space]
            public Effect Does = Effect.DisableAll;

            [Tooltip("DisableAll: every UI button and PhysicalButton under these roots is " +
                     "affected. Leave empty to use the object this component sits on.")]
            public Transform[] Roots;

            [Tooltip("DisableAll: these stay usable. DisableListed: these get disabled.")]
            public UISelectable[] Except;

            [Tooltip("Same as Except, for finger-pressed buttons. A PhysicalButton wired " +
                     "straight to a UnityEvent has no Selectable, so it is listed here.")]
            public VRMP.Build.Physical.PhysicalButton[] ExceptPhysical;

            [Tooltip("Tool modes that must be OFF while this gate holds. They are switched " +
                     "off when the gate closes and cannot be switched back on until it " +
                     "lifts.\n\n" +
                     "Greying the button is not enough on its own: a mode already ON when " +
                     "the gate closes would stay on, and a mode can also be toggled from " +
                     "code. List the modes whose buttons this gate blocks.")]
            public ToolModeId[] ForceOff;

            [Tooltip("DisableAll: keep these modes alive even though their buttons are " +
                     "gated. For a tool that stays useful in this state — ORTHO during " +
                     "room positioning — but should not be re-toggled.\n\n" +
                     "Ignored unless Force Off Unlisted Modes is on.")]
            public ToolModeId[] KeepOn;

            [Tooltip("DisableAll only: switch off EVERY registered tool mode except the " +
                     "ones in Keep On. Saves listing them all in Force Off, and covers " +
                     "modes added later.")]
            public bool ForceOffUnlistedModes;

            [Tooltip("Also switch these objects on while the gate is active — a hint " +
                     "panel, an overlay. Off again when it lifts. Optional.")]
            public GameObject[] ShowWhileActive;

            [Tooltip("Buttons that are the ONLY way out of the state this gate keys on. " +
                     "They stay usable no matter what, and a warning is logged if a rule " +
                     "would have disabled them.\n\n" +
                     "The ortho button in OrthoSetup is the case this exists for: gating " +
                     "it there locks the player in the mode with no exit.")]
            public UISelectable[] NeverDisable;

            [Tooltip("Same as Never Disable, for finger-pressed buttons.")]
            public Phys[] NeverDisablePhysical;
        }

        [Tooltip("Each gate says: while THIS state holds, those buttons are unavailable.")]
        [SerializeField] private List<Gate> _gates = new();

        [Tooltip("Re-check every frame. Off = only on Refresh().")]
        [SerializeField] private bool _poll = true;

        [SerializeField] private bool _log;

        // Buttons this component switched off, and the value they had before. Restoring
        // the REMEMBERED value matters: a button disabled for its own reasons (nothing
        // selected, no room saved) must stay disabled when the gate lifts, and blindly
        // writing true would quietly re-enable it.
        private readonly Dictionary<UISelectable, bool> _suppressed = new();

        // Reused across frames so a per-frame gate evaluation allocates nothing.
        private readonly HashSet<UISelectable> _shouldDisable = new();
        private readonly List<UISelectable> _scratch = new();
        private readonly List<UISelectable> _toRestore = new();

        // The same bookkeeping for finger-pressed buttons, which are not Selectables.
        private readonly Dictionary<Phys, bool> _suppressedPhys = new();
        private readonly HashSet<Phys> _shouldDisablePhys = new();
        private readonly List<Phys> _physScratch = new();
        private readonly List<Phys> _physToRestore = new();

        // Modes forbidden by whichever gates are active this frame.
        private readonly HashSet<ToolModeId> _blockedModes = new();

        private void OnEnable()
        {
            if (!_instances.Contains(this)) _instances.Add(this);
            Refresh();
        }

        private void OnDisable()
        {
            _instances.Remove(this);

            // A gate that goes away stops blocking. The modes it switched off are NOT
            // switched back on: the player asked for them before the gate closed, and
            // silently resuming a tool minutes later is worse than leaving it off.
            _blockedModes.Clear();

            // Never leave a button dead because this component went away.
            foreach (var kv in _suppressed)
                if (kv.Key != null) kv.Key.interactable = kv.Value;
            _suppressed.Clear();

            foreach (var kv in _suppressedPhys)
                if (kv.Key != null) kv.Key.Interactable = kv.Value;
            _suppressedPhys.Clear();
        }

        private void Update()
        {
            if (_poll) Refresh();
        }

        /// <summary>Re-evaluate every gate and apply the result.</summary>
        public void Refresh()
        {
            _shouldDisable.Clear();
            _shouldDisablePhys.Clear();
            _blockedModes.Clear();

            for (int i = 0; i < _gates.Count; i++)
            {
                var gate = _gates[i];
                if (gate == null) continue;

                bool active = IsActive(gate);
                Apply(gate.ShowWhileActive, active);
                if (!active) continue;

                CollectBlockedModes(gate);

                if (gate.Does == Effect.DisableListed)
                {
                    if (gate.Except != null)
                        for (int e = 0; e < gate.Except.Length; e++)
                            if (gate.Except[e] != null) _shouldDisable.Add(gate.Except[e]);

                    if (gate.ExceptPhysical != null)
                        for (int e = 0; e < gate.ExceptPhysical.Length; e++)
                            if (gate.ExceptPhysical[e] != null)
                                _shouldDisablePhys.Add(gate.ExceptPhysical[e]);
                }
                else
                {
                    CollectUnder(gate, _scratch, _physScratch);

                    for (int s = 0; s < _scratch.Count; s++)
                    {
                        var sel = _scratch[s];
                        if (sel != null && !Contains(gate.Except, sel)) _shouldDisable.Add(sel);
                    }

                    for (int s = 0; s < _physScratch.Count; s++)
                    {
                        var pb = _physScratch[s];
                        if (pb != null && !Contains(gate.ExceptPhysical, pb))
                            _shouldDisablePhys.Add(pb);
                    }
                }
            }

            // Escape hatches win over every gate, including gates other than the one that
            // listed them — a button that is someone's only way out must never be dead,
            // and two gates overlapping is exactly when that happens by accident.
            for (int i = 0; i < _gates.Count; i++)
            {
                var gate = _gates[i];
                if (gate == null) continue;

                if (gate.NeverDisable != null)
                    for (int e = 0; e < gate.NeverDisable.Length; e++)
                    {
                        var sel = gate.NeverDisable[e];
                        if (sel != null && _shouldDisable.Remove(sel) && _log)
                            Debug.LogWarning($"[VRMP] ToolModeButtonGate: kept '{sel.name}' " +
                                             "usable — it is marked Never Disable", sel);
                    }

                if (gate.NeverDisablePhysical != null)
                    for (int e = 0; e < gate.NeverDisablePhysical.Length; e++)
                    {
                        var pb = gate.NeverDisablePhysical[e];
                        if (pb != null && _shouldDisablePhys.Remove(pb) && _log)
                            Debug.LogWarning($"[VRMP] ToolModeButtonGate: kept '{pb.name}' " +
                                             "usable — it is marked Never Disable", pb);
                    }
            }

            // Disable everything newly gated, remembering its previous value once.
            foreach (var sel in _shouldDisable)
            {
                if (sel == null) continue;
                if (!_suppressed.ContainsKey(sel))
                {
                    _suppressed[sel] = sel.interactable;
                    if (_log && sel.interactable)
                        Debug.Log($"[VRMP] ToolModeButtonGate: '{sel.name}' disabled", sel);
                }
                if (sel.interactable) sel.interactable = false;
            }

            // Restore anything no longer gated. Collected first — the dictionary cannot
            // be modified while it is being enumerated.
            _toRestore.Clear();
            foreach (var kv in _suppressed)
                if (kv.Key == null || !_shouldDisable.Contains(kv.Key)) _toRestore.Add(kv.Key);

            for (int i = 0; i < _toRestore.Count; i++)
            {
                var sel = _toRestore[i];
                if (sel != null)
                {
                    sel.interactable = _suppressed[sel];
                    if (_log) Debug.Log($"[VRMP] ToolModeButtonGate: '{sel.name}' restored", sel);
                }
                _suppressed.Remove(sel);
            }

            // --- the same, for finger-pressed buttons ---
            foreach (var pb in _shouldDisablePhys)
            {
                if (pb == null) continue;
                if (!_suppressedPhys.ContainsKey(pb))
                {
                    _suppressedPhys[pb] = pb.Interactable;
                    if (_log && pb.Interactable)
                        Debug.Log($"[VRMP] ToolModeButtonGate: '{pb.name}' disabled", pb);
                }
                if (pb.Interactable) pb.Interactable = false;
            }

            _physToRestore.Clear();
            foreach (var kv in _suppressedPhys)
                if (kv.Key == null || !_shouldDisablePhys.Contains(kv.Key))
                    _physToRestore.Add(kv.Key);

            for (int i = 0; i < _physToRestore.Count; i++)
            {
                var pb = _physToRestore[i];
                if (pb != null)
                {
                    pb.Interactable = _suppressedPhys[pb];
                    if (_log) Debug.Log($"[VRMP] ToolModeButtonGate: '{pb.name}' restored", pb);
                }
                _suppressedPhys.Remove(pb);
            }

            // Last: greying a button only stops the next press. This is what actually
            // makes an incompatible mode impossible while the gate holds.
            EnforceBlockedModes();
        }

        /// <summary>Gather the modes this (already-active) gate forbids.</summary>
        private void CollectBlockedModes(Gate gate)
        {
            if (gate.ForceOff != null)
                for (int i = 0; i < gate.ForceOff.Length; i++)
                    _blockedModes.Add(gate.ForceOff[i]);

            if (!gate.ForceOffUnlistedModes || gate.Does != Effect.DisableAll) return;

            // "Everything except the exceptions." Walks the registry rather than the enum
            // so a mode with no instance in the scene is never reported as blocked.
            var all = ToolModes.All;
            for (int i = 0; i < all.Count; i++)
            {
                var m = all[i];
                if (m == null) continue;
                if (!Contains(gate.KeepOn, m.ModeId)) _blockedModes.Add(m.ModeId);
            }
        }

        /// <summary>
        /// Switch off every mode a gate forbids.
        ///
        /// Runs every frame rather than only on the gate's rising edge, which is what
        /// makes it a real block instead of a one-off: a button is not the only way a
        /// mode turns on, and ToolModeRules can bring one up as a Requires dependency.
        /// Re-asserting each frame means a mode cannot slip through between checks.
        /// </summary>
        private void EnforceBlockedModes()
        {
            foreach (var id in _blockedModes)
            {
                var mode = ToolModes.Find(id);
                if (mode == null || !mode.IsModeActive) continue;

                mode.SetModeActive(false);
                if (_log)
                    Debug.Log($"[VRMP] ToolModeButtonGate: {id} switched OFF — blocked by " +
                              "an active gate", this);
            }
        }

        /// <summary>
        /// Is this mode currently forbidden by some gate? ToolModeRules asks before
        /// honouring a request, so a blocked mode cannot be switched on from code or as
        /// another mode's dependency — not merely switched off again a frame later.
        /// </summary>
        public static bool IsModeBlocked(ToolModeId id)
        {
            for (int i = 0; i < _instances.Count; i++)
            {
                var inst = _instances[i];
                if (inst != null && inst.isActiveAndEnabled && inst._blockedModes.Contains(id))
                    return true;
            }
            return false;
        }

        private static readonly List<ToolModeButtonGate> _instances = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnLoad() => _instances.Clear();

        private static bool Contains(ToolModeId[] arr, ToolModeId id)
        {
            if (arr == null) return false;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] == id) return true;
            return false;
        }

        private static bool IsActive(Gate gate)
        {
            switch (gate.When)
            {
                case Trigger.ToolActive:
                    return ToolModes.IsActive(gate.WhenTool);

                case Trigger.ToolInactive:
                    return !ToolModes.IsActive(gate.WhenTool);

                default:
                    var mgr = GameContext.Get<InteractionModeManager>();
                    // No mode machine means no mode gate: an absent manager must not
                    // disable the entire menu with no way to get it back.
                    return mgr != null && mgr.Current == gate.WhenMode;
            }
        }

        private void CollectUnder(Gate gate, List<UISelectable> into, List<Phys> intoPhys)
        {
            into.Clear();
            intoPhys.Clear();

            // No root configured: this object's own hierarchy. Deliberately not the whole
            // scene — a gate that silently reached every canvas would disable the pause
            // menu too, and the player could not leave the mode that gated it.
            if (gate.Roots == null || gate.Roots.Length == 0)
            {
                GetComponentsInChildren(true, into);
                GetComponentsInChildren(true, intoPhys);
                return;
            }

            for (int i = 0; i < gate.Roots.Length; i++)
            {
                var root = gate.Roots[i];
                if (root == null) continue;

                _rootScratch.Clear();
                root.GetComponentsInChildren(true, _rootScratch);
                into.AddRange(_rootScratch);

                _rootPhysScratch.Clear();
                root.GetComponentsInChildren(true, _rootPhysScratch);
                intoPhys.AddRange(_rootPhysScratch);
            }
        }

        private readonly List<UISelectable> _rootScratch = new();
        private readonly List<Phys> _rootPhysScratch = new();

        private static bool Contains(UISelectable[] arr, UISelectable sel)
        {
            if (arr == null) return false;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] == sel) return true;
            return false;
        }

        private static bool Contains(Phys[] arr, Phys pb)
        {
            if (arr == null) return false;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] == pb) return true;
            return false;
        }

        private static void Apply(GameObject[] objects, bool state)
        {
            if (objects == null) return;
            for (int i = 0; i < objects.Length; i++)
            {
                var go = objects[i];
                if (go != null && go.activeSelf != state) go.SetActive(state);
            }
        }
    }
}
