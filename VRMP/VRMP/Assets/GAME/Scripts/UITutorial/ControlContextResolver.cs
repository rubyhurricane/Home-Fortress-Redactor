// ControlContextResolver.cs
// Works out the current ControlState (context + the conditions hints depend on) and
// announces when it changes.
//
// Polls rather than listens: only the mode has an event (OnModeChanged); selection,
// the picked block, tools and grabs have none, and adding events to all of them just
// for hints would be a lot of surface for a UI label. One cheap pass per frame.
// Everything here is READ-ONLY — the hints describe the game, they never steer it.
//
// Creates itself at scene load (same bootstrap as HideController), so nothing needs
// wiring in the scene. Registered in GameContext; consumers subscribe to Changed and
// read Current for the initial state.
//
// The context priority below mirrors who actually gets the button when several things
// are true at once; README_Controls.md describes the same order.

using System;
using UnityEngine;
using VRMP.Build;
using VRMP.Build.Parallelepiped;
using VRMP.Build.Resize;
using VRMP.Ceiling;
using VRMP.Core;
using VRMP.DebugTools;
using VRMP.Floor;
using VRMP.Modes;
using VRMP.Navigation;

namespace VRMP.UI
{
    public class ControlContextResolver : MonoBehaviour
    {
        public ControlState Current { get; private set; } =
            new(ControlContext.MainIdle, StateFlags.None, BoxStage.Idle);

        /// <summary>Raised when Current changes (not every frame).</summary>
        public event Action<ControlState> Changed;

