// ParallelepipedBuilder.cs
// Drives the 3-stage parallelepiped build in Build mode when the selected block is
// flagged IsParallelepiped. Points come from the hand set in _hand (the prefab uses
// the RIGHT hand; the box tool takes a point 0.5 m in front of it, columns/walls a
// floor ray); trigger confirms a stage, Secondary (B/Y) cancels the whole build.
// A live preview cube shows the shape.
//
//   Not started -> cursor at the laser hit; trigger places the origin (start).
//   Length/Width/Height -> drag with the laser, trigger confirms each stage.
//   After Height confirm -> the real block is spawned (scaled/oriented to the box).
//
// Ortho toggle snaps directions to world axes.
//
// Subclasses build other shapes on the same machine (BoxBuildState.Radial for
// cylinders, ExtraStage for a 4th click on tables); PreviewShape makes the live preview
// show that shape rather than a plain box.

using UnityEngine;
using VRMP.Net;
using VRMP.DebugTools;
using VRMP.Core;
using VRMP.Modes;
using VRMP.Build.Save;

namespace VRMP.Build.Parallelepiped
{
    public class ParallelepipedBuilder : MonoBehaviour, IInteractionBlocker
    {
        [Header("Input")]
        [SerializeField] private HandSide _hand = HandSide.Left;
        [SerializeField] protected ControllerInputListener _listener;
        [SerializeField] private float _triggerThreshold = 0.5f;

        [Tooltip("Build point = hand position + this distance along the hand's forward. " +
                 "No raycast is used.")]
        [SerializeField] private float _buildDistance = 0.5f;

        [Header("Preview")]
        [Tooltip("Unit cube (1x1x1, pivot center) used as the live preview.")]
        [SerializeField] private GameObject _previewPrefab;
        [SerializeField] private Material _previewMaterial;

        // The old "_heightMultiplier" is GONE. It existed to compensate for the Height
        // stage measuring hand movement while every other stage followed the aimed point;
        // now that height tracks the same point, a gain would only make it disagree with
        // Length and Width again. The serialized value stays behind harmlessly in the
        // scene and is simply ignored.

        [Header("Ortho")]
        [SerializeField] private bool _ortho = false;

        [Header("Width stage")]
        [Tooltip("If off (default), the first line stays fixed (a hinge) and width " +
                 "extends perpendicular to it. If on, the rectangle rotates around the " +
                 "start point toward the hand.")]
        [SerializeField] private bool _rotateAroundOrigin = false;

        protected readonly BoxBuildState _state = new();
        private GameObject _preview;
        protected Transform _hand2;

        /// <summary>Which hand this builder listens to. Subclasses need it to cast
        /// through HandRay, which resolves the transform and the muting rules itself.</summary>
        protected HandSide BuildHand => _hand;
        private bool _prevTrigger;
        private bool _subscribed;

        [Header("Height stage")]
        [Tooltip("Safety clamp on |height| (m), so a grazing aim can't make an absurd box.")]
        [SerializeField] private float _maxHeight = 10f;

        // Base-plane distance of the height point on the first Height frame; subtracted so
        // entering the stage never jumps.
        private float _heightZero;
        private bool _heightTracking;

        // Last valid build point (for FreezeOnMiss behaviour).
        private Vector3 _lastPoint;
        private bool _hasLastPoint;

        // On a miss: false = hide & block (columns), true = freeze at the last valid
        // point (walls). Subclasses override.
        protected virtual bool FreezeOnMiss => false;

        // Height-stage rule for free cylinders (cup): the top follows the aimed point and
        // the axis tilts toward it, instead of the height being projected onto a fixed
        // Dir3. Subclasses that set BoxBuildState.Radial without FlatBase turn it on.
        protected virtual bool FreeAxisHeight => false;

        // Per-frame hook for subclasses to configure the geometry state
        // (e.g. walls set FixedWidth, floor-anchored tools set FlatBase).
        protected virtual void ConfigureState(BoxBuildState state) { }

