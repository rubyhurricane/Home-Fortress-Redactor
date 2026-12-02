// InteractionModeManager.cs
// Central state machine for the player's interaction mode.
//
//   Main  - default editor: drag objects around
//   Build - building new things
//   Edit  - tweaking a selected object
//
// Switching is API-only for now: call SetMode(...). Other systems subscribe to
// OnModeChanged (or derive from ModeBehaviour) to enable/disable themselves.
//
// Put one of these in the scene.

using System;
using UnityEngine;

namespace VRMP.Modes
{
    public enum InteractionMode
    {
        Main,   // drag, select for editing, and build — none of those are modes anymore
        Build,  // DEPRECATED: kept only so old scene/prefab data doesn't shift enum values.
                // Building is a sub-state of Main (BuildManager.CurrentBlock != null).
                // Nothing enters this mode; do not add new uses.
        Pause,  // the start menu (StartMenuController): the game starts in it, and the
                // hand menu's МЕНЮ button opens it
        RoomPositioning,
        OrthoSetup, // position/rotate the ortho axis frame (two-handed, like room)
        Floor,  // sculpt the floor: brush / knife / void / line edit.
                // APPEND ONLY — this enum is serialized as ints into prefabs
                // (ToolModeButtonGate.WhenMode, MenuManager.MenuEntry.mode,
                // ModeBehaviour._activeModes), so inserting anywhere above would
                // silently re-point every one of them.
        Ceiling, // draw and edit ceiling panels hung from wall tops.
                 // Appended, per the rule above.
        Navigation, // bake and inspect the Unity NavMesh over the built room.
                    // Appended, per the rule above.
        DollhouseView, // view-only: the whole house shrinks to a hand-held model.
                       // Appended, per the rule above.
    }

    public class InteractionModeManager : MonoBehaviour
    {
        [SerializeField] private InteractionMode _startMode = InteractionMode.Main;

        public InteractionMode Current { get; private set; }

        /// <summary>Fired after the mode changes. Argument is the new mode.</summary>
        public event Action<InteractionMode> OnModeChanged;

        /// <summary>
        /// Fired BEFORE the mode changes, while Current is still the old mode. Argument is
        /// the mode being left.
        ///
        /// Exists for modes that temporarily disturb shared state and must put it back
        /// before anyone else sees the new mode. DollhouseView shrinks the world pivot;
        /// restoring it from OnModeChanged would race every other subscriber, since Unity
        /// gives no order between them — Floor or Pause could start working on a room
        /// that is still a 40 cm model.
        /// </summary>
        public event Action<InteractionMode> OnModeLeaving;

        private void Awake()
        {
            Current = _startMode;
            // Register early (Awake) so consumers resolving in their Update/OnEnable find us.
            VRMP.Core.GameContext.Register(this);
        }

        private void Start()
        {
            // Broadcast the initial mode so subscribers sync up after they've registered.
            OnModeChanged?.Invoke(Current);
        }

        private void OnDestroy()
        {
            VRMP.Core.GameContext.Unregister(this);
        }

        /// <summary>Switch to a mode. No-op if already in it.</summary>
        private void SetMode(InteractionMode mode)
        {
            // Any other transition cancels a panel switch waiting for its second step.
            _pending = null;

            if (mode == Current) return;
            OnModeLeaving?.Invoke(Current);
            Current = mode;
            Debug.Log($"[VRMP] Interaction mode -> {mode}");
            VRMP.Core.InputGate.Trigger(); // 0.2s lockout after a mode change

            // Before OnModeChanged, so no subscriber ever sees the new mode with Main's
            // selection or build tool still in hand.
            if (DropsMainState(mode)) DropMainState();

            OnModeChanged?.Invoke(mode);
        }

        // --- Entering a panel mode drops Main's sub-states --------------------------------
        //
        // Selecting and building are sub-states of Main, and neither ended on its own when
        // the player went to another mode: outside Main the systems only stop ACTING. So a
        // wall picked in Main stayed lit in the selected colour through Floor, Navigation,
        // Dollhouse…, and a block chosen from the palette was still in hand (its palette
        // button still lit) on the way back. Ceiling mode cleared the selection itself.
        //
        // Done here, inside the one method every mode change passes through, rather than by
        // each mode's controller or by polling: synchronous, independent of Update order and
        // of whether those components are enabled, and a new mode only needs adding below.
        //
        // What dropping the build tool also ends — a half-drawn box, a wall chain, an
        // opening's first corner — is cleaned up by the tools themselves the next frame they
        // see nothing armed (ParallelepipedBuilder.OnDeactivated, OpeningController !Armed).

