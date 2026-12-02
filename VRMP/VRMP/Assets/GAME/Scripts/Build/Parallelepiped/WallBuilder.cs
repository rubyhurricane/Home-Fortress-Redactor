// WallBuilder.cs
// Builds WALLS in a SINGLE stage: floor-anchored like columns (points from the
// inherited floor raycast), but BOTH width (thickness) and height are fixed.
// Flow: trigger = start, drag the line along the floor, trigger = end -> the wall
// is placed at fixed thickness and fixed height, growing up from the floor.
//
// On a raycast miss the point FREEZES at the last valid position (preview stays)
// instead of hiding, so drawing along a floor edge doesn't flicker.
//
// CHAINS ARE THE ONLY MODE. Each trigger click starts the next wall from the previous
// wall's far end, joined to it, so walls are drawn as a connected run: click, click,
// click. B/Y ends the run (and drops a half-drawn segment with it).
//
// Building single walls used to be the default, with chains held behind the grip. That
// split is gone: a lone wall is just a run you stopped after one segment, so the grip
// no longer means anything here and the flag that tracked it is gone too. What remains
// is _chainAnchor — where the next segment starts — and "no anchor" simply means the
// next click begins a fresh run.
//
// Activates for blocks flagged IsParallelepiped + IsWall.

using UnityEngine;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Net;

namespace VRMP.Build.Parallelepiped
{
    public class WallBuilder : ColumnBuilder
    {
        [Header("Wall")]
        [Tooltip("Fixed wall thickness.")]
        [SerializeField] private float _thickness = 0.1f;
        [Tooltip("Starting wall height (persists and is adjustable with left stick Y).")]
        [SerializeField] private float _height = 2.3f;
        [Tooltip("Height change speed (m/sec at full left stick Y).")]
        [SerializeField] private float _heightAdjustSpeed = 1.5f;
        [SerializeField] private float _minHeight = 0.3f;
        [SerializeField] private float _maxHeight = 6f;
        [SerializeField] private float _stickDeadzone = 0.15f;

        // Current (persistent) height, adjusted live by the left stick while building.
        private float _currentHeight;
        private ControllerInputListener _leftListener;

        // --- Chain state ---
        // There is no chain FLAG any more: chaining is what building a wall IS, so the
        // only state left is where the next segment starts from. A null anchor simply
        // means "this is the first segment", not "chaining is off".
        private Vector3? _chainAnchor;    // far end of the last placed segment (centreline)
        private WallDataTag _chainPrevWall;   // so the next segment can be joined to it
        private int _chainPrevEnd;            // which end of it the anchor is (0=A, 1=B)

        // B/Y must still read as "there is something to back out of" between segments,
        // when the stage is momentarily Idle but a chain is mid-flight.
        protected override bool ChainPending => _chainAnchor.HasValue;

        // A wall's B/Y always empties the hand, in ONE press.
        //
        // Cancelling the segment alone looked like disarming — the preview vanished and
        // the chain ended — but the wall stayed armed, so the next trigger silently began
        // building again, typically while the player was selecting an existing wall. One
        // press now means "I am done drawing walls".
        //
        // Walls only: a column or a plain box keeps the two-press shape, where the first
        // press abandons the shape and leaves the tool ready for another.
        protected override bool DisarmOnCancel => true;

        // --- IInteractionBlocker ---
        // While a wall is armed in the palette the hand is drawing walls, so grabbing and
        // duplicate-drag must stand down: both ride the same buttons and would fire on
        // the clicks meant for the run. The chain no longer uses the grip itself, but a
        // hand that is mid-run still must not grab the wall it just placed.
        //
        // ⚠ Must NOT go through IsActive(): that calls InBuildMode(), which asks
        // InteractionPermissions.Allows(SpawnBlock), which polls every blocker — including
        // this one. Allows -> IsBlocking -> IsActive -> InBuildMode -> Allows is a closed
        // cycle that overflowed the stack on the first frame, before a single log line.
        //
        // A blocker must answer from its OWN state only. The chosen-block half of
        // IsActive() is exactly that, and it is the half that matters here: the grip
        // belongs to chain-building precisely while a wall is armed in the palette.
        //
        // Selection stands down too. Each click places a segment on the PRESS, and
        // SelectionController selects on the RELEASE — by then the ray usually rests on
        // the wall that click just placed, so it got selected and the sticks went on to
        // rotate/scale it. While drawing, the only thing in focus is the rubber segment.
        //
        // Overrides the base builder's "only while the tool can act" rule: a wall keeps
        // all three standing down for as long as it is armed.
        public override bool IsBlocking
        {
            get
            {
                var block = CurrentBlock();
                return block != null && block.IsParallelepiped && block.IsWall;
            }
        }