        // virtual, and subclasses MUST call base: Unity only invokes the most-derived
        // OnEnable/OnDisable, so a subclass declaring its own would silently drop the
        // Secondary-button subscription that cancels a build.
        protected virtual void OnEnable()
        {
            ResolveRefs();
            Subscribe();
            InteractionPermissions.Register(this);
        }

        protected virtual void OnDisable()
        {
            if (_subscribed && _listener != null) _listener.OnButtonChanged -= HandleButton;
            _subscribed = false;
            InteractionPermissions.Unregister(this);
            _canAct = false;
        }

        // --- IInteractionBlocker: one press, one intent ---
        //
        // The right trigger is also SelectionController's click and GrabHand's
        // duplicate-drag. While this tool CAN act — a shape is under way, or the point
        // the next click would drop is valid — the press belongs to building, so it must
        // not also select (on release) or clone (on hold + move) whatever the ray rests
        // on. That used to happen: one click started a new box AND selected the old cube
        // under the ray. With no valid point (a column aimed off the floor) the trigger
        // selects as usual, the same rule BuildManager applies to its ghost.
        //
        // Answered from OWN FIELDS only, cached in Update. IsActive() would go through
        // InBuildMode -> Allows(SpawnBlock), which polls every blocker including this
        // one: the closed cycle WallBuilder.IsBlocking warns about.
        public virtual bool IsBlocking =>
            _wasActive && (_state.Stage != BoxStage.Idle || ChainPending || _canAct);

        public virtual bool Forbids(InteractionAction action) =>
            action == InteractionAction.SelectForEdit ||
            action == InteractionAction.Duplicate;

        // The trigger would act this frame (set in Update once the point is known good).
        private bool _canAct;

