using NUnit.Framework;
using UnityEngine;
using VRMP.Build;
using VRMP.Build.Ortho;
using VRMP.Build.Parallelepiped;
using VRMP.Core;

namespace VRMP.Tests
{
    /// <summary>
    /// Furniture on the floor (tables, trunk, cabinet — DraggableGrounded) turns with the
    /// grabbing hand, about the vertical only: it used to keep its angle whatever the wrist
    /// did, so only the stick could turn it. It never tilts, ORTHO freezes the turn as it
    /// does for everything else, and walls keep the old stick-only behaviour.
    ///
    /// Rotation only: the position goes through the floor raycast, which depends on
    /// whatever scene is open.
    /// </summary>
    public class GroundedHandYawTests
    {
        private const float AngleEps = 0.01f;   // degrees

        private GameObject _axesGo, _objectGo, _handGo;
        private OrthoAxes _axes, _previousAxes;
        private Transform _hand;
        private Quaternion _startRot;

        [SetUp]
        public void SetUp()
        {
            _previousAxes = GameContext.Get<OrthoAxes>();

            _axesGo = new GameObject("test ortho axes");
            _axes = _axesGo.AddComponent<OrthoAxes>();
            GameContext.Register(_axes);
            _axes.OrthoEnabled = false;

            _handGo = new GameObject("test hand");
            _hand = _handGo.transform;
            _hand.position = new Vector3(0f, 1.2f, 0f);
            _hand.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, 1f));
        }

        [TearDown]
        public void TearDown()
        {
            OrthoAxisGuide.DestroyAll();
            GameContext.Unregister(_axes);
            if (_previousAxes != null) GameContext.Register(_previousAxes);
            Object.DestroyImmediate(_handGo);
            if (_objectGo != null) Object.DestroyImmediate(_objectGo);
            Object.DestroyImmediate(_axesGo);
        }

        private T Make<T>() where T : Draggable
        {
            _objectGo = new GameObject("test grounded object");
            _objectGo.transform.SetPositionAndRotation(new Vector3(0f, 0.5f, 1.5f),
                                                       Quaternion.Euler(0f, 10f, 0f));
            _startRot = _objectGo.transform.rotation;
            // RequireComponent(Collider) names an abstract type: collider first.
            _objectGo.AddComponent<BoxCollider>();
            return _objectGo.AddComponent<T>();
        }

        private void TurnHand(Quaternion worldTurn) => _hand.rotation = worldTurn * _hand.rotation;

        private void AssertYaw(float expectedDegrees, string message = null)
        {
            Quaternion expected = Quaternion.AngleAxis(expectedDegrees, Vector3.up) * _startRot;
            float off = Quaternion.Angle(expected, _objectGo.transform.rotation);
            Assert.Less(off, AngleEps,
                $"{message} expected a {expectedDegrees}° turn about the vertical, off by {off}°");
            Assert.Greater(Vector3.Dot(_objectGo.transform.up, Vector3.up), 0.99999f,
                           "it must never tilt");
        }

        [Test]
        public void HandTurnAboutVertical_TurnsTheObject([Values(1, 6)] int frames)
        {
            var drag = Make<DraggableGrounded>();
            drag.BeginDrag(_hand);

            for (int i = 0; i < frames; i++)
            {
                TurnHand(Quaternion.AngleAxis(30f / frames, Vector3.up));
                drag.UpdateDrag();
            }

            AssertYaw(30f);
        }

        [Test]
        public void RollOrPitchOfAHorizontalHand_DoesNotTurnOrTilt()
        {
            var drag = Make<DraggableGrounded>();
            drag.BeginDrag(_hand);

            // Both axes taken from the LEVEL hand, so they are horizontal world axes. (Read
            // after the roll, the hand's right would be tilted and a pitch about it would
            // carry a genuine vertical component.)
            Vector3 ray = _hand.forward, right = _hand.right;
            TurnHand(Quaternion.AngleAxis(40f, ray));     // roll about the ray
            drag.UpdateDrag();
            TurnHand(Quaternion.AngleAxis(25f, right));   // pitch
            drag.UpdateDrag();

            AssertYaw(0f);
        }

        [Test]
        public void HandPointingDown_WristTurnAboutTheRay_TurnsTheObject()
        {
            _hand.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
            var drag = Make<DraggableGrounded>();
            drag.BeginDrag(_hand);

            // The ray points down, so turning the wrist about it is a turn about the
            // vertical — 30° about DOWN is -30° about up.
            TurnHand(Quaternion.AngleAxis(30f, _hand.forward));
            drag.UpdateDrag();

            AssertYaw(-30f);
        }

        [Test]
        public void Ortho_FreezesTheHandTurn_AndResumesWithoutAJump()
        {
            var drag = Make<DraggableGrounded>();
            _axes.OrthoEnabled = true;
            drag.BeginDrag(_hand);

            TurnHand(Quaternion.AngleAxis(30f, Vector3.up));
            drag.UpdateDrag();
            AssertYaw(0f, "under ORTHO:");

            _axes.OrthoEnabled = false;
            TurnHand(Quaternion.AngleAxis(20f, Vector3.up));
            drag.UpdateDrag();
            AssertYaw(20f, "after ORTHO off, only the turn made since:");
        }

        [Test]
        public void StickYaw_AndHandTurn_Add()
        {
            var drag = Make<DraggableGrounded>();
            drag.BeginDrag(_hand);

            drag.RotateYaw(15f);
            drag.UpdateDrag();
            AssertYaw(15f, "the stick's turn must survive the next UpdateDrag:");

            TurnHand(Quaternion.AngleAxis(30f, Vector3.up));
            drag.UpdateDrag();
            AssertYaw(45f);
        }

        [Test]
        public void Wall_DoesNotTurnWithTheHand()
        {
            var drag = Make<DraggableWall>();
            drag.BeginDrag(_hand);

            TurnHand(Quaternion.AngleAxis(30f, Vector3.up));
            drag.UpdateDrag();

            AssertYaw(0f, "a wall is turned by the stick only:");
        }
    }
}