        public override bool Forbids(InteractionAction action) =>
            action == InteractionAction.Drag ||
            action == InteractionAction.Duplicate ||
            action == InteractionAction.SelectForEdit;

        // Starting a run drops whatever was selected beforehand, or the sticks would keep
        // turning that object while the left Y is also setting the new walls' height.
        // A GROUP tool's set is its own to manage, so it is left alone.
        protected override void OnBoxStarted()
        {
            // The first click of a run fixes which floor the whole run is built on.
            if (_buildLevel == null) _buildLevel = _hitLevel;

            if (VRMP.Modes.SelectionController.MultiSelectOwned) return;
            GameContext.Get<VRMP.Modes.SelectionController>()?.ClearSelection();
        }

        private void Awake() => _currentHeight = _height;

        // base registers this builder with InteractionPermissions and keeps the B/Y
        // subscription alive.
        protected override void OnDisable()
        {
            base.OnDisable();
            EndChain();
        }

        // Freeze at the last valid floor point on a miss (instead of hiding).
        protected override bool FreezeOnMiss => true;

        // The wall's base ray sees the FLOOR layer only. The serialized mask is ~0 from the
        // scene, so aimed at a table or at the side of another wall the ray landed there,
        // and the new wall started at that height — floating, or on top of the furniture.
        // Now it passes through them and lands on the floor behind.
        protected override LayerMask FloorMask => DraggableGrounded.DefaultFloorMask;

        // The ray only tells us WHERE the player points. How high the floor is there comes
        // from the floor itself: its collider is re-cooked only when a brush stroke ends,
        // so the ray's Y can lag the floor the player sees.
        //
        // WHICH FLOOR. The ray's hit says which storey the player is pointing at; that is
        // remembered for the whole run (_buildLevel, set on the first click), and every
        // point's height comes from THAT storey. Aiming at a slab above can no longer lift
        // the next wall onto it: its X/Z are taken, its height is not. A point that is off
        // the run's own floor is a miss (the builder freezes on the last good point).
        private VRMP.Floor.FloorLevel _hitLevel;      // floor under the ray this frame
        private VRMP.Floor.FloorLevel _buildLevel;    // floor this run is being built on

        // The floor this wall is being built on: the run's, else the one under the ray. Used to
        // keep the magnet from offering walls on another storey.
        private VRMP.Floor.FloorLevel BuildFloor => _buildLevel != null ? _buildLevel : _hitLevel;

        protected override bool TryGetBuildPoint(out Vector3 point)
        {
            if (!base.TryGetBuildPoint(out point)) { _hitLevel = null; return false; }

            _hitLevel = LastFloorCollider != null
                ? LastFloorCollider.GetComponentInParent<VRMP.Floor.FloorLevel>()
                : null;

            // The run's floor may have been removed since (undo of a storey, a load).
            if (_buildLevel != null && !_buildLevel.isActiveAndEnabled) _buildLevel = null;

            var level = _buildLevel != null ? _buildLevel : _hitLevel;
            float y;
            if (level != null)
            {
                if (VRMP.Floor.FloorProbe.TryHeightOn(level, point, out y)) point.y = y;
                else if (_buildLevel != null) return false;
            }
            else if (VRMP.Floor.FloorProbe.TryHeightAt(point, point.y + 0.3f, out y))
            {
                point.y = y;
            }
            return true;
        }

        // Active for wall-flagged blocks.
        protected override bool IsActive()
        {
            if (!InBuildMode()) return false;
            var block = CurrentBlock();
            return block != null && block.IsParallelepiped && block.IsWall;
        }

