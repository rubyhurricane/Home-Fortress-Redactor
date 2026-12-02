// WallHeightSnapMarker.cs
// Shows WHERE a wall's height has latched on while the stick raises or lowers it: an orange
// bead on the joint, at the shared top height, with a short level line running out along
// each of the two walls — a spirit level laid on the tops. Purely visual.
//
//   - It appears the moment a neighbour's top is taken, and follows while it is held.
//   - It lingers Linger seconds after the stick stops, then fades out over FadeTime.
//   - It starts fading at once when the wall lets go of the neighbour (stick pulled away).
//   - It is gone immediately when the wall is no longer the selected one (or the mode left
//     Main): a marker for something that is not selected is just noise.
//
// Built from code and owned by the thing that drives it (SelectionManipulator), which calls
// Show/Release from the stick and Tick every frame. Nothing here reads input or touches the
// walls. Objects are root objects in world space, like the ORTHO axis guide, with no
// colliders — a hand ray must pass straight through.
//
// One material for bead and lines (VRMP/WallSnapMarker, in Resources so a player build
// keeps it), so they fade as one; palette colour #D84213, the same as the pinned bead.

using UnityEngine;
using UnityEngine.Rendering;

namespace VRMP.Build.Parallelepiped
{
    public sealed class WallHeightSnapMarker
    {
        private const string ShaderResource = "WallSnapMarker";
        private const string ShaderName = "VRMP/WallSnapMarker";

        /// <summary>Seconds the marker stays after it was last shown.</summary>
        public const float Linger = 1.2f;

        /// <summary>Seconds the fade-out takes.</summary>
        public const float FadeTime = 0.35f;

        private const float BeadDiameter = 0.06f;
        private const float LineWidth = 0.012f;
        private const float MaxArm = 0.5f;     // longest level line, metres
        private const float MinArm = 0.08f;
        private const int SortingOrder = -1;   // under the menus (0), like the ORTHO guide

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly Color Orange = new Color(0.847f, 0.259f, 0.075f, 1f);

        private GameObject _root;
        private Transform _bead;
        private LineRenderer _line;
        private Material _material;
        private Mesh _mesh;
        private bool _failed;

