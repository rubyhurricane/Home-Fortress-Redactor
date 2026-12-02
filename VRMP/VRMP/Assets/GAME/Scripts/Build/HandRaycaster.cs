// HandRaycaster.cs
// Casts a forward ray from each hand (controller), places a visual marker at the hit
// point, and draws the visible ray from the hand to it. Foundation for the custom
// room-building system.
//
// Put this on a GameObject in the scene (e.g. an empty "HandRaycaster").
// Assign the two marker transforms (the visual indicators) in the inspector.
//
// Hand poses come from XRRigReference.Instance.
//
// THE VISIBLE RAY IS OURS, NOT XRI'S
// The controllers carry XRI's XRRayInteractor + XRInteractorLineVisual. That line knew
// nothing about this game: it ended wherever XRI's own raycast stopped (straight through
// walls and the build cursor), and since the game never gives XRI a valid target it was
// permanently in its magenta "invalid" colour. Its LineRenderer used the built-in
// Default-Line material, which knows nothing of URP's depth or sorting either.
// So this component switches that visual off at runtime (the interactor itself is left
// alone) and draws the ray from the same answer as the cursor:
//   - far-holding an object -> an arc that bends to the grabbed point (HandHoldTarget)
//   - pointing at the menu  -> straight, ending on the panel (HandUI)
//   - a build tool is armed -> straight, ending at the tool's point (HandCursorTarget)
//   - plain pointing        -> straight, ending at our own hit, or fading out on a miss
// The material (VRMP/HandRay) is depth-tested and sorted before the menus, so walls and
// panels both cover it. See that shader's header for why each.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using VRMP.DebugTools;
using VRMP.Net;

namespace VRMP.Build
{
    public class HandRaycaster : MonoBehaviour
    {
        [Header("Visual markers (where each ray hits)")]
        [SerializeField] private Transform _leftMarker;
        [SerializeField] private Transform _rightMarker;

        [Header("Ray line (optional)")]
        [Tooltip("Line drawn from the hand to the cursor. Leave empty and one is created at " +
                 "runtime. Either way it is restyled with the VRMP/HandRay material. " +
                 "Driven from the SAME result as the marker, so the two cannot disagree.")]
        [SerializeField] private LineRenderer _leftLine;
        [SerializeField] private LineRenderer _rightLine;

        [Tooltip("How far the line reaches when the ray hits nothing, in metres.")]
        [SerializeField] private float _missLineLength = 5f;

        [Header("Raycast")]
        [Tooltip("Only colliders on these layers are hit.")]
        [SerializeField] private LayerMask _layerMask = ~0;
        [Tooltip("Max ray distance in meters.")]
        [SerializeField] private float _maxDistance = 20f;
        [Tooltip("Align the marker to the surface normal at the hit point.")]
        [SerializeField] private bool _alignToNormal = true;

        // Look of the ray. Constants rather than serialized fields: a field added after the
        // prefab was saved deserializes as zero, not as the initializer below — a zero-width
        // or fully clear ray that looks exactly like a missing one.
        private const string ShaderResource = "HandRay";        // Resources/HandRay.shader
        private const string ShaderName = "VRMP/HandRay";
        private const float LineWidth = 0.005f;
        // Palette white #F9F9F9, half see-through.
        private static readonly Color LineColor = new(0.976f, 0.976f, 0.976f, 0.55f);
        // In the world the ray is drawn before the menus (0), so a panel covers it — same
        // slot as the floor wire. Pointing AT a menu it is drawn after them instead: UI
        // writes no depth, so under the panel the last stretch of the ray (and where it
        // lands) would be painted over and the player could not see what they aim at. It
        // ends on the panel, so on top it never appears to pass through.
        private const int WorldSortingOrder = -1;
        private const int MenuSortingOrder = 1;

        // The dot where the ray meets a menu: diameter in metres, and a near-opaque white
        // so it reads against a pale panel.
        private const float DotSize = 0.012f;
        private static readonly Color DotColor = new(0.976f, 0.976f, 0.976f, 0.9f);

        // The far-grab arc: a quadratic Bezier that leaves the hand along its forward ray
        // and lands on the held point. The control point sits this fraction of the
        // hand-to-object distance out along the ray — pointing straight at the object
        // gives a straight line, turning the wrist away bows it.
        private const float ArcBend = 0.5f;
        private const int ArcSegments = 24;

        private enum Shape { Hidden, Straight, Arc }

