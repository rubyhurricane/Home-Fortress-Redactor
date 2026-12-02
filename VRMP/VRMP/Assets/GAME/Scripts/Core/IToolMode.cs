// IToolMode.cs
// One common way to ask "is this tool switched on right now?".
//
// OpeningEditMode, OrthoAxes and PinController are each a toggleable tool, but each
// grew its own vocabulary for the same idea: EditEnabled/ToggleEdit,
// OrthoEnabled/ToggleOrtho, Active/Toggle. Anything that wants to react to tool state
// — an indicator, a HUD, a future "only one tool at a time" rule — had to know all
// three names and hard-reference all three types.
//
// The existing names are KEPT. They read well at their call sites
// (`ortho.OrthoEnabled`, `magnet.MagnetEnabled`) and are wired into the scene via
// UnityEvents, so renaming them would be churn with no gain. Each class just also
// implements this interface, forwarding to what it already has.
//
// NOTE on lookup: GameContext.Register<T> keys on the CONCRETE type (T is inferred
// from `Register(this)`), so GameContext.Get<IToolMode>() can never find these — and
// a single-slot registry could only hold one of them anyway. Use ToolModes below to
// enumerate them instead.

using System.Collections.Generic;

namespace VRMP.Core
{
    /// <summary>
    /// Identifies which toggleable tool a mode is, so state can be addressed without
    /// referencing the concrete class.
    ///
    /// APPEND ONLY. Nothing writes these to disk, but they ARE serialized as ints into the
    /// scene and prefabs — PhysicalButtonToolLatch._tool, ToolModeRules' Excludes/Requires,
    /// ToolModeButtonGate's WhenTool/ForceOff/KeepOn, ToolModeIndicator's entries. Inserting
    /// or reordering a value silently re-points every one of those at a different tool.
    /// </summary>
    public enum ToolModeId
    {
        OpeningEdit,
        Ortho,
        Pin,
        Magnet,
        Group,
        JointContacts,   // appended — see APPEND ONLY above
    }

    /// <summary>
    /// A tool that can be switched on and off, addressed without knowing its class.
    ///
    /// SetModeActive exists so the rules engine (ToolModeRules) can switch a conflicting
    /// tool off. Everyday toggling still goes through each tool's own button and its own
    /// named property — this is the arbitration path, not a second public API.
    /// </summary>
    public interface IToolMode
    {
        /// <summary>Which tool this is.</summary>
        ToolModeId ModeId { get; }

        /// <summary>Is the tool currently switched on?</summary>
        bool IsModeActive { get; }

        /// <summary>
        /// Switch the tool on or off. Implementations must route through whatever the
        /// tool's own setter does (hiding markers, clearing selection…) rather than
        /// writing the backing field, or arbitration would leave visuals behind.
        /// </summary>
        void SetModeActive(bool on);
    }

    /// <summary>
    /// The live set of tool modes.
    ///
    /// A separate registry rather than GameContext because GameContext holds ONE
    /// service per type and keys on concrete types; this needs all of them at once,
    /// under a shared interface. Modes add themselves in OnEnable and drop out in
    /// OnDisable, exactly like GameContext registration.
    /// </summary>
    public static class ToolModes
    {
        private static readonly List<IToolMode> _modes = new();

        /// <summary>All currently registered modes. Do not mutate.</summary>
        public static IReadOnlyList<IToolMode> All => _modes;

        public static void Register(IToolMode mode)
        {
            if (mode == null || _modes.Contains(mode)) return;
            _modes.Add(mode);
        }

        public static void Unregister(IToolMode mode)
        {
            if (mode == null) return;
            _modes.Remove(mode);
        }

        /// <summary>
        /// Is the given tool on? False when the mode is not registered at all — an
        /// absent tool must read as "off", never light an indicator up.
        /// </summary>
        public static bool IsActive(ToolModeId id)
        {
            for (int i = 0; i < _modes.Count; i++)
            {
                var m = _modes[i];
                if (m != null && m.ModeId == id) return m.IsModeActive;
            }
            return false;
        }

        /// <summary>The registered mode with this id, or null.</summary>
        public static IToolMode Find(ToolModeId id)
        {
            for (int i = 0; i < _modes.Count; i++)
            {
                var m = _modes[i];
                if (m != null && m.ModeId == id) return m;
            }
            return null;
        }

        // Domain reload safety: mirrors GameContext.ResetOnLoad, or entering Play in
        // the editor would leave destroyed modes in the list.
        [UnityEngine.RuntimeInitializeOnLoadMethod(
            UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnLoad() => _modes.Clear();
    }
}
