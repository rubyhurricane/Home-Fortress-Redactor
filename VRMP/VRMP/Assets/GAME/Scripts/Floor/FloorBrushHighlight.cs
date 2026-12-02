// FloorBrushHighlight.cs
// Publishes the floor tool's position and radius to the shader globals
// VRMPFloorBrushMask.hlsl reads, and drives the wireframe overlay on each level.
//
// GLOBALS, NOT PER-MATERIAL. Every level shares one material; writing per-material
// would either instantiate a material per storey or let the last one win. Same
// reasoning as RaycastDecorHighlight, whose structure this mirrors.
//
// A DIFFERENT SET OF GLOBALS FROM THE WALL HIGHLIGHT. RaycastDecorHighlight writes
// _VRMPHitPos every LateUpdate whatever mode the game is in; if the two shared
// names they would overwrite each other every frame. The floor uses
// _VRMPFloorBrush* exclusively, so the two systems are independent.
//
// IT SELF-SPAWNS. A missing publisher leaves every strength at zero, and the shader
// then correctly draws nothing — which is indistinguishable from a broken shader.
// The original had exactly that failure mode; spawning on load removes it.

using UnityEngine;
using VRMP.Build;
using VRMP.Core;

namespace VRMP.Floor
{
    [DisallowMultipleComponent]
    public class FloorBrushHighlight : MonoBehaviour
    {
        [Tooltip("Seconds for the disc to ramp in or out. Without a ramp the highlight " +
                 "pops on and off as the ray crosses an edge, which reads as flicker.")]
        [SerializeField] private float _fadeSeconds = 0.12f;

        [Header("Editing guides")]
        [Tooltip("Seconds for the wireframe to fade in when the floor mode opens.")]
        [SerializeField] private float _wireFadeSeconds = 0.2f;

        [Header("Ring")]
        // ⚠ THE SURFACE DISC CANNOT SHOW THE BRUSH PAST THE FLOOR'S EDGE.
        //
        // The disc is drawn by the floor's own shader, so it exists only where floor
        // exists — and past the edge is exactly where the trigger GROWS new floor. The
        // aim stays valid there (it falls back to the storey plane), but the disc had
        // nothing to land on: the 2026-11-06 device log showed the aim flipping between
        // "hit FloorLevel" and "storey plane" as the hand swept the edge, and the disc
        // blinking with it. The ring is its own geometry, the same as the navigation
        // brush's (BrushRing), so it shows wherever the brush is aimed.
        [Tooltip("Outline of the brush at the aim point, on or off the floor.")]
        [SerializeField] private bool _drawRing = true;

        [Tooltip("Ring colour for the relief brush and adding floor — the navigation " +
                 "ring's colour, so the brush reads the same in both modes.")]
        [SerializeField] private Color _ringColor = new(1f, 0.95f, 0.4f, 0.9f);

        [Tooltip("Ring colour while A is cutting. The palette's orange (#D84213).")]
        [SerializeField] private Color _ringCutColor = new(0.847f, 0.259f, 0.075f, 0.95f);

        [Range(12, 128)]
        [SerializeField] private int _ringSegments = 48;

        [Tooltip("Metres above the aim point, so the ring does not sit inside the surface.")]
        [SerializeField] private float _ringLift = 0.02f;

        private BrushRing _ring;

        private static readonly int BrushPosId = Shader.PropertyToID("_VRMPFloorBrushPos");
        private static readonly int BrushRadiusId = Shader.PropertyToID("_VRMPFloorBrushRadius");
        private static readonly int BrushSoftnessId = Shader.PropertyToID("_VRMPFloorBrushSoftness");
        private static readonly int BrushModeId = Shader.PropertyToID("_VRMPFloorBrushMode");

        private Vector4 _brush;      // xyz = point, w = strength
        private float _radius = 0.5f;
        private float _softness = 0.35f;
        private float _mode;

        private float _wireStrength;

        private static FloorBrushHighlight _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureExists()
        {
            if (_instance != null) return;
            if (FindAnyObjectByType<FloorBrushHighlight>() != null) return;

            var go = new GameObject("[FloorBrushHighlight]");
            go.AddComponent<FloorBrushHighlight>();
            DontDestroyOnLoad(go);
        }

        private void OnEnable() => _instance = this;

        private void OnDisable()
        {
            // The globals outlive this component, so leaving them set would freeze the
            // last disc onto the floor permanently.
            _brush.w = 0f;
            _wireStrength = 0f;
            Push();

            // The overlay renderers live on the levels, not on this component, so
            // they would otherwise stay lit with the wire frozen on the floor.
            ApplyWire();

            _ring?.Hide();

            if (_instance == this) _instance = null;
        }

        private void OnDestroy() => _ring?.Destroy();

