// HandCursorTarget.cs
// "Where is this hand's ray ACTUALLY going to act?"
//
// WHY THIS EXISTS
// The red cursor (HandRaycaster) used to run its own probe, with its own layer mask and
// its own distance, completely independent of whatever tool the trigger was driving. With
// a parallelepiped armed that produced two dots in two different places: the builder works
// off the FLOOR mask (or, for the plain box, a fixed 0.5 m in front of the hand), while
// the red cursor also accepts walls and blocks — so it landed metres further away, on a
// surface the build was never going to use. The player aims with the red dot and the block
// appears somewhere else.
//
// So the active tool publishes the point it is really using, and the cursor draws THAT.
// Nothing else changes: when no tool is publishing, the cursor falls back to its own cast,
// which is the right answer for plain pointing/selection.
//
// Same frame-stamp trick as HandReach / HandUI: a publisher that stops updating (tool
// disabled, block deselected) stops being authoritative on its own, with nothing to clear.

using System.Collections.Generic;
using UnityEngine;
using VRMP.DebugTools;

namespace VRMP.Build
{
    public static class HandCursorTarget
    {
        private readonly struct Entry
        {
            public readonly Vector3 Point;
            public readonly int Frame;
            public Entry(Vector3 point, int frame) { Point = point; Frame = frame; }
        }

        private static readonly Dictionary<HandSide, Entry> _points = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _points.Clear();

        /// <summary>
        /// Called every frame by the tool that owns this hand's trigger, with the point it
        /// will actually build at. Publish only while the tool is genuinely driving the
        /// hand — a stale point drawn as a live cursor is the bug this exists to fix.
        /// </summary>
        public static void Report(HandSide hand, Vector3 point) =>
            _points[hand] = new Entry(point, Time.frameCount);

        /// <summary>
        /// The point the active tool is working at, if one published this frame or last.
        /// The one-frame tolerance matches HandReach/HandUI, so a cursor drawn earlier in
        /// the Update order than the builder still tracks it instead of flickering back to
        /// its own raycast every other frame.
        /// </summary>
        public static bool TryGet(HandSide hand, out Vector3 point)
        {
            if (_points.TryGetValue(hand, out var e) && Time.frameCount - e.Frame <= 1)
            {
                point = e.Point;
                return true;
            }
            point = default;
            return false;
        }
    }
}