        private void Update()
        {
            ResolveRefs();
            _canAct = false;   // proven again below, once the point is good

            // Going inactive (another block armed, mode left) drops the build in progress.
            // OnDeactivated lets a subclass drop what _state does not cover — for walls
            // that is the chain anchor, which would otherwise survive the trip and weld
            // the next run onto a wall from the last one.
            if (!IsActive())
            {
                if (_wasActive) { OnDeactivated(); _wasActive = false; }
                HidePreview(); _state.Reset(); return;
            }
            _wasActive = true;
            if (_hand2 == null) return;

            // ORTHO is driven by the shared OrthoAxes (the ORTHO button). Fall back to
            // the local _ortho flag if no OrthoAxes is present. Snapping aligns to the
            // ortho frame's axes.
            var ortho = VRMP.Core.GameContext.Get<VRMP.Build.Ortho.OrthoAxes>();
            if (ortho != null)
            {
                _state.Ortho = ortho.OrthoEnabled;
                _state.OrthoAxisX = ortho.AxisX;
                _state.OrthoAxisY = ortho.AxisY;
                _state.OrthoAxisZ = ortho.AxisZ;
            }
            else
            {
                _state.Ortho = _ortho;
            }

            _state.RotateAroundOrigin = _rotateAroundOrigin;
            ConfigureState(_state); // subclass hook (e.g. walls set FixedWidth/FlatBase)

            // Get the horizontal (origin/length/width) build point. Subclasses may fail
            // to produce one (e.g. columns need a valid floor hit) — then hide & block.
            // The Height stage doesn't use this point at all.
            bool needPoint = _state.Stage != BoxStage.Height && _state.Stage != BoxStage.Extra;
            bool hasPoint = TryGetBuildPoint(out Vector3 point);

            // Hand aimed at the build menu: the UI owns this ray. Handled before the
            // miss branch below because FreezeOnMiss (walls) treats a miss as "keep the
            // last good point and stay placeable" — which over UI would still let a
            // segment be committed through the panel. Here we always hide and block.
            // Only while no build is in progress: a wall already being dragged must not
            // be abandoned just because the ray swept across the menu mid-drag.
            //
            // Deliberately the MenuUI rule alone, not HandRay.Blocked: the Reach rule
            // already reaches this path through TryGetBuildPoint returning false, and
            // routing it here too would hide the preview where today it freezes.
            if (needPoint && _state.Stage == BoxStage.Idle && !ChainPending &&
                VRMP.Build.HandRay.BlockReason(BuildHand) == VRMP.Build.RayBlockReason.MenuUI)
            {
                HidePreview();
                _prevTrigger = _listener != null && _listener.Trigger >= _triggerThreshold;
                return;
            }

            if (needPoint && !hasPoint)
            {
                if (FreezeOnMiss && _hasLastPoint)
                {
                    // Walls: freeze at the last valid point (preview stays, point stops).
                    point = _lastPoint;
                }
                else
                {
                    // Columns: hide preview and block the trigger until we hit again.
                    HidePreview();
                    _prevTrigger = _listener != null && _listener.Trigger >= _triggerThreshold;
                    return;
                }
            }
            else if (hasPoint)
            {
                _lastPoint = point;
                _hasLastPoint = true;
            }

            // Last chance to bend the point (MAGNET). Done here, on the single local
            // that feeds BOTH the preview (UpdatePoint below) and the commit (OnTrigger),
            // so one adjustment covers both and they can never disagree.
            point = AdjustBuildPoint(point, _state);

            // Tell the red cursor where this tool is REALLY acting. Published after the
            // magnet so the dot sits exactly where the block will land — this is the whole
            // point: the cursor used to run its own probe on a wider mask and draw itself
            // metres further away, on a surface the build was never going to use.
            //
            // Not during Height: that stage reads its own point (TryGetHeightPoint) and
            // reports it there, so the cursor marks the point the box top follows.
            if (needPoint) VRMP.Build.HandCursorTarget.Report(BuildHand, point);

            // Past every early return: the next trigger edge WILL start or confirm.
            _canAct = true;

            // Trigger edge: place origin or confirm a stage.
            // The input gate only guards STARTING a build (Idle): a block picked a moment
            // ago holds it shut so the selecting trigger can't also drop an origin. Once a
            // box is underway its stages must confirm regardless, or the gate would eat a
            // corner mid-build.
            bool trig = _listener != null && _listener.Trigger >= _triggerThreshold;
            bool gated = _state.Stage == BoxStage.Idle && VRMP.Core.InputGate.Blocked;
            if (trig && !_prevTrigger && !gated) OnTrigger(point);
            _prevTrigger = trig;

            // Feed the live input and refresh preview.
            if (_state.Stage == BoxStage.Idle)
            {
                _heightTracking = false;
                ShowCursor(point);
            }
            else if (_state.Stage == BoxStage.Extra)
            {
                // The 4th click (tables): the subclass measures its own parameter.
                _heightTracking = false;
                UpdateExtraStage(_state);
                ShowBoxPreview();
            }
            else if (_state.Stage == BoxStage.Height && FreeAxisHeight)
            {
                // Free cylinder: the aimed point IS the top centre. No zeroing — the
                // point is absolute, so there is no stage-entry jump to hide.
                if (TryGetHeightPoint(out Vector3 top))
                {
                    _state.SetAxis(top);
                    VRMP.Build.HandCursorTarget.Report(BuildHand, top);
                }
                ShowBoxPreview();
            }
            else if (_state.Stage == BoxStage.Height)
            {
                // Height is the aimed point's signed distance from the BASE PLANE, along
                // Dir3 — the same "project the point onto the edge" rule Length and Width
                // use, so all three stages answer the hand identically.
                //
                // It used to be the world-Y travel of a separately derived point. That broke
                // twice over: a tilted base grows along a Dir3 that is NOT vertical (raise
                // the hand, the box went sideways — or backwards, by the sign of a normal
                // that was nearly horizontal), and the derived point (ray vs a cylinder
                // round the hand, D·tan(pitch)) moved at a different rate to the build
                // point and exploded near vertical.
                //
                // No point this frame (aiming straight up, or away): keep the last height
                // rather than snapping to zero.
                if (TryGetHeightPoint(out Vector3 hp))
                {
                    float h = Vector3.Dot(hp - _state.Origin, _state.Dir3);

                    // Zeroed on the first frame so entering the stage never jumps: the
                    // point at confirm sits on the base (± snapping, uneven floor).
                    if (!_heightTracking) { _heightZero = h; _heightTracking = true; }

                    _state.SetHeight(Mathf.Clamp(h - _heightZero, -_maxHeight, _maxHeight));
                    VRMP.Build.HandCursorTarget.Report(BuildHand, hp);
                }
                ShowBoxPreview();
            }
            else
            {
                _heightTracking = false;
                _state.UpdatePoint(point);
                ShowBoxPreview();
            }
        }