        // LateUpdate, because the tools write their aim point during Update.
        private void LateUpdate()
        {
            var ctrl = GameContext.Get<FloorController>();

            bool show = ctrl != null && ctrl.ModeActive && ctrl.HasBrushPoint;

            if (show)
            {
                _brush.x = ctrl.BrushWorldPoint.x;
                _brush.y = ctrl.BrushWorldPoint.y;
                _brush.z = ctrl.BrushWorldPoint.z;
                _radius = ctrl.BrushRadius;
                _softness = ctrl.BrushSoftness;
                // Brush mode lights the crosses the grip would lift; while adding or
                // cutting they would promise a lift that is not happening.
                bool painting = ctrl.VoidAction == VoidAction.Cutting ||
                                ctrl.VoidAction == VoidAction.Adding;
                _mode = (int)(painting ? FloorTool.Void : FloorTool.Brush);
            }

            // Ramp rather than switch, so the disc fades instead of popping.
            float target = show ? 1f : 0f;
            _brush.w = Mathf.MoveTowards(_brush.w, target,
                                         Time.deltaTime / Mathf.Max(_fadeSeconds, 1e-4f));

            // The editing guides: the wireframe overlay on each level, on while the
            // mode is active and faded out otherwise so it never shows during play.
            bool guides = ctrl != null && ctrl.ModeActive;
            _wireStrength = Mathf.MoveTowards(_wireStrength, guides ? 1f : 0f,
                                              Time.deltaTime / Mathf.Max(_wireFadeSeconds, 1e-4f));
            ApplyWire();

            Push();
            UpdateRing(ctrl);
        }

        /// <summary>
        /// The brush outline, faded with the disc (_brush.w) so the two come and go
        /// together. Drawn at the last published point while fading out, which is where
        /// the disc is fading too.
        /// </summary>
        private void UpdateRing(FloorController ctrl)
        {
            if (!_drawRing || _brush.w <= 0.001f)
            {
                _ring?.Hide();
                return;
            }

            bool cutting = ctrl != null && ctrl.VoidAction == VoidAction.Cutting;

            _ring ??= new BrushRing(transform, "[FloorBrushRing]", _ringSegments);
            _ring.Draw(new Vector3(_brush.x, _brush.y, _brush.z), _radius,
                       cutting ? _ringCutColor : _ringColor, _brush.w, _ringLift);
        }

        private void Push()
        {
            Shader.SetGlobalVector(BrushPosId, _brush);
            Shader.SetGlobalFloat(BrushRadiusId, Mathf.Max(_radius, 1e-4f));
            Shader.SetGlobalFloat(BrushSoftnessId, Mathf.Clamp01(_softness));
            Shader.SetGlobalFloat(BrushModeId, _mode);
        }

        /// <summary>
        /// Show, hide and fade every level's wireframe overlay.
        ///
        /// EVERY storey gets its wire while the mode is open, but only the ACTIVE one
        /// in the full blue-and-yellow look. The rest draw in one dark violet at a
        /// fraction of the strength (VRMP/FloorWire's Non-Selected Storey values), and
        /// their crosses ignore the brush. A same-coloured grid on an inactive floor
        /// would defeat the storey dimming — the player would see two grids and no
        /// longer be able to tell which one the brush will move — but with no grid
        /// at all the storeys above and below were barely visible at their surface
        /// alpha. A different colour keeps both: where they are, and which is live.
        ///
        /// The renderer is switched off entirely once the fade reaches zero rather
        /// than left drawing at alpha 0: this is a dense transparent mesh over the
        /// whole floor, and it is the one part of this feature with a real per-frame
        /// cost worth avoiding when it is not wanted.
        /// </summary>
        private void ApplyWire()
        {
            var sys = GameContext.Get<FloorSystem>();
            if (sys == null) return;

            var levels = sys.Levels;
            for (int i = 0; i < levels.Count; i++)
            {
                var lvl = levels[i];
                if (lvl == null) continue;

                bool active = lvl.LevelIndex == sys.ActiveIndex;
                float s = _wireStrength;

                // Do not CREATE an overlay for a level that is not going to show
                // one — the property spawns a child object and a material.
                if (s <= 0.001f)
                {
                    if (lvl.TryGetWire(out var existing)) existing.SetVisible(false);
                    continue;
                }

                var wire = lvl.Wire;
                wire.SetVisible(true);
                wire.SetStrength(s, nonSelected: !active);

                // The overlay skips rebuilds while hidden, so on the frame it comes
                // back it may still be tracing the surface as it was when the mode
                // last closed.
                wire.RefreshIfStale(lvl.Data, lvl.Data != null ? lvl.Data.TopologyVersion : 0);
            }
        }
    }
}
