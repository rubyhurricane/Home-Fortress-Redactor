using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VRMP.Ceiling;

namespace VRMP.Tests
{
    /// <summary>
    /// The ceiling's shape: whatever order the corners are tapped in, the outline must not
    /// cross itself and the triangles must cover the room exactly once. Area alone would
    /// pass a mesh with an overlap cancelled by a hole, so coverage is sampled as well —
    /// the lesson the floor's CDT already paid for.
    /// </summary>
    public class CeilingGeometryTests
    {
        private const float Height = 2.5f;

        private static List<Vector3> Ring(params float[] xz)
        {
            var ring = new List<Vector3>();
            for (int i = 0; i < xz.Length; i += 2) ring.Add(new Vector3(xz[i], Height, xz[i + 1]));
            return ring;
        }

        private static List<Vector3> Reorder(List<Vector3> ring, params int[] order)
        {
            var r = new List<Vector3>();
            foreach (int i in order) r.Add(ring[i]);
            return r;
        }

        // --- Assertions ---------------------------------------------------------------

        private static Vector3 V(CeilingLayout l, int i) => i == l.CentreIndex ? l.Centre : l.Points[i];

        private static double TriArea(CeilingLayout l, int t)
        {
            Vector3 a = V(l, l.Triangles[t]), b = V(l, l.Triangles[t + 1]), c = V(l, l.Triangles[t + 2]);
            return 0.5 * ((b.x - a.x) * (double)(c.z - a.z) - (c.x - a.x) * (double)(b.z - a.z));
        }

        private static double OutlineArea(CeilingLayout l)
        {
            double s = 0;
            int n = l.Outline.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = l.Points[l.Outline[i]], b = l.Points[l.Outline[(i + 1) % n]];
                s += (double)a.x * b.z - (double)b.x * a.z;
            }
            return 0.5 * s;
        }