        private void OnTrigger(Vector3 point)
        {
            if (_state.Stage == BoxStage.Idle)
            {
                _state.Begin(point); // origin placed, start Length
                OnBoxStarted();
                VRMP.Build.Fx.ActionSfx.BuildStep(point);
                return;
            }

            // Every confirmed stage is a step, the last one included (the block appears).
            // Taken before Confirm/FinishBox, which reset the state.
            Vector3 at = _state.Center;
            if (_state.Confirm()) // returns true when Height confirmed -> done
                FinishBox();
            VRMP.Build.Fx.ActionSfx.BuildStep(at);
        }

        /// <summary>
        /// True while a box is part-way through being drawn. CancelOrDeleteController
        /// checks this so the Secondary button cancels the build instead of deleting
        /// something — this builder handles its own cancel in HandleButton below.
        ///
        /// ChainPending widens it: between two segments of a wall chain the stage is Idle
        /// for a frame, and a B/Y landing exactly then would fall through to "stop
        /// building" instead of cancelling the segment.
        /// </summary>
        public bool HasPendingAction => IsActive() && (_state.Stage != BoxStage.Idle || ChainPending);

        /// <summary>Subclass hook: is a multi-segment build in progress?</summary>
        protected virtual bool ChainPending => false;

        // Read-only views for the controller hints (UITutorial/ControlContextResolver).
        public bool Armed => IsActive();
        public BoxStage Stage => _state.Stage;
        public bool InChain => ChainPending;

        /// <summary>
        /// Subclass hook: should B/Y also put the block back, not just cancel the shape?
        ///
        /// Default false — a cancelled column leaves the tool armed, so the next trigger
        /// starts a fresh one without a trip to the palette.
        /// </summary>
        protected virtual bool DisarmOnCancel => false;

        // Edge-detects the transition into inactive, so OnDeactivated fires once rather
        // than every frame the tool sits unarmed.
        private bool _wasActive;

        /// <summary>
        /// Subclass hook: the tool just stopped being active. Drop any in-flight state
        /// that outlives _state.Reset().
        /// </summary>
        protected virtual void OnDeactivated() { }

        // Secondary (B/Y) abandons the WHOLE box being drawn, in one press.
        //
        // It used to unwind one stage per press (Height -> Width -> Length -> Idle), so
        // giving up on a wall took two presses and a chained wall three. Stepping back a
        // stage is not what the button is for: nothing re-drives an earlier stage from a
        // half-built box, so the intermediate states were just clicks between the player
        // and "stop". One press now clears the lot.
        private void HandleButton(string name, bool pressed)
        {
            if (!pressed || name != "Secondary" || !IsActive()) return;

            // Every other Secondary handler gates on this (CancelOrDeleteController,
            // ModeTransitionController, RoomPositioner); this one did not, which only went
            // unnoticed while the press could never disarm the tool. BlockMenuButton holds
            // the gate for 0.1 s after a palette pick, so without this a B landing in that
            // window would throw the block away immediately after choosing it.
            if (InputGate.Blocked) return;

            bool pending = _state.Stage != BoxStage.Idle || ChainPending;

            // Nothing in flight and this tool stays armed on cancel: the press belongs to
            // CancelOrDeleteController (stop building / delete).
            if (!pending && !DisarmOnCancel) return;

            // Guarded, so a press with nothing drawn does not pointlessly churn the
            // preview and the build state.
            if (pending) CancelBuild();

            // DISARM IN THE SAME PRESS (walls).
            //
            // Cancelling the segment alone LOOKED like disarming — preview gone, chain
            // ended — but the block stayed in hand, so the next trigger silently started
            // another wall, typically while the player was selecting an existing one.
            if (DisarmOnCancel)
            {
                GameContext.Get<BuildManager>()?.ClearBlock();

                // SPEND THE PRESS, or disarming becomes a delete.
                //
                // CancelOrDeleteController is a separate subscriber on this same button and
                // decides what to do by POLLING state: with the block now gone it sees
                // "not building, nothing pending" and falls through to deleting whatever
                // the ray is on — so a player who merely put the wall tool away would lose
                // the wall they were looking at. Today that is masked because it happens to
                // run before this handler (its component sits earlier in
                // "- Scripts -.prefab"), but delegate order follows component order and is
                // not enforced anywhere.
                //
                // Gating the input makes the press spent regardless of order: that
                // controller checks InputGate.Blocked first thing. It is the same mechanism
                // its own "stop building" branch uses.
                InputGate.Trigger();
            }
        }