        // Fixed thickness AND fixed (current) height -> one-step build. Flat base.
        protected override void ConfigureState(BoxBuildState state)
        {
            base.ConfigureState(state); // FlatBase from ColumnBuilder

            // Left stick Y adjusts the persistent height while building.
            AdjustHeightFromStick();

            UpdateChain(state);

            state.FixedWidth  = Mathf.Max(0.001f, _thickness);
            state.FixedHeight = Mathf.Max(0.001f, _currentHeight);

            // MAGNET: hold a snapped START on the neighbour's endpoint. Origin is a
            // CORNER, so the centreline sits Dir2*(Width/2) away from it — and that
            // offset swings as the wall turns, so the origin is re-derived every frame.
            // Runs before the point is fetched and fed in, which is exactly when the
            // state's Dir2/Width are the ones UpdateLength last settled on.
            if (_pendingStart.HasValue && state.Stage == BoxStage.Length)
                state.SetOrigin(_pendingStart.Value - state.Dir2 * (state.Width * 0.5f));
        }

        // --- CHAIN -----------------------------------------------------------------

        /// <summary>
        /// Seed each new segment from the previous one's far end, so trigger clicks walk a
        /// connected run of walls. The first click has no anchor yet and just places an
        /// origin like any build.
        /// </summary>
        private void UpdateChain(BoxBuildState state)
        {
            if (_chainAnchor.HasValue && state.Stage == BoxStage.Idle)
            {
                state.Begin(_chainAnchor.Value);

                // Begin takes a CORNER but the anchor is a centreline point, and Dir2 is
                // not known until the wall has a direction. _pendingStart + the
                // re-anchoring below fixes that from the next frame on — the same proven
                // path the magnet's Idle branch already uses.
                _pendingStart = _chainAnchor;
            }
        }

        // Disarming the wall (or leaving Main) ends the run: coming back should start a
        // fresh one, not resume from a wall placed before the detour.
        protected override void OnDeactivated()
        {
            EndChain();
            _pendingStart = null;
            _snapStartWall = null; _snapStartEnd = -1;
            _snapEndWall = null;   _snapEndEnd = -1;
        }

        /// <summary>Forget where the run was, so the next trigger starts a fresh one.</summary>
        private void EndChain()
        {
            _chainAnchor = null;
            _chainPrevWall = null;
            _buildLevel = null;       // the next run chooses its floor afresh
        }

        /// <summary>
        /// B/Y abandons the segment AND the chain in one press. Without ending the chain
        /// here the anchor would survive the cancel and the next trigger would start a new
        /// segment welded to the wall the player just gave up on — which is what made
        /// backing out of a chain take a third press.
        /// </summary>
        protected override void CancelBuild()
        {
            base.CancelBuild();
            EndChain();

            // A snap latched mid-segment must not outlive it, or the next wall would be
            // joined to whatever this one had been reaching for.
            _pendingStart = null;
            _snapStartWall = null; _snapStartEnd = -1;
            _snapEndWall = null;   _snapEndEnd = -1;
        }

        // --- MAGNET ---------------------------------------------------------------
        // The endpoint a snapped start latched onto, in CENTRELINE space (null = none).
        private Vector3? _pendingStart;

        // Which wall end the magnet latched onto, so the snap can become a lasting joint
        // once the wall is actually placed. Cleared when the snap is lost.
        private WallTag _snapStartWall;
        private int _snapStartEnd = -1;
        private WallTag _snapEndWall;
        private int _snapEndEnd = -1;

