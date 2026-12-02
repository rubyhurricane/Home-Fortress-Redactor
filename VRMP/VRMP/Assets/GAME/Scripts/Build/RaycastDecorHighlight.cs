// RaycastDecorHighlight.cs
// Feeds the hand raycast hit points to "VRMP/PassthroughWindowDecorRadial", which
// paints its decorative film only in a disc around them.
//
// Put this on any always-active GameObject in 1_Game.unity (the existing
// "HandRaycaster" object is the natural home — same lifetime, same subject).
//
// WHY GLOBAL SHADER PROPERTIES
// Every window wall shares one material instance. Writing the hit point per material
// would mean either instantiating a material per wall (breaking batching, and leaking
// a material per block) or having the last wall processed win. Shader.SetGlobalVector
// writes once per frame for every shader that reads the name — which is exactly the
// shape of this data: there are two hands in the world, not two hands per wall.
//
// WHY IT MIRRORS HandRaycaster's RULES
// The disc must appear where the user sees their cursor, so this asks the same source:
// HandCursorTarget first (an active build tool owns the point), then HandRay.Cast.
// A hand whose ray is muted by HandReach/HandUI contributes nothing — otherwise the
// wall would light up behind a menu panel the user is actually pointing at.
//
// THE FADE
// Strength is ramped rather than set to 0/1, so the disc does not pop when a ray
// crosses a wall edge or a menu opens. The ramp is in the w component of the vector,
// which the shader multiplies into its coverage.

using UnityEngine;
using VRMP.DebugTools;
using VRMP.Net;      // XRRigReference — the rig's head, for the player glow

namespace VRMP.Build
{
    // ExecuteAlways so the debug point can drive the shader globals in EDIT MODE — that is
    // the whole reason it exists: tuning radius/softness/colours without a headset. In a
    // build this attribute costs nothing (Awake/Update run as usual for a live object).
    [ExecuteAlways]
    public class RaycastDecorHighlight : MonoBehaviour
    {
        // Spawn itself if the scene has none.
        //
        // WHY: this component publishes the ONLY input the radial shaders read. Without it
        // every hit strength stays 0 and the shaders correctly draw nothing — which looks
        // exactly like a broken shader, not like a missing object. Requiring someone to
        // remember an inspector step for an effect that is otherwise fully code-driven is
        // a trap, and it is the one this feature fell into first time out.
        //
        // A scene-placed instance still wins: this only runs when none exists, so tuning
        // the radius in the Inspector keeps working. Guarded on the singleton rather than
        // a bool, so a scene reload cannot leave two publishers fighting over the globals.
        private static RaycastDecorHighlight _instance;

        /// <summary>The live publisher, or null before one exists.</summary>
        public static RaycastDecorHighlight Current => _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureExists()
        {
            if (_instance != null) return;

            // FindObjectOfType is normally the wrong tool in this project (services live on
            // the local player prefab and resolve via GameContext). Here it is correct and
            // deliberate: this is a scene-level singleton with no GameContext registration,
            // and the question really is "did an author place one in this scene?".
            //
            // INACTIVE ONES ARE DELIBERATELY IGNORED — this searches active objects only.
            //
            // 1_Game.unity contains a deactivated object called "Radial Debug Point"
            // carrying this component. It cannot publish anything: an inactive object
            // never runs OnEnable or LateUpdate. Counting it as "an author placed one"
            // would mean no publisher at all and no highlight in the game.
            //
            // This cost a debugging session. Its Inspector values (radius 1.25, player
            // strength 0.25) look authoritative and are the obvious thing to tune, but
            // the object is switched off, so the auto instance spawns and publishes the
            // DEFAULTS IN THIS FILE instead — editing the scene object changes nothing.
            // If you want to tune it in the scene, ACTIVATE that object first; otherwise
            // the fields below are the real setting.
            if (FindAnyObjectByType<RaycastDecorHighlight>() != null) return;

            var go = new GameObject("RaycastDecorHighlight (auto)");
            var hl = go.AddComponent<RaycastDecorHighlight>();

            // Only the auto instance takes its numbers from the settings asset; a
            // scene-authored one keeps whatever its Inspector says.
            hl._isAutoSpawned = true;
            hl.ApplySettings();

            DontDestroyOnLoad(go);
        }