        /// <summary>
        /// Modes whose entry drops Main's selection and build tool: every mode on the mode
        /// panel, and room/ortho alignment. Not Main, and not Pause — opening and closing the
        /// start menu keeps both.
        /// </summary>
        public static bool DropsMainState(InteractionMode mode) =>
            mode == InteractionMode.Floor ||
            mode == InteractionMode.Ceiling ||
            mode == InteractionMode.Navigation ||
            mode == InteractionMode.DollhouseView ||
            mode == InteractionMode.OrthoSetup ||
            mode == InteractionMode.RoomPositioning;

        private static void DropMainState()
        {
            VRMP.Core.GameContext.Get<SelectionController>()?.ClearSelection();
            VRMP.Core.GameContext.Get<VRMP.Build.BuildManager>()?.ClearBlock();
        }

        // Convenience helpers for API callers.
        public void EnterMain()  => SetMode(InteractionMode.Main);
        public void EnterPause() => SetMode(InteractionMode.Pause);
        public void EnterRoomPositioning() => SetMode(InteractionMode.RoomPositioning);
        public void EnterOrthoSetup() => SetMode(InteractionMode.OrthoSetup);

        public void EnterFloor() => SetMode(InteractionMode.Floor);

        public void EnterCeiling() => SetMode(InteractionMode.Ceiling);

        public void EnterNavigation() => SetMode(InteractionMode.Navigation);

        public void EnterDollhouseView() => SetMode(InteractionMode.DollhouseView);

        // --- The left panel: mode to mode only through Main ------------------------------
        //
        // The mode buttons used to sit inside Main's panel, so every mode was left for Main
        // and every system's exit path was written for "-> Main". They now live in a column
        // that stays on screen in every mode, which made Floor -> Navigation, Dollhouse ->
        // Ceiling… possible as ONE step — a transition no system had been written for.
        //
        // So a switch from one panel mode to another leaves for Main first and enters the
        // target on the NEXT frame. Main lasts one whole frame: synchronous subscribers
        // (OnModeLeaving / OnModeChanged) and the systems that notice a change in their own
        // Update (builders' OnDeactivated, ModeBehaviour) all see the ordinary exit to Main.

        private InteractionMode? _pending;
        private int _pendingFrame;

        /// <summary>
        /// What a left-panel mode button does: the current mode -> back to Main; from Main ->
        /// straight in; from any other mode -> Main now, <paramref name="target"/> next frame.
        /// </summary>
        public void SwitchPanelMode(InteractionMode target)
        {
            if (Current == target || Current == InteractionMode.Main)
            {
                SetMode(Current == target ? InteractionMode.Main : target);
                return;
            }

            SetMode(InteractionMode.Main);

            // After SetMode, which clears it.
            _pending = target;
            _pendingFrame = Time.frameCount;
        }

        private void Update()
        {
            if (_pending == null || Time.frameCount <= _pendingFrame) return;

            var target = _pending.Value;
            _pending = null;

            // Any SetMode in between (even a no-op EnterMain, e.g. a DONE press) has already
            // cleared _pending; this guards the case nothing called but we are not in Main.
            if (Current == InteractionMode.Main) SetMode(target);
        }

        /// <summary>Toggle room positioning (the "Вирівнювання" button). OrthoSetup is the
        /// grid step of the same alignment, so from there too the button means "done".</summary>
        public void ToggleRoomPositioning()
        {
            if (Current == InteractionMode.OrthoSetup) SetMode(InteractionMode.Main);
            else SwitchPanelMode(InteractionMode.RoomPositioning);
        }

        /// <summary>Toggle floor-sculpting mode on/off, through Main.</summary>
        public void ToggleFloor() => SwitchPanelMode(InteractionMode.Floor);

        /// <summary>Toggle ceiling mode on/off, through Main.</summary>
        public void ToggleCeiling() => SwitchPanelMode(InteractionMode.Ceiling);

        /// <summary>Toggle navigation mode on/off, through Main.</summary>
        public void ToggleNavigation() => SwitchPanelMode(InteractionMode.Navigation);

        /// <summary>Toggle the view-only dollhouse on/off, through Main.</summary>
        public void ToggleDollhouseView() => SwitchPanelMode(InteractionMode.DollhouseView);
    }
}
