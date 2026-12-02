// FloorController.cs
// Drives floor sculpting while InteractionMode.Floor is active. Modelled closely
// on RoomPositioner — the same lifecycle, for the same reasons.
//
// EXCLUSIVITY IS FREE. Roughly ten systems (BuildManager, GrabHand,
// SelectionController, ResizeController, OpeningController, ParallelepipedBuilder,
// GroupController, SelectionManipulator, CancelOrDeleteController) already bail
// out when Current != InteractionMode.Main. Adding a mode is enough to stop all
// building and editing; none of those files needed touching.
//
// TWO ANTI-BLEED GUARDS, BOTH MANDATORY (copied from RoomPositioner):
//  _armTriggerEdges  — on the first active frame, adopt the CURRENT trigger state
//                      as the baseline. Without it, the still-held trigger that
//                      clicked the "Підлога" button reads as a fresh press and the
//                      player digs a hole the instant the mode opens.
//  InputGate.Blocked — same idea for the 0.2 s lockout a menu click raises. Note
//                      it still updates _prev*, so a held trigger is consumed
//                      rather than firing when the gate opens.
//
// The inactive branch of Update is the exit handler: there is no OnModeExited,
// so all transient state is reset there and the guards re-armed.

using System.Collections.Generic;
using UnityEngine;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Build;
using VRMP.Modes;
using VRMP.Net;

namespace VRMP.Floor
{
    /// <summary>
    /// Which floor tool the trigger drives. Not an InteractionMode (these are not
    /// exclusive interaction contexts) and not a ToolModeId (those combine freely;
    /// these are mutually exclusive) — an internal enum owned by this controller.
    /// </summary>
    public enum FloorTool
    {
        Brush = 0,

        // 1 was Knife, 3 was LineEdit — both removed. THE VALUES ARE NOT REUSED
        // AND NOT RENUMBERED. ButtonFloorTool serialises this enum as an int into
        // the canvas prefab, so shifting Void from 2 to 1 would silently turn every
        // button already set to Void into the removed knife. Same append-only rule
        // as InteractionMode, and the same reason.
        Void = 2,
    }

    [DisallowMultipleComponent]
    public class FloorController : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private HandSide _toolHand = HandSide.Right;
        [SerializeField] private float _triggerThreshold = 0.5f;
        [SerializeField] private float _gripThreshold = 0.5f;

        [Header("Aiming")]
        [Tooltip("Layers the tool ray can hit. Set this explicitly to the Floor " +
                 "layer — a ~0 default has sent objects flying before, because " +
                 "runtime-spawned children end up in the mask.")]
        [SerializeField] private LayerMask _floorMask = 1 << 7;
        [SerializeField] private float _rayDistance = 20f;

        [Header("Brush")]
        [SerializeField] private float _brushRadius = 0.5f;
        [SerializeField] private float _minRadius = 0.1f;
        [SerializeField] private float _maxRadius = 3f;
        [SerializeField] private float _radiusSpeed = 1.2f;
        [SerializeField] private float _defaultRadius = 0.5f;
        [Tooltip("Metres of ground movement per metre of hand movement while " +
                 "pulling with the brush's grip. 1 = the centre of the disc follows " +
                 "the hand exactly; above 1 lets a short arm movement raise a tall " +
                 "step, below 1 gives finer control.")]
        [SerializeField] private float _pullGain = 1f;
        [SerializeField] private float _softness = 0.35f;

        [Header("Sticks")]
        [SerializeField] private float _deadzone = 0.15f;
        [SerializeField] private float _latchThreshold = 0.35f;

        /// <summary>
        /// Always Brush. The floor mode has ONE tool now — trigger adds floor, A cuts,
        /// the grip pulls the relief — so there is nothing to choose. Kept only for
        /// ButtonFloorTool: its buttons are gone from the floor panel, but inactive copies
        /// still sit in MEIN's ceiling panel and in the [ FLOOR Tool ] button prefab.
        /// </summary>
        public FloorTool CurrentTool => FloorTool.Brush;
        public float BrushRadius => _brushRadius;
        public float BrushSoftness => _softness;
        public HandSide ToolHand => _toolHand;

        /// <summary>Where the tool is pointing this frame, for the highlight shader.</summary>
        public bool HasBrushPoint { get; private set; }
        public Vector3 BrushWorldPoint { get; private set; }

        /// <summary>True while the mode is active — the highlight fades out otherwise.</summary>
        public bool ModeActive { get; private set; }

