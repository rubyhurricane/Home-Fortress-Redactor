using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRMP.Build;
using VRMP.Build.Parallelepiped;
using VRMP.Build.Shapes;

namespace VRMP.Tests
{
    /// <summary>
    /// The pure halves of the shaped buildables: BoxBuildState's Radial / ExtraStage
    /// variations, and the meshes ShapeMeshBuilder emits. The builders' input handling
    /// needs a headset; this is what can be pinned down without one.
    /// </summary>
    public class ShapeBuildTests
    {
        private const float Eps = 1e-4f;

        // --- BoxBuildState -------------------------------------------------------------

        [Test]
        public void Radial_LengthStageMeasuresRadius_AndSkipsWidth()
        {
            var s = new BoxBuildState { Radial = true, FlatBase = true };
            s.Begin(Vector3.zero);
            s.UpdatePoint(new Vector3(0.3f, 0.2f, 0f));   // Y flattened away

            Assert.AreEqual(0.3f, s.Radius, Eps);
            Assert.AreEqual(0.6f, s.Size.x, Eps);
            Assert.AreEqual(0.6f, s.Size.z, Eps);

            Assert.IsFalse(s.Confirm());
            Assert.AreEqual(BoxStage.Height, s.Stage, "a cylinder has no Width stage");

            s.SetHeight(1.2f);
            Assert.Less((s.Center - new Vector3(0f, 0.6f, 0f)).magnitude, Eps,
                "the origin is the base CENTRE, so only the height offsets it");
            Assert.IsTrue(s.Confirm());
        }

        [Test]
        public void Radial_SetAxis_TiltsTowardTheTop()
        {
            var s = new BoxBuildState { Radial = true };
            s.Begin(Vector3.zero);
            s.UpdatePoint(new Vector3(0.1f, 0f, 0f));
            s.Confirm();

            var top = new Vector3(0f, 1f, 1f);
            s.SetAxis(top);

            Assert.AreEqual(top.magnitude, s.Height, Eps);
            Assert.Less(Vector3.Angle(s.Rotation * Vector3.up, top), 0.01f,
                "local Y (the axis) must point at the aimed top");
            Assert.Less((s.Center - top * 0.5f).magnitude, Eps);
            Assert.AreEqual(0f, Vector3.Dot(s.Dir1, s.Dir3), Eps, "Dir1 stays perpendicular");
        }

        // A free cylinder (cup) under ORTHO: the 3rd click must not tilt the axis freely.
        [TestCase(0.2f, 1f, 0.1f, 0f, 1f, 0f)]     // mostly up    -> stands upright
        [TestCase(1f, 0.2f, 0f, 1f, 0f, 0f)]       // mostly +X    -> lies along X
        [TestCase(0.1f, -0.8f, 0.3f, 0f, -1f, 0f)] // mostly down  -> hangs down
        public void Radial_SetAxis_Ortho_SnapsToNearestAxis(
            float tx, float ty, float tz, float ax, float ay, float az)
        {
            var s = new BoxBuildState { Radial = true, Ortho = true };
            s.Begin(Vector3.zero);
            s.UpdatePoint(new Vector3(0.07f, 0f, 0.03f));
            s.Confirm();

            var top = new Vector3(tx, ty, tz);
            var axis = new Vector3(ax, ay, az);
            s.SetAxis(top);

            Assert.Less(Vector3.Angle(s.Dir3, axis), 0.01f, "the axis must snap to a frame axis");
            Assert.Less(Vector3.Angle(s.Rotation * Vector3.up, axis), 0.01f);
            Assert.AreEqual(Mathf.Abs(Vector3.Dot(top, axis)), s.Height, Eps,
                "height = the aimed point's projection onto that axis");
            Assert.Less((s.Center - axis * (s.Height * 0.5f)).magnitude, Eps);
            AssertOnFrameAxis(s.Dir1, Vector3.right, Vector3.up, Vector3.forward);
            Assert.AreEqual(0f, Vector3.Dot(s.Dir1, s.Dir3), Eps);
        }

        [Test]
        public void Radial_Ortho_FollowsARotatedFrame()
        {
            var turn = Quaternion.Euler(0f, 30f, 0f);
            Vector3 x = turn * Vector3.right, z = turn * Vector3.forward;
            var s = new BoxBuildState
            {
                Radial = true, Ortho = true,
                OrthoAxisX = x, OrthoAxisY = Vector3.up, OrthoAxisZ = z,
            };
            s.Begin(Vector3.zero);
            s.UpdatePoint(new Vector3(0.05f, 0f, 0.02f));
            AssertOnFrameAxis(s.Dir1, x, Vector3.up, z);   // the base turn squares to the frame
            s.Confirm();

            s.SetAxis(x * 0.9f + Vector3.up * 0.2f + z * 0.1f);
            Assert.Less(Vector3.Angle(s.Dir3, x), 0.01f, "lies along the rotated X");
            Assert.AreEqual(0.9f, s.Height, Eps);
            AssertOnFrameAxis(s.Dir1, x, Vector3.up, z);
        }

