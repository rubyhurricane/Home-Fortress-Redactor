// CeilingSurfaceWire.cs
// In ceiling mode, every panel already built shows the edges it is made of: its outline
// and the interior edges of its triangles — the way the floor mode shows the floor's
// triangulation (FloorWireOverlay).
//
// IT DRAWS THE PANEL'S OWN PLAN. CeilingSurface keeps the CeilingLayout its mesh was built
// from, so the lines here are exactly the mesh's edges, not a re-planned guess that could
// disagree with it.
//
// Same construction as CeilingPreview, through the same helper (CeilingWire): a
// self-creating child on layer 0 with NO COLLIDER (the tool ray and the marker raycast
// must never see it), the VRMP/FloorWire material with ZTest Always (the outline lies on
// the wall tops and would sink into them), boundary and interior in the floor's colours.
//
// REBUILT ONLY ON CHANGE. Every panel bumps LayoutRevision whenever it rebuilds, so the
// panel count plus the sum of revisions changes exactly when there is something new to
// draw. A wall being dragged rebuilds its ceiling every frame anyway, and then the wire
// follows it every frame; a still room costs one sum per frame.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Ceiling
{
    [DisallowMultipleComponent]
    public class CeilingSurfaceWire : MonoBehaviour
    {
        [Tooltip("Draw the interior edges of each panel's triangles, not only its outline.")]
        [SerializeField] private bool _showInterior = true;

        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Mesh _mesh;

        private readonly List<Vector3> _verts = new(128);
        private readonly List<Color32> _colors = new(128);
        private readonly List<int> _indices = new(256);
        private readonly HashSet<long> _drawnEdges = new();

        // What the current mesh was built from; see the header.
        private long _builtKey = long.MinValue;
        private Matrix4x4 _builtFrame;

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }

        /// <summary>Draw every visible panel of <paramref name="system"/>. Call per frame.</summary>
        public void Show(CeilingSystem system)
        {
            if (system == null) { Hide(); return; }

            var surfaces = system.Surfaces;

            long key = 17;
            int drawable = 0;
            for (int i = 0; i < surfaces.Count; i++)
            {
                var s = surfaces[i];
                if (!Drawable(s)) continue;
                drawable++;
                key = key * 31 + s.SurfaceUid;
                key = key * 31 + s.LayoutRevision;
            }

            if (drawable == 0) { Hide(); return; }

            if (_renderer == null)
                _renderer = CeilingWire.CreateChild(transform, "[CeilingSurfaceWire]", out _filter);

            // The vertices are baked into this child's space, so the child moving (it sits
            // on the rig's script holder) makes them stale just as a panel changing does.
            Matrix4x4 frame = _filter.transform.localToWorldMatrix;

            if (key != _builtKey || _mesh == null || frame != _builtFrame)
            {
                Rebuild(surfaces);
                _builtKey = key;
                _builtFrame = frame;
            }

            _renderer.enabled = true;
        }

        public void Hide()
        {
            if (_renderer != null) _renderer.enabled = false;
        }

        // A deleted panel waiting for undo is deactivated, and a hidden one (HideController)
        // has its renderer off: neither should leave a wire hanging in the air.
        private static bool Drawable(CeilingSurface s)
        {
            if (s == null || !s.isActiveAndEnabled) return false;
            var r = s.GetComponent<MeshRenderer>();
            return r != null && r.enabled && s.Layout.Triangles.Count >= 3;
        }

        private void Rebuild(IReadOnlyList<CeilingSurface> surfaces)
        {
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "CeilingSurfaceWire" };
                _mesh.MarkDynamic();
            }

            _verts.Clear();
            _colors.Clear();
            _indices.Clear();

            for (int i = 0; i < surfaces.Count; i++)
            {
                var s = surfaces[i];
                if (!Drawable(s)) continue;

                // The layout is in the panel's local space, and the panel sits at identity
                // under the world pivot; transforming keeps the wire right even so, since
                // this child is NOT under the pivot (it lives on the rig's script holder).
                int first = _verts.Count;
                CeilingWire.AppendLayout(s.Layout, _showInterior, _verts, _colors, _indices, _drawnEdges);

                var tr = s.transform;
                for (int v = first; v < _verts.Count; v++)
                    _verts[v] = tr.TransformPoint(_verts[v]);
            }

            // Back into this child's space, which is world-aligned but not guaranteed to be
            // at the origin.
            var self = _filter.transform;
            for (int v = 0; v < _verts.Count; v++)
                _verts[v] = self.InverseTransformPoint(_verts[v]);

            CeilingWire.Upload(_mesh, _verts, _colors, _indices);
            _filter.sharedMesh = _mesh;
        }
    }
}