        private readonly FloorBrushTool _brush = new();
        private readonly FloorVoidTool _void = new();

        /// <summary>The Void tool's button request this frame; see FloorVoidPreview.</summary>
        public VoidAction VoidAction => _void.CurrentAction;

        /// <summary>Triangles the running add/cut stroke has changed so far (empty
        /// between strokes); see FloorVoidPreview.</summary>
        public IReadOnlyList<int> VoidStrokeChanged => _void.StrokeChanged;

        // Not a FloorTool: it is a gesture available throughout the mode, not a
        // choice on the panel. See FloorPlaceTool's header.
        private readonly FloorPlaceTool _place = new();

        /// <summary>True while both grips are lifting a storey — the highlight
        /// hides its disc, and nothing else may act on the hands.</summary>
        public bool Positioning => _place.Grabbing;

        /// <summary>True while the grip is pulling the relief.</summary>
        public bool Pulling => _brush.Stroking;

        private bool _prevTrigger, _prevGrip, _prevSecondary;

        // Set when the mode opens or the input gate closes; cleared once trigger, A and
        // grip are all up. A button still held from a menu click must not start
        // painting the floor the moment the gate reopens — the tools act on HELD
        // buttons, not on presses, so the gate alone cannot stop that.
        private bool _waitForRelease = true;
        private bool _armTriggerEdges = true;
        private bool _stickLatchedX, _stickLatchedY;