        /// <summary>
        /// Drop the box in progress entirely and stop any multi-segment chain, leaving the
        /// tool armed so the next trigger starts a fresh one. Subclasses extend this to
        /// clear their own in-flight state (WallBuilder ends the chain here).
        /// </summary>
        protected virtual void CancelBuild()
        {
            _state.Reset();
            HidePreview();
            _hasLastPoint = false;
        }

        private void FinishBox()
        {
            var block = CurrentBlock();
            if (block == null || block.Prefab == null) { _state.Reset(); HidePreview(); return; }

            // Parent under the world pivot so it moves/rotates with the room.
            var go = Instantiate(block.Prefab, _state.Center, _state.Rotation, WorldPivot.Root);
            go.transform.localScale = _state.Size;

            var tag = go.GetComponent<PlacedBlockTag>();
            if (tag == null) tag = go.AddComponent<PlacedBlockTag>();
            tag.BlockId = block.Id;

            OnBlockPlaced(go, block); // subclass hook (e.g. WallBuilder adds WallTag)

            // Undo. Recorded, not executed — the object already exists. SpawnedBlockCommand
            // deactivates rather than destroys, so redo brings it back with its size,
            // components and any openings intact; PlaceBlockCommand cannot do that because
            // it re-instantiates a bare prefab and has nowhere to put the scale.
            GameContext.Get<VRMP.Core.Undo.UndoManager>()?
                .Record(new Commands.SpawnedBlockCommand(go));

            _state.Reset();
            HidePreview(); // ready to build another
        }

        // Called after a block is spawned; subclasses can add extra components.
        protected virtual void OnBlockPlaced(GameObject placed, BlockDefinition block) { }

        /// <summary>Subclass hook: the trigger just placed a fresh origin from Idle. Not
        /// called for a wall chain's follow-on segments — those begin in UpdateChain.</summary>
        protected virtual void OnBoxStarted() { }

        /// <summary>Subclass hook for BoxBuildState.ExtraStage: measure the 4th
        /// parameter this frame and feed it through state.SetExtra.</summary>
        protected virtual void UpdateExtraStage(BoxBuildState state) { }

        /// <summary>The shape the live preview takes. Box = the plain preview cube.</summary>
        protected virtual BlockShape PreviewShape => BlockShape.Box;

        /// <summary>The shape parameter the preview shows (metres, see ShapeMesh).</summary>
        protected virtual float PreviewParam => 0f;

        // --- Preview ---
        private void EnsurePreview()
        {
            if (_preview != null) return;
            _preview = _previewPrefab != null
                ? Instantiate(_previewPrefab)
                : GameObject.CreatePrimitive(PrimitiveType.Cube);

            foreach (var c in _preview.GetComponentsInChildren<Collider>()) c.enabled = false;
            if (_previewMaterial != null)
                foreach (var r in _preview.GetComponentsInChildren<Renderer>())
                    r.sharedMaterial = _previewMaterial;
        }

        private void ShowCursor(Vector3 p)
        {
            EnsurePreview();
            _preview.SetActive(true);
            _preview.transform.position = p;
            _preview.transform.rotation = Quaternion.identity;
            _preview.transform.localScale = Vector3.one * 0.05f; // small cursor
            ApplyPreviewShape();
        }