        [Header("Disc")]
        [Tooltip("Radius of the painted disc, in metres, measured in world space. " +
                 "⚠ ON THE AUTO-SPAWNED INSTANCE THIS IS OVERWRITTEN every frame by the " +
                 "RadialHighlightSettings asset in Resources — tune it there. These " +
                 "fields are the fallback when no asset exists, and the live setting " +
                 "only on an instance authored into the scene.")]
        [SerializeField] private float _radius = 0.18f;

        [Tooltip("Softness of the disc edge as a fraction of the radius. " +
                 "0 = hard circle, 1 = fades all the way from the centre. " +
                 "Used only by materials with 'Use Global Softness' on.")]
        [Range(0f, 1f)]
        [SerializeField] private float _softness = 0.35f;

        [Tooltip("Brightness of the hand discs, 0..1. Independent of the player glow: " +
                 "the two are combined with max(), so without a strength of its own " +
                 "the disc could never read brighter than the pool it sits inside, and " +
                 "dimming the glow dimmed the pointer too.")]
        [Range(0f, 1f)]
        [SerializeField] private float _discStrength = 1f;

        // ------------------------------------------------------------------
        // PLAYER GLOW
        // A third light source alongside the two hand discs, centred on the player rather
        // than on a ray: a wide, faint pool that says "you are here".
        //
        // Strength lives HERE rather than on each material because it answers a
        // scene-level question — how present is the player — and letting each wall answer
        // it differently is how a single pool of light stops reading as one.
        // ------------------------------------------------------------------
        [Header("Player Glow")]
        [Tooltip("Light the surfaces around the player, independently of where the hands " +
                 "point. Turn off to leave only the raycast discs — the player's POSITION " +
                 "is still published either way, because the distance fade measures from " +
                 "it. ⚠ Overwritten by the RadialHighlightSettings asset; see above.")]
        [SerializeField] private bool _playerGlowEnabled = true;

        [Tooltip("Brightness of the player's glow, 0..1. Deliberately low by default: the " +
                 "radius is large, and at full strength a wide pool washes out the hand " +
                 "disc inside it instead of sitting behind it.")]
        [Range(0f, 1f)]
        [SerializeField] private float _playerStrength = 0.1f;

        [Tooltip("Radius of the player's glow in metres. Much larger than the hand disc — " +
                 "this is a room-scale pool, not a cursor. Also multiplied by the " +
                 "material's Player Glow Radius Multiplier.")]
        [SerializeField] private float _playerRadius = 1.5f;

        [Tooltip("Softness of the pool's edge as a fraction of its radius. High values " +
                 "suit a glow; a hard edge reads as a painted circle on the floor.")]
        [Range(0f, 1f)]
        [SerializeField] private float _playerSoftness = 0.85f;

        [Tooltip("Metres to drop from the head position to reach the feet. The glow is " +
                 "centred at floor level so it does not rise and fall as the player " +
                 "crouches or leans.")]
        [SerializeField] private float _playerHeightOffset = 1.6f;

        [Header("Fade")]
        [Tooltip("Seconds for the disc to fade in when a hand starts pointing at something, " +
                 "and out again when it stops. 0 = instant.")]
        [SerializeField] private float _fadeSeconds = 0.12f;

        [Header("Raycast")]
        [Tooltip("Only colliders on these layers are hit. Set this explicitly — a ~0 default " +
                 "picks up runtime-spawned children and decoration colliders.")]
        [SerializeField] private LayerMask _layerMask = ~0;

        [Tooltip("Max ray distance in metres.")]
        [SerializeField] private float _maxDistance = 20f;

        // ------------------------------------------------------------------
        // DEBUG / AUTHORING
        //
        // The problem this solves: in the Editor there are no hands, so nothing publishes
        // a hit and the disc never appears — leaving the material's radius, softness and
        // colours to be tuned blind, or by putting the headset on for every change.
        //
        // With Debug Point on, the disc is driven from a Transform you can drag in the
        // Scene view. It also runs in EDIT MODE (see ExecuteAlways on the class), so the
        // material updates live without entering Play.
        // ------------------------------------------------------------------
        [Header("Debug")]
        [Tooltip("Drive the disc from Debug Point instead of the hands. Works in Edit Mode, " +
                 "so materials can be tuned in the Scene view with no headset. " +
                 "Turn OFF for normal play — while this is on, the hands are ignored.")]
        [SerializeField] private bool _useDebugPoint;

        [Tooltip("Transform the debug disc follows. Leave empty to use this object's own " +
                 "position. Drag any empty GameObject here and move it in the Scene view.")]
        [SerializeField] private Transform _debugPoint;

