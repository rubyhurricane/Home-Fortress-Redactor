// HandUI.cs
// "Is this hand pointing at the menu?" — asked by every ray that acts on the world.
//
// WHY THIS EXISTS
// The build menu is a World-Space canvas floating in the room, and the hand ray goes
// straight through it: HandUIClicker presses the button, and in the very same frame
// BuildManager's raycast finds the wall BEHIND the canvas and places a block there.
// One trigger pull, two intents served. Pointing at "Cube" would build a cube through
// the panel — the menu became a hole you build through.
//
// So: while a hand's ray is over interactable UI, that hand's world ray goes quiet.
// UI wins, because it is nearer to the player and it is what they are looking at.
// The other hand is unaffected — reading the menu with one hand must not stop the
// other from building.
//
// HandUIClicker publishes the state (it already does the rect test to decide what a
// trigger would click); everything that casts a ray from a hand asks IsOverUI first.
//
// This mirrors HandReach exactly — same frame-stamp trick, same reason. See that file.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public static class HandUI
    {
        // Per hand: the frame on which a UI hit was last reported. Compared against
        // Time.frameCount rather than being cleared, so a HandUIClicker that stops
        // updating (disabled, destroyed, menu closed) cannot mute a hand forever.
        private static readonly Dictionary<HandSide, int> _overUIFrame = new();

        // Per hand: where on the panel the ray landed, for the visible line to stop at.
        // Optional — a reporter with no ray (a finger on a physical button) has no point.
        private static readonly Dictionary<HandSide, (Vector3 point, int frame)> _uiPoint = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _overUIFrame.Clear();
            _uiPoint.Clear();
        }

        /// <summary>Called by HandUIClicker every frame its ray lands on interactable UI.</summary>
        public static void ReportOverUI(HandSide hand) =>
            _overUIFrame[hand] = Time.frameCount;

        /// <summary>As above, plus the point on the panel the ray reached.</summary>
        public static void ReportOverUI(HandSide hand, Vector3 point)
        {
            _overUIFrame[hand] = Time.frameCount;
            _uiPoint[hand] = (point, Time.frameCount);
        }

        /// <summary>
        /// Where this hand's ray meets the menu, if it was reported this frame or last.
        /// Only for drawing: HandRaycaster ends the visible line here.
        /// </summary>
        public static bool TryGetPoint(HandSide hand, out Vector3 point)
        {
            if (_uiPoint.TryGetValue(hand, out var e) && Time.frameCount - e.frame <= 1)
            {
                point = e.point;
                return true;
            }
            point = default;
            return false;
        }

        /// <summary>
        /// True while this hand points at UI — meaning its world ray should stand down.
        /// Valid for the reporting frame and the one after it, so a consumer that runs
        /// before HandUIClicker in the Update order still sees the state. Erring one
        /// frame long is the safe direction: it blocks a build that was never wanted,
        /// rather than letting one slip through the panel.
        /// </summary>
        public static bool IsOverUI(HandSide hand) =>
            _overUIFrame.TryGetValue(hand, out int f) && Time.frameCount - f <= 1;

        /// <summary>Convenience for consumers that hold a HandSide field.</summary>
        public static bool RayBlocked(HandSide hand) => IsOverUI(hand);

        /// <summary>True while either hand is over UI. For systems with no hand context.</summary>
        public static bool EitherOverUI =>
            IsOverUI(HandSide.Left) || IsOverUI(HandSide.Right);
    }
}
