using NUnit.Framework;
using UnityEngine;
using VRMP.Build;
using VRMP.Build.Ortho;
using VRMP.Core;

namespace VRMP.Tests
{
    /// <summary>
    /// ORTHO while dragging: the in-hand grab used to skip the axis constraint entirely
    /// (a cup, small enough to be grabbed by hand, moved freely while a box grabbed by ray
    /// stayed on its axis), and the axis guide line follows the drag.
    /// </summary>
    public class OrthoDragTests
    {
        private const float Eps = 1e-4f;

        private GameObject _axesGo, _objectGo, _handGo;
        private OrthoAxes _axes, _previousAxes;
        private Draggable _drag;
        private Transform _hand;

        [SetUp]
        public void SetUp()
        {
            _previousAxes = GameContext.Get<OrthoAxes>();

            _axesGo = new GameObject("test ortho axes");
            _axes = _axesGo.AddComponent<OrthoAxes>();
            GameContext.Register(_axes);

            _objectGo = new GameObject("test draggable");
            _objectGo.transform.position = new Vector3(1f, 1f, 1f);
            // RequireComponent(Collider) names an abstract type, so the collider has to
            // be there first — AddComponent<Draggable> alone fails and returns null.
            _objectGo.AddComponent<BoxCollider>();
            _drag = _objectGo.AddComponent<Draggable>();

            _handGo = new GameObject("test hand");
            _hand = _handGo.transform;
            _hand.position = new Vector3(1f, 1f, 0.8f);
        }

        [TearDown]
        public void TearDown()
        {
            OrthoAxisGuide.DestroyAll();
            GameContext.Unregister(_axes);
            if (_previousAxes != null) GameContext.Register(_previousAxes);
            Object.DestroyImmediate(_handGo);
            Object.DestroyImmediate(_objectGo);
            Object.DestroyImmediate(_axesGo);
        }

        [Test]
        public void SnapDelta_KeepsOnlyTheDominantAxis_AlsoInARotatedFrame(
            [Values(0f, 30f)] float yaw)
        {
            _axesGo.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            var deltas = new[]
            {
                new Vector3(0.3f, 0.05f, 0.1f), new Vector3(-0.02f, 0.4f, 0.1f),
                new Vector3(0.1f, -0.1f, -0.5f),
            };
            foreach (var d in deltas)
            {
                Vector3 axis = _axes.DominantAxis(d);
                Assert.AreEqual(1f, axis.magnitude, Eps);
                Assert.Less((_axes.SnapDelta(d) - axis * Vector3.Dot(d, axis)).magnitude, Eps);
            }
        }

        [Test]
        public void InHandGrab_UnderOrtho_MovesAlongOneAxis_AndShowsTheGuide()
        {
            _axes.OrthoEnabled = true;
            Vector3 start = _objectGo.transform.position;

            _drag.BeginAttachedDrag(_hand);
            _hand.position += new Vector3(0.3f, 0.05f, 0.1f);
            _drag.UpdateDrag();

            Assert.Less((_objectGo.transform.position - (start + new Vector3(0.3f, 0f, 0f))).magnitude,
                        Eps, "the in-hand grab must keep only the dominant axis (X)");

            var line = OrthoAxisGuide.LineOf(_drag);
            Assert.IsNotNull(line, "the axis guide should be up once the hand has moved");
            Vector3 dir = (line.GetPosition(1) - line.GetPosition(0)).normalized;
            Assert.Greater(Mathf.Abs(Vector3.Dot(dir, Vector3.right)), 0.9999f, "guide along X");
            Vector3 mid = (line.GetPosition(0) + line.GetPosition(1)) * 0.5f;
            Assert.Less((mid - start).magnitude, Eps, "the guide runs through the grab point");

            _drag.EndDrag();
            Assert.IsNull(OrthoAxisGuide.LineOf(_drag), "released: the guide goes");
        }

        [Test]
        public void FarGrab_UnderOrtho_StillMovesAlongOneAxis()
        {
            _axes.OrthoEnabled = true;
            Vector3 start = _objectGo.transform.position;

            _drag.BeginDrag(_hand);
            _hand.position += new Vector3(0.05f, 0.4f, 0f);
            _drag.UpdateDrag();

            Assert.Less((_objectGo.transform.position - (start + new Vector3(0f, 0.4f, 0f))).magnitude,
                        Eps);
            Assert.IsNotNull(OrthoAxisGuide.LineOf(_drag));
        }

        [Test]
        public void Guide_WaitsForRealMovement()
        {
            _axes.OrthoEnabled = true;

            _drag.BeginAttachedDrag(_hand);
            _hand.position += new Vector3(0.004f, 0.002f, 0f);   // tremor, under 1 cm
            _drag.UpdateDrag();

            Assert.IsNull(OrthoAxisGuide.LineOf(_drag));
        }

        [Test]
        public void WithoutOrtho_InHandGrabIsFree_AndNoGuide()
        {
            Vector3 start = _objectGo.transform.position;
            Vector3 move = new Vector3(0.3f, 0.05f, 0.1f);

            _drag.BeginAttachedDrag(_hand);
            _hand.position += move;
            _drag.UpdateDrag();

            Assert.Less((_objectGo.transform.position - (start + move)).magnitude, Eps);
            Assert.IsNull(OrthoAxisGuide.LineOf(_drag));
        }
    }
}
