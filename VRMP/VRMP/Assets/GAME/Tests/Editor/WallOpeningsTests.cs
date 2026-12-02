using NUnit.Framework;
using UnityEngine;
using VRMP.Build.Openings;

namespace VRMP.Tests
{
    /// <summary>
    /// The drag path of WallOpenings: a resize rebuilds on every frame, and must neither
    /// re-instantiate the frames nor re-cook the collider each time (audit P0-3, B1).
    /// </summary>
    public class WallOpeningsTests
    {
        private GameObject _wall;
        private GameObject _framePrefab;
        private OpeningCatalog _catalog;
        private OpeningDefinition _def;
        private WallOpenings _openings;

        [SetUp]
        public void SetUp()
        {
            _wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _wall.name = "WallOpeningsTest";
            _wall.transform.localScale = new Vector3(0.12f, 2.6f, 4f);

            // No colliders on the frame: stripping them calls Destroy, which is play-mode only.
            _framePrefab = new GameObject("FramePrefab");

            _def = ScriptableObject.CreateInstance<OpeningDefinition>();
            _def.Id = "win";
            _def.FramePrefab = _framePrefab;

            _catalog = ScriptableObject.CreateInstance<OpeningCatalog>();
            _catalog.Openings.Add(_def);

            _openings = _wall.AddComponent<WallOpenings>();
            _openings.Catalog = _catalog;
        }

        [TearDown]
        public void TearDown()
        {
            if (_openings != null && _openings.GeneratedMesh != null)
                Object.DestroyImmediate(_openings.GeneratedMesh);
            Object.DestroyImmediate(_wall);
            Object.DestroyImmediate(_framePrefab);
            Object.DestroyImmediate(_catalog);
            Object.DestroyImmediate(_def);
        }

        private int CutWindow()
        {
            var rect = OpeningRect.FromCorners(new Vector2(0.3f, 0.3f), new Vector2(0.5f, 0.7f),
                                               OpeningKind.Window, "win", true,
                                               _openings.LengthMetres, _openings.HeightMetres);
            Assert.IsTrue(_openings.TryAdd(rect, out int index, out string why), why);
            return index;
        }

        private GameObject OnlyFrame()
        {
            var tags = _wall.GetComponentsInChildren<OpeningFrameTag>(true);
            Assert.AreEqual(1, tags.Length, "one opening, one frame");
            return tags[0].gameObject;
        }

        [Test]
        public void DraggingAnOpening_MovesItsFrame_WithoutReplacingIt()
        {
            int i = CutWindow();
            var frame = OnlyFrame();
            float zBefore = frame.transform.localPosition.z;

            for (int step = 1; step <= 5; step++)
            {
                var moved = _openings.Openings[i];
                moved.CenterZ = 0.4f + 0.05f * step;
                _openings.SetRect(i, moved, live: true);
            }

            Assert.AreSame(frame, OnlyFrame(), "a drag must re-pose the frame, not re-instantiate it");
            Assert.Greater(Mathf.Abs(frame.transform.localPosition.z - zBefore), 1e-4f,
                           "the frame followed the hole");
        }

        [Test]
        public void RebuildingTheWall_KeepsTheSameFrame()
        {
            CutWindow();
            var frame = OnlyFrame();

            _openings.Rebuild();
            _openings.Rebuild();

            Assert.AreSame(frame, OnlyFrame());
        }

        [Test]
        public void CuttingAHole_SwapsTheBoxForAMeshColliderAtOnce()
        {
            CutWindow();

            var mc = _wall.GetComponent<MeshCollider>();
            Assert.IsNotNull(mc, "a holed wall needs a MeshCollider, or rays stop on the holes");
            Assert.AreSame(_openings.GeneratedMesh, mc.sharedMesh);
            Assert.IsFalse(_wall.GetComponent<BoxCollider>().enabled, "the box would seal the hole");
        }

        [Test]
        public void LiveEdit_LeavesTheColliderForLater_ADiscreteOneCooksAtOnce()
        {
            int i = CutWindow();
            var mc = _wall.GetComponent<MeshCollider>();

            // Clear the collider's mesh so a re-cook is observable: Refresh is what assigns it.
            mc.sharedMesh = null;

            var moved = _openings.Openings[i];
            moved.CenterZ = 0.55f;
            _openings.SetRect(i, moved, live: true);
            Assert.IsNull(mc.sharedMesh, "a live (drag) edit must not re-cook the collider");

            moved.CenterZ = 0.6f;
            _openings.SetRect(i, moved);
            Assert.AreSame(_openings.GeneratedMesh, mc.sharedMesh, "a discrete edit cooks immediately");
        }
    }
}
