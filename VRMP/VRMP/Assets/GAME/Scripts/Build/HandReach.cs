// HandReach.cs
// "Is this hand close enough to just grab something?" — asked by every ray in the game.
//
// WHY THIS EXISTS
// A hand ray and a hand that is already touching an object are two different intents,
// and running both at once is where a whole family of bugs lives. With the hand inside
// or against a box, its ray starts within that box's collider, misses it, and reports
// whatever is BEHIND — so pointing at the thing under your fingers selects the wall
// across the room, deletes the wrong object, or cuts an opening into the neighbour.
//
// So: while a hand can grab by touch, that hand's ray goes quiet. The other hand is
// unaffected — one hand reaching into a box must not stop the other from pointing.
//
// GrabHand publishes the state (it already does the touch test to decide what a grip
// would pick up); everything that casts a ray from a hand asks IsBlocked first.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public static class HandReach
    {
        // Per hand: the frame on which touch was last reported. Compared against
        // Time.frameCount rather than being cleared, so a GrabHand that stops updating
        // (disabled, destroyed, scene unloaded) cannot leave a hand muted forever.
        private static readonly Dictionary<HandSide, int> _touchingFrame = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _touchingFrame.Clear();

        /// <summary>Called by GrabHand every frame it can reach something by touch.</summary>
        public static void ReportTouching(HandSide hand) =>
            _touchingFrame[hand] = Time.frameCount;

        /// <summary>
        /// True while this hand is touching something grabbable — meaning its ray should
        /// stand down. Valid for the reporting frame and the one after it, so a consumer
        /// that runs before GrabHand in the Update order still sees the state.
        /// </summary>
        public static bool IsTouching(HandSide hand) =>
            _touchingFrame.TryGetValue(hand, out int f) && Time.frameCount - f <= 1;

        /// <summary>Convenience for consumers that hold a HandSide field.</summary>
        public static bool RayBlocked(HandSide hand) => IsTouching(hand);
    }
}