        private static double Perimeter(CeilingLayout l)
        {
            double s = 0;
            int n = l.Outline.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 a = l.Points[l.Outline[i]], b = l.Points[l.Outline[(i + 1) % n]];
                s += new Vector2(b.x - a.x, b.z - a.z).magnitude;
            }
            return s;
        }

        private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            double Cr(Vector2 o, Vector2 p, Vector2 q) => (p.x - o.x) * (double)(q.y - o.y) - (p.y - o.y) * (double)(q.x - o.x);
            double d1 = Cr(a, b, c), d2 = Cr(a, b, d), d3 = Cr(c, d, a), d4 = Cr(c, d, b);
            return d1 * d2 < -1e-9 && d3 * d4 < -1e-9;
        }

        private static bool InsideOutline(CeilingLayout l, float x, float z)
        {
            bool inside = false;
            int n = l.Outline.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vector3 a = l.Points[l.Outline[i]], b = l.Points[l.Outline[j]];
                if ((a.z > z) != (b.z > z) && x < (b.x - a.x) * (z - a.z) / (b.z - a.z) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private static double DistanceToEdges(CeilingLayout l, Vector2 p)
        {
            double best = double.MaxValue;
            int n = l.Outline.Count;
            void Seg(Vector3 a3, Vector3 b3)
            {
                Vector2 a = new Vector2(a3.x, a3.z), b = new Vector2(b3.x, b3.z);
                Vector2 ab = b - a;
                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-12f));
                best = Math.Min(best, (a + ab * t - p).magnitude);
            }
            for (int i = 0; i < n; i++) Seg(l.Points[l.Outline[i]], l.Points[l.Outline[(i + 1) % n]]);
            for (int t = 0; t < l.Triangles.Count; t += 3)
            for (int e = 0; e < 3; e++)
                Seg(V(l, l.Triangles[t + e]), V(l, l.Triangles[t + (e + 1) % 3]));
            return best;
        }

        private static int Cover(CeilingLayout l, float x, float z)
        {
            int count = 0;
            for (int t = 0; t < l.Triangles.Count; t += 3)
            {
                Vector3 a = V(l, l.Triangles[t]), b = V(l, l.Triangles[t + 1]), c = V(l, l.Triangles[t + 2]);
                double s1 = (b.x - a.x) * (double)(z - a.z) - (b.z - a.z) * (double)(x - a.x);
                double s2 = (c.x - b.x) * (double)(z - b.z) - (c.z - b.z) * (double)(x - b.x);
                double s3 = (a.x - c.x) * (double)(z - c.z) - (a.z - c.z) * (double)(x - c.x);
                if ((s1 > 0 && s2 > 0 && s3 > 0) || (s1 < 0 && s2 < 0 && s3 < 0)) count++;
            }
            return count;
        }

        /// <summary>The whole contract: simple outline, triangles all one way round with
        /// real area, area conserved, every inside point covered once, outside none.</summary>
        private static void AssertSound(CeilingLayout l, string context)
        {
            int n = l.Outline.Count;
            Assert.AreEqual(l.Points.Count, n, $"{context}: every point is on the outline");

            for (int i = 0; i < n; i++)
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue;
                Vector3 a = l.Points[l.Outline[i]], b = l.Points[l.Outline[i + 1]];
                Vector3 c = l.Points[l.Outline[j]], d = l.Points[l.Outline[(j + 1) % n]];
                Assert.IsFalse(SegmentsCross(new Vector2(a.x, a.z), new Vector2(b.x, b.z),
                                             new Vector2(c.x, c.z), new Vector2(d.x, d.z)),
                    $"{context}: outline edges {i} and {j} cross");
            }

            Assert.AreEqual(0, l.Triangles.Count % 3, context);
            double sum = 0;
            int sign = 0;
            for (int t = 0; t < l.Triangles.Count; t += 3)
            {
                double a = TriArea(l, t);
                Assert.Greater(Math.Abs(a), 1e-7, $"{context}: triangle {t / 3} is degenerate");
                int s = Math.Sign(a);
                if (sign == 0) sign = s;
                Assert.AreEqual(sign, s, $"{context}: triangle {t / 3} winds the other way");
                sum += Math.Abs(a);
            }

            double outline = Math.Abs(OutlineArea(l));
            Assert.AreEqual(outline, sum, outline * 1e-4 + 1e-6, $"{context}: area not conserved");

            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (var p in l.Points)
            {
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            }

            const int Grid = 47;   // odd and prime-ish: samples avoid landing on round coordinates
            for (int gx = 0; gx <= Grid; gx++)
            for (int gz = 0; gz <= Grid; gz++)
            {
                float x = Mathf.Lerp(minX - 0.1f, maxX + 0.1f, (gx + 0.37f) / (Grid + 1));
                float z = Mathf.Lerp(minZ - 0.1f, maxZ + 0.1f, (gz + 0.61f) / (Grid + 1));
                if (DistanceToEdges(l, new Vector2(x, z)) < 2e-3) continue;

                int expected = InsideOutline(l, x, z) ? 1 : 0;
                Assert.AreEqual(expected, Cover(l, x, z), $"{context}: coverage at ({x:F3}, {z:F3})");
            }
        }

        private static CeilingLayout PlanOk(List<Vector3> ring, string context)
        {
            var l = new CeilingLayout();
            Assert.IsTrue(CeilingMeshBuilder.Plan(ring, l), $"{context}: plan failed");
            AssertSound(l, context);
            return l;
        }

        // --- Cases ----------------------------------------------------------------------

        [Test]
        public void Square_InOrder_IsTheOldFanFromTheCentroid()
        {
            var ring = Ring(0, 0, 4, 0, 4, 3, 0, 3);
            var l = PlanOk(ring, "square");

            Assert.IsFalse(l.Reordered);
            Assert.IsTrue(l.HasCentre);
            Assert.AreEqual(4 * 3, l.Triangles.Count);
            Assert.That(Vector3.Distance(l.Centre, new Vector3(2, Height, 1.5f)), Is.LessThan(1e-5f));
        }

        [Test]
        public void Square_TappedAsBowTie_IsUntangled()
        {
            var square = Ring(0, 0, 4, 0, 4, 3, 0, 3);
            var l = PlanOk(Reorder(square, 0, 2, 1, 3), "bow-tie");

            Assert.IsTrue(l.Reordered);
            Assert.AreEqual(12.0, Math.Abs(OutlineArea(l)), 1e-4);
        }

        [Test]
        public void ConvexHexagon_EveryTapOrder_BuildsTheHexagon()
        {
            var hex = new List<Vector3>();
            for (int i = 0; i < 6; i++)
            {
                float a = i * Mathf.PI / 3f;
                hex.Add(new Vector3(3f * Mathf.Cos(a), Height, 2f * Mathf.Sin(a)));
            }

            var probe = new CeilingLayout();
            CeilingMeshBuilder.Plan(hex, probe);
            double area = Math.Abs(OutlineArea(probe));

            foreach (var order in Permutations(6))
            {
                if (order[0] != 0) continue;   // a rotation of one already tried

                var l = PlanOk(Reorder(hex, order), "hexagon " + string.Join(",", order));
                Assert.AreEqual(area, Math.Abs(OutlineArea(l)), 1e-4, "hexagon area");
            }
        }

        [Test]
        public void LShape_FansFromInsideTheKernel()
        {
            var l = PlanOk(Ring(0, 0, 2, 0, 2, 1, 1, 1, 1, 2, 0, 2), "L");

            Assert.IsFalse(l.Reordered);
            Assert.IsTrue(l.HasCentre, "an L is star-shaped: it should still fan");
            Assert.That(l.Centre.x, Is.InRange(0f, 1f));
            Assert.That(l.Centre.z, Is.InRange(0f, 1f));
            Assert.AreEqual(3.0, Math.Abs(OutlineArea(l)), 1e-4);
        }

        [Test]
        public void LShape_TwoCornersSwapped_IsRestored()
        {
            var lShape = Ring(0, 0, 2, 0, 2, 1, 1, 1, 1, 2, 0, 2);
            var l = PlanOk(Reorder(lShape, 0, 2, 1, 3, 4, 5), "L swapped");

            Assert.IsTrue(l.Reordered);
            Assert.AreEqual(3.0, Math.Abs(OutlineArea(l)), 1e-4);
            Assert.AreEqual(8.0, Perimeter(l), 1e-4, "the L itself, not another shape through its corners");
        }

        [Test]
        public void UShape_TappedInOrder_IsKept_EvenThoughAShorterOutlineExists()
        {
            // Through the same eight corners, cutting the notch from the bottom instead
            // is 1.17 m shorter. A crossing-free tap order is the player's statement of
            // which corner joins which, and it must win over any notion of "shorter".
            var l = PlanOk(Ring(0, 0, 3, 0, 3, 2, 2, 2, 2, 1, 1, 1, 1, 2, 0, 2), "U kept");

            Assert.IsFalse(l.Reordered);
            Assert.AreEqual(12.0, Perimeter(l), 1e-4);
        }

        [Test]
        public void UShape_HasNoKernel_AndIsEarClipped()
        {
            var l = PlanOk(Ring(0, 0, 3, 0, 3, 2, 2, 2, 2, 1, 1, 1, 1, 2, 0, 2), "U");

            Assert.IsFalse(l.HasCentre);
            Assert.AreEqual((8 - 2) * 3, l.Triangles.Count);
            Assert.AreEqual(5.0, Math.Abs(OutlineArea(l)), 1e-4);
        }

        [Test]
        public void CornerTappedBackOntoAWalkedEdge_IsStraightened()
        {
            // A(0,0) B(2,0), then M(1,0) — between A and B — then the far side.
            var l = PlanOk(Ring(0, 0, 2, 0, 1, 0, 2, 2, 0, 2), "fold");

            Assert.IsTrue(l.Reordered);
            Assert.AreEqual(4.0, Math.Abs(OutlineArea(l)), 1e-4);
        }

        [Test]
        public void Collinear_IsRejected()
        {
            Assert.IsFalse(CeilingMeshBuilder.Plan(Ring(0, 0, 1, 0, 2, 0, 3, 0), new CeilingLayout()));
        }

        [Test]
        public void SlopedLShape_CentreStaysOnTheSlope()
        {
            var ring = Ring(0, 0, 2, 0, 2, 1, 1, 1, 1, 2, 0, 2);
            for (int i = 0; i < ring.Count; i++)
            {
                var p = ring[i];
                ring[i] = new Vector3(p.x, 2.4f + 0.2f * p.x + 0.1f * p.z, p.z);
            }

            var l = PlanOk(ring, "sloped L");
            Assert.IsTrue(l.HasCentre);
            Assert.AreEqual(2.4f + 0.2f * l.Centre.x + 0.1f * l.Centre.z, l.Centre.y, 1e-4f);
        }

        [Test]
        public void RaisedCorner_CentreTakesTheAverageHeight()
        {
            var ring = Ring(0, 0, 4, 0, 4, 4, 0, 4);
            ring[2] += Vector3.up * 1f;

            var l = PlanOk(ring, "raised corner");
            Assert.AreEqual(Height + 0.25f, l.Centre.y, 1e-5f);
        }

        [Test]
        public void RandomRoomsInRandomOrder_AreAlwaysSound()
        {
            var rng = new System.Random(20261027);
            for (int trial = 0; trial < 150; trial++)
            {
                int n = 4 + rng.Next(9);
                var ring = new List<Vector3>();
                for (int i = 0; i < n; i++)
                    ring.Add(new Vector3((float)rng.NextDouble() * 6f, Height + (float)rng.NextDouble() * 0.5f,
                                         (float)rng.NextDouble() * 5f));

                var l = new CeilingLayout();
                if (!CeilingMeshBuilder.Plan(ring, l)) continue;   // collinear by chance
                AssertSound(l, $"random #{trial} (n={n})");
            }
        }

        [Test]
        public void Build_EmitsBothSidesOfThePlannedTriangles()
        {
            var ring = Ring(0, 0, 2, 0, 2, 1, 1, 1, 1, 2, 0, 2);
            var l = new CeilingLayout();
            CeilingMeshBuilder.Plan(ring, l);

            var mesh = new Mesh();
            try
            {
                Assert.IsTrue(CeilingMeshBuilder.Build(mesh, ring));
                Assert.AreEqual(l.Triangles.Count * 2, mesh.triangles.Length);
                // Every triangle owns its three vertices, on each side (barycentrics).
                Assert.AreEqual(l.Triangles.Count * 2, mesh.vertexCount);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void Build_MarksExactlyTheOutlineEdgesForTheSelectionOutline()
        {
            // A fan (convex), a kernel fan (L) and ear clipping (U).
            var rings = new[]
            {
                Ring(0, 0, 3, 0, 3, 2, 0, 2),
                Ring(0, 0, 2, 0, 2, 1, 1, 1, 1, 2, 0, 2),
                Ring(0, 0, 3, 0, 3, 3, 2, 3, 2, 1, 1, 1, 1, 3, 0, 3),
            };

            foreach (var ring in rings)
            {
                var l = new CeilingLayout();
                Assert.IsTrue(CeilingMeshBuilder.Plan(ring, l));

                var mesh = new Mesh();
                try
                {
                    Assert.IsTrue(CeilingMeshBuilder.Build(mesh, ring));

                    var bary = new List<Vector4>();
                    var lens = new List<Vector4>();
                    mesh.GetUVs(1, bary);
                    mesh.GetUVs(2, lens);
                    Assert.AreEqual(mesh.vertexCount, bary.Count);
                    Assert.AreEqual(mesh.vertexCount, lens.Count);

                    for (int v = 0; v < bary.Count; v++)
                    {
                        Assert.AreEqual(CeilingMeshBuilder.TriangleMarker, bary[v].w);
                        Assert.AreEqual(1f, bary[v].x + bary[v].y + bary[v].z, 1e-6f);
                        Assert.AreEqual(0f, lens[v].w);   // no silhouette
                    }

                    // One side's triangles are the first half of the vertices, three per
                    // triangle; each outline edge is marked on exactly one of them, with
                    // the edge's real length.
                    int perSide = mesh.vertexCount / 2;
                    int marked = 0;
                    float markedLength = 0f;
                    for (int v = 0; v < perSide; v += 3)
                        for (int k = 0; k < 3; k++)
                            if (lens[v][k] >= 0f) { marked++; markedLength += lens[v][k]; }

                    float perimeter = 0f;
                    int m = l.Outline.Count;
                    for (int i = 0; i < m; i++)
                        perimeter += Vector3.Distance(l.Points[l.Outline[i]], l.Points[l.Outline[(i + 1) % m]]);

                    Assert.AreEqual(m, marked, "outline edges marked");
                    Assert.AreEqual(perimeter, markedLength, 1e-3f, "marked length = perimeter");
                }
                finally { UnityEngine.Object.DestroyImmediate(mesh); }
            }
        }

        private static IEnumerable<int[]> Permutations(int n)
        {
            var a = new int[n];
            for (int i = 0; i < n; i++) a[i] = i;
            while (true)
            {
                yield return (int[])a.Clone();
                int k = n - 2;
                while (k >= 0 && a[k] >= a[k + 1]) k--;
                if (k < 0) yield break;
                int m = n - 1;
                while (a[m] <= a[k]) m--;
                (a[k], a[m]) = (a[m], a[k]);
                Array.Reverse(a, k + 1, n - k - 1);
            }
        }
    }
}