        // Set when a two-handed positioning grab ends, cleared when the tool hand's
        // grip finally comes up. Stops the second hand's lingering grip reading as a
        // fresh "dig" the moment the first hand lets go.
        private bool _swallowToolGrip;

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        private void Update()
        {
            ResolveRefs();

            var mgr = GameContext.Get<InteractionModeManager>();
            var system = GameContext.Get<FloorSystem>();

            bool active = mgr != null
                       && mgr.Current == InteractionMode.Floor
                       && system != null
                       && HandsReady();

            // Say WHY the controller is standing down, once per change of reason.
            //
            // Every one of these conditions produces the identical symptom — "I chose
            // a tool and nothing happens" — and none of them logs anything on its own.
            // Guessing between them costs a build-and-headset round trip each time,
            // which is why the state is reported rather than inferred.
            ReportGate(mgr, system);

            if (!active)
            {
                // The inactive branch IS the exit handler — see the file header.
                // The surface hides only while the mode works on the grid alone.
                system?.SetSurfaceHidden(false);
                _brush.Cancel();
                _void.Cancel();

                // A grab in flight when the mode closes keeps the motion it already
                // applied — the vertices have moved and there is nothing to roll back
                // to — but loses its frame of reference, so re-entering the mode does
                // not resume from a midpoint the hands left long ago.
                _place.Cancel();

                _strokeActive = false;
                _aimLatched = false;
                _swallowToolGrip = false;
                ModeActive = false;
                HasBrushPoint = false;
                _armTriggerEdges = true;
                _prevTrigger = _prevGrip = _prevSecondary = false;
                _waitForRelease = true;
                _stickLatchedX = _stickLatchedY = false;
                _reportedAimFailure = false;   // re-arm the diagnostic for next entry
                return;
            }

            ModeActive = true;
            system.SetSurfaceHidden(true);

            var tool = ToolListener();
            var off = OffListener();
            if (tool == null) return;

            bool trigger = tool.Trigger >= _triggerThreshold;
            bool grip = tool.Grip >= _gripThreshold;

            // A (Primary) cuts. It used to toggle terraced brushing (removed), and then
            // briefly hid objects as in Main; the floor mode needs it for holes.
            bool cut = tool.PrimaryButton;

            // First active frame: adopt the current state as the baseline instead of
            // firing on the press that opened the mode.
            if (_armTriggerEdges)
            {
                _armTriggerEdges = false;
                _prevTrigger = trigger;
                _prevGrip = grip;
                _prevSecondary = tool.SecondaryButton;
                return;
            }

            // Aim first, so the disc previews even while gated.
            UpdateAim(system);

            if (InputGate.Blocked)
            {
                // Still record the state, so a held trigger is consumed rather than
                // firing the moment the gate opens.
                if (!_brush.Stroking && !_void.Stroking) _waitForRelease = true;
                _prevTrigger = trigger;
                _prevGrip = grip;
                _prevSecondary = tool.SecondaryButton;
                return;
            }

            // Swallow buttons still held from before (see _waitForRelease).
            if (_waitForRelease)
            {
                if (!trigger && !grip && !cut) _waitForRelease = false;
                else { trigger = false; cut = false; grip = false; }
            }

            // --- Two-handed lift pre-empts the tools ------------------------------
            //
            // BOTH GRIPS = RAISE OR LOWER THE SELECTED STOREY with everything on it,
            // vertically only (FloorPlaceTool). It is checked before the tools and
            // returns, so nothing else can act on the same frame.
            //
            // ⚠ THE TOOL HAND'S GRIP IS NOT A FREE BUTTON. On its own it already means
            // "dig" for the brush and "restore/grow" for the void. So adding the off
            // hand does not merely start a new gesture — it must also STOP the one
            // already running, or the player would carve a trench along the path they
            // drag the floor. That is what the Cancel calls below are for: the tools
            // see the stroke abandoned rather than silently continuing underneath.
            bool offGrip = off != null && off.Grip >= _gripThreshold;
            bool bothGrips = grip && offGrip;

            if (bothGrips || _place.Grabbing)
            {
                if (bothGrips && !_place.Grabbing)
                {
                    // End whatever the single grip had started, so the dig it was
                    // doing is committed as its own undo entry rather than being
                    // absorbed into the positioning gesture.
                    _brush.Cancel();
                    _void.Cancel();
                    _strokeActive = false;
                }

                // THE SELECTED STOREY — the one the left stick chose and the grid shows
                // in full colour. Read only when the grab starts.
                var target = _place.Grabbing ? null : system.ActiveLevel;

                _place.Tick(system, target, bothGrips);

                if (_place.Grabbing)
                {
                    // The disc has no meaning while the floor is being carried, and
                    // leaving it lit under a moving surface reads as the brush being
                    // about to act.
                    HasBrushPoint = false;

                    _prevTrigger = trigger;
                    _prevGrip = grip;
                    _prevSecondary = tool.SecondaryButton;
                    return;
                }

                // Just released. Fall through so this frame is otherwise normal, but
                // start SWALLOWING the tool grip until it is genuinely let go.
                //
                // Releasing two grips is never simultaneous. Whichever hand comes up
                // second is still holding a grip that now means "dig" again, so
                // without this the storey stops moving and the brush immediately
                // starts gouging it — from the position the hand happened to be in,
                // which is wherever the player was carrying the floor to.
                //
                // Suppressing only the release FRAME is not enough: the grip stays
                // down for as long as the player takes to open their hand, which is
                // many frames.
                _swallowToolGrip = true;
            }

            // Hold the swallow until the tool grip actually comes up. Then one clean
            // press is needed to dig again, which is what the player expects after
            // letting go of something.
            if (_swallowToolGrip)
            {
                if (!grip) _swallowToolGrip = false;
                else grip = false;
            }

            HandleModifiers(tool, off);

            // B / Y: REMOVE THE ACTIVE STOREY (the highlighted one), undoable — the same
            // "B deletes what you are working on" as the other modes. Reached only when
            // no storey is being carried (that branch returns above), and ignored
            // mid-stroke: the brush and void tools hold the level until the stroke ends.
            if (tool.SecondaryButton && !_prevSecondary && !_strokeActive)
            {
                if (system.RemoveActiveStorey())
                {
                    HasBrushPoint = false;
                    InputGate.Trigger();
                }
            }

            // One line per trigger press, naming what the tool had to work with.
            // Distinguishes "the trigger never reached the tool" from "the tool ran
            // and declined" — two very different bugs behind one symptom.
            if (trigger && !_prevTrigger)
                Debug.Log($"[Floor] trigger -> add floor, " +
                          $"aim={(HasBrushPoint ? BrushWorldPoint.ToString("F2") : "NONE")}");

            // ONE TOOL, THREE BUTTONS: trigger adds floor, A cuts, the grip pulls the
            // relief. Whichever stroke started first owns the hand until it ends — the
            // other buttons are ignored meanwhile, so a grip squeezed while painting
            // does not also lift the ground under the brush.
            //
            // Neither tool needs edge state: each tracks its own stroke, which is what
            // makes releasing one of two held buttons work.
            bool pull = _brush.Stroking || (grip && !_void.Stroking && !trigger && !cut);
            if (pull)
                _brush.Tick(this, system, grip);
            else
                _void.Tick(this, system, cut, trigger);

            _prevTrigger = trigger;
            _prevGrip = grip;
            _prevSecondary = tool.SecondaryButton;
        }

        // --- Aiming --------------------------------------------------------------

