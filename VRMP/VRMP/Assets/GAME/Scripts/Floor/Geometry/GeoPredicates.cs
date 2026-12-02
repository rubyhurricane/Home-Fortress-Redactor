// GeoPredicates.cs
// The geometric decisions every other file in Floor/Geometry defers to: which
// side of a line a point is on, whether a point is inside a circumcircle, and
// where two segments cross. Pure maths — no Unity types beyond Vector2/3.
//
// WHY DOUBLE-PRECISION FILTERED PREDICATES (and not Shewchuk exact arithmetic)
// Coordinates arrive as float — they come from a RaycastHit. Evaluating the
// determinant in double gives ~2^24 of relative headroom over the input's own
// precision, which is far more than the geometry needs, and on ARM64 it costs
// nothing. Exact arithmetic would buy correctness the inputs cannot justify.
//
// THE KEY MOVE is the error bound: inside the uncertainty band we return a hard
// 0 ("collinear" / "cocircular") rather than guessing a sign. A wrong sign makes
// a triangulation non-manifold and the failure surfaces three edits later; a 0
// is a case every caller in this folder handles explicitly. Orient2D is the
// predicate the CDT's correctness rests on, so it is the one that must never
// lie. InCircle only decides mesh QUALITY — a wrong answer there yields a valid
// but non-Delaunay triangulation, so its uncertain band is simply "don't flip".

using UnityEngine;

namespace VRMP.Floor.Geometry
{
    public static class GeoPredicates
    {
        // Relative error bounds. Generous by ~an order of magnitude over the
        // theoretical minimum: the cost of an unnecessary "collinear" is one
        // extra handled branch, the cost of a wrong sign is a torn mesh.
        private const double OrientErr  = 1e-13;
        private const double InCircleErr = 1e-12;

        // --- Epsilon budget (metres, world space) --------------------------------
        // These four constants are the feature's entire tolerance policy; every
        // other file reads them from here rather than declaring its own.

        /// <summary>A point within this of an existing vertex REUSES that vertex.
        /// This is the mechanism by which two knife lines form a joint.</summary>
        public const float SnapEps = 0.010f;

        /// <summary>A point within this of an existing edge SPLITS that edge.
        /// Deliberately smaller than <see cref="SnapEps"/>: vertex snapping must
        /// win, so a cut aimed at a corner lands on the corner instead of
        /// creating a 3 mm sliver beside it.</summary>
        public const float EdgeEps = 0.005f;

        /// <summary>Shortest edge worth creating. Cuts shorter than this are
        /// rejected outright rather than producing a degenerate constraint.</summary>
        public const float MinFeature = 0.020f;

        /// <summary>Smallest triangle area we ever intend to create — about a
        /// 1.4 cm equilateral. Checked by Validate(), never enforced mid-insertion:
        /// bailing out halfway would leave the mesh torn, which is worse than a
        /// sliver.</summary>
        public const float MinTriArea = 2e-4f;

        /// <summary>Heights within this are the same height.</summary>
        public const float HeightEps = 0.001f;

        // --- Orientation ---------------------------------------------------------

        /// <summary>
        /// Sign of the signed area of triangle (a, b, c) in the XZ plane.
        /// +1 = counter-clockwise, -1 = clockwise, 0 = collinear (or too close to
        /// call, which callers must treat as collinear).
        /// </summary>
        public static int Orient2D(float ax, float az, float bx, float bz, float cx, float cz)
        {
            // Translated to c so the subtraction happens in float (exactly, since
            // these are nearby coordinates) and only the products need double.
            double acx = (double)ax - cx, acz = (double)az - cz;
            double bcx = (double)bx - cx, bcz = (double)bz - cz;

            double detL = acx * bcz;
            double detR = acz * bcx;
            double det = detL - detR;

            // Error scales with the magnitude of the terms that cancelled.
            double err = OrientErr * (System.Math.Abs(detL) + System.Math.Abs(detR));

            if (det > err) return 1;
            if (det < -err) return -1;
            return 0;
        }

        /// <summary>Signed area * 2 of (a, b, c) in XZ. For magnitude tests only —
        /// use <see cref="Orient2D"/> when the SIGN is what matters.</summary>
        public static float SignedArea2(float ax, float az, float bx, float bz, float cx, float cz)
        {
            return (bx - ax) * (cz - az) - (bz - az) * (cx - ax);
        }

        /// <summary>Unsigned triangle area in XZ.</summary>
        public static float TriArea(float ax, float az, float bx, float bz, float cx, float cz)
        {
            return Mathf.Abs(SignedArea2(ax, az, bx, bz, cx, cz)) * 0.5f;
        }

        // --- InCircle ------------------------------------------------------------