        private static void AssertOnFrameAxis(Vector3 d, Vector3 x, Vector3 y, Vector3 z)
        {
            float best = Mathf.Max(Mathf.Abs(Vector3.Dot(d, x)),
                         Mathf.Max(Mathf.Abs(Vector3.Dot(d, y)), Mathf.Abs(Vector3.Dot(d, z))));
            Assert.AreEqual(1f, best, 1e-4f, $"{d} is not along a frame axis");
        }

        // Tables were built legs up when the width was dragged to one side of the first
        // line: local Y came from fwd x right, whose sign follows that side.
        [Test]
        public void Rotation_KeepsLocalUpUp_WhicheverSideWidthIsDragged(
            [Values(1f, -1f)] float side, [Values(0.75f, -0.75f)] float height,
            [Values(false, true)] bool rotateAroundOrigin)
        {
            var s = new BoxBuildState
            {
                FlatBase = true, ExtraStage = true, RotateAroundOrigin = rotateAroundOrigin,
            };
            s.Begin(Vector3.zero);
            s.UpdatePoint(new Vector3(0f, 0f, 1f)); s.Confirm();          // length along +Z
            s.UpdatePoint(new Vector3(0.5f * side, 0f, 1f));               // width to one side
            Vector3 up = s.Rotation * Vector3.up;
            Assert.Greater(up.y, 0.99f, "the preview must not flip while the width is dragged");

            s.Confirm();
            s.SetHeight(height);
            Vector3 center = s.Center;

            up = s.Rotation * Vector3.up;
            Assert.Greater(up.y, 0.99f, "local Y (the table top's side) must point up");
            Assert.AreEqual(height * 0.5f, center.y, Eps);

            // Righting the rotation must not move the box: every corner of the placed,
            // rotated unit box is a corner of the box that was drawn.
            var q = s.Rotation;
            Vector3 size = s.Size;
            for (int i = 0; i < 8; i++)
            {
                var local = new Vector3(((i & 1) - 0.5f) * size.x, (((i >> 1) & 1) - 0.5f) * size.y,
                                        (((i >> 2) & 1) - 0.5f) * size.z);
                Vector3 corner = center + q * local;

                float best = float.MaxValue;
                for (int j = 0; j < 8; j++)
                {
                    Vector3 drawn = s.Origin + s.Dir1 * (s.Length * (j & 1))
                                  + s.Dir2 * (s.Width * ((j >> 1) & 1))
                                  + s.Dir3 * (s.Height * ((j >> 2) & 1));
                    best = Mathf.Min(best, (drawn - corner).magnitude);
                }
                Assert.Less(best, 1e-3f, $"corner {i} is off the drawn box");
            }
        }

        [Test]
        public void ExtraStage_AddsAFourthConfirm()
        {
            var s = new BoxBuildState { FlatBase = true, ExtraStage = true };
            s.Begin(Vector3.zero);
            s.UpdatePoint(new Vector3(1f, 0f, 0f)); s.Confirm();
            s.UpdatePoint(new Vector3(1f, 0f, 0.5f)); s.Confirm();
            s.SetHeight(0.75f);

            Assert.IsFalse(s.Confirm(), "Height must not finish when an Extra stage is on");
            Assert.AreEqual(BoxStage.Extra, s.Stage);

            s.SetExtra(0.12f);
            Assert.AreEqual(0.12f, s.Extra, Eps);
            Assert.IsTrue(s.Confirm());
        }

        [Test]
        public void Begin_ResetsExtra()
        {
            var s = new BoxBuildState { ExtraStage = true };
            s.Begin(Vector3.zero);
            s.UpdatePoint(Vector3.right); s.Confirm();
            s.UpdatePoint(new Vector3(1f, 0f, 1f)); s.Confirm();
            s.Confirm();
            s.SetExtra(0.3f);

            s.Begin(Vector3.zero);
            Assert.AreEqual(0f, s.Extra, "a new table must not inherit the last one's legs");
        }

        // --- ShapeMeshBuilder ----------------------------------------------------------

        private static readonly Bounds Unit = new Bounds(Vector3.zero, Vector3.one);