        /// <summary>
        /// True when the aim point came from the storey plane rather than from a hit
        /// on the mesh — i.e. the player is pointing past the edge of the floor.
        /// The Void tool uses this to know it is being asked to grow into empty
        /// space; nothing else should act on a point with no surface under it.
        /// </summary>
        public bool AimingOffMesh { get; private set; }

        /// <summary>
        /// Intersect the hand ray with the active storey's horizontal plane.
        ///
        /// Only when the ray is UNBLOCKED and simply missed. A blocked ray means
        /// another system owns this hand — the player is grabbing by touch or
        /// pointing at a menu — and inventing a floor point there would break the
        /// "one hand ray, one intent" rule the whole input layer rests on.
        ///
        /// The plane is one-sided in the sense that only forward intersections
        /// count, and the distance is capped at the same range as the raycast so
        /// pointing at the horizon does not place a point a kilometre away.
        /// </summary>
        private bool TryAimAtStoreyPlane(FloorSystem system, in HandRayResult result,
                                         out Vector3 point)
        {
            point = default;

            if (result.Blocked) return false;
            if (system == null) return false;

            // In the storey's own space and at the height of the real floor nearest
            // the aim — see FloorSystem.TryAimPastEdge. A world plane at BaseHeight
            // grew every cell raised once Room Setup had lowered the room.
            return system.TryAimPastEdge(result.Ray, _rayDistance, out point);
        }

        private void UpdateAim(FloorSystem system)
        {
            // HandRay.Cast already honours "one hand ray, one intent" — it reports
            // Blocked when the hand is grabbing by touch or pointing at menu UI, so
            // this system cannot act on a trigger meant for something else.
            var result = HandRay.Cast(_toolHand, _floorMask, _rayDistance);

            // ONLY THE SELECTED STOREY COUNTS AS A HIT. Every storey is on the floor
            // layer, so pointing past the edge of an upper storey the ray landed on
            // the ground floor below — and the tools, which act on the active storey
            // only, took THAT height: new floor and its preview appeared metres down,
            // under the floor being worked on, or not visibly at all. Another storey
            // in the way is treated as no hit, so the aim falls to the active
            // storey's own plane like any other miss.
            var active = system != null ? system.ActiveLevel : null;
            bool hitActive = result.Usable && active != null
                             && result.Get<FloorLevel>() == active;

            if (hitActive)
            {
                _reportedAimFailure = false;
                HasBrushPoint = true;
                BrushWorldPoint = result.Hit.point;
                AimingOffMesh = false;
            }
            else if (TryAimAtStoreyPlane(system, result, out Vector3 planePoint))
            {
                // AIMING PAST THE EDGE OF THE FLOOR IS A VALID AIM.
                //
                // The ray hits nothing out there, so a hit-or-nothing rule leaves the
                // tool with no point at all — and the Void tool's grip, which GROWS
                // the floor outward, could then never be pointed at the empty space
                // it is supposed to fill. The one place the player must aim is the
                // one place the raycast cannot answer.
                //
                // Falling back to the active storey's horizontal plane gives a point
                // that is correct by construction for growth: a new cell is created
                // at that storey's height anyway.
                _reportedAimFailure = false;
                HasBrushPoint = true;
                BrushWorldPoint = planePoint;
                AimingOffMesh = true;
            }
            else if (_strokeActive && _pinnedXZ.HasValue)
            {
                // PULLING WITH THE HAND POINTED AWAY FROM THE FLOOR. Lifting the
                // ground usually tips the controller up, so the ray hits nothing — but
                // the pinned stroke does not need aim, and dropping the point here
                // made the disc vanish mid-pull while the ground kept moving. Keep
                // it on the grabbed spot; StabiliseAimDuringStroke puts it on the
                // surface below.
                HasBrushPoint = true;
                AimingOffMesh = false;
                BrushWorldPoint = new Vector3(_pinnedXZ.Value.x, BrushWorldPoint.y,
                                              _pinnedXZ.Value.y);
            }
            else
            {
                HasBrushPoint = false;
                AimingOffMesh = false;
                ReportAimFailure(system, result);
                return;
            }

            // THE AIM POINT IS DRIVEN BY THE HAND'S DIRECTION, NOT BY WHERE THE RAY
            // LANDS ON A SURFACE THAT IS BEING MOVED.
            //
            // The ray hits the floor the brush is currently raising. As that ground
            // comes up, the intersection slides UP the ray toward the hand — and
            // because the ray is slanted (a player points down at the ground from
            // standing height), moving up the ray also drags the point BACKWARDS in
            // XZ, toward the player. The brush walks away from where it is aimed,
            // all on its own, while the hand is held perfectly still.
            //
            // Measured, hand at 1.5 m pointing at ground 2 m ahead, trigger held
            // three seconds: the brush centre crawled from z = 2.01 to z = 0.04 —
            // it ended up under the player's feet.
            //
            // That is also exactly why it looked like a RADIUS bug. A small brush
            // outruns its own mound and keeps biting fresh ground, so it still
            // works; a large one drags the whole raised area along underneath
            // itself, and every frame it is re-raising ground it has already
            // raised — the falloff at the centre is already spent, so the surface
            // stops visibly climbing. The height maths is scale-invariant and was
            // never at fault.
            //
            // Holding the XZ position for the duration of a stroke fixes it: the
            // brush stays where the player put it, and moving the hand still moves
            // the brush because the LATCHED point tracks the ray's horizontal
            // direction rather than the surface.
            StabiliseAimDuringStroke();

            // Publish so the hand cursor lands where the tool acts, rather than
            // where an unrelated raycast happens to land.
            //
            // NOT PUBLISHED IN TWO CASES, both of which made the shared hand-ray
            // highlight lie about where the player is pointing:
            //
            //   Mid-stroke, because the aim is LATCHED. The latch is deliberate — it
            //   stops the brush walking away as the ground rises under it — but the
            //   pointer highlight is not a sculpting tool. Reporting the frozen point
            //   left the hand disc stuck on the ground while the hand moved, which is
            //   exactly the "highlight behaves wrongly in floor mode" symptom.
            //
            //   Off the mesh, because the point is then an intersection with the
            //   storey PLANE, not a surface the ray actually hit. It is right for
            //   growing new floor into empty space, and wrong as a cursor: the disc
            //   would paint on whatever happens to lie under that plane position.
            //
            // In both cases HandCursorTarget is simply left alone, so
            // RaycastDecorHighlight falls through to its own HandRay.Cast and the
            // pointer behaves the same here as everywhere else in the game.
            if (!_strokeActive && !AimingOffMesh)
                HandCursorTarget.Report(_toolHand, BrushWorldPoint);
        }

