// OpeningRect.cs
// One rectangular hole in a wall. Pure data + geometry helpers, no MonoBehaviour —
// the same "pure logic object" split as BoxBuildState.
//
// COORDINATE MODEL (this is the whole design in one paragraph):
// The CENTRE is stored NORMALIZED (0..1 across the wall), the SIZE is stored in
// METRES. That combination is deliberate: stretching a wall slides its windows along
// (centre is relative) but never stretches them (size is absolute), so a 0.9 m door
// stays a 0.9 m door on a wall of any length. Storing both in metres would push holes
// off the end when a wall shrinks; storing both normalized would turn a door into a
// 4 m gap when a wall is stretched.
//
// The wall's local axes follow BoxBuildState.Size: X = thickness, Y = height,
// Z = length. A hole spans Y and Z and is punched straight through X.
//
// Only float/int/string/bool fields — this struct round-trips through JsonUtility
// inside a wrapper class (see WallDataTag), which is why Kind is an int.

using System;
using UnityEngine;

namespace VRMP.Build.Openings
{
    [Serializable]
    public struct OpeningRect
    {
        [Tooltip("Centre along the wall's LENGTH (local Z), 0..1. Slides when the wall is resized.")]
        public float CenterZ;

        [Tooltip("Centre along the wall's HEIGHT (local Y), 0..1. Slides when the wall is resized.")]
        public float CenterY;

        [Tooltip("Width along the wall's length, in METRES. Fixed — does not stretch with the wall.")]
        public float WidthM;

        [Tooltip("Height, in METRES. Fixed — does not stretch with the wall.")]
        public float HeightM;

        [Tooltip("OpeningKind stored as int so JsonUtility round-trips it.")]
        public int Kind;

        [Tooltip("Id of the OpeningDefinition this was cut from (resolves the frame prefab on load).")]
        public string DefId;

        [Tooltip("Whether a frame prefab belongs in this opening. Resolved when the hole is " +
                 "cut and stored per-hole, so it survives save/load and undo regardless of " +
                 "what the global frame toggle happens to be set to later.")]
        public bool Frame;

        [Tooltip("Stable identity, assigned once when the opening is created. Undo commands " +
                 "refer to openings by THIS, not by list index: deleting an earlier opening " +
                 "shifts every later index, which would silently point a queued command at " +
                 "the wrong hole. Survives JsonUtility because it is a plain int.")]
        public int Uid;

        public OpeningKind KindEnum => (OpeningKind)Kind;

        /// <summary>How close to a wall edge (in metres) counts as flush with it.</summary>
        public const float EdgeEpsilon = 0.002f;

        /// <summary>Smallest quad the mesh generator will emit, in normalized units.</summary>
        public const float MinSpan = 1e-5f;

        // --- Construction ------------------------------------------------------------

        /// <summary>
        /// Build a rect from two corners picked on the wall face, both normalized 0..1.
        /// Converts to the centre+metres model and applies the door floor-snap.
        /// </summary>
        public static OpeningRect FromCorners(
            Vector2 a, Vector2 b, OpeningKind kind, string defId, bool frame,
            float wallLengthM, float wallHeightM)
        {
            float minZ = Mathf.Min(a.x, b.x), maxZ = Mathf.Max(a.x, b.x);
            float minY = Mathf.Min(a.y, b.y), maxY = Mathf.Max(a.y, b.y);

            // DOOR: the bottom edge is welded to the foot of the wall. Done here, on the
            // normalized corners, rather than in the raycast — so it applies identically
            // to holes restored from a save or replayed by undo.
            if (kind == OpeningKind.Door) minY = 0f;

            var r = new OpeningRect
            {
                CenterZ = (minZ + maxZ) * 0.5f,
                CenterY = (minY + maxY) * 0.5f,
                WidthM = Mathf.Abs(maxZ - minZ) * Mathf.Max(1e-6f, wallLengthM),
                HeightM = Mathf.Abs(maxY - minY) * Mathf.Max(1e-6f, wallHeightM),
                Kind = (int)kind,
                DefId = defId ?? "",
                Frame = frame,
            };
            return r;
        }

