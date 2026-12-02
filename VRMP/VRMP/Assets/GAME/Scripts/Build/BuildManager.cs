// BuildManager.cs
// Drives block building. The build menu calls SelectBlock(...), which shows a
// translucent ghost of the chosen block where the RIGHT hand's ray hits (aligned to the
// surface normal). Pressing the RIGHT trigger places a real block at the ghost's pose;
// the block stays selected so you can place more.
//
// The right trigger is also SelectionController's click and GrabHand's duplicate-drag.
// While the ghost sits on a surface the press belongs to placement, so BuildManager
// forbids those two (IInteractionBlocker) — otherwise placing a block on top of another
// would also select the one underneath.
//
// BUILDING IS NOT A MODE.
// It is a sub-state of Main — exactly like having something selected for editing.
// "Am I building?" is simply "is a block currently chosen?" (CurrentBlock != null).
// That is what lets you pick a different block, or grab and edit an existing object,
// without first leaving anything. ClearBlock() stops building.
//
// Put one in the scene. Assign the ghost material (translucent) and the surface mask.

using UnityEngine;
using VRMP.Net;
using VRMP.Modes;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public class BuildManager : MonoBehaviour, VRMP.Core.IInteractionBlocker
    {
        [Header("Ghost (preview)")]
        [Tooltip("Translucent material applied to the ghost preview.")]
        [SerializeField] private Material _ghostMaterial;

        [Header("Placement ray (right hand)")]
        [SerializeField] private LayerMask _surfaceMask = ~0;
        [SerializeField] private float _maxDistance = 20f;

        [Header("Placement input")]
        [Tooltip("Right-hand listener. Trigger places the block. Auto-found if empty.")]
        [SerializeField] private ControllerInputListener _listener;
        [SerializeField] private float _triggerThreshold = 0.5f;

        public BlockDefinition CurrentBlock { get; private set; }

        private GameObject _ghost;
        private bool _triggerWasPressed;

        // Not serialized on purpose: a field added now would load as 0 (= Left) from the
        // already-saved prefab, silently putting building back on the left hand.
        private const HandSide Hand = HandSide.Right;

        private void OnEnable()
        {
            VRMP.Core.GameContext.Register(this);
            VRMP.Core.InteractionPermissions.Register(this);
        }

        private void OnDisable()
        {
            VRMP.Core.GameContext.Unregister(this);
            VRMP.Core.InteractionPermissions.Unregister(this);
        }

        // ONE PRESS, ONE INTENT, while something is being built.
        //
        //  Duplicate — forbidden for the whole time a block/opening is armed (and building
        //              is live: PIN / GROUP suspend it, and GROUP's own clone must keep
        //              working). Cloning the thing under the ray with the very trigger that
        //              is also starting a new shape made one press do two things.
        //  Select    — forbidden only while the trigger WILL place (the ghost sits on a
        //              surface). With no valid ghost the trigger selects as usual.
        //              The parallelepiped builders answer the same question for their
        //              own tools (ParallelepipedBuilder.IsBlocking).
        //
        // _buildLive is a field cached in Update, NOT recomputed here: computing it needs
        // Allows(SpawnBlock), which polls every blocker including this one — a closed
        // cycle (see WallBuilder.IsBlocking).
        public bool IsBlocking => _buildLive || GhostOnSurface;

        public bool Forbids(VRMP.Core.InteractionAction action) =>
            action == VRMP.Core.InteractionAction.Duplicate ||
            (action == VRMP.Core.InteractionAction.SelectForEdit && GhostOnSurface);

        // Only while the ghost is actually on a surface: then the trigger WILL place.
        private bool GhostOnSurface =>
            _ghostValid && _ghost != null && _ghost.activeSelf &&
            CurrentBlock != null && !CurrentBlock.IsParallelepiped;

        // Whether the ghost is currently on a valid surface (safe to place).
        private bool _ghostValid;

        // Building is live this frame: something armed, in Main, spawning permitted.
        private bool _buildLive;

        /// <summary>Read-only: the ghost is on a surface, so the trigger will place (hints).</summary>
        public bool GhostValid => GhostOnSurface;

        /// <summary>
        /// The opening (window/door) currently chosen from the palette, or null.
        /// Openings are ordinary palette items, not a mode: OpeningController just reads
        /// this to know whether it is armed.
        /// </summary>
        public VRMP.Build.Openings.OpeningDefinition CurrentOpening { get; private set; }

        /// <summary>True while anything is chosen to place — a block OR an opening.</summary>
        public bool IsBuilding => CurrentBlock != null || CurrentOpening != null;

        /// <summary>
        /// Called by the build menu UI. Picks a block to build. Switching to another
        /// block mid-build just replaces this one — there is no mode to leave first.
        /// </summary>
        public void SelectBlock(BlockDefinition block)
        {
            if (block == null || block.Prefab == null) return;

            CurrentBlock = block;
            CurrentOpening = null;   // blocks and openings are mutually exclusive

            // Parallelepiped blocks are handled by ParallelepipedBuilder, not the ghost.
            if (!block.IsParallelepiped)
                BuildGhost(block);
            else if (_ghost != null)
                _ghost.SetActive(false); // switching cube -> wall must not strand a ghost
        }

        /// <summary>
        /// Called by the openings palette. Picks a window/door to cut. Same contract as
        /// SelectBlock — swapping between a block and an opening needs no mode change.
        /// </summary>
        public void SelectOpening(VRMP.Build.Openings.OpeningDefinition opening)
        {
            if (opening == null) return;

            CurrentOpening = opening;
            CurrentBlock = null;

            // No ghost for openings — the corners are marked on a wall instead.
            if (_ghost != null) { Destroy(_ghost); _ghost = null; }
            _ghostValid = false;
        }

        /// <summary>Stop building. The ghost disappears and the trigger goes back to
        /// selecting/grabbing.</summary>
        public void ClearBlock()
        {
            CurrentBlock = null;
            CurrentOpening = null;
            if (_ghost != null) Destroy(_ghost);
            _ghost = null;
            _ghostValid = false;
            _buildLive = false;
            _triggerWasPressed = false;
        }

        private void Update()
        {
            var mgr = VRMP.Core.GameContext.Get<InteractionModeManager>();

            // Building lives inside Main now: a block being chosen IS the build state.
            // Spawning is still suspended when not permitted (e.g. the PIN tool is active).
            bool inBuild = IsBuilding &&
                           (mgr == null || mgr.Current == InteractionMode.Main) &&
                           VRMP.Core.InteractionPermissions.Allows(VRMP.Core.InteractionAction.SpawnBlock);
            _buildLive = inBuild;

            // OpeningController owns the flow while an opening is armed — no ghost, and
            // the trigger belongs to corner-marking.
            if (CurrentOpening != null)
            {
                if (_ghost != null) _ghost.SetActive(false);
                _triggerWasPressed = false;
                return;
            }

            // The parallelepiped tool owns the flow for its blocks; stay out of the way.
            if (CurrentBlock != null && CurrentBlock.IsParallelepiped)
            {
                if (_ghost != null) _ghost.SetActive(false);
                _triggerWasPressed = false;
                return;
            }

            // Clean up ghost when leaving Build.
            if (!inBuild)
            {
                if (_ghost != null) _ghost.SetActive(false);
                _triggerWasPressed = false;
                return;
            }

            UpdateGhost();
            HandlePlacementInput();
        }

        private void HandlePlacementInput()
        {
            ResolveRefs();
            if (_listener == null) return;

            bool pressed = _listener.Trigger >= _triggerThreshold;
            // Place on trigger press edge, only when the ghost sits on a valid surface
            // and the input gate is open (a block chosen a moment ago holds it shut, so
            // the trigger that picked it can't immediately place one).
            // _triggerWasPressed still tracks during the lockout, so a held trigger is
            // consumed rather than firing the instant the gate opens.
            if (pressed && !_triggerWasPressed && _ghostValid && !VRMP.Core.InputGate.Blocked)
                PlaceBlock();
            _triggerWasPressed = pressed;
        }

        // Spawn the real block at the ghost's pose. Stays in Build for placing more.
        private void PlaceBlock()
        {
            if (CurrentBlock == null || CurrentBlock.Prefab == null || _ghost == null) return;

            var cmd = new Commands.PlaceBlockCommand(
                CurrentBlock, _ghost.transform.position, _ghost.transform.rotation);

            // Route through undo history if available; otherwise place directly.
            var undo = VRMP.Core.GameContext.Get<VRMP.Core.Undo.UndoManager>();
            if (undo != null) undo.Execute(cmd);
            else cmd.Execute();

            Fx.ActionSfx.BuildStep(_ghost.transform.position);
        }

        private void ResolveRefs()
        {
            if (_listener != null) return;
            _listener = ControllerInputListener.For(Hand);
        }

        private void UpdateGhost()
        {
            if (_ghost == null) return;

            // HandRay covers every reason this ray must stand down: no rig yet, the hand
            // is close enough to grab by touch (its ray would report what is BEHIND the
            // object), or it is pointing at the build menu (the ray belongs to the UI, not
            // to the world behind the panel).
            //
            // Clearing _ghostValid is what stops the trigger from placing — hiding the
            // ghost alone would only make the block appear from nowhere.
            var probe = VRMP.Build.HandRay.Cast(Hand, _surfaceMask, _maxDistance);
            var ray = probe.Ray;
            if (probe.Usable)
            {
                var hit = probe.Hit;

                // Never place a block on an existing opening. Without this the two
                // possible outcomes are both wrong: the block either sits on a marker box
                // that disappears with the edit toggle, leaving it floating in the hole,
                // or the ray passes through the hole entirely and drops the block onto
                // whatever happens to be behind the wall.
                if (VRMP.Build.Openings.OpeningDecoration.IsMarkerInFront(
                        ray, hit.distance, _maxDistance))
                {
                    _ghost.SetActive(false);
                    _ghostValid = false;
                    return;
                }

                if (!_ghost.activeSelf) _ghost.SetActive(true);
                _ghost.transform.position = hit.point;
                // Sit on the surface, aligned to its normal (up = normal).
                _ghost.transform.rotation = Quaternion.FromToRotation(Vector3.up, hit.normal);
                _ghostValid = true;

                // Keep the red cursor on the ghost. Without this the cursor runs its own
                // probe and can sit somewhere the ghost was rejected (e.g. past an opening
                // marker), pointing at a placement that will not happen.
                VRMP.Build.HandCursorTarget.Report(Hand, hit.point);
            }
            else
            {
                _ghost.SetActive(false);
                _ghostValid = false;
            }
        }

        private void BuildGhost(BlockDefinition block)
        {
            if (_ghost != null) Destroy(_ghost);

            _ghost = Instantiate(block.Prefab);
            _ghost.name = $"[Ghost] {block.DisplayName}";

            // Ghosts shouldn't collide or be hit by rays.
            foreach (var col in _ghost.GetComponentsInChildren<Collider>())
                col.enabled = false;

            // Swap all renderers to the translucent ghost material.
            if (_ghostMaterial != null)
            {
                foreach (var r in _ghost.GetComponentsInChildren<Renderer>())
                {
                    var mats = new Material[r.sharedMaterials.Length];
                    for (int i = 0; i < mats.Length; i++) mats[i] = _ghostMaterial;
                    r.sharedMaterials = mats;
                }
            }

            _ghost.SetActive(false);
        }
    }
}