        // XZ of the aim point while a stroke is running, held against the feedback
        // loop described in UpdateAim. Y still follows the live surface.
        private bool _aimLatched;
        private Vector2 _latchedXZ;
        private Vector3 _latchOrigin;
        private Vector3 _latchDir;

        /// <summary>
        /// Freeze the aim point's XZ against the rising-surface feedback loop, while
        /// still letting the player move the brush by moving their hand.
        ///
        /// The latch stores the hand pose the stroke began with. Each frame the
        /// point is re-derived by applying the hand's ROTATION SINCE THEN to the
        /// original ground offset, so turning the wrist sweeps the brush across the
        /// floor exactly as it looks like it should — but raising the ground under
        /// it changes nothing.
        /// </summary>
        private void StabiliseAimDuringStroke()
        {
            if (!_strokeActive)
            {
                _aimLatched = false;

                // A pin never outlives its stroke — including a stroke cut short by
                // the two-handed grab, which cancels the tool without asking it.
                _pinnedXZ = null;
                return;
            }

            Transform hand = HandRay.Transform(_toolHand);
            if (hand == null) return;

            if (!_aimLatched)
            {
                _aimLatched = true;
                _latchedXZ = new Vector2(BrushWorldPoint.x, BrushWorldPoint.z);
                _latchOrigin = hand.position;
                _latchDir = hand.forward;

                // Fall through rather than returning. UpdateAim runs BEFORE the tool
                // sets _strokeActive, so the latch is armed one frame after the
                // stroke begins — returning here would leave that frame using the
                // raw, already-drifting hit point.
            }

            // Re-project the original ground offset through the hand's movement
            // since the latch. Translation moves the brush one-for-one; rotation
            // pivots it about the hand, which is what pointing somewhere else feels
            // like.
            Quaternion delta = Quaternion.FromToRotation(_latchDir, hand.forward);

            Vector3 originalOffset = new Vector3(_latchedXZ.x - _latchOrigin.x,
                                                 0f,
                                                 _latchedXZ.y - _latchOrigin.z);
            Vector3 rotated = delta * originalOffset;

            float x = hand.position.x + rotated.x;
            float z = hand.position.z + rotated.z;

            // A pinned stroke ignores the hand entirely in plan: the brush is lifting
            // the ground it grabbed, and a disc sliding with the hand would show a
            // different patch from the one actually moving.
            if (_pinnedXZ.HasValue)
            {
                x = _pinnedXZ.Value.x;
                z = _pinnedXZ.Value.y;
            }

            // Y still comes from the surface, so the disc sits on the ground it is
            // shaping rather than hovering at the height the stroke started at.
            float y = BrushWorldPoint.y;
            var sys = GameContext.Get<FloorSystem>();
            if (sys != null && sys.TrySampleActiveHeight(x, z, out float sampled))
                y = sampled;

            BrushWorldPoint = new Vector3(x, y, z);
        }

