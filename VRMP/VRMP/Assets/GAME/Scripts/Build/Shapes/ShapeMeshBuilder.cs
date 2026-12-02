// ShapeMeshBuilder.cs
// Closed-form meshes for the non-box buildables: tables and cylinders. Pure geometry —
// no MonoBehaviour, no state between calls beyond the reused buffers.
//
// EVERY SHAPE FILLS ITS BOUNDING BOX. The object's root is scaled to the box the player
// drew (local X = width, Y = height, Z = length, as everywhere in BoxBuildState), so the
// resize arrows, the save's scale, undo and groups all keep working on a plain box. Only
// the mesh differs, and it is generated in the mesh's own (unscaled) space.
//
// WHY METRES GO IN. Parts that must not stretch with the box — the table top's thickness,
// leg size, leg inset — are given in metres and converted through the scale here, so a
// resized table keeps legs of the same size. UVs are metric for the same reason, the
// convention HoledBoxMeshBuilder set for walls (one tile per metre).
//
// Winding is derived, not hand-ordered: every triangle is flipped if it faces away from
// the normal it was emitted with, so a face can't silently come out inside-out.
//
// EVERY VERTEX CARRIES ITS PART'S BOX for the outline shader (PassthroughWindowDecorEdges):
// UV1 = (min.xyz, 2), UV2 = (max.xyz, 2 = silhouette). 2, not 1: see the shader's header
// (a plain 2-component UV1 reads w = 1). The shader draws edges where a pixel
// nears its box's boundary, so a table leg outlines itself rather than only where it
// touches the table's bounding box. Round parts set huge x/z bounds (a circle has no
// straight edges — only the rims at the top and bottom remain) and their side asks for a
// silhouette line instead.

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Build.Shapes
{
    public static class ShapeMeshBuilder
    {
        /// <summary>Table top thickness, metres (capped to a fraction of the height).</summary>
        public const float TopThickness = 0.04f;

        /// <summary>Square leg size of a four-leg table, metres.</summary>
        public const float LegSize = 0.05f;

        /// <summary>Thinnest pedestal leg, metres (a small side table on a rod).</summary>
        public const float MinLegDiameter = 0.005f;

        public const int CylinderSegments = 24;

        private const float MetresPerTile = 1f;

        private static readonly List<Vector3> _verts = new();
        private static readonly List<Vector3> _normals = new();
        private static readonly List<Vector2> _uvs = new();
        private static readonly List<int> _tris = new();
        private static readonly List<Vector4> _boxMin = new();
        private static readonly List<Vector4> _boxMax = new();

        // The part being emitted: every AddVert stamps it into UV1/UV2.
        private static Vector4 _partMin, _partMax;

        // "No edge along this axis" for round parts.
        private const float Unbounded = 1e4f;

        /// <summary>UV1.w / UV2.w value meaning "use this box" / "draw a silhouette".</summary>
        public const float PartMarker = 2f;

        // Local units -> metres, per axis. Set per Build call.
        private static Vector3 _m = Vector3.one;

        // --- Parameter rules (shared with the builders so preview and result agree) ------

        /// <summary>Top slab thickness for a table of this height, metres.</summary>
        public static float TopFor(float heightM) =>
            Mathf.Max(0.005f, Mathf.Min(TopThickness, heightM * 0.2f));

        /// <summary>Pedestal leg diameter, metres. <paramref name="param"/> &lt;= 0 means
        /// "not chosen yet" and gives a proportional default.</summary>
        public static float PedestalDiameter(float param, float widthM, float lengthM)
        {
            float max = Mathf.Max(MinLegDiameter, Mathf.Min(widthM, lengthM));
            float d = param > 0f ? param : 0.2f * Mathf.Min(widthM, lengthM);
            return Mathf.Clamp(d, MinLegDiameter, max);
        }

        /// <summary>Four-leg table: square leg size for this footprint, metres.</summary>
        public static float LegSizeFor(float widthM, float lengthM) =>
            Mathf.Max(0.005f, Mathf.Min(LegSize, Mathf.Min(widthM, lengthM) * 0.3f));

        /// <summary>Four-leg table: leg inset from the edge, metres, clamped so the legs
        /// never cross the centre.</summary>
        public static float LegInset(float param, float widthM, float lengthM)
        {
            float max = Mathf.Max(0f, Mathf.Min(widthM, lengthM) * 0.5f - LegSizeFor(widthM, lengthM));
            return Mathf.Clamp(param, 0f, max);
        }

        // --- Entry points ---------------------------------------------------------------

        /// <summary>
        /// Rebuild <paramref name="into"/> as <paramref name="shape"/> filling
        /// <paramref name="bounds"/> (the mesh's own space).
        /// </summary>
        /// <param name="scale">Local units -> metres (the object's localScale).</param>
        /// <param name="param">Shape parameter in metres (leg diameter / leg inset).</param>
        public static void Build(Mesh into, BlockShape shape, Bounds bounds, Vector3 scale, float param)
        {
            if (into == null) return;

            _verts.Clear(); _normals.Clear(); _uvs.Clear(); _tris.Clear();
            _boxMin.Clear(); _boxMax.Clear();
            _m = new Vector3(Mathf.Max(1e-5f, Mathf.Abs(scale.x)),
                             Mathf.Max(1e-5f, Mathf.Abs(scale.y)),
                             Mathf.Max(1e-5f, Mathf.Abs(scale.z)));

            switch (shape)
            {
                case BlockShape.PedestalTable: BuildTable(bounds, pedestal: true,  param); break;
                case BlockShape.FourLegTable:  BuildTable(bounds, pedestal: false, param); break;
                case BlockShape.Cylinder:
                    AddCylinder(bounds.center.x, bounds.center.z,
                                bounds.extents.x, bounds.extents.z,
                                bounds.min.y, bounds.max.y);
                    break;
                default: AddBox(bounds.min, bounds.max); break;
            }

            into.Clear();
            into.SetVertices(_verts);
            into.SetNormals(_normals);
            into.SetUVs(0, _uvs);
            into.SetUVs(1, _boxMin);
            into.SetUVs(2, _boxMax);
            into.SetTriangles(_tris, 0);
            into.RecalculateBounds();
        }

        // --- Tables ---------------------------------------------------------------------

        private static void BuildTable(Bounds b, bool pedestal, float param)
        {
            float wM = b.size.x * _m.x, hM = b.size.y * _m.y, lM = b.size.z * _m.z;
            Vector3 min = b.min, max = b.max;

            // Top slab across the whole footprint.
            float topY = max.y - TopFor(hM) / _m.y;
            AddBox(new Vector3(min.x, topY, min.z), max);

            if (pedestal)
            {
                float r = PedestalDiameter(param, wM, lM) * 0.5f;
                AddCylinder(b.center.x, b.center.z, r / _m.x, r / _m.z, min.y, topY);
                return;
            }

            float leg = LegSizeFor(wM, lM);
            float inset = LegInset(param, wM, lM);
            float ix = inset / _m.x, iz = inset / _m.z;
            float lx = leg / _m.x,   lz = leg / _m.z;

            for (int i = 0; i < 4; i++)
            {
                float x0 = (i & 1) == 0 ? min.x + ix : max.x - ix - lx;
                float z0 = (i & 2) == 0 ? min.z + iz : max.z - iz - lz;
                AddBox(new Vector3(x0, min.y, z0), new Vector3(x0 + lx, topY, z0 + lz));
            }
        }

        // --- Primitives -----------------------------------------------------------------

        private static void AddBox(Vector3 min, Vector3 max)
        {
            Part(min, max, silhouette: false);
            for (int axis = 0; axis < 3; axis++)
            for (int side = 0; side < 2; side++)
            {
                int a = (axis + 1) % 3, c = (axis + 2) % 3;
                float k = side == 0 ? min[axis] : max[axis];
                var n = Vector3.zero; n[axis] = side == 0 ? -1f : 1f;

                Vector3 p0 = Corner(axis, k, a, min[a], c, min[c]);
                Vector3 p1 = Corner(axis, k, a, max[a], c, min[c]);
                Vector3 p2 = Corner(axis, k, a, max[a], c, max[c]);
                Vector3 p3 = Corner(axis, k, a, min[a], c, max[c]);

                int v = _verts.Count;
                AddVert(p0, n, FaceUv(p0, a, c)); AddVert(p1, n, FaceUv(p1, a, c));
                AddVert(p2, n, FaceUv(p2, a, c)); AddVert(p3, n, FaceUv(p3, a, c));
                AddTri(v, v + 1, v + 2, n);
                AddTri(v, v + 2, v + 3, n);
            }
        }

        private static Vector3 Corner(int axis, float k, int a, float va, int c, float vc)
        {
            var p = Vector3.zero;
            p[axis] = k; p[a] = va; p[c] = vc;
            return p;
        }

        private static Vector2 FaceUv(Vector3 p, int a, int c) =>
            new Vector2(p[a] * _m[a], p[c] * _m[c]) / MetresPerTile;

        /// <summary>Solid cylinder along Y: smooth side, flat caps.</summary>
        private static void AddCylinder(float cx, float cz, float rx, float rz, float y0, float y1)
        {
            int seg = CylinderSegments;

            // Outline: only the rims (y bounds) are edges; the side adds a silhouette.
            var roundMin = new Vector3(-Unbounded, y0, -Unbounded);
            var roundMax = new Vector3(Unbounded, y1, Unbounded);
            Part(roundMin, roundMax, silhouette: true);

            // Side: seg+1 columns so the UV seam has its own vertices.
            float rM = 0.5f * (rx * _m.x + rz * _m.z);
            int side = _verts.Count;
            for (int i = 0; i <= seg; i++)
            {
                float t = i / (float)seg;
                float ang = t * Mathf.PI * 2f;
                float cos = Mathf.Cos(ang), sin = Mathf.Sin(ang);

                // The ellipse's normal in mesh space. A leg inside a non-square table is
                // an ellipse HERE (rx != rz) and a circle once scaled; Unity's inverse-
                // transpose turns this local normal into the circle's, where a plain
                // (cos, 0, sin) would shade it lopsided.
                var n = new Vector3(cos / Mathf.Max(rx, 1e-6f), 0f, sin / Mathf.Max(rz, 1e-6f)).normalized;
                float u = t * Mathf.PI * 2f * rM / MetresPerTile;
                var p = new Vector3(cx + cos * rx, 0f, cz + sin * rz);

                p.y = y0; AddVert(p, n, new Vector2(u, y0 * _m.y / MetresPerTile));
                p.y = y1; AddVert(p, n, new Vector2(u, y1 * _m.y / MetresPerTile));
            }
            for (int i = 0; i < seg; i++)
            {
                int a = side + i * 2, b = a + 2;
                float ang = (i + 0.5f) / seg * Mathf.PI * 2f;
                var n = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                AddTri(a, a + 1, b + 1, n);
                AddTri(a, b + 1, b, n);
            }

            Part(roundMin, roundMax, silhouette: false);
            AddCap(cx, cz, rx, rz, y0, Vector3.down);
            AddCap(cx, cz, rx, rz, y1, Vector3.up);
        }

        private static void AddCap(float cx, float cz, float rx, float rz, float y, Vector3 n)
        {
            int seg = CylinderSegments;
            int centre = _verts.Count;
            var c = new Vector3(cx, y, cz);
            AddVert(c, n, CapUv(c));
            for (int i = 0; i < seg; i++)
            {
                float ang = i / (float)seg * Mathf.PI * 2f;
                var p = new Vector3(cx + Mathf.Cos(ang) * rx, y, cz + Mathf.Sin(ang) * rz);
                AddVert(p, n, CapUv(p));
            }
            for (int i = 0; i < seg; i++)
                AddTri(centre, centre + 1 + i, centre + 1 + (i + 1) % seg, n);
        }

        private static Vector2 CapUv(Vector3 p) =>
            new Vector2(p.x * _m.x, p.z * _m.z) / MetresPerTile;

        // --- Buffers --------------------------------------------------------------------

        private static void Part(Vector3 min, Vector3 max, bool silhouette)
        {
            _partMin = new Vector4(min.x, min.y, min.z, PartMarker);
            _partMax = new Vector4(max.x, max.y, max.z, silhouette ? PartMarker : 0f);
        }

        private static void AddVert(Vector3 p, Vector3 n, Vector2 uv)
        {
            _verts.Add(p); _normals.Add(n); _uvs.Add(uv);
            _boxMin.Add(_partMin); _boxMax.Add(_partMax);
        }

        // Unity's front face satisfies Cross(b-a, c-a) · n > 0; flip anything that doesn't.
        private static void AddTri(int a, int b, int c, Vector3 n)
        {
            Vector3 face = Vector3.Cross(_verts[b] - _verts[a], _verts[c] - _verts[a]);
            if (Vector3.Dot(face, n) < 0f) { int t = b; b = c; c = t; }
            _tris.Add(a); _tris.Add(b); _tris.Add(c);
        }
    }
}
