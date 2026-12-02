// NavigationController.cs
// Drives navigation mode while InteractionMode.Navigation is active. Modelled on
// FloorController — the same lifecycle, for the same reasons.
//
// EXCLUSIVITY IS FREE. Roughly ten systems (BuildManager, GrabHand, SelectionController,
// ResizeController, OpeningController, ParallelepipedBuilder, GroupController,
// SelectionManipulator, CancelOrDeleteController) already bail out when
// Current != InteractionMode.Main. Adding a mode is enough to stop all building and
// editing; none of those files needed touching.
//
// TWO ANTI-BLEED GUARDS, BOTH MANDATORY (copied from FloorController):
//  _armTriggerEdges  — on the first active frame, adopt the CURRENT trigger state as the
//                      baseline. Without it the still-held trigger that clicked the
//                      "Навігація" button paints the instant the mode opens.
//  InputGate.Blocked — same idea for the 0.2 s lockout a menu click raises. Note it still
//                      updates the held state, so a held trigger is consumed rather than
//                      firing when the gate opens.
//
// The inactive branch of Update is the exit handler: there is no OnModeExited, so all
// transient state is reset there and the guards re-armed.
//
// ⚠ THE BRUSH IS EXCLUDED WHILE A FILL RUNS, here rather than through InputGate.
// The fill deliberately does not take a global hold — that would make the cancel button
// unpressable. Excluding the brush locally is the scoped version of the same intent.

using UnityEngine;
using VRMP.Build;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Modes;
using VRMP.Net;