        // What to draw this frame, decided in LateUpdate and drawn just before render.
        private struct RayPlan
        {
            public Shape Shape;
            public Vector3 End;
            public bool FadeTail;   // a miss: the line dies out rather than ending on nothing
            public bool OnUI;       // ends on a menu panel: drawn over it, with a dot
        }

        private RayPlan _leftPlan, _rightPlan;

        // Always created at runtime: nothing in the scene stands in for them.
        private LineRenderer _leftDot, _rightDot;

        private static Material _sharedMaterial, _dotMaterial;
        private static bool _materialFailed;
        private static Gradient _solidGradient, _fadeGradient;

        private readonly Vector3[] _points = new Vector3[ArcSegments + 1];
        private readonly Dictionary<LineRenderer, bool> _lineFade = new();
        private readonly List<LineRenderer> _ownedLines = new();

        private readonly List<XRInteractorLineVisual> _xriLines = new();
        private float _nextXriScan;

        private void OnEnable()
        {
            // The hands are tracked again just before rendering, after LateUpdate. A line
            // whose start was set in LateUpdate trails the controller on every fast swing,
            // so the points are written here instead — the same hook XRI's line uses.
            Application.onBeforeRender += OnBeforeRender;
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= OnBeforeRender;
            Show(_leftLine, false);
            Show(_rightLine, false);
            Show(_leftDot, false);
            Show(_rightDot, false);
        }

        private void OnDestroy()
        {
            foreach (var l in _ownedLines)
                if (l != null) Destroy(l.gameObject);
        }

        // LateUpdate, not Update: build tools publish HandCursorTarget and GrabHand moves
        // the held object during Update, so reading them here gets this frame's answer
        // rather than chasing the previous one.
        private void LateUpdate()
        {
            SuppressXriLines();
            EnsureLines();

            _leftPlan = UpdateRay(_leftMarker, HandSide.Left);
            _rightPlan = UpdateRay(_rightMarker, HandSide.Right);
        }

        private RayPlan UpdateRay(Transform marker, HandSide side)
        {
            // Holding something out at a distance: the ray stays attached to it and bends
            // as the wrist turns. Checked first — the holding hand reports itself as
            // touching (HandReach), which would otherwise hide its ray altogether. No
            // cursor: the object itself is the target.
            if (HandHoldTarget.TryGet(side, out Vector3 held))
            {
                Show(marker, false);
                return new RayPlan { Shape = Shape.Arc, End = held };
            }

            // A hand whose ray is muted shows no dot at all, whatever the tool says: a
            // live-looking cursor behind a menu panel — or behind the box under your
            // fingers — promises something the trigger will not deliver.
            var reason = HandRay.BlockReason(side);
            if (reason != RayBlockReason.None)
            {
                Show(marker, false);

                // Pointing at the menu still deserves a ray — that is how a button is
                // aimed at — but one that ends on the panel, not behind it.
                if (reason == RayBlockReason.MenuUI && HandUI.TryGetPoint(side, out Vector3 ui))
                    return new RayPlan { Shape = Shape.Straight, End = ui, OnUI = true };

                return new RayPlan { Shape = Shape.Hidden };
            }

            // An active build tool owns the answer. Its point comes from the tool's own
            // mask and rules (floor-only for walls and columns, a fixed distance for the
            // plain box), so drawing our own probe instead is what put the red dot metres
            // past the build cursor and made aiming a guess.
            if (HandCursorTarget.TryGet(side, out Vector3 toolPoint))
            {
                Show(marker, true);
                if (marker != null)
                {
                    marker.position = toolPoint;

                    // No surface normal to align to — the tool's point is a position, not
                    // a hit. Keep the marker upright rather than leaving last frame's
                    // rotation.
                    if (_alignToNormal) marker.rotation = Quaternion.identity;
                }

                return new RayPlan { Shape = Shape.Straight, End = toolPoint };
            }

            // Nothing building: plain pointing, so our own cast is the right answer.
            var r = HandRay.Cast(side, _layerMask, _maxDistance);
            if (!r.Usable)
            {
                Show(marker, false);

                // No hit, but the hand is still free to point — show where it is aiming
                // rather than blinking the line out. The end is recomputed from the hand
                // at draw time; only the length matters here.
                return new RayPlan { Shape = Shape.Straight, FadeTail = true };
            }

            Show(marker, true);
            if (marker != null)
            {
                marker.position = r.Hit.point;
                if (_alignToNormal)
                    marker.rotation = Quaternion.LookRotation(r.Hit.normal);
            }

            return new RayPlan { Shape = Shape.Straight, End = r.Hit.point };
        }

