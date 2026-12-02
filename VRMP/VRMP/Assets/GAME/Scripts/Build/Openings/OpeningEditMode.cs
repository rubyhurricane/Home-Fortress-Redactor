// OpeningEditMode.cs
// The "show and edit existing openings" toggle.
//
// While it is ON, every wall spawns a selectable marker per opening: the hole itself is
// absence of mesh and cannot be pointed at, so the marker is what the player hovers,
// selects, resizes and deletes. Markers render with their own material so it is obvious
// which state you are in.
//
// While it is OFF, markers do not exist at all — not merely hidden — so they cost no
// physics and cannot intercept a ray meant for the wall.
//
// Built on the same shape as MagnetSnap: a toggleable service registered in GameContext
// that exposes plain state, so buttons and walls depend on nothing but this.

using UnityEngine;
using VRMP.Core;

namespace VRMP.Build.Openings
{
    public class OpeningEditMode : MonoBehaviour, IToolMode
    {
        // --- IToolMode: the shared "is this tool on?" view. EditEnabled stays the
        // name used at call sites; this is the type-agnostic alias. ---
        public ToolModeId ModeId => ToolModeId.OpeningEdit;
        public bool IsModeActive => _enabled;
        public void SetModeActive(bool on) => EditEnabled = on;  // runs Apply()


        [Tooltip("Whether opening-edit markers are currently shown.")]
        [SerializeField] private bool _enabled;

        [Header("Marker")]
        [Tooltip("Prefab used for the selectable opening marker. Should be a 1x1x1 cube " +
                 "with a centred pivot, on the opening-markers layer, carrying Selectable " +
                 "and ResizeProfile. Leave empty to generate a plain cube.")]
        [SerializeField] private GameObject _markerPrefab;

        [Tooltip("How far the marker sticks out past each wall face, as a fraction of the " +
                 "wall's thickness. It must protrude, or the wall surface wins the ray.")]
        [SerializeField, Range(0f, 1f)] private float _markerThicknessPad = 0.15f;

        public GameObject MarkerPrefab => _markerPrefab;
        public float MarkerThicknessPad => _markerThicknessPad;

        public bool EditEnabled
        {
            get => _enabled;
            set { if (_enabled == value) return; _enabled = value; Apply(); }
        }

        public void ToggleEdit() => EditEnabled = !_enabled;

        private void OnEnable()
        {
            GameContext.Register(this);
            ToolModes.Register(this);
            Apply();
        }

        private void OnDisable()
        {
            GameContext.Unregister(this);
            ToolModes.Unregister(this);

            // Leave nothing behind: markers must not outlive the service that owns them.
            var walls = WallOpenings.All;
            for (int i = 0; i < walls.Count; i++)
                walls[i]?.SetEditMarkersVisible(false);
        }

        private void Apply()
        {
            var walls = WallOpenings.All;
            for (int i = 0; i < walls.Count; i++)
            {
                walls[i]?.SetEditMarkersVisible(_enabled);

                // Frames are part of this mode too. Turning it off must black them out
                // immediately rather than waiting for the hover tracker to notice —
                // otherwise the wall the ray happens to rest on stays lit with no way to
                // clear it. Turning it ON leaves them hidden: hover decides from here.
                if (!_enabled) walls[i]?.SetFramesVisible(false);
            }

            // Turning the toggle off destroys the markers. If one of them was selected,
            // drop the selection first — otherwise SelectionController.Primary points at a
            // destroyed object and the resize arrows are left orphaned.
            if (!_enabled) ClearMarkerSelection();
        }

        private static void ClearMarkerSelection()
        {
            var sel = GameContext.Get<VRMP.Modes.SelectionController>();
            if (sel == null || sel.Primary == null) return;

            // Only clear if the selection IS a marker — toggling edit off should not
            // deselect an unrelated block the player was working on.
            if (sel.Primary.GetComponent<OpeningMarker>() != null)
                sel.ClearSelection();
        }
    }
}