        [TestCase(BlockShape.PedestalTable, 0f)]
        [TestCase(BlockShape.PedestalTable, 0.15f)]
        [TestCase(BlockShape.FourLegTable, 0f)]
        [TestCase(BlockShape.FourLegTable, 0.1f)]
        [TestCase(BlockShape.Cylinder, 0f)]
        public void Mesh_FillsItsBox_AndFacesOutward(BlockShape shape, float param)
        {
            var mesh = new Mesh();
            try
            {
                ShapeMeshBuilder.Build(mesh, shape, Unit, new Vector3(1.2f, 0.75f, 0.8f), param);

                Assert.Less((mesh.bounds.min - Unit.min).magnitude, Eps, "must fill the box");
                Assert.Less((mesh.bounds.max - Unit.max).magnitude, Eps, "must fill the box");

                var v = mesh.vertices; var n = mesh.normals; var t = mesh.triangles;
                Assert.AreEqual(v.Length, n.Length);
                Assert.AreEqual(v.Length, mesh.uv.Length);
                for (int i = 0; i < t.Length; i += 3)
                {
                    Vector3 face = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                    Assert.GreaterOrEqual(Vector3.Dot(face, n[t[i]]), 0f, $"triangle {i / 3} is inside-out");
                }
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // --- Collider follows the shape ---------------------------------------------
        // Built in a preview scene so the open game scene is never touched; rays go
        // through that scene's own physics.

        private static GameObject MakePlaced(Scene scene, Vector3 scale)
        {
            // The buildable prefab's layout: BoxCollider on the root, mesh on a child "Cube".
            var root = new GameObject("placed");
            SceneManager.MoveGameObjectToScene(root, scene);
            root.AddComponent<BoxCollider>();
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            cube.name = "Cube";
            SceneManager.MoveGameObjectToScene(cube, scene);
            cube.transform.SetParent(root.transform, false);
            root.transform.localScale = scale;
            return root;
        }

        private static bool Ray(Scene scene, Vector3 from, Vector3 to, out RaycastHit hit) =>
            scene.GetPhysicsScene().Raycast(from, (to - from).normalized, out hit, 100f);

        [Test]
        public void PlacedFourLegTable_RaysPassBetweenLegs_AndHitTopAndLegs()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                // 1.0 wide, 0.8 high, 1.2 long; legs 0.1 in from the edges.
                var go = MakePlaced(scene, new Vector3(1f, 0.8f, 1.2f));
                ShapeMesh.Make(go, BlockShape.FourLegTable, 0.1f, collider: true);

                Assert.IsFalse(go.GetComponent<BoxCollider>().enabled, "the bounding box must stand down");

                // Under the top, straight through the middle: only air between the legs.
                Assert.IsFalse(Ray(scene, new Vector3(-5f, -0.1f, 0f), new Vector3(5f, -0.1f, 0f), out _),
                               "a ray between the legs must not hit an invisible box");

                // Down onto the top: lands on the top face, not inside.
                Assert.IsTrue(Ray(scene, new Vector3(0f, 5f, 0f), Vector3.zero, out var top));
                Assert.AreEqual(0.4f, top.point.y, 1e-3f);

                // Along a row of legs: hits the first leg.
                float leg = ShapeMeshBuilder.LegSizeFor(1f, 1.2f);
                float z = 0.6f - 0.1f - leg * 0.5f;
                Assert.IsTrue(Ray(scene, new Vector3(-5f, -0.1f, z), new Vector3(5f, -0.1f, z), out var hitLeg));
                Assert.AreEqual(-0.5f + 0.1f, hitLeg.point.x, 1e-3f, "first leg's outer face");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void PlacedCylinder_HitsTheRoundSide_NotTheBoxCorner()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var go = MakePlaced(scene, Vector3.one);
                ShapeMesh.Make(go, BlockShape.Cylinder, 0f, collider: true);

                // Diagonally at the axis: a box would stop the ray at its corner (0.707 out).
                Assert.IsTrue(Ray(scene, new Vector3(3f, 0f, 3f), Vector3.zero, out var hit));
                float r = new Vector2(hit.point.x, hit.point.z).magnitude;
                Assert.AreEqual(0.5f, r, 0.01f, "the ray must stop on the round side");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void Preview_GetsNoCollider()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var go = MakePlaced(scene, Vector3.one);
                go.GetComponent<BoxCollider>().enabled = false;   // as the builders' preview
                ShapeMesh.Make(go, BlockShape.Cylinder, 0f);
                Assert.IsNull(go.GetComponentInChildren<MeshCollider>(),
                              "the preview must never be hit by the ray placing it");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // --- Outline data in the mesh ------------------------------------------------

        [Test]
        public void Mesh_EveryVertexCarriesItsPartsBox_ForTheOutline()
        {
            var mesh = new Mesh();
            try
            {
                ShapeMeshBuilder.Build(mesh, BlockShape.FourLegTable, Unit, new Vector3(1f, 0.8f, 1.2f), 0.1f);
                var lo = new System.Collections.Generic.List<Vector4>();
                var hi = new System.Collections.Generic.List<Vector4>();
                mesh.GetUVs(1, lo); mesh.GetUVs(2, hi);
                Assert.AreEqual(mesh.vertexCount, lo.Count);
                Assert.AreEqual(mesh.vertexCount, hi.Count);

                var parts = new System.Collections.Generic.HashSet<Vector4>();
                for (int i = 0; i < lo.Count; i++)
                {
                    Assert.AreEqual(ShapeMeshBuilder.PartMarker, lo[i].w, "UV1.w marks: use this vertex's box");
                    parts.Add(lo[i]);
                }
                Assert.AreEqual(5, parts.Count, "top + four legs, each with its own box");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void Mesh_CylinderSide_AsksForASilhouette_AndHasNoStraightEdges()
        {
            var mesh = new Mesh();
            try
            {
                ShapeMeshBuilder.Build(mesh, BlockShape.Cylinder, Unit, Vector3.one, 0f);
                var lo = new System.Collections.Generic.List<Vector4>();
                var hi = new System.Collections.Generic.List<Vector4>();
                mesh.GetUVs(1, lo); mesh.GetUVs(2, hi);
                var n = mesh.normals;

                bool anySide = false;
                for (int i = 0; i < n.Length; i++)
                {
                    Assert.Greater(hi[i].x, 100f, "a circle has no straight edge along x");
                    Assert.Greater(hi[i].z, 100f, "nor along z");
                    bool side = Mathf.Abs(n[i].y) < 0.5f;
                    Assert.AreEqual(side ? ShapeMeshBuilder.PartMarker : 0f, hi[i].w, "silhouette on the side only");
                    anySide |= side;
                }
                Assert.IsTrue(anySide);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // --- Selection outline materials -----------------------------------------------

        [Test]
        public void Outline_FilmMaterial_GetsSharedEdgedCopyPerState()
        {
            var film = new Material(Shader.Find("VRMP/PassthroughWindowDecor"));
            try
            {
                var hovered = VRMP.Modes.SelectionOutline.For(film, VRMP.Modes.Selectable.HighlightState.Hovered);
                var selected = VRMP.Modes.SelectionOutline.For(film, VRMP.Modes.Selectable.HighlightState.Selected);

                Assert.AreEqual(OutlineSettings.ShaderName, hovered.shader.name);
                Assert.AreSame(hovered, VRMP.Modes.SelectionOutline.For(film, VRMP.Modes.Selectable.HighlightState.Hovered),
                               "one shared copy per state, not one per call");
                Assert.AreNotSame(hovered, selected);

                var want = OutlineSettings.Instance.Hovered.Color;
                var got = hovered.GetColor("_EdgeColor");
                Assert.AreEqual(want.r, got.r, 0.01f);
                Assert.AreEqual(want.g, got.g, 0.01f);
                Assert.AreEqual(want.b, got.b, 0.01f);
                Assert.AreEqual(1f, got.a, "alpha 1 switches the shader to the state colour");
            }
            finally { Object.DestroyImmediate(film); }
        }

        [Test]
        public void Outline_OtherShaders_AreLeftAlone()
        {
            var lit = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            try
            {
                Assert.AreSame(lit, VRMP.Modes.SelectionOutline.For(lit, VRMP.Modes.Selectable.HighlightState.Selected));
            }
            finally { Object.DestroyImmediate(lit); }
        }

        [Test]
        public void Rules_PedestalDiameter_DefaultsAndClamps()
        {
            Assert.AreEqual(0.2f * 0.6f, ShapeMeshBuilder.PedestalDiameter(0f, 1f, 0.6f), Eps);
            Assert.AreEqual(0.6f, ShapeMeshBuilder.PedestalDiameter(5f, 1f, 0.6f), Eps, "never wider than the top");
            Assert.AreEqual(ShapeMeshBuilder.MinLegDiameter,
                            ShapeMeshBuilder.PedestalDiameter(0.001f, 1f, 0.6f), Eps);
        }

        [Test]
        public void Rules_LegInset_NeverCrossesTheCentre()
        {
            float max = 0.6f * 0.5f - ShapeMeshBuilder.LegSizeFor(1f, 0.6f);
            Assert.AreEqual(max, ShapeMeshBuilder.LegInset(10f, 1f, 0.6f), Eps);
            Assert.AreEqual(0f, ShapeMeshBuilder.LegInset(-1f, 1f, 0.6f), Eps);
        }
    }
}