        private void OnBeforeRender()
        {
            DrawLine(_leftLine, HandSide.Left, _leftPlan);
            DrawLine(_rightLine, HandSide.Right, _rightPlan);
            DrawDot(_leftDot, _leftPlan);
            DrawDot(_rightDot, _rightPlan);
        }

        // A camera-facing square segment across the hit point, which the dot material
        // rounds off. Faces the head, so it stays a circle from any angle to the panel.
        private void DrawDot(LineRenderer dot, RayPlan plan)
        {
            if (dot == null) return;

            var rig = XRRigReference.Instance;
            Transform head = rig != null && rig.Head != null ? rig.Head
                           : Camera.main != null ? Camera.main.transform : null;

            if (!plan.OnUI || plan.Shape == Shape.Hidden || head == null)
            {
                Show(dot, false);
                return;
            }

            Vector3 half = head.right * (DotSize * 0.5f);
            dot.SetPosition(0, plan.End - half);
            dot.SetPosition(1, plan.End + half);
            Show(dot, true);
        }

        // The line always ends exactly where the cursor is, because both are given the
        // same point. That is the whole fix: the two used to be independent, and the
        // LineRenderers in the scene were not driven at all — they sat at their authored
        // world-space points (origin -> 1 m along world Z) while the cursor tracked the
        // real hit, so the "ray" pointed nowhere near the dot.
        private void DrawLine(LineRenderer line, HandSide side, RayPlan plan)
        {
            if (line == null) return;

            var hand = HandRay.Transform(side);
            if (hand == null || plan.Shape == Shape.Hidden) { Show(line, false); return; }

            Vector3 start = hand.position;
            Vector3 end = plan.FadeTail ? start + hand.forward * _missLineLength : plan.End;

            int count;
            if (plan.Shape == Shape.Arc)
            {
                // Quadratic Bezier: start -> (start + forward * bend) -> end.
                Vector3 control = start + hand.forward * ((end - start).magnitude * ArcBend);
                for (int i = 0; i <= ArcSegments; i++)
                {
                    float t = i / (float)ArcSegments;
                    float u = 1f - t;
                    _points[i] = u * u * start + 2f * u * t * control + t * t * end;
                }
                count = ArcSegments + 1;
            }
            else
            {
                _points[0] = start;
                _points[1] = end;
                count = 2;
            }

            Show(line, true);
            SetFade(line, plan.FadeTail);

            int order = plan.OnUI ? MenuSortingOrder : WorldSortingOrder;
            if (line.sortingOrder != order) line.sortingOrder = order;

            // World space: the points are world positions, and a parented line would
            // otherwise re-apply the controller's transform to them.
            line.useWorldSpace = true;
            if (line.positionCount != count) line.positionCount = count;
            for (int i = 0; i < count; i++) line.SetPosition(i, _points[i]);
        }

        // --- Setup ---------------------------------------------------------------

        /// <summary>
        /// Create any line the inspector left empty, and give every line the ray's look.
        /// Runs each frame but does real work only once per line.
        /// </summary>
        private void EnsureLines()
        {
            if (_leftLine == null) _leftLine = CreateLine("Hand Ray (Left)");
            if (_rightLine == null) _rightLine = CreateLine("Hand Ray (Right)");

            // An inspector-assigned line gets the same look; _lineFade doubles as the
            // "already styled" set.
            StyleOnce(_leftLine);
            StyleOnce(_rightLine);

            if (_leftDot == null) _leftDot = CreateDot("Hand Ray Dot (Left)");
            if (_rightDot == null) _rightDot = CreateDot("Hand Ray Dot (Right)");
        }

        private LineRenderer CreateDot(string name)
        {
            var mat = GetDotMaterial();
            if (mat == null) return null;

            var line = CreateLine(name);
            if (line == null) return null;

            Style(line, mat);
            line.widthMultiplier = DotSize;
            line.positionCount = 2;
            line.sortingOrder = MenuSortingOrder;
            return line;
        }

        private void StyleOnce(LineRenderer line)
        {
            if (line == null || _lineFade.ContainsKey(line)) return;
            var mat = GetSharedMaterial();
            if (mat != null) Style(line, mat);
        }