        private GrabHand[] _grabHands;
        private ParallelepipedBuilder[] _builders;
        private float _nextScan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindAnyObjectByType<ControlContextResolver>(FindObjectsInactive.Include) != null) return;
            new GameObject(nameof(ControlContextResolver)).AddComponent<ControlContextResolver>();
        }

        private void OnEnable() => GameContext.Register(this);
        private void OnDisable() => GameContext.Unregister(this);

        private void LateUpdate()
        {
            ScanSceneObjects();
            var next = Resolve();
            if (next.Equals(Current)) return;
            Current = next;
            Changed?.Invoke(next);
        }

        // GrabHand lives on the local player prefab and the builders on the scripts
        // prefab; both can spawn after us. Re-scan occasionally until found.
        private void ScanSceneObjects()
        {
            if (Time.unscaledTime < _nextScan) return;
            bool haveHands = _grabHands != null && _grabHands.Length >= 2;
            bool haveBuilders = _builders != null && _builders.Length > 0;
            if (haveHands && haveBuilders) return;

            if (!haveHands) _grabHands = FindObjectsByType<GrabHand>(FindObjectsSortMode.None);
            if (!haveBuilders) _builders = FindObjectsByType<ParallelepipedBuilder>(FindObjectsSortMode.None);
            _nextScan = Time.unscaledTime + 1f;
        }

        private ControlState Resolve()
        {
            var flags = StateFlags.None;
            var stage = BoxStage.Idle;

            var modes = GameContext.Get<InteractionModeManager>();
            var mode = modes != null ? modes.Current : InteractionMode.Main;

            // Selection outlives Main (it is never cleared on a mode change), so read it always.
            var selection = GameContext.Get<SelectionController>();
            var primary = selection != null ? selection.Primary : null;
            if (primary != null)
            {
                flags |= StateFlags.HasSelection;
                if (primary.GetComponent<CeilingSurface>() != null) flags |= StateFlags.SelectedCeiling;
            }

            var resize = GameContext.Get<ResizeController>();
            if (resize != null && resize.IsHovering) flags |= StateFlags.ResizeHover;

            ControlContext ctx;
            switch (mode)
            {
                case InteractionMode.Pause:
                    ctx = ControlContext.Pause;
                    break;

                case InteractionMode.RoomPositioning:
                {
                    ctx = ControlContext.RoomPositioning;
                    var room = GameContext.Get<RoomPositioner>();
                    if (room != null && room.HasAxis) flags |= StateFlags.HasAxis;
                    break;
                }

                case InteractionMode.OrthoSetup:
                    ctx = ControlContext.OrthoSetup;
                    break;

                case InteractionMode.DollhouseView:
                    ctx = ControlContext.Dollhouse;
                    break;

                case InteractionMode.Floor:
                {
                    var floor = GameContext.Get<FloorController>();
                    // One floor tool: FloorVoid is no longer returned.
                    ctx = ControlContext.FloorBrush;
                    if (floor != null)
                    {
                        if (floor.Positioning) flags |= StateFlags.FloorPositioning;
                    }
                    var floorSystem = GameContext.Get<FloorSystem>();
                    if (floorSystem != null && floorSystem.Levels != null && floorSystem.Levels.Count > 1)
                        flags |= StateFlags.MultiStorey;
                    // The base floor cannot be removed, so B offers nothing on it.
                    if (floorSystem != null && floorSystem.ActiveLevel != null &&
                        !floorSystem.ActiveLevel.IsBase)
                        flags |= StateFlags.HasActiveStorey;
                    break;
                }

                case InteractionMode.Ceiling:
                {
                    var ceiling = GameContext.Get<CeilingController>();
                    int points = ceiling != null ? ceiling.ContourCount : 0;
                    ctx = points > 0 ? ControlContext.CeilingContour : ControlContext.Ceiling;
                    if (points >= CeilingMeshBuilder.MinPoints) flags |= StateFlags.ContourCanBuild;
                    break;
                }

                case InteractionMode.Navigation:
                {
                    var nav = GameContext.Get<NavigationController>();
                    if (nav == null) ctx = ControlContext.NavGround;
                    else if (nav.AnyFilling) ctx = ControlContext.NavFilling;
                    else ctx = nav.CurrentLayer == NavLayer.Air ? ControlContext.NavAir : ControlContext.NavGround;
                    if (nav != null && nav.CurrentTool == NavTool.PaintDifficult) flags |= StateFlags.NavDifficult;
                    break;
                }

                default:
                    ctx = ResolveMain(ref flags, ref stage, resize, primary != null);
                    break;
            }

            return new ControlState(ctx, flags, stage);
        }

        // Main and its sub-states. Order = who owns the buttons when several apply.
        private ControlContext ResolveMain(ref StateFlags flags, ref BoxStage stage,
                                           ResizeController resize, bool hasSelection)
        {
            ReadGrabHands(ref flags);

            var build = GameContext.Get<BuildManager>();
            var block = build != null ? build.CurrentBlock : null;
            // A picked wall forbids grabbing even while PIN / GROUP suspend building.
            if (block != null && block.IsParallelepiped && block.IsWall) flags |= StateFlags.WallArmed;

            if (resize != null && resize.IsDragging) return ControlContext.MainResize;

            if ((flags & (StateFlags.HoldLeft | StateFlags.HoldRight)) != 0) return ControlContext.MainGrab;

            // PIN and GROUP forbid SpawnBlock, so while they are on, building is suspended
            // and their trigger wins over the picked block.
            if (ToolModes.IsActive(ToolModeId.Pin)) return ControlContext.ToolPin;
            if (ToolModes.IsActive(ToolModeId.Group)) return ControlContext.ToolGroup;

            if (build != null)
            {
                if (build.CurrentOpening != null)
                {
                    var opening = GameContext.Get<VRMP.Build.Openings.OpeningController>();
                    if (opening != null && opening.HasPendingAction) flags |= StateFlags.OpeningPending;
                    return ControlContext.BuildOpening;
                }

                if (block != null)
                {
                    if (!block.IsParallelepiped)
                    {
                        if (build.GhostValid) flags |= StateFlags.GhostValid;
                        return ControlContext.BuildBlock;
                    }

                    ReadArmedBuilder(ref flags, ref stage);
                    if (block.IsWall) return ControlContext.BuildWall;
                    if (VRMP.Build.Shapes.TableBuilder.IsTable(block.Shape)) return ControlContext.BuildTable;
                    if (block.Shape == BlockShape.Cylinder)
                        return block.IsColumn ? ControlContext.BuildTrunk : ControlContext.BuildCup;
                    if (block.IsColumn) return ControlContext.BuildColumn;
                    return ControlContext.BuildBox;
                }
            }

            return hasSelection ? ControlContext.MainSelected : ControlContext.MainIdle;
        }

        private void ReadGrabHands(ref StateFlags flags)
        {
            if (_grabHands == null) return;
            for (int i = 0; i < _grabHands.Length; i++)
            {
                var g = _grabHands[i];
                if (g == null || !g.IsHolding) continue;
                bool left = g.Hand == HandSide.Left;
                flags |= left ? StateFlags.HoldLeft : StateFlags.HoldRight;
                if (g.IsDuplicating) flags |= left ? StateFlags.DupLeft : StateFlags.DupRight;
                if (g.StickReels) flags |= left ? StateFlags.ReelLeft : StateFlags.ReelRight;
            }
        }

        // Box, column and wall builders are separate components; exactly one is armed
        // for the picked block.
        private void ReadArmedBuilder(ref StateFlags flags, ref BoxStage stage)
        {
            if (_builders == null) return;
            for (int i = 0; i < _builders.Length; i++)
            {
                var b = _builders[i];
                if (b == null || !b.Armed) continue;
                stage = b.Stage;
                if (b.InChain) flags |= StateFlags.WallChain;
                return;
            }
        }
    }
}
