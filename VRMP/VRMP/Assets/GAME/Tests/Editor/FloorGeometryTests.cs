using System;
using NUnit.Framework;
using UnityEngine;
using VRMP.Floor.Geometry;

namespace VRMP.Tests
{
    /// <summary>
    /// Structural checks on the floor triangulation that FloorMeshData.Validate() does not
    /// make. Validate() proves the adjacency graph is consistent; it cannot see a mesh whose
    /// graph is perfectly consistent but which covers the wrong ground — overlapping
    /// triangles, or a hole where there should be floor. Area and point coverage can.
    /// </summary>
    public static class FloorAsserts
    {
        /// <summary>Total signed area (XZ plane) of every PRESENT triangle. Holes count:
        /// a void is still part of the domain.</summary>
        public static double Area(FloorMeshData d)
        {
            double sum = 0;
            for (int t = 0; t < d.TriangleCapacity; t++)
                if (d.IsPresent(t)) sum += SignedArea(d, t);
            return sum;
        }

        public static double SignedArea(FloorMeshData d, int t)
        {
            double x0 = d.VX(d.TV(t, 0)), z0 = d.VZ(d.TV(t, 0));
            double x1 = d.VX(d.TV(t, 1)), z1 = d.VZ(d.TV(t, 1));
            double x2 = d.VX(d.TV(t, 2)), z2 = d.VZ(d.TV(t, 2));
            return 0.5 * ((x1 - x0) * (z2 - z0) - (x2 - x0) * (z1 - z0));
        }

        public static int PresentCount(FloorMeshData d)
        {
            int n = 0;
            for (int t = 0; t < d.TriangleCapacity; t++) if (d.IsPresent(t)) n++;
            return n;
        }

        /// <summary>Every present triangle must wind counter-clockwise seen from +Y and have
        /// real area: an inverted or sliver triangle is invisible to the adjacency check.</summary>
        public static void AssertWellFormed(FloorMeshData d, string context, double minArea = 1e-9)
        {
            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                double a = SignedArea(d, t);
                Assert.Greater(a, minArea,
                    $"{context}: triangle {t} has area {a:G6} (inverted or degenerate)");
            }
        }