        [Tooltip("Draw a wire sphere at the disc position, at the current radius, so the " +
                 "area being tuned is visible in the Scene view.")]
        [SerializeField] private bool _drawGizmo = true;

        // Shader property IDs: resolved once, not per frame.
        private static readonly int HitPosId      = Shader.PropertyToID("_VRMPHitPos");
        private static readonly int HitRadiusId   = Shader.PropertyToID("_VRMPHitRadius");
        private static readonly int HitSoftnessId = Shader.PropertyToID("_VRMPHitSoftness");
        private static readonly int HitStrengthId = Shader.PropertyToID("_VRMPHitStrength");

        private static readonly int PlayerPosId      = Shader.PropertyToID("_VRMPPlayerPos");
        private static readonly int PlayerRadiusId   = Shader.PropertyToID("_VRMPPlayerRadius");
        private static readonly int PlayerSoftnessId = Shader.PropertyToID("_VRMPPlayerSoftness");
        private static readonly int PlayerStrengthId = Shader.PropertyToID("_VRMPPlayerStrength");

        // Index 0 = left, 1 = right — the order the shader's array expects.
        private readonly Vector4[] _hits = new Vector4[2];

        // xyz = feet position, w = 1 while the player's position is known.
        private Vector4 _playerHit;

        private void OnEnable()
        {
            _instance = this;

            // Start dark. Without this a scene that had the values set by a previous run
            // (globals survive scene loads) would flash last session's disc for a frame.
            _hits[0] = Vector4.zero;
            _hits[1] = Vector4.zero;

            // ...except when the debug point is driving it. In Edit Mode LateUpdate only
            // runs when something provokes a repaint, so clearing here and waiting would
            // leave the disc switched off after every script recompile or scene reload
            // until the user happened to move the mouse over the Scene view. Publish the
            // debug position immediately instead.
            if (_useDebugPoint) UpdateDebugPoint();
            UpdatePlayerGlow();

            Push();
        }

        // Editor-only: re-publish as soon as a field changes in the Inspector, so dragging
        // the radius slider updates the material live rather than on the next repaint.
        private void OnValidate()
        {
            if (!isActiveAndEnabled) return;

            if (_useDebugPoint) UpdateDebugPoint();
            else if (!Application.isPlaying) { _hits[0] = Vector4.zero; _hits[1] = Vector4.zero; }

            UpdatePlayerGlow();
            Push();
        }

        private void OnDisable()
        {
            // Only clear if we are the current publisher — a scene-placed instance taking
            // over must not have its claim wiped by the auto one shutting down.
            if (_instance == this) _instance = null;

            // Globals outlive this component, so leaving them set would freeze a disc on
            // the wall for as long as the material is visible.
            _hits[0] = Vector4.zero;
            _hits[1] = Vector4.zero;
            _playerHit = Vector4.zero;
            Push();
        }

        // LateUpdate: HandCursorTarget is written by build tools during Update, so reading
        // it here gets this frame's point rather than the previous frame's.
        private void LateUpdate()
        {
            // Cheap: a null check and seven field copies. Doing it here rather than
            // only on change means editing the asset mid-play updates immediately,
            // which is the whole reason the asset exists.
            ApplySettings();

            // Debug point wins outright, and is the ONLY path that runs outside Play mode.
            //
            // The hand path must not run in Edit Mode at all: XRRigReference.Instance is
            // null there, and HandRay/HandCursorTarget are built for a live rig. Guarding
            // here rather than inside TryGetPoint keeps that rule in one visible place.
            if (_useDebugPoint || !Application.isPlaying)
            {
                UpdateDebugPoint();
                UpdatePlayerGlow();
                Push();
                return;
            }

            UpdateHand(0, HandSide.Left);
            UpdateHand(1, HandSide.Right);
            UpdatePlayerGlow();
            Push();
        }