        /// <summary>
        /// Is d strictly inside the circumcircle of the CCW triangle (a, b, c)?
        /// +1 = inside, -1 = outside, 0 = cocircular / too close to call.
        ///
        /// Assumes (a, b, c) is counter-clockwise. A clockwise triangle inverts
        /// the sign, which is why every caller in this folder normalises winding
        /// first.
        /// </summary>
        public static int InCircle(float ax, float az, float bx, float bz,
                                   float cx, float cz, float dx, float dz)
        {
            double adx = (double)ax - dx, adz = (double)az - dz;
            double bdx = (double)bx - dx, bdz = (double)bz - dz;
            double cdx = (double)cx - dx, cdz = (double)cz - dz;

            double abdet = adx * bdz - bdx * adz;
            double bcdet = bdx * cdz - cdx * bdz;
            double cadet = cdx * adz - adx * cdz;

            double alift = adx * adx + adz * adz;
            double blift = bdx * bdx + bdz * bdz;
            double clift = cdx * cdx + cdz * cdz;

            double det = alift * bcdet + blift * cadet + clift * abdet;

            double permanent = System.Math.Abs(alift * bcdet)
                             + System.Math.Abs(blift * cadet)
                             + System.Math.Abs(clift * abdet);
            double err = InCircleErr * permanent;

            if (det > err) return 1;
            if (det < -err) return -1;
            return 0;
        }

        // --- Segment intersection ------------------------------------------------

        /// <summary>
        /// Do open segments (p1,p2) and (p3,p4) properly cross? "Properly" means
        /// crossing at an interior point of BOTH — touching at an endpoint, or
        /// running collinearly, returns false.
        ///
        /// That exclusion is deliberate: an endpoint touch is handled upstream by
        /// vertex snapping, and a collinear overlap by the "passes through a
        /// vertex" branch. Only a true crossing needs a new vertex created.
        /// </summary>
        public static bool SegmentsProperlyCross(
            float p1x, float p1z, float p2x, float p2z,
            float p3x, float p3z, float p4x, float p4z)
        {
            int d1 = Orient2D(p3x, p3z, p4x, p4z, p1x, p1z);
            int d2 = Orient2D(p3x, p3z, p4x, p4z, p2x, p2z);
            int d3 = Orient2D(p1x, p1z, p2x, p2z, p3x, p3z);
            int d4 = Orient2D(p1x, p1z, p2x, p2z, p4x, p4z);

            // Any zero means a touch or a collinearity, not a proper crossing.
            if (d1 == 0 || d2 == 0 || d3 == 0 || d4 == 0) return false;

            return d1 != d2 && d3 != d4;
        }

        /// <summary>
        /// Intersection parameter t along (p1 -> p2) where it meets (p3 -> p4).
        /// Only meaningful when <see cref="SegmentsProperlyCross"/> is true, which
        /// guarantees the denominator is non-zero.
        /// </summary>
        public static float IntersectionT(
            float p1x, float p1z, float p2x, float p2z,
            float p3x, float p3z, float p4x, float p4z)
        {
            double r_x = (double)p2x - p1x, r_z = (double)p2z - p1z;
            double s_x = (double)p4x - p3x, s_z = (double)p4z - p3z;

            double denom = r_x * s_z - r_z * s_x;
            if (System.Math.Abs(denom) < 1e-20) return 0.5f; // parallel: caller shouldn't be here

            double qpx = (double)p3x - p1x, qpz = (double)p3z - p1z;
            double t = (qpx * s_z - qpz * s_x) / denom;

            return Mathf.Clamp01((float)t);
        }

        // --- Point / segment distance -------------------------------------------

        /// <summary>
        /// Squared XZ distance from (px,pz) to segment (ax,az)-(bx,bz), with the
        /// clamped projection parameter. Used for edge-proximity tests.
        /// </summary>
        public static float PointSegDistSq(float px, float pz, float ax, float az,
                                           float bx, float bz, out float t)
        {
            float abx = bx - ax, abz = bz - az;
            float lenSq = abx * abx + abz * abz;

            if (lenSq < 1e-12f)
            {
                t = 0f;
                float ddx0 = px - ax, ddz0 = pz - az;
                return ddx0 * ddx0 + ddz0 * ddz0;
            }

            t = Mathf.Clamp01(((px - ax) * abx + (pz - az) * abz) / lenSq);
            float cx = ax + abx * t, cz = az + abz * t;
            float ddx = px - cx, ddz = pz - cz;
            return ddx * ddx + ddz * ddz;
        }

        // --- Barycentric ---------------------------------------------------------

        /// <summary>
        /// Barycentric coordinates of (px,pz) in triangle (a,b,c), XZ only.
        /// Returns false for a degenerate triangle, in which case the weights are
        /// set to the first vertex so callers still get a usable height.
        /// </summary>
        public static bool Barycentric(float px, float pz,
                                       float ax, float az, float bx, float bz, float cx, float cz,
                                       out float wa, out float wb, out float wc)
        {
            float v0x = bx - ax, v0z = bz - az;
            float v1x = cx - ax, v1z = cz - az;
            float v2x = px - ax, v2z = pz - az;

            float den = v0x * v1z - v1x * v0z;
            if (Mathf.Abs(den) < 1e-12f)
            {
                wa = 1f; wb = 0f; wc = 0f;
                return false;
            }

            float inv = 1f / den;
            wb = (v2x * v1z - v1x * v2z) * inv;
            wc = (v0x * v2z - v2x * v0z) * inv;
            wa = 1f - wb - wc;
            return true;
        }
    }
}