        // Opaque at the bead, clear at both tips; only the bead's position along the line moves.
        private readonly Gradient _gradient = new();
        private readonly GradientColorKey[] _colorKeys =
            { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) };
        private readonly GradientAlphaKey[] _alphaKeys =
            { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.5f), new GradientAlphaKey(0f, 1f) };
        private float _gradientMid = -1f;

        private Transform _owner;      // the wall the marker belongs to
        private float _clock;          // advances in Tick only while visible
        private float _hideAt;         // clock value the fade starts at
        private float _pulse;          // 1 on capture, decays; swells the bead

        /// <summary>True while anything is drawn.</summary>
        public bool Visible => _root != null && _root.activeSelf;

        /// <summary>Current opacity, 0..1 (for tests).</summary>
        public float Alpha { get; private set; }

        /// <summary>Where the bead is, for tests.</summary>
        public Vector3 BeadPosition => _bead != null ? _bead.position : Vector3.zero;

        /// <summary>
        /// Draw (or move) the marker for <paramref name="wall"/> latched onto
        /// <paramref name="partner"/> at <paramref name="top"/>; <paramref name="wallEnd"/> is
        /// the end of <paramref name="wall"/> that the two share. <paramref name="captured"/>
        /// is true on the frame the latch is taken, to swell the bead once.
        /// </summary>
        public void Show(WallDataTag wall, WallDataTag partner, int wallEnd, float top, bool captured)
        {
            if (wall == null || partner == null || wall.Wall == null || partner.Wall == null)
            {
                Release();
                return;
            }
            if (!Ensure()) return;

            // The joint is at the wall's end, at the shared height.
            Vector3 p = wallEnd == 0 ? wall.Wall.EndA : wall.Wall.EndB;
            Vector3 wallFar = wallEnd == 0 ? wall.Wall.EndB : wall.Wall.EndA;
            p.y = top;

            // The partner may meet this joint with either of its ends (or, at a T, with the
            // middle of a through wall): its arm runs toward whichever end is farther.
            Vector3 a = partner.Wall.EndA, b = partner.Wall.EndB;
            Vector3 partnerFar = (Flat(a - p).sqrMagnitude > Flat(b - p).sqrMagnitude) ? a : b;

            Vector3 armWall = Arm(p, wallFar);
            Vector3 armPartner = Arm(p, partnerFar);
            float lw = armWall.magnitude, lp = armPartner.magnitude;

            _line.positionCount = 3;
            _line.SetPosition(0, p + armWall);
            _line.SetPosition(1, p);
            _line.SetPosition(2, p + armPartner);

            // Opaque at the bead, clear at the tips. The gradient runs by fraction of the
            // whole line, so the bead's place in it depends on the two arm lengths.
            float mid = (lw + lp) > 1e-5f ? lw / (lw + lp) : 0.5f;
            mid = Mathf.Clamp(mid, 0.05f, 0.95f);
            if (Mathf.Abs(mid - _gradientMid) > 0.005f)   // no allocation on a steady frame
            {
                _gradientMid = mid;
                _alphaKeys[1].time = mid;
                _gradient.SetKeys(_colorKeys, _alphaKeys);
                _line.colorGradient = _gradient;
            }

            _bead.position = p;

            if (captured) _pulse = 1f;

            _owner = wall.transform;
            _hideAt = _clock + Linger;
            if (!_root.activeSelf) { _root.SetActive(true); Alpha = 1f; Apply(); }
        }

        /// <summary>The wall let go: start fading now instead of after the linger.</summary>
        public void Release()
        {
            if (Visible && _hideAt > _clock) _hideAt = _clock;
        }

        /// <summary>
        /// Advance the fade. <paramref name="selected"/> is the wall the player has selected
        /// right now (null if none, or if marking should be off); the marker is hidden at once
        /// when it is not the one it was shown for.
        /// </summary>
        public void Tick(float dt, Transform selected)
        {
            if (!Visible) return;

            if (_owner == null || !_owner.gameObject.activeInHierarchy || _owner != selected)
            {
                Hide();
                return;
            }

            _clock += dt;

            float over = _clock - _hideAt;
            Alpha = over <= 0f ? 1f : Mathf.Clamp01(1f - over / FadeTime);
            if (Alpha <= 0f) { Hide(); return; }

            _pulse = Mathf.MoveTowards(_pulse, 0f, dt * 5f);
            Apply();
        }

        /// <summary>Hide immediately.</summary>
        public void Hide()
        {
            if (_root != null) _root.SetActive(false);
            _owner = null;
            Alpha = 0f;
            _pulse = 0f;
        }

        /// <summary>Destroy everything it created.</summary>
        public void Dispose()
        {
            Kill(_root);
            Kill(_material);
            Kill(_mesh);
            _root = null; _bead = null; _line = null; _material = null; _mesh = null;
            _owner = null;
            _gradientMid = -1f;   // the next line starts from a default gradient
        }

        private void Apply()
        {
            var c = Orange;
            c.a = Alpha;
            _material.SetColor(ColorId, c);
            _bead.localScale = Vector3.one * (BeadDiameter * (1f + 0.6f * _pulse));
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        // The level line from p toward `far`, level, shortened to a comfortable arm.
        private static Vector3 Arm(Vector3 p, Vector3 far)
        {
            Vector3 d = Flat(far - p);
            float len = d.magnitude;
            if (len < 1e-4f) return Vector3.zero;
            float arm = Mathf.Clamp(len * 0.6f, Mathf.Min(MinArm, len), MaxArm);
            return d / len * arm;
        }

        private bool Ensure()
        {
            if (_failed) return false;
            if (_root != null) return true;

            var sh = Resources.Load<Shader>(ShaderResource);
            if (sh == null) sh = Shader.Find(ShaderName);
            if (sh == null)
            {
                _failed = true;
                Debug.LogError($"[WallHeightSnapMarker] Shader '{ShaderName}' not found " +
                               $"(expected at a Resources/{ShaderResource}.shader). " +
                               "The height-snap marker will not be drawn.");
                return false;
            }

            _material = new Material(sh) { name = "WallSnapMarker (runtime)", hideFlags = HideFlags.HideAndDontSave };
            _mesh = BuildSphere(10, 6);

            _root = new GameObject("Wall height snap marker") { hideFlags = HideFlags.DontSave };

            var beadGo = new GameObject("Bead") { hideFlags = HideFlags.DontSave };
            beadGo.transform.SetParent(_root.transform, false);
            beadGo.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var mr = beadGo.AddComponent<MeshRenderer>();
            Setup(mr);
            mr.sharedMaterial = _material;
            _bead = beadGo.transform;

            var lineGo = new GameObject("Level") { hideFlags = HideFlags.DontSave };
            lineGo.transform.SetParent(_root.transform, false);
            _line = lineGo.AddComponent<LineRenderer>();
            _line.positionCount = 3;
            _line.sharedMaterial = _material;
            _line.widthMultiplier = LineWidth;
            _line.widthCurve = AnimationCurve.Constant(0f, 1f, 1f);
            _line.numCapVertices = 2;
            _line.numCornerVertices = 2;
            _line.alignment = LineAlignment.View;
            _line.textureMode = LineTextureMode.Stretch;
            _line.useWorldSpace = true;
            _line.sortingOrder = SortingOrder;
            _line.shadowCastingMode = ShadowCastingMode.Off;
            _line.receiveShadows = false;
            _line.lightProbeUsage = LightProbeUsage.Off;
            _line.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _line.allowOcclusionWhenDynamic = false;

            _root.SetActive(false);
            return true;
        }

        private static void Setup(Renderer r)
        {
            r.sortingOrder = SortingOrder;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            r.allowOcclusionWhenDynamic = false;
        }

        // A small UV sphere of radius 0.5, white vertex colours (the shader multiplies by
        // them). Built here instead of copied from the primitive: a built-in mesh is not
        // guaranteed readable in a player build, and the colour stream has to be written.
        private static Mesh BuildSphere(int segments, int rings)
        {
            int cols = segments + 1, rows = rings + 1;
            var verts = new Vector3[cols * rows];
            var colors = new Color[verts.Length];
            for (int y = 0; y < rows; y++)
            {
                float v = (float)y / rings * Mathf.PI;
                float sy = Mathf.Cos(v), r = Mathf.Sin(v);
                for (int x = 0; x < cols; x++)
                {
                    float u = (float)x / segments * Mathf.PI * 2f;
                    int i = y * cols + x;
                    verts[i] = new Vector3(Mathf.Cos(u) * r, sy, Mathf.Sin(u) * r) * 0.5f;
                    colors[i] = Color.white;
                }
            }

            var tris = new int[segments * rings * 6];
            int t = 0;
            for (int y = 0; y < rings; y++)
            for (int x = 0; x < segments; x++)
            {
                int i0 = y * cols + x, i1 = i0 + 1, i2 = i0 + cols, i3 = i2 + 1;
                tris[t++] = i0; tris[t++] = i1; tris[t++] = i2;
                tris[t++] = i1; tris[t++] = i3; tris[t++] = i2;
            }

            var m = new Mesh { name = "WallSnapMarker bead (runtime)", hideFlags = HideFlags.HideAndDontSave };
            m.vertices = verts;
            m.colors = colors;
            m.triangles = tris;
            m.RecalculateBounds();
            return m;
        }

        private static void Kill(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
        }
    }
}
