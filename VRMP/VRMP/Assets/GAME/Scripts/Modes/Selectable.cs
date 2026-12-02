// Selectable.cs
// Marks an object as editable. Only objects with this component can be hovered
// (cursor on it) and selected (trigger-clicked by ray) to enter Edit mode.
//
// Three visual states, shown by swapping the renderer's material:
//   Normal   - idle, not targeted
//   Hovered  - cursor is on it, can be picked
//   Selected - currently chosen for editing
//
// Selected takes priority over Hovered over Normal.
//
// Every state is also OUTLINED (SelectionOutline): the state material is shown through
// the edges shader with that state's colour and width, so normal objects carry a faint
// white outline and hovered / selected ones a bold coloured one. Ceilings included: their
// mesh marks its own outline edges, since a panel of any shape is not a box.

using UnityEngine;

namespace VRMP.Modes
{
    [RequireComponent(typeof(Collider))]
    public class Selectable : MonoBehaviour
    {
        public enum HighlightState { Normal, Hovered, Selected }

        [Header("Highlight materials")]
        [SerializeField] private Renderer _renderer;
        [SerializeField] private Material _normalMaterial;
        [SerializeField] private Material _hoveredMaterial;
        [SerializeField] private Material _selectedMaterial;

        public bool IsSelected { get; private set; }
        public bool IsHovered { get; private set; }
        public HighlightState State { get; private set; } = HighlightState.Normal;

        private bool _outline = true;

        private void Awake()
        {
            if (_renderer == null)
                _renderer = GetComponentInChildren<Renderer>();

            // Ceilings are outlined too (since 2026-11-05). Their panels are not boxes, so
            // the box edge test would draw lines across them — instead their mesh carries
            // its own outline edges per triangle (CeilingMeshBuilder, UV1.w = 3), which the
            // edges shader reads in place of the box.

            // Capture the starting material as the normal one if not set.
            // Slot 0 specifically — a renderer may carry extra slots (e.g. the
            // passthrough window's film material) that are not the highlight one.
            if (_normalMaterial == null && _renderer != null)
            {
                var shared = _renderer.sharedMaterials;
                if (shared.Length > 0)
                    _normalMaterial = shared[0];
            }

            ApplyState();
        }

        public void SetHovered(bool hovered)
        {
            if (IsHovered == hovered) return;
            IsHovered = hovered;
            RefreshState();
        }

        public void Select()
        {
            if (IsSelected) return;
            IsSelected = true;
            RefreshState();
            OnSelected();
        }

        public void Deselect()
        {
            if (!IsSelected) return;
            IsSelected = false;
            RefreshState();
            OnDeselected();
        }

        private void RefreshState()
        {
            // Priority: Selected > Hovered > Normal.
            HighlightState newState =
                IsSelected ? HighlightState.Selected :
                IsHovered  ? HighlightState.Hovered  :
                             HighlightState.Normal;

            if (newState == State) return;
            State = newState;
            ApplyState();
        }

        /// <summary>
        /// Show the current state. Virtual so an object that is not one mesh can paint
        /// something else — a group forwards the state to every member (GroupSelectable),
        /// since it has no mesh of its own to swap.
        /// </summary>
        protected virtual void ApplyState()
        {
            if (_renderer == null) return;

            Material mat = State switch
            {
                HighlightState.Selected => _selectedMaterial,
                HighlightState.Hovered  => _hoveredMaterial,
                _                       => _normalMaterial,
            };

            if (mat == null) return;

            if (_outline) mat = SelectionOutline.For(mat, State);

            // Swap ONLY slot 0. `_renderer.material = mat` replaces the whole
            // material array with a single entry, which silently destroyed the
            // extra slots — the passthrough windows carry a second material
            // (VRMP/PassthroughWindowFilm) that must survive a hover/select.
            //
            // sharedMaterials, not .materials: the latter instantiated a private copy of
            // every slot on every swap, per renderer, and nothing ever destroyed them. The
            // state materials (and their outline copies) are shared on purpose.
            var mats = _renderer.sharedMaterials;
            if (mats.Length == 0) return;

            mats[0] = mat;
            _renderer.sharedMaterials = mats;

            // Only an outlined renderer gets a property block: one on every other renderer
            // would cost it SRP batching for nothing (with outlining off the material is
            // the plain film again, which has no edges to switch).
            if (_outline && SelectionOutline.IsOutlineMaterial(mat))
                SelectionOutline.ApplyBlock(_renderer, true);
        }

        /// <summary>
        /// Turn this object's outline on or off (on by default). For objects whose mesh is
        /// not a box the edge test cannot describe.
        /// </summary>
        public void SetOutlineEnabled(bool on)
        {
            if (_outline == on) return;
            _outline = on;
            ApplyState();
        }

        /// <summary>
        /// Point the highlight at a specific renderer, or at NOTHING (null).
        ///
        /// For an object built at runtime, where the inspector cannot be used. A group
        /// root passes null because it owns no mesh: Awake's GetComponentInChildren
        /// fallback would otherwise latch onto the first MEMBER's renderer and repaint
        /// that one block whenever the WHOLE group is hovered. GroupSelectable overrides
        /// ApplyState to paint every member instead.
        /// </summary>
        public void SetHighlightRenderer(Renderer r)
        {
            _renderer = r;
            if (r == null) return;

            var shared = r.sharedMaterials;
            if (_normalMaterial == null && shared.Length > 0) _normalMaterial = shared[0];
            ApplyState();
        }

        /// <summary>
        /// Set the three highlight materials from code.
        ///
        /// For an object built at runtime, where the inspector cannot be used — the
        /// counterpart of SetHighlightRenderer. A ceiling panel is the first caller: it is
        /// created by drawing rather than instantiated from a prefab, so there is no
        /// authored component to carry these.
        ///
        /// A null argument leaves that slot as it was, so a caller can set only what it
        /// has (and Awake's "capture the current material as Normal" fallback survives).
        /// </summary>
        public void SetMaterials(Material normal, Material hovered, Material selected)
        {
            if (normal != null) _normalMaterial = normal;
            if (hovered != null) _hoveredMaterial = hovered;
            if (selected != null) _selectedMaterial = selected;
            ApplyState();
        }

        // Hooks for subclasses / extra feedback.
        protected virtual void OnSelected() { }
        protected virtual void OnDeselected() { }
    }
}
