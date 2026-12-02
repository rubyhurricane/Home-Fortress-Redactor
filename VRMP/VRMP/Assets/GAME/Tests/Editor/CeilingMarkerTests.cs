using NUnit.Framework;
using UnityEngine;
using VRMP.Build.Pin;
using VRMP.Ceiling;

namespace VRMP.Tests
{
    /// <summary>
    /// The ceiling-mode beads: two beads closer than half a bead radius are one bead, and
    /// the bead under the ray is shown the PIN way — its own state colour with a rim, a
    /// little bigger — with a hitbox that keeps one world size.
    /// </summary>
    public class CeilingMarkerTests
    {
        private const float Diameter = 0.09f;        // the scene's _markerScale
        private const float ColliderScale = 2.13f;   // the scene's _markerColliderScale
        private const float Grow = 1.3f;
        private const float MergeDistance = 0.5f * Diameter * 0.5f;   // half a radius

        private Material _free, _rim, _chosen;
        private MarkerLook _look;
        private CeilingMarkers _markers;

        [SetUp]
        public void SetUp()
        {
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            _free = new Material(unlit) { color = Color.white };
            _rim = new Material(unlit) { color = Color.magenta };
            _chosen = new Material(unlit) { color = Color.red };
            _look = new MarkerLook(_free, _chosen, _rim, Grow, "Test");
            _markers = new CeilingMarkers(Diameter, ColliderScale, _look);
            _markers.Begin();
        }

        [TearDown]
        public void TearDown()
        {
            _markers.Dispose();
            _look.Dispose();
            Object.DestroyImmediate(_free);
            Object.DestroyImmediate(_rim);
            Object.DestroyImmediate(_chosen);
        }

        [Test]
        public void Shader_IsAvailable_SoTheRimCanBeDrawn()
        {
            Assert.IsTrue(_look.HasRim, "VRMP/PinMarker not found in Resources — beads would lose the hover rim");
        }

        [Test]
        public void BeadsCloserThanHalfARadius_AreOneBead()
        {
            int a = _markers.Add(new Vector3(0, 2.5f, 0), false, MergeDistance, out bool m1);
            int b = _markers.Add(new Vector3(0.01f, 2.5f, 0.005f), false, MergeDistance, out bool m2);

            Assert.IsFalse(m1);
            Assert.IsTrue(m2, "a bead 1.1 cm away (radius 4.5 cm) must fold into the first");
            Assert.AreEqual(a, b);
            Assert.AreEqual(1, _markers.Count);
        }

        [Test]
        public void BeadsFartherThanHalfARadius_StayTwo()
        {
            _markers.Add(new Vector3(0, 2.5f, 0), false, MergeDistance, out _);
            _markers.Add(new Vector3(0.03f, 2.5f, 0), false, MergeDistance, out bool merged);

            Assert.IsFalse(merged, "3 cm apart is more than half a radius (2.25 cm)");
            Assert.AreEqual(2, _markers.Count);
        }

        [Test]
        public void MergedBead_IsChosen_WhenAnyOfItsPointsIs()
        {
            int a = _markers.Add(new Vector3(0, 2.5f, 0), false, MergeDistance, out _);
            Assert.IsFalse(_markers.IsChosen(a));

            _markers.Add(new Vector3(0.005f, 2.5f, 0), true, MergeDistance, out _);
            Assert.IsTrue(_markers.IsChosen(a));
            Assert.AreSame(_look.For(true, false), _markers.TransformOf(a).GetComponent<Renderer>().sharedMaterial);

            // And the other way round: a free point does not un-choose it.
            _markers.Add(new Vector3(-0.005f, 2.5f, 0), false, MergeDistance, out _);
            Assert.IsTrue(_markers.IsChosen(a));
        }

        [Test]
        public void Hover_IsARimAndGrowth_NotAColour_AndTheHitboxKeepsItsSize()
        {
            int free = _markers.Add(new Vector3(0, 2.5f, 0), false);
            int chosen = _markers.Add(new Vector3(1, 2.5f, 0), true);

            var t = _markers.TransformOf(chosen);
            float hitBefore = WorldHitRadius(t);

            _markers.SetHovered(chosen);

            Assert.AreSame(_look.For(true, true), t.GetComponent<Renderer>().sharedMaterial,
                           "a hovered CHOSEN bead keeps the chosen colour and gains the rim");
            Assert.AreEqual(Diameter * Grow, t.localScale.x, 1e-6f);
            Assert.AreEqual(hitBefore, WorldHitRadius(t), 1e-6f, "hitbox must not change size under the ray");
            Assert.AreEqual(Diameter * ColliderScale * 0.5f, hitBefore, 1e-6f);

            // The other bead is untouched.
            var f = _markers.TransformOf(free);
            Assert.AreSame(_look.For(false, false), f.GetComponent<Renderer>().sharedMaterial);
            Assert.AreEqual(Diameter, f.localScale.x, 1e-6f);

            // Next frame: Add resets the hover.
            _markers.Begin();
            int again = _markers.Add(new Vector3(1, 2.5f, 0), true);
            var t2 = _markers.TransformOf(again);
            Assert.AreEqual(Diameter, t2.localScale.x, 1e-6f);
            Assert.AreSame(_look.For(true, false), t2.GetComponent<Renderer>().sharedMaterial);
        }

        [Test]
        public void State_TravelsWithItsBead_ThroughSwapRemove()
        {
            _markers.Add(new Vector3(0, 2.5f, 0), false);
            _markers.Add(new Vector3(1, 2.5f, 0), false);
            _markers.Add(new Vector3(2, 2.5f, 0), true);

            _markers.SwapRemoveAt(0);   // the chosen last bead moves into slot 0

            Assert.AreEqual(2, _markers.Count);
            Assert.AreEqual(2f, _markers.PositionOf(0).x, 1e-6f);
            Assert.IsTrue(_markers.IsChosen(0));
            Assert.IsFalse(_markers.IsChosen(1));
        }

        private static float WorldHitRadius(Transform t) =>
            t.GetComponent<SphereCollider>().radius * t.lossyScale.x;
    }
}
