using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VRMP.Ceiling;

namespace VRMP.Tests
{
    /// <summary>
    /// A ceiling built after the room was positioned must land where the preview showed it.
    ///
    /// Panels live under the world pivot, which RoomPositioner rotates and moves. Contour
    /// points are WORLD positions (wall tops), so writing them into the mesh as they are
    /// applies the pivot's transform a second time: the panel came out rotated and shifted
    /// against its own walls — "a completely different shape from the preview".
    /// </summary>
    public class CeilingPivotTests
    {
        private static readonly Vector3[] Room =
        {
            new(0, 2.5f, 0), new(5, 2.5f, 0), new(5, 2.5f, 2),
            new(2, 2.5f, 2), new(2, 2.5f, 5), new(0, 2.5f, 5),
        };

        private GameObject _pivot;

        [TearDown]
        public void TearDown()
        {
            if (_pivot != null) Object.DestroyImmediate(_pivot);
        }

        private CeilingSurface MakeSurface(Vector3 pivotPos, float pivotYaw, float pivotScale = 1f)
        {
            _pivot = new GameObject("pivot");
            _pivot.transform.SetPositionAndRotation(pivotPos, Quaternion.Euler(0, pivotYaw, 0));
            _pivot.transform.localScale = Vector3.one * pivotScale;

            // Exactly how CeilingSystem places a panel: under the pivot, at local identity.
            var go = new GameObject("surface");
            go.transform.SetParent(_pivot.transform, false);
            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>();
            return go.AddComponent<CeilingSurface>();
        }

        private static List<CeilingAnchor> Unbound(IEnumerable<Vector3> world)
        {
            // wallUid 0: the anchor resolves to lastWorld, a fixed world point — the same
            // kind of answer a wall top gives.
            var list = new List<CeilingAnchor>();
            foreach (var w in world) list.Add(new CeilingAnchor(0, 0, w));
            return list;
        }

        private static void AssertMeshOnWorldPoints(CeilingSurface s, IList<Vector3> world)
        {
            var mesh = s.GeneratedMesh;
            Assert.IsNotNull(mesh);
            Assert.Greater(mesh.vertexCount, 0);

            var tr = s.transform;
            foreach (var corner in world)
            {
                float best = float.MaxValue;
                foreach (var v in mesh.vertices)
                    best = Mathf.Min(best, (tr.TransformPoint(v) - corner).magnitude);
                Assert.Less(best, 1e-3f, $"no mesh vertex lands on contour point {corner} (nearest {best:F3} m off)");
            }
        }

        [Test]
        public void Panel_LandsOnItsPoints_WhenThePivotIsIdentity()
        {
            var s = MakeSurface(Vector3.zero, 0f);
            s.SetContour(Unbound(Room));
            AssertMeshOnWorldPoints(s, Room);
        }

        [Test]
        public void Panel_LandsOnItsPoints_AfterTheRoomWasPositioned()
        {
            var s = MakeSurface(new Vector3(3f, 0.2f, -1.5f), 40f);
            s.SetContour(Unbound(Room));
            AssertMeshOnWorldPoints(s, Room);
        }

        [Test]
        public void Panel_StaysOnItsPoints_WhenThePivotMovesAfterwards()
        {
            var s = MakeSurface(new Vector3(1f, 0f, 1f), 15f);
            s.SetContour(Unbound(Room));

            // The room is repositioned with the panel already built: the panel rides along
            // as a child, so it must still sit on the same points in PIVOT space.
            var before = new List<Vector3>();
            foreach (var p in Room) before.Add(_pivot.transform.InverseTransformPoint(p));

            _pivot.transform.SetPositionAndRotation(new Vector3(-2f, 0.5f, 4f), Quaternion.Euler(0, -70f, 0));

            var after = new List<Vector3>();
            foreach (var p in before) after.Add(_pivot.transform.TransformPoint(p));

            // The follow loop re-resolves anchors; unbound ones are fixed WORLD points, so
            // re-anchor them where the moved room now puts them, like walls would be.
            s.SetContour(Unbound(after));
            AssertMeshOnWorldPoints(s, after);
        }

        [Test]
        public void Wire_Layout_IsInTheSurfaceSpace()
        {
            var s = MakeSurface(new Vector3(3f, 0f, -1.5f), 40f);
            s.SetContour(Unbound(Room));

            // CeilingSurfaceWire draws Layout through the surface transform; its points must
            // come back out on the world contour too.
            var tr = s.transform;
            foreach (var corner in Room)
            {
                float best = float.MaxValue;
                foreach (var p in s.Layout.Points)
                    best = Mathf.Min(best, (tr.TransformPoint(p) - corner).magnitude);
                Assert.Less(best, 1e-3f, $"layout misses {corner}");
            }
        }
    }
}
