// GameRuntimeGate.cs
// One answer to "is the game running right now, or is the player editing?"
//
// Spawners and agents both need this, and they must agree: a spawner that keeps its timer
// running while agents despawn would empty its budget into nothing and then sit idle for a
// full interval once play resumes.
//
// ⚠ AGENTS DESPAWN RATHER THAN PAUSE, by request. A mob frozen mid-stride is in the way
// while building, it blocks the brush's own raycasts (it sits on layer 6 like every other
// block), and it reads as a hang rather than as a deliberate pause.
//
// ⚠ InteractionMode.Build IS NOT USED. It is deprecated and nothing enters it; "am I
// building?" is BuildManager.IsBuilding. Using the mode here would mean the game never
// pauses for building at all, since the mode is never current.
//
// A STATIC ACCESSOR WITH NO SCENE OBJECT REQUIRED. If nothing places this component the
// game is simply live whenever the mode is Main, which is the sane default — a missing
// gate object must not silently disable the whole game.

using UnityEngine;
using VRMP.Build;
using VRMP.Core;
using VRMP.Modes;

namespace VRMP.Game
{
    public static class GameRuntime
    {
        /// <summary>
        /// True while mobs should exist and spawners should count down.
        ///
        /// Live in Main and not while a block is being placed. Every other mode — pause,
        /// room positioning, floor, ceiling, navigation — is an editing mode where a
        /// wandering mob would be in the way.
        /// </summary>
        public static bool IsPlaying => Reason() == null;

        /// <summary>
        /// Why the game is not live, or null when it is.
        ///
        /// Exists because "not playing" silently disables spawners and agents, so every
        /// diagnostic they carry is skipped too — a stopped game and a broken spawner
        /// look identical from the log. This turns the difference into a sentence.
        /// </summary>
        public static string Reason()
        {
            var mgr = GameContext.Get<InteractionModeManager>();
            if (mgr == null) return "no InteractionModeManager";

            if (mgr.Current != InteractionMode.Main)
                return $"mode is {mgr.Current}, not Main";

            var build = GameContext.Get<BuildManager>();
            if (build != null && build.IsBuilding)
                return "a block is selected for building";

            return null;
        }

    }
}