        /// <summary>Set by the active tool: true while a stroke is in progress, so
        /// the aim point can be held steady against the surface it is moving.</summary>
        private bool _strokeActive;

        // Set by a tool that must keep the disc at a FIXED spot for its whole stroke
        // (the brush's grip-and-pull). Null means the default behaviour: the aim
        // follows the hand, as painting with the Void tool needs.
        private Vector2? _pinnedXZ;

        /// <summary>
        /// Freeze the brush point's XZ for the current stroke, or release it (null).
        /// Y still rides the surface, so the disc sits on the ground being lifted.
        /// </summary>
        public void PinAim(Vector2? xz) => _pinnedXZ = xz;

        public void SetStrokeActive(bool active) => _strokeActive = active;

        private bool _reportedAimFailure;
        private float _lastAimReportAt = -99f;
        private string _lastGateReason;

        /// <summary>
        /// Log the controller's gating state whenever it changes. Covers every step
        /// between "the player pressed a tool button" and "a tool ran": the mode, the
        /// system, the rig, the input listeners, the trigger baseline and the input
        /// gate. Only fires on a CHANGE, so a steady state costs one line, not one
        /// per frame.
        /// </summary>
        private void ReportGate(InteractionModeManager mgr, FloorSystem system)
        {
            string reason;

            if (mgr == null) reason = "no InteractionModeManager registered";
            else if (mgr.Current != InteractionMode.Floor)
                reason = $"mode is {mgr.Current}, not Floor";
            else if (system == null) reason = "no FloorSystem registered (is it in the scene?)";
            else if (XRRigReference.Instance == null) reason = "no XRRigReference in the scene";
            else if (XRRigReference.Instance.LeftHand == null ||
                     XRRigReference.Instance.RightHand == null)
                reason = "XRRigReference has no hand transforms assigned";
            else if (ToolListener() == null)
                reason = $"no ControllerInputListener for the {_toolHand} hand";
            else if (system.ActiveLevel == null)
                reason = "FloorSystem has no active level";
            else
                reason = $"ACTIVE — tool={CurrentTool}, level={system.ActiveLevel.LevelIndex}, " +
                         $"hand={_toolHand}, mask={_floorMask.value:X}";

            if (reason == _lastGateReason) return;
            _lastGateReason = reason;
            Debug.Log($"[Floor] {reason}");
        }