        protected override Vector3 AdjustBuildPoint(Vector3 point, BoxBuildState state)
        {
            var magnet = VRMP.Core.GameContext.Get<VRMP.Build.Magnet.MagnetSnap>();
            if (magnet == null || !magnet.MagnetEnabled)
            {
                // A chain's anchor is a structural guarantee, not a magnet snap — it must
                // survive the magnet being switched off.
                if (!_chainAnchor.HasValue) _pendingStart = null;
                return point;
            }

            if (state.Stage == BoxStage.Idle)
            {
                // Placing the start. Dir1 — and so Dir2 — is not known yet, so snap the
                // raw point and remember the target; ConfigureState re-anchors the origin
                // properly from the next frame on, once the wall has a direction.
                if (magnet.TrySnapEndpoint(point, null, BuildFloor, out var start, out var sw, out int se))
                {
                    // Build points come from a FLOOR raycast, so the point's own Y is
                    // already the base height the marker belongs at.
                    //
                    // `start` — the SNAPPED point — because that is where this end actually
                    // goes: it is what this method returns, so the preview sits there too.
                    // Reporting the raw hand point instead left the marker trailing the
                    // cursor while the wall was already snapped. The two halves coincide
                    // once latched, and ReportSnap collapses them to a single marker.
                    ReportSnapMarkers(start, start.y, sw, se);
                    _pendingStart = start;
                    _snapStartWall = sw;
                    _snapStartEnd = se;
                    return start;
                }
                // Same reasoning as above: a missed snap must not wipe a chain's anchor.
                if (!_chainAnchor.HasValue) _pendingStart = null;
                _snapStartWall = null;
                _snapStartEnd = -1;
                return point;
            }

            if (state.Stage != BoxStage.Length) return point;

            // Dragging the end. Snap in centreline space, then convert back to the
            // corner space the state expects. Dir2 is one frame stale here — a
            // sub-millimetre error on a 5 cm offset, corrected the next frame.
            Vector3 lateral = state.Dir2 * (state.Width * 0.5f);
            if (magnet.TrySnapEndpoint(point + lateral, null, BuildFloor, out var end, out var ew, out int ee))
            {
                // The snapped centreline point — see the Idle branch above.
                ReportSnapMarkers(end, end.y, ew, ee);
                _snapEndWall = ew;
                _snapEndEnd = ee;
                return end - lateral;
            }
            _snapEndWall = null;
            _snapEndEnd = -1;
            return point;
        }

        /// <summary>
        /// Tell the marker service a snap is latched this frame, so it can show BOTH ends
        /// that are about to be joined. Reported every frame the snap holds; the service
        /// retires markers nobody reports, so letting go needs no explicit clear.
        /// </summary>
        private static void ReportSnapMarkers(Vector3 movingEnd, float bottomY,
                                              WallTag partner, int partnerEnd)
        {
            var markers = VRMP.Core.GameContext.Get<WallJointMarkers>();
            if (markers != null) markers.ReportSnap(movingEnd, bottomY, partner, partnerEnd);
        }

        private void AdjustHeightFromStick()
        {
            if (_leftListener == null)
                _leftListener = ControllerInputListener.For(HandSide.Left);
            if (_leftListener == null) return;

            float y = _leftListener.Thumbstick.y;
            if (Mathf.Abs(y) > _stickDeadzone)
                _currentHeight = Mathf.Clamp(
                    _currentHeight + y * _heightAdjustSpeed * Time.deltaTime,
                    _minHeight, _maxHeight);
        }

        // Tag placed walls (edit = height) and give them floor-anchored drag.
        protected override void OnBlockPlaced(GameObject placed, BlockDefinition block)
        {
            MakeWall(placed);
            RecordJoints(placed);
        }

        /// <summary>
        /// Turn a freshly instantiated wall prefab into an actual wall.
        ///
        /// ⚠ The wall prefab is the plain shared cube — Draggable + Selectable +
        /// PlacedBlockTag and nothing else. EVERY behaviour that makes a wall a wall is
        /// added here at runtime, so anything that spawns a wall without calling this gets
        /// a cube that merely looks like one.
        ///
        /// That is exactly what a room load used to do: RoomSaveManager.Load instantiated
        /// the prefab directly, so loaded walls came back with no height edit, no floor
        /// anchoring, no joint propagation (the solver rides DraggableWall.UpdateDrag, so
        /// restored JointA/JointB were inert) and the cube's stretched UVs. Hence this is
        /// public and static: the builder and the loader must build the same wall.
        /// </summary>
        public static void MakeWall(GameObject placed)
        {
            if (placed == null) return;

            if (placed.GetComponent<WallTag>() == null)
                placed.AddComponent<WallTag>();

            // Ensure the wall drags as a DraggableWall (bottom stays on the floor).
            // If a plain Draggable is present from the prefab, replace it.
            var plain = placed.GetComponent<Draggable>();
            if (plain != null && !(plain is DraggableWall))
                Destroy(plain);
            if (placed.GetComponent<DraggableWall>() == null)
                placed.AddComponent<DraggableWall>();

            // Fills any gap between the wall's base and a floor that is lower than it.
            if (placed.GetComponent<WallFoundation>() == null)
                placed.AddComponent<WallFoundation>();

            // Every wall gets WallOpenings immediately, not just when its first hole is
            // cut: it owns the generated mesh, and that mesh is what carries the metric,
            // non-stretching UVs. Without it a fresh wall would keep the shared cube's
            // unit-square UVs and its texture would stretch with length — so walls would
            // not match each other, and one would visibly change the moment it was cut.
            if (placed.GetComponent<VRMP.Build.Openings.WallOpenings>() == null)
                placed.AddComponent<VRMP.Build.Openings.WallOpenings>();
        }

