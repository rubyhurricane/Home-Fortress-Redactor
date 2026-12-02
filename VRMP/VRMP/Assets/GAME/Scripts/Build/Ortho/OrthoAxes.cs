// OrthoAxes.cs
// The custom axis frame used by ORTHO mode: a center (grid origin) plus a horizontal
// yaw rotation. Provides the three axes (right/up/forward) that ORTHO snapping moves
// along. Registered in GameContext so the drag/manipulate systems can read it.
//
// Put this on an "Ortho Axes" object; a marker prefab can visualize it.

using UnityEngine;
using VRMP.Core;

namespace VRMP.Build.Ortho
{
    public class OrthoAxes : MonoBehaviour, IToolMode
    {
        // --- IToolMode: the shared "is this tool on?" view (see IToolMode.cs). ---
        public ToolModeId ModeId => ToolModeId.Ortho;
        public bool IsModeActive => _enabled;
        public void SetModeActive(bool on) => OrthoEnabled = on;  // refreshes the grid


        [Tooltip("Whether ORTHO snapping is currently on.")]
        [SerializeField] private bool _enabled = false;

        [Tooltip("Grid object shown while ORTHO is ON (the ON/OFF indicator).")]
        [SerializeField] private GameObject _grid;

        public bool OrthoEnabled
        {
            get => _enabled;
            set { _enabled = value; RefreshGrid(); }
        }

        public void ToggleOrtho() => OrthoEnabled = !_enabled;

        /// <summary>
        /// Show the grid regardless of whether snapping is on.
        ///
        /// Grid visibility and snapping are NOT the same fact, though they usually agree.
        /// While the player is placing the axis frame (OrthoSetup) the grid has to be
        /// visible — it is the thing being aimed — but snapping need not be on, and may
        /// be forced off by a gate. Tying the grid to _enabled alone meant entering setup
        /// hid the very grid you were setting up.
        /// </summary>
        public bool ForceGridVisible
        {
            get => _forceGrid;
            set { if (_forceGrid == value) return; _forceGrid = value; RefreshGrid(); }
        }
        private bool _forceGrid;

        private void RefreshGrid()
        {
            if (_grid != null) _grid.SetActive(_enabled || _forceGrid);
        }

        // Grid origin (center) is this transform's position; yaw is its Y rotation.
        public Vector3 Center => transform.position;

        // The three world-space axes of the frame (Y stays world-up; X/Z rotate by yaw).
        public Vector3 AxisX => transform.right;
        public Vector3 AxisY => Vector3.up;
        public Vector3 AxisZ => transform.forward;

        private void OnEnable()
        {
            GameContext.Register(this);
            ToolModes.Register(this);
            RefreshGrid(); // sync grid to the initial state
        }
        private void OnDisable()
        {
            GameContext.Unregister(this);
            ToolModes.Unregister(this);
        }

        /// <summary>
        /// Snap a movement delta to the single dominant axis of this frame.
        /// Returns the delta projected onto whichever axis it aligns with most.
        /// </summary>
        public Vector3 SnapDelta(Vector3 worldDelta)
        {
            Vector3 axis = DominantAxis(worldDelta);
            return axis * Vector3.Dot(worldDelta, axis);
        }

        /// <summary>
        /// The frame axis (unit, positive direction) a movement delta aligns with most —
        /// the axis SnapDelta keeps. Separate so the on-screen axis guide shows exactly
        /// the line the object is held to.
        /// </summary>
        public Vector3 DominantAxis(Vector3 worldDelta)
        {
            float ax = Mathf.Abs(Vector3.Dot(worldDelta, AxisX));
            float ay = Mathf.Abs(Vector3.Dot(worldDelta, AxisY));
            float az = Mathf.Abs(Vector3.Dot(worldDelta, AxisZ));
            if (ax >= ay && ax >= az) return AxisX;
            if (ay >= ax && ay >= az) return AxisY;
            return AxisZ;
        }

        /// <summary>Snap a world position onto the dominant axis line through a base point.</summary>
        public Vector3 SnapPosition(Vector3 from, Vector3 desired)
        {
            return from + SnapDelta(desired - from);
        }
    }
}