        private LineRenderer CreateLine(string name)
        {
            var mat = GetSharedMaterial();
            if (mat == null) return null;

            // A root object, not a child of this one: the line is in world space either
            // way, and a parent under the world pivot would drag it through the dollhouse
            // view's scaling for nothing.
            var go = new GameObject(name);
            var line = go.AddComponent<LineRenderer>();
            line.enabled = false;
            _ownedLines.Add(line);
            Style(line, mat);
            return line;
        }

        private void Style(LineRenderer line, Material mat)
        {
            line.sharedMaterial = mat;
            line.widthMultiplier = LineWidth;
            line.widthCurve = AnimationCurve.Constant(0f, 1f, 1f);
            line.numCapVertices = 0;
            line.numCornerVertices = 0;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;
            line.sortingOrder = WorldSortingOrder;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.lightProbeUsage = LightProbeUsage.Off;
            line.reflectionProbeUsage = ReflectionProbeUsage.Off;
            line.allowOcclusionWhenDynamic = false;
            line.useWorldSpace = true;

            line.colorGradient = SolidGradient;
            _lineFade[line] = false;
        }

        private void SetFade(LineRenderer line, bool fade)
        {
            if (_lineFade.TryGetValue(line, out bool current) && current == fade) return;
            line.colorGradient = fade ? FadeGradient : SolidGradient;
            _lineFade[line] = fade;
        }

        // White vertex colour: the tint lives in the material, whose colour Unity converts
        // to linear correctly. Only alpha varies along the line.
        private static Gradient SolidGradient => _solidGradient ??= MakeGradient(1f);
        private static Gradient FadeGradient => _fadeGradient ??= MakeGradient(0f);

        private static Gradient MakeGradient(float endAlpha)
        {
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(1f, 0.6f),
                    new GradientAlphaKey(endAlpha, 1f),
                });
            return g;
        }

        private static Material GetSharedMaterial()
        {
            if (_sharedMaterial != null) return _sharedMaterial;
            if (_materialFailed) return null;

            var sh = Resources.Load<Shader>(ShaderResource);
            if (sh == null) sh = Shader.Find(ShaderName);
            if (sh == null)
            {
                // Loud, once: a ray that silently fails to appear looks exactly like a
                // ray that is switched off.
                _materialFailed = true;
                Debug.LogError($"[HandRaycaster] Shader '{ShaderName}' not found " +
                               $"(expected at a Resources/{ShaderResource}.shader). " +
                               "The hand ray will not be drawn.");
                return null;
            }

            _sharedMaterial = new Material(sh) { name = "HandRay (runtime)" };
            _sharedMaterial.hideFlags = HideFlags.HideAndDontSave;
            _sharedMaterial.SetColor("_Color", LineColor);
            return _sharedMaterial;
        }

        private static Material GetDotMaterial()
        {
            if (_dotMaterial != null) return _dotMaterial;

            var line = GetSharedMaterial();
            if (line == null) return null;

            _dotMaterial = new Material(line) { name = "HandRay Dot (runtime)" };
            _dotMaterial.hideFlags = HideFlags.HideAndDontSave;
            _dotMaterial.SetColor("_Color", DotColor);
            _dotMaterial.SetFloat("_Dot", 1f);
            return _dotMaterial;
        }

        /// <summary>
        /// Keep XRI's own line visual off. It is on the rig, which can arrive after this
        /// object, so it is looked for (cheaply, once a second) until found, and looked
        /// for again if the rig is ever replaced.
        /// </summary>
        private void SuppressXriLines()
        {
            for (int i = _xriLines.Count - 1; i >= 0; i--)
            {
                var v = _xriLines[i];
                if (v == null) { _xriLines.RemoveAt(i); continue; }

                // Its OnDisable also switches its LineRenderer off.
                if (v.enabled) v.enabled = false;
            }

            if (_xriLines.Count > 0 || Time.unscaledTime < _nextXriScan) return;
            _nextXriScan = Time.unscaledTime + 1f;

            // FindObjectsByType is deliberate: XRI components are not GameContext
            // services, and this runs only until they are found.
            foreach (var v in FindObjectsByType<XRInteractorLineVisual>(FindObjectsSortMode.None))
            {
                v.enabled = false;
                _xriLines.Add(v);
            }
        }

        private static void Show(Transform t, bool visible)
        {
            if (t != null && t.gameObject.activeSelf != visible)
                t.gameObject.SetActive(visible);
        }

        private static void Show(LineRenderer l, bool visible)
        {
            if (l != null && l.enabled != visible) l.enabled = visible;
        }

    }
}