        /// <summary>
        /// Turn this wall's snapped/chained ends into lasting joints, and hand its far end
        /// to the next chain segment.
        ///
        /// ⚠ Reads _state, which FinishBox resets immediately after this returns — the
        /// ordering is load-bearing.
        /// </summary>
        private void RecordJoints(GameObject placed)
        {
            var tag = placed.GetComponent<WallTag>();
            if (tag == null) return;

            // No early-out on "nothing to remember" any more: every wall now hands its far
            // end to the next segment, so this always has work to do.

            // Which end is the far one? Dir1 points from the origin toward it, so this is
            // a dot product rather than an assumption about EndA/EndB ordering.
            bool farIsB = Vector3.Dot(tag.EndB - _state.Origin, _state.Dir1) >= 0f;
            int farEnd = farIsB ? 1 : 0;
            int nearEnd = 1 - farEnd;
            Vector3 far = farIsB ? tag.EndB : tag.EndA;

            var data = WallDataTag.Ensure(placed);
            if (data.WallUid == 0) data.WallUid = WallJointRegistry.NewWallUid();

            // Remember the floor it was built on: from here on it stands on that floor and
            // no other, and goes with it if the storey is removed.
            data.Floor = _buildLevel != null ? _buildLevel : _hitLevel;

            // The magnet snapped this wall's start onto an existing wall's end.
            if (_snapStartWall != null)
                JoinTo(data, nearEnd, _snapStartWall, _snapStartEnd);

            // ...and/or its far end.
            if (_snapEndWall != null)
                JoinTo(data, farEnd, _snapEndWall, _snapEndEnd);

            // Chain: this segment's near end meets the previous segment's far end.
            if (_chainPrevWall != null)
                WallJointRegistry.Join(_chainPrevWall, _chainPrevEnd, data, nearEnd);

            // Drop the anchor to the wall's BASE. WallTag.EndA/EndB are centres of the
            // end faces, so their Y sits at half the wall's height — feeding that
            // straight into state.Begin is what left every chained segment floating at
            // mid-height of the one before it. The magnet never hit this because
            // MagnetSnap.Nearer snaps X/Z and deliberately keeps the caller's own Y;
            // the chain has no such caller point, so it has to be corrected here.
            _chainAnchor = new Vector3(far.x, BaseY(placed, far), far.z);
            _chainPrevWall = data;
            _chainPrevEnd = farEnd;

            _snapStartWall = null; _snapStartEnd = -1;
            _snapEndWall = null;   _snapEndEnd = -1;
        }

        /// <summary>
        /// World Y of a placed wall's underside — where the next chained segment starts.
        /// Derived from the wall's own bounds rather than assumed, so a wall that was
        /// resized (or had its mesh replaced by an opening cut) still anchors correctly.
        /// Falls back to the endpoint's own Y if the wall carries no usable bounds.
        /// </summary>
        private static float BaseY(GameObject placed, Vector3 fallback)
        {
            var tag = placed != null ? placed.GetComponent<WallTag>() : null;
            if (tag == null) return fallback.y;

            Bounds b = tag.LocalBounds;   // root-local and unscaled
            // The underside in world space: centre of the bottom face, through the same
            // transform EndPoint uses, so the two agree about where the wall actually is.
            return placed.transform.TransformPoint(
                b.center - new Vector3(0f, b.extents.y, 0f)).y;
        }

        // The magnet reports a WallTag; joints are held on WallDataTag, so the partner may
        // need its data tag created before it can take part.
        private static void JoinTo(WallDataTag wall, int end, WallTag partner, int partnerEnd)
        {
            if (partner == null || partnerEnd < 0) return;

            var partnerData = WallDataTag.Ensure(partner.gameObject);
            if (partnerData.WallUid == 0) partnerData.WallUid = WallJointRegistry.NewWallUid();

            WallJointRegistry.Join(wall, end, partnerData, partnerEnd);
        }
    }
}