        /// <summary>
        /// Publish the player's glow position: the head, dropped to floor level.
        /// </summary>
        private void UpdatePlayerGlow()
        {
            // THE POSITION IS PUBLISHED EVEN WHEN THE GLOW IS OFF.
            //
            // _VRMPPlayerPos now has a second consumer: VRMPDistanceFade measures from
            // the player's feet rather than from the camera. Zeroing the position here
            // when the glow is disabled would silently move the fade's origin back to
            // the head — the glow toggle would change how distant surfaces fade, which
            // is nothing to do with it.
            //
            // The GLOW is switched off by publishing strength 0 (see Push), not by
            // withholding the position. The two are separate facts: "where the player
            // is" and "how brightly to light around them".
            Vector3 centre;

            // In Edit Mode (or while the debug point is driving things) there is no rig, so
            // the glow follows the debug transform too. Without this the one setting that
            // most needs previewing — a wide pool whose strength has to be balanced against
            // the hand disc — would be the one setting invisible in the Scene view.
            var rig = Application.isPlaying ? XRRigReference.Instance : null;
            if (rig != null && rig.Head != null)
            {
                centre = rig.Head.position;
            }
            else if (_useDebugPoint || !Application.isPlaying)
            {
                centre = _debugPoint != null ? _debugPoint.position : transform.position;

                // The debug point is placed at eye height by the setup tool, so applying
                // the same drop keeps the previewed pool where the real one would sit.
            }
            else
            {
                // Playing, but no rig yet — publish nothing rather than a pool at the
                // world origin.
                //
                // The distance fade also reads this position and has no camera
                // fallback, so during these first frames surfaces that use the fade
                // are unlit. That is deliberate: the alternative is lighting them
                // around the head, which is exactly what measuring from the player
                // replaced. It lasts until XRRigReference comes up.
                _playerHit = Vector4.zero;
                return;
            }

            centre.y -= _playerHeightOffset;
            _playerHit = new Vector4(centre.x, centre.y, centre.z, 1f);
        }

        /// <summary>
        /// Drive slot 0 from the debug transform and silence slot 1, so exactly one disc
        /// shows and it sits where the gizmo is.
        /// </summary>
        private void UpdateDebugPoint()
        {
            // In Edit Mode with the toggle off, publish nothing rather than a disc at the
            // origin — an unexplained circle in the corner of the room is worse than none.
            if (!_useDebugPoint)
            {
                _hits[0] = Vector4.zero;
                _hits[1] = Vector4.zero;
                return;
            }

            Vector3 p = _debugPoint != null ? _debugPoint.position : transform.position;

            // Full strength immediately: the fade exists to stop the disc popping as a hand
            // crosses an edge, and has no purpose while dragging a gizmo. Time.deltaTime is
            // also near-meaningless in Edit Mode.
            _hits[0] = new Vector4(p.x, p.y, p.z, 1f);
            _hits[1] = Vector4.zero;
        }

        private void UpdateHand(int index, HandSide side)
        {
            bool pointing = TryGetPoint(side, out Vector3 point);

            // Keep the last position while fading out: moving the disc to the origin as it
            // fades would slide it across the room on the way.
            if (pointing)
                _hits[index] = new Vector4(point.x, point.y, point.z, _hits[index].w);

            float target = pointing ? 1f : 0f;
            float w = _hits[index].w;

            if (_fadeSeconds <= 0f)
            {
                w = target;
            }
            else
            {
                w = Mathf.MoveTowards(w, target, Time.deltaTime / _fadeSeconds);
            }

            _hits[index].w = w;
        }

        /// <summary>
        /// Where this hand is pointing, using the same answer the visible cursor uses.
        /// False when the hand is muted or hits nothing.
        /// </summary>
        private bool TryGetPoint(HandSide side, out Vector3 point)
        {
            point = default;

            // Muted hand: touching an object, or pointing at menu UI. Its ray is not the
            // user's intent for the world, so it must not light one up.
            if (HandRay.Blocked(side)) return false;

            // An active build tool owns the point — same precedence as HandRaycaster, so
            // the disc sits under the build cursor and not on some surface behind it.
            if (HandCursorTarget.TryGet(side, out Vector3 toolPoint))
            {
                point = toolPoint;
                return true;
            }

            var r = HandRay.Cast(side, _layerMask, _maxDistance);
            if (!r.Usable) return false;

            point = r.Hit.point;
            return true;
        }

        /// <summary>
        /// What is currently being published, for the Inspector to display: the position
        /// and strength of each slot (0 = left / debug, 1 = right). Strength 0 means that
        /// slot draws nothing.
        /// </summary>
        // public, not internal: the custom Inspector lives in Assembly-CSharp-Editor, a
        // SEPARATE assembly from this one, so internal would not be visible there. (The
        // local Roslyn check compiles both source sets together and would not catch it.)
        public Vector4 GetPublishedHit(int index) =>
            index >= 0 && index < _hits.Length ? _hits[index] : Vector4.zero;