namespace VRMP.Navigation
{
    [DisallowMultipleComponent]
    public class NavigationController : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] private ControllerInputListener _leftListener;
        [SerializeField] private ControllerInputListener _rightListener;
        [SerializeField] private HandSide _toolHand = HandSide.Right;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Header("Aiming")]
        [Tooltip("Layers the brush ray can hit. Set EXPLICITLY — a ~0 default sweeps up " +
                 "runtime-spawned children, which is the trap this project keeps falling " +
                 "into. Default(0) + FromHendsRay(6) + Floor(7) + Frames(8).")]
        [SerializeField] private LayerMask _aimMask =
            (1 << 0) | (1 << 6) | (1 << 7) | (1 << 8);

        [SerializeField] private float _rayDistance = 20f;

        [Header("Brush")]
        [SerializeField] private float _brushRadius = 0.4f;
        [SerializeField] private float _minRadius = 0.1f;
        [SerializeField] private float _maxRadius = 2f;
        [SerializeField] private float _radiusSpeed = 1.2f;
        [SerializeField] private float _defaultRadius = 0.4f;

        [Tooltip("Cost written by the 'difficult' brush. Above 1 so a path prefers to " +
                 "route around it; the ordinary brush always writes 1.")]
        [Min(1.01f)]
        [SerializeField] private float _difficultCost = 3f;

        [Tooltip("Columns the brush may raycast per frame. A 0.4 m disc at 0.10 m cells " +
                 "is ~50 columns; at 0.05 m it is ~200, and re-casting those at 72 Hz " +
                 "would be tens of thousands of rays a second.")]
        [Range(16, 512)]
        [SerializeField] private int _brushRaysPerFrame = 128;

        // ⚠ Added after the scene was saved, so it loads as 0 there — the property below
        // falls back rather than letting a zero freeze the air brush.
        [Tooltip("Columns the FLYING brush may paint per frame. Lower than the ground " +
                 "brush: a new air node also probes its four links with overlap queries.")]
        [Range(8, 256)]
        [SerializeField] private int _airBrushColumnsPerFrame = 48;

        [Header("Entry")]
        [Tooltip("Fill the grid automatically the first time the mode is opened in a " +
                 "session, so it never opens onto an empty room. Skipped when the grid " +
                 "already holds anything — a loaded or hand-painted grid is never " +
                 "overwritten by a fill nobody asked for.")]
        [SerializeField] private bool _fillOnFirstEntry = true;

        [Tooltip("Keep drawing the grid after leaving the mode. ⚠ DEBUG ONLY, and OFF " +
                 "by default because it is expensive: a 20x20 m room at 0.10 m cells is " +
                 "~480 000 transparent triangles per frame across both eyes, which is " +
                 "more than a Quest's whole budget for the scene. Turning it on is how " +
                 "you inspect the mesh during play, at that cost.")]
        [SerializeField] private bool _keepVisibleOutsideMode;

        [Tooltip("How long the brush keeps its last aim point after the hand ray stops " +
                 "reporting one, in seconds. ⚠ Without this the ring blinks: the ray " +
                 "goes unusable for a single frame whenever it grazes a gap in the floor " +
                 "or the hand passes near a surface, and the ring vanished each time.")]
        [Range(0f, 0.5f)]
        [SerializeField] private float _aimGraceSeconds = 0.15f;

        [Header("Sticks")]
        [SerializeField] private float _deadzone = 0.15f;

        public NavTool CurrentTool { get; private set; } = NavTool.PaintNormal;

        public float BrushRadius => _brushRadius;
        public HandSide ToolHand => _toolHand;
        public float RayDistance => _rayDistance;
        public LayerMask AimMask => _aimMask;
        public int BrushRaysPerFrame => _brushRaysPerFrame;
        public int AirBrushColumnsPerFrame => _airBrushColumnsPerFrame > 0 ? _airBrushColumnsPerFrame : 48;

        /// <summary>Which grid the mode is editing. Every button and the brush act on it.</summary>
        public NavLayer CurrentLayer { get; private set; } = NavLayer.Ground;

        /// <summary>The cost the current brush writes.</summary>
        public float BrushCost => CurrentTool == NavTool.PaintDifficult ? _difficultCost : 1f;

        /// <summary>Where the brush is pointing this frame.</summary>
        public bool HasBrushPoint { get; private set; }
        public Vector3 BrushWorldPoint { get; private set; }

        /// <summary>Normal of the surface under the brush (up when aiming at the grid
        /// itself). Kept through the aim grace period like the point.</summary>
        public Vector3 BrushNormal { get; private set; } = Vector3.up;

        /// <summary>
        /// The brush is on a ceiling, seen from below. The air brush needs this to pick a
        /// gap: a zero-thickness ceiling sheet has the same height from above and below, and
        /// only the side the player aims from says whether they mean the room under it or
        /// the floor on top of it — see AirGrid.AimScore.
        /// </summary>
        public bool BrushOnCeiling => BrushNormal.y < -0.5f;

        /// <summary>True while the mode is open — the overlay follows this.</summary>
        public bool ModeActive { get; private set; }

        private readonly NavBrushTool _brush = new();
        private readonly AirBrushTool _airBrush = new();
        private readonly NavSupportValidator _supportCheck = new();

        /// <summary>The check that removes points whose surface was deleted — see
        /// NavSupportValidator. Read by the status line.</summary>
        public NavSupportValidator SupportCheck => _supportCheck;

        private NavMeshOverlay _overlay;
        private AirNavOverlay _airOverlay;
        private bool _airFilledOnce;
        private bool _prevTrigger, _prevErase;
        private bool _armTriggerEdges = true;
        private bool _filledOnce;
        private bool _overlayHiddenByPlayer;
        private float _aimLostAt = -1f;

        private void OnEnable()
        {
            GameContext.Register(this);
            EnsureOverlay();

            // Visible from the start when the grid outlives the mode. Otherwise a grid
            // restored from the room file would stay invisible until the player happened
            // to open navigation mode — which reads as "my saved navmesh is gone".
            if (_keepVisibleOutsideMode && !_overlayHiddenByPlayer) SetOverlayVisible(true);
        }

        private void OnDisable() => GameContext.Unregister(this);

        private void Update()
        {
            ResolveRefs();

            var mgr = GameContext.Get<InteractionModeManager>();
            var system = GameContext.Get<NavigationSystem>();

            bool active = mgr != null
                       && mgr.Current == InteractionMode.Navigation
                       && system != null;

            if (!active)
            {
                // The inactive branch IS the exit handler — see the file header.
                if (ModeActive)
                {
                    _brush.Cancel();
                    _airBrush.Cancel();

                    // Leaving mid-check removes NOTHING and clears the red: points never
                    // vanish without the player having watched them go. The next entry
                    // checks again.
                    _supportCheck.Cancel();

                    // ⚠ THE OVERLAY IS A DEBUG VIEW AND IT IS EXPENSIVE. Measured at
                    // 0.10 m cells: a 20x20 m room is 40 000 points plus 80 000 links,
                    // which is ~480 000 transparent triangles PER FRAME across both eyes
                    // — more than a Quest's whole comfortable budget for the entire
                    // scene, before overdraw. That is the frame-rate drop on a big mesh.
                    //
                    // So leaving the mode BAKES: the grid is optimised once and the
                    // overlay stops drawing. The mesh is still there and mobs still walk
                    // it; what goes away is the picture of it, which is only needed while
                    // editing.
                    //
                    // _keepVisibleOutsideMode remains for debugging — turning it on shows
                    // the mesh during play at the cost documented above.
                    //
                    // ⚠ NULL-CHECKED SEPARATELY. `active` is false when the system is
                    // missing OR when the mode simply changed, so reaching here does NOT
                    // imply there is a system to bake. Calling through it threw an
                    // NRE that aborted Update BEFORE the state reset below — so
                    // ModeActive stayed true and the same exception fired every frame,
                    // leaving the controller permanently dead.
                    if (system != null) system.BakeForPlay();
                    GameContext.Get<AirNavigationSystem>()?.BakeForPlay();

                    if (!_keepVisibleOutsideMode) SetOverlayVisible(false);
                }

                ModeActive = false;
                HasBrushPoint = false;
                _aimLostAt = -1f;
                _armTriggerEdges = true;
                _prevTrigger = _prevErase = false;
                return;
            }

            if (!ModeActive)
            {
                ModeActive = true;

                // Entering does not override a deliberate hide. If the player switched
                // the overlay off with the panel button, leaving and coming back should
                // not switch it on again behind them — the button is a statement about
                // what they want to see, not about this visit to the mode.
                if (!_overlayHiddenByPlayer) SetOverlayVisible(true);

                // SHOW SOMETHING ON ENTRY RATHER THAN AN EMPTY ROOM.
                //
                // An empty grid and a broken renderer look identical — which is the
                // failure this whole feature kept running into. Filling once on the first
                // entry of a session means the mode always opens onto a visible mesh, and
                // "nothing is there" becomes a statement about the room rather than an
                // open question about the code.
                //
                // ONCE per session, and only when the grid is genuinely empty: a grid
                // loaded from the room file, or painted by hand, must not be overwritten
                // by an automatic fill the player did not ask for.
                if (CurrentLayer == NavLayer.Ground &&
                    _fillOnFirstEntry && !_filledOnce && system.Grid.Count == 0)
                {
                    _filledOnce = true;
                    BeginFill();
                }
                else if (CurrentLayer == NavLayer.Air) FillAirOnFirstVisit();

                // ⚠ EVERY ENTRY: blocks can only be deleted OUTSIDE this mode, so coming
                // back is exactly when points may have lost what they stood on.
                _supportCheck.Begin(system, GameContext.Get<AirNavigationSystem>());
            }

            _supportCheck.Tick();

            // ⚠ AIMING RUNS BEFORE EVERY INPUT GUARD BELOW, AND THAT ORDER IS THE FIX.
            //
            // Aiming is what the player SEES; the guards below decide what the trigger is
            // allowed to DO. They are different questions, and running them in the wrong
            // order was why the brush ring kept blinking out.
            //
            // Each guard below returns early, and every frame one of them fired was a
            // frame UpdateAim never ran — so HasBrushPoint kept its old value while the
            // grace timer it depends on was never advanced. The ring did not fade; it
            // froze, then snapped, which reads as flicker. The _armTriggerEdges guard
            // fires on entry and the ToolListener guard fires whenever the rig has not
            // resolved yet, so this happened on the first frames of every single visit to
            // the mode.
            //
            // Aiming has no side effect on the world: it casts one cached ray and writes
            // two fields. There is no reason for it to wait on input arbitration.
            //
            // The tool listener is read first only for A: a held eraser may aim at grid
            // points floating in front of a surface (see UpdateAim). That is a read, not a
            // guard — the guards still all run after aiming.
            var tool = ToolListener();
            UpdateAim(tool != null && tool.PrimaryButton);

            if (tool == null) return;

            bool trigger = tool.Trigger >= _triggerThreshold;
            // A erases, not the grip — the grip is free in this mode, and A no longer
            // hides here (HideController blocks Navigation, the way Floor and Ceiling
            // take A for themselves).
            bool erase = tool.PrimaryButton;

            // First active frame: adopt the current state as the baseline rather than
            // firing on the press that opened the mode.
            if (_armTriggerEdges)
            {
                _armTriggerEdges = false;
                _prevTrigger = trigger;
                _prevErase = erase;
                return;
            }

            var air = GameContext.Get<AirNavigationSystem>();

            // A fill is running: the brush stands down, but aiming keeps working so the
            // player can still see where they are pointing. EITHER fill: a brush stroke
            // during one would edit a grid the fill is still writing to.
            // ...and the same while the support check runs: a stroke during it would
            // edit points the check has already queued or marked.
            if (system.IsFilling || (air != null && air.IsFilling) || _supportCheck.IsBusy)
            {
                _brush.Cancel();
                _airBrush.Cancel();
                _prevTrigger = trigger;
                _prevErase = erase;
                return;
            }

            if (InputGate.Blocked)
            {
                // Still record the state, so a held trigger is consumed rather than firing
                // the moment the gate opens.
                _prevTrigger = trigger;
                _prevErase = erase;
                return;
            }

            HandleModifiers(tool);

            if (CurrentLayer == NavLayer.Air)
            {
                if (air != null) _airBrush.Tick(this, air, trigger, erase);
            }
            else
            {
                _brush.Tick(this, system, trigger, erase);
            }

            _prevTrigger = trigger;
            _prevErase = erase;
        }

        // --- Aiming ---------------------------------------------------------------------

        /// <summary>
        /// Where the brush is pointing.
        ///
        /// Through HandRay.Cast, NOT a raw Physics.Raycast from the hand transform: that
        /// is the seam which already honours HandReach (the hand is close enough to grab
        /// by touch) and HandUI (the hand is pointing at a menu panel). Bypassing it means
        /// painting through the menu the player is trying to press.
        /// </summary>
        private void UpdateAim(bool eraseHeld)
        {
            var result = HandRay.Cast(_toolHand, _aimMask, _rayDistance);

            // ⚠ A MENU-BLOCKED RAY HIDES THE RING OUTRIGHT, WITHOUT GRACE.
            //
            // HandUI mutes the hand while it points at a panel. There the ring SHOULD go
            // — the player is reading the menu, not aiming at the floor — and holding the
            // last point for 0.15 s just leaves a stale ring sitting on the ground behind
            // the panel. Dropping it immediately is the honest picture.
            //
            // HandReach is deliberately NOT treated this way: it fires because the hand is
            // near the surface it is painting, which is the normal posture for this tool
            // rather than a sign the player stopped aiming.
            if (result.Reason == RayBlockReason.MenuUI)
            {
                HasBrushPoint = false;
                _aimLostAt = -1f;
                return;
            }

            // ⚠ HandReach MUTES THE ACTION, NOT THE CURSOR.
            //
            // HandReach exists so a hand close enough to GRAB does not also POINT — a ray
            // starting inside a collider reports whatever is behind it. That is a rule
            // about acting on the world, and NavBrushTool still obeys it: it only dabs
            // while HasBrushPoint, and the guards in Update still gate the trigger.
            //
            // But it is not a reason to stop DRAWING the ring, and this brush lives in
            // exactly the posture that trips it: painting the floor means holding the hand
            // over the floor. So for a Reach-blocked hand the aim is recovered with a
            // direct cast, whose origin is the same hand transform HandRay would have used.
            //
            // The "ray inside a collider" hazard does not apply here: the hand is above the
            // surface it is painting, not inside it, and a wrong hit would only misplace a
            // cursor rather than build anything.
            var hand = HandRay.Transform(_toolHand);

            if (!result.Usable && result.Reason == RayBlockReason.Reach)
            {
                if (hand != null &&
                    Physics.Raycast(hand.position, hand.forward, out var reach, _rayDistance,
                                    _aimMask, QueryTriggerInteraction.Ignore))
                {
                    bool onGrid = TryAimAtGrid(hand, true, reach.distance, eraseHeld, out var g);
                    BrushWorldPoint = onGrid ? g : reach.point;
                    BrushNormal = onGrid ? Vector3.up : reach.normal;
                    HasBrushPoint = true;
                    _aimLostAt = -1f;
                    return;
                }
            }

            if (result.Usable)
            {
                bool onGrid = TryAimAtGrid(hand, true, result.Hit.distance, eraseHeld, out var g);
                BrushWorldPoint = onGrid ? g : result.Hit.point;
                BrushNormal = onGrid ? Vector3.up : result.Hit.normal;
                HasBrushPoint = true;
                _aimLostAt = -1f;
            }
            else if (result.Reason != RayBlockReason.MenuUI &&
                     TryAimAtGrid(hand, false, 0f, eraseHeld, out var floating))
            {
                // Physics found nothing, but the grid did: points whose surface is gone.
                // Grid points sit on floors, so the brush reads them as floor.
                BrushWorldPoint = floating;
                BrushNormal = Vector3.up;
                HasBrushPoint = true;
                _aimLostAt = -1f;
            }
            else
            {
                // ⚠ HOLD THE LAST GOOD AIM BRIEFLY RATHER THAN DROPPING IT INSTANTLY.
                //
                // HandRay reports unusable for several ordinary reasons that last a single
                // frame: the ray grazing a gap between two floor pieces, HandReach muting
                // the hand as it passes near a surface, HandUI muting it as the menu
                // sweeps through. Each of those made the ring vanish and reappear, which
                // reads as the ring being broken rather than as the aim being momentarily
                // ambiguous.
                //
                // The point is kept, not the stroke: NavBrushTool still paints while this
                // grace period runs, which is correct — the brush was over that spot a
                // frame ago and the hand has barely moved.
                if (HasBrushPoint)
                {
                    // ⚠ A STROKE IN PROGRESS NEVER EXPIRES, AND THIS IS THE FIX FOR THE
                    // RING THAT KEPT VANISHING WHILE PAINTING WORKED PERFECTLY.
                    //
                    // The grace period only covers dropouts shorter than _aimGraceSeconds.
                    // But HandReach mutes a hand for as long as it stays near a surface —
                    // and painting the floor means holding the hand near the floor, so the
                    // mute lasts the whole stroke, not a frame. Past 0.15 s the point
                    // expired, the ring faded out over another 0.12 s and disappeared,
                    // while NavBrushTool carried on dabbing from _lastDabPoint.
                    //
                    // That is exactly the reported symptom: the mechanics are right and
                    // only the ring goes. Expiring the aim under a hand that is visibly
                    // still painting describes nothing true — the brush IS over that spot,
                    // which is why it is still painting there.
                    //
                    // Released triggers fall through to the timer below as before, so a
                    // hand left pointing at nothing still drops its aim.
                    if (_brush.IsStroking || _airBrush.IsStroking)
                    {
                        _aimLostAt = -1f;
                        return;
                    }

                    if (_aimLostAt < 0f) _aimLostAt = Time.unscaledTime;

                    if (Time.unscaledTime - _aimLostAt <= _aimGraceSeconds) return;

                    HasBrushPoint = false;
                    _aimLostAt = -1f;
                }

                return;
            }

            // Publish to the shared pointer highlight, but NOT during a stroke: mid-stroke
            // the ray lands on ground the brush is editing, and the cursor would lie.
            if (!_brush.IsStroking && !_airBrush.IsStroking)
                HandCursorTarget.Report(_toolHand, BrushWorldPoint);
        }

        // How close (vertically, in its column) the hand ray must pass a grid point to aim
        // at it. Floored per grid at 1.5 cells: the march steps half a cell, so a steep
        // ray cannot slip between two probes of the same point.
        private const float GridAimTolerance = 0.12f;

        // How far below a picked point to look for the surface it stands on.
        private const float SupportProbe = 0.3f;

        /// <summary>
        /// Aim at the GRID rather than at physics — the eraser's way to reach points whose
        /// surface was deleted.
        ///
        /// ⚠ WHY. Points outlive what they were painted on. Delete a table and its points
        /// hang in the air: the physics ray passes through them to the floor (a height the
        /// eraser then compares against, so it misses them) or hits nothing at all, and
        /// "clear all" was the only way left to remove them.
        ///
        /// WHEN.
        ///   no physics hit       always — there is nothing else to aim at, and the ring
        ///                        landing on floating points shows they can be erased.
        ///   physics hit + A held only if the grid point comes first along the ray AND
        ///                        stands on nothing. The support test is what keeps a ray
        ///                        grazing the floor at a shallow angle from snapping back
        ///                        onto the floor's own points short of where it lands.
        ///   physics hit, no A    never — painting aims at surfaces, and a ray skimming a
        ///                        table edge must not jump onto the table's points.
        /// </summary>
        private bool TryAimAtGrid(Transform hand, bool hasPhysics, float physicsDistance,
                                  bool eraseHeld, out Vector3 point)
        {
            point = default;
            if (hand == null || (hasPhysics && !eraseHeld)) return false;

            // The grids are in pivot space (NavSpace): march the ray there, hand the point
            // back in world.
            float maxDist = (hasPhysics ? physicsDistance : _rayDistance) / NavSpace.Scale;
            var origin = NavSpace.ToLocal(hand.position);
            var dir = NavSpace.DirToLocal(hand.forward);
            bool found;

            if (CurrentLayer == NavLayer.Air)
            {
                var air = GameContext.Get<AirNavigationSystem>();
                if (air == null) return false;

                var g = air.Grid;
                found = g.TryPickAlongRay(origin, dir, maxDist,
                                          Mathf.Max(g.CellSize * 1.5f, GridAimTolerance), out point);
            }
            else
            {
                var system = GameContext.Get<NavigationSystem>();
                if (system == null) return false;

                var g = system.Grid;
                found = g.TryPickAlongRay(origin, dir, maxDist,
                                          Mathf.Max(g.CellSize * 1.5f, GridAimTolerance), out point);
            }

            if (!found) return false;

            point = NavSpace.ToWorld(point);

            // Standing on something: it is not floating, and the physics aim already
            // reaches it the ordinary way.
            if (hasPhysics &&
                Physics.Raycast(point + Vector3.up * 0.1f, Vector3.down, SupportProbe,
                                _aimMask, QueryTriggerInteraction.Ignore))
                return false;

            return true;
        }

        /// <summary>
        /// Stick modifiers.
        ///
        /// Tool-hand stick Y adjusts the brush radius; dominant axis only, so a diagonal
        /// push does not change two things at once. Click resets. This mirrors
        /// FloorController exactly — the muscle memory should carry between modes.
        /// </summary>
        private void HandleModifiers(ControllerInputListener tool)
        {
            var stick = tool.Thumbstick;

            if (Mathf.Abs(stick.y) > _deadzone && Mathf.Abs(stick.y) >= Mathf.Abs(stick.x))
                _brushRadius = Mathf.Clamp(
                    _brushRadius + stick.y * _radiusSpeed * Time.deltaTime,
                    _minRadius, _maxRadius);

            if (tool.ThumbstickClick) _brushRadius = _defaultRadius;
        }

        // --- Public API (the menu buttons call these) -----------------------------------

        /// <summary>Select a brush. Cancels any stroke in progress first, so a tool swap
        /// mid-stroke cannot commit half of it under the wrong cost.</summary>
        public void SetTool(NavTool tool)
        {
            _brush.Cancel();
            _airBrush.Cancel();
            CurrentTool = tool;
        }

        /// <summary>
        /// Switch which grid the mode edits. Strokes in progress are dropped, and only the
        /// active grid is drawn — the two overlays on top of each other are unreadable, and
        /// each is expensive on its own (see the exit branch of Update).
        /// </summary>
        public void SetLayer(NavLayer layer)
        {
            if (layer == CurrentLayer) return;

            _brush.Cancel();
            _airBrush.Cancel();
            CurrentLayer = layer;

            bool show = (ModeActive || _keepVisibleOutsideMode) && !_overlayHiddenByPlayer;
            SetOverlayVisible(show);

            if (ModeActive && layer == NavLayer.Air) FillAirOnFirstVisit();
        }

        public void ToggleLayer() =>
            SetLayer(CurrentLayer == NavLayer.Air ? NavLayer.Ground : NavLayer.Air);

        /// <summary>Same rule as the ground grid's first entry: fill once per session, and
        /// never over a grid that already holds anything.</summary>
        private void FillAirOnFirstVisit()
        {
            var air = GameContext.Get<AirNavigationSystem>();
            if (!_fillOnFirstEntry || _airFilledOnce || air == null || air.Grid.Count > 0) return;

            _airFilledOnce = true;
            BeginFill();
        }

        /// <summary>
        /// Start the auto fill under the player.
        ///
        /// From the HEAD, not the hand: the fill's first ray has to land somewhere
        /// certainly reachable, and where the player is standing is the one such place.
        /// </summary>
        public void BeginFill()
        {
            var rig = XRRigReference.Instance;
            if (rig == null || rig.Head == null)
            {
                Debug.LogWarning("[VRMP] NavigationController: no XR rig — cannot find " +
                                 "the player to start the fill from.");
                return;
            }

            if (CurrentLayer == NavLayer.Air)
            {
                GameContext.Get<AirNavigationSystem>()?.BeginFill(rig.Head.position);
                return;
            }

            var system = GameContext.Get<NavigationSystem>();
            if (system == null) return;

            system.BeginFill(rig.Head.position);
        }

        /// <summary>True while either grid is filling — what the panel buttons gate on.</summary>
        public bool AnyFilling =>
            (GameContext.Get<NavigationSystem>()?.IsFilling ?? false) ||
            (GameContext.Get<AirNavigationSystem>()?.IsFilling ?? false) ||
            _supportCheck.IsBusy;   // Clear/Rebake mid-check would pull cells from under it

        public void CancelFill()
        {
            // Both: cancel must stop whatever is running, whichever grid the panel has
            // been switched to since.
            GameContext.Get<NavigationSystem>()?.CancelFill();
            GameContext.Get<AirNavigationSystem>()?.CancelFill();
            _supportCheck.Cancel();
        }

        public void ClearGrid()
        {
            if (CurrentLayer == NavLayer.Air)
            {
                GameContext.Get<AirNavigationSystem>()?.Clear();
                return;
            }

            var system = GameContext.Get<NavigationSystem>();
            if (system == null) return;

            system.CancelFill();
            system.Clear();
        }

        public void ToggleOverlay()
        {
            EnsureOverlay();
            if (_overlay == null) return;

            bool next = CurrentLayer == NavLayer.Air
                ? _airOverlay == null || !_airOverlay.IsVisible
                : !_overlay.IsVisible;
            SetOverlayVisible(next);

            // Remembered, so entering the mode does not undo it — see the entry branch.
            _overlayHiddenByPlayer = !next;
        }

        // --- Refs -----------------------------------------------------------------------

        private void EnsureOverlay()
        {
            if (_overlay != null) return;

            _overlay = GetComponent<NavMeshOverlay>();
            if (_overlay == null) _overlay = gameObject.AddComponent<NavMeshOverlay>();

            // The ray visualiser rides along. It reports itself statically, so nothing
            // needs a reference to it — but something has to create it, and the mode that
            // casts the rays is the natural owner.
            if (GetComponent<NavRayDebugDraw>() == null)
                gameObject.AddComponent<NavRayDebugDraw>();

            // The runner balls ride along the same way: they read this controller's
            // ModeActive / CurrentLayer / aim and hide themselves outside the mode.
            if (GetComponent<NavRunners>() == null)
                gameObject.AddComponent<NavRunners>();

            // The flying overlay lives on its own child — see AirNavOverlay's header. Layer
            // 0 and no collider, like the ground overlay, so brush rays never hit it.
            if (_airOverlay == null)
            {
                _airOverlay = GetComponentInChildren<AirNavOverlay>(true);
                if (_airOverlay == null)
                {
                    var go = new GameObject("[ Air Nav Overlay ]");
                    go.transform.SetParent(transform, false);
                    go.layer = 0;
                    _airOverlay = go.AddComponent<AirNavOverlay>();
                }
            }
        }

        /// <summary>Show or hide the ACTIVE layer's overlay; the other is always hidden.</summary>
        private void SetOverlayVisible(bool visible)
        {
            EnsureOverlay();
            bool air = CurrentLayer == NavLayer.Air;
            if (_overlay != null) _overlay.SetVisible(visible && !air);
            if (_airOverlay != null) _airOverlay.SetVisible(visible && air);
        }

        private ControllerInputListener ToolListener() =>
            _toolHand == HandSide.Left ? _leftListener : _rightListener;

        private void ResolveRefs()
        {
            if (_leftListener == null) _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_rightListener == null) _rightListener = ControllerInputListener.For(HandSide.Right);
        }
    }
}