        private void ShowBoxPreview()
        {
            EnsurePreview();
            _preview.SetActive(true);
            _preview.transform.position = _state.Center;
            _preview.transform.rotation = _state.Rotation;
            // Avoid zero-scale so it's visible while a dimension is still 0.
            Vector3 s = _state.Size;
            s = new Vector3(Mathf.Max(s.x, 0.01f), Mathf.Max(s.y, 0.01f), Mathf.Max(s.z, 0.01f));
            _preview.transform.localScale = s;
            ApplyPreviewShape();
        }

        // Re-shape the preview to match what will be placed. The preview is per builder,
        // and only builders that report a non-Box shape ever get a ShapeMesh on it.
        private void ApplyPreviewShape()
        {
            var shape = PreviewShape;
            if (shape == BlockShape.Box) return;
            var sm = VRMP.Build.Shapes.ShapeMesh.Make(_preview, shape, PreviewParam);
            if (sm != null) sm.Refresh();
        }

        protected void HidePreview()
        {
            if (_preview != null) _preview.SetActive(false);
        }

        // --- Helpers / extension points ---

        /// <summary>
        /// The point the Height stage projects onto Dir3. Base = the build point itself
        /// (hand + forward * distance), the very point Length and Width consumed.
        /// ColumnBuilder overrides: its build point is a floor hit, which never rises.
        /// False = no usable point this frame; the height is held.
        /// </summary>
        protected virtual bool TryGetHeightPoint(out Vector3 point) => TryGetBuildPoint(out point);

        // Produce the horizontal build point. Base = hand + fixed distance, always valid.
        // Subclasses override (e.g. ColumnBuilder raycasts the floor and returns false on miss).
        protected virtual bool TryGetBuildPoint(out Vector3 point)
        {
            point = _hand2.position + _hand2.forward * _buildDistance;
            return true;
        }

        // Adjust the build point just before it is used. Base = unchanged.
        // WallBuilder overrides this for MAGNET snapping.
        protected virtual Vector3 AdjustBuildPoint(Vector3 point, BoxBuildState state) => point;

        // Active while a block this tool handles is chosen.
        // Base tool handles parallelepipeds that are NOT columns and NOT walls.
        protected virtual bool IsActive()
        {
            if (!InBuildMode()) return false;
            var block = CurrentBlock();
            return block != null && block.IsParallelepiped && !block.IsColumn && !block.IsWall &&
                   block.Shape == BlockShape.Box;
        }

        /// <summary>
        /// May this tool build right now? Building is a sub-state of MAIN (there is no
        /// Build mode any more), so this is "in Main, with a block chosen, and allowed".
        /// The chosen-block half is checked by IsActive via CurrentBlock().
        /// </summary>
        protected bool InBuildMode()
        {
            // Suspended when spawning isn't permitted (e.g. the PIN tool is active).
            if (!VRMP.Core.InteractionPermissions.Allows(VRMP.Core.InteractionAction.SpawnBlock))
                return false;

            var mgr = GameContext.Get<InteractionModeManager>();
            return mgr == null || mgr.Current == InteractionMode.Main;
        }

        protected BlockDefinition CurrentBlock() =>
            GameContext.Get<BuildManager>()?.CurrentBlock;

        private void Subscribe()
        {
            if (_subscribed || _listener == null) return;
            _listener.OnButtonChanged += HandleButton;
            _subscribed = true;
        }

        private void ResolveRefs()
        {
            if (_hand2 == null && XRRigReference.Instance != null)
                _hand2 = _hand == HandSide.Left
                    ? XRRigReference.Instance.LeftHand
                    : XRRigReference.Instance.RightHand;

            if (_listener == null)
            {
                _listener = ControllerInputListener.For(_hand);
                Subscribe();
            }
        }

        public void SetOrtho(bool on) => _ortho = on;
        public void ToggleOrtho() => _ortho = !_ortho;
    }
}