        // --- Normalized span ---------------------------------------------------------
        // The generator works in normalized space, so the metric size is converted back
        // using the wall's CURRENT dimensions. This is where "size stays fixed while the
        // wall stretches" actually happens.

        /// <summary>Half-width in normalized units, given the wall's current length.</summary>
        public float HalfSpanZ(float wallLengthM) =>
            0.5f * WidthM / Mathf.Max(1e-6f, wallLengthM);

        /// <summary>Half-height in normalized units, given the wall's current height.</summary>
        public float HalfSpanY(float wallHeightM) =>
            0.5f * HeightM / Mathf.Max(1e-6f, wallHeightM);

        /// <summary>
        /// The hole's normalized extent as (minZ, maxZ, minY, maxY), clamped into the
        /// wall and edge-snapped. Edge snapping matters: a door's sill sits exactly at 0,
        /// which lets the generator drop that strip entirely instead of emitting a
        /// zero-area quad.
        /// </summary>
        public void GetSpan(float wallLengthM, float wallHeightM,
                            out float minZ, out float maxZ, out float minY, out float maxY)
        {
            float hz = HalfSpanZ(wallLengthM);
            float hy = HalfSpanY(wallHeightM);

            minZ = CenterZ - hz; maxZ = CenterZ + hz;
            minY = CenterY - hy; maxY = CenterY + hy;

            float ez = EdgeEpsilon / Mathf.Max(1e-6f, wallLengthM);
            float ey = EdgeEpsilon / Mathf.Max(1e-6f, wallHeightM);

            if (minZ < ez) minZ = 0f;
            if (maxZ > 1f - ez) maxZ = 1f;
            if (minY < ey) minY = 0f;
            if (maxY > 1f - ey) maxY = 1f;

            // A wall shorter than its own hole would invert the span; keep it ordered.
            if (maxZ < minZ) { minZ = maxZ = Mathf.Clamp01(CenterZ); }
            if (maxY < minY) { minY = maxY = Mathf.Clamp01(CenterY); }
        }

        /// <summary>True if the hole still has real area on this wall.</summary>
        public bool IsVisible(float wallLengthM, float wallHeightM)
        {
            GetSpan(wallLengthM, wallHeightM, out float minZ, out float maxZ,
                    out float minY, out float maxY);
            return (maxZ - minZ) > MinSpan && (maxY - minY) > MinSpan;
        }

        /// <summary>
        /// Pull the centre in so the hole sits inside the wall. When the wall is shorter
        /// or lower than the hole itself the centre is simply centred — the hole then
        /// covers that axis completely rather than being deleted, so shrinking a wall and
        /// stretching it back returns the opening intact.
        /// </summary>
        public OpeningRect ClampedInto(float wallLengthM, float wallHeightM)
        {
            var r = this;
            float hz = r.HalfSpanZ(wallLengthM);
            float hy = r.HalfSpanY(wallHeightM);

            r.CenterZ = hz * 2f >= 1f ? 0.5f : Mathf.Clamp(r.CenterZ, hz, 1f - hz);

            // A door keeps its sill on the floor instead of being centred vertically.
            if (r.KindEnum == OpeningKind.Door)
                r.CenterY = hy * 2f >= 1f ? 0.5f : hy;
            else
                r.CenterY = hy * 2f >= 1f ? 0.5f : Mathf.Clamp(r.CenterY, hy, 1f - hy);

            return r;
        }

        /// <summary>Do the two holes overlap on the wall face? Touching edges are fine.</summary>
        public bool Overlaps(OpeningRect other, float wallLengthM, float wallHeightM)
        {
            GetSpan(wallLengthM, wallHeightM, out float az0, out float az1, out float ay0, out float ay1);
            other.GetSpan(wallLengthM, wallHeightM, out float bz0, out float bz1, out float by0, out float by1);

            return az0 < bz1 - MinSpan && bz0 < az1 - MinSpan &&
                   ay0 < by1 - MinSpan && by0 < ay1 - MinSpan;
        }
    }
}
