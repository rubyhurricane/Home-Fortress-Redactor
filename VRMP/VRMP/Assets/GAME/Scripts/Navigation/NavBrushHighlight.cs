// NavBrushHighlight.cs
// Publishes where the navigation brush is and how big it is, as shader globals.
//
// ⚠ WITHOUT THIS THE BRUSH RADIUS IS INVISIBLE, and that is the bug it was written for.
// NavPoints.shader and NavLinks.shader both read _VRMPNavBrushPos / _VRMPNavBrushRadius
// and brighten whatever falls inside — but nothing was writing them, so the globals sat
// at zero. The radius stick worked perfectly and changed nothing anyone could see, which
// is indistinguishable from the stick not working.
//
// GLOBALS, NOT A MATERIAL PROPERTY.
// The points and the links are two materials drawn from two instanced buffers, and both
// have to highlight the same region. A global is written once and read by both; a
// per-material property would have to be pushed to each, and the two could drift apart.
// This is the same arrangement FloorBrushHighlight uses for the floor disc.
//
// THE NAMES ARE NAMESPACED ON PURPOSE. _VRMPNavBrush* must not collide with
// _VRMPFloorBrush* (the floor sculpting disc) or _VRMPHitPos (the wall pointer
// highlight): all three can be live in the same session, and a shared name would mean
// whichever system ran last each frame won.
//
// IT SELF-SPAWNS. Nothing needs to place it in the scene — a highlight that silently
// fails to appear because an object was missing is exactly the failure this file exists
// to fix, so it must not be possible to forget it.

using UnityEngine;
using VRMP.Build;
using VRMP.Core;

namespace VRMP.Navigation
{
    [DisallowMultipleComponent]
    public class NavBrushHighlight : MonoBehaviour
    {
        [Tooltip("Seconds the highlight takes to fade in and out. Fading rather than " +
                 "popping, so leaving the mode does not leave a disc burned onto the grid " +
                 "for a frame.")]
        [Min(0f)]
        [SerializeField] private float _fadeSeconds = 0.12f;

        private static readonly int BrushPosId = Shader.PropertyToID("_VRMPNavBrushPos");
        private static readonly int BrushRadiusId = Shader.PropertyToID("_VRMPNavBrushRadius");

        [Header("Ring")]
        // THE HIGHLIGHT ALONE IS NOT ENOUGH ON AN EMPTY GRID.
        //
        // Brightening the points inside the radius shows the brush size perfectly — as
        // long as there are points to brighten. Painting from scratch there are none, so
        // adjusting the radius would still change nothing visible, which is the same
        // complaint one step further along. The ring is drawn from the brush itself and
        // does not care whether the grid is empty.
        [Tooltip("Draw an outline of the brush at the aim point. ⚠ Needed on an empty " +
                 "grid: highlighting points inside the radius shows nothing when there " +
                 "are no points yet.")]
        [SerializeField] private bool _drawRing = true;

        [SerializeField] private Color _ringColor = new(1f, 0.95f, 0.4f, 0.9f);

        [Tooltip("Segments in the ring. 48 is smooth at arm's length and costs 96 line " +
                 "vertices, which is nothing.")]
        [Range(12, 128)]
        [SerializeField] private int _ringSegments = 48;

        [Tooltip("Metres the ring is lifted above the surface so it does not z-fight " +
                 "with the floor it is drawn on.")]
        [SerializeField] private float _ringLift = 0.02f;

        private float _strength;

        // Shared with the floor brush — see Build/BrushRing.cs.
        private BrushRing _ring;

        /// <summary>
        /// Create the publisher after the scene loads.
        ///
        /// Same reasoning as FloorBrushHighlight: the globals it writes outlive any single
        /// object, and a missing publisher leaves them at zero — which looks exactly like
        /// a broken shader. Spawning it unconditionally removes that failure mode.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Spawn()
        {
            var go = new GameObject("[NavBrushHighlight]");
            go.AddComponent<NavBrushHighlight>();
            DontDestroyOnLoad(go);
        }

        private void OnDisable()
        {
            // ⚠ MANDATORY. Shader globals outlive the component that set them, so leaving
            // them would freeze the highlight on the grid permanently — a bright disc
            // sitting on the floor with nothing driving it.
            Shader.SetGlobalVector(BrushPosId, Vector4.zero);
            Shader.SetGlobalFloat(BrushRadiusId, 0f);

            _ring?.Hide();
        }

        /// <summary>
        /// Push the current brush state.
        ///
        /// LateUpdate because the controller resolves its aim point during Update, and
        /// publishing in Update would be a frame behind whichever of the two ran first.
        /// </summary>
        private void LateUpdate()
        {
            var ctrl = GameContext.Get<NavigationController>();

            // Visible only when the mode is open AND the brush is actually pointing at
            // something. Pointing at nothing should hide the disc rather than leave it
            // stuck wherever it was last valid.
            bool wanted = ctrl != null && ctrl.ModeActive && ctrl.HasBrushPoint;

            _strength = _fadeSeconds > 0f
                ? Mathf.MoveTowards(_strength, wanted ? 1f : 0f, Time.deltaTime / _fadeSeconds)
                : (wanted ? 1f : 0f);

            if (_strength <= 0f && !wanted)
            {
                Shader.SetGlobalVector(BrushPosId, Vector4.zero);
                Shader.SetGlobalFloat(BrushRadiusId, 0f);

                _ring?.Hide();
                return;
            }

            var point = ctrl != null ? ctrl.BrushWorldPoint : Vector3.zero;

            // Strength rides in w, so the shaders need one vector rather than a vector
            // and a separate float that could disagree with it.
            Shader.SetGlobalVector(BrushPosId,
                new Vector4(point.x, point.y, point.z, _strength));

            // Never exactly zero while fading: the shaders divide by this, and a zero
            // radius mid-fade would be a division by zero rather than an empty disc.
            float radius = Mathf.Max(ctrl != null ? ctrl.BrushRadius : 0f, 1e-4f);
            Shader.SetGlobalFloat(BrushRadiusId, radius);

            if (_drawRing)
            {
                _ring ??= new BrushRing(transform, "[NavBrushRing]", _ringSegments);
                _ring.Draw(point, radius, _ringColor, _strength, _ringLift);
            }
        }

        private void OnDestroy()
        {
            // Generated meshes and materials are not garbage collected.
            _ring?.Destroy();
        }
    }
}