        /// <summary>
        /// Explain, once per spell of failure, why the tool ray is not landing.
        ///
        /// This exists because the failure mode is indistinguishable from "the code
        /// does nothing": every tool aims through this one call, so anything that
        /// stops the ray stops all four tools at once and in complete silence. The
        /// first on-device run hit exactly that — a runtime-added MeshCollider comes
        /// up with excludeLayers = every layer, so the floor was invisible to
        /// Physics.Raycast while rendering perfectly.
        ///
        /// Logged once per transition into failure rather than per frame: a ray that
        /// misses tends to keep missing, and a per-frame log is its own outage.
        /// </summary>
        private void ReportAimFailure(FloorSystem system, HandRayResult result)
        {
            // Re-report every few seconds rather than once, so the player can sweep
            // the hand around and watch the reading change. A latched single line
            // cannot distinguish "always misses" from "missed once at a bad moment".
            if (_reportedAimFailure && Time.unscaledTime - _lastAimReportAt < 3f) return;
            _reportedAimFailure = true;
            _lastAimReportAt = Time.unscaledTime;

            if (result.Blocked)
            {
                // Not a fault: the hand is touching something or pointing at the menu.
                // Worth saying anyway, because from the player's side it looks the same.
                Debug.Log($"[Floor] tool ray muted ({result.Reason}) — " +
                          "the hand is grabbing by touch or pointing at UI.");
                return;
            }

            var level = system.ActiveLevel;
            if (level == null)
            {
                Debug.LogWarning("[Floor] no active level — nothing to aim at.");
                return;
            }

            var col = level.GetComponent<MeshCollider>();
            if (col == null || col.sharedMesh == null)
            {
                Debug.LogWarning($"[Floor] level {level.LevelIndex} has no cooked " +
                                 "MeshCollider, so the tool ray passes through it.");
                return;
            }

            if (col.excludeLayers.value != 0 || col.includeLayers.value != 0)
            {
                // Should be unreachable: FloorLevel.Awake normalises these. If it
                // fires, something is writing the filters after Awake.
                Debug.LogWarning(
                    $"[Floor] level {level.LevelIndex}'s collider filters layers " +
                    $"(include={col.includeLayers.value:X8} exclude={col.excludeLayers.value:X8}), " +
                    "so Physics.Raycast cannot see it.");
                col.includeLayers = 0;
                col.excludeLayers = 0;
                return;
            }

            if (((1 << level.gameObject.layer) & _floorMask.value) == 0)
            {
                Debug.LogWarning(
                    $"[Floor] level {level.LevelIndex} is on layer {level.gameObject.layer} " +
                    $"but Floor Mask is {_floorMask.value:X8} — the ray cannot hit it. " +
                    "Both should be the Floor layer (7).");
                return;
            }

            // Everything checks out on paper, so report what the ray ACTUALLY did:
            // where it starts, where it points, and what an unmasked cast finds. If
            // the unmasked cast hits the floor's own collider, the mask is wrong; if
            // it hits something else, that thing is in the way; if it hits nothing,
            // the hand is genuinely pointing at empty space.
            var t = HandRay.Transform(_toolHand);
            if (t == null)
            {
                Debug.LogWarning("[Floor] no transform for the tool hand.");
                return;
            }

            var probe = new Ray(t.position, t.forward);
            string unmasked = "nothing";
            if (Physics.Raycast(probe, out RaycastHit any, _rayDistance, ~0,
                                QueryTriggerInteraction.Ignore))
            {
                unmasked = $"'{any.collider.name}' (layer {any.collider.gameObject.layer}) " +
                           $"at {any.distance:F2} m";
            }

            // Ask the collider DIRECTLY, bypassing the scene query entirely.
            //
            // Collider.Raycast hits this one collider without consulting the
            // broadphase, so it separates "the collider's geometry is wrong" from
            // "the collider is not in the physics scene". If this hits while the
            // scene queries above find nothing, the geometry is fine and the
            // collider simply has not been synced — which is the difference between
            // a mesh bug and a Physics.SyncTransforms bug, and they look identical
            // from the outside.
            string direct = "no";
            var lcProbe = level.GetComponent<MeshCollider>();
            if (lcProbe != null &&
                lcProbe.Raycast(probe, out RaycastHit dh, _rayDistance))
            {
                direct = $"YES at {dh.distance:F2} m";
            }

            // Straight down from above the floor's centre: a control ray whose answer
            // cannot depend on where the player happens to be pointing.
            var down = new Ray(new Vector3(0f, 5f, 0f), Vector3.down);
            string downScene = Physics.Raycast(down, out RaycastHit dsh, 50f, ~0,
                                               QueryTriggerInteraction.Ignore)
                ? $"'{dsh.collider.name}' at y={dsh.point.y:F2}" : "nothing";
            string downDirect = lcProbe != null && lcProbe.Raycast(down, out RaycastHit ddh, 50f)
                ? $"y={ddh.point.y:F2}" : "nothing";

            // The first triangle's three world positions, straight out of the mesh the
            // COLLIDER holds. If these are sane and a ray through them still misses,
            // the fault is not in the vertex data.
            string tri0 = "n/a";
            var cmesh = lcProbe != null ? lcProbe.sharedMesh : null;
            if (cmesh != null && cmesh.isReadable)
            {
                var vs = cmesh.vertices;
                var ts = cmesh.triangles;
                if (ts.Length >= 3)
                {
                    Vector3 p0 = level.transform.TransformPoint(vs[ts[0]]);
                    Vector3 p1 = level.transform.TransformPoint(vs[ts[1]]);
                    Vector3 p2 = level.transform.TransformPoint(vs[ts[2]]);
                    Vector3 nrm = Vector3.Cross(p1 - p0, p2 - p0).normalized;
                    tri0 = $"{p0:F1}/{p1:F1}/{p2:F1} n={nrm:F2}";
                }
            }

            Debug.Log($"[Floor] CONTROL down-ray from (0,5,0): scene={downScene}, " +
                      $"direct={downDirect}. tri0 {tri0}. " +
                      $"level pos={level.transform.position:F2} scale={level.transform.lossyScale:F2}");

            var lc = level.GetComponent<MeshCollider>();
            var cm = lc.sharedMesh;

            // Report the collider's MESH, not just its bounds. Bounds come from the
            // renderer's mesh and look right even when the collider has nothing
            // cooked — which is exactly the state that made an unmasked downward ray
            // through a 60x60 floor report hitting nothing.
            string mesh = cm == null
                ? "sharedMesh=NULL"
                : $"sharedMesh='{cm.name}' verts={cm.vertexCount} tris={cm.triangles.Length / 3} " +
                  $"readable={cm.isReadable}";

            Debug.Log($"[Floor] ray from {t.position:F2} dir {t.forward:F2} dist {_rayDistance} " +
                      $"mask {_floorMask.value:X} -> no floor hit. " +
                      $"Unmasked ray hits {unmasked}. Direct collider hit: {direct}. " +
                      $"Level bounds {lc.bounds.center:F2} size {lc.bounds.size:F2}, " +
                      $"layer {level.gameObject.layer}, enabled={lc.enabled}, " +
                      $"convex={lc.convex}, cooking={(int)lc.cookingOptions}, {mesh}.");
        }