        /// <summary>How many triangles strictly contain the point. More than one means two
        /// triangles overlap there.</summary>
        public static int Cover(FloorMeshData d, double x, double z, double eps = 1e-7)
        {
            int n = 0;
            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                double x0 = d.VX(d.TV(t, 0)), z0 = d.VZ(d.TV(t, 0));
                double x1 = d.VX(d.TV(t, 1)), z1 = d.VZ(d.TV(t, 1));
                double x2 = d.VX(d.TV(t, 2)), z2 = d.VZ(d.TV(t, 2));
                double c0 = (x1 - x0) * (z - z0) - (x - x0) * (z1 - z0);
                double c1 = (x2 - x1) * (z - z1) - (x - x1) * (z2 - z1);
                double c2 = (x0 - x2) * (z - z2) - (x - x2) * (z0 - z2);
                if (c0 > eps && c1 > eps && c2 > eps) n++;
            }
            return n;
        }

        /// <summary>No sampled point may be covered twice.</summary>
        public static void AssertNoOverlap(FloorMeshData d, string context, int seed = 1, int samples = 400)
        {
            if (!d.TryGetBoundsXZ(out float minX, out float minZ, out float maxX, out float maxZ)) return;
            var rng = new System.Random(seed);
            for (int i = 0; i < samples; i++)
            {
                double x = minX + rng.NextDouble() * (maxX - minX);
                double z = minZ + rng.NextDouble() * (maxZ - minZ);
                Assert.LessOrEqual(Cover(d, x, z), 1, $"{context}: ({x:F4},{z:F4}) is covered by two triangles");
            }
        }

        /// <summary>The conservation law behind most floor bugs: the mesh covers exactly the
        /// ground it should, no more and no less.</summary>
        public static void AssertAreaIs(FloorMeshData d, double expected, string context, double tol = 1e-3)
            => Assert.AreEqual(expected, Area(d), tol, $"{context}: covered area changed");

        public static void AssertValid(FloorMeshData d, string context)
        {
            Assert.IsTrue(d.Validate(context), $"{context}: FloorMeshData.Validate reported errors");
            AssertAdjacencyComplete(d, context);
        }

        /// <summary>
        /// Validate() checks that the neighbour links which EXIST are symmetric; it cannot see
        /// a link that is MISSING. Two triangles sharing an edge but not linked look like a
        /// domain boundary to point location and to the shading builder — a crack. So: any
        /// edge with no neighbour must have no triangle on its other side.
        /// </summary>
        public static void AssertAdjacencyComplete(FloorMeshData d, string context)
        {
            var directed = new System.Collections.Generic.HashSet<long>();
            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                {
                    d.EdgeVerts(t, e, out int a, out int b);
                    directed.Add(((long)a << 32) | (uint)b);
                }
            }

            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                {
                    if (d.TN(t, e) >= 0) continue;
                    d.EdgeVerts(t, e, out int a, out int b);
                    Assert.IsFalse(directed.Contains(((long)b << 32) | (uint)a),
                        $"{context}: triangle {t} edge {e} ({a}->{b}) has a triangle across it but no neighbour link");
                }
            }
        }
    }

    public class FloorGeometryTests
    {
        private static FloorMeshData Grid(float size, float cell)
        {
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, size, size, 0, cell);
            return d;
        }

        [Test]
        public void SeedQuad_IsOneSquareOfTwoTriangles()
        {
            var d = new FloorMeshData();
            d.SeedQuad(0, 0, 4, 3, 0);

            Assert.AreEqual(4, d.VertexCount);
            Assert.AreEqual(2, FloorAsserts.PresentCount(d));
            FloorAsserts.AssertAreaIs(d, 12, "quad");
            FloorAsserts.AssertWellFormed(d, "quad");
            FloorAsserts.AssertValid(d, "quad");
        }

        [Test]
        public void SeedGrid_CoversTheRectangleExactly()
        {
            var d = Grid(6, 1);

            Assert.AreEqual(49, d.VertexCount);               // 7 x 7 lattice
            Assert.AreEqual(72, FloorAsserts.PresentCount(d)); // 6 x 6 cells x 2
            FloorAsserts.AssertAreaIs(d, 36, "grid");
            FloorAsserts.AssertWellFormed(d, "grid");
            FloorAsserts.AssertNoOverlap(d, "grid");
            FloorAsserts.AssertValid(d, "grid");
        }

        [Test]
        public void SeedGrid_EveryInteriorPointIsCoveredOnce()
        {
            var d = Grid(6, 1);
            var rng = new System.Random(7);
            for (int i = 0; i < 300; i++)
            {
                double x = 0.01 + rng.NextDouble() * 5.98, z = 0.01 + rng.NextDouble() * 5.98;
                Assert.AreEqual(1, FloorAsserts.Cover(d, x, z), $"hole at ({x:F3},{z:F3})");
            }
        }

        // --- Vertex insertion ------------------------------------------------------------

        [Test]
        public void VertexInsertion_Random_ConservesAreaAndStaysValid()
        {
            var d = Grid(6, 1);
            var rng = new System.Random(12345);
            int seed = -1;

            for (int i = 0; i < 250; i++)
            {
                float x = (float)(rng.NextDouble() * 6.0), z = (float)(rng.NextDouble() * 6.0);
                int v = VertexInsertion.Insert(d, x, z, ref seed);
                if (v >= 0)
                {
                    Assert.AreEqual(x, d.VX(v), 1e-4, "inserted vertex x");
                    Assert.AreEqual(z, d.VZ(v), 1e-4, "inserted vertex z");
                }

                if (i % 25 == 24)
                {
                    string ctx = $"after {i + 1} inserts";
                    FloorAsserts.AssertAreaIs(d, 36, ctx);
                    FloorAsserts.AssertWellFormed(d, ctx);
                    FloorAsserts.AssertValid(d, ctx);
                }
            }

            FloorAsserts.AssertNoOverlap(d, "after random inserts", seed: 3, samples: 600);
        }

        [Test]
        public void VertexInsertion_OnAnEdge_SplitsBothSidesAndConservesArea()
        {
            var d = Grid(4, 1);
            int before = d.VertexCount;
            int seed = -1;

            // Midpoint of a lattice edge (the line z = 2 between x = 1 and x = 2).
            int v = VertexInsertion.Insert(d, 1.5f, 2f, ref seed);

            Assert.GreaterOrEqual(v, 0);
            Assert.AreEqual(before + 1, d.VertexCount);
            FloorAsserts.AssertAreaIs(d, 16, "edge insert");
            FloorAsserts.AssertWellFormed(d, "edge insert");
            FloorAsserts.AssertValid(d, "edge insert");
        }

        [Test]
        public void VertexInsertion_OnAnExistingVertex_ReusesIt()
        {
            var d = Grid(4, 1);
            int before = d.VertexCount;
            int seed = -1;

            int v = VertexInsertion.Insert(d, 2f, 2f, ref seed);

            Assert.GreaterOrEqual(v, 0);
            Assert.AreEqual(before, d.VertexCount, "no vertex may be added on top of an existing one");
        }

        [Test]
        public void VertexInsertion_OutsideTheDomain_ReturnsMinusOne()
        {
            var d = Grid(4, 1);
            int seed = -1;
            Assert.AreEqual(-1, VertexInsertion.Insert(d, 10f, 10f, ref seed));
            Assert.AreEqual(-1, VertexInsertion.Insert(d, -0.5f, 2f, ref seed));
        }

        [Test]
        public void VertexInsertion_InterpolatesHeightOnTheSurface()
        {
            var d = new FloorMeshData();
            d.SeedQuad(0, 0, 4, 4, 0);
            // Tilt the surface: raise the two x = 4 corners.
            for (int v = 0; v < d.VertexCount; v++)
                if (d.VX(v) > 3f) d.SetVY(v, 2f);

            int seed = -1;
            int id = VertexInsertion.Insert(d, 2f, 2f, ref seed);

            Assert.GreaterOrEqual(id, 0);
            Assert.AreEqual(1f, d.VY(id), 1e-3, "a vertex inserted on a plane must lie on that plane");
        }

        // --- Constrained edge insertion --------------------------------------------------

        private static void AssertCutOk(FloorMeshData d, string ctx, double area)
        {
            FloorAsserts.AssertAreaIs(d, area, ctx);
            FloorAsserts.AssertWellFormed(d, ctx);
            FloorAsserts.AssertNoOverlap(d, ctx, samples: 600);
            FloorAsserts.AssertValid(d, ctx);
        }

        [Test, Ignore("F14: cuts on a subdivided grid leave the two sides of the cut edge unlinked (a crack)")]
        public void EdgeInsertion_ShortCutInsideOneCell_Works()
        {
            var d = Grid(6, 1);
            int before = InteriorConstrainedEdges(d);
            int seed = -1;

            var result = EdgeInsertion.Insert(d, 1.2f, 1.3f, 2.4f, 1.9f, 1, null, ref seed);

            Assert.AreEqual(EdgeInsertion.CutResult.Success, result);
            AssertCutOk(d, "short cut", 36);
            Assert.Greater(InteriorConstrainedEdges(d), before, "the cut must leave constrained edges behind");
        }

        [Test, Ignore("F14: cuts on a subdivided grid leave the two sides of the cut edge unlinked (a crack)")]
        public void EdgeInsertion_CutAcrossARow_Works()
        {
            var d = Grid(6, 1);
            int seed = -1;
            Assert.AreEqual(EdgeInsertion.CutResult.Success,
                EdgeInsertion.Insert(d, 1.5f, 0.5f, 1.5f, 4.5f, 1, null, ref seed));
            AssertCutOk(d, "vertical cut", 36);
        }

        [Test]
        public void EdgeInsertion_CutOnABareQuad_Works()
        {
            var d = new FloorMeshData();
            d.SeedQuad(0, 0, 4, 4, 0);
            int seed = -1;
            Assert.AreEqual(EdgeInsertion.CutResult.Success,
                EdgeInsertion.Insert(d, 0.5f, 0.7f, 3.5f, 3.2f, 1, null, ref seed));
            AssertCutOk(d, "quad cut", 16);
        }

        [Test, Ignore("F14: same crack, on a subdivided grid")]
        public void EdgeInsertion_TwoSeparateCuts_StayConsistent()
        {
            var d = Grid(6, 1);
            int seed = -1;
            Assert.AreEqual(EdgeInsertion.CutResult.Success, EdgeInsertion.Insert(d, 1.2f, 1.3f, 2.4f, 1.9f, 1, null, ref seed));
            Assert.AreEqual(EdgeInsertion.CutResult.Success, EdgeInsertion.Insert(d, 3.3f, 3.6f, 4.4f, 4.1f, 2, null, ref seed));
            AssertCutOk(d, "two cuts", 36);
        }

        [Test]
        public void EdgeInsertion_ACutThatFails_RollsBackToAValidMesh()
        {
            // The documented contract: a refused cut leaves the mesh as it was (apart from
            // its two endpoint vertices). Holds even for the cases that currently fail.
            var d = Grid(6, 1);
            int seed = -1;

            EdgeInsertion.Insert(d, 0.5f, 0.7f, 5.5f, 4.2f, 1, null, ref seed);

            AssertCutOk(d, "diagonal cut, whatever its outcome", 36);
        }

        // KNOWN DEFECT (docs/Review/Findings F14). EdgeInsertion has no callers — the knife
        // was removed — but README_Floor says it is kept so the knife can come back. These
        // two cut shapes return Failed today. Remove [Ignore] when the CDT code is revived.
        [Test, Ignore("F14: a cut crossing several triangles returns Failed")]
        public void EdgeInsertion_DiagonalAcrossTheGrid_ShouldSucceed()
        {
            var d = Grid(6, 1);
            int seed = -1;
            Assert.AreEqual(EdgeInsertion.CutResult.Success,
                EdgeInsertion.Insert(d, 0.5f, 0.7f, 5.5f, 4.2f, 1, null, ref seed));
            AssertCutOk(d, "diagonal", 36);
        }

        [Test, Ignore("F14: a cut along existing lattice edges / between existing vertices returns Failed")]
        public void EdgeInsertion_AlongExistingEdges_ShouldSucceed()
        {
            var d = Grid(6, 1);
            int seed = -1;
            Assert.AreEqual(EdgeInsertion.CutResult.Success,
                EdgeInsertion.Insert(d, 0f, 3f, 6f, 3f, 1, null, ref seed));
            AssertCutOk(d, "along the lattice", 36);
        }

        [Test]
        public void EdgeInsertion_TooShort_ChangesNothing()
        {
            var d = Grid(4, 1);
            int tris = FloorAsserts.PresentCount(d);
            int seed = -1;

            var result = EdgeInsertion.Insert(d, 1.5f, 1.5f, 1.5f, 1.5f, 1, null, ref seed);

            Assert.AreEqual(EdgeInsertion.CutResult.TooShort, result);
            Assert.AreEqual(tris, FloorAsserts.PresentCount(d));
        }

        [Test]
        public void EdgeInsertion_OutsideDomain_IsRefused()
        {
            var d = Grid(4, 1);
            int seed = -1;
            var result = EdgeInsertion.Insert(d, 1f, 1f, 20f, 20f, 1, null, ref seed);
            Assert.AreEqual(EdgeInsertion.CutResult.OutsideDomain, result);
            FloorAsserts.AssertAreaIs(d, 16, "refused cut");
        }

        private static int InteriorConstrainedEdges(FloorMeshData d)
        {
            int n = 0;
            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                for (int e = 0; e < 3; e++)
                    if (d.IsConstrained(t, e) && d.TN(t, e) >= 0) n++;
            }
            return n;
        }

        // --- Growing ---------------------------------------------------------------------

        [Test]
        public void GrowDisc_NeverShrinksTheFloor_NorOverlapsIt()
        {
            var d = Grid(4, 1);
            var rng = new System.Random(99);
            double previous = FloorAsserts.Area(d);

            for (int i = 0; i < 40; i++)
            {
                float cx = (float)(rng.NextDouble() * 12.0 - 4.0);
                float cz = (float)(rng.NextDouble() * 12.0 - 4.0);
                float r = 0.5f + (float)rng.NextDouble() * 1.5f;

                d.GrowDisc(cx, cz, r, 1f, 0f);

                string ctx = $"grow #{i} at ({cx:F2},{cz:F2}) r={r:F2}";
                double now = FloorAsserts.Area(d);
                Assert.GreaterOrEqual(now, previous - 1e-6, ctx + ": area shrank");
                previous = now;

                FloorAsserts.AssertWellFormed(d, ctx);
                FloorAsserts.AssertValid(d, ctx);
            }

            FloorAsserts.AssertNoOverlap(d, "after growing", seed: 5, samples: 1500);
        }

        [Test]
        public void GrowDisc_OverExistingFloor_AddsNothing()
        {
            var d = Grid(6, 1);
            int tris = FloorAsserts.PresentCount(d);

            int added = d.GrowDisc(3f, 3f, 1f, 1f, 0f);

            Assert.AreEqual(0, added);
            Assert.AreEqual(tris, FloorAsserts.PresentCount(d));
            FloorAsserts.AssertAreaIs(d, 36, "no-op grow");
        }

        [Test]
        public void GrowDisc_NewVerticesSitOnTheGlobalLattice()
        {
            // New cells must land on the lattice anchored at the world origin, or a grown
            // strip meets the old floor along a crack of T-junctions.
            var d = Grid(4, 1);
            d.GrowDisc(5.2f, 2f, 1.2f, 1f, 0f);

            for (int v = 0; v < d.VertexCount; v++)
            {
                double fx = d.VX(v) - Math.Round(d.VX(v));
                double fz = d.VZ(v) - Math.Round(d.VZ(v));
                Assert.AreEqual(0, fx, 1e-4, $"vertex {v} x={d.VX(v)} is off the lattice");
                Assert.AreEqual(0, fz, 1e-4, $"vertex {v} z={d.VZ(v)} is off the lattice");
            }
        }

        [Test]
        public void RebuildNeighbours_DetectsNothingWrongOnAHealthyMesh()
        {
            var d = Grid(5, 1);
            Assert.IsTrue(d.RebuildNeighbours());
            FloorAsserts.AssertValid(d, "rebuilt neighbours");
        }

        [Test]
        public void GrowDisc_NewFloorGoesAtTheAimHeight_LiveFloorStays()
        {
            // New vertices take the height the ray landed at; the existing edge they
            // attach to keeps its own.
            var d = Grid(4, 1);
            for (int v = 0; v < d.VertexCount; v++) d.SetVY(v, 0.3f);
            int before = d.VertexCount;

            int added = d.GrowDisc(5.2f, 2f, 1.2f, 1f, 0.1f);

            Assert.Greater(added, 0);
            for (int v = 0; v < d.VertexCount; v++)
            {
                float expected = v < before ? 0.3f : 0.1f;
                Assert.AreEqual(expected, d.VY(v), 1e-5f, $"vertex {v} at x={d.VX(v)}");
            }
        }

        [Test]
        public void GrowDisc_ReusedDeadVertices_MoveToTheAimHeight()
        {
            // A strip grown, then cut away, keeps its vertices at the old height. Growing
            // next to it reuses the shared ones — they must come back at the aim height,
            // not at the height of floor that is no longer there.
            var d = Grid(4, 1);
            int baseVerts = d.VertexCount;
            d.GrowDisc(4.5f, 2f, 0.4f, 1f, 0f);              // cell x 4..5
            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                float cx = (d.VX(d.TV(t, 0)) + d.VX(d.TV(t, 1)) + d.VX(d.TV(t, 2))) / 3f;
                if (cx > 4f) d.SetHole(t, true);
            }
            for (int v = baseVerts; v < d.VertexCount; v++) d.SetVY(v, 0.9f);   // stale

            var corners = new System.Collections.Generic.List<Vector3>();
            d.PreviewGrowDisc(5.5f, 2.5f, 0.4f, 1f, 0f, corners);
            Assert.IsNotEmpty(corners, "the dead cell's far corners touch nothing live, but " +
                                       "its near corners share the floor's edge");

            foreach (var c in corners)
                if (c.x > 4.5f) Assert.AreEqual(0f, c.y, 1e-5f, $"preview corner {c}");
        }

        [Test]
        public void GrowDisc_DeadNodeNextToLiveFloor_IsReset()
        {
            var d = Grid(4, 1);
            int baseVerts = d.VertexCount;
            d.GrowDisc(4.5f, 1.5f, 0.4f, 1f, 0f);            // cell (4,1)
            for (int t = 0; t < d.TriangleCapacity; t++)
            {
                if (!d.IsPresent(t)) continue;
                float cx = (d.VX(d.TV(t, 0)) + d.VX(d.TV(t, 1)) + d.VX(d.TV(t, 2))) / 3f;
                if (cx > 4f) d.SetHole(t, true);
            }
            for (int v = baseVerts; v < d.VertexCount; v++) d.SetVY(v, 0.9f);   // stale

            // Cell (4,2) shares the dead node (5,2) with the cut-out cell.
            d.GrowDisc(4.5f, 2.5f, 0.4f, 1f, 0f);

            for (int v = baseVerts; v < d.VertexCount; v++)
            {
                if (Mathf.Abs(d.VX(v) - 5f) > 1e-4f || Mathf.Abs(d.VZ(v) - 2f) > 1e-4f) continue;
                Assert.AreEqual(0f, d.VY(v), 1e-5f, "the shared dead node (5,2)");
            }
        }

        [Test]
        public void GrowDisc_FarFromTheFloor_GrowsAnIsland()
        {
            // Pointing well away from the built floor builds there — and the preview,
            // a dry run of the same pass, promises exactly those cells.
            var d = Grid(4, 1);
            int before = d.VertexCount;

            var corners = new System.Collections.Generic.List<Vector3>();
            int previewed = d.PreviewGrowDisc(10.5f, 10.5f, 0.6f, 1f, 0.2f, corners);
            int added = d.GrowDisc(10.5f, 10.5f, 0.6f, 1f, 0.2f);

            Assert.Greater(added, 0, "nothing grew away from the floor");
            Assert.AreEqual(added, previewed, "preview and growth disagree");
            for (int v = before; v < d.VertexCount; v++)
                Assert.AreEqual(0.2f, d.VY(v), 1e-5f, $"island vertex {v}");

            FloorAsserts.AssertAreaIs(d, 16 + added, "floor + island");
            FloorAsserts.AssertWellFormed(d, "island");
            FloorAsserts.AssertValid(d, "island");
        }

        [Test]
        public void GrowDisc_IslandJoinsTheFloor_OnSharedNodes()
        {
            // Grown from both sides, an island and the floor meet on the same lattice
            // nodes: no overlap, no doubled vertex where they join.
            var d = Grid(4, 1);
            d.GrowDisc(7.5f, 1.5f, 0.4f, 1f, 0f);              // island: cell (7,1)
            for (float x = 4.5f; x < 7f; x += 1f)
                d.GrowDisc(x, 1.5f, 0.4f, 1f, 0f);             // bridge: cells (4..6,1)

            FloorAsserts.AssertAreaIs(d, 16 + 4, "floor + bridge + island");
            FloorAsserts.AssertNoOverlap(d, "joined island", seed: 3, samples: 800);
            FloorAsserts.AssertWellFormed(d, "joined island");
            FloorAsserts.AssertValid(d, "joined island");

            var seen = new System.Collections.Generic.HashSet<(int, int)>();
            for (int v = 0; v < d.VertexCount; v++)
            {
                var key = (Mathf.RoundToInt(d.VX(v)), Mathf.RoundToInt(d.VZ(v)));
                Assert.IsTrue(seen.Add(key), $"two vertices at node {key}");
            }
        }

        [Test]
        public void FillLiveVertices_LeavesOnlyCutAwayVerticesDead()
        {
            var d = Grid(2, 1);
            for (int t = 0; t < d.TriangleCapacity; t++)
                if (d.IsPresent(t)) d.SetHole(t, true);

            var live = new System.Collections.Generic.List<bool>();
            d.FillLiveVertices(live);

            Assert.AreEqual(d.VertexCount, live.Count);
            foreach (bool l in live) Assert.IsFalse(l);
        }
    }

    /// <summary>
    /// Aiming past the edge of the floor, with the room moved by Room Setup. The levels
    /// live under WorldPivot; a plane at world Y = BaseHeight grew every new cell raised
    /// by however far the room had been lowered.
    /// </summary>
    public class FloorAimPastEdgeTests
    {
        private GameObject _pivot;

        [TearDown]
        public void TearDown()
        {
            if (_pivot != null) UnityEngine.Object.DestroyImmediate(_pivot);
        }

        private VRMP.Floor.FloorLevel LoweredLevel(FloorMeshData data)
        {
            _pivot = new GameObject("PivotUnderTest");
            _pivot.transform.SetPositionAndRotation(new Vector3(1f, -0.4f, 2f),
                                                    Quaternion.Euler(0f, 30f, 0f));
            var go = new GameObject("LevelUnderTest");
            go.transform.SetParent(_pivot.transform, false);
            var level = go.AddComponent<VRMP.Floor.FloorLevel>();
            level.BaseHeight = 0f;
            level.GridCell = 1f;
            level.SetData(data);
            return level;
        }

        private static Ray LocalRay(Transform tf, Vector3 from, Vector3 to)
        {
            Vector3 a = tf.TransformPoint(from), b = tf.TransformPoint(to);
            return new Ray(a, (b - a).normalized);
        }

        [Test]
        public void LandsOnTheFloorItself_WhenTheRoomWasLowered()
        {
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, 4, 4, 0, 1);
            var level = LoweredLevel(d);
            var tf = level.transform;

            var ray = LocalRay(tf, new Vector3(5f, 1.5f, 2f), new Vector3(6f, 0f, 2f));
            Assert.IsTrue(VRMP.Floor.FloorSystem.TryAimPastEdge(level, ray, 10f, out Vector3 world));

            Assert.AreEqual(-0.4f, world.y, 1e-4f, "world height of the floor");
            Vector3 local = tf.InverseTransformPoint(world);
            Assert.AreEqual(6f, local.x, 1e-3f);
            Assert.AreEqual(0f, local.y, 1e-4f);
            Assert.AreEqual(2f, local.z, 1e-3f);
        }

        [Test]
        public void FollowsARaisedFloor_PastItsEdge()
        {
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, 4, 4, 0, 1);
            for (int v = 0; v < d.VertexCount; v++)
                if (d.VX(v) >= 3f) d.SetVY(v, 0.3f);
            var level = LoweredLevel(d);
            var tf = level.transform;

            var ray = LocalRay(tf, new Vector3(5f, 1.5f, 2f), new Vector3(5.5f, 0.3f, 2f));
            Assert.IsTrue(VRMP.Floor.FloorSystem.TryAimPastEdge(level, ray, 10f, out Vector3 world));

            Vector3 local = tf.InverseTransformPoint(world);
            Assert.AreEqual(0.3f, local.y, 1e-4f, "height of the raised patch");
            Assert.AreEqual(5.5f, local.x, 1e-3f);
        }

        [Test]
        public void RefusesBeyondTheRayLength()
        {
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, 4, 4, 0, 1);
            var level = LoweredLevel(d);

            var ray = LocalRay(level.transform, new Vector3(5f, 1.5f, 2f), new Vector3(15f, 0f, 2f));
            Assert.IsFalse(VRMP.Floor.FloorSystem.TryAimPastEdge(level, ray, 5f, out _));
        }

        [Test]
        public void SampleHeight_RefusesACutOut()
        {
            // A hole keeps its triangles at the height it was cut at; sampling them gave
            // that stale height as "the floor here", and restored floor went there.
            var d = new FloorMeshData();
            d.SeedGrid(0, 0, 4, 4, 0, 1);
            int t = PointLocation.Locate(d, 2.2f, 2.3f, -1);
            d.SetHole(t, true);
            var level = LoweredLevel(d);

            Assert.IsFalse(level.TrySampleHeight(2.2f, 2.3f, out _), "inside the hole");
            Assert.IsTrue(level.TrySampleHeight(0.5f, 0.5f, out float y), "on the floor");
            Assert.AreEqual(0f, y, 1e-5f);
        }
    }
}