        /// <summary>True while the disc is driven from the debug transform, not the hands.</summary>
        public bool IsUsingDebugPoint => _useDebugPoint;

        /// <summary>The player glow currently being published: xyz = centre, w = active.</summary>
        public Vector4 GetPublishedPlayerGlow() => _playerHit;

        /// <summary>Brightness the player glow is published at, for the Inspector read-out.</summary>
        public float PlayerGlowStrength => _playerGlowEnabled ? _playerStrength : 0f;

        // Shows where the disc is and how big it actually is, so the radius can be judged
        // against real geometry instead of by trial and error on the material.
        private void OnDrawGizmos()
        {
            if (!_drawGizmo) return;

            // The player's pool is drawn whenever it is published — including in Play mode
            // and without the debug point — because its radius is metres wide and judging
            // it against the room is the only practical way to set it.
            if (_playerGlowEnabled && _playerHit.w > 0f)
            {
                Gizmos.color = new Color(1f, 0.85f, 0.4f, 0.7f);
                Gizmos.DrawWireSphere(new Vector3(_playerHit.x, _playerHit.y, _playerHit.z),
                                      Mathf.Max(_playerRadius, 0.0001f));
            }

            if (!_useDebugPoint) return;

            Vector3 p = _debugPoint != null ? _debugPoint.position : transform.position;

            // The radius the shader will use, before any material's Radius Multiplier —
            // a material scaling it will differ, which is worth knowing while tuning.
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.9f);
            Gizmos.DrawWireSphere(p, Mathf.Max(_radius, 0.0001f));

            // A small solid core marks the exact centre; a wire sphere alone is hard to
            // place precisely against a wall.
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.35f);
            Gizmos.DrawSphere(p, Mathf.Max(_radius, 0.0001f) * 0.06f);
        }

        // --- Settings asset ------------------------------------------------------
        //
        // WHY THE VALUES ARE COPIED INTO THE FIELDS RATHER THAN READ IN PLACE.
        //
        // Every consumer here — Push, the gizmos, PlayerGlowStrength, the height drop
        // — already reads these fields, and they are what the Inspector shows on a
        // scene-placed instance. Copying keeps all of that working unchanged and
        // leaves exactly one rule: the asset wins when it exists.
        //
        // Only ONE instance takes the values: a scene-placed one is authored
        // deliberately and must keep its own numbers, or activating the debug object
        // to tune something would silently adopt the asset instead.
        private bool _isAutoSpawned;

        /// <summary>Pull the tuning values from the settings asset. No-op on a
        /// scene-authored instance, whose Inspector values are the intent.</summary>
        private void ApplySettings()
        {
            if (!_isAutoSpawned) return;

            var s = RadialHighlightSettings.Instance;
            if (s == null) return;

            _radius = s.DiscRadius;
            _softness = s.DiscSoftness;
            _discStrength = s.DiscStrength;

            _playerGlowEnabled = s.GlowEnabled;
            _playerStrength = s.GlowStrength;
            _playerRadius = s.GlowRadius;
            _playerSoftness = s.GlowSoftness;
            _playerHeightOffset = s.HeightOffset;
        }

        /// <summary>Called when the settings asset is edited, so a change takes effect
        /// immediately rather than on the next scene load.</summary>
        public static void NotifySettingsChanged()
        {
            RadialHighlightSettings.Invalidate();
            if (_instance != null) _instance.ApplySettings();
        }

        private void Push()
        {
            Shader.SetGlobalVectorArray(HitPosId, _hits);
            Shader.SetGlobalFloat(HitRadiusId, Mathf.Max(_radius, 0.0001f));
            Shader.SetGlobalFloat(HitSoftnessId, Mathf.Clamp01(_softness));
            Shader.SetGlobalFloat(HitStrengthId, Mathf.Clamp01(_discStrength));

            Shader.SetGlobalVector(PlayerPosId, _playerHit);
            Shader.SetGlobalFloat(PlayerRadiusId, Mathf.Max(_playerRadius, 0.0001f));
            Shader.SetGlobalFloat(PlayerSoftnessId, Mathf.Clamp01(_playerSoftness));

            // Strength is published even when the glow is off, because _playerHit.w is
            // already 0 in that case — but publishing a stale strength alongside a live
            // position after re-enabling would flash the previous value for one frame.
            Shader.SetGlobalFloat(PlayerStrengthId,
                                  _playerGlowEnabled ? Mathf.Clamp01(_playerStrength) : 0f);

        }
    }
}