        // --- Modifiers -----------------------------------------------------------

        private void HandleModifiers(ControllerInputListener tool, ControllerInputListener off)
        {
            // Tool hand stick: Y = brush radius. Dominant axis only, so a push that is
            // mostly sideways does not creep the radius. (X used to set the terrace
            // step; terraces are gone and X is free.)
            Vector2 stick = tool.Thumbstick;

            // THE RADIUS IS FROZEN WHILE THE HEIGHT BRUSH IS PULLING. The stroke
            // captured its vertices when the grip closed (FloorBrushTool.BeginStroke),
            // so resizing mid-pull only resized the highlight: new crosses lit up
            // under the bigger disc and then did not move. The Void tool keeps the
            // stick — it re-reads the radius every frame, so resizing while painting
            // genuinely changes what it paints.
            bool radiusLocked = _brush.Stroking;

            if (Mathf.Abs(stick.y) >= Mathf.Abs(stick.x) &&
                Mathf.Abs(stick.y) > _deadzone && !radiusLocked)
                _brushRadius = Mathf.Clamp(
                    _brushRadius + stick.y * _radiusSpeed * Time.deltaTime,
                    _minRadius, _maxRadius);

            if (tool.ThumbstickClick && !radiusLocked) _brushRadius = _defaultRadius;

            if (off == null) return;

            // Off hand stick: Y = storey up/down, X = cycle tool. Latched, because
            // these are discrete steps rather than continuous values.
            Vector2 ostick = off.Thumbstick;

            if (Mathf.Abs(ostick.y) < _latchThreshold) _stickLatchedY = false;
            else if (!_stickLatchedY)
            {
                _stickLatchedY = true;
                GameContext.Get<FloorSystem>()?.StepActive(ostick.y > 0 ? 1 : -1);
            }

            // The off hand's stick X used to cycle tools. Removed: a stick flick is
            // easy to trigger by accident while reaching for a storey change on the
            // same stick, and switching tools mid-gesture cancels whatever was in
            // progress. Tools are chosen from the panel, where the choice is visible.
            _stickLatchedX = false;
        }

        /// <summary>Does nothing: there is one floor tool. See CurrentTool.</summary>
        public void SetTool(FloorTool tool) { }


        // --- Brush parameters, read by the tool ----------------------------------

        /// <summary>
        /// Ground metres per hand metre while pulling. Guarded: the field was added
        /// after the scene was saved, so it deserializes as 0 there, not 1 — and a
        /// zero gain would make the brush silently do nothing at all.
        /// </summary>
        public float PullGain => _pullGain > 0.01f ? _pullGain : 1f;

        // --- Refs ----------------------------------------------------------------

        private ControllerInputListener ToolListener() =>
            _toolHand == HandSide.Left ? _leftListener : _rightListener;

        private ControllerInputListener OffListener() =>
            _toolHand == HandSide.Left ? _rightListener : _leftListener;

        private static bool HandsReady() =>
            XRRigReference.Instance != null &&
            XRRigReference.Instance.LeftHand != null &&
            XRRigReference.Instance.RightHand != null;

        private void ResolveRefs()
        {
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);
        }
    }
}
