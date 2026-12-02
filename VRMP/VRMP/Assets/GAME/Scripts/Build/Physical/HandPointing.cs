// HandPointing.cs
// "Should this hand hold a pointing finger out?" — asked by HandPoseAnimator.
//
// WHY THIS EXISTS
// A physical button is pressed with the index fingertip, but the finger only extends when
// the trigger is RELEASED (HandPoseAnimator maps index <- trigger). So reaching for a
// button meant remembering how to hold the controller: trigger off, grip on. That is
// backwards — the player should reach for the button and have the hand do the obvious
// thing. So while a fingertip is near the palette, the pose is taken over.
//
// WHY A SERVICE AND NOT A ZONE OBJECT ON THE PALETTE
// The palette (PHX_Buttons_Pivot) is prefab data. A trigger volume there would be one more
// thing to author, keep centred on a row of buttons that grows, and mirror for left-handed
// play. The buttons already loop over every fingertip once a frame to decide how deep it
// has pressed, so asking "and is one merely NEAR?" in that same loop costs nothing and
// needs no authoring at all — it works with one button or eight.
//
// WHY A FRAME STAMP (the HandReach / HandUI pattern)
// PhysicalButton reports from LateUpdate and HandPoseAnimator reads from LateUpdate, on
// different objects, so their relative order is undefined. Stamping the frame and
// accepting "this frame or last" makes the reader order-independent without a
// DefaultExecutionOrder on either side. It also means a button that stops reporting
// (disabled, palette hidden, hand lost) cannot leave a hand pointing forever: the stamp
// simply goes stale.
//
// ROLES, NOT SIDES. Every hand here is a ROLE (menu hand / working hand), which is what
// FingerTip.Hand already publishes. Left-handed play moves the palette to the other hand
// and the roles follow it, so nothing here needs a handedness branch.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build.Physical
{
    public static class HandPointing
    {
        // Per hand: the frame a fingertip was last reported inside a button's pointing
        // zone. Compared against Time.frameCount rather than cleared, for the reason in
        // the header.
        private static readonly Dictionary<HandSide, int> _nearFrame = new();

        // Per hand: the frame the hand was last reported busy holding something. A hand
        // dragging a wall must not spring open into a point just because it passed the
        // palette — the object would look dropped while still held.
        private static readonly Dictionary<HandSide, int> _busyFrame = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _nearFrame.Clear();
            _busyFrame.Clear();
        }

        /// <summary>Called by PhysicalButton every frame a fingertip is within its zone.</summary>
        public static void ReportNearButton(HandSide hand) =>
            _nearFrame[hand] = Time.frameCount;

        /// <summary>Called by GrabHand every frame this hand is actually holding something.</summary>
        public static void ReportBusy(HandSide hand) =>
            _busyFrame[hand] = Time.frameCount;

        /// <summary>
        /// True while this hand should hold a pointing finger out: a fingertip is near a
        /// button and the hand is not busy carrying something. Valid for the reporting
        /// frame and the one after it, so a reader running before the reporter still sees
        /// the state.
        /// </summary>
        public static bool ShouldPoint(HandSide hand) =>
            Fresh(_nearFrame, hand) && !Fresh(_busyFrame, hand);

        /// <summary>True while a fingertip of this hand is near a button, busy or not.</summary>
        public static bool IsNearButton(HandSide hand) => Fresh(_nearFrame, hand);

        private static bool Fresh(Dictionary<HandSide, int> stamps, HandSide hand) =>
            stamps.TryGetValue(hand, out int f) && Time.frameCount - f <= 1;
    }
}
