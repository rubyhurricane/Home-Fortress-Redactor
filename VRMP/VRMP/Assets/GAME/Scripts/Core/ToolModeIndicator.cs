// ToolModeIndicator.cs
// Universal game-state indicator: switches GameObjects on and off to match which tool
// modes are currently active.
//
// One of these can drive any number of indicators. Each entry says "when THIS mode is
// on, show these objects and hide those" — so a single component can light a lamp for
// ORTHO, swap a button's icon for PIN, and hide a hint panel while opening-edit runs.
//
// Reads state through IToolMode/ToolModes, so it references no tool class directly and
// a new tool needs no change here — only a new ToolModeId and the interface on the tool.
//
// Polling rather than events: the tools expose plain properties set from buttons and
// from code (PinController.Active is a bare auto-property), so there is nothing to
// subscribe to. The poll is a handful of bool reads per frame and only touches
// SetActive when a value actually CHANGES — repeatedly calling SetActive with the value
// it already has still walks the object's children and dirties the transform hierarchy.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Core
{
    public class ToolModeIndicator : MonoBehaviour
    {
        [Serializable]
        public class Entry
        {
            [Tooltip("Which tool mode this entry watches.")]
            public ToolModeId Mode = ToolModeId.Ortho;

            [Tooltip("Enabled while the mode is ON, disabled while it is OFF.")]
            public GameObject[] ShowWhenOn;

            [Tooltip("Enabled while the mode is OFF, disabled while it is ON. " +
                     "For the 'inactive' half of an indicator — an unlit lamp, a hint.")]
            public GameObject[] ShowWhenOff;

            [Tooltip("Log every change of this mode. Handy on-device, where the only " +
                     "way to see state is logcat.")]
            public bool LogChanges;

            // Last state pushed to the objects. Nullable so the FIRST evaluation always
            // counts as a change: without it, a mode that starts off would never get its
            // ShowWhenOff objects enabled, and the scene's authored state would silently
            // stand in for the indicator's.
            [NonSerialized] public bool? Applied;
        }

        [Tooltip("One entry per mode you want to visualise. The same GameObject may " +
                 "appear in several entries, but the LAST entry to write it wins.")]
        [SerializeField] private List<Entry> _entries = new();

        [Tooltip("Re-check every frame. Off = evaluate once on enable, then only when " +
                 "Refresh() is called manually.")]
        [SerializeField] private bool _poll = true;

        private void OnEnable()
        {
            // Force a full push: the modes may have registered before this component
            // woke up, and the scene's authored on/off state is not necessarily right.
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i] != null) _entries[i].Applied = null;

            Refresh();
        }

        private void Update()
        {
            if (_poll) Refresh();
        }

        /// <summary>
        /// Re-read every watched mode and apply any that changed. Public so a button can
        /// call it straight after toggling, instead of waiting a frame.
        /// </summary>
        public void Refresh()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e == null) continue;

                bool on = ToolModes.IsActive(e.Mode);
                if (e.Applied == on) continue;

                e.Applied = on;
                Apply(e.ShowWhenOn, on);
                Apply(e.ShowWhenOff, !on);

                if (e.LogChanges)
                    Debug.Log($"[VRMP] ToolModeIndicator: {e.Mode} now {(on ? "ON" : "OFF")}");
            }
        }

        private static void Apply(GameObject[] objects, bool state)
        {
            if (objects == null) return;
            for (int i = 0; i < objects.Length; i++)
            {
                var go = objects[i];
                // A null slot is an unfilled inspector row, not an error. Comparing
                // activeSelf keeps this a no-op when nothing actually moved.
                if (go != null && go.activeSelf != state) go.SetActive(state);
            }
        }
    }
}
